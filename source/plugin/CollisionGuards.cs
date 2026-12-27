using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using SpaceCraft;
using Unity.Netcode;
using UnityEngine.InputSystem;

namespace PlanetCrafterPlayerSync
{
    internal sealed class CollisionGuards : IDisposable
    {
        private const string Owner = "local.planetcrafter.playersync.collisions";
        private const string StackingPatches = "PlanetCrafterInventoryStacking.InventoryPatches";
        private const string ArchitectGhostHelper = "ARCHITECT.StructuredDeployment.ReflectionHelper";
        private const string CfcPatches = "CraftFromContainers.BepInExPlugin+";
        private const string QuickStorePatch = "QuickStore.BepInExPlugin+PlayerInputDispatcher_Update_Patch";
        private const string QuickStashPatch = "QuickStashNearby.BepInExPlugin+PlayerInputDispatcher_Update_Patch";
        private const string StoragePatch = "StorageCustomization.BepInExPlugin+InventoryDisplayer_TrueRefreshContent_Patch";
        private const string Unavailable = "Inactive. Matching enabled mods and registered hooks are required.";
        private static readonly Type Groups = typeof(List<Group>);
        private static readonly Type Flags = typeof(List<bool>);
        private static CollisionGuards current;

        private readonly Harmony harmony = new Harmony(Owner);
        private readonly ManualLogSource log;
        private readonly MenuFontDiagnosticGuard menuFontGuard;
        private readonly StorageDisplayGuard storageDisplayGuard;
        private readonly DroneDeliveryGuard droneDeliveryGuard;
        private readonly EmptyInventoryGridGuard emptyInventoryGridGuard;
        private readonly int gameThread = Thread.CurrentThread.ManagedThreadId;
        private readonly ConfigEntry<bool> preferCraft, preferStash, preferGrid, preferChord, preferMiningKey;
        private readonly MethodInfo craftPrefix, stashPrefix, gridTranspiler, chordTranspiler, descentTranspiler;
        private readonly ConfigEntry<bool> preserveGuestCallbacks;
        private readonly MethodInfo guestQueuePrefix;
        private readonly ConfigEntry<bool> guardArchitectGhost, guardInventoryPrefetch;
        private readonly MethodInfo architectGhostPrefix, inventoryPrefetchPrefix;
        private readonly FieldInfo inventory = AccessTools.DeclaredField(typeof(InventoryDisplayer), "_inventory");
        private readonly HashSet<(MethodBase, MethodInfo)> owned = new HashSet<(MethodBase, MethodInfo)>();
        private readonly HashSet<MethodBase> rejected = new HashSet<MethodBase>();
        private readonly string[] states = new string[8];
        private readonly HashSet<string> audited = new HashSet<string>();
        private BaseUnityPlugin cfc, craftStack, stack, store, stash, storage, beacon, autoMine;
        private ConfigEntry<bool> cfcOn, remoteCraft, storeOn, stashOn, storageOn, autoMineOn;
        private ConfigEntry<Key> storeKey, stashKey, manualMiningKey, toggleMiningKey;
        private ConfigEntry<float> iconScale;
        private ConfigEntry<string> transferKey;
        private ConfigEntry<KeyboardShortcut> dismissKey;
        private MethodInfo cfcContains, cfcRemove, storeUpdate, iterator;
        private MethodInfo transferInput, checkedBeaconUpdate, noclipMovement;
        private FieldInfo gridScale, displayerField;
        private FieldInfo transferField, noclipFlag;
        private bool craftVerified, stashVerified, gridVerified, gridRewritten;
        private bool chordVerified, chordRewritten, beaconVerified, chordInputFailed;
        private bool descentVerified, descentRewritten;
        private long craftChecks, craftRemovals, stashSuppressed, gridReads, chordSuppressed, descentSuppressed, descentChecks;
        private BaseUnityPlugin guestQueueStack;
        private MethodInfo guestQueueWatchdog;
        private FieldInfo guestQueueField, inventoryHandlerInstance;
        private bool guestQueueVerified, guestQueueOverdueReported;
        private NetworkManager guestQueueManager;
        private InventoriesHandler guestQueueHandler;
        private float guestQueueNonemptySince;
        private long guestQueueChecks, guestQueueProtected, guestQueueOverdue, guestQueueInspectionFailures;
        private int guestQueuePeak;
        private string guestQueueError;
        private BaseUnityPlugin architect, prefetchStack;
        private MethodInfo architectGhostLookup, inventoryPrefetch;
        private Func<PlayerBuilder, bool> hasLiveGhost;
        private bool architectGhostVerified, inventoryPrefetchVerified;
        private long architectGhostChecks, architectBuilderUnavailable, architectGhostUnavailable;
        private long inventoryPrefetchChecks, inventoryManagerUnavailable, inventoryPlayerUnavailable;
        private readonly bool[] livePermitted = new bool[LiveRepairCatalog.KindCount];
        private readonly long[] liveFaults = new long[LiveRepairCatalog.KindCount];
        private float nextProbe, nextSummary;
        private string lastSummary;

        internal CollisionGuards(ConfigFile config, ManualLogSource log)
        {
            this.log = log;
            menuFontGuard = new MenuFontDiagnosticGuard(config, log);
            const string section = "Collision guards";
            preferCraft = config.Bind(section, "PreferInventoryStackingCraft", true,
                "When both supported remote crafting mods are enabled, prefer Inventory Stacking for ingredient checks and removal.");
            preferStash = config.Bind(section, "PreferQuickStashHotkey", true,
                "Give the shared Quick Store and Quick Stash Nearby hotkey to Quick Stash Nearby.");
            preferGrid = config.Bind(section, "PreserveSmallGridLayout", true,
                "Keep Inventory Stacking's default icon sizing for inventories up to 35 slots while retaining scrolling and capacity.");
            preferChord = config.Bind(section, "PreferDeathBeaconChord", true,
                "Reserve Death Beacon's matching modifier shortcut from Inventory Stacking's plain transfer key.");
            preferMiningKey = config.Bind(section, "PreferAutoMineManualC", true,
                "Give C to Auto Mine manual scan when both mods use it. Left Control remains available for noclip descent.");
            preserveGuestCallbacks = config.Bind(section, "PreserveGuestInventoryCallbacks", true,
                "Keep pending inventory callbacks when playing as a multiplayer guest with Inventory Stacking 2.0.7 or 2.0.8.");
            guardArchitectGhost = config.Bind(section, "GuardArchitectGhostLifetime", true,
                "Let ARCHITECT 1.6.2 treat destroyed building previews as absent after cancelling.");
            guardInventoryPrefetch = config.Bind(section, "GuardInventoryPrefetchLifetime", true,
                "Skip an Inventory Stacking 2.0.7 or 2.0.8 remote crafting cache refresh while there is no live local player.");
            craftPrefix = Hook(nameof(CraftPrefix));
            stashPrefix = Hook(nameof(StashPrefix));
            gridTranspiler = Hook(nameof(GridTranspiler));
            chordTranspiler = Hook(nameof(ChordTranspiler));
            descentTranspiler = Hook(nameof(DescentTranspiler));
            guestQueuePrefix = Hook(nameof(GuestQueuePrefix));
            architectGhostPrefix = Hook(nameof(ArchitectGhostPrefix));
            inventoryPrefetchPrefix = Hook(nameof(InventoryPrefetchPrefix));
            storageDisplayGuard = new StorageDisplayGuard(config, log, Owner, gridTranspiler);
            droneDeliveryGuard = new DroneDeliveryGuard(config, log);
            emptyInventoryGridGuard = new EmptyInventoryGridGuard(config, log);
            current = this;
        }

