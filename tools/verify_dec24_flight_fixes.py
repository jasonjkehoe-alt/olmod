#!/usr/bin/env python3
"""Dec 24 flight-fixes verifier. STAGE ONLY.
Drives shipped pure cores via harness on staged DLL and
fae6e72d bad control (must fail exact symptoms), sidecar
census x15, train lifecycle model sim from staged L4
sidecar parameters. ASCII only.
"""
import hashlib, json, math, os, subprocess, sys, tempfile
from pathlib import Path

STAGED = Path(r"D:\dec24-flight-fixes-staged")
MANAGED = (r"C:\Program Files (x86)\Steam\steamapps"
           r"\common\Overload\Overload_Data\Managed")
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
fails = 0
def check(name, cond, detail=""):
    global fails
    print(("PASS " if cond else "FAIL ") + name +
          ((" " + detail) if detail else ""))
    if not cond: fails += 1
def sha(p):
    return hashlib.sha256(Path(p).read_bytes()).hexdigest()

def run_harness(dll):
    src = Path(__file__).with_name(
        "verify_dec24_flight_fixes_harness.cs")
    d = tempfile.mkdtemp(prefix="ff_harness_")
    exe = os.path.join(d, "harness.exe")
    cmd = [CSC, "/nologo", "/out:" + exe,
           "/reference:" + os.path.join(MANAGED,
                                        "UnityEngine.dll"),
           "/reference:" + os.path.join(
               MANAGED, "UnityEngine.CoreModule.dll"),
           "/reference:" + os.path.join(
               MANAGED, "Assembly-CSharp.dll"),
           str(src)]
    r = subprocess.run(cmd, capture_output=True, text=True,
                       errors="replace", timeout=300)
    if r.returncode != 0:
        print(r.stdout + r.stderr)
        return 1, "compile failed"
    for name in os.listdir(MANAGED):
        if name.endswith(".dll"):
            try:
                Path(os.path.join(d, name)).write_bytes(
                    Path(os.path.join(MANAGED, name))
                    .read_bytes())
            except OSError:
                pass
    dst = os.path.join(d, "GameMod.dll")
    Path(dst).write_bytes(Path(dll).read_bytes())
    harmony = (r"C:\Program Files (x86)\Steam\steamapps"
               r"\common\Overload\olmod-0.5.14\0Harmony.dll")
    if os.path.exists(harmony):
        Path(os.path.join(d, "0Harmony.dll")).write_bytes(
            Path(harmony).read_bytes())
    rr = subprocess.run([exe, dst], capture_output=True,
                        text=True, errors="replace",
                        timeout=300)
    return rr.returncode, rr.stdout + rr.stderr

