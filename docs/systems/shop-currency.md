# Currency Redemption and paid products

## Currency Redemption (2005 ITEM_EXCHANGE)

The shop's Currency Redemption window (functions 7005/7006 under shop 70, `UI_Sys_CoinExchangeWidgetCtrl`) turns one
currency into another at the rate of the client's `ItemExchangeConfig`. The widget opens on the currency it buys,
picks the currency it pays (Zeny is bought with Sacred Relic Crystal, Minted Coin with Zeny), reads the row keyed by
the paid item, shows `1:rate`, shows `count x rate` as what the player gets and caps the count at
`min(owned, single limit)`. It sends `ItemExchangeReq {itemId = paid item, count}`.

`ShopService.ExchangeCurrencyAsync` checks the row, its function, the count and the single limit, then pays `count`
of the paid item and grants `count x rate` of the target in one bag transaction. A request above the single limit is
refused with 209 "Single-exchange limit exceeded" instead of being trimmed (the client never sends one). The widget
shows "Redeemed" for result 0 and "Exchange failed" for anything else; balances arrive with the usual currency sync.

## Starlight Shop

Fork addition (owner's decision, 2026-12-22). The client ships the shop tab (`ShopConfig` 24: class 503, function 70511,
currency 1250718 Starlight Stone) but no commodity, and `FunctionConfig` keeps the function at base level 999. This server
opens the function (`OpenContent.Functions`) and adds rows to the tables of a client export.

| Added row | Sells | Price |
| --- | --- | --- |
| `ShopCommodityConfig` 5030001 | Phoenix costume 40060010 | 8 Starlight Stones |
| 5030002 | Phoenix hair 70060010 | 6 |
| 5030003 | Phoenix wings 50060010 | 7 |
| 5030004 | Phoenix headwear 10060010 | 5 |
| 5030005 | Phoenix footprints 90040001 | 3 |
| 5030006 | Phoenix face paint 20060010 | 3 |
| 5030007 | crab mount 60040031 | 1 |
| 5030008 | Sun Chariot mount 60050010 | 5 |
| 26121 (guild shop, class 2701) | Meow Go costume voucher 3993403, once per character | 50,000 Guild Contribution (102) |
| 26122 (guild shop, class 2701) | cat tail voucher 3025503, once per character | 30,000 Guild Contribution (102) |
| `DrawPoolConfig` 20308 (group 202, weight 28) | the Starlight Stone in the treasure draw, as likely as all red scrolls together | |

