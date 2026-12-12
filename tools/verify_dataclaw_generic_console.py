#!/usr/bin/env python3
"""DataClaw generic-console variant verifier (Universal A6, Dec 11, 2026).

Audit slice A item A6: emitter eyes are universal (mine 30 consoles,
mine 21 claws) but the consumer variant required role
primary/left/right, so a claw level without those exact D3 names
(role "console") never animated. Fix: role "console" with a claws[]
record within the claw search radius plays the Left/Right 16 s
secondary track (variant 3, m_primary false); the Primary 22 s
replay stays gated to primary_console.

Measures differently from the fix:
- The shipped loader (D3Sidecar.Get) plus the shipped gate
  (VariantForConsole) are driven offline through a reflection
  harness with fake level state: the real live L1 pair (regression:
  Primary/Left/Right variants 0/1/2, positions read from the live
  sidecar, not hardcoded), a synthetic sidecar (named roles moved,
  generic console near a claw at the L1 console->claw distance
  24.71 m, generic console far from any claw, ambiguous generic
  pair), a no-claws sidecar, a radius-boundary sidecar
  (29.9 m in / 30.1 m out), and refusal cases (missing sidecar,
  duplicate named role, bad claw role) -- feature off, loud, once.
- Failing control: the LIVE DLL (pre-A6) driven through the same
  synthetic sidecar must return variant -1 for the generic-near
  console (the bug) while named roles still return 0/1/2. If the
  control ever returns 3, this verifier fails.
- Keyframe tables byte-identical vs base (git show); track
  durations and gate radii read back from the staged DLL.
- Diff scope vs base: DataClawMotion.cs + this verifier only;
  GuidebotSteering.cs diff empty (explicit).

Usage:
  python tools/verify_dataclaw_generic_console.py \
      --staged-dll D:\\universal-a6-dataclaw-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --repo D:\\universal-a6-dataclaw-wt --base 7105327 \
      [--l1-dir C:\\ProgramData\\Revival\\Overload] \
      [--build-log D:\\a6-build.log]
Exit code 0 iff every check passes (controls included).
"""
import argparse
import hashlib
import json
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile

FAILS = []
CHECKS = [0]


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
                       capture_output=True, text=True, errors="replace")
    return r.returncode, r.stdout


def run_probe(probe_exe, dll, level, level_path, seg_count, tests_path):
    cmd = [probe_exe, dll, level, level_path, str(seg_count), tests_path]
    r = subprocess.run(cmd, capture_output=True, text=True,
                       errors="replace", timeout=300)
    return r.returncode, r.stdout + r.stderr


def parse_probe(out):
    d = {"logs": [], "consoles": [], "claws": [], "gatetests": {},
         "consts": {}}
    for line in out.splitlines():
        line = line.strip()
        if line.startswith("LOG "):
            d["logs"].append(line[4:])
        elif line.startswith("CONSOLE "):
            p = line.split()
            d["consoles"].append({
                "role": p[1], "name": p[2],
                "pos": (float(p[3]), float(p[4]), float(p[5]))})
        elif line.startswith("CLAW "):
            p = line.split()
            d["claws"].append({
                "name": p[1],
                "pos": (float(p[2]), float(p[3]), float(p[4]))})
        elif line.startswith("GATETEST "):
            p = line.split()
            d["gatetests"][p[1]] = dict(kv.split("=", 1) for kv in p[2:])
        elif line.startswith("CONST "):
            p = line.split()
            d["consts"][p[1]] = p[2]
        elif line.startswith("RESULT "):
            d["result"] = line
        elif line.startswith("THREW"):
            d["threw"] = line
        elif line.startswith("LOGCOUNT"):
            d["logcount"] = int(line.split()[1])
        elif line.startswith("DATA "):
            k, v = line[5:].split("=", 1)
            d["data_" + k] = v
    return d


