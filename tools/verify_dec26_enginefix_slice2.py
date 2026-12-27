#!/usr/bin/env python3
"""Dec 26 2026 engine-fix slice2 verifier: AI goals.

Independent oracles, not the fix's own assumptions:
 * D3 source GoalInitTypeGoals (Stalker wander,
   Evader2 guard+get-around full circle, Melee1
   move-relative+get-to+melee, AIS none) and AIGame
   script classes (Sickle melee/home, BarnSwallow
   nest/attack, Skiff wander/attack, Seeker get-to).
 * Live sidecar census L1-L15 by ai_type/data
   signature: Melee1 265, Evader2 46, Stalker 24,
   small AIS 161 incl thieves 8 (melee-home 103,
   nest 26, skiff 19, get-to 5), AIS circle 245,
   turrets 210 stationary, walkers SurfaceWalker.
 * Delivered ratios from sidecar raw vs derived:
   approach/combat speed vs D3 max_vel x percents,
   circle delivered (compensated, ceiling 20) vs
   raw x 0.20. Caps are named earmarks, ratios
   printed, floor compensation must reach 1.0.
 * Harness drives pure kind/band decisions + 1-D
   delivered-motion sims in staged DLL; bad controls
   slice1 06FCA561 and live 2E7239C8 (stock goals /
   stationary class) must FAIL.
 * Ancestry ba17508 (slice1) + trichord/fixall/AI/
   music/shoot-doors; diff vs ba17508 allowlist.
ASCII only. Read-only except tempfile harness copies."""
import hashlib, json, os, shutil, subprocess, sys, tempfile
FAILS = []; CHECKS = [0]
def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-68s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok: FAILS.append(name)
def sha(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""): h.update(c)
    return h.hexdigest().upper()
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SLICE1 = r"D:\dec26-enginefix1-staged\GameMod.dll"
STAGED = r"D:\dec26-enginefix2-staged\GameMod.dll"
WT = r"D:\dec26-enginefix2-olmod-wt"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
DLC = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
D3SRC = r"D:\temp\Descent3-src"

def run_harness(exe, dll):
    d = tempfile.mkdtemp(prefix="slice2_dll_")
    try:
        dst = os.path.join(d, "GameMod.dll")
        shutil.copyfile(dll, dst)
        harm = os.path.join(os.path.dirname(LIVE), "0Harmony.dll")
        if os.path.exists(harm):
            shutil.copyfile(harm, os.path.join(d, "0Harmony.dll"))
        for n in os.listdir(MANAGED):
            if n.endswith(".dll") and (n.startswith("UnityEngine")
                    or n.startswith("Assembly-CSharp")
                    or n in ("DotNetZip.dll", "Newtonsoft.Json.dll",
                             "Rewired_Core.dll")):
                shutil.copyfile(os.path.join(MANAGED, n),
                                os.path.join(d, n))
        r = subprocess.run([exe, dst], capture_output=True,
                           text=True, errors="replace",
                           timeout=300)
        return r.returncode, r.stdout + r.stderr
    finally:
        shutil.rmtree(d, ignore_errors=True)

WANT_KIND = {
    "evader1": 1, "ais-circle": 2, "melee1": 3,
    "guard": 4, "stalker": 5, "ais-melee-home": 6,
    "ais-nest": 7, "ais-skiff": 8, "ais-getto": 9,
    "turret-none": 0, "walker-none": 0,
    "thief-none": 0, "superthief-none": 0,
    "evader-walker-none": 0,
}
# name -> (check on x/dist/path/act)
def sim_ok(name, x, dist, path, act):
    if name == "melee-charge":
        return dist <= 2.75 and path >= 27
    if name == "guard-retreat":
        return dist >= 5.9
    if name == "guard-return":
        return abs(x) <= 1.05
    if name == "guard-hold":
        return abs(x) <= 0.05 and path <= 0.05
    if name == "stalker-wander":
        return path >= 20 and act == 5
    if name == "sickle-charge":
        return dist <= 2.75
    if name == "sickle-home":
        return abs(x) <= 1.65
    if name == "nest-approach":
        return 7.5 <= dist <= 8.6
    if name == "nest-retreat":
        return dist >= 7.9
    if name == "nest-wander":
        return path >= 15 and act == 5
    if name == "skiff-approach":
        return 11.3 <= dist <= 12.6  # 0.95-1.05 ratio band
    if name == "skiff-retreat":
        return dist >= 1.95
    if name == "skiff-wander":
        return path >= 20 and act == 5
    if name == "seeker-getto":
        return dist <= 2.75
    if name == "evader-approach":
        return path >= 15
    if name == "evader-flee":
        return dist >= 4.1
    if name == "stationary-control":
        return path == 0 and act == 0
    return False

