# Holy Order: AI knight faction for Vintage Story (v0.1.0)

Server-side mod for Vintage Story 1.22.x. Spawns a small band of human NPCs, a xenophobic holy order,
that has to do everything the hard way: gather, knap, craft, mine, dig, build, farm, recruit, and fight.
No stat buffs, no conjured items. The only advantage they get is knowledge.

**Status: compiles against the 1.22.7 API, core logic has 39 passing unit tests, NOT yet run inside a live game.**
Expect a first round of in-game bugs.

## Install
1. Drop `holyorder_0.1.0.zip` into the server's `Mods/` folder (server-side only, clients don't need it,
   but it's marked universal so the knight entity/shape assets sync).
2. Start the server. In game, as an admin: `/holyorder found` at the spot where the founders should appear.
3. `/holyorder status`, `/holyorder chronicle`, `/holyorder doctrine`, `/holyorder debug on|off`.
   `/holyorder reset` wipes everything (learning included). `/holyorder forget` wipes learning only.
4. Config is written to `ModConfig/holyorder.json` on first run.

## Build
```
# VINTAGE_STORY = path to the game install (needs VintagestoryAPI.dll, Lib/, Mods/VSEssentials.dll, VSSurvivalMod.dll)
dotnet test tests/HolyOrder.Core.Tests
VINTAGE_STORY=/path/to/vintagestory dotnet build -c Release src/HolyOrder.Mod   # -> dist/holyorder_0.1.0.zip
```

## How it's put together
- `HolyOrder.Core`: engine-free brain. Plain C#, unit tested. Gets a world snapshot every second, returns orders.
- `HolyOrder.Mod`: the Vintage Story side. Perception (line-of-sight raycasts, hearing), the knight entity,
  and executors that turn orders into the same actions a player takes.

### Brain (GrandMaster)
- Utility-based job board. Every second it lists jobs (food, tools, construction, farming, patrol, crusade, scouting)
  and assigns knights by priority x personality traits x estate x week-work day x office x practice.
- Recipe planner chains backwards through the real grid and knapping recipes in the server's registry,
  so modded recipes work if the method is supported. It cannot invent a recipe.
- Everyone is a different person: random traits (zeal, courage, discipline, diligence, curiosity, piety)
  and skill that grows with practice.

### Castle (history-based)
Stages, each built block by block from gathered materials:
1. Camp (chest, fire)  2. Ringwork (ditch + palisade, causeway at gate)  3. Motte (heaped from the ditch spoil, timber tower)
4. Hall  5. Shell keep on the motte  6. Stone curtain wall, corner towers, twin-tower gatehouse  7. Chapel  8. Concentric outer wall (only when big or under heavy threat)

After winning a battle far from home they throw up a counter-castle (ringwork outpost), like the Normans did in contested ground.

### Society
- Estates: Serf, Squire, Knight, Noble. Serfs are promoted to squire when the fighting share is too low;
  squires get the accolade after battles/kills and time served, if the armoury can arm them; long-serving knights
  become lords of holdings (outposts). The founder is Grand Master.
- Offices: Steward (runs stores, always stays home), Marshal (leads crusades), Chaplain (Prime at dawn once a chapel exists), Reeve (runs the fields).
- Castle-guard rotation from the ringwork on. Serfs fall back home when fighting starts unless levied.
- Manor calendar: week-work on the demesne 3 days a week, own strips the rest, boon work at harvest, Sabbath rest,
  three-field rotation (one field fallow each year). Village cottages + strips grow with population.

### Fighting
- Lanchester-square strength estimate decides fight / avoid / retreat. They won't pick fights they expect to lose,
  but fight back when attacked.
- Formations: line, wedge, schiltron, skirmish, column, gate hold. Healthy armoured men in front, ranged and wounded behind,
  wounded rotate to the rear, focus fire, flanking group, rout when it's lost.
- Weapons through adapters: melee uses the same attack call a player's swing does; bows copy vanilla bow logic
  (draw time, ammo used up); guns are config-driven (`Firearms` list) because the gun mod isn't chosen.
- Armour uses a port of the vanilla player armour/shield formula, so a knight in plate is exactly as hard to kill as a player in plate.

### Learning
- Thompson-sampling over battle plans per situation, updated from outcomes. Engage threshold, retreat threshold,
  fortification urgency, per-enemy threat calibration and a danger map (decays over ~12 days) all shift with experience.
- Saved in the world save, so it carries across restarts. `/holyorder doctrine` shows what they've learned.

### Orcs
Hated groups (config `HatedGroups`, default `orc*`, `*orc`, `ork*`, `uruk*`, `goblin*`): they accept worse odds against them
and crusades prefer them. Adjust the patterns once McFizz's entity codes are known.

## Fairness audit
- Health 15, same as a player. Hunger is simulated and they must eat from stock (config `RequireFood`).
- Damage comes from the item in hand; mining/chopping/digging times use the real tool speed formula.
- Every placed block was carried from the chest; every item came from gathering or a real recipe.
- Arrows/bullets are consumed. Aim has error (2.5 degrees default).
- Sight needs line of sight within 40 blocks; hearing 8 blocks.
- Recruits cost 3000 satiety of food from the chest (config).

## Guesses and known gaps (honest list)
- Untested in game. Animation names, move speeds (0.02 walk / 0.032 run), projectile arc compensation are guesses.
- Chest recipe may need a saw (metal) for planks. If they can't make a chest the camp stalls; fall back is pack-only work.
- Flint hoe may not exist in vanilla 1.22; then no tilling until they can make a copper hoe, and smithing isn't in v0.1.
  So realistically: no farming and no metal gear in v0.1 unless items are found/looted.
- Not in v0.1: smithing, clay/pottery, cooking (raw meat isn't edible, so food is berries/crops/bread they can't bake yet),
  boats, navy, fishing, siege engines.
- Doors are left as openings; ladder orientation may be wrong.
- Drops from blocks are computed with no player attached; some mods gate drops on the player.

## Credits
Knight entity shape/outfits derived from the VS Village mod's travelling guard (MIT).
