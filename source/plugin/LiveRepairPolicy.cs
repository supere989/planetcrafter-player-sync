using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace PlanetCrafterPlayerSync
{
    internal struct LiveRepairWorldSample
    {
        internal bool SceneValid, Intro, IntroLoading, GenericLoading, NetworkReady;
        internal bool Server, Host, ConnectedGuest, WorldReady, PlayerReady, Online, SameEstablishedWorld;
    }

    internal readonly struct LiveRepairWorldIdentity
    {
        private readonly object manager, world, player;
        private readonly int session;

        internal LiveRepairWorldIdentity(object manager, object world, int session, object player)
        {
            this.manager = manager;
            this.world = world;
            this.session = session;
            this.player = player;
        }

        internal bool SameWorld(LiveRepairWorldIdentity other) =>
            ReferenceEquals(manager, other.manager) && ReferenceEquals(world, other.world) && session == other.session;

        internal bool SameLivePlayer(LiveRepairWorldIdentity other) =>
            SameWorld(other) && ReferenceEquals(player, other.player);
    }

    internal readonly struct LiveRepairWorldDecision
    {
        internal readonly string Role;
        internal readonly bool Authorize, AllowLocalToggle, PreserveDuringLoad;

        internal LiveRepairWorldDecision(string role, bool authorize = false, bool preserveDuringLoad = false,
            bool allowLocalToggle = false)
        {
            Role = role;
            Authorize = authorize;
            AllowLocalToggle = authorize || allowLocalToggle;
            PreserveDuringLoad = preserveDuringLoad;
        }
    }

    internal static class LiveRepairWorldPolicy
    {
        internal static LiveRepairWorldDecision Observe(LiveRepairWorldSample sample, string establishedRole)
        {
            // Recognized guests need the inventory watchdog guard through
            // scene changes, even while approving a repair would be unsafe.
            if (sample.ConnectedGuest)
                return new LiveRepairWorldDecision("guest", sample.SceneValid && !sample.Intro &&
                    !sample.IntroLoading && !sample.GenericLoading && sample.PlayerReady);
            if (!sample.SceneValid) return new LiveRepairWorldDecision("unassigned");
            if (sample.Intro && !sample.IntroLoading && !sample.GenericLoading && !sample.NetworkReady)
                return new LiveRepairWorldDecision("menu", allowLocalToggle: true);
            if (sample.Intro || sample.IntroLoading || !sample.NetworkReady || !sample.Server ||
                !sample.WorldReady || !sample.PlayerReady)
                return new LiveRepairWorldDecision("menu");

            string next = !sample.Online ? "solo" : sample.Host ? "host" : "unassigned";
            if (!sample.GenericLoading)
                return new LiveRepairWorldDecision(next, next != "unassigned");

            // SceneLoader.IsLoadingScene covers additive terrain sectors as
            // well as world transitions. Only continuity can retain a role.
            if (sample.Host && sample.SameEstablishedWorld && next == establishedRole &&
                (next == "host" || next == "solo"))
                return new LiveRepairWorldDecision(next, preserveDuringLoad: true);
            return new LiveRepairWorldDecision("menu");
        }
    }

    internal enum LiveRepairKind
    {
        GuestCallback,
        ArchitectGhost,
        InventoryPrefetch,
        ManualMiningKey,
        MenuFontDiagnostic,
        StorageDisplay,
        DroneDelivery,
        EmptyGrid
    }

    [Serializable]
    internal sealed class LiveRepairBuild
    {
        public string guid;
        public string version;
        public string sha256;

        internal bool Same(LiveRepairBuild other) => other != null &&
            string.Equals(guid, other.guid, StringComparison.OrdinalIgnoreCase) &&
            version == other.version && sha256 == other.sha256;
    }

    [Serializable]
    internal sealed class LiveRepairRule
    {
        public string id;
        public int revision;
        public string handler;
        public string title;
        public string[] roles;
        public string activation;
        public string configKey;
        public LiveRepairBuild[] requires;
        public LiveRepairBuild[] alternatives;
        public string[] fingerprints;
        public string[] conflicts;
        public string provenance;
        public bool revoked;
        internal LiveRepairKind Kind;
    }

    // The sole catalog source is compiled into both the bridge and the monitor.
    // Rules can select a compiled handler only after the full build tuple matches.
    [Serializable]
    internal sealed class LiveRepairCatalog
    {
        internal const string Resource = "PlayerSync.Repairs.v1";
        internal const int MaxKitEntries = 256;
        internal const int MaxCatalogBytes = 64 * 1024;
        internal const int KindCount = 8;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        internal static readonly string[] HandlerIds =
            { "guest-callback", "architect-ghost", "inventory-prefetch", "manual-mining-key", "menu-font-diagnostic",
              "storage-display", "drone-delivery", "inventory-empty-grid" };
        private static readonly string[] ConfigurationKeys =
            { "PreserveGuestInventoryCallbacks", "GuardArchitectGhostLifetime",
              "GuardInventoryPrefetchLifetime", "PreferAutoMineManualC", "GuardModConfMenuFontDiagnostic",
              "GuardStorageDisplayLifetime", "GuardDroneDeliveryMoves", "GuardEmptyInventoryGrid" };

        public int schema;
        public int revision;
        public string gameModule;
        public LiveRepairRule[] repairs;
        internal string Digest;

        internal static LiveRepairCatalog Load()
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource);
            if (stream == null || stream.Length < 1 || stream.Length > MaxCatalogBytes)
                throw new InvalidDataException("Live repair catalog is missing or outside its size limit.");
            using var output = new MemoryStream();
            stream.CopyTo(output);
            byte[] bytes = output.ToArray();
            var catalog = SteamFriendProtocol.Decode<LiveRepairCatalog>(Utf8.GetString(bytes));
            if (catalog == null || !catalog.Validate())
                throw new InvalidDataException("Live repair catalog is invalid.");
            using var sha = SHA256.Create();
            catalog.Digest = Hex(sha.ComputeHash(bytes));
            return catalog;
        }

        internal bool Validate()
        {
            if (schema != 1 || revision < 1 || !Guid.TryParseExact(gameModule, "D", out var module) ||
                gameModule != module.ToString("D") || module == Guid.Empty ||
                repairs == null || repairs.Length < 1 || repairs.Length > KindCount)
                return false;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var fingerprints = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rule in repairs)
            {
                if (rule == null || !TryKind(rule.id, out var kind) || rule.handler != rule.id ||
                    !seen.Add(rule.id) || rule.revision < 1 || rule.activation != "preventive" ||
                    rule.configKey != ConfigurationKeys[(int)kind] ||
                    string.IsNullOrWhiteSpace(rule.title) || rule.title.Length > 100 ||
                    string.IsNullOrWhiteSpace(rule.provenance) || rule.provenance.Length > 256 ||
                    !Unique(rule.roles, Role, 4) || rule.roles.Length == 0 ||
                    !Unique(rule.fingerprints, LiveRepairSignals.KnownFingerprint, 8) || rule.fingerprints.Length == 0 ||
                    !Unique(rule.conflicts, id => id != rule.id && TryKind(id, out _), KindCount - 1) ||
                    rule.requires == null || rule.requires.Length < 1 || rule.requires.Length > 16 ||
                    !ValidateKit(rule.requires) ||
                    (rule.alternatives != null && (!ValidateKit(rule.alternatives) ||
                        !Array.TrueForAll(rule.alternatives, alt => Array.Exists(rule.requires, primary =>
                            string.Equals(primary.guid, alt.guid, StringComparison.OrdinalIgnoreCase))))))
                    return false;
                if (kind == LiveRepairKind.GuestCallback &&
                    (rule.roles.Length != 1 || rule.roles[0] != "guest"))
                    return false;
                if ((kind == LiveRepairKind.StorageDisplay || kind == LiveRepairKind.DroneDelivery ||
                     kind == LiveRepairKind.EmptyGrid) &&
                    (rule.roles.Length != 3 || Array.IndexOf(rule.roles, "menu") >= 0))
                    return false;
                foreach (var fingerprint in rule.fingerprints)
                    if (!fingerprints.Add(fingerprint))
                        return false;
                rule.Kind = kind;
            }
            foreach (var rule in repairs)
                foreach (string id in rule.conflicts)
                {
                    var other = Array.Find(repairs, candidate => candidate.id == id);
                    if (other == null || Array.IndexOf(other.conflicts, rule.id) < 0)
                        return false;
                }
            return true;
        }

        private static bool Unique(string[] values, Func<string, bool> valid, int limit)
        {
            if (values == null || values.Length > limit) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string value in values)
                if (!valid(value) || !seen.Add(value)) return false;
            return true;
        }

        internal static bool TryKind(string id, out LiveRepairKind kind)
        {
            int index = Array.IndexOf(HandlerIds, id);
            kind = (LiveRepairKind)Math.Max(0, index);
            return index >= 0;
        }

        private static bool Role(string value) =>
            value == "host" || value == "guest" || value == "solo" || value == "menu";

        internal string BlockReason(LiveRepairRule rule, string actualModule, string role, LiveRepairBuild[] kit)
        {
            if (rule.revoked) return "revoked";
            if (kit == null) return "verification-lost";
            if (actualModule != gameModule) return "game-mismatch";
            if (Array.IndexOf(rule.roles, role) < 0) return "role-mismatch";
            foreach (var required in rule.requires)
            {
                var found = Array.Find(kit, row => string.Equals(row.guid, required.guid, StringComparison.OrdinalIgnoreCase));
                if (found == null) return "missing-mod";
                if (!required.Same(found) && (rule.alternatives == null || !Array.Exists(rule.alternatives, found.Same)))
                    return "build-mismatch";
            }
            return null;
        }

        internal static bool Conflicts(LiveRepairRule a, LiveRepairRule b) =>
            Array.IndexOf(a.conflicts, b.id) >= 0 || Array.IndexOf(b.conflicts, a.id) >= 0;

        internal static bool ValidateKit(LiveRepairBuild[] kit)
        {
            if (kit == null || kit.Length > MaxKitEntries) return false;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in kit)
                if (row == null || !Token(row.guid, 128, false) || !Token(row.version, 64, true) ||
                    !DigestText(row.sha256) || !seen.Add(row.guid))
                    return false;
            return true;
        }

        internal static bool SameKit(LiveRepairBuild[] previous, LiveRepairBuild[] next)
        {
            if (ReferenceEquals(previous, next)) return true;
            if (previous == null || next == null || previous.Length != next.Length) return false;
            for (int i = 0; i < previous.Length; i++)
                if (!previous[i].Same(next[i])) return false;
            return true;
        }

        private static bool Token(string value, int max, bool plus)
        {
            if (string.IsNullOrEmpty(value) || value.Length > max) return false;
            foreach (char c in value)
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-') &&
                    !(plus && c == '+'))
                    return false;
            return true;
        }

        private static bool DigestText(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value)
                if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
            return true;
        }

        private static string Hex(byte[] bytes) =>
            BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}
