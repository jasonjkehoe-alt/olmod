#!/usr/bin/env python3
"""Weapons pass Dec 20 2026 verifier. Bad control: live DLL must FAIL."""
import json, pathlib, sys
wt = pathlib.Path(r'D:\weapons-dec20-olmod-wt')
new_dll = wt/'GameMod/bin/Release/GameMod.dll'
live_dll = pathlib.Path(r'C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll')
sidecar = pathlib.Path(r'C:\ProgramData\Revival\Overload\d3_sp_level01-sidecar.json')
fails=[]
def check(name,cond):
    print(('PASS ' if cond else 'FAIL ')+name)
    if not cond: fails.append(name)
pw=(wt/'GameMod/PlayerWeapons.cs').read_text(errors='replace')
ps=(wt/'GameMod/PlayerSecondaries.cs').read_text(errors='replace')
sc=(wt/'GameMod/D3Sidecar.cs').read_text(errors='replace')
bw=(wt/'GameMod/BotWeapons.cs').read_text(errors='replace')
# locked bolts untouched: BotWeapons + LaserLookSound not in diff (checked by caller git diff names)
check('napalm visual dispatch identity 7','identity == 7' in pw and 'ApplyNapalmVisual' in pw)
check('napalm frames preload','mat_napalm_blob_' in pw)
check('napalm animator reuse','NapalmBlobAnimator' in pw)
check('burn visual','D3NapalmBurn' in pw)
check('emd spin','D3SpinAnimator' in pw and 'kEmdSpinDegS' in pw)
check('omega 3-strand + light','s_arcHalo1' in pw and 's_arcLight' in pw)
check('pool restore animators','na.enabled = false' in pw)
check('frag spawn consumer','SpawnConsumerKind' in ps and 'AfterExplode' in ps)
check('wall explode gate','WallExplodeLayer' in ps and 'ProcessCollision' in ps)
check('carrier drag neutralised','proj.c_rigidbody.drag = 0f' in ps)
check('explode patch','HarmonyPatch(typeof(Projectile), "Explode")' in ps)
check('fire sound gunpoint fallback','per_gunpoint' in sc and 'WpnFragFire' in sc)
check('no level literals in new code','d3_sp_level' not in pw.split('Dec 20')[1] if 'Dec 20' in pw else False)
# DLL strings
def dll_has(path,s):
    return s.encode('utf-16-le') in path.read_bytes()
for s in ('player napalm visual: frames=','spawn burst ','D3NapalmBurn','preloaded napalm blob'):
    check('new DLL has '+s, dll_has(new_dll,s))
    check('BAD CONTROL live DLL lacks '+s, not dll_has(live_dll,s))
# sidecar D3 controls
d=json.loads(sidecar.read_text())
pri={r['index']:r for r in d['player_weapons']}; sec={r['index']:r for r in d['player_secondaries']}
n=pri[7]['weapon_page']
check('napalm page controls', n['fire_image']=='NapalmGunBlob.oaf' and n['generic_damage']==4.0 and pri[7]['visual']['recipe']['diameter_m']==0.8)
f=sec[5]
check('frag page controls', f['carrier']=='CREEPER' and f['weapon_page']['generic_damage']==30.0 and f['spawn']['count']==20 and f['spawn']['generic_damage']==20.0 and f['spawn']['speed_mps']==36.0 and f['spawn']['life_s']==0.9)
check('frag fire sound trap present', f['weapon_page']['sound_names'][0]=='' and f['sounds']['per_gunpoint'][0]['file']=='concmissilefire5.wav')
nr=sec[7]
check('napalm rocket spawn controls', nr['spawn']['count']==10 and nr['spawn']['generic_damage']==7.0)
check('emd page controls', pri[8]['weapon_page']['fire_image']=='EMDspinner.OOF')
check('omega page controls', pri[9]['weapon_page']['fire_image']=='IceCap119.ogf' and pri[9]['weapon_page']['light_dist']==40.0)
print('FAILURES',len(fails),fails)
sys.exit(1 if fails else 0)
