using System;
using System.Collections.Generic;
using PlanetCrafterPlayerSync;

int count = 0;
void Check(bool ok, string name)
{
    if (!ok)
        throw new InvalidOperationException(name);
    count++;
}

Check(PowerReadout.Format("45962 kW - 42190 kW = 3772 kW") == "42190 kW / 45962 kW", "HUD power usage");
Check(PowerReadout.Format("0 kW - 42 kW = -42 kW") == "42 kW / 0 kW", "power shortage");
Check(PowerReadout.Format("0 kW - 0 kW = 0 kW") == "0 kW / 0 kW", "no generation");
foreach (string row in new string[] { null, "", "12 kW / 25 kW", "3 kW - 4 kW = 5 kW", "other", "1 kW - 2 kW = kW" })
    Check(PowerReadout.Format(row) == row, "foreign or missing power row");

var craft208 = new Guid("6625302e-e46d-4e33-b4dc-33fb68f79b4f");
Check(CollisionPolicy.ReviewedStacking208("2.0.8", craft208), "reviewed Stacking pair");
Check(!CollisionPolicy.ReviewedStacking208("2.0.8", Guid.Empty), "unknown rebuild");
Check(!CollisionPolicy.ReviewedStacking208("2.0.9", craft208), "unreviewed release");
Check(!CollisionPolicy.ReviewedInventoryStacking(craft208), "keep Steam settings review separate");
Check(CollisionPolicy.ReviewedInventoryGuardModule(craft208), "reviewed watchdog module");
Check(CollisionPolicy.ReviewedInventoryPrefetch(craft208, 273), "reviewed prefetch");
Check(!CollisionPolicy.ReviewedInventoryPrefetch(craft208, 274), "changed 2.0.8 prefetch");
Check(CollisionPolicy.Craft(true, true, true, true, true), "craft pair active");
Check(!CollisionPolicy.Craft(false, true, true, true, true), "craft opt-out");
Check(!CollisionPolicy.Craft(true, false, true, true, true), "partial registration must stay inactive");
Check(!CollisionPolicy.Craft(true, true, false, true, true), "standalone craft disabled");
Check(!CollisionPolicy.Craft(true, true, true, false, true), "stacking disabled");
Check(!CollisionPolicy.Craft(true, true, true, true, false), "remote craft disabled");

Check(CollisionPolicy.Stash(true, true, true, true, 26, 26), "shared L key");
Check(!CollisionPolicy.Stash(false, true, true, true, 26, 26), "stash opt-out");
Check(!CollisionPolicy.Stash(true, false, true, true, 26, 26), "stash hook missing");
Check(!CollisionPolicy.Stash(true, true, false, true, 26, 26), "quick store disabled");
Check(!CollisionPolicy.Stash(true, true, true, false, 26, 26), "quick stash disabled");
Check(!CollisionPolicy.Stash(true, true, true, true, 26, 25), "distinct keys preserved");
Check(!CollisionPolicy.Stash(true, true, true, true, 0, 0), "unbound keys preserved");

Check(CollisionPolicy.GridScale(true, true, 1, 0.75f) == 1f, "minimum capacity");
Check(CollisionPolicy.GridScale(true, true, 35, 0.75f) == 1f, "last affected capacity");
Check(CollisionPolicy.GridScale(true, true, 36, 0.75f) == 0.75f, "large container scale preserved");
Check(CollisionPolicy.GridScale(true, true, 0, 0.75f) == 0.75f, "unknown capacity preserved");
Check(CollisionPolicy.GridScale(false, true, 35, 0.75f) == 0.75f, "grid opt-out");
Check(CollisionPolicy.GridScale(true, false, 35, 0.75f) == 0.75f, "missing winner leaves scale alone");

bool remoteGuest = CollisionPolicy.RemoteInventoryGuest(true, true, true, false, false);
Check(remoteGuest, "connected remote guest");
Check(!CollisionPolicy.RemoteInventoryGuest(true, true, true, true, false), "host retains watchdog");
Check(!CollisionPolicy.RemoteInventoryGuest(true, false, false, true, false), "dedicated server retains watchdog");
Check(!CollisionPolicy.RemoteInventoryGuest(false, false, false, false, false), "offline game retains watchdog");
Check(!CollisionPolicy.RemoteInventoryGuest(true, true, false, false, false), "connecting guest retains watchdog");
Check(!CollisionPolicy.RemoteInventoryGuest(true, true, true, false, true), "guest shutdown retains watchdog");
Check(!CollisionPolicy.PreserveGuestCallbacks(false, true, remoteGuest, 2), "guest watchdog opt-out");
Check(!CollisionPolicy.PreserveGuestCallbacks(true, false, remoteGuest, 2), "unverified watchdog retains original behavior");
Check(!CollisionPolicy.PreserveGuestCallbacks(true, true, false, 2), "host FIFO does not trigger guard");
Check(!CollisionPolicy.PreserveGuestCallbacks(true, true, remoteGuest, 0), "empty guest FIFO resets watchdog");
Check(CollisionPolicy.PreserveGuestCallbacks(true, true, remoteGuest, 1), "protect one guest callback");

var callbacks = new Queue<Action<bool>>();
int accepted = 0;
callbacks.Enqueue(null); // The game also queues placeholders for replies without callbacks.
callbacks.Enqueue(ok => { if (ok) accepted++; });
int watchdogObservations = 0;
for (int i = 0; i < 8; i++)
    if (!CollisionPolicy.PreserveGuestCallbacks(true, true, remoteGuest, callbacks.Count) &&
        ++watchdogObservations >= 4)
        callbacks.Clear();
