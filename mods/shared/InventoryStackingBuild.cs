using System;

// Compiled into each standalone mod. Keep the original 2.0.7 signature checks
// and allow only the reviewed 2.0.8 module for the additional hooks.
internal static class InventoryStackingBuild
{
    private static readonly Guid Reviewed208 = new Guid("6625302e-e46d-4e33-b4dc-33fb68f79b4f");

    internal static bool Supports(Version version, Guid module) =>
        version == new Version(2, 0, 7) ||
        (version == new Version(2, 0, 8) && module == Reviewed208);
}
