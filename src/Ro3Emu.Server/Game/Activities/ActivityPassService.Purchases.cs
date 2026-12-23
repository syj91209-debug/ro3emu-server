using System.Globalization;
using Romsg;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Data.Config;
using Ro3Emu.Server.Game.Ownership;

namespace Ro3Emu.Server.Game;

/// <summary>
/// The cash shop (MG_Pay 2001-2004) without real payment: free with Ro3Emu:Shop:FreeProducts (owner decision 2026-10-31),
/// or paid in the account's Kafra Points with Ro3Emu:KafraPoints:Enabled (owner decision 2026-12-19, KafraPointsService:
/// the row's _iPrice times PointsPerDollar, debited in the order's own transaction). The client
/// buys through Lua_SDK_PayMgr.ReqPurchaseRequest: 2001 CreateOrderReq {chargeType 1 RechargeConfig / 2 ProductConfig,
/// chargeId}, from the top-up panel (UI_Sys_TopUpListWidgetCtrl), the pass buy panel (LC_BattlePassHelper,
/// enum_ProductId.BattlePass) and the month cards (LC_MonthCardHelper.Purchase). On the PC build _onCreateOrderResult hides
/// the "Awaiting payment..." loader, shows ErrMsg for a nonzero result and otherwise opens orderData.data.transaction_url
/// when there is one; "{}" opens nothing. LC_AssetManager hands a nonzero result to LC_BaseDAL.DecodeError instead, which
/// shows only the code's ErrorCodeConfig tip, so ErrMsg reaches the player through the client hook OrderRefusals
/// (docs/systems/shop-currency.md). The goods go straight into the bag in the order's transaction (inferred: the
/// original paid after the store's callback); the pass and the month cards then take their owned entitlement items as
/// for a gift (ReconcilePassAsync / ReconcileMonthCardAsync). The top-up panel lists the first-purchase bonus for the
/// ids 2003 returns and drops an id when 2004 names it.
/// Caps, all (inferred) as the client data has no purchase limit: a free top-up package FreeTopUpsPerDay times per game
/// day (paid in points, as often as the points last), its first-purchase bonus once per role; a gift pack once; a month card only below the card's own day limit
/// (LC_MonthCardHelper.JustIsUpperLimit); the pass only while the open pass is not premium and its item is not owned;
/// the pass gift token while none is owned, once per game day.
/// </summary>
public sealed partial class ActivityPassService
{
    public const uint CreateOrder = 2001, PayResult = 2002, FirstRechargeAward = 2003, FirstRechargeUpdate = 2004;

    /// <summary>EPayChargeType (Lua_SDK_PayMgr) and EProductType (MG_Pay.proto).</summary>
    private const long ChargeRecharge = 1, ChargeProduct = 2, ProductGiftPack = 1, ProductMonthCard = 2, ProductPass = 3;

    /// <summary>The PC rows: UI_Sys_TopUpPanelCtrl's m_kPlatformCode when neither UNITY_ANDROID nor UNITY_IOS.</summary>
    internal const long PcPlatform = 3;

    private const long MonthCardActivity = 199;
    private const int MonthCardType = 21, PassType = 23;

    /// <summary>
    /// The novice pass premium (BattlePassConfig 9201 _iPremiumItemId), which no ProductConfig row sells: the client's
    /// unlock button returns for 9201 (UI_Sys_Season_PassWidgetCtrl._onClickUnlock) and no award grants the item. Sold
    /// under this id, which the client hook NovicePassPurchase gives the pass buy panel, for NovicePassPrice dollars
    /// (980 Kafra Points at 100 a dollar). Owner decision 2026-12-19 (inferred: the original sold no such product).
    /// </summary>
    public const long NovicePassProduct = 99_201;

    private const double NovicePassPrice = 9.8;
    private const long NovicePass = 9201;

    public async Task CreateOrderAsync(GameSession session, CreateOrderReq req)
    {
        var response = new CreateOrderResp { ChargeId = req.ChargeId, ChargeType = req.ChargeType };
        long firstCharge = 0;
        string? refusal = null;
        if (!ShopOpen || session.Role == null) response.Result = ErrorCodes.FeatureUnavailable;
        else
        {
            var lease = _deadlines.Capture(session);
            bool stale = false;
            await _activities.AdmittedLocalAsync(session, "activity/purchase", async () =>
            {
                if (stale = !_deadlines.IsCurrent(session, lease)) return;
                string order = $"ro3emu-{session.Role.Id.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}";
                (response.Result, firstCharge, refusal) = await PurchaseAsync(session, req, order);
                if (response.Result == 0) { response.OrderId = order; response.OrderData = "{}"; }
                stale = !_deadlines.IsCurrent(session, lease);
            });
            if (stale) return;
        }
        if (response.Result != 0) response.ErrMsg = refusal ?? ErrorText(response.Result);
        await session.SendGameAsync(CreateOrder, response);
        if (firstCharge > 0) await session.SendGameAsync(FirstRechargeUpdate, new UpdateRechargeFirstAwardResp { RechargeId = firstCharge });
    }

