#!/usr/bin/env python3
"""Verifier: D3 pickup-full feedback + element reticle
(Dec 21 2026, Job F).

Usage: python tools/verify_missile_full_reticle_2026_12_21.py
       [GameMod.dll] [d3hud_data.bin]
Defaults: GameMod/bin/Release/GameMod.dll,
GameMod/Resources/d3hud_data.bin (repo root relative).

Bad control: run against the live pre-Job-F DLL -- the
full-message and reticle checks must FAIL there.
Independent checks: full-message texts are compared
against D3.STR and the reticle element table against
hud.cpp Reticle_image_names (PiccuEngine source on
DarkCort) when those files are present, not against
the fix's own tables alone.
Exit 0 = all checks pass.
"""
import re, struct, sys
from pathlib import Path

root = Path(__file__).resolve().parent.parent
dll_path = Path(sys.argv[1]) if len(sys.argv) > 1 else \
    root / 'GameMod/bin/Release/GameMod.dll'
bin_path = Path(sys.argv[2]) if len(sys.argv) > 2 else \
    root / 'GameMod/Resources/d3hud_data.bin'

fails = []
def check(ok, label):
    print(('PASS ' if ok else 'FAIL ') + label)
    if not ok:
        fails.append(label)

FULL_MSGS = [
    'Concussion Missiles Full', 'Homing Missiles Full',
    'Impact Mortars Full', 'Smart Missiles Full',
    'Mega Missiles Full', 'Frag Missiles Full',
    'Guided Missiles Full', 'Napalm Rockets Full',
    'Cyclone Missiles Full', 'Black Shark Missiles Full',
    'Vauss Cannon full', 'Mass Driver full',
    'Napalm Cannon full',
    "You Can't Carry Any More GunBoys",
    'You already have Quad Lasers',
]
RET_ELEMS = [
    'ret_pr13a', 'ret_pr1b', 'ret_pr24a', 'ret_pr2b',
    'ret_pr3b', 'ret_pr4b', 'ret_pr5a', 'ret_pr5b',
    'ret_se0a', 'ret_se0b', 'ret_se1a', 'ret_se1b',
    'ret_se2a', 'ret_se2b', 'ret_se3a', 'ret_se3b',
    'ret_se4a', 'ret_se4b', 'ret_lguna', 'ret_rguna',
]

dll = dll_path.read_bytes()
for s in FULL_MSGS + RET_ELEMS + [
        'D3PickupFull', 'D3Reticle', 'ReticleMasks',
        'SecondaryMessage', 'PrimaryMessage',
        'd3_reticle_elements']:
    check(s.encode('utf-16le') in dll or s.encode() in dll,
          'DLL contains %r' % s)
check('QUAD LASER ALREADY INSTALLED'.encode('utf-16le')
      not in dll,
      'DLL lacks invented quad text')

# bin: reticle element textures present, 32x32 PNGs
data = bin_path.read_bytes()
check(data[:6] == b'D3HUD1', 'bin magic')
pos = 6
tex = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
texmap = {}
for _ in range(tex):
    n = data[pos]; pos += 1
    name = data[pos:pos+n].decode(); pos += n
    ln = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
    texmap[name] = data[pos:pos+ln]; pos += ln
check(tex == 77, 'bin texture count 77 (got %d)' % tex)
for name in RET_ELEMS:
    png = texmap.get(name)
    ok = png is not None and png[:8] == b'\x89PNG\r\n\x1a\n'
    if ok:
        w, h = struct.unpack('>II', png[16:24])
        ok = (w, h) == (32, 32) and len(png) > 100
    check(ok, 'bin reticle element %s 32x32 PNG' % name)

# source wiring
def src(rel):
    p = root / rel
    return p.read_text(errors='replace') if p.exists() else ''
ps = src('GameMod/PlayerSecondaries.cs')
pw = src('GameMod/PlayerWeapons.cs')
hud = src('GameMod/D3Hud.cs')
check('D3PickupFull.Show' in ps and
      'SecondaryMessage(idx)' in ps,
      'secondaries full path shows D3 message')
check(pw.count('D3PickupFull.Show') >= 3 and
      'kGunboyFull' in pw and 'kQuadHave' in pw,
      'primaries/gunboy/quad full paths show D3 message')
check('reticle = D3Reticle.Texture()' in hud,
      'HUD snapshot uses element reticle')
for rel in ('GameMod/D3PickupFull.cs',
            'GameMod/D3Reticle.cs'):
    check('d3_sp_level' not in src(rel),
          'no hardcoded level literals in %s' % rel)

# independent: D3.STR texts
d3str = Path(r'D:\d3\D3.STR')
if d3str.exists():
    text = d3str.read_text(errors='replace')
    for s in FULL_MSGS:
        check(('!=!' + s) in text,
              'D3.STR exact text %r' % s)
else:
    print('SKIP D3.STR not present')

# independent: hud.cpp element table
hudcpp = Path(r'D:\InfernoGit\PiccuEngine\Descent3\hud.cpp')
if hudcpp.exists():
    text = hudcpp.read_text(errors='replace')
    stems = set(re.findall(r'"_(\w+)\.ogf"', text))
    for name in RET_ELEMS:
        check(name[4:] in stems,
              'hud.cpp element stem %s' % name)
    check('pr0a' in stems and 'ret_pr0a' not in texmap,
          'ret_pr0 absent from bin (absent in hogs, D3 draws none)')
else:
    print('SKIP hud.cpp not present')

print('VERIFY FAILS: %d' % len(fails))
sys.exit(1 if fails else 0)
