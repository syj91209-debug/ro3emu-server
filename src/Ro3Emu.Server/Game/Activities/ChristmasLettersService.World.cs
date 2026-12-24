using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Romsg;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server.Data.Config;
using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game;

/// <summary>Where one of the event's town NPCs stands.</summary>
internal sealed record ChristmasPlace(long Map, MapPoint At);

/// <summary>The event's NPCs: who stands where, and which of them a session sees.</summary>
public sealed partial class ChristmasLettersService
{
    private enum Part { Employee, Recipient, Merchant, FinaleMerchant }

    /// <summary>One NPC of the event. <see cref="Number"/> is a recipient's letter.</summary>
    private sealed record Actor(long Uid, Part Part, int Npc, long Map, MapPoint At, int Number = 0);

    /// <summary>The merchant's place on a game day, and the ninth of the map it lies in (ChristmasScript.Directions).</summary>
    private sealed record DaySpot(long Day, long Map, MapPoint At, int Direction);

    // The conches' range is 3 << 42 and the 2^40 after it; this is between them and the escort carts (1 << 44).
    private const long UidBase = 7L << 41;
    private const int MerchantUid = 16;
    /// <summary>An NPC appears within the first distance (metres) and goes past the second, so none is met by watching the
    /// mini-map from across the map, and one at the border does not flicker.</summary>
    private const float ShowDistance = 60, HideDistance = 80;
    /// <summary>The employee sets a player down this far from the merchant, on a spot the map's arrivals reach.</summary>
    private const float EscortMin = 6, EscortMax = 40;
    /// <summary>The merchant keeps this far from the map's own NPCs and portals.</summary>
    private const float NpcClearance = 8;

    /// <summary>Chosen on the client's maps, by the walkable grid, clear of the shipped NPCs: the employee, the merchant of
    /// the finale beside her, then the recipients in the letters' order.</summary>
    private static readonly ChristmasPlace[] TownPlaces =
    [
        new(10100, new(150.5f, 0.2f, 184.5f, 130)), new(10100, new(148.3f, 0.2f, 186.3f, 130)),
        new(10100, new(167.5f, 0.2f, 199.0f, 220)), new(10101, new(108.5f, 0.1f, 93.5f, 180)),
        new(10200, new(172.5f, 14.6f, 213.5f, 200)), new(10300, new(111.5f, 0.2f, 69.5f, 140)),
        new(10500, new(131.8f, 0.2f, 108.0f, 180)), new(10600, new(231.0f, -3.7f, 105.5f, 90)),
    ];

    private Actor[]? _town;
    private DaySpot? _spot;
    private byte[]? _secret;

    /// <summary>Other places for the town NPCs, in TownPlaces' order (the synthetic data has two maps).</summary>
    internal ChristmasPlace[]? PlacesForTest { get; set; }

    private Actor[] Town => _town ??= [.. (PlacesForTest ?? TownPlaces).Select((place, i) => i switch
    {
        0 => Stand(place, i, Part.Employee, ChristmasScript.Employee),
        1 => Stand(place, i, Part.FinaleMerchant, ChristmasScript.Merchant),
        _ => Stand(place, i, Part.Recipient, ChristmasScript.Recipients[i - 2], i - 1),
    })];

    private static Actor Stand(ChristmasPlace place, int index, Part part, int npc, int number = 0) =>
        new(UidBase + index, part, npc, place.Map, place.At, number);

    /// <summary>The event's NPCs on the session's map that its account may meet now.</summary>
    private List<Actor> ActorsOn(GameSession session, Guest guest)
    {
        var actors = new List<Actor>();
        if (session.InstanceId != 0 || !Open(guest)) return actors;
        foreach (var actor in Town)
            if (actor.Map == session.SceneEntry
                && (actor.Part != Part.FinaleMerchant || guest.Progress.Finished || FinaleReady(guest.Progress)))
                actors.Add(actor);
        if (_spot is { } spot && spot.Day == Today && spot.Map == session.SceneEntry)
            actors.Add(new(UidBase + MerchantUid + spot.Day, Part.Merchant, ChristmasScript.Merchant, spot.Map, spot.At));
        return actors;
    }

    /// <summary>Shows and takes away the event's NPCs as the player walks, a day turns or its progress changes.</summary>
    internal async Task SyncAsync(GameSession session)
    {
        if (session.SceneLoading || session.GetSlot(GuestSlot) is not { } guest) return;
        var actors = ActorsOn(session, guest);
        if (actors.Count == 0 && guest.Visible.Count == 0) return;
        var view = new AoIViewChangeData();
        foreach (long uid in guest.Visible)
            if (!actors.Exists(a => a.Uid == uid && Distance(session, a.At) <= HideDistance)) view.LeaveAoi.Add((ulong)uid);
        foreach (ulong gone in view.LeaveAoi) guest.Visible.Remove((long)gone);
        foreach (var actor in actors)
            if (Distance(session, actor.At) <= ShowDistance && guest.Visible.Add(actor.Uid)) view.Bases.Add(Entity(actor));
        if (view.Bases.Count + view.LeaveAoi.Count > 0) await session.SendGameAsync(GameAoiSink.SyncAoiView, view);
    }

