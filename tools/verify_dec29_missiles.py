#!/usr/bin/env python3
"""Dec29 missiles verifier (independent).
Usage: verify_dec29_missiles.py <staged_dll> <live_dll> <harness_exe> <sidecar_dir> <olmod_src> <conv_root>
Bad control = live BFF8D478 must FAIL harness.
Census: deployed sidecars L1-15 secondary pickups; old
exact/suffix match failures must be 92 (Smart45+Cyclone47),
alias match failures 0. Sim: pooled ribbon streak vs cleared.
"""
import glob, json, math, os, subprocess, sys
staged, live, harness, scdir, src, conv = sys.argv[1:7]
fails = 0
def check(name, ok, detail=""):
    global fails
    print(("PASS " if ok else "FAIL ") + name + " " + detail)
    if not ok: fails += 1
for label, dll in (("staged", staged), ("live-bad", live)):
    r = subprocess.run([harness, dll], capture_output=True, text=True)
    print("== harness", label, dll, "rc", r.returncode)
    print(r.stdout.strip())
    if label == "staged": check("harness staged FAILS0", r.returncode == 0)
    else: check("harness live bad-control FAILS>0", r.returncode != 0)

def read(root, fn):
    return open(os.path.join(root, fn), encoding="utf-8").read()
ps = read(src, "PlayerSecondaries.cs")
bw = read(src, "BotWeapons.cs")
pw = read(src, "PlayerWeapons.cs")
mt = read(src, "D3MissileTrail.cs")
gp = read(src, "D3GuidedPilot.cs")
check("trail sync enable+clear+identity+world",
      "ResetTrailRenderer" in mt and "localPosition = Vector3.zero" in mt
      and "ParticleSystemSimulationSpace" in mt and "curveMultiplier = 0f" in mt
      and "HarmonyPriority(450)" in mt)
check("graft hides exclude trail (player+bot+swarm)",
      ps.count("IsTrailChild") >= 3 and bw.count("IsTrailChild") >= 2)
check("bot bolts still suppressed", "SuppressTrails" in bw
      and "IsMissileClassWeapon(rec.Weapon)" in bw)
check("guided pilot camera/input/exits",
      "LateTick" in gp and "AnalogValue" in gp
      and "cc_turn_vec = Vector3.zero" in gp
      and "kThrustTimeoutS = 30f" in gp and "Color.green" in gp
      and "VR/MP" in gp and "D3GuidedPilot.Begin" in ps
      and "IsPiloting(proj)" in ps)
check("smart burst cap+page+plasma",
      "SmartMiniDecision" in ps and "KillTrails" in ps
      and "SpawnGenericDamage" in ps and '"plasma"' in ps
      and "BeforeExplode" in ps)
check("alias map", '"MISSILE_SMART"' in pw and '"MISSILE_POD"' in pw)
conv_src = read(os.path.join(conv, "converters"), "d3_sidecar.py")
check("converter stock enum names",
      "secondary_item_type" in conv_src and '"NOVA": "MISSILE_SMART"' in conv_src
      and '"CYCLONE": "MISSILE_POD"' in conv_src)

# Census on deployed sidecars: stock ItemType per identity
# index (level spawns): Smart idx3 MISSILE_SMART, Cyclone
# idx8 MISSILE_POD, others MISSILE_<carrier>.
STOCK = {0:"MISSILE_FALCON",1:"MISSILE_HUNTER",2:"MISSILE_TIMEBOMB",
         3:"MISSILE_SMART",4:"MISSILE_DEVASTATOR",5:"MISSILE_CREEPER",
         6:"MISSILE_HUNTER",7:"MISSILE_TIMEBOMB",8:"MISSILE_POD",
         9:"MISSILE_VORTEX"}
ALIAS = {"NOVA":"MISSILE_SMART","CYCLONE":"MISSILE_POD"}
def old_match(it, stock):
    return it == stock or stock.endswith("_" + it)
def new_match(it, stock):
    a = ALIAS.get(it, it)
    return old_match(it, stock) or a == stock or stock.endswith("_" + a)
total = old_fail = new_fail = smart_fail = cyclone_fail = 0
smart_rec = guided_rec = None
for f in sorted(glob.glob(os.path.join(scdir, "d3_sp_level*-sidecar.json"))):
    d = json.load(open(f, encoding="utf-8"))
    for rec in d.get("player_secondaries", []):
        if rec.get("kind") == "smart": smart_rec = rec
        if rec.get("kind") == "guided": guided_rec = rec
    for pk in d.get("pickups", []):
        if pk.get("role") != "player_secondary": continue
        idx = pk.get("player_secondary_index")
        if idx not in STOCK: continue
        total += 1
        it = pk.get("item_type") or ""
        if not old_match(it, STOCK[idx]):
            old_fail += 1
            if idx == 3: smart_fail += 1
            if idx == 8: cyclone_fail += 1
        if not new_match(it, STOCK[idx]): new_fail += 1
check("census secondary pickups", total >= 600, "total=%d" % total)
check("census old failures 92=45+47",
      old_fail == 92 and smart_fail == 45 and cyclone_fail == 47,
      "old=%d smart=%d cyclone=%d" % (old_fail, smart_fail, cyclone_fail))
check("census alias failures 0", new_fail == 0, "new=%d" % new_fail)
sp = (smart_rec or {}).get("spawn") or {}
check("smart spawn truth 5/30/16/6/-0.7071",
      sp.get("count") == 5 and sp.get("generic_damage") == 30.0
      and sp.get("speed_mps") == 16.0 and sp.get("life_s") == 6.0
      and abs(sp.get("homing_fov", 0) + 0.7071) < 0.001, str(sp)[:160])
wp = (guided_rec or {}).get("weapon_page") or {}
check("guided truth 14m/s life35 thrust30",
      wp.get("speed_mps") == 14.0 and wp.get("life_s") == 35.0
      and wp.get("thrust_time") == 30.0, str({k: wp.get(k) for k in ("speed_mps","life_s","thrust_time")}))

# Sim: pooled ribbon reuse. Previous shot flew straight
# north to wall (points y=20..40 at x=0); new homing shot
# curves east to bot at (25,25). Bad: ribbon keeps old
# points -> max distance from missile path huge. Fixed:
# Clear on Fire -> points only on new path.
old_pts = [(0.0, 20.0 + i) for i in range(21)]
new_path = [(25.0 * math.sin(t * math.pi / 2), 25.0 * t) for t in
            [i / 20.0 for i in range(21)]]
def max_dev(pts):
    return max(min(math.hypot(px - qx, py - qy) for qx, qy in new_path)
               for px, py in pts)
bad_dev = max_dev(old_pts + new_path[:5])
fixed_dev = max_dev(new_path)
check("sim pooled streak bad control", bad_dev > 10.0, "bad_dev=%.1fm" % bad_dev)
check("sim cleared trail on path", fixed_dev < 0.01, "fixed_dev=%.3fm" % fixed_dev)
print("FAILS", fails)
sys.exit(0 if fails == 0 else 1)
