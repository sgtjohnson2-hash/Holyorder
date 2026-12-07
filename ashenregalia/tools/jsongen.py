"""Writes item, block, recipe, lang, patch and modinfo JSON for ashenregalia."""
import json, os, sys
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser('~/ashenregalia')
A = os.path.join(OUT, 'assets', 'ashenregalia')
M = 'ashenregalia'

def w(rel, obj):
    p = os.path.join(A, rel) if not rel.startswith('/') else rel
    os.makedirs(os.path.dirname(p), exist_ok=True)
    with open(p, 'w') as f: json.dump(obj, f, indent=2, ensure_ascii=False)

SURCOATS = ['knight', 'noble', 'sergeant', 'manatarms', 'squire']
MANTLES = ['knight', 'noble', 'grandmaster', 'sergeant']
COIFS = ['white', 'black']
DESIGNS = ['beauseant', 'cross', 'sun', 'ranger']

GUI_COAT = {"rotate": False, "rotation": {"x": -180, "y": -66, "z": 18}, "origin": {"x": 0.2, "y": 1.26, "z": 0.4}, "scale": 1.35}
GROUND = {"translation": {"x": 0.05, "y": 0.05, "z": 0}, "rotation": {"x": 0, "y": 0, "z": -87},
          "origin": {"x": 0.5, "y": 0.5, "z": 0.5299}, "scale": 2.19}
TPHAND = {"translation": {"x": -0.3, "y": -0.9, "z": -0.7}, "rotation": {"x": -71, "y": 180, "z": 83}, "scale": 0.55}
CREATIVE = {"general": ["*"], "items": ["*"], "clothing": ["*"]}

def wearable(code, groups, category, shape, textures, warmth, extra=None):
    o = {"code": code, "variantgroups": groups, "storageFlags": 128,
         "shape": {"base": shape}, "textures": textures,
         "behaviors": [{"name": "Wearable"}],
         "attributes": {"clothescategory": category, "wearableAttachment": True,
                        "wearableTexturePrefixCode": None, "warmth": warmth},
         "creativeinventory": CREATIVE, "renderAlphaTest": 0.25,
         "tpHandTransform": TPHAND, "guiTransform": GUI_COAT, "groundTransform": GROUND,
         "materialDensity": 400, "maxstacksize": 1}
    if extra: o["attributes"].update(extra)
    return o

def items():
    w('itemtypes/surcoat.json', wearable("surcoat", [{"code": "rank", "states": SURCOATS}], "upperbodyover",
        "game:entity/humanoid/seraph/clothing/upperbodyover/longsleeve-extended",
        {"seraph": {"base": "game:block/transparent"}, "uover": {"base": M + ":entity/surcoat/{rank}"}}, 1))
    w('itemtypes/robe.json', wearable("robe", [{"code": "office", "states": ["chaplain"]}], "upperbodyover",
        "game:entity/humanoid/seraph/clothing/upperbodyover/longsleeve-extended",
        {"seraph": {"base": "game:block/transparent"}, "uover": {"base": M + ":entity/robe/{office}"}}, 2))
    m = wearable("mantle", [{"code": "rank", "states": MANTLES}], "shoulder", M + ":entity/mantle",
        {"seraph": {"base": "game:block/transparent"}, "mantle": {"base": M + ":entity/mantle/{rank}"}}, 1.5,
        {"rainProtectionPerc": 0.3})
    m["guiTransform"] = {"rotate": False, "rotation": {"x": -178, "y": -65, "z": 10}, "origin": {"x": 0.4, "y": 1.2, "z": 0.5}, "scale": 1.3}
    w('itemtypes/mantle.json', m)
    c = wearable("coif", [{"code": "color", "states": COIFS}], "head",
        "game:entity/humanoid/seraph/clothing/head/embroidered-coif",
        {"seraph": {"base": "game:block/transparent"}, "hat": {"base": M + ":entity/coif/{color}"}}, 0.5,
        {"disableElements": ["Hair tile upper part", "ponytailhigh", "ponytaillow", "hair-uncovered", "sidehigh", "sidelow", "hoodshoulder", "hoodupperover"],
         "keepElements": ["hair-covered", "hoodtight"]})
    c["guiTransform"] = {"rotate": False, "rotation": {"x": 174, "y": -42, "z": 17}, "origin": {"x": 0.8, "y": 1.6, "z": 0.9}, "scale": 2.17}
    w('itemtypes/coif.json', c)
    HOOD = {"disableElements": ["ponytailhigh", "hair-uncovered", "sidehigh", "sidelow", "bangs"], "keepElements": ["hair-covered", "hoodtight"],
            "rainProtectionPerc": 0.8}
    k = wearable("rangercloak", [], "shoulder", "game:entity/humanoid/seraph/clothing/shoulder/cape-hood",
        {"seraph": {"base": "game:block/transparent"}, "shouldertexture": {"base": M + ":entity/ranger/cloak"}}, 1.5, HOOD)
    del k["variantgroups"]; k["creativeinventory"] = {"general": ["*"], "items": ["*"], "clothing": ["*"]}
    w('itemtypes/rangercloak.json', k)
    j = wearable("rangerjerkin", [], "upperbodyover", "game:entity/humanoid/seraph/clothing/upperbodyover/shortsleeve",
        {"seraph": {"base": "game:block/transparent"}, "uover": {"base": M + ":entity/ranger/jerkin"}}, 1.5)
    del j["variantgroups"]; w('itemtypes/rangerjerkin.json', j)
    q = wearable("quiver", [{"code": "corps", "states": ["ranger"]}], "waist", M + ":entity/quiver",
        {"seraph": {"base": "game:block/transparent"}, "quiver": {"base": M + ":entity/ranger/quiver"}}, 0)
    q["guiTransform"] = {"rotate": False, "rotation": {"x": -20, "y": 90, "z": 0}, "origin": {"x": 0.4, "y": 1.0, "z": 0.4}, "scale": 2.4}
    w('itemtypes/quiver.json', q)

