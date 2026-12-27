using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using SpaceCraft;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PlanetCrafterPlayerSync
{
    internal static class BindingInventory
    {
        private const int MaxRows = 256;
        private const string AutoMine = "aedenthorn.AutoMine";
        private const string Teleport = "com.krz3w.teleporttablet";
        private const string Stack = BindingPolicy.StackGuid;
        private const BindingContext Gameplay = BindingContext.Gameplay;
        private const BindingContext All = BindingContext.All;
        private const BindingContext Inventory = BindingContext.Inventory;

        private sealed class Rule
        {
            internal string Guid, Version, Option, Name, Context, SwitchSection, SwitchName;
            internal BindingContext Areas;
            internal BindingFormat Format;
            internal bool Exact, Restart;
        }

        // Properties below were checked against each running handler's assembly version.
        private static readonly Rule[] Rules =
        {
            Describe(AutoMine, "0.8.6", "IntervalCheckEnableKey", "Toggle periodic mining", All, "While in the game", enabled: "Enabled"),
            Describe(AutoMine, "0.8.6", "ManualCheckKey", "Scan for pickups now", Gameplay, "Gameplay", enabled: "Enabled"),
            Describe(AutoMine, "0.8.6", "SpecifyTypeKey", "Target the aimed-at ore", All, "While in the game", enabled: "Enabled"),
            Describe(BindingPolicy.StoreGuid, "0.7.3", "StoreItemsKey", "Store backpack items nearby", Gameplay, "No window open", enabled: "Enabled"),
            Describe(BindingPolicy.StashGuid, "1.0.0", "StoreItemsKey", "Stash backpack items nearby", Gameplay, "No window open", enabled: "Enabled"),
            Describe("aedenthorn.CraftFromContainers", "0.7.2", "ToggleKey", "Toggle crafting from containers", All, "While in the game", restart: true),
            Describe("aedenthorn.ResourceScan", "0.1.2", "ToggleScanningKey", "Toggle resource scanning", Gameplay, "Gameplay", enabled: "Enabled"),
            Describe("aedenthorn.ResourceScan", "0.1.2", "ToggleSpecificResourceKey", "Scan for the aimed-at resource", Gameplay, "Gameplay", enabled: "Enabled"),
            Describe("rodikh.planetcrafter.copybuilding", "1.0.0", "CopyBinding", "Copy the aimed-at building", Gameplay, "World view"),
            Describe(BindingPolicy.FreehandGuid, "1.0.1", BindingPolicy.FreehandHold, "Freehand placement key", BindingContext.Building,
                "While placing a building", restart: true),
            Describe(BindingPolicy.BeaconGuid, "1.4.0", "DismissKey", "Dismiss the death beacon", All, "While in the game", exact: true),
            Describe(Stack, "2.0.7", "MoveStackMouseButton", "Move the selected stack", Inventory, "Inventory slot", BindingFormat.StackMouse),
            Describe(Stack, "2.0.7", "MoveStackGamepadButton", "Move the selected stack", Inventory, "Inventory slot", BindingFormat.Gamepad),
            Describe(Stack, "2.0.7", "QuickTransferKeyboardKey", "Transfer or stack matching items", Gameplay | Inventory,
                "Container window or world view when nearby stacking is enabled", BindingFormat.Key),
            Describe(Stack, "2.0.7", "QuickTransferGamepadButton", "Transfer matching items", Inventory, "Container window", BindingFormat.Gamepad),
            Describe(Stack, "2.0.7", "QuickStackGamepadButton", "Stack items into nearby containers", Gameplay, "No window open", BindingFormat.Gamepad),
            Describe("deadinternet.planetcrafter.itemfinder", "1.1.0", "SearchKey", "Open item search", All, "While in the game", exact: true, enabled: "Enabled"),
            Describe("deadinternet.planetcrafter.itemfinder", "1.1.0", "ClearKey", "Clear item search results", All, "While in the game", exact: true, enabled: "Enabled"),
            Describe("deadinternet.planetcrafter.recycletrade", "1.0.0", "CycleKey", "Cycle recycling or trade action", Gameplay, "While aiming at a supported machine", enabled: "Enabled"),
            Describe("deadinternet.planetcrafter.machineoutputs", "1.0.0", "ToggleKey", "Toggle machine outputs display", All, "While in the game", exact: true, enabled: "Enabled"),
            Describe("com.rjohn.planetcrafter.basestoragesearch", "1.0.0", "ToggleWindowKey", "Open base storage search", All, "While in the game"),
            Describe("modconfmenu", "1.0.0", "Hotkey", "Open mod configuration", All, "While in the game"),
            Describe("local.planetcrafter.rovergears", BindingPolicy.RoverVersions, "Downshift", "Shift the rover down", BindingContext.Driving, "At the rover controls", enabled: "Enabled"),
            Describe("local.planetcrafter.rovergears", BindingPolicy.RoverVersions, "Upshift", "Shift the rover up", BindingContext.Driving, "At the rover controls", enabled: "Enabled"),
            Describe(Teleport, "1.1.1", "TeleportOpenKey", "Open the teleport tablet", All, "While using the teleport tablet"),
            Describe(Teleport, "1.1.1", "RechargeKey", "Recharge the teleport tablet", All, "While using the teleport tablet")
        };

        private static Rule Describe(string guid, string version, string option, string name, BindingContext areas, string context,
            BindingFormat format = BindingFormat.Auto, bool exact = false, string enabled = null, bool restart = false) =>
            new Rule
            {
                Guid = guid, Version = version, Option = option, Name = name, Areas = areas, Context = context,
                Format = format, Exact = exact, SwitchSection = "General", SwitchName = enabled, Restart = restart
            };

        internal static BindingRow[] Capture(bool stashGuardActive, bool chordGuardActive,
            bool descentGuardActive, Action<string> audit, LiveRepairBuild[] verifiedKit, out bool placementPairConfirmed,
            out BindingPolicy.FreehandInputEvidence freehand)
        {
            var rows = new List<BindingRow>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var placement = new BindingPolicy.BuildingPairEvidence();
            freehand = default;
            foreach (PluginInfo plugin in Chainloader.PluginInfos.Values.OrderBy(p => p.Metadata.GUID, StringComparer.Ordinal))
            {
                string guid = plugin.Metadata.GUID;
                bool reviewedBuildingSource = false;
                if (BindingPolicy.IsBuildingProvider(guid))
                {
                    string version = plugin.Metadata.Version.ToString();
                    reviewedBuildingSource = verifiedKit != null && verifiedKit.Any(build =>
                        build.guid == guid && build.version == version &&
                        BindingPolicy.ReviewedBuildingSource(guid, version, build.sha256));
                    placement.Add(guid, plugin.Instance, reviewedBuildingSource);
                    if (guid == BindingPolicy.FreehandGuid && plugin.Instance)
                        freehand.ComponentEnabled = plugin.Instance.isActiveAndEnabled;
                }
                if (!plugin.Instance) continue;
                try
                {
                    bool freehandObserved = reviewedBuildingSource && ReadBuildingBindings(plugin, rows, ids, audit, ref freehand);
                    foreach (var entry in plugin.Instance.Config)
                    {
                        if (freehandObserved && entry.Key.Section == "General" && entry.Key.Key == BindingPolicy.FreehandHold)
                            continue;
                        AddConfig(plugin, entry.Value, rows, ids);
                    }
                    if (plugin.Metadata.GUID == Teleport) ReadTeleport(plugin, rows, ids, audit);
                    if (plugin.Metadata.GUID == "local.planetcrafter.playersync" && plugin.Metadata.Version.ToString() == PlayerSyncPlugin.PluginVersion &&
                        plugin.Instance.Config.TryGetEntry<bool>("Reporting", "EnableErrorPopup", out var prompt) && prompt.Value)
                        AddFixed(plugin, "ErrorPointer", "Use the error prompt", "RightAlt", All,
                            "Hold while an error prompt is visible and the cursor is locked", rows, conditional: true);
                    if (plugin.Metadata.GUID == Stack && ReviewedStackingBindings(plugin))
                    {
                        AddFixed(plugin, "NoclipToggle", "Toggle noclip", "Ctrl+Shift+N", All, "While in the game", rows);
                        AddFixed(plugin, "NoclipDescendC", "Descend with C", "C", Gameplay,
                            "While noclip is enabled. Left Ctrl also descends.", rows, conditional: true);
                        AddFixed(plugin, "NoclipDescendCtrl", "Descend with Left Ctrl", "LeftCtrl", Gameplay,
                            "While noclip is enabled", rows, conditional: true);
                    }
                }
                catch (Exception error)
                {
                    audit?.Invoke("Binding inventory could not read " + plugin.Metadata.GUID + " (" + error.GetType().Name + ").");
                }
            }
            placementPairConfirmed = placement.Confirmed;
            if (placement.Unresolved)
                audit?.Invoke("Binding inventory could not verify the loaded ARCHITECT and Freehand Placement pair.");
            if (rows.Count > MaxRows) audit?.Invoke("Binding inventory exceeded its 256-row limit.");
            BindingRow[] snapshot = rows.OrderBy(row => row.Mod, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Section, StringComparer.Ordinal)
                .ThenBy(row => row.Option, StringComparer.Ordinal)
                .Take(MaxRows).ToArray();
            BindingPolicy.Resolve(snapshot, stashGuardActive, chordGuardActive, descentGuardActive);
            return snapshot;
        }

        // Read the current controls from the reviewed, running providers.
        // A config value can differ from the effective input action until restart.
        private static bool ReadBuildingBindings(PluginInfo plugin, List<BindingRow> rows,
            HashSet<string> ids, Action<string> audit, ref BindingPolicy.FreehandInputEvidence freehand)
        {
            string guid = plugin.Metadata.GUID;
            try
            {
                if (guid == BindingPolicy.ArchitectGuid)
                {
                    if (!ReadArchitect(plugin, rows, ids))
                        audit?.Invoke("ARCHITECT Structured Deployment has no readable live activation binding.");
                }
                else
                {
                    if (ReadFreehand(plugin, rows, ids, audit, ref freehand)) return true;
                    audit?.Invoke("Freehand Placement has no readable live input action.");
                }
            }
            catch (Exception error)
            {
                audit?.Invoke("Could not read live building controls for " + guid + " (" + error.GetType().Name + ").");
            }
            return false;
        }

        private static bool ReadArchitect(PluginInfo plugin, List<BindingRow> rows, HashSet<string> ids)
        {
            var assembly = plugin.Instance.GetType().Assembly;
            var aim = assembly.GetType("ARCHITECT.AIM", false);
            var actionType = assembly.GetType("ARCHITECT.ArchitectAction", false);
            var slotType = assembly.GetType("ARCHITECT.ControllerSlot", false);
            var bindingType = assembly.GetType("ARCHITECT.ActionBinding", false);
            if (actionType?.IsEnum != true || slotType?.IsEnum != true || bindingType == null)
                return false;
            var getBinding = aim?.GetMethod("GetBinding", BindingFlags.Public | BindingFlags.Static, null,
                new[] { actionType }, null);
            var keyboard = bindingType.GetProperty("KeyboardKey", BindingFlags.Public | BindingFlags.Instance);
            var controller = bindingType.GetProperty("ControllerBtn", BindingFlags.Public | BindingFlags.Instance);
            if (getBinding?.ReturnType != bindingType || keyboard?.PropertyType != typeof(KeyCode) ||
                controller?.PropertyType != slotType || !Enum.IsDefined(actionType, BindingPolicy.ArchitectActivate))
                return false;
            var binding = getBinding.Invoke(null, new[] { Enum.Parse(actionType, BindingPolicy.ArchitectActivate) });
            if (binding == null) return false;
            var key = keyboard.GetValue(binding) is KeyCode value ? value.ToString() : null;
            var button = controller.GetValue(binding)?.ToString();
            if (key == null || button == null) return false;
            Add("Keyboard", key, BindingFormat.Key);
            Add("Gamepad", button, BindingFormat.Gamepad);
            return true;

            void Add(string device, string raw, BindingFormat format)
            {
                string control = device == "Gamepad" ? "controller" : "keyboard";
                bool active = plugin.Instance.isActiveAndEnabled;
                AddObserved(plugin, "Structured Deployment", BindingPolicy.ArchitectActivate, device, raw, format,
                    "Toggle Structured Deployment", BindingPolicy.ArchitectRebind + " (" + control + ")",
                    active, active ? null : "ARCHITECT's Unity component is inactive. Shortcut activity could not be confirmed.", rows, ids);
            }
        }

        private static bool ReadFreehand(PluginInfo plugin, List<BindingRow> rows, HashSet<string> ids,
            Action<string> audit, ref BindingPolicy.FreehandInputEvidence evidence)
        {
            var type = plugin.Instance.GetType();
            if (type.FullName != "FreehandPlacement.Plugin") return false;
            var actionField = type.GetField("_holdAction", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            if (actionField?.FieldType != typeof(InputAction) || !(actionField.GetValue(null) is InputAction action))
                return false;
            // Inspect the public input-system getters dynamically so older
            // runtime contracts can report an omission without touching files.
            var typeOfAction = typeof(InputAction);
            if (typeOfAction.GetProperty("enabled")?.GetValue(action) is bool actionEnabled)
                evidence.ActionEnabled = actionEnabled;
            bool knownMode = plugin.Instance.Config.TryGetEntry<bool>("General", "ToggleMode", out var mode);
            bool toggle = knownMode && mode.Value;
            evidence.HandlerRegistered = knownMode ? FreehandPlacementHookRegistered(type, toggle) : null;
            if (evidence.ActionEnabled == null)
                audit?.Invoke("Binding inventory could not verify the Freehand Placement input action state.");
            if (evidence.HandlerRegistered != true)
                audit?.Invoke("Binding inventory could not verify the reviewed Freehand Placement hook.");
            if (!(typeOfAction.GetProperty("bindings")?.GetValue(action) is IEnumerable bindings))
                return false;
            string name = !knownMode ? "Freehand placement control" :
                toggle ? "Toggle freehand placement (grid snapping off)" : "Hold to turn off grid snapping";
            bool active = evidence.ShortcutActive;
            string inactiveReason = evidence.InactiveReason;
            int count = 0;
            foreach (var binding in bindings)
            {
                if (count >= 8) break;
                var bindingType = binding.GetType();
                if (bindingType.FullName != "UnityEngine.InputSystem.InputBinding" ||
                    bindingType.GetProperty("isComposite")?.GetValue(binding) is true ||
                    bindingType.GetProperty("isPartOfComposite")?.GetValue(binding) is true)
                    continue;
                var effectivePath = bindingType.GetProperty("effectivePath");
                if (effectivePath == null) continue;
                string raw = effectivePath.GetValue(binding) as string ?? "";
                // An empty effective path can disable a binding. Use the
                // original path only to identify the device for that row.
                string path = raw.Length != 0 ? raw : bindingType.GetProperty("path")?.GetValue(binding) as string;
                string device;
                if (path?.StartsWith("<Keyboard>/", StringComparison.OrdinalIgnoreCase) == true)
                    device = "Keyboard";
                else if (path?.StartsWith("<Gamepad>/", StringComparison.OrdinalIgnoreCase) == true)
                    device = "Gamepad";
                else
                    continue;
                string resolution = device == "Gamepad" ? BindingPolicy.ArchitectRebind + " (controller)" :
                    "Freehand Placement > General > HoldKey (restart the game), or " + BindingPolicy.ArchitectRebind + " (keyboard)";
                AddObserved(plugin, "General", BindingPolicy.FreehandHold, device, raw, BindingFormat.Auto, name,
                    resolution, active, inactiveReason, rows, ids);
                count++;
            }
            return count != 0;
        }

        // The reviewed build reads its static input action from Harmony patches.
        // Component activity alone does not establish whether those hooks run.
        private static bool? FreehandPlacementHookRegistered(Type pluginType, bool toggle)
        {
            const BindingFlags methods = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic;
            var arguments = toggle ? new[] { typeof(Group), typeof(WorldObject) } : Type.EmptyTypes;
            var postfixArguments = toggle ? new[] { typeof(PlayerBuilder), typeof(bool) } : new[] { typeof(bool).MakeByRefType() };
            var original = typeof(PlayerBuilder).GetMethod(toggle ? "SetNewGhost" : "GetIsGridSnappingActive",
                methods | BindingFlags.Instance, null, arguments, null);
            var handler = pluginType.GetMethod(toggle ? "SetNewGhost_Postfix" : "GetIsGridSnappingActive_Postfix",
                methods | BindingFlags.Static, null, postfixArguments, null);
            if (original?.ReturnType != typeof(bool) || handler?.ReturnType != typeof(void))
                return null;
            return Harmony.GetPatchInfo(original)?.Postfixes.Any(patch => patch.PatchMethod == handler) == true;
        }

        private static void AddObserved(PluginInfo plugin, string section, string option, string device, string raw,
            BindingFormat format, string name, string resolution, bool enabled, string inactiveReason,
            List<BindingRow> rows, HashSet<string> ids)
        {
            string guid = plugin.Metadata.GUID;
            string id = guid + "/" + section + "/" + option + "/" + device;
            string candidate = id;
            for (int i = 2; !ids.Add(candidate); i++)
                candidate = id + "/" + i;
            var input = BindingPolicy.Parse(raw, format, false);
            if (input.Unbound || input.Invalid) input.Device = device;
            if (input.Invalid && format == BindingFormat.Gamepad)
                input.Display = BindingPolicy.Limit(raw.Replace('_', ' '), 70);
            rows.Add(new BindingRow
            {
                Id = candidate, Guid = guid, Mod = guid == BindingPolicy.ArchitectGuid ? "ARCHITECT" : "Freehand Placement",
                Section = section, Option = option, Action = name,
                Input = input, Raw = input.Invalid ? "" : BindingPolicy.Limit(raw, 80),
                Areas = BindingContext.Building, Context = "While placing a building",
                Rebind = resolution, Verified = true, RuntimeObserved = true, Enabled = enabled, InactiveReason = inactiveReason
            });
        }

        private static void ReadTeleport(PluginInfo plugin, List<BindingRow> rows, HashSet<string> ids, Action<string> audit)
        {
            // This mod uses a separate ConfigFile instance. Read only the two live
            // entries and their declared section instead of reopening that file.
            if (plugin.Metadata.Version.ToString() != "1.1.1" ||
                plugin.Instance.GetType().FullName != "TeleportTabletMod.Plugin") return;
            ReadField("configTeleportKey", "TeleportOpenKey");
            ReadField("configReloadKey", "RechargeKey");

            void ReadField(string fieldName, string expectedKey)
            {
                var field = plugin.Instance.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
                if (field?.GetValue(plugin.Instance) is ConfigEntry<string> entry &&
                    entry.Definition.Section == "Keybindings" && entry.Definition.Key == expectedKey)
                    AddConfig(plugin, entry, rows, ids);
                else
                    audit?.Invoke("Binding inventory could not read the live Teleport Tablet setting " + expectedKey + ".");
            }
        }

        private static void AddRoverWheel(PluginInfo plugin, ConfigEntryBase entry, List<BindingRow> rows, HashSet<string> ids)
        {
            string mode = entry.BoxedValue.ToString();
            bool known = mode == "Normal" || mode == "Inverted" || mode == "Off";
            bool active = plugin.Instance.isActiveAndEnabled && mode != "Off" &&
                (!entry.ConfigFile.TryGetEntry<bool>("General", "Enabled", out var enabled) || enabled.Value);
            foreach (bool up in new[] { true, false })
            {
                string option = up ? "WheelUp" : "WheelDown";
                string raw = up ? "<Mouse>/scroll/up" : "<Mouse>/scroll/down";
                string id = plugin.Metadata.GUID + "/Controls/" + option;
                if (!ids.Add(id)) continue;
                rows.Add(new BindingRow {
                    Id = id, Guid = plugin.Metadata.GUID, Mod = "Rover Gears", Section = "Controls", Option = option,
                    Action = !known ? "Check wheel mode" : up != (mode == "Inverted") ? "Shift the rover up" : "Shift the rover down",
                    Input = BindingPolicy.Parse(raw, BindingFormat.Auto, false), Raw = raw,
                    Context = "At the rover controls, menus closed", Areas = BindingContext.Driving,
                    Verified = known, Enabled = active, Editable = true, Rebind = "Rover Gears · [Controls] MouseWheel"
                });
            }
        }

        private static bool ReviewedStackingBindings(PluginInfo plugin)
        {
            var version = plugin.Metadata.Version.ToString();
            return version == "2.0.7" || (plugin.Instance &&
                CollisionPolicy.ReviewedStacking208(version, plugin.Instance.GetType().Module.ModuleVersionId));
        }

        private static void AddConfig(PluginInfo plugin, ConfigEntryBase entry, List<BindingRow> rows, HashSet<string> ids)
        {
            string guid = plugin.Metadata.GUID;
            string option = entry.Definition.Key;
            string section = entry.Definition.Section;
            if (guid == "local.planetcrafter.rovergears" && plugin.Metadata.Version.ToString() == "1.2.0" &&
                section == "Controls" && option == "MouseWheel" && entry.SettingType.IsEnum)
            {
                AddRoverWheel(plugin, entry, rows, ids);
                return;
            }
            Rule rule = Rules.FirstOrDefault(candidate => candidate.Guid == guid && candidate.Option == option);
            bool verified = rule != null && (guid == Stack ? ReviewedStackingBindings(plugin) :
                BindingPolicy.MatchesVersion(rule.Version, plugin.Metadata.Version.ToString()));
            if (guid == BindingPolicy.FreehandGuid && option == BindingPolicy.FreehandHold)
                verified = false; // The saved value may not match the action built at startup.
            var type = entry.SettingType;
            if (type != typeof(Key) && type != typeof(KeyCode) && type != typeof(KeyboardShortcut) &&
                (type != typeof(string) || (rule == null && !BindingPolicy.NamedBinding(option, section)))) return;
            if (type == typeof(string) && IsSensitiveName(option)) return;

            var format = rule?.Format ?? BindingFormat.Auto;
            bool exact = rule?.Exact ?? false;
            string raw;
            switch (entry.BoxedValue)
            {
                case KeyboardShortcut shortcut:
                    raw = shortcut.Serialize();
                    format = BindingFormat.MainKeyFirst;
                    exact = true;
                    break;
                case Key key:
                    raw = key.ToString();
                    format = BindingFormat.Key;
                    break;
                case KeyCode keyCode:
                    raw = keyCode.ToString();
                    format = BindingFormat.Key;
                    break;
                default:
                    raw = entry.BoxedValue as string;
                    if (rule == null && option.IndexOf("Gamepad", StringComparison.OrdinalIgnoreCase) >= 0)
                        format = BindingFormat.Gamepad;
                    break;
            }

            string id = BindingPolicy.Limit(guid + "/" + section + "/" + option, 220);
            if (!ids.Add(id)) return;
            var chord = BindingPolicy.Parse(raw, format, exact);
            bool enabled = plugin.Instance.isActiveAndEnabled;
            if (verified && rule.SwitchName != null &&
                entry.ConfigFile.TryGetEntry<bool>(rule.SwitchSection, rule.SwitchName, out var enabledEntry))
                enabled &= enabledEntry.Value;
            if (verified && guid == Stack && option == "QuickStackGamepadButton" &&
                entry.ConfigFile.TryGetEntry<float>("Controls", "QuickStackNearbyRadius", out var radius))
                enabled &= radius.Value > 0f;
            string file = Path.GetFileName(entry.ConfigFile.ConfigFilePath);
            rows.Add(new BindingRow
            {
                Id = id, Guid = guid, Mod = BindingPolicy.Limit(plugin.Metadata.Name, 90),
                Section = BindingPolicy.Limit(section, 70), Option = BindingPolicy.Limit(option, 80),
                Action = rule?.Name ?? BindingPolicy.Limit(option, 80),
                Input = chord, Raw = chord.Invalid ? "" : BindingPolicy.Limit(raw, 80),
                Context = verified ? rule.Context : "Context needs review",
                Areas = verified ? rule.Areas : All, Verified = verified, Enabled = enabled, Editable = true,
                Rebind = BindingPolicy.Limit(file, 120) + " · [" + BindingPolicy.Limit(section, 70) + "] " +
                    BindingPolicy.Limit(option, 80) + (rule?.Restart == true ? " · takes effect after restart" : "")
            });
        }

        private static bool IsSensitiveName(string name)
        {
            return new[] { "api", "secret", "token", "password", "auth", "private", "license", "certificate", "credential", "webhook" }
                .Any(part => name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static void AddFixed(PluginInfo plugin, string option, string action, string raw, BindingContext areas,
            string context, List<BindingRow> rows, bool conditional = false)
        {
            rows.Add(new BindingRow
            {
                Id = plugin.Metadata.GUID + "/Built-in/" + option, Guid = plugin.Metadata.GUID, Mod = BindingPolicy.Limit(plugin.Metadata.Name, 90),
                Section = "Built-in", Option = option, Action = action, Input = BindingPolicy.Parse(raw, BindingFormat.Auto, false),
                Raw = raw, Context = context, Areas = areas, Verified = true, Enabled = plugin.Instance.isActiveAndEnabled,
                Conditional = conditional, Editable = false, Rebind = "Built into " + BindingPolicy.Limit(plugin.Metadata.Name, 90) + "."
            });
        }
    }
}