        internal void Tick(float now)
        {
            if (now >= nextProbe)
            {
                nextProbe = now + 2f;
                Probe("Craft", () => craftVerified = false, ProbeCraft);
                Probe("Stash", () => stashVerified = false, ProbeStash);
                Probe("Grid", () => gridVerified = false, ProbeGrid);
                Probe("Modifier shortcut", () => chordVerified = false, ProbeChord);
                if (guestQueueError != null)
                {
                    Audit("Guest inventory callback inspection failed. The watchdog ran as usual (" + guestQueueError + ").");
                    guestQueueError = null;
                }
                if (guestQueueOverdue > 0)
                    Audit("Guest watchdog checks found callbacks pending for at least 10 seconds. Pending callbacks remain available for host replies.");
                for (int i = 0; i < states.Length; i++)
                {
                    string state = Decision(i);
                    if (state == states[i])
                        continue;
                    states[i] = state;
                    log.LogInfo($"Collision guard {Title(i)}. {state}");
                }
            }
            if (now >= nextSummary)
            {
                nextSummary = now + 15f;
                string summary = Counts();
                if (lastSummary != summary)
                {
                    lastSummary = summary;
                    log.LogInfo("Collision guard interventions. " + summary);
                }
                if (ResearchMode.Observing)
                {
                    ResearchMode.Record("guard", "craft-check", a: craftChecks);
                    ResearchMode.Record("guard", "craft-removal", a: craftRemovals);
                    ResearchMode.Record("guard", "stash-suppressed", a: stashSuppressed);
                    ResearchMode.Record("guard", "grid-read", a: gridReads);
                    ResearchMode.Record("guard", "chord-suppressed", a: chordSuppressed);
                    ResearchMode.Record("guard", "descent-suppressed", a: descentSuppressed);
                    ResearchMode.Record("guard", "guest-callbacks", a: guestQueueProtected, b: guestQueuePeak, c: guestQueueOverdue);
                    ResearchMode.Record("guard", "guest-callback-inspection-failures", a: guestQueueInspectionFailures);
                    ResearchMode.Record("guard", "architect-ghost", a: architectGhostChecks,
                        b: architectBuilderUnavailable, c: architectGhostUnavailable);
                    ResearchMode.Record("guard", "inventory-prefetch", a: inventoryPrefetchChecks,
                        b: inventoryManagerUnavailable, c: inventoryPlayerUnavailable);
                    var display = storageDisplayGuard.Metrics;
                    ResearchMode.Record("guard", "storage-display", a: display.Checks,
                        b: display.Interventions, c: display.Faults);
                    var geometry = storageDisplayGuard.GeometryMetrics;
                    ResearchMode.Record("guard", "storage-display-geometry", a: geometry.Detached,
                        b: geometry.UndefinedScale, c: geometry.Unavailable);
                    var delivery = droneDeliveryGuard.Metrics;
                    ResearchMode.Record("guard", "drone-delivery-health", a: delivery.Checks,
                        b: delivery.Interventions, c: droneDeliveryGuard.Unresolved);
                    var emptyGrid = emptyInventoryGridGuard.Metrics;
                    ResearchMode.Record("guard", "inventory-empty-grid", a: emptyGrid.Checks,
                        b: emptyGrid.Interventions, c: emptyGrid.Faults);
                }
            }
        }

        private void Probe(string name, Action reset, Action probe)
        {
            reset();
            try { probe(); }
            catch (Exception error) { Audit(name + " guard left inactive (" + error.GetType().Name + ")."); }
        }

        internal bool RepairPreference(LiveRepairKind kind)
        {
            switch (kind)
            {
                case LiveRepairKind.GuestCallback: return preserveGuestCallbacks.Value;
                case LiveRepairKind.ArchitectGhost: return guardArchitectGhost.Value;
                case LiveRepairKind.InventoryPrefetch: return guardInventoryPrefetch.Value;
                case LiveRepairKind.MenuFontDiagnostic: return menuFontGuard.Preference;
                case LiveRepairKind.StorageDisplay: return storageDisplayGuard.Preference;
                case LiveRepairKind.DroneDelivery: return droneDeliveryGuard.Preference;
                case LiveRepairKind.EmptyGrid: return emptyInventoryGridGuard.Preference;
                default: return preferMiningKey.Value;
            }
        }

        internal bool RepairPermitted(LiveRepairKind kind)
        {
            if (Thread.CurrentThread.ManagedThreadId == gameThread)
                return livePermitted[(int)kind] && RepairPreference(kind);
            Interlocked.Increment(ref liveFaults[(int)kind]);
            return false;
        }

        internal bool CanWithdrawRepair(LiveRepairKind kind)
        {
            if (kind != LiveRepairKind.GuestCallback)
                return true;
            try
            {
                var manager = NetworkManager.Singleton;
                if (!manager || !CollisionPolicy.RemoteInventoryGuest(manager.IsListening, manager.IsClient,
                    manager.IsConnectedClient, manager.IsServer, manager.ShutdownInProgress))
                    return true;
                int? pending = inventoryHandlerInstance?.GetValue(null) is InventoriesHandler handler && handler &&
                    guestQueueField?.GetValue(handler) is Queue<Action<bool>> queue ? queue.Count : (int?)null;
                return CollisionPolicy.SafeGuestWatchdogRestore(true, pending);
            }
            catch (Exception error)
            {
                RepairFault(kind, error);
                return false;
            }
        }

        internal (long Checks, long Interventions, long Faults) RepairMetrics(LiveRepairKind kind)
        {
            switch (kind)
            {
                case LiveRepairKind.GuestCallback:
                    return (guestQueueChecks, guestQueueProtected, Interlocked.Read(ref liveFaults[(int)kind]));
                case LiveRepairKind.ArchitectGhost:
                    return (architectGhostChecks, architectBuilderUnavailable + architectGhostUnavailable,
                        Interlocked.Read(ref liveFaults[(int)kind]));
                case LiveRepairKind.InventoryPrefetch:
                    return (inventoryPrefetchChecks, inventoryManagerUnavailable + inventoryPlayerUnavailable,
                        Interlocked.Read(ref liveFaults[(int)kind]));
                case LiveRepairKind.MenuFontDiagnostic:
                    return menuFontGuard.Metrics;
                case LiveRepairKind.StorageDisplay:
                    return storageDisplayGuard.Metrics;
                case LiveRepairKind.DroneDelivery:
                    return droneDeliveryGuard.Metrics;
                case LiveRepairKind.EmptyGrid:
                    return emptyInventoryGridGuard.Metrics;
                default:
                    return (descentChecks, descentSuppressed, Interlocked.Read(ref liveFaults[(int)kind]));
            }
        }