ROT = {"*-north": 0, "*-east": 270, "*-south": 180, "*-west": 90}

def banner_textures(design, wall):
    t = {"symboltop": {"base": f"{M}:block/banner/{design}-top"},
         "symbolbot": {"base": f"{M}:block/banner/{design}-bottom"},
         "white": {"base": f"{M}:block/banner/plain-white"},
         "lead": {"base": "game:block/metal/plate/lead"},
         "aged": {"base": "game:block/wood/bark/aged"},
         "oak2": {"base": "game:block/wood/debarked/oak"}}
    accent = {"beauseant": ("red", "white", "black"), "cross": ("red", "white", "red"), "sun": ("black", "red", "black"), "ranger": ("green", "brown", "green")}[design]
    if wall:
        t["fringes"] = {"base": f"{M}:block/banner/plain-{accent[0]}"}
        t["red"] = {"base": f"{M}:block/banner/plain-red"}
    else:
        for i, a in enumerate(accent, 1): t[f"pennon{i}"] = {"base": f"{M}:block/banner/plain-{a}"}
    return t

def blocks():
    tb = {}
    for d in DESIGNS:
        tb[f"*-{d}-ground-*"] = banner_textures(d, False)
        tb[f"*-{d}-wall-*"] = banner_textures(d, True)
    o = {
        "code": "orderbanner",
        "variantgroups": [
            {"code": "design", "states": DESIGNS},
            {"code": "placement", "states": ["ground", "wall"]},
            {"code": "side", "loadFromProperties": "abstract/horizontalorientation"}],
        "behaviorsByType": {
            "*-ground-*": [{"name": "HorizontalOrientable", "properties": {"dropBlockFace": "north"}},
                           {"name": "Multiblock", "properties": {"sizex": 1, "sizey": 3, "sizez": 1, "cposition": {"x": 0, "y": 0, "z": 0}}}],
            "*-wall-*": [{"name": "HorizontalAttachable", "properties": {"handleDrops": True, "dropBlockFace": "north"}}]},
        "shapeByType": {
            "*-ground-*": {"base": "game:block/wood/banner/ground", "rotateYByType": ROT},
            "*-wall-*": {"base": "game:block/wood/banner/wall", "rotateYByType": ROT}},
        "texturesByType": tb,
        "drawtype": "json", "blockmaterial": "Cloth", "faceCullMode": "NeverCull",
        "lightAbsorption": 0, "replaceable": 90, "resistance": 1, "rainPermeable": True,
        "sidesolid": {"all": False}, "sideopaque": {"all": False}, "sideao": {"all": False}, "emitsideao": {"all": False},
        "creativeinventory": {"general": ["*-north"], "decorative": ["*-north"]},
        "collisionSelectionBoxByType": {
            "*-ground-*": {"x1": 0.375, "y1": 0, "z1": 0.375, "x2": 0.625, "y2": 1, "z2": 0.625},
            "*-wall-*": {"x1": 0, "y1": 0, "z1": 0, "x2": 1, "y2": 1, "z2": 0.0625, "rotateYByType": ROT}},
        "sounds": {"place": "game:block/cloth", "break": "game:block/cloth", "hit": "game:block/cloth"},
        "guiTransformByType": {
            "*-ground-*": {"rotation": {"x": -22, "y": 45, "z": 0}, "origin": {"x": 1, "y": 1.8, "z": 0.5}, "scale": 0.5},
            "*-wall-*": {"rotation": {"x": -22, "y": 25, "z": 0}, "origin": {"x": 0.5, "y": -0.3, "z": 0.5}, "scale": 0.75}},
        "materialDensity": 400,
    }
    w('blocktypes/orderbanner.json', o)

