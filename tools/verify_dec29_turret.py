#!/usr/bin/env python3
"""Dec29 patrol/pest/turret verifier (independent).
Usage: verify_dec29_turret.py <staged_dll> <live_dll> <harness_exe> <sidecar_dir> <src_dir>
Bad control = live DLL (BFF8D478 detect build) must FAIL
harness + source checks: it has no TurretAim, no fire-dist
budget bypass, no turret_aim parse, no probe enrichment.
Independent checks (not the fix's own sampling):
- campaign turret census from deployed sidecars (8 types /
  210 instances) vs embedded table rows in source;
- patrol/pest HP + difficulty numbers recomputed from
  sidecar player_weapons + D3 Diff_robot_damage table;
- source gates: root pos+rot clamp, head angle diff,
  Swatter exclusion, fire_pos re-point."""
import glob, json, math, os, subprocess, sys
staged, live, harness, scdir, src = sys.argv[1:6]
fails = 0
def check(name, ok, detail=""):
    global fails
    print(("PASS " if ok else "FAIL ") + name + " " + detail)
    if not ok: fails += 1
for label, dll in (("staged", staged), ("live-bad", live)):
    r = subprocess.run([harness, dll], capture_output=True, text=True)
    print("== harness", label, dll, "rc", r.returncode)
    print(r.stdout.strip())
    if r.stderr.strip(): print("stderr:", r.stderr.strip()[:500])
    if label == "staged": check("harness staged FAILS0", r.returncode == 0)
    else: check("harness live bad-control FAILS>0", r.returncode != 0)
# Source checks
def read(name):
    p = os.path.join(src, name)
    return open(p, encoding="utf-8").read() if os.path.exists(p) else ""
ta = read("TurretAim.cs")
check("TurretAim root pos clamp", "transform.position = m_spawnPos" in ta)
check("TurretAim root rot clamp", "transform.rotation = m_spawnRot" in ta)
check("TurretAim full spawn quaternion (no yaw-only)",
      "m_spawnRot = transform.rotation" in ta and "Euler(0f" not in ta)
check("TurretAim head angle diff", "head.forward" in ta and "m_target_angle_diff" in ta)
check("TurretAim Swatter excluded", 'rec.Gname == "Swatter"' in ta)
check("TurretAim fire_pos re-point", "_turret_fire_pos" in ta)
check("TurretAim awareness gate", "target_visible > 0" in ta)
fb = read("D3FrameBudget.cs")
check("Budget bypass fire dist", "bot.AI_fire_dist" in fb and "fireDistM" in fb)
ds = read("D3Sidecar.cs")
check("Sidecar turret_aim parse", '"turret_aim"' in ds and "TurretPitchFovDeg" in ds)
bw = read("BotWeapons.cs")
check("Declined probe vis/angle", '" vis="' in bw and "angleDiff=" in bw)
# Campaign census from deployed sidecars (independent data)
turrets = {}
total = 0
for f in sorted(glob.glob(os.path.join(scdir, "d3_sp_level*-sidecar.json"))):
    d = json.load(open(f, encoding="utf-8"))
    for r in d.get("robots", []):
        raw = (r.get("ai") or {}).get("raw") or {}
        if raw.get("ai_type") == 4 or raw.get("movement_type") == 0:
            n = len(r.get("instances", []))
            turrets[r["gname"]] = turrets.get(r["gname"], 0) + n
            total += n
print("turret census", turrets, "total", total)
check("Census 8 turret types", len(turrets) == 8, str(sorted(turrets)))
check("Census 210 instances", total == 210, str(total))
for gname in turrets:
    check("Embedded row " + gname, ('"%s"' % gname) in ta)
# Patrol/pest numbers from L6 sidecar + D3 difficulty table
d6 = json.load(open(os.path.join(scdir, "d3_sp_level06-sidecar.json"),
                    encoding="utf-8"))
robots = {r["gname"]: r for r in d6["robots"]}
check("Skiff HP20 table_gam", robots["Nomadskiffgreen"]["hit_points"] == 20
      and robots["Nomadskiffgreen"]["hp"] == 20)
check("Pest HP10 table_gam", robots["Pest"]["hit_points"] == 10
      and robots["Pest"]["hp"] == 10)
check("Pest 42 placed", len(robots["Pest"]["instances"]) == 42)
check("Skiff 19 placed", len(robots["Nomadskiffgreen"]["instances"]) == 19)
scalars = [2.75, 1.5, 1.0, 0.8, 0.6]  # Diff_robot_damage
weapons = {w["name"]: w for w in d6["player_weapons"]}
def triggers(name, diff, hp=20, quad=False):
    w = weapons[name]
    dmg = w["weapon_page"]["generic_damage"]
    bolts = len(w["battery"]["steps"][0]["gunpoints"])
    if quad: bolts = 4
    return math.ceil(hp / (dmg * scalars[diff] * bolts))
check("Insane Laser trigger x3 vs Skiff", triggers("Laser", 4) == 3)
check("Insane quad Laser x2 (18<20)", triggers("Laser", 4, quad=True) == 2)
check("Insane Super Laser x2", triggers("Super Laser", 4) == 2)
check("Insane quad Super Laser x1 (21.6>=20)",
      triggers("Super Laser", 4, quad=True) == 1)
check("Insane MassDriver x1", triggers("MassDriver", 4) == 1)
check("Trainee Laser x1", triggers("Laser", 0) == 1)
check("Hotshot Laser x2", triggers("Laser", 2) == 2)
print("FAILS", fails)
sys.exit(0 if fails == 0 else 1)
