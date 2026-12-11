#!/usr/bin/env python3
"""TrapdoorMotion sidecar migration verifier
(Universalization Phase 2b-3, Dec 11, 2026).

Measures differently from the fix:
- Deleted literals are extracted independently from the PRE-CHANGE
  C# source (git show <base>:GameMod/TrapdoorMotion.cs;
  base = the 2b-2 head dfd6090), never from the sidecar or the
  new code.
- Literals-gone is checked in source AND in the staged DLL
  (float32 constants), with the live DLL bef8ab4b... as the
  control that must FIND them (fields via reflection too).
- Consumed values: the sidecar carries precise (4-dp) emitted
  prop positions; the deleted literals were 2-dp roundings of the
  same prop positions. Contract section 6 rule: a literal with d
  decimals passes iff |sidecar - literal| <= 0.5 * 10^-d per
  component (here d=2, so <= 0.005). The ~1.1 m prop-Y caveat is
  against the RAW D3 door position, not against the literal --
  the literal Y is the prop Y rounded, which this check proves.
- The shipped loader (D3Sidecar.Get) plus the shipped gate
  (TrapdoorMotionManager.IsTrapdoorPit) are driven offline
  through a reflection harness with fake level state: real
  staging pair, synthetic moved-pit sidecar carrying a
  circular_door record (mine_26 shape -- gate must NOT fire on
  it), circular-only sidecar, and refusal cases (missing file,
  circular_door role smuggled into pits[], pit segnum out of
  range, malformed pit pos).
- Keyframe tables (Phase 2c model data) byte-identical pre/post
  in source and read back from the staged DLL; class-(a)
  constants still present.
- Laser SoundEffect slots 416-422 read back from the staged DLL.
- Diff scope vs base: only loader + TrapdoorMotion + verifier
  files (NavEdgeArrow untouched).

Usage:
  python tools/verify_trapdoor_sidecar.py \
      --staged-dll D:\\phase2b1-swatter-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --staging-dir D:\\phase2b1-staging-wt\\output\\d3_sp_level01 \
      --repo D:\\phase2b1-swatter-wt --base dfd6090
Exit code 0 iff every check passes (controls included).
"""
import argparse
import hashlib
import json
import math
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
    print("  %-68s %s %s" % (name, "PASS" if ok else "FAIL", detail))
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


def run_probe(probe_exe, dll, level, level_path, seg_count, mission,
              tests_path):
    cmd = [probe_exe, dll, level, level_path, str(seg_count),
           mission, tests_path]
    r = subprocess.run(cmd, capture_output=True, text=True,
                       errors="replace", timeout=300)
    return r.returncode, r.stdout + r.stderr


def parse_probe(out):
    d = {"logs": [], "pits": [], "gatetests": {}, "slots": {},
         "types": {}, "fields": {}, "keyframes": {}}
    for line in out.splitlines():
        line = line.strip()
        if line.startswith("LOG "):
            d["logs"].append(line[4:])
        elif line.startswith("PIT "):
            p = line.split()
            d["pits"].append({
                "pos": (float(p[1]), float(p[2]), float(p[3])),
                "seg": p[4], "mine": p[5], "d3type": p[6]})
        elif line.startswith("GATETEST "):
            p = line.split()
            d["gatetests"][p[1]] = dict(kv.split("=", 1) for kv in p[2:])
        elif line.startswith("KEYFRAMES "):
            p = line.split()
            d["keyframes"][p[1]] = p[2]
        elif line.startswith("SLOT "):
            p = line.split()
            d["slots"][p[1]] = p[2]
        elif line.startswith("TYPE "):
            p = line.split()
            d["types"][p[1]] = p[2]
        elif line.startswith("FIELD "):
            p = line.split()
            d["fields"][p[1] + " " + p[2]] = p[3]
        elif line.startswith("GATE "):
            d["gate"] = line[5:]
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


