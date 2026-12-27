using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using SpaceCraft;
using Unity.Netcode;
using UnityEngine;

static class Program
{
    private static int count;
    private static readonly Vector3 RealPosition = new(20, 5, -10);
    private static readonly Vector3 StoredPosition = default;

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        count++;
    }

    private static void Lifecycle(GuestCraftPreview guard, string method) =>
        typeof(GuestCraftPreview).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(guard, null);

    private static void Expected(WorldObject chest, int id, Vector3 position, string scenario)
    {
        Check(GuestCraftPreview.ReadInventoryId(chest) == id, scenario + " inventory");
        Check(GuestCraftPreview.ReadPosition(chest) == position, scenario + " position");
    }

    private static void Main()
    {
        var guard = new GuestCraftPreview();
        var settings = new ConfigEntry<bool> { Value = true };
        var provider = new BaseUnityPlugin();
        provider.Config.Entry = settings;
        Chainloader.PluginInfos[GuestCraftPreview.Stacking] = new PluginInfo
        {
            Instance = provider, Version = new Version("2.0.8")
        };
        Lifecycle(guard, "Awake");
        Check(Harmony.Installed == 0, "unreviewed 2.0.8 module stays inactive");
        Chainloader.PluginInfos[GuestCraftPreview.Stacking].Version = new Version("2.0.7");
        Lifecycle(guard, "Awake");
        Check(Harmony.Installed == 1, "supported helper registered");

        var manager = new NetworkManager();
        NetworkManager.Singleton = manager;
        var storage = new InventoriesHandler();
        InventoriesHandler.Instance = storage;
        var inventory = new Inventory { Id = 41 };
        storage.Cached[41] = inventory;
        var proxy = new InventoryAssociatedProxy();
        proxy.transform.position = RealPosition;
        var chest = new WorldObject
        {
            Group = new Group { Id = "Container1" },
            SceneObject = new GameObject { Component = proxy },
            StoredPosition = StoredPosition
        };

        Expected(chest, 0, StoredPosition, "unopened chest");
        proxy.Confirm(chest, 41);
        Expected(chest, 41, RealPosition, "opened guest chest");
        chest.Group.Id = "Container2";
        Expected(chest, 41, RealPosition, "opened guest locker");
        Check(chest.Link == 0 && chest.StoredPosition == StoredPosition, "lookup leaves original chest intact");
        chest.Group.Id = "Machine";
        Expected(chest, 0, StoredPosition, "non-storage");
        chest.Group.Id = "Container1";

        chest.Link = 19;
        Expected(chest, 19, StoredPosition, "vanilla linked storage");
        chest.Link = 0;
        settings.Value = false;
        Expected(chest, 0, StoredPosition, "remote crafting off");
        settings.Value = true;
        NetworkManager.Singleton = null;
        Expected(chest, 0, StoredPosition, "solo");
        NetworkManager.Singleton = manager;
        manager.IsServer = true;
        Expected(chest, 0, StoredPosition, "host");
        manager.IsServer = false;
        manager.IsConnectedClient = false;
        Expected(chest, 0, StoredPosition, "joining");
        manager.IsConnectedClient = true;
        manager.IsListening = false;
        Expected(chest, 0, StoredPosition, "disconnecting");
        manager.IsListening = true;

        proxy.IsSpawned = false;
        Expected(chest, 0, StoredPosition, "despawned proxy");
        proxy.IsSpawned = true;
        proxy.isActiveAndEnabled = false;
        Expected(chest, 0, StoredPosition, "disabled proxy");
        proxy.isActiveAndEnabled = true;
        chest.SceneObject.activeInHierarchy = false;
        Expected(chest, 0, StoredPosition, "inactive object");
        chest.SceneObject.activeInHierarchy = true;
        proxy.SecondaryIndex = 0;
        Expected(chest, 0, StoredPosition, "secondary inventory");
        proxy.SecondaryIndex = -1;
        proxy.Confirm(new WorldObject(), 41);
        Expected(chest, 0, StoredPosition, "stale object identity");
        proxy.Confirm(chest, -1);
        Expected(chest, 0, StoredPosition, "invalid inventory ID");
        proxy.Confirm(chest, 41);
        storage.Cached.Clear();
        Expected(chest, 0, StoredPosition, "cache missing");
        storage.Cached[41] = inventory;
        inventory.Id = 17;
        Expected(chest, 0, StoredPosition, "wrong inventory identity");
        inventory.Id = 41;
        proxy.transform.position = new(float.PositiveInfinity, 5, 0);
        Expected(chest, 0, StoredPosition, "infinite position");
        proxy.transform.position = new(0, float.NaN, 0);
        Expected(chest, 0, StoredPosition, "NaN position");
        proxy.transform.position = RealPosition;

        var idGetter = typeof(WorldObject).GetMethod("GetLinkedInventoryId");
        var positionGetter = typeof(WorldObject).GetMethod("GetPosition");
        var idCall = new CodeInstruction(OpCodes.Callvirt, idGetter);
        var positionCall = new CodeInstruction(OpCodes.Call, positionGetter);
        idCall.labels.Add(1);
        positionCall.labels.Add(2);
        var intact = GuestCraftPreview.RewriteLookup(new[] { idCall }).Single();
        Check(intact.opcode == OpCodes.Callvirt && Equals(intact.operand, idGetter),
            "missing position call leaves ID read unchanged");
        var duplicates = GuestCraftPreview.RewriteLookup(new[] { idCall, positionCall, positionCall }).ToArray();
        Check(Equals(duplicates[1].operand, positionGetter) && Equals(duplicates[0].operand, idGetter),
            "duplicate positions leave both reads unchanged");
        var patched = GuestCraftPreview.RewriteLookup(new[] { idCall, positionCall }).ToArray();
        Check(patched[0].labels.Single() == 1 && patched[1].labels.Single() == 2,
            "getter replacements retain labels");
        Check(EmitLookup<int>(patched[0])(chest) == 41, "rewritten ID call produces host-confirmed ID");
        Check(EmitLookup<Vector3>(patched[1])(chest) == RealPosition, "rewritten position call produces scene position");
        Lifecycle(guard, "Update");
        Check(guard.Logger.Messages.Any(message => message.Contains("skippedUnconfirmed=")), "skip ledger visible");
        Lifecycle(guard, "OnDestroy");
        Check(Harmony.Installed == 0, "guard releases its patch");
        Console.WriteLine(count + " guest crafting checks passed");
    }

    private static Func<WorldObject, T> EmitLookup<T>(CodeInstruction instruction)
    {
        var method = new DynamicMethod("GuestLookup", typeof(T), new[] { typeof(WorldObject) });
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(instruction.opcode, (MethodInfo)instruction.operand);
        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<Func<WorldObject, T>>();
    }
}
