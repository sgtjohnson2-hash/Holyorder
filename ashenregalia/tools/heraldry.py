"""Roll of arms for the Order's noble houses, plus outlaw and rising banners. Textures + JSON for ashenregalia 0.3.0."""
import os, sys, json, random, zlib
import numpy as np
from PIL import Image
sys.path.insert(0, os.path.dirname(__file__))
import gen
from gen import Canvas, stamp, mkdir, wjson
from charges import bitmap, NAMES

OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser('~/ashenregalia')
A = os.path.join(OUT, 'assets', 'ashenregalia'); T = os.path.join(A, 'textures'); M = 'ashenregalia'

TINCT = {'Or': (214, 170, 58), 'Argent': (232, 230, 222), 'Gules': (168, 30, 34), 'Azure': (42, 74, 152),
         'Vert': (48, 112, 54), 'Sable': (36, 34, 32), 'Purpure': (112, 52, 122)}
CLOTH = {'Or': 'yellow', 'Argent': 'white', 'Gules': 'red', 'Azure': 'blue', 'Vert': 'green', 'Sable': 'black', 'Purpure': 'purple'}
METALS = ['Or', 'Argent']; COLOURS = ['Gules', 'Azure', 'Vert', 'Sable', 'Purpure']
ORD = {'': 'plain', ' between a chevron': 'chevron', ' on a bend': 'bend', ' within a bordure': 'bordure'}
CHARGES = list(NAMES)

def roll(n=36, seed=1187):
    """Each (field, tincture, ordinary) triple is used once, so every house gets a unique recipe."""
    rng = random.Random(seed)
    pairs = [(m, c) for m in METALS for c in COLOURS] + [(c, m) for c in COLOURS for m in METALS]
    triples = [(f, t, o) for f, t in pairs for o in ORD]
    banned = {('Argent', 'Gules', ''), ('Sable', 'Gules', '')}        # clash with the Order's own cross banner / sergeant surcoat recipes
    triples = [x for x in triples if x not in banned]
    rng.shuffle(triples)
    out = []
    for i in range(n):
        f, t, o = triples[i]
        ch = CHARGES[i % len(CHARGES)]
        blazon = f"{f}, {NAMES[ch]}{o} {t}"
        if blazon == "Sable, a sun in splendour Or": ch = 'tower'; blazon = f"{f}, {NAMES[ch]}{o} {t}"
        slug = f"{f}-{ch}-{ORD[o]}-{t}".lower()
        out.append({'code': slug, 'blazon': blazon, 'field': f, 'tincture': t, 'charge': ch, 'ordinary': ORD[o]})
    return out

def draw_charge(cv, name, cx, cy, col, scale=2, outline=None):
    bmp = bitmap(name)
    ys = [j for j, r in enumerate(bmp) if any(c in 'Xo' for c in r)]
    xs = [i for r in bmp for i, c in enumerate(r) if c in 'Xo']
    cx -= ((min(xs) + max(xs) + 1) / 2 - 8) * scale; cy -= ((min(ys) + max(ys) + 1) / 2 - 8) * scale
    on = {}
    for j, r in enumerate(bmp):
        for i, ch in enumerate(r):
            if ch in 'Xo':
                for dy in range(scale):
                    for dx in range(scale):
                        on[(int(cx - 8 * scale + i * scale + dx), int(cy - 8 * scale + j * scale + dy))] = ch
    if outline:
        for (x, y) in list(on):
            for ddx, ddy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                if (x + ddx, y + ddy) not in on: cv.px(x + ddx, y + ddy, outline)
    for (x, y), ch in on.items(): cv.px(x, y, col, 0.72 if ch == 'o' else 1.0)

def small_charge(cv, name, cx, cy, col):
    bmp = bitmap(name)
    for j in range(8):
        for i in range(8):
            n = sum(bmp[2 * j + a][2 * i + b] in 'Xo' for a in (0, 1) for b in (0, 1))
            if n >= 2: cv.px(cx - 4 + i, cy - 4 + j, col)

def house_banner(a):
    F, Tn = TINCT[a['field']], TINCT[a['tincture']]
    cv = Canvas(32, 64, zlib.crc32(a['code'].encode()) & 0xffff)
    cv.cloth(0, 0, 32, 64, F, seam=False)
    if a['ordinary'] == 'bordure':
        for y in range(64):
            for x in range(32):
                if x < 3 or x > 28 or y < 3: cv.px(x, y, Tn)
    elif a['ordinary'] == 'chevron':
        for y in range(64):
            for x in range(32):
                d = y - (36 + abs(x - 15.5) * 0.9)
                if 0 <= d < 5: cv.px(x, y, Tn)
    elif a['ordinary'] == 'bend':
        for y in range(64):
            for x in range(32):
                if abs(y - 2 * x) < 6: cv.px(x, y, Tn)
    out = F if a['ordinary'] == 'bend' else None
    cy = 22 if a['ordinary'] != 'chevron' else 20
    draw_charge(cv, a['charge'], 16, cy, Tn, scale=2 if a['ordinary'] != 'bordure' else 2, outline=out)
    for y in range(57, 64):
        for x in range(32): cv.px(x, y, Tn, 0.92)
    im = cv.img(); return im.crop((0, 0, 32, 32)), im.crop((0, 32, 32, 64))

