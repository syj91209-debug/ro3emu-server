using System.Text.Json;
using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Data.Config;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// The rows this server adds to the client's tables (AddedRows, owner's decision of 2026-12-22): the Starlight Shop
/// sells the Phoenix suit piece by piece and two mounts, the guild shop two vouchers, the treasure draw the stone,
/// and the Limited-Time Pool hatches its boosted pet.
/// </summary>
public sealed class StarlightShopTests : IAsyncLifetime
{
    private const int Stone = 1250718, Contribution = 102;
    private const int Clothes = 5030001, Hair = 5030002, Chariot = 5030008, CostumeVoucher = 26121, TailVoucher = 26122;
    private const long GuildShopClass = 2701; // enum_GuildBuildingShopClassID.GuildShop
    private const int ClothesLook = 40060010, HairLook = 70060010, ChariotLook = 60050010;
    private TestServer _server = null!;

    public async Task InitializeAsync()
    {
        if (ClientData.Available) _server = await TestServer.StartClientAsync(o => { o.PlayBook = 101; o.OpenContent.Enabled = true; });
    }

    public async Task DisposeAsync()
    {
        if (_server != null) await _server.DisposeAsync();
    }

    private long Count(BotClient bot, int item) => _server.Service<CharacterService>().CountOf(_server.Session(bot), item);

    private int[] Looks(BotClient bot)
    {
        byte[]? saved = _server.Service<RoleStore>().LoadWardrobe(_server.Session(bot).Role!.Id);
        return saved == null ? [] : [.. DBWardRobeInfo.Parser.ParseFrom(saved).AllLightUpAppearances.Keys];
    }

    private static async Task<int> Buy(BotClient bot, params (int Commodity, int Price)[] items)
    {
        var request = new BatchBuyCommodityReq();
        foreach (var (commodity, price) in items)
            request.Items.Add(new BatchBuyCommodityItem { CommodityId = commodity, Count = 1, Price = price });
        await bot.SendGameAsync(ShopService.BatchBuyCommodity, request);
        var reply = await TestServer.NextAsync(bot, ShopService.BatchBuyCommodity, BatchBuyCommodityResp.Parser);
        return reply.Result != 0 ? reply.Result : reply.Results.Select(r => r.Result).FirstOrDefault(r => r != 0);
    }

    [ClientDataFact]
    public async Task ASuitCostumeBoughtHereComesWithoutItsPiecesWhichAreSoldOnTheirOwn()
    {
        await using var alice = await _server.InWorldAsync("Alice");
        await _server.GmAsync(alice, "!lvl 10");
        await _server.GmAsync(alice, $"!item {Stone} 15");
        int[] before = Looks(alice);

        Assert.Equal(0, await Buy(alice, (Clothes, 8)));
        Assert.Equal([ClothesLook], Looks(alice).Except(before));
        Assert.Equal(7, Count(alice, Stone));

        // Every piece has a commodity of its own.
        Assert.Equal(0, await Buy(alice, (Hair, 6)));
        Assert.Equal([ClothesLook, HairLook], Looks(alice).Except(before).Order());
        Assert.Equal(1, Count(alice, Stone));
        Assert.NotEqual(0, await Buy(alice, (Chariot, 5))); // short: nothing is charged or unlocked
        Assert.Equal(1, Count(alice, Stone));
        Assert.DoesNotContain(ChariotLook, Looks(alice));
    }

    [ClientDataFact]
    public async Task AMountLookBoughtHereIsAMountToRide()
    {
        await using var alice = await _server.InWorldAsync("Alice");
        await _server.GmAsync(alice, "!lvl 10");
        await _server.GmAsync(alice, $"!item {Stone} 5");
        Assert.Equal(0, await Buy(alice, (Chariot, 5)));
        var owned = await TestServer.NextAsync(alice, MountService.Sync, DBMountsInfoIncrement.Parser, p => p.Mounts.ContainsKey(ChariotLook));
        Assert.Equal(0, owned.Mounts[ChariotLook].All.OverdueTimeMs);
        Assert.Contains(ChariotLook, Looks(alice));
        Assert.Equal(0, Count(alice, Stone));
    }

