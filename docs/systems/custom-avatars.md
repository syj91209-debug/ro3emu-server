# Custom avatars (fork addition)

**Not original behavior.** The original game has no player pictures: a role's head is its class head or a head outfit
from `SocialOutfitConfig`. By owner decision (2026-12-21, a server for friends) each account keeps up to three pictures it
uploads on the web panel, each named and seen by that account only, and each role wears one of them or the head of a
Monster Codex monster it has killed often enough, chosen in the game's head picker (the panel only manages the pictures: the owner, 2026-12-22). Nobody reviews an upload: the server checks the file, keeps it and sends it to every patched client at
once. Staff can take a picture down afterwards, and give a role nobody plays (the AI ops persona) an NPC's head.

The original client cannot draw any of it. The client hooks (`CustomAvatars`) add these as head outfits of their own to
the head picker and draw the pictures; a client without them sees every role's own head as before. The feature is off by
default.

## Configuration

`Ro3Emu:CustomAvatars` (`CustomAvatarOptions`), checked at start:

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Takes uploads and choices on the panel, shows them in game and serves the launcher's library. While off, roles wear their usual heads and nothing is deleted. |
| `UploadsPerDay` | 10 | New pictures one account may upload per game day (05:00), 0 to 1000. Putting into a slot the picture it already holds does not count. |
| `MonsterKills` | 50 000 | Kills of one Codex monster after which a role may wear its head (the owner's threshold, 2026-12-21), at least 1. |
| `Fetches` | `2/40` | Pictures one player may fetch in game (77092), `perSecond/burst`. |

## The picture

| Rule | Where |
|---|---|
| A picture is a 128×128 PNG of at most 96 KB (the panel crops and scales it first). Every chunk's CRC must match; IHDR comes first and IEND last with nothing after it; a palette picture needs PLTE; an unknown critical chunk refuses it. | `AvatarProtocol.Clean` |
| Only IHDR, PLTE, tRNS, IDAT and IEND are kept: text, EXIF and colour profiles are dropped before the picture is stored or hashed. | `AvatarProtocol.Clean` |
| A picture's id is the first 8 bytes of the SHA-256 of the kept bytes; its file name is the id in 16 lower-case hex digits and `.png`. The same picture kept by two slots is one row. | `AvatarProtocol.Id`, `FileName` |
| An account has slots 1 to 3. An upload names the slot; a full panel asks which slot to replace. The picture the slot held is deleted at once unless another slot holds it, and the roles wearing the slot wear the new one. | `CustomAvatarUploadPlan`, `CustomAvatarService.UploadAsync` |
| A slot's name is trimmed, at most 12 characters and 63 UTF-8 bytes, without control characters (inferred limits); "" shows the default "自定义头像 N". Emptying a slot deletes its picture and its wearers go back to their own heads. | `CleanName`, `RenameAsync`, `DeleteAsync` |
| An upload past `UploadsPerDay` for the game day is refused. | `CustomAvatarUploadPlan` |

Pictures live in `custom_avatar_image`, slots in `custom_avatar_slot` (account, slot, picture, name), the day's upload
count in `custom_avatar_upload`, and choices in `custom_avatar` (one row per role: its account's slot or an NPC).

## Choosing

| Rule | Where |
|---|---|
| A player changes only the roles of their own account. | `CustomAvatarService.RefuseAsync` |
| A role wears a slot of its account, an earned monster head, or neither, chosen in the head picker. | `ChooseAsync`, `WearAsync` |
| A monster head is earned by `MonsterKills` kills of a Codex monster (`NPCConfig._iWildMonsters` 1) with a head (`_kHeadIcon`), counted in the Codex's own kills (`DBLibraryInfo.monsters`, `CardService.CountMonsterKill`). An online role's live library counts, else the saved one. | `EarnedMonstersAsync` |
| Staff (GM) give a role, by name, any NPC's head (`_kHeadIcon`); it is audited (`avatar-staff`). 0 takes it off. | `SetStaffAvatarAsync` |
| Staff (Moderator) take a picture down: it leaves every slot that held it, is deleted, and every role wearing it goes back to its own head, audited (`avatar-take-down`). | `TakeDownAsync` |

Every change is written first, then published on the loop (`CustomAvatarService.PublishAsync`).

## In game

The client hooks say hello on 77090 once they are ready. Only such a client gets the custom head and the pictures.

| Message | Direction | Body (`AvatarProtocol`) |
|---|---|---|
| 77090 | client → server | hello: the protocol version (2) |
| 77090 | server → client | the role's own state: enabled, the outfit id 990001, the entry worn, and its entries (id, picture id, NPC id, name) |
| 77091 | server → client | a picture someone just chose: its id and bytes |
| 77092 | client → server | fetch a picture the client met without having it: its id |
| 77092 | server → client | the answer: ok with the bytes, missing, or busy (`Fetches`) |
| 77093 | server → client | roles whose head changed: role id, picture id, NPC id |

| Rule | Where |
|---|---|
| Entries: a slot is outfit 990010 + slot, a monster head 1 000 000 000 + NPC id. A patched client's head container (5044, type 1) holds the entries and 990001 "自定义头像", the empty item shown while no slot is filled, which cannot be worn. The entry worn is shown equipped whatever the role stored. | `SocialOutfitService.View`, `EquipHeldAsync` |
| Equipping an entry (83480) wears it; equipping one of the client's own heads takes the custom avatar off. | `EquipHeldAsync`, `CustomAvatarService.WearAsync`, `TakeOffAsync` |
| When the account's slots or the role's head change, or the client says hello, it gets 77090; its hooks add the entries' rows and then ask for 5044 (83481). A 5044 names only the entries of the last 77090, so a monster head earned mid-session shows from the next 77090 on (inferred). | `CustomAvatarService.StateOf`, `SocialOutfitService.CustomOf` |
| Others see what a role wears in its profile (`RoleAdditionBaseInfo.socialOutfitData`): with 990001 worn, key 1001 holds the picture id and key 1002 the NPC id. A viewer whose client did not say hello gets the role's other heads only. | `SocialOutfitService.Worn`, `UserDataService` |
| The web panel's public pages show every player with the head they wear, custom pictures included, to visitors without a login (the owner, 2026-12-23); the upload page says so. `/avatars/<id>.png` serves only pictures some role wears now and browsers keep them 5 minutes, so a picture taken down is soon gone. | `PanelBackend.Avatars.cs`, `PanelAvatars.WornPictureAsync`, `PanelSite.SendAvatarAsync` |
| Only pictures some role wears, or one of the asker's account's slots, are sent or fetched. | `CustomAvatarService.FetchAsync` |

## The client hooks

`CustomAvatars` (network and pictures) and `CustomAvatars.Lua` (the config row and the drawing) in
`src/Ro3Emu.ClientHooks`. The avatar messages ride the chat adapter's receive hook and per-frame pump
(`ServerImAdapter`); the Lua hooks are installed with the other Lua patches (`LuaPatches.Tick`).

| Rule | Where |
|---|---|
| Row 990001 and one row per entry of `SocialOutfitConfig` (type 1, the head slot; names and descriptions in `LanguageKV`, Chinese only) are injected with the pass challenge rows and put back when the configs are reloaded. Its `_kResource1` is a class head every client has, seen only where no hook reaches. | `CustomAvatars.Inject`, `KeepRow` |
| The hello (77090) goes once the chat login ran and the row and the widget and helper hooks are in, at most 5 times 600 frames apart, until the state arrives. A new game connection or a logout forgets the state and the roles. | `CustomAvatars.SayHello`, `ResetConnection` |
| Once the state says on, `LC_SocialOutfitHelper.GetHeadAvatarItemList` (every head list and red dot) holds the slot entries (or 990001 while none) from the second place and the monster heads last, and `CheckSocialUnLock` reports them unlocked, so no "new head" tip shows for them. | `CustomAvatars.OnHeadList`, `OnCheckUnlock` |
| The role heads (`UI_Com_AvatarWidgetCtrl.SetSocialAvatar`), the two head list items' `_setAvatar` and the target frame (`UI_Com_MonsterAvatar_ItemWidgetCtrl._refreshView`) draw 990001 and the entries as the role's picture, its NPC's head (`NPCConfig:GetNPCHeadIconByID`) or an empty head. A widget without a role id is the player's own pick unless its social data names the head (the Tower honor roll). | `CustomAvatars.DrawWidget`, `PickFor`, `DrawOwnItem`, `DrawTargetHead` |
| A picture is drawn the way a finished load sets one (`Lua_UT_Helper.ClearImage`, then `Lua_UIImageNew.RefreshSpriteCallBack(sprite, "")`). Every 10th frame a drawn head is drawn again when its role's choice changes or its picture arrives, and once when a load the client started earlier took it back (`ClearImage` keeps the load's callback). | `CustomAvatars.Show`, `CheckDrawn` |
| Pictures are read from `<client>\ro3emu\avatars` and checked against their name; one missing is fetched (at most 8 at a time, 30 s each, paused 5 s after a busy answer) and written there. At most 200 sprites stay in memory. | `CustomAvatars.SpriteOf`, `Fetch`, `Save` |

A client translated by `Ro3Emu.Loc` still shows the Chinese name and description of the outfit.

## The launcher's library

The launcher keeps the pictures in the client's avatar folder, so the hooks draw them without a fetch each. At each
start it reads `GET /ro3emu/avatars` (`{"pictures": [file names]}`, the pictures roles wear) and downloads the ones it
lacks from `GET /ro3emu/avatars/<file name>`. A name is the picture's hash, so a file never changes (served as
immutable). Both answer 404 while the feature is off (`CustomAvatarEndpoints`).

