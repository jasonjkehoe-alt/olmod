#!/usr/bin/env python3
"""Dec 23 2026 cartridge place-guard verifier.

Jason flight ~08:46 CT, L3 upload centre, live DLL
fc363218: cartridge acquired, Place goal completed
by proximity, script 48 place branch guard-skipped,
flag 9 never set, DataTransferSwitch root 60 guard
held on 25 shots, Super Thief never stole. Flying
back into the holder did not re-fire placing.

Root cause (code + deployed sidecar): script 48 is
Dallas if/else -- guarded place branch
(event_distance < 6 m to holder) + unconditional
else (ghost + inv_add, keep item). PollRoots EVT_USE
auto-use used any-action RootGuardPasses, which the
else branch always satisfies, so the root fired and
was consumed at acquire time far from the holder.
LevelGoals proximity also completed the Place goal
at the cartridge spawn, pre-empting the script.

Fix: guarded-branch pre-check for EVT_USE roots
(RootGuardPassesUse), heal-on-load un-fire for a
consumed use root whose place markers never landed
with the item still in inventory, LevelGoals
proximity defers to a Dallas script that completes
the goal itself. Universal: census of deployed
sidecars for the same EVT_USE mixed shape.

Independent checks (not the fix's own sampling):
- Harness drives shipped ScheduleRoot/Apply chain
  acquire(far) -> holder -> switch on both DLLs.
  Bad control live DLL must FAIL (precheck passes
  far, flag9 never set, switch held); staged passes.
- Sidecar shapes asserted from deployed JSON here,
  separately from harness constants.
- Census all 15 deployed sidecars: EVT_USE mixed
  roots listed; every EVT_USE goal event whose
  script completes the goal is proximity-deferred
  by construction (source check).
- Source: no level/coordinate literals added;
  diff scope vs base within allowed set.

Usage:
  python tools/verify_cartguard_dec23.py \
      --staged-dll D:\\dec23-cartguard-olmod-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --repo D:\\dec23-cartguard-olmod-wt --base d76961b
Exit 0 iff every check passes (controls included).
"""
import argparse
import collections
import glob
import hashlib
import json
import os
import subprocess
import sys
import tempfile

FAILS = []
CHECKS = [0]


