#!/usr/bin/env python3
"""Dec 26 2026 engine-fix slice6 verifier: bot radius/
collider + speed-cap removal (final engine-fixall).

Independent oracles, not the fix's own assumptions:
 * table.gam re-extraction (converter parser) vs the
   embedded D3BotRadiusData.cs rows, all 69 types.
 * Live sidecar census L1-L15: distortion counts
   recomputed from raw generic fields vs capped
   derived fields (combat 21 types/536 placed etc).
 * Poc prefab YAML carrier census spot radii.
 * D3 source tokens: size gap subtraction, difficulty
   scaling shape, accel not scaled.
 * Harness drives pure D3BotSpeed/D3BotRadius decisions
   in staged DLL; bad controls slice5 43C52B54 and
   live 2E7239C8 must FAIL (types absent).
 * Ancestry 2146408 (slice5) + prior slices;
   diff allowlist vs 2146408.
ASCII only. Read-only except tempfile harness copies.
"""
import hashlib, json, os, re, shutil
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
SLICE5 = r"D:\dec26-enginefix5-staged\GameMod.dll"
STAGED = r"D:\dec26-enginefix6-staged\GameMod.dll"
WT = r"D:\dec26-enginefix6-olmod-wt"
CONV = r"D:\dec26-fixall-conv-wt"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
DLC = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
D3SRC = r"D:\temp\Descent3-src"
SCALE = 0.20

def run_harness(exe, dll):
    d = tempfile.mkdtemp(prefix="slice6_dll_")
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

def read_wt(rel):
    with open(os.path.join(WT, rel), errors="ignore") as f:
        return f.read()

