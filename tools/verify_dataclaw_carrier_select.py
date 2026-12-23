#!/usr/bin/env python3
"""DataClaw carrier-selection verifier (Dec 23, 2026).

Flight bug: L1 three tower/console rooms, the DataClaw behind the
window twirled in 2 of 3. Live log (olmod PID 34236 session,
DLL feb13a37): Right claw "activated" at (730.5, 37.5, 489.7) --
not the RightSecondaryData record (719.3171, 38.0727, 507.7775).
That position is a live RAS1 (gyro bot rig, moving_sm0/sm3
children) 5.1 m from the Right console; the old FindClawCarrier
took the nearest moving_sm0 parent to the console, so the bot
beat the true claw at 24.71 m and got the spin/pump. Left and
Primary had no nearer moving_sm0 carrier at touch and matched
their records exactly (control). D3 script side was fine: scripts
12/14, 13/15, 4/7 all fired anim frame ->7/15/22.

Fix: pair the touched console with its nearest sidecar claws[]
record (SelectClawRecord), then require the moving_sm0 carrier
to sit on that record within 2 m (SelectCarrierIndex). No record
or no carrier on it = log + animate nothing (one-shot not
consumed). Universal: no level/room/name literals.

Measures differently from the fix:
- Shipped pure selectors driven offline via reflection harness
  with real L1 console/claw positions read from the live sidecar
  (not hardcoded) plus the flight-log impostor position as a
  candidate carrier, Left/Primary controls, bot-only, generic
  unnamed console/claw, no-claw-in-radius, ambiguous claw pair,
  carrier tolerance edges, null sidecar.
- Bad control 1: the LIVE DLL (pre-fix feb13a37) through the same
  harness must report the selectors missing.
- Bad control 2: the OLD algorithm (nearest candidate carrier to
  the console, recomputed here independently) on the Right case
  must pick the impostor -- reproducing the flight bug from the
  log positions. If it ever picks the claw, the test vectors no
  longer represent the bug and this verifier fails.
- Keyframe track tables byte-identical vs base (git show);
  radii read back from the staged DLL.
- Diff scope vs base: DataClawMotion.cs + D3Sidecar.cs (comment
  only) + this verifier pair.

Usage:
  python tools/verify_dataclaw_carrier_select.py \
      --staged-dll D:\\dec23-dataclaw-fix-olmod-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --repo D:\\dec23-dataclaw-fix-olmod-wt --base a41d95c \
      [--l1-sidecar "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\DLC\\d3_sp_level01-sidecar.json"]
Exit code 0 iff every check passes (controls included).
"""
import argparse
import hashlib
import json
import math
import os
import subprocess
import sys
import tempfile

FAILS = []
CHECKS = [0]

# Flight-log impostor carrier position (Dec 23 live log line
# 53588, "[DataClawMotion] Right claw activated at (730.5, 37.5,
# 489.7)"; RAS1 probe line 53527 pos (730.1, 37.4, 490.6) moving
# toward it). A test vector, not a code literal.
IMPOSTOR = [730.5, 37.5, 489.7]
# Trapdoor (mine_26) D3 positions near Left/Right consoles, from
# the live sidecar keyframes instances -- candidate carriers the
# selection must ignore even though they sit ~6 m from a console.
TRAPDOOR_LEFT = [735.8538, 31.4205, 419.3281]
TRAPDOOR_RIGHT = [735.9414, 31.42, 482.8993]


def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-70s %s %s" % (name, "PASS" if ok else "FAIL", detail))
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


def dist(a, b):
    return math.sqrt(sum((a[i] - b[i]) ** 2 for i in range(3)))


def run_harness(probe, dll, tests_path):
    r = subprocess.run([probe, dll, tests_path],
                       capture_output=True, text=True,
                       errors="replace", timeout=300)
    cases = {}
    consts = {}
    methods = None
    for line in (r.stdout + r.stderr).splitlines():
        line = line.strip()
        if line.startswith("METHODS "):
            methods = line
        elif line.startswith("CONST "):
            p = line.split()
            consts[p[1]] = p[2]
        elif line.startswith("CASE "):
            p = line.split()
            cases[p[1]] = dict(kv.split("=", 1) for kv in p[2:])
    return r.returncode, methods, consts, cases, r.stdout + r.stderr


