#!/usr/bin/env python3
r"""RotatingLights sidecar migration verifier (Phase 2b-7).

Measures differently from the fix:
- Deleted threshold literal + old gate extracted independently
  from pre-change C# source (git show <base>:GameMod/
  RotatingLights.cs).
- Literals-gone in source (comments stripped) and staged DLL
  (float32 650.0 + field name), live DLL control must FIND both.
- L1 behavior identity: all 15 mine_15 fixture positions with
  their containing-segment AABB sizes (ground truth extracted
  independently from the converter SP intermediate
  d3_sp_level01_sp.overload: PROP index 15 entities, segment
  AABBs from verts; segnums recorded below) are driven through
  shipped RotatingLight.ClassifyOutdoor with the live sidecar;
  classification must equal the deleted x-threshold gate for
  every fixture (1 outdoor, 14 indoor). Also proves bounds alone
  would misclassify 2 indoor fixtures inside the terrain AABB --
  the segment clause is load-bearing.
- Synthetic moved/empty bounds prove behavior follows data;
  empty (terrain_bounds null) = no outdoor classification,
  data still loads (indoor fixtures keep rotating).
- Refusals: missing sidecar, missing/mistyped terrain_bounds,
  bad min/max, min>max, cube count 0 / mistyped / over segment
  count -- each loud once, cached null, gate false, no crash.
- LoginAlarm interface intact: LoginLevel/AlarmOn/PulseTriangle/
  StartSirenOn present, PulseTriangle values, LensShouldBeRed
  truth table.
- IL: PostfixInner calls D3Sidecar.Get + ClassifyOutdoor;
  ClassifyOutdoor calls IsInsideTerrainBounds +
  IsTerrainCubeSize; live control has IsOutdoorAt and no
  ClassifyOutdoor.
- Diff scope vs base only loader+RotatingLights+verifier;
  NavEdgeArrow untouched.

Usage:
  python tools/verify_rotatinglights_sidecar.py \
      --staged-dll D:\phase2b4-doorprop-wt\GameMod\bin\Release\GameMod.dll \
      --live-dll "C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll" \
      --pair-dir C:\ProgramData\Revival\Overload \
      --repo D:\phase2b4-doorprop-wt --base b66d7d1
Exit 0 iff every check passes (controls included).
"""
import argparse, hashlib, json, os, re, shutil, struct
import subprocess, sys, tempfile
sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import verify_gyro_red_visual as gyro

FAILS = []; CHECKS = [0]
def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-68s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok: FAILS.append(name)
def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""): h.update(chunk)
    return h.hexdigest()
def git(repo, *args):
    r = subprocess.run(["git", "-C", repo] + list(args),
                       capture_output=True, text=True, errors="replace")
    return r.returncode, r.stdout
def run_probe(probe, dll, level, level_path, seg_count, tests_path):
    r = subprocess.run([probe, dll, level, level_path, str(seg_count),
                        "none", tests_path], capture_output=True,
                       text=True, errors="replace", timeout=300)
    return r.returncode, r.stdout + r.stderr
def parse_probe(out):
    d = {"logs": [], "gatetests": {}, "types": {}, "fields": {},
         "methods": {}, "props": {}, "lens": {}, "pulse": {}}
    for line in out.splitlines():
        line = line.strip()
        if line.startswith("LOG "): d["logs"].append(line[4:])
        elif line.startswith("GATETEST "):
            p = line.split()
            d["gatetests"][p[1]] = dict(kv.split("=", 1) for kv in p[2:])
        elif line.startswith("TYPE "):
            p = line.split(); d["types"][p[1]] = p[2]
        elif line.startswith("FIELD "):
            p = line.split(); d["fields"][p[1] + " " + p[2]] = " ".join(p[3:])
        elif line.startswith("METHOD "):
            p = line.split(); d["methods"][p[1] + " " + p[2]] = p[3]
        elif line.startswith("PROP "):
            p = line.split(); d["props"][p[1] + " " + p[2]] = p[3]
        elif line.startswith("LENS "):
            kv = dict(x.split("=", 1) for x in line[5:].split())
            d["lens"][(kv["outdoor"], kv["login"], kv["alarm"])] = kv["red"]
        elif line.startswith("PULSE "):
            kv = dict(x.split("=", 1) for x in line[6:].split())
            d["pulse"][kv["t"]] = kv["v"]
        elif line.startswith("BOUNDS "):
            p = line.split()
            d["bounds"] = tuple(float(x) for x in p[1:7])
            d["bounds_cubes"] = p[7].split("=", 1)[1]
        elif line.startswith("RESULT "): d["result"] = line
        elif line.startswith("THREW"): d["threw"] = line
        elif line.startswith("LOGCOUNT"): d["logcount"] = int(line.split()[1])
        elif line.startswith("DATA "):
            k, v = line[5:].split("=", 1); d["data_" + k] = v
        elif "=" in line and " " not in line.split("=")[0]:
            k, v = line.split("=", 1); d[k] = v
    return d

