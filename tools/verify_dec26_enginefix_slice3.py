#!/usr/bin/env python3
"""Dec 26 2026 engine-fix slice3 verifier:
energy/AB economy + bot spread/lead.

Independent oracles, not the fix's own assumptions:
 * D3 source: object.cpp DoPlayerAfterburnControl
   (tank 5 s, x1.6, punch 1.8/90%/80%, recharge
   2/s with item costing energy, gate energy>5),
   Player.cpp DoEnergyToShields (20/s, 2:1, floor
   100), WeaponFire.cpp spread (fraction x fs
   16768->5000, floor {.30,.15,0,0,0}, rebel exempt),
   AImain.cpp lead (Trainee zero, else lead_accuracy).
 * Stock decompile arithmetic re-derived here:
   boost heat duty 44%, dl_aim_overall
   {0,.2,.4,.8,1,1}, MaybeLeadTarget double-diff,
   AngleRandomize disc.
 * Live sidecar census L1-L15: 69 types, spread
   nonzero 14 (max 0.4), lead median 0.72 / zero 13,
   rebel Seeker, converter pickups 6, AB pickups 22.
 * Harness drives pure tank/spread/lead decisions +
   delivered sims in staged DLL; bad controls
   slice2 A871428D and live 2E7239C8 must FAIL.
 * Ancestry 6146948 (slice2) + trichord/fixall/AI/
   music/shoot-doors/slice1; diff allowlist.
ASCII only. Read-only except tempfile harness copies.
"""
import hashlib, json, math, os, shutil, statistics
import subprocess, sys, tempfile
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
SLICE2 = r"D:\dec26-enginefix2-staged\GameMod.dll"
STAGED = r"D:\dec26-enginefix3-staged\GameMod.dll"
WT = r"D:\dec26-enginefix3-olmod-wt"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
DLC = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
D3SRC = r"D:\temp\Descent3-src"

def run_harness(exe, dll):
    d = tempfile.mkdtemp(prefix="slice3_dll_")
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

# Independent D3/stock oracles.
MIN_SPREAD = [0.30, 0.15, 0.0, 0.0, 0.0]
OVERALL = [0.0, 0.2, 0.4, 0.8, 1.0, 1.0]
def d3_half_cone(frac, rebel, diff):
    d = min(max(diff, 0), 4)
    fs = 16768 * (1 - d / 4.0) + 5000 * (d / 4.0)
    eff = frac if rebel else max(frac, MIN_SPREAD[d])
    return eff * fs / 65536.0 * 360.0 / 2.0
def d3_lead_field(lead, rebel, diff):
    if lead <= 0: return 0.0
    if min(max(diff, 0), 4) == 0 and not rebel: return 0.0
    overall = OVERALL[min(max(diff, 0), 5)]
    return 0.0 if overall <= 0 else 2.0 * lead / overall
def punch(tank):
    if tank > 4.5: return 1.8
    if tank > 4.0: return 1.0 + ((tank - 4.0) / 0.5) * 0.8
    return 1.0

def parse_lines(out, tag):
    rows = []
    for line in out.splitlines():
        if line.startswith(tag + " "):
            rows.append(dict(p.split("=", 1)
                             for p in line.split()[1:]
                             if "=" in p))
    return rows

def fnum(v):
    try: return float(v)
    except (TypeError, ValueError): return float("nan")

