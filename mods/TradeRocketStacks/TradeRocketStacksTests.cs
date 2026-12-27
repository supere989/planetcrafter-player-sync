using System;
using System.Collections.Generic;
using TradeRocketStacks;

internal static class TradeRocketStacksTests
{
    private static int passed;
    private static int failed;
    private static readonly Func<string, int> Price = item => item == "expensive" ? int.MaxValue : 5;

    private static void Check(string name, OrderCapacityResult wanted, int oldCount,
        Dictionary<string, int> order, string item, int delta = 1, int slots = 25, int stackSize = 100)
    {
        int prior = order.Count;
        int quantity = order.TryGetValue(item, out int value) ? value : 0;
        var got = TradeOrderCapacity.Check(order, item, delta, slots, stackSize, Price, out int count);
        bool unchanged = order.Count == prior && (order.TryGetValue(item, out value) ? value : 0) == quantity;
        if (got != wanted || count != oldCount || !unchanged)
        {
            Console.Error.WriteLine($"FAIL {name}. Decision={got} previous={count} orderPreserved={unchanged}");
            failed++;
            return;
        }
        Console.WriteLine($"PASS {name}");
        passed++;
    }

    internal static int Main()
    {
        var reviewed = new Guid("6625302e-e46d-4e33-b4dc-33fb68f79b4f");
        if (!InventoryStackingBuild.Supports(new Version("2.0.7"), Guid.Empty) ||
            !InventoryStackingBuild.Supports(new Version("2.0.8"), reviewed) ||
            InventoryStackingBuild.Supports(new Version("2.0.8"), Guid.Empty) ||
            InventoryStackingBuild.Supports(new Version("2.0.9"), reviewed) ||
            InventoryStackingBuild.Supports(new Version("2.0.8.1"), reviewed))
            throw new Exception("Unexpected Inventory Stacking build decision");

        Check("first order item", OrderCapacityResult.Allowed, 0, new Dictionary<string, int>(), "seed");
        Check("twenty-sixth item exceeds the vanilla limit", OrderCapacityResult.Allowed, 25,
            new Dictionary<string, int> { ["seed"] = 25 }, "seed");
        Check("fill an existing partial slot", OrderCapacityResult.Allowed, 199,
            new Dictionary<string, int> { ["seed"] = 99, ["insect"] = 100 }, "seed", slots: 2);
        Check("another type requires a new slot", OrderCapacityResult.NoSpace, 0,
            new Dictionary<string, int> { ["seed"] = 99, ["insect"] = 50 }, "fuse", slots: 2);
        Check("overflow one type into another slot", OrderCapacityResult.NoSpace, 0,
            new Dictionary<string, int> { ["seed"] = 100, ["insect"] = 50 }, "seed", slots: 2);
        Check("use a second slot when space remains", OrderCapacityResult.Allowed, 100,
            new Dictionary<string, int> { ["seed"] = 100 }, "seed", slots: 2);
        Check("zero count entries use no slots", OrderCapacityResult.Allowed, 100,
            new Dictionary<string, int> { ["seed"] = 100, ["insect"] = 0 }, "seed", slots: 2);
        Check("evaluate actual delta", OrderCapacityResult.NoSpace, 0,
            new Dictionary<string, int> { ["seed"] = 99 }, "seed", delta: 2, slots: 1);
        Check("new entries require the original plus-one action", OrderCapacityResult.Invalid, 0,
            new Dictionary<string, int>(), "seed", delta: 2);
        Check("maximum order exactly", OrderCapacityResult.Allowed, 499,
            new Dictionary<string, int> { ["seed"] = 499 }, "seed");
        Check("reject an order beyond the limit", OrderCapacityResult.OrderLimit, 0,
            new Dictionary<string, int> { ["seed"] = 500 }, "seed");
        Check("preserve signed int token totals", OrderCapacityResult.Invalid, 0,
            new Dictionary<string, int> { ["expensive"] = 1 }, "seed");
        Check("reject negative quantity", OrderCapacityResult.Invalid, 0,
            new Dictionary<string, int> { ["seed"] = -1 }, "seed");
        Check("reject quantity overflow", OrderCapacityResult.Invalid, 0,
            new Dictionary<string, int> { ["seed"] = int.MaxValue }, "seed");
        Check("disabled stacking", OrderCapacityResult.Invalid, 0,
            new Dictionary<string, int> { ["seed"] = 1 }, "seed", stackSize: 1);
        Console.WriteLine($"{passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }
}
