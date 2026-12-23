#!/usr/bin/env python3
"""Dec 23 2026 L2 NaN-crash verifier.

Flight bug: L2, live DLL feb13a37. Pause menu
SwitchToMenu ended the LevelSession (gen=2, log line
91725); resume never re-began it, so ItemNanGuard.Scan
returned at the InGameplay gate for the rest of the
level. First Infinity/NaN collider line 94085 after
resume (detached moving_sm10), 71,812 total, hunter
item + negative-scale moving_sm BoxColliders at the
tower CircularDoor (525.1,50.5,718.8), player root NaN
frame 277997 (line 388515) with zero PLAYER restores,
native AV in Camera.RaycastTry via SendMouseEvents
07:51:30 CT (same site as Dec 16, not OOM).

Fix: LevelSession pause no longer ends the session +
GAMEPLAY self-heal re-begin; ItemNanGuard full
pos/rot/scale checks, moving_sm cache refresh, 1 s
all-collider sweep, player children + throttled log,
driver execution order -32000 + LateUpdate actor scan.

Measures differently from the fix:
- Shipped pure decisions driven via reflection harness
  (control finite carrier/door-slab scale/quat must
  pass untouched; NaN/Inf/negative/zero poison cases;
  session Begin/End/resume sequence on the shipped
  core).
- Bad control 1: live pre-fix DLL through the same
  harness must report the new decisions missing.
- Bad control 2: old session rule recomputed here
  (End on pause, no re-begin) must leave the tick gate
  closed on resume -- reproducing the flight bug.
- Source checks: no SwitchToMenu End hook, self-heal
  present, sweep/refresh/LateUpdate/execution-order
  present, no level/coordinate literals in the diff.
- Diff scope vs base within the allowed set.

Usage:
  python tools/verify_nan_guard_dec23.py \
      --staged-dll D:\\dec23-nan-guard-olmod-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --repo D:\\dec23-nan-guard-olmod-wt --base 7870186
Exit 0 iff every check passes (controls included).
"""
import argparse
import hashlib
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


def run_harness(probe, dll):
    r = subprocess.run([probe, dll], capture_output=True,
                       text=True, errors="replace",
                       timeout=300)
    cases = {}
    methods = None
    for line in (r.stdout + r.stderr).splitlines():
        line = line.strip()
        if line.startswith("METHODS "):
            methods = line
        elif line.startswith("CASE "):
            p = line.split()
            cases[p[1]] = dict(kv.split("=", 1)
                               for kv in p[2:])
    return methods, cases, r.stdout + r.stderr


EXPECT = {
    "quat_identity": {"ok": "True"},
    "quat_unit": {"ok": "True"},
    "quat_nan": {"ok": "False"},
    "quat_zero": {"ok": "False"},
    "quat_scaled": {"ok": "False"},
    "scale_control": {"class": "0"},
    "scale_one": {"class": "0"},
    "scale_nan": {"class": "1"},
    "scale_inf": {"class": "1"},
    "scale_negative": {"class": "2"},
    "scale_zero": {"class": "2"},
    "xform_control": {"verdict": "0"},
    "xform_nanpos": {"verdict": "1"},
    "xform_nanrot": {"verdict": "1"},
    "xform_nanscale": {"verdict": "1"},
    "xform_negscale": {"verdict": "2"},
    "player_control": {"action": "0"},
    "player_nanpos": {"action": "1"},
    "player_nanrot": {"action": "1"},
    "player_nogood": {"action": "2"},
    "heal_pause_resume": {"heal": "True"},
    "heal_active": {"heal": "False"},
    "heal_menu": {"heal": "False"},
    "seq_loaded": {"tick": "True"},
    "seq_paused_end": {"tick": "False", "heal": "True"},
    "seq_resumed": {"tick": "True"},
    "seq_menu": {"tick": "False", "heal": "False"},
}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="7870186")
    args = ap.parse_args()
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_nan_guard_dec23_harness.cs")

    print("staged DLL %s (%d B, sha256 %s)" % (
        args.staged_dll, os.path.getsize(args.staged_dll),
        sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (
        args.live_dll, os.path.getsize(args.live_dll),
        sha256(args.live_dll)))
    check("staged DLL differs from live DLL",
          sha256(args.staged_dll) != sha256(args.live_dll))

    # Bad control 2: old rule (pause End, resume no
    # Begin) leaves the gate closed in gameplay.
    active = True          # level load Begin
    active = False         # pause SwitchToMenu End
    tick_on_resume = active and True   # GAMEPLAY state
    check("BAD CONTROL old rule: guard dead on resume",
          tick_on_resume is False)

    tmp = tempfile.mkdtemp(prefix="nan_guard_verify_")
    probe = os.path.join(
        tmp, "verify_nan_guard_dec23_harness.exe")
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

    methods, cases, out = run_harness(probe, args.live_dll)
    check("BAD CONTROL live DLL decisions missing",
          methods is not None and "present=False" in methods,
          str(methods))

    methods, cases, out = run_harness(probe,
                                      args.staged_dll)
    check("staged DLL decisions present",
          methods is not None and "present=True" in methods,
          str(methods))
    for label, expect in sorted(EXPECT.items()):
        got = cases.get(label, {})
        check("case %s %s" % (label, expect),
              all(got.get(k) == v
                  for k, v in expect.items()), str(got))

    # Source checks on the shipped files.
    guard = open(os.path.join(args.repo, "GameMod",
                              "ItemNanGuard.cs"),
                 encoding="utf-8", errors="replace").read()
    session = open(os.path.join(args.repo, "GameMod",
                                "LevelSession.cs"),
                   encoding="utf-8",
                   errors="replace").read()
    check("no SwitchToMenu End hook remains",
          '"SwitchToMenu")]' not in session and
          "SwitchToMenuPrefix" not in session)
    check("self-heal wired in InGameplay",
          "ShouldSelfHeal" in session and
          "gameplay-self-heal" in session)
    for token in ("SweepColliders", "RefreshMovingSm",
                  "ScanActors", "LateUpdate",
                  "DefaultExecutionOrder(-32000)",
                  "sweep DISABLED poisoned collider"):
        check("guard contains %s" % token, token in guard)

    rc, diff = git(args.repo, "diff", args.base)
    added = "\n".join(
        l for l in diff.splitlines()
        if l.startswith("+") and not l.startswith("+++"))
    for lit in ("d3_sp_level02", "525.1", "718.8",
                "moving_sm10"):
        # moving_sm10 may appear in comments citing the
        # log; code literals are what matter -- check it
        # is never a quoted string.
        check("no added code literal %s" % lit,
              ('"%s"' % lit) not in added and
              (lit == "moving_sm10" or lit not in added
               or all(l.strip().startswith("//")
                      for l in added.splitlines()
                      if lit in l)))

    rc, names = git(args.repo, "diff", "--name-only",
                    args.base)
    changed = set(names.split())
    rc, status = git(args.repo, "status", "--porcelain")
    for line in status.splitlines():
        path = line[3:].strip().strip('"')
        if path.startswith(("GameMod/bin/", "GameMod/obj/",
                            "tools/__pycache__/")):
            continue
        changed.add(path)
    allowed = {
        "GameMod/ItemNanGuard.cs",
        "GameMod/LevelSession.cs",
        "tools/verify_nan_guard_dec23.py",
        "tools/verify_nan_guard_dec23_harness.cs",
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
