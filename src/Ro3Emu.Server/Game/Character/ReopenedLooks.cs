using System.Collections.Frozen;
using System.Text.Json;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game;

/// <summary>
/// The looks the client ships complete but switches off (WardRobeConfig._iDisable 1), opened again by this server.
/// Fork addition, the owner's decision of 2026-12-22: the original kept all six closed. The client hook
/// (Ro3Emu.ClientHooks.ReopenedLooks) lists the same ids in the wardrobe; keep the two in step.
/// </summary>
internal static class ReopenedLooks
{
    internal const int PhoenixFacePaint = 20060010, MeowGoCostume = 40030011, CatTail = 50050406, CatCart = 60040032,
        StarshatterDragon = 60060010, PhoenixFootprints = 90040001;

    internal static readonly FrozenSet<long> Ids =
        new long[] { PhoenixFacePaint, MeowGoCostume, CatTail, CatCart, StarshatterDragon, PhoenixFootprints }.ToFrozenSet();

    /// <summary>The wardrobe lists the WardRobeConfig row: the client left it on, or it is one of the reopened looks.</summary>
    internal static bool Listed(JsonElement row)
    {
        var look = new WardRobeConfig(row);
        return look.Disable <= 0 || Ids.Contains(look.Id);
    }
}
