using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using SpaceCraft;
using Unity.Netcode;

namespace TradeRocketStacks
{
    [BepInPlugin(Id, "Trade Rocket Stacks", "1.0.0")]
    [BepInDependency(StackingId, "2.0.7")]
    [BepInDependency(MenuId, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("local.planetcrafter.storagelimits", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class TradeRocketStacksPlugin : BaseUnityPlugin
    {
        private const string Id = "local.planetcrafter.traderocketstacks";
        private const string StackingId = "com.frozenshtoldts.inventorystacking";
        private const string MenuId = "modconfmenu";
        private static readonly Func<Group, int> TradePrice = group => group.GetTradeValue();

        private static TradeRocketStacksPlugin active;
        private Harmony patch;
        private BulkFeed bulkFeed;
        private TradeRouteWindow routeWindow;
        private ConfigEntry<int> stackSize;
        private ConfigEntry<bool> enabledSetting;
        private Func<Inventory, int> effectiveCapacity;
        private FieldInfo rocketInventory;
        private long clicks, expanded, full, bounded, invalid, guests, skipped, errors;

        // Capture only a size overridden for this click. Finalize even if vanilla
        // or another mod throws while processing the click.
        private struct ClickScope
        {
            internal bool Changed;
            internal int OriginalSize;
        }

        private void Awake()
        {
            enabledSetting = Config.Bind("General", "Enabled", true, "Allow stacked purchase orders on the host's Trade Rocket.");
            try
            {
                if (!BindInstalledStacking())
                {
                    Logger.LogWarning("Trade Rocket Stacks inactive. Expected Inventory Stacking 2.0.7 or the reviewed 2.0.8 build with capacity hooks.");
                    return;
                }
                bulkFeed = new BulkFeed(Config, Logger, stackSize, effectiveCapacity);
                RegisterRouteEditor();
                MethodInfo click = FindPurchaseHook();
                if (click == null)
                {
                    Logger.LogWarning("Stacked purchases inactive. The Trade window changed or another mod already changes its purchase handler.");
                    return;
                }
                patch = new Harmony(Id);
                active = this;
                patch.Patch(click,
                    prefix: new HarmonyMethod(typeof(TradeRocketStacksPlugin), nameof(BeforePurchase)) { priority = Priority.Last },
                    finalizer: new HarmonyMethod(typeof(TradeRocketStacksPlugin), nameof(RestoreWindowSize)));
                Logger.LogInfo($"Trade Rocket Stacks ready for host orders. Per-order item limit={TradeOrderCapacity.MaximumOrderItems}.");
            }
            catch (Exception ex)
            {
                patch?.UnpatchSelf();
                patch = null;
                active = null;
                Logger.LogWarning($"Trade Rocket Stacks could not attach. {ex.GetType().Name}");
            }
        }

        private void RegisterRouteEditor()
        {
            if (!Chainloader.PluginInfos.TryGetValue(MenuId, out PluginInfo menu) || menu.Instance == null)
                return;
            try
            {
                routeWindow = TradeRouteMenu.Register(Id, Config, Logger);
                if (routeWindow != null)
                    Logger.LogInfo("Configure Bulk Feed action registered with ModConfMenu.");
                else
                    Logger.LogWarning("ModConfMenu did not register the Bulk Feed action.");
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Bulk Feed editor could not register with ModConfMenu. {ex.GetType().Name}");
            }
        }

        private MethodInfo FindPurchaseHook()
        {
            var click = AccessTools.DeclaredMethod(typeof(UiWindowTrade), "OnClickButtons", new[] { typeof(UiGroupLine), typeof(Group), typeof(int) });
            rocketInventory = AccessTools.DeclaredField(typeof(MachineRocketBackAndForth), "_inventory");
            if (click?.ReturnType != typeof(void) || rocketInventory?.FieldType != typeof(Inventory) ||
                AccessTools.DeclaredField(typeof(UiWindowTrade), "_inventorySize")?.FieldType != typeof(int) ||
                AccessTools.DeclaredField(typeof(UiWindowTrade), "_groupsWithNumber")?.FieldType != typeof(Dictionary<Group, int>) ||
                AccessTools.DeclaredField(typeof(UiWindowTrade), "_machineRocketBackAndForth")?.FieldType != typeof(MachineRocketBackAndForth))
                return null;

            var patches = Harmony.GetPatchInfo(click);
            if (patches != null && (patches.Prefixes.Count > 0 || patches.Transpilers.Count > 0))
                return null;
            return click;
        }

        private bool BindInstalledStacking()
        {
            if (!Chainloader.PluginInfos.TryGetValue(StackingId, out PluginInfo stacking) ||
                stacking.Instance == null ||
                !InventoryStackingBuild.Supports(stacking.Metadata.Version, stacking.Instance.GetType().Module.ModuleVersionId) ||
                !stacking.Instance.Config.TryGetEntry("General", "MaxStackSize", out stackSize))
                return false;

            Assembly stackingAssembly = stacking.Instance.GetType().Assembly;
            var fullCheck = AccessTools.DeclaredMethod(typeof(Inventory), "IsFull", Type.EmptyTypes);
            var fullPatch = fullCheck == null ? null : Harmony.GetPatchInfo(fullCheck);
            if (fullPatch == null || !fullPatch.Prefixes.Any(entry =>
                entry.PatchMethod.Name == "Prefix_IsFull" && entry.PatchMethod.DeclaringType.Assembly == stackingAssembly))
                return false;

            Type capacityType = stackingAssembly.GetType("PlanetCrafterInventoryStacking.InventoryPatches");
            if (capacityType == null)
                return false;
            var capacityMethod = AccessTools.DeclaredMethod(capacityType, "MaxItemCapacity", new[] { typeof(Inventory) });
            if (capacityMethod?.ReturnType != typeof(int) || !capacityMethod.IsStatic)
                return false;
            effectiveCapacity = (Func<Inventory, int>)capacityMethod.CreateDelegate(typeof(Func<Inventory, int>));
            return true;
        }

        private static bool BeforePurchase(Group __1, int __2, bool __runOriginal,
            MachineRocketBackAndForth ____machineRocketBackAndForth,
            Dictionary<Group, int> ____groupsWithNumber,
            ref int ____inventorySize,
            out ClickScope __state)
        {
            __state = default;
            TradeRocketStacksPlugin plugin = active;
            if (plugin == null || !__runOriginal || __2 <= 0)
                return true;

            plugin.clicks++;
            try
            {
                NetworkManager network = NetworkManager.Singleton;
                if (network == null || !network.IsServer)
                {
                    if (++plugin.guests == 1)
                        plugin.Logger.LogInfo("Stacked orders are available on the host's Trade screen.");
                    return true;
                }

                int slots = ____inventorySize;
                int stack = plugin.stackSize.Value;
                if (!plugin.enabledSetting.Value || slots <= 0 || stack <= 1 ||
                    !____machineRocketBackAndForth || !(____machineRocketBackAndForth is MachineRocketBackAndForthTrade) ||
                    ____groupsWithNumber == null || __1 == null ||
                    !(plugin.rocketInventory.GetValue(____machineRocketBackAndForth) is Inventory inventory) ||
                    inventory.GetSize() != slots || plugin.effectiveCapacity(inventory) != (long)slots * stack)
                {
                    plugin.skipped++;
                    return true;
                }

                var decision = TradeOrderCapacity.Check(____groupsWithNumber, __1, __2, slots, stack, TradePrice, out int currentCount);
                switch (decision)
                {
                    case OrderCapacityResult.NoSpace:
                        plugin.full++;
                        return false;
                    case OrderCapacityResult.OrderLimit:
                        if (++plugin.bounded == 1)
                            plugin.Logger.LogInfo($"Trade order reached the {TradeOrderCapacity.MaximumOrderItems}-item limit.");
                        return false;
                    case OrderCapacityResult.Invalid:
                        if (++plugin.invalid == 1)
                            plugin.Logger.LogWarning("Trade order rejected because its quantities or total cost were out of range.");
                        return false;
                    default:
                        if (currentCount >= slots)
                        {
                            __state = new ClickScope { Changed = true, OriginalSize = slots };
                            ____inventorySize = currentCount + 1;
                            plugin.expanded++;
                        }
                        return true;
                }
            }
            catch (Exception ex)
            {
                if (++plugin.errors == 1)
                    plugin.Logger.LogWarning($"Trade order capacity check failed. {ex.GetType().Name}");
                return false;
            }
            finally
            {
                if (plugin.clicks == 1 || plugin.clicks % 100 == 0)
                    plugin.Report();
            }
        }

        private static Exception RestoreWindowSize(Exception __exception, ref int ____inventorySize, ClickScope __state)
        {
            if (__state.Changed)
                ____inventorySize = __state.OriginalSize;
            return __exception;
        }

        private void Report()
        {
            Logger.LogInfo($"Trade purchases checked={clicks} expanded={expanded} full={full} orderLimit={bounded} invalid={invalid} guest={guests} skipped={skipped} failed={errors}.");
        }

        private void Update()
        {
            routeWindow?.Tick();
            bulkFeed?.Tick();
        }

        private void OnGUI() => routeWindow?.Draw();

        private void OnDestroy()
        {
            bulkFeed?.Dispose();
            if (routeWindow != null)
            {
                routeWindow.Dispose();
                TradeRouteMenu.Unregister(Id);
            }
            if (patch == null)
                return;
            patch.UnpatchSelf();
            active = null;
            Report();
        }
    }
}
