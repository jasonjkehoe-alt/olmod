#!/usr/bin/env python3
"""Dec 24 2026 L5 slice C verifier (doors/fan/exit).

Bad control = live 04FDF7ED DLL + live sidecars: ExitDoor
absent from doors/prop_doors, A/B kinematics_only OM1 with
no mirror records, ra_b graft/textures absent, fan cycle
59deg/30s snap loop, fan damage scripts inactive with no
hazard records. Fixed = staged DLL + staged sidecars x15.
Second cases: L3/L11 ptmc02 mirrors, L8 shaft+duct fans,
L15 fan. Negative: lever-switch track must NOT become
continuous_rotation. Harmony + smoke L1-L6,L8,L15 staged
DLL vs staged sidecars. Live DLL re-hashed unchanged.
ASCII only.
"""
import hashlib
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
STAGED_DIR = Path(r"D:\dec24-l5-doorsfan-staged")
STAGED = STAGED_DIR / "GameMod.dll"
ROLLBACK = STAGED_DIR / "GameMod-rollback-04fdf7ed.dll"
LIVE_DLL = Path(r"C:\Program Files (x86)\Steam\steamapps"
                r"\common\Overload\olmod-0.5.14\GameMod.dll")
LIVE = Path(r"C:\ProgramData\Revival\Overload")
CONV = Path(r"D:\dec24-l5-doorsfan-conv-wt")
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
FAILS = []


def check(label, ok, detail=""):
    print("  %-64s %s %s" % (label,
                              "PASS" if ok else "FAIL",
                              detail))
    if not ok:
        FAILS.append(label)


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest().upper()


def load(base, lvl):
    return json.loads(
        (base / ("d3_sp_level%02d-sidecar.json" % lvl))
        .read_text(encoding="utf-8-sig"))


