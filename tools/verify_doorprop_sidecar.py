#!/usr/bin/env python3
"""DoorPropMirror sidecar migration verifier
(Universalization Phase 2b-4, Dec 11, 2026).

Measures differently from the fix:
- Deleted literals are extracted independently from the PRE-CHANGE
  C# source (git show <base>:GameMod/DoorPropMirror.cs;
  base = live 1f6d9ed), never from the sidecar or the new code.
- Literals-gone is checked in source (comments stripped) AND in
  the staged DLL (float32 + UTF-16 string constants), with the
  live DLL 89048962... as the control that must FIND them (fields
  via reflection too).
- Consumed values: the live pair sidecar carries precise (4-dp)
  emitted door positions/kinematics; the deleted position
  literals were 2-dp roundings (contract section 6 rule, per
  component <= 0.005). Travels/durations/type/mine must equal the
  deleted literals exactly. Animator speeds are derived
  (stock clip / record duration): slide exact, split precise
  values the 0.89/0.64 literals rounded.
- Mirrorable set: exactly the 9 doors the old gate handed to the
  mirror (2 slide + 7 split; static_prop iris + static exit
  excluded), proven python-side from the sidecar and through the
  shipped loader+gate in the harness.
- Synthetic sidecar: moved slide/split records (gate follows
  data, L1 positions no longer match), a circular_doors[] record
  and a circular motion_kind doors[] record (both excluded), a
  kinematics-null door (stock, excluded), ambiguity (two
  mirrorable records within tolerance refuse the match).
- Refusal cases: missing sidecar, circular_door role smuggled
  into doors[], malformed kinematics travel, door segnum out of
  range -- feature off, loud, no crash, no literal fallback.
- Laser SoundEffect slots 416-422 read back from the staged DLL.
- Diff scope vs base: only loader + DoorPropMirror + verifier
  files (NavEdgeArrow and DoorSkinFix untouched).

Usage:
  python tools/verify_doorprop_sidecar.py \
      --staged-dll D:\\phase2b4-doorprop-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --pair-dir C:\\ProgramData\\Revival\\Overload \
      --repo D:\\phase2b4-doorprop-wt --base 1f6d9ed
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
    d = {"logs": [], "doors": [], "gatetests": {}, "slots": {},
         "types": {}, "fields": {}, "helpers": {}}
    for line in out.splitlines():
        line = line.strip()
        if line.startswith("LOG "):
            d["logs"].append(line[4:])
        elif line.startswith("DOOR "):
            p = line.split()
            rec = {"pos": (float(p[1]), float(p[2]), float(p[3]))}
            rec.update(dict(kv.split("=", 1) for kv in p[4:]))
            d["doors"].append(rec)
        elif line.startswith("GATETEST "):
            p = line.split()
            d["gatetests"][p[1]] = dict(kv.split("=", 1) for kv in p[2:])
        elif line.startswith("HELPER "):
            k, v = line[7:].split("=", 1)
            d["helpers"][k] = v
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


def mirrorable(r):
    k = r.get("kinematics")
    if r["role"] != "door" or not k or k.get("route") != "stock":
        return False
    if not (k.get("open_s", 0) > 0 and k.get("close_s", 0) > 0):
        return False
    names = k.get("leaf_names") or {}
    if k["motion_kind"] == "slide":
        return (isinstance(k["travel_m"], (int, float))
                and k["travel_m"] > 0 and bool(names.get("leaf")))
    if k["motion_kind"] == "split":
        t = k["travel_m"]
        return (isinstance(t, dict)
                and all(t[x] > 0 for x in
                        ("up", "down", "left", "right"))
                and all(names.get(x) for x in
                        ("top", "left", "right", "bottom")))
    return False


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--pair-dir", required=True,
                    help="dir holding live d3_sp_level01.sp + sidecar")
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="1f6d9ed")
    args = ap.parse_args()
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_doorprop_sidecar_harness.cs")

    print("staged DLL %s (%d B, sha256 %s)" % (
        args.staged_dll, os.path.getsize(args.staged_dll),
        sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (
        args.live_dll, os.path.getsize(args.live_dll),
        sha256(args.live_dll)))

    # ---- independent literal extraction from pre-change source ----
    rc, old = git(args.repo, "show",
                  args.base + ":GameMod/DoorPropMirror.cs")
    assert rc == 0, "git show DoorPropMirror base failed"

    def vec_literal(field):
        m = re.search(field + r"\s*=\s*new Vector3\(\s*([0-9.]+)f,\s*"
                      r"([0-9.]+)f,\s*([0-9.]+)f\)", old)
        return tuple(float(x) for x in m.groups()) if m else None

    def float_literal(field):
        m = re.search(field + r"\s*=\s*([0-9.]+)f", old)
        return float(m.group(1)) if m else None

    positions = {
        "slide1": vec_literal("kFirstDoorPos"),
        "slide2": vec_literal("kSecondDoorPos"),
        "split1": vec_literal("kCovert1FirstDoorPos"),
    }
    check("pre-change door position literals extracted (3)",
          None not in positions.values(), str(positions))
    lit = {f: float_literal(f) for f in (
        "kOpenDurationS", "kCloseDurationS", "kStayOpenS", "kTravelM",
        "kLatchOwnTravelM", "kStockClipS", "kAnimatorSpeed",
        "kCovert1OpenDurationS", "kCovert1CloseDurationS",
        "kCovert1OpenClipEffectiveS", "kCovert1CloseClipEffectiveS",
        "kCovert1OpenSpeed", "kCovert1CloseSpeed",
        "kCovert1TopTravelM", "kCovert1BottomTravelM",
        "kCovert1LeftTravelM", "kCovert1RightTravelM",
        "kMatchToleranceM")}
    check("pre-change kinematics literals extracted",
          None not in lit.values(), str(lit))
    m = re.search(r'kCovert1TypeName\s*=\s*"([^"]+)"', old)
    type_name = m.group(1) if m else None
    m = re.search(r"kCovert1MineIndex\s*=\s*([0-9]+)", old)
    mine_index = int(m.group(1)) if m else None
    check("pre-change type name + mine index extracted",
          type_name == "PTMC Covert 1" and mine_index == 27,
          "%s %s" % (type_name, mine_index))

    # ---- source literals gone; consumer wired; class (a) stays ----
    src = open(os.path.join(args.repo, "GameMod",
                            "DoorPropMirror.cs"),
               encoding="utf-8").read()
    code = "\n".join(re.sub(r"//.*", "", ln) for ln in src.splitlines())
    for field in ("kFirstDoorPos", "kSecondDoorPos",
                  "kCovert1FirstDoorPos", "kCovert1TypeName",
                  "kCovert1MineIndex", "kTravelM", "kLatchOwnTravelM",
                  "kLatchTravelM", "kOpenDurationS", "kCloseDurationS",
                  "kStayOpenS", "kAnimatorSpeed",
                  "kCovert1OpenDurationS", "kCovert1CloseDurationS",
                  "kCovert1OpenSpeed", "kCovert1CloseSpeed",
                  "kCovert1TopTravelM", "kCovert1BottomTravelM",
                  "kCovert1LeftTravelM", "kCovert1RightTravelM",
                  "kCovert1TopLeafName", "kLeafNameContains",
                  "kLatchNameContains", "IsFirstDoor", "IsSecondDoor",
                  "IsCovert1FirstDoor"):
        check("DoorPropMirror.cs code: no %s" % field,
              field not in code)
    check("DoorPropMirror.cs code: no pinned position literals",
          not re.search(r"new Vector3\(\s*[0-9]", code))
    check("DoorPropMirror.cs code: no hardcoded type/leaf strings",
          '"PTMC Covert 1"' not in code and '"COB_DOOR"' not in code
          and '"COVDLOCK"' not in code and '"Door_1"' not in code)
    check("DoorPropMirror.cs: consumes D3Sidecar doors[]",
          "D3Sidecar.Get()" in code and "MatchMirrorDoor" in code
          and "MotionKind" in code)
    for token in ("kMatchToleranceM = 0.05f",
                  "kSlideStockClipS = 0.5f",
                  "kSplitOpenClipEffectiveS = 0.667f",
                  "kSplitCloseClipEffectiveS = 0.644f",
                  "kAnimClosed = 0", "kAnimOpen = 1",
                  "kAnimClosing = 2"):
        check("DoorPropMirror class-(a) %s stays" % token,
              token in code)
    loader_src = open(os.path.join(args.repo, "GameMod",
                                   "D3Sidecar.cs"),
                      encoding="utf-8").read()
    check("D3Sidecar.cs: doors[] deep-validated, DoorRecord",
          "DoorRecord" in loader_src and "IsMirrorable" in loader_src
          and '"static_prop_door"' in loader_src)
    check("D3Sidecar.cs: circular_doors never parsed into Doors",
          loader_src.count("data.Doors.Add") == 1)

    # ---- DLL literal scan, live control ----
    staged = open(args.staged_dll, "rb").read()
    live = open(args.live_dll, "rb").read()
    floats = sorted({v for p in positions.values() for v in p} | {
        lit["kTravelM"], lit["kLatchOwnTravelM"],
        lit["kCovert1TopTravelM"], lit["kCovert1BottomTravelM"],
        lit["kCovert1LeftTravelM"], lit["kCovert1RightTravelM"],
        lit["kCovert1OpenSpeed"], lit["kCovert1CloseSpeed"]})
    for v in floats:
        pat = struct.pack("<f", v)
        check("live DLL control contains door float %s" % v,
              pat in live, "count=%d" % live.count(pat))
        check("staged DLL lacks door float %s" % v,
              pat not in staged, "count=%d" % staged.count(pat))
    for s in (type_name, "COB_DOOR", "COVDLOCK", "Door_1", "Door_5"):
        pat = s.encode("utf-16-le")
        check("live DLL control contains string %r" % s,
              pat in live, "count=%d" % live.count(pat))
        check("staged DLL lacks string %r" % s,
              pat not in staged, "count=%d" % staged.count(pat))

    # ---- diff scope vs base ----
    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    rc2, untracked = git(args.repo, "ls-files", "--others",
                         "--exclude-standard")
    changed = sorted(set(diff.split()) | set(untracked.split()))
    allowed = {"GameMod/D3Sidecar.cs", "GameMod/DoorPropMirror.cs",
               "tools/verify_doorprop_sidecar.py",
               "tools/verify_doorprop_sidecar_harness.cs"}
    check("diff scope only loader+DoorPropMirror+verifier",
          set(changed) <= allowed, "changed=%s" % changed)
    check("NavEdgeArrow.cs + DoorSkinFix.cs untouched",
          "GameMod/NavEdgeArrow.cs" not in changed
          and "GameMod/DoorSkinFix.cs" not in changed)

    # ---- live pair binding + values (python-side, independent) ----
    sp_path = os.path.join(args.pair_dir, "d3_sp_level01.sp")
    sidecar_path = os.path.join(args.pair_dir,
                                "d3_sp_level01-sidecar.json")
    sidecar = json.load(open(sidecar_path))
    check("live sidecar sp_sha256 binds live .sp",
          sidecar["sp_sha256"] == sha256(sp_path))
    seg_count = sidecar["sp_segment_count"]
    doors = sidecar["doors"]
    mirr = [r for r in doors if mirrorable(r)]
    check("live doors: 11 records, 9 mirrorable (2 slide + 7 split)",
          len(doors) == 11 and len(mirr) == 9
          and sum(r["kinematics"]["motion_kind"] == "slide"
                  for r in mirr) == 2
          and sum(r["kinematics"]["motion_kind"] == "split"
                  for r in mirr) == 7,
          str([(r["d3_type"], r["kinematics"]["motion_kind"]
                if r.get("kinematics") else None) for r in doors]))
    excluded = [r for r in doors if not mirrorable(r)]
    check("live doors excluded: static_prop iris + static exit",
          len(excluded) == 2
          and {r["kinematics"]["motion_kind"] for r in excluded}
          == {"iris", "static"}
          and {r["kinematics"]["route"] for r in excluded}
          == {"static_prop"},
          str([(r["role"], r["d3_type"]) for r in excluded]))
    check("live circular_doors empty on L1",
          sidecar["circular_doors"] == [])
    # Deleted position literals are 2-dp roundings of precise records.
    precise = {}
    for name, pos in positions.items():
        matches = [r for r in mirr
                   if all(abs(r["pos"][i] - pos[i]) <= 0.005 + 1e-9
                          for i in range(3))]
        check("precise record rounds to deleted %s literal %s"
              % (name, pos), len(matches) == 1,
              "%s dist=%.4f m" % (
                  [m["pos"] for m in matches],
                  dist(matches[0]["pos"], pos) if matches else -1))
        if matches:
            precise[name] = matches[0]
            check("%s precise inside old %.2f m match tolerance"
                  % (name, lit["kMatchToleranceM"]),
                  dist(matches[0]["pos"], pos)
                  <= lit["kMatchToleranceM"])
    slides = [r for r in mirr
              if r["kinematics"]["motion_kind"] == "slide"]
    splits = [r for r in mirr
              if r["kinematics"]["motion_kind"] == "split"]
    check("slide kinematics == deleted literals exactly",
          all(r["kinematics"]["travel_m"] == lit["kTravelM"]
              and r["kinematics"]["latch_travel_m"]
              == lit["kLatchOwnTravelM"]
              and r["kinematics"]["open_s"] == lit["kOpenDurationS"]
              and r["kinematics"]["close_s"] == lit["kCloseDurationS"]
              and r["kinematics"]["stay_s"] == lit["kStayOpenS"]
              and r["kinematics"]["leaf_names"] == {"leaf": "COB_DOOR"}
              and r["kinematics"]["latch_name"] == "COVDLOCK"
              for r in slides), str(slides[0]["kinematics"]))
    check("split kinematics == deleted literals exactly",
          all(r["d3_type"] == type_name
              and r["mine_index"] == mine_index
              and r["kinematics"]["travel_m"] == {
                  "up": lit["kCovert1TopTravelM"],
                  "down": lit["kCovert1BottomTravelM"],
                  "left": lit["kCovert1LeftTravelM"],
                  "right": lit["kCovert1RightTravelM"]}
              and r["kinematics"]["open_s"]
              == lit["kCovert1OpenDurationS"]
              and r["kinematics"]["close_s"]
              == lit["kCovert1CloseDurationS"]
              and r["kinematics"]["stay_s"] == lit["kStayOpenS"]
              for r in splits), str(splits[0]["kinematics"]))
    check("derived slide speed == deleted literal exactly",
          lit["kStockClipS"] / lit["kOpenDurationS"]
          == lit["kAnimatorSpeed"])
    check("derived split speeds are precise values literals rounded",
          abs(lit["kCovert1OpenClipEffectiveS"]
              / lit["kCovert1OpenDurationS"]
              - lit["kCovert1OpenSpeed"]) <= 0.005
          and abs(lit["kCovert1CloseClipEffectiveS"]
                  / lit["kCovert1CloseDurationS"]
                  - lit["kCovert1CloseSpeed"]) <= 0.005,
          "open %.4f vs %s, close %.4f vs %s" % (
              lit["kCovert1OpenClipEffectiveS"]
              / lit["kCovert1OpenDurationS"],
              lit["kCovert1OpenSpeed"],
              lit["kCovert1CloseClipEffectiveS"]
              / lit["kCovert1CloseDurationS"],
              lit["kCovert1CloseSpeed"]))
    check("mirrorable records pairwise far apart (no cross-match)",
          all(dist(mirr[i]["pos"], mirr[j]["pos"])
              > 2 * lit["kMatchToleranceM"]
              for i in range(len(mirr))
              for j in range(i + 1, len(mirr))),
          "min=%.3f m" % min(
              dist(mirr[i]["pos"], mirr[j]["pos"])
              for i in range(len(mirr))
              for j in range(i + 1, len(mirr))))

    tmp = tempfile.mkdtemp(prefix="p2b4_verify_")
    try:
        probe = os.path.join(tmp, "verify_doorprop_sidecar_harness.exe")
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

        # ---- harness: live pair through shipped Get() + gate ----
        tests = []
        for i, r in enumerate(mirr):
            tests.append({"label": "mirr%d" % i, "x": r["pos"][0],
                          "y": r["pos"][1], "z": r["pos"][2],
                          "type": r["d3_type"]})
        for i, r in enumerate(excluded):
            tests.append({"label": "excl%d" % i, "x": r["pos"][0],
                          "y": r["pos"][1], "z": r["pos"][2],
                          "type": r["d3_type"]})
        tests.append({"label": "faraway", "x": 0.0, "y": 0.0,
                      "z": 0.0, "type": type_name})
        tests.append({"label": "unknown_type", "x": 0.0, "y": 0.0,
                      "z": 0.0, "type": "No Such Door"})
        tests_path = write_tests("real_tests.json", tests)
        rc, out = run_probe(probe, args.staged_dll, "d3_sp_level01",
                            sp_path, seg_count, "none", tests_path)
        d = parse_probe(out)
        check("harness live pair: no throw",
              d.get("threw") == "THREW False", d.get("threw", out[-500:]))
        check("harness live pair: data loaded, cached second call",
              d.get("result") == "RESULT null=False secondNull=False "
                                 "sameObject=True", d.get("result", ""))
        check("harness live pair: sp hash verified",
              d.get("data_SpHashVerified") == "True")
        check("harness live pair: DoorCount 11, mirrorable 9",
              d.get("data_DoorCount") == "11"
              and d.get("data_MirrorableDoorCount") == "9",
              "%s %s" % (d.get("data_DoorCount"),
                         d.get("data_MirrorableDoorCount")))
        got = sorted((r["pos"], r["kind"], r["mirror"])
                     for r in d["doors"])
        want = sorted((tuple(r["pos"]),
                       r["kinematics"]["motion_kind"],
                       str(mirrorable(r))) for r in doors)
        check("harness live pair: consumed doors == sidecar",
              got == want, "%s vs %s" % (got, want))
        gt = d["gatetests"]
        for i, r in enumerate(mirr):
            g = gt.get("mirr%d" % i, {})
            check("gate mirrorable %s %s: isProp+type true, kind %s"
                  % (r["d3_type"], r["pos"],
                     r["kinematics"]["motion_kind"]),
                  g.get("isProp") == "True"
                  and g.get("typeGate") == "True"
                  and g.get("matchKind")
                  == r["kinematics"]["motion_kind"]
                  and g.get("ambiguous") == "False"
                  and g.get("threw") == "False", str(g))
        for i, r in enumerate(excluded):
            g = gt.get("excl%d" % i, {})
            check("gate excluded %s (%s): isProp false"
                  % (r["d3_type"], r["kinematics"]["motion_kind"]),
                  g.get("isProp") == "False"
                  and g.get("matchKind") == "<none>", str(g))
        check("gate faraway: isProp false (type gate alone "
              "does not mirror)",
              gt.get("faraway", {}).get("isProp") == "False"
              and gt.get("faraway", {}).get("typeGate") == "True",
              str(gt.get("faraway")))
        check("gate unknown type: typeGate false",
              gt.get("unknown_type", {}).get("typeGate") == "False",
              str(gt.get("unknown_type")))
        check("harness live pair: one loaded log naming doors 11 "
              "(9 mirrorable)",
              d.get("logcount") == 1
              and any("loaded sidecar" in l and "doors 11" in l
                      and "9 mirrorable" in l for l in d["logs"]),
              str(d["logs"]))
        for fn in ("kFirstDoorPos", "kSecondDoorPos",
                   "kCovert1FirstDoorPos", "kCovert1TypeName",
                   "kCovert1MineIndex", "kTravelM",
                   "kLatchOwnTravelM", "kCovert1TopTravelM",
                   "kCovert1BottomTravelM", "kCovert1LeftTravelM",
                   "kCovert1RightTravelM"):
            check("staged DoorPropMirror has no %s field" % fn,
                  d["fields"].get("GameMod.DoorPropMirror " + fn)
                  == "present=False")
        for fn in ("kMatchToleranceM", "kSlideStockClipS"):
            check("staged DoorPropMirror keeps class-(a) %s" % fn,
                  d["fields"].get("GameMod.DoorPropMirror " + fn)
                  == "present=True")
        check("staged motion classes renamed slide/split",
              d["types"].get("GameMod.SlideDoorPropMirrorMotion")
              == "present=True"
              and d["types"].get("GameMod.SplitDoorPropMirrorMotion")
              == "present=True"
              and d["types"].get("GameMod.DoorPropMirrorMotion")
              == "present=False"
              and d["types"].get("GameMod.Covert1DoorPropMirrorMotion")
              == "present=False", str(d["types"]))
        h = d["helpers"]
        check("helpers: offsets follow passed travels",
              h.get("leafOffset") == "1.77,0,0"
              and h.get("latchOffset") == "1.985"
              and h.get("splitOffsets") == "2.551,-1.477,-1.603,1.738",
              str(h))
        check("helpers: split speed per state + unknown unchanged",
              h.get("speedOpen") == "0.889"
              and h.get("speedCloseRev") == "0.644"
              and h.get("speedUnknown") == "1.25"
              and h.get("speedFor") == "0.5", str(h))
        check("helpers: StateFraction ramps unchanged",
              h.get("fractionOpenHalf") == "0.5"
              and h.get("fractionClosingHalf") == "0.5"
              and h.get("fractionClosed") == "0", str(h))
        check("helpers: leaf lookup by record names",
              h.get("splitLeaves") == "True,2,1,4,3"
              and h.get("splitLeavesOnSlideProp") == "False"
              and h.get("leafIndex") == "1"
              and h.get("latchIndex") == "2", str(h))
        slots = [d["slots"].get(k) for k in
                 ("kSlotHigh1", "kSlotHigh2", "kSlotHigh3", "kSlotLow1",
                  "kSlotLow2", "kSlotLow3", "kSlotMid")]
        check("laser SoundEffect slots 416-422 intact",
              slots == ["416", "417", "418", "419", "420", "421", "422"],
              str(slots))

        # ---- harness control: live DLL must FIND the fields ----
        rc, out = run_probe(probe, args.live_dll, "d3_sp_level01",
                            sp_path, seg_count, "none", "none")
        d = parse_probe(out)
        for fn in ("kFirstDoorPos", "kSecondDoorPos",
                   "kCovert1FirstDoorPos", "kCovert1TypeName",
                   "kCovert1MineIndex", "kTravelM",
                   "kCovert1TopTravelM"):
            check("live control: DoorPropMirror HAS %s" % fn,
                  d["fields"].get("GameMod.DoorPropMirror " + fn)
                  == "present=True")
        check("live control: old motion class names present",
              d["types"].get("GameMod.DoorPropMirrorMotion")
              == "present=True"
              and d["types"].get("GameMod.Covert1DoorPropMirrorMotion")
              == "present=True"
              and d["types"].get("GameMod.SlideDoorPropMirrorMotion")
              == "present=False", str(d["types"]))

        # ---- synthetic: moved records + circular excluded ----
        def synth_sidecar(sp, **overrides):
            s = json.loads(json.dumps(sidecar))
            s["level_tag"] = "synth_level"
            s["sp_file"] = "synth_level.sp"
            s["sp_segment_count"] = 999
            s["sp_sha256"] = sha256(sp)
            s["swatters"] = [
                {"role": "swatter", "pos": [1.0, 2.0, 3.0],
                 "segnum": 4, "enemy_type": "GRUNTA",
                 "skin_prefab": "entity_enemy_Swatter"}]
            s["consoles"] = []
            s["claws"] = []
            s["pits"] = []
            s["alarm"] = None
            s.update(overrides)
            return s

        slide_rec = {
            "role": "door", "pos": [10.5, 20.25, 30.75],
            "segnum": 5, "prefab": "FACTORY1",
            "d3_type": "Synth Slide", "mine_index": 9, "portal": 11,
            "lock": "NONE",
            "kinematics": {
                "motion_kind": "slide", "motion_axis": "+X",
                "travel_m": 2.25, "open_s": 1.25, "close_s": 1.5,
                "stay_s": 3.0, "d3_model": "synth.OOF",
                "route": "stock", "latch_travel_m": 0.5,
                "leaf_names": {"leaf": "SYNTH_LEAF"},
                "latch_name": "SYNTH_LATCH"}}
        split_rec = {
            "role": "door", "pos": [-40.0, 5.0, 90.0],
            "segnum": 6, "prefab": "ALIEN2",
            "d3_type": "Synth Split", "mine_index": 27, "portal": 12,
            "lock": "LEVEL1",
            "kinematics": {
                "motion_kind": "split", "motion_axis": "4-way",
                "travel_m": {"up": 2.0, "down": 1.0, "left": 1.5,
                             "right": 1.75},
                "open_s": 0.5, "close_s": 0.75, "stay_s": 3.0,
                "d3_model": "synthsplit.OOF", "route": "stock",
                "leaf_names": {"top": "S_Top", "left": "S_Left",
                               "right": "S_Right",
                               "bottom": "S_Bottom",
                               "center": "S_Center"}}}
        circ_kind_rec = {
            "role": "door", "pos": [500.0, 0.0, 0.0], "segnum": 7,
            "prefab": "OM1", "d3_type": "Synth Circular",
            "mine_index": 26, "portal": None, "lock": "NONE",
            "kinematics": {
                "motion_kind": "circular", "motion_axis": "radial",
                "travel_m": 0.0, "open_s": 1.0, "close_s": 1.0,
                "stay_s": 3.0, "d3_model": "circ.OOF",
                "route": "stock"}}
        null_kin_rec = {
            "role": "door", "pos": [600.0, 0.0, 0.0], "segnum": 8,
            "prefab": "OM1", "d3_type": "Synth Unknown",
            "mine_index": None, "portal": None, "lock": "NONE",
            "kinematics": None}
        synth_dir = os.path.join(tmp, "synth")
        os.makedirs(synth_dir)
        synth_sp = os.path.join(synth_dir, "synth_level.sp")
        open(synth_sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
        synth = synth_sidecar(
            synth_sp,
            doors=[slide_rec, split_rec, circ_kind_rec, null_kin_rec],
            circular_doors=[
                {"role": "circular_door", "pos": [700.0, 0.0, 0.0],
                 "segnum": 9, "d3_type": "circular", "mine_index": 26,
                 "kinematics": {"motion_kind": "circular",
                                "diameter_m": 5.0}}])
        json.dump(synth, open(os.path.join(
            synth_dir, "synth_level-sidecar.json"), "w"))
        synth_tests = write_tests("synth_tests.json", [
            {"label": "synth_slide", "x": 10.5, "y": 20.25,
             "z": 30.75, "type": "Synth Slide"},
            {"label": "synth_split", "x": -40.0, "y": 5.0, "z": 90.0,
             "type": "Synth Split"},
            {"label": "synth_slide_near", "x": 10.54, "y": 20.25,
             "z": 30.75, "type": "Synth Slide"},
            {"label": "synth_slide_outside", "x": 10.56, "y": 20.25,
             "z": 30.75, "type": "Synth Slide"},
            {"label": "circ_kind_pos", "x": 500.0, "y": 0.0, "z": 0.0,
             "type": "Synth Circular"},
            {"label": "null_kin_pos", "x": 600.0, "y": 0.0, "z": 0.0,
             "type": "Synth Unknown"},
            {"label": "circular_pos", "x": 700.0, "y": 0.0, "z": 0.0,
             "type": "circular"},
            {"label": "l1_slide1", "x": precise["slide1"]["pos"][0],
             "y": precise["slide1"]["pos"][1],
             "z": precise["slide1"]["pos"][2], "type": "PTMC Covert D"},
            {"label": "l1_split1", "x": precise["split1"]["pos"][0],
             "y": precise["split1"]["pos"][1],
             "z": precise["split1"]["pos"][2], "type": type_name},
        ])
        rc, out = run_probe(probe, args.staged_dll, "synth_level",
                            synth_sp, 999, "none", synth_tests)
        d = parse_probe(out)
        check("synthetic: data loaded, 4 doors 2 mirrorable",
              "null=False" in d.get("result", "")
              and d.get("data_DoorCount") == "4"
              and d.get("data_MirrorableDoorCount") == "2",
              d.get("result", out[-500:]))
        gt = d["gatetests"]
        check("synthetic gate moved slide: isProp true, kind slide",
              gt.get("synth_slide", {}).get("isProp") == "True"
              and gt.get("synth_slide", {}).get("matchKind") == "slide"
              and gt.get("synth_slide", {}).get("typeGate") == "True",
              str(gt.get("synth_slide")))
        check("synthetic gate moved split: isProp true, kind split",
              gt.get("synth_split", {}).get("isProp") == "True"
              and gt.get("synth_split", {}).get("matchKind") == "split",
              str(gt.get("synth_split")))
        check("synthetic gate 0.04 m from slide (inside 0.05): true",
              gt.get("synth_slide_near", {}).get("isProp") == "True",
              str(gt.get("synth_slide_near")))
        check("synthetic gate 0.06 m from slide (outside): false",
              gt.get("synth_slide_outside", {}).get("isProp")
              == "False", str(gt.get("synth_slide_outside")))
        check("synthetic gate circular motion_kind in doors[]: "
              "excluded", gt.get("circ_kind_pos", {}).get("isProp")
              == "False"
              and gt.get("circ_kind_pos", {}).get("typeGate")
              == "False", str(gt.get("circ_kind_pos")))
        check("synthetic gate kinematics-null door: stock, excluded",
              gt.get("null_kin_pos", {}).get("isProp") == "False",
              str(gt.get("null_kin_pos")))
        check("synthetic gate circular_doors[] position: excluded",
              gt.get("circular_pos", {}).get("isProp") == "False",
              str(gt.get("circular_pos")))
        check("synthetic gate L1 slide/split positions: false "
              "(L1 values no longer match)",
              gt.get("l1_slide1", {}).get("isProp") == "False"
              and gt.get("l1_split1", {}).get("isProp") == "False"
              and gt.get("l1_split1", {}).get("typeGate") == "False",
              "%s %s" % (gt.get("l1_slide1"), gt.get("l1_split1")))
        consumed = {r["type"]: r for r in d["doors"]}
        check("synthetic consumed slide values follow data",
              consumed.get("Synth_Slide", {}).get("travel") == "2.25"
              and consumed.get("Synth_Slide", {}).get("open") == "1.25"
              and consumed.get("Synth_Slide", {}).get("leaf")
              == "SYNTH_LEAF"
              and consumed.get("Synth_Slide", {}).get("mirror")
              == "True", str(consumed.get("Synth_Slide")))
        check("synthetic consumed split values follow data",
              consumed.get("Synth_Split", {}).get("up") == "2"
              and consumed.get("Synth_Split", {}).get("top")
              == "S_Top"
              and consumed.get("Synth_Split", {}).get("mirror")
              == "True", str(consumed.get("Synth_Split")))

        # ---- ambiguity: two mirrorable records within tolerance ----
        amb_dir = os.path.join(tmp, "ambig")
        os.makedirs(amb_dir)
        amb_sp = os.path.join(amb_dir, "synth_level.sp")
        open(amb_sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
        amb2 = json.loads(json.dumps(slide_rec))
        amb2["pos"] = [10.53, 20.25, 30.75]
        amb2["portal"] = 13
        s_amb = synth_sidecar(amb_sp, doors=[slide_rec, amb2],
                              circular_doors=[])
        json.dump(s_amb, open(os.path.join(
            amb_dir, "synth_level-sidecar.json"), "w"))
        rc, out = run_probe(probe, args.staged_dll, "synth_level",
                            amb_sp, 999, "none", synth_tests)
        d = parse_probe(out)
        gt = d["gatetests"]
        check("ambiguity: data loads, match refused not guessed",
              "null=False" in d.get("result", "")
              and gt.get("synth_slide", {}).get("isProp") == "False"
              and gt.get("synth_slide", {}).get("ambiguous") == "True",
              str(gt.get("synth_slide")))

        # ---- refusal cases: feature off, loud, no crash ----
        def refusal_case(name, setup, expect_in_log, with_gates=False):
            case_dir = os.path.join(tmp, name)
            os.makedirs(case_dir)
            sp = os.path.join(case_dir, "synth_level.sp")
            open(sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
            setup(case_dir, sp)
            rc, out = run_probe(probe, args.staged_dll, "synth_level",
                                sp, 999, "none",
                                synth_tests if with_gates else "none")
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
        check("refusal missing: gate false at synthetic + L1 doors "
              "(feature off, no literal fallback)",
              gt.get("synth_slide", {}).get("isProp") == "False"
              and gt.get("synth_slide", {}).get("threw") == "False"
              and gt.get("l1_slide1", {}).get("isProp") == "False"
              and gt.get("l1_split1", {}).get("typeGate") == "False",
              str(gt.get("synth_slide")))

        def setup_circ_role(case_dir, sp):
            bad = json.loads(json.dumps(slide_rec))
            bad["role"] = "circular_door"
            s = synth_sidecar(sp, doors=[bad], circular_doors=[])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("circular_role_in_doors", setup_circ_role,
                     "doors[0] role is circular_door")

        def setup_bad_travel(case_dir, sp):
            bad = json.loads(json.dumps(slide_rec))
            bad["kinematics"]["travel_m"] = -1.0
            s = synth_sidecar(sp, doors=[bad], circular_doors=[])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("door_travel_negative", setup_bad_travel,
                     "doors[0] kinematics.travel_m")

        def setup_bad_seg(case_dir, sp):
            bad = json.loads(json.dumps(slide_rec))
            bad["segnum"] = 9999
            s = synth_sidecar(sp, doors=[bad], circular_doors=[])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("door_segnum_out_of_range", setup_bad_seg,
                     "doors[0] segnum outside")

        def setup_bad_kind(case_dir, sp):
            bad = json.loads(json.dumps(slide_rec))
            bad["kinematics"]["motion_kind"] = "teleport"
            s = synth_sidecar(sp, doors=[bad], circular_doors=[])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("door_motion_kind_unknown", setup_bad_kind,
                     "doors[0] kinematics.motion_kind is teleport")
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