# L1 fixture ground truth (see docstring): pos, segnum, sizes of
# AABB-containing segments. Extracted 2026-12-11 from
# output/d3_sp_level01/d3_sp_level01_sp.overload (converter main
# worktree); segment AABBs recomputed from verts, containment
# eps 0.01. Independent of the shipped code and of the sidecar.
FIXTURES = [
    {"pos": [580.5058, 34.7574, 445.2091], "segnum": 1408, "sizes": [[16.0, 8.0, 16.0]]},
    {"pos": [707.683, 61.9587, 456.0433], "segnum": 647, "sizes": [[6.1514, 6.3947, 1.6875]]},
    {"pos": [707.6837, 61.9591, 446.3032], "segnum": 615, "sizes": [[6.1564, 6.3966, 1.6535]]},
    {"pos": [729.4447, 61.6407, 414.9244], "segnum": 739, "sizes": [[7.989, 8.9344, 10.8387], [10.0363, 30.2797, 11.1407]]},
    {"pos": [729.445, 61.6403, 487.4227], "segnum": 728, "sizes": [[7.9915, 8.9345, 10.8383], [10.0307, 30.2786, 11.1417]]},
    {"pos": [734.2369, 61.6409, 411.7225], "segnum": 633, "sizes": [[3.6824, 8.9344, 10.8387], [10.0363, 30.2797, 11.1407]]},
    {"pos": [734.2373, 61.6404, 490.6246], "segnum": 626, "sizes": [[3.6824, 8.9345, 10.8383], [10.0307, 30.2786, 11.1417]]},
    {"pos": [760.7742, 57.8633, 445.1915], "segnum": 693, "sizes": [[17.2958, 9.9966, 7.1997], [50.6865, 0.5, 50.6864]]},
    {"pos": [760.7748, 57.866, 457.1578], "segnum": 707, "sizes": [[17.2958, 9.9966, 7.1975], [50.6865, 0.5, 50.6864]]},
    {"pos": [780.027, 51.4821, 411.7227], "segnum": 669, "sizes": [[8.0202, 8.7716, 10.8389]]},
    {"pos": [780.0276, 51.4829, 490.6221], "segnum": 676, "sizes": [[8.0197, 8.7713, 10.8402]]},
    {"pos": [784.8191, 51.4822, 414.9247], "segnum": 670, "sizes": [[5.8202, 8.7716, 10.8389]]},
    {"pos": [784.8196, 51.4835, 487.4199], "segnum": 677, "sizes": [[5.8201, 8.7713, 10.8402]]},
    {"pos": [802.6544, 51.4804, 448.2928], "segnum": 685, "sizes": [[9.3882, 6.2358, 7.2369], [11.1194, 30.5223, 10.2713]]},
    {"pos": [802.6545, 51.4795, 454.0562], "segnum": 689, "sizes": [[9.3882, 6.2358, 7.2367], [11.1194, 30.5223, 10.273]]},
]
CUBE = [16.0, 8.0, 16.0]
INDOOR = [6.0, 6.0, 2.0]

