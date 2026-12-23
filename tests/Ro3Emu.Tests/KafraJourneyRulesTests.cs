using Ro3Emu.Server;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// The Kafra journey's arithmetic and options (KafraJourneyRules, KafraJourneyOptions, docs/systems/kafra-journey.md; a fork
/// addition, not original behavior): what a blessing blesses, when one is certain, and how far crystals carry an account.
/// </summary>
public sealed class KafraJourneyRulesTests
{
    private const int Item = 3990001;

    /// <summary>Four stations at 10, 20, 30 and 40 crystals that win with 1, 2, 3 and 4 percent.</summary>
    private static KafraJourneyOptions Route(int pity = 3, int maxTrips = 0) => new()
    {
        PityTrips = pity, MaxTrips = maxTrips, Stations = [.. Enumerable.Range(1, 4).Select(i => Station(i * 10, i))],
    };

    private static KafraJourneyStation Station(long crystals, int percent = 0) => new()
    {
        Crystals = crystals, BlessingPercent = percent, Tickets = percent, Goods = [new(Item, 1)], Pool = [new(Item, 1, 1)],
    };

    /// <summary>The state after claiming from <paramref name="state"/> on, winning at the marked places ("." or "w").</summary>
    private static KafraJourneyState Claim(KafraJourneyOptions options, KafraJourneyState state, string wins) =>
        wins.Aggregate(state, (at, c) => KafraJourneyRules.After(options, at, c == 'w'));

    [Theory]
    [InlineData("w", 1, true)]
    [InlineData("w..", 3, true)]
    [InlineData("w...", 4, false)] // the blessing ends with its trip
    [InlineData(".w.", 3, true)]
    [InlineData("..w", 3, true)]
    [InlineData("...w", 4, true)] // the last station's blesses the whole next trip
    [InlineData("...w...", 7, true)]
    [InlineData("...w....", 8, false)]
    [InlineData("w..w", 4, true)] // a blessed trip can lead to another
    [InlineData("...", 3, false)]
    public void ABlessingCoversTheRestOfItsTripAndTheLastStationsTheNext(string wins, long place, bool blessed)
    {
        var options = Route(pity: 0);
        var state = Claim(options, new(0, 0, 0, 0), wins);
        Assert.Equal(place, state.Claimed);
        Assert.Equal(blessed, KafraJourneyRules.At(options, state).Blessed);
    }

    [Fact]
    public void ABlessedStationCannotWinAgainExceptTheLast()
    {
        var options = Route(pity: 0);
        var fresh = new KafraJourneyState(0, 0, 0, 0);
        Assert.Equal([1, 2, 3, 4], Enumerable.Range(0, 4).Select(n => KafraJourneyRules.At(options, Claim(options, fresh, new string('.', n))).BlessingPercent));
        var blessed = Claim(options, fresh, "...w");
        Assert.Equal([0, 0, 0, 4], Enumerable.Range(0, 4).Select(n => KafraJourneyRules.At(options, Claim(options, blessed, new string('.', n))).BlessingPercent));
    }

    [Fact]
    public void ThreeTripsWithoutABlessingMakeTheNextTripsFirstStationWin()
    {
        var options = Route();
        var state = new KafraJourneyState(0, 0, 0, 0);
        Assert.Equal(3, KafraJourneyRules.TripsToPity(options, state));
        state = Claim(options, state, "...." + "...." + "...");
        Assert.Equal((1L, 4), (KafraJourneyRules.TripsToPity(options, state), KafraJourneyRules.At(options, state).BlessingPercent));
        state = Claim(options, state, ".");
        Assert.Equal((0L, 100), (KafraJourneyRules.TripsToPity(options, state), KafraJourneyRules.At(options, state).BlessingPercent));

        // The blessing it wins starts the count again after its trip.
        state = Claim(options, state, "w...");
        Assert.Equal((3L, 1), (KafraJourneyRules.TripsToPity(options, state), KafraJourneyRules.At(options, state).BlessingPercent));
        Assert.Null(KafraJourneyRules.TripsToPity(Route(pity: 0), state));
    }

