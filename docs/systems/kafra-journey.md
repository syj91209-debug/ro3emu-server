# The Kafra Journey (fork addition)

**Not original behavior.** The Kafra Journey (卡普拉环游之旅) is a looping top-up event on the website, by owner decision
(2026-12-23). The Sacred Crystals an account tops up with [Kafra Points](kafra-points.md) carry it along a trip of
stations. The player claims each station's goods, and when a trip is over the next one begins. The client knows nothing
of it: goods arrive as mail and everything else is on the web panel. Off by default.

## Configuration

`Ro3Emu:KafraJourney` (`KafraJourneyOptions`), checked at start; it needs `Ro3Emu:KafraPoints:Enabled`:

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Opens the event. |
| `From` | empty | The first game day (`yyyy-MM-dd`) stations are claimed. Empty: at once. |
| `MaxTrips` | 0 | The most trips an account makes; 0: no limit. |
| `ExtraDraws` | 2 | The draws a blessed station adds from its own pool, 0 to 5. |
| `PityTrips` | 3 | After this many trips in a row without a blessing the next trip's first station wins one for certain; 0: never. |
| `Stations` | the table below | The stations of one trip, at most 8. |

A station:

| Key | Meaning |
|---|---|
| `Crystals` | The crystals of the trip that reach it, rising from station to station. The last station's are the trip's length. |
| `Goods` | 1 to 5 of `{ "Item": id, "Count": n }` (`ItemConfig` rows), what it always gives. |
| `Tickets` | Kafra tickets added to the account's balance on the website. Nothing spends them yet. |
| `BlessingPercent` | The chance in percent that claiming it wins the blessing. |
| `Pool` | 1 to 20 of `{ "Item": id, "Count": n, "Weight": w }`, what a blessed claim draws from. A row's chance is its share of the weights. |

The default stations (`KafraJourneyOptions.DefaultStations`) are reached at 1500, 2700, 4000 and 5000 crystals, win the
blessing with 12, 14, 16 and 10 percent, and the last gives 10 tickets. An event with an item `ItemConfig` does not hold
stays closed and logs the item. An account's place is a count of stations claimed, so changing the **number** of
stations on a running event moves every account; goods, chances and pools can change at any time.

## Rules

| Rule | Where |
|---|---|
| A top-up counts the base crystals of its package: `RechargeConfig` `_kAward` when it pays 圣迹水晶, without `_kAwardBonus` or `_kFirstChargeAward`. Packs, passes and month cards do not count. | `KafraTopUps.Of` |
| It counts wherever it was bought, in the game or in the [web shop](kafra-points.md#the-web-shop), and is written in the purchase's transaction, also while the event is off. | `ActivityPassService.Payment`, `KafraShopService.DeliverAsync` |
| Top-ups of before the table count too. At every start the server adds the ledger's purchases that have no row: a web order names its package in its key, a purchase in the game is the PC package with its price whose crystals begin the ledger note. | `KafraTopUps.SweepAsync` |
| Crystals are counted per account and never used up: station *s* of trip *t* needs (*t* − 1) trips plus the station's crystals. | `KafraJourneyRules.At` |
| Stations are claimed in order, one per request, each for a character of the account the player picks. | `KafraJourneyService.ClaimAsync` |
| The goods arrive as a mail ("Kafra Journey" / "卡普拉环游之旅") that never expires, unbound. | `KafraJourneyService.DeliverAsync` |
| The mail (delivery key `kafra/journey/<account>/<place>`), the account's new place and the log row commit in one transaction, which checks place and crystals again: a claim sent twice, or for two characters at once, gives one mail. | `KafraJourneyClaimPlan` |
| Every roll uses a secure generator on the server and commits with the claim, so asking again rolls nothing new. | `KafraJourneyService.Roll` |

### The Poring's blessing

| Rule | Where |
|---|---|
| A blessing won at a station blesses the stations after it in the trip. Won at the last one, it blesses the whole next trip. | `KafraJourneyRules.After` |
| A blessed station adds `ExtraDraws` draws from its own pool, each on its own. | `KafraJourneyService.Roll` |
| A blessed station does not roll for another blessing, except the last one. A blessed trip can so lead to another. | `KafraJourneyRules.At` |
| A trip counts as blessed when a blessing was won or used in it. After `PityTrips` trips without one, the next trip's first station wins for certain. | `KafraJourneyRules.TripsToPity` |

## Storage

| Table | Holds |
|---|---|
| `kafra_topup` | One row per top-up: the ledger key of its debit, the account, its base crystals. |
| `kafra_journey` | Per account: stations claimed, tickets, the place its blessing reaches, the last blessed trip. |
| `kafra_journey_log` | Every station claimed: place, trip, station, character, whether it was blessed or won, goods, extra goods, tickets. |

## On the website

*Kafra Shop → Kafra Journey* (`/shop/journey`) shows the trip as a road with its stations, their goods and pools, the
blessing and the trips left until one is certain, the tickets and the latest 40 stations
claimed. `GET /api/account/journey` reads it and `POST /api/account/journey` `{character, place}` claims the station at
`place`, the one the page showed as next; a refusal answers 400 with its reason. A Moderator sees an account's journey on
its page (`GET /api/admin/accounts/<name>/journey`).
