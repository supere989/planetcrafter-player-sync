using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using SpaceCraft;
using Unity.Netcode;
using UnityEngine;

[BepInPlugin(Id, "Guest Craft Preview", "0.1.0")]
[BepInDependency(Stacking)]
public sealed class GuestCraftPreview : BaseUnityPlugin
{
    internal const string Id = "local.planetcrafter.guestcraftpreview";
    internal const string Stacking = "com.frozenshtoldts.inventorystacking";

    private static readonly MethodInfo InventoryGetter = AccessTools.DeclaredMethod(
        typeof(WorldObject), nameof(WorldObject.GetLinkedInventoryId), Type.EmptyTypes);
    private static readonly MethodInfo PositionGetter = AccessTools.DeclaredMethod(
        typeof(WorldObject), nameof(WorldObject.GetPosition), Type.EmptyTypes);

    private static ConfigEntry<bool> remoteCraft;
    private static FieldInfo proxyWorldObject;
    private static FieldInfo proxyInventoryId;
    private static bool matched;
    private static long missingProxy, unconfirmed, inventoryUnavailable, invalidPosition;
    private static long resolvedIDs, resolvedPositions;
    private long lastTotal;
    private float nextStatus;
    private Harmony harmony;

    private void Awake()
    {
        if (!Chainloader.PluginInfos.TryGetValue(Stacking, out var plugin) ||
            !plugin.Instance || !InventoryStackingBuild.Supports(plugin.Metadata.Version,
                plugin.Instance.GetType().Module.ModuleVersionId))
        {
            Logger.LogInfo("Guest crafting is inactive. Expected Inventory Stacking 2.0.7 or the reviewed 2.0.8 build.");
            return;
        }

        if (!plugin.Instance.Config.TryGetEntry("RemoteCraft", "RemoteCraftEnabled", out remoteCraft))
        {
            Logger.LogWarning("Guest crafting is inactive. Inventory Stacking's remote crafting setting was not found.");
            return;
        }

        var provider = plugin.Instance.GetType().Assembly.GetType("PlanetCrafterInventoryStacking.InventoryPatches");
        var parameterTypes = new[] { typeof(Dictionary<Group, int>), typeof(Vector3), typeof(float), typeof(Inventory) };
        var target = provider == null ? null : AccessTools.DeclaredMethod(
            provider, "FindNearbyItemsForMissing", parameterTypes);
        if (target == null || !target.IsStatic || target.ReturnType != typeof(List<(Inventory, WorldObject)>) ||
            !BindProxyFields() || InventoryGetter?.ReturnType != typeof(int) ||
            PositionGetter?.ReturnType != typeof(Vector3))
        {
            Logger.LogWarning("Guest crafting is inactive. The installed crafting or storage signatures differ.");
            return;
        }

        try
        {
            harmony = new Harmony(Id);
            matched = false;
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(GuestCraftPreview), nameof(RewriteLookup)));
            if (!matched)
            {
                Detach();
                Logger.LogWarning("Guest crafting is inactive. Expected one inventory ID read and one position read.");
                return;
            }
            Logger.LogInfo("Guest crafting reads host-confirmed inventories for opened chests and lockers.");
        }
        catch (Exception error)
        {
            Detach();
            Logger.LogWarning("Guest crafting is inactive. Crafting patch failed with " + error.GetType().Name);
        }
    }

    private static bool BindProxyFields()
    {
        proxyWorldObject = AccessTools.DeclaredField(typeof(InventoryAssociatedProxy), "_worldObject");
        proxyInventoryId = AccessTools.DeclaredField(typeof(InventoryAssociatedProxy), "_inventoryId");
        return proxyWorldObject?.FieldType == typeof(WorldObject) && proxyInventoryId?.FieldType == typeof(int);
    }

    public static IEnumerable<CodeInstruction> RewriteLookup(IEnumerable<CodeInstruction> instructions)
    {
        var code = new List<CodeInstruction>(instructions);
        var ids = code.FindAll(instruction => Calls(instruction, InventoryGetter));
        var positions = code.FindAll(instruction => Calls(instruction, PositionGetter));
        matched = ids.Count == 1 && positions.Count == 1;
        if (matched)
        {
            ReplaceCall(ids[0], nameof(ReadInventoryId));
            ReplaceCall(positions[0], nameof(ReadPosition));
        }
        return code;
    }

    private static bool Calls(CodeInstruction instruction, MethodInfo method) =>
        method != null && (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) &&
        method.Equals(instruction.operand);

    private static void ReplaceCall(CodeInstruction instruction, string method)
    {
        instruction.opcode = OpCodes.Call;
        instruction.operand = AccessTools.DeclaredMethod(typeof(GuestCraftPreview), method);
    }

    public static int ReadInventoryId(WorldObject chest)
    {
        int original = chest.GetLinkedInventoryId();
        if (original != 0 || !TryResolveOpenedChest(chest, true, out int id, out _))
            return original;
        resolvedIDs++;
        return id;
    }

    public static Vector3 ReadPosition(WorldObject chest)
    {
        if (chest.GetLinkedInventoryId() != 0 || !TryResolveOpenedChest(chest, false, out _, out Vector3 position))
            return chest.GetPosition();
        resolvedPositions++;
        return position;
    }

    // A successful game inventory read populates the proxy and the client's inventory cache.
    // Resolve both values together. Never send a request or change the world object's metadata.
    private static bool TryResolveOpenedChest(WorldObject chest, bool recordSkip, out int id, out Vector3 position)
    {
        id = 0;
        position = default;
        if (remoteCraft?.Value != true || proxyInventoryId == null || proxyWorldObject == null)
            return false;
        var manager = NetworkManager.Singleton;
        if (!manager || !manager.IsListening || !manager.IsConnectedClient || !manager.IsClient || manager.IsServer)
            return false;
        string group = chest.GetGroup()?.GetId();
        if (group != "Container1" && group != "Container2")
            return false;

        var gameObject = chest.GetGameObject();
        var proxy = gameObject && gameObject.activeInHierarchy
            ? gameObject.GetComponent<InventoryAssociatedProxy>()
            : null;
        if (!proxy || !proxy.isActiveAndEnabled || !proxy.IsSpawned ||
            !proxy.IsClient || proxy.IsServer || proxy.GetSecondaryInventoryIndex() >= 0)
        {
            if (recordSkip) missingProxy++;
            return false;
        }

        if (!ReferenceEquals(proxyWorldObject.GetValue(proxy), chest) ||
            !(proxyInventoryId.GetValue(proxy) is int candidate) || candidate <= 0)
        {
            if (recordSkip) unconfirmed++;
            return false;
        }

        var handler = InventoriesHandler.Instance;
        var inventory = handler ? handler.GetInventoryById(candidate) : null;
        if (inventory == null || inventory.GetId() != candidate)
        {
            if (recordSkip) inventoryUnavailable++;
            return false;
        }

        Vector3 currentPosition = proxy.transform.position;
        if (!IsFinite(currentPosition.x) || !IsFinite(currentPosition.y) || !IsFinite(currentPosition.z))
        {
            if (recordSkip) invalidPosition++;
            return false;
        }

        id = candidate;
        position = currentPosition;
        return true;
    }

    private static bool IsFinite(float coordinate) => !float.IsNaN(coordinate) && !float.IsInfinity(coordinate);

    private void Update()
    {
        if (harmony == null)
            return;
        long total = missingProxy + unconfirmed + inventoryUnavailable + invalidPosition + resolvedIDs + resolvedPositions;
        if (total == lastTotal || Time.unscaledTime < nextStatus)
            return;
        lastTotal = total;
        nextStatus = Time.unscaledTime + 15f;
        Logger.LogInfo($"linkedIDsRead={resolvedIDs} positionsRead={resolvedPositions} " +
            $"skippedProxy={missingProxy} skippedUnconfirmed={unconfirmed} " +
            $"skippedInventoryUnavailable={inventoryUnavailable} skippedInvalidPosition={invalidPosition}");
    }

    private void Detach()
    {
        harmony?.UnpatchSelf();
        harmony = null;
    }

    private void OnDestroy() => Detach();
}
