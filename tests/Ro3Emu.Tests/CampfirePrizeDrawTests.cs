using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>The Bonfire Party prize draw's winners by the members present (CampFireAffixNewConfig action 5 bands).</summary>
public sealed class CampfirePrizeDrawTests
{
    // Invented [min players, max players, winners] bands.
    private static readonly long[][] Bands = [[8, 15, 1], [16, 30, 2], [31, 999, 3]];

    [Fact]
    public void TheClientsBandsNeedTheLowestMinimum()
    {
        Assert.Equal(0, GuildCampfireService.PrizeWinners(Bands, 7, 0));
        Assert.Equal(1, GuildCampfireService.PrizeWinners(Bands, 8, 0));
        Assert.Equal(2, GuildCampfireService.PrizeWinners(Bands, 16, 0));
        Assert.Equal(3, GuildCampfireService.PrizeWinners(Bands, 40, 0));
    }

    [Fact]
    public void ARealmMinimumGivesTheLowestBandsWinnersBelowIt()
    {
        Assert.Equal(0, GuildCampfireService.PrizeWinners(Bands, 2, 3));
        Assert.Equal(1, GuildCampfireService.PrizeWinners(Bands, 3, 3));
        Assert.Equal(1, GuildCampfireService.PrizeWinners(Bands, 7, 3));
        Assert.Equal(2, GuildCampfireService.PrizeWinners(Bands, 16, 3)); // the client's bands are unchanged
        Assert.Equal(0, GuildCampfireService.PrizeWinners(Bands, 7, 12)); // a minimum above the lowest band's changes nothing
        Assert.Equal(1, GuildCampfireService.PrizeWinners(Bands, 8, 12));
    }
}