def harness_fails(out):
    bad = []
    if "MISSING" in out:
        bad.append("missing economy/accuracy consumer")
    for row in parse_lines(out, "PUNCH"):
        want = punch(fnum(row["tank"]))
        if abs(fnum(row["scalar"]) - want) > 0.001:
            bad.append("punch %s" % row)
    duty = parse_lines(out, "DUTY")
    if not duty or abs(fnum(duty[0]["cycle"]) - 2/3.0) > 0.001:
        bad.append("duty %s" % duty)
    heat = parse_lines(out, "HEAT")
    if (not heat or fnum(heat[0]["tank2"]) != 3.0
            or fnum(heat[0]["tankForHeat3"]) != 2.0
            or heat[0]["blockWeakD3"] != "True"
            or heat[0]["blockWeakVanilla"] != "False"):
        bad.append("heat/guard %s" % heat)
    sims = {r["name"] + r.get("e0", ""): r
            for r in parse_lines(out, "SIM")}
    cyc = sims.get("tank-cycle")
    if (not cyc or abs(fnum(cyc["duty"]) - 2/3.0) > 0.01
            or abs(fnum(cyc["energySpent"]) - 50.0) > 0.5
            or abs(fnum(cyc["burn"]) - 50.0) > 0.5
            or abs(fnum(cyc["recharge"]) - 25.0) > 0.5):
        bad.append("tank-cycle %s" % cyc)
    held = sims.get("held-empty")
    if (not held or fnum(held["tank"]) != 0.0
            or fnum(held["energy"]) != 100.0):
        bad.append("held-empty %s" % held)
    for e0, want_tank in [("5.0000", 0.0), ("5.5000", 0.5),
                          ("100.0000", 5.0)]:
        row = sims.get("energy-gate" + e0)
        if not row or abs(fnum(row["tank"]) - want_tank) > 0.05:
            bad.append("energy-gate %s %s" % (e0, row))
    part = sims.get("partial-burn")
    if (not part or abs(fnum(part["tank"]) - 0.5) > 0.001
            or fnum(part["energy"]) != 100.0):
        bad.append("partial-burn %s" % part)
    conv = {(r["energy"], r["shields"]): fnum(r["spent"])
            for r in parse_lines(out, "CONVERTER")}
    for key, want in [(("150.0000", "100.0000"), 20.0),
                      (("100.0000", "100.0000"), 0.0),
                      (("150.0000", "200.0000"), 0.0),
                      (("101.0000", "199.0000"), 1.0)]:
        if abs(conv.get(key, -1) - want) > 0.001:
            bad.append("converter %s=%s" % (key, conv.get(key)))
    for row in parse_lines(out, "SPREAD"):
        d = int(row["diff"])
        for name, frac, rebel in [("median", 0.0, False),
                                  ("squid", 0.02, False),
                                  ("tailbot", 0.4, False),
                                  ("rebel", 0.0, True)]:
            want = d3_half_cone(frac, rebel, d)
            if abs(fnum(row[name]) - want) > 0.01:
                bad.append("spread d%d %s=%s want %.3f"
                           % (d, name, row[name], want))
    if len(parse_lines(out, "SPREAD")) != 6:
        bad.append("spread rows != 6")
    for row in parse_lines(out, "LEAD"):
        d = int(row["diff"])
        for name, lead, rebel in [("median", 0.72, False),
                                  ("zero", 0.0, False),
                                  ("rebel", 0.72, True)]:
            want = d3_lead_field(lead, rebel, d)
            if abs(fnum(row[name]) - want) > 0.001:
                bad.append("lead d%d %s=%s want %.3f"
                           % (d, name, row[name], want))
    if len(parse_lines(out, "LEAD")) != 6:
        bad.append("lead rows != 6")
    rebel = parse_lines(out, "REBEL")
    if (not rebel or rebel[0]["seekerFlags"] != "True"
            or rebel[0]["ptmc"] != "False"
            or rebel[0]["neutral"] != "False"):
        bad.append("rebel %s" % rebel)
    for row in parse_lines(out, "BOOST"):
        tank = fnum(row["tank"])
        want_unit = 1.6 * punch(tank)
        want_speed = want_unit * 27.0 / 2.5
        if (abs(fnum(row["unit"]) - want_unit) > 0.001
                or abs(fnum(row["speed"]) - want_speed) > 0.05):
            bad.append("boost %s" % row)
    return bad