        // The gate is closed before changing the hook. If scoped removal
        // fails, the remaining hook can only pass through to the original.
        internal string ReconcileRepair(LiveRepairKind kind, bool allow)
        {
            if (kind == LiveRepairKind.MenuFontDiagnostic)
                return menuFontGuard.Reconcile(allow);
            if (kind == LiveRepairKind.StorageDisplay)
                return storageDisplayGuard.Reconcile(allow);
            if (kind == LiveRepairKind.DroneDelivery)
                return droneDeliveryGuard.Reconcile(allow);
            if (kind == LiveRepairKind.EmptyGrid)
                return emptyInventoryGridGuard.Reconcile(allow);
            int index = (int)kind;
            livePermitted[index] = false;
            if (!allow)
                return WithdrawRepair(kind);
            try
            {
                bool verified;
                switch (kind)
                {
                    case LiveRepairKind.GuestCallback:
                        guestQueueVerified = false;
                        ProbeGuestQueue();
                        verified = guestQueueVerified;
                        break;
                    case LiveRepairKind.ArchitectGhost:
                        architectGhostVerified = false;
                        ProbeArchitectGhost();
                        verified = architectGhostVerified;
                        break;
                    case LiveRepairKind.InventoryPrefetch:
                        inventoryPrefetchVerified = false;
                        ProbeInventoryPrefetch();
                        verified = inventoryPrefetchVerified;
                        break;
                    default:
                        descentVerified = false;
                        ProbeDescent();
                        if (!MiningKeyConflict())
                            return WithdrawRepair(kind) ?? "condition-inactive";
                        verified = descentVerified;
                        break;
                }
                var installed = RepairHook(kind);
                if (!verified || !owned.Contains((installed.Original, installed.Hook)) ||
                    !Registered(installed.Original, installed.Hook, installed.Type))
                    return WithdrawRepair(kind) ?? "probe-failed";
                if (WithdrawRepair(kind, installed.Original) != null)
                {
                    WithdrawRepair(kind);
                    return "hook-failed";
                }
                livePermitted[index] = true;
                return null;
            }
            catch (Exception error)
            {
                Audit("Live repair hook could not be verified (" + error.GetType().Name + ").");
                WithdrawRepair(kind);
                return "hook-failed";
            }
        }

        private string WithdrawRepair(LiveRepairKind kind, MethodInfo retained = null)
        {
            var hook = RepairHook(kind).Hook;
            bool removed = true;
            foreach (var patch in owned.ToArray())
                if (patch.Item2 == hook && patch.Item1 != retained)
                    removed &= Unpatch(patch.Item1, patch.Item2);
            return removed ? null : "hook-failed";
        }

        private (MethodInfo Original, MethodInfo Hook, HarmonyPatchType Type) RepairHook(LiveRepairKind kind)
        {
            switch (kind)
            {
                case LiveRepairKind.GuestCallback:
                    return (guestQueueWatchdog, guestQueuePrefix, HarmonyPatchType.Prefix);
                case LiveRepairKind.ArchitectGhost:
                    return (architectGhostLookup, architectGhostPrefix, HarmonyPatchType.Prefix);
                case LiveRepairKind.InventoryPrefetch:
                    return (inventoryPrefetch, inventoryPrefetchPrefix, HarmonyPatchType.Prefix);
                default:
                    return (noclipMovement, descentTranspiler, HarmonyPatchType.Transpiler);
            }
        }

        private void RepairFault(LiveRepairKind kind, Exception error)
        {
            livePermitted[(int)kind] = false;
            Interlocked.Increment(ref liveFaults[(int)kind]);
            if (kind == LiveRepairKind.GuestCallback)
                guestQueueError = error.GetType().Name;
        }

        private void ProbeCraft()
        {
            cfc = Plugin("aedenthorn.CraftFromContainers", "0.7.2");
            stack = StackingProvider();
            craftStack = stack;
            if (!Option(cfc, "General", "Enabled", out cfcOn) ||
                !Option(craftStack, "RemoteCraft", "RemoteCraftEnabled", out remoteCraft))
                return;
            var inventoryContains = Method(typeof(Inventory), "ItemsContainsStatus", Flags, Groups);
            var inventoryRemove = Method(typeof(Inventory), "RemoveItems", typeof(List<WorldObject>), Groups);
            var handlerRemove = Method(typeof(InventoriesHandler), "RemoveItemsFromInventory", typeof(void),
                Groups, typeof(Inventory), typeof(bool), typeof(bool), typeof(Action<bool>));
            cfcContains = Method(TypeIn(cfc, CfcPatches + "Inventory_ContainsItems_Patch"), "Postfix",
                typeof(void), typeof(Inventory), Flags, Groups);
            cfcRemove = Method(TypeIn(cfc, CfcPatches + "Inventory_RemoveItems_Patch"), "Prefix",
                typeof(void), typeof(Inventory), Groups);
            var stackPatches = TypeIn(craftStack, StackingPatches);
            var stackContains = Method(stackPatches, "Postfix_ItemsContainsStatus", typeof(void),
                typeof(Inventory), Groups, Flags.MakeByRefType());
            var stackRemove = Method(stackPatches, "Prefix_RemoveItemsFromInventory", typeof(bool),
                Groups.MakeByRefType(), typeof(Inventory), typeof(bool), typeof(bool), typeof(Action<bool>));
            if (!Registered(inventoryContains, cfcContains, HarmonyPatchType.Postfix) ||
                !Registered(inventoryRemove, cfcRemove, HarmonyPatchType.Prefix) ||
                !Registered(inventoryContains, stackContains, HarmonyPatchType.Postfix) ||
                !Registered(handlerRemove, stackRemove, HarmonyPatchType.Prefix))
            {
                Audit("Crafting guard inactive. Both supported providers must register their expected ingredient hooks.");
                return;
            }
            if (rejected.Contains(cfcContains) || rejected.Contains(cfcRemove))
                return;
            try
            {
                Install(cfcContains, craftPrefix, HarmonyPatchType.Prefix);
                Install(cfcRemove, craftPrefix, HarmonyPatchType.Prefix);
                craftVerified = true;
            }
            catch
            {
                rejected.Add(cfcContains);
                rejected.Add(cfcRemove);
                Unpatch(cfcContains, craftPrefix);
                Unpatch(cfcRemove, craftPrefix);
                throw;
            }
        }

