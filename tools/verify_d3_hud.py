#!/usr/bin/env python3
"""Verifier for the D3 HUD final-state build (Dec 20 2026).

Usage: python tools/verify_d3_hud.py [GameMod.dll] [D3Hud.cs] [d3hud_data.bin]
Defaults: GameMod/bin/Release/GameMod.dll, GameMod/D3Hud.cs,
GameMod/Resources/d3hud_data.bin (relative to repo root).

Bad control: run it against the pre-HUD live DLL -- the HUD checks
must FAIL there. Exit 0 = all checks pass.
"""
import struct, sys
from pathlib import Path

root = Path(__file__).resolve().parent.parent
dll_path = Path(sys.argv[1]) if len(sys.argv) > 1 else \
    root / 'GameMod/bin/Release/GameMod.dll'
cs_path = Path(sys.argv[2]) if len(sys.argv) > 2 else \
    root / 'GameMod/D3Hud.cs'
bin_path = Path(sys.argv[3]) if len(sys.argv) > 3 else \
    root / 'GameMod/Resources/d3hud_data.bin'

fails = []
def check(ok, label):
    print(('PASS ' if ok else 'FAIL ') + label)
    if not ok:
        fails.append(label)

dll = dll_path.read_bytes()
# .NET strings heap is UTF-16LE; embedded resource name is ASCII-ish
for s in ['D3Hud', 'DrawPrimaryGate', 'DrawSecondaryGate',
          'DrawArmorGate', 'DrawEnergyGate', 'DrawReticleGate',
          'CockpitSequenceTest', 'd3hud_data', 'QuickOpen',
          'DrawHUDPrimaryWeapon', 'DrawHUDSecondaryWeapon',
          'DrawHUDArmor', 'DrawHUDEnergyAmmo',
          'DrawHUDWeaponReticle', 'monitorhousing',
          'retquad', 'retcenter']:
    check(s.encode('utf-16le') in dll or s.encode() in dll,
          'DLL contains %r' % s)
check(b'D3HUD1' in dll, 'DLL embeds d3hud_data.bin magic D3HUD1')

if cs_path.exists():
    cs = cs_path.read_text(errors='replace')
    check('d3_sp_level' not in cs,
          'no hardcoded level literals in D3Hud.cs')
    check('KeyCode.F3' in cs, 'F3 toggle present')
    check('kHousTopH = 0.68f' in cs and 'kHousMarginH = 0.20f' in cs
          and 'kGaugeD = 0.200f' in cs
          and 'kGaugeCy = 0.779f' in cs,
          'contracted bottom-corner layout constants match render proof')
    check('SettleEase' in cs and 'BurnCharge' in cs
          and 'PanelLines' in cs,
          'settle/burn/panel-text helpers present')
    check('RasterizeAssembly' in cs and 'IsAssemblySubmodel' in cs
          and 'left arm bottom' in cs and 'cockpitbar' in cs,
          'real 3D cockpit arms/framing contracted, cockpitbar arc excluded)')
    check('D3Sidecar.Get()' in cs, 'bound-level gate via D3Sidecar')
    check('private static bool s_enabled;' in cs and 's_open = true' not in cs, 'HUD default-off (Jason Dec 16)')
    check('DevCommand' in cs and 'd3hud on' in cs, 'explicit d3hud dev enable present')
    check('SuppressStock' in cs and 'FrameAdvance' in cs,
          'pure decision helpers present')
else:
    check(False, 'D3Hud.cs exists')

if bin_path.exists():
    data = bin_path.read_bytes()
    check(data[:6] == b'D3HUD1', 'bin magic')
    pos = 6
    def u32():
        global pos
        v = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
        return v
    def name():
        global pos
        n = data[pos]; pos += 1
        s = data[pos:pos+n].decode(); pos += n
        return s
    tex = u32(); names = []
    for _ in range(tex):
        names.append(name()); n=u32(); pos += n
    # 57 pre-Dec21 (verifier was stale at 41) + 20 reticle elements
    check(tex == 77, 'bin texture count 77 (got %d)' % tex)
    check(names[:3] == ['bubble', 'CockptiCylinder', 'Cylinderface'],
          'bin texture order head matches EmbeddedTextureOrder')
    check(names[36:41] == ['hudship', 'hudenergy', 'hudburn',
          'retquad', 'retcenter'],
          'bin texture order gauge/reticle block matches')
    check(names[-3:] == ['ret_se4b', 'ret_lguna', 'ret_rguna'],
          'bin texture order tail matches (reticle elements)')
    subs = u32(); sub_names = []
    for _ in range(subs):
        sub_names.append(name())
        pos += 4 + 12
        vc = u32(); pos += vc * (12 + 8 + 3)
        tc = u32(); pos += tc * 4
        pc = u32(); pos += pc * 16
        rc = u32(); pos += rc * 20
    check(subs == 21, 'bin submodel count 21 (got %d)' % subs)
    check('monitor01' in sub_names and 'monitor03' in sub_names
          and 'center gauge' in sub_names,
          'bin has monitor01/monitor03/center gauge')
    wav = u32()
    check(wav > 100000 and data[pos:pos+4] == b'RIFF',
          'bin carries CockpitSequenceTest.wav (%d B)' % wav)
    check(pos + wav == len(data), 'bin consumed exactly')
else:
    check(False, 'd3hud_data.bin exists')

print('VERIFY FAILS: %d' % len(fails))
sys.exit(1 if fails else 0)