def ing(code, typ="item", qty=1, **kw):
    d = {"type": typ, "code": code, "quantity": qty}; d.update(kw); return d

def grid(pattern, ings, out, otype="item", qty=1):
    rows = pattern.split(',')
    return {"ingredientPattern": pattern, "ingredients": ings, "width": len(rows[0]), "height": len(rows),
            "output": {"type": otype, "code": out, "quantity": qty}}

def recipes():
    W, R, B, N, Y, G = (ing("game:cloth-" + c) for c in ("white", "red", "black", "brown", "yellow", "gray"))
    T = ing("game:flaxtwine"); S = ing("game:stick")
    r = [
        grid("WRW,WWW,_T_", {"W": W, "R": R, "T": T}, f"{M}:surcoat-knight"),
        grid("BRB,BBB,_T_", {"B": B, "R": R, "T": T}, f"{M}:surcoat-sergeant"),
        grid("NRN,NNN,_T_", {"N": N, "R": R, "T": T}, f"{M}:surcoat-manatarms"),
        grid("B_B,BBB,_T_", {"B": B, "T": T}, f"{M}:surcoat-squire"),
        grid("YKY", {"Y": Y, "K": ing(f"{M}:surcoat-knight")}, f"{M}:surcoat-noble"),
        grid("WWW,WRW,_T_", {"W": W, "R": R, "T": T}, f"{M}:mantle-knight"),
        grid("BBB,BRB,_T_", {"B": B, "R": R, "T": T}, f"{M}:mantle-sergeant"),
        grid("YKY", {"Y": Y, "K": ing(f"{M}:mantle-knight")}, f"{M}:mantle-noble"),
        grid("YKY,Y_Y", {"Y": Y, "K": ing(f"{M}:mantle-noble")}, f"{M}:mantle-grandmaster"),
        grid("BWB,BRB,BTB", {"B": B, "W": W, "R": R, "T": T}, f"{M}:robe-chaplain"),
        grid("WW,_T", {"W": W, "T": T}, f"{M}:coif-white"),
        grid("BB,_T", {"B": B, "T": T}, f"{M}:coif-black"),
        grid("EEE,ENE,_T_", {"E": ing("game:cloth-green"), "N": N, "T": T}, f"{M}:rangercloak"),
        grid("L_L,LLL,_T_", {"L": ing("game:leather-normal-plain"), "T": T}, f"{M}:rangerjerkin"),
        grid("LT,L_", {"L": ing("game:leather-normal-plain"), "T": T}, f"{M}:quiver-ranger"),
    ]
    w('recipes/grid/clothing.json', r)
    b = [
        grid("BS,WS,RS", {"B": B, "W": W, "R": R, "S": S}, f"{M}:orderbanner-beauseant-ground-north", "block"),
        grid("WS,RS,WS", {"W": W, "R": R, "S": S}, f"{M}:orderbanner-cross-ground-north", "block"),
        grid("BS,GS,RS", {"B": B, "G": G, "R": R, "S": S}, f"{M}:orderbanner-sun-ground-north", "block"),
        grid("_S_,BRW", {"B": B, "W": W, "R": R, "S": S}, f"{M}:orderbanner-beauseant-wall-north", "block"),
        grid("_S_,WRW", {"W": W, "R": R, "S": S}, f"{M}:orderbanner-cross-wall-north", "block"),
        grid("_S_,BGR", {"B": B, "G": G, "R": R, "S": S}, f"{M}:orderbanner-sun-wall-north", "block"),
        grid("ES,GS,ES", {"E": ing("game:cloth-green"), "G": G, "S": S}, f"{M}:orderbanner-ranger-ground-north", "block"),
        grid("_S_,EGE", {"E": ing("game:cloth-green"), "G": G, "S": S}, f"{M}:orderbanner-ranger-wall-north", "block"),
    ]
    w('recipes/grid/banners.json', b)

