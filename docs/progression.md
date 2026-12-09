# Vintage Story 1.22.7 progression, and how the Order follows it

Source: the game's own asset files from the 1.22.7 server on Bill's PC (`assets/survival/recipes`, `blocktypes`,
`itemtypes`) and the decompiled 1.22.7 API/VSSurvivalMod. Codes below are exact unless marked GUESS.

## Hour one: stone age

| Step | What a player does | Exact codes / recipe |
|---|---|---|
| Flint and stones | Right-click loose stones/flint on the ground (no tool) | `looseflints-*` drops `flint`; `loosestones-{rock}-*` drops `stone-{rock}` |
| Sticks | Pick up `loosestick*`; branchy leaves drop sticks | `stick` |
| Knap | Two stones in hand, knap on the ground | Knappable: flint, chert, granite, andesite, basalt, obsidian, peridotite. Outputs `knifeblade-{rock}`, `axehead-{rock}`, `spearhead-{rock}`, `shovelhead-{rock}`, `hoehead-{rock}`, `arrowhead-flint` |
| Tools | Head over a stick in the grid | `knife-generic-{rock}`, `axe-{rock}` (stone axes are NOT `axe-felling-*`, that's metal), `spear-generic-{rock}`, `shovel-{rock}`, `hoe-{rock}` |
| Fibre | Tall grass with a **knife** (or scythe) | `tallgrass-*` drops `drygrass` only to `tool: knife/scythe`. By hand: brown sedge `tallplant-brownsedge-land-normal-*` drops `drygrass` |
| Reeds | Cattail/papyrus by hand or knife | `tallplant-coopersreed-*-normal-*` -> `cattailtops`, `tallplant-papyrus-*-normal-*` -> `papyrustops`. With a knife the stalk stays (`-harvested-`), regrows, and its root (`cattailroot`/`papyrusroot`) digs out |
| Logs | Fell with an axe | logs drop as `log-placed-{wood}-ud` |
| Firewood | Axe + log in the grid | `tool-axe` + `log-placed-*-ud` -> 4 `firewood` |
| Firestarter | Grid `GS,S_` | 1 `drygrass` + 2 `stick` -> `firestarter` |
| Firepit | Place on the ground | 1 dry grass + 4 firewood (`firepit-construct1..4`, then lit with the firestarter) |
| First chest | Reed chest | 8 x 3 `cattailtops` (or `papyrustops`) -> `stationarybasket-east` (attribute type `reed`/`papyrus`). The wooden `chest-*` needs `plank-*` (saw) and `metalnailsandstrips-*` (anvil): impossible on day one |
| Torch | Grid | 2 `drygrass` + `stick`, or 1 `cattailtops` + `stick` -> `torch-basic-extinct-up` |
| Rope | Grid | 3 x 2 `cattailtops` -> `rope` (bucket, ladders, crude bow) |

**Food on day one.** Berries are 40-60 satiety each against roughly 1200 a person burns a day, so foraging alone
doesn't feed a band. Experienced players live on: roasted reed roots (`cattailroot` -> `vegetable-cookedcattailroot`
at the firepit), meat from the spear (`redmeat-cooked` 280 satiety, `bushmeat-cooked` 120, `poultry-cooked` 200),
safe mushrooms (field mushroom, bolete: 120). Many mushrooms are poisonous (`deathcap` -50 health).

**Predators.** Wolves, bears and hyenas kill an unarmed player. The spear is two knaps and a stick and is the
day-one weapon (thrown or thrust). Nobody walks far without one.

## Clay and pottery

- Clay: `rawclay-{blue|red|fire}-*` drops `clay-{type}` (by hand works, a shovel is faster).
- Clay forming (`recipes/clayforming`): `crucible`, `bowl`, `claypot`, `storagevessel`, tool molds
  (`axemold`, `pickaxemold`, `shovelmold`, `hoemold`, `hammermold`, `propickmold`, `blade-falxmold`), `ingotmold`,
  `anvilmold`. Raw brick: 4 clay -> `rawbrick-{type}` (fire clay -> fire bricks).
