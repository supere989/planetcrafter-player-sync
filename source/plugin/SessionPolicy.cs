using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PlanetCrafterPlayerSync
{
    internal enum SessionRule { Optional, Required, Exact, HostOnly, Prohibited }

    // The inventory publishes complete snapshots. Consumers must not mutate a snapshot.
    internal sealed class SessionEntry
    {
        internal string Id, Version, Hash, Settings, MinimumVersion, Suggestion;
        internal SessionRule Rule;
    }

    internal sealed class SessionManifest
    {
        internal bool Ready, Enforce, AllowExtras;
        internal SessionEntry[] Entries = Array.Empty<SessionEntry>();
    }

    internal sealed class SessionIssue
    {
        internal string Id, Kind, Expected, Actual;
    }

    internal sealed class SessionDecision
    {
        internal bool Approved, Truncated;
        internal SessionIssue[] Issues = Array.Empty<SessionIssue>();
        // Host-only review data. It never enters the rejection reason.
        internal SessionIssue[] Extras = Array.Empty<SessionIssue>();
    }

    // Keep the BepInEx writer's defaults and the admission reader in agreement.
    // Parse a bounded snapshot so invalid values cannot fall back to enabled sharing.
    internal sealed class SessionCompatibilityConfig
    {
        internal const string Section = "Multiplayer";
        internal const string EnforceKey = "EnforceModCompatibility";
        internal const string ShareKey = "ShareManifestWithHost";
        internal const string StrictKey = "StrictModParity";
        internal const string RulesSection = "Multiplayer mod rules";
        internal const string RulesKey = "Rules";
        internal const bool DefaultEnforce = true;
        internal const bool DefaultShare = true;
        internal const bool DefaultStrict = false;
        internal const int MaxBytes = 64 * 1024;

        internal bool Enforce = DefaultEnforce, Share = DefaultShare, Strict = DefaultStrict;
        internal readonly Dictionary<string, SessionRule> Rules =
            new Dictionary<string, SessionRule>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, string> MinimumVersions =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal SessionRule ResolveRule(string id, string version, bool exactByDefault)
        {
            bool exact = exactByDefault || SessionSettingPolicy.Find(id, version) != null;
            SessionRule choice = Rules.TryGetValue(id, out var rule)
                ? rule : exact ? SessionRule.Exact : SessionRule.Optional;
            if (string.Equals(id, SessionPolicy.PluginId, StringComparison.OrdinalIgnoreCase) ||
                Strict && choice != SessionRule.Prohibited && choice != SessionRule.HostOnly)
                return SessionRule.Exact;
            return choice;
        }

        internal static SessionCompatibilityConfig Read(Stream source)
        {
            byte[] raw = new byte[MaxBytes + 1];
            int count = 0;
            while (count < raw.Length)
            {
                int read = source.Read(raw, count, raw.Length - count);
                if (read == 0) break;
                count += read;
            }
            if (count > MaxBytes)
                throw new InvalidDataException("Multiplayer policy file exceeds its size limit.");
            int offset = count >= 3 && raw[0] == 0xef && raw[1] == 0xbb && raw[2] == 0xbf ? 3 : 0;
            string contents = new UTF8Encoding(false, true).GetString(raw, offset, count - offset);
            if (contents.IndexOf('\0') >= 0)
                throw new InvalidDataException("Multiplayer policy contains an invalid character.");

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string section = "";
            foreach (string rawLine in contents.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line[0] == '[')
                {
                    if (line[line.Length - 1] != ']')
                        throw new InvalidDataException("Invalid multiplayer policy section.");
                    section = line.Substring(1, line.Length - 2).Trim();
                    if (section.Length == 0 || section.IndexOfAny(new[] { '[', ']', '\r' }) >= 0)
                        throw new InvalidDataException("Invalid multiplayer policy section.");
                    continue;
                }
                int equals = line.IndexOf('=');
                if (equals <= 0 || line.IndexOf('\r') >= 0)
                    throw new InvalidDataException("Invalid multiplayer policy assignment.");
                string key = line.Substring(0, equals).Trim();
                if (key.Length == 0)
                    throw new InvalidDataException("Invalid multiplayer policy key.");
                bool known = Same(section, Section) && (Same(key, EnforceKey) || Same(key, ShareKey) || Same(key, StrictKey)) ||
                    Same(section, RulesSection) && Same(key, RulesKey);
                if (!known) continue;
                if (values.ContainsKey(key))
                    throw new InvalidDataException("Duplicate multiplayer policy setting.");
                values.Add(key, line.Substring(equals + 1).Trim());
            }
            var options = new SessionCompatibilityConfig
            {
                Enforce = ReadBool(values, EnforceKey, DefaultEnforce),
                Share = ReadBool(values, ShareKey, DefaultShare),
                Strict = ReadBool(values, StrictKey, DefaultStrict)
            };
            if (values.TryGetValue(RulesKey, out string rules))
                options.LoadRules(rules);
            return options;
        }

        private static bool Same(string left, string right) =>
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private static bool ReadBool(Dictionary<string, string> values, string key, bool fallback)
        {
            if (!values.TryGetValue(key, out string text)) return fallback;
            if (bool.TryParse(text, out bool value)) return value;
            throw new InvalidDataException("Invalid multiplayer policy boolean.");
        }

        private void LoadRules(string value)
        {
            foreach (string token in value.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] fields = token.Split(':');
                if (fields.Length < 2 || fields.Length > 3 || !SessionPolicy.ValidId(fields[0]) ||
                    !Enum.TryParse(fields[1], false, out SessionRule choice) ||
                    Enum.GetName(typeof(SessionRule), choice) != fields[1] ||
                    Rules.Count >= SessionPolicy.MaxEntries || Rules.ContainsKey(fields[0]))
                    throw new InvalidDataException("Invalid multiplayer mod rule.");
                Rules.Add(fields[0], choice);
                if (fields.Length == 3)
                {
                    if (choice != SessionRule.Required || !SessionPolicy.TryVersion(fields[2], out _))
                        throw new InvalidDataException("Invalid minimum version.");
                    MinimumVersions.Add(fields[0], fields[2]);
                }
            }
        }
    }

    // Runs only on bounded strings and previously captured metadata.
    // The first two fields belong to Planet Crafter's own approval check.
    internal static class SessionPolicy
    {
        internal const int MaxPayloadBytes = 8192;
        internal const int MaxReasonBytes = 400;
        internal const int MaxEntries = 128;
        internal const int MaxIdLength = 128;
        internal const string ReasonPrefix = "PCS2:";
        internal const string PluginId = "local.planetcrafter.playersync";
        internal const string CurrentVersion = "1.2.2";

        private const string Tag = ReasonPrefix;
        private const string NotReady = "!";
        private const int MaxIssuesReturned = 16;

        internal static bool ValidNative(byte[] payload) =>
            ReadNative(payload, out _, out _);

        private static bool ReadNative(byte[] payload, out string text, out int trailer)
        {
            text = null;
            trailer = -1;
            if (payload == null || payload.Length == 0 || payload.Length > MaxPayloadBytes)
                return false;

            // Inspect only the native fields. A third-party extension may carry
            // nonprintable data that the vanilla parser would never read.
            int first = Array.IndexOf(payload, (byte)'|');
            if (first <= 0 || first > 96)
                return false;
            trailer = Array.IndexOf(payload, (byte)'|', first + 1);
            int nativeEnd = trailer < 0 ? payload.Length : trailer;
            int sessionLength = nativeEnd - first - 1;
            if (sessionLength is <= 0 or > 16)
                return false;
            for (int i = 0; i < nativeEnd; i++)
                if (payload[i] < 32 || payload[i] > 126)
                    return false;
            if (!int.TryParse(Encoding.ASCII.GetString(payload, first + 1, sessionLength),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                return false;
            text = Encoding.ASCII.GetString(payload, 0, nativeEnd);
            return true;
        }

        internal static byte[] Build(byte[] nativePayload, SessionManifest local)
        {
            if (!ReadNative(nativePayload, out string native, out int trailer) || trailer >= 0)
                return nativePayload;

            string prefix = native + "|" + Tag;
            if (local == null || !local.Ready || local.Entries == null || local.Entries.Length > MaxEntries)
                return Encoding.ASCII.GetBytes(prefix + NotReady);

            var output = new StringBuilder(prefix);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool separator = false;
            foreach (var row in local.Entries)
            {
                if (row == null || !ValidId(row.Id) || !ids.Add(row.Id))
                    return Encoding.ASCII.GetBytes(prefix + NotReady);
                if (string.IsNullOrEmpty(row.Version))
                    continue; // A locally configured rule with no loaded plugin.
                if (!TryVersion(row.Version, out _) || !Digest(row.Hash) || !Digest(row.Settings))
                    return Encoding.ASCII.GetBytes(prefix + NotReady);

                if (separator)
                    output.Append(';');
                output.Append(row.Id).Append(',').Append(row.Version).Append(',')
                    .Append(row.Hash).Append(',').Append(row.Settings);
                separator = true;
                if (output.Length > MaxPayloadBytes)
                    return Encoding.ASCII.GetBytes(prefix + NotReady);
            }
            return Encoding.ASCII.GetBytes(output.ToString());
        }

        internal static SessionDecision Check(byte[] payload, SessionManifest host)
        {
            if (host == null)
                return Refuse("inventory");
            if (!host.Enforce)
                return new SessionDecision { Approved = true };
            if (!HostRowsValid(host))
                return Refuse("inventory");
            if (!ReadNative(payload, out _, out int trailer))
                return Refuse("invalid");
            if (trailer == -1)
                return Refuse("no-handshake");

            for (int i = trailer + 1; i < payload.Length; i++)
                if (payload[i] < 32 || payload[i] > 126 || payload[i] == '|')
                    return Refuse("invalid");
            string claim = Encoding.ASCII.GetString(payload, trailer + 1, payload.Length - trailer - 1);
            if (!claim.StartsWith(Tag, StringComparison.Ordinal))
                return Refuse("no-handshake");
            if (claim == Tag + NotReady)
                return Refuse("inventory");
            if (!ReadEntries(claim.Substring(Tag.Length), out var guest))
                return Refuse("invalid");

            if (!guest.TryGetValue(PluginId, out var playerSync))
                return Refuse("missing", PluginId, CurrentVersion);
            if (playerSync.Version != CurrentVersion)
                return Refuse("version", PluginId, CurrentVersion, playerSync.Version);

            var issues = new List<SessionIssue>();
            var extras = new List<SessionIssue>();
            var hostIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in host.Entries)
            {
                hostIds.Add(rule.Id);
                guest.TryGetValue(rule.Id, out var installed);
                var issue = Compare(rule, installed);
                if (issue != null)
                    issues.Add(issue);
                if (host.AllowExtras && rule.Rule == SessionRule.Optional && installed != null
                    && (string.IsNullOrEmpty(installed.Hash) || installed.Hash != rule.Hash))
                    extras.Add(Unlisted(installed));
            }
            foreach (var installed in guest.Values)
            {
                if (hostIds.Contains(installed.Id))
                    continue;
                if (host.AllowExtras)
                    extras.Add(Unlisted(installed));
                else
                    issues.Add(Issue("extra", installed.Id, actual: installed.Version));
            }
            return new SessionDecision
            {
                Approved = issues.Count == 0,
                Issues = issues.ToArray(),
                Extras = issues.Count == 0 ? extras.ToArray() : Array.Empty<SessionIssue>()
            };
        }

        private static SessionIssue Unlisted(SessionEntry installed) =>
            Issue("unlisted", installed.Id, installed.Hash, installed.Version);

        internal static bool HasRequiredSettings(SessionEntry row) =>
            row.Rule != SessionRule.Exact ||
            !SessionSettingPolicy.RequiresAttestation(row.Id, row.Version, row.Hash) ||
            !string.IsNullOrEmpty(row.Settings) && Digest(row.Settings);

        private static bool HostRowsValid(SessionManifest host)
        {
            if (!host.Ready || host.Entries == null || host.Entries.Length > MaxEntries)
                return false;
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasBridge = false;
            foreach (var row in host.Entries)
            {
                if (row == null || !ValidId(row.Id) || !ids.Add(row.Id)
                    || row.Rule is < SessionRule.Optional or > SessionRule.Prohibited)
                    return false;
                if (!string.IsNullOrEmpty(row.Version) && !TryVersion(row.Version, out _))
                    return false;
                if (row.Rule == SessionRule.Required && !TryVersion(RequiredVersion(row), out _))
                    return false;
                if (row.Rule == SessionRule.Exact && (!TryVersion(row.Version, out _)
                    || string.IsNullOrEmpty(row.Hash) || !Digest(row.Hash) || !Digest(row.Settings)
                    || !HasRequiredSettings(row)))
                    return false;
                if (string.Equals(row.Id, PluginId, StringComparison.OrdinalIgnoreCase))
                {
                    if (row.Version != CurrentVersion
                        || row.Rule is SessionRule.HostOnly or SessionRule.Prohibited)
                        return false;
                    hasBridge = true;
                }
            }
            return hasBridge;
        }

        private static bool ReadEntries(string claim, out Dictionary<string, SessionEntry> guest)
        {
            guest = new Dictionary<string, SessionEntry>(StringComparer.OrdinalIgnoreCase);
            if (claim.Length == 0)
                return true;
            string[] rows = claim.Split(';');
            if (rows.Length > MaxEntries)
                return false;
            foreach (string row in rows)
            {
                string[] fields = row.Split(',');
                if (fields.Length != 4 || !ValidId(fields[0]) || !TryVersion(fields[1], out _)
                    || !Digest(fields[2]) || !Digest(fields[3]) || guest.ContainsKey(fields[0]))
                    return false;
                guest.Add(fields[0], new SessionEntry
                {
                    Id = fields[0], Version = fields[1], Hash = fields[2], Settings = fields[3]
                });
            }
            return true;
        }

        private static string RequiredVersion(SessionEntry rule) =>
            string.IsNullOrEmpty(rule.MinimumVersion) ? rule.Version : rule.MinimumVersion;

        private static SessionIssue Compare(SessionEntry rule, SessionEntry installed)
        {
            switch (rule.Rule)
            {
                case SessionRule.HostOnly:
                    return installed == null ? null : Issue("host-only", rule.Id, actual: installed.Version);
                case SessionRule.Prohibited:
                    return installed == null ? null : Issue("prohibited", rule.Id, actual: installed.Version);
                case SessionRule.Required:
                    string minimum = RequiredVersion(rule);
                    if (installed == null)
                        return Issue("missing", rule.Id, minimum);
                    if (Version.Parse(installed.Version) < Version.Parse(minimum))
                        return Issue("version", rule.Id, minimum, installed.Version);
                    return null;
                case SessionRule.Exact:
                    if (installed == null)
                        return Issue("missing", rule.Id, rule.Version);
                    if (installed.Version != rule.Version)
                        return Issue("version", rule.Id, rule.Version, installed.Version);
                    if (installed.Hash != rule.Hash)
                        return Issue("hash", rule.Id, rule.Hash, installed.Hash);
                    if ((installed.Settings ?? "") != (rule.Settings ?? ""))
                    {
                        var schema = SessionSettingPolicy.Find(rule.Id, rule.Version);
                        bool reviewed = schema?.AcceptsBinary(rule.Hash) == true &&
                            SessionSettingPolicy.Decode(schema, rule.Suggestion) != null;
                        return Issue("settings", rule.Id, reviewed ? rule.Suggestion : rule.Settings, installed.Settings);
                    }
                    return null;
                default:
                    return null;
            }
        }

        private static SessionIssue Issue(string kind, string id = "", string expected = "", string actual = "") =>
            new SessionIssue { Id = id ?? "", Kind = kind, Expected = expected ?? "", Actual = actual ?? "" };

        private static SessionDecision Refuse(string kind, string id = "", string expected = "", string actual = "") =>
            new SessionDecision { Issues = new[] { Issue(kind, id, expected, actual) } };

        internal static string FormatReason(SessionDecision decision)
        {
            var result = new StringBuilder(ReasonPrefix).Append('0');
            int written = 0;
            bool truncated = decision.Truncated;
            foreach (var row in decision.Issues)
            {
                if (!ValidIssue(row))
                {
                    truncated = true;
                    continue;
                }
                string entry = ";" + row.Kind + "," + row.Id + "," + (row.Expected ?? "").Replace(',', '~') + "," + row.Actual;
                if (written >= MaxIssuesReturned || result.Length + entry.Length > MaxReasonBytes)
                {
                    truncated = true;
                    break;
                }
                result.Append(entry);
                written++;
            }
            if (written == 0)
                result.Append(";invalid,,,");
            if (truncated)
                result[ReasonPrefix.Length] = '1';
            return result.ToString();
        }

        internal static SessionDecision ParseReason(string reason)
        {
            if (string.IsNullOrEmpty(reason) || reason.Length > MaxReasonBytes
                || !reason.StartsWith(ReasonPrefix, StringComparison.Ordinal))
                return null;
            string[] parts = reason.Substring(ReasonPrefix.Length).Split(';');
            if (parts.Length < 2 || parts.Length > MaxIssuesReturned + 1 ||
                (parts[0] != "0" && parts[0] != "1"))
                return null;
            var issues = new SessionIssue[parts.Length - 1];
            for (int i = 1; i < parts.Length; i++)
            {
                string[] fields = parts[i].Split(',');
                if (fields.Length != 4)
                    return null;
                var issue = Issue(fields[0], fields[1], fields[2].Replace('~', ','), fields[3]);
                if (!ValidIssue(issue))
                    return null;
                issues[i - 1] = issue;
            }
            return new SessionDecision { Truncated = parts[0] == "1", Issues = issues };
        }

        private static bool ValidIssue(SessionIssue row)
        {
            if (row == null)
                return false;
            if (row.Kind is "no-handshake" or "inventory" or "invalid")
                return row.Id == "" && row.Expected == "" && row.Actual == "";
            if (!ValidId(row.Id))
                return false;
            switch (row.Kind)
            {
                case "missing":
                    return TryVersion(row.Expected, out _) && row.Actual == "";
                case "version":
                    return TryVersion(row.Expected, out _) && TryVersion(row.Actual, out _);
                case "host-only":
                case "prohibited":
                case "extra":
                    return row.Expected == "" && TryVersion(row.Actual, out _);
                case "hash":
                    return !string.IsNullOrEmpty(row.Expected) && Digest(row.Expected) && Digest(row.Actual);
                case "settings":
                    return (Digest(row.Expected) || SessionSettingPolicy.ValidSuggestion(row.Id, row.Expected)) && Digest(row.Actual)
                        && (row.Expected ?? "") != (row.Actual ?? "");
                default:
                    return false;
            }
        }

        internal static bool TryVersion(string text, out Version version)
        {
            version = null;
            return text != null && text.Length <= 43 && Version.TryParse(text, out version)
                && version.ToString() == text;
        }

        private static bool Digest(string value)
        {
            if (string.IsNullOrEmpty(value))
                return true;
            if (value.Length != 64)
                return false;
            foreach (char c in value)
                if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f'))
                    return false;
            return true;
        }

        internal static bool ValidId(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > MaxIdLength)
                return false;
            foreach (char c in value)
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-'))
                    return false;
            return true;
        }
    }
}
