#!/usr/bin/env python3
"""Dec 26 2026 engine-fix slice5 verifier:
outdoor ship speed x1.3 + GuideBot cap 12.

Independent oracles, not the fix's own assumptions:
 * D3 source: object.cpp OBJECT_OUTSIDE speed_scalar
   *= 1.3f on whole thrust; AImain.cpp
   AIMoveTowardsDir goal_velocity = max_velocity.
 * Stock decompile arithmetic re-derived: guidebot
   path speed 20, drag 1.5, lead factor
   1.5-min(20,d)/20 (terminal 6.7 behind), follow
   factor min(20,d)/20; energy drain + 30 s
   deactivate tokens.
 * Live sidecar census L1-L15 terrain_bounds:
   13 levels terrain, L4/L14 null (indoor control).
 * Harness drives pure outdoor/guidebot decisions +
   delivered sims in staged DLL; bad controls
   slice4 AC00518F and live 2E7239C8 must FAIL.
 * Ancestry 662cabf (slice4) + prior slices;
   diff allowlist.
ASCII only. Read-only except tempfile harness copies.
"""
import hashlib, json, math, os, shutil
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
SLICE4 = r"D:\dec26-enginefix4-staged\GameMod.dll"
STAGED = r"D:\dec26-enginefix5-staged\GameMod.dll"
WT = r"D:\dec26-enginefix5-olmod-wt"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
DLC = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
D3SRC = r"D:\temp\Descent3-src"
DECOMP = r"D:\tmp_decompile\Robot.decompiled.cs"

def run_harness(exe, dll):
    d = tempfile.mkdtemp(prefix="slice5_dll_")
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

# Independent stock/D3 arithmetic.
CRUISE_UNIT = 1.05 * 1.25
def ship_speed(x, y, z, boosting, outdoor):
    if boosting:
        mag = math.sqrt(1.6**2 + 1.25**2 * (x*x + y*y))
    else:
        mag = CRUISE_UNIT * math.sqrt(x*x + y*y + z*z)
    return mag * 27.0 / 2.5 * (1.3 if outdoor else 1.0)
def stock_terminal(go_to_player, d):
    d = min(20.0, max(0.0, d))
    factor = d/20.0 if go_to_player else 1.5 - d/20.0
    return 20.0 * factor / 1.5
def desired_terminal(mode, d):
    if mode == 1:
        return min(12.0, 1.2 * max(0.0, d))
    if mode == 2:
        return min(12.0, stock_terminal(False, d))
    return 12.0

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
        bad.append("missing outdoor/guidebot consumer")
    cl = parse_lines(out, "CLASSIFY")
    if not cl or cl[0].get("terrainOnly") != "True" \
            or cl[0].get("overlap") != "False" \
            or cl[0].get("indoorOnly") != "False" \
            or cl[0].get("noSeg") != "False" \
            or cl[0].get("outsideBounds") != "False" \
            or cl[0].get("noTerrain") != "False" \
            or abs(fnum(cl[0]["scalarOut"]) - 1.3) > 0.001 \
            or abs(fnum(cl[0]["scalarIn"]) - 1.0) > 0.001:
        bad.append("classify %s" % cl)
    cases = {
        "cruise1": (0,0,1,False), "cruise2": (1,0,1,False),
        "cruise3": (1,1,1,False), "boost1": (0,0,1,True),
        "boost3": (1,1,1,True), "slide1": (1,0,0,False),
        "back1": (0,0,-1,False), "half": (0.5,0,0.5,False),
    }
    ships = {r["name"]: r for r in parse_lines(out, "SHIP")}
    for name, (x, y, z, b) in cases.items():
        r = ships.get(name)
        if not r or abs(fnum(r["indoor"]) -
                        ship_speed(x,y,z,b,False)) > 0.01 \
                or abs(fnum(r["outdoor"]) -
                       ship_speed(x,y,z,b,True)) > 0.01:
            bad.append("ship %s %s" % (name, r))
    ind = parse_lines(out, "INDOOR")
    if not ind or abs(fnum(ind[0]["cruiseScale"]) - 1.0) > 0.001 \
            or abs(fnum(ind[0]["boostScale"]) - 1.0) > 0.001:
        bad.append("indoor unchanged %s" % ind)
    gb = parse_lines(out, "GB")
    if len(gb) < 18:
        bad.append("gb rows %d" % len(gb))
    for r in gb:
        mode, d = int(fnum(r["mode"])), fnum(r["dist"])
        if abs(fnum(r["stock"]) -
               stock_terminal(mode == 1, d)) > 0.01 \
                or abs(fnum(r["desired"]) -
                       desired_terminal(mode, d)) > 0.01 \
                or abs(fnum(r["delivered"]) -
                       desired_terminal(mode, d)) > 0.01 \
                or fnum(r["delivered"]) > 12.001:
            bad.append("gb %s" % r)
            break
    sims = {r["name"]: r for r in parse_lines(out, "GBSIM")}
    lb = sims.get("leadBehind")
    if not lb or abs(fnum(lb["stockV"]) - 6.667) > 0.05 \
            or abs(fnum(lb["deliveredV"]) - 12.0) > 0.05:
        bad.append("leadBehind sim %s" % lb)
    lc = sims.get("leadClose")
    if not lc or abs(fnum(lc["stockV"]) - 20.0) > 0.05 \
            or abs(fnum(lc["deliveredV"]) - 12.0) > 0.05:
        bad.append("leadClose sim %s" % lc)
    ff = sims.get("followFar")
    if not ff or abs(fnum(ff["stockV"]) - 13.333) > 0.05 \
            or abs(fnum(ff["deliveredV"]) - 12.0) > 0.05:
        bad.append("followFar sim %s" % ff)
    fn = sims.get("followNear")
    if not fn or abs(fnum(fn["deliveredV"]) - 6.0) > 0.05:
        bad.append("followNear sim %s" % fn)
    gm = parse_lines(out, "GBMISC")
    if not gm or gm[0].get("driveD3") != "True" \
            or gm[0].get("driveVanilla") != "False" \
            or gm[0].get("driveBot") != "False" \
            or abs(fnum(gm[0]["refund"]) - 0.5/60.0) > 0.0001 \
            or fnum(gm[0]["refundZero"]) != 0:
        bad.append("gbmisc %s" % gm)
    pr = parse_lines(out, "PRIOR")
    if not pr or abs(fnum(pr[0]["turn"]) - 90.6) > 0.1 \
            or abs(fnum(pr[0]["gain"]) - 0.84) > 0.01:
        bad.append("prior slices %s" % pr)
    return bad

