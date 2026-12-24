#!/usr/bin/env python3
"""Dec 24 2026 L5/L6 comb slice verifier, stage-only.

Fix (general, script-state families): aGoalFailed,
aFailLevel, aMatcenSetState, aMatcenSetEnableState,
aTurnOnSpew, aTurnOffSpew, aAISetTarget (record-only),
qGoalFailed guard atom. Entry: L5 reactor chain dead
(goals 0-4 inactive, matcen script control dropped,
fail-count guards unevaluable), L6 boss matcens could
produce before Dallas enables them.
Bad control = deployed DLL 1daf8c99 + deployed sidecars:
harness must FAIL there, pass on staged. Independent
checks: raw counts in staged vs deployed sidecars x15
(no lost active), L1/L4 second cases, harmony targets,
smoke bind L4/L5/L6 staged sidecars, comb ratchet
staged pass / deployed fail. Nothing deployed.
ASCII only.
"""
import collections
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile

FAILS = []
CHECKS = [0]


def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-64s %s %s" % (name, "PASS" if ok else "FAIL",
                             detail))
    if not ok:
        FAILS.append(name)


def sha256(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""):
            h.update(c)
    return h.hexdigest()


PROG = r"C:\ProgramData\Revival\Overload"
STAGED = r"D:\dec24-overnight-integrate-staged"
MANAGED = (r"C:\Program Files (x86)\Steam\steamapps"
           r"\common\Overload\Overload_Data\Managed")
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
LIVE_DLL = (r"C:\Program Files (x86)\Steam\steamapps\common"
            r"\Overload\olmod-0.5.14\GameMod.dll")
NEW_OPS = ("goal_fail", "fail_level", "matcen_state",
           "matcen_enable", "spew_on", "spew_off",
           "ai_set_target")


def load(d, n):
    return json.load(open(os.path.join(
        d, "d3_sp_level%02d-sidecar.json" % n),
        encoding="utf-8-sig"))


def run_harness(harness_exe, dll):
    d = tempfile.mkdtemp(prefix="l5l6_dll_")
    dst = os.path.join(d, "GameMod.dll")
    shutil.copyfile(dll, dst)
    harmony = os.path.join(
        r"C:\Program Files (x86)\Steam\steamapps\common"
        r"\Overload\olmod-0.5.14", "0Harmony.dll")
    if os.path.exists(harmony):
        shutil.copyfile(harmony,
                        os.path.join(d, "0Harmony.dll"))
    for name in os.listdir(MANAGED):
        if name.startswith("UnityEngine") and \
                name.endswith(".dll"):
            shutil.copyfile(os.path.join(MANAGED, name),
                            os.path.join(d, name))
    r = subprocess.run([harness_exe, dst],
                       capture_output=True, text=True,
                       errors="replace", timeout=300)
    return r.returncode, r.stdout + r.stderr


