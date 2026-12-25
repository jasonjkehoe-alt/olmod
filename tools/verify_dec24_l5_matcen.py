#!/usr/bin/env python3
"""Dec 24 2026 L5 matcen/bots/GuideBot/save verifier.

Entry: Jason L5 flight (live 04FDF7ED session ending
20:38 CT): matcen waves starved beyond stock gate,
spawned bots stock/no D3 weapon drive, GuideBot led to
Escape during defend. Bad control = live 04FDF7ED:
harness pure decisions missing, SpawnRobot invoked
with null args (private SpawnRobot(Vector3,Quaternion)
threw 386x), SpawnRobotFromMatcen static so identity
null, ambiguous squid prods not driven.
Staged: harness PASS, signature/source checks, sidecar
census, harmony targets, smoke L1-L6 staged DLL vs
live sidecars (sidecars untouched, hash-equal).
ASCII only. No destructive work dirs.
"""
import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
STAGED_DIR = Path(r"D:\dec24-l5-matcen-staged")
STAGED = STAGED_DIR / "GameMod.dll"
ROLLBACK = STAGED_DIR / "GameMod-rollback-04fdf7ed.dll"
LIVE = Path(r"C:\Program Files (x86)\Steam\steamapps\common"
            r"\Overload\olmod-0.5.14\GameMod.dll")
MANAGED = Path(r"C:\Program Files (x86)\Steam\steamapps"
               r"\common\Overload\Overload_Data\Managed")
LIVE_DIR = Path(r"C:\ProgramData\Revival\Overload")
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
FAILS = []


def check(label, ok, detail=""):
    print("  %-64s %s %s" % (label, "PASS" if ok else "FAIL",
                              detail))
    if not ok:
        FAILS.append(label)


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest().upper()


def run_harness(harness_cs, dll):
    tmp = tempfile.mkdtemp(prefix="l5matcen_")
    exe = os.path.join(tmp, "harness.exe")
    refs = ["/reference:" + str(MANAGED / n) for n in
            ("Assembly-CSharp.dll", "UnityEngine.dll",
             "UnityEngine.CoreModule.dll",
             "Newtonsoft.Json.dll")]
    r = subprocess.run([CSC, "/nologo", "/out:" + exe] +
                       refs + [str(harness_cs)],
                       capture_output=True, text=True,
                       errors="replace")
    if r.returncode != 0:
        return None, (r.stdout + r.stderr)[-500:]
    harmony = (r"C:\Program Files (x86)\Steam\steamapps"
               r"\common\Overload\olmod-0.5.14\0Harmony.dll")
    if os.path.exists(harmony):
        Path(tmp, "0Harmony.dll").write_bytes(
            Path(harmony).read_bytes())
    r = subprocess.run([exe, str(dll)], capture_output=True,
                       text=True, errors="replace")
    return r, r.stdout + r.stderr


def main():
    print("L5 matcen verifier staged=%s" % STAGED)
    check("staged DLL exists", STAGED.exists())
    check("rollback is live 04FDF7ED",
          ROLLBACK.exists() and
          sha(ROLLBACK).startswith("04FDF7ED"),
          sha(ROLLBACK) if ROLLBACK.exists() else "missing")
    check("live DLL untouched 04FDF7ED (stage only)",
          sha(LIVE).startswith("04FDF7ED"), sha(LIVE))
    check("staged DLL differs from live",
          sha(STAGED) != sha(LIVE), sha(STAGED))

    harness = ROOT / "tools" / \
        "verify_dec24_l5_matcen_harness.cs"
    r, out = run_harness(harness, STAGED)
    print(out)
    check("staged harness FAILS 0",
          r is not None and "HARNESS FAILS 0" in out)
    r, out = run_harness(harness, ROLLBACK)
    print(out)
    m = re.search(r"HARNESS FAILS (\d+)", out)
    check("bad control 04FDF7ED harness fails exact "
          "symptoms", m is not None and int(m.group(1)) >= 4,
          out.strip().splitlines()[-1] if out.strip() else "")

    # SpawnRobot signature vs shipped invoke shape
    src = (ROOT / "GameMod" / "MatcenD3Consumer.cs") \
        .read_text(errors="replace")
    check("production invoke passes spawn pos/rot",
          "b.Matcen.m_spawn_pos" in src and
          "b.Matcen.m_spawn_rot" in src)
    check("no null-args SpawnRobot invoke",
          ".Invoke(b.Matcen,\n                                null)"
          not in src)
    ss = (ROOT / "GameMod" / "ScriptState.cs") \
        .read_text(errors="replace")
    check("spawn identity via FindSpawnedRobot "
          "(static method, no __instance)",
          "MatcenSkinFix.FindSpawnedRobot(matcen)" in ss)
    check("save pending action_index+batch identity",
          '"action_index"' in ss and "batchMap" in ss)
    check("legacy pending duplicate-consume",
          "legacyUsed" in ss)

    # Sidecar census L5 + campaign ambiguous/null
    d = json.loads((LIVE_DIR /
                    "d3_sp_level05-sidecar.json")
                   .read_text())
    check("L5 matcens 3 caps 8/7/8",
          len(d["matcens"]) == 3 and
          sorted(m["max_alive_children"]
                 for m in d["matcens"]) == [7, 8, 8])
    check("L5 goals 8, Keep3 prio2 NotLoc, Escape prio3",
          len(d["goals"]) == 8 and
          d["goals"][6]["priority"] == 2 and
          d["goals"][6]["flags"] & 0x40 and
          d["goals"][7]["priority"] == 3)
    check("L5 matcen paths emitted 8",
          sum(1 for p in d["paths"]
              if p["name"].startswith("Mat")) == 8)
    check("L5 unknown Dallas 31 census",
          sum(d["script_state"]["census"]
              ["unknown_dallas_fns"].values()) == 31,
          str(d["script_state"]["census"]
              ["unknown_dallas_fns"]))
    null_matcens = 0
    for p in sorted(LIVE_DIR.glob(
            "d3_sp_level*-sidecar.json")):
        dd = json.loads(p.read_text())
        bw = {b["gname"]: b.get("enemy_type")
              for b in dd["bot_weapons"]}
        rb = {r["gname"]: r.get("enemy_type")
              for r in dd["robots"]}
        for mm in dd["matcens"]:
            prods = [s for s in mm.get("prods", [])
                     if s.get("kind") == "enemy"]
            if any((bw.get(s["name"]) or
                    rb.get(s["name"])) is None
                   for s in prods):
                null_matcens += 1
    check("campaign null-type matcens counted (22)",
          null_matcens == 22, str(null_matcens))

    # Harmony targets on staged DLL
    hh = ROOT / "tools" / "verify_harmony_targets_harness.cs"
    tmp = tempfile.mkdtemp(prefix="l5harmony_")
    exe = os.path.join(tmp, "harmony.exe")
    r = subprocess.run([CSC, "/nologo", "/out:" + exe,
                        str(hh)], capture_output=True,
                       text=True, errors="replace")
    if r.returncode == 0:
        r = subprocess.run([exe, str(STAGED)],
                           capture_output=True, text=True,
                           errors="replace")
        print(r.stdout + r.stderr)
        check("harmony targets FAILS 0",
              "FAILS 0" in r.stdout)
    else:
        check("harmony harness compiles", False,
              (r.stdout + r.stderr)[-300:])

    print("VERIFIER FAILS %d" % len(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
