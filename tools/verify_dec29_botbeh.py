#!/usr/bin/env python3
"""Dec29 bot-behavior audit verifier (independent).
Usage: verify_dec29_botbeh.py <staged_dll> <live_dll> <harness_exe> <src_dir>
Bad control = live 46D5011C must FAIL harness."""
import os, subprocess, sys
staged, live, harness, src = sys.argv[1:5]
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
ev = open(os.path.join(src, "EvaderDriver.cs"), encoding="utf-8-sig").read()
check("no BrakingSpeed call sites left in driver legs",
      ev.count("BrakingSpeed(") == 1, "count=%d" % ev.count("BrakingSpeed("))
check("DriveKind gap distance", "GapDistM(dist," in ev)
check("flee band attack speed", "MOVE_RELATIVE flee band: goal" in ev)
ra = open(os.path.join(src, "RobotAi.cs"), encoding="utf-8-sig").read()
check("fire angle applied", "robot.AI_fire_angle" in ra and "D3Difficulty.FireAngleDeg" in ra)
mc = open(os.path.join(src, "MatcenD3Consumer.cs"), encoding="utf-8-sig").read()
check("matcen clamp gone", "interval > 10f" not in mc and "Math.Max(0.5f" not in mc)
sw = open(os.path.join(src, "SurfaceWalker.cs"), encoding="utf-8-sig").read()
check("walker flee band speed", "FleeBandSpeed" in sw)
# bolts locked: BotWeapons untouched is a git-diff check by caller;
# here assert no bolt visual constants in changed files
for name, txt in (("EvaderDriver", ev), ("RobotAi", ra), ("Matcen", mc), ("Walker", sw)):
    check(name + " no bolt tint/visual", "_CoreColor" not in txt)
print("FAILS", fails)
sys.exit(0 if fails == 0 else 1)
