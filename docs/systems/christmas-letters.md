# The Christmas letters (fork addition)

**Not original behavior.** The Christmas letters (卡普拉的圣诞信) are a story event by owner decision (2026-12-24). A Kafra
employee in Prontera hands out six letters without a sender. The player carries them to six towns, finds a wandering
gift merchant in another field every game day, and ends the story in Prontera. Every step pays
[Kafra Points](kafra-points.md), once per account. Off by default.

The conversations run in the game's own dialogue window, from rows the launcher's client hooks add
(`Ro3Emu.ClientHooks.ChristmasLetters`). A client without them is not shown the event's NPCs, and nothing else changes
for it. That includes the Android client, until it carries the same rows.

## Configuration

`Ro3Emu:ChristmasLetters` (`ChristmasLettersOptions`), checked at start; it needs `Ro3Emu:KafraPoints:Enabled`:

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Opens the event on its days. |
| `From` | `2026-12-25` | The first game day, from 05:00. Its year is part of the ledger keys, so another year pays again. |
| `Until` | `2027-01-01` | The last game day; the event ends at 05:00 of the day after. |
| `MerchantPoints` | 1200 | Points for finding the merchant, once a game day. |
| `LetterPoints` | 700 | Points for each of the six letters. |
| `FinalePoints` | 3000 | Points for the finale. |
| `FinaleItem` | 1008003 | The item mailed with them (the sticker 圣诞袜); 0: none. An id `ItemConfig` does not hold is logged and left out. |
| `MeetingsNeeded` | 3 | The days the merchant must have been found before the finale, besides all six letters. |
| `EscortHour` | 20 | From this local hour until 05:00 the employee takes a player to the merchant. |
| `Maps` | empty | The fields the merchant may walk, of `ChristmasScript.Maps` (the script names no others); empty: all ten. |

## Rules

| Rule | Where |
|---|---|
| Progress belongs to the account and is read from the ledger's keys; the event has no table. That the letters were accepted is kept in memory only: after a restart an account with no letter delivered accepts them again. | `ChristmasLettersService.ProgressAsync` |
| The merchant stands in one place a game day, the same for everyone and on every line. The realm's check-in secret picks the field and the spot, so a restart changes nothing and nobody can work it out ahead. No field comes twice before all did. The spot is one a Fly Wing may land on, at least 8 m from the map's own NPCs. | `FindMerchantAsync` |
| An NPC appears within 60 m and goes past 80 m. | `SyncAsync` |
| The NPC a player talks to must be in its view, within 10 m, and the event open; a dead or loading character is refused. | `Check` |
| A step pays when its conversation was read to the end: the one the server opened for this session, still beside its NPC, once. | `ReadAsync` |
| Every payment has its own ledger key, so a repeated report, a second character or a restart pays nothing more. | `PayAsync` |
| The finale's points and its mail commit in one transaction. | `SendFinaleAsync` |
| The merchant's conversation follows how often the account has found him, not the date. | `Converse` |
| The employee names the merchant's map and which ninth of it he is in, and by turns the letters left. In the evening that conversation offers the escort, to a reachable spot 6 to 40 m from him. | `EmployeeDialogue`, `EscortAsync` |
| The employee's own Kafra teleport still works. | `TryInteractAsync` |
| Marquees tell the day's map after login and when the day turns, what is left after each step, and where a town's recipient stands on arriving there. | `ChristmasLettersService.Notices.cs` |

## NPCs

Rows of the client's `NPCConfig`, placed only for the players of the event. Their uids begin at `7 << 41`.

| NPC | `NPCConfig` | Map | x, z |
|---|---|---|---|
| Kafra employee | 200015 | Prontera 10100 | 150.5, 184.5 |
| Gift merchant, at the finale | 100018 | Prontera 10100 | 148.3, 186.3 |
| Gift merchant, daily | 100018 | 10110, 10111, 10112, 10113, 10213, 10218, 10315, 10317, 10330, 10522 | the day's spot |
| 1 Grandmother | 100278 | Prontera 10100 | 167.5, 199.0 |
| 2 Grandfather | 100277 | Izlude 10101 | 108.5, 93.5 |
| 3 Forest ranger | 100270 | Payon 10200 | 172.5, 213.5 |
| 4 Student | 100244 | Geffen 10300 | 111.5, 69.5 |
| 5 Dancer | 100206 | Morocc 10500 | 131.8, 108.0 |
| 6 Child | 100021 | Alberta 10600 | 231.0, 105.5 |

## Protocol

| Message | Use |
|---|---|
| 77094 up, UTF-8 text | A message of this fork (`ChristmasScript.MsgId`), without an answer. `hello`: the client holds the conversations; the hooks repeat it after login and only the first counts. `read <dialogue>`: that conversation was read, or skipped, to its end. |
| 32700 `NpcInteraction` | The answer names the row of the conversation to run instead of the one asked for. The client runs the row of the answer (`LC_DAL_Interact._onInteractResponse`). |

`ChristmasScript.cs` holds the whole script and is compiled into both the hooks and the server. The dialogue ids
(99,400,000 up) and text ids (99,400,000,000 up) are clear of the client's own. Changing the script needs a launcher
release. A client that adds the same rows and sends the two texts, such as the Android one, needs no server change.

## Ledger

Keys are `kafra/xmas/<year>/<account>/` with `letter/<1-6>`, `day/<day number>` or `finale`, by the actor `christmas`.
The mail of the finale carries the finale's key as its delivery key.

## Trying it out

The GM command `!xmas` works on a client with the hooks while `Enabled` is on, also before `From`:

| Command | Effect |
|---|---|
| `!xmas` | The state, the progress and today's place of the merchant. |
| `!xmas preview` / `!xmas preview off` | Plays the event for this GM alone, whatever the date and hour, with a progress of its own. It pays and records nothing. |
| `!xmas set <letters 0-6> <days 0-8>` | Sets the preview's progress. |
| `!xmas goto <0-8>` | In a preview, travels to an NPC: 0 the employee, 1 the finale's merchant, 2 to 7 the recipients, 8 today's merchant. |
