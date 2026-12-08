"""ashenregalia 0.4.0: Mages Guild sigils, robes and cowls; ork clan war-hides (Wyrmbond)."""
import os, sys, json, zlib, math
import numpy as np
sys.path.insert(0, os.path.dirname(__file__))
import gen, heraldry
from gen import Canvas, mkdir, wjson
from heraldry import draw_charge, small_charge

OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser('~/ashenregalia')
A = os.path.join(OUT, 'assets', 'ashenregalia'); T = os.path.join(A, 'textures'); M = 'ashenregalia'
SILVER = (205, 208, 214); CRIMSON = (150, 18, 30)
MAGE = {  # code: (body, trim, glyph, glyph colour)
    'council': ((58, 46, 108), SILVER, 'eyestar', SILVER),
    'light':   ((38, 62, 128), SILVER, 'lantern', (236, 214, 120)),
    'shadow':  ((30, 26, 32), CRIMSON, 'thorn', CRIMSON),
}
TRIBE1 = {'blood': (140, 18, 18), 'skull': (236, 234, 224), 'black': (24, 22, 20), 'iron': (112, 118, 124), 'rot': (96, 122, 40),
          'bone': (206, 186, 140), 'red': (204, 64, 30), 'broken': (92, 70, 112), 'gut': (122, 66, 48), 'ash': (150, 146, 140)}
TRIBE2 = {'fang': 'fang', 'tusk': 'tusk', 'maw': 'maw', 'hand': 'hand', 'eye': 'oeye', 'axe': 'axe', 'jaw': 'jaw',
          'claw': 'claw', 'skin': 'skin', 'teeth': 'teeth'}
HIDE = (150, 112, 72)

def mage_banner(k):
    body, trim, glyph, gc = MAGE[k]
    cv = Canvas(32, 64, 41)
    cv.cloth(0, 0, 32, 64, body, seam=False)
    for y in range(64):
        for x in range(32):
            if x in (2, 29) and y > 2: cv.px(x, y, trim)
    draw_charge(cv, glyph, 16, 24, gc)
    for i in range(7):                                       # pointed hem
        for y in range(54, 64):
            for x in range(32):
                if y - 54 > 9 - abs((x % 8) - 4) * 2.2: cv.a[y, x] = 0
    im = cv.img(); return im.crop((0, 0, 32, 32)), im.crop((0, 32, 32, 64))

def mage_robe(k):
    body, trim, glyph, gc = MAGE[k]
    cv = gen.gown(body, cross=None, sleeves=True, length=0.95, trim=trim, collar=trim, seed=zlib.crc32(k.encode()) & 0xffff)
    small_charge(cv, glyph, 18, 16, gc)
    return cv

def mage_cowl(k):
    body, trim, glyph, gc = MAGE[k]
    cv = gen.recolor(gen.PACK + 'tex/seraphclothes/shoulder/miner.png', body)
    x0, y0, x1, y1 = gen.find_face(gen.jload(gen.PACK + 'shp/seraph/clothing/shoulder/cape-hood.json'), 'UpperTorso', 'east')
    small_charge(cv, glyph, int((x0 + x1) / 2), int((y0 + y1) / 2), gc)
    return cv

def ork_banner(colour, word):
    col = TRIBE1[colour] if colour else None
    cv = Canvas(32, 64, zlib.crc32(f'{colour}{word}'.encode()) & 0xffff)
    cv.cloth(0, 0, 32, 64, HIDE, seam=False)
    for y in range(64):                                     # stitched seam and dark scorch blotches
        for x in range(32):
            if (x - 8) ** 2 / 30 + (y - 48) ** 2 / 50 < 1 and cv.noise[y, x] > 0.2: cv.px(x, y, HIDE, 0.75)
        if y % 3 == 0: cv.px(15, y, (70, 50, 30))
    if col:
        for x in range(32):                                  # war-paint stripes
            for y in (4, 5, 44, 45):
                if cv.noise[y, x] > -0.6: cv.px(x, y, col)
        draw_charge(cv, TRIBE2[word], 16, 24, col, outline=(30, 22, 16))
    for x in range(32):                                      # ragged edge
        cut = 52 + int(6 * abs(math.sin(x * 2.3 + 1))) + (x * 7 % 4)
        for y in range(cut, 64): cv.a[y, x] = 0
    im = cv.img(); return im.crop((0, 0, 32, 32)), im.crop((0, 32, 32, 64))

