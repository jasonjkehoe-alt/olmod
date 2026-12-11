#!/usr/bin/env python3
r"""RelentlessGoblin sidecar migration verifier (Phase 2b-6).

Measures differently from the fix:
- Deleted spawn literal extracted independently from pre-change
  C# source (git show <base>:GameMod/RelentlessGoblin.cs).
- Literals-gone in source (comments stripped) and staged DLL
  (float32 constants + fields via reflection), live DLL control
  must FIND them.
- Live pair: relentless_spawns[] consumed through shipped
  D3Sidecar.Get() + RelentlessGoblin.MatchRelentlessSpawn; precise
  sidecar pos is a rounding-distance from deleted literal and
  inside retained 1.0 m tolerance, so gate is true at both.
- Synthetic moved/empty/two/ambiguous/wrong-type sidecars prove
  behavior follows data; empty = feature off cleanly.
- Refusals: missing, bad role, duplicate name, malformed pos,
  segnum out of range, missing enemy_type, mistyped name/d3_index.
- IL: PrefixInner calls D3Sidecar.Get + MatchRelentlessSpawn,
  reads AI_always_pathfind_to_player/m_dying, redirects ASLEEP(0)/
  STATION(7) to PATHFIND(6); live control has no sidecar gate.
- Diff scope vs base only loader+RelentlessGoblin+verifier;
  NavEdgeArrow untouched.

Usage:
  python tools/verify_relentless_sidecar.py \
      --staged-dll D:\phase2b4-doorprop-wt\GameMod\bin\Release\GameMod.dll \
      --live-dll "C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll" \
      --pair-dir C:\ProgramData\Revival\Overload \
      --repo D:\phase2b4-doorprop-wt --base 2a1fc5d
Exit 0 iff every check passes (controls included).
"""
import argparse, hashlib, json, math, os, re, shutil, struct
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
    d = {"logs": [], "spawns": [], "gatetests": {}, "types": {},
         "fields": {}, "methods": {}}
    for line in out.splitlines():
        line = line.strip()
        if line.startswith("LOG "): d["logs"].append(line[4:])
        elif line.startswith("SPAWN "):
            p = line.split()
            rec = {"pos": (float(p[1]), float(p[2]), float(p[3]))}
            rec.update(dict(kv.split("=", 1) for kv in p[4:]))
            d["spawns"].append(rec)
        elif line.startswith("GATETEST "):
            p = line.split()
            d["gatetests"][p[1]] = dict(kv.split("=", 1) for kv in p[2:])
        elif line.startswith("TYPE "):
            p = line.split(); d["types"][p[1]] = p[2]
        elif line.startswith("FIELD "):
            p = line.split(); d["fields"][p[1] + " " + p[2]] = " ".join(p[3:])
        elif line.startswith("METHOD "):
            p = line.split(); d["methods"][p[1] + " " + p[2]] = p[3]
        elif line.startswith("RESULT "): d["result"] = line
        elif line.startswith("THREW"): d["threw"] = line
        elif line.startswith("LOGCOUNT"): d["logcount"] = int(line.split()[1])
        elif line.startswith("DATA "):
            k, v = line[5:].split("=", 1); d["data_" + k] = v
        elif "=" in line and " " not in line.split("=")[0]:
            k, v = line.split("=", 1); d[k] = v
    return d
