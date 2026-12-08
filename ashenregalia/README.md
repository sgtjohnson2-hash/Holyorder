# Regalia of the Ashen Sun (`ashenregalia`)

A content-only mod for Vintage Story 1.22.7. It adds Templar-style livery for the Order of the Ashen Sun: surcoats, mantles, a chaplain's robe, coifs and banners. Everything is crafted from vanilla cloth, flax twine and sticks. It gives no stats and no free items. It works on its own for players, and the holyorder AI mod can dress its knights with it.

The arms are a red cross pattée, with an ash-grey sun on banners and on the Grand Master's mantle. The war standard is black over white, like the historical Beauséant. No modern organisation's insignia are used.

![uniforms](previews/uniforms.png)
![rangers](previews/rangers.png)
![banners](previews/banners.png)

These previews come from a small offline renderer (`tools/render.py`), not from the game. In-game lighting and proportions will differ a little.

## Items (player-wearable)

| Code | Slot | Recipe (3x3 grid, `_` = empty) |
|---|---|---|
| `ashenregalia:surcoat-knight` | upperbodyover | `WRW,WWW,_T_` W=cloth-white R=cloth-red T=flaxtwine |
| `ashenregalia:surcoat-noble` | upperbodyover | `YKY` Y=cloth-yellow K=surcoat-knight |
| `ashenregalia:surcoat-sergeant` | upperbodyover | `BRB,BBB,_T_` B=cloth-black |
| `ashenregalia:surcoat-manatarms` | upperbodyover | `NRN,NNN,_T_` N=cloth-brown |
| `ashenregalia:surcoat-squire` | upperbodyover | `B_B,BBB,_T_` (no cross until knighted) |
| `ashenregalia:mantle-knight` | shoulder | `WWW,WRW,_T_` |
| `ashenregalia:mantle-sergeant` | shoulder | `BBB,BRB,_T_` |
| `ashenregalia:mantle-noble` | shoulder | `YKY` K=mantle-knight |
| `ashenregalia:mantle-grandmaster` | shoulder | `YKY,Y_Y` K=mantle-noble |
| `ashenregalia:robe-chaplain` | upperbodyover | `BWB,BRB,BTB` |
| `ashenregalia:coif-white` | head | `WW,_T` |
| `ashenregalia:coif-black` | head | `BB,_T` |

## Ranger kit (added in 0.2.0)

The Rangers are scouts and woodsmen, so their kit is distinct from the Templar livery. It uses forest green and leather, and its sigil is the ash sun pierced by an arrow.

| Code | Slot | Recipe |
|---|---|---|
| `ashenregalia:rangercloak` | shoulder | `EEE,ENE,_T_` E=cloth-green N=cloth-brown T=flaxtwine. Hooded, 80% rain protection |
| `ashenregalia:rangerjerkin` | upperbodyover | `L_L,LLL,_T_` L=leather-normal-plain |
| `ashenregalia:quiver-ranger` | waist | `LT,L_`. Cosmetic back quiver, holds nothing |

Bows and arrows stay vanilla. A new bow would carry stats, which breaks the no-buffs rule.

## Heraldry of the noble houses (added in 0.3.0)

This adds a fixed roll of 36 house arms in `assets/ashenregalia/config/arms-roll.json`. Each entry has `code`, `blazon`, `field`, `tincture`, `charge` and `ordinary`. The blazons use holyorder's own format (`Heraldry.NewArms`), all 18 of its charges and its 4 ordinaries, and they follow the rule of tincture. The knight AI should draw new house arms from this roll so every house has real banners.

![heraldry](previews/heraldry.png)
![tabards](previews/tabards.png)

