#!/usr/bin/env python3
"""Verifier: GuideBot reskin preload + centered D3 wheel (Dec 22 2026).

Bad control: run against the OLD sources (git show 81b18ac:...) --
reskin preload checks and wheel checks must FAIL there.
Usage: verify_guidebot_reskin_wheel.py [olmod_root]
Exit 0 = all pass.
"""
import pathlib, re, sys

root = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else '.')
fails = []

def check(name, ok):
    print(('PASS ' if ok else 'FAIL ') + name)
    if not ok:
        fails.append(name)

reskin = (root / 'GameMod/GuideBotReskin.cs').read_text(errors='replace')
cmds = (root / 'GameMod/GuideBotCommands.cs').read_text(errors='replace')
life = (root / 'GameMod/LevelLifecycle.cs').read_text(errors='replace')

# --- Reskin preload ---
check('reskin: PostLoadCleanup prefix patch exists',
      'HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")' in reskin)
check('reskin: preload priority const wired',
      'PrioPostLoadPrefixGuideBotReskin' in reskin
      and 'PrioPostLoadPrefixGuideBotReskin = 907' in life)
check('reskin: Preload caches meshes+mats',
      's_meshes = meshes' in reskin and 's_mats = mats' in reskin)
check('reskin: s_failed re-arms per level (reset in Preload)',
      re.search(r'void Preload\(\)\s*\{\s*s_failed = false;', reskin) is not None)
check('reskin: s_done cleared per level',
      's_done.Clear()' in reskin)
check('reskin: missing asset name logged',
      's_lastMissing' in reskin and 'first missing' in reskin)
check('reskin: preload log line (smoke-gate anchor)',
      'preloaded buddybot assets' in reskin
      and 'before StartLevel' in reskin)
_ci = reskin.find('Mesh[] meshes = s_meshes')
check('reskin: Ensure uses cache before bundle scan',
      _ci >= 0 and _ci < reskin.find(
          'LoadAssets(out meshes, out mats)', _ci))

# --- Wheel ---
labels = re.search(r'WheelLabels =\s*\{(.*?)\};', cmds, re.S).group(1)
got = re.findall(r'"([^"]+)"', labels)
want = ['Find Objective', 'Return to Ship', 'Escort/Wait',
        'Find Shield', 'Find Energy', 'Find Powerup',
        'Find Robot', 'Chatter', 'Energy Center',
        'Armor', 'Go Away', 'Cryotube']
check('wheel: 12 D3-first labels', got == want)
check('wheel: Legs A/B off wheel', 'Legs A/B' not in got)
check('wheel: F6 legs toggle retained', 'KeyCode.F6' in cmds)
check('wheel: F4 alias retained', 'KeyCode.F4' in cmds)
for sector in range(8):
    check('wheel: sector %d -> Command(%d)' % (sector, sector + 1),
          ('case %d: Command(%d); break;' % (sector, sector + 1)) in cmds)
check('wheel: sector 8 energy center stock',
      'GO_TO_ENERGY_CENTER' in cmds)
check('wheel: sector 9 armor stock', 'GO_TO_ARMOR' in cmds)
check('wheel: sector 10 go away stock + go_away guard',
      'GO_AWAY' in cmds and 'if (sector != 10)' in cmds)
check('wheel: sector 11 cryotube stock', 'GO_TO_CRYOTUBE' in cmds)
check('wheel: radius 0.23 (was 0.34)',
      '* 0.23f' in cmds and '0.34f' not in cmds)
check('wheel: font 17 (was 20)',
      'fontSize = 17' in cmds and 'fontSize = 20' not in cmds)
check('wheel: stock DrawGuidebotWheel suppressed on D3 only',
      'HarmonyPatch(typeof(UIElement), "DrawGuidebotWheel")' in cmds
      and 'D3Sidecar.Get() != null' in cmds
      and 'IsMultiplayer' in cmds)
check('wheel: no-stick release fallback kept',
      's_wheelPending < 0' in cmds and 'ConsumeWheelSector' in cmds)

print('---')
print('FAILS: %d' % len(fails))
sys.exit(1 if fails else 0)