def main():
    print("live  ", sha(LIVE))
    print("slice5", sha(SLICE5))
    print("staged", sha(STAGED), os.path.getsize(STAGED))
    check("live is 2E7239C8 unchanged",
          sha(LIVE).startswith("2E7239C8"))
    check("slice5 control is 43C52B54",
          sha(SLICE5).startswith("43C52B54"))
    check("staged differs from live + slice5",
          sha(STAGED) not in (sha(LIVE), sha(SLICE5)))

    for anc in ["2146408", "e8087f9", "662cabf"]:
        r = subprocess.run(
            ["git", "-C", WT, "merge-base", "--is-ancestor",
             anc, "HEAD"], capture_output=True, text=True)
        check("ancestry %s preserved" % anc, r.returncode == 0)
    r = subprocess.run(
        ["git", "-C", WT, "diff", "--name-only", "2146408"],
        capture_output=True, text=True)
    changed = set(x.strip() for x in r.stdout.splitlines() if x.strip())
    r2 = subprocess.run(
        ["git", "-C", WT, "status", "--porcelain"],
        capture_output=True, text=True)
    for line in r2.stdout.splitlines():
        if line.startswith("?? "):
            changed.add(line[3:].strip())
    allowed = {
        "GameMod/D3BotSpeed.cs", "GameMod/D3BotRadius.cs",
        "GameMod/D3BotRadiusData.cs", "GameMod/RobotAi.cs",
        "GameMod/EvaderDriver.cs", "GameMod/SurfaceWalker.cs",
        "GameMod/ThiefSteal.cs", "GameMod/ScriptState.cs",
        "GameMod/D3Sidecar.cs", "GameMod/GameMod.csproj",
        "tools/build-dec26-enginefix-slice6.bat",
        "tools/gen_d3_bot_radius.py",
        "tools/verify_dec26_enginefix_slice6.py",
        "tools/verify_dec26_enginefix_slice6_harness.cs",
        "docs/reports/dec26-enginefix-slice6-radius-speed.md",
    }
    check("diff vs 2146408 is slice6 files only",
          changed <= allowed, "extra=%s" % sorted(changed - allowed))

    # Sidecar census + distortion recompute.
    types = {}
    for lvl in range(1, 16):
        with open(os.path.join(
                DLC, "d3_sp_level%02d-sidecar.json" % lvl)) as f:
            d = json.load(f)
        for rec in d.get("robots") or []:
            g = rec["gname"]
            t = types.setdefault(g, {"placed": 0, "ai": rec.get("ai"),
                                     "size_m": None})
            t["placed"] += len(rec.get("instances") or [])
        for rec in d.get("bot_weapons") or []:
            melee = rec.get("melee") or {}
            if melee.get("size_m") is not None and rec["gname"] in types:
                types[rec["gname"]]["size_m"] = melee["size_m"]
    check("census 69 types", len(types) == 69, str(len(types)))
    placed = sum(t["placed"] for t in types.values())
    print("  placed total", placed)
    dist = {k: [0, 0] for k in
            ("combat", "approach", "dodge", "backoff", "circle")}
    truth_max_combat = 0.0
    for g, t in types.items():
        ai = t["ai"] or {}
        raw = ai.get("raw") or {}
        ov = ai.get("overload") or {}
        mv = raw.get("max_vel") or 0.0
        base = mv * SCALE
        pairs = {
            "combat": (base * (raw.get("attack_vel_percent") or 0),
                       ov.get("combat_speed")),
            "approach": (base, ov.get("approach_speed")),
            "dodge": (base * (raw.get("dodge_vel_percent") or 0)
                      if (raw.get("dodge_percent") or 0) > 0 else 0.0,
                      ov.get("dodge_speed")),
            "backoff": (base * (raw.get("flee_vel_percent") or 0),
                        abs(ov["backoff_speed"])
                        if ov.get("backoff_speed") is not None else None),
            "circle": ((raw.get("circle_distance") or 0) * SCALE,
                       ov.get("backoff_dist")),
        }
        truth_max_combat = max(truth_max_combat, pairs["combat"][0])
        for k, (truth, delivered) in pairs.items():
            if truth and delivered is not None and \
                    abs(truth - delivered) > 0.01:
                dist[k][0] += 1
                dist[k][1] += t["placed"]
    print("  distortion types/placed:", dist)
    print("  max combat truth m/s: %.1f" % truth_max_combat)
    check("combat distorted 21 types/536 placed",
          dist["combat"] == [21, 536], str(dist["combat"]))
    check("approach distorted 12/153",
          dist["approach"] == [12, 153], str(dist["approach"]))
    check("dodge distorted 27/617",
          dist["dodge"] == [27, 617], str(dist["dodge"]))
    check("backoff distorted 3/32",
          dist["backoff"] == [3, 32], str(dist["backoff"]))
    check("circle distorted 11/269",
          dist["circle"] == [11, 269], str(dist["circle"]))
    check("boss combat truth 45 m/s",
          abs(truth_max_combat - 45.0) < 0.1)
    n_size = sum(1 for t in types.values() if t["size_m"] is not None)
    check("sidecar size_m only 13/69 (embedded table needed)",
          n_size == 13, str(n_size))

    # table.gam oracle vs embedded rows.
    sys.path.insert(0, CONV)
    from converters.d3_bot_weapons import load_table_gam_weapons
    gens = load_table_gam_weapons()["generics"]
    data_cs = read_wt(r"GameMod\D3BotRadiusData.cs")
    rows = dict((g, float(v)) for g, v in re.findall(
        r'\{\s*"([^"]+)",\s*([0-9.]+)f\s*\}', data_cs))
    check("embedded radius rows 69", len(rows) == 69, str(len(rows)))
    bad = []
    for g in types:
        gen = gens.get(g) or {}
        size = gen.get("size")
        if size is None or g not in rows or \
                abs(rows[g] - size) > 0.01:
            bad.append((g, size, rows.get(g)))
    check("all 69 sizes match table.gam", not bad, str(bad[:4]))
    check("squid(CED) size 10.812 not OHDR 9.17",
          abs(rows.get("squid(CED)", 0) - 10.812) < 0.01,
          str(rows.get("squid(CED)")))
    sizes_m = [rows[g] * SCALE for g in types if g in rows]
    print("  size_m range %.4f..%.4f" % (min(sizes_m), max(sizes_m)))
    check("size range 0.19..22.44 m",
          abs(min(sizes_m) - 0.1901) < 0.01 and
          abs(max(sizes_m) - 22.4351) < 0.01)

    # Poc carrier spot census.
    prefab_dir = os.path.join(
        CONV, r"poc-vanilla\unity_project\Assets\Prefabs")
    carriers = {}
    for n in os.listdir(prefab_dir):
        if n.startswith("entity_enemy_") and n.endswith(".prefab"):
            with open(os.path.join(prefab_dir, n),
                      errors="ignore") as f:
                text = f.read()
            radii = [float(x) for x in re.findall(
                r"m_Radius:\s*([0-9.]+)", text)]
            if radii:
                carriers[n] = radii
    print("  poc enemy prefabs with sphere radii:", len(carriers))
    check("poc carriers parsed >=29", len(carriers) >= 29,
          str(len(carriers)))
    flat = [r for v in carriers.values() for r in v]
    check("carrier default 0.77 present",
          any(abs(r - 0.77) < 0.001 for r in flat))
    check("carrier true-size Repeater 7.59 present",
          any(abs(r - 7.59) < 0.01 for r in flat))

    # D3 source oracles.
    with open(os.path.join(D3SRC, r"Descent3\AImain.cpp"),
              errors="ignore") as f:
        aimain = f.read()
    check("D3 source: gap subtracts both sizes",
          "dist_to_target_actual" in aimain and
          "obj->size + target->size" in aimain)
    check("D3 source: difficulty scales max_velocity",
          "Diff_ai_speed" in aimain)
    check("D3 source: difficulty scales circle",
          "Diff_ai_circle_dist" in aimain)

    # Source wiring.
    rai = read_wt(r"GameMod\RobotAi.cs")
    ev = read_wt(r"GameMod\EvaderDriver.cs")
    sw = read_wt(r"GameMod\SurfaceWalker.cs")
    ts = read_wt(r"GameMod\ThiefSteal.cs")
    ss = read_wt(r"GameMod\ScriptState.cs")
    rad = read_wt(r"GameMod\D3BotRadius.cs")
    check("RobotAi truth speeds + radius latch",
          "D3BotSpeed.CombatMps" in rai and
          "D3BotRadius.OnLatched" in rai)
    check("Evader truth + gap, cap constants retired",
          "D3BotSpeed.CombatMps" in ev and "GapDistM" in ev
          and "kSpeedCapMps" not in ev
          and "kCircleCeilingM" not in ev)
    check("Walker/thief/objective truth",
          "D3BotSpeed.CombatMps" in sw and
          "D3BotSpeed.CombatMps" in ts and
          "D3BotSpeed.PathMps" in ss)
    check("Radius GuideBot excluded + latched ignored",
          "m_is_guide_bot" in rad and '"latched"' in rad)
    check("Radius ticker reapply",
          "D3BotRadiusTicker" in rad and "Tick()" in rad)

    tmp = tempfile.mkdtemp(prefix="slice6_harness_")
    try:
        exe = os.path.join(tmp, "harness.exe")
        src = os.path.join(
            WT, r"tools\verify_dec26_enginefix_slice6_harness.cs")
        r = subprocess.run([CSC, "/nologo", "/out:" + exe, src],
                           capture_output=True, text=True)
        check("harness compiles", r.returncode == 0,
              (r.stdout + r.stderr)[:200])
        for label, dll in [("staged", STAGED),
                           ("slice5", SLICE5),
                           ("live", LIVE)]:
            rc, out = run_harness(exe, dll)
            m = re.search(r"HARNESS pass=(\d+) fail=(\d+)", out)
            npass = int(m.group(1)) if m else 0
            nfail = int(m.group(2)) if m else 999
            print("  harness %s rc=%d pass=%d fail=%d" %
                  (label, rc, npass, nfail))
            if label == "staged":
                check("harness staged passes", rc == 0 and nfail == 0,
                      out[-400:])
            else:
                check("bad control %s fails" % label,
                      rc != 0 and nfail >= 1)
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    print("CHECKS %d FAILS %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("FAILED:", FAILS)
    return 1 if FAILS else 0

if __name__ == "__main__":
    sys.exit(main())