Check(callbacks.Count == 2, "delayed host preserves both entries in FIFO");
Check(callbacks.Dequeue() == null, "placeholder stays first in the FIFO");
callbacks.Dequeue()(true);
Check(accepted == 1 && callbacks.Count == 0, "delayed success reaches its original callback");
Check(!CollisionPolicy.PreserveGuestCallbacks(true, true, remoteGuest, callbacks.Count), "original watchdog can reset after replies");

// Replay the two recorded clear/reply sequences. A zero reply count keeps the
// first batch outstanding until the second batch has also reached the watchdog.
// These are queue shapes, not item identities or a prediction of network timing.
void ReplayGuestBursts((int pending, int replies)[] steps, int expected, bool protect)
{
    var queue = new Queue<Action<bool>>();
    int requested = 0, replied = 0, missing = 0, delivered = 0, expectedCallbacks = 0;
    bool ordered = true, pauseRefused = true;
    foreach (var (pending, replies) in steps)
    {
        for (int i = 0; i < pending; i++)
        {
            int request = requested++;
            if (request % 7 == 0)
                queue.Enqueue(null);
            else
            {
                expectedCallbacks++;
                queue.Enqueue(result =>
                {
                    ordered &= request == replied && result == (request % 3 != 0);
                    delivered++;
                });
            }
        }
        // Exercise the exact decision at a point where the original mod clears.
        if (!CollisionPolicy.PreserveGuestCallbacks(protect, true, remoteGuest, queue.Count))
            queue.Clear();
        for (int i = 0; i < replies; i++, replied++)
        {
            if (!queue.TryDequeue(out var callback))
            {
                missing++;
                continue;
            }
            callback?.Invoke(replied % 3 != 0);
            if (queue.Count > 0)
                pauseRefused &= !CollisionPolicy.SafeGuestWatchdogRestore(remoteGuest, queue.Count);
        }
    }
    Check(requested == expected && replied == expected && queue.Count == 0, "all scheduled replies accounted for");
    Check(missing == (protect ? 0 : expected), "watchdog reproduces or prevents the recorded queue shortfall");
    Check(ordered && delivered == (protect ? expectedCallbacks : 0), "one ordered result per non-placeholder callback");
    Check(pauseRefused && CollisionPolicy.SafeGuestWatchdogRestore(remoteGuest, queue.Count),
        "watchdog restoration waits for all pending replies");
}

foreach (bool protect in new[] { false, true })
{
    ReplayGuestBursts(new[] { (200, 0), (200, 400), (1, 1) }, 401, protect);
    ReplayGuestBursts(new[] { (1, 1), (160, 160), (160, 160), (1, 1) }, 322, protect);
}

Check(CollisionPolicy.ReviewedInventoryWatchdog(242, 2, 2, 1, 1), "known watchdog shape");
Check(!CollisionPolicy.ReviewedInventoryWatchdog(243, 2, 2, 1, 1), "changed watchdog length");
Check(!CollisionPolicy.ReviewedInventoryWatchdog(242, 1, 2, 1, 1), "wrong queue field reads");
Check(!CollisionPolicy.ReviewedInventoryWatchdog(242, 2, 1, 1, 1), "unexpected count calls");
Check(!CollisionPolicy.ReviewedInventoryWatchdog(242, 2, 2, 0, 1), "missing clear call");
Check(!CollisionPolicy.ReviewedInventoryWatchdog(242, 2, 2, 1, 0), "missing layout refresh");

var architectModule = new Guid("cc511196-72f9-46f8-83cb-6a365d38a51a");
var stackingModule = new Guid("9d79134e-7ea7-4466-a646-8f9ebbe003d6");
Check(CollisionPolicy.ReviewedArchitectGhost(architectModule, 35, 13), "reviewed ARCHITECT preview and Unity predicate");
Check(!CollisionPolicy.ReviewedArchitectGhost(stackingModule, 35, 13), "unreviewed ARCHITECT module");
Check(!CollisionPolicy.ReviewedArchitectGhost(architectModule, 36, 13), "changed ARCHITECT helper");
Check(!CollisionPolicy.ReviewedArchitectGhost(architectModule, 35, 14), "changed game ghost predicate");
Check(CollisionPolicy.ReviewedInventoryPrefetch(stackingModule, 273), "reviewed Inventory Stacking prefetch");
Check(!CollisionPolicy.ReviewedInventoryPrefetch(architectModule, 273), "unreviewed prefetch module");
Check(!CollisionPolicy.ReviewedInventoryPrefetch(stackingModule, 274), "changed prefetch method");
Check(!CollisionPolicy.SkipUnavailableUnityObject(false, true, true, false), "life cycle guard opt-out");
Check(!CollisionPolicy.SkipUnavailableUnityObject(true, false, false, false), "unverified life cycle guard");
Check(CollisionPolicy.SkipUnavailableUnityObject(true, true, false, false), "missing builder or player manager");
Check(CollisionPolicy.SkipUnavailableUnityObject(true, true, true, false), "destroyed ghost or local player");
Check(!CollisionPolicy.SkipUnavailableUnityObject(true, true, true, true), "next live preview or prefetch proceeds normally");

Console.WriteLine($"{count} collision policy checks passed.");
int beforeBindings = count;
BindingPolicyChecks.Run(Check);
Console.WriteLine($"{count - beforeBindings} binding policy checks passed.");