def lang():
    L = {
        "item-surcoat-knight": "Knight's surcoat of the Ashen Sun",
        "item-surcoat-noble": "Noble's surcoat of the Ashen Sun (gold hem)",
        "item-surcoat-sergeant": "Sergeant's black surcoat of the Ashen Sun",
        "item-surcoat-manatarms": "Man-at-arms' russet surcoat of the Ashen Sun",
        "item-surcoat-squire": "Squire's black tabard (no cross until knighted)",
        "item-mantle-knight": "White mantle of the Ashen Sun",
        "item-mantle-noble": "White mantle of the Ashen Sun, gold-hemmed",
        "item-mantle-grandmaster": "Grand Master's mantle of the Ashen Sun",
        "item-mantle-sergeant": "Black mantle of the Ashen Sun",
        "item-robe-chaplain": "Chaplain's black robe of the Ashen Sun",
        "item-coif-white": "White linen coif",
        "item-coif-black": "Black linen coif",
        "item-rangercloak": "Ranger's hooded cloak of the Ashen Sun",
        "item-rangerjerkin": "Ranger's leather jerkin",
        "item-quiver-ranger": "Ranger's back quiver (cosmetic, holds no arrows)",
        "block-orderbanner-ranger-ground-*": "Ranger pennon (Ashen Sun pierced by an arrow)",
        "block-orderbanner-ranger-wall-*": "Hanging Ranger banner",
        "block-orderbanner-beauseant-ground-*": "War standard of the Ashen Sun (black over white)",
        "block-orderbanner-cross-ground-*": "Cross gonfanon of the Ashen Sun",
        "block-orderbanner-sun-ground-*": "Ashen Sun standard",
        "block-orderbanner-beauseant-wall-*": "Hanging banner, black over white",
        "block-orderbanner-cross-wall-*": "Hanging banner, red cross on white",
        "block-orderbanner-sun-wall-*": "Hanging banner, Ashen Sun on black",
    }
    for k in list(L):
        if k.startswith('item-'): L['itemdesc-' + k[5:]] = "Livery of the Order of the Ashen Sun. Cosmetic only."
    w('lang/en.json', L)

def patches():
    """Adds NPC outfit codes to the villager accessory configs (used by holyorder knights). Groups untouched,
    so ordinary villagers never roll these."""
    ops = []
    for sex in ('male', 'female'):
        f = f"game:config/villageraccessories-{sex}.json"
        add = lambda code, val: ops.append({"op": "add", "path": "/variants/" + code, "value": val, "file": f})
        for r in SURCOATS:
            add(f"upperbodyover-{sex}-ashen-surcoat-{r}", {"base": f"entity/humanoid/villageraccessories/upperbodyover/{sex}/longsleeve-extended",
                "weight": 1, "overrideTextures": {"upperbodyover-upperbodyover": f"{M}:entity/surcoat/{r}"}})
        add(f"upperbodyover-{sex}-ashen-robe-chaplain", {"base": f"entity/humanoid/villageraccessories/upperbodyover/{sex}/longsleeve-extended",
            "weight": 1, "overrideTextures": {"upperbodyover-upperbodyover": f"{M}:entity/robe/chaplain"}})
        for r in MANTLES:
            add(f"neck-ashen-mantle-{r}", {"base": f"{M}:entity/mantle", "weight": 1,
                "overrideTextures": {"neck-mantle": f"{M}:entity/mantle/{r}"}})
        add(f"upperbodyover-{sex}-ashen-ranger-jerkin", {"base": f"entity/humanoid/villageraccessories/upperbodyover/{sex}/shortsleeve",
            "weight": 1, "overrideTextures": {"upperbodyover-upperbodyover": f"{M}:entity/ranger/jerkin"}})
        add("neck-ashen-ranger-cloak", {"base": "entity/humanoid/seraph/clothing/shoulder/cape-hood", "weight": 1,
            "disableElements": ["hair-base-Hair-Upper", "hair-base-Hair-Lower", "hair-base-Ponytail-Low"],
            "overrideTextures": {"neck-shouldertexture": f"{M}:entity/ranger/cloak", "neck-seraph": "game:block/transparent"}})
        add("waist-ashen-quiver-ranger", {"base": f"{M}:entity/quiver", "weight": 1,
            "overrideTextures": {"waist-quiver": f"{M}:entity/ranger/quiver"}})
        for c in COIFS:
            add(f"head-ashen-coif-{c}", {"base": "entity/humanoid/seraph/clothing/head/embroidered-coif", "weight": 1,
                "disableElements": ["hair-base-Hair-Upper", "hair-base-Hair-Lower", "hair-base-Ponytail-Low"],
                "overrideTextures": {"head-hat": f"{M}:entity/coif/{c}"}})
    w('patches/villageraccessories.json', ops)

def modinfo():
    w(os.path.join(OUT, 'modinfo.json'), {
        "type": "content", "modid": M, "name": "Regalia of the Ashen Sun",
        "version": "0.2.0", "side": "universal", "requiredOnClient": True, "requiredOnServer": True,
        "authors": ["Bill"],
        "description": "Templar-style uniforms, mantles, clergy robes, Ranger kit and banners for the Order of the Ashen Sun. Craftable from cloth and twine. Cosmetic only, no stats.",
        "dependencies": {"game": "1.22.0"}})

if __name__ == '__main__':
    items(); blocks(); recipes(); lang(); patches(); modinfo(); print('json ok')