def main():
    print("live  ", sha(LIVE))
    print("slice2", sha(SLICE2))
    print("staged", sha(STAGED), os.path.getsize(STAGED))
    check("live is 2E7239C8 unchanged",
          sha(LIVE).startswith("2E7239C8"))
    check("slice2 staged is A871428D bad control",
          sha(SLICE2).startswith("A871428D"))
    check("staged differs from live + slice2",
          sha(STAGED) not in (sha(LIVE), sha(SLICE2)))

    for c, label in [("6146948", "slice2 AI goals"),
                     ("ba17508", "slice1 doors+particles"),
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
                        "6146948"], capture_output=True,
                       text=True)
    changed = sorted(r.stdout.split())
    print("  changed vs 6146948:", changed)
    allowed = {
        "GameMod/D3Economy.cs", "GameMod/D3Difficulty.cs",
        "GameMod/D3Sidecar.cs", "GameMod/D3Trichord.cs",
        "GameMod/RobotAi.cs", "GameMod/PlayerWeapons.cs",
        "GameMod/GameMod.csproj",
        "tools/build-dec26-enginefix-slice3.bat",
        "tools/verify_dec26_enginefix_slice3.py",
        "tools/verify_dec26_enginefix_slice3_harness.cs",
        "docs/reports/dec26-enginefix-slice3-economy-accuracy.md",
    }
    check("diff vs 6146948 is slice3 files only",
          set(changed) <= allowed, str(changed))

    # D3 source oracles.
    def read_src(rel):
        return open(os.path.join(D3SRC, rel),
                    errors="replace").read()
    obj = read_src(r"Descent3\object.cpp")
    player = read_src(r"Descent3\Player.cpp")
    player_h = read_src(r"Descent3\player.h")
    weapon = read_src(r"Descent3\WeaponFire.cpp")
    aimain = read_src(r"Descent3\AImain.cpp")
    difficulty = read_src(r"Descent3\difficulty.cpp")
    for token, src, label in [
        ("DoPlayerAfterburnControl", obj, "AB control"),
        ("punch_scalar = 1.8f", obj, "punch 1.8"),
        ("AFTERBURN_TIME * .90", obj, "punch 90%"),
        ("AFTERBURN_TIME * .80", obj, "punch 80%"),
        ("afterburn_thrust * 1.6", obj, "AB x1.6"),
        ("energy > 5.0", obj, "recharge gate >5"),
        ("useage = Frametime * 2", obj, "recharge 2/s"),
        ("energy -= (useage)", obj, "recharge costs"),
        ("#define AFTERBURN_TIME 5.0", player_h, "tank 5s"),
        ("CONVERTER_RATE 20.0f", player_h, "converter rate"),
        ("CONVERTER_SCALE 2.0f", player_h, "converter 2:1"),
        ("DoEnergyToShields", player, "converter fn"),
        ("energy - INITIAL_ENERGY", player, "converter floor"),
        ("#define MAX_FIRE_SPREAD 16768", weapon, "spread max"),
        ("#define MIN_FIRE_SPREAD 5000", weapon, "spread min"),
        ("Diff_ai_min_fire_spread[DIFF_LEVEL]", weapon,
         "spread floor"),
        ("AIF_TEAM_REBEL", weapon, "spread rebel exempt"),
        ("Diff_ai_min_fire_spread[5] = {.30f, .15f",
         difficulty, "floor table"),
        ("DIFFICULTY_TRAINEE", aimain, "lead trainee"),
        ("scale = ai_info->lead_accuracy", aimain, "lead acc"),
    ]:
        check("D3 source %s" % label, token in src, token)

    # Sidecar census.
    types = {}
    conv = ab = 0
    for lvl in range(1, 16):
        j = json.load(open(os.path.join(
            DLC, "d3_sp_level%02d-sidecar.json" % lvl),
            encoding="utf-8"))
        for rec in j["robots"]:
            ai = rec.get("ai") or {}
            raw = ai.get("raw") or {}
            t = types.setdefault(rec["gname"], {"inst": 0})
            t["inst"] += len(rec["instances"])
            t.update(raw=raw)
        for p in j.get("pickups", []):
            name = (p.get("d3_name") or "").lower()
            if name == "converter": conv += 1
            if p.get("role") == "afterburner" or name == "afterburner":
                ab += 1
    spreads = {g: t["raw"].get("fire_spread")
               for g, t in types.items()
               if t["raw"].get("fire_spread")}
    leads = [t["raw"]["lead_accuracy"] for t in types.values()
             if t["raw"].get("lead_accuracy") is not None]
    rebels = [g for g, t in types.items()
              if (t["raw"].get("ai_flags", 0) & 0x30000) == 0x10000]
    print("  census types=%d spreadNonzero=%d leadMedian=%.2f "
          "leadZero=%d rebels=%s converter=%d ab=%d"
          % (len(types), len(spreads), statistics.median(leads),
             sum(1 for x in leads if x == 0), rebels, conv, ab))
    check("census 69 types", len(types) == 69)
    check("census spread nonzero 14 max 0.4",
          len(spreads) == 14
          and abs(max(spreads.values()) - 0.4) < 1e-6,
          str(sorted(spreads.items(), key=lambda kv: -kv[1])[:3]))
    check("census lead median 0.72 zero 13",
          abs(statistics.median(leads) - 0.72) < 1e-6
          and sum(1 for x in leads if x == 0) == 13)
    check("census rebel is Seeker only", rebels == ["Seeker"],
          str(rebels))
    check("census converter pickups 6", conv == 6, str(conv))
    check("census afterburner pickups 22", ab == 22, str(ab))

    # Delivered ratios, old vs new (printed + gated).
    print("  delivered half-cone deg median/squid/tailbot"
          " by tier (D3 = new; old = fraction-as-radians)")
    for d in range(6):
        print("    diff%d median %.2f squid %.2f tailbot %.2f"
              " (old squid %.2f tailbot %.2f)"
              % (d, d3_half_cone(0, False, d),
                 d3_half_cone(0.02, False, d),
                 d3_half_cone(0.4, False, d),
                 min(15.0, 0.02 * 57.2958),
                 min(15.0, 0.4 * 57.2958)))
    check("Trainee floor half-cone 13.8",
          abs(d3_half_cone(0, False, 0) - 13.8) < 0.05,
          "%.3f" % d3_half_cone(0, False, 0))
    check("Rookie floor half-cone 5.7",
          abs(d3_half_cone(0, False, 1) - 5.7) < 0.05,
          "%.3f" % d3_half_cone(0, False, 1))
    check("Hotshot floor 0, squid 0.60",
          d3_half_cone(0, False, 2) == 0.0
          and abs(d3_half_cone(0.02, False, 2) - 0.60) < 0.01)
    print("  delivered lead ratio vs D3 median 0.72 by tier"
          " (new=1.0 Rookie+; old=overall/2 double-diff)")
    for d in range(6):
        new_ratio = (d3_lead_field(0.72, False, d)
                     * OVERALL[d] / 2.0 / 0.72) if d else 0.0
        print("    diff%d new %.3f old %.3f"
              % (d, new_ratio, OVERALL[d] / 2.0))
    check("lead delivered ratio 1.0 Rookie..Insane+",
          all(abs(d3_lead_field(0.72, False, d)
                  * OVERALL[d] / 2.0 / 0.72 - 1.0) < 1e-9
              for d in range(1, 6)))
    check("lead Trainee delivered 0",
          d3_lead_field(0.72, False, 0) == 0.0)
    # Stock duty oracle: heat 5 burn, 0.8/s decay.
    stock_duty = 5.0 / (5.0 + 5.0 / 0.8)
    print("  duty stock %.3f D3 %.3f energy/cycle stock"
          " burn-paid 2.5 D3 recharge-paid 5.0"
          % (stock_duty, 2 / 3.0))
    check("stock duty oracle ~44%",
          abs(stock_duty - 0.444) < 0.001)

    # Source wiring.
    def read_wt(rel):
        return open(os.path.join(WT, rel),
                    errors="replace").read()
    econ = read_wt(r"GameMod\D3Economy.cs")
    for token in ["FixedUpdateProcessControlsInternal",
                  "IsD3Level", "PunchScalar", "DutyCycle",
                  "AddWeakEnergy", "m_boost_overheat_timer",
                  "HeatForTank", "TankForHeat"]:
        check("D3Economy wiring %s" % token, token in econ)
    robotai = read_wt(r"GameMod\RobotAi.cs")
    for token in ["LeadFieldScale",
                  "FiringSpreadHalfConeDeg",
                  "AI_target_lead_insane", "FireSpreadRaw"]:
        check("RobotAi wiring %s" % token, token in robotai)
    check("no quoted gname gates in accuracy path",
          '"Seeker"' not in robotai and '"Seeker"' not in econ)
    sidecar = read_wt(r"GameMod\D3Sidecar.cs")
    check("sidecar parses raw fire_spread",
          '"fire_spread", 0f, 1f' in sidecar)
    trichord = read_wt(r"GameMod\D3Trichord.cs")
    check("trichord punch boost unit",
          "PunchScalarCurrent" in trichord
          and "kBoostForward" in trichord)

    # Harness staged vs bad controls.
    d = tempfile.mkdtemp(prefix="slice3_harness_")
    try:
        exe = os.path.join(d, "harness.exe")
        r = subprocess.run(
            [CSC, "/nologo", "/out:" + exe,
             os.path.join(
                 WT, r"tools\verify_dec26_enginefix_slice3_harness.cs")],
            capture_output=True, text=True, errors="replace")
        check("harness compiles", r.returncode == 0,
              (r.stdout + r.stderr)[:200])
        rc, out = run_harness(exe, STAGED)
        print(out)
        bad = harness_fails(out)
        check("staged economy/accuracy truth tables + sims",
              not bad, "; ".join(bad[:6]))
        for label, dll in [("slice2", SLICE2),
                           ("live", LIVE)]:
            rc2, out2 = run_harness(exe, dll)
            bad2 = harness_fails(out2)
            check("bad control %s FAILS (stock economy)"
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
