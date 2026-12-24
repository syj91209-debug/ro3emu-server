using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Game;
using Ro3Emu.Server.Game.Ownership;
using Romsg;

namespace Ro3Emu.Tests;

/// <summary>A run or lot the once-a-second sweep cannot finish holds up no other one.</summary>
public sealed class AuctionSweepTests
{
    private const int Entry = 1200000;

    [Fact]
    public async Task ALotOfARoleInRecoveryDoesNotHoldUpLaterLots()
    {
        await using var server = await TestServer.StartSyntheticAsync();
        long stuck = await StuckRoleAsync(server), free = FreeRole(server);
        var held = Lot("held", stuck);
        var later = Lot("later", free);
        Save(server, held);
        Save(server, later);
        Assert.True(held.Id < later.Id); // the sweep reaches the held lot first

        var store = server.Service<AuctionStore>();
        await server.UntilAsync(() => store.Get(later.Id)!.State == AuctionState.Settled, "the later lot never settled");
        Assert.Equal(free, store.Get(later.Id)!.Winner);
        Assert.Equal(AuctionState.Bidding, store.Get(held.Id)!.State); // kept for the restart, not lost
    }

    [Fact]
    public async Task ARunOfARoleInRecoveryDoesNotHoldUpLaterRunsOrLots()
    {
        await using var server = await TestServer.StartSyntheticAsync();
        long stuck = await StuckRoleAsync(server), free = FreeRole(server);
        var store = server.Service<AuctionStore>();
        var plan = server.Service<AccountStore>().NewTransaction();
        store.EnlistRunSave(new AuctionStore.Run { Id = 1, Ready = true, Eligible = [stuck] }, null, plan);
        store.EnlistRunSave(new AuctionStore.Run { Id = 2, Ready = true, Eligible = [free] }, null, plan);
        plan.Commit(server.Service<AccountStore>(), "test/auction-seed");
        var lot = Lot("after-runs", free);
        Save(server, lot);

        await server.UntilAsync(() => store.GetRunSnapshot(2).Run!.Finalized, "the later run was never published");
        await server.UntilAsync(() => store.Get(lot.Id)!.State == AuctionState.Settled, "the lot never settled");
        Assert.False(store.GetRunSnapshot(1).Run!.Finalized);
    }

    [Fact]
    public async Task ALotThatFailsToSaveIsRetriedAndDoesNotHoldUpLaterLots()
    {
        await using var server = await TestServer.StartSyntheticAsync();
        long free = FreeRole(server);
        var accounts = server.Service<AccountStore>();
        var store = server.Service<AuctionStore>();
        FixtureSql.Execute(accounts, "CREATE TRIGGER fail_lot BEFORE UPDATE ON auction_item "
            + "WHEN OLD.source_key = 'test:failing' AND NEW.settled = 1 BEGIN SELECT RAISE(ABORT, 'injected settlement failure'); END");
        var failing = Lot("failing", free);
        var later = Lot("later", free);
        Save(server, failing);
        Save(server, later);

        await server.UntilAsync(() => store.Get(later.Id)!.State == AuctionState.Settled, "the later lot never settled");
        Assert.Equal(AuctionState.Bidding, store.Get(failing.Id)!.State);
        FixtureSql.Execute(accounts, "DROP TRIGGER fail_lot");
        await server.UntilAsync(() => store.Get(failing.Id)!.State == AuctionState.Settled, "the failed lot was not retried");
    }

    private static async Task<long> StuckRoleAsync(TestServer server)
    {
        var bot = await server.InWorldAsync("Stuck");
        long role = bot.Roles.Single().Id;
        server.Service<RoleSessionService>().CleanupFailureForTest = (step, session) =>
            step == "festival" && session.Role?.Id == role ? new IOException("injected cleanup failure") : null;
        var owners = server.Service<OwnerRegistry>();
        await bot.DisposeAsync();
        await server.UntilAsync(() => owners.Get(role).State == RoleOwnerState.RecoveryRequired, "the role never entered recovery");
        return role;
    }

    private static long FreeRole(TestServer server) =>
        server.Service<RoleStore>().Create("free", 1, "Free", 1, 1000, 1)!.Id;

    /// <summary>An unbid party lot whose time is over: the sweep gives it to its one eligible member.</summary>
    private static AuctionStore.Item Lot(string key, long eligible)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return new AuctionStore.Item
        {
            SourceKey = "test:" + key, Type = AuctionType.Dungeon, SrcType = 5001, RunId = 999, Entry = Entry,
            State = AuctionState.Bidding, Start = now - 100, End = now - 1, Price = 500, Raise = 100,
            FixedPrice = 2000, MaxPrice = 2000, Currency = 1, Eligible = [eligible],
        };
    }

    private static void Save(TestServer server, AuctionStore.Item row)
    {
        var plan = server.Service<AccountStore>().NewTransaction();
        server.Service<AuctionStore>().EnlistSave(row, plan);
        plan.Commit(server.Service<AccountStore>(), "test/auction-seed");
    }
}