def group_banner(kind):
    cv = Canvas(32, 64, 77)
    if kind == 'outlaws':
        cv.cloth(0, 0, 32, 64, TINCT['Sable'], seam=False)
        draw_charge(cv, 'brokenchain', 16, 24, TINCT['Argent'])
        for x in range(32):                                  # ragged, torn hem
            cut = 54 + int(5 * abs(np.sin(x * 1.7))) + (x % 3)
            for y in range(cut, 64): cv.a[y, x] = 0
    else:   # rising serfs: russet with crossed flails
        cv.cloth(0, 0, 32, 64, gen.BROWN, seam=False)
        draw_charge(cv, 'flail', 16, 24, TINCT['Or'])
        for y in range(57, 64):
            for x in range(32): cv.px(x, y, gen.LEATHER)
    im = cv.img(); return im.crop((0, 0, 32, 32)), im.crop((0, 32, 32, 64))

def house_tabard(a):
    F, Tn = TINCT[a['field']], TINCT[a['tincture']]
    cv = gen.gown(F, cross=None, length=0.4, trim=Tn, collar=Tn, seed=zlib.crc32(a['code'].encode()) & 0xffff)
    if a['ordinary'] == 'bordure':
        for x in range(12, 24): cv.px(x, 11, Tn); cv.px(x, 20, Tn)
        for y in range(11, 21): cv.px(12, y, Tn); cv.px(23, y, Tn)
    elif a['ordinary'] == 'chevron':
        for x in range(12, 24):
            y = 26 + int(abs(x - 17.5) * 0.6)
            cv.px(x, y, Tn); cv.px(x, y + 1, Tn)                # chevron on the lower torso (y 21..31)
    elif a['ordinary'] == 'bend':
        for x in range(12, 24):
            for y in range(21, 31):
                if abs((y - 21) - (x - 12)) < 2: cv.px(x, y, Tn)
    small_charge(cv, a['charge'], 18, 16, Tn); small_charge(cv, a['charge'], 40, 16, Tn)
    return cv

def build():
    arms = roll()
    for a in arms:
        top, bot = house_banner(a)
        mkdir(f'{T}/block/heraldry'); top.save(f"{T}/block/heraldry/{a['code']}-top.png"); bot.save(f"{T}/block/heraldry/{a['code']}-bottom.png")
        house_tabard(a).save(f"{T}/entity/tabard/{a['code']}.png") if os.path.isdir(f'{T}/entity/tabard') else (mkdir(f'{T}/entity/tabard'), house_tabard(a).save(f"{T}/entity/tabard/{a['code']}.png"))
    for g in ('outlaws', 'rising'):
        top, bot = group_banner(g); top.save(f'{T}/block/heraldry/{g}-top.png'); bot.save(f'{T}/block/heraldry/{g}-bottom.png')
    for k, col in TINCT.items():
        gen.field(col, 13).save(f'{T}/block/heraldry/plain-{k.lower()}.png')
    gen.field(gen.BROWN, 13).save(f'{T}/block/heraldry/plain-russet.png')
    wjson(os.path.join(A, 'config/arms-roll.json'), arms)
    return arms

ROT = {"*-north": 0, "*-east": 270, "*-south": 180, "*-west": 90}

