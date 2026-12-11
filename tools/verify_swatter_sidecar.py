#!/usr/bin/env python3
"""Swatter sidecar migration verifier (Universalization Phase 2b-1,
Dec 11, 2026).

Measures differently from the fix:
- Deleted literals are extracted independently from the PRE-CHANGE
  C# source (git show <base>:GameMod/SwatterAim.cs / SwatterHp.cs),
  never from the sidecar or the new code.
- Literals-gone is checked in source AND as float32 constants in the
  staged DLL, with the live DLL as the control that must FIND them.
- The shipped loader (D3Sidecar.Get) is driven offline through a
  reflection harness (verify_swatter_sidecar_harness.cs) with fake
  level state: real staging pair, synthetic moved-position sidecar
  (data-driven proof), and refusal cases (missing file with
  Mission/bare/OLMODDIR decoys present, malformed JSON, perturbed
  sp_sha256, wrong schema_version, segment-count mismatch).
- Laser SoundEffect slots 416-422 read back from the staged DLL.
- Diff scope: only loader + SwatterAim + SwatterHp + csproj +
  verifier files may differ from the base ref (NavEdgeArrow
  untouched).

Usage:
  python tools/verify_swatter_sidecar.py \
      --staged-dll D:\\phase2b1-swatter-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --staging-dir D:\\phase2b1-staging-wt\\output\\d3_sp_level01 \
      --repo D:\\phase2b1-swatter-wt --base live
Exit code 0 iff every check passes (controls included).
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile

FAILS = []
CHECKS = [0]


def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-64s %s %s" % (name, "PASS" if ok else "FAIL", detail))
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


def extract_positions(source):
    return [(float(a), float(b), float(c)) for a, b, c in re.findall(
        r"new Vector3\(\s*([0-9.]+)f,\s*([0-9.]+)f,\s*([0-9.]+)f\)", source)]


def run_probe(probe_exe, dll, level, level_path, seg_count, mission,
              tests_path, env_extra=None):
    env = dict(os.environ)
    if env_extra:
        env.update(env_extra)
    cmd = [probe_exe, dll, level, level_path, str(seg_count),
           mission, tests_path]
    r = subprocess.run(cmd, capture_output=True, text=True,
                       errors="replace", env=env, timeout=300)
    return r.returncode, r.stdout + r.stderr


def parse_probe(out):
    d = {"logs": [], "swatters": [], "matches": {}, "slots": {},
         "types": {}, "fields": {}}
    for line in out.splitlines():
        line = line.strip()
        if line.startswith("LOG "):
            d["logs"].append(line[4:])
        elif line.startswith("SWATTER "):
            parts = line.split()
            d["swatters"].append((float(parts[1]), float(parts[2]),
                                  float(parts[3]), parts[4]))
        elif line.startswith("MATCH "):
            parts = line.split()
            d["matches"][parts[1]] = (parts[2], parts[3])
        elif line.startswith("SLOT "):
            parts = line.split()
            d["slots"][parts[1]] = parts[2]
        elif line.startswith("TYPE "):
            parts = line.split()
            d["types"][parts[1]] = parts[2]
        elif line.startswith("FIELD "):
            parts = line.split()
            d["fields"][parts[1] + " " + parts[2]] = parts[3]
        elif "=" in line and " " not in line.split("=")[0]:
            k, v = line.split("=", 1)
            d[k] = v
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


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--staging-dir", required=True,
                    help="dir holding d3_sp_level01.sp + -sidecar.json")
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="live")
    args = ap.parse_args()
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_swatter_sidecar_harness.cs")

    print("staged DLL %s (%d B, sha256 %s)" % (
        args.staged_dll, os.path.getsize(args.staged_dll),
        sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (
        args.live_dll, os.path.getsize(args.live_dll),
        sha256(args.live_dll)))

    # ---- independent literal extraction from pre-change source ----
    rc, aim_old = git(args.repo, "show",
                      args.base + ":GameMod/SwatterAim.cs")
    assert rc == 0, "git show SwatterAim base failed"
    rc, hp_old = git(args.repo, "show", args.base + ":GameMod/SwatterHp.cs")
    assert rc == 0, "git show SwatterHp base failed"
    precise = extract_positions(aim_old)
    rounded = extract_positions(hp_old)
    check("pre-change SwatterAim literals extracted (2 precise)",
          len(precise) == 2, str(precise))
    check("pre-change SwatterHp literals extracted (2 rounded)",
          len(rounded) == 2, str(rounded))
    for r in rounded:
        check("rounded %s is a 1-dp rounding of a precise literal" % (r,),
              any(all(abs(r[i] - p[i]) <= 0.05 + 1e-9 for i in range(3))
                  for p in precise))

    # ---- source literals gone ----
    for name in ("SwatterAim.cs", "SwatterHp.cs"):
        src = open(os.path.join(args.repo, "GameMod", name),
                   encoding="utf-8").read()
        check("%s: no kSwatterPositions" % name,
              "kSwatterPositions" not in src)
        check("%s: no Swatter coordinate literals" % name,
              not any(str(v) in src for p in precise + rounded for v in p))
        check("%s: consumes D3Sidecar" % name,
              "D3Sidecar.Get()" in src and "MatchesSwatter" in src)
    loader = open(os.path.join(args.repo, "GameMod", "D3Sidecar.cs"),
                  encoding="utf-8").read()
    code = "\n".join(l for l in loader.splitlines()
                     if not l.strip().startswith("//"))
    check("loader: no OLMODDIR/env fallback in code",
          "GetEnvironmentVariable" not in code and "OLModDir" not in code)
    check("loader: no Mission/LoadAddonData fallback in code",
          "LoadAddonData" not in code and ".Mission" not in code)
    check("loader: strict '<level>-sidecar.json' resolution",
          '"-sidecar.json"' in code)

    # ---- DLL float-constant scan, live control ----
    staged = open(args.staged_dll, "rb").read()
    live = open(args.live_dll, "rb").read()
    for label, positions in (("precise", precise), ("rounded", rounded)):
        for p in positions:
            for v in p:
                pat = struct.pack("<f", v)
                check("live DLL control contains %s float %s" % (label, v),
                      pat in live, "count=%d" % live.count(pat))
                check("staged DLL lacks %s float %s" % (label, v),
                      pat not in staged, "count=%d" % staged.count(pat))

    # ---- diff scope ----
    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    rc2, untracked = git(args.repo, "ls-files", "--others",
                         "--exclude-standard")
    changed = sorted(set(diff.split()) | set(untracked.split()))
    allowed = {"GameMod/D3Sidecar.cs", "GameMod/SwatterAim.cs",
               "GameMod/SwatterHp.cs", "GameMod/GameMod.csproj",
               "tools/verify_swatter_sidecar.py",
               "tools/verify_swatter_sidecar_harness.cs"}
    check("diff scope only loader+Swatter+csproj+verifier",
          set(changed) <= allowed, "changed=%s" % changed)
    check("NavEdgeArrow.cs untouched",
          "GameMod/NavEdgeArrow.cs" not in changed)

    # ---- staging pair binding (python-side, independent) ----
    sp_path = os.path.join(args.staging_dir, "d3_sp_level01.sp")
    sidecar_path = os.path.join(args.staging_dir,
                                "d3_sp_level01-sidecar.json")
    sidecar = json.load(open(sidecar_path))
    check("staging sidecar sp_sha256 binds staging .sp",
          sidecar["sp_sha256"] == sha256(sp_path))
    seg_count = sidecar["sp_segment_count"]
    sidecar_positions = sorted(tuple(r["pos"]) for r in sidecar["swatters"])
    check("staging sidecar swatters == precise literals exactly",
          sidecar_positions == sorted(precise),
          "%s vs %s" % (sidecar_positions, sorted(precise)))

    tmp = tempfile.mkdtemp(prefix="p2b1_verify_")
    try:
        # Compile the reflection harness exe (single load context;
        # a PowerShell harness saw a duplicated Assembly-CSharp
        # context where fake static state was invisible to the
        # loader -- diagnosed Dec 11, 2026).
        probe = os.path.join(tmp, "verify_swatter_sidecar_harness.exe")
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

        # ---- harness: real staging pair through shipped Get() ----
        tests = write_tests("real_tests.json", [
            {"label": "precise1", "x": precise[0][0], "y": precise[0][1],
             "z": precise[0][2], "type": "GRUNTA", "tol": 1.0},
            {"label": "precise2", "x": precise[1][0], "y": precise[1][1],
             "z": precise[1][2], "type": "GRUNTA", "tol": 1.0},
            {"label": "offset2m", "x": precise[0][0] + 2.0,
             "y": precise[0][1], "z": precise[0][2],
             "type": "GRUNTA", "tol": 1.0},
            {"label": "wrongtype", "x": precise[0][0], "y": precise[0][1],
             "z": precise[0][2], "type": "SQUID", "tol": 1.0},
        ])
        rc, out = run_probe(probe, args.staged_dll, "d3_sp_level01",
                            sp_path, seg_count, "none", tests)
        d = parse_probe(out)
        check("harness real pair: no throw", d.get("threw") == "THREW False",
              d.get("threw", out[-500:]))
        check("harness real pair: data loaded, cached second call",
              d.get("result") == "RESULT null=False secondNull=False "
                                 "sameObject=True", d.get("result", ""))
        check("harness real pair: sp hash verified",
              d.get("data_SpHashVerified") == "True")
        got = sorted((s[0], s[1], s[2]) for s in d["swatters"])
        check("harness real pair: consumed positions == precise literals",
              got == sorted(precise), "%s" % (got,))
        check("harness real pair: match precise1",
              d["matches"].get("precise1", ("",))[0] == "result=True")
        check("harness real pair: match precise2",
              d["matches"].get("precise2", ("",))[0] == "result=True")
        check("harness real pair: 2m offset does not match",
              d["matches"].get("offset2m", ("",))[0] == "result=False")
        check("harness real pair: wrong enemy type does not match",
              d["matches"].get("wrongtype", ("",))[0] == "result=False")
        check("harness real pair: one loud loaded log line",
              d.get("logcount") == 1 and
              any("loaded sidecar" in l for l in d["logs"]),
              str(d["logs"]))
        # type/field inventory + laser slots from same run
        check("staged DLL has GameMod.D3Sidecar",
              d["types"].get("GameMod.D3Sidecar") == "present=True")
        for tn in ("GameMod.SwatterAim",
                   "GameMod.RobotManager_ReadPresetData_SwatterHp"):
            check("staged %s has no kSwatterPositions field" % tn,
                  d["fields"].get(tn + " kSwatterPositions") ==
                  "present=False")
        slots = [d["slots"].get(k) for k in
                 ("kSlotHigh1", "kSlotHigh2", "kSlotHigh3", "kSlotLow1",
                  "kSlotLow2", "kSlotLow3", "kSlotMid")]
        check("laser SoundEffect slots 416-422 intact",
              slots == ["416", "417", "418", "419", "420", "421", "422"],
              str(slots))

        # ---- harness control: live DLL must FIND the literals ----
        rc, out = run_probe(probe, args.live_dll, "d3_sp_level01",
                            sp_path, seg_count, "none", "none")
        d = parse_probe(out)
        check("live control: no D3Sidecar type",
              d["types"].get("GameMod.D3Sidecar") == "present=False")
        for tn in ("GameMod.SwatterAim",
                   "GameMod.RobotManager_ReadPresetData_SwatterHp"):
            check("live control: %s HAS kSwatterPositions" % tn,
                  d["fields"].get(tn + " kSwatterPositions") ==
                  "present=True")

        # ---- synthetic sidecar: code follows data, not L1 ----
        synth_dir = os.path.join(tmp, "synth")
        os.makedirs(synth_dir)
        synth_sp = os.path.join(synth_dir, "synth_level.sp")
        open(synth_sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
        synth = json.loads(json.dumps(sidecar))
        synth["level_tag"] = "synth_level"
        synth["sp_file"] = "synth_level.sp"
        synth["sp_segment_count"] = 999
        synth["sp_sha256"] = sha256(synth_sp)
        synth["swatters"] = [
            {"role": "swatter", "pos": [10.5, 20.25, 30.75],
             "segnum": 5, "enemy_type": "GRUNTA",
             "skin_prefab": "entity_enemy_Swatter"},
            {"role": "swatter", "pos": [-40.0, 5.0, 90.0],
             "segnum": 6, "enemy_type": "GRUNTA",
             "skin_prefab": "entity_enemy_Swatter"},
            {"role": "swatter", "pos": [100.0, 100.0, 100.0],
             "segnum": 7, "enemy_type": "SQUID",
             "skin_prefab": "entity_enemy_Swatter"},
        ]
        json.dump(synth, open(os.path.join(
            synth_dir, "synth_level-sidecar.json"), "w"))
        tests = write_tests("synth_tests.json", [
            {"label": "synth1", "x": 10.5, "y": 20.25, "z": 30.75,
             "type": "GRUNTA", "tol": 1.0},
            {"label": "synth3squid", "x": 100.0, "y": 100.0, "z": 100.0,
             "type": "SQUID", "tol": 1.0},
            {"label": "l1pos", "x": precise[0][0], "y": precise[0][1],
             "z": precise[0][2], "type": "GRUNTA", "tol": 1.0},
        ])
        rc, out = run_probe(probe, args.staged_dll, "synth_level",
                            synth_sp, 999, "none", tests)
        d = parse_probe(out)
        check("synthetic: data loaded", "null=False" in d.get("result", ""),
              d.get("result", out[-500:]))
        got = sorted((s[0], s[1], s[2]) for s in d["swatters"])
        check("synthetic: consumed positions follow synthetic data",
              got == sorted([(10.5, 20.25, 30.75), (-40.0, 5.0, 90.0),
                             (100.0, 100.0, 100.0)]), str(got))
        check("synthetic: match at moved position",
              d["matches"].get("synth1", ("",))[0] == "result=True")
        check("synthetic: match follows record enemy_type",
              d["matches"].get("synth3squid", ("",))[0] == "result=True")
        check("synthetic: L1 position no longer matches",
              d["matches"].get("l1pos", ("",))[0] == "result=False")

        # ---- refusal cases ----
        def refusal_case(name, setup, expect_in_log, env_extra=None,
                         mission="none", seg=999):
            case_dir = os.path.join(tmp, name)
            os.makedirs(case_dir)
            sp = os.path.join(case_dir, "synth_level.sp")
            open(sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
            setup(case_dir, sp)
            rc, out = run_probe(probe, args.staged_dll, "synth_level",
                                sp, seg, mission, "none",
                                env_extra=env_extra)
            d = parse_probe(out)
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

        def valid_sidecar(sp, **overrides):
            s = json.loads(json.dumps(synth))
            s["sp_sha256"] = sha256(sp)
            s.update(overrides)
            return s

        # missing file, with Mission/bare/OLMODDIR decoys that the
        # old loaders would have eaten
        decoy_dir = os.path.join(tmp, "olmoddir_decoy")
        os.makedirs(decoy_dir)

        def setup_missing(case_dir, sp):
            s = valid_sidecar(sp)
            json.dump(s, open(os.path.join(
                case_dir, "decoymission-sidecar.json"), "w"))
            json.dump(s, open(os.path.join(case_dir, "sidecar.json"), "w"))
            json.dump(s, open(os.path.join(
                decoy_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("missing_with_decoys", setup_missing,
                     "no sidecar beside the .sp",
                     env_extra={"OLMODDIR": decoy_dir},
                     mission="decoymission")

        def setup_malformed(case_dir, sp):
            open(os.path.join(case_dir, "synth_level-sidecar.json"),
                 "w").write("{ this is not json !!")
        refusal_case("malformed_json", setup_malformed, "malformed JSON")

        def setup_perturbed(case_dir, sp):
            s = valid_sidecar(sp)
            h = s["sp_sha256"]
            s["sp_sha256"] = ("0" if h[0] != "0" else "1") + h[1:]
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("perturbed_sp_sha256", setup_perturbed,
                     "sp_sha256 mismatch")

        def setup_schema(case_dir, sp):
            s = valid_sidecar(sp, schema_version=2)
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("wrong_schema_version", setup_schema,
                     "unsupported schema_version 2")

        def setup_seg(case_dir, sp):
            s = valid_sidecar(sp)
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("segment_count_mismatch", setup_seg,
                     "sp_segment_count mismatch", seg=998)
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