        private void ProbeStash()
        {
            store = Plugin("aedenthorn.QuickStore", "0.7.3");
            stash = Plugin("magicdasao.quickstashnearby", "1.0.0");
            if (!Option(store, "General", "Enabled", out storeOn) ||
                !Option(stash, "General", "Enabled", out stashOn) ||
                !Option(store, "Options", "StoreItemsKey", out storeKey) ||
                !Option(stash, "Options", "StoreItemsKey", out stashKey))
                return;
            var update = Method(typeof(PlayerInputDispatcher), "Update", typeof(void));
            storeUpdate = Method(TypeIn(store, QuickStorePatch), "Postfix", typeof(void));
            var stashUpdate = Method(TypeIn(stash, QuickStashPatch), "Postfix", typeof(void));
            if (!Registered(update, storeUpdate, HarmonyPatchType.Postfix) ||
                !Registered(update, stashUpdate, HarmonyPatchType.Postfix))
            {
                Audit("Stash hotkey guard inactive. Both supported hotkey callbacks must be registered.");
                return;
            }
            if (rejected.Contains(storeUpdate))
                return;
            Install(storeUpdate, stashPrefix, HarmonyPatchType.Prefix);
            stashVerified = true;
        }

        private void ProbeGrid()
        {
            storage = Plugin("aedenthorn.StorageCustomization", "0.7.2");
            if (!Option(storage, "General", "Enabled", out storageOn) ||
                !Option(storage, "Options", "IconScale", out iconScale) ||
                inventory?.FieldType != typeof(Inventory) || !stack)
                return;
            var refresh = Method(typeof(InventoryDisplayer), "TrueRefreshContent", typeof(void));
            var stackPatches = TypeIn(stack, StackingPatches);
            var prefix = Method(stackPatches, "Prefix_TrueRefreshContent", typeof(void), typeof(InventoryDisplayer));
            var postfix = Method(stackPatches, "Postfix_TrueRefreshContent", typeof(void), typeof(InventoryDisplayer));
            var display = TypeIn(storage, StoragePatch);
            var storagePost = Method(display, "Postfix", typeof(void), typeof(InventoryDisplayer));
            if (!Registered(refresh, prefix, HarmonyPatchType.Prefix) ||
                !Registered(refresh, postfix, HarmonyPatchType.Postfix) ||
                !Registered(refresh, storagePost, HarmonyPatchType.Postfix))
            {
                Audit("Inventory layout guard inactive. Both supported display patches must be registered.");
                return;
            }
            var stateMachine = display.GetNestedType("<WaitAndFixDisplay>d__1", BindingFlags.NonPublic);
            iterator = Method(stateMachine, "MoveNext", typeof(bool));
            displayerField = stateMachine?.GetField("displayer", BindingFlags.Public | BindingFlags.Instance);
            gridScale = TypeIn(storage, "StorageCustomization.BepInExPlugin")?.GetField("iconScale",
                BindingFlags.Public | BindingFlags.Static);
            if (iterator == null || iterator.IsStatic || displayerField?.FieldType != typeof(InventoryDisplayer) ||
                gridScale?.FieldType != typeof(ConfigEntry<float>) || !ReferenceEquals(gridScale.GetValue(null), iconScale))
            {
                Audit("Inventory layout guard inactive. The display iterator signature differs.");
                return;
            }
            if (rejected.Contains(iterator))
                return;
            if (!Registered(iterator, gridTranspiler, HarmonyPatchType.Transpiler))
            {
                gridRewritten = false;
                Install(iterator, gridTranspiler, HarmonyPatchType.Transpiler);
            }
            gridVerified = gridRewritten;
            if (!gridVerified)
            {
                rejected.Add(iterator);
                Unpatch(iterator, gridTranspiler);
            }
        }

        private bool CraftActive() => CollisionPolicy.Craft(preferCraft.Value, craftVerified,
            Active(cfc) && cfcOn?.Value == true, Active(craftStack), remoteCraft?.Value == true);

        private bool StashActive() => CollisionPolicy.Stash(preferStash.Value, stashVerified,
            Active(store) && storeOn?.Value == true, Active(stash) && stashOn?.Value == true,
            (int)(storeKey?.Value ?? Key.None), (int)(stashKey?.Value ?? Key.None));

        private bool GridActive() => preferGrid.Value && gridVerified && gridRewritten &&
            Active(stack) && Active(storage) && storageOn?.Value == true && iconScale?.Value != 1f;

        internal bool HasStashGuard => StashActive();
        internal bool HasActiveChordGuard => !chordInputFailed && ChordMatches();
        internal bool HasNoclipDescentGuardConfigured => DescentMatches();
        internal bool HasNoclipDescentGuard
        {
            get
            {
                try { return DescentMatches() && noclipFlag.GetValue(null) is true; }
                catch (Exception error)
                {
                    Audit("Could not confirm noclip descent ownership (" + error.GetType().Name + ").");
                    return false;
                }
            }
        }

        private bool ChordMatches() => preferChord.Value && chordVerified && chordRewritten &&
            Active(stack) && Active(beacon) && transferKey != null && dismissKey != null &&
            ShortcutGuard.Match(transferKey.Value, dismissKey.Value);

        private void ProbeChord()
        {
            beacon = Plugin("com.meatsack.planetcrafter.deathbeacon", "1.4.0");
            if (!Option(stack, "Controls", "QuickTransferKeyboardKey", out transferKey) ||
                !Option(beacon, "General", "DismissKey", out dismissKey))
                return;

            const BindingFlags staticFields = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var beaconType = TypeIn(beacon, "DeathBeaconMod.DeathBeaconPlugin");
            var update = Method(beaconType, "Update", typeof(void));
            var winnerField = beaconType?.GetField("DismissKey", staticFields);
            if (update == null || winnerField?.FieldType != typeof(ConfigEntry<KeyboardShortcut>) ||
                !ReferenceEquals(winnerField.GetValue(null), dismissKey))
            {
                Audit("Modifier shortcut guard inactive. Death Beacon's input binding did not match.");
                return;
            }
            if (checkedBeaconUpdate != update)
            {
                checkedBeaconUpdate = update;
                beaconVerified = ShortcutGuard.ValidWinner(update, winnerField);
                chordInputFailed = false;
            }
            if (!beaconVerified)
            {
                Audit("Modifier shortcut guard inactive. The Death Beacon Update method differs.");
                return;
            }

            transferInput = Method(TypeIn(stack, StackingPatches), "CheckQuickTransferInput", typeof(void));
            transferField = TypeIn(stack, "PlanetCrafterInventoryStacking.Plugin")?.GetField("QuickTransferKeyboardKey", staticFields);
            if (transferInput == null || !transferInput.IsStatic || transferInput.GetMethodBody()?.GetILAsByteArray().Length != 881 ||
                transferField?.FieldType != typeof(ConfigEntry<string>) || !ReferenceEquals(transferField.GetValue(null), transferKey))
            {
                Audit("Modifier shortcut guard inactive. Inventory Stacking's keyboard transfer method differs.");
                return;
            }
            if (rejected.Contains(transferInput))
                return;
            if (!Registered(transferInput, chordTranspiler, HarmonyPatchType.Transpiler))
            {
                chordRewritten = false;
                Install(transferInput, chordTranspiler, HarmonyPatchType.Transpiler);
            }
            chordVerified = chordRewritten;
            if (!chordVerified)
            {
                rejected.Add(transferInput);
                Unpatch(transferInput, chordTranspiler);
            }
        }