def dist(a, b):
    return math.sqrt(sum((a[i] - b[i]) ** 2 for i in range(3)))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="7105327")
    ap.add_argument("--l1-dir",
                    default=r"C:\ProgramData\Revival\Overload")
    ap.add_argument("--build-log", default=None)
    args = ap.parse_args()
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_dataclaw_generic_console_harness.cs")

    print("staged DLL %s (%d B, sha256 %s)" % (
        args.staged_dll, os.path.getsize(args.staged_dll),
        sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (
        args.live_dll, os.path.getsize(args.live_dll),
        sha256(args.live_dll)))
    check("staged DLL differs from live DLL",
          sha256(args.staged_dll) != sha256(args.live_dll))
    staged_bytes = open(args.staged_dll, "rb").read()
    check("staged DLL carries Generic label (UTF-16)",
          "Generic".encode("utf-16-le") in staged_bytes)
    check("staged DLL carries console role string (UTF-16)",
          "console".encode("utf-16-le") in staged_bytes)

    if args.build_log:
        log = open(args.build_log, encoding="utf-8",
                   errors="replace").read()
        check("build log: no errors", "error CS" not in log
              and ": error" not in log)
        warns = [l for l in log.splitlines() if "warning CS" in l]
        check("build log: warnings are the 17 pre-existing",
              len(warns) == 17, "%d warning lines" % len(warns))
        check("build log: no warning in DataClawMotion.cs",
              not any("DataClawMotion.cs" in l for l in warns))

    # ---- source: keyframes unchanged, variant wiring ----
    rc, claw_old = git(args.repo, "show",
                       args.base + ":GameMod/DataClawMotion.cs")
    assert rc == 0, "git show DataClawMotion base failed"
    claw_src = open(os.path.join(args.repo, "GameMod",
                                 "DataClawMotion.cs"),
                    encoding="utf-8").read()

    def keyframes(src):
        out = {}
        for tbl in ("kRotTimes", "kRotAngles", "kDyTimes", "kDyValues",
                    "kSecRotTimes", "kSecRotAngles", "kSecDyTimes",
                    "kSecDyValues"):
            m = re.search(tbl + r"\s*=\s*\{(.*?)\};", src, re.S)
            out[tbl] = re.sub(r"\s+", " ", m.group(1)).strip() if m else None
        return out
    check("keyframe tables unchanged vs base",
          keyframes(claw_old) == keyframes(claw_src) and
          all(keyframes(claw_src).values()))
    check("generic role branch present",
          'rec.Role == "console"' in claw_src)
    check("generic variant is 3 (not Primary 0)",
          "return 3;" in claw_src)
    check("m_primary only for variant 0 (generic = 16 s track)",
          "motion.m_primary = (variant == 0);" in claw_src)
    check("claw name labels generic distinctly",
          '"Generic"' in claw_src)
    check("named roles still map 0/1/2 in source",
          'rec.Role == "primary_console"' in claw_src and
          'rec.Role == "left_console"' in claw_src and
          'rec.Role == "right_console"' in claw_src)

    # ---- diff scope vs base; GuideBot untouched ----
    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    rc2, untracked = git(args.repo, "ls-files", "--others",
                         "--exclude-standard")
    changed = sorted(set(diff.split()) | set(untracked.split()))
    allowed = {"GameMod/DataClawMotion.cs",
               "tools/verify_dataclaw_generic_console.py",
               "tools/verify_dataclaw_generic_console_harness.cs"}
    check("diff scope only DataClawMotion + verifier",
          set(changed) <= allowed, "changed=%s" % changed)
    rc, gb = git(args.repo, "diff", args.base, "--",
                 "GameMod/GuidebotSteering.cs")
    check("GuidebotSteering.cs diff vs base empty", gb == "",
          "%d lines" % len(gb.splitlines()))

    # ---- live L1 pair: positions from the sidecar itself ----
    l1_sp = os.path.join(args.l1_dir, "d3_sp_level01.sp")
    l1_sidecar_path = os.path.join(args.l1_dir,
                                   "d3_sp_level01-sidecar.json")
    sidecar = json.load(open(l1_sidecar_path))
    check("live L1 sidecar binds live L1 .sp",
          sidecar["sp_sha256"] == sha256(l1_sp))
    seg_count = sidecar["sp_segment_count"]
    by_role = {r["role"]: r for r in sidecar["consoles"]}
    check("live L1 consoles are the 3 named roles",
          set(by_role) == {"primary_console", "left_console",
                           "right_console"}, str(sorted(by_role)))
    # Control measurement: each named console's nearest claw distance
    # in the real sidecar (the distance the generic gate must admit).
    for role in ("primary_console", "left_console", "right_console"):
        dmin = min(dist(by_role[role]["pos"], c["pos"])
                   for c in sidecar["claws"])
        check("live L1 %s nearest claw %.2f m inside 30 m radius"
              % (role, dmin), 20.0 < dmin < 30.0)

    tmp = tempfile.mkdtemp(prefix="a6_verify_")
    try:
        probe = os.path.join(
            tmp, "verify_dataclaw_generic_console_harness.exe")
        managed = (r"C:\Program Files (x86)\Steam\steamapps\common"
                   r"\Overload\Overload_Data\Managed")
        csc = (r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
               r"\csc.exe")
        r = subprocess.run(
            [csc, "/nologo", "/out:" + probe,
             "/reference:" + os.path.join(managed, "Assembly-CSharp.dll"),
             "/reference:" + os.path.join(managed, "UnityEngine.dll"),
             "/reference:" + os.path.join(
                 managed, "UnityEngine.CoreModule.dll"),
             "/reference:" + os.path.join(managed, "Newtonsoft.Json.dll"),
             harness_src],
            capture_output=True, text=True, errors="replace", timeout=300)
        check("harness compiles", r.returncode == 0 and
              os.path.exists(probe), (r.stdout + r.stderr)[-500:])

        def write_tests(name, tests):
            p = os.path.join(tmp, name)
            json.dump(tests, open(p, "w"))
            return p

        def gate(d, label):
            return d["gatetests"].get(label, {})

        # ---- harness: real L1 pair, staged DLL (regression) ----
        tests = write_tests("l1_tests.json", [
            {"label": "primary",
             "x": by_role["primary_console"]["pos"][0],
             "y": by_role["primary_console"]["pos"][1],
             "z": by_role["primary_console"]["pos"][2]},
            {"label": "left",
             "x": by_role["left_console"]["pos"][0],
             "y": by_role["left_console"]["pos"][1],
             "z": by_role["left_console"]["pos"][2]},
            {"label": "right",
             "x": by_role["right_console"]["pos"][0],
             "y": by_role["right_console"]["pos"][1],
             "z": by_role["right_console"]["pos"][2]},
            {"label": "faraway", "x": 0.0, "y": 0.0, "z": 0.0},
        ])
        rc, out = run_probe(probe, args.staged_dll, "d3_sp_level01",
                            l1_sp, seg_count, tests)
        d = parse_probe(out)
        check("L1 staged: no throw", d.get("threw") == "THREW False",
              d.get("threw", out[-500:]))
        check("L1 staged: data loaded, cached",
              d.get("result") == "RESULT null=False secondNull=False "
                                 "sameObject=True", d.get("result", ""))
        check("L1 staged: Primary variant 0",
              gate(d, "primary").get("variant") == "0",
              str(gate(d, "primary")))
        check("L1 staged: Left variant 1",
              gate(d, "left").get("variant") == "1",
              str(gate(d, "left")))
        check("L1 staged: Right variant 2",
              gate(d, "right").get("variant") == "2",
              str(gate(d, "right")))
        check("L1 staged: faraway variant -1, not ambiguous",
              gate(d, "faraway").get("variant") == "-1" and
              gate(d, "faraway").get("ambiguous") == "False",
              str(gate(d, "faraway")))
        check("staged DLL durations: Primary 22 s, secondary 16 s",
              d["consts"].get("kDuration") == "22" and
              d["consts"].get("kSecDuration") == "16",
              str(d["consts"]))
        check("staged DLL radii: gate 5 m, claw search 30 m",
              d["consts"].get("kGateRadius") == "5" and
              d["consts"].get("kClawSearchRadius") == "30",
              str(d["consts"]))

        # ---- synthetic sidecars ----
        def synth_sidecar(consoles, claws):
            s = json.loads(json.dumps(sidecar))
            s["level_tag"] = "synth_level"
            s["sp_file"] = "synth_level.sp"
            s["sp_segment_count"] = 999
            s["consoles"] = consoles
            s["claws"] = claws
            s["alarm"] = None
            # Keep other sections valid under 999 segments (2b-2 recipe).
            s["swatters"] = [
                {"role": "swatter", "pos": [1.0, 2.0, 3.0],
                 "segnum": 4, "enemy_type": "GRUNTA",
                 "skin_prefab": "entity_enemy_Swatter"}]
            return s

        def console(role, name, pos, seg):
            return {"role": role, "name": name, "pos": pos,
                    "segnum": seg, "mine_index": 30,
                    "d3_type": "Consoleturnonswitch"}

        def claw(name, pos, seg):
            return {"role": "dataclaw", "name": name, "pos": pos,
                    "segnum": seg, "mine_index": 21,
                    "d3_type": "Dataclaw"}

        def run_synth(name, s, tests_list, dll=None):
            case_dir = os.path.join(tmp, name)
            os.makedirs(case_dir)
            sp = os.path.join(case_dir, "synth_level.sp")
            open(sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
            if s is not None:
                s = json.loads(json.dumps(s))
                s["sp_sha256"] = sha256(sp)
                json.dump(s, open(os.path.join(
                    case_dir, "synth_level-sidecar.json"), "w"))
            tp = write_tests(name + "_tests.json", tests_list)
            rc, out = run_probe(probe, dll or args.staged_dll,
                                "synth_level", sp, 999, tp)
            return parse_probe(out), out

        named = [
            console("primary_console", "SynthPrimary",
                    [10.5, 20.25, 30.75], 5),
            console("left_console", "SynthLeft", [-40.0, 5.0, 90.0], 6),
            console("right_console", "SynthRight",
                    [100.0, 100.0, 100.0], 7),
        ]
        # Generic near claw at 24.71 m (the measured L1 distance),
        # generic far from any claw, ambiguous generic pair.
        s1 = synth_sidecar(
            named + [
                console("console", "SynthGenericNear",
                        [200.0, 0.0, 0.0], 8),
                console("console", "SynthGenericFar",
                        [500.0, 0.0, 0.0], 9),
                console("console", "SynthAmbA", [300.0, 0.0, 0.0], 10),
                console("console", "SynthAmbB", [302.0, 0.0, 0.0], 11),
            ],
            [claw("SynthClaw", [224.71, 0.0, 0.0], 12)])
        s1_tests = [
            {"label": "primary", "x": 10.5, "y": 20.25, "z": 30.75},
            {"label": "left", "x": -40.0, "y": 5.0, "z": 90.0},
            {"label": "right", "x": 100.0, "y": 100.0, "z": 100.0},
            {"label": "generic_near", "x": 200.0, "y": 0.0, "z": 0.0},
            {"label": "generic_far", "x": 500.0, "y": 0.0, "z": 0.0},
            {"label": "ambiguous", "x": 301.0, "y": 0.0, "z": 0.0},
            {"label": "faraway", "x": 0.0, "y": 0.0, "z": 0.0},
        ]
        d, out = run_synth("synth_generic", s1, s1_tests)
        check("synthetic staged: data loaded",
              "null=False" in d.get("result", ""),
              d.get("result", out[-500:]))
        check("synthetic staged: named Primary/Left/Right 0/1/2 "
              "(named roles not claw-gated)",
              gate(d, "primary").get("variant") == "0" and
              gate(d, "left").get("variant") == "1" and
              gate(d, "right").get("variant") == "2",
              str(d["gatetests"]))
        check("synthetic staged: generic near claw (24.71 m) "
              "variant 3 (secondary track)",
              gate(d, "generic_near").get("variant") == "3" and
              gate(d, "generic_near").get("ambiguous") == "False" and
              gate(d, "generic_near").get("threw") == "False",
              str(gate(d, "generic_near")))
        check("synthetic staged: generic far from claw variant -1",
              gate(d, "generic_far").get("variant") == "-1",
              str(gate(d, "generic_far")))
        check("synthetic staged: ambiguous generic pair -1, "
              "ambiguous true",
              gate(d, "ambiguous").get("variant") == "-1" and
              gate(d, "ambiguous").get("ambiguous") == "True",
              str(gate(d, "ambiguous")))
        check("synthetic staged: faraway -1",
              gate(d, "faraway").get("variant") == "-1",
              str(gate(d, "faraway")))

        # FAILING CONTROL: live (pre-A6) DLL, same synthetic data.
        d, out = run_synth("synth_generic_live", s1, s1_tests,
                           dll=args.live_dll)
        check("CONTROL live DLL: data loaded",
              "null=False" in d.get("result", ""),
              d.get("result", out[-500:]))
        check("CONTROL live DLL: generic near claw variant -1 "
              "(the A6 bug)",
              gate(d, "generic_near").get("variant") == "-1",
              str(gate(d, "generic_near")))
        check("CONTROL live DLL: named roles still 0/1/2",
              gate(d, "primary").get("variant") == "0" and
              gate(d, "left").get("variant") == "1" and
              gate(d, "right").get("variant") == "2",
              str(d["gatetests"]))

        # No claws at all: generic inert, named unaffected.
        s2 = synth_sidecar(
            named + [console("console", "SynthGeneric",
                             [200.0, 0.0, 0.0], 8)], [])
        d, out = run_synth("synth_noclaws", s2, [
            {"label": "primary", "x": 10.5, "y": 20.25, "z": 30.75},
            {"label": "generic", "x": 200.0, "y": 0.0, "z": 0.0},
        ])
        check("no-claws staged: generic variant -1",
              gate(d, "generic").get("variant") == "-1",
              str(gate(d, "generic")))
        check("no-claws staged: Primary variant 0",
              gate(d, "primary").get("variant") == "0",
              str(gate(d, "primary")))

        # Radius boundary: 29.9 m in, 30.1 m out.
        s3 = synth_sidecar(
            [console("console", "SynthIn", [200.0, 0.0, 0.0], 8),
             console("console", "SynthOut", [400.0, 0.0, 0.0], 9)],
            [claw("ClawIn", [229.9, 0.0, 0.0], 12),
             claw("ClawOut", [430.1, 0.0, 0.0], 13)])
        d, out = run_synth("synth_boundary", s3, [
            {"label": "inside", "x": 200.0, "y": 0.0, "z": 0.0},
            {"label": "outside", "x": 400.0, "y": 0.0, "z": 0.0},
        ])
        check("boundary staged: claw 29.9 m away variant 3",
              gate(d, "inside").get("variant") == "3",
              str(gate(d, "inside")))
        check("boundary staged: claw 30.1 m away variant -1",
              gate(d, "outside").get("variant") == "-1",
              str(gate(d, "outside")))

        # ---- refusal: feature off, loud, once, no crash ----
        def refusal(name, s, expect_in_log):
            d, out = run_synth(name, s, [
                {"label": "generic", "x": 200.0, "y": 0.0, "z": 0.0},
                {"label": "primary", "x": 10.5, "y": 20.25, "z": 30.75},
            ])
            check("refusal %s: no crash" % name,
                  d.get("threw") == "THREW False", d.get("threw", ""))
            check("refusal %s: feature off (null, cached)" % name,
                  d.get("result") == "RESULT null=True secondNull=True "
                                     "sameObject=True",
                  d.get("result", out[-500:]))
            check("refusal %s: loud log naming reason" % name,
                  any("REFUSED" in l and expect_in_log in l
                      for l in d["logs"]), str(d["logs"]))
            check("refusal %s: logged once" % name,
                  d.get("logcount") == 1, str(d.get("logcount")))
            check("refusal %s: variant -1 at generic and primary"
                  % name,
                  gate(d, "generic").get("variant") == "-1" and
                  gate(d, "primary").get("variant") == "-1" and
                  gate(d, "generic").get("threw") == "False",
                  str(d["gatetests"]))
            return d

        refusal("missing_sidecar", None, "no sidecar beside the .sp")
        s_dup = synth_sidecar(
            named + [console("primary_console", "SynthPrimary2",
                             [500.0, 0.0, 0.0], 12),
                     console("console", "SynthGeneric",
                             [200.0, 0.0, 0.0], 8)],
            [claw("SynthClaw", [224.71, 0.0, 0.0], 13)])
        refusal("duplicate_primary_role", s_dup,
                "duplicates named role primary_console")
        s_badclaw = synth_sidecar(
            [console("console", "SynthGeneric", [200.0, 0.0, 0.0], 8)],
            [{"role": "notaclaw", "name": "X", "pos": [224.71, 0, 0],
              "segnum": 12, "mine_index": 21, "d3_type": "Dataclaw"}])
        refusal("bad_claw_role", s_badclaw, "claws[0] role is notaclaw")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    print("CHECKS %d FAIL %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("VERDICT FAIL: %s" % FAILS)
        return 1
    print("VERDICT PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