    /// <summary>2002: an order this server issued to the role is paid already; anything else is "Order does not exist".</summary>
    public Task PayResultAsync(GameSession session, PayResultReq req) => session.SendGameAsync(PayResult, new PayResultResp
    {
        OrderId = req.OrderId,
        Result = !ShopOpen ? ErrorCodes.FeatureUnavailable
            : session.Role != null && req.OrderId.StartsWith($"ro3emu-{session.Role.Id.ToString(CultureInfo.InvariantCulture)}-",
                StringComparison.Ordinal) ? 0 : ErrorCodes.ShopGiftOrderMissing,
    });

    /// <summary>2003: the PC packages whose first-purchase bonus the role has not taken.</summary>
    public Task FirstRechargeAwardsAsync(GameSession session)
    {
        var response = new GetRechargeFirstAwardResp();
        if (!ShopOpen || session.Activities.ActivityRuntime is not { } runtime) response.Result = ErrorCodes.FeatureUnavailable;
        else response.IdList.Add(RechargeConfig.All(_data)
            .Where(r => r.Platform == PcPlatform && r.FirstChargeAward.Length >= 2
                && runtime.Purchases.GetValueOrDefault(PurchaseKey(ChargeRecharge, r.Id)) is not { Total: > 0 })
            .Select(r => r.Id).Order());
        return session.SendGameAsync(FirstRechargeAward, response);
    }

    private static string PurchaseKey(long chargeType, long id) => $"{chargeType}:{id}";

    /// <summary>Orders are taken when they are free or paid in Kafra Points; points win when both are on.</summary>
    private bool ShopOpen => _freeProducts || _points.Enabled;

    private string ErrorText(long code) => ErrorCodeConfig.Get(_data, code) is { Message: [var text, ..] } && _data.Text(text) is { Length: > 0 } s
        ? s : code.ToString(CultureInfo.InvariantCulture);

    private long GameDayNumber => DateOnly.FromDateTime(DailyActivityService.GameDay(_clock.GetLocalNow().DateTime)).DayNumber;

    private async Task<(int Result, long FirstCharge, string? Refusal)> PurchaseAsync(GameSession session, CreateOrderReq req, string order)
    {
        if (!session.Activities.ActivitiesReady || session.Activities.NewActivities == null || session.Activities.ActivityRuntime == null
            || session.Progress == null || session.Role is not { } role)
            return (ErrorCodes.FeatureUnavailable, 0, null);
        string key = PurchaseKey(req.ChargeType, req.ChargeId);
        var bought = session.Activities.ActivityRuntime.Purchases.GetValueOrDefault(key) ?? new PurchaseRecord();
        long day = GameDayNumber;
        int today = bought.Day == day ? bought.DayCount : 0;
        (int Result, List<AwardGrant> Grants, long FirstCharge) priced = req.ChargeType switch
        {
            ChargeRecharge => Recharge(req.ChargeId, bought, today),
            ChargeProduct => Product(session, req.ChargeId, bought, today),
            _ => (ErrorCodes.TopUpType, [], 0),
        };
        if (priced.Result != 0) return (priced.Result, 0, null);
        var debit = await DebitAsync(role, req, order, priced.Grants);
        if (debit.Refusal != null) return (ErrorCodes.KafraPointsShort, 0, debit.Refusal);
        var runtime = CloneRuntime(session);
        runtime.Purchases[key] = new PurchaseRecord { Total = bought.Total + 1, Day = day, DayCount = today + 1 };
        int result;
        try
        {
            result = await _activities.CommitAsync(session, session.Activities.NewActivities.Clone(), extra: priced.Grants, runtime: runtime,
                persist: Payment(debit.Plan, role, req, order, priced.Grants), source: "purchase/" + order);
        }
        // Another role of the account spent the points between the read and the commit: nothing was granted.
        catch (Exception e) when (KafraPointsService.Shortage(e) is { } shortage)
        {
            return (ErrorCodes.KafraPointsShort, 0, _points.ShortText(debit.Cost, shortage.Held));
        }
        if (result != 0) return (result, 0, null);
        await ReconcilePassAsync(session);
        await ReconcileMonthCardAsync(session);
        return (0, priced.FirstCharge, null);
    }

