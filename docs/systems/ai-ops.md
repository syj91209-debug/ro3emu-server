# AI operator channel (fork addition)

**Not original behavior.** The original game had no such character. This fork adds it so that an operator tool (an
LLM harness on the same machine) can answer players, grant items and trade with them. Players talk to an in-game
character, the operator's *persona*. Replies reach them as whispers from it, and items as mail. The feature is off by
default.

## Configuration

`Ro3Emu:AiOps` (`AiOpsOptions`):

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Creates the persona and opens the channel. While off, the endpoints answer 404 and nobody is befriended. |
| `PersonaName` | `卡普拉·米娅` | The persona's role name, 2 to 16 characters. A persona that exists is renamed to it at the next start. If another role already holds the name, a new persona is not created, and an existing one keeps its old name. Both cases are logged. |
| `MaxReplyLength` | 500 | The longest reply, in characters. |
| `MaxMailItems` | 5 | The most attachments in one grant. |
| `MaxItemCount` | 999 | The largest count of one attachment, Base EXP excepted. |
| `MaxExpPercent` | 70 | The most Base EXP (item 100) one grant gives, as a percentage of the EXP the role's current base level needs (`BaseLvConfig._iBaseExp`). *(Owner policy.)* |

## The persona

| Rule | Where |
|---|---|
| A female Novice role (sex 2) of the reserved account `bot-ai`, created at the first start with the feature on, at the spawn map's born point. The client draws a role's chat head from its job and sex (`GetJobHeadPicByCareerAndGenderNew`), so the persona shows the female Novice head. `/sdk/login` refuses the `bot-` prefix, so no client ever plays it. | `AiPersona.EnsureAsync` |
| At every start, a persona created earlier as male or under another name is given sex 2 and `PersonaName` in one write (the identity part, as the panel's rename). | `AiPersona.ConformAsync`, `AiPersonaIdentityPlan` |
| At every login (step 650, after every other step), the role is linked as the persona's friend, as if it had accepted an application. Its client is then told with `onFriendAccept`. The link is posted to the loop, and the login does not wait for it. | `AiPersona.Befriend` |
| Nothing is linked when the two are friends already, when either one blacklisted the other, or when the role's friend list is full (500). A player may remove the persona, and the next login adds it again. | `AiPersona.Linkable` |
| At every start the persona is raised to the friend chat's open level, never lowered. That level is the base-level target of `FunctionConfig` 4501 (`enum_FunctionType.FriendChat`), read as the client's `LC_FunctionHelper._getFunctionLvLimit` reads it. The client's friend chat (`UI_Sys_Friend_FriendChatWidgetCtrl`) reads a friend's level before it sends, and below that level it shows UIWords 23666 "对方未开启好友功能" ("they have not opened the friend function") instead of sending. A persona left at level 1 cannot be whispered. | `AiPersona.WhisperLevel`, `FunctionService.LevelLimit` |
| The persona counts as a friend for the friend-count goals of tasks and achievements. *(Accepted side effect.)* | |
| The persona is shown online: the role data every client reads (`UserDataService`, `Online` and `OfflineTime` -1, as for a role in the game) says so while the feature is on, so its head is not greyed as offline (`UI_Com_AvatarWidgetCtrl.SetOfflineState`) and friend lists show it online. Nothing else treats it as in the game: a team invitation is refused as offline (`ErrorCodes.PlayerOffline`), and no login or logout status is pushed for it. *(Owner choice.)* | `UserDataService.Entry` |

The client lists friends and asks for each friend's chat history (`LC_FriendHelper.GetAllFriendChatHistory`), so
the friendship is what lets a player whisper the persona and read replies sent while offline
([ChatService](../../src/Ro3Emu.Server/Game/Social/ChatService.cs), the history request).

## Endpoints

These run on the HTTP port, under the operator rule of the other ops tools: a loopback peer, a local Host, no
forwarding header and the `X-Ro3Emu-Operator` token. Anything else gets a 404 ([security model](security.md)). They
answer 503 until the persona exists.

| Request | Answer |
|---|---|
| `GET /ro3emu/ai/inbox?limit=50` | `[{id, role, name, time, text}]`: whispers to the persona not yet acknowledged, oldest first, at most 200. They are kept with the private chat history for seven days. |
| `POST /ro3emu/ai/ack` `{"ids":["…"]}` | Marks those lines handled; they leave the inbox. |
| `POST /ro3emu/ai/reply?role=<id>`, body the text | Whispers the role as the persona. `{pushed:true}` when the role was online. Otherwise the role reads it in its chat history with the persona after its next login. |
| `POST /ro3emu/ai/mail` `{role, key, title, content, items:[{entry, count}]}` | Mails the role, once per `key`, and answers `{id}` with the letter id. |
| `POST /ro3emu/ai/points` `{role, key, amount, note}` | Gives `amount` (1 to 100 000 000) [Kafra Points](kafra-points.md) to the role's account, once per `key`, and answers `{applied, balance}`. A retry with the same key answers `applied:false` and changes nothing. |
| `GET /ro3emu/ai/points?role=<id>` | `{account, balance, enabled}`: the account's spendable points, the days owed included. |
| `GET /ro3emu/ai/role?role=<id>&items=<id,…>` | `{role, name, online, level, levelExp, maxExp, items}`: the role's base level (live while it is in the game, else saved), the EXP that level needs, the most Base EXP one grant may give it, and the bag counts of at most 20 items. `items` is null while the role is offline. |
| `POST /ro3emu/ai/take` `{role, key, items:[{entry, count}]}` | Takes the items from the bag of a role in the game, all or nothing, once per `key`. Answers `{taken:true}`, or `{taken:false, reason}`: `offline`, or `short` with `held`, the counts the role has. |

How `/ro3emu/ai/mail` answers:

- A retry with the same key and the same content answers the same letter id and sends nothing new.
- The same key with other content answers 409.
- A request over the caps answers 400. So does an unknown role, an unconfigured item, a title over 32 characters, a
  text over 1000 characters or a key over 64 characters.
- Base EXP over `MaxExpPercent` of the role's current level answers 400 with the cap.

Grants go through `MailService.SendRawOnceAsync` with the delivery key `ai/<key>` (see [mail](mail.md)). Every reply
and grant is logged.

A points grant is a `kafra_ledger` row with the source key `kafra/ai/<key>` and the actor `ai`. The operator only
gives: the endpoint refuses a negative amount with 400, as it does a missing key, a key over 64 characters, a note over
200 characters or an unknown role. Taking points back is a panel GM's.

A take is the persona's half of a trade: the operator takes first and mails its side after. It runs on the role's
session under the role's reservation, as one bag exchange with the economy kind of a GM removal
(`cd13a/character-gm-remove`) and the source key `ai/take/<key>`. A short bag changes nothing. A key that already
took answers 409, so a caller that lost the answer reads 409 as taken. Base EXP and the other virtual rewards
are not bag items and cannot be taken.

## Open questions (need the real client)

- Does a server-sent whisper display correctly when it carries no `ExtraParam`?

Answered:

- The real client lists a friend who has never been online, with its stored level and class.
- A player can whisper an offline friend. Before sending, the friend chat checks only the blacklists and the friend's
  level against FriendChat's open level. The server keeps a whisper to an offline role as undelivered, and that is the
  persona's inbox.
