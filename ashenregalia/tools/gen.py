"""Generates the Regalia of the Ashen Sun mod (textures, shapes, JSON) into OUT."""
import json, json5, os, random, sys, math
import numpy as np
from PIL import Image

PACK = os.path.expanduser('~/vs/pack/')
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser('~/ashenregalia')
A = os.path.join(OUT, 'assets', 'ashenregalia')
MODID = 'ashenregalia'

# ---------------------------------------------------------------- palette
WHITE = (228, 222, 206)
RED = (158, 24, 28)
BLACK = (40, 37, 35)
BROWN = (88, 63, 42)
GREY = (96, 93, 90)
GOLD = (204, 162, 60)
ASH = (150, 146, 140)
CORD = (110, 80, 50)

def jload(p): return json5.load(open(p))
def mkdir(p): os.makedirs(p, exist_ok=True); return p
def wjson(path, obj):
    mkdir(os.path.dirname(path))
    with open(path, 'w') as f: json.dump(obj, f, indent=2, ensure_ascii=False)

# ---------------------------------------------------------------- cloth painting
class Canvas:
    def __init__(self, w, h, seed=1):
        self.a = np.zeros((h, w, 4), np.float32)
        self.rng = np.random.default_rng(seed)
        self.noise = self.rng.uniform(-1, 1, (h, w))
    def cloth(self, x0, y0, x1, y1, col, seam=True, weave=True):
        x0, y0, x1, y1 = [int(round(v)) for v in (x0, y0, x1, y1)]
        if x1 <= x0 or y1 <= y0: return
        c = np.array(col, np.float32)
        for y in range(y0, y1):
            for x in range(x0, x1):
                if not (0 <= x < self.a.shape[1] and 0 <= y < self.a.shape[0]): continue
                f = 1 + 0.045 * self.noise[y, x]
                if weave: f *= 0.985 if (x + y) % 2 else 1.012
                if seam and (y == y1 - 1): f *= 0.86
                elif seam and (x == x0 or x == x1 - 1 or y == y0): f *= 0.94
                self.a[y, x, :3] = np.clip(c * f, 0, 255); self.a[y, x, 3] = 255
    def px(self, x, y, col, shade=1.0):
        x, y = int(x), int(y)
        if 0 <= x < self.a.shape[1] and 0 <= y < self.a.shape[0]:
            f = shade * (1 + 0.03 * self.noise[y, x])
            self.a[y, x, :3] = np.clip(np.array(col) * f, 0, 255); self.a[y, x, 3] = 255
    def clear(self, x0, y0, x1, y1):
        self.a[int(y0):int(y1), int(x0):int(x1)] = 0
    def save(self, path):
        mkdir(os.path.dirname(path)); Image.fromarray(self.a.astype(np.uint8), 'RGBA').save(path)
    def img(self): return Image.fromarray(self.a.astype(np.uint8), 'RGBA')

# Cross pattee bitmaps
CROSS10 = ["..XXXXXX..",
           "...XXXX...",
           "X...XX...X",
           "XX..XX..XX",
           "XXXXXXXXXX",
           "XXXXXXXXXX",
           "XX..XX..XX",
           "X...XX...X",
           "...XXXX...",
           "..XXXXXX.."]
CROSS5 = [".XXX.",
          "X.X.X",
          "XXXXX",
          "X.X.X",
          ".XXX."]