def track_tables(text):
    # The eight keyframe table declarations, verbatim.
    out = []
    lines = text.splitlines()
    i = 0
    while i < len(lines):
        if "private static readonly float[] k" in lines[i]:
            block = [lines[i]]
            while "};" not in lines[i]:
                i += 1
                block.append(lines[i])
            out.append("\n".join(block))
        i += 1
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="a41d95c")
    ap.add_argument(
        "--l1-sidecar",
        default=r"C:\Program Files (x86)\Steam\steamapps\common"
                r"\Overload\DLC\d3_sp_level01-sidecar.json")
    args = ap.parse_args()
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_dataclaw_carrier_select_harness.cs")

    print("staged DLL %s (%d B, sha256 %s)" % (
        args.staged_dll, os.path.getsize(args.staged_dll),
        sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (
        args.live_dll, os.path.getsize(args.live_dll),
        sha256(args.live_dll)))
    check("staged DLL differs from live DLL",
          sha256(args.staged_dll) != sha256(args.live_dll))

    sidecar = json.load(open(args.l1_sidecar))
    consoles = {c["role"]: c["pos"] for c in sidecar["consoles"]}
    claws = sidecar["claws"]
    claw_pos = [c["pos"] for c in claws]
    claw_by_name = {c["name"]: i for i, c in enumerate(claws)}
    check("live L1 sidecar: 3 consoles, 3 claws",
          len(consoles) == 3 and len(claws) == 3,
          "%s %s" % (sorted(consoles), sorted(claw_by_name)))
    for role, name in (("right_console", "RightSecondaryData"),
                       ("left_console", "LeftSecondaryDataC"),
                       ("primary_console", "PrimaryDataClaw")):
        d = dist(consoles[role], claw_pos[claw_by_name[name]])
        check("live L1 %s -> %s %.2f m (inside 30, outside 2)"
              % (role, name, d), 2.0 < d < 30.0)
    d_imp = dist(consoles["right_console"], IMPOSTOR)
    check("impostor %.2f m from Right console (beats claw %.2f m)"
          % (d_imp, dist(consoles["right_console"],
                         claw_pos[claw_by_name[
                             "RightSecondaryData"]])),
          d_imp < dist(consoles["right_console"],
                       claw_pos[claw_by_name["RightSecondaryData"]]))

    right = consoles["right_console"]
    left = consoles["left_console"]
    primary = consoles["primary_console"]
    ri = claw_by_name["RightSecondaryData"]
    li = claw_by_name["LeftSecondaryDataC"]
    pi = claw_by_name["PrimaryDataClaw"]

    tests = [
        # The flight bug: impostor bot carrier nearer the console
        # than every claw. Must pair Right record, pick its carrier.
        {"label": "right_impostor", "console": right,
         "claws": claw_pos,
         "carriers": [IMPOSTOR, claw_pos[ri], claw_pos[li],
                      claw_pos[pi], TRAPDOOR_RIGHT]},
        # Controls (twirled in flight): same shape, Left/Primary.
        {"label": "left_control", "console": left,
         "claws": claw_pos,
         "carriers": [TRAPDOOR_LEFT, claw_pos[li], claw_pos[ri],
                      claw_pos[pi]]},
        {"label": "primary_control", "console": primary,
         "claws": claw_pos,
         "carriers": [claw_pos[ri], claw_pos[li], claw_pos[pi]]},
        # Bot only: pair the record, find no carrier on it,
        # animate nothing.
        {"label": "right_bot_only", "console": right,
         "claws": claw_pos, "carriers": [IMPOSTOR]},
        # Generic unnamed level: console/claw 24.71 m apart, bot
        # carrier 5 m from the console.
        {"label": "generic", "console": [0, 0, 0],
         "claws": [[24.71, 0, 0]],
         "carriers": [[5, 0, 0], [24.71, 0, 0]]},
        # No claw record in radius.
        {"label": "no_claw_in_radius", "console": [0, 0, 0],
         "claws": claw_pos, "carriers": [IMPOSTOR]},
        # Two claw records equidistant: ambiguous, animate nothing.
        {"label": "ambiguous_claws", "console": [0, 0, 0],
         "claws": [[10, 0, 0], [-10, 0, 0]],
         "carriers": [[10, 0, 0], [-10, 0, 0]]},
        # Carrier tolerance edges (2 m).
        {"label": "carrier_inside_tolerance",
         "console": [-24, 0, 0], "claws": [[0, 0, 0]],
         "carriers": [[1.9, 0, 0]]},
        {"label": "carrier_outside_tolerance",
         "console": [-24, 0, 0], "claws": [[0, 0, 0]],
         "carriers": [[2.1, 0, 0]]},
        # No bound sidecar.
        {"label": "null_sidecar", "console": right,
         "claws": None, "carriers": [claw_pos[ri]]},
    ]
    expect = {
        "right_impostor": (str(ri), "False", "1"),
        "left_control": (str(li), "False", "1"),
        "primary_control": (str(pi), "False", "2"),
        "right_bot_only": (str(ri), "False", "-1"),
        "generic": ("0", "False", "1"),
        "no_claw_in_radius": ("-1", "False", "-2"),
        "ambiguous_claws": ("-1", "True", "-2"),
        "carrier_inside_tolerance": ("0", "False", "0"),
        "carrier_outside_tolerance": ("0", "False", "-1"),
        "null_sidecar": ("-1", "False", "-2"),
    }

    # Bad control 2: old algorithm on the Right case picks the
    # impostor (index 0), reproducing the flight bug.
    carriers = tests[0]["carriers"]
    old_pick = min(range(len(carriers)),
                   key=lambda i: dist(right, carriers[i]))
    check("BAD CONTROL old nearest-to-console picks impostor",
          old_pick == 0, "old_pick=%d" % old_pick)

    tmp = tempfile.mkdtemp(prefix="claw_carrier_verify_")
    probe = os.path.join(
        tmp, "verify_dataclaw_carrier_select_harness.exe")
    managed = (r"C:\Program Files (x86)\Steam\steamapps\common"
               r"\Overload\Overload_Data\Managed")
    csc = (r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
           r"\csc.exe")
    r = subprocess.run(
        [csc, "/nologo", "/out:" + probe,
         "/reference:" + os.path.join(managed,
                                      "Assembly-CSharp.dll"),
         "/reference:" + os.path.join(managed, "UnityEngine.dll"),
         "/reference:" + os.path.join(
             managed, "UnityEngine.CoreModule.dll"),
         "/reference:" + os.path.join(managed,
                                      "Newtonsoft.Json.dll"),
         harness_src],
        capture_output=True, text=True, errors="replace",
        timeout=300)
    check("harness compiles",
          r.returncode == 0 and os.path.exists(probe),
          (r.stdout + r.stderr)[-500:])

    tests_path = os.path.join(tmp, "tests.json")
    json.dump(tests, open(tests_path, "w"))

    # Bad control 1: live (pre-fix) DLL has no selectors.
    rc, methods, consts, cases, out = run_harness(
        probe, args.live_dll, tests_path)
    check("BAD CONTROL live DLL selectors missing",
          methods is not None and "present=False" in methods,
          str(methods))

    rc, methods, consts, cases, out = run_harness(
        probe, args.staged_dll, tests_path)
    check("staged DLL selectors present",
          methods is not None and "present=True" in methods,
          str(methods))
    check("staged DLL radii: claw search 30 m, carrier tol 2 m",
          consts.get("kClawSearchRadius") == "30" and
          consts.get("kCarrierTolerance") == "2", str(consts))
    for label, (claw_idx, amb, carrier_idx) in expect.items():
        got = cases.get(label, {})
        check("case %s claw=%s amb=%s carrier=%s"
              % (label, claw_idx, amb, carrier_idx),
              got.get("clawIndex") == claw_idx and
              got.get("ambiguous") == amb and
              got.get("carrierIndex") == carrier_idx,
              str(got))

    # Keyframe tables unchanged vs base.
    rc, base_src = git(args.repo, "show",
                       args.base + ":GameMod/DataClawMotion.cs")
    check("git show base DataClawMotion.cs", rc == 0)
    work_src = open(os.path.join(
        args.repo, "GameMod", "DataClawMotion.cs"),
        encoding="utf-8", errors="replace").read()
    check("keyframe tables byte-identical vs base (%d tables)"
          % len(track_tables(base_src)),
          track_tables(base_src) == track_tables(work_src) and
          len(track_tables(base_src)) == 8)

    # Diff scope vs base (tracked + untracked, build output aside).
    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    changed = set(diff.split())
    rc, status = git(args.repo, "status", "--porcelain")
    for line in status.splitlines():
        path = line[3:].strip().strip('"')
        if path.startswith(("GameMod/bin/", "GameMod/obj/",
                            "tools/__pycache__/")):
            continue
        changed.add(path)
    allowed = {
        "GameMod/DataClawMotion.cs",
        "GameMod/D3Sidecar.cs",
        "tools/verify_dataclaw_carrier_select.py",
        "tools/verify_dataclaw_carrier_select_harness.cs",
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