- Pit kiln (`pitkiln`): 5 grass stages x 2 `drygrass` = 10, 2 stick layers x 4 `stick` = 8, then 4 `firewood`
  (or peat/charcoal/coal), lit; about 20 in-game hours. Fires raw pottery and bricks (`rawbrick-fire` -> `burnedbrick-fire`).

## Copper (tier 2)

- First copper is **surface ore**: `looseores-nativecopper-*` and `looseores-malachite-*` drop 1-3 `nugget-*` by
  hand. 5 units a nugget, 100 units an ingot or a tool head, so 20 nuggets a tool.
- Mined copper ore `ore-{grade}-nativecopper-*` needs mining tier 2 (a copper pickaxe). Tin (`cassiterite`) also
  tier 2, and also shows as `looseores-cassiterite-*`.
- Melt in a fired `crucible` over a firepit fed **charcoal** (copper melts at 1084C; wood fire isn't hot enough).
  Charcoal: a covered firewood pile in a pit.
- Pour into a fired tool mold: `toolmold-*-fired-{tooltype}` (100 units) drops `{tooltype}head-copper`. The anvil
  mold takes 900 units and drops the block `anvil-copper`.
- Head + stick: `pickaxe-copper`, `axe-felling-copper`, `hammer-copper`, `shovel-copper`, `hoe-copper`.

## Smithing

- Anvil (cast, above) + hammer. Smithing recipes (`recipes/smithing`) include `saw`, `chisel`, `nails`
  (`metalnailsandstrips`), `plate`, `knife`, `spear-*`, `blade-*`, `tongs`, `shears`.
- **The saw is smithed only** (no mold), so planks wait for the anvil: `tool-saw` + `log-placed-*-ud` -> 12 `plank-*`.
- Planks open: `barrel` (planks + sticks), `trough-genericwood-small-ns`, `woodbucket` (planks + rope),
  `henbox` (planks + dry grass), `chest-*` (planks + nails), doors, beds.

## Bronze (tier 3)

- Tin bronze: 88-92% copper + 8-12% tin (`recipes/alloy/tinbronze.json`). Bismuth and black bronze also exist.
- A bronze pickaxe mines tier 3: iron ores (`limonite`, `hematite`, `magnetite`), quartz silver/gold.

## Iron (tier 4)

- Bloomery: `bloomerybase-{side}` (7 `burnedbrick-fire`) with a `bloomerychimney` (4) on top. Fire bricks are
  fire clay bricks from the pit kiln.
- Iron ore + charcoal -> `ironbloom`, hammered on the anvil into `ingot-iron`. Iron tools and steel follow.

## Farming (1.22.7)

- Seeds come from wild crops (`crop-*`), flax gives `flaxfibers` -> `flaxtwine` (bows, buckets). A hoe turns soil
  to farmland. Grain -> quern (`quern-{granite|andesite|basalt|peridotite}`) -> flour -> dough -> bread.
- Each crop eats one nutrient (`requiredNutrient` in `blocktypes/plant/crop/*.json`: cabbage N, carrot K, cassava K...).
  Farmland holds N, P, K (0-100) and slowly recovers toward the soil's own fertility. Rotation = sow the crop whose
  nutrient is richest in that cell. 0.8.45 does exactly that per cell from the seeds the farmer carries.
- Fertiliser (`fertilizerProps`): compost N40 P8 K8 (64 L of rot sealed in a barrel for 480 h gives 16), bone meal
  N3 P30 (a bone in the quern), saltpeter N13 K44, potash (K plus a permanent boost). Up to 150 of each waits in the
  cell and is released 0.25 at a time. 0.8.45 spreads one on any cell whose lowest nutrient is under 40 and plans bone
  meal or compost when the store has fewer than 16.
- Water: farmland dries out unless it rains or water is within a few blocks. Not handled yet (no irrigation ditches).

## Husbandry (1.22.7)

- Rope: `EntityBehaviorRopeTieable` refuses animals below `minGeneration` 2, so a wild beast can't be led home.
  Wild stock is caught in a baited trap: reed `baskettrap` (small game, fowl) or `trapcrate` (young beasts); the
  entity's `trappable.small/large.trapChance` says which. Taking a sprung trap gives a container with the live animal
  in it; it is let out in the pen (`ReleaseCreature`) and dies in the box if left too long.
- Breeding: animals breed after eating portions from a trough (grain, vegetables, legumes, pressed mash, raw cassava;
  NOT hay or dry grass). Offspring are one generation tamer; generation 2+ takes a rope.
- Eggs: hens lay into a `henbox`; with a rooster near, eggs carry a chick and hatch after sitting. Collect only
  infertile eggs until the flock is big enough.
- Milk: goats and sheep (female) give milk for 21 days after giving birth, once a day, only when calm (stress <= 0.1),
  into a liquid container (wooden bucket), then a barrel.
- Meat and hide: a carcass is butchered with a knife (drops scaled by the animal's weight and how it died).
- There is no shearing or wool in vanilla 1.22.7 (sheep drop meat and hide only).

## Herdsmen in holyorder (0.8.45)

- A standing group of serfs (one per 6 beasts, at least 2 once there is a paddock), chosen by liking for herd work.
  Herd jobs go to them first; anyone does them if none are alive.
- They: set baited traps near wild trappable animals and check them twice a day, carry the catch into the paddock,
  feed the trough with grain/vegetables, collect eggs, milk mothers into a bucket and pour it into an open barrel,
  keep one male per five females and slaughter the surplus (and more when food is short, never the last pair),
  butcher every kill with a knife, open and shut the paddock gate on the way through, and watch the herd when idle.
- The paddock now gets a fence (wattle, rough-hewn or wooden) with a gate turned into the fence line, and a hen box.

## Dependency order

knife + axe + spear (flint/stone) -> dry grass, logs, firewood -> firepit + firestarter -> reed chest -> clay ->
pit kiln -> crucible + molds -> charcoal -> surface copper -> copper pickaxe -> copper hammer -> copper anvil ->
copper saw -> planks (barrels, troughs, chests) -> tin -> bronze pickaxe -> iron ore -> fire bricks -> bloomery -> iron.

## What was wrong in holyorder (fixed in 0.8.40)

1. **Tool tags were read as "any item".** 1.22 names tools by tag (`{ tags: ["tool-axe"], isTool: true }`, also
   knife, saw, hammer, chisel, shears) and leaves the code at `*:*`. The recipe book used the code, so the planner
   believed a log or a stick was an axe. Firewood, planks, clubs and hundreds of other recipes were planned without the
   real tool and then failed at the grid. Now each tag is turned into the code family that carries it
   (`tool-axe` -> `game:axe-*`), logged at startup.
2. **Tool drops never happened.** Knights broke blocks with `GetDrops(..., null)`, and the game gives tool-only
   drops only to a player holding that tool. Tall grass gave nothing even with a knife. Now the held tool's drops
   are added, and a knife leaves reed stalks standing as a player's does.
3. **The axe was unplannable.** The bootstrap axe was `game:axe-felling-*`, which is metal only. Now `game:axe-*`.
4. **No bloomery could be built.** The station item was `game:bloomery-*`; the block is `bloomerybase-*`.
5. Missing kinds: surface copper and tin, brown sedge (hand fibre), reed roots. Reeds counted cut stalks.
6. Missing plans: spears for hunters when food is short, roots to roast, and the tech milestones (copper pick,
   hammer, anvil, saw, bronze pick, bloomery) that open each age.
7. Trait-locked recipes (`requiresTrait: "bowyer"`: crude bow and arrow) were planned; a knight has no class.