    /// <summary>What joins a paid order's transaction: its debit and, for a top-up, its base crystals (KafraTopUps: _kAward, the
    /// first grant). Null for a free order.</summary>
    private Action<RoleItemPlanBuilder>? Payment(KafraPointsChangePlan? debit, Role role, CreateOrderReq req, string order,
        List<AwardGrant> grants)
    {
        if (debit == null) return null;
        var topUp = req.ChargeType == ChargeRecharge
            ? KafraTopUps.Of(KafraTopUps.GameKeyPrefix + order, role.Account, grants[0].Entry, grants[0].Count, _points.NowUtc) : null;
        return tx =>
        {
            tx.Add(debit);
            if (topUp != null) tx.Add(topUp);
        };
    }

    /// <summary>
    /// The order's Kafra Points debit (KafraPointsService): none when they are off or the row has no price, a refusal text
    /// when the wallet cannot pay it, else the plan that joins the order's transaction, its ledger note the goods.
    /// </summary>
    private async Task<(KafraPointsChangePlan? Plan, long Cost, string? Refusal)> DebitAsync(Role role, CreateOrderReq req, string order,
        List<AwardGrant> grants)
    {
        long cost = _points.Enabled ? _points.Price(ListedPrice(req)) : 0;
        if (cost == 0) return (null, 0, null);
        var wallet = await _points.WalletAsync(role.Account);
        if (_points.Available(wallet) is var held && held < cost) return (null, cost, _points.ShortText(cost, held));
        string note = string.Join(", ", grants.Select(g => $"{_data.ItemName(g.Entry)} x{g.Count.ToString(CultureInfo.InvariantCulture)}"));
        return (_points.Change(role.Account, wallet, -cost, KafraPointsService.Purchase, KafraTopUps.GameKeyPrefix + order, role.Id,
            note, null), cost, null);
    }

    /// <summary>The order row's _iPrice in US dollars.</summary>
    private double ListedPrice(CreateOrderReq req) => req.ChargeType == ChargeRecharge
        ? RechargeConfig.Get(_data, req.ChargeId)?.Price ?? 0
        : req.ChargeId == NovicePassProduct ? NovicePassPrice : ProductConfig.Get(_data, req.ChargeId)?.Price ?? 0;

    /// <summary>A top-up: _kAward, plus _kFirstChargeAward the first time or _kAwardBonus after (UI_Sys_TopUpListWidgetCtrl
    /// shows "First Purchase Bonus" for an id 2003 listed, else "Extra Bonus").</summary>
    private (int, List<AwardGrant>, long) Recharge(long id, PurchaseRecord bought, int today)
    {
        if (RechargeConfig.Get(_data, id) is not { } row || row.Platform != PcPlatform || Grant(row.Award) is not { } award)
            return (ErrorCodes.TopUpOption, [], 0);
        if (!_points.Enabled && today >= Math.Max(1, _freeTopUpsPerDay)) return (ErrorCodes.TopUpLimit, [], 0);
        bool first = bought.Total == 0 && Grant(row.FirstChargeAward) != null;
        List<AwardGrant> grants = [award];
        if (Grant(first ? row.FirstChargeAward : row.AwardBonus) is { } bonus) grants.Add(bonus);
        return (0, grants, first ? row.Id : 0);
    }

    /// <summary>A RechargeConfig [item, count] pair, ServerBound credited as 圣迹水晶 (ItemId.Credited).</summary>
    private AwardGrant? Grant(long[] pair) => pair is [> 0 and <= int.MaxValue, > 0 and <= int.MaxValue, ..]
        && ItemId.Credited((int)pair[0]) is var entry && _data.Row("ItemConfig", entry) != null ? new AwardGrant(entry, (int)pair[1]) : null;

    /// <summary>
    /// (inferred) At login, a ServerBound balance the role holds moves into 圣迹水晶 in one ledgered commit: before
    /// ItemId.Credited, top-up bonuses and Kafra shop letters paid ServerBound, which the client never shows or spends.
    /// </summary>
    internal async Task FoldServerBoundAsync(GameSession session)
    {
        long held = session.Progress?.Currency.GetValueOrDefault(ItemId.ServerBoundCrystal) ?? 0;
        if (session.Activities.NewActivities is not { } state || held <= 0) return;
        int count = (int)Math.Min(held, int.MaxValue);
        await _activities.CommitAsync(session, state.Clone(), costs: [(ItemId.ServerBoundCrystal, count)],
            extra: [new AwardGrant(ItemId.Crystal, count)], source: $"server-bound/{Guid.NewGuid():N}");
    }

