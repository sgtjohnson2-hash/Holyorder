# Holy Order: AI knight faction for Vintage Story (v0.2.0)

Server-side mod for Vintage Story 1.22.x. Spawns a small band of human NPCs, a xenophobic holy order,
that has to do everything the hard way: gather, knap, craft, mine, dig, build, farm, recruit, and fight.
No stat buffs, no conjured items. The only advantage they get is knowledge.

**Status: compiles against the 1.22.7 API, core logic has 50 passing unit tests, NOT yet run inside a live game.**
Expect a first round of in-game bugs.

## Calls to arms (v0.7.0, config `Calls`)

Whoever sees the enemy (a Ranger on the marches, a patrol, a woodcutter) carries the word like any news. Nothing
happens until the word reaches a seat. Then that seat's holder weighs it: a fief's lord, or at the motherhouse the
Grand Master (else the marshal).

- **Is it his business?** An enemy within 110 blocks of a fief or 170 of the motherhouse is. Further off, only if he
  is asked.
- **Sized to the threat.** The enemy's strength is reckoned from the heads seen, what the Order has learned about
  them, and what they are: dragons and other great beasts count 8 times, mages 2.5, orcs 1.3. He sends the least that
  will do, times 1.4: first the garrison (the castle guard, or a fief's household men), then at the motherhouse the
  knights, then the levies (armed serfs and burghers). He keeps two men at home if he can.
- **Not enough?** He writes for help: a fief lord to the motherhouse and his nearest neighbour; the Grand Master
  calls the banners of up to 4 fiefs within 260 blocks. The letters go by rider or bird, so help comes only when the
  word has really arrived.
- **Each lord answers as he sees fit.** Willingness depends on:
  - duty: the Grand Master owes his vassals protection, a vassal owes his liege service, and a peer owes another
    lord only what their bond allows;
  - the bond between the two men, the standing between their houses, and the asker's name;
  - whether his own lands are threatened, and his zeal against a hated enemy and his courage;
  - the distance, and whether he can spare the men.
  He may refuse (the asker resents it; refusing the Grand Master is marked as cowardice on his name), send too few
  ("grudgingly"), or come late (up to a day). A lord who worships a beast will not march against it.
- **For real.** The called men ride out (by night and on holy days too), hold the ground, and fight with what they
  carry. The muster ends when the enemy is beaten or gone, or after 2 days in the field. The asker remembers who came.

The Rangers also watch each fief's march in turn. Orcs, beasts (Fantasy Creatures, wyrmbond dragons), outlaws and
rebels are recognised by their group names. Mages are recognised only if their entities' codes say so (mage, wizard,
sorcerer, necromancer, warlock, witch, cultist) and they are classed as hostile. Secret lore circles among our own
people are the Church's business, not the marshal's. `/holyorder calls` shows the last calls and how they went.

**For other mods:** the Order's and its realms' lands are published every think in
`sapi.ObjectCache["holyorder.territories"]` as `List<double[]>` of {x, z, radius, dimension}.

## Fixes from the 0.5.0 live retest (v0.6.1)

- **Nobody rests on the rot.** Night rest and the sick bay move to the nearest place at least 14 blocks clear of any
  known blight, even when that means sleeping outside the camp.
- **Fire before the rot.** With the Murmur within 80 blocks of home and no firepit, the hearth and its materials go
  to priority 7.5 and torches to 7, ahead of everything but food and war.
- **Camp before spears.** Until the camp stands, the weapon-making priority ignores threat unless an enemy is within
  40 blocks of home.
- **No way home.** A man whose rest order fails with "no path" sleeps where he stands instead of trying again every
  second.
- **Founding animals.** If the configured codes don't exist, any grown animal of the same kind and sex is used,
  whatever the order of the parts of its code. If none matches, the log lists the entity codes that contain the
  animal's name so the config can be fixed. Horse patterns fall back to elk as a last resort; that is a guess (vanilla
  1.22.7 may have no horse).
- **Taken by the Murmur.** A knight at 0.9 infection or more who dies is recorded as taken by the Murmur. Nothing in
  this mod blocks that death (the armour code only touches weapon damage). The thrall that rises is fought like any
  other.

## Cults and the Church's inquiry (v0.6.0, config `Cults`)

Cults form among the Order's own people when their cause is there, never on a timer. Each is a small secret faction
with members, a leader, a meeting place, rites, and its own aims:

| Cult | Forms when | What its members do |
|---|---|---|
| The Choir of the Murmur | a heart, pod or spire of the Murmur is known, and someone faithless and curious (or infected) lives near it | meet at the edge of the rot (real infection risk; the infected dead rise as thralls under Murmur's own rules); will not take jobs burning the blight |
| A circle of forbidden lore | someone very curious and of little faith | like scouting and exploring; hunted hardest after the Murmur |
| A heresy of the Ashen Sun (the Pale Ember, the Penitents of the Last Ember, ...) | a zealous believer who hates the priests, more likely in hungry years and after defeats | turn from the priests (their bonds with clergy sour) |
| A saint's devotion | a very pious or holy member dies, above all a martyr slain by enemies, and those who loved them are devout | keep vigil at the altar; the Church may sanction it (then open, no longer hunted; piety for the saint's house) |
| Keepers of the beast | a great wild creature (configurable globs, e.g. `*dragon*`) is seen near home | meet toward it or its lair; less willing to hunt |
| Followers of a prophet | a fiery commoner, in hard times | when they number a fifth of the people (at least 6) and times are hard or they are found out, they go out into the wilds as an outlaw band |

**Recruitment is secret.** Each day a member may try a friend. Whether the friend joins depends on their traits, their
grievances (hunger, a hated Grand Master) and the bond. A devout, dutiful friend who refuses may go to the priest,
and the recruiter's name is known.

**Rites are real.** On a rite night (weekly) the members walk out to the meeting place at about 22:00 and come back
after 02:00 while the others sleep. A watchman within 24 blocks or anyone within 12 who sees two or more of them may
recognise them (a friend of theirs or a faithless man may keep quiet). Empty beds raise suspicion too.

**The inquiry.** At suspicion 50 the inquisitor (the bishop, else a priest, else the chaplain, else the Grand Master)
opens an inquiry, if he is not a member himself. If no names are known it stays rumour. Known members are questioned
and may name others (those they care least for, the less disciplined). Each accused is judged by the kind of cult,
the inquisitor's zeal and piety, and the accused's own piety and rank: penance (leaves the cult, gains piety, resents
the inquisitor), exile (an outlaw band in the wilds), or the fire. The condemned are hunted down by the Order's own
men, as with the hangings after a rising. Nothing is conjured. Kin and friends of the condemned turn against the
inquisitor. A house whose member was accused gets "heresy" on its name. A tolerant crown or merchant republic
holds no inquiries except into the Murmur's worshippers; a prince-bishopric is harsher.