def write_json(arms):
    designs = [a['code'] for a in arms] + ['outlaws', 'rising']
    acc = {a['code']: (a['tincture'].lower(), a['field'].lower(), a['tincture'].lower()) for a in arms}
    acc['outlaws'] = ('sable', 'argent', 'sable'); acc['rising'] = ('russet', 'or', 'russet')
    tb = {}
    for d in designs:
        base = {"symboltop": {"base": f"{M}:block/heraldry/{d}-top"}, "symbolbot": {"base": f"{M}:block/heraldry/{d}-bottom"},
                "white": {"base": f"{M}:block/banner/plain-white"}, "red": {"base": f"{M}:block/banner/plain-red"},
                "lead": {"base": "game:block/metal/plate/lead"}, "aged": {"base": "game:block/wood/bark/aged"},
                "oak2": {"base": "game:block/wood/debarked/oak"}}
        g = dict(base); w = dict(base)
        for i, c in enumerate(acc[d], 1): g[f"pennon{i}"] = {"base": f"{M}:block/heraldry/plain-{c}"}
        w["fringes"] = {"base": f"{M}:block/heraldry/plain-{acc[d][0]}"}
        tb[f"*-{d}-ground-*"] = g; tb[f"*-{d}-wall-*"] = w
    o = json.load(open(os.path.join(A, 'blocktypes/orderbanner.json')))
    o["code"] = "housebanner"
    o["variantgroups"][0] = {"code": "arms", "states": designs}
    o["texturesByType"] = tb
    wjson(os.path.join(A, 'blocktypes/housebanner.json'), o)
    # tabards
    t = json.load(open(os.path.join(A, 'itemtypes/surcoat.json')))
    t["code"] = "housetabard"; t["variantgroups"] = [{"code": "arms", "states": [a['code'] for a in arms]}]
    t["textures"]["uover"] = {"base": f"{M}:entity/tabard/{{arms}}"}
    wjson(os.path.join(A, 'itemtypes/housetabard.json'), t)
    # recipes: colours + layout encode the house uniquely (see roll())
    ci = lambda tin: {"type": "item", "code": f"game:cloth-{CLOTH[tin]}", "quantity": 1}
    S = {"type": "item", "code": "game:stick", "quantity": 1}; X = {"type": "item", "code": "game:flaxtwine", "quantity": 1}
    PG = {'plain': "FS,TS,FS", 'chevron': "TS,FS,FS", 'bend': "FS,FS,TS", 'bordure': "T_S,F_S,T_S"}
    PW = {'plain': "_S_,FTF", 'chevron': "_S_,TFF", 'bend': "_S_,FFT", 'bordure': "_S_,T_T,_F_"}
    PT = {'plain': "FTF,FFF,_X_", 'chevron': "F_F,TFT,_X_", 'bend': "FFT,FFF,_X_", 'bordure': "TFT,TFT,_X_"}
    def g(p, ing, out, typ):
        rows = p.split(',')
        return {"ingredientPattern": p, "ingredients": {k: v for k, v in ing.items() if k in p}, "width": len(rows[0]), "height": len(rows),
                "output": {"type": typ, "code": out, "quantity": 1}}
    rec = []
    for a in arms:
        ing = {"F": ci(a['field']), "T": ci(a['tincture']), "S": S, "X": X}
        rec.append(g(PG[a['ordinary']], ing, f"{M}:housebanner-{a['code']}-ground-north", "block"))
        rec.append(g(PW[a['ordinary']], ing, f"{M}:housebanner-{a['code']}-wall-north", "block"))
        rec.append(g(PT[a['ordinary']], ing, f"{M}:housetabard-{a['code']}", "item"))
    B = ci('Sable'); W = ci('Argent'); N = {"type": "item", "code": "game:cloth-brown", "quantity": 1}; Y = ci('Or')
    rec += [g("B_S,W_S", {"B": B, "W": W, "S": S}, f"{M}:housebanner-outlaws-ground-north", "block"),
            g("_S_,B_W", {"B": B, "W": W, "S": S}, f"{M}:housebanner-outlaws-wall-north", "block"),
            g("N_S,Y_S", {"N": N, "Y": Y, "S": S}, f"{M}:housebanner-rising-ground-north", "block"),
            g("_S_,N_Y", {"N": N, "Y": Y, "S": S}, f"{M}:housebanner-rising-wall-north", "block")]
    wjson(os.path.join(A, 'recipes/grid/heraldry.json'), rec)
    # lang
    p = os.path.join(A, 'lang/en.json'); L = json.load(open(p))
    for a in arms:
        L[f"block-housebanner-{a['code']}-ground-*"] = f"House standard: {a['blazon']}"
        L[f"block-housebanner-{a['code']}-wall-*"] = f"House banner: {a['blazon']}"
        L[f"item-housetabard-{a['code']}"] = f"House tabard: {a['blazon']}"
    L["block-housebanner-outlaws-ground-*"] = "Outlaw standard (a broken chain on black)"
    L["block-housebanner-outlaws-wall-*"] = "Outlaw banner (a broken chain on black)"
    L["block-housebanner-rising-ground-*"] = "Standard of the risen serfs (crossed flails on russet)"
    L["block-housebanner-rising-wall-*"] = "Banner of the risen serfs"
    json.dump(L, open(p, 'w'), indent=2, ensure_ascii=False)
    # NPC outfit codes for tabards
    pp = os.path.join(A, 'patches/villageraccessories.json'); ops = json.load(open(pp))
    ops = [op for op in ops if '-house-' not in op['path']]
    for sex in ('male', 'female'):
        for a in arms:
            ops.append({"op": "add", "file": f"game:config/villageraccessories-{sex}.json",
                        "path": f"/variants/upperbodyover-{sex}-ashen-house-{a['code']}",
                        "value": {"base": f"entity/humanoid/villageraccessories/upperbodyover/{sex}/longsleeve-extended", "weight": 1,
                                  "overrideTextures": {"upperbodyover-upperbodyover": f"{M}:entity/tabard/{a['code']}"}}})
    json.dump(ops, open(pp, 'w'), indent=2)
    mi = os.path.join(OUT, 'modinfo.json'); m = json.load(open(mi)); m['version'] = '0.3.0'
    m['description'] = "Templar-style uniforms, mantles, clergy robes, Ranger kit, banners, and heraldry for 36 noble houses plus outlaw and rising banners. Craftable from cloth, leather and twine. Cosmetic only, no stats."
    json.dump(m, open(mi, 'w'), indent=2)

if __name__ == '__main__':
    arms = build(); write_json(arms); print(len(arms), 'houses ok')