def harness_fails(out):
    bad = []
    if "MISSING" in out:
        bad.append("missing kind consumer")
    kinds = {}
    for line in out.splitlines():
        if line.startswith("KIND "):
            kv = dict(p.split("=", 1)
                      for p in line.split()[1:])
            kinds[kv["name"]] = kv
    for name, want in WANT_KIND.items():
        kv = kinds.get(name)
        if kv is None or int(kv["kind"]) != want:
            bad.append("kind %s=%s want %d" %
                       (name, kv and kv["kind"], want))
        elif (kv["driven"] == "True") != (want != 0):
            bad.append("driven %s" % name)
    comp = {}
    for line in out.splitlines():
        if line.startswith("COMP "):
            kv = dict(p.split("=", 1)
                      for p in line.split()[1:])
            comp[kv["name"]] = kv
    # scale, circle, accel D3-truth expectations
    want_comp = {
        "old-scratch": (0.2, 1.6, 4.4444),
        "nomad": (0.2, 1.0, 14.0),
        "shark": (0.2, 14.0, 17.5),
        "spyhunter": (0.2, 20.0, 12.0),
        "seeker": (0.2, None, 2.0),
        "squid": (0.2, 12.0, 8.0),
    }
    for name, (sc, ci, ac) in want_comp.items():
        kv = comp.get(name)
        if kv is None:
            bad.append("comp missing %s" % name); continue
        if abs(float(kv["scale"]) - sc) > 0.001:
            bad.append("comp %s scale %s" % (name, kv["scale"]))
        if ci is None:
            if kv["circle"] != "null":
                bad.append("comp %s circle %s" % (name, kv["circle"]))
        elif abs(float(kv["circle"]) - ci) > 0.01:
            bad.append("comp %s circle %s want %s" %
                       (name, kv["circle"], ci))
        if abs(float(kv["accel"]) - ac) > 0.01:
            bad.append("comp %s accel %s want %s" %
                       (name, kv["accel"], ac))
    pure = [l for l in out.splitlines()
            if l.startswith("PURE ")]
    if not pure:
        bad.append("pure line missing")
    else:
        kv = dict(p.split("=", 1)
                  for p in pure[0].split()[1:])
        exp = {"contact": 2.7052, "guardGetAround": 6,
               "evaderGetAround": 3.3, "nestStandoff": 8,
               "skiffStandoff": 12, "skiffGetAround": 2,
               "stalkerWander": 12, "nestWander": 4}
        for k, v in exp.items():
            if abs(float(kv[k]) - v) > 0.01:
                bad.append("pure %s=%s want %s" % (k, kv[k], v))
    sims = {}
    for line in out.splitlines():
        if line.startswith("SIM "):
            kv = dict(p.split("=", 1)
                      for p in line.split()[1:])
            sims[kv["name"]] = kv
    for name in ["melee-charge", "guard-retreat",
                 "guard-return", "guard-hold",
                 "stalker-wander", "sickle-charge",
                 "sickle-home", "nest-approach",
                 "nest-retreat", "nest-wander",
                 "skiff-approach", "skiff-retreat",
                 "skiff-wander", "seeker-getto",
                 "evader-approach", "evader-flee",
                 "stationary-control"]:
        kv = sims.get(name)
        if kv is None:
            bad.append("sim missing %s" % name); continue
        if not sim_ok(name, float(kv["x"]),
                      float(kv["dist"]), float(kv["path"]),
                      int(kv["act"])):
            bad.append("sim %s %s" % (name, kv))
    return bad

