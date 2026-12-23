# Kafra Points (fork addition)

**Not original behavior.** The original game charged real money through the store's SDK. This server has no payment
and charges nothing, so by owner decision (2026-12-19) the cash shop is paid in an account's own currency, the Kafra
Points (卡普拉点数). Every account starts with some, receives more each day (a fixed amount, or from `DrawFrom` a draw
at its first login), may check in for more on the website, and operators give more. The client knows nothing of them:
it sends the same order and, with the client hook `OrderRefusals`, shows the server's `ErrMsg` when the points are
short ([paid products](shop-currency.md#paid-products-without-payment-2001-2004)). The feature is off by default.

## Configuration

`Ro3Emu:KafraPoints` (`KafraPointsOptions`), checked at start:

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Turns the shop to points and starts the daily points. |
| `DailyStipend` | 200 | Points each account receives per game day (05:00), 0 to 1 000 000. |
| `PointsPerDollar` | 100 | Points per US dollar of an order's listed price, 0 to 1 000 000. |
| `StartingPoints` | 0 | Points every account receives once, at its first game login; 0 to 100 000 000. See [starting points](#starting-points). |
| `StipendFrom` | empty | The first game day (`yyyy-MM-dd`) daily points are owed for. Empty: each account's creation day. |
| `DrawFrom` | empty | The first game day (`yyyy-MM-dd`) of the daily draw, which replaces the daily points from that day. Empty: no draw. |
| `StipendUntil` | empty | The last game day (`yyyy-MM-dd`) daily points are owed for. Empty: the day before `DrawFrom` (no end without a draw). Set it to `DrawFrom` to start the draw on a day whose daily points are already owed. |
| `DrawTiers` | the table below | The draw's tiers, a list of `{ "Points": n, "Weight": w }`; each is drawn with its weight's share of all weights. Points and weights are 1 to 1 000 000. |

When the feature is turned on for a realm that already has players, set `StipendFrom` to that day. Otherwise every
existing account is owed the days since it was created.

With `Enabled` on, the shop takes orders whatever `Ro3Emu:Shop:FreeProducts` says, and charges points for them.
`Ro3Emu:Pass:FreePremium` should be off, so the premium pass is bought like the rest. A realm that had it on sets
`Ro3Emu:Pass:RevokePremiumBefore` to the time it went off, which takes back the premium tracks opened free
([battle pass](activities-battlepass-monthcard.md)).

## Starting points

By owner decision (2026-12-20, 3000 on the live realm) every account starts with `StartingPoints`, credited once
under its own ledger key `kafra/starting/<account>` (kind `starting`, "开局赠送" on the panel), so no path credits them
twice (`KafraPointsService.GiveStartingPointsAsync`):

- an account at its first game login (`SdkEndpoints`), whether the login registered it or it was made on the panel.
  Each login reads the key first, so only the first one writes;
- every account without them at the server's start (`KafraStartingPoints.SweepAsync`): one registered before the
  setting, or while Kafra Points were off, or whose credit failed. So turning the setting on also pays the existing
  accounts.

The server's own bot accounts (`bot-` names, `AccountStore.IsBotAccount`) get none.

## The daily draw

From `DrawFrom` no day earns `DailyStipend` (or from the day after `StipendUntil` when that is set): the days before it
are still owed as above. Instead each account draws once
a game day, at the first login of one of its roles that day (or at 05:00 for a role online then), and the role sees the
result in the GM marquee about ten seconds later, when the map has loaded: "卡普拉每日抽奖：今天抽到 N 卡普拉点数，当前共 M
点。" The table is the owner's (2026-12-20), 5000 points expected a draw:

| Points | Chance |
|---:|---:|
| 1 000 | 26.5% |
| 2 000 | 30% |
| 3 000 | 17.5% |
| 5 000 | 11% |
| 8 000 | 7% |
| 15 000 | 4% |
| 30 000 | 3% |
| 100 000 | 1% |

It replaced the first table (2026-12-19, 4000 expected: 28%, 31%, 19%, 10%, 6%, 4%, 1.5% and 0.5% for the same
tiers) from the game day 2026-12-20; a draw already credited keeps its points.

| Rule | Where |
|---|---|
| A draw is credited once per account and day (key `kafra/draw/<account>/<day>`): another role, a relog or a second login the same day draws nothing. A day without a login has no draw. | `KafraPointsService.DrawAsync` |
| The tier is drawn when the change is written, with a secure random roll; the ledger row (`draw`) holds the points. | `KafraPointsService.Pick` |
| The login step runs after every other one; a failed draw is logged and the next login that day tries again. | `KafraDailyDraw` |

## The daily check-in

By owner decision (2026-12-21) an account also checks in once a game day on the web panel (每日签到), besides the daily
draw. A check-in pays the account's check-in value, rounded down, in Kafra Points. Then the value moves the way the
player chose:

- **steady** (稳定): +1%;
- **floating** (浮动): by an amount drawn at the check-in, uniform in steps of 0.01% from -X% to +(X+1)%. X, 1 to 50, is
  the account's own for the day and the page shows it before the player chooses.

The value starts at 2000 and has no limit either way: steady days keep it growing, a run of bad floating days drains
it. While it is below 2000 the player may set it back to 2000 for 1000 points (「我不玩了把钱换我」).

`Ro3Emu:KafraPoints:CheckIn` (`KafraCheckInOptions`), checked at start. The check-in opens only with Kafra Points on.

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Turns the check-in on. |
| `BaseValue` | 2000 | The value an account starts at and the reset sets back, 1 to 100 000 000 000 000. |
| `StableBasisPoints` | 100 | The steady check-in's change in hundredths of a percent (100: +1%), 0 to 10 000. |
| `FloatMinPercent`, `FloatMaxPercent` | 1, 50 | The bounds of X, 0 to 99, the first not above the second. |
| `ResetCost` | 1000 | The reset's price in points, 0 to 100 000 000. |
| `MaxValue` | 0 | The highest value a check-in leaves. 0: none (the owner's choice); otherwise from `BaseValue` to 100 000 000 000 000. |
| `From` | empty | The first game day (`yyyy-MM-dd`) of the check-in. Empty: as soon as it is enabled. |

The bound of 100 000 000 000 000 is the code's, not a rule: the value is kept in ten-thousandths of a point in a 64-bit
integer.

| Rule | Where |
|---|---|
| One check-in per account and game day (05:00, `GameCalendar`): the account's row keeps the day of its last one (`kafra_checkin.last_day`). A second check-in that day, in either mode, is refused. A missed day changes nothing. | `KafraCheckInPlan` |
| Only an account that plays checks in: not a bot (`bot-`), with at least one character. | `KafraCheckInService.EligibleAsync` |
| The value is kept to four decimals (ten-thousandths of a point). The check-in pays it rounded down, then moves it by the change, rounded down to a ten-thousandth, never below 0 nor above `MaxValue`. A value of 0 pays nothing until it is reset. | `KafraCheckInPlan.Next` |
| The payment, the new value and the log row commit in one transaction. The points are a ledger row of kind `checkin` (note: the mode) under the key `kafra/checkin/<account>/<day>`, and the daily points owed are credited with it. | `KafraCheckInPlan` |
| X is HMAC-SHA256 of `<account>/<day>` under the realm's secret (`kafra_checkin_key`, made at random by the migration): the same all day, different for each account, unknown before the day. | `KafraCheckInService.Range` |
| The floating change is drawn with a secure generator when the player checks in. A second request the same day is refused inside the transaction, so nobody draws twice. | `KafraCheckInService.CheckInAsync` |
| The reset is offered only while the value is below `BaseValue`, before or after the day's check-in, and does not use up the day. It charges `ResetCost` (ledger kind `checkin-reset`, key `kafra/checkin-reset/<account>/<n>` for the account's n-th reset) and sets the value in one transaction; a balance below the cost refuses it and changes nothing. | `KafraCheckInResetPlan` |
| Every check-in and reset is a `kafra_checkin_log` row: the day, the mode (`stable`, `float`, `reset`), the points, the value before and after, the change and X. The page shows the last 30 days. | `KafraCheckInPlan.Log` |

Checked in steadily every day, an account is paid:

| Day | Points that day | Points in all |
|---:|---:|---:|
| 1 | 2 000 | 2 000 |
| 30 | 2 669 | 69 558 |
| 90 | 4 848 | 289 684 |
| 180 | 11 872 | 999 071 |
| 365 | 74 818 | 7 356 494 |

From day 94 a steady check-in pays more than the draw's expected 5000. The floating change is +0.5% on average and
swings widely: a simulation of 90 floating days, resetting whenever the value fell below the base, paid about 330 000
points on average and 1 490 000 at the 99th percentile.

## The wallet

One wallet per game account, shared by its roles (`kafra_wallet`). The balance never goes below zero: the change plan
refuses first, and the table's CHECK would refuse anyway.

| Rule | Where |
|---|---|
| An account is owed `DailyStipend` for every game day from the later of its creation day (`account.created_utc`, in the server's zone) and `StipendFrom`. | `KafraPointsService.StartDay` |
| The days owed are credited when the wallet is next written (a purchase or a grant), all at once, as one `stipend` ledger row whose note is the number of days. A read shows the balance with the days owed, without writing. | `KafraPointsChangePlan.Accrue`, `KafraPointsService.Available` |
| A wallet keeps the last day it was credited up to (`stipend_day`), so no day is credited twice. | `KafraWalletState.Owed` |
| While the feature is off no day is owed. A wallet written then (an operator grant) moves its day forward, so turning the feature on later does not pay those days. | `KafraPointsService.DailyStipend` |
| Each change happens once under its source key (`kafra_ledger.source_key` is unique). The same key again changes nothing and answers the balance. | `KafraPointsChangePlan` |
| A change the balance cannot pay is refused inside its transaction, so the day's credit and, in a purchase, the goods roll back with it. | `KafraPointsShortException` |

Every change is a `kafra_ledger` row: the change, the balance after it, its kind (`stipend`, `starting`, `draw`,
`checkin`, `checkin-reset`, `grant`, `purchase`), its source key, the role, a note and the actor (the staff member,
`ai`, or none).

## The shop

The orders are those of [paid products](shop-currency.md#paid-products-without-payment-2001-2004) (2001). With the
feature on, an order costs its row's `_iPrice` (US dollars) times `PointsPerDollar`, rounded up:

| Order | Listed price | Points at 100 a dollar |
|---|---|---|
| top-up packages (`RechargeConfig`, PC rows) | 0.99 to 99.99 | 99 to 9999 |
| month cards (`ProductConfig` 4-6) | 1.45 to 5.90 | 145 to 590 |
| pass, pass gift token (7, 8) | 68.00 | 6800 |
| novice pass premium (server product 99201, no client row) | 9.80 | 980 |
| gift pack (3) | 99.99 | 9999 |

The prices are read from the client's tables at each order, so the table follows the client data.

| Rule | Where |
|---|---|
| The order is priced as before (its row, its caps) and then charged. A row without a price costs nothing. | `ActivityPassService.PurchaseAsync` |
| A balance below the cost refuses the order with result 1980 (`ErrorCodes.KafraPointsShort`, a fork code without an ErrorCodeConfig row) and the text "卡普拉点数不足：需要 N，当前 M。" (English with `TextLanguage` `en`). Nothing is granted. The client shows the text only with the hook `OrderRefusals`: without it the loader stays for a minute with no tip. | `ActivityPassService.DebitAsync`, `KafraPointsService.ShortText` |
| The points are taken in the order's own transaction, with its goods and the purchase count (key `kafra/purchase/<order>`). If another role of the account spent them first, the order is refused the same way. | `ActivityPassService.PurchaseAsync` |
| A top-up has no daily cap (`FreeTopUpsPerDay` applies only to free orders): the points are the limit. The other caps (gift pack once, month card day limit, one premium pass) stay. | `ActivityPassService.Recharge` |

## The web shop

The panel's *Kafra Shop* sells the top-up packages outside the game, also to a player whose client has no working
top-up panel (the Android client), and the realm's [packs](#packs). Two tabs split them: *Sacred Crystals* (`/shop`)
holds the top-up packages, *Special packs* (`/shop/packs`) the packs. It is a fork addition: the original game had no
web shop, so every rule below is the server's own (inferred).

| Rule | Where |
|---|---|
| On sale are the PC rows of `RechargeConfig` (`_iPlatform` 3) with a price and an `_kAward` item that `ItemConfig` holds, cheapest first. A package costs what the game charges for it (`_iPrice` times `PointsPerDollar`, rounded up). | `KafraShopService.Offers` |
| A package holds `_kAward` and `_kAwardBonus`, what a repeat top-up in the game gives, a ServerBound bonus as 圣迹水晶 (see [shop and currency](shop-currency.md#serverbound-bonuses)). The first-purchase bonus (`_kFirstChargeAward`) stays with the game's top-up panel: the shop neither gives it nor writes the role's purchase record. | `KafraShopService.Offer` |
| The player picks one of their account's characters. The goods arrive as a mail ("Kafra Shop" / "卡普拉商城") that never expires. | `KafraShopService.DeliverAsync` |
| The page makes up an order id (8 to 64 letters, digits or dashes) when the player confirms. The mail (delivery key `kafra/shop/<package>/<order>`) and the debit (ledger key `kafra/purchase/web/<role>/<package>/<order>`, kind `purchase`) commit in one transaction once per character and order: an order sent again neither charges nor mails twice. | `MailService.SendRawOnceAsync` |
| Refused: the feature off, a package not on sale, a malformed order id, a character of another account, too few points. A refusal changes nothing. | `KafraShopService.BuyAsync` |

### Packs

Beside the top-up packages the shop sells the realm's own packs, set in `Ro3Emu:KafraShop:Packs` (`KafraShopOptions`).
None by default. Like the shop itself they are not original behavior: the realm chooses what a pack holds and what it
costs. On the live realm they are refining material at about 30% of its in-game worth, bought as often as a player likes
(owner decision 2026-12-20: no purchase limits, so nobody feels pressed to buy).

| Key | Meaning |
|---|---|
| `Id` | The pack's offer id, 1 or more and unique. It must not be a `RechargeConfig` `_iID`: a pack that takes a top-up package's id is not sold. |
| `Name` | Shown on the page, in the confirmation and the ledger note; 1 to 40 characters. |
| `Points` | The price, 1 to 100 000 000 points. |
| `Worth` | What the goods are worth in points, shown struck through with the discount; 0 (the default) shows neither, otherwise at least `Points`. |
| `Items` | 1 to 10 of `{ "Item": id, "Count": n, "Bind": false }`: `Count` of `ItemConfig` row `Item` (ServerBound 16 as 圣迹水晶), bound to the character that claims it when `Bind` (BindType 1). |

A pack with an item `ItemConfig` does not hold is logged at its first listing and not sold. A bad value refuses the
start. A pack is bought, mailed and refused like a top-up package; its ledger note starts with its name. With
environment variables, the first pack's first item is `Ro3Emu__KafraShop__Packs__0__Items__0__Item`.

### The Kafra Journey

The crystals an account tops up, here or in the game, count toward the looping event on the shop's third tab
([Kafra Journey](kafra-journey.md)).

## Giving points

There is no cap on giving (owner decision). A single change is at most 100 000 000 points and a note at most 200
characters, bounds that only keep a balance far from overflow.

- **Panel.** A GM gives or takes back points on an account's page; a Moderator sees the wallet and ledger
  ([panel](../guide/panel.md#kafra-points)). Each change writes its `admin_audit` row (`kafra-points`) in the same
  transaction.
- **AI operator.** `POST /ro3emu/ai/points` gives points to a role's account once per key; it cannot take them back
  ([AI operator channel](ai-ops.md#endpoints)).

## Where players see them

Players see their balance and latest changes under *My account* on the web panel, check in there
([daily check-in](#the-daily-check-in)) and spend them in the [web shop](#the-web-shop). The game client has no place for
them; the refusal text and the draw's marquee name the balance.

With the client hook `PointPrices` the game shows the shop's prices in points, as the server charges them (a listed
9.80 reads 980): the pass buy panel ("980点"), the month cards (their ¥ sign is blanked) and the top-up list ("99点").
The hook multiplies by 100, the default `PointsPerDollar`; a server with another rate shows wrong prices in the game.