def load_methods(path, type_names):
    import dnfile
    dn = dnfile.dnPE(path); md = dn.net.mdtables
    raw = open(path, "rb").read()
    memberrefs = {i: str(mr.Name) for i, mr in enumerate(md.MemberRef.rows, 1)}
    methoddefs = {i: str(m.Name) for i, m in enumerate(md.MethodDef.rows, 1)}
    out = {}
    for td in md.TypeDef.rows:
        tn = str(td.TypeName)
        if tn not in type_names: continue
        methods = {}
        for idx in td.MethodList:
            m = idx.row; off = None
            for s in dn.sections:
                va = s.VirtualAddress; vsz = max(s.Misc_VirtualSize, s.SizeOfRawData)
                if va <= m.Rva < va + vsz:
                    off = s.PointerToRawData + (m.Rva - va); break
            if off is None or m.Rva == 0: continue
            body = raw[off:off+16384]; b0 = body[0]
            if (b0 & 0x03) == 0x02:
                code_size = b0 >> 2; il = body[1:1+code_size]
            else:
                hdr = (body[1] >> 4) * 4
                code_size = struct.unpack_from("<I", body, 4)[0]
                il = body[hdr:hdr+code_size]
            methods[str(m.Name)] = il
        out[tn] = methods
    return dn, memberrefs, methoddefs, out

