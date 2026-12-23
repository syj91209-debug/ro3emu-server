using Ro3Emu.Server.Accounts.Persistence;

namespace Ro3Emu.Server.Game;

/// <summary>How far an account's base crystals carry it: the trip it is on (from 1) and the crystals into that trip, at most
/// its length; how many stations it has reached and not claimed; and whether it has made every trip there is.</summary>
public readonly record struct KafraJourneyProgress(long Trip, long Crystals, long Unclaimed, bool Finished);

/// <summary>What the claim at a place does besides its goods: whether the station is blessed, its chance to win a blessing in
/// percent (0: it cannot now, 100: it does), its trip and its index in the trip (both from 0) and the crystals it needs.</summary>
public readonly record struct KafraJourneyPlace(long Trip, int Index, bool Blessed, int BlessingPercent, long Needed);

/// <summary>
/// The Kafra journey's arithmetic (docs/systems/kafra-journey.md, owner decision 2026-12-23), free of storage and chance. A
/// place counts stations over all trips: trip times the stations a trip has, plus the station. A blessing won at a station
/// blesses the rest of its trip; won at the last one it blesses the whole next trip. A blessed station cannot win again,
/// except the last one, so a blessed trip can lead to another.
/// </summary>
internal static class KafraJourneyRules
{
    internal static KafraJourneyPlace At(KafraJourneyOptions options, KafraJourneyState state)
    {
        var route = options.Route;
        long trip = state.Claimed / route.Count;
        int index = (int)(state.Claimed % route.Count);
        bool blessed = state.Claimed < state.BlessedUntil;
        int percent = blessed && index != route.Count - 1 ? 0
            : !blessed && index == 0 && TripsToPity(options, state) == 0 ? 100 : route[index].BlessingPercent;
        return new(trip, index, blessed, percent, trip * route[^1].Crystals + route[index].Crystals);
    }

    /// <summary>The trips an account without a blessing may still have to make before one's first station wins for certain: 0
    /// on that trip. Null when PityTrips is 0.</summary>
    internal static long? TripsToPity(KafraJourneyOptions options, KafraJourneyState state) => options.PityTrips == 0 ? null
        : Math.Max(0, state.LastBlessedTrip + options.PityTrips - state.Claimed / options.Route.Count);

    /// <summary>Where the account stands after claiming its place, which <paramref name="won"/> a blessing or not.</summary>
    internal static KafraJourneyState After(KafraJourneyOptions options, KafraJourneyState state, bool won)
    {
        var place = At(options, state);
        int stations = options.Route.Count;
        long blessedTrips = place.Trip + (place.Index == stations - 1 ? 2 : 1);
        return new(state.Claimed + 1, state.Tickets + options.Route[place.Index].Tickets,
            won ? blessedTrips * stations : state.BlessedUntil, won || place.Blessed ? place.Trip + 1 : state.LastBlessedTrip);
    }

    internal static KafraJourneyProgress Progress(KafraJourneyOptions options, long crystals, long claimed)
    {
        var route = options.Route;
        long length = route[^1].Crystals, trip = claimed / route.Count;
        long reached = crystals / length * route.Count + route.Count(s => s.Crystals <= crystals % length);
        if (options.MaxTrips > 0) reached = Math.Min(reached, (long)options.MaxTrips * route.Count);
        return new(trip + 1, Math.Clamp(crystals - trip * length, 0, length), Math.Max(0, reached - claimed),
            options.MaxTrips > 0 && trip >= options.MaxTrips);
    }

    /// <summary>The row of <paramref name="pool"/> that <paramref name="roll"/> (0 to the weights' sum, exclusive) falls in.</summary>
    internal static KafraJourneyDraw Pick(IReadOnlyList<KafraJourneyDraw> pool, int roll)
    {
        foreach (var draw in pool)
        {
            if (roll < draw.Weight) return draw;
            roll -= draw.Weight;
        }
        throw new ArgumentOutOfRangeException(nameof(roll), roll, "The roll is past the weights' sum.");
    }
}