def read_wt(rel):
    with open(os.path.join(WT, rel), errors="ignore") as f:
        return f.read()
def read_src(rel):
    with open(os.path.join(D3SRC, rel), errors="ignore") as f:
        return f.read()

def main():
    print("live  ", sha(LIVE))
    print("slice4", sha(SLICE4))
    print("staged", sha(STAGED), os.path.getsize(STAGED))
    check("live is 2E7239C8 unchanged",
          sha(LIVE).startswith("2E7239C8"))
    check("slice4 control is AC00518F",
          sha(SLICE4).startswith("AC00518F"))
    check("staged differs from live + slice4",
          sha(STAGED) not in (sha(LIVE), sha(SLICE4)))

    for anc in ["662cabf", "b66b01e", "df24824", "6146948"]:
        r = subprocess.run(
            ["git", "-C", WT, "merge-base", "--is-ancestor",
             anc, "HEAD"], capture_output=True, text=True)
        check("ancestry %s preserved" % anc, r.returncode == 0)
    r = subprocess.run(
        ["git", "-C", WT, "diff", "--name-only", "662cabf"],
        capture_output=True, text=True)
    changed = set(x.strip() for x in r.stdout.splitlines() if x.strip())
    r2 = subprocess.run(
        ["git", "-C", WT, "status", "--porcelain"],
        capture_output=True, text=True)
    for line in r2.stdout.splitlines():
        if line.startswith("?? "):
            changed.add(line[3:].strip())
    allowed = {
        "GameMod/D3Trichord.cs", "GameMod/D3GuideBotSpeed.cs",
        "GameMod/GameMod.csproj",
        "tools/build-dec26-enginefix-slice5.bat",
        "tools/verify_dec26_enginefix_slice5.py",
        "tools/verify_dec26_enginefix_slice5_harness.cs",
        "docs/reports/dec26-enginefix-slice5-outdoor-guidebot.md",
    }
    check("diff vs 662cabf is slice5 files only",
          changed <= allowed, "extra=%s" % sorted(changed - allowed))

    # D3 source oracles.
    obj = read_src(r"Descent3\object.cpp")
    aimain = read_src(r"Descent3\AImain.cpp")
    for token, text, name in [
            ("if (OBJECT_OUTSIDE(obj))", obj, "outside gate"),
            ("speed_scalar *= 1.3f;", obj, "outdoor x1.3"),
            ("goal_velocity = *dir * ai_info->max_velocity * scale;",
             aimain, "guidebot max_velocity cap shape")]:
        check("D3 source: " + name, token in text)
    # Stock decompile oracles.
    with open(DECOMP, errors="ignore") as f:
        decomp = f.read()
    for token, name in [
            ("robot.AI_path_move_speed = 20f;", "stock path speed 20"),
            ("robot.c_rigidbody.drag = 1.5f;", "stock drag 1.5"),
            ("1.5f - Mathf.Min(20f, m_target_dist) / 20f",
             "stock lead factor"),
            ("dl_hologuide_energy_rate", "stock energy drain"),
            ("m_guidebot_deactivate_timer = (float)GameplayManager.m_game_time + 30f;",
             "stock 30s deactivate")]:
        check("stock decompile: " + name, token in decomp)

    # Sidecar terrain census.
    terrain = {}
    for lvl in range(1, 16):
        with open(os.path.join(
                DLC, "d3_sp_level%02d-sidecar.json" % lvl)) as f:
            d = json.load(f)
        tb = d.get("terrain_bounds")
        terrain[lvl] = tb.get("terrain_cube_count") if tb else None
    print("  terrain cubes:", terrain)
    check("census 13 levels terrain, L4/L14 null",
          sum(1 for v in terrain.values() if v) == 13
          and terrain[4] is None and terrain[14] is None)
    check("census L1 596 L9 17845 cubes",
          terrain[1] == 596 and terrain[9] == 17845)

    # Delivered tables (printed + gated).
    print("  ship m/s indoor -> outdoor")
    for name, (x,y,z,b) in [
            ("cruise1",(0,0,1,False)), ("cruise2",(1,0,1,False)),
            ("cruise3",(1,1,1,False)), ("boost1",(0,0,1,True)),
            ("boost3",(1,1,1,True))]:
        print("    %-8s %.1f -> %.1f" % (
            name, ship_speed(x,y,z,b,False),
            ship_speed(x,y,z,b,True)))
    check("outdoor cruise1 18.4 trichord 31.9",
          abs(ship_speed(0,0,1,False,True) - 18.4) < 0.1
          and abs(ship_speed(1,1,1,False,True) - 31.9) < 0.1)
    check("indoor cruise1 14.2 unchanged",
          abs(ship_speed(0,0,1,False,False) - 14.2) < 0.1)
    print("  guidebot terminal stock -> delivered")
    for mode, label in [(0,"lead"),(1,"follow"),(2,"wander")]:
        print("    %-7s %s" % (label, " ".join(
            "d%g:%.1f->%.1f" % (d, stock_terminal(mode==1,d),
                                 desired_terminal(mode,d))
            for d in [0,5,10,20,40])))
    check("lead behind stock 6.7 -> delivered 12",
          abs(stock_terminal(False,40) - 6.667) < 0.01
          and desired_terminal(0,40) == 12.0)
    check("delivered never above cap 12",
          all(desired_terminal(m,d) <= 12.0
              for m in range(3) for d in range(0,61)))

    # Source wiring checks.
    tri = read_wt(r"GameMod\D3Trichord.cs")
    gb = read_wt(r"GameMod\D3GuideBotSpeed.cs")
    check("outdoor uses containing-segment classification",
          "ContainingSegmentSizes" in tri
          and "IsTerrainCubeSize" in tri
          and "IsInsideTerrainBounds" in tri)
    check("outdoor composes after trichord scale",
          "scale * OutdoorScalar" in tri)
    check("guidebot corrective postfix, field untouched",
          '"DoPathfindMovement"' in gb
          and "bot.AI_path_move_speed =" not in gb
          and "AddForce" in gb)
    check("guidebot energy refund + deactivate hold",
          "dl_hologuide_energy_rate" in gb
          and "m_guidebot_deactivate_timer" in gb
          and '"DoModeGuidebot"' in gb)
    check("both gated D3 level only",
          "IsD3Level" in tri and "IsD3Level" in gb)
    # Route behavior preserved: steering/router files
    # are not in the slice diff (allowlist above) and
    # no destination writes in the new consumer.
    check("no destination/route writes in guidebot speed",
          "m_next_destination_position =" not in gb
          and "AI_guidebot_submode =" not in gb)

    tmp = tempfile.mkdtemp(prefix="slice5_harness_")
    try:
        exe = os.path.join(tmp, "harness.exe")
        src = os.path.join(
            WT, r"tools\verify_dec26_enginefix_slice5_harness.cs")
        r = subprocess.run([CSC, "/nologo", "/out:" + exe, src],
                           capture_output=True, text=True)
        check("harness compiles", r.returncode == 0,
              (r.stdout + r.stderr)[:200])
        for label, dll in [("staged", STAGED),
                           ("slice4", SLICE4),
                           ("live", LIVE)]:
            rc, out = run_harness(exe, dll)
            bad = harness_fails(out)
            print("  harness %s rc=%d fails=%d %s" %
                  (label, rc, len(bad), bad[:4]))
            if label == "staged":
                check("harness staged passes", not bad,
                      "; ".join(bad[:4]))
            else:
                check("bad control %s fails" % label,
                      len(bad) >= 3, "fails=%d" % len(bad))
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    print("CHECKS %d FAILS %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("FAILED:", FAILS)
    return 1 if FAILS else 0

if __name__ == "__main__":
    sys.exit(main())