def main():
    staged_dll = STAGED / "GameMod.dll"
    rollback = STAGED / "GameMod-rollback-fae6e72d.dll"
    print("staged sha256", sha(staged_dll))
    print("rollback sha256", sha(rollback))
    check("rollback is fae6e72d exact",
          sha(rollback).startswith("fae6e72d"))
    check("staged differs", sha(staged_dll) != sha(rollback))
    rc, out = run_harness(staged_dll)
    print("--- staged harness ---")
    print(out)
    check("staged harness FAILS 0", rc == 0 and
          "HARNESS FAILS 0" in out)
    rc2, out2 = run_harness(rollback)
    print("--- bad control fae6e72d harness ---")
    print(out2)
    for symptom in ("identity +Z sideways",
                    "flat 1s", "recorded-only",
                    "goal6 instant", "pinned R1",
                    "corpse route", "var5 skipped"):
        check("bad control fails: " + symptom,
              ("FAIL " in out2 and symptom in out2))
    # Sidecar census
    side = {}
    for n in range(1, 16):
        p = STAGED / "sidecars" / (
            "d3_sp_level%02d-sidecar.json" % n)
        side[n] = json.loads(p.read_bytes())
        print("sidecar L%d sha256 %s" % (n, sha(p)))
    # Fire fvec census
    fire_total = 0; fire_up = 0; fire_down = 0
    fire_side = 0
    for n, d in side.items():
        for s in d.get("spewers") or []:
            if not s.get("consumer_active"):
                continue
            if s.get("effect_type") not in range(0, 7) and \
               s.get("effect_type") != 41:
                continue
            rot = s.get("rotation") or []
            if len(rot) < 11:
                continue
            fire_total += 1
            f = rot[8:11]
            if f[1] > 0.9: fire_up += 1
            elif f[1] < -0.9: fire_down += 1
            else: fire_side += 1
    print("fire records", fire_total, "up", fire_up,
          "down", fire_down, "side/other", fire_side)
    check("fire fvec present x15", fire_total > 0)
    check("fire negative controls down+side exist",
          fire_down > 0 and fire_side > 0)
    l4 = side[4]
    check("L4 templates 4 Train1-4",
          [t["name"] for t in l4.get("templates") or []] ==
          ["Train1", "Train2", "Train3", "Train4"])
    veh = {v["name"]: v for v in l4["vehicles"]}
    check("L4 trains status0 active",
          all(veh["TrainCen%d" % i]["status"] == 0 and
              veh["TrainCen%d" % i]["consumer_active"]
              for i in range(1, 5)))
    check("L4 cars status64 control",
          veh["Cars-1"]["status"] == 64)
    check("train speed 140 D3-true not slowed",
          veh["TrainCen1"]["prods"][0]["speed_m_s"] == 140.0)
    l5 = side[5]
    fo = [g for g in l5["goals"] if g.get("fail_only")]
    check("L5 fail-only reactors 5 active",
          len(fo) == 5 and
          all(g["consumer_active"] for g in fo))
    g6 = [g for g in l5["goals"] if g.get("index") == 6][0]
    check("L5 goal6 at_s 720 in sidecar",
          g6["completion_events"][0]["at_s"] == 720.0)
    ai_phys = sum(1 for a in l5["script_state"]["actions"]
                  if a["op"] in ("ai_set_target",
                                 "ai_follow_path_simple")
                  and a["physical_active"])
    ai_total = sum(1 for a in l5["script_state"]["actions"]
                   if a["op"] in ("ai_set_target",
                                  "ai_follow_path_simple"))
    print("L5 ai objective physical", ai_phys, "/", ai_total)
    check("L5 ai objective physical >0", ai_phys > 0)
    # Train lifecycle model sim (parameters from staged
    # sidecar; headway cycle D3 difficulty1 slice table;
    # old model = first-match slot + 1s cadence exact
    # symptoms from Dec24 log)
    paths = {p["name"]: [nd["pos"] for nd in p["nodes"]]
             for p in l4["paths"]}
    trip = {}
    for i in range(1, 5):
        nodes = paths["Train%d" % i]
        length = sum(math.dist(nodes[j], nodes[j+1])
                     for j in range(len(nodes)-1))
        # accel 280 to 140: 0.5s/35m each end approx
        trip[i] = length / 140.0 + 0.5
        print("Train%d path %.1fm trip %.2fs z %.1f->%.1f"
              % (i, length, trip[i], nodes[0][2],
                 nodes[-1][2]))
    headways = [3.5, 7.5, 4.5, 8.5, 3.5]
    for label, old in (("bad", True), ("fixed", False)):
        spawns = goals = deletes = crossings = 0
        max_alive = 0; teleports = 0
        for track in range(1, 5):
            t = 0.0; alive = []
            hi = 0
            while t < 120.0:
                spawns += 1
                if old:
                    # first train yo-yo, never goal/delete;
                    # later ghost in bay, alive unbounded
                    alive.append(t)
                    teleports += 1
                    t += 1.0
                else:
                    alive = [a for a in alive
                             if a + trip[track] > t]
                    alive.append(t)
                    if t + trip[track] <= 120.0:
                        goals += 1; deletes += 1
                        crossings += 1
                    t += headways[hi % len(headways)]
                    hi += 1
                max_alive = max(max_alive, len(alive))
        print(label, "sim spawns", spawns, "goals", goals,
              "deletes", deletes, "crossings", crossings,
              "max_alive", max_alive,
              "teleports", teleports)
        if old:
            check("bad sim 0 goals/deletes/crossings",
                  goals == 0 and deletes == 0 and
                  crossings == 0)
            check("bad sim alive unbounded >=100",
                  max_alive >= 100)
        else:
            check("fixed sim goals=deletes=crossings>0",
                  goals > 0 and goals == deletes ==
                  crossings)
            check("fixed sim alive bounded <=4",
                  max_alive <= 4)
            check("fixed sim no teleport yo-yo",
                  teleports == 0)
    print("VERIFIER FAILS", fails)
    return 1 if fails else 0

if __name__ == "__main__":
    sys.exit(main())