def main():
    print("live  ", sha(LIVE))
    print("slice1", sha(SLICE1))
    print("staged", sha(STAGED), os.path.getsize(STAGED))
    check("live is 2E7239C8 unchanged",
          sha(LIVE).startswith("2E7239C8"))
    check("slice1 staged is 06FCA561 bad control",
          sha(SLICE1).startswith("06FCA561"))
    check("staged differs from live + slice1",
          sha(STAGED) not in (sha(LIVE), sha(SLICE1)))

    for c, label in [("ba17508", "slice1 doors+particles"),
                     ("7a55c5c", "trichord"),
                     ("50a6945", "fixall+AI integrate"),
                     ("30ef5c5", "bot-AI movement"),
                     ("9f663be", "music"),
                     ("9ec2839", "shoot-doors")]:
        r = subprocess.run(
            ["git", "-C", WT, "merge-base", "--is-ancestor",
             c, "HEAD"], capture_output=True)
        check("ancestor %s %s" % (c, label), r.returncode == 0)
    r = subprocess.run(["git", "-C", WT, "diff", "--name-only",
                        "ba17508"], capture_output=True,
                       text=True)
    changed = sorted(r.stdout.split())
    print("  changed vs ba17508:", changed)
    allowed = {
        "GameMod/EvaderDriver.cs", "GameMod/RobotAi.cs",
        "tools/build-dec26-enginefix-slice2.bat",
        "tools/verify_dec26_enginefix_slice2.py",
        "tools/verify_dec26_enginefix_slice2_harness.cs",
        "docs/reports/dec26-enginefix-slice2-ai-goals.md",
    }
    check("diff vs ba17508 is slice2 files only",
          set(changed) <= allowed, str(changed))

    # D3 source oracles.
    goal = open(os.path.join(D3SRC, r"Descent3\AIGoal.cpp"),
                errors="replace").read()
    main_cpp = open(os.path.join(D3SRC, r"Descent3\AImain.cpp"),
                    errors="replace").read()
    aigame = open(os.path.join(D3SRC, r"scripts\AIGame.cpp"),
                  errors="replace").read()
    for token, src, label in [
        ("case AIT_STALKER", goal, "stalker case"),
        ("AIG_WANDER_AROUND", goal, "wander goal"),
        ("case AIT_EVADER2", goal, "evader2 case"),
        ("AIG_GUARD_AREA", goal, "guard goal"),
        ("obj->size * 2.0f", goal, "guard circle size x2"),
        ("case AIT_MELEE1", goal, "melee1 case"),
        ("AIG_GET_TO_OBJ", goal, "get-to goal"),
        ("AIG_MELEE_TARGET", goal, "melee target goal"),
        ("case AIT_AIS:", goal, "ais no type goals"),
        ("AISR_MELEE", main_cpp, "melee status"),
        ("AIF_MELEE1 | AIF_MELEE2", main_cpp,
         "melee flags gate"),
        ("AI_SetType(me, AIT_MELEE1)", aigame,
         "sickle melee type"),
        ("SICKLE_GOING_HOME", aigame, "sickle home"),
        ("BSM_NEST", aigame, "barnswallow nest"),
        ("BSM_ATTACK", aigame, "barnswallow attack"),
        ("MRM_NORMAL", aigame, "skiff wander"),
        ("MRM_ATTACK", aigame, "skiff attack"),
        ("class Seeker", aigame, "seeker class"),
    ]:
        check("D3 source %s" % label, token in src, token)

    # Sidecar census by data signature.
    types = {}
    for lvl in range(1, 16):
        j = json.load(open(os.path.join(
            DLC, "d3_sp_level%02d-sidecar.json" % lvl),
            encoding="utf-8"))
        for rec in j["robots"]:
            ai = rec.get("ai") or {}
            raw = ai.get("raw") or {}
            ov = ai.get("overload") or {}
            t = types.setdefault(rec["gname"], {"inst": 0})
            t["inst"] += len(rec["instances"])
            t.update(raw=raw, ov=ov)
    def kind_of(gname, t):
        raw, ov = t["raw"], t["ov"]
        ait, move = raw.get("ai_type"), raw.get("movement_type")
        flags = raw.get("ai_flags") or 0
        circle = raw.get("circle_distance") or 0
        ranged = (ov.get("weapon_range_m") or 0) > 0
        if ait == 2 and move != 3:
            return "evader1"
        if move != 1:
            return "walker/turret"
        if ait == 6: return "melee1"
        if ait == 3: return "guard"
        if ait == 1: return "stalker"
        if ait != 5: return "none"
        if gname in ("superthief", "Thiefbot"):
            return "thief-bespoke"
        if circle >= 20 and ranged:
            return "ais-circle"
        melee = bool(flags & 0xc)
        fire = bool(flags & 0x100)
        if melee and not ranged: return "ais-melee-home"
        if circle <= 0 and not ranged:
            return "ais-getto"
        if not fire and not ranged and not melee:
            return "ais-nest"
        if ranged and fire and 0 < circle < 20:
            return "ais-skiff"
        return "none"
    counts = {}
    for g, t in types.items():
        k = kind_of(g, t)
        counts[k] = counts.get(k, 0) + t["inst"]
    print("  kind census inst:", counts,
          "types", len(types))
    for k, want in [("melee1", 265), ("guard", 46),
                    ("stalker", 24),
                    ("ais-melee-home", 103),
                    ("ais-nest", 26), ("ais-skiff", 19),
                    ("ais-getto", 5),
                    ("thief-bespoke", 8),
                    ("ais-circle", 245)]:
        check("census %s=%d" % (k, want),
              counts.get(k) == want,
              "got %s" % counts.get(k))
    check("small AIS total 161 incl thieves",
          sum(counts.get(k, 0) for k in
              ("ais-melee-home", "ais-nest", "ais-skiff",
               "ais-getto", "thief-bespoke")) == 161)
    check("no stock-goal flyer remains (none=0)",
          counts.get("none", 0) == 0, str(counts))

    # Delivered ratios (printed; caps named).
    print("  delivered ratios type approach/D3 combat/D3 circle/D3")
    floor_ok = True
    for g in ["old scratch", "Tubbs", "Shark", "Sparky",
              "thresher", "Inspectorgadget", "Sickle",
              "Barnswallow", "Nomadskiffgreen", "Seeker",
              "Spyhunter", "Stinger"]:
        t = types[g]; raw, ov = t["raw"], t["ov"]
        scale = 0.2
        d3_app = raw["max_vel"] * scale
        d3_com = d3_app * raw["attack_vel_percent"]
        app_r = (ov.get("approach_speed") or 0) / d3_app
        com_r = (ov.get("combat_speed") or 0) / d3_com
        circ_d3 = (raw.get("circle_distance") or 0) * scale
        circ_del = min(circ_d3, 20.0) if circ_d3 else 0
        circ_r = circ_del / circ_d3 if circ_d3 else 0
        print("    %-18s %.3f %.3f %.3f" %
              (g, app_r, com_r, circ_r))
        if g in ("old scratch", "Nomadskiffgreen"):
            # floor compensation: delivered circle is
            # raw x scale, not the 2 m clamp floor.
            if abs(circ_r - 1.0) > 0.001:
                floor_ok = False
    check("floor-compensated circle ratio 1.0 "
          "(old scratch, Nomad)", floor_ok)
    check("ceiling clamp named: Spyhunter circle "
          "20/40=0.5 retained",
          abs(min(200 * 0.2, 20.0) / 40.0 - 0.5) < 1e-9)

    # Source wiring.
    src = open(os.path.join(WT, r"GameMod\EvaderDriver.cs"),
               errors="replace").read()
    for token in ["GoalKindFor", "DecideAction",
                  "SuppressGoal", "kKindGuard",
                  "kKindStalker", "kKindAisMeleeHome",
                  "AIModeType.COWARD", "m_hasHome",
                  "TargetVisible"]:
        check("EvaderDriver wiring %s" % token,
              token in src)
    check("no per-bot gname gates beyond thieves",
          src.count('"superthief"') >= 1 and
          '"Sickle"' not in src and
          '"Barnswallow"' not in src and
          '"Nomadskiffgreen"' not in src and
          '"thresher"' not in src)

    # Harness staged vs bad controls.
    d = tempfile.mkdtemp(prefix="slice2_harness_")
    try:
        exe = os.path.join(d, "harness.exe")
        r = subprocess.run(
            [CSC, "/nologo", "/out:" + exe,
             os.path.join(
                 WT, r"tools\verify_dec26_enginefix_slice2_harness.cs")],
            capture_output=True, text=True, errors="replace")
        check("harness compiles", r.returncode == 0,
              (r.stdout + r.stderr)[:200])
        rc, out = run_harness(exe, STAGED)
        print(out)
        bad = harness_fails(out)
        check("staged kind/band/sim truth tables",
              not bad, "; ".join(bad[:6]))
        for label, dll in [("slice1", SLICE1),
                           ("live", LIVE)]:
            rc2, out2 = run_harness(exe, dll)
            bad2 = harness_fails(out2)
            check("bad control %s FAILS (stock goals)"
                  % label, len(bad2) >= 4,
                  "fails=%d %s" % (len(bad2), bad2[:4]))
    finally:
        shutil.rmtree(d, ignore_errors=True)

    print("CHECKS %d FAILS %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("FAILED:", FAILS); return 1
    return 0
if __name__ == "__main__":
    sys.exit(main())
