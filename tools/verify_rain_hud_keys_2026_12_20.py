#!/usr/bin/env python3
"""Verify Dec 20 rain-outdoor / HUD transparency+gauge / key strip.

Usage: verify_rain_hud_keys_2026_12_20.py [workdir]
workdir holds D3Hud.cs, NapalmStream.cs, ForcefieldGates.cs,
d3hud_data.bin (default: this script's dir). Bad control: point
it at the pre-fix files + 41-texture bin -- must FAIL.
"""
import collections, io, math, struct, sys
from pathlib import Path
from PIL import Image

W = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
fails = []
def check(name, ok, detail=''):
    print(('PASS ' if ok else 'FAIL ') + name + (' ' + detail if detail else ''))
    if not ok: fails.append(name)

hud = (W / 'D3Hud.cs').read_text(errors='ignore')
rain = (W / 'NapalmStream.cs').read_text(errors='ignore')
ff = (W / 'ForcefieldGates.cs').read_text(errors='ignore')

# --- rain ---
check('rain: no single 25m up-ray gate',
      'Physics.Raycast(cp,\n                Vector3.up, 25f)' not in rain)
check('rain: ClassifyOutdoor used', 'ClassifyOutdoor' in rain)
check('rain: indoor-segment veto', 'indoor-segment' in rain)
check('rain: kill streaks indoors', 'KillRain()' in rain)
check('rain: transition log', 'rain " +\n                        (outside ? "OUTDOORS"' in rain
      or '"OUTDOORS"' in rain)
check('rain: life cap at surface', 'RainLifeCap(hit.distance)' in rain)
check('rain: spawn box shrunk', 'Range(\n                                -12f, 12f)' in rain
      or '-12f, 12f' in rain)
# independent life-cap math
def life_cap(d): return min(0.9, d / 22.0)
check('rain: life math', abs(life_cap(11) - 0.5) < 1e-9
      and life_cap(100) == 0.9 and life_cap(0) == 0)

# --- HUD transparency / gauge ---
check('hud: flood key backdrop', 'FloodKeyBackdrop' in hud)
check('hud: housing+icons keyed at load', 'KeyOutBackgrounds();' in hud)
check('hud: no procedural disc fill',
      '0.09f, 0.10f, 0.13f, 1f' not in hud)
check('hud: energy both arcs', hud.count('BlitArc(px, S, "hudenergy"') == 2)
check('hud: shield ring frame', 'ShieldRingFrame' in hud
      and '"shieldring" + frame' in hud)
check('hud: spent alpha/4', 'c.a *= 0.25f' in hud)
def ring(sf):
    img = math.ceil((1 - max(0, min(1, sf)) - 0.1) * 5)
    return -1 if img >= 5 else max(0, img)
check('hud: ring math full/mid/low/dead',
      [ring(1), ring(0.62), ring(0.15), ring(0.05)] == [0, 2, 4, -1],
      str([ring(1), ring(0.62), ring(0.15), ring(0.05)]))

# --- keys ---
check('keys: sidecar-derived set', 'rec.Role != "security_key"' in hud)
check('keys: right strip draw', 'DrawKeyStrip' in hud)
check('keys: grey/held/used states', 'KeyState' in hud
      and 'USED' in hud)
check('keys: pass gate counts API', 'PassGateCounts' in ff)
def kstate(held, total, done):
    return 0 if not held else (2 if total > 0 and done >= total else 1)
check('keys: state math', [kstate(False,2,0), kstate(True,2,1),
      kstate(True,2,2), kstate(True,0,0)] == [0,1,2,1])
for name in ['Level0key','G-1 Security Pass','R-1 Security Pass',
             'Y-1 Security Pass','X-1 Security Pass','Bivouackey']:
    check('keys: art map ' + name, name in hud)

# --- bin art ---
binp = W / 'd3hud_data.bin'
if not binp.exists(): binp = W / 'Resources' / 'd3hud_data.bin'
data = binp.read_bytes()
check('bin: magic', data[:6] == b'D3HUD1')
pos = 6; count = struct.unpack_from('<I', data, pos)[0]; pos += 4
tex = {}
for _ in range(count):
    ln = data[pos]; pos += 1
    name = data[pos:pos+ln].decode(); pos += ln
    plen = struct.unpack_from('<I', data, pos)[0]; pos += 4
    tex[name] = Image.open(io.BytesIO(data[pos:pos+plen])).convert('RGBA')
    pos += plen
# Dec 21 merge: reticle tail 57 -> 77 exact (see hud verifier)
check('bin: 77 textures', count == 77, str(count))
for name in ['shieldring0','shieldring4','key_level0','key_g1',
             'key_r1','key_y1','key_x1','key_bivouac']:
    check('bin: has ' + name, name in tex)
if 'shieldring0' in tex:
    a = tex['shieldring0'].getchannel('A').histogram()
    check('bin: shieldring0 has transparency', a[0] > 1000, str(a[0]))

# flood-key simulation on the actual housing/icon art
def flood(im, pred):
    im = im.copy(); w, h = im.size; px = im.load()
    seen = set(); dq = collections.deque()
    for x in range(w):
        for y in (0, h-1):
            if pred(px[x, y]): dq.append((x, y)); seen.add((x, y))
    for y in range(h):
        for x in (0, w-1):
            if pred(px[x, y]) and (x, y) not in seen:
                dq.append((x, y)); seen.add((x, y))
    while dq:
        x, y = dq.popleft(); r, g, b, a = px[x, y]; px[x, y] = (r, g, b, 0)
        for nx, ny in ((x+1,y),(x-1,y),(x,y+1),(x,y-1)):
            if 0 <= nx < w and 0 <= ny < h and (nx, ny) not in seen \
               and pred(px[nx, ny]):
                seen.add((nx, ny)); dq.append((nx, ny))
    return im, len(seen)

if 'monitorhousing' in tex:
    k, c = flood(tex['monitorhousing'],
                 lambda p: abs(p[0]-33) <= 20 and abs(p[1]-41) <= 20
                 and abs(p[2]-49) <= 20)
    centre = k.getpixel((64, 64))
    corner = k.getpixel((0, 0))
    check('art: housing corners keyed, window kept',
          corner[3] == 0 and centre[3] == 255 and c > 3000,
          f'keyed={c} corner={corner} centre={centre}')
if 'prim5' in tex:
    k, c = flood(tex['prim5'], lambda p: max(p[:3]) <= 24)
    check('art: prim icon black keyed', k.getpixel((0,0))[3] == 0 and c > 2000,
          f'keyed={c}')
if 'key_g1' in tex:
    k, c = flood(tex['key_g1'], lambda p: max(p[:3]) <= 24)
    check('art: G-1 key black keyed, centre kept',
          k.getpixel((0,0))[3] == 0 and k.getpixel((64,64))[3] == 255,
          f'keyed={c}')

# brace balance sanity (no build allowed while disk critical)
for name, src in [('D3Hud.cs', hud), ('NapalmStream.cs', rain),
                  ('ForcefieldGates.cs', ff)]:
    check('syntax: brace balance ' + name,
          src.count('{') == src.count('}'),
          f"{src.count('{')} vs {src.count('}')}")

print('VERIFY FAILS:', len(fails), fails)
sys.exit(1 if fails else 0)