def build():
    mkdir(f'{T}/block/guild'); mkdir(f'{T}/entity/mage'); mkdir(f'{T}/block/ork')
    for k in MAGE:
        t, b = mage_banner(k); t.save(f'{T}/block/guild/{k}-top.png'); b.save(f'{T}/block/guild/{k}-bottom.png')
        mage_robe(k).save(f'{T}/entity/mage/robe-{k}.png'); mage_cowl(k).save(f'{T}/entity/mage/cowl-{k}.png')
        gen.field(MAGE[k][0], 13).save(f'{T}/block/guild/plain-{k}.png')
    gen.field(SILVER, 13).save(f'{T}/block/guild/plain-silver.png')
    clans = ['blank'] + [a + b for a in TRIBE1 for b in TRIBE2]
    t, b = ork_banner(None, None); t.save(f'{T}/block/ork/blank-top.png'); b.save(f'{T}/block/ork/blank-bottom.png')
    for a in TRIBE1:
        for w in TRIBE2:
            t, b = ork_banner(a, w); t.save(f'{T}/block/ork/{a}{w}-top.png'); b.save(f'{T}/block/ork/{a}{w}-bottom.png')
        gen.field(TRIBE1[a], 13).save(f'{T}/block/ork/paint-{a}.png')
    gen.field(HIDE, 13).save(f'{T}/block/ork/plain-hide.png')
    gen.field((222, 212, 186), 13).save(f'{T}/block/ork/plain-bone.png')
    return clans

def banner_block(code, designs, texfn):
    o = json.load(open(os.path.join(A, 'blocktypes/orderbanner.json')))
    o["code"] = code; o["variantgroups"][0] = {"code": "design", "states": designs}
    o["texturesByType"] = {}
    for d in designs:
        for pl in ('ground', 'wall'): o["texturesByType"][f"*-{d}-{pl}-*"] = texfn(d, pl)
    return o

def common(d, folder, top):
    return {"symboltop": {"base": f"{M}:block/{folder}/{top}-top"}, "symbolbot": {"base": f"{M}:block/{folder}/{top}-bottom"},
            "lead": {"base": "game:block/metal/plate/lead"}, "aged": {"base": "game:block/wood/bark/aged"},
            "oak2": {"base": "game:block/wood/debarked/oak"}}

