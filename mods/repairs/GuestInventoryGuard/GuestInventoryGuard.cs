using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using SpaceCraft;
using EVP;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

[BepInPlugin(Id, "Guest Inventory Guard", "1.3.3")]
[BepInDependency("aedenthorn.AutoMine")]
[BepInDependency("aedenthorn.QuickStore")]
[BepInDependency("local.planetcrafter.playersync", BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("com.frozenshtoldts.inventorystacking", BepInDependency.DependencyFlags.SoftDependency)]
[HarmonyPatch]
public sealed class GuestInventoryGuard : BaseUnityPlugin
{
    const string Id = "local.planetcrafter.guestinventory";
    const int CandidatesPerFrame = 32;
    const int PickupsPerScan = 8;
    const int HostPickupsPerScan = 32;
    const int RememberedImpacts = 256;
    const float ResponseTimeout = 10f;
    const float LooseLookupTimeout = 3f;

    static GuestInventoryGuard instance;
    static readonly ConditionalWeakTable<WorldObject, object> FarmOutput =
        new ConditionalWeakTable<WorldObject, object>();
    static readonly object FarmOutputMarker = new object();
    static readonly AccessTools.FieldRef<ActionMinable, DataConfig.EquipableType> RequiredEquipment =
        AccessTools.FieldRefAccess<ActionMinable, DataConfig.EquipableType>("equipmentNeeded");
    static readonly AccessTools.FieldRef<ActionMinable, bool> Mining =
        AccessTools.FieldRefAccess<ActionMinable, bool>("_mining");
    static readonly AccessTools.FieldRef<InventoriesHandler, Queue<Action<bool>>> InventoryCallbacks =
        AccessTools.FieldRefAccess<InventoriesHandler, Queue<Action<bool>>>("_callbackAddOrRemoveQueue");
    static readonly AccessTools.FieldRef<WorldObjectAssociatedProxy, int> ProxyWorldObjectId =
        AccessTools.FieldRefAccess<WorldObjectAssociatedProxy, int>("_worldObjectId");
    static readonly AccessTools.FieldRef<WorldObjectAssociatedProxy, Action<int>> ProxyIdCallback =
        AccessTools.FieldRefAccess<WorldObjectAssociatedProxy, Action<int>>("_callbackId");

    static readonly AccessTools.FieldRef<VehicleEquipment, WorldObject> VehicleWorldObject =
        AccessTools.FieldRefAccess<VehicleEquipment, WorldObject>("_wo");
    static readonly Action<ActionGrabable> InitializeGrab =
        AccessTools.MethodDelegate<Action<ActionGrabable>>(AccessTools.Method(typeof(ActionGrabable), "InitIfNeeded"));
    static readonly Action<ActionGrabable> NativeGrab =
        AccessTools.MethodDelegate<Action<ActionGrabable>>(AccessTools.Method(typeof(ActionGrabable), "Grab"));

    NetworkManager network;
    ActionTakeControl roverSeat;
    OwnershipSwitcher roverOwner;
    VehicleEquipment roverEquipment;
    WorldObject roverWorldObject;
    InventoriesHandler cargoHandler;
    Inventory cargo;
    long cargoToken, pendingCargoToken;
    float cargoDeadline;
    bool cargoRequested, cargoWaiting;
    int cargoLoaded, cargoLookupFailed, cargoStale, cargoAccepted, cargoRejected, overflowSent, protectedItems;
    PickupFilters pickupFilters;
    Actionnable pendingSource, overflowSource;
    WorldObject pendingItem, overflowItem;
    ActionGrabable nativeGrabSource;
    bool pendingCargo, pendingImpact, pendingGrowth;
    InventoriesHandler handler;
    PlayerMainController player;
    Inventory backpack;
    ActionMinable[] candidates;
    ActionGrabable[] looseCandidates;
    ActionGrabable deferredLoose;
    int cursor, looseCursor, requestsInScan, impactCursor, impactCount, impactAttemptsInScan;
    bool preferRocks;
    float maxRange, deadline, nextReport, looseLookupDeadline;
    long sequence, pending, looseLookup;
    Group pendingGroup;
    int banners, bannerMisses;
    bool timedOut, abandoned, manualScan, looseLookupReady, nativeLoose, pendingLoose;
    ConfigEntry<bool> enabledOption, intervalOption, looseOption;
    string target;
    string[] allow, deny;

    readonly ConcurrentQueue<KeyValuePair<long, bool>> replies =
        new ConcurrentQueue<KeyValuePair<long, bool>>();
    readonly HashSet<int> requested = new HashSet<int>();
    readonly List<GroupNetworkContainer> impacts = new List<GroupNetworkContainer>();
    int scans, skippedState, skippedRange, skippedFilter, skippedNode, skippedEquipment;
    int sent, accepted, rejected, stale, stalled, stashSuppressed, errors;
    int watchdogSuppressed, queueBusy, looseAttempts, looseSent, looseAccepted, looseRejected, looseLookupMisses;
    int impactsSeen, impactsRetired, impactsUntracked, impactsMissed, impactsAccepted, impactsRejected;
    int growthAccepted, growthRejected, growthFiltered;
    int previewBlocks, fixtureBlocks, stationRemovals, traceFailures;
    string lastGuardedModel, lastRemoval;
    bool stationReport;
    bool reportPending;
    ManualLogSource log;
    bool Scanning => candidates != null || looseCandidates != null || impactCursor < impactCount ||
        looseLookup != 0 || overflowItem != null;

    void Awake()
    {
        if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("aedenthorn.AutoMine", out var dep0) ||
            !dep0.Instance || dep0.Metadata.Version.ToString() != "0.8.6")
        {
            Logger.LogInfo("Inactive. Requires aedenthorn.AutoMine 0.8.6.");
            enabled = false;
            return;
        }
        if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("aedenthorn.QuickStore", out var dep1) ||
            !dep1.Instance || dep1.Metadata.Version.ToString() != "0.7.3")
        {
            Logger.LogInfo("Inactive. Requires aedenthorn.QuickStore 0.7.3.");
            enabled = false;
            return;
        }
        log = Logger;
        pickupFilters = new PickupFilters(log, Config);
        instance = this;
        var harmony = new Harmony(Id);
        try
        {
            harmony.PatchAll(typeof(GuestInventoryGuard).Assembly);
            log.LogInfo("Ready: host and guest Auto Mine, timed drops, rover cargo and separate world and growable filters");
        }
        catch (Exception exception)
        {
            harmony.UnpatchSelf();
            instance = null;
            log.LogError("Guest guard could not bind its patches: " + exception);
            return;
        }
        if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("local.planetcrafter.playersync", out var bridge) &&
            bridge.Instance && bridge.Metadata.Version >= new Version(1, 2, 1))
            Logger.LogInfo("Deferring watchdog protection to PlayerSync.");
        else if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(
                "com.frozenshtoldts.inventorystacking", out var stacking) &&
            stacking.Instance && InventoryStackingBuild.Supports(stacking.Metadata.Version,
                stacking.Instance.GetType().Module.ModuleVersionId))
            BindInventoryWatchdog(harmony, stacking.Instance.GetType().Assembly);
        else
            Logger.LogInfo("Skipping watchdog repair. Requires Inventory Stacking 2.0.7 or the reviewed 2.0.8 build.");
        BindFilterInputGuard(harmony);
        try
        {
            var remove = AccessTools.Method(typeof(WorldObjectsHandler), "DestroyWorldObjectGOOnAllClients",
                new[] { typeof(int), typeof(float) });
            harmony.Patch(remove, prefix: new HarmonyMethod(typeof(GuestInventoryGuard), nameof(ObserveRemoval)));
        }
        catch (Exception e) { log.LogWarning("Station removal tracing unavailable: " + e.Message); }
    }

    // Only observe the native removal path. The game also uses it for legitimate deconstruction.
    static void ObserveRemoval(WorldObjectsHandler __instance, int worldObjectId)
    {
        var guard = instance;
        if (!guard) return;
        try
        {
            var item = __instance.GetWorldObjectViaId(worldObjectId);
            var go = item?.GetGameObject();
            if (!go) return;
            var owner = go.GetComponentInParent<ConstructibleProxy>(true);
            var station = (owner ? owner.gameObject : go).GetComponentInChildren<ActionCrafter>(true);
            if (!station) return;
            guard.stationRemovals++;
            guard.lastRemoval = $"frame={Time.frameCount} id={worldObjectId} group={item.GetGroup()?.GetId()} station={station.name} pos={station.transform.position} pending={guard.pendingItem?.GetId()}";
            guard.stationReport = guard.reportPending = true;
        }
        catch (Exception)
        {
            guard.traceFailures++;
            guard.stationReport = guard.reportPending = true;
        }
    }

    // A temporary model under craftSpawn can itself be minable. Looking up its
    // WorldObject may register it, and pickup can despawn the enclosing network root.
    bool IsDisplayModel(Component source)
    {
        if (!source) return true;
        var fixture = source.GetComponentInParent<ConstructibleProxy>(true);
        var crafter = source.GetComponentInParent<ActionCrafter>(true);
        var ghost = source.GetComponentInParent<GhostFx>(true);
        if (!fixture && !crafter && !ghost) return false;
        if (crafter || ghost) previewBlocks++;
        else fixtureBlocks++;
        if (!stationReport || crafter || ghost)
            lastGuardedModel = $"frame={Time.frameCount} model={source.name} parent={(fixture ? fixture.name : crafter ? crafter.name : ghost.name)} pos={source.transform.position}";
        stationReport = reportPending = true;
        return true;
    }

    void BindFilterInputGuard(Harmony harmony)
    {
        try
        {
            var dispatcherPatch = AccessTools.Inner(typeof(AutoMine.BepInExPlugin), "PlayerInputDispatcher_Update_Patch");
            var postfix = dispatcherPatch == null ? null : AccessTools.Method(dispatcherPatch, "Postfix", Type.EmptyTypes);
            if (postfix == null || !postfix.IsStatic || postfix.ReturnType != typeof(void))
                throw new MissingMethodException("Auto Mine input hook changed.");
            harmony.Patch(postfix, prefix: new HarmonyMethod(typeof(GuestInventoryGuard), nameof(PauseAutoMineTextInput)));
        }
        catch (Exception exception)
        {
            log.LogWarning("Could not suspend Auto Mine hotkeys while editing pickup filters: " + exception);
        }
    }

    void BindInventoryWatchdog(Harmony harmony, Assembly stackingAssembly)
    {
        try
        {
            var inventoryPatches = stackingAssembly.GetType("PlanetCrafterInventoryStacking.InventoryPatches");
            if (inventoryPatches == null)
            {
                log.LogInfo("Inventory Stacking watchdog is absent.");
                return;
            }
            var check = AccessTools.Method(inventoryPatches, "CheckInventoryQueueWatchdog", Type.EmptyTypes);
            var seconds = AccessTools.Field(inventoryPatches, "_secondsSinceQueueEmpty");
            if (check == null || !check.IsStatic || check.ReturnType != typeof(void) ||
                seconds == null || !seconds.IsStatic || seconds.FieldType != typeof(float))
                throw new MissingMemberException("Inventory Stacking watchdog signature changed.");
            harmony.Patch(check, prefix: new HarmonyMethod(typeof(GuestInventoryGuard), nameof(GuardInventoryWatchdog)));
            log.LogInfo("Ready: preserve the inventory callback queue while connected as a guest.");
        }
        catch (Exception exception)
        {
            log.LogWarning("Could not guard the Inventory Stacking watchdog: " + exception);
        }
    }

    static bool GuardInventoryWatchdog(ref float ____secondsSinceQueueEmpty)
    {
        if (!instance || !ReadyGuest(NetworkManager.Singleton)) return true;
        ____secondsSinceQueueEmpty = 0f;
        instance.watchdogSuppressed++;
        return false;
    }

    static bool ReadyServer(NetworkManager manager)
    {
        return manager && manager.IsListening && manager.IsServer;
    }

    static bool ReadyGuest(NetworkManager manager)
    {
        return manager && manager.IsListening && manager.IsClient && manager.IsConnectedClient && !manager.IsServer;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(ActionTakeControl), "Update")]
    static void TrackDriver(ActionTakeControl __instance, VehicleController ____target, VehicleEquipment ____vehicleEquipment)
    {
        var guard = instance;
        if (!guard || !__instance.isActiveAndEnabled || !____target || !____vehicleEquipment) return;
        if (guard.roverSeat == __instance && guard.Driving) return;
        var owner = __instance.GetComponentInParent<OwnershipSwitcher>();
        if (!owner || !owner.IsSpawned || !owner.IsOwner) return;
        guard.ClearCargo();
        guard.ClearScan();
        guard.roverSeat = __instance;
        guard.roverEquipment = ____vehicleEquipment;
        guard.roverOwner = owner;
    }

    bool Driving => roverSeat && roverSeat.isActiveAndEnabled && roverEquipment &&
        roverOwner && roverOwner.IsSpawned && roverOwner.IsOwner;

    void ClearCargo()
    {
        ++cargoToken;
        if (cargo != null && cargoHandler && cargoHandler.IsSpawned &&
            cargoHandler == InventoriesHandler.Instance && ReadyGuest(NetworkManager.Singleton))
            cargoHandler.StopInventoryWatch(cargo);
        cargo = null;
        cargoHandler = null;
        roverWorldObject = null;
        cargoRequested = cargoWaiting = false;
    }

    void UpdateCargo()
    {
        if (!Driving)
        {
            if (!ReferenceEquals(roverSeat, null))
            {
                ClearCargo();
                ClearScan();
                roverSeat = null;
                roverOwner = null;
                roverEquipment = null;
            }
            return;
        }
        var currentHandler = InventoriesHandler.Instance;
        var manager = NetworkManager.Singleton;
        var worldObject = VehicleWorldObject(roverEquipment);
        if (worldObject == null || !currentHandler || !currentHandler.IsSpawned ||
            (!ReadyServer(manager) && !ReadyGuest(manager))) return;
        if (roverWorldObject != worldObject || cargoHandler != currentHandler)
        {
            ClearCargo();
            roverWorldObject = worldObject;
            cargoHandler = currentHandler;
        }
        int id = worldObject.GetLinkedInventoryId();
        if (ReadyServer(manager))
        {
            cargo = id > 0 ? currentHandler.GetInventoryById(id) : null;
            return;
        }
        if (cargoWaiting && Time.realtimeSinceStartup >= cargoDeadline)
        {
            cargoWaiting = false;
            ++cargoToken;
            cargoLookupFailed++;
            reportPending = true;
        }
        if (cargoRequested) return;
        cargoRequested = cargoWaiting = true;
        long token = ++cargoToken;
        cargoDeadline = Time.realtimeSinceStartup + LooseLookupTimeout;
        currentHandler.GetWorldObjectInventory(worldObject, inventory =>
        {
            if (token != cargoToken || !Driving || !ReadyGuest(manager) ||
                manager != NetworkManager.Singleton || currentHandler != InventoriesHandler.Instance ||
                worldObject != VehicleWorldObject(roverEquipment))
            {
                cargoStale++;
                reportPending = true;
                return;
            }
            cargoWaiting = false;
            if (inventory == null || inventory.GetId() != worldObject.GetLinkedInventoryId() ||
                currentHandler.GetInventoryById(inventory.GetId()) != inventory)
            {
                cargoLookupFailed++;
                reportPending = true;
                return;
            }
            currentHandler.BeginInventoryWatch(inventory);
            cargo = inventory;
            cargoLoaded++;
            reportPending = true;
        });
    }

    Inventory CargoDestination()
    {
        if (!Driving || cargo == null || !cargoHandler || cargoHandler != handler ||
            roverWorldObject != VehicleWorldObject(roverEquipment) ||
            cargo.GetId() != roverWorldObject.GetLinkedInventoryId() ||
            cargoHandler.GetInventoryById(cargo.GetId()) != cargo || cargo.IsFull()) return null;
        return cargo;
    }

    static bool PauseAutoMineTextInput() => !(instance?.pickupFilters?.EditingText ?? false);

    [HarmonyPostfix, HarmonyPatch(typeof(GroupNetworkContainer), nameof(GroupNetworkContainer.DespawnAfterDelay))]
    static void RecordTimedDrop(GroupNetworkContainer __instance, float delay)
    {
        if (instance && delay > 0f && ReadyServer(NetworkManager.Singleton))
            instance.RememberImpact(__instance);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(GroupNetworkContainer), nameof(GroupNetworkContainer.StartAndStopPhysicsAfterDelayClientRpc))]
    static void RecordGuestTimedDrop(GroupNetworkContainer __instance, bool snapToGround)
    {
        if (instance && snapToGround && ReadyGuest(NetworkManager.Singleton) && __instance.IsOwner)
            instance.RememberImpact(__instance);
    }

    void RememberImpact(GroupNetworkContainer drop)
    {
        if (!drop || !drop.IsSpawned || impacts.Contains(drop)) return;
        reportPending = true;
        impactsSeen++;
        if (impacts.Count < RememberedImpacts) impacts.Add(drop);
        else impactsUntracked++; // The regular loose scan can still find this drop.
    }

    bool IsImpact(ActionGrabable grab)
    {
        if (!grab) return false;
        var drop = grab.GetComponentInParent<GroupNetworkContainer>();
        return drop && ((ReadyServer(NetworkManager.Singleton) && drop.IsInvoking("Despawn")) ||
            impacts.Contains(drop));
    }

    [HarmonyPostfix, HarmonyPatch(typeof(MachineGrowerVegetationHarvestable), "OnSecondInventoryModified")]
    static void TrackFarmOutput(WorldObject worldObjectModified, bool added)
    {
        if (worldObjectModified == null) return;
        if (added) FarmOutput.GetValue(worldObjectModified, _ => FarmOutputMarker);
        else FarmOutput.Remove(worldObjectModified);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(QuickStore.BepInExPlugin), "StoreItems")]
    static bool GuardQuickStore()
    {
        if (ReadyServer(NetworkManager.Singleton)) return true;
        if (instance)
        {
            instance.stashSuppressed++;
            instance.reportPending = true;
        }
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(AutoMine.BepInExPlugin), "CheckForNearbyMinables")]
    static bool GuardAutoMine(ConfigEntry<bool> ___modEnabled, ConfigEntry<bool> ___intervalCheck,
        ConfigEntry<bool> ___includeGrabbables, ConfigEntry<Key> ___checkKey, ConfigEntry<float> ___maxRange,
        ConfigEntry<string> ___allowList, ConfigEntry<string> ___disallowList, string ___specifiedID)
    {
        var manager = NetworkManager.Singleton;
        if (instance)
        {
            try
            {
                var keyboard = Keyboard.current;
                bool manual = keyboard != null && ___checkKey.Value != Key.None &&
                    keyboard[___checkKey.Value].wasPressedThisFrame;
                instance.StartScan(manager, ___modEnabled, ___intervalCheck, ___includeGrabbables, manual,
                    ___maxRange.Value, ___allowList.Value, ___disallowList.Value, ___specifiedID);
            }
            catch (Exception exception) { instance.ReportError(exception); }
        }
        return false;
    }

    void StartScan(NetworkManager manager, ConfigEntry<bool> option, ConfigEntry<bool> interval,
        ConfigEntry<bool> includeGrabbables, bool manual, float range,
        string allowList, string denyList, string specified)
    {
        scans++;
        reportPending = true;
        if (Scanning && !manualScan && !intervalOption.Value) ClearScan();
        if (!SynchronizeSession(manager) || !option.Value || (!manual && !interval.Value) ||
            Scanning || pending != 0 || !CanCollect())
        {
            skippedState++;
            return;
        }
        enabledOption = option;
        intervalOption = interval;
        looseOption = includeGrabbables;
        manualScan = manual;
        maxRange = Mathf.Max(0, range);
        allow = allowList.Length == 0 ? Array.Empty<string>() : allowList.Split(',');
        deny = denyList.Length == 0 ? Array.Empty<string>() : denyList.Split(',');
        target = specified;
        requestsInScan = cursor = looseCursor = 0;
        impactCursor = impactCount = impactAttemptsInScan = 0;
        preferRocks = false;
        requested.Clear();
        // Unity object discovery runs once per AutoMine scan, as it does in AutoMine.
        // Eligibility checks and network submissions are spread across later frames.
        candidates = UnityEngine.Object.FindObjectsByType<ActionMinable>(FindObjectsSortMode.None);
        if (includeGrabbables.Value)
        {
            impactsRetired += impacts.RemoveAll(drop => !drop || !drop.IsSpawned);
            impactCount = impacts.Count;
        }
        if (includeGrabbables.Value || pickupFilters.GrowthEnabled)
            looseCandidates = UnityEngine.Object.FindObjectsByType<ActionGrabable>(FindObjectsSortMode.None);
    }

    void ClearLooseLookup()
    {
        looseLookup = 0;
        deferredLoose = null;
        looseLookupReady = false;
    }

    void ClearScan()
    {
        candidates = null;
        looseCandidates = null;
        impactCursor = impactCount = 0;
        overflowSource = null;
        overflowItem = null;
        ClearLooseLookup();
    }

    bool SynchronizeSession(NetworkManager manager)
    {
        var inventoryHandler = InventoriesHandler.Instance;
        bool ready = ReadyGuest(manager) || ReadyServer(manager);
        if (!ready || network != manager || handler != inventoryHandler)
        {
            // Tracked objects may arrive before the first scan of a session.
            // Drop stale Unity references while preserving objects already spawned in the new session.
            impactsRetired += impacts.RemoveAll(drop => !drop || !drop.IsSpawned ||
                !ReferenceEquals(drop.NetworkManager, manager));
            if (pending != 0)
            {
                stale++;
                reportPending = true;
            }
            pending = 0;
            pendingGroup = null;
            pendingSource = null;
            pendingItem = null;
            ClearScan();
            player = null;
            backpack = null;
            network = ready ? manager : null;
            handler = inventoryHandler;
        }
        if (!network || !handler || !handler.IsSpawned) return false;

        var players = Managers.GetManager<PlayersManager>();
        var localPlayer = players ? players.GetActivePlayerController() : null;
        var bag = localPlayer ? localPlayer.GetPlayerBackpack() : null;
        var inventory = bag ? bag.GetInventory() : null;
        if (player != localPlayer || !ReferenceEquals(backpack, inventory))
        {
            ClearScan();
            // Keep the gate closed until the outstanding response or disconnect.
            // The engine's acknowledgement queue is shared across inventory actions.
            if (pending != 0) abandoned = true;
            player = localPlayer;
            backpack = inventory;
        }
        return player && backpack != null;
    }

    bool CanCollect()
    {
        var windows = Managers.GetManager<WindowsHandler>();
        return windows && !windows.GetHasUiOpen() && !cargoWaiting &&
            (CargoDestination() != null || !backpack.IsFull());
    }

    // The world object may have despawned by the time the host replies.
    // Only the matching successful reply reaches this Unity-thread UI call.
    void ShowPickup(Group group, bool toCargo)
    {
        try
        {
            var ui = Managers.GetManager<DisplayersHandler>();
            var display = ui ? ui.GetInformationsDisplayer() : null;
            if (group == null || !display)
            {
                if (++bannerMisses == 1) log.LogWarning("Pickup confirmed but item group or HUD unavailable.");
                return;
            }
            string name = Readable.GetGroupName(group);
            display.AddInformation(2f, toCargo ? name + " → Rover cargo" : name,
                DataConfig.UiInformationsType.InInventory, group.GetImage());
            banners++;
        }
        catch (Exception ex)
        {
            if (++bannerMisses == 1) log.LogWarning("Pickup confirmed but notification failed: " + ex);
        }
    }

    void Update()
    {
        try
        {
            pickupFilters?.Tick();
            UpdateCargo();
            if ((pending != 0 || Scanning) && !SynchronizeSession(NetworkManager.Singleton))
            {
                ClearScan();
                if (pending != 0) abandoned = true;
            }
            while (replies.TryDequeue(out var reply))
            {
                reportPending = true;
                if (reply.Key != pending)
                {
                    stale++;
                    continue;
                }
                pending = 0;
                var group = pendingGroup;
                pendingGroup = null;
                var source = pendingSource;
                var item = pendingItem;
                pendingSource = null;
                pendingItem = null;
                if (abandoned) stale++;
                else if (reply.Value)
                {
                    accepted++;
                    if (pendingLoose) looseAccepted++;
                    if (pendingCargo) cargoAccepted++;
                    if (pendingImpact) impactsAccepted++;
                    if (pendingGrowth) growthAccepted++;
                    ShowPickup(group, pendingCargo);
                }
                else
                {
                    rejected++;
                    if (pendingLoose) looseRejected++;
                    if (pendingImpact) impactsRejected++;
                    if (pendingGrowth) growthRejected++;
                    if (pendingCargo)
                    {
                        cargoRejected++;
                        if (Driving && pendingCargoToken == cargoToken && !timedOut)
                        {
                            overflowSource = source;
                            overflowItem = item;
                        }
                    }
                }
            }
            if (pending != 0 && !timedOut && Time.realtimeSinceStartup >= deadline)
            {
                timedOut = true;
                stalled++;
                log.LogWarning("Auto Mine pickup timed out. Waiting for the host response or a session change.");
                reportPending = true;
            }
            if (Scanning && pending == 0) AdvanceScan();
            if (reportPending && Time.realtimeSinceStartup >= nextReport)
            {
                reportPending = false;
                nextReport = Time.realtimeSinceStartup + 10f;
                if (stationReport)
                {
                    stationReport = false;
                    log.LogInfo($"Station trace previews={previewBlocks} fixtures={fixtureBlocks} removals={stationRemovals} errors={traceFailures} lastBlock=[{lastGuardedModel}] lastRemoval=[{lastRemoval}]");
                }
                log.LogInfo($"scans={scans} skippedState={skippedState} skippedRange={skippedRange} skippedFilter={skippedFilter} skippedNode={skippedNode} skippedEquipment={skippedEquipment} sent={sent} accepted={accepted} rejected={rejected} stale={stale} stalled={stalled} stashSuppressed={stashSuppressed} errors={errors} watchdogSuppressed={watchdogSuppressed} queueBusy={queueBusy} looseAttempts={looseAttempts} looseSent={looseSent} looseAccepted={looseAccepted} looseRejected={looseRejected} looseLookupMisses={looseLookupMisses} banners={banners} bannerMisses={bannerMisses} cargoLoaded={cargoLoaded} cargoLookupFailed={cargoLookupFailed} cargoStale={cargoStale} cargoAccepted={cargoAccepted} cargoRejected={cargoRejected} overflowSent={overflowSent} protectedItems={protectedItems} impactsSeen={impactsSeen} impactsRetired={impactsRetired} impactsUntracked={impactsUntracked} impactsMissed={impactsMissed} impactsAccepted={impactsAccepted} impactsRejected={impactsRejected} growthFiltered={growthFiltered} growthAccepted={growthAccepted} growthRejected={growthRejected}");
            }
        }
        catch (Exception exception) { ReportError(exception); }
    }

    void OnDisable()
    {
        pickupFilters?.Hide();
        ClearScan();
        ClearCargo();
    }

    void OnDestroy()
    {
        pickupFilters?.Dispose();
        if (instance == this) instance = null;
    }

    void AdvanceScan()
    {
        if (overflowItem != null && InventoryQueueEmpty() && TryOverflow()) return;
        int pickupLimit = ReadyServer(network) && !Driving ? HostPickupsPerScan : PickupsPerScan;
        if (!enabledOption.Value || (!manualScan && !intervalOption.Value) ||
            !CanCollect() || requestsInScan >= pickupLimit)
        {
            skippedState++;
            ClearScan();
            return;
        }
        if (!looseOption.Value)
        {
            impactCursor = impactCount = 0;
            if (!pickupFilters.GrowthEnabled)
            {
                looseCandidates = null;
                ClearLooseLookup();
            }
        }
        if (looseLookup != 0 && !looseLookupReady && Time.realtimeSinceStartup >= looseLookupDeadline)
        {
            looseLookupMisses++;
            ClearLooseLookup();
        }
        if (!InventoryQueueEmpty())
        {
            queueBusy++;
            reportPending = true;
            return;
        }
        // Alternate the first pass so an abundance of loose drops does not starve rocks.
        bool rocksFirst = preferRocks && looseLookup == 0;
        preferRocks = !preferRocks;
        if (rocksFirst) AdvanceRocks();
        if (pending == 0) AdvanceLoose();
        if (pending == 0 && !rocksFirst) AdvanceRocks();
    }

    void AdvanceRocks()
    {
        if (candidates == null) return;
        for (int budget = CandidatesPerFrame / 2; budget > 0 && cursor < candidates.Length; budget--)
        {
            var node = candidates[cursor++];
            var worldObject = Eligible(node);
            if (worldObject == null || !requested.Add(worldObject.GetId())) continue;
            SubmitPickup(node, worldObject, CargoDestination() ?? backpack);
            break;
        }
        if (cursor >= candidates.Length) candidates = null;
    }

    bool InventoryQueueEmpty() => handler && InventoryCallbacks(handler)?.Count == 0;

    bool TryOverflow()
    {
        var source = overflowSource;
        var item = overflowItem;
        overflowSource = null;
        overflowItem = null;
        if (!Driving || !enabledOption.Value || (!manualScan && !intervalOption.Value) ||
            backpack.IsFull() || Managers.GetManager<WindowsHandler>()?.GetHasUiOpen() != false ||
            !WorldObjectsHandler.Instance || !item.GetIsPlaced() ||
            !ReferenceEquals(WorldObjectsHandler.Instance.GetWorldObjectViaId(item.GetId()), item))
            return false;
        if (source is ActionMinable rock && Eligible(rock) != item) return false;
        if (source is ActionGrabable grab &&
            (!EligibleLoose(grab, out var proxy, out var currentItem) ||
            (currentItem != null ? currentItem != item : !proxy || ProxyWorldObjectId(proxy) != item.GetId())))
            return false;
        if (!source) return false;
        overflowSent++;
        SubmitPickup(source, item, backpack);
        return true;
    }

    void SubmitPickup(Actionnable source, WorldObject item, Inventory destination)
    {
        if (IsDisplayModel(source) || !(item?.GetGroup() is GroupItem)) return;
        var model = item.GetGameObject();
        if (model && model != source.gameObject && IsDisplayModel(model.transform)) return;
        bool loose = source is ActionGrabable;
        var acknowledgement = BeginPickup(source, item, destination);
        handler.AddWorldObjectToInventory(item, destination, grabbed: loose, result: acknowledgement);
    }

    Action<bool> BeginPickup(Actionnable source, WorldObject item, Inventory destination, Action<bool> original = null)
    {
        long token = ++sequence;
        pending = token;
        pendingLoose = source is ActionGrabable;
        var grab = source as ActionGrabable;
        pendingImpact = IsImpact(grab);
        pendingGrowth = grab && ClassifyLoose(grab, item, item?.GetGroup()?.GetId()) == PickupSource.Growable;
        pendingGroup = item?.GetGroup();
        pendingCargo = ReferenceEquals(destination, cargo);
        pendingCargoToken = cargoToken;
        pendingSource = source;
        pendingItem = item;
        abandoned = timedOut = false;
        deadline = Time.realtimeSinceStartup + ResponseTimeout;
        sent++;
        if (pendingLoose) looseSent++;
        requestsInScan++;
        reportPending = true;
        return success =>
        {
            try { original?.Invoke(success); }
            finally { replies.Enqueue(new KeyValuePair<long, bool>(token, success)); }
        };
    }

    // Capture only the inventory call made synchronously by the selected native grab.
    [HarmonyPrefix, HarmonyPatch(typeof(InventoriesHandler), nameof(InventoriesHandler.AddWorldObjectToInventory))]
    static bool TrackNativeLoose(InventoriesHandler __instance, WorldObject worldObject, ref Inventory inventory, bool grabbed, ref Action<bool> result)
    {
        var guard = instance;
        if (!guard || !guard.nativeLoose || !grabbed || guard.handler != __instance ||
            !ReferenceEquals(guard.backpack, inventory)) return true;
        var manager = NetworkManager.Singleton;
        if ((!ReadyGuest(manager) && !ReadyServer(manager)) || guard.pending != 0 ||
            !guard.InventoryQueueEmpty() || !(worldObject?.GetGroup() is GroupItem) ||
            guard.IsDisplayModel(guard.nativeGrabSource) ||
            !guard.AllowedLoose(guard.nativeGrabSource, worldObject, worldObject.GetGroup()?.GetId()) ||
            !guard.requested.Add(worldObject.GetId())) return false;
        var roverCargo = guard.CargoDestination();
        if (roverCargo == null && guard.backpack.IsFull()) return false;
        inventory = roverCargo ?? guard.backpack;
        result = guard.BeginPickup(guard.nativeGrabSource, worldObject, inventory, result);
        return true;
    }

    void AdvanceLoose()
    {
        if (looseLookup != 0)
        {
            if (!looseLookupReady) return;
            var grab = deferredLoose;
            ClearLooseLookup();
            if (!TryLoose(grab, allowLookup: false)) looseLookupMisses++;
            return;
        }
        int budget = CandidatesPerFrame / 2;
        // Process a bounded prefix of known impacts first. General discovery still
        // handles untracked drops and anything that could not be resolved yet.
        for (; budget > 0 && impactCursor < impactCount; budget--)
        {
            var drop = impacts[impactCursor++];
            if (!drop || !drop.IsSpawned) continue;
            if (TryLoose(drop.GetComponentInChildren<ActionGrabable>(), allowLookup: true))
            {
                if (++impactAttemptsInScan >= 4) impactCursor = impactCount;
                return;
            }
            impactsMissed++;
        }
        if (looseCandidates == null) return;
        for (; budget > 0 && looseCursor < looseCandidates.Length; budget--)
            if (TryLoose(looseCandidates[looseCursor++], allowLookup: true)) return;
        if (looseCursor >= looseCandidates.Length) looseCandidates = null;
    }

    bool TryLoose(ActionGrabable grab, bool allowLookup)
    {
        if (!EligibleLoose(grab, out var proxy, out var item)) return false;
        if (item != null)
        {
            if (!requested.Add(item.GetId())) return false;
            looseAttempts++;
            SubmitPickup(grab, item, CargoDestination() ?? backpack);
            return true;
        }
        if (ProxyWorldObjectId(proxy) >= 0)
        {
            // The game resolves the cached ID under TrackNativeLoose without
            // launching another lookup or using a synthetic ID.
            if (requested.Contains(ProxyWorldObjectId(proxy))) return false;
            looseAttempts++;
            GrabLoose(grab);
            return pending != 0;
        }
        if (!allowLookup || ProxyIdCallback(proxy) != null) return false;
        long token = ++sequence;
        looseLookup = token;
        deferredLoose = grab;
        looseLookupDeadline = Time.realtimeSinceStartup + LooseLookupTimeout;
        proxy.GetId(id =>
        {
            if (looseLookup != token) return;
            if (id >= 0) looseLookupReady = true;
            else
            {
                looseLookupMisses++;
                ClearLooseLookup();
            }
        });
        return true;
    }

    void GrabLoose(ActionGrabable grab)
    {
        nativeLoose = true;
        nativeGrabSource = grab;
        try
        {
            if (CargoDestination() == null)
            {
                grab.OnAction();
            }
            else
            {
                // OnAction gates on backpack space. Eligibility above checks the
                // grab and its ownership before calling the native pickup directly.
                InitializeGrab(grab);
                NativeGrab(grab);
            }
        }
        finally
        {
            nativeGrabSource = null;
            nativeLoose = false;
        }
    }

    bool EligibleLoose(ActionGrabable grab, out WorldObjectAssociatedProxy proxy, out WorldObject item)
    {
        proxy = null;
        item = null;
        if (!grab || !grab.isActiveAndEnabled || !grab.GetCanGrab()) return false;
        if ((grab.transform.position - player.transform.position).sqrMagnitude > maxRange * maxRange)
        {
            skippedRange++;
            return false;
        }
        if (IsDisplayModel(grab)) return false;
        var ownership = grab.GetComponentInParent<OwnershipSwitcher>();
        if (ownership && ownership.GetIsLocked()) return false;
        var associated = grab.GetComponentInParent<WorldObjectAssociated>();
        var container = grab.GetComponentInParent<GroupNetworkContainer>();
        item = associated ? associated.GetWorldObject() : null;
        if (container && container.IsSpawned)
        {
            proxy = container.GetComponent<WorldObjectAssociatedProxy>();
            if (item == null && ReadyServer(network))
            {
                var dropAssociation = container.GetComponentInChildren<WorldObjectAssociated>();
                if (dropAssociation) item = dropAssociation.GetWorldObject();
            }
            if (item == null && proxy && ProxyWorldObjectId(proxy) > 0 && WorldObjectsHandler.Instance)
                item = WorldObjectsHandler.Instance.GetWorldObjectViaId(ProxyWorldObjectId(proxy));
        }
        if (item != null)
        {
            // Guest proxy replies may know the real ID before they receive position details.
            bool knownProxy = ReadyGuest(network) && proxy && proxy.IsSpawned &&
                ProxyWorldObjectId(proxy) == item.GetId() && container.GetGroup() == item.GetGroup();
            if ((!item.GetIsPlaced() && !knownProxy) || item.GetIsLockedInInventory() || !WorldObjectsHandler.Instance ||
                !ReferenceEquals(WorldObjectsHandler.Instance.GetWorldObjectViaId(item.GetId()), item)) return false;
            return AllowedLoose(grab, item, item.GetGroup()?.GetId());
        }
        return proxy && proxy.IsSpawned && AllowedLoose(grab, null, container.GetGroup()?.GetId());
    }

    enum PickupSource { Protected, World, Growable }

    static PickupSource ClassifyLoose(ActionGrabable grab, WorldObject item, string id)
    {
        if (id == null || !grab || PickupFilters.IsProtected(id) || grab.checkInventoryEmptyBeforeGrab ||
            grab.grabedEvent != null || grab.GetComponentInParent<MachineGrowerBase>() ||
            grab.GetComponentInParent<MachineAutoCrafter>() ||
            (item != null && (item.HasLinkedInventory() || FarmOutput.TryGetValue(item, out _))))
            return PickupSource.Protected;

        var container = grab.GetComponentInParent<GroupNetworkContainer>();
        var scene = grab.GetComponentInParent<WorldObjectFromScene>();
        var root = item?.GetGameObject();
        if (!scene && root) scene = root.GetComponent<WorldObjectFromScene>();
        if (!container && scene && PickupFilters.IsGrowable(id)) return PickupSource.Growable;

        // GrowthProxy is attached to generic network objects too. A positive
        // growth value marks a live object that did not pass the wild-source check.
        var growth = container ? container.GetComponent<GrowthProxy>() : grab.GetComponentInParent<GrowthProxy>();
        if ((item != null && item.GetGrowth() > 0f) || (growth && growth.GetGrowth() > 0f))
            return PickupSource.Protected;
        return PickupSource.World;
    }

    bool AllowedLoose(ActionGrabable grab, WorldObject item, string id)
    {
        switch (ClassifyLoose(grab, item, id))
        {
            case PickupSource.Growable:
                if (pickupFilters.AllowsGrowth(id)) return true;
                growthFiltered++;
                break;
            case PickupSource.World:
                if (looseOption.Value && Allowed(id)) return true;
                skippedFilter++;
                break;
            default:
                protectedItems++;
                break;
        }
        reportPending = true;
        return false;
    }

    bool Allowed(string id) => id != null && !PickupFilters.IsProtected(id) && (target == null || id == target) &&
        (allow.Length > 0 ? Array.IndexOf(allow, id) >= 0 : Array.IndexOf(deny, id) < 0);

    WorldObject Eligible(ActionMinable node)
    {
        if (!node || !node.gameObject.activeInHierarchy || Mining(node) ||
            node.GetComponentInParent<MachineAutoCrafter>())
        {
            skippedNode++;
            return null;
        }
        if ((node.transform.position - player.transform.position).sqrMagnitude > maxRange * maxRange)
        {
            skippedRange++;
            return null;
        }
        var equipment = RequiredEquipment(node);
        if (equipment != DataConfig.EquipableType.Null)
        {
            var equipped = player.GetPlayerEquipment();
            var equippedInventory = equipped ? equipped.GetInventory() : null;
            if (equippedInventory == null || PlayerEquipment.GetEquipmentValue(equipment, equippedInventory) <= 0)
            {
                skippedEquipment++;
                return null;
            }
        }
        if (IsDisplayModel(node)) return null;
        var ownership = node.GetComponentInParent<OwnershipSwitcher>();
        var associated = node.GetComponentInParent<WorldObjectAssociated>();
        var item = associated ? associated.GetWorldObject() : null;
        if ((ownership && ownership.GetIsLocked()) || item == null || !item.GetIsPlaced() ||
            item.GetIsLockedInInventory() || !WorldObjectsHandler.Instance ||
            !ReferenceEquals(WorldObjectsHandler.Instance.GetWorldObjectViaId(item.GetId()), item))
        {
            skippedNode++;
            return null;
        }
        var group = item.GetGroup();
        string groupId = group?.GetId();
        if (!Allowed(groupId))
        {
            skippedFilter++;
            return null;
        }
        return item;
    }

    void ReportError(Exception exception)
    {
        ClearScan();
        if (++errors == 1) log.LogError("Guest inventory guard error: " + exception);
        reportPending = true;
    }
}