def main():
    staged_dll = os.path.join(STAGED, "GameMod.dll")
    print("staged %s sha256 %s" % (
        staged_dll, sha256(staged_dll)))
    print("live   %s sha256 %s" % (LIVE_DLL, sha256(LIVE_DLL)))
    check("deployed DLL is 1daf8c99 bad control",
          sha256(LIVE_DLL).startswith("1daf8c99"))
    check("staged DLL differs from deployed",
          sha256(staged_dll) != sha256(LIVE_DLL))
    raw = open(staged_dll, "rb").read()
    for needle in ("goal_fail", "fail_level", "matcen_state",
                   "spew_on", "ai_set_target",
                   "OBJECTIVE FAILED", "MISSION FAILED"):
        check("staged strings: " + needle,
              needle.encode("utf-16le") in raw)

    # Campaign x15: no previously active action lost.
    for n in range(1, 16):
        live = load(PROG, n)["script_state"]
        staged = load(os.path.join(STAGED, "sidecars"),
                      n)["script_state"]

        def key(a):
            return (a["script"], a["op"], a["args"])
        la = collections.Counter(
            key(a) for a in live["actions"]
            if a["consumer_active"])
        sa = collections.Counter(
            key(a) for a in staged["actions"]
            if a["consumer_active"])
        lost = [k for k in la if sa[k] < la[k]]
        check("L%d no lost active actions" % n, not lost,
              "live %d/%d staged %d/%d" % (
                  len(live["actions"]),
                  live["consumer_active_count"],
                  len(staged["actions"]),
                  staged["consumer_active_count"]))

    def ops(n):
        acts = load(os.path.join(STAGED, "sidecars"),
                    n)["script_state"]["actions"]
        return acts, collections.Counter(
            a["op"] for a in acts if a["op"] in NEW_OPS)

    acts, c = ops(5)
    check("L5 goal_fail x6 active physical",
          c["goal_fail"] == 6 and all(
              a["consumer_active"] and a["physical_active"]
              for a in acts if a["op"] == "goal_fail"))
    titles = sorted((a.get("extra") or {}).get("goal_name")
                    for a in acts if a["op"] == "goal_fail")
    check("L5 goal_fail titles bind by name",
          titles == ["Keep 3 of the 5 reactors alive",
                     "Keep Reactor 1 Alive",
                     "Keep Reactor 2 Alive",
                     "Keep Reactor 3 Alive",
                     "Keep Reactor 4 Alive",
                     "Keep Reactor 5 Alive"], str(titles))
    check("L5 fail_level x1 + matcen_state x3 active",
          c["fail_level"] == 1 and c["matcen_state"] == 3)
    check("L5 ai_set_target x8 record-only honest",
          c["ai_set_target"] == 8 and all(
              a["consumer_active"] and
              not a["physical_active"]
              for a in acts if a["op"] == "ai_set_target"))
    qf = [a for a in acts for cond in
          (a.get("guard_conditions") or [])
          if cond["kind"] == "goal_failed"]
    check("L5 qGoalFailed guards x5 now active",
          len(qf) == 5 and all(a["consumer_active"]
                               for a in qf))
    spew = [a for a in acts if a["op"] == "spew_on"]
    # Integrated Dec 24: L4 fire carrier makes flame spew
    # toggles physical too (smoke 7/8/10/13 + fire 0-6/41);
    # physical count must equal smoke+fire effect count.
    phys_fx = (0, 1, 2, 3, 4, 5, 6, 7, 8, 10, 13, 41)
    check("L5 spew_on x9, smoke+fire physical",
          len(spew) == 9 and sum(
              1 for a in spew if a["physical_active"]) == sum(
              1 for a in spew
              if (a.get("extra") or {}).get("spew_effect")
              in phys_fx)
          and sum(1 for a in spew
                  if a["physical_active"]) > 1)

    acts, c = ops(6)
    check("L6 matcen enable/state x12 active physical",
          c["matcen_enable"] == 8 and
          c["matcen_state"] == 4 and all(
              a["consumer_active"] and a["physical_active"]
              for a in acts
              if a["op"].startswith("matcen")))
    boss = [a for a in acts
            if a["op"] == "matcen_enable"
            and a["route"] == "level_start"
            and a["value"] == 0]
    check("L6 entry: boss matcens disabled at start",
          len(boss) == 2, str(
              [(a.get("extra") or {}).get("matcen_name")
               for a in boss]))
    check("L6 spew_on x8 all smoke physical",
          c["spew_on"] == 8 and all(
              a["physical_active"] for a in acts
              if a["op"] == "spew_on"))

    # Second cases: L1 control + L4.
    acts, c = ops(1)
    check("L1 second case matcen+spew, all active",
          c["matcen_enable"] == 1 and
          c["matcen_state"] == 1 and c["spew_on"] == 14 and
          c["spew_off"] == 24 and all(
              a["consumer_active"] for a in acts
              if a["op"] in NEW_OPS))
    acts, c = ops(4)
    check("L4 second case matcen x14 spew x11 active",
          c["matcen_enable"] == 8 and
          c["matcen_state"] == 6 and c["spew_on"] == 11
          and all(a["consumer_active"] for a in acts
                  if a["op"] in NEW_OPS))

    # Harness staged pass / deployed fail.
    here = os.path.dirname(os.path.abspath(__file__))
    src = os.path.join(
        here, "verify_l5l6_comb_dec24_harness.cs")
    exe = os.path.join(tempfile.mkdtemp(prefix="l5l6_h_"),
                       "harness.exe")
    cmd = [CSC, "/nologo", "/out:" + exe]
    for r in ("UnityEngine.dll", "Assembly-CSharp.dll"):
        p = os.path.join(MANAGED, r)
        if os.path.exists(p):
            cmd.append("/reference:" + p)
    cmd.append(src)
    r = subprocess.run(cmd, capture_output=True, text=True,
                       errors="replace", timeout=300)
    check("harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-400:])
    if r.returncode == 0:
        rc, out = run_harness(exe, staged_dll)
        print(out)
        check("harness staged DLL PASS", rc == 0)
        rc, out = run_harness(exe, LIVE_DLL)
        print(out)
        check("harness deployed bad control FAILS", rc != 0)

    # Harmony targets on staged DLL.
    hsrc = os.path.join(here,
                        "verify_harmony_targets_harness.cs")
    if os.path.exists(hsrc):
        hexe = os.path.join(
            tempfile.mkdtemp(prefix="l5l6_harm_"),
            "harmony.exe")
        cmd = [CSC, "/nologo", "/out:" + hexe]
        for r in ("UnityEngine.dll", "Assembly-CSharp.dll"):
            p = os.path.join(MANAGED, r)
            if os.path.exists(p):
                cmd.append("/reference:" + p)
        cmd.append(hsrc)
        r = subprocess.run(cmd, capture_output=True,
                           text=True, errors="replace",
                           timeout=300)
        if r.returncode == 0:
            rc, out = run_harness(hexe, staged_dll)
            print(out[-2000:])
            check("harmony targets staged FAILS 0", rc == 0)
        else:
            check("harmony harness compiles", False,
                  (r.stdout + r.stderr)[-400:])

    print("CHECKS %d FAILS %d %s" % (
        CHECKS[0], len(FAILS), FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
