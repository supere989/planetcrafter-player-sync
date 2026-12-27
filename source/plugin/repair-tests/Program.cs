using System;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using PlanetCrafterPlayerSync;

internal static class Program
{
    private const string FixtureDigest = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string CallbackEmpty = "InvalidOperationException: Queue empty.\n" +
        "System.Collections.Generic.Queue`1[T].Dequeue ()\n" +
        "(wrapper dynamic-method) SpaceCraft.InventoriesHandler.DMD<SpaceCraft.InventoriesHandler::AddOrRemoveItemClientRpc>";
    private const string GhostDestroyed = "NullReferenceException: Object reference not set to an instance of an object.\n" +
        "ARCHITECT.StructuredDeployment.ReflectionHelper.GetGhostGameObject\n" +
        "ARCHITECT.StructuredDeployment.DeploymentManager.IsPanelConstrained";
    private const string PrefetchDestroyed = "MissingReferenceException: This object was destroyed.\n" +
        "PlanetCrafterInventoryStacking.InventoryPatches.PrefetchNearbyContainerInventories\n" +
        "PlanetCrafterInventoryStacking.InventoryPatches+<RemoteCraftPrefetchLoop>d__348.MoveNext";
    private const string StorageIterator =
        "StorageCustomization.BepInExPlugin+InventoryDisplayer_TrueRefreshContent_Patch+<WaitAndFixDisplay>d__1";
    private const string StorageRefresh = "NullReferenceException: Object reference not set to an instance of an object.\n" +
        "(wrapper dynamic-method) " + StorageIterator + ".DMD<" + StorageIterator + "::MoveNext> ()\n" +
        "UnityEngine.SetupCoroutine.InvokeMoveNext (System.Collections.IEnumerator enumerator, System.IntPtr returnValueAddress)";
    private static int passed;

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
        passed++;
    }

    private static int Main(string[] arguments)
    {
        var catalog = LiveRepairCatalog.Load();
        if (arguments.Length == 1 && arguments[0] == "--catalog-sha256")
        {
            Console.WriteLine(catalog.Digest);
            return 0;
        }
        Catalog(catalog);
        Signals();
        EmptyGridSignals();
        WorldPolicy();
        StorageLifetimePolicy();
        DroneDeliveryPolicyChecks.Run(Check);
        EmptyGridChecks.Run(Check);
        Check(CollisionPolicy.SafeGuestWatchdogRestore(true, 0), "Guest can restore the original watchdog when drained.");
        Check(!CollisionPolicy.SafeGuestWatchdogRestore(true, 1), "A pending callback blocks voluntary withdrawal.");
        Check(!CollisionPolicy.SafeGuestWatchdogRestore(true, null), "An unreadable queue blocks voluntary withdrawal.");
        Check(CollisionPolicy.SafeGuestWatchdogRestore(false, null), "Other roles are unaffected by the guest queue.");
        Console.WriteLine($"{passed} live repair checks passed.");
        return 0;
    }

    private static void WorldPolicy()
    {
        var manager = new object();
        var saved = new object();
        var player = new object();
        var established = new LiveRepairWorldIdentity(manager, saved, 0, player);
        Check(established.SameLivePlayer(new LiveRepairWorldIdentity(manager, saved, 0, player)),
            "A zero-valued session is a valid established identity.");
        Check(!established.SameWorld(new LiveRepairWorldIdentity(manager, saved, 1, player)),
            "A new session ID on the same save object is a boundary.");
        Check(!established.SameWorld(new LiveRepairWorldIdentity(manager, new object(), 0, player)),
            "A replacement saved world is a boundary.");
        Check(!established.SameWorld(new LiveRepairWorldIdentity(new object(), saved, 0, player)),
            "A replacement network manager is a boundary.");
        var respawn = new LiveRepairWorldIdentity(manager, saved, 0, new object());
        Check(established.SameWorld(respawn) && !established.SameLivePlayer(respawn),
            "A controller change retires prior authorization independently of world identity.");

        var sample = new LiveRepairWorldSample
        {
            SceneValid = true, NetworkReady = true, Server = true, Host = true, WorldReady = true,
            PlayerReady = true, Online = true, SameEstablishedWorld = true
        };
        for (int i = 0; i < 3; i++)
        {
            var ordinary = LiveRepairWorldPolicy.Observe(sample, "host");
            Check(ordinary.Role == "host" && ordinary.Authorize && !ordinary.PreserveDuringLoad,
                "Host is ready between repeated sector loads.");
            sample.GenericLoading = true;
            var retained = LiveRepairWorldPolicy.Observe(sample, "host");
            Check(retained.Role == "host" && !retained.Authorize && !retained.AllowLocalToggle && retained.PreserveDuringLoad,
                "Same-world sector loading preserves the host role and suspends all approvals.");
            sample.GenericLoading = false;
        }
        sample.GenericLoading = true;
        Check(LiveRepairWorldPolicy.Observe(sample, "menu").Role == "menu", "A loading sample cannot establish a host.");
        sample.SameEstablishedWorld = false;
        Check(LiveRepairWorldPolicy.Observe(sample, "host").Role == "menu", "Unknown continuity cannot retain an established host.");
        sample.SameEstablishedWorld = true;
        sample.Host = false;
        Check(!LiveRepairWorldPolicy.Observe(sample, "host").PreserveDuringLoad, "Only the live host role can be carried through loading.");
        sample.Host = true;
        sample.PlayerReady = false;
        Check(LiveRepairWorldPolicy.Observe(sample, "host").Role == "menu", "No controller means the host role is unconfirmed.");
        sample.PlayerReady = true;
        sample.IntroLoading = true;
        Check(LiveRepairWorldPolicy.Observe(sample, "host").Role == "menu", "Loading the intro ends the world scope.");
        sample.IntroLoading = false;
        sample.NetworkReady = false;
        Check(LiveRepairWorldPolicy.Observe(sample, "host").Role == "menu", "Network teardown ends the world scope.");
        sample.NetworkReady = true;
        sample.SceneValid = false;
        Check(LiveRepairWorldPolicy.Observe(sample, "host").Role == "unassigned", "An invalid scene cannot retain host authority.");
        sample.SceneValid = true;
        sample.Online = false;
        var solo = LiveRepairWorldPolicy.Observe(sample, "solo");
        Check(solo.Role == "solo" && solo.PreserveDuringLoad && !solo.Authorize,
            "A previously established solo world keeps its scope and suspends direct approvals while loading.");
        Check(LiveRepairWorldPolicy.Observe(sample, "host").Role == "menu", "Going offline cannot retain a host identity through loading.");
        sample.ConnectedGuest = true;
        sample.Server = false;
        Check(LiveRepairWorldPolicy.Observe(sample, "guest").Role == "guest" &&
            !LiveRepairWorldPolicy.Observe(sample, "guest").Authorize,
            "Guest callback protection remains active while grants are suspended.");
        var menu = LiveRepairWorldPolicy.Observe(new LiveRepairWorldSample { SceneValid = true, Intro = true }, "menu");
        Check(menu.Role == "menu" && menu.AllowLocalToggle && !menu.Authorize,
            "An idle main menu only permits its existing local F7 controls.");
    }

    private static void Catalog(LiveRepairCatalog catalog)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(LiveRepairCatalog.Resource);
        Check(catalog.Digest == Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant(),
            "The catalog digest must cover the exact shared resource bytes.");
        Check(catalog.schema == 1 && catalog.revision == 6 && catalog.repairs.Length == 8, "The reviewed catalog was loaded.");
        foreach (var rule in catalog.repairs)
        {
            string role = rule.roles[0];
            var kit = rule.requires.Select(Clone).ToArray();
            Check(catalog.BlockReason(rule, catalog.gameModule, role, kit) == null, $"Exact {rule.id}.");
            if (rule.id == "guest-callback" || rule.id == "inventory-prefetch" || rule.id == "manual-mining-key")
            {
                var alternate = rule.requires.Select(Clone).ToArray();
                var stacking = alternate.Single(row => row.guid == "com.frozenshtoldts.inventorystacking");
                stacking.version = "2.0.8";
                Check(catalog.BlockReason(rule, catalog.gameModule, role, alternate) == "build-mismatch", $"Wrong digest {rule.id}.");
                stacking.sha256 = "4bff561c858eb60719e103de3a5f1da32affcf713b8e228bb3d632e8c60b489f";
                Check(catalog.BlockReason(rule, catalog.gameModule, role, alternate) == null, $"Reviewed 2.0.8 {rule.id}.");
            }
            Check(catalog.BlockReason(rule, catalog.gameModule, role, null) == "verification-lost", $"Unverified {rule.id}.");
            Check(catalog.BlockReason(rule, Guid.Empty.ToString("D"), role, kit) == "game-mismatch", $"Changed game {rule.id}.");
            Check(catalog.BlockReason(rule, catalog.gameModule, "unassigned", kit) == "role-mismatch", $"Unknown role {rule.id}.");
            Check(catalog.BlockReason(rule, catalog.gameModule, role, kit.Skip(1).ToArray()) == "missing-mod", $"Partial kit {rule.id}.");
            kit[0].guid = kit[0].guid.ToUpperInvariant();
            Check(catalog.BlockReason(rule, catalog.gameModule, role, kit) == null, $"Case-folded GUID {rule.id}.");
            kit[0].version = "0.0.1";
            Check(catalog.BlockReason(rule, catalog.gameModule, role, kit) == "build-mismatch", $"Changed version {rule.id}.");
            kit[0].version = rule.requires[0].version;
            kit[0].sha256 = FixtureDigest;
            Check(catalog.BlockReason(rule, catalog.gameModule, role, kit) == "build-mismatch", $"Different build of same version {rule.id}.");
            rule.revoked = true;
            Check(catalog.BlockReason(rule, catalog.gameModule, role, rule.requires) == "revoked", $"Revoked {rule.id}.");
            rule.revoked = false;
        }

        var guest = catalog.repairs.Single(r => r.Kind == LiveRepairKind.GuestCallback);
        Check(catalog.BlockReason(guest, catalog.gameModule, "host", guest.requires) == "role-mismatch", "Host is not a guest.");
        var manual = catalog.repairs.Single(r => r.Kind == LiveRepairKind.ManualMiningKey);
        Check(manual.requires.Length == 2, "Manual mining requires both exact mod builds.");
        var storage = catalog.repairs.Single(r => r.Kind == LiveRepairKind.StorageDisplay);
        Check(storage.revision == 2 && storage.requires.Length == 1 &&
            storage.fingerprints.SequenceEqual(new[] { "storage-display-refresh" }) &&
            new[] { "host", "guest", "solo" }.All(role =>
                catalog.BlockReason(storage, catalog.gameModule, role, storage.requires) == null),
            "The storage display guard needs only reviewed Storage Customization during play.");
        Check(storage.provenance.Contains("grid parent") && storage.provenance.Contains("horizontal scale is zero or nonfinite"),
            "The storage revision describes the reviewed resumed geometry checks.");
        Check(catalog.BlockReason(storage, catalog.gameModule, "menu", storage.requires) == "role-mismatch",
            "An idle menu cannot arm the storage display guard.");
        var storageRoles = storage.roles;
        storage.roles = new[] { "host", "guest", "menu" };
        Check(!catalog.Validate(), "A catalog cannot authorize the storage display guard in a menu.");
        storage.roles = storageRoles;
        var drone = catalog.repairs.Single(r => r.Kind == LiveRepairKind.DroneDelivery);
        var architect = catalog.repairs.Single(r => r.Kind == LiveRepairKind.ArchitectGhost);
        Check(catalog.repairs[6] == drone && drone.id == "drone-delivery" && drone.configKey == "GuardDroneDeliveryMoves" &&
            drone.requires.Length == 2 && drone.requires[0].Same(architect.requires[0]) &&
            drone.requires[1].Same(guest.requires[0]), "Drone delivery requires both exact reviewed mod builds.");
        Check(new[] { "host", "guest", "solo" }.All(role =>
            catalog.BlockReason(drone, catalog.gameModule, role, drone.requires) == null) &&
            catalog.BlockReason(drone, catalog.gameModule, "menu", drone.requires) == "role-mismatch",
            "Drone delivery protects an active world and cannot arm in a menu.");
        var droneRoles = drone.roles;
        drone.roles = new[] { "host", "guest", "menu" };
        Check(!catalog.Validate(), "An altered catalog cannot authorize the drone repair in a menu.");
        drone.roles = droneRoles;
        var grid = catalog.repairs.Single(r => r.Kind == LiveRepairKind.EmptyGrid);
        Check(catalog.repairs[7] == grid && grid.id == "inventory-empty-grid" && grid.configKey == "GuardEmptyInventoryGrid" &&
            grid.requires.Length == 2 && grid.requires[0].Same(storage.requires[0]) &&
            grid.requires[1].Same(guest.requires[0]) && grid.fingerprints.SequenceEqual(new[] { "inventory-grid-empty" }),
            "The empty grid rule requires the exact reviewed Storage Customization and Inventory Stacking builds.");
        Check(new[] { "host", "guest", "solo" }.All(role =>
            catalog.BlockReason(grid, catalog.gameModule, role, grid.requires) == null) &&
            catalog.BlockReason(grid, catalog.gameModule, "menu", grid.requires) == "role-mismatch",
            "The empty grid rule requires an active world.");
        var gridRoles = grid.roles;
        grid.roles = new[] { "host", "guest", "menu" };
        Check(!catalog.Validate(), "An altered catalog cannot authorize the grid repair in a menu.");
        grid.roles = gridRoles;
        var duplicate = Clone(manual.requires[0]);
        duplicate.guid = duplicate.guid.ToUpperInvariant();
        Check(!LiveRepairCatalog.ValidateKit(new[] { manual.requires[0], duplicate }), "Duplicate IDs are refused.");
        Check(LiveRepairCatalog.SameKit(manual.requires, manual.requires.Select(Clone).ToArray()), "Rescan preserves exact kit.");
        Check(!LiveRepairCatalog.SameKit(manual.requires, null), "Losing verification changes the current scope.");
        duplicate.sha256 = "invalid";
        Check(!LiveRepairCatalog.ValidateKit(new[] { duplicate }), "Incomplete digests are refused.");
        duplicate.sha256 = FixtureDigest;
        duplicate.guid = "../../private/file";
        Check(!LiveRepairCatalog.ValidateKit(new[] { duplicate }), "Paths are outside the kit schema.");

        string handler = guest.handler;
        guest.handler = "arbitrary-code";
        Check(!catalog.Validate(), "Only compiled handlers are reviewed.");
        guest.handler = handler;
        guest.roles = new[] { "guest", "host" };
        Check(!catalog.Validate(), "The guest watchdog cannot be armed for host or solo.");
        guest.roles = new[] { "guest" };
        guest.conflicts = new[] { manual.id };
        Check(!catalog.Validate(), "One-sided conflicts are incomplete catalog entries.");
        manual.conflicts = new[] { guest.id };
        Check(catalog.Validate() && LiveRepairCatalog.Conflicts(guest, manual) && LiveRepairCatalog.Conflicts(manual, guest),
            "Reviewed conflicts are expressed symmetrically.");
        manual.conflicts = Array.Empty<string>();
        guest.conflicts = new[] { "unknown" };
        Check(!catalog.Validate(), "Unknown conflict targets are refused.");
        guest.conflicts = Array.Empty<string>();
        guest.fingerprints = new[] { "unknown" };
        Check(!catalog.Validate(), "Unclassified errors cannot select a repair.");
    }

    private static void Signals()
    {
        Check(LiveRepairSignals.Classify("Unity Log", CallbackEmpty) == LiveRepairFingerprint.CallbackEmpty, "Real callback failure.");
        Check(LiveRepairSignals.Classify("Unity", GhostDestroyed) == LiveRepairFingerprint.DestroyedGhost, "Real canceled preview failure.");
        Check(LiveRepairSignals.Classify("Unity Log", PrefetchDestroyed) == LiveRepairFingerprint.DestroyedPrefetch, "Real prefetch failure.");
        const string fontError = "Material 'TextMeshPro/Mobile/Distance Field' with Shader 'TextMeshPro/Mobile/Distance Field' doesn't have a color property '_Color'";
        Check(LiveRepairSignals.Classify("Unity Log", fontError) == LiveRepairFingerprint.FontMissingColor, "Real F7 font diagnostic error.");
        Check(LiveRepairSignals.Classify("Unity Log", fontError + "Suffix") == LiveRepairFingerprint.Unknown, "Only the complete diagnostic matches.");
        Check(LiveRepairSignals.Classify("Unity Log", fontError.Replace("_Color", "_Other")) == LiveRepairFingerprint.Unknown, "Other shader properties remain unclassified.");
        Check(LiveRepairSignals.Classify("Unity Log", StorageRefresh) == LiveRepairFingerprint.StorageDisplayRefresh,
            "The display iterator exception and exact Unity resume frame are recognized.");
        string plainRefresh = StorageRefresh.Replace("(wrapper dynamic-method) " + StorageIterator + ".DMD<" +
            StorageIterator + "::MoveNext>", "  at " + StorageIterator + ".MoveNext");
        Check(LiveRepairSignals.Classify("Unity", plainRefresh) == LiveRepairFingerprint.StorageDisplayRefresh,
            "The same unwrapped display iterator is recognized.");
        Check(LiveRepairSignals.Classify("Other", StorageRefresh) == LiveRepairFingerprint.Unknown,
            "Unreviewed sources cannot submit a storage refresh fingerprint.");
        Check(LiveRepairSignals.Classify("Unity Log", StorageRefresh.Replace("InvokeMoveNext", "InvokeMoveNextFake")) ==
            LiveRepairFingerprint.Unknown, "A lookalike Unity frame is insufficient.");
        Check(LiveRepairSignals.Classify("Unity Log", plainRefresh.Replace("  at ", "free text ")) ==
            LiveRepairFingerprint.Unknown, "A method mention outside a stack frame is insufficient.");
        Check(LiveRepairSignals.Classify("Unity Log", StorageRefresh.Replace("::MoveNext>", "::Dispose>")) ==
            LiveRepairFingerprint.Unknown, "An unrelated iterator method is insufficient.");
        Check(LiveRepairSignals.Classify("Unapproved source", CallbackEmpty) == LiveRepairFingerprint.Unknown, "Other loggers do not map to Unity alerts.");
        Check(LiveRepairSignals.Classify("Unity Log", "InvalidOperationException: Queue empty.") == LiveRepairFingerprint.Unknown,
            "An unrelated empty queue cannot trigger this repair.");
        Check(LiveRepairSignals.Classify("Unity Log", GhostDestroyed.Replace("IsPanelConstrained", "Other")) == LiveRepairFingerprint.Unknown,
            "The reflected game method needs the reviewed calling context.");
        Check(LiveRepairSignals.Classify("Unity Log", "NullReferenceException:" + new string('x', 8192) + PrefetchDestroyed) == LiveRepairFingerprint.Unknown,
            "Bound the stack text searched on the log thread.");
        Check(LiveRepairSignals.Classify("Unity Log", null) == LiveRepairFingerprint.Unknown, "Missing stack stays unclassified.");
        Check(LiveRepairSignals.KnownFingerprint("drone-cargo-destroyed") &&
            LiveRepairSignals.Classify("Unity Log", "drone-cargo-destroyed") == LiveRepairFingerprint.Unknown &&
            LiveRepairSignals.Classify("Unity", "NullReferenceException:\nSpaceCraft.Drone.DroneUnload ()") ==
                LiveRepairFingerprint.Unknown, "Raw log text cannot claim that a drone cargo item was destroyed.");

        var signals = new LiveRepairSignals();
        signals.SetGeneration(17);
        Parallel.For(0, 1000, _ => signals.Observe("Unity Log", CallbackEmpty));
        signals.SetGeneration(18);
        int count = 0;
        bool scopePreserved = true;
        while (signals.TryRead(out var observation))
        {
            count++;
            scopePreserved &= observation.Generation == 17 && observation.Fingerprint == LiveRepairFingerprint.CallbackEmpty;
        }
        Check(scopePreserved && count == LiveRepairSignals.Capacity, "Bounded backlog carries only typed events and their original generation.");
        Check(signals.Dropped == 1000 - count, "Every event outside the queue was counted.");
        signals.Observe("Unity Log", GhostDestroyed);
        Check(signals.TryRead(out var fresh) && fresh.Generation == 18 && fresh.Fingerprint == LiveRepairFingerprint.DestroyedGhost,
            "The next generation receives subsequent events.");
        signals.SetGeneration(19);
        signals.ObserveDroneCargoDestroyed();
        signals.SetGeneration(20);
        Check(signals.TryRead(out var cargo) && cargo.Generation == 19 &&
            cargo.Fingerprint == LiveRepairFingerprint.DroneCargoDestroyed,
            "Only the typed cargo observer emits the loss fingerprint in the original scope.");
    }

    private static void EmptyGridSignals()
    {
        const string error = "UnityException: Transform child out of bounds\n";
        const string injected = "  at (wrapper managed-to-native) UnityEngine.Transform.GetChild_Injected(intptr,int)\n";
        const string getChild = "UnityEngine.Transform.GetChild (System.Int32 index) [0x0000f] in <407dcea1cedf4a938290e478859357da>:0\n";
        const string moveNext = "SpaceCraft.InventoryDisplayer+<UpdateUiAfterAFrame>d__33.MoveNext () [0x0006b] in <403004968ff84d16bb4a13de1143f7b8>:0";
        const string native = error + injected + "  at " + getChild + "  at " + moveNext;
        const string bepinex = error + "Stack trace:\n" + getChild + moveNext;
        Check(LiveRepairSignals.KnownFingerprint("inventory-grid-empty") &&
            LiveRepairSignals.Classify("Unity", native) == LiveRepairFingerprint.InventoryGridEmpty,
            "The native empty inventory layout trace becomes a typed observation.");
        Check(LiveRepairSignals.Classify("Unity Log", bepinex.Replace("\n", "\r\n")) ==
            LiveRepairFingerprint.InventoryGridEmpty, "The BepInEx stack header and Windows line endings preserve the match.");
        Check(LiveRepairSignals.Classify("Storage Customization", native) == LiveRepairFingerprint.Unknown,
            "An unreviewed log source cannot report the empty grid incident.");
        foreach (var (text, condition) in new[]
        {
            (error, "exception without stack"),
            (error + moveNext, "GetChild missing"),
            (error + getChild, "layout iterator missing"),
            (error + moveNext + "\n" + getChild, "frames in the wrong order"),
            (bepinex.Replace("UnityException:", "ArgumentOutOfRangeException:"), "different exception"),
            (bepinex.Replace("out of bounds", "out of bounds while copying"), "different exception message"),
            (bepinex.Replace("System.Int32 index", "System.String index"), "different GetChild signature"),
            (bepinex.Replace("d__33", "d__34"), "different iterator"),
            (bepinex.Replace("MoveNext ()", "MoveNextFake ()"), "similar method name"),
            (error + getChild + "Other.Mod.MoveNext ()\n" + moveNext, "intervening frame"),
            (error + "  at (wrapper dynamic-method) " + getChild + moveNext, "dynamic GetChild wrapper"),
            (error + getChild + "reported by " + moveNext, "iterator only mentioned as text"),
            (bepinex + new string('x', 8192), "iterator frame truncated by the inspection limit")
        })
            Check(LiveRepairSignals.Classify("Unity Log", text) == LiveRepairFingerprint.Unknown,
                "Empty grid remains unclassified with " + condition + ".");
        var signals = new LiveRepairSignals();
        signals.SetGeneration(9);
        signals.Observe("Unity Log", bepinex);
        Check(signals.TryRead(out var observation) && observation.Generation == 9 &&
            LiveRepairSignals.Fingerprints[(int)observation.Fingerprint] == "inventory-grid-empty",
            "Only the typed incident and original scope cross the log-thread boundary.");
    }

    private static void StorageLifetimePolicy()
    {
        var module = new Guid("35e5be28-4763-416d-b599-b3a813c09615");
        Check(CollisionPolicy.ReviewedStorageDisplay(module, 1987, 21, 50), "Reviewed storage iterator and entry points.");
        Check(!CollisionPolicy.ReviewedStorageDisplay(Guid.Empty, 1987, 21, 50), "Unreviewed source module.");
        Check(!CollisionPolicy.ReviewedStorageDisplay(module, 1986, 21, 50), "Changed iterator body.");
        Check(!CollisionPolicy.ReviewedStorageDisplay(module, 1987, 22, 50), "Changed iterator factory.");
        Check(!CollisionPolicy.ReviewedStorageDisplay(module, 1987, 21, 51), "Changed inventory postfix.");
        Check(CollisionPolicy.StorageDisplayResume(1), "Inspect only the resume after the frame yield.");
        Check(new[] { -2, -1, 0, 2 }.All(state => !CollisionPolicy.StorageDisplayResume(state)),
            "Initial yield, terminal and other states pass through.");
        Check(!CollisionPolicy.SkipStorageDisplay(true, true, true), "A valid display always resumes.");
        Check(CollisionPolicy.SkipStorageDisplay(false, true, true), "A missing or destroyed display can be skipped.");
        Check(CollisionPolicy.SkipStorageDisplay(true, false, true), "A missing or destroyed grid can be skipped.");
        Check(CollisionPolicy.SkipStorageDisplay(true, true, false), "A missing grid RectTransform can be skipped.");

        // Mirror the reviewed cleanup's opcode shape with synthetic field tokens.
        const int stateField = 0x04000001;
        var code = new byte[0x6b];
        for (int at = 0x00; at < 0x62; at += 7)
        {
            code[at] = 0x02;
            code[at + 1] = 0x14;
            code[at + 2] = 0x7d;
            BitConverter.GetBytes(0x04000007 + at / 7).CopyTo(code, at + 3);
        }
        new byte[] { 0x02, 0x1f, 0xfe, 0x7d }.CopyTo(code, 0x62);
        BitConverter.GetBytes(stateField).CopyTo(code, 0x66);
        code[0x6a] = 0x2a;
        Check(CollisionPolicy.ReviewedStorageDispose(code, stateField), "Cleanup clears references and exits at state -2.");
        Check(!CollisionPolicy.ReviewedStorageDispose(code, stateField + 1), "Cleanup must write the same state field.");
        code[0x64] = 1;
        Check(!CollisionPolicy.ReviewedStorageDispose(code, stateField), "Cleanup must never leave a stale iterator resumable.");
        code[0x64] = 0xfe;
        code[2] = 0x28;
        Check(!CollisionPolicy.ReviewedStorageDispose(code, stateField), "Cleanup with a call is rejected.");
    }

    private static LiveRepairBuild Clone(LiveRepairBuild build) =>
        new LiveRepairBuild { guid = build.guid, version = build.version, sha256 = build.sha256 };
}