| Code | What |
|---|---|
| `ashenregalia:housebanner-{code}-ground-north` | House standard, 3 tall. Recipe: field cloth, tincture cloth and 3 sticks, laid out by ordinary |
| `ashenregalia:housebanner-{code}-wall-north` | Hanging house banner |
| `ashenregalia:housetabard-{code}` | House-colours tabard (upperbodyover), with the charge on chest and back |
| `ashenregalia:housebanner-outlaws-{ground,wall}-north` | Outlaws: Sable, a broken chain Argent, torn hem. `B_S,W_S` / `_S_,B_W` |
| `ashenregalia:housebanner-rising-{ground,wall}-north` | Risen serfs: russet, crossed flails Or. `N_S,Y_S` / `_S_,N_Y` |

Each (field, tincture, ordinary) triple appears once in the roll, and the recipe layout encodes the ordinary, so every house's recipes are unique. Layouts (F = field cloth, T = tincture cloth, S = stick, X = flax twine):

| Ordinary | Ground standard | Wall banner | Tabard |
|---|---|---|---|
| plain | `FS,TS,FS` | `_S_,FTF` | `FTF,FFF,_X_` |
| chevron | `TS,FS,FS` | `_S_,TFF` | `F_F,TFT,_X_` |
| bend | `FS,FS,TS` | `_S_,FFT` | `FFT,FFF,_X_` |
| bordure | `T_S,F_S,T_S` | `_S_,T_T,_F_` | `TFT,TFT,_X_` |

Cloth colours: Or=yellow, Argent=white, Gules=red, Azure=blue, Vert=green, Sable=black, Purpure=purple. NPC outfit code: `upperbodyover-{sex}-ashen-house-{code}`. Rebel kingdoms fly their lord's house arms.

## Mages Guild (added in 0.4.0)

The Guild hides in cells, so this is what its mages wear and hang inside a cell. There are three circles: `council` (a silver open eye in a seven-pointed star on indigo), `light` (a lantern on deep blue) and `shadow` (a crimson thorn ring on black).

![guilds](previews/guilds.png)
![mages](previews/mages.png)

| Code | Recipe (B = circle cloth, T = trim cloth, S = stick, X = flax twine) |
|---|---|
| `ashenregalia:guildbanner-{council,light,shadow}-ground-north` | `BT_,BTS,B_S` |
| `ashenregalia:guildbanner-{circle}-wall-north` | `S__,BTB` |
| `ashenregalia:magerobe-{circle}` (upperbodyover, full length, sleeves) | `BTB,BBB,BXB` |
| `ashenregalia:magecowl-{circle}` (shoulder, hooded) | `BBB,BTB,X__` |

Cloth per circle: council = purple + white, light = blue + white, shadow = black + red. NPC outfit codes: `upperbodyover-{sex}-ashen-mage-robe-{circle}` and `neck-ashen-mage-cowl-{circle}`.

## Ork clan war-hides (Wyrmbond, added in 0.4.0)

There is one hide banner for each of Wyrmbond's 100 possible tribe names (`OrkNames.Tribe`: Tribe1 + Tribe2). The Tribe1 word sets the war-paint colour and the Tribe2 word sets the glyph. The code is the clan name in lower case, e.g. `ashenregalia:orkbanner-bloodfang-ground-north` or `orkbanner-ashteeth-wall-north`.

Only the blank hide has a recipe: `HB,HB,_B` for the pole and `B_,H_` for the wall (H = leather-normal-plain, B = bone). Wyrmbond paints it by replacing a crafted blank with its clan's variant, so nothing is free.

## Banner blocks

The output is always the `-north` variant. Placement picks the facing.

| Code | Recipe | Notes |
|---|---|---|
| `ashenregalia:orderbanner-beauseant-ground-north` | `BS,WS,RS` S=stick | 3 blocks tall (multiblock) |
| `ashenregalia:orderbanner-cross-ground-north` | `WS,RS,WS` | 3 blocks tall |
| `ashenregalia:orderbanner-sun-ground-north` | `BS,GS,RS` G=cloth-gray | 3 blocks tall |
| `ashenregalia:orderbanner-beauseant-wall-north` | `_S_,BRW` | hangs on a wall, drapes about 2 blocks down |
| `ashenregalia:orderbanner-cross-wall-north` | `_S_,WRW` | |
| `ashenregalia:orderbanner-sun-wall-north` | `_S_,BGR` | |
| `ashenregalia:orderbanner-ranger-ground-north` | `ES,GS,ES` E=cloth-green | Ranger pennon, 3 blocks tall |
| `ashenregalia:orderbanner-ranger-wall-north` | `_S_,EGE` | for outposts and hideouts |

