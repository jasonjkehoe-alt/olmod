#!/usr/bin/env python3
"""DataClaw + LoginAlarm sidecar migration verifier
(Universalization Phase 2b-2, Dec 11, 2026).

Measures differently from the fix:
- Deleted literals are extracted independently from the PRE-CHANGE
  C# source (git show <base>:GameMod/DataClawMotion.cs /
  LoginAlarm.cs; base = the 2b-1 commit b37ad13), never from the
  sidecar or the new code.
- Literals-gone is checked in source AND in the staged DLL
  (float32 constants; .wav names as UTF-16 #US-heap strings, which
  an ASCII scan misses), with the live DLL bef8ab4b... as the
  control that must FIND them.
- Consumed values: the sidecar carries precise (4-dp) positions;
  the deleted literals were 2-dp roundings. Contract section 6
  rule: a literal with d decimals passes iff
  |sidecar - literal| <= 0.5 * 10^-d per component (here d=2, so
  <= 0.005). Alarm .wav names must equal the deleted string
  literals exactly; alarm console_pos must equal its consoles[]
  record exactly.
- The shipped loader (D3Sidecar.Get) plus the shipped consumer
  gates (VariantForConsole, IsAlarmConsole, LoginAlarmState
  feature-off state) are driven offline through a reflection
  harness with fake level state: real staging pair, synthetic
  moved/renamed sidecar (data-driven proof), alarm:null sidecar,
  and refusal cases (missing file, alarm console_pos resolving to
  no console, duplicate named console role, alarm missing
  siren_file, path-traversal siren_file).
- Keyframe tables (Phase 2c model data) byte-identical pre/post;
  class-(a) constants still present.
- Laser SoundEffect slots 416-422 read back from the staged DLL.
- Diff scope vs base: only loader + DataClawMotion + LoginAlarm +
  verifier files (NavEdgeArrow / RotatingLights untouched).

Usage:
  python tools/verify_dataclaw_loginalarm_sidecar.py \
      --staged-dll D:\\phase2b1-swatter-wt\\GameMod\\bin\\Release\\GameMod.dll \
      --live-dll "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Overload\\olmod-0.5.14\\GameMod.dll" \
      --staging-dir D:\\phase2b1-staging-wt\\output\\d3_sp_level01 \
      --repo D:\\phase2b1-swatter-wt --base b37ad13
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
    d = {"logs": [], "consoles": [], "claws": [], "gatetests": {},
         "slots": {}, "types": {}, "fields": {}}
    for line in out.splitlines():
        line = line.strip()
        if line.startswith("LOG "):
            d["logs"].append(line[4:])
        elif line.startswith("CONSOLE "):
            p = line.split()
            d["consoles"].append({
                "role": p[1], "name": p[2],
                "pos": (float(p[3]), float(p[4]), float(p[5])),
                "seg": p[6], "mine": p[7]})
        elif line.startswith("CLAW "):
            p = line.split()
            d["claws"].append({
                "name": p[1],
                "pos": (float(p[2]), float(p[3]), float(p[4])),
                "seg": p[5], "mine": p[6]})
        elif line.startswith("ALARM "):
            d["alarm"] = dict(kv.split("=", 1)
                              for kv in line[6:].split())
        elif line.startswith("GATETEST "):
            p = line.split()
            d["gatetests"][p[1]] = dict(kv.split("=", 1) for kv in p[2:])
        elif line.startswith("CONSUMER_DETAIL "):
            d["consumer_detail"] = line[16:]
        elif line.startswith("CONSUMER "):
            d["consumer"] = dict(kv.split("=", 1)
                                 for kv in line[9:].split())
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
    ap.add_argument("--base", default="b37ad13")
    args = ap.parse_args()
    harness_src = os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        "verify_dataclaw_loginalarm_sidecar_harness.cs")

    print("staged DLL %s (%d B, sha256 %s)" % (
        args.staged_dll, os.path.getsize(args.staged_dll),
        sha256(args.staged_dll)))
    print("live DLL   %s (%d B, sha256 %s)" % (
        args.live_dll, os.path.getsize(args.live_dll),
        sha256(args.live_dll)))

    # ---- independent literal extraction from pre-change source ----
    rc, claw_old = git(args.repo, "show",
                       args.base + ":GameMod/DataClawMotion.cs")
    assert rc == 0, "git show DataClawMotion base failed"
    rc, alarm_old = git(args.repo, "show",
                        args.base + ":GameMod/LoginAlarm.cs")
    assert rc == 0, "git show LoginAlarm base failed"

    def vec_literal(src, field):
        m = re.search(field + r"\s*=\s*new Vector3\(\s*([0-9.]+)f,\s*"
                      r"([0-9.]+)f,\s*([0-9.]+)f\)", src)
        return tuple(float(x) for x in m.groups()) if m else None

    lit_primary_claw = vec_literal(claw_old, "kPrimaryConsolePos")
    lit_left = vec_literal(claw_old, "kLeftConsolePos")
    lit_right = vec_literal(claw_old, "kRightConsolePos")
    lit_primary_alarm = vec_literal(alarm_old, "kPrimaryConsolePos")
    m = re.search(r'kSirenFile\s*=\s*"([^"]+)"', alarm_old)
    lit_siren = m.group(1) if m else None
    m = re.search(r'kVoiceFile\s*=\s*"([^"]+)"', alarm_old)
    lit_voice = m.group(1) if m else None
    check("pre-change DataClaw console literals extracted (3)",
          None not in (lit_primary_claw, lit_left, lit_right),
          "%s %s %s" % (lit_primary_claw, lit_left, lit_right))
    check("pre-change LoginAlarm Primary literal == DataClaw's "
          "(the duplication)",
          lit_primary_alarm == lit_primary_claw,
          str(lit_primary_alarm))
    check("pre-change alarm .wav literals extracted",
          bool(lit_siren) and bool(lit_voice),
          "%s %s" % (lit_siren, lit_voice))
    literals = {"primary_console": lit_primary_claw,
                "left_console": lit_left,
                "right_console": lit_right}

    # ---- source literals gone; consumers wired; class (a) stays ----
    claw_src = open(os.path.join(args.repo, "GameMod",
                                 "DataClawMotion.cs"),
                    encoding="utf-8").read()
    alarm_src = open(os.path.join(args.repo, "GameMod",
                                  "LoginAlarm.cs"),
                     encoding="utf-8").read()
    for name, src in (("DataClawMotion.cs", claw_src),
                      ("LoginAlarm.cs", alarm_src)):
        check("%s: no console-position field literals" % name,
              "kPrimaryConsolePos" not in src and
              "kLeftConsolePos" not in src and
              "kRightConsolePos" not in src)
        check("%s: no console coordinate literals" % name,
              not any(str(v) in src
                      for p in literals.values() for v in p))
        check("%s: consumes D3Sidecar" % name,
              "D3Sidecar.Get()" in src)
    check("LoginAlarm.cs: no .wav file-name literals/fields",
          lit_siren not in alarm_src and lit_voice not in alarm_src
          and "kSirenFile" not in alarm_src
          and "kVoiceFile" not in alarm_src)
    check("LoginAlarm.cs: alarm audio names from alarm record",
          "alarm.SirenFile" in alarm_src and
          "alarm.VoiceFile" in alarm_src)
    check("DataClawMotion.cs: variant from consoles[] role",
          "VariantForConsole" in claw_src and
          "primary_console" in claw_src)
    # Keyframe tables (2c model data) byte-identical pre/post.
    def keyframes(src):
        out = {}
        for tbl in ("kRotTimes", "kRotAngles", "kDyTimes", "kDyValues",
                    "kSecRotTimes", "kSecRotAngles", "kSecDyTimes",
                    "kSecDyValues"):
            m = re.search(tbl + r"\s*=\s*\{(.*?)\};", src, re.S)
            out[tbl] = re.sub(r"\s+", " ", m.group(1)).strip() if m else None
        return out
    check("DataClaw keyframe tables unchanged (2c, not migrated)",
          keyframes(claw_old) == keyframes(claw_src) and
          all(keyframes(claw_src).values()))
    for token in ("kSearchRadius = 2.0f", "kGateRadius = 5.0f",
                  "kClawSearchRadius = 30.0f", "kDuration = 22.0f",
                  "kSecDuration = 16.0f"):
        check("DataClaw class-(a) %s stays" % token, token in claw_src)
    for token in ("kPrimaryGateRadius = 5.0f", "kSearchRadius = 2.0f",
                  "kSirenVolume = 1.0f", "kVoiceVolume = 0.75f",
                  "kSirenMaxDistance = 150.0f", "% 2.0f"):
        check("LoginAlarm class-(a) %s stays" % token,
              token in alarm_src)
    # RotatingLights interface intact (source-level; file untouched
    # is proven by diff scope below).
    for token in ("bool LoginLevel", "bool AlarmOn",
                  "PulseTriangle", "StartSirenOn"):
        check("LoginAlarm RotatingLights interface: %s" % token,
              token in alarm_src)

    # ---- DLL literal scan, live control ----
    staged = open(args.staged_dll, "rb").read()
    live = open(args.live_dll, "rb").read()
    floats = sorted({v for p in literals.values() for v in p})
    for v in floats:
        pat = struct.pack("<f", v)
        check("live DLL control contains console float %s" % v,
              pat in live, "count=%d" % live.count(pat))
        check("staged DLL lacks console float %s" % v,
              pat not in staged, "count=%d" % staged.count(pat))
    for s in (lit_siren, lit_voice):
        pat = s.encode("utf-16-le")
        check("live DLL control contains UTF-16 %s" % s,
              pat in live, "count=%d" % live.count(pat))
        check("staged DLL lacks UTF-16 %s" % s,
              pat not in staged, "count=%d" % staged.count(pat))
        check("staged DLL lacks ASCII %s" % s,
              s.encode() not in staged)

    # ---- diff scope vs base ----
    rc, diff = git(args.repo, "diff", "--name-only", args.base)
    rc2, untracked = git(args.repo, "ls-files", "--others",
                         "--exclude-standard")
    changed = sorted(set(diff.split()) | set(untracked.split()))
    allowed = {"GameMod/D3Sidecar.cs", "GameMod/DataClawMotion.cs",
               "GameMod/LoginAlarm.cs",
               "tools/verify_dataclaw_loginalarm_sidecar.py",
               "tools/verify_dataclaw_loginalarm_sidecar_harness.cs"}
    check("diff scope only loader+DataClaw+LoginAlarm+verifier",
          set(changed) <= allowed, "changed=%s" % changed)
    check("NavEdgeArrow.cs untouched",
          "GameMod/NavEdgeArrow.cs" not in changed)
    check("RotatingLights.cs untouched",
          "GameMod/RotatingLights.cs" not in changed)

    # ---- staging pair binding + values (python-side, independent) ----
    sp_path = os.path.join(args.staging_dir, "d3_sp_level01.sp")
    sidecar_path = os.path.join(args.staging_dir,
                                "d3_sp_level01-sidecar.json")
    sidecar = json.load(open(sidecar_path))
    check("staging sidecar sp_sha256 binds staging .sp",
          sidecar["sp_sha256"] == sha256(sp_path))
    seg_count = sidecar["sp_segment_count"]
    by_role = {r["role"]: r for r in sidecar["consoles"]}
    check("staging consoles: primary/left/right roles present",
          set(by_role) == {"primary_console", "left_console",
                           "right_console"},
          str(sorted(by_role)))
    for role, lit in literals.items():
        pos = tuple(by_role[role]["pos"])
        # Contract section 6: 2-dp literal is a rounding of the
        # precise sidecar value iff per-component |diff| <= 0.005.
        check("staging %s precise %s rounds to deleted literal %s"
              % (role, pos, lit),
              all(abs(pos[i] - lit[i]) <= 0.005 + 1e-9
                  for i in range(3)),
              "dist=%.4f m" % dist(pos, lit))
        check("staging %s mine_index 30" % role,
              by_role[role]["mine_index"] == 30)
    check("staging claws: 3 dataclaw records, mine_index 21",
          len(sidecar["claws"]) == 3 and
          all(r["role"] == "dataclaw" and r["mine_index"] == 21
              for r in sidecar["claws"]),
          str([r["name"] for r in sidecar["claws"]]))
    alarm = sidecar["alarm"]
    check("staging alarm console_pos == primary consoles[] pos exactly",
          alarm["console_pos"] == by_role["primary_console"]["pos"],
          "%s vs %s" % (alarm["console_pos"],
                         by_role["primary_console"]["pos"]))
    check("staging alarm console_name == primary console name",
          alarm["console_name"] == by_role["primary_console"]["name"],
          str(alarm["console_name"]))
    check("staging alarm siren_file == deleted literal exactly",
          alarm["siren_file"] == lit_siren, alarm["siren_file"])
    check("staging alarm voice_file == deleted literal exactly",
          alarm["voice_file"] == lit_voice, alarm["voice_file"])

    tmp = tempfile.mkdtemp(prefix="p2b2_verify_")
    try:
        probe = os.path.join(
            tmp, "verify_dataclaw_loginalarm_sidecar_harness.exe")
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

        precise = {role: tuple(by_role[role]["pos"])
                   for role in literals}
        # ---- harness: real staging pair through shipped Get() ----
        tests = write_tests("real_tests.json", [
            {"label": "primary", "x": precise["primary_console"][0],
             "y": precise["primary_console"][1],
             "z": precise["primary_console"][2]},
            {"label": "left", "x": precise["left_console"][0],
             "y": precise["left_console"][1],
             "z": precise["left_console"][2]},
            {"label": "right", "x": precise["right_console"][0],
             "y": precise["right_console"][1],
             "z": precise["right_console"][2]},
            {"label": "primary_lit2dp", "x": lit_primary_claw[0],
             "y": lit_primary_claw[1], "z": lit_primary_claw[2]},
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
        got = {c["role"]: c["pos"] for c in d["consoles"]}
        check("harness real pair: consumed consoles == sidecar precise",
              got == precise, "%s vs %s" % (got, precise))
        check("harness real pair: 3 claws consumed/validated",
              d.get("data_ClawCount") == "3" and len(d["claws"]) == 3,
              str(d["claws"]))
        check("harness real pair: alarm present, resolved to primary",
              d.get("data_AlarmPresent") == "True" and
              d.get("alarm", {}).get("resolvedRole") ==
              "primary_console", str(d.get("alarm")))
        check("harness real pair: alarm consolePos == resolvedPos",
              d.get("alarm", {}).get("consolePos") ==
              d.get("alarm", {}).get("resolvedPos"),
              str(d.get("alarm")))
        check("harness real pair: consumed siren/voice == literals",
              d.get("alarm", {}).get("siren") == lit_siren and
              d.get("alarm", {}).get("voice") == lit_voice,
              str(d.get("alarm")))
        gt = d["gatetests"]
        check("gate primary: variant 0, alarm gate true",
              gt.get("primary", {}).get("variant") == "0" and
              gt.get("primary", {}).get("alarmGate") == "True",
              str(gt.get("primary")))
        check("gate left: variant 1, alarm gate false",
              gt.get("left", {}).get("variant") == "1" and
              gt.get("left", {}).get("alarmGate") == "False",
              str(gt.get("left")))
        check("gate right: variant 2, alarm gate false",
              gt.get("right", {}).get("variant") == "2" and
              gt.get("right", {}).get("alarmGate") == "False",
              str(gt.get("right")))
        check("gate at deleted 2-dp Primary literal: variant 0 "
              "(precise pos inside same 5 m gate)",
              gt.get("primary_lit2dp", {}).get("variant") == "0" and
              gt.get("primary_lit2dp", {}).get("alarmGate") == "True",
              str(gt.get("primary_lit2dp")))
        check("gate faraway: variant -1, alarm gate false, "
              "not ambiguous",
              gt.get("faraway", {}).get("variant") == "-1" and
              gt.get("faraway", {}).get("alarmGate") == "False" and
              gt.get("faraway", {}).get("ambiguous") == "False",
              str(gt.get("faraway")))
        check("harness real pair: one loud loaded log line naming "
              "consoles/claws/alarm",
              d.get("logcount") == 1 and
              any("loaded sidecar" in l and "consoles 3" in l and
                  "claws 3" in l and "alarm yes" in l
                  for l in d["logs"]), str(d["logs"]))
        for tn, fn in (
                ("GameMod.TriggerBase_OnTrigger_DataClawMotion",
                 "kPrimaryConsolePos"),
                ("GameMod.TriggerBase_OnTrigger_DataClawMotion",
                 "kLeftConsolePos"),
                ("GameMod.TriggerBase_OnTrigger_DataClawMotion",
                 "kRightConsolePos"),
                ("GameMod.LoginAlarmState", "kPrimaryConsolePos"),
                ("GameMod.LoginAlarmAudio", "kSirenFile"),
                ("GameMod.LoginAlarmAudio", "kVoiceFile")):
            check("staged %s has no %s field" % (tn, fn),
                  d["fields"].get(tn + " " + fn) == "present=False")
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
        check("live control: no D3Sidecar type",
              d["types"].get("GameMod.D3Sidecar") == "present=False")
        for tn, fn in (
                ("GameMod.TriggerBase_OnTrigger_DataClawMotion",
                 "kPrimaryConsolePos"),
                ("GameMod.TriggerBase_OnTrigger_DataClawMotion",
                 "kLeftConsolePos"),
                ("GameMod.TriggerBase_OnTrigger_DataClawMotion",
                 "kRightConsolePos"),
                ("GameMod.LoginAlarmState", "kPrimaryConsolePos"),
                ("GameMod.LoginAlarmAudio", "kSirenFile"),
                ("GameMod.LoginAlarmAudio", "kVoiceFile")):
            check("live control: %s HAS %s" % (tn, fn),
                  d["fields"].get(tn + " " + fn) == "present=True")

        # ---- synthetic sidecar: behavior follows data, not L1 ----
        synth_dir = os.path.join(tmp, "synth")
        os.makedirs(synth_dir)
        synth_sp = os.path.join(synth_dir, "synth_level.sp")
        open(synth_sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
        synth = json.loads(json.dumps(sidecar))
        synth["level_tag"] = "synth_level"
        synth["sp_file"] = "synth_level.sp"
        synth["sp_segment_count"] = 999
        synth["sp_sha256"] = sha256(synth_sp)
        # Consoles moved far from L1; a generic console and an
        # ambiguous pair added; alarm renamed + re-pointed at the
        # moved primary; claws moved. Segnums inside 999.
        synth["consoles"] = [
            {"role": "primary_console", "name": "SynthPrimary",
             "pos": [10.5, 20.25, 30.75], "segnum": 5,
             "mine_index": 30, "d3_type": "Consoleturnonswitch"},
            {"role": "left_console", "name": "SynthLeft",
             "pos": [-40.0, 5.0, 90.0], "segnum": 6,
             "mine_index": 30, "d3_type": "Consoleturnonswitch"},
            {"role": "right_console", "name": "SynthRight",
             "pos": [100.0, 100.0, 100.0], "segnum": 7,
             "mine_index": 30, "d3_type": "Consoleturnonswitch"},
            {"role": "console", "name": "SynthGeneric",
             "pos": [200.0, 0.0, 0.0], "segnum": 8,
             "mine_index": 30, "d3_type": "Consoleturnonswitch"},
            {"role": "console", "name": "SynthAmbA",
             "pos": [300.0, 0.0, 0.0], "segnum": 9,
             "mine_index": 30, "d3_type": "Consoleturnonswitch"},
            {"role": "console", "name": "SynthAmbB",
             "pos": [302.0, 0.0, 0.0], "segnum": 10,
             "mine_index": 30, "d3_type": "Consoleturnonswitch"},
        ]
        synth["claws"] = [
            {"role": "dataclaw", "name": "SynthClaw",
             "pos": [15.0, 20.0, 30.0], "segnum": 11,
             "mine_index": 21, "d3_type": "Dataclaw"},
        ]
        synth["alarm"] = {
            "console_name": "SynthPrimary",
            "console_pos": [10.5, 20.25, 30.75],
            "siren_file": "synthsiren.wav",
            "voice_file": "synthvoice.wav",
        }
        # Keep other sections' segnums valid under 999: swatters
        # from the real sidecar may exceed it; replace with a
        # synthetic record (Swatter regression has its own verifier).
        synth["swatters"] = [
            {"role": "swatter", "pos": [1.0, 2.0, 3.0], "segnum": 4,
             "enemy_type": "GRUNTA",
             "skin_prefab": "entity_enemy_Swatter"}]
        json.dump(synth, open(os.path.join(
            synth_dir, "synth_level-sidecar.json"), "w"))
        tests = write_tests("synth_tests.json", [
            {"label": "synth_primary", "x": 10.5, "y": 20.25,
             "z": 30.75},
            {"label": "synth_left", "x": -40.0, "y": 5.0, "z": 90.0},
            {"label": "synth_generic", "x": 200.0, "y": 0.0, "z": 0.0},
            {"label": "synth_ambiguous", "x": 301.0, "y": 0.0,
             "z": 0.0},
            {"label": "l1_primary", "x": precise["primary_console"][0],
             "y": precise["primary_console"][1],
             "z": precise["primary_console"][2]},
        ])
        rc, out = run_probe(probe, args.staged_dll, "synth_level",
                            synth_sp, 999, "none", tests)
        d = parse_probe(out)
        check("synthetic: data loaded", "null=False" in d.get("result", ""),
              d.get("result", out[-500:]))
        got = {c["role"]: c["pos"] for c in d["consoles"]
               if c["role"] != "console"}
        check("synthetic: consumed consoles follow synthetic data",
              got == {"primary_console": (10.5, 20.25, 30.75),
                      "left_console": (-40.0, 5.0, 90.0),
                      "right_console": (100.0, 100.0, 100.0)},
              str(got))
        check("synthetic: alarm follows synthetic names/files",
              d.get("alarm", {}).get("siren") == "synthsiren.wav" and
              d.get("alarm", {}).get("voice") == "synthvoice.wav" and
              d.get("alarm", {}).get("resolvedName") == "SynthPrimary",
              str(d.get("alarm")))
        gt = d["gatetests"]
        check("synthetic gate moved primary: variant 0, alarm true",
              gt.get("synth_primary", {}).get("variant") == "0" and
              gt.get("synth_primary", {}).get("alarmGate") == "True",
              str(gt.get("synth_primary")))
        check("synthetic gate moved left: variant 1, alarm false",
              gt.get("synth_left", {}).get("variant") == "1" and
              gt.get("synth_left", {}).get("alarmGate") == "False",
              str(gt.get("synth_left")))
        check("synthetic gate generic console: variant -1 "
              "(no script variant), alarm false",
              gt.get("synth_generic", {}).get("variant") == "-1" and
              gt.get("synth_generic", {}).get("alarmGate") == "False",
              str(gt.get("synth_generic")))
        check("synthetic gate ambiguous pair: variant -1, "
              "ambiguous true",
              gt.get("synth_ambiguous", {}).get("variant") == "-1" and
              gt.get("synth_ambiguous", {}).get("ambiguous") == "True",
              str(gt.get("synth_ambiguous")))
        check("synthetic gate L1 Primary position: variant -1, "
              "alarm false (L1 values no longer match)",
              gt.get("l1_primary", {}).get("variant") == "-1" and
              gt.get("l1_primary", {}).get("alarmGate") == "False",
              str(gt.get("l1_primary")))

        # ---- alarm: null sidecar: DataClaw works, alarm off ----
        null_dir = os.path.join(tmp, "alarmnull")
        os.makedirs(null_dir)
        null_sp = os.path.join(null_dir, "synth_level.sp")
        open(null_sp, "wb").write(b"SYNTHETIC SP BYTES FOR BINDING TEST")
        s_null = json.loads(json.dumps(synth))
        s_null["sp_sha256"] = sha256(null_sp)
        s_null["alarm"] = None
        json.dump(s_null, open(os.path.join(
            null_dir, "synth_level-sidecar.json"), "w"))
        rc, out = run_probe(probe, args.staged_dll, "synth_level",
                            null_sp, 999, "none", tests)
        d = parse_probe(out)
        check("alarm null: data loads, Alarm absent",
              "null=False" in d.get("result", "") and
              d.get("data_AlarmPresent") == "False",
              d.get("result", out[-500:]))
        gt = d["gatetests"]
        check("alarm null: DataClaw variant still 0 at primary, "
              "alarm gate false everywhere",
              gt.get("synth_primary", {}).get("variant") == "0" and
              gt.get("synth_primary", {}).get("alarmGate") == "False",
              str(gt.get("synth_primary")))

        # ---- refusal cases: both features off, loud, no crash ----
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
            check("refusal %s: LoginAlarm off (LoginLevel/AlarmOn "
                  "false, no throw)" % name,
                  d.get("consumer", {}).get("loginLevel") == "False" and
                  d.get("consumer", {}).get("alarmOn") == "False" and
                  d.get("consumer", {}).get("threw") == "False",
                  str(d.get("consumer")) + " " +
                  d.get("consumer_detail", "")[:400])
            return d

        def valid_sidecar(sp, **overrides):
            s = json.loads(json.dumps(synth))
            s["sp_sha256"] = sha256(sp)
            s.update(overrides)
            return s

        d = refusal_case("missing_sidecar",
                         lambda case_dir, sp: None,
                         "no sidecar beside the .sp", with_gates=True)
        gt = d["gatetests"]
        check("refusal missing: DataClaw variant -1 and alarm gate "
              "false at synthetic primary (both features off)",
              gt.get("synth_primary", {}).get("variant") == "-1" and
              gt.get("synth_primary", {}).get("alarmGate") == "False" and
              gt.get("synth_primary", {}).get("threw") == "False",
              str(gt.get("synth_primary")))

        def setup_alarm_orphan(case_dir, sp):
            s = valid_sidecar(sp)
            s["alarm"] = dict(s["alarm"],
                              console_pos=[999.0, 999.0, 999.0])
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("alarm_console_orphan", setup_alarm_orphan,
                     "alarm console_pos resolves to no consoles[] record")

        def setup_dup_role(case_dir, sp):
            s = valid_sidecar(sp)
            s["consoles"] = s["consoles"] + [
                {"role": "primary_console", "name": "SynthPrimary2",
                 "pos": [500.0, 0.0, 0.0], "segnum": 12,
                 "mine_index": 30, "d3_type": "Consoleturnonswitch"}]
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("duplicate_primary_role", setup_dup_role,
                     "duplicates named role primary_console")

        def setup_no_siren(case_dir, sp):
            s = valid_sidecar(sp)
            s["alarm"] = dict(s["alarm"])
            del s["alarm"]["siren_file"]
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("alarm_missing_siren", setup_no_siren,
                     "alarm siren_file/voice_file")

        def setup_traversal(case_dir, sp):
            s = valid_sidecar(sp)
            s["alarm"] = dict(s["alarm"],
                              siren_file="../evil.wav")
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("alarm_path_traversal", setup_traversal,
                     "alarm siren_file/voice_file")

        def setup_bad_claw(case_dir, sp):
            s = valid_sidecar(sp)
            s["claws"] = [{"role": "notaclaw", "name": "X",
                           "pos": [0.0, 0.0, 0.0], "segnum": 3,
                           "mine_index": 21, "d3_type": "Dataclaw"}]
            json.dump(s, open(os.path.join(
                case_dir, "synth_level-sidecar.json"), "w"))
        refusal_case("bad_claw_role", setup_bad_claw,
                     "claws[0] role is notaclaw")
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