    [Fact]
    public void ATripThatUsesABlessingWonBeforeItCountsAsBlessed()
    {
        var options = Route();
        var state = Claim(options, new(0, 0, 0, 0), "...w" + "....");
        Assert.Equal((2L, 3L), (state.LastBlessedTrip, KafraJourneyRules.TripsToPity(options, state)));
    }

    [Theory]
    // crystals, claimed → trip, crystals into it, unclaimed, finished
    [InlineData(0, 0, 1, 0, 0, false)]
    [InlineData(9, 0, 1, 9, 0, false)]
    [InlineData(10, 0, 1, 10, 1, false)]
    [InlineData(40, 3, 1, 40, 1, false)]
    [InlineData(40, 4, 2, 0, 0, false)]
    [InlineData(95, 1, 1, 40, 8, false)] // two trips and a station reached, one claimed
    [InlineData(95, 8, 3, 15, 1, false)]
    [InlineData(1000, 12, 4, 0, 0, true)] // MaxTrips 3
    [InlineData(1000, 11, 3, 40, 1, false)]
    public void CrystalsCarryAnAccountFromStationToStation(long crystals, long claimed, long trip, long into, long unclaimed, bool finished)
    {
        var options = Route(maxTrips: 3);
        var progress = KafraJourneyRules.Progress(options, crystals, claimed);
        Assert.Equal((trip, unclaimed, finished), (progress.Trip, progress.Unclaimed, progress.Finished));
        if (!finished) Assert.Equal(into, progress.Crystals);
    }

    [Fact]
    public void AStationNeedsItsTripsCrystalsAndAddsItsTickets()
    {
        var options = Route();
        var state = Claim(options, new(0, 0, 0, 0), ".....");
        Assert.Equal((1L, 1, 60L), (KafraJourneyRules.At(options, state).Trip, KafraJourneyRules.At(options, state).Index,
            KafraJourneyRules.At(options, state).Needed));
        Assert.Equal(1 + 2 + 3 + 4 + 1, state.Tickets);
    }

    [Fact]
    public void ARollFallsInTheRowOfItsWeight()
    {
        KafraJourneyDraw[] pool = [new(1, 1, 2), new(2, 1, 1), new(3, 1, 3)];
        Assert.Equal([1, 1, 2, 3, 3, 3], Enumerable.Range(0, 6).Select(roll => KafraJourneyRules.Pick(pool, roll).Item));
        Assert.Throws<ArgumentOutOfRangeException>(() => KafraJourneyRules.Pick(pool, 6));
    }

    [Fact]
    public void TheDefaultStationsAreValidAndTheirPoolsReadAsTenthsOfAPercent()
    {
        new KafraJourneyOptions { Stations = [.. KafraJourneyOptions.DefaultStations] }.Validate();
        Assert.All(KafraJourneyOptions.DefaultStations, s => Assert.Equal(1000, s.Pool.Sum(d => d.Weight)));
    }

    [Fact]
    public void AJourneyThatCannotBeMadeAsWrittenRefusesTheStart()
    {
        KafraJourneyOptions[] wrong =
        [
            new() { From = "tomorrow" }, new() { MaxTrips = -1 }, new() { ExtraDraws = 6 }, new() { PityTrips = -1 },
            new() { Stations = [Station(0)] }, new() { Stations = [Station(20), Station(20)] },
            new() { Stations = [.. Enumerable.Range(1, 9).Select(i => Station(i))] },
            With(s => s.Goods = []), With(s => s.Goods = [new(Item, 0)]), With(s => s.Pool = []), With(s => s.Pool = [new(Item, 1, 0)]),
            With(s => s.Tickets = -1), With(s => s.BlessingPercent = 101),
        ];
        foreach (var options in wrong) Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
        Route().Validate();
        new KafraJourneyOptions().Validate();

        static KafraJourneyOptions With(Action<KafraJourneyStation> change)
        {
            var station = Station(10);
            change(station);
            return new() { Stations = [station] };
        }
    }
}