    [ClientDataFact]
    public async Task TheGuildShopSellsEachVoucherOncePerCharacterForContribution()
    {
        await using var alice = await _server.InWorldAsync("Alice");
        await _server.GmAsync(alice, "!lvl 60");
        await _server.GmAsync(alice, $"!item {Contribution} 200000");
        long opening = Count(alice, Contribution);
        Assert.Equal(0, await Buy(alice, (CostumeVoucher, 50000)));
        Assert.Equal(0, await Buy(alice, (TailVoucher, 30000)));
        Assert.Equal(opening - 80000, Count(alice, Contribution));
        Assert.Equal((1L, 1L), (Count(alice, 3993403), Count(alice, 3025503)));
        Assert.NotEqual(0, await Buy(alice, (CostumeVoucher, 50000)));
        Assert.Equal(opening - 80000, Count(alice, Contribution));
    }

    [ClientDataFact]
    public void EveryAddedCommodityIsPaidInTheCurrencyItsShopShows()
    {
        var data = _server.Service<GameData>();
        foreach (int id in Enumerable.Range(Clothes, 8).Concat([CostumeVoucher, TailVoucher]))
        {
            var row = data.Row("ShopCommodityConfig", id)!.Value;
            var shop = Assert.Single(data.Table("ShopConfig").Values, s => GameData.Int(s, "_iClassID") == GameData.Int(row, "_iClassID"));
            Assert.Equal(row.GetProperty("_kItemPerPrice")[0].GetInt64(), Assert.Single(shop.GetProperty("_kCurrencyDisplay").EnumerateArray()).GetInt64());
        }
        Assert.Equal(GuildShopClass, GameData.Int(data.Row("ShopCommodityConfig", CostumeVoucher)!.Value, "_iClassID"));
        Assert.Equal(GuildShopClass, GameData.Int(data.Row("ShopCommodityConfig", TailVoucher)!.Value, "_iClassID"));
    }

    [ClientDataFact]
    public void TheStoneIsAsLikelyAsAllRedScrollsOfTheTreasureDrawTogether()
    {
        var data = _server.Service<GameData>();
        var red = data.Table("DrawPoolConfig").Values.Where(r => GameData.Int(r, "_iGroupID") == 202).ToArray();
        var stone = Assert.Single(red, r => r.GetProperty("_kItem")[0][1].GetDouble() == Stone);
        Assert.Equal(28, GameData.Int(stone, "_iWeight"));
        Assert.Equal(56, red.Sum(r => GameData.Int(r, "_iWeight")));
        Assert.Equal(8, data.Table("ShopCommodityConfig").Values.Count(r => GameData.Int(r, "_iClassID") == AddedRows.StarlightClass));
    }

    [ClientDataFact]
    public void TheLimitedPoolsBoostedPetIsThirtyPercentOfItsGoldPetsAndGoldStaysAsRare()
    {
        var data = _server.Service<GameData>();
        var slot = data.Row("PetIncubationSlotConfig", 10008)!.Value;
        var draw = data.Row("DrawConfig", slot.GetProperty("_kDrawIds")[1].GetInt64())!.Value;
        JsonElement[] Rows(string groups)
        {
            var ids = draw.GetProperty(groups).EnumerateArray().Select(g => g.GetInt64()).ToHashSet();
            return [.. data.Table("DrawPoolConfig").Values.Where(r => ids.Contains(GameData.Int(r, "_iGroupID")))];
        }
        static long Weight(IEnumerable<JsonElement> rows) => rows.Sum(r => GameData.Int(r, "_iWeight"));

        var gold = Rows("_kGuaranteedBanner"); // the 60th hatch rolls these alone, so it gives the same share
        var boosted = Assert.Single(gold, r => r.GetProperty("_kItem")[0][1].GetInt64() == GameData.Int(slot, "_iUpPetID"));
        Assert.Equal(1, boosted.GetProperty("_kItem").GetArrayLength());
        Assert.Equal((450L, 1500L, 100000L), (GameData.Int(boosted, "_iWeight"), Weight(gold), Weight(Rows("_kSubBanner"))));
    }
}
