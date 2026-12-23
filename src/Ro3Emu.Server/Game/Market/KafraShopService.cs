using System.Globalization;
using Microsoft.Extensions.Options;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game;

/// <summary>How a shop order ended.</summary>
public enum KafraShopStatus { Bought, Closed, UnknownOffer, BadOrder, NotYourCharacter, NotEnough }

/// <summary>A shop order's outcome: <see cref="Balance"/> is the wallet after the order, or what it held when refused for
/// too few points.</summary>
public readonly record struct KafraShopResult(KafraShopStatus Status, long Cost, long Balance);

/// <summary>One package on sale: its RechargeConfig row or the realm's pack (<see cref="KafraShopOptions.Packs"/>), its price
/// in Kafra Points and the goods it mails; a pack also has its <see cref="Name"/> and the <see cref="Worth"/> it is shown
/// against.</summary>
public sealed record KafraShopOffer(long Id, long Cost, IReadOnlyList<MailService.Attachment> Goods, string Name = "", long Worth = 0);

/// <summary>
/// The website's Kafra shop (docs/systems/kafra-points.md; a fork addition, not original behavior). From the web panel a
/// player spends Kafra Points on the PC top-up packages (RechargeConfig rows of <see cref="ActivityPassService.PcPlatform"/>),
/// also when their client has no working top-up panel (the Android client). A package costs what the game's top-up panel
/// charges for it (<see cref="KafraPointsService.Price"/> of _iPrice) and holds _kAward with _kAwardBonus, what a repeat
/// top-up in the game gives. (inferred) The first-purchase bonus (_kFirstChargeAward) stays with the game's panel: the
/// shop neither gives it nor touches the role's purchase record. Beside them it sells the realm's own packs
/// (Ro3Emu:KafraShop:Packs), at the price the realm sets and without a limit. The goods arrive by mail at a character of the buyer's
/// account, never expiring; the mail and the debit commit in one transaction (MailService.SendRawOnceAsync) once per order
/// id, so an order sent again neither charges nor mails twice.
/// </summary>
public sealed partial class KafraShopService(GameData data, RoleStore roles, MailService mail, KafraPointsService points,
    IOptions<ServerOptions> options, ILogger<KafraShopService> log)
{
    /// <summary>(inferred) An order id is the page's own: 8 to 64 ASCII letters, digits or dashes.</summary>
    public const int MinOrderLength = 8, MaxOrderLength = 64;

    /// <summary>The BindType of a bound item, as a reward row's _kIsBindGive [1] gives it.</summary>
    private const int Bound = 1;

    private readonly bool _english = options.Value.TextLanguage == ServerOptions.English;
    private readonly List<KafraShopPack> _packList = options.Value.KafraShop.Packs;
    private KafraShopOffer[]? _packs;

    /// <summary>The shop sells only while purchases cost Kafra Points (Ro3Emu:KafraPoints:Enabled).</summary>
    public bool Open => points.Enabled;

    /// <summary>The packages on sale, cheapest first: the PC rows with a price and a known _kAward item, and the packs.</summary>
    public IReadOnlyList<KafraShopOffer> Offers() =>
        [.. RechargeConfig.All(data).Select(Offer).OfType<KafraShopOffer>().Concat(Packs).OrderBy(o => o.Cost).ThenBy(o => o.Id)];

    /// <summary>The packs on sale, read once: each whose Id names no RechargeConfig row and whose items ItemConfig all
    /// holds. Another is logged and left out.</summary>
    private KafraShopOffer[] Packs => _packs ??= SoldPacks();

    private KafraShopOffer[] SoldPacks()
    {
        var topUps = RechargeConfig.All(data).Select(r => r.Id).ToHashSet();
        List<KafraShopOffer> sold = [];
        foreach (var pack in _packList)
        {
            MailService.Attachment[] goods =
                [.. pack.Items.Select(i => new MailService.Attachment(ItemId.Credited(i.Item), i.Count, i.Bind ? Bound : 0))];
            if (topUps.Contains(pack.Id) || goods.Any(g => ItemConfig.Get(data, g.Entry) == null)) LogPackLeftOut(log, pack.Id, pack.Name);
            else sold.Add(new(pack.Id, pack.Points, goods, pack.Name.Trim(), pack.Worth));
        }
        return [.. sold];
    }

    private KafraShopOffer? Offer(RechargeConfig row)
    {
        long cost = points.Price(row.Price);
        if (row.Platform != ActivityPassService.PcPlatform || cost <= 0 || Good(row.Award) is not { } award) return null;
        return new(row.Id, cost, Good(row.AwardBonus) is { } bonus ? [award, bonus] : [award]);
    }

    /// <summary>An [item, count] pair of the row as a mail attachment, ServerBound credited as 圣迹水晶 (ItemId.Credited);
    /// null when it is empty or names no ItemConfig row.</summary>
    private MailService.Attachment? Good(long[] pair) => pair is [> 0 and <= int.MaxValue, > 0 and <= int.MaxValue, ..]
        && ItemId.Credited((int)pair[0]) is var entry && ItemConfig.Get(data, entry) != null
            ? new MailService.Attachment(entry, (int)pair[1]) : null;

    /// <summary>
    /// Buys package <paramref name="offerId"/> with <paramref name="account"/>'s points and mails it to the account's
    /// character <paramref name="roleId"/>, once under <paramref name="order"/>.
    /// </summary>
    public async Task<KafraShopResult> BuyAsync(string account, long roleId, long offerId, string order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (!Open) return new(KafraShopStatus.Closed, 0, 0);
        if (!ValidOrder(order)) return new(KafraShopStatus.BadOrder, 0, 0);
        if (Offers().FirstOrDefault(o => o.Id == offerId) is not { } offer) return new(KafraShopStatus.UnknownOffer, 0, 0);
        if (!(await roles.ForAccountAsync(account)).Any(r => r.Id == roleId)) return new(KafraShopStatus.NotYourCharacter, offer.Cost, 0);
        var wallet = await points.WalletAsync(account);
        if (points.Available(wallet) is var held && held < offer.Cost) return new(KafraShopStatus.NotEnough, offer.Cost, held);
        try { await DeliverAsync(account, wallet, roleId, offer, order); }
        catch (Exception e) when (KafraPointsService.Shortage(e) is { } shortage)
        {
            return new(KafraShopStatus.NotEnough, offer.Cost, shortage.Held);
        }
        long balance = await points.BalanceAsync(account) ?? 0;
        LogBought(log, account, offer.Id, offer.Cost, roleId, order, balance);
        return new(KafraShopStatus.Bought, offer.Cost, balance);
    }

    private static bool ValidOrder(string order) => order.Length is >= MinOrderLength and <= MaxOrderLength
        && order.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// <summary>The mail with the goods, and the debit and the top-up (KafraTopUps) in its transaction; the debit's refusal rolls
    /// back the mail.</summary>
    private Task<string> DeliverAsync(string account, KafraWalletState wallet, long roleId, KafraShopOffer offer, string order)
    {
        string key = string.Create(CultureInfo.InvariantCulture, $"{KafraTopUps.WebKeyPrefix}{roleId}/{offer.Id}/{order}");
        var debit = points.Change(account, wallet, -offer.Cost, KafraPointsService.Purchase, key, roleId, Note(offer), null);
        // A pack is no top-up, whatever it holds.
        var topUp = offer.Name.Length > 0 ? null : KafraTopUps.Of(key, account, offer.Goods[0].Entry, offer.Goods[0].Count, points.NowUtc);
        return mail.SendRawOnceAsync(roleId, MailTitle, MailText(offer.Cost), offer.Goods,
            string.Create(CultureInfo.InvariantCulture, $"kafra/shop/{offer.Id}/{order}"), tx =>
            {
                tx.Add(debit);
                if (topUp != null) tx.Add(topUp);
            },
            expiresAt: DateTimeOffset.MaxValue);
    }

    /// <summary>The ledger note: the goods, as the game's top-up orders write them, after a pack's name.</summary>
    private string Note(KafraShopOffer offer)
    {
        string goods = string.Join(", ", offer.Goods.Select(g => $"{data.ItemName(g.Entry)} x{g.Count.ToString(CultureInfo.InvariantCulture)}"));
        return offer.Name.Length > 0 ? $"{offer.Name}: {goods}" : goods;
    }

    /// <summary>(inferred) The mail's title and text, in the server's text language: the client has no template for it.</summary>
    private string MailTitle => _english ? "Kafra Shop" : "卡普拉商城";

    private string MailText(long cost) => _english
        ? string.Create(CultureInfo.InvariantCulture, $"Here is what you bought in the Kafra Shop on the website for {cost:N0} Kafra Points.")
        : string.Create(CultureInfo.InvariantCulture, $"你在官网卡普拉商城花费 {cost:N0} 卡普拉点数购买的物品已送达，请领取附件。");

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Kafra shop: {Account} bought package {Offer} for {Cost} points, mailed to role {Role} (order {Order}, balance {Balance})")]
    private static partial void LogBought(ILogger logger, string account, long offer, long cost, long role, string order, long balance);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Kafra shop: pack {Pack} ({Name}) is not sold: its Id is a RechargeConfig row's, or ItemConfig lacks one of its items")]
    private static partial void LogPackLeftOut(ILogger logger, long pack, string name);
}