def stamp(cv, bmp, cx, cy, col, outline=None, center=None):
    """Draws bitmap centred on (cx, cy) in pixels. outline: colour of a 1px ring around it."""
    h, w = len(bmp), len(bmp[0])
    x0, y0 = int(round(cx - w / 2)), int(round(cy - h / 2))
    on = {(x0 + i, y0 + j) for j, r in enumerate(bmp) for i, ch in enumerate(r) if ch == 'X'}
    if outline:
        ring = {(x + dx, y + dy) for x, y in on for dx in (-1, 0, 1) for dy in (-1, 0, 1)} - on
        for x, y in ring: cv.px(x, y, outline)
    for x, y in on:
        edge = any((x + dx, y + dy) not in on for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)))
        cv.px(x, y, col, 0.88 if edge else 1.0)
    if center:
        for dx, dy in ((0, 0), (-1, 0), (0, -1), (-1, -1)):
            cv.px(x0 + w // 2 + dx, y0 + h // 2 + dy, center)

def faces_of(shape):
    """Yields (topElem, stepParent, elemName, faceName, uv, rot) for all faces, recursing children."""
    out = []
    def walk(e, top, sp):
        for fn, f in (e.get('faces') or {}).items():
            if f.get('enabled') is False or 'uv' not in f: continue
            out.append((top, sp, e['name'], fn, f['uv'], f.get('rotation', 0)))
        for c in e.get('children', []) or []: walk(c, top, sp)
    for e in shape['elements']: walk(e, e['name'], e.get('stepParentName') or '')
    return out

def rect(uv, s=2):
    u1, v1, u2, v2 = uv
    return min(u1, u2) * s, min(v1, v2) * s, max(u1, u2) * s, max(v1, v2) * s

# ---------------------------------------------------------------- surcoat / robe textures
GOWN_SHAPES = [PACK + 'shp/seraph/clothing/upperbodyover/longsleeve-extended.json',
               PACK + 'vshp/villageraccessories/upperbodyover/male/longsleeve-extended.json',
               PACK + 'vshp/villageraccessories/upperbodyover/female/longsleeve-extended.json']

def gown(base, cross=RED, sleeves=False, length=0.55, trim=None, collar=None, seed=3, lining=None):
    cv = Canvas(56, 128, seed)
    fl = []
    for p in GOWN_SHAPES: fl += faces_of(jload(p))
    seen = set()
    for top, sp, name, fn, uv, rot in fl:
        key = (tuple(uv), fn, sp)
        if key in seen: continue
        seen.add(key)
        x0, y0, x1, y1 = rect(uv)
        if name == 'Blackout': cv.cloth(x0, y0, x1, y1, tuple(c * 0.35 for c in base), seam=False); continue
        if 'Arm' in sp and not sleeves: continue
        col = base
        if sp == 'Neck' and collar: col = collar
        if sp.startswith('LowerFoot') and fn != 'up' and length < 1:
            cut = int(y0 + max(2, round((y1 - y0) * length)))
            cv.cloth(x0, y0, x1, cut, col)
            if trim:
                for x in range(int(x0), int(x1)): cv.px(x, cut - 1, trim)
            continue
        cv.cloth(x0, y0, x1, y1, col)
        if trim and sp.startswith('LowerFoot') and fn != 'up':
            for x in range(int(x0), int(x1)): cv.px(x, int(y1) - 1, trim)
        if trim and sp == 'Neck':
            for x in range(int(x0), int(x1)): cv.px(x, int(y1) - 1, trim)
    if sleeves and trim:  # cuffs
        for top, sp, name, fn, uv, rot in fl:
            if sp.startswith('LowerArm') and fn not in ('up', 'down'):
                x0, y0, x1, y1 = rect(uv)
                for x in range(int(x0), int(x1)): cv.px(x, int(y1) - 1, trim)
    if cross:
        # chest: UpperTorso west face uv [6,5.5,12,10.5] -> px (12,11)-(24,21); back: east [17,5.5,23,10.5]
        stamp(cv, CROSS10, 18, 16, cross)
        stamp(cv, CROSS10, 40, 16, cross)
    return cv

# ---------------------------------------------------------------- mantle shape (own)
def mantle_shape():
    """Long open-fronted mantle: yoke, back panels that follow torso and legs, shoulder caps, clasp."""
    E = []
    def box(name, parent, frm, to, faces=('north', 'east', 'south', 'west', 'up', 'down'), rot=None, origin=None):
        e = {'name': name, 'from': frm, 'to': to, 'faces': {f: {} for f in faces}}
        if parent: e['stepParentName'] = parent
        if rot: e.update(rot)
        e['rotationOrigin'] = origin or frm
        E.append(e); return e
    # Seraph UpperTorso local: x 0..5 (front -x / back +x), y 0..5, z 0..6.2
    box('MantleYoke', 'UpperTorso', [-0.4, 4.55, -0.45], [5.6, 5.45, 6.65])
    box('MantleBack', 'UpperTorso', [5.1, -0.4, -0.5], [5.6, 4.55, 6.7])
    box('MantleCollarBack', 'UpperTorso', [4.2, 5.45, 0.9], [5.6, 6.6, 5.3], ('east', 'north', 'south', 'up', 'west'))
    box('MantleClasp', 'UpperTorso', [-0.6, 4.2, 2.6], [-0.2, 4.9, 3.6], ('west', 'north', 'south', 'up', 'down'))
    box('MantleLower', 'LowerTorso', [5.15, -0.6, -0.55], [5.65, 5.0, 6.55], rot={'rotationZ': -2}, origin=[5.15, 5.0, 3])
    for s, z0, z1 in (('L', -0.15, 3.65), ('R', -0.45, 3.35)):
        box('MantleThigh' + s, 'UpperFoot' + s, [4.75, -0.3, z0], [5.25, 9.2, z1])
        box('MantleShin' + s, 'LowerFoot' + s, [4.65, 1.6, z0 - 0.1], [5.15, 10.3, z1 + 0.1])
    box('MantleShoulderR', 'UpperArmR', [-0.35, 4.3, -0.4], [3.4, 7.4, 2.4])
    box('MantleShoulderL', 'UpperArmL', [-0.35, 4.3, -0.4], [3.4, 7.4, 2.4])
    # UV packing (units, 0.5 grid); texture 32 x 48 units, png 64 x 96
    TW, TH = 32, 48
    x = y = rowh = 0
    q = lambda v: math.ceil(v * 2 - 1e-6) / 2
    for e in E:
        sx, sy, sz = [t - f for f, t in zip(e['from'], e['to'])]
        dims = {'north': (sx, sy), 'south': (sx, sy), 'east': (sz, sy), 'west': (sz, sy), 'up': (sx, sz), 'down': (sx, sz)}
        for fn in list(e['faces']):
            w, h = q(dims[fn][0]), q(dims[fn][1])
            if x + w > TW: x, y, rowh = 0, y + rowh, 0
            e['faces'][fn] = {'texture': '#mantle', 'uv': [x, y, x + w, y + h]}
            x += w; rowh = max(rowh, h)
    assert y + rowh <= TH, (y, rowh)
    return {'textureWidth': TW, 'textureHeight': TH, 'textureSizes': {'mantle': [TW, TH]},
            'textures': {'mantle': MODID + ':entity/mantle/knight'}, 'elements': E}

def mantle_tex(shape, base, cross=RED, trim=None, big=None, seed=5):
    cv = Canvas(64, 96, seed)
    lining = tuple(c * 0.8 for c in base)
    for top, sp, name, fn, uv, rot in faces_of(shape):
        x0, y0, x1, y1 = rect(uv)
        inner = (fn == 'west' and name.startswith(('MantleBack', 'MantleLower', 'MantleThigh', 'MantleShin'))) or \
                (fn == 'down' and name.startswith('MantleShoulder'))
        col = lining if inner else base
        if name == 'MantleClasp': col = GOLD if trim else CORD
        cv.cloth(x0, y0, x1, y1, col)
        if trim and not inner and name != 'MantleClasp':
            if name.startswith('MantleShin') and fn != 'up':
                for xx in range(int(x0), int(x1)): cv.px(xx, int(y1) - 1, trim)
            if fn in ('north', 'south') and name.startswith(('MantleBack', 'MantleLower', 'MantleThigh', 'MantleShin')):
                for yy in range(int(y0), int(y1)): cv.px(int(x0) if fn == 'south' else int(x1) - 1, yy, trim)
        if cross and name == 'MantleBack' and fn == 'east':
            stamp(cv, CROSS10, (x0 + x1) / 2, (y0 + y1) / 2, cross, center=ASH if big else None)
        if cross and name == 'MantleShoulderL' and fn == 'south':
            stamp(cv, CROSS5, (x0 + x1) / 2, (y0 + y1) / 2 + 0.5, cross, center=big)
    return cv

# ---------------------------------------------------------------- coif
def coif_tex(col, seed=7):
    src = np.asarray(Image.open(PACK + 'tex/seraphclothes/head/embroidered-coif.png').convert('RGBA')).astype(np.float32)
    cv = Canvas(src.shape[1], src.shape[0], seed)
    lum = src[..., :3].mean(-1)
    for y in range(src.shape[0]):
        for x in range(src.shape[1]):
            if src[y, x, 3] < 64: continue
            f = 0.62 if lum[y, x] < 120 else 1.0
            cv.px(x, y, col, f * (0.985 if (x + y) % 2 else 1.01))
    return cv

# ---------------------------------------------------------------- banners (32x32 halves)
def field(col, seed):
    cv = Canvas(32, 32, seed); cv.cloth(0, 0, 32, 32, col, seam=False); return cv

def big_cross(cv, cx, cy, col, arm=4, span=24, flare=4):
    """Cross pattee: arms widen from `arm` at the centre to arm+2*flare at the tips."""
    half = span / 2
    for y in range(cv.a.shape[0]):
        for x in range(cv.a.shape[1]):
            dx, dy = x + 0.5 - cx, y + 0.5 - cy
            for along, across in ((abs(dy), abs(dx)), (abs(dx), abs(dy))):
                if along <= half:
                    wdt = arm / 2 + flare * (along / half) ** 1.6
                    if across <= wdt:
                        edge = across > wdt - 1 or along > half - 1
                        cv.px(x, y, col, 0.85 if edge else 1.0)
                        break

def sun(cv, cx, cy, col, r=4.2, rays=8, rl=3.5):
    for y in range(cv.a.shape[0]):
        for x in range(cv.a.shape[1]):
            dx, dy = x + 0.5 - cx, y + 0.5 - cy
            d = math.hypot(dx, dy)
            if d <= r: cv.px(x, y, col, 0.9 if d > r - 1 else 1.0); continue
            ang = math.atan2(dy, dx) % (2 * math.pi / rays)
            if r < d <= r + rl and min(ang, 2 * math.pi / rays - ang) * d < 0.9: cv.px(x, y, col, 0.95)

def banner_set(design):
    """Returns dict texturename -> Canvas for top, bottom (32x32 each)."""
    tall = Canvas(32, 64, 11)
    if design == 'beauseant':
        tall.cloth(0, 0, 32, 32, BLACK, seam=False); tall.cloth(0, 32, 32, 64, WHITE, seam=False)
        sun(tall, 16, 15, ASH, r=5, rl=4.5)
        big_cross(tall, 16, 46, RED, arm=3, span=20, flare=3.5)
    elif design == 'cross':
        tall.cloth(0, 0, 32, 64, WHITE, seam=False)
        big_cross(tall, 16, 27, RED, arm=5, span=28, flare=5)
        sun(tall, 16, 27, ASH, r=2.6, rays=8, rl=0)
        for y in range(56, 64):
            for x in range(32): tall.px(x, y, RED, 0.95)
    elif design == 'sun':
        tall.cloth(0, 0, 32, 64, BLACK, seam=False)
        for y in range(64):
            for x in range(32):
                if x < 2 or x > 29 or y > 61: tall.px(x, y, RED)
        sun(tall, 16, 24, ASH, r=7, rays=12, rl=6)
        stamp(tall, CROSS10, 16, 48, RED)
    im = tall.img()
    return im.crop((0, 0, 32, 32)), im.crop((0, 32, 32, 64))

if __name__ == '__main__':
    T = mkdir(os.path.join(A, 'textures'))
    # garments
    surcoats = {
        'knight':    gown(WHITE, RED),
        'noble':     gown(WHITE, RED, trim=GOLD, collar=GOLD),
        'sergeant':  gown(BLACK, RED),
        'manatarms': gown(BROWN, RED, length=0.4),
        'squire':    gown(BLACK, None, length=0.4, trim=RED),
    }
    for k, cv in surcoats.items(): cv.save(f'{T}/entity/surcoat/{k}.png')
    gown(BLACK, RED, sleeves=True, length=0.92, collar=WHITE, seed=9).save(f'{T}/entity/robe/chaplain.png')
    ms = mantle_shape(); wjson(os.path.join(A, 'shapes/entity/mantle.json'), ms)
    mantle_tex(ms, WHITE).save(f'{T}/entity/mantle/knight.png')
    mantle_tex(ms, WHITE, trim=GOLD).save(f'{T}/entity/mantle/noble.png')
    mantle_tex(ms, WHITE, trim=GOLD, big=GOLD).save(f'{T}/entity/mantle/grandmaster.png')
    mantle_tex(ms, BLACK).save(f'{T}/entity/mantle/sergeant.png')
    coif_tex(WHITE).save(f'{T}/entity/coif/white.png')
    coif_tex(BLACK).save(f'{T}/entity/coif/black.png')
    # banners
    for d in ('beauseant', 'cross', 'sun'):
        top, bot = banner_set(d)
        mkdir(f'{T}/block/banner'); top.save(f'{T}/block/banner/{d}-top.png'); bot.save(f'{T}/block/banner/{d}-bottom.png')
    for name, col in (('red', RED), ('white', WHITE), ('black', BLACK), ('gold', GOLD)):
        field(col, 13).save(f'{T}/block/banner/plain-{name}.png')
    print('textures ok')