    private (int, List<AwardGrant>, long) Product(GameSession session, long id, PurchaseRecord bought, int today)
    {
        if (id == NovicePassProduct) return NoviceProduct(session, today);
        if (ProductConfig.Get(_data, id) is not { } row || row.Platform != PcPlatform) return (ErrorCodes.TopUpOption, [], 0);
        List<AwardGrant> grants;
        try { grants = [.. _awards.ResolveTask(session, row.Award, Playbook(session)).Grants]; }
        catch (AwardResolutionException) { return (ErrorCodes.RewardMissing, [], 0); }
        if (grants.Count == 0) return (ErrorCodes.RewardMissing, [], 0);
        int result = row.Type switch
        {
            ProductGiftPack => bought.Total > 0 ? ErrorCodes.AlreadyPurchased : 0,
            ProductMonthCard => MonthCardRoom(session, grants),
            ProductPass => PassRoom(session, grants, today),
            _ => ErrorCodes.TopUpType,
        };
        return (result, grants, 0);
    }

    /// <summary>NovicePassProduct: the novice pass's premium item, on the pass product's terms (PassRoom).</summary>
    private (int, List<AwardGrant>, long) NoviceProduct(GameSession session, int today)
    {
        if (BattlePassConfig.Get(_data, NovicePass) is not { PremiumItemId: > 0 and <= int.MaxValue } pass
            || _data.Row("ItemConfig", pass.PremiumItemId) == null) return (ErrorCodes.TopUpOption, [], 0);
        List<AwardGrant> grants = [new AwardGrant((int)pass.PremiumItemId, 1)];
        return (PassRoom(session, grants, today), grants, 0);
    }

    /// <summary>The month cards whose item the product grants, below their day limit. The conversion pays their _iBuyAward (ReconcileMonthCardAsync).</summary>
    private int MonthCardRoom(GameSession session, List<AwardGrant> grants)
    {
        if (ActivityError(session, MonthCardActivity, MonthCardType) is var error and not 0) return error;
        var cards = MonthCardConfig.All(_data).Where(c => grants.Any(g => g.Entry == c.Item)).ToList();
        if (cards.Count == 0) return ErrorCodes.TopUpOption;
        var owned = session.Activities.NewActivities!.ActivityInfo[MonthCardActivity].ActivityParam.MonthCard.Infos;
        foreach (var card in cards)
        {
            long lastDays = owned.GetValueOrDefault(card.Id) is { } info && info.ExpireTs > Now ? info.LastDays : 0;
            // Owned cards not yet converted count as the days they will add.
            lastDays += Owned(session, (int)card.Item) * card.Day;
            if (lastDays + card.Day >= card.DayLimit) return ErrorCodes.TopUpLimit;
        }
        return 0;
    }

    /// <summary>The open passes whose premium or gift item the product grants (BattlePassConfig).</summary>
    private int PassRoom(GameSession session, List<AwardGrant> grants, int today)
    {
        var passes = BattlePassConfig.All(_data).Where(p => ActivityError(session, p.Id, PassType) == 0).ToList();
        var premium = passes.Where(p => grants.Any(g => g.Entry == p.PremiumItemId)).ToList();
        var gift = passes.Where(p => grants.Any(g => g.Entry == p.GiftItemId)).ToList();
        if (premium.Count == 0 && gift.Count == 0) return ErrorCodes.BattlePassClosed;
        if (premium.Count > 0 && premium.All(p => Owned(session, (int)p.PremiumItemId) > 0
            || session.Activities.NewActivities!.ActivityInfo[p.Id].ActivityParam.BattlePass.Premium)) return ErrorCodes.AlreadyPurchased;
        if (gift.Count > 0 && (today > 0 || gift.Any(p => Owned(session, (int)p.GiftItemId) > 0))) return ErrorCodes.TopUpLimit;
        return 0;
    }
}

public sealed partial class ActivityRuntimeState
{
    /// <summary>Cash shop purchases by "chargeType:chargeId" (ActivityPassService.PurchaseAsync).</summary>
    public Dictionary<string, PurchaseRecord> Purchases { get; set; } = [];
}

public sealed class PurchaseRecord
{
    public long Total { get; set; }
    public long Day { get; set; }
    public int DayCount { get; set; }
}
