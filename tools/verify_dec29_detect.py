#!/usr/bin/env python3
"""Dec29 detection-gating verifier (independent).
Usage: verify_dec29_detect.py <staged_dll> <live_dll> <harness_exe> <sidecar_dir> <src_dir>
Bad control = live AEF137AD must FAIL harness + source checks."""
import glob, json, os, subprocess, sys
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
    if label == "staged": check("harness staged FAILS0", r.returncode == 0)
    else: check("harness live bad-control FAILS>0", r.returncode != 0)
# Source: sight/fire no longer turret-gated; persistant guard; STILL wake
rai = open(os.path.join(src, "RobotAi.cs"), encoding="utf-8").read()
check("RobotAi all-bot sight (no turret gate)", "if (ai.SightM.HasValue" in rai and "if (turret && ai.SightM" not in rai)
check("RobotAi melee keeps stock fire", "ai.WeaponRangeM.Value > 0f" in rai)
check("RobotAi persistant guard", rai.count("999f") >= 2)
ss = open(os.path.join(src, "ScriptState.cs"), encoding="utf-8").read()
check("Wake heal STILL/STATION", "AIModeType.STILL" in ss and "AIModeType.STATION" in ss)
fb = open(os.path.join(src, "D3FrameBudget.cs"), encoding="utf-8").read()
check("Budget bypass awaken + age bound", "bot.AI_awaken_dist" in fb and "kMaxDeferFrames = 15" in fb)
# Sidecar census: every robot record carries sight/track; Pest/old scratch truth
gnames, inst, pest, scratch = set(), 0, None, None
for f in sorted(glob.glob(os.path.join(scdir, "*-sidecar.json"))):
    d = json.load(open(f, encoding="utf-8"))
    for r in d.get("robots", []):
        ai = (r.get("ai") or {}).get("overload") or {}
        assert ai.get("sight_m") == 100.0 and ai.get("track_m") == 160.0, (f, r.get("gname"), ai)
        gnames.add(r.get("gname")); inst += len(r.get("instances", []))
        if r.get("gname") == "Pest" and ai.get("weapon_range_m") == 121.0: pest = (r, ai)
        if r.get("gname") == "old scratch": scratch = (r, ai)
check("sidecar census sight/track all", len(gnames) >= 60, "gnames=%d inst=%d" % (len(gnames), inst))
check("Pest truth", pest and pest[1]["weapon_range_m"] == 121.0 and pest[0]["ai"]["raw"]["movement_type"] == 3 and pest[0]["ai"]["raw"]["hearing"] == 0.56)
check("old scratch truth", scratch and scratch[1]["weapon_range_m"] is None and scratch[0]["ai"]["raw"]["hearing"] == 1.0)
print("FAILS", fails)
sys.exit(0 if fails == 0 else 1)