`/holyorder cults` shows every cult, including the secret ones (the admin's eye). The Church only acts on the names
under "known".

**For other mods.** Cults are saved in the faction state (`Cults`, with `Kind` = blight, lore, heresy, saint, beast,
prophet, `Members`, `Known`, `MeetingSpot`). A Mages Guild mod can read the lore circles to treat them as rogues.

**Dragons (wyrmbond, soft dependency).** Any creature with the watched attribute `wyrmbondTamed` = true is left alone
unless it attacked one of ours in the last 15 seconds. A wild one's `wyrmbondLair` is marked as a danger and noted in
the chronicle, and a lair is where a beast cult would bring its offerings.

Not done: the cults' rites are a walk and a gathering. There are no altars built, no offerings carried, and no blight
deliberately planted. The Murmur cultists spread the rot only by getting infected near it.

## Kinds of realm (v0.5.0, kingdoms only)

A realm that breaks from the Order does not have to become a copy of it. At its founding its form of rule is drawn,
weighted by its founder's temper and by who followed him (a weighted draw, so similar founders can still differ):

| Form | Drawn toward by | What it changes |
|---|---|---|
| Feudal monarchy | many lords | the default; the king leads a council of barons |
| Absolute monarchy | a disciplined, diligent founder, few lords | the ruler's vote outweighs the council; works and roads first |
| Elective monarchy (Holy Roman Empire, Poland) | many lords, a founder without great renown | the lords elect the next king; becomes hereditary if one house wins 3 times running |
| Monarchy bound by charter (Magna Carta) | many lords, a lax founder | extra counsellors, higher wages, lower rents, fewer revolts |
| Prince-bishopric | a priest founder, or a very pious one, clergy among the people | the chapter elects; faith works first |
| Merchant republic (Venice, Genoa) | burghers, a trader founder; a town that seized its own land | an assembly elects a doge; trade first; strangers welcome |
| Tyranny (signori, usurpers) | a zealous, impious, undisciplined founder | rule by fear: harsh, more revolts; legitimacy shrinks; becomes a dynasty if it lasts |
| Warrior kingdom (Viking, steppe) | a brave, zealous founder with many kills | war first; the strongest or the tanist succeeds; settles into a feudal realm in time |
| Tolerant crown (Sicily under Roger II, al-Andalus) | a curious founder of low piety | strangers and other peoples are tolerated, not met with suspicion (orcs still are not) |
| League of free peasants (Swiss, Dithmarschen) | serfs who seized their land | an assembly picks an elder |

**Succession laws:** male-preference primogeniture, Salic law (no women, no inheritance through them), the eldest
child (queens regnant), tanistry (the kin pick a tanist in the king's life), the strongest, election by the lords, the
chapter, or an assembly. Each ruler gets a style (just, cruel, pious, warlike, builder, learned, weak) from their
traits, and an epithet with it.

**Crises:** no lawful heir, or two near-equal champions, means the council chooses between claimants; a losing claimant
who holds a fief may rise in arms (England's Anarchy). A child heir gets a regency (the mother, else the father, else
the first lord); an ambitious regent may refuse to hand over at majority and make the realm a tyranny. The barons
force a charter on a ruler whose council refused him 3 times while at least 2 lords hate him (Runnymede).

`/holyorder kingdoms` shows each realm's form, law, ruler's style, legitimacy and the last lines of its history.
The Order itself stays the Order: none of this applies to it.

## The name of a house (v0.5.0)

Deeds become part of a house's name: valour (won battles), piety (priests and almoners of the house), justice (a just
ruler), and on the other side treachery (rebellion, desertion, a regent's usurpation), cowardice (timid men who came
home from a lost field), cruelty (hanging beaten men, a cruel ruler) and rebellion. A deed far from home travels as
news, carried by those who saw it, and becomes part of the name only when it reaches the seat. Names are remembered:
glory fades by half in about 200 days, treachery in about 400.

Others judge by the name. A good name makes a better match and wins council votes and elections; a stained one is
refused more often, and a proud house will hardly give a daughter to it. A betrothal can be broken when the groom's
name is disgraced. A proud house (worth 5 or more) insults stained ones; if the insulted head is brave and zealous, a
feud follows between all the grown members of both houses. Good names draw together.

The name shapes the children who grow up under it, as a tendency, not a sentence. Under a shamed name about two in
three become driven to redeem it (more zeal, discipline and courage; they seek war and the burning of the blight),
the rest bitter (less discipline and piety, a grudge against the Grand Master). Under a glorious name about half are
raised proud (zeal up, discipline down, renown) and half raised to be worthy of it. A house known for piety, cruelty or
valour passes a little of it on. `/holyorder houses` shows what each name is known for.

Fame is in the `Fame` field of each house in the save; renown and prestige work as before.

## Server load fixes (v0.4.1, from the first live test of 0.3.0)

The first live test showed about 400 "Server overloaded" ticks in the first ten minutes after founding (median
about 1 s per tick). The cause was a fail loop: serfs sent to forage with no known food went to the castle, searched
the same empty ground, failed, and were given the same job again a second later (about 24 failed searches a second,
each reading 20,000 to 55,000 blocks and matching every block's code against the resource lists).

- **A man who fails at a job leaves it a while.** About 15 game minutes the first time, doubling each time, up to
  half a day. A job many men fail at within a quarter day weighs less for everyone (0.6 after 3 failures, 0.33 after 5).
  This applies to every job, not only gathering (crafts missing ingredients, no path, and so on).
- **Searches go outward.** A gatherer sent for something nobody knows where to find is sent to a point 20 to 30
  blocks out, further each time a search for it came back empty (up to 200), not to the castle.
- **Block searches are cheap and rationed.** Each block type is matched against the resource lists once, not every
  time it is read. Ground searched in vain is not searched again for a minute. A gatherer on the way to his target
  looks about him every 4 s, not every tick. All searches share a budget per second (`BlockScansPerSecond`, default
  12); a man who finds it spent waits a moment.
- **Job matching is scored once.** Each man's fit for each job is worked out once per think instead of once per
  round of the hand-out (with 100+ souls idle at dawn this was about a million evaluations).
- **Burning waits for a hearth.** No burn jobs are given until a firepit stands (or a lit torch is in stock). A
  smouldering hearth is waited on for 30 s instead of failing at once.
- **The Murmur does not wait for morning.** A heart, pod or spire within 80 blocks of home is burned by a few
  volunteers at night while the rest sleep.
- **`/holyorder found x y z`.** Plain numbers are map coordinates (relative to spawn, as the in-game map shows).
  Absolute coordinates typed plain are now noticed (they fall outside the world) and taken as absolute; `=x =y =z`
  also works. If the area still won't load after three tries, the command says so instead of asking forever.

Measured in the Core tests (no game): 125 souls, all failing every other second, think in a median of about 10 ms
and a p90 of about 36 ms. The game side (pathfinding, block reads) is not measured here. It needs another live test.

## Install
1. Drop `holyorder_0.2.0.zip` into the server's `Mods/` folder (server-side only, clients don't need it,
   but it's marked universal so the knight entity/shape assets sync).
2. Start the server. In game, as an admin: `/holyorder found` at the spot where the founders should appear.
3. `/holyorder status`, `/holyorder chronicle`, `/holyorder doctrine`, `/holyorder debug on|off`.
   `/holyorder reset` wipes everything (learning included). `/holyorder forget` wipes learning only.
4. Config is written to `ModConfig/holyorder.json` on first run.

## Build
```
# VINTAGE_STORY = path to the game install (needs VintagestoryAPI.dll, Lib/, Mods/VSEssentials.dll, VSSurvivalMod.dll)
dotnet test tests/HolyOrder.Core.Tests
VINTAGE_STORY=/path/to/vintagestory dotnet build -c Release src/HolyOrder.Mod   # -> dist/holyorder_0.2.0.zip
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
1. Camp (chest, fire, and a log barracks along the left wall of the bailey with one bed per founder, up to 20; only for a band big enough to need a 12+ bailey)  2. Ringwork (ditch + palisade, causeway at gate)  3. Motte (heaped from the ditch spoil, timber tower)
4. Hall  5. Shell keep on the motte  6. Stone curtain wall, corner towers, twin-tower gatehouse  7. Chapel  8. Concentric outer wall (only when big or under heavy threat)

After winning a battle far from home they throw up a counter-castle (ringwork outpost), like the Normans did in contested ground.

### Society
- Estates, lowest to highest: Serf, Man-at-arms, Sergeant, Squire, Knight, Noble. The founder is Grand Master.
  - When the fighting share is too low, the boldest serf leaves the plough as a **man-at-arms**, sworn to a knight.
    He is styled by what he carries: archer, crossbowman, gunner, pikeman, or man-at-arms.
  - Every knight takes one **squire**, usually a disciplined man-at-arms. Squires get the accolade after battles or kills
    and time served, if the armoury can arm them. A man-at-arms or sergeant with double the deeds can be knighted on the field.
  - One **sergeant** for every four men-at-arms (a veteran). Sergeants pass on orders like knights do.
  - A **lance** is a knight, his squire and up to 4 men-at-arms or sergeants. When a lord dies, his men swear to the lord
    with the most room. Long-serving knights become lords of holdings (outposts, the village).
  - The **levy**: when enemies at the walls outnumber the fighting men at home, every armed adult serf within 60 blocks
    stands with them. Unarmed serfs still run for the keep. Serfs are never levied for a crusade.
- **Families.** Every member has a sex (the entity's male/female variant), a given name and a family name.
  - Adults marry when the chaplain is alive to bless it, there's a dwelling free and at least 3 days of food in store.
    Commoners need a finished cottage for each household. Lords need room in the castle: 1 household from the ringwork,
    3 from the keep. Partners are at most one estate apart, and kin don't marry. The Grand Master and the chaplain
    stay unwed. A wife takes her husband's family name.
  - A fed, married couple conceive at about 20% a day. A birth comes 9 days later (config). It costs `BirthFoodCost`
    satiety from the chest; if the chest can't pay, the birth waits. Late in pregnancy a woman stays out of battle and heavy work.
  - Children ("Young Edith") inherit traits from both parents with their own temper on top. They do only light work
    (foraging, fields, fibre, animals) or stay home. They come of age after 27 days as serfs.
  - **No population cap on births.** Growth stops on its own when cottages, food or a chaplain run short. The village
    keeps adding cottages, one at a time, for each new household. The recruit cap (`PopulationHardCap`) only counts newcomers.
  - Lineage: everyone who ever lived is kept in the rolls. `/holyorder family <name>` shows parents, spouses and children.
  - **Load valve:** with no cap, the server's CPU is the real limit. When the server falls behind (a 1 s timer averages
    more than 0.15 s late), members who are more than 96 blocks from any player and not fighting act on every 4th tick
    and scan for resources 4 times less often. Turn it off with `ThrottleWhenSlow`.
- **Fiefs.** When the Order has at least 12 members, the motte stands at home and more than 2 lords live there,
  the Grand Master grants land to the most deserving landless knight who holds no office. At most one grant every
  3 days, up to `MaxFiefs` (default 3).
  - The knight becomes a lord ("Lord of Hollowmere"). His family becomes a **noble house** with its own arms.
  - He rides out with his wife and young children, his squire, 2 of his men-at-arms and 2 serf households.
  - An unlorded counter-castle is granted first. Otherwise the site is about 90 blocks from home, on reachable ground,
    away from danger and from other fiefs, and near known resources.
  - The fief's people build a ringwork, then a motte, then a hall: the same stages as the motherhouse, smaller.
    They guard it and sleep there. They take only their own fief's work, plus crusades and sieges.
  - Only one fief's works are planned each think, to keep the CPU load down.
  - **Service:** every 3 days the lord rides home to the Grand Master's court and renews his fealty. When the
    motherhouse is attacked, the fief's fighting men ride to the muster. One man (the lowest-ranked fighter) always
    stays to hold the fief, including during crusades.
  - **Inheritance:** a fief and the headship of its house pass to the eldest adult son, then the eldest adult
    daughter, then the widow. A child heir has the fief held for them until they come of age. With no heir, the land
    returns to the Order as an outpost, and its people stay on it.
  - Houses gain prestige from victories and finished works. Use `/holyorder houses` and `/holyorder fiefs` to see them.
- Offices: Steward (runs stores, always stays home), Marshal (leads crusades), Chaplain (Prime at dawn once a chapel exists), Reeve (runs the fields).
- Castle-guard rotation from the ringwork on. Serfs fall back home when fighting starts unless levied.
- In battle, each lance stands together in the line beside its knight. A man hears his own lord's banner from 40 blocks
  (twice a shout). If he's cut off, he rallies on his lord before the commander.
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

## Faith of the Ashen Sun (invented for this mod)
- **Clergy.** The Order wants one priest for the motherhouse, one for the village church, one for each fief hall,
  and two more once the cathedral stands.
  - The most pious unmarried commoner (piety 0.6 or higher, not a lord or office holder) becomes an **acolyte**.
    After 3 days they're **ordained priest** in a rite.
  - When the cathedral is finished, the senior priest is consecrated **bishop** and holds its seat. The bishop leads
    the great rites.
  - Clergy don't fight, patrol, hunt or marry. They work, craft and keep the hours. Priests are preferred as Chaplain,
    and a priest goes to live at each fief hall.
  - Titles: Acolyte, Father or Mother, Bishop.
- **Hours.** Everyone not on guard gathers at the altar for Kindling at dawn, once there's an altar.
  The clergy also keep Zenith at noon, Embers at dusk and Vigil at night. On holy days everyone keeps Embers.
  The altar used is the cathedral's, else the church's, else the chapel's; at a fief it's the hall.
- **Holy days** are kept once the ringwork stands. No servile work happens on them, and there's a service at 10:00.
  See `/holyorder calendar`.
  - Feasts: Kindling Day (month 1, day 1), Midsummer Blaze (last day of month 6), Harvest Home (month 9, day 5),
    and the Feast of the First Banner (the founding anniversary).
  - Fast: the Day of Cinders (month 3, day 5). Only the truly hungry eat that day.
  - Vigils: the Watch of Saint Odo (month 5, day 3), the Night of the Fallen (month 11, day 1, when the year's dead are
    read out), and the Longest Night (last day of month 12).
  - Every 7th day is the Sabbath, as before.
- **Feasts** are meals at Embers. `FeastSatietyPerHead` (400) of real food per guest comes out of the chest, and each
  guest's hunger is filled by the same amount. If the chest can't feed everyone, nobody feasts.
- **Rites.** Each is gathered at the altar with spoken words.
  - The **dubbing** of a new knight, after a night's **vigil of arms**, before the whole Order.
  - **Weddings**: households, or the whole Order for nobles.
  - **Funerals** for every death: family and friends, or the whole Order for a lord or cleric.
  - The **oath of fealty** when a fief is granted.
  - **Ordination** and the bishop's **consecration**.
  - The **hallowing** of the church and the cathedral, and holy-day services.
  - Rites wait while there's a battle.
- **Buildings.** A **village church** goes up by the road once 3 cottages stand and the motte is done: timber nave,
  stone east end, altar. The **cathedral** comes once the chapel stands, the church is done and the Order numbers 25.
  It goes behind the castle, in four campaigns: footings and floor, a 9x19 nave 7 high, two west towers 12 high, then
  the roof and high altar. That's roughly 1,000 blocks, mostly stone, at low priority: the work of a long time.

## Social life
- **Friendships and grudges** (from -100 to 100; each member keeps their 12 strongest):
  - Comrades in a battle grow closer, lance-mates most.
  - Spouses start at 60.
  - Guests at a feast take to each other or grate, depending on their tempers.
  - Zealous squires and sergeants resent a junior who is knighted ahead of them.
  - Effects: friends prefer to work together and enemies avoid it. Friendship helps a match. A man whose bond with
    his lord falls to -40 asks to serve another. At a feast, a priest makes peace between quarrellers.
- **Renown**: +1 per kill, +2 per battle won (+1 if lost), +3 per rite as a principal, +5 for a dubbing or a fief.
  At 25, the Order starts calling someone by an **epithet** that fits their deeds ("Orcbane", "the Steadfast",
  "the Builder", "the Devout", ...). Renown counts toward fief grants.
- **Noble houses**:
  - Marriages between houses push them toward alliance. Allied at +30.
  - Granting land to one house makes landless houses resent it. Rivals at -30.
  - Alliances favour marriages between the houses and rivalries spoil them.
  - The Grand Master balances the houses: a knight whose house already holds land counts for less in the next grant.
  - See `/holyorder houses` and `/holyorder person <name>`.

## Territory, patrols and the tithe
- **Lands.** The Order claims a circle around the motherhouse: 48 blocks at founding, plus 12 per finished castle stage,
  up to 128. Each fief claims 32 blocks, plus 12 per stage. See `/holyorder territory`.
- **Patrols.** Once the ringwork stands and there are at least 6 members, riders patrol the border, two at a time
  when there are 10 or more. A second patrol looks in on the camps of paying subjects. Patrols are given higher
  priority when enemies have been seen in the last 2 days. Each fief has a guard of its own.
- **The tithe chest** is built (with a real chest) outside the gate once the ringwork stands. A player's payment is
  the chest's value when he closes it minus its value when he opened it. Taking goods back out takes back the credit.
  - Value: food counts by satiety (100 satiety = 1). Listed goods use `TitheItemValues` (for example an ingot is 5,
    a gem 8, leather 2). Anything else is 0.25 each.
  - 20 worth buys 9 days of protection, pro rata and stackable. Players can type `/tithe` to see their standing.
  - A serf carries the chest's contents to the stores. The Order gets only what players actually put in.
- **Protected subjects** (paid up) are friends (Tolerated). They are never warned or attacked unless they strike a knight.
  When creatures attack a subject, or come within 14 blocks of his camp (his spawn point or bed), inside the
  Order's lands, the nearest fighters within 96 blocks ride to his aid (up to 6, by the size of the threat).
  This happens at any hour.
- **Non-payers (my choice, change it if you want):**
  - They are told the terms when they enter the lands.
  - After 2 days of grace, the nearest knight within 24 blocks tells them, at most every 2 minutes, to pay or be gone.
  - They are **not attacked for not paying**. They stay Suspects, as before: attacked only if they come inside
    the castle walls (16 blocks) or strike a knight.
  - Knights won't ride to their aid. That's the cost of not paying.
  - A subject whose tithe runs out becomes a non-payer again.

## Roads, waystations, porters and trade
- **Roads.** Once a fief's ringwork stands, a road is surveyed from the motherhouse gate to the fief. It is built in stretches
  of 24 blocks: a man cuts the turf with a shovel and lays gravel or cobblestone (`Materials["Road"]`), paid from the chest.
  One road is built at a time to spare the server. See `/holyorder roads`.
- **Waystations.** When a road is finished, a small post is raised beside it every 40 blocks (2 at most per road).
- **Garrisons.** A man-at-arms or sergeant of the motherhouse holds each finished waystation and is relieved every 3 days.
  If nobody can relieve him, he stays at his post.
- **Road patrols.** Riders go out along each finished road and back. They get higher priority when enemies were seen in the last 2 days.
- **Porters.** Once a fief has its own chest, men carry food to it when it holds less than 3 days for its people,
  and carry the stone and timber for its current works when the motherhouse has spare. Goods travel in their packs.
- **Trade.** With a vanilla trader within 150 blocks of home, the Order sells surplus at the trader's own prices.
  It keeps at least 48 of anything, and 6 days of food. It sells only what the trader is buying, and only as much as he can pay.
  With the gears it has (earned from sales or paid in tithe), it buys weapons for unarmed men, and armour for the unarmoured.
  Gears and goods move between the two inventories. Nothing is created. Turn it off with `TradeWithTraders`.
- `/holyorder jobs` lists the work the Grand Master planned on his last think, by priority, so you can see why someone isn't doing something.

## News: word of mouth, letters, riders and birds
Nobody knows everything at once. Each seat (the motherhouse and each fief) acts only on what has reached it.
- **Seen.** When members see a band of the unclean, the men who saw it know: how many, where, and when.
  Anything seen or told within 32 blocks of a seat is known there at once, from the walls or at the gate.
- **Word of mouth.** Two people within 6 blocks share what they know. A retelling has a 20% chance of garbling the
  count or the place by up to 15 blocks. Rumours stop after 4 retellings, and news older than 4 days isn't passed on.
  The Grand Master's picture (and with it crusades, sieges, patrol priority and the threat level) is built only from
  news that reached the motherhouse. It keeps when the thing was seen, not when it was told.
- **Letters.** When a seat learns of a band of 3 or more, or of one within 120 blocks of another seat, it writes to that seat.
  A man of the writing seat rides with the letter, and the news reaches the other seat when he does.
  If he is killed on the way, the letter is lost. An attack on a seat, or the Grand Master's muster, goes at once,
  day or night, with the nearest man.
- **Musters.** Fief men answer a muster at the motherhouse only once the call has reached them, by rider, by bird,
  or because they were there.
- **Messenger birds.** Once a seat's motte stands, it builds a dovecote. A man traps a wild pair to start it.
  The birds breed slowly (one every 3 days, up to 12) and eat real food from the stores (20 satiety per bird per day).
  If they go unfed too long, half are lost. Homing birds only fly home, so a rider going to another seat takes two
  birds with him (it always keeps a breeding pair). That seat can then send news back by bird almost at once.
  10% of birds are lost on the way, and nobody knows a bird is lost, so its news only goes again after 2 days.
- `/holyorder news` shows what each seat knows (with rumour tellings), letters on the road, birds in flight and the dovecotes.
- Config: `NewsTravels` (off means all-knowing, the old behaviour), `MessengerBirds`, `RumourGarbleChance`, `BirdLossChance`.
- Fixed on the way: before this, the Grand Master's enemy intelligence never filled in game, because sightings were
  recorded before they were classified. Crusades and sieges could never be called. Now they can.

## Strife: rebel barons, ruins, risings, brigands
Every chance here is driven by what's already in the simulation, and every rate is in the config (`Strife`, ...).
- **Rebel barons.** Once the Order holds 2 or more fiefs, each lord whose castle has a motte weighs rebellion once a day.
  - Discontent comes from: his bond with the Grand Master, the standing between their houses, his renown and zeal
    (ambition), how many men he holds, and against those, his discipline and piety.
  - Chance per day = `RebellionChancePerDay` (0.04) × discontent². A content baron practically never rebels.
- **A petty kingdom.** The rebel proclaims himself King (or Queen) of his fief, and his castle becomes his kingdom.
  Each of his men chooses a side: men who love the Grand Master more than their lord, and pious men, stay true and ride for the motherhouse.
  Rebels leave the Order's roster, tear off the tabard and are enemies. Loyal and rebel arrows hurt each other now.
  Members of a band don't hurt each other with arrows.
- **A realm of its own (v0.3.1, config `RebelKingdoms`, on by default).** The moment he breaks away, the rebel's hold
  becomes a separate faction with its own Grand Master: the King. It runs on exactly the same code and rules as the
  Order. It farms, gathers, crafts, builds on from the fief's works toward keep and curtain, grants fiefs to its own
  lords, holds councils, courts and breeds, and makes war (the Order is its enemy from day one). It gets nothing new:
  - the people who went with him,
  - the hold's stores, which are its chest now,
  - what they knew of the land (resource sightings),
  - the Order's doctrine as it stood that day (what its men had learned).

  It takes no recruits. It grows by births only, like the Order. A kingdom's own barons can rebel against it in turn.
  Each realm sees the other's men as enemies. The Order keeps its kingdom's people on its roll of rebels, updated every second.
  `/holyorder kingdoms` lists each realm: ruler, seat, people, works, fiefs, chest and focus.
- **The response.** The Grand Master learns of it only when the news arrives (a loyal rider, or anyone who sees rebels).
  He then declares the baron a traitor. The rebel castle becomes a siege target, ahead of everything except the hated.
  The host invests, digs a siege camp, breaches the wall and storms it with the existing siege system, when the odds allow.
  Rebels defend their walls and attack any loyal man who comes near.
- **Submission.** When the King falls, or two thirds of the rebels are dead, with the host at the gates, the rest throw
  down their arms. They are taken back as serfs, and the usurper (if alive) is "the Attainted" and a serf.
  A crowned heir counts as a King, so a realm with a living ruler yields only after losing two thirds of its people.
  When a realm submits, it is dissolved. Anyone the Order never knew, such as a child born after the last word reached it, takes to the woods as a brigand.
- **Slighting.** The fallen castle is slighted. Only the blocks of the fief's own layout are touched, never anyone else's work:
  - the wall breached in 2-block gaps every 8 blocks along its circuit,
  - every gate and door torn out,
  - towers thrown down above 5 blocks,
  - the hall set alight with a torch.
- **Ruins.** What is left stays. No fief is ever granted within 60 blocks of a ruin. A fresh ruin cuts every baron's
  chance of rebelling by 80%, fading over 60 days. `/holyorder strife` lists bands, slightings, ruins and Rangers.
- **Serfs.** When the stores have been nearly empty (under half a day of food) for 1.5 days, the serfs strike: no
  castle or field work, only foraging and food. While the strike lasts, each day there is a 35% chance a few of them
  (the ones who most hate their lords) flee to become brigands. After 4 days of hunger they rise: most of the serfs
  gather in arms outside the walls, and the knights put the rising down. Survivors submit and are taken back.
- **How a rising ends (v0.3.1).** The outcomes are the ones medieval risings actually had. Which one happens is weighed from
  the situation: the Grand Master's mercy (piety against zeal), the balance of fighters, who is winning in the field,
  and whether the stores have recovered.
  - **Pardon.** The rising is broken (two thirds down, knights at the camp). The serfs are taken back and fed. More likely under a merciful master in a fed realm.
  - **Reprisal** (the Jacquerie, 1358; the German Peasants' War, 1525). Up to 3 ringleaders, the most hateful, are kept bound for the rope.
    The Order's own fighters must kill them (a real Hunt job, real blows). The gallows deter the next rising like a fresh ruin does.
    Every serf's bond with the Grand Master sours. More likely under a hard master, and when the rising spilled blood.
  - **Charter** (England, 1381; the Catalan remences, 1486). After the first day the Order weighs terms against fighting on.
    It favours terms when it is weak, merciful, or the rising is large. The council votes. The risers come home free
    tenants, and every serf holds by the charter. Chartered serfs bear hunger 1.5x longer before striking or rising.
  - **Charter torn up.** A strong, hard Order may later tear the charter up (as Richard II did in 1381). The serfs' bond
    with the Grand Master falls by 40, and for 30 days they rise sooner. A master who did that is rarely offered trust again.
  - **Land seized, a free commune** (Dithmarschen; the Frisian freedom; the Swiss forest cantons). Risers who kill more
    than they lose, or who face too few knights, take the land. If they rose on a fief, they drive out its lord and his
    people and hold the fief. Otherwise they claim the land around their camp and build from nothing. They choose an
    Elder (no king, no nobles) and become a realm of their own, like a rebel kingdom. They farm, build and raise their
    own militia, and the Order makes war on them. Like the Stedinger in 1234, they can be put down.
  - Risings now break out where the hungry live: on the fief most of the risers belong to, or at the motherhouse.
- **Brigands.** Deserters (men-at-arms or serfs whose bond with their lord is -40 or worse) have a 3% daily chance to
  run, and starving serfs flee. They found or join a band (at most 3 bands), camped in the woods by a road away from any seat.
  They lurk beside the road and fall on lone travellers (porters, riders, waystation guards with 2 or fewer people near).
  A killed man's goods drop, and the brigand picks them up (a real robbery). They run from a fair fight.
  They feed themselves by poaching game, since they have no chest. Rebels eat from their castle's stores.
- **The Rangers.** These aren't knights. They are men of any birth, chosen for proven skill. Each needs all three:
  - Bow: 3 or more. Earned by kills with a bow and hunts made with a bow.
  - Woodcraft: 4 or more. Hunting and scouting practice.
  - Sword: 2 or more. Melee kills plus battles survived.

  They make up at most 15% of the fighting men, once the Order has 8 members. Fief lords and office holders aren't chosen.
  Their work, by priority:
  - bring word home to the Grand Master whenever they know something he doesn't,
  - hunt brigand bands the Order has word of,
  - harry the walls of rebel castles,
  - range the marches beyond the Order's lands, a different quarter each half day.

  They always carry a bow and wear the hunter's leathers instead of the tabard.
  "Forest movement" is route choice only. There's no speed or stealth bonus, because the contest rules forbid buffs.

## Towns, guilds and merchant houses (v0.3.3, config `Towns`)
Modelled on how medieval towns grew out of villages under a lord.
- **Charter.** The village asks for a charter once it has 8 built cottages, 20 adult commoners and 3 or more skilled
  craftsmen. The council votes on it. A charter pays its lord, so this vote leans yes, but clergy and nobles lean
  against. If it is refused, the village asks again a week later. A chartered town gets a weekly market (the whole
  town goes to its square in the morning) and a yearly fair on the charter's anniversary.
- **Town air makes free.** A serf who has lived by a craft under the charter for a year and a day becomes a free
  burgher (`TownAirDays`, by default one game year and a day). He no longer serves a lord, and he isn't a fighter.
  At most 35% of the commoners can be burghers, because the fields need hands.
- **Guilds.** A craft with 3 or more skilled hands forms a guild: smiths, founders, potters, bakers and cooks,
  brewers and coopers, colliers, shipwrights. Ranks come from real practice at the craft:
  - Apprentices are bound to a master, at most 2 each, kin first.
  - Journeymen have 8 or more jobs at the craft.
  - Masters have 25 or more, and the existing masters must vote them in. Kin of a master is favoured. The more masters
    a guild already has, the more often the vote refuses: the closed shop.
  - The guild's work goes to its masters first, then journeymen. Outsiders get it last. This only changes who is
    chosen for a job, not how well the job is done.
  - The most practised master is the warden. A guild 4 strong raises a hall, a real building in the town built like any cottage.
- **Merchant houses.** A burgher family that has done a lot of the Order's trading and carrying (12 or more such
  jobs) becomes a merchant house. Burghers prefer trade and carrying work.
- **Mayor and liberties.** The Grand Master names a mayor, the burgher most loyal to him, until the town wins the
  right to elect its own. Then the masters choose. Every 7 days the town petitions for one liberty, and the council votes:
  - to elect its own mayor;
  - freedom from castle works (burghers are no longer set to the lord's building);
  - its own court (grievance grows half as fast).

  The steward and merciful counsellors lean yes. Lords lean no, and the Church leans no harder.
- **Town against lord.** Refused petitions (+15) and hunger (+4 a day) build grievance, which eases by 1 a day. At 80
  the town's burghers and guildsmen rise. A town rising ends like a peasant rising: pardon, reprisal, or seizure. If
  the Order grants terms, the town wins every liberty at once, as Flemish and Italian towns did.
- Prices, market dues, wages, guild fees and toll freedom need coin. They come with the money work.
- `/holyorder town` shows the charter, mayor, liberties, grievance, guilds and merchant houses.

## Money and the counting house (v0.4.0, config `Money`)
No coin is ever created from nothing. Every penny in anyone's account is a real coin in the treasury chest.
- **Coin.** A silver penny is `game:metalbit-silver`, and gold (`game:metalbit-gold`) is worth 10. Both are struck from
  the Order's own ingots with a chisel. When the treasury runs low (4 weeks of wages plus a floor, plus what it holds
  for others), the Grand Master plans "Strike coin": the real chain of mining ore, smelting it, casting an ingot and
  chiselling it into bits. GUESS: these are the vanilla metal bit codes and the ingot-plus-chisel recipe. Both are in
  the config (`SilverCoin`, `GoldCoin`). Gears (`game:gear-rusty`) count at 10 pennies.
- **Wages.** Wages start once the first coin is struck. The Order lived on service and kind before that. They are paid weekly by the bread price
  (up to 3x in famine, as low as 0.7x in plenty):
  - men-at-arms 3, sergeants 5, Rangers 4, journeymen 2 pennies;
  - knights and clergy took vows and get no wage; serfs owe service.

  Wages are paid into each man's account, held in the treasury. A paid man's bond with the Grand Master rises a little.
  When the chest can't cover payday, the wage goes into arrears. After 3 missed paydays, his bond with the Grand Master
  and with his lord falls each week, and men who hate their lords desert (the existing desertion rule).
- **Piece rates, rents and fees.** Burghers and guildsmen earn 1 penny per craft job (1.5 for a master). Burghers owe
  1 penny a week in rent and market dues. A burgher who can't pay is in arrears, and the town's grievance rises. A
  journeyman voted master must pay a 10-penny fee into the guild's box, once coin exists. A dead man's money goes to
  his spouse or eldest child.
- **Prices.** Goods have a base worth from the value table (`TitheItemValues`). It is scaled by scarcity in the Order's
  stores: scarce goods cost up to 4x, a glut as little as 0.25x. Wages follow the price of bread. `/holyorder treasury` lists prices.
- **Counting house for players.** The tithe chest by the gate doubles as the counting chest. Talk to any member nearby:
  - "deposit": the coin and gears you leave in the chest next are kept on your account instead of counting as tithe.
  - "withdraw 10": a member carries 10 pennies from the treasury to the counting chest for you. Taking them strikes them
    off. The tithe collector leaves coin laid out for depositors where it is.
  - "borrow 20": only a protected subject can borrow, up to half of everything he has ever paid the Order, and only
    what the treasury can spare beyond two weeks of wages. Interest is 5% for the 30-day term (the Templars took
    theirs as fees). Due in 30 days, with 7 days' grace. Your deposit answers for the debt first. A defaulter loses the
    Order's protection and is unwelcome in its lands until he repays.
  - "repay": the coin you leave goes to your loan first. "balance": what you have, owe and can collect.
- **Not done yet (honest):**
  - Letters of credit between houses: accounts are realm-wide, but only the motherhouse has a counting chest, so you
    can't draw at a fief yet.
  - Dowries are still marks of account, not coin.
  - The Order doesn't buy goods from players for coin.
  - Loans to its own lords and to rebel kingdoms.

## Talking with the Order (local chat, for roleplay)
These are rule-based templates, not an AI chatbot. Members recognise a handful of questions and yes or no, and answer only from what they themselves know.
- **Talking to them.** Speak in chat within 8 blocks of a member (`TalkRange`). The nearest answers, or the one whose
  first name you use. Players within 16 blocks hear the reply (`TalkHearRange`). Replies go out on the channel you spoke
  on, so a proximity-chat mod's tab (for example The BASICs) gets them too. That compatibility is a guess: it's untested with The BASICs.
  The unclean get no answer.
- **What they understand:**
  - "Any orcs / bandits / rebels / enemies about?" is answered from his own head and his seat's news, so a man who
    stayed home may know nothing. He says how many, where (blocks and direction from you), how long ago, and whether
    he saw it himself, heard it from a brother, or it's a rumour.
  - "Am I protected?" / "the tithe" gives your status, and if you're not protected he asks you to pay.
  - "Is it a holy day today?", "Who is your lord?", "Where is the motherhouse?" (distance and direction),
    "Can I join?" (no), "Will you trade?" (no), "Are you a knight / a ranger?".
  - Greetings: the warmth depends on whether you're a subject, tolerated, or a stranger.
  - Any other question gets "I can't say."
- **What they ask you (yes or no):** a member who meets a player asks him something, at most every 10 minutes per player.
  - "Will you pay the tithe?" (a non-payer on the Order's land). Yes gets directions to the chest. No gets a warning.
  - "Have you seen any of the unclean on your road?" Yes becomes a rumour placed where you stand. He carries it home
    like any other news, so a player can mislead the Order. That's roleplay.
  - "Will you pray with us?"
  - Yes words: yes, aye, yea, sure, ok, I will, indeed. No words: no, nay, never, I won't. An answer counts within 2 minutes.

## Livery (Regalia of the Ashen Sun, optional)
If the `ashenregalia` mod is installed, members wear their rank's livery, but only once they actually carry the
crafted item, so there are no free clothes.
- The Order makes the pieces from cloth and twine by the same grid recipes a player uses, at low priority.
- A member without his piece fetches it from the chest. It stays in his pack (he never deposits it).
- Rank to pieces (`LiveryByRank`):
  - Knight: knight surcoat and mantle.
  - Noble: noble surcoat and mantle.
  - Grand Master: noble surcoat and the Grand Master's mantle.
  - Sergeant: sergeant surcoat and mantle.
  - Man-at-arms: man-at-arms surcoat.
  - Squire: squire surcoat.
  - Chaplain (and priests): chaplain's robe and white coif.
- Rangers keep their leathers, and outlaws tear the tabard off.
- Without the mod, nothing changes: the recipes are unknown, so nothing is made or worn.
- Guesses: the outfit codes come from the regalia mod's README. A promoted man keeps his old surcoat in his pack until he dies.

## New in v0.2
- **Workshops.** Hearths, anvil, forge, barrels, quern, trough, pit kiln, charcoal pit, bloomery and a dock, laid out
  inside and outside the bailey. The planner chains backwards through the game's own clayforming, kiln, cooking,
  casting and alloy, bloomery, smithing, barrel, quern and charcoal data. A missing workshop becomes a step in the plan.
  Long processes (kiln 20 h, barrels per recipe, charcoal 18 h, bloomery 10 h) run unattended and someone collects them later.
- **Gear ladder.** Weapons, armour and tools climb steel > meteoric iron > iron > black bronze > bismuth bronze > tin bronze > copper
  as the smithy allows. Ammo is kept stocked for every bow and gun in use.
- **Using stock.** Raw meat gets cooked, hides tanned, surplus brewed.
- **Herd and horses.** A fenced paddock with a trough. Wild animals are led in on a rope, fed, and saddled and bridled.
  Rideable ones are broken by sitting on them until the game stops throwing the rider (brave squires and up do this).
  Broken mounts go to nobles first, then knights, then squires. Surplus beasts are slaughtered when the larder is empty.
- **Riding.** Patrols, crusades, exploring and cavalry ride. The gait is picked by distance, and the knight steers with the same seat controls a player uses.
- **Water.** Fishing (rod, bait, real bobber), a dock on the nearest shore, a sailing ship, exploring the coast by sea,
  and ferrying the host when the enemy can't be reached by land.
- **Exploring.** Rings of unexplored ground outward from home, by horse or on foot.
- **Sieges.** Enemy forts are surveyed when seen (clusters of worked blocks). The order invests the place, raises a siege camp,
  then sappers breach the wall with the right tool at real speed while ladders go up. The siege is lifted if it bleeds the host or drags past 12 days.
- **Tactics.** Combined arms (foot line, archers behind, horse on the wings), cavalry charge-rally-charge cycles,
  and pike and shot with countermarch volleys once guns exist. Learning now tracks the arms mix, so lessons with horse don't
  get mixed up with lessons on foot.
- **Looks.** Serfs, squires, knights, nobles and each office wear different base-game villager clothing.

## Nothing is simulated: how the knights do the player-only work
Bill's rule: no cheats, no teleports, no timers that hand out results. Every craft below happens on the game's own blocks,
and the game's own code decides what comes out and when. Where the game's handler only accepts a player (a hotbar or an
IPlayer), the knight makes the same inventory moves or voxel edits the handler would make; where a field is protected, it
is set by reflection. All of this compiles but is UNTESTED in a live game.
- **Trapped underground:** no rescue. After 45 s with no path he digs a stair out with his own tools, filling gaps with spoil.
  With no tool that can break the way, he stays, and may starve.
- **Knapping:** a stone is laid on the ground as a knapping surface and struck one voxel at a time (0.3 s a stroke, GUESS).
- **Clay forming:** a clay form is placed, clay pressed on (25 voxels a lump, from his pack), shaped layer by layer.
- **Firepit:** dry grass, then four firewood, through the game's construct stages.
- **Lighting any fire:** fuel laid in, then a firestarter held to it until the game says it catches (about 3 s). The
  firestarter wears. No firestarter, no fire.
- **Cooking:** food into the firepit's input slot, fuel in, fire lit; the game's firepit cooks it; he takes it out.
- **Casting:** a mold set on the ground, ore into the crucible's slots, the crucible into the firepit with charcoal, the
  melt poured out of the crucible a few units at a time into the mold, left to harden, broken out. Molds can shatter.
- **Pit kiln:** a hole dug, the raw ware set in it as ground storage, then the game's build stages (grass, sticks,
  firewood) laid on one by one, lit. The game fires it (about 20 h); someone comes back and lifts the ware out.
- **Charcoal pit:** a hole two deep, a firewood pile at the bottom, a firepit built over it and turned into the pit with
  one more log, lit, sealed with earth. The game decides the yield. The piles are dug out later.
- **Bloomery:** its chimney set on top, ore and charcoal fed in at the game's ratio, lit. Afterwards the bloomery is broken
  (the game drops the bloom), and set back up.
- **Smithing:** forge fed with charcoal and lit, the ingot heated until the game's own test says it can be worked, laid
  on the anvil, hammered one voxel per stroke (0.5 s, GUESS), back into the forge whenever it cools, more ingots added when
  the piece needs more metal. Simplification: a stroke moves one surplus voxel to a missing place, or splits one off;
  the knight does not reproduce the game's exact hit/upset push physics. The anvil tier still limits the metal.
  Handling hot metal without tongs burns him a little (1 hp, GUESS).
- **Barrels:** water fetched in a bucket from real water and poured in; other liquids carried over by bucket from the
  barrel that holds them; solids in; sealed. The game's barrel decides when it's done. Liquids stay in their barrel:
  the "cellar" is now just a count of what stands in the Order's barrels.
- **Quern:** grain in, and he turns the stone; the game grinds at a player's speed while he does.
- **Ships:** five rollers laid where the game's slipway test passes, each construction stage's materials added in turn,
  then the launch. The game rolls the hull in and makes the boat. A half-built hull stays and is carried on later.
- **Animals and horses:** led on a real rope. The game's seat code only lets players mount, so knights get their own
  mount check that copies the game's rules (seat free, animal alive, tamed enough generation, not owned by anyone) and
  then mounts the same way a player does. Riding uses the game's own rideable controls. A horse the rope won't take is
  ridden to the paddock instead. Tack goes into the same slots a player fills. Animals owned by a player are never touched.
- Still not physical: grid crafting takes 3 s with the ingredients taken from the chest he is standing at (a player does
  the same in the crafting grid).

## 0.8.4: buried hearts, horses and war mounts

**Buried Murmur hearts (Murmur 0.3.1).** The Murmur can now bury its prime heart up to 4 blocks under the soil.
- A buried heart (`IsHeartHidden`) is seen only by a man who has dug down to it: within 4 blocks across and 3 blocks up or down.
- When the rot is known but no heart shows, men dig a stepped trench five deep where the rot is thickest and look from the bottom. If they find nothing, they dig again further round, up to 12 trenches.
- Once the heart is found, it is burned like any other.

**Horses and war mounts.**
- Horses, foals, donkeys and mules are left alone, never struck down as unclean. That includes Feverstone's wild herds.
- Warbeasts' wargs and war boars stay enemies. They count as orc forces for calls to arms and are a hated group.

## 0.8.3: horses from day one

The founders' beasts belong to the Order from the moment they arrive. Their horses are tacked, broken and ridden without waiting for a ringwork and a paddock. Before this, horses stood by untouched until both were built.
- **Tack is made for real.** Saddles and bridles come from the chest or are made from their real recipes. Feverstone's `saddle-{type}` and `bridle-{type}` are recognised by name as well as by vanilla's attributes.
- **Mounts by rank.** Broken, tacked mounts go to nobles first, then knights, then lesser ranks, as before.
- **Strays are led back.** Before there is a paddock, a beast that wanders more than 30 blocks from the camp is led back on a rope, if there is one.
- **Founding picks Feverstone first.** The founding horse is now `feverstonehorses:horse-tamed-*`. Old config files that list `feverstonehorses:*`, which can pick a wild horse or a foal, are corrected on load.
- **The log names the animals.** The log now names every animal type the founding picked.

## 0.8.2: speed fixes from the 0.8.0 live run, and the first designed buildings

**Planning speed.** In the 0.8.0 run, PlanConstruction and PlanVillage cost 80 to 170 ms each per think. They re-checked every block of every finished cottage, and they looked up each block's item by globbing the whole stockpile. Two changes fix this:
- A finished building is skipped until one of its blocks is reported destroyed.
- Item lookups are made once per think for each kind of block.

**Governor.** When headroom is under 0.25, members near players act every second tick instead of every tick. When headroom is under 0.3, the brains think every other second, unless a battle is on.

**Designed buildings (start of 0.9).** Cottages and the founding barracks now come from the Architect (`Building/Architect.cs`), in four steps:
1. **Program.** The rooms come from the household: its size and wealth.
2. **Form.** The rooms are massed as a range, an L-plan, a long-house with a byre, or a tower house.
3. **Modules.** These are the walls (sod or cob, log, or stone), windows, a pitched roof with gables, beds and a chest.
4. **Plot fit.** The floor sits at the median ground height. The high side is dug out with shovels, and the low side is built up into a plinth.

Each house has its own seed, so neighbours differ. Castles still use the fixed stages until 0.10.

**`testmurmur seed`.** The command now fills the TryCreateHeart arguments by type, so it works across Murmur versions.

## The opening: shelter first (0.8.1)

**Shelter first.** The founders don't plant a banner on the first flat ground they find. They first look for shelter: a cave or the ruins of an older people.
- The Rangers range out, and a few curious men scout nearby.
- The rest forage and gather stones while the band keeps together.
- A Ranger's find is known only once he is back with the band.
- Caves are found by the mod: a space two blocks high under solid rock, with at least 16 such spaces joined together and a way in from the open. This is checked as men move about.
- Once shelter is found, the castle site is chosen within 48 blocks of it. The founders sleep in the shelter until the camp's beds stand.
- If no shelter is found within half a day, they camp in the open.

**The camp-never-built bug.** In the 0.6.1 live run, the camp's materials were never brought together.
- The cause: before the first chest exists, nobody can pool materials. No one man carried a whole recipe, so the craft job had nobody who could take it.
- The fix: men carrying materials now bring them to the camp. The crafter goes there and is handed what he lacks from the packs of men standing within 6 blocks. These are real items moved between real inventories.

**Battles are sized.** The marshal now sends the nearest men until our strength is 2.5 times the enemy's. Anyone within 5 blocks of a foe, or being attacked, fights anyway. Everyone else keeps working. In the live run, a lone crawler drew 37 men.

**Horses.** The founding horse pattern is now `feverstonehorses:horse-tamed-*`, with elk as the fallback. Vanilla 1.22.7 has no horse.

## Rangers' places, captives and the shared load governor (0.8.0)

**Lodges and hideouts.** The Rangers raise their own places in the wilds, by hand, from the Order's stores, one at a time:
- **Lodges:** a log hut out on the marches with two beds, a chest and a torch. If ashenregalia is installed, a Ranger banner stands by the door. There is one lodge for every three Rangers.
- **Hideouts:** a low sod hut with a bed and a chest, built farther out. There is one hideout for every four Rangers. Only Rangers work on these places. A hideout is a secret: if anyone who knows of it turns outlaw, it is given up and another is made.

A Ranger more than 70 blocks from home at night sleeps at the nearest lodge or hideout within 80 blocks.

**The tavern.** Once the village has two houses, a tavern is built there. Between 18:00 and 21:30, Rangers who are home and anyone else who fancies it spend the evening there. Everyone present grows closer. A man who keeps the Rangers' company is noted, and that counts for him when Rangers are chosen. No ale is conjured.

**Ranger livery.** Rangers wear the ashenregalia 0.2.0 kit once it has been crafted: jerkin, hooded cloak and quiver. They use vanilla bows.

**Captives (wyrmbond).** A man with `wyrmbondCaptiveOf` set is held at the `wyrmbondPen` spot. He takes no work and does not fight, and the marshal leaves him out.
1. When a free man of ours comes within 40 blocks of the pen, it becomes news.
2. That news travels home like any sighting, and the seat it reaches raises a call to arms for the pen.
3. Once no ork is within 15 blocks, the nearest man of ours goes to the captive.
4. Once he stands within 3 blocks and no ork is within 8, the mod removes both wyrmbond attributes, and the captive is free.

**The Murmur's voice (murmur 0.3).** When the hive mind asks an infected member "will you carry us?", a blight cultist says yes. A faithless man who is far gone with the rot sometimes does too. Everyone else refuses.

**No caps: the shared load governor.** Fiefs, outlaw bands, cults, waystations and recruits no longer have fixed limits. Old config files are migrated once; a 0 that means "none" is kept. Load is controlled instead by one governor shared by every faction mod.
- It is published in `sapi.ObjectCache` under three keys:
  - `holyorder.governor.factor` (`Func<double>`, 0..1 headroom)
  - `holyorder.governor.report` (`Action<string,double>`, consumer and ms spent)
  - `holyorder.governor.share` (`Func<string,double>`, a consumer's fair-share headroom)
- Headroom is the lower of two measures:
  - Timer lag, from config `GovernorLagLowMs`/`GovernorLagHighMs` (defaults 20 and 80, both guesses).
  - All mods' reported ms against `GovernorBudgetMsPerSecond` (default 200).
- Thinking depends on distance from players:
  - Within `LodNear` (48 blocks), and in any fight, a member acts every tick.
  - Out to `LodFar` (128), he acts every 1 to 4 ticks.
  - Beyond that, he acts every 2 to 12 ticks; idle and sleeping men act half as often again.
  - Time is added up across skipped ticks, so they walk and work at the same speed in coarser steps.
- New path searches out of players' sight are budgeted by `PathSearchesPerSecond` (20 at full headroom).
- New fiefs wait while headroom is under 0.5, and new Ranger places while it is under 0.3.
- `/holyorder load` shows headroom, ms per mod, the slowest parts of the think, and how many members are in each thinking tier.

**What was found and fixed.** The job assignment was men × men × jobs. A thousand souls took 0.77 s per think; it now takes 0.04 s. The think now grows linearly. Measured in the cloud sandbox, not on the hosted Xeon:

| Souls | Median think |
| --- | --- |
| 125 | 9 ms |
| 500 | 37 ms |
| 1000 | 38 ms |
| 2000 | 94 ms |
| 4000 | 195 ms |

These numbers are the brain only. The bodies (vanilla physics, pathfinding, animation) are not measured here. Those can only be measured on a real server, with `/holyorder load`.

## The Murmur (blight mod, optional)
If the Murmur mod is installed, the Order treats it as an abomination:
- Knights see hearts and pods within 40 blocks and rot on the ground within 24. Hearts are burned first, since only fire kills them and they feed the rest. Pods come next, since they hatch crawlers. Then rot near home.
- Burners carry a lit torch. An extinct torch is lit at a burning hearth, and the hearth is lit with the Order's own firewood if needed. They stop at the edge of the rot and set it alight through Murmur's public `Ignite` call, the same as a player right-clicking with a lit torch. Then they step back from the fire. Hearts get two burners.
- Thralls and crawlers are hated enemies. Against them a knight strikes first with a lit torch to set them on fire (fire does 3x damage), then fights on with his weapon.
- A knight with infection 0.25 or more is not sent to burn. At 0.4 or more he is pulled off his work to rest until it fades.
- Murmur 0.2 and later:
  - Rot spires (`rotspire`, `rotspirecap`) are found from their top and burned at the foot, which kills them. They rank with pods.
  - Rotted forest (`rotlog`, `rotleaves`) counts as blight. It is burned from its lowest rotted log.
  - Any block with `murmurThreat` counts as blight too.
  - Spore clouds (`murmur:sporecloud`) can't be fought, so nobody attacks them. Anyone within 8 blocks of one walks straight out, even in a fight.
  - Nothing near a cloud is burned until it drifts off. The Order doesn't try to kill clouds with fire. It waits for rain or for the cloud to move. That is a choice I made, and it can change.
- Without Murmur installed, none of this runs.

## Recommended test mods
- Orc stand-in: Fantasy Creatures Reborn 0.8.3 (`ork-normal`, `surfacegoblin`, `cavegoblin`, `lonehuntergoblin` match the default hated list).
- Guns: Gearlock Firearms 2.0.0 (`forgottenfirearms`) is wired in by default: rifle, double barrel, repeater, pistol.
  Loading is a player-only GUI in that mod, so a knight pays one paper cartridge + one dry grass wad, waits the reload time,
  then sets the gun's own `isLoaded`/`shotsRemaining`. Shots hit instantly along the line of fire (the mod has no projectile),
  with the bow's aim error and line of sight, for the gun's own `damage` x the `rangedWeaponsDamage` stat.
  INFERRED/GUESS: which cartridge size each gun takes (pistol small, double barrel medium, rifle large, repeater any),
  reload times (6-12 s), range (20-40 blocks). Correct these in `Firearms` in the config once the gun mod's code is read.
  Guns are never used as pickaxes or clubs. The rifle needs a trader-only schematic, so guns come from trade or loot.

## Fairness audit
- Health 15, same as a player. Hunger is simulated and they must eat from stock (config `RequireFood`).
- Damage comes from the item in hand; mining/chopping/digging times use the real tool speed formula.
- Every placed block was carried from the chest; every item came from gathering or a real recipe.
- Arrows/bullets are consumed. Aim has error (2.5 degrees default).
- Sight needs line of sight within 40 blocks; hearing 8 blocks.
- Recruits cost 3000 satiety of food from the chest (config).
- `/holyorder found` spawns the founding band: 20 men (6 lords, the first of them Grand Master, and 14 men-at-arms
  sworn into their lances), 5 Rangers and 50 serfs (`FoundingKnights`, `FoundingLords`, `FoundingRangers`, `FoundingSerfs`).
  They come with their families (`FoundingFamilies`): every lord with a wife of his own rank, most with children; some
  men-at-arms with wives; about half the serfs as couples, many with children. Children are under age and grow up like
  any child born here. Nobody joins after the founding (`RecruitsAfterFounding` 0); the Order grows by births only.
  Expect 110-130 people at the start: that is real load on a slow server.
- **The opening.** The lords split the people into gangs of about ten (sworn men go with their lord) and each lord leads
  his gang to one kind of work: the woods, stone and flint, food, tools, the camp and castle works, the serfs' cottages,
  the fields. How many gangs go to each follows what is needed, re-weighed every few game hours, and lords work with
  their gangs until the hall stands. Each gang has standing work (stockpiling what the next works need, up to a cap),
  so nobody stands about while there is work. `/holyorder status` lists the gangs.
- **Finding things.** When a search for a resource comes back empty, plans that need it cost more (stone tools knapped
  from basalt, granite, andesite, chert or peridotite beat flint that isn't there) and a pair is sent further out
  each time to look for it. The Rangers prospect in all four directions from day one for flint, knappable stone, clay,
  ore and ruins. Anything seen more than 64 blocks from home is only known once the man who saw it is back; if he dies
  out there, it dies with him. Ruin detection (aged timber, old pots) is a guess at the block codes. Settling into a
  ruin is not done yet.
- **Founding provisions (Bill, the one gift).** Every founder carries rations (`FoundingRations`: 6 spelt bread and 4 cured
  meat an adult, half for a child) and a few beasts come along (`FoundingAnimals`: goats, sheep, pigs, chickens, and
  horses if the server has a horse matching the patterns; vanilla 1.22 may have none). After that, nothing is free.
- **Nobility.**
  - *Offices* with duties: Marshal (the host), Steward (castle works and crafts), Chaplain, Reeve (the fields), and once
    the Order has 24 adults the Seneschal (household and works, sits in the Grand Master's place), Constable (always on
    the guard roster, commands the garrison) and Chamberlain (stores and crafts); from 40 adults the Almoner (food for
    the poor), Herald (carries letters) and Master of the Horse (the herd and mounts). An officer is drawn to his work.
  - *The council*: the Grand Master, the great officers and the heads of houses. It debates every war before the host
    rides (each leans by temper and office; the Grand Master's voice counts double) and chooses who gets new land; men
    passed over remember who spoke against them. `/holyorder council` shows the officers and the last sessions.
  - *Courtship*: unmarried lords seek matches through the heads of houses. A suit is weighed by the two houses' prestige,
    how they stand, and the people; accepted, it is a betrothal with a dowry pledged; refused, a slight both houses
    remember. Lords wed only whom they are betrothed to. Betrothals break on death, holy orders, or the houses falling
    out. Dowries are marks of account (honour to the groom's house) until the Order has coin: no goods are created.
  - *Houses*: heads, heirs by primogeniture (eldest son, then daughter, then widow), prestige from deeds, lands, offices
    and dowries. A younger son given land founds a cadet branch ("Kell of Greyfen") with differenced arms. Founding
    ladies come from houses abroad, allied by their marriage. Allies whose heads come to hate each other drift apart.
    `/holyorder houses` lists them.
- **Food before the stores.** With no chest yet, a hungry man who carries nothing finds his own food and eats it.
- **Trapped.** A man is trapped when he is deep below the surface, or in a hollow whose walls are too high to step out
  of on any side. After `TrappedDigOutAfterSeconds` of failed routes he digs a stair up the lowest wall with his own
  tools. With no tool that can break the rock, he stays there.

## Guesses and known gaps (honest list)
- Tithe: payments are detected through the chest's open/close events (InventoryBase.OnInventoryOpened/Closed). This is
  untested in game. A player whose items are taken out by someone else while the chest is open could be under- or over-credited.
- Fiefs draw on the motherhouse chest until their camp chest stands, then on their own chest (porters keep it supplied).
  Damage to a fief's works isn't tracked yet, so they won't be rebuilt.
- Families: gestation 9 days, childhood 27 days, conception 20%/day and the birth food cost are GUESSES picked so growth
  is visible within a few play sessions. Children are full-size models (the entity has no child shape yet).
  The throttle adds up skipped time; a throttled walker may overshoot a waypoint slightly (untested in game).
- Roads/trade (GUESSES, untested in game): road blocks are laid one below ground level, replacing the turf.
  Trading works directly on the trader's inventory (DeductFromTrader / GiveToTrader, stock counted down). The client may not
  see the trader's stock change until the trade window is reopened. Porters carry goods in their packs. Pack animals and carts aren't used yet.
  Waystation guards hold their post but don't sleep there.
- News (GUESSES): bird speed (20,000 blocks a day), breeding and feed rates, and garble ranges are picked for play, not measured.
  Birds are kept as counts, not entities (vanilla has no pigeon). They cost a building, a trapping trip and real food,
  give no combat edge, and only carry information. Waystation guards pass news to riders who come within 6 blocks.
  The membership roster (who has died) stays exact, because the mod needs it. Only strategy waits for news.
- Strife (GUESSES, untested in game): all the chances above are picked for play. Setting the hall alight places
  game:fire beside its timber and calls the vanilla burning behaviour. Whether the fire spreads depends on the world's
  fire-spread setting. Rebels don't recruit, build or farm yet; they hold what they had. Brigands' stolen goods stay in their packs.
- Untested in game. Animation names, move speeds (0.02 walk / 0.032 run), projectile arc compensation are guesses.
- Chest recipe may need a saw (metal) for planks. If they can't make a chest the camp stalls; fall back is pack-only work.
- v0.2 guesses: horse steering sign (left = yaw up), gait choice by distance, boat sail settings, fishing cast strength,
  the voxel times above, kiln/charcoal/bloomery numbers, firepit max temperature 1300 C for what can be cast there.
- Guns: pike and shot with countermarch volleys uses whatever Gearlock guns the Order owns.
- Siege engines: none, because vanilla has none.
- Milking isn't done yet. Animals need a trough and feed to breed. Taming over generations is left to the game.
- Doors are left as openings; ladder orientation may be wrong.
- Drops from blocks are computed with no player attached; some mods gate drops on the player.

## Credits
Knight entity shape/outfits derived from the VS Village mod's travelling guard (MIT).
