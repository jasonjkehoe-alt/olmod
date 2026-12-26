#!/usr/bin/env python3
"""Dec 26 2026 bot-AI movement verifier (staged only).
Bad control: live 77BAE218 must FAIL the new-predicate
assertions (wake 0 / stinger goal=False in the Dec 26
L5 log: 24 probes / 3 positions). Staged must PASS.
Independent census: AIS eligibility recomputed from
deployed sidecars L1-L15 raw data; D3 AIT_AIS empty-goal
case parsed from Descent3-src. ASCII only."""
import collections, glob, hashlib, json, os, re, shutil
import subprocess, sys, tempfile
FAILS = []; CHECKS = [0]
def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-64s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok: FAILS.append(name)
def sha(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""): h.update(c)
    return h.hexdigest().upper()
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
STAGED = r"D:\dec26-botai-olmod-wt\GameMod\bin\Release\GameMod.dll"
WT = r"D:\dec26-botai-olmod-wt"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
HARNESS_SRC = os.path.join(WT, r"tools\verify_dec26_botai_harness.cs")
D3GOAL = r"D:\temp\Descent3-src\Descent3\AIGoal.cpp"

EXPECT = {
 "AIS_stingerCED": "True", "AIS_SewerStinger": "True",
 "AIS_Sixgun": "True", "AIS_Spyhunter": "True",
 "AIS_MantaRay": "True", "AIS_Hood": "True",
 "AIS_Sickle": "False", "AIS_Barnswallow": "False",
 "AIS_Nomadskiffgreen": "False", "AIS_Seeker": "False",
 "AIS_superthief": "False", "AIS_Thiefbot": "False",
 "AIS_Flak": "False", "AIS_squidCED": "False",
 "AIS_Pest": "False", "AIS_oldscratch": "False",
 "GOAL_stingerCED": "True", "GOAL_squidCED": "True",
 "GOAL_Pest": "False", "GOAL_oldscratch": "False",
 "GOAL_superthief": "False",
 "EVADER_squidCED": "True", "EVADER_Pest": "False",
 "EVADER_stingerCED": "False",
 "TURRET_Lance": "True", "TURRET_consmonitr": "True",
 "TURRET_stingerCED": "False",
 "CIRCLE_stingerCED": "20", "CIRCLE_SewerStinger": "20",
 "WAKE_stinger38": "True", "WAKE_inactive": "True",
 "WAKE_turret_nomove": "False", "WAKE_ghosted": "False",
 "WAKE_objective": "False", "WAKE_moving": "False",
 "WAKE_nolos": "False", "WAKE_outside": "False",
 "WAKE_poweredoff": "False",
 "INCIRCLE_enter": "True", "INCIRCLE_hold": "True",
 "INCIRCLE_exit": "False", "STRAFE_0": "0", "STRAFE_2": "1",
}
def run_harness(exe, dll):
    d = tempfile.mkdtemp(prefix="botai_dll_")
    dst = os.path.join(d, "GameMod.dll"); shutil.copyfile(dll, dst)
    harm = os.path.join(os.path.dirname(LIVE), "0Harmony.dll")
    if os.path.exists(harm):
        shutil.copyfile(harm, os.path.join(d, "0Harmony.dll"))
    for n in os.listdir(MANAGED):
        if n.startswith("UnityEngine") and n.endswith(".dll"):
            shutil.copyfile(os.path.join(MANAGED, n),
                            os.path.join(d, n))
    r = subprocess.run([exe, dst], capture_output=True,
                       text=True, errors="replace", timeout=300)
    out = {}
    for line in r.stdout.splitlines():
        if "=" in line:
            k, v = line.split("=", 1); out[k.strip()] = v.strip()
    shutil.rmtree(d, ignore_errors=True)
    return r.returncode, out, r.stdout + r.stderr
def fails_of(out):
    return [k for k, v in EXPECT.items() if out.get(k) != v]

