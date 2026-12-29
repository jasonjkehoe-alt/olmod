#!/usr/bin/env python3
"""Dec29 Tubbs charge verifier (independent).
Usage: verify_dec29_tubbs.py <staged_dll> <live_dll> <harness_exe> <src_dir>
Bad control = live BFF8D478 must FAIL harness (no
ChargeSpeed/AccelScaleFor) + source checks."""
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
check("ChargeSpeed pure decision", "internal static float ChargeSpeed" in ev)
check("AccelScaleFor pure decision", "internal static float AccelScaleFor" in ev)
check("DriveKind approach uses ChargeSpeed",
      "EvaderDriver.ChargeSpeed(" in ev and "m_meleeEligible" in ev)
check("Steer acc_scale applied", "m_accel * accScale" in ev)
check("BrakingSpeed retained for band kinds",
      ev.count("BrakingSpeed(") >= 3)
# No per-bot fudge: no gname literal in the charge path
check("no Tubbs literal in EvaderDriver", "Tubbs" not in ev.split("ChargeSpeed")[1].split("AccelScaleFor")[0])
print("FAILS", fails)
sys.exit(0 if fails == 0 else 1)