def dist(a, b): return math.sqrt(sum((a[i]-b[i])**2 for i in range(3)))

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
    ap.add_argument("--base", default="2a1fc5d")
    args = ap.parse_args()
    harness_src = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                               "verify_relentless_sidecar_harness.cs")
    print("staged DLL %s (%d B, sha256 %s)" % (args.staged_dll,
          os.path.getsize(args.staged_dll), sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (args.live_dll,
          os.path.getsize(args.live_dll), sha256(args.live_dll)))

    rc, old = git(args.repo, "show", args.base + ":GameMod/RelentlessGoblin.cs")
    assert rc == 0, "git show RelentlessGoblin base failed"
    m = re.search(r"kFirstGoblinSpawn\s*=\s*new Vector3\(\s*([0-9.]+)f,\s*"
                  r"([0-9.]+)f,\s*([0-9.]+)f\)", old)
    literal = tuple(float(x) for x in m.groups()) if m else None
    check("pre-change spawn literal extracted independently",
          literal is not None, str(literal))
    def float_literal(field):
        mm = re.search(field + r"\s*=\s*([0-9.]+)f", old)
        return float(mm.group(1)) if mm else None
    tol = float_literal("kMatchTolerance")
    timer = float_literal("kRedirectPathfindTimer")
    check("pre-change class-(a) tolerance/timer extracted",
          tol == 1.0 and timer == 0.5, "%s %s" % (tol, timer))
    check("pre-change gate was GRUNTA+flag+literal position",
          "EnemyType.GRUNTA" in old and
          "AI_always_pathfind_to_player" in old and
          "kFirstGoblinSpawn" in old)

    def code_of(path):
        src = open(path, encoding="utf-8-sig").read()
        return "\n".join(re.sub(r"//.*", "", ln) for ln in src.splitlines())
    code = code_of(os.path.join(args.repo, "GameMod", "RelentlessGoblin.cs"))
    for token in ("kFirstGoblinSpawn", "s_firstGoblin", "EnemyType.GRUNTA"):
        check("RelentlessGoblin.cs code: no %s" % token, token not in code)
    check("RelentlessGoblin.cs code: no spawn position literals",
          not any(str(v) in code for v in literal))
    check("RelentlessGoblin.cs: consumes D3Sidecar relentless records",
          "D3Sidecar.Get()" in code and "MatchRelentlessSpawn" in code
          and "AI_always_pathfind_to_player" in code)
    for token in ("kMatchTolerance = 1.0f", "kRedirectPathfindTimer = 0.5f",
                  "AIModeType.ASLEEP", "AIModeType.STATION",
                  "AIModeType.PATHFIND", "m_dying", "m_has_seen_player"):
        check("RelentlessGoblin class-(a)/behavior %s stays" % token,
              token in code)
    loader = open(os.path.join(args.repo, "GameMod", "D3Sidecar.cs"),
                  encoding="utf-8").read()
    check("D3Sidecar.cs: relentless_spawns deep-validated",
          "RelentlessSpawnRecord" in loader and
          "MatchRelentlessSpawn" in loader and
          '"relentless_spawn"' in loader and
          loader.count("data.RelentlessSpawns.Add") == 1)

    staged = open(args.staged_dll, "rb").read()
    live = open(args.live_dll, "rb").read()
    for v in literal:
        pat = struct.pack("<f", v)
        check("live DLL control contains spawn float %s" % v,
              pat in live, "count=%d" % live.count(pat))
        check("staged DLL lacks spawn float %s" % v,
              pat not in staged, "count=%d" % staged.count(pat))
    for s in ("kFirstGoblinSpawn", "s_firstGoblin"):
        pat = s.encode("utf-8")
        check("live DLL control contains field name %s" % s,
              pat in live, "count=%d" % live.count(pat))
        check("staged DLL lacks field name %s" % s,
              pat not in staged, "count=%d" % staged.count(pat))

    dn, memberrefs, methoddefs, types = load_methods(
        args.staged_dll, {"Robot_set_AI_mode_RelentlessGoblin"})
    methods = types.get("Robot_set_AI_mode_RelentlessGoblin", {})
    prefix = methods.get("PrefixInner", b"")
    calls = call_names(memberrefs, methoddefs, prefix)
    fields = gyro.field_refs(dn, prefix)
    consts = gyro.ldc_i4_constants(prefix)
    check("IL: PrefixInner calls D3Sidecar.Get + MatchRelentlessSpawn",
          "Get" in calls and "MatchRelentlessSpawn" in calls,
          str(sorted(calls)))
    check("IL: PrefixInner reads always-pathfind flag + m_dying",
          "AI_always_pathfind_to_player" in fields and "m_dying" in fields,
          str(sorted(fields)))
    check("IL: redirect modes ASLEEP(0)/PATHFIND(6)/STATION(7) present",
          {0, 6, 7} <= consts, str(sorted(consts)))
    check("IL: PrefixInner caches identified robots (Contains/Add)",
          "Contains" in calls and "Add" in calls, str(sorted(calls)))
    ldn, lmr, lmd, ltypes = load_methods(
        args.live_dll, {"Robot_set_AI_mode_RelentlessGoblin"})
    live_methods = ltypes.get("Robot_set_AI_mode_RelentlessGoblin", {})
    live_calls = call_names(lmr, lmd, live_methods.get("PrefixInner", b""))
    check("IL live control: no D3Sidecar.Get/MatchRelentlessSpawn",
          "Get" not in live_calls and
          "MatchRelentlessSpawn" not in live_calls, str(sorted(live_calls)))
    check("IL live control: no MatchRelentlessSpawn helper",
          "MatchRelentlessSpawn" not in live_methods)

    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    rc2, untracked = git(args.repo, "ls-files", "--others", "--exclude-standard")
    changed = sorted(set(diff.split()) | set(untracked.split()))
    allowed = {"GameMod/D3Sidecar.cs", "GameMod/RelentlessGoblin.cs",
               "tools/verify_relentless_sidecar.py",
               "tools/verify_relentless_sidecar_harness.cs"}
    check("diff scope only loader+RelentlessGoblin+verifier",
          set(changed) <= allowed, "changed=%s" % changed)
    check("NavEdgeArrow.cs untouched",
          "GameMod/NavEdgeArrow.cs" not in changed)

    sp_path = os.path.join(args.pair_dir, "d3_sp_level01.sp")
    sidecar_path = os.path.join(args.pair_dir, "d3_sp_level01-sidecar.json")
    sidecar = json.load(open(sidecar_path))
    check("live sidecar sp_sha256 binds live .sp",
          sidecar["sp_sha256"] == sha256(sp_path))
    seg_count = sidecar["sp_segment_count"]
    spawns = sidecar["relentless_spawns"]
    check("live relentless_spawns: exactly 1 record", len(spawns) == 1,
          str(spawns))
    rec = spawns[0]
    check("live record role/name/enemy/seg/d3 as emitted",
          rec.get("role") == "relentless_spawn" and
          rec.get("name") == "first_goblin" and
          rec.get("enemy_type") == "GRUNTA" and
          rec.get("segnum") == 140 and rec.get("d3_index") == 35,
          str(rec))
    d = dist(rec["pos"], literal)
    check("precise sidecar pos within tolerance of deleted literal",
          d <= tol, "dist=%.6f m precise=%s literal=%s" %
          (d, rec["pos"], literal))
    check("precise pos components are literal roundings (<=0.05)",
          all(abs(rec["pos"][i] - literal[i]) <= 0.05 for i in range(3)),
          str([rec["pos"][i] - literal[i] for i in range(3)]))

    tmp = tempfile.mkdtemp(prefix="p2b6_verify_")
    try:
        probe = os.path.join(tmp, "verify_relentless_sidecar_harness.exe")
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
        def gate(label, pos, enemy="GRUNTA"):
            return {"label": label, "x": pos[0], "y": pos[1], "z": pos[2],
                    "enemy_type": enemy}

        tests = [gate("precise_pos", rec["pos"]),
                 gate("literal_pos", literal),
                 gate("near_inside", [rec["pos"][0]+0.9, rec["pos"][1], rec["pos"][2]]),
                 gate("outside", [rec["pos"][0]+1.1, rec["pos"][1], rec["pos"][2]]),
                 gate("wrong_type", rec["pos"], "DRONEA"),
                 gate("faraway", [0.0, 0.0, 0.0])]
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
        check("harness live pair: RelentlessCount 1",
              d.get("data_RelentlessCount") == "1",
              str(d.get("data_RelentlessCount")))
        check("harness consumed record == sidecar",
              len(d["spawns"]) == 1 and
              d["spawns"][0]["pos"] == tuple(rec["pos"]) and
              d["spawns"][0].get("name") == "first_goblin" and
              d["spawns"][0].get("seg") == "140" and
              d["spawns"][0].get("enemy") == "GRUNTA" and
              d["spawns"][0].get("d3") == "35", str(d["spawns"]))
        gt = d["gatetests"]
        for label, want in (("precise_pos", "True"), ("literal_pos", "True"),
                            ("near_inside", "True"), ("outside", "False"),
                            ("wrong_type", "False"), ("faraway", "False")):
            g = gt.get(label, {})
            check("gate %s match=%s" % (label, want),
                  g.get("match") == want and g.get("ambiguous") == "False"
                  and g.get("threw") == "False", str(g))
        check("gate precise_pos names first_goblin designation",
              gt.get("precise_pos", {}).get("name") == "first_goblin",
              str(gt.get("precise_pos")))
        check("harness live pair: one loaded log naming relentless_spawns 1",
              d.get("logcount") == 1 and any(
                  "loaded sidecar" in l and "relentless_spawns 1" in l
                  for l in d["logs"]), str(d["logs"]))
        for fn in ("Relentless kFirstGoblinSpawn", "Relentless s_firstGoblin"):
            check("staged has no %s field" % fn,
                  d["fields"].get(fn, "").startswith("present=False"),
                  d["fields"].get(fn, ""))
        check("staged keeps cache field s_relentlessRobots",
              d["fields"].get("Relentless s_relentlessRobots", "")
              .startswith("present=True"),
              d["fields"].get("Relentless s_relentlessRobots", ""))
        for fn, want in (("Relentless kMatchTolerance", "1"),
                         ("Relentless kRedirectPathfindTimer", "0.5")):
            check("staged keeps class-(a) %s = %s" % (fn, want),
                  d["fields"].get(fn) == "present=True value=" + want,
                  d["fields"].get(fn, ""))
        for mn in ("Relentless Prefix", "Relentless PrefixInner",
                   "Relentless MatchRelentlessSpawn",
                   "Relentless HasSeenPlayer"):
            check("staged method %s present" % mn,
                  d["methods"].get(mn) == "present=True",
                  d["methods"].get(mn, ""))

        rc, out = run_probe(probe, args.live_dll, "d3_sp_level01",
                            sp_path, seg_count, "none")
        d = parse_probe(out)
        for fn in ("Relentless kFirstGoblinSpawn", "Relentless s_firstGoblin"):
            check("live control: HAS %s" % fn,
                  d["fields"].get(fn, "").startswith("present=True"),
                  d["fields"].get(fn, ""))
        check("live control: no MatchRelentlessSpawn/cache field",
              d["methods"].get("Relentless MatchRelentlessSpawn") == "present=False"
              and d["fields"].get("Relentless s_relentlessRobots", "")
              .startswith("present=False"), str(d["methods"]))

        def synth_sidecar(sp, **overrides):
            s = json.loads(json.dumps(sidecar))
            s["level_tag"] = "synth_level"; s["sp_file"] = "synth_level.sp"
            s["sp_segment_count"] = 999; s["sp_sha256"] = sha256(sp)
            for section in ("swatters", "consoles", "claws", "pits",
                            "doors", "pickups"):
                s[section] = []
            s["alarm"] = None
            s.update(overrides)
            return s
        def synth_case(name, spawns_list, gate_tests):
            case_dir = os.path.join(tmp, name); os.makedirs(case_dir)
            sp = os.path.join(case_dir, "synth_level.sp")
            open(sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
            s = synth_sidecar(sp, relentless_spawns=spawns_list)
            json.dump(s, open(os.path.join(case_dir,
                                           "synth_level-sidecar.json"), "w"))
            tp = write_tests(name + "_tests.json", gate_tests)
            rc, out = run_probe(probe, args.staged_dll, "synth_level",
                                sp, 999, tp)
            return parse_probe(out), out

        moved = {"role": "relentless_spawn", "name": "synth_hunter",
                 "pos": [10.5, 20.25, 30.75], "segnum": 5,
                 "enemy_type": "DRONEA", "d3_index": 7}
        synth_tests = [gate("moved_pos", moved["pos"], "DRONEA"),
                       gate("moved_wrong_type", moved["pos"], "GRUNTA"),
                       gate("moved_outside", [11.6, 20.25, 30.75], "DRONEA"),
                       gate("l1_pos", literal, "GRUNTA")]
        d, out = synth_case("synth_moved", [moved], synth_tests)
        gt = d["gatetests"]
        check("synthetic moved: data loaded, count 1",
              "null=False" in d.get("result", "") and
              d.get("data_RelentlessCount") == "1", d.get("result", out[-500:]))
        for label, want in (("moved_pos", "True"),
                            ("moved_wrong_type", "False"),
                            ("moved_outside", "False"),
                            ("l1_pos", "False")):
            g = gt.get(label, {})
            check("synthetic gate %s match=%s" % (label, want),
                  g.get("match") == want and g.get("threw") == "False", str(g))
        check("synthetic consumed values follow data",
              len(d["spawns"]) == 1 and
              d["spawns"][0]["pos"] == (10.5, 20.25, 30.75) and
              d["spawns"][0].get("name") == "synth_hunter" and
              d["spawns"][0].get("enemy") == "DRONEA", str(d["spawns"]))

        d, out = synth_case("synth_empty", [], synth_tests)
        gt = d["gatetests"]
        check("synthetic empty spawns: data loads, count 0, feature off",
              "null=False" in d.get("result", "") and
              d.get("data_RelentlessCount") == "0" and
              gt.get("moved_pos", {}).get("match") == "False" and
              gt.get("l1_pos", {}).get("match") == "False",
              d.get("result", out[-500:]))

        second = {"role": "relentless_spawn", "name": "second_hunter",
                  "pos": [-40.0, 5.0, 90.0], "segnum": 6,
                  "enemy_type": "GRUNTA", "d3_index": 8}
        d, out = synth_case("synth_two", [moved, second],
                            synth_tests + [gate("second_pos", second["pos"])])
        gt = d["gatetests"]
        check("synthetic two designations: count 2, both match",
              d.get("data_RelentlessCount") == "2" and
              gt.get("moved_pos", {}).get("match") == "True" and
              gt.get("second_pos", {}).get("match") == "True" and
              gt.get("second_pos", {}).get("name") == "second_hunter",
              str(gt.get("second_pos")))

        overlap = dict(moved, name="overlap_hunter",
                       pos=[10.9, 20.25, 30.75], segnum=9, d3_index=9)
        d, out = synth_case("synth_ambiguous", [moved, overlap], synth_tests)
        g = d["gatetests"].get("moved_pos", {})
        check("synthetic ambiguous overlap: match refused, flagged",
              d.get("data_RelentlessCount") == "2" and
              g.get("match") == "False" and g.get("ambiguous") == "True"
              and g.get("threw") == "False", str(g))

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
              gt.get("moved_pos", {}).get("match") == "False" and
              gt.get("l1_pos", {}).get("match") == "False" and
              gt.get("l1_pos", {}).get("threw") == "False",
              str(gt.get("l1_pos")))

        def bad_case(record):
            def setup(case_dir, sp):
                s = synth_sidecar(sp, relentless_spawns=record)
                json.dump(s, open(os.path.join(
                    case_dir, "synth_level-sidecar.json"), "w"))
            return setup
        refusal_case("bad_role", bad_case([dict(moved, role="relentless")]),
                     "relentless_spawns[0] role is relentless")
        refusal_case("duplicate_name",
                     bad_case([moved, dict(second, name="synth_hunter")]),
                     "duplicate designation name 'synth_hunter'")
        refusal_case("bad_pos", bad_case([dict(moved, pos=["x", 20.25, 30.75])]),
                     "relentless_spawns[0] pos is not 3 finite numbers")
        refusal_case("seg_out_of_range", bad_case([dict(moved, segnum=9999)]),
                     "relentless_spawns[0] segnum outside")
        no_enemy = dict(moved); del no_enemy["enemy_type"]
        refusal_case("missing_enemy_type", bad_case([no_enemy]),
                     "relentless_spawns[0] enemy_type missing")
        refusal_case("name_mistyped", bad_case([dict(moved, name=42)]),
                     "relentless_spawns[0] name is not")
        refusal_case("d3_index_mistyped", bad_case([dict(moved, d3_index="7")]),
                     "relentless_spawns[0] d3_index is not")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    print("CHECKS %d FAIL %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("VERDICT FAIL: %s" % FAILS); return 1
    print("VERDICT PASS"); return 0

if __name__ == "__main__":
    sys.exit(main())