def main():
    print("live   ", sha(LIVE))
    print("staged ", sha(STAGED), os.path.getsize(STAGED))
    check("live is 77BAE218 bad control",
          sha(LIVE).startswith("77BAE218"))
    check("staged differs from live", sha(STAGED) != sha(LIVE))
    raw = open(STAGED, "rb").read()
    for needle in ("attached ai_type=", "placed bot wake heal",
                   "goal bot with no circle distance"):
        check("staged string: " + needle,
              needle.encode("utf-16le") in raw)
    # D3 truth: AIT_AIS adds no type goals.
    src = open(D3GOAL, encoding="utf-8", errors="replace").read()
    m = re.search(r"case AIT_AIS:\s*break;", src)
    check("D3 AIT_AIS type goals empty (script-only)", bool(m))
    m2 = re.search(r"case AIT_EVADER1:.*?AIG_MOVE_RELATIVE_OBJ",
                   src, re.S)
    check("D3 Evader1 control has move-relative", bool(m2))
    # Independent sidecar census of the AIS gate.
    elig = collections.Counter(); allais = collections.Counter()
    for path in sorted(glob.glob(
            r"C:\ProgramData\Revival\Overload\d3_sp_level*-sidecar.json")):
        d = json.load(open(path, encoding="utf-8-sig"))
        for r in d.get("robots", []):
            ai = r.get("ai") or {}; rawai = ai.get("raw") or {}
            ov = ai.get("overload") or {}
            if rawai.get("ai_type") != 5: continue
            n = len(r.get("instances") or [])
            allais[r["gname"]] += n
            if (rawai.get("movement_type") == 1
                    and (rawai.get("circle_distance") or 0) >= 20
                    and (ov.get("weapon_range_m") or 0) > 0
                    and r["gname"] not in ("superthief", "Thiefbot")):
                elig[r["gname"]] += n
    print("AIS eligible types:", dict(elig),
          "inst", sum(elig.values()))
    print("AIS all types:", len(allais), "inst", sum(allais.values()))
    check("stinger(CED) eligible, 23 inst",
          elig.get("stinger(CED)") == 23, str(elig.get("stinger(CED)")))
    check("SewerStinger eligible (L4 second case), 16 inst",
          elig.get("SewerStinger") == 16)
    check("Sickle/Barnswallow/Nomad/Seeker/thieves excluded",
          all(elig.get(g, 0) == 0 for g in
              ("Sickle", "SewerSickle", "Barnswallow",
               "Nomadskiffgreen", "Seeker", "superthief",
               "Thiefbot", "Flak", "Jugg", "nomad fast")))
    check("eligible AIS = 10 types / 245 inst (class)",
          len(elig) == 10 and sum(elig.values()) == 245,
          "%d types %d inst" % (len(elig), sum(elig.values())))
    # Source census: fixed consumers no longer read the
    # matcen-only master list; named exceptions remain.
    fixed = ["ScriptState.cs", "D3Countermeasures.cs",
             "GuideBotCommands.cs", "GuidebotGoalRouter.cs",
             "PlayerWeapons.cs"]
    for fn in fixed:
        t = open(os.path.join(WT, "GameMod", fn),
                 encoding="utf-8", errors="replace").read()
        check(fn + " master-list code reads = 0",
              "RobotManager.m_master_robot_list" not in t,
              str(t.count("RobotManager.m_master_robot_list")))
    ra = open(os.path.join(WT, r"GameMod\RobotAi.cs"),
              encoding="utf-8", errors="replace").read()
    check("RobotAi AllRobotsCached+IncludingInactive present",
          "AllRobotsCached" in ra and
          "AllRobotsIncludingInactive" in ra)
    check("RobotAi turret lock AI_robot_no_move = true",
          "robot.AI_robot_no_move = true" in ra)
    ev = open(os.path.join(WT, r"GameMod\EvaderDriver.cs"),
              encoding="utf-8", errors="replace").read()
    check("EvaderDriver AIS earmark named in header",
          "NAMED" in ev and "EARMARK" in ev)
    # Harness: bad control then staged.
    exe = os.path.join(tempfile.mkdtemp(prefix="botai_h_"),
                       "harness.exe")
    r = subprocess.run([CSC, "/nologo", "/out:" + exe, HARNESS_SRC],
                       capture_output=True, text=True,
                       errors="replace", timeout=300)
    check("harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-300:])
    rc, out, log = run_harness(exe, LIVE); print(log)
    bad = fails_of(out)
    check("BAD CONTROL live FAILS new predicates", len(bad) >= 8,
          "%d fails e.g. %s" % (len(bad), bad[:6]))
    rc, out, log = run_harness(exe, STAGED); print(log)
    bad = fails_of(out)
    check("staged predicates all pass", rc == 0 and not bad,
          str(bad[:8]))
    print("CHECKS %d FAILS %d" % (CHECKS[0], len(FAILS)))
    return 1 if FAILS else 0
if __name__ == "__main__": sys.exit(main())