        private static IEnumerable<CodeInstruction> ChordTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = instructions.ToList();
            var guard = current;
            if (guard == null || guard.transferInput != original)
                return code;
            guard.chordRewritten = ShortcutGuard.Rewrite(code, guard.transferField, Hook(nameof(FilterPressed)));
            if (!guard.chordRewritten)
                guard.Audit("Modifier shortcut guard inactive. The keyboard press branch could not be verified.");
            return code;
        }

        private static bool FilterPressed(bool pressed)
        {
            var guard = current;
            if (!pressed || guard == null)
                return pressed;
            try
            {
                if (!guard.ChordMatches())
                    return pressed;
                bool claim = guard.dismissKey.Value.IsDown();
                guard.chordInputFailed = false;
                if (claim)
                    guard.chordSuppressed++;
                return !claim;
            }
            catch (Exception error)
            {
                guard.chordInputFailed = true;
                guard.Audit("The modifier shortcut could not be confirmed. Inventory Stacking input left unchanged (" + error.GetType().Name + ").");
                return pressed;
            }
        }

        private bool MiningKeyConflict() => Active(stack) && Active(autoMine) && autoMineOn?.Value == true &&
            manualMiningKey?.Value == Key.C && toggleMiningKey?.Value != Key.C;

        private bool DescentMatches() => RepairPermitted(LiveRepairKind.ManualMiningKey) &&
            descentVerified && descentRewritten && MiningKeyConflict();

        private void ProbeDescent()
        {
            stack = StackingProvider();
            autoMine = Plugin("aedenthorn.AutoMine", "0.8.6");
            if (!stack || !Option(autoMine, "General", "Enabled", out autoMineOn) ||
                !Option(autoMine, "Options", "ManualCheckKey", out manualMiningKey) ||
                !Option(autoMine, "Options", "IntervalCheckEnableKey", out toggleMiningKey))
                return;
            if (!MiningKeyConflict())
                return;
            var stackPatches = TypeIn(stack, StackingPatches);
            noclipMovement = Method(stackPatches, "Prefix_NoclipMovement", typeof(bool), typeof(PlayerMovable));
            noclipFlag = AccessTools.DeclaredField(stackPatches, "_noclip");
            var movement = Method(typeof(PlayerMovable), "UpdatePlayerMovement", typeof(void));
            var dispatcher = Method(typeof(PlayerInputDispatcher), "Update", typeof(void));
            var minePatch = Method(TypeIn(autoMine, "AutoMine.BepInExPlugin+PlayerInputDispatcher_Update_Patch"),
                "Postfix", typeof(void));
            const BindingFlags fields = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var mineType = TypeIn(autoMine, "AutoMine.BepInExPlugin");
            var boundManual = mineType?.GetField("checkKey", fields);
            var boundToggle = mineType?.GetField("checkToggleKey", fields);
            if (noclipMovement == null || !noclipMovement.IsStatic || noclipMovement.GetMethodBody()?.GetILAsByteArray().Length != 564 ||
                noclipFlag?.FieldType != typeof(bool) || !noclipFlag.IsStatic ||
                minePatch?.GetMethodBody()?.GetILAsByteArray().Length != 736 ||
                !ReferenceEquals(boundManual?.GetValue(null), manualMiningKey) ||
                !ReferenceEquals(boundToggle?.GetValue(null), toggleMiningKey) ||
                !Registered(movement, noclipMovement, HarmonyPatchType.Prefix) ||
                !Registered(dispatcher, minePatch, HarmonyPatchType.Postfix))
            {
                Audit("Noclip descent guard inactive. The expected movement and manual mining hooks must be registered.");
                return;
            }
            if (rejected.Contains(noclipMovement))
                return;
            if (!Registered(noclipMovement, descentTranspiler, HarmonyPatchType.Transpiler))
            {
                descentRewritten = false;
                Install(noclipMovement, descentTranspiler, HarmonyPatchType.Transpiler);
            }
            descentVerified = descentRewritten;
            if (!descentVerified)
            {
                rejected.Add(noclipMovement);
                Unpatch(noclipMovement, descentTranspiler);
            }
        }