## NPC outfit codes (for holyorder's `OutfitsByRank`)

The mod patches `game:config/villageraccessories-{male,female}.json` to add these variants. It only adds them to `variants`, not to the random groups, so ordinary villagers never roll them.

| Outfit code | Slot key | Matching crafted item |
|---|---|---|
| `upperbodyover-{sex}-ashen-surcoat-knight` | upperbodyover | surcoat-knight |
| `upperbodyover-{sex}-ashen-surcoat-noble` | upperbodyover | surcoat-noble |
| `upperbodyover-{sex}-ashen-surcoat-sergeant` | upperbodyover | surcoat-sergeant |
| `upperbodyover-{sex}-ashen-surcoat-manatarms` | upperbodyover | surcoat-manatarms |
| `upperbodyover-{sex}-ashen-surcoat-squire` | upperbodyover | surcoat-squire |
| `upperbodyover-{sex}-ashen-robe-chaplain` | upperbodyover | robe-chaplain |
| `neck-ashen-mantle-knight` / `-noble` / `-grandmaster` / `-sergeant` | neck | mantle-* |
| `head-ashen-coif-white` / `head-ashen-coif-black` | head | coif-* |
| `upperbodyover-{sex}-ashen-ranger-jerkin` | upperbodyover | rangerjerkin |
| `neck-ashen-ranger-cloak` | neck | rangercloak |
| `waist-ashen-quiver-ranger` | waist | quiver-ranger |

The mantle uses the `neck` slot on NPCs because the villager `shoulder` slot is the shirt layer.

## What was tested

- 0.4.0: 128/128 patches applied, 1301 grid recipes, no errors (an invalid block material was caught by this test and fixed).
- 0.3.0: 116/116 patches applied, 1287 grid recipes, no warnings; recipe uniqueness checked by script.
- 0.2.0: 44/44 patches applied, 1175 grid recipes, no warnings.
- The server loads it on a real 1.22.7 server build (Linux, fresh world). The mod loads, the JSON patch loader reports 38/38 patches applied with no errors, items, blocks and entities load, and the 1170 grid recipes load with no unresolved-ingredient warnings. The cloud box has no SkiaSharp native library, so the run stopped at the calendar texture step after content loading. It never got to world generation or a client.
- Nothing has been looked at in the game client yet.

## Guesses (check in game)

1. The ground banner uses the vanilla `Multiblock` behaviour on a plain block class (vanilla puts it on `BlockClutter`). If it misbehaves, drop the multiblock and the banner still renders, just without the two filler blocks.
2. Banner rotation per side (north 0, east 270, south 180, west 90) is copied from the painting block's selection box.
3. The NPC outfit `overrideTextures` keys are `{slot}-{shape texture key}` (`upperbodyover-upperbodyover`, `neck-mantle`, `head-hat`). This is inferred from the vanilla config.
4. The mantle is a new shape attached to `UpperTorso`, `LowerTorso`, `UpperFoot*`, `LowerFoot*` and `UpperArm*`. These element names exist on both the seraph and the villager skeleton. Some clipping is possible when running.
5. The coif on NPCs reuses the seraph `embroidered-coif` shape. It is untested on the villager head.

## Rebuilding

`tools/gen.py` (textures, mantle shape) and `tools/jsongen.py` (JSON) regenerate `mod/assets`. They read vanilla templates (clothing shapes and textures) that were copied from a 1.22.7 install into `~/vs/pack`. Those vanilla files are not committed here.
