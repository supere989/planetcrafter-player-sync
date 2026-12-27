using System;

namespace PlanetCrafterPlayerSync
{
    internal enum StorageDisplayStop { None, Lifetime, Detached, UndefinedScale }

    internal static class CollisionPolicy
    {
        internal const int ReviewedInventoryWatchdogSize = 242;
        private static readonly Guid ArchitectGhostModule = new Guid("cc511196-72f9-46f8-83cb-6a365d38a51a");
        private static readonly Guid InventoryPrefetchModule = new Guid("9d79134e-7ea7-4466-a646-8f9ebbe003d6");
        private static readonly Guid StorageDisplayModule = new Guid("35e5be28-4763-416d-b599-b3a813c09615");
        private static readonly Guid EmptyGridGameModule = new Guid("40300496-8ff8-4d16-bb4a-13de1143f7b8");

        private static readonly Guid Stacking208Module = new Guid("6625302e-e46d-4e33-b4dc-33fb68f79b4f");
        internal static bool ReviewedStacking208(string version, Guid module) =>
            version == "2.0.8" && module == Stacking208Module;

        internal static bool ReviewedInventoryGuardModule(Guid module) =>
            ReviewedInventoryStacking(module) || module == Stacking208Module;

        internal static bool Craft(bool prefer, bool installedPair, bool activeLoser, bool activeWinner, bool remoteCraft) =>
            prefer && installedPair && activeLoser && activeWinner && remoteCraft;

        internal static bool Stash(bool prefer, bool registered, bool storeOn, bool stashOn, int storeKey, int stashKey) =>
            prefer && registered && storeOn && stashOn && storeKey != 0 && storeKey == stashKey;

        internal static float GridScale(bool prefer, bool registered, int capacity, float requested) =>
            prefer && registered && capacity > 0 && capacity <= 35 ? 1f : requested;

        internal static bool RemoteInventoryGuest(bool listening, bool client, bool connected, bool server, bool shutdown) =>
            listening && client && connected && !server && !shutdown;

        internal static bool PreserveGuestCallbacks(bool prefer, bool registered, bool remoteGuest, int pendingCallbacks) =>
            prefer && registered && remoteGuest && pendingCallbacks > 0;

        internal static bool SafeGuestWatchdogRestore(bool remoteGuest, int? pendingCallbacks) =>
            !remoteGuest || pendingCallbacks == 0;

        internal static bool ReviewedInventoryWatchdog(int size, int queueFieldReads, int countCalls, int clearCalls, int refreshCalls) =>
            size == ReviewedInventoryWatchdogSize && queueFieldReads == 2 && countCalls == 2 && clearCalls == 1 && refreshCalls == 1;

        internal static bool ReviewedArchitectGhost(Guid module, int helperSize, int predicateSize) =>
            module == ArchitectGhostModule && helperSize == 35 && predicateSize == 13;

        internal static bool ReviewedInventoryPrefetch(Guid module, int methodSize) =>
            ReviewedInventoryGuardModule(module) && methodSize == 273;

        internal static bool ReviewedInventoryStacking(Guid module) => module == InventoryPrefetchModule;

        internal static bool SkipUnavailableUnityObject(bool enabled, bool verified, bool ownerAlive, bool targetAlive) =>
            enabled && verified && (!ownerAlive || !targetAlive);

        internal static bool ReviewedStorageDisplay(Guid module, int resumeSize, int factorySize, int postfixSize) =>
            module == StorageDisplayModule && resumeSize == 1987 && factorySize == 21 && postfixSize == 50;

        internal static bool StorageDisplayResume(int state) => state == 1;

        internal static bool ReviewedEmptyInventoryGrid(Guid module, byte[] code) =>
            module == EmptyGridGameModule && code?.Length == 130 &&
            code[0x12] == 0x17 && code[0x13] == 0x2e && code[0x14] == 0x1d &&
            code[0x33] == 0x15 && code[0x34] == 0x7d &&
            code[0x45] == 0x2c && code[0x46] == 0x39 && code[0x53] == 0x2c && code[0x54] == 0x2b &&
            code[0x6b] == 0x16 && code[0x80] == 0x16 && code[0x81] == 0x2a;

        internal static bool SkipEmptyInventoryPosition(bool iconsAlive, bool gridAlive, int childCount) =>
            iconsAlive && gridAlive && childCount == 0;

        internal static bool SkipStorageDisplay(bool displayAlive, bool gridAlive, bool rectAlive) =>
            !displayAlive || !gridAlive || !rectAlive;

        internal static StorageDisplayStop StorageGeometry(bool? parentAlive, float? scaleX)
        {
            if (parentAlive == false)
                return StorageDisplayStop.Detached;
            if (scaleX is float scale && (scale == 0f || float.IsInfinity(scale) || float.IsNaN(scale)))
                return StorageDisplayStop.UndefinedScale;
            return StorageDisplayStop.None;
        }

        internal static bool ReviewedStorageDispose(byte[] code, int stateToken)
        {
            const int terminal = 0x62;
            if (code?.Length != 0x6b)
                return false;
            // Each reviewed block clears a reference field on this object.
            // In particular this method cannot call Unity or another mod.
            for (int at = 0; at < terminal; at += 7)
                if (code[at] != 0x02 || code[at + 1] != 0x14 || code[at + 2] != 0x7d ||
                    code[at + 6] != 0x04 || BitConverter.ToInt32(code, at + 3) == stateToken)
                    return false;
            return code[terminal] == 0x02 && code[terminal + 1] == 0x1f && code[terminal + 2] == 0xfe &&
                code[terminal + 3] == 0x7d && BitConverter.ToInt32(code, terminal + 4) == stateToken &&
                code[terminal + 8] == 0x2a;
        }
    }
}