def write_json(clans):
    def mt(d, pl):
        t = common(d, 'guild', d); body = f"{M}:block/guild/plain-{d}"; s = f"{M}:block/guild/plain-silver"
        t.update({"white": {"base": s}, "red": {"base": body}, "fringes": {"base": s}})
        for i, c in enumerate((s, body, s), 1): t[f"pennon{i}"] = {"base": c}
        return t
    wjson(os.path.join(A, 'blocktypes/guildbanner.json'), banner_block("guildbanner", list(MAGE), mt))
    def ot(d, pl):
        t = common(d, 'ork', d); hide = f"{M}:block/ork/plain-hide"; bone = f"{M}:block/ork/plain-bone"
        paint = f"{M}:block/ork/paint-{next((a for a in TRIBE1 if d.startswith(a)), 'blood')}" if d != 'blank' else hide
        t.update({"white": {"base": bone}, "red": {"base": paint}, "fringes": {"base": hide}, "oak2": {"base": bone}})
        for i, c in enumerate((paint, hide, bone), 1): t[f"pennon{i}"] = {"base": c}
        return t
    ob = banner_block("orkbanner", clans, ot); ob["blockmaterial"] = "Cloth"
    ob["creativeinventory"] = {"general": ["*-north"], "decorative": ["*-north"]}
    wjson(os.path.join(A, 'blocktypes/orkbanner.json'), ob)
    # mage clothing
    r = json.load(open(os.path.join(A, 'itemtypes/robe.json')))
    r["code"] = "magerobe"; r["variantgroups"] = [{"code": "circle", "states": list(MAGE)}]
    r["textures"]["uover"] = {"base": f"{M}:entity/mage/robe-{{circle}}"}
    wjson(os.path.join(A, 'itemtypes/magerobe.json'), r)
    c = json.load(open(os.path.join(A, 'itemtypes/rangercloak.json')))
    c["code"] = "magecowl"; c["variantgroups"] = [{"code": "circle", "states": list(MAGE)}]
    c["textures"]["shouldertexture"] = {"base": f"{M}:entity/mage/cowl-{{circle}}"}
    wjson(os.path.join(A, 'itemtypes/magecowl.json'), c)
    # recipes
    cl = lambda c: {"type": "item", "code": f"game:cloth-{c}", "quantity": 1}
    S = {"type": "item", "code": "game:stick", "quantity": 1}; X = {"type": "item", "code": "game:flaxtwine", "quantity": 1}
    Bn = {"type": "item", "code": "game:bone", "quantity": 1}
    Hd = {"type": "item", "code": "game:leather-normal-plain", "quantity": 1}
    cloth = {'council': ('purple', 'white'), 'light': ('blue', 'white'), 'shadow': ('black', 'red')}
    def g(p, ing, out, typ):
        rows = p.split(','); return {"ingredientPattern": p, "ingredients": {k: v for k, v in ing.items() if k in p},
                                     "width": len(rows[0]), "height": len(rows), "output": {"type": typ, "code": out, "quantity": 1}}
    rec = []
    for k, (b, t) in cloth.items():
        ing = {"B": cl(b), "T": cl(t), "S": S, "X": X}
        rec += [g("BT_,BTS,B_S", ing, f"{M}:guildbanner-{k}-ground-north", "block"),  # unique 3x3 layouts
                g("S__,BTB", ing, f"{M}:guildbanner-{k}-wall-north", "block"),
                g("BTB,BBB,BXB", ing, f"{M}:magerobe-{k}", "item"),
                g("BBB,BTB,X__", ing, f"{M}:magecowl-{k}", "item")]
    rec += [g("HB,HB,_B", {"H": Hd, "B": Bn}, f"{M}:orkbanner-blank-ground-north", "block"),
            g("B_,H_", {"H": Hd, "B": Bn}, f"{M}:orkbanner-blank-wall-north", "block")]
    wjson(os.path.join(A, 'recipes/grid/guilds.json'), rec)
    # lang
    p = os.path.join(A, 'lang/en.json'); L = json.load(open(p))
    nice = {'council': 'the Council', 'light': 'the Lantern (light) circle', 'shadow': 'the Thorn (shadow) circle'}
    for k in MAGE:
        L[f"block-guildbanner-{k}-ground-*"] = f"Guild standard of {nice[k]}"
        L[f"block-guildbanner-{k}-wall-*"] = f"Guild hanging of {nice[k]}"
        L[f"item-magerobe-{k}"] = f"Mage's robe of {nice[k]}"
        L[f"item-magecowl-{k}"] = f"Mage's cowl of {nice[k]}"
    for d in clans:
        nm = "Blank ork war-hide" if d == 'blank' else f"{d.title()} clan war-hide"
        L[f"block-orkbanner-{d}-ground-*"] = nm + " (pole)"; L[f"block-orkbanner-{d}-wall-*"] = nm
    json.dump(L, open(p, 'w'), indent=2, ensure_ascii=False)
    # NPC outfits for mages
    pp = os.path.join(A, 'patches/villageraccessories.json'); ops = json.load(open(pp))
    ops = [op for op in ops if '-mage-' not in op['path']]
    for sex in ('male', 'female'):
        f = f"game:config/villageraccessories-{sex}.json"
        for k in MAGE:
            ops.append({"op": "add", "file": f, "path": f"/variants/upperbodyover-{sex}-ashen-mage-robe-{k}",
                        "value": {"base": f"entity/humanoid/villageraccessories/upperbodyover/{sex}/longsleeve-extended", "weight": 1,
                                  "overrideTextures": {"upperbodyover-upperbodyover": f"{M}:entity/mage/robe-{k}"}}})
            ops.append({"op": "add", "file": f, "path": f"/variants/neck-ashen-mage-cowl-{k}",
                        "value": {"base": "entity/humanoid/seraph/clothing/shoulder/cape-hood", "weight": 1,
                                  "disableElements": ["hair-base-Hair-Upper", "hair-base-Hair-Lower", "hair-base-Ponytail-Low"],
                                  "overrideTextures": {"neck-shouldertexture": f"{M}:entity/mage/cowl-{k}", "neck-seraph": "game:block/transparent"}}})
    json.dump(ops, open(pp, 'w'), indent=2)
    mi = os.path.join(OUT, 'modinfo.json'); m = json.load(open(mi)); m['version'] = '0.4.0'
    m['description'] = "Templar-style uniforms, Ranger kit, heraldry for 36 noble houses, outlaw and rising banners, Mages Guild sigils and robes, and ork clan war-hides. Craftable from cloth, leather, bone and twine. Cosmetic only, no stats."
    json.dump(m, open(mi, 'w'), indent=2)

if __name__ == '__main__':
    clans = build(); write_json(clans); print('guilds ok', len(clans))
