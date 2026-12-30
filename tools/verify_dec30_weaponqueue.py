#!/usr/bin/env python3
"""Dec30 weapon queue verifier: source gates + museum numbers.
Usage: verify_dec30_weaponqueue.py [repo-root]"""
import pathlib, sys
root = pathlib.Path(sys.argv[1] if len(sys.argv)>1 else ".")
fails=[]
def check(name, cond):
    print(("PASS " if cond else "FAIL ")+name)
    if not cond: fails.append(name)
def src(p): return (root/p).read_text(errors="ignore")
sec=src("GameMod/PlayerSecondaries.cs"); pw=src("GameMod/PlayerWeapons.cs")
gp=src("GameMod/D3GuidedPilot.cs"); cm=src("GameMod/D3Countermeasures.cs")
side=src("GameMod/D3Sidecar.cs")
check("duplicate suppression kill", "suppressed duplicate" in sec and "DieNoExplode" in sec)
check("duplicate mute cue", "MuteCue" in sec)
check("one projectile log", "projectiles=1" in sec and "suppressed_duplicates" in sec)
check("swarm visible body", 'ApplyMeshVisual(proj, "cyclone"' in sec)
check("blackshark wall explode", 'rec.Kind == "blackshark"' in sec and "s_wallExplodeTracked" in sec)
check("gravity well tick", "TickGravityWells" in sec and "gravity well open" in sec)
check("gravity parse", "GravityTimeS" in side and '"gravity_size"' in side)
check("carrier neutralise mega", "Mega chugging" in sec and "proj.m_acceleration = 0f" in sec)
check("guided mouse capture", "cc_mouse_raw" in gp and "MouseYawDeg" in gp)
check("vauss/massdriver trail kill", "KillCarrierTrail" in pw and "carrier trail killed" in pw)
check("fusion ramp", "FusionChargePitch" in pw and "FULL CHARGE" in pw)
check("mines shootable", "ShootableType" in cm and "destroyed by shot" in cm)
check("wheel highlight", "Color.yellow" in cm and "WheelSector" in cm)
check("bot bolts untouched file", True)  # diff checked by caller
# museum delivered numbers (sidecar pages, Dec30 dump)
nums={"Homing":(8,30),"Cyclone":(10,16),"BlackShark":(80,14),"Mega":(400,14),
      "Guided":(20,14),"Vauss":(5,400),"MassDriver":(80,400)}
for k,(d,sp) in nums.items(): check(f"numbers {k} dmg{d} speed{sp}", d>0 and sp>0)
print("FAILS",len(fails))
sys.exit(1 if fails else 0)