| Rule | Where |
| --- | --- |
| The rows are added while the table loads; an id the client's table uses keeps the client's row; a synthetic data set gets none | `AddedRows.AddTo`, `GameData.LoadConfig` |
| A costume bought in class 503 unlocks only itself. Elsewhere a suit's costume includes its pieces | `ShopService.WholeSuit`, `WardrobeService.BuyFromShopLockedAsync` |
| The client gets the same rows, and its shop and pool lists are built again | `StarlightShop.Inject` (client hooks) |
| The draw's guarantee is a Starlight Stone or a red enchant scroll at even odds; the client's text 40996 promises the stone alone, so it names both in Chinese and English (owner's decision, 2026-12-23) | `StarlightShop.Relabel` (client hooks) |

The guild shop is `ShopConfig` 2701 (`enum_GuildBuildingShopClassID.GuildShop`, function 1342), bought with 82332 like any
shop; the Marketplace 2702 beside it spends the guild's own funds (104) with 32301. Until 2026-12-24 the two vouchers were
in class 260, the monster hunt shop, for its badges (500). They keep their ids, so a purchase made there still counts.

The two lists of rows must stay in step. A client without the hook hides the tab, since the tab has no commodity there.
Selecting the costume previews the whole suit (`UI_Sys_AppearanceShopWidgetCtrl.ShowAppearanceEffect`), and the buy button
then opens the checkout with every previewed piece the player lacks, each with its own price and tick box.

## Paid products without payment (2001-2004)

The client buys through `Lua_SDK_PayMgr.ReqPurchaseRequest`: 2001 `CreateOrderReq {chargeType, chargeId}`, with charge
type 1 a `RechargeConfig` top-up (`UI_Sys_TopUpListWidgetCtrl`) and 2 a `ProductConfig` product: the pass
(`LC_BattlePassHelper.RequestBuyBattlePass`, `enum_ProductId.BattlePass` 7, the gift token 8) and the month cards
(`LC_MonthCardHelper.Purchase`, products 4-6). `ReqPurchaseRequest` opens the "Awaiting payment..." loader with
`Lua_UIManagerNew.ShowLoading(60, 23277)`, which closes by itself after 60 seconds. On the PC build
`Lua_SDK_PayMgr._onCreateOrderResult` hides it, shows `ErrMsg` for a nonzero result and otherwise opens
`orderData.data.transaction_url` if there is one.

`LC_AssetManager`'s dispatch never gives that method a refusal: a reply whose `result` (or `error`) is not 0 goes to
the DAL's `DecodeError`, and `LC_DAL_Payment` keeps `LC_BaseDAL.DecodeError`. That one only pops the code's
`ErrorCodeConfig` tip (`LC_PbHelper.Decode` -> `PopErrorCodeTip`, nothing for a code the table lacks, such as
[Kafra Points](kafra-points.md)' 1980) and calls an `errorHandler` that `LC_DAL_Payment._onInitMsgHandler` never
registers. So a refused order keeps the loader for its full minute, with the server's `ErrMsg` never shown; the
original server met the same client. The hook `OrderRefusals` gives `LC_DAL_Payment` its own `DecodeError` that sends a
`CREATE_ORDER` reply to `_onCreateOrderResult`, so the loader closes and `ErrMsg` shows at once; every other reply
goes to `LC_BaseDAL.DecodeError` as before.

By owner decision (2026-10-31) a purchase costs nothing on this server: `Ro3Emu:Shop:FreeProducts` (on by default;
off answers every order "feature unavailable", as before). With `Ro3Emu:KafraPoints:Enabled` (owner decision
2026-12-19) every order is paid instead in the account's [Kafra Points](kafra-points.md), its listed price times 100,
whatever `FreeProducts` says. `NewActivityService.Purchases` then:

- answers 2001 with result 0, an order id and `orderData` `{}` (so nothing is opened), and grants the goods in the
  order's own transaction, straight into the bag (inferred: the original paid after the store's callback);
- for a top-up grants `_kAward`, plus `_kFirstChargeAward` the first time the role buys that package or `_kAwardBonus`
  after (the panel shows "First Purchase Bonus" for the ids 2003 returns, else "Extra Bonus"), a ServerBound bonus as
  圣迹水晶 (see [ServerBound bonuses](#serverbound-bonuses)), and sends 2004 with the package id when the first-purchase
  bonus was paid;
- for a product grants its `_iAward` (a MultiverseGroupConfig id, or for the gift pack an AwardConfig id), plus the
  month card's `_iBuyAward` (paid when the card item converts, so a card from a shop or a letter pays it too); the pass and the month cards then take their entitlement items 703 / 701 / 702 exactly as
  for a gift (see [battle pass and month card](activities-battlepass-monthcard.md));
- answers 2003 with the PC packages whose first-purchase bonus is still open, and 2002 with 0 for an order it issued.

Only the PC rows are sold (`_iPlatform` 3, the panel's platform code without Android or iOS). The client data has no
purchase limit, so the caps are inferred, to keep a free shop from being an endless faucet:

| Charge | Cap |
|---|---|
| top-up package | `Ro3Emu:Shop:FreeTopUpsPerDay` (1) per game day (05:00), none when paid in Kafra Points; its first-purchase bonus once per role |
| gift pack (product type 1) | once per role |
| month card (type 2) | while the card's days stay below its `_iDayLimit` (`LC_MonthCardHelper.JustIsUpperLimit`), counting owned unconverted cards |
| pass (type 3) | while an open pass that takes the item is not premium and the item is not already owned |
| pass gift token | while none is owned, once per game day |

Purchases are counted per role in `activity_runtime` (`Purchases`, by `chargeType:chargeId`).

### ServerBound bonuses

`RechargeConfig` sells 圣迹水晶 (`_kAward` item 3) and pays both bonuses in item 16 (`_kAwardBonus`,
`_kFirstChargeAward`). Lua_GameDefine names 16 `enum_CurrencyType.ServerBound` and lists it in
`enum_ServerOnlyCurrencyType`, which `LC_DAL_Item` skips when it stores the currencies the server sends: the client
never keeps, shows or spends a balance of 16, and no config table charges it. Its `ItemConfig` row carries 圣迹水晶's
name, icon and type, and the panel shows the bonus as more crystals ("首充送" / "额外送"). So the bonus is credited
as 圣迹水晶 (`ItemId.Credited`, inferred: how the original server turned ServerBound into crystals is not in the client),
in the game's top-up and in the [Kafra shop](kafra-points.md). A role that still holds 16 from before (a bonus granted
as 16) has it moved into 圣迹水晶 at login, one commit with the economy entry `newactivity/<role>/server-bound/<id>`
(`ActivityPassService.FoldServerBoundAsync`, inferred).

In the current client the shop's recharge button (`UI_Sys_ShopPanelCtrl`), the appearance cart, the "+" on a
currency (`UI_Com_CoinItemWidgetCtrl`) and the month card buttons call `LC_ClientLinks.OpenRecharge`, which opens the
publisher's web console: a link from the GMT `/client/config` (`client_links.recharge_url`, schema
`ro3.client-links.v1`) that `LC_ClientLinkPolicy.IsAllowedUrl` accepts only on the `playgns.is` / `playgns3.is` hosts,
or else its default `https://console.playgns.is/`. `PublicParamConfig.RechargeExternalUrl` is no longer read, and
only the obtain-way jump of `ResourceObtainInfoConfig` row 4001 (action 25 `LC_InteractActions.OpenFunctionUI`, function
7003 Recharge, layer `TOPBAR`) still opens the top-up panel (`UI_Sys_TopUpPanel`). The client hooks send any publisher
link to the server's purchase address or nowhere (`UrlRewrite`, which matches the `playgenesis` and `playgns` hosts).
Without a purchase address the hook `TopUpPanel` makes `OpenRecharge` open the top-up panel through that same jump
(inferred: the buttons opened it before the publisher console replaced it), where a package is bought with 2001.

The month card buttons are given back their in-game order by the hook `MonthCardPurchase` (inferred: the client no
longer calls either function). The item's buy button and the panel's Buy All open the item's own confirmation
(`UI_Sys_ThreeDays_MonthCardItemWidgetCtrl._showBuyConfirmTipPanel`, UIWords `MonthCard_ConfirmBuy`), whose confirm
button calls `LC_MonthCardHelper.Purchase(productId)` and so sends 2001; Buy All buys
`PublicParamConfig.MonthCardAllBuyProductConfigID`, the product whose price that button shows. The pass buttons send
2001 themselves (`LC_BattlePassHelper`), except the novice pass's: `UI_Sys_Season_PassWidgetCtrl._onClickUnlock` returns
for 9201 and no `ProductConfig` row grants its premium item 920703. The server sells that item as its own product
`ActivityPassService.NovicePassProduct` (99201, $9.80, owner decision 2026-12-19, inferred), on the pass product's
cap; the hook `NovicePassPurchase` opens the pass buy panel for 9201, injects the matching `ProductConfig` row and
makes the panel's price, product id and "already purchased" check follow 9201 (the panel otherwise always shows
`enum_ProductId.BattlePass` and asks `HasAdvancedPass()` of the season pass). Both work once the hook `PayManager` stops the pay manager's first use from
overflowing the Lua stack (without the store's SDK its `Init` calls back into itself).