def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-68s %s %s" % (name, "PASS" if ok else "FAIL",
                              detail))
    if not ok:
        FAILS.append(name)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def git(repo, *args):
    r = subprocess.run(["git", "-C", repo] + list(args),
                       capture_output=True, text=True,
                       errors="replace")
    return r.returncode, r.stdout


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="d76961b")
    args = ap.parse_args()
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_cartguard_dec23_harness.cs")

    print("staged DLL %s (%d B, sha256 %s)" % (
        args.staged_dll, os.path.getsize(args.staged_dll),
        sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (
        args.live_dll, os.path.getsize(args.live_dll),
        sha256(args.live_dll)))
    check("staged DLL differs from live DLL",
          sha256(args.staged_dll) != sha256(args.live_dll))

    # --- Independent sidecar shape + census.
    sidecars = sorted(glob.glob(
        r"C:\ProgramData\Revival\Overload"
        r"\d3_sp_level*-sidecar.json"))
    check("census: 15 deployed sidecars",
          len(sidecars) == 15, "%d" % len(sidecars))
    mixed_use = []
    for path in sidecars:
        tag = os.path.basename(path)[:14]
        d = json.load(open(path, encoding="utf-8"))
        roots = collections.defaultdict(list)
        for a in d["script_state"]["actions"]:
            if a.get("script") == a.get("root_script") \
                    and a.get("route") != "timer":
                roots[(a["root_script"],
                       a.get("root_event"),
                       a.get("root_name"))].append(a)
        for (r, ev, name), aa in sorted(roots.items()):
            g = [a for a in aa if a.get("guard_conditions")]
            u = [a for a in aa
                 if not a.get("guard_conditions")]
            if ev == "EVT_USE" and g and u:
                mixed_use.append("%s:%s %s" % (tag, r, name))
    print("  EVT_USE mixed guarded+else roots: %s"
          % ", ".join(mixed_use))
    check("census: L3 script48 in mixed EVT_USE set",
          any("level03" in m and ":48" in m
              for m in mixed_use))
    check("census: pattern spans >1 level (universal)",
          len(set(m.split(":")[0] for m in mixed_use)) >= 3,
          str(mixed_use))

    d3 = json.load(open(
        r"C:\ProgramData\Revival\Overload"
        r"\d3_sp_level03-sidecar.json", encoding="utf-8"))
    a48 = [a for a in d3["script_state"]["actions"]
           if a.get("script") == 48]
    guarded48 = [a for a in a48 if a.get("guard_conditions")]
    else48 = [a for a in a48
              if not a.get("guard_conditions")]
    check("sidecar L3 s48 guarded place branch: "
          "flag_set 9 + goal_complete",
          any(a["op"] == "flag_set" and a["index"] == 9
              for a in guarded48) and
          any(a["op"] == "goal_complete"
              for a in guarded48))
    check("sidecar L3 s48 unconditional else: inv_add",
          any(a["op"] == "inv_add" for a in else48))
    dist = [c for a in guarded48
            for c in a["guard_conditions"]
            if c["kind"] == "event_distance"]
    check("sidecar L3 s48 distance guard 6 m to holder",
          bool(dist) and abs(dist[0]["value"] - 6.0) < 0.01
          and abs(dist[0]["pos"][0] - 519.4) < 1.0,
          str(dist[:1]))
    a60 = [a for a in d3["script_state"]["actions"]
           if a.get("script") == 60]
    check("sidecar L3 s60 guard reads flag 9",
          any(c["kind"] == "flag" and c["index"] == 9
              for a in a60
              for c in a.get("guard_conditions", [])))
    place_goal = [g for g in d3["goals"]
                  if g["title"].startswith("Place")][0]
    check("sidecar Place goal proximity event is s48 "
          "EVT_USE at cartridge spawn (pre-empt shape)",
          place_goal["completion_events"][0]["script"] == 48
          and place_goal["completion_events"][0]
          ["script_event"] == "EVT_USE")

    # --- Harness on both DLLs.
    tmp = tempfile.mkdtemp(prefix="cartguard_verify_")
    probe = os.path.join(tmp, "cartguard_harness.exe")
    managed = (r"C:\Program Files (x86)\Steam\steamapps"
               r"\common\Overload\Overload_Data\Managed")
    csc = (r"C:\Windows\Microsoft.NET\Framework64"
           r"\v4.0.30319\csc.exe")
    r = subprocess.run(
        [csc, "/nologo", "/out:" + probe,
         "/reference:" + os.path.join(
             managed, "Assembly-CSharp.dll"),
         "/reference:" + os.path.join(
             managed, "UnityEngine.dll"),
         "/reference:" + os.path.join(
             managed, "UnityEngine.CoreModule.dll"),
         harness_src],
        capture_output=True, text=True, errors="replace",
        timeout=300)
    check("harness compiles",
          r.returncode == 0 and os.path.exists(probe),
          (r.stdout + r.stderr)[-500:])

    def run(dll):
        rr = subprocess.run([probe, dll],
                            capture_output=True, text=True,
                            errors="replace", timeout=300)
        return rr.returncode, rr.stdout + rr.stderr

    rc, out = run(args.live_dll)
    print("--- BAD CONTROL live DLL ---\n" + out)
    check("BAD CONTROL live DLL chain FAILS "
          "(guard held, flag never set)",
          rc != 0 and "fixed=False" in out and
          "precheck_far passes=True" in out and
          "switch_guard passes=False" in out)

    rc, out = run(args.staged_dll)
    print("--- STAGED DLL ---\n" + out)
    check("staged DLL chain passes end-to-end",
          rc == 0 and "fixed=True" in out and
          "FAILS: 0" in out)

    # --- Source checks.
    ss = open(os.path.join(args.repo, "GameMod",
                           "ScriptState.cs"),
              encoding="utf-8", errors="replace").read()
    lg = open(os.path.join(args.repo, "GameMod",
                           "LevelGoals.cs"),
              encoding="utf-8", errors="replace").read()
    for token in ("RootGuardPassesUse",
                  "UseRootHealNeeded",
                  "HealSoftLockedUseRoots",
                  "HEAL soft-locked use"):
        check("ScriptState contains %s" % token,
              token in ss)
    check("heal wired on both restore paths + poll",
          ss.count("HealSoftLockedUseRoots();") >= 3,
          "%d call sites"
          % ss.count("HealSoftLockedUseRoots();"))
    check("LevelGoals proximity defers to Dallas "
          "goal_complete script",
          "ScriptCompletesGoal" in lg)

    rc, diff = git(args.repo, "diff", args.base)
    added = "\n".join(
        l for l in diff.splitlines()
        if l.startswith("+") and not l.startswith("+++"))
    for lit in ("d3_sp_level03", "519.4", "740.7",
                "Original Cartridge", "DataTransferSwitch"):
        check("no added code literal %s" % lit,
              ('"%s"' % lit) not in added)

    rc, names = git(args.repo, "diff", "--name-only",
                    args.base)
    changed = set(names.split())
    rc, status = git(args.repo, "status", "--porcelain")
    for line in status.splitlines():
        path = line[3:].strip().strip('"')
        if path.startswith(("GameMod/bin/", "GameMod/obj/",
                            "tools/__pycache__/",
                            "build.log")):
            continue
        changed.add(path)
    allowed = {
        "GameMod/ScriptState.cs",
        "GameMod/LevelGoals.cs",
        "tools/verify_cartguard_dec23.py",
        "tools/verify_cartguard_dec23_harness.cs",
    }
    check("diff scope vs %s within allowed set" % args.base,
          changed <= allowed, str(sorted(changed)))

    print("CHECKS %d FAIL %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("VERDICT FAIL: %s" % FAILS)
        return 1
    print("VERDICT PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
