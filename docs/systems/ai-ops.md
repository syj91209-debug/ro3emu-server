# AI operator channel (fork addition)

**Not original behavior.** The original game had no such character. This fork adds it so that an operator tool (an
LLM harness on the same machine) can answer players and grant items. Players talk to an in-game character, the
operator's *persona*. Replies reach them as whispers from it, and items as mail. The feature is off by default.

## Configuration

`Ro3Emu:AiOps` (`AiOpsOptions`):

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Creates the persona and opens the channel. While off, the endpoints answer 404 and nobody is befriended. |
| `PersonaName` | `AI助手` | The persona's role name, 2 to 16 characters. A name already taken leaves the realm without a persona (logged). |
| `MaxReplyLength` | 500 | The longest reply, in characters. |
| `MaxMailItems` | 5 | The most attachments in one grant. |
| `MaxItemCount` | 999 | The largest count of one attachment. |

## The persona

| Rule | Where |
|---|---|
| A Novice role of the reserved account `bot-ai`, created at the first start with the feature on, at the spawn map's born point. `/sdk/login` refuses the `bot-` prefix, so no client ever plays it. | `AiPersona.EnsureAsync` |
| At every login (step 650, after every other step), the role is linked as the persona's friend, as if it had accepted an application. Its client is then told with `onFriendAccept`. The link is posted to the loop, and the login does not wait for it. | `AiPersona.Befriend` |
| Nothing is linked when the two are friends already, when either one blacklisted the other, or when the role's friend list is full (500). A player may remove the persona, and the next login adds it again. | `AiPersona.Linkable` |
| At every start the persona is raised to the friend chat's open level, never lowered. That level is the base-level target of `FunctionConfig` 4501 (`enum_FunctionType.FriendChat`), read as the client's `LC_FunctionHelper._getFunctionLvLimit` reads it. The client's friend chat (`UI_Sys_Friend_FriendChatWidgetCtrl`) reads a friend's level before it sends, and below that level it shows UIWords 23666 "对方未开启好友功能" ("they have not opened the friend function") instead of sending. A persona left at level 1 cannot be whispered. | `AiPersona.WhisperLevel`, `FunctionService.LevelLimit` |
| The persona counts as a friend for the friend-count goals of tasks and achievements. *(Accepted side effect.)* | |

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

How `/ro3emu/ai/mail` answers:

- A retry with the same key and the same content answers the same letter id and sends nothing new.
- The same key with other content answers 409.
- A request over the caps answers 400. So does an unknown role, an unconfigured item, a title over 32 characters, a
  text over 1000 characters or a key over 64 characters.

Grants go through `MailService.SendRawOnceAsync` with the delivery key `ai/<key>` (see [mail](mail.md)). Every reply
and grant is logged.

A points grant is a `kafra_ledger` row with the source key `kafra/ai/<key>` and the actor `ai`. The operator only
gives: the endpoint refuses a negative amount with 400, as it does a missing key, a key over 64 characters, a note over
200 characters or an unknown role. Taking points back is a panel GM's.

## Open questions (need the real client)

- Does a server-sent whisper display correctly when it carries no `ExtraParam`?

Answered:

- The real client lists a friend who has never been online, with its stored level and class.
- A player can whisper an offline friend. Before sending, the friend chat checks only the blacklists and the friend's
  level against FriendChat's open level. The server keeps a whisper to an offline role as undelivered, and that is the
  persona's inbox.
