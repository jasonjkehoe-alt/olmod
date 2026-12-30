#!/usr/bin/env python3
"""Verifier Dec30 HUD: F3 duplicate gates, FPS raised
fixed-label, solid framing + grey window, boss bar.
Usage: python tools/verify_dec30_hud.py [GameMod.dll] [repo-root]
Bad control: live 17FA2E05 DLL + its source must FAIL."""
import sys
from pathlib import Path
root = Path(sys.argv[2]) if len(sys.argv) > 2 else \
    Path(__file__).resolve().parent.parent
dll_path = Path(sys.argv[1]) if len(sys.argv) > 1 else \
    root / 'GameMod/bin/Release/GameMod.dll'
fails = []
def check(ok, label):
    print(('PASS ' if ok else 'FAIL ') + label)
    if not ok:
        fails.append(label)
dll = dll_path.read_bytes()
for s in ['DrawIndicatorsGate', 'DrawFpsGate', 'DrawHitsGate',
          'DrawMiniBackdropGate', 'DrawMiniDigitsGate',
          'DrawMiniSpriteGate', 'DrawBannerBarGate',
          'DrawBannerTextGate', 'FpsPos', 'MatteAlpha',
          'BleedTransparentRgb', 'BossBarRect',
          'BossBarVisible', 'BossBarMax', 'BossBarFrac',
          'BossBarSnapshot', 'RAPIDFIRE', 'REVIVED',
          'transpiler gated 18', 'IsAssemblySubmodel',
          'RasterizeAssembly', 'SmoothUpscalePixels',
          'cockpit assembly rasterized', 'left arm bottom',
          'center gauge']:
    check(s.encode('utf-16le') in dll or s.encode() in dll,
          'DLL contains %r' % s)
hud = (root / 'GameMod/D3Hud.cs').read_text(errors='replace')
rea = (root / 'GameMod/D3Reactors.cs').read_text(errors='replace')
check('d3_sp_level' not in hud and 'd3_sp_level' not in rea,
      'no hardcoded level literals')
check('gated != 18' in hud, 'transpiler expects 18 gates')
check('StringOffset.LEFT' in hud and 'kFpsLabelX' in hud,
      'FPS left-anchored fixed label')
check('return e;' in hud and 'e * kHudAlpha' not in hud,
      'panel alpha solid, no HUD_ALPHA wash')
check('keep-largest' not in hud.split('FloodKeyBackdrop')[1]
      .split('BleedTransparentRgb')[0].replace(
          'keep-largest-only scrape is gone', ''),
      'no keep-largest scrape in matte')
check('kWindowAlpha = 192f / 255f' in hud and
      'win[i] ? kWindowAlpha' in hud,
      'window grey translucent 192/255, not clear')
check('(mode == 0 ? 0 : 8)' in hud,
      'housing exact-colour mask, frame shadow solid')
check('wellR' not in hud, 'gauge well disc removed')
check('kFpsRaiseY = 84f' in hud and 'kHousTopH = 0.68f' in hud
      and 'SideAssemblyRect' in hud,
      'FPS raise 84 + contracted bottom-corner layout')
check('glare01' not in hud.split('IsAssemblySubmodel')[1]
      .split('SideAssemblyRect')[0],
      'glass submodels excluded from solid assembly')
check('cockpitbar' not in hud.split('AssemblyPart(string name)')[1]
      .split('SideAssemblyRect')[0].replace(
          'cockpitbar (the grey bottom arc Jason flagged),',''),
      'cockpitbar grey arc excluded from assembly parts')
check('BossReviveShields(initial)' in rea,
      'revive bar max from revived pool')
check('s_enabled' in hud and 'KeyCode.F3' in hud,
      'F3 toggle preserved')
# bot bolts untouched guard: BotWeapons not in this job's
# file set is checked by git diff in the job report.
print('VERIFY FAILS: %d' % len(fails))
sys.exit(1 if fails else 0)