    private EntityBase Entity(Actor actor)
    {
        var npc = NPCConfig.Get(data, actor.Npc);
        return SceneService.NpcEntity(new WorldNpc(actor.Uid, actor.Map, WorldNpcKind.Npc, actor.Npc, npc?.DisplayName(data) ?? "",
            (int)(npc?.Camp ?? 0), actor.At.X, actor.At.Y, actor.At.Z, actor.At.Face, default));
    }

    private static float Distance(GameSession session, MapPoint at) =>
        MathF.Sqrt(Square(session.Position.X - at.X) + Square(session.Position.Z - at.Z));

    private static float Square(float value) => value * value;

    private async Task LoadedAsync(GameSession session)
    {
        if (session.GetSlot(GuestSlot) is not { } guest) return;
        await FindMerchantAsync();
        await ResyncAsync(session);
        if (Hint(session, guest) is not { } hint) return;
        guest.Hinted.Add(session.SceneEntry);
        deadlines.Set(session, HintDeadline, clock.GetUtcNow() + HintDelay, (s, _, _, _) => GmCommands.ReplyAsync(s, hint));
    }

    /// <summary>The client starts over with an empty view: after a load, and after a silent reconnect.</summary>
    private Task ResyncAsync(GameSession session)
    {
        session.GetSlot(GuestSlot)?.Visible.Clear();
        return SyncAsync(session);
    }

    private Task LeavingAsync(GameSession session)
    {
        if (session.GetSlot(GuestSlot) is { } guest)
        {
            guest.Visible.Clear();
            guest.Talk = null;
            deadlines.Cancel(session, HintDeadline);
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// The merchant's place today, the same for everyone and after a restart: the realm's secret picks it, so it needs no
    /// table and nobody can work it out ahead. No field comes twice before all did; the spot is one a Fly Wing may land on.
    /// </summary>
    private async Task FindMerchantAsync()
    {
        long day = Today;
        if (_spot?.Day == day) return;
        byte[] secret = _secret ??= await accounts.ReadKafraCheckInKeyAsync();
        long[] fields = [.. _options.Fields.Distinct().OrderBy(field => Draw(secret, "map", field)).ThenBy(field => field)];
        long map = fields[(int)(((day - _options.FromDay) % fields.Length + fields.Length) % fields.Length)];
        if (worldData.Map(map) is not { } world) return;
        var spots = await worldData.RandomSpotsAsync(world, map);
        if (spots.Count == 0)
        {
            LogNoSpot(log, map);
            return;
        }
        MapPoint[] clear = [.. spots.Where(p => world.Npcs.All(n => Square(n.X - p.X) + Square(n.Z - p.Z) >= NpcClearance * NpcClearance))];
        IReadOnlyList<MapPoint> free = clear.Length > 0 ? clear : spots;
        var at = free[(int)(Draw(secret, "spot", day) % (ulong)free.Count)];
        int direction = ChristmasScript.Direction(at.X, at.Z, spots.Min(p => p.X), spots.Min(p => p.Z), spots.Max(p => p.X), spots.Max(p => p.Z));
        if (_spot?.Day == day) return;
        _spot = new(day, map, at, direction);
        LogSpot(log, map, at.X, at.Z, ChristmasScript.Directions[direction]);
    }

    private static ulong Draw(byte[] secret, string what, long number) => BinaryPrimitives.ReadUInt64LittleEndian(
        HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"christmas/{what}/{number}"))));

    /// <summary>Takes the player next to the merchant: the closest reachable spot some steps away from him, else his own.</summary>
    private async Task EscortAsync(GameSession session)
    {
        if (_spot is not { } spot || spot.Day != Today || worldData.Map(spot.Map) is not { } world) return;
        var near = (await worldData.RandomSpotsAsync(world, spot.Map))
            .Select(p => (Point: p, Distance: MathF.Sqrt(Square(p.X - spot.At.X) + Square(p.Z - spot.At.Z))))
            .Where(p => p.Distance is >= EscortMin and <= EscortMax).OrderBy(p => p.Distance).Take(1).ToArray();
        await TravelAsync(session, spot.Map, near.Length > 0 ? near[0].Point : spot.At);
    }

    private async Task TravelAsync(GameSession session, long map, MapPoint? at)
    {
        if (session.Dead || session.SceneLoading || session.InstanceId != 0) return;
        if (map == session.SceneEntry && at is { } here)
        {
            await scene.TeleportInMapAsync(session, here);
            await SyncAsync(session);
        }
        else await scene.EnterSceneAsync(session, map, at);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Christmas letters: the merchant is on map {Map} at {X:F0}, {Z:F0} ({Direction}) today")]
    private static partial void LogSpot(ILogger logger, long map, float x, float z, string direction);

    [LoggerMessage(Level = LogLevel.Error, Message = "Christmas letters: map {Map} has no spot for the merchant today")]
    private static partial void LogNoSpot(ILogger logger, long map);
}
