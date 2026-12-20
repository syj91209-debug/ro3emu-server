namespace Ro3Emu.Server.Game;

/// <summary>Well-known ItemConfig._iID entries shared across services (currencies and virtual EXP grants).</summary>
internal static class ItemId
{
    internal const int Zeny = 1;

    /// <summary>圣迹水晶, the currency RechargeConfig._kAward sells (Lua_GameDefine enum_CurrencyType.Miao).</summary>
    internal const int Crystal = 3;

    /// <summary>
    /// Lua_GameDefine enum_CurrencyType.ServerBound, which enum_ServerOnlyCurrencyType lists: LC_DAL_Item neither keeps
    /// nor shows a balance of it, and no config table charges it. RechargeConfig pays its bonuses in it (_kAwardBonus,
    /// _kFirstChargeAward, shown as "额外送" / "首充送"), and its ItemConfig row carries 圣迹水晶's name and icon.
    /// </summary>
    internal const int ServerBoundCrystal = 16;

    internal const int BaseExp = 100;
    internal const int JobExp = 101;

    /// <summary>
    /// (inferred) The currency a grant of <paramref name="entry"/> credits: ServerBound as 圣迹水晶, which the client
    /// shows and spends, any other entry as itself. The original server's handling of ServerBound is not in the client.
    /// </summary>
    internal static int Credited(int entry) => entry == ServerBoundCrystal ? Crystal : entry;
}