        private static IEnumerable<CodeInstruction> DescentTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = instructions.ToList();
            var guard = current;
            if (guard == null || guard.noclipMovement != original)
                return code;
            guard.descentRewritten = DescentGuard.Rewrite(code, Hook(nameof(FilterDescent)));
            if (!guard.descentRewritten)
                guard.Audit("Noclip descent guard inactive. The exact C fallback read could not be verified.");
            return code;
        }

        private static bool FilterDescent(bool pressed)
        {
            var guard = current;
            // Only the noclip branch can reach this read. Normal movement, the
            // noclip toggle, Left Control and Auto Mine's callback are untouched.
            if (!pressed || guard == null)
                return pressed;
            try
            {
                if (!guard.DescentMatches())
                    return pressed;
                guard.descentChecks++;
                guard.descentSuppressed++;
                return false;
            }
            catch (Exception error)
            {
                guard.RepairFault(LiveRepairKind.ManualMiningKey, error);
                return pressed;
            }
        }

        private void ProbeGuestQueue()
        {
            var provider = StackingProvider();
            if (!provider)
                return;
            var patches = TypeIn(provider, StackingPatches);
            var watchdog = Method(patches, "CheckInventoryQueueWatchdog", typeof(void));
            if (watchdog == null)
            {
                Audit("Guest inventory callback guard inactive. The Inventory Stacking watchdog was not found.");
                return;
            }
            if (rejected.Contains(watchdog))
                return;
            if (guestQueueWatchdog != watchdog)
            {
                rejected.Add(watchdog);
                var queue = AccessTools.DeclaredField(typeof(InventoriesHandler), "_callbackAddOrRemoveQueue");
                var handler = AccessTools.DeclaredField(typeof(InventoriesHandler), "Instance");
                if (!VerifyGuestQueueWatchdog(patches, watchdog, queue, handler))
                {
                    Audit("Guest inventory callback guard inactive. The Inventory Stacking watchdog or game queue differs.");
                    return;
                }
                guestQueueField = queue;
                inventoryHandlerInstance = handler;
                guestQueueWatchdog = watchdog;
                rejected.Remove(watchdog);
            }
            Install(watchdog, guestQueuePrefix, HarmonyPatchType.Prefix);
            guestQueueStack = provider;
            guestQueueVerified = true;
        }

        private static bool VerifyGuestQueueWatchdog(Type patches, MethodInfo watchdog, FieldInfo queue, FieldInfo handler)
        {
            var queueType = typeof(Queue<Action<bool>>);
            var providerQueue = AccessTools.DeclaredField(patches, "FiCallbackAddOrRemoveQueue");
            var timer = AccessTools.DeclaredField(patches, "_secondsSinceQueueEmpty");
            var refresh = Method(patches, "RefreshCurrentlyOpenInventoryDisplay", typeof(void));
            int size = watchdog.GetMethodBody()?.GetILAsByteArray()?.Length ?? 0;
            if (!watchdog.IsPrivate || !watchdog.IsStatic || !CollisionPolicy.ReviewedInventoryGuardModule(watchdog.Module.ModuleVersionId) ||
                size != CollisionPolicy.ReviewedInventoryWatchdogSize ||
                queue?.FieldType != queueType || queue.IsStatic ||
                handler?.FieldType != typeof(InventoriesHandler) || !handler.IsStatic ||
                providerQueue?.FieldType != typeof(FieldInfo) || !providerQueue.IsStatic ||
                !Equals(providerQueue.GetValue(null), queue) ||
                timer?.FieldType != typeof(float) || !timer.IsStatic || refresh == null || !refresh.IsStatic)
                return false;

            var code = PatchProcessor.GetOriginalInstructions(watchdog);
            var count = queueType.GetProperty(nameof(Queue<Action<bool>>.Count)).GetGetMethod();
            var clear = queueType.GetMethod(nameof(Queue<Action<bool>>.Clear), Type.EmptyTypes);
            return CollisionPolicy.ReviewedInventoryWatchdog(size,
                code.Count(i => i.opcode == OpCodes.Ldsfld && Equals(i.operand, providerQueue)),
                code.Count(i => i.Calls(count)), code.Count(i => i.Calls(clear)), code.Count(i => i.Calls(refresh)));
        }

        private static bool GuestQueuePrefix(MethodBase __originalMethod)
        {
            var guard = current;
            if (guard == null || __originalMethod != guard.guestQueueWatchdog)
                return true;

            try
            {
                bool prefer = guard.RepairPermitted(LiveRepairKind.GuestCallback);
                bool ready = prefer && guard.guestQueueVerified && Active(guard.guestQueueStack);
                if (prefer && ready)
                {
                    var manager = NetworkManager.Singleton;
                    bool guest = manager && CollisionPolicy.RemoteInventoryGuest(manager.IsListening,
                        manager.IsClient, manager.IsConnectedClient, manager.IsServer, manager.ShutdownInProgress);
                    if (guest && guard.inventoryHandlerInstance.GetValue(null) is InventoriesHandler handler && handler)
                    {
                        guard.guestQueueChecks++;
                        int pending = ((Queue<Action<bool>>)guard.guestQueueField.GetValue(handler))?.Count ?? 0;
                        if (CollisionPolicy.PreserveGuestCallbacks(prefer, ready, guest, pending))
                        {
                            guard.ObserveGuestQueue(manager, handler, pending);
                            // Each host reply dequeues one entry, including null callbacks.
                            return false;
                        }
                    }
                }
            }
            catch (Exception error)
            {
                if (guard.guestQueueInspectionFailures < long.MaxValue)
                    guard.guestQueueInspectionFailures++;
                guard.RepairFault(LiveRepairKind.GuestCallback, error);
            }
            guard.guestQueueManager = null;
            guard.guestQueueHandler = null;
            return true;
        }

        private void ObserveGuestQueue(NetworkManager manager, InventoriesHandler handler, int pending)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!ReferenceEquals(manager, guestQueueManager) || !ReferenceEquals(handler, guestQueueHandler))
            {
                guestQueueManager = manager;
                guestQueueHandler = handler;
                guestQueueNonemptySince = now;
                guestQueueOverdueReported = false;
            }
            if (!guestQueueOverdueReported && now - guestQueueNonemptySince >= 10f)
            {
                if (guestQueueOverdue < long.MaxValue)
                    guestQueueOverdue++;
                guestQueueOverdueReported = true;
            }
            guestQueuePeak = Math.Max(guestQueuePeak, pending);
            if (guestQueueProtected < long.MaxValue)
                guestQueueProtected++;
        }

        private void ProbeArchitectGhost()
        {
            var provider = Plugin("davemuziek.planetcrafter.architect", "1.6.2");
            if (!provider)
                return;
            var lookup = Method(TypeIn(provider, ArchitectGhostHelper), "GetGhostGameObject",
                typeof(UnityEngine.GameObject), typeof(PlayerBuilder));
            if (lookup == null)
            {
                Audit("ARCHITECT preview guard inactive. The reviewed ghost lookup was not found.");
                return;
            }
            if (rejected.Contains(lookup))
                return;
            if (architectGhostLookup != lookup)
            {
                rejected.Add(lookup);
                var check = Method(typeof(PlayerBuilder), "GetIsGhostExisting", typeof(bool));
                if (!lookup.IsPublic || !lookup.IsStatic || check == null || !check.IsPublic || check.IsStatic ||
                    !CollisionPolicy.ReviewedArchitectGhost(lookup.Module.ModuleVersionId, BodySize(lookup), BodySize(check)) ||
                    !VerifyGhostPredicate(check))
                {
                    Audit("ARCHITECT preview guard inactive. The loaded mod or Unity ghost check differs from the reviewed build.");
                    return;
                }
                hasLiveGhost = (Func<PlayerBuilder, bool>)Delegate.CreateDelegate(typeof(Func<PlayerBuilder, bool>), check);
                architectGhostLookup = lookup;
                rejected.Remove(lookup);
            }
            Install(lookup, architectGhostPrefix, HarmonyPatchType.Prefix);
            architect = provider;
            architectGhostVerified = true;
        }

        private static bool VerifyGhostPredicate(MethodInfo check)
        {
            var code = PatchProcessor.GetOriginalInstructions(check);
            var objectType = typeof(UnityEngine.Object);
            var nullCheck = objectType.GetMethod("op_Inequality", new[] { objectType, objectType });
            return nullCheck != null && code.Count == 5 &&
                code[0].opcode == OpCodes.Ldarg_0 && code[1].opcode == OpCodes.Ldfld &&
                code[1].operand is FieldInfo ghost && ghost.DeclaringType == typeof(PlayerBuilder) &&
                ghost.Name == "_ghost" && ghost.FieldType.FullName == "SpaceCraft.ConstructibleGhost" &&
                code[2].opcode == OpCodes.Ldnull && code[3].Calls(nullCheck) && code[4].opcode == OpCodes.Ret;
        }

        private void ProbeInventoryPrefetch()
        {
            var provider = StackingProvider();
            if (!provider)
                return;
            var prefetch = Method(TypeIn(provider, StackingPatches), "PrefetchNearbyContainerInventories", typeof(void));
            if (prefetch == null)
            {
                Audit("Inventory Stacking prefetch guard inactive. The reviewed cache refresh was not found.");
                return;
            }
            if (rejected.Contains(prefetch))
                return;
            if (inventoryPrefetch != prefetch)
            {
                rejected.Add(prefetch);
                if (!prefetch.IsPrivate || !prefetch.IsStatic ||
                    !CollisionPolicy.ReviewedInventoryPrefetch(prefetch.Module.ModuleVersionId, BodySize(prefetch)) ||
                    !VerifyInventoryPrefetch(prefetch))
                {
                    Audit("Inventory Stacking prefetch guard inactive. The loaded mod differs from the reviewed build.");
                    return;
                }
                inventoryPrefetch = prefetch;
                rejected.Remove(prefetch);
            }
            Install(prefetch, inventoryPrefetchPrefix, HarmonyPatchType.Prefix);
            prefetchStack = provider;
            inventoryPrefetchVerified = true;
        }

        private static bool VerifyInventoryPrefetch(MethodInfo prefetch)
        {
            var code = PatchProcessor.GetOriginalInstructions(prefetch);
            var getPlayer = Method(typeof(PlayersManager), "GetActivePlayerController", typeof(PlayerMainController));
            return getPlayer != null && code.Count(instruction => instruction.Calls(getPlayer)) == 1 &&
                code.Count(instruction => instruction.opcode == OpCodes.Callvirt &&
                    instruction.operand is MethodInfo call && call.Name == "get_transform" &&
                    call.DeclaringType?.FullName == "UnityEngine.Component") == 1;
        }

        private static int BodySize(MethodInfo method) => method.GetMethodBody()?.GetILAsByteArray()?.Length ?? 0;

        private static bool ArchitectGhostPrefix(MethodBase __originalMethod, PlayerBuilder __0, ref UnityEngine.GameObject __result)
        {
            var guard = current;
            if (guard == null || __originalMethod != guard.architectGhostLookup)
                return true;
            bool enabled = guard.RepairPermitted(LiveRepairKind.ArchitectGhost);
            bool verified = enabled && guard.architectGhostVerified && Active(guard.architect);
            if (!enabled || !verified)
                return true;
            try
            {
                guard.architectGhostChecks++;
                bool builderAlive = __0;
                bool ghostAlive = builderAlive && guard.hasLiveGhost(__0);
                if (!CollisionPolicy.SkipUnavailableUnityObject(enabled, verified, builderAlive, ghostAlive))
                    return true;
                if (!builderAlive)
                    guard.architectBuilderUnavailable++;
                else
                    guard.architectGhostUnavailable++;
                // IsPanelConstrained already handles a missing preview.
                __result = null;
                return false;
            }
            catch (Exception error)
            {
                guard.RepairFault(LiveRepairKind.ArchitectGhost, error);
                return true;
            }
        }

        private static bool InventoryPrefetchPrefix(MethodBase __originalMethod)
        {
            var guard = current;
            if (guard == null || __originalMethod != guard.inventoryPrefetch)
                return true;
            bool enabled = guard.RepairPermitted(LiveRepairKind.InventoryPrefetch);
            bool verified = enabled && guard.inventoryPrefetchVerified && Active(guard.prefetchStack);
            if (!enabled || !verified)
                return true;
            try
            {
                guard.inventoryPrefetchChecks++;
                var manager = Managers.GetManager<PlayersManager>();
                bool managerAlive = manager;
                bool playerAlive = managerAlive && manager.GetActivePlayerController();
                if (!CollisionPolicy.SkipUnavailableUnityObject(enabled, verified, managerAlive, playerAlive))
                    return true;
                if (!managerAlive)
                    guard.inventoryManagerUnavailable++;
                else
                    guard.inventoryPlayerUnavailable++;
                // Only this cache refresh is skipped. The next scheduled tick
                // can run as soon as the local controller is available again.
                return false;
            }
            catch (Exception error)
            {
                guard.RepairFault(LiveRepairKind.InventoryPrefetch, error);
                return true;
            }
        }

        private static bool CraftPrefix(MethodBase __originalMethod)
        {
            var guard = current;
            if (guard == null || !guard.CraftActive())
                return true;
            if (__originalMethod == guard.cfcContains)
                guard.craftChecks++;
            else if (__originalMethod == guard.cfcRemove)
                guard.craftRemovals++;
            else
                return true;
            return false;
        }

        private static bool StashPrefix(MethodBase __originalMethod)
        {
            var guard = current;
            if (guard == null || __originalMethod != guard.storeUpdate || !guard.StashActive())
                return true;
            // Skip only the hotkey callback. Count a suppressed key press once per callback.
            try
            {
                var keyboard = Keyboard.current;
                if (keyboard != null && keyboard[guard.storeKey.Value].wasPressedThisFrame)
                    guard.stashSuppressed++;
            }
            catch (Exception error)
            {
                guard.Audit("Could not count a shared stash hotkey press (" + error.GetType().Name + ").");
            }
            return false;
        }

        private static float FilterScale(float requested, InventoryDisplayer display)
        {
            var guard = current;
            if (guard == null || !guard.GridActive() || !display)
                return requested;
            try
            {
                if (!(guard.inventory.GetValue(display) is Inventory target))
                    return requested;
                float scale = CollisionPolicy.GridScale(true, true, target.GetSize(), requested);
                if (scale != requested)
                    guard.gridReads++;
                return scale;
            }
            catch (Exception error)
            {
                guard.Audit("Inventory layout probe left the requested scale unchanged (" + error.GetType().Name + ").");
                return requested;
            }
        }

        private static IEnumerable<CodeInstruction> GridTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = instructions.ToList();
            var guard = current;
            if (guard == null || guard.iterator != original)
                return code;
            var getter = typeof(ConfigEntry<float>).GetProperty("Value").GetGetMethod();
            var reads = new HashSet<int>();
            for (int i = 1; i < code.Count; i++)
                if (code[i - 1].opcode == OpCodes.Ldsfld && Equals(code[i - 1].operand, guard.gridScale) &&
                    code[i].opcode == OpCodes.Callvirt && Equals(code[i].operand, getter))
                    reads.Add(i);
            guard.gridRewritten = reads.Count == 4 &&
                code.Count(i => i.opcode == OpCodes.Ldsfld && Equals(i.operand, guard.gridScale)) == 4;
            if (!guard.gridRewritten)
            {
                guard.Audit("Inventory layout guard inactive. Expected four exact icon scale reads.");
                return code;
            }
            var rewritten = new List<CodeInstruction>(code.Count + 12);
            for (int i = 0; i < code.Count; i++)
            {
                rewritten.Add(code[i]);
                if (!reads.Contains(i))
                    continue;
                rewritten.Add(new CodeInstruction(OpCodes.Ldarg_0));
                rewritten.Add(new CodeInstruction(OpCodes.Ldfld, guard.displayerField));
                rewritten.Add(new CodeInstruction(OpCodes.Call, Hook(nameof(FilterScale))));
            }
            return rewritten;
        }

        private void Install(MethodInfo original, MethodInfo hook, HarmonyPatchType type)
        {
            if (Registered(original, hook, type))
                return;
            owned.Add((original, hook));
            var patch = new HarmonyMethod(hook);
            try
            {
                if (type == HarmonyPatchType.Transpiler)
                    harmony.Patch(original, transpiler: patch);
                else
                    harmony.Patch(original, prefix: patch);
                if (!Registered(original, hook, type))
                    throw new InvalidOperationException("Harmony did not register the guard.");
            }
            catch
            {
                rejected.Add(original);
                Unpatch(original, hook);
                throw;
            }
        }

        private bool Unpatch(MethodBase original, MethodInfo hook)
        {
            if (original == null || !owned.Contains((original, hook)))
                return true;
            try
            {
                harmony.Unpatch(original, hook);
                if (Registered(original, hook, HarmonyPatchType.Prefix) ||
                    Registered(original, hook, HarmonyPatchType.Transpiler))
                    return false;
                owned.Remove((original, hook));
                return true;
            }
            catch (Exception error)
            {
                Audit("An inactive collision hook could not be removed (" + error.GetType().Name + ").");
                return false;
            }
        }

        private static bool Registered(MethodBase original, MethodInfo method, HarmonyPatchType type)
        {
            if (original == null || method == null)
                return false;
            var patches = Harmony.GetPatchInfo(original);
            if (patches == null)
                return false;
            var relevant = type == HarmonyPatchType.Prefix ? patches.Prefixes :
                type == HarmonyPatchType.Postfix ? patches.Postfixes : patches.Transpilers;
            return relevant.Any(patch => patch.PatchMethod == method);
        }

        private BaseUnityPlugin StackingProvider()
        {
            if (!Chainloader.PluginInfos.TryGetValue("com.frozenshtoldts.inventorystacking", out var info) || !info.Instance)
                return null;
            var version = info.Metadata.Version.ToString();
            if (version == "2.0.7" || CollisionPolicy.ReviewedStacking208(version, info.Instance.GetType().Module.ModuleVersionId))
                return info.Instance;
            Audit($"Unsupported Inventory Stacking collision guard build: {version}. Expected 2.0.7 or the reviewed 2.0.8 module.");
            return null;
        }

        private BaseUnityPlugin Plugin(string id, string version)
        {
            if (!Chainloader.PluginInfos.TryGetValue(id, out var info))
                return null;
            if (info.Metadata.Version.ToString() == version)
                return info.Instance;
            Audit($"Unsupported collision guard version. {id} reports {info.Metadata.Version}. Supported version is {version}.");
            return null;
        }

        private static bool Option<T>(BaseUnityPlugin plugin, string section, string key, out ConfigEntry<T> entry)
        {
            entry = null;
            return plugin && plugin.Config.TryGetEntry(section, key, out entry);
        }

        private static bool Active(BaseUnityPlugin plugin) => plugin && plugin.isActiveAndEnabled;
        private static Type TypeIn(BaseUnityPlugin plugin, string name) => plugin.GetType().Assembly.GetType(name, false);
        private static MethodInfo Method(Type type, string name, Type returns, params Type[] parameters)
        {
            var method = type == null ? null : AccessTools.DeclaredMethod(type, name, parameters);
            return method?.ReturnType == returns ? method : null;
        }

        private static MethodInfo Hook(string name) => AccessTools.DeclaredMethod(typeof(CollisionGuards), name);
        private static string Title(int index) =>
            index == 0 ? "Crafting" : index == 1 ? "Stash hotkey" : index == 2 ? "Small inventory layout" :
            index == 3 ? "Modifier shortcut" : index == 4 ? "Noclip descent" : index == 5 ? "Guest inventory callbacks" :
            index == 6 ? "ARCHITECT preview" : "Inventory Stacking prefetch";

        private string Decision(int index)
        {
            const string off = "Off in Player Sync settings.";
            switch (index)
            {
                case 0:
                    return !preferCraft.Value ? off : !craftVerified ? Unavailable : CraftActive() ?
                        "Inventory Stacking owns ingredient checks and removal." : "Inactive. One crafting provider is disabled.";
                case 1:
                    return !preferStash.Value ? off : !stashVerified ? Unavailable : StashActive() ?
                        $"Quick Stash Nearby owns {stashKey.Value}." : "Inactive. The mods do not share an enabled hotkey.";
                case 2:
                    return !preferGrid.Value ? off : !gridVerified ? Unavailable : GridActive() ?
                        "Prefab icon sizing kept for inventories with 1–35 slots." : "Inactive. The icon scale or a mod is disabled.";
                case 3:
                    if (!preferChord.Value)
                        return off;
                    if (!chordVerified || !chordRewritten)
                        return "Inactive. Compatible Death Beacon and Inventory Stacking input hooks are required.";
                    if (chordInputFailed)
                        return "Inactive. The input system could not confirm the modifier shortcut.";
                    return HasActiveChordGuard ? $"Death Beacon owns {dismissKey.Value}; plain {transferKey.Value} still transfers." :
                        "Inactive. Both mods must be enabled and share a base key with a supported modifier shortcut.";
                case 4:
                    if (!preferMiningKey.Value)
                        return off;
                    if (!descentVerified || !descentRewritten)
                        return "Inactive. Compatible Auto Mine and Inventory Stacking hooks are required.";
                    if (!DescentMatches())
                        return "Inactive. Auto Mine manual scan does not own C.";
                    return HasNoclipDescentGuard ? "C scans with Auto Mine. Left Control handles descent." :
                        "Ready. While noclip is on, C scans and Left Control handles descent.";
                case 5:
                    return !preserveGuestCallbacks.Value ? off : RepairPermitted(LiveRepairKind.GuestCallback) &&
                        guestQueueVerified && Active(guestQueueStack) ?
                        "Ready. Pending inventory callbacks are preserved while connected as a guest." :
                        "Inactive. A compatible Inventory Stacking watchdog and game queue are required.";
                case 6:
                    return !guardArchitectGhost.Value ? off : RepairPermitted(LiveRepairKind.ArchitectGhost) &&
                        architectGhostVerified && Active(architect) ?
                        "Ready. Destroyed building previews are treated as absent." : Unavailable;
                default:
                    return !guardInventoryPrefetch.Value ? off : RepairPermitted(LiveRepairKind.InventoryPrefetch) &&
                        inventoryPrefetchVerified && Active(prefetchStack) ?
                        "Ready. Cache refresh waits for a live local player." : Unavailable;
            }
        }

        internal string Status() =>
            string.Join("\n\n", Enumerable.Range(0, states.Length).Select(i => $"{Title(i)}   {Decision(i)}")) + "\n\n" + Counts();

        private string Counts() =>
            $"Craft checks {craftChecks} · removal hooks {craftRemovals} · shared key presses {stashSuppressed} · scale reads {gridReads} · modifier presses {chordSuppressed} · descent reads {descentSuppressed}\n" +
            $"Guest watchdog checks skipped {guestQueueProtected} · peak pending callbacks {guestQueuePeak} · prolonged queues {guestQueueOverdue} · inspection failures {guestQueueInspectionFailures}\n" +
            $"ARCHITECT preview checks {architectGhostChecks} · missing builders {architectBuilderUnavailable} · missing previews {architectGhostUnavailable}\n" +
            $"Inventory prefetch checks {inventoryPrefetchChecks} · missing managers {inventoryManagerUnavailable} · missing players {inventoryPlayerUnavailable}\n" +
            $"Drone delivery coverage unresolved {droneDeliveryGuard.Unresolved}";

        private void Audit(string message)
        {
            if (audited.Add(message))
                log.LogWarning(message);
        }

        public void Dispose()
        {
            if (current == this)
                current = null;
            menuFontGuard.Dispose();
            storageDisplayGuard.Dispose();
            droneDeliveryGuard.Dispose();
            emptyInventoryGridGuard.Dispose();
            foreach (var patch in owned.ToArray())
                Unpatch(patch.Item1, patch.Item2);
        }
    }
}