def main():
    live5 = load(LIVE, 5)
    st5 = load(STAGED_DIR / "sidecars", 5)
    # --- bad control (live) ---
    check("BAD live L5 ExitDoor absent doors+prop_doors",
          not any(d.get("d3_name") == "ExitDoor"
                  for d in live5.get("doors") or []) and
          not any(d.get("d3_name") == "ExitDoor"
                  for d in live5.get("prop_doors") or []),
          "doors=%d prop=%d" % (
              len(live5.get("doors") or []),
              len(live5.get("prop_doors") or [])))
    check("BAD live L5 no door_graft_mirrors/fan_hazards",
          not live5.get("door_graft_mirrors") and
          not live5.get("fan_hazards"))
    live8 = load(LIVE, 8)
    fan8 = [r for r in live8["keyframes"]
            if r["gname"] == "Coolingductfan3"][0]
    check("BAD live L8 fan cycle 30s snap loop",
          fan8["cycle_anim"]["cycle_s"] == 30.0 and
          fan8["cycle_anim"]["source"] ==
          "track_loop_no_d3_cycle_range",
          str(fan8["cycle_anim"]))
    live_dll = LIVE_DLL.read_bytes()
    check("BAD live DLL has no ra_b graft/textures",
          "ra_b.oof".encode("utf-16le") not in live_dll and
          b"graft_tex_ra_b01" not in live_dll)
    # --- fixed staged ---
    prop5 = st5["prop_doors"]
    exit_door = [d for d in prop5
                 if d.get("d3_name") == "ExitDoor"]
    check("staged L5 prop_doors 8 incl ExitDoor locked",
          len(prop5) == 8 and len(exit_door) == 1 and
          exit_door[0]["initial_locked"] and
          exit_door[0]["model"] == "ra_a.oof",
          str([(d["d3_name"], d["initial_locked"])
               for d in prop5]))
    check("staged L5 Big doors 7 preserved",
          sum(1 for d in prop5
              if d["d3_type"] == "Red Acropolis Big Door")
          == 7)
    mir5 = st5["door_graft_mirrors"]
    from collections import Counter
    check("staged L5 mirrors 21 (A11+B10)",
          len(mir5) == 21 and Counter(
              m["model"] for m in mir5) ==
          {"ra_a.oof": 11, "ra_b.oof": 10},
          str(Counter(m["model"] for m in mir5)))
    check("staged mirrors carry pani+rani+timings+clip",
          all(m["pani"] and m["rani"] and
              m["timings"]["open_s"] == 1.5 and
              m["timings"]["close_s"] == 3.0 and
              m["stock_clip_s"] == 0.967
              for m in mir5))
    # Script binding: unlock+set_pos target ExitDoor pos.
    acts = [a for a in st5["script_state"]["actions"]
            if a["op"] in ("door_lock", "door_set_pos")]
    check("L5 script door_lock/set_pos actions present",
          len(acts) >= 2, str(len(acts)))
    # Second cases.
    for lvl, want in ((3, 2), (11, 3)):
        st = load(STAGED_DIR / "sidecars", lvl)
        check("second case L%d ptmc02 mirrors %d" % (lvl, want),
              len(st["door_graft_mirrors"]) == want and
              all(m["model"] == "ptmc02.oof"
                  for m in st["door_graft_mirrors"]))
    st8 = load(STAGED_DIR / "sidecars", 8)
    cont8 = [r for r in st8["keyframes"]
             if (r.get("cycle_anim") or {}).get("source") ==
             "continuous_rotation"]
    check("staged L8 fans continuous 59deg/0.5s x2 records",
          len(cont8) == 2 and all(
              r["cycle_anim"]["cycle_s"] == 0.5 and
              abs(r["cycle_anim"]["span_deg"] - 59.0) < 0.1
              for r in cont8),
          str([r["gname"] for r in cont8]))
    check("staged L8 fan_hazards 13 (12x0.25 + shaft 50)",
          len(st8["fan_hazards"]) == 13 and
          sorted(h["damage"] for h in st8["fan_hazards"]) ==
          [0.25] * 12 + [50.0],
          str(sorted(h["damage"]
                     for h in st8["fan_hazards"])))
    st15 = load(STAGED_DIR / "sidecars", 15)
    check("second case L15 fan hazard TheFan 0.25",
          len(st15["fan_hazards"]) == 1 and
          st15["fan_hazards"][0]["d3_name"] == "TheFan")
    # Negative: lever switch never continuous, any level.
    lever = []
    for lvl in range(1, 16):
        st = load(STAGED_DIR / "sidecars", lvl)
        lever += [r for r in st.get("keyframes") or []
                  if "lukelever" in (r.get("model") or "")
                  and (r.get("cycle_anim") or {}).get(
                      "source") == "continuous_rotation"]
    check("negative lever-switch not continuous", not lever)
    # Non-owned sections hash-equal object-wise x15.
    owned = {"prop_doors", "door_graft_mirrors",
             "fan_hazards", "keyframes"}
    diff = []
    for lvl in range(1, 16):
        a, b = load(LIVE, lvl), load(
            STAGED_DIR / "sidecars", lvl)
        for k in a:
            if k not in owned and a[k] != b.get(k):
                diff.append((lvl, k))
    check("sidecars x15 non-owned sections unchanged",
          not diff, str(diff[:5]))
    # DLL contents.
    dll = STAGED.read_bytes()
    check("staged DLL ra_b graft + textures embedded",
          "ra_b.oof".encode("utf-16le") in dll and
          b"graft_tex_ra_b01" in dll and
          b"graft_tex_ra_b02" in dll)
    check("staged DLL DoorGraftMirror/FanBlade present",
          "DoorGraftMirror".encode("utf-16le") in dll and
          "FanBlade".encode("utf-16le") in dll and
          "continuous_rotation".encode("utf-16le") in dll)
    check("rollback = live 04FDF7ED",
          sha(ROLLBACK).startswith("04FDF7ED") and
          sha(LIVE_DLL).startswith("04FDF7ED"),
          sha(LIVE_DLL)[:16])
    print("  staged DLL sha256", sha(STAGED),
          "bytes", STAGED.stat().st_size)
    # Harmony.
    with tempfile.TemporaryDirectory() as tmp:
        hh = ROOT / "tools" / \
            "verify_harmony_targets_harness.cs"
        exe = os.path.join(tmp, "harmony.exe")
        r = subprocess.run([CSC, "/nologo", "/out:" + exe,
                            str(hh)], capture_output=True,
                           text=True)
        check("harmony harness compiles",
              r.returncode == 0,
              (r.stdout + r.stderr)[-200:])
        if r.returncode == 0:
            r = subprocess.run([exe, str(STAGED)],
                               capture_output=True,
                               text=True)
            print("  " + r.stdout.strip())
            check("harmony targets FAILS 0",
                  "FAILS 0" in r.stdout and
                  r.returncode == 0)
    # Smoke staged DLL + staged sidecars.
    gate = CONV / "tools" / "live_sidecar_smoke_gate.py"
    for lvl in (1, 2, 3, 4, 5, 6, 8, 15):
        tag = "d3_sp_level%02d" % lvl
        r = subprocess.run(
            [sys.executable, str(gate), "--level", tag,
             "--dll", str(STAGED),
             "--sidecar", str(STAGED_DIR / "sidecars" /
                              (tag + "-sidecar.json"))],
            capture_output=True, text=True,
            errors="replace")
        tail = [l for l in r.stdout.splitlines()
                if "FAILS" in l or "REFUSED" in l]
        print("  smoke %s rc=%d %s" % (tag, r.returncode,
                                       tail))
        check("smoke %s staged FAILS 0" % tag,
              r.returncode == 0 and
              any("FAILS: 0" in l or "FAILS 0" in l
                  for l in tail))
    check("live DLL unchanged after verifier",
          sha(LIVE_DLL).startswith("04FDF7ED"))
    print("VERIFIER FAILS %d" % len(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
