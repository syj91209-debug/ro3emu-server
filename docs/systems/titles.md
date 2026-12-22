# Title ranks: 5031 and 43102

`TitleConfig` holds 21 ranks, from "Beginner" through "Wind's Departure", "Cloud's Splendor" and "Star Traveler" to
"Soaring Sky V". Each rank has:

- a base level (`_iLev`);
- a best-power requirement (`_iPower`);
- a Crest cost (`_kSpend`, items 1250801-1250808);
- a power bonus (`_iPowerAdd`).

The original never opened the system: function 14 needs base level 9999, and no client code hosts its widget
(`UI_Sys_Role_TitleWidget`).

## Server (`TitleService`)

- The rank is role blob `title` (`DBTitleInfo`). 5031 goes out in full at login. Later ranks go out as increments,
  because `LC_DAL_Title.UpgradeUI` plays the upgrade animation whose end event clears the widget's request lock
  (`pbLocked`). A full sync would leave the widget saying "Too many requests".
- 43102 (an empty request from the widget's Advance button) claims the next rank by `_kIndex`. Refusals:
  - base level below `_iLev` (`LevelTooLow`, the widget's text 31016);
  - best power ever reached (`PowerService.History`, the widget's `maxHistoryPower`) below `_iPower` (82);
  - short of the `_kSpend` Crests (154).
- The Crests are paid in one `cd13a/character-title` receipt with the blob. The reply carries the new rank; the client
  ignores it.
- The rank adds its `_iPowerAdd` to the titleScore power (`PowerService.TitleId`) and fills
  `RolePublicBaseInfo.title`.
- The rank's `_kAttr` enters the role's raw attributes like a mount's *(inferred)* and counts into the titleScore power
  at the attributes' own weights. It replaces the previous rank's. See [Attributes](#attributes-fork-addition).
- OpenContent forces function 14 open (`OpenContentOptions.Functions`).

## Attributes (fork addition)

The client's `TitleConfig._kAttr` is `[[101,0],[103,0],[104,0]]` in all 21 rows: it names HP, ATK and MATK, but the
values were never filled in, and its panel shows +0. The values here are this server's own, not original data (owner's
decision, 2026-12-22). Each is the rank's whole bonus:

| Rank (`_iID`) | ATK and MATK | HP |
|---|---|---|
| 1 "Beginner" | 2 | 50 |
| 2 to 21 | 8 × (rank − 1), so 8 to 160 | 200 × (rank − 1), so 200 to 4000 |

`AddedRows.TitleAttributes` writes them into the server's table while it loads (a complete client export only). The
client hook `TitleAttributes` writes the same values into the client's table for the panel, so keep the two in step. A
client without the hook gets the attributes but still shows +0. `_iPowerAdd`, the number under the emblem, stays the
client's.

## Client (`Ro3Emu.ClientHooks.TitleButton`)

- The character window gets a Title button, a clone of the Astral Level button.
- A click builds the widget into the window's content, as the mobile role panel's tabs are built:
  `Lua_UIManagerNewIns:CreateWidget(UINames.UI_Sys_Role_TitleWidget, window, View.m_kRTRANSFORM_Content:GetTransform())`.
- The widget was drawn over the mobile panel's own background. Here it gets a parchment backdrop of its own size, and
  the attributes widget under it is hidden.
- The widget is about 1500 units wide and the window 610. While it is shown, the window's title bar
  (`RTransform_Title`, with the close button) is moved to the backdrop's top edge, and the panel is kept inside the
  screen wherever the window was dragged. The title bar goes back when the widget is hidden or the window closes.
- The window's close returns the widget.
- Each click resets `lc_dal_title.pbLocked`, so a refused request cannot lock the widget for the session.

## Inferred

- **Crest source.** The Crests have no source in the client data. A boss kill (`_iNPCSubType` 3, 4 or 6) drops one at
  `ServerOptions.TitleCrestPercent` (25%), of its level's tier:

  | Boss level | Crest |
  |---|---|
  | below 50 | Journey |
  | 50-89 | one tier per 10 levels |
  | 90-94 | Sun |
  | 95-99 | Heroes |
  | 100 and up | Hero Token |

- **PvP counter.** A player's hit on a player changes by the title levels (`TitleBuffConfig`,
  `Formula_ATitleDamageAdd`, the widget's "Title level differences will trigger Extra effects", UIWords 31009 "you deal
  Extra damage to players with a lower Title level, but deal reduced damage to players with a higher Title level").
  A rank's level is `TitleConfig._kTitleLev` (1-5), the key of `TitleBuffConfig._kIndex`; its term is the row's value
  (400-2000, the column is named `_kTitleName`). *(inferred)* The hit is multiplied by 1 + (attacker's term - target's
  term) / 10000 after the resonance and totem counters; a role without a rank has term 0. Level 5 against level 1 deals
  +16%, the other way -16%; equal levels change nothing.

## Verified

- **Real client.**
  - The Title button appeared beside Astral Level.
  - The widget opened with the current and next rank, the requirements, the rank list and Advance.
  - Two Advances claimed "Beginner" and "Wind's Departure I". Each played its animation and unlocked the widget for the
    next request.
  - The rank survived a restart.
- **Tests.** `TitleTests` cover the full login sync and the rank order. They also check the level, power and Crest
  refusals, the increment, the Crest payment, the public title, every rank's attributes, and the stats and power they
  give.
- **Not checked in the real client yet.** The attribute values on the panel and the moved title bar. The bar's place
  comes from the rectangles in the client's prefabs (`UI_Sys_RoleWindow`, `UI_Sys_Role_TitleWidget`).