def call_names(memberrefs, methoddefs, il):
    names = set()
    for _, op, operand in gyro.decode_il(il):
        if op in (0x28, 0x6F) and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            table = (tok >> 24) & 0xFF; row = tok & 0xFFFFFF
            if table == 0x0A: names.add(memberrefs.get(row, "?"))
            elif table == 0x06: names.add(methoddefs.get(row, "?"))
    return names

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--pair-dir", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="b66d7d1")
    args = ap.parse_args()
    harness_src = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                               "verify_rotatinglights_sidecar_harness.cs")
    print("staged DLL %s (%d B, sha256 %s)" % (args.staged_dll,
          os.path.getsize(args.staged_dll), sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (args.live_dll,
          os.path.getsize(args.live_dll), sha256(args.live_dll)))

    rc, old = git(args.repo, "show", args.base + ":GameMod/RotatingLights.cs")
    assert rc == 0, "git show RotatingLights base failed"
    m = re.search(r"kOutdoorMaxX\s*=\s*([0-9.]+)f", old)
    threshold = float(m.group(1)) if m else None
    check("pre-change threshold literal extracted independently",
          threshold == 650.0, str(threshold))
    check("pre-change gate was pos.x < kOutdoorMaxX",
          "pos.x < kOutdoorMaxX" in old)

    def code_of(path):
        src = open(path, encoding="utf-8-sig").read()
        return "\n".join(re.sub(r"//.*", "", ln) for ln in src.splitlines())
    code = code_of(os.path.join(args.repo, "GameMod", "RotatingLights.cs"))
    for token in ("kOutdoorMaxX", "IsOutdoorAt", "650"):
        check("RotatingLights.cs code: no %s" % token, token not in code)
    check("RotatingLights.cs: consumes D3Sidecar + ClassifyOutdoor",
          "D3Sidecar.Get()" in code and "ClassifyOutdoor" in code
          and "ContainingSegmentSizes" in code
          and "IsInsideTerrainBounds" in code
          and "IsTerrainCubeSize" in code)
    check("RotatingLights.cs: no sidecar = feature off log",
          "no bound D3 sidecar; rotating lights OFF" in code)
    for token in ("kDegreesPerSecond = 120f", "kLightRange = 14.0f",
                  "kLightSpotAngle = 60.0f", "kLightIntensity = 2.0f",
                  "mesh_prop_fixedrotatinglight02",
                  "LoginAlarmState.LoginLevel",
                  "LoginAlarmState.AlarmOn",
                  "LoginAlarmState.PulseTriangle",
                  "LoginAlarmAudio.StartSirenOn"):
        check("RotatingLights class-(a)/interface %s stays" % token,
              token in code)
    loader = open(os.path.join(args.repo, "GameMod", "D3Sidecar.cs"),
                  encoding="utf-8").read()
    check("D3Sidecar.cs: terrain_bounds deep-validated",
          "TerrainBoundsRecord" in loader
          and "IsInsideTerrainBounds" in loader
          and '"terrain_bounds"' in loader
          and loader.count("data.TerrainBounds = new") == 1)

    staged = open(args.staged_dll, "rb").read()
    live = open(args.live_dll, "rb").read()
    pat = struct.pack("<f", threshold)
    check("live DLL control contains threshold float 650.0",
          pat in live, "count=%d" % live.count(pat))
    check("staged DLL lacks threshold float 650.0",
          pat not in staged, "count=%d" % staged.count(pat))
    pat = b"kOutdoorMaxX"
    check("live DLL control contains field name kOutdoorMaxX",
          pat in live, "count=%d" % live.count(pat))
    check("staged DLL lacks field name kOutdoorMaxX",
          pat not in staged, "count=%d" % staged.count(pat))

    types_wanted = {"GameplayManager_StartLevel_RotatingLights",
                    "RotatingLight"}
    dn, memberrefs, methoddefs, types = load_methods(
        args.staged_dll, types_wanted)
    postfix = types.get("GameplayManager_StartLevel_RotatingLights",
                        {}).get("PostfixInner", b"")
    calls = call_names(memberrefs, methoddefs, postfix)
    check("IL: PostfixInner calls D3Sidecar.Get + ClassifyOutdoor",
          "Get" in calls and "ClassifyOutdoor" in calls
          and "ContainingSegmentSizes" in calls, str(sorted(calls)))
    classify = types.get("RotatingLight", {}).get("ClassifyOutdoor", b"")
    calls = call_names(memberrefs, methoddefs, classify)
    check("IL: ClassifyOutdoor calls bounds + terrain-cube tests",
          "IsInsideTerrainBounds" in calls
          and "IsTerrainCubeSize" in calls, str(sorted(calls)))
    ldn, lmr, lmd, ltypes = load_methods(args.live_dll, types_wanted)
    live_postfix = ltypes.get("GameplayManager_StartLevel_RotatingLights",
                              {}).get("PostfixInner", b"")
    live_calls = call_names(lmr, lmd, live_postfix)
    check("IL live control: IsOutdoorAt, no Get/ClassifyOutdoor",
          "IsOutdoorAt" in live_calls and "ClassifyOutdoor" not in live_calls,
          str(sorted(live_calls)))
    check("IL live control: no ClassifyOutdoor method",
          "ClassifyOutdoor" not in ltypes.get("RotatingLight", {}))

    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    rc2, untracked = git(args.repo, "ls-files", "--others", "--exclude-standard")
    changed = sorted(set(diff.split()) | set(untracked.split()))
    allowed = {"GameMod/D3Sidecar.cs", "GameMod/RotatingLights.cs",
               "tools/verify_rotatinglights_sidecar.py",
               "tools/verify_rotatinglights_sidecar_harness.cs"}
    check("diff scope only loader+RotatingLights+verifier",
          set(changed) <= allowed, "changed=%s" % changed)
    check("NavEdgeArrow.cs untouched",
          "GameMod/NavEdgeArrow.cs" not in changed)

    sp_path = os.path.join(args.pair_dir, "d3_sp_level01.sp")
    sidecar_path = os.path.join(args.pair_dir, "d3_sp_level01-sidecar.json")
    sidecar = json.load(open(sidecar_path))
    check("live sidecar sp_sha256 binds live .sp",
          sidecar["sp_sha256"] == sha256(sp_path))
    seg_count = sidecar["sp_segment_count"]
    tb = sidecar["terrain_bounds"]
    check("live terrain_bounds present with cube count",
          tb is not None and tb["terrain_cube_count"] > 0, str(tb))
    old_outdoor = [f for f in FIXTURES if f["pos"][0] < threshold]
    check("ground truth: old gate = 1 outdoor / 14 indoor",
          len(FIXTURES) == 15 and len(old_outdoor) == 1,
          "outdoor segnum %s" % old_outdoor[0]["segnum"])
    def in_bounds(pos):
        return all(tb["min"][i] <= pos[i] <= tb["max"][i] for i in range(3))
    bounds_only_wrong = [f for f in FIXTURES
                         if in_bounds(f["pos"]) != (f["pos"][0] < threshold)]
    check("bounds alone would misclassify indoor fixtures (segment clause load-bearing)",
          len(bounds_only_wrong) == 2,
          "segs %s" % [f["segnum"] for f in bounds_only_wrong])

    tmp = tempfile.mkdtemp(prefix="p2b7_verify_")
    try:
        probe = os.path.join(tmp, "verify_rotatinglights_sidecar_harness.exe")
        managed = (r"C:\Program Files (x86)\Steam\steamapps\common"
                   r"\Overload\Overload_Data\Managed")
        csc = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
        r = subprocess.run([csc, "/nologo", "/out:" + probe,
            "/reference:" + os.path.join(managed, "Assembly-CSharp.dll"),
            "/reference:" + os.path.join(managed, "UnityEngine.dll"),
            "/reference:" + os.path.join(managed, "UnityEngine.CoreModule.dll"),
            "/reference:" + os.path.join(managed, "Newtonsoft.Json.dll"),
            harness_src], capture_output=True, text=True,
            errors="replace", timeout=300)
        check("harness compiles", r.returncode == 0 and os.path.exists(probe),
              (r.stdout + r.stderr)[-500:])

        def write_tests(name, tests):
            p = os.path.join(tmp, name); json.dump(tests, open(p, "w")); return p
        def gate(label, pos, sizes):
            return {"label": label, "x": pos[0], "y": pos[1], "z": pos[2],
                    "sizes": sizes}

        tests = [gate("fixture_%d" % f["segnum"], f["pos"], f["sizes"])
                 for f in FIXTURES]
        tp = write_tests("real_tests.json", tests)
        rc, out = run_probe(probe, args.staged_dll, "d3_sp_level01",
                            sp_path, seg_count, tp)
        d = parse_probe(out)
        check("harness live pair: no throw", d.get("threw") == "THREW False",
              d.get("threw", out[-500:]))
        check("harness live pair: data loaded, cached second call",
              d.get("result") == "RESULT null=False secondNull=False sameObject=True",
              d.get("result", ""))
        check("harness live pair: sp hash verified",
              d.get("data_SpHashVerified") == "True")
        check("harness consumed terrain_bounds == sidecar",
              d.get("bounds") == tuple(tb["min"] + tb["max"])
              and d.get("bounds_cubes") == str(tb["terrain_cube_count"]),
              str(d.get("bounds")) + " cubes=" + str(d.get("bounds_cubes")))
        gt = d["gatetests"]
        for f in FIXTURES:
            want = "True" if f["pos"][0] < threshold else "False"
            g = gt.get("fixture_%d" % f["segnum"], {})
            check("L1 fixture seg %d classification == old gate (%s)"
                  % (f["segnum"], want),
                  g.get("outdoor") == want and g.get("threw") == "False",
                  str(g))
        check("harness live pair: one loaded log naming terrain_bounds cubes",
              d.get("logcount") == 1 and any(
                  "loaded sidecar" in l and
                  ("terrain_bounds %d cubes" % tb["terrain_cube_count"]) in l
                  for l in d["logs"]), str(d["logs"]))
        check("staged has no kOutdoorMaxX field",
              d["fields"].get("Rotating kOutdoorMaxX", "")
              .startswith("present=False"),
              d["fields"].get("Rotating kOutdoorMaxX", ""))
        for fn, want in (("Rotating kDegreesPerSecond", "120"),
                         ("Rotating kLightRange", "14"),
                         ("Rotating kLightSpotAngle", "60"),
                         ("Rotating kLightIntensity", "2")):
            check("staged keeps class-(a) %s = %s" % (fn, want),
                  d["fields"].get(fn) == "present=True value=" + want,
                  d["fields"].get(fn, ""))
        for mn in ("Rotating ClassifyOutdoor",
                   "Rotating ContainingSegmentSizes",
                   "Rotating LensShouldBeRed"):
            check("staged method %s present" % mn,
                  d["methods"].get(mn) == "present=True",
                  d["methods"].get(mn, ""))
        check("staged: IsOutdoorAt deleted",
              d["methods"].get("Rotating IsOutdoorAt") == "present=False")
        # LoginAlarm interface intact.
        for pn in ("LoginAlarmState LoginLevel", "LoginAlarmState AlarmOn"):
            check("interface prop %s present" % pn,
                  d["props"].get(pn) == "present=True", str(d["props"]))
        for mn in ("LoginAlarmState PulseTriangle",
                   "LoginAlarmAudio StartSirenOn"):
            check("interface method %s present" % mn,
                  d["methods"].get(mn) == "present=True",
                  d["methods"].get(mn, ""))
        check("PulseTriangle values 0/0.5/1/0.5/0",
              d["pulse"] == {"0": "0", "0.5": "0.5", "1": "1",
                             "1.5": "0.5", "2": "0"}, str(d["pulse"]))
        want_lens = {}
        for outdoor in ("False", "True"):
            for login in ("False", "True"):
                for alarm in ("False", "True"):
                    want_lens[(outdoor, login, alarm)] = str(
                        outdoor == "False" and
                        (login == "False" or alarm == "True"))
        check("LensShouldBeRed truth table intact",
              d["lens"] == want_lens, str(d["lens"]))

        rc, out = run_probe(probe, args.live_dll, "d3_sp_level01",
                            sp_path, seg_count, "none")
        d = parse_probe(out)
        check("live control: HAS kOutdoorMaxX = 650",
              d["fields"].get("Rotating kOutdoorMaxX")
              == "present=True value=650",
              d["fields"].get("Rotating kOutdoorMaxX", ""))
        check("live control: IsOutdoorAt present, ClassifyOutdoor absent",
              d["methods"].get("Rotating IsOutdoorAt") == "present=True"
              and d["methods"].get("Rotating ClassifyOutdoor")
              == "present=False", str(d["methods"]))

        def synth_sidecar(sp, **overrides):
            s = json.loads(json.dumps(sidecar))
            s["level_tag"] = "synth_level"; s["sp_file"] = "synth_level.sp"
            s["sp_segment_count"] = 999; s["sp_sha256"] = sha256(sp)
            for section in ("swatters", "consoles", "claws", "pits",
                            "doors", "pickups", "relentless_spawns"):
                s[section] = []
            s["alarm"] = None
            s.update(overrides)
            return s
        def synth_case(name, bounds, gate_tests):
            case_dir = os.path.join(tmp, name); os.makedirs(case_dir)
            sp = os.path.join(case_dir, "synth_level.sp")
            open(sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
            s = synth_sidecar(sp, terrain_bounds=bounds)
            json.dump(s, open(os.path.join(case_dir,
                                           "synth_level-sidecar.json"), "w"))
            tp = write_tests(name + "_tests.json", gate_tests)
            rc, out = run_probe(probe, args.staged_dll, "synth_level",
                                sp, 999, tp)
            return parse_probe(out), out

        # Synthetic bounds around a synthetic outdoor spot; the L1
        # outdoor fixture position is outside them.
        synth_bounds = {"min": [0.0, 0.0, 0.0], "max": [100.0, 50.0, 100.0],
                        "terrain_cube_count": 42}
        synth_tests = [
            gate("cube_inside", [50.0, 25.0, 50.0], [CUBE]),
            gate("cube_on_min_corner", [0.0, 0.0, 0.0], [CUBE]),
            gate("cube_on_max_corner", [100.0, 50.0, 100.0], [CUBE]),
            gate("indoor_inside", [50.0, 25.0, 50.0], [INDOOR]),
            gate("mixed_inside", [50.0, 25.0, 50.0], [CUBE, INDOOR]),
            gate("two_cubes_inside", [50.0, 25.0, 50.0], [CUBE, CUBE]),
            gate("no_segment_inside", [50.0, 25.0, 50.0], []),
            gate("cube_outside_bounds", [150.0, 25.0, 50.0], [CUBE]),
            gate("l1_outdoor_pos", FIXTURES[0]["pos"], [CUBE]),
        ]
        want_synth = {"cube_inside": "True", "cube_on_min_corner": "True",
                      "cube_on_max_corner": "True", "indoor_inside": "False",
                      "mixed_inside": "False", "two_cubes_inside": "True",
                      "no_segment_inside": "False",
                      "cube_outside_bounds": "False",
                      "l1_outdoor_pos": "False"}
        d, out = synth_case("synth_moved", synth_bounds, synth_tests)
        gt = d["gatetests"]
        check("synthetic moved bounds: data loaded, bounds consumed",
              "null=False" in d.get("result", "")
              and d.get("bounds") == (0.0, 0.0, 0.0, 100.0, 50.0, 100.0)
              and d.get("bounds_cubes") == "42",
              d.get("result", out[-500:]))
        for label, want in sorted(want_synth.items()):
            g = gt.get(label, {})
            check("synthetic gate %s outdoor=%s" % (label, want),
                  g.get("outdoor") == want and g.get("threw") == "False",
                  str(g))

        d, out = synth_case("synth_empty", None, synth_tests)
        gt = d["gatetests"]
        check("synthetic empty bounds (null): loads, no outdoor anywhere",
              "null=False" in d.get("result", "")
              and d.get("data_TerrainBounds") == "null"
              and all(gt.get(k, {}).get("outdoor") == "False"
                      for k in want_synth),
              d.get("result", out[-500:]))
        check("synthetic empty bounds: loaded log names terrain_bounds none",
              any("terrain_bounds none" in l for l in d["logs"]),
              str(d["logs"]))

        def refusal_case(name, setup, expect_in_log, with_gates=False):
            case_dir = os.path.join(tmp, name); os.makedirs(case_dir)
            sp = os.path.join(case_dir, "synth_level.sp")
            open(sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
            setup(case_dir, sp)
            tp = write_tests(name + "_tests.json", synth_tests)
            rc, out = run_probe(probe, args.staged_dll, "synth_level", sp,
                                999, tp if with_gates else "none")
            d = parse_probe(out)
            check("refusal %s: no crash" % name,
                  d.get("threw") == "THREW False", d.get("threw", ""))
            check("refusal %s: feature off (null, cached)" % name,
                  d.get("result") == "RESULT null=True secondNull=True sameObject=True",
                  d.get("result", out[-500:]))
            check("refusal %s: loud log naming reason" % name,
                  any("REFUSED" in l and expect_in_log in l for l in d["logs"]),
                  str(d["logs"]))
            check("refusal %s: logged once" % name,
                  d.get("logcount") == 1, str(d.get("logcount")))
            return d

        d = refusal_case("missing_sidecar", lambda case_dir, sp: None,
                         "no sidecar beside the .sp", with_gates=True)
        gt = d["gatetests"]
        check("refusal missing: gate false synthetic + L1 (no fallback)",
              gt.get("cube_inside", {}).get("outdoor") == "False"
              and gt.get("l1_outdoor_pos", {}).get("outdoor") == "False"
              and gt.get("l1_outdoor_pos", {}).get("threw") == "False",
              str(gt.get("l1_outdoor_pos")))

        def bad_case(bounds, drop=False):
            def setup(case_dir, sp):
                s = synth_sidecar(sp, terrain_bounds=bounds)
                if drop: del s["terrain_bounds"]
                json.dump(s, open(os.path.join(
                    case_dir, "synth_level-sidecar.json"), "w"))
            return setup
        refusal_case("bounds_missing", bad_case(None, drop=True),
                     "required header 'terrain_bounds' missing")
        refusal_case("bounds_not_object", bad_case([0, 0, 0]),
                     "terrain_bounds is not an object or null")
        refusal_case("bounds_bad_min",
                     bad_case(dict(synth_bounds, min=["x", 0, 0])),
                     "terrain_bounds min is not 3 finite numbers")
        refusal_case("bounds_bad_max",
                     bad_case(dict(synth_bounds, max=[100, 50])),
                     "terrain_bounds max is not 3 finite numbers")
        refusal_case("bounds_min_over_max",
                     bad_case({"min": [100.0, 0.0, 0.0],
                               "max": [0.0, 50.0, 100.0],
                               "terrain_cube_count": 42}),
                     "terrain_bounds min exceeds max")
        refusal_case("bounds_count_zero",
                     bad_case(dict(synth_bounds, terrain_cube_count=0)),
                     "terrain_cube_count is not a positive integer")
        refusal_case("bounds_count_mistyped",
                     bad_case(dict(synth_bounds, terrain_cube_count="42")),
                     "terrain_cube_count is not a positive integer")
        refusal_case("bounds_count_over_segments",
                     bad_case(dict(synth_bounds, terrain_cube_count=1000)),
                     "terrain_cube_count is not a positive integer")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    print("CHECKS %d FAIL %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("VERDICT FAIL: %s" % FAILS); return 1
    print("VERDICT PASS"); return 0

if __name__ == "__main__":
    sys.exit(main())
