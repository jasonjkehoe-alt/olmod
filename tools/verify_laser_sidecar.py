#!/usr/bin/env python3
"""LaserLookSound + LaserPickupUpgrade sidecar migration verifier
(Universalization Phase 2b-5, Dec 11, 2026).

Measures differently from the fix:
- Deleted literals are extracted independently from the PRE-CHANGE
  C# source (git show <base>:GameMod/LaserLookSound.cs and
  LaserPickupUpgrade.cs; base = 7921ce4, the 2b-4 head this job
  stacks on), never from the sidecar or the new code.
- Literals-gone is checked in source (comments stripped) AND in
  the staged DLL (float32 + UTF-16 string constants), with the
  live DLL 89048962... as the control that must FIND them (fields
  via reflection too).
- Consumed values: the live pair sidecar's single super_laser
  record must equal the deleted pickup literals exactly (both
  files carried the identical 4-dp position; contract section 6).
- Player tier logic: shipped IsYellow driven in the harness
  (LEVEL_0 blue, LEVEL_1+ yellow) + IL data-flow on
  LaserPickupUpgrade.PrefixInner (sidecar gate call, IMPULSE
  LEVEL_1 set via m_weapon_level, AddEnergy 20 fallback, NO
  UnlockWeapon member ref in the type -- no Reflex unlock).
- Bot red laser IL: IsBotRedLaserShot still gates beam/vulcan/
  impulse + ENEMY + GRUNTA + AI_robot_no_move (Swatter excluded)
  and now reaches the sidecar gate via IsD3Level; RedClone still
  writes _CoreColor (the Dec 11 Gyro fix); InstallFireClip slots
  416-422, no 173/175.
- Synthetic sidecar: super_laser record moved (gate follows data,
  L1 position no longer matches), role changed to pickup (gate
  off while the D3-laser gate stays on), two super_laser records.
- Refusal cases: missing sidecar, unknown pickup role, pickup
  segnum out of range, malformed pickup pos, mistyped item_type
  -- feature off, loud, no crash, no literal fallback.
- Diff scope vs base: only loader + the two laser files +
  verifier files (NavEdgeArrow untouched).

Usage:
  python tools/verify_laser_sidecar.py \
      --staged-dll D:\\phase2b4-doorprop-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --pair-dir C:\\ProgramData\\Revival\\Overload \
      --repo D:\\phase2b4-doorprop-wt --base 7921ce4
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

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import verify_gyro_red_visual as gyro  # IL decoder reuse (read-only)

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
    d = {"logs": [], "pickups": [], "gatetests": {}, "slots": {},
         "types": {}, "fields": {}, "methods": {}, "tiers": {}}
    for line in out.splitlines():
        line = line.strip()
        if line.startswith("LOG "):
            d["logs"].append(line[4:])
        elif line.startswith("PICKUP "):
            p = line.split()
            rec = {"pos": (float(p[1]), float(p[2]), float(p[3]))}
            rec.update(dict(kv.split("=", 1) for kv in p[4:]))
            d["pickups"].append(rec)
        elif line.startswith("GATETEST "):
            p = line.split()
            d["gatetests"][p[1]] = dict(kv.split("=", 1) for kv in p[2:])
        elif line.startswith("SLOT "):
            p = line.split()
            d["slots"][p[1]] = p[2]
        elif line.startswith("TYPE "):
            p = line.split()
            d["types"][p[1]] = p[2]
        elif line.startswith("FIELD "):
            p = line.split()
            d["fields"][p[1] + " " + p[2]] = " ".join(p[3:])
        elif line.startswith("METHOD "):
            p = line.split()
            d["methods"][p[1] + " " + p[2]] = p[3]
        elif line.startswith("TIER "):
            p = line.split()
            d["tiers"][p[1]] = p[2]
        elif line.startswith("HASLASER "):
            d["haslaser"] = line[9:]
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


def load_methods(path, type_names):
    """{type_name: {method_name: il}} via dnfile (gyro decoder)."""
    import dnfile
    dn = dnfile.dnPE(path)
    md = dn.net.mdtables
    raw = open(path, "rb").read()
    memberrefs = {}
    for i, mr in enumerate(md.MemberRef.rows, start=1):
        memberrefs[i] = str(mr.Name)
    methoddefs = {}
    for i, m in enumerate(md.MethodDef.rows, start=1):
        methoddefs[i] = str(m.Name)
    out = {}
    for td in md.TypeDef.rows:
        tn = str(td.TypeName)
        if tn not in type_names:
            continue
        methods = {}
        for idx in td.MethodList:
            m = idx.row
            off = None
            for s in dn.sections:
                va = s.VirtualAddress
                vsz = max(s.Misc_VirtualSize, s.SizeOfRawData)
                if va <= m.Rva < va + vsz:
                    off = s.PointerToRawData + (m.Rva - va)
                    break
            if off is None or m.Rva == 0:
                continue
            body = raw[off:off + 16384]
            b0 = body[0]
            if (b0 & 0x03) == 0x02:
                code_size = b0 >> 2
                il = body[1:1 + code_size]
            else:
                hdr_size = (body[1] >> 4) * 4
                code_size = struct.unpack_from("<I", body, 4)[0]
                il = body[hdr_size:hdr_size + code_size]
            methods[str(m.Name)] = il
        out[tn] = methods
    return dn, memberrefs, methoddefs, out


def call_names(memberrefs, methoddefs, il):
    names = set()
    for _, op, operand in gyro.decode_il(il):
        if op in (0x28, 0x6F) and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            table = (tok >> 24) & 0xFF
            row = tok & 0xFFFFFF
            if table == 0x0A:
                names.add(memberrefs.get(row, "?"))
            elif table == 0x06:
                names.add(methoddefs.get(row, "?"))
    return names


def ldstrs(dn, il):
    out = []
    for _, op, operand in gyro.decode_il(il):
        if op == 0x72 and len(operand) == 4:
            tok = struct.unpack("<I", operand)[0]
            try:
                out.append(str(dn.net.user_strings.get(tok & 0xFFFFFF)))
            except Exception:
                pass
    return out


def ldc_r4_constants(il):
    vals = set()
    for _, op, operand in gyro.decode_il(il):
        if op == 0x22 and len(operand) == 4:  # ldc.r4
            vals.add(struct.unpack("<f", operand)[0])
    return vals


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--staged-dll", required=True)
    ap.add_argument("--live-dll", required=True)
    ap.add_argument("--pair-dir", required=True,
                    help="dir holding live d3_sp_level01.sp + sidecar")
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="7921ce4")
    args = ap.parse_args()
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_laser_sidecar_harness.cs")

    print("staged DLL %s (%d B, sha256 %s)" % (
        args.staged_dll, os.path.getsize(args.staged_dll),
        sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (
        args.live_dll, os.path.getsize(args.live_dll),
        sha256(args.live_dll)))

    # ---- independent literal extraction from pre-change source ----
    rc, old_look = git(args.repo, "show",
                       args.base + ":GameMod/LaserLookSound.cs")
    assert rc == 0, "git show LaserLookSound base failed"
    rc, old_up = git(args.repo, "show",
                     args.base + ":GameMod/LaserPickupUpgrade.cs")
    assert rc == 0, "git show LaserPickupUpgrade base failed"

    def float_literal(src, field):
        m = re.search(field + r"\s*=\s*([0-9.]+)f", src)
        return float(m.group(1)) if m else None

    def string_literal(src, field):
        m = re.search(field + r'\s*=\s*"([^"]+)"', src)
        return m.group(1) if m else None

    pickup_look = tuple(float_literal(old_look, f) for f in
                        ("kPickupX", "kPickupY", "kPickupZ"))
    m = re.search(r"kLaserPickupPos\s*=\s*new Vector3\(\s*([0-9.]+)f,\s*"
                  r"([0-9.]+)f,\s*([0-9.]+)f\)", old_up)
    pickup_up = tuple(float(x) for x in m.groups()) if m else None
    check("pre-change pickup literals extracted, both files identical",
          None not in pickup_look and pickup_look == pickup_up,
          "look=%s upgrade=%s" % (pickup_look, pickup_up))
    level_name = string_literal(old_look, "kLevel")
    level_name_up = string_literal(old_up, "kLevelFileName")
    check("pre-change level-name gates extracted, identical",
          level_name is not None and level_name == level_name_up,
          "%s %s" % (level_name, level_name_up))
    check("pre-change bot gate was a level-name prefix check",
          'StartsWith("d3_sp_level")' in old_look)
    radius_look = float_literal(old_look, "kPickupRadius")
    radius_up = float_literal(old_up, "kGateRadius")
    check("pre-change gate radii extracted (class (a), retained)",
          radius_look == 2.0 and radius_up == 2.0,
          "%s %s" % (radius_look, radius_up))

    # ---- source literals gone; consumers wired; class (a) stays ----
    def code_of(path):
        src = open(path, encoding="utf-8-sig").read()
        return "\n".join(re.sub(r"//.*", "", ln)
                         for ln in src.splitlines())

    look_code = code_of(os.path.join(args.repo, "GameMod",
                                     "LaserLookSound.cs"))
    up_code = code_of(os.path.join(args.repo, "GameMod",
                                   "LaserPickupUpgrade.cs"))
    for field in ("kLevel", "kPickupX", "kPickupY", "kPickupZ"):
        check("LaserLookSound.cs code: no %s" % field,
              field not in look_code)
    for field in ("kLaserPickupPos", "kLevelFileName"):
        check("LaserPickupUpgrade.cs code: no %s" % field,
              field not in up_code)
    for name, code in (("LaserLookSound", look_code),
                       ("LaserPickupUpgrade", up_code)):
        check("%s.cs code: no level-name string" % name,
              '"d3_sp_level01"' not in code
              and '"d3_sp_level"' not in code
              and "LevelFileName" not in code)
        check("%s.cs code: no pickup position literals" % name,
              not any(str(v) in code for v in pickup_look))
        check("%s.cs: consumes D3Sidecar" % name,
              "D3Sidecar.Get()" in code
              and "MatchesSuperLaser" in code)
        check("%s.cs: typed WEAPON_REFLEX check stays" % name,
              "ItemType.WEAPON_REFLEX" in code)
    check("LaserLookSound.cs: sidecar-presence gate, addon pre-check",
          "IsAddOn" in look_code and "HasD3Laser" in look_code)
    check("LaserPickupUpgrade.cs: addon pre-check before loader",
          "IsAddOn" in up_code)
    for token in ("kPickupRadius = 2.0f",
                  "AI_robot_no_move",
                  "EnemyType.GRUNTA",
                  '"_CoreColor"',
                  '"mesh_laser_blue"', '"mesh_laser_yellow"',
                  '"mesh_superlaser_item"', '"laser1"',
                  '"Lazor1Hit"', '"WpnSuperLaserC"',
                  "new Color(1.0f, 0.95f, 0.25f)",
                  "new Color(0.25f, 0.45f, 1.0f)",
                  "new Color(1.0f, 0.08f, 0.05f, 1.0f)"):
        check("LaserLookSound class-(a) %s stays" % token,
              token in look_code)
    for slot in ("wep_impulse_fire_high_fx1",
                 "wep_impulse_fire_high_fx2",
                 "wep_impulse_fire_high_fx3",
                 "wep_impulse_fire_low_fx1",
                 "wep_impulse_fire_low_fx2",
                 "wep_impulse_fire_low_fx3",
                 "wep_impulse_fire_mid_r3"):
        check("LaserLookSound slot enum %s stays" % slot,
              slot in look_code)
    check("LaserPickupUpgrade class-(a) radius + tier set stays",
          "kGateRadius = 2.0f" in up_code
          and "WeaponUnlock.LEVEL_1" in up_code
          and "AddEnergy(20f)" in up_code
          and "UnlockWeapon" not in up_code)
    loader_src = open(os.path.join(args.repo, "GameMod",
                                   "D3Sidecar.cs"),
                      encoding="utf-8").read()
    check("D3Sidecar.cs: pickups[] deep-validated, PickupRecord",
          "PickupRecord" in loader_src
          and "MatchesSuperLaser" in loader_src
          and '"super_laser"' in loader_src
          and loader_src.count("data.Pickups.Add") == 1)

    # ---- DLL literal scan, live control ----
    staged = open(args.staged_dll, "rb").read()
    live = open(args.live_dll, "rb").read()
    for v in pickup_look:
        pat = struct.pack("<f", v)
        check("live DLL control contains pickup float %s" % v,
              pat in live, "count=%d" % live.count(pat))
        check("staged DLL lacks pickup float %s" % v,
              pat not in staged, "count=%d" % staged.count(pat))
    for s in (level_name, "d3_sp_level"):
        pat = s.encode("utf-16-le")
        check("live DLL control contains string %r" % s,
              pat in live, "count=%d" % live.count(pat))
        check("staged DLL lacks string %r" % s,
              pat not in staged, "count=%d" % staged.count(pat))

    # ---- IL checks (staged, with live control where meaningful) ----
    dn, memberrefs, methoddefs, types = load_methods(
        args.staged_dll,
        {"LaserLookSound", "LaserPickupUpgrade_Item_OnTriggerEnter"})
    look_m = types.get("LaserLookSound", {})
    up_m = types.get("LaserPickupUpgrade_Item_OnTriggerEnter", {})
    check("IL: LaserLookSound.IsD3Level calls D3Sidecar.Get",
          "Get" in call_names(memberrefs, methoddefs,
                              look_m.get("IsD3Level", b"")))
    check("IL: IsOurLevel delegates to IsD3Level (one gate)",
          "IsD3Level" in call_names(memberrefs, methoddefs,
                                    look_m.get("IsOurLevel", b"")))
    bot_il = look_m.get("IsBotRedLaserShot", b"")
    bot_consts = gyro.ldc_i4_constants(bot_il)
    bot_fields = gyro.field_refs(dn, bot_il)
    check("IL: bot gate types beam/vulcan/impulse (14/19/23) + ENEMY (1)",
          {14, 19, 23, 1} <= bot_consts, str(sorted(bot_consts)))
    check("IL: bot gate GRUNTA (0) + Swatter excluded "
          "(AI_robot_no_move)",
          0 in bot_consts and "AI_robot_no_move" in bot_fields
          and "robot_type" in bot_fields, str(sorted(bot_fields)))
    check("IL: bot gate reaches sidecar gate via IsD3Level",
          "IsD3Level" in call_names(memberrefs, methoddefs, bot_il))
    check("IL: RedClone writes _CoreColor (Gyro fix survives)",
          "_CoreColor" in ldstrs(dn, look_m.get("RedClone", b"")))
    install_consts = gyro.ldc_i4_constants(
        look_m.get("InstallFireClip", b""))
    check("IL: InstallFireClip slots 416-422, no 173/175",
          set(range(416, 423)) <= install_consts
          and not ({173, 175} & install_consts),
          str(sorted(install_consts)))
    check("IL: SwapPickupMesh gates on IsSuperLaserPickup",
          "IsSuperLaserPickup" in call_names(
              memberrefs, methoddefs, look_m.get("SwapPickupMesh", b"")))
    prefix_il = up_m.get("PrefixInner", b"")
    prefix_calls = call_names(memberrefs, methoddefs, prefix_il)
    prefix_fields = gyro.field_refs(dn, prefix_il)
    check("IL: pickup PrefixInner calls sidecar gate "
          "(Get + IsSuperLaserPickup)",
          "Get" in prefix_calls
          and "IsSuperLaserPickup" in prefix_calls,
          str(sorted(prefix_calls)))
    check("IL: pickup sets tier via m_weapon_level, AddXP/AddEnergy",
          "m_weapon_level" in prefix_fields
          and "AddXP" in prefix_calls
          and "AddEnergy" in prefix_calls,
          "fields=%s" % sorted(prefix_fields))
    check("IL: pickup fallback is +20 energy (ldc.r4 20)",
          20.0 in ldc_r4_constants(prefix_il),
          str(sorted(ldc_r4_constants(prefix_il))))
    all_up_calls = set()
    for il in up_m.values():
        all_up_calls |= call_names(memberrefs, methoddefs, il)
    check("IL: no UnlockWeapon call anywhere in pickup type "
          "(no Reflex unlock)",
          "UnlockWeapon" not in all_up_calls, str(sorted(all_up_calls)))
    # Live control: old gate shape present there.
    ldn, lmr, lmd, ltypes = load_methods(
        args.live_dll,
        {"LaserLookSound", "LaserPickupUpgrade_Item_OnTriggerEnter"})
    live_look = ltypes.get("LaserLookSound", {})
    check("IL live control: IsD3Level has no D3Sidecar.Get call",
          "Get" not in call_names(lmr, lmd,
                                  live_look.get("IsD3Level", b"")))
    check("IL live control: no IsSuperLaserPickup helper",
          "IsSuperLaserPickup" not in live_look)

    # ---- diff scope vs base ----
    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    rc2, untracked = git(args.repo, "ls-files", "--others",
                         "--exclude-standard")
    changed = sorted(set(diff.split()) | set(untracked.split()))
    allowed = {"GameMod/D3Sidecar.cs", "GameMod/LaserLookSound.cs",
               "GameMod/LaserPickupUpgrade.cs",
               "tools/verify_laser_sidecar.py",
               "tools/verify_laser_sidecar_harness.cs"}
    check("diff scope only loader+laser files+verifier",
          set(changed) <= allowed, "changed=%s" % changed)
    check("NavEdgeArrow.cs untouched",
          "GameMod/NavEdgeArrow.cs" not in changed)

    # ---- live pair binding + values (python-side, independent) ----
    sp_path = os.path.join(args.pair_dir, "d3_sp_level01.sp")
    sidecar_path = os.path.join(args.pair_dir,
                                "d3_sp_level01-sidecar.json")
    sidecar = json.load(open(sidecar_path))
    check("live sidecar sp_sha256 binds live .sp",
          sidecar["sp_sha256"] == sha256(sp_path))
    seg_count = sidecar["sp_segment_count"]
    pickups = sidecar["pickups"]
    supers = [r for r in pickups if r["role"] == "super_laser"]
    check("live pickups: 108 records, exactly 1 super_laser",
          len(pickups) == 108 and len(supers) == 1,
          "n=%d super=%d" % (len(pickups), len(supers)))
    sup = supers[0]
    check("super_laser pos == deleted literals exactly",
          tuple(sup["pos"]) == pickup_look,
          "%s vs %s" % (sup["pos"], pickup_look))
    check("super_laser seg/item/d3_name as emitted",
          sup["segnum"] == 760 and sup["item_type"] == "REFLEX"
          and sup["d3_name"] == "Superlaser", str(sup))
    others = [r for r in pickups if r is not sup]
    nearest = min(dist(r["pos"], sup["pos"]) for r in others)
    check("nearest other pickup > 2 m gate radius from super_laser",
          nearest > radius_look, "nearest=%.3f m" % nearest)
    key = [r for r in pickups if r["role"] == "security_key"]
    check("live pickups: exactly 1 security_key (role control)",
          len(key) == 1, str(key))

    tmp = tempfile.mkdtemp(prefix="p2b5_verify_")
    try:
        probe = os.path.join(tmp, "verify_laser_sidecar_harness.exe")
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

        # ---- harness: live pair through shipped Get() + gates ----
        tests = [
            {"label": "super_pos", "x": sup["pos"][0],
             "y": sup["pos"][1], "z": sup["pos"][2]},
            {"label": "super_near", "x": sup["pos"][0] + 1.9,
             "y": sup["pos"][1], "z": sup["pos"][2]},
            {"label": "super_outside", "x": sup["pos"][0] + 2.1,
             "y": sup["pos"][1], "z": sup["pos"][2]},
            {"label": "key_pos", "x": key[0]["pos"][0],
             "y": key[0]["pos"][1], "z": key[0]["pos"][2]},
            {"label": "faraway", "x": 0.0, "y": 0.0, "z": 0.0},
        ]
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
        check("harness live pair: PickupCount 108, SuperLaserCount 1",
              d.get("data_PickupCount") == "108"
              and d.get("data_SuperLaserCount") == "1",
              "%s %s" % (d.get("data_PickupCount"),
                         d.get("data_SuperLaserCount")))
        got_super = [r for r in d["pickups"]
                     if r.get("role") == "super_laser"]
        check("harness live pair: consumed super_laser == sidecar",
              len(got_super) == 1
              and got_super[0]["pos"] == tuple(sup["pos"])
              and got_super[0].get("seg") == "760"
              and got_super[0].get("item") == "REFLEX"
              and got_super[0].get("d3") == "Superlaser",
              str(got_super))
        check("harness live pair: HasD3Laser true (sidecar present)",
              d.get("haslaser") == "True", str(d.get("haslaser")))
        gt = d["gatetests"]
        for label, want in (("super_pos", "True"),
                            ("super_near", "True"),
                            ("super_outside", "False"),
                            ("key_pos", "False"),
                            ("faraway", "False")):
            g = gt.get(label, {})
            check("gate %s: look+upgrade both %s" % (label, want),
                  g.get("look") == want and g.get("upgrade") == want
                  and g.get("threw") == "False", str(g))
        check("harness live pair: one loaded log naming pickups 108 "
              "(1 super_laser)",
              d.get("logcount") == 1
              and any("loaded sidecar" in l and "pickups 108" in l
                      and "1 super_laser" in l for l in d["logs"]),
              str(d["logs"]))
        for fn in ("GameMod.LaserLookSound kLevel",
                   "GameMod.LaserLookSound kPickupX",
                   "GameMod.LaserLookSound kPickupY",
                   "GameMod.LaserLookSound kPickupZ",
                   "GameMod.LaserPickupUpgrade_Item_OnTriggerEnter "
                   "kLaserPickupPos",
                   "GameMod.LaserPickupUpgrade_Item_OnTriggerEnter "
                   "kLevelFileName"):
            check("staged has no %s field" % fn,
                  d["fields"].get(fn, "").startswith("present=False"),
                  d["fields"].get(fn, ""))
        for fn in ("GameMod.LaserLookSound kPickupRadius",
                   "GameMod.LaserPickupUpgrade_Item_OnTriggerEnter "
                   "kGateRadius"):
            check("staged keeps class-(a) %s = 2" % fn,
                  d["fields"].get(fn) == "present=True value=2",
                  d["fields"].get(fn, ""))
        slots = [d["slots"].get(k) for k in
                 ("kSlotHigh1", "kSlotHigh2", "kSlotHigh3", "kSlotLow1",
                  "kSlotLow2", "kSlotLow3", "kSlotMid")]
        check("laser SoundEffect slots 416-422 intact",
              slots == ["416", "417", "418", "419", "420", "421", "422"],
              str(slots))
        check("tier table: LEVEL_0 blue, LEVEL_1+ yellow",
              d["tiers"].get("LEVEL_0") == "yellow=False"
              and d["tiers"].get("LEVEL_1") == "yellow=True"
              and d["tiers"].get("LEVEL_2A") == "yellow=True"
              and d["tiers"].get("LEVEL_2B") == "yellow=True",
              str(d["tiers"]))
        for mn in ("LaserLookSound IsD3Level",
                   "LaserLookSound IsOurLevel",
                   "LaserLookSound HasD3Laser",
                   "LaserLookSound IsSuperLaserPickup",
                   "LaserLookSound IsBotRedLaserShot",
                   "LaserLookSound RedClone",
                   "LaserPickupUpgrade IsSuperLaserPickup",
                   "LaserPickupUpgrade PrefixInner"):
            check("staged method %s present" % mn,
                  d["methods"].get(mn) == "present=True",
                  d["methods"].get(mn, ""))

        # ---- harness control: live DLL must FIND the fields ----
        rc, out = run_probe(probe, args.live_dll, "d3_sp_level01",
                            sp_path, seg_count, "none", "none")
        d = parse_probe(out)
        for fn in ("GameMod.LaserLookSound kLevel",
                   "GameMod.LaserLookSound kPickupX",
                   "GameMod.LaserPickupUpgrade_Item_OnTriggerEnter "
                   "kLaserPickupPos",
                   "GameMod.LaserPickupUpgrade_Item_OnTriggerEnter "
                   "kLevelFileName"):
            check("live control: HAS %s" % fn,
                  d["fields"].get(fn, "").startswith("present=True"),
                  d["fields"].get(fn, ""))
        check("live control: no HasD3Laser / IsSuperLaserPickup helpers",
              d["methods"].get("LaserLookSound HasD3Laser")
              == "present=False"
              and d["methods"].get("LaserLookSound IsSuperLaserPickup")
              == "present=False"
              and d["methods"].get(
                  "LaserPickupUpgrade IsSuperLaserPickup")
              == "present=False", str(d["methods"]))
        check("live control: tier table same (LEVEL_0 blue, 1+ yellow)",
              d["tiers"].get("LEVEL_0") == "yellow=False"
              and d["tiers"].get("LEVEL_1") == "yellow=True",
              str(d["tiers"]))

        # ---- synthetic sidecars ----
        def synth_sidecar(sp, **overrides):
            s = json.loads(json.dumps(sidecar))
            s["level_tag"] = "synth_level"
            s["sp_file"] = "synth_level.sp"
            s["sp_segment_count"] = 999
            s["sp_sha256"] = sha256(sp)
            s["swatters"] = []
            s["consoles"] = []
            s["claws"] = []
            s["pits"] = []
            s["doors"] = []
            s["alarm"] = None
            s.update(overrides)
            return s

        def synth_case(name, pickups_list, gate_tests):
            case_dir = os.path.join(tmp, name)
            os.makedirs(case_dir)
            sp = os.path.join(case_dir, "synth_level.sp")
            open(sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
            s = synth_sidecar(sp, pickups=pickups_list)
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
            tp = write_tests(name + "_tests.json", gate_tests)
            rc, out = run_probe(probe, args.staged_dll, "synth_level",
                                sp, 999, "none", tp)
            return parse_probe(out), out

        moved = {"role": "super_laser", "pos": [10.5, 20.25, 30.75],
                 "segnum": 5, "item_type": "REFLEX",
                 "d3_name": "SynthSuper"}
        ordinary = {"role": "pickup", "pos": [50.0, 0.0, 0.0],
                    "segnum": 6, "item_type": "ENERGY",
                    "d3_name": "Energy"}
        synth_tests = [
            {"label": "moved_pos", "x": 10.5, "y": 20.25, "z": 30.75},
            {"label": "moved_near", "x": 12.4, "y": 20.25, "z": 30.75},
            {"label": "moved_outside", "x": 12.6, "y": 20.25,
             "z": 30.75},
            {"label": "ordinary_pos", "x": 50.0, "y": 0.0, "z": 0.0},
            {"label": "l1_pos", "x": sup["pos"][0], "y": sup["pos"][1],
             "z": sup["pos"][2]},
        ]
        d, out = synth_case("synth_moved", [moved, ordinary],
                            synth_tests)
        check("synthetic moved: data loaded, 2 pickups 1 super",
              "null=False" in d.get("result", "")
              and d.get("data_PickupCount") == "2"
              and d.get("data_SuperLaserCount") == "1",
              d.get("result", out[-500:]))
        check("synthetic moved: HasD3Laser true",
              d.get("haslaser") == "True")
        gt = d["gatetests"]
        for label, want in (("moved_pos", "True"),
                            ("moved_near", "True"),
                            ("moved_outside", "False"),
                            ("ordinary_pos", "False"),
                            ("l1_pos", "False")):
            g = gt.get(label, {})
            check("synthetic gate %s: look+upgrade %s" % (label, want),
                  g.get("look") == want and g.get("upgrade") == want,
                  str(g))
        got = [r for r in d["pickups"] if r.get("role") == "super_laser"]
        check("synthetic consumed super values follow data",
              len(got) == 1 and got[0]["pos"] == (10.5, 20.25, 30.75)
              and got[0].get("d3") == "SynthSuper", str(got))

        # Role changed: same position, ordinary pickup role.
        demoted = dict(moved, role="pickup")
        d, out = synth_case("synth_demoted", [demoted], synth_tests)
        gt = d["gatetests"]
        check("synthetic demoted role: data loads, SuperLaserCount 0",
              "null=False" in d.get("result", "")
              and d.get("data_SuperLaserCount") == "0",
              d.get("result", out[-500:]))
        check("synthetic demoted role: pickup gate off, "
              "D3 laser gate still on",
              gt.get("moved_pos", {}).get("look") == "False"
              and gt.get("moved_pos", {}).get("upgrade") == "False"
              and d.get("haslaser") == "True",
              str(gt.get("moved_pos")))

        # Two super_laser records: both gate.
        second = {"role": "super_laser", "pos": [-40.0, 5.0, 90.0],
                  "segnum": 7, "item_type": "REFLEX",
                  "d3_name": "SynthSuper2"}
        d, out = synth_case("synth_two", [moved, second],
                            synth_tests + [
                                {"label": "second_pos", "x": -40.0,
                                 "y": 5.0, "z": 90.0}])
        gt = d["gatetests"]
        check("synthetic two super records: count 2, both gate true",
              d.get("data_SuperLaserCount") == "2"
              and gt.get("moved_pos", {}).get("upgrade") == "True"
              and gt.get("second_pos", {}).get("upgrade") == "True",
              str(gt.get("second_pos")))

        # Ordinary pickup segnum out of range: typed-or-null only,
        # must not refuse the whole level (only super_laser segnum
        # range is enforced -- the record the consumer keys on).
        stray = dict(ordinary, segnum=9999)
        d, out = synth_case("synth_stray_seg", [moved, stray],
                            synth_tests)
        gt = d["gatetests"]
        check("synthetic ordinary segnum out of range: data loads, "
              "super gate still true",
              "null=False" in d.get("result", "")
              and gt.get("moved_pos", {}).get("upgrade") == "True",
              d.get("result", out[-500:]))

        # ---- refusal cases: feature off, loud, no crash ----
        def refusal_case(name, setup, expect_in_log, with_gates=False):
            case_dir = os.path.join(tmp, name)
            os.makedirs(case_dir)
            sp = os.path.join(case_dir, "synth_level.sp")
            open(sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
            setup(case_dir, sp)
            tp = write_tests(name + "_tests.json", synth_tests)
            rc, out = run_probe(probe, args.staged_dll, "synth_level",
                                sp, 999, "none",
                                tp if with_gates else "none")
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
            check("refusal %s: HasD3Laser false (stock laser)" % name,
                  d.get("haslaser") == "False", str(d.get("haslaser")))
            return d

        d = refusal_case("missing_sidecar",
                         lambda case_dir, sp: None,
                         "no sidecar beside the .sp", with_gates=True)
        gt = d["gatetests"]
        check("refusal missing: gate false at synthetic + L1 pickup "
              "(feature off, no literal fallback)",
              gt.get("moved_pos", {}).get("look") == "False"
              and gt.get("moved_pos", {}).get("upgrade") == "False"
              and gt.get("moved_pos", {}).get("threw") == "False"
              and gt.get("l1_pos", {}).get("upgrade") == "False",
              str(gt.get("moved_pos")))

        def setup_bad_role(case_dir, sp):
            bad = dict(moved, role="superlaser")
            s = synth_sidecar(sp, pickups=[bad])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("pickup_role_unknown", setup_bad_role,
                     "pickups[0] role is superlaser")

        def setup_bad_seg(case_dir, sp):
            bad = dict(moved, segnum=9999)
            s = synth_sidecar(sp, pickups=[bad])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("pickup_segnum_out_of_range", setup_bad_seg,
                     "pickups[0] segnum outside")

        def setup_bad_pos(case_dir, sp):
            bad = dict(moved, pos=["x", 20.25, 30.75])
            s = synth_sidecar(sp, pickups=[bad])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("pickup_pos_malformed", setup_bad_pos,
                     "pickups[0] pos is not 3 finite numbers")

        def setup_bad_item(case_dir, sp):
            bad = dict(moved, item_type=42)
            s = synth_sidecar(sp, pickups=[bad])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("pickup_item_type_mistyped", setup_bad_item,
                     "pickups[0] item_type/d3_name is not typed-or-null")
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
