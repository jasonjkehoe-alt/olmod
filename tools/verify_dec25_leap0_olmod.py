#!/usr/bin/env python3
"""Dec 25 Leap 0 slice B verifier (OLMod).

Executes, on DarkCort:
 1. GuideBot regression harness against the staged DLL
    (must PASS) and the live ee72ca7 DLL 70DE0FBD as bad
    control (must FAIL: invariant methods + finalizer do
    not exist there; the harness also reproduces the stock
    caller IndexOutOfRange on the L3 log state).
 2. V4 Harmony/lifecycle reflection audit against the
    staged DLL (patch targets resolve; stacked-method
    priority contract list; lifecycle patches without an
    explicit priority are named WARNs).
No source grepping. ASCII only.
Usage: verify_dec25_leap0_olmod.py --dll STAGED [--old-dll LIVE]
"""
import argparse
import os
import subprocess
import sys
import tempfile

CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
MANAGED = (r"C:\Program Files (x86)\Steam\steamapps\common"
           r"\Overload\Overload_Data\Managed")
TOOLS = os.path.dirname(os.path.abspath(__file__))
FAILS = []


def check(label, ok, detail=""):
    print("  %-58s %s %s" % (label,
          "PASS" if ok else "FAIL", detail))
    if not ok:
        FAILS.append(label)


def build(src, tmp, name):
    exe = os.path.join(tmp, name)
    r = subprocess.run(
        [CSC, "/nologo", "/out:" + exe,
         "/reference:" + os.path.join(
             MANAGED, "Assembly-CSharp.dll"),
         "/reference:" + os.path.join(
             MANAGED, "UnityEngine.dll"),
         "/reference:" + os.path.join(
             MANAGED, "UnityEngine.CoreModule.dll"),
         os.path.join(TOOLS, src)],
        capture_output=True, text=True, errors="replace")
    check(name + " compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-300:])
    return exe if r.returncode == 0 else None


def run(exe, dll):
    r = subprocess.run([exe, dll], capture_output=True,
                       text=True, errors="replace",
                       timeout=300)
    print(r.stdout)
    if r.stderr.strip():
        print(r.stderr[-1000:])
    return r.returncode, r.stdout


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dll", required=True)
    ap.add_argument("--old-dll", default=(
        r"C:\Program Files (x86)\Steam\steamapps\common"
        r"\Overload\olmod-0.5.14\GameMod.dll"))
    args = ap.parse_args()
    tmp = tempfile.mkdtemp(prefix="leap0_")
    gb = build("verify_dec25_leap0_guidebot_harness.cs",
               tmp, "leap0_guidebot.exe")
    v4 = build("verify_dec25_leap0_v4_harness.cs",
               tmp, "leap0_v4.exe")
    if gb:
        rc, out = run(gb, os.path.abspath(args.dll))
        check("guidebot harness staged FAILS 0", rc == 0)
        rc_old, out_old = run(gb, os.path.abspath(
            args.old_dll))
        check("guidebot harness bad control (live "
              "70DE0FBD) FAILS", rc_old != 0 and
              "LEAP0 GUIDEBOT HARNESS FAILS 0" not in out_old)
    if v4:
        rc, out = run(v4, os.path.abspath(args.dll))
        check("V4 harmony targets resolve FAILS 0", rc == 0)
    print("LEAP0 OLMod VERIFIER FAILS: %d" % len(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