| Rule | Where |
|---|---|
| Only a launcher for one server (launcher.json `"server"`) keeps a library, in `<client>\ro3emu\avatars`. It updates it once a start, in the background, once the game folder is checked: Play does not wait for it. | `Ro3EmuController.SyncAvatarsAsync`, `AvatarLibrary.Folder` |
| Only well-formed names are read (16 lower-case hex digits and `.png`, not 0), at most 4096. | `AvatarLibrary.Parse` |
| A download larger than 96 KB, or whose hash is not its name, is not kept. A picture is written to `<name>.part` and moved in, so the game never reads half of one. | `AvatarLibrary.DownloadAsync` |
| A picture the list no longer names (taken down, or worn by nobody) and a `.part` file a closed launcher left are removed; files of other names stay. A 404 list changes nothing, and a failed request keeps what was already there. | `AvatarLibrary.Prune`, `AvatarLibrary.SyncAsync` |

## The panel

*Custom avatar* (`/avatar`) shows a player their three picture slots and the upload rules: `GET /api/account/avatar`;
`POST /api/account/avatar` `{character, picture, monster}` chooses (both empty takes it off; the page no longer
offers it, the game's head picker does); `POST /api/account/avatar/upload` `{character, png}` uploads a base64 PNG; `GET
/api/account/avatar/picture/<id>` serves one of the account's own pictures. A refusal answers 400 with its reason.

*Admin → Custom avatars* lists every character's avatar for a Moderator (`GET /api/admin/avatars`, pictures from
`/api/admin/avatars/picture/<id>`), who can take one down (`POST /api/admin/avatars/take-down` `{picture}`). A GM gives
an NPC head (`POST /api/admin/avatars/staff` `{character, npc}`).