def dist(a, b):
    return math.sqrt(sum((a[i] - b[i]) ** 2 for i in range(3)))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--staging-dir", required=True,
                    help="dir holding d3_sp_level01.sp + -sidecar.json")
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="dfd6090")
    args = ap.parse_args()
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_trapdoor_sidecar_harness.cs")

    print("staged DLL %s (%d B, sha256 %s)" % (
        args.staged_dll, os.path.getsize(args.staged_dll),
        sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (
        args.live_dll, os.path.getsize(args.live_dll),
        sha256(args.live_dll)))

    # ---- independent literal extraction from pre-change source ----
    rc, trap_old = git(args.repo, "show",
                       args.base + ":GameMod/TrapdoorMotion.cs")
    assert rc == 0, "git show TrapdoorMotion base failed"

    def vec_literal(src, field):
        m = re.search(field + r"\s*=\s*new Vector3\(\s*([0-9.]+)f,\s*"
                      r"([0-9.]+)f,\s*([0-9.]+)f\)", src)
        return tuple(float(x) for x in m.groups()) if m else None

    literals = {
        "start": vec_literal(trap_old, "kStartPitPos"),
        "key": vec_literal(trap_old, "kKeyPitPos"),
        "tower": vec_literal(trap_old, "kTowerPitPos"),
    }
    check("pre-change pit literals extracted (3)",
          None not in literals.values(), str(literals))
    m = re.search(r"kGateRadius\s*=\s*([0-9.]+)f", trap_old)
    gate_radius = float(m.group(1)) if m else None
    check("pre-change gate radius extracted", gate_radius == 2.0,
          str(gate_radius))

    # ---- source literals gone; consumer wired; class (a) stays ----
    trap_src = open(os.path.join(args.repo, "GameMod",
                                 "TrapdoorMotion.cs"),
                    encoding="utf-8").read()
    check("TrapdoorMotion.cs: no pit-position fields",
          "kStartPitPos" not in trap_src and
          "kKeyPitPos" not in trap_src and
          "kTowerPitPos" not in trap_src)
    check("TrapdoorMotion.cs: no pit coordinate literals",
          not any(str(v) in trap_src
                  for p in literals.values() for v in p),
          str([v for p in literals.values() for v in p]))
    check("TrapdoorMotion.cs: consumes D3Sidecar pits[]",
          "D3Sidecar.Get()" in trap_src and
          "MatchesPit" in trap_src)
    loader_src = open(os.path.join(args.repo, "GameMod",
                                   "D3Sidecar.cs"),
                      encoding="utf-8").read()
    check("D3Sidecar.cs: pits[] deep-validated, role trapdoor_pit",
          '"trapdoor_pit"' in loader_src and "PitRecord" in loader_src)
    check("D3Sidecar.cs: circular_doors never parsed into Pits",
          "circular_doors" in loader_src and
          loader_src.count("data.Pits.Add") == 1)

    def keyframes(src):
        out = {}
        for tbl in ("kTimes", "kSm2Angles", "kSm3Angles"):
            m = re.search(tbl + r"\s*=\s*\{(.*?)\};", src, re.S)
            out[tbl] = re.sub(r"\s+", " ", m.group(1)).strip() if m else None
        return out
    check("Trapdoor keyframe tables unchanged (2c, not migrated)",
          keyframes(trap_old) == keyframes(trap_src) and
          all(keyframes(trap_src).values()),
          str(keyframes(trap_src)))
    for token in ("kGateRadius = 2.0f", "kCycleDuration = 6.0f",
                  "kOpenDuration = 1.0f", "kHoldEnd = 3.0f",
                  "kHalfX = 3.83f", "kHalfZ = 3.53f",
                  "kBelow = 7.5f", "kAbove = 3.0f",
                  "1 << 12", "moving_sm2", "moving_sm3", "_stump"):
        check("Trapdoor class-(a) %s stays" % token, token in trap_src)

    # ---- DLL literal scan, live control ----
    staged = open(args.staged_dll, "rb").read()
    live = open(args.live_dll, "rb").read()
    floats = sorted({v for p in literals.values() for v in p})
    for v in floats:
        pat = struct.pack("<f", v)
        check("live DLL control contains pit float %s" % v,
              pat in live, "count=%d" % live.count(pat))
        check("staged DLL lacks pit float %s" % v,
              pat not in staged, "count=%d" % staged.count(pat))

    # ---- diff scope vs base ----
    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    rc2, untracked = git(args.repo, "ls-files", "--others",
                         "--exclude-standard")
    changed = sorted(set(diff.split()) | set(untracked.split()))
    allowed = {"GameMod/D3Sidecar.cs", "GameMod/TrapdoorMotion.cs",
               "tools/verify_trapdoor_sidecar.py",
               "tools/verify_trapdoor_sidecar_harness.cs"}
    check("diff scope only loader+TrapdoorMotion+verifier",
          set(changed) <= allowed, "changed=%s" % changed)
    check("NavEdgeArrow.cs untouched",
          "GameMod/NavEdgeArrow.cs" not in changed)

    # ---- staging pair binding + values (python-side, independent) ----
    sp_path = os.path.join(args.staging_dir, "d3_sp_level01.sp")
    sidecar_path = os.path.join(args.staging_dir,
                                "d3_sp_level01-sidecar.json")
    sidecar = json.load(open(sidecar_path))
    check("staging sidecar sp_sha256 binds staging .sp",
          sidecar["sp_sha256"] == sha256(sp_path))
    seg_count = sidecar["sp_segment_count"]
    pits = sidecar["pits"]
    check("staging pits: 3 trapdoor_pit records, mine_index 26, "
          "d3_type deimostrapdoor",
          len(pits) == 3 and
          all(r["role"] == "trapdoor_pit" and r["mine_index"] == 26
              and r["d3_type"] == "deimostrapdoor" for r in pits),
          str([(r["pos"], r["segnum"]) for r in pits]))
    check("staging circular_doors empty on L1",
          sidecar["circular_doors"] == [])
    # Each deleted literal must be the 2-dp rounding of exactly one
    # precise pit record (contract section 6), Y included -- the
    # prop-Y caveat is vs raw D3, not vs the literal.
    precise = {}
    for name, lit in literals.items():
        matches = [tuple(r["pos"]) for r in pits
                   if all(abs(r["pos"][i] - lit[i]) <= 0.005 + 1e-9
                          for i in range(3))]
        check("staging pit precise rounds to deleted %s literal %s"
              % (name, lit), len(matches) == 1,
              "%s dist=%.4f m" % (matches,
                                  dist(matches[0], lit) if matches
                                  else -1))
        if matches:
            precise[name] = matches[0]
            check("%s pit inside old %.1f m gate around literal "
                  "(behavior identical)" % (name, gate_radius),
                  dist(matches[0], lit) <= gate_radius)
    check("staging pits pairwise far apart (no gate cross-fire)",
          all(dist(tuple(pits[i]["pos"]), tuple(pits[j]["pos"]))
              > 2 * gate_radius
              for i in range(3) for j in range(i + 1, 3)),
          str([round(dist(tuple(pits[i]["pos"]),
                           tuple(pits[j]["pos"])), 2)
               for i in range(3) for j in range(i + 1, 3)]))

    tmp = tempfile.mkdtemp(prefix="p2b3_verify_")
    try:
        probe = os.path.join(tmp, "verify_trapdoor_sidecar_harness.exe")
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
            {"label": "start_precise", "x": precise["start"][0],
             "y": precise["start"][1], "z": precise["start"][2]},
            {"label": "key_precise", "x": precise["key"][0],
             "y": precise["key"][1], "z": precise["key"][2]},
            {"label": "tower_precise", "x": precise["tower"][0],
             "y": precise["tower"][1], "z": precise["tower"][2]},
            {"label": "start_lit2dp", "x": literals["start"][0],
             "y": literals["start"][1], "z": literals["start"][2]},
            {"label": "key_lit2dp", "x": literals["key"][0],
             "y": literals["key"][1], "z": literals["key"][2]},
            {"label": "tower_lit2dp", "x": literals["tower"][0],
             "y": literals["tower"][1], "z": literals["tower"][2]},
            {"label": "faraway", "x": 0.0, "y": 0.0, "z": 0.0},
        ])
        rc, out = run_probe(probe, args.staged_dll, "d3_sp_level01",
                            sp_path, seg_count, "none", tests)
        d = parse_probe(out)
        check("harness real pair: no throw",
              d.get("threw") == "THREW False", d.get("threw", out[-500:]))
        check("harness real pair: data loaded, cached second call",
              d.get("result") == "RESULT null=False secondNull=False "
                                 "sameObject=True", d.get("result", ""))
        check("harness real pair: sp hash verified",
              d.get("data_SpHashVerified") == "True")
        got = sorted(p["pos"] for p in d["pits"])
        want = sorted(tuple(r["pos"]) for r in pits)
        check("harness real pair: consumed pits == sidecar precise",
              got == want, "%s vs %s" % (got, want))
        check("harness real pair: pit mine_index 26 / deimostrapdoor",
              all(p["mine"] == "mine=26" and
                  p["d3type"] == "d3type=deimostrapdoor"
                  for p in d["pits"]), str(d["pits"]))
        gt = d["gatetests"]
        for label in ("start_precise", "key_precise", "tower_precise",
                      "start_lit2dp", "key_lit2dp", "tower_lit2dp"):
            check("gate %s: isPit true" % label,
                  gt.get(label, {}).get("isPit") == "True" and
                  gt.get(label, {}).get("threw") == "False",
                  str(gt.get(label)))
        check("gate faraway: isPit false",
              gt.get("faraway", {}).get("isPit") == "False",
              str(gt.get("faraway")))
        check("harness real pair: one loud loaded log line naming "
              "pits 3",
              d.get("logcount") == 1 and
              any("loaded sidecar" in l and "pits 3" in l
                  for l in d["logs"]), str(d["logs"]))
        for fn in ("kStartPitPos", "kKeyPitPos", "kTowerPitPos"):
            check("staged TrapdoorMotionManager has no %s field" % fn,
                  d["fields"].get("GameMod.TrapdoorMotionManager " + fn)
                  == "present=False")
        slots = [d["slots"].get(k) for k in
                 ("kSlotHigh1", "kSlotHigh2", "kSlotHigh3", "kSlotLow1",
                  "kSlotLow2", "kSlotLow3", "kSlotMid")]
        check("laser SoundEffect slots 416-422 intact",
              slots == ["416", "417", "418", "419", "420", "421", "422"],
              str(slots))
        # Keyframes read back from staged DLL vs pre-change source.
        def src_table(src, tbl):
            m = re.search(tbl + r"\s*=\s*\{(.*?)\};", src, re.S)
            return [float(x.rstrip("f"))
                    for x in re.findall(r"-?[0-9.]+f?", m.group(1))]
        for tbl in ("kTimes", "kSm2Angles", "kSm3Angles"):
            want_kf = src_table(trap_old, tbl)
            got_kf = [float(x) for x in
                      d["keyframes"].get(tbl, "").split(",") if x]
            check("staged DLL %s == pre-change table (12 values)" % tbl,
                  got_kf == want_kf and len(want_kf) == 12,
                  "%s vs %s" % (got_kf, want_kf))

        # ---- harness control: live DLL must FIND the fields ----
        rc, out = run_probe(probe, args.live_dll, "d3_sp_level01",
                            sp_path, seg_count, "none", "none")
        d = parse_probe(out)
        check("live control: no D3Sidecar type",
              d["types"].get("GameMod.D3Sidecar") == "present=False")
        for fn in ("kStartPitPos", "kKeyPitPos", "kTowerPitPos"):
            check("live control: TrapdoorMotionManager HAS %s" % fn,
                  d["fields"].get("GameMod.TrapdoorMotionManager " + fn)
                  == "present=True")

        # ---- synthetic: moved pits + circular door excluded ----
        def synth_sidecar(sp, **overrides):
            s = json.loads(json.dumps(sidecar))
            s["level_tag"] = "synth_level"
            s["sp_file"] = "synth_level.sp"
            s["sp_segment_count"] = 999
            s["sp_sha256"] = sha256(sp)
            # Other consumed sections valid/empty under 999 segs.
            s["swatters"] = [
                {"role": "swatter", "pos": [1.0, 2.0, 3.0],
                 "segnum": 4, "enemy_type": "GRUNTA",
                 "skin_prefab": "entity_enemy_Swatter"}]
            s["consoles"] = []
            s["claws"] = []
            s["alarm"] = None
            s.update(overrides)
            return s

        synth_dir = os.path.join(tmp, "synth")
        os.makedirs(synth_dir)
        synth_sp = os.path.join(synth_dir, "synth_level.sp")
        open(synth_sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
        synth = synth_sidecar(synth_sp,
            pits=[
                {"role": "trapdoor_pit", "pos": [10.5, 20.25, 30.75],
                 "segnum": 5, "d3_type": "deimostrapdoor",
                 "mine_index": 26, "kinematics": None},
                {"role": "trapdoor_pit", "pos": [-40.0, 5.0, 90.0],
                 "segnum": 6, "d3_type": "deimostrapdoor",
                 "mine_index": 26, "kinematics": None},
            ],
            circular_doors=[
                {"role": "circular_door", "pos": [500.0, 0.0, 0.0],
                 "segnum": 7, "d3_type": "circular",
                 "mine_index": 26,
                 "kinematics": {"motion_kind": "circular",
                                "diameter_m": 5.0}},
            ])
        json.dump(synth, open(os.path.join(
            synth_dir, "synth_level-sidecar.json"), "w"))
        tests = write_tests("synth_tests.json", [
            {"label": "synth_pit1", "x": 10.5, "y": 20.25, "z": 30.75},
            {"label": "synth_pit2", "x": -40.0, "y": 5.0, "z": 90.0},
            {"label": "synth_pit1_near", "x": 12.4, "y": 20.25,
             "z": 30.75},
            {"label": "synth_pit1_outside", "x": 12.6, "y": 20.25,
             "z": 30.75},
            {"label": "circular_pos", "x": 500.0, "y": 0.0, "z": 0.0},
            {"label": "l1_start", "x": precise["start"][0],
             "y": precise["start"][1], "z": precise["start"][2]},
        ])
        rc, out = run_probe(probe, args.staged_dll, "synth_level",
                            synth_sp, 999, "none", tests)
        d = parse_probe(out)
        check("synthetic: data loaded", "null=False" in d.get("result", ""),
              d.get("result", out[-500:]))
        check("synthetic: consumed pits follow synthetic data "
              "(circular record not in Pits)",
              sorted(p["pos"] for p in d["pits"]) ==
              [(-40.0, 5.0, 90.0), (10.5, 20.25, 30.75)],
              str(d["pits"]))
        gt = d["gatetests"]
        check("synthetic gate moved pit1: isPit true",
              gt.get("synth_pit1", {}).get("isPit") == "True",
              str(gt.get("synth_pit1")))
        check("synthetic gate moved pit2: isPit true",
              gt.get("synth_pit2", {}).get("isPit") == "True",
              str(gt.get("synth_pit2")))
        check("synthetic gate 1.9 m from pit1 (inside 2.0 gate): true",
              gt.get("synth_pit1_near", {}).get("isPit") == "True",
              str(gt.get("synth_pit1_near")))
        check("synthetic gate 2.1 m from pit1 (outside gate): false",
              gt.get("synth_pit1_outside", {}).get("isPit") == "False",
              str(gt.get("synth_pit1_outside")))
        check("synthetic gate circular-door position: isPit false "
              "(mine_26 circular excluded)",
              gt.get("circular_pos", {}).get("isPit") == "False",
              str(gt.get("circular_pos")))
        check("synthetic gate L1 Start position: isPit false "
              "(L1 values no longer match)",
              gt.get("l1_start", {}).get("isPit") == "False",
              str(gt.get("l1_start")))

        # ---- circular-only sidecar: no pits, gate never fires ----
        circ_dir = os.path.join(tmp, "circonly")
        os.makedirs(circ_dir)
        circ_sp = os.path.join(circ_dir, "synth_level.sp")
        open(circ_sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
        s_circ = synth_sidecar(circ_sp, pits=[],
            circular_doors=[
                {"role": "circular_door", "pos": [10.5, 20.25, 30.75],
                 "segnum": 5, "d3_type": "circular", "mine_index": 26,
                 "kinematics": {"motion_kind": "circular",
                                "diameter_m": 5.0}}])
        json.dump(s_circ, open(os.path.join(
            circ_dir, "synth_level-sidecar.json"), "w"))
        rc, out = run_probe(probe, args.staged_dll, "synth_level",
                            circ_sp, 999, "none", tests)
        d = parse_probe(out)
        check("circular-only: data loads, PitCount 0",
              "null=False" in d.get("result", "") and
              d.get("data_PitCount") == "0",
              d.get("result", out[-500:]))
        gt = d["gatetests"]
        check("circular-only: gate false at the circular carrier "
              "position and everywhere tested",
              all(gt.get(lbl, {}).get("isPit") == "False"
                  for lbl in ("synth_pit1", "synth_pit2",
                              "circular_pos", "l1_start")),
              str(gt))

        # ---- refusal cases: feature off, loud, no crash ----
        def refusal_case(name, setup, expect_in_log, with_gates=False):
            case_dir = os.path.join(tmp, name)
            os.makedirs(case_dir)
            sp = os.path.join(case_dir, "synth_level.sp")
            open(sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
            setup(case_dir, sp)
            rc, out = run_probe(probe, args.staged_dll, "synth_level",
                                sp, 999, "none",
                                tests if with_gates else "none")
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
            return d

        d = refusal_case("missing_sidecar",
                         lambda case_dir, sp: None,
                         "no sidecar beside the .sp", with_gates=True)
        gt = d["gatetests"]
        check("refusal missing: gate false at synthetic pit "
              "(feature off, no literal fallback)",
              gt.get("synth_pit1", {}).get("isPit") == "False" and
              gt.get("synth_pit1", {}).get("threw") == "False" and
              gt.get("l1_start", {}).get("isPit") == "False",
              str(gt.get("synth_pit1")))

        def setup_circ_role(case_dir, sp):
            s = synth_sidecar(sp, pits=[
                {"role": "circular_door", "pos": [10.5, 20.25, 30.75],
                 "segnum": 5, "d3_type": "circular", "mine_index": 26}])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("circular_role_in_pits", setup_circ_role,
                     "pits[0] role is circular_door")

        def setup_bad_seg(case_dir, sp):
            s = synth_sidecar(sp, pits=[
                {"role": "trapdoor_pit", "pos": [10.5, 20.25, 30.75],
                 "segnum": 9999, "d3_type": "deimostrapdoor",
                 "mine_index": 26}])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("pit_segnum_out_of_range", setup_bad_seg,
                     "pits[0] segnum outside")

        def setup_bad_pos(case_dir, sp):
            s = synth_sidecar(sp, pits=[
                {"role": "trapdoor_pit", "pos": [10.5, 20.25],
                 "segnum": 5, "d3_type": "deimostrapdoor",
                 "mine_index": 26}])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("pit_pos_malformed", setup_bad_pos,
                     "pits[0] pos is not 3 finite numbers")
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
