#!/usr/bin/env python3
"""Dec 26 2026 engine-fix slice1 verifier: doors + particles.

Independent oracles, not the fix's own assumptions:
 * Doors: D3 source (generic.cpp EVT_COLLIDE, Collide.cpp
   weapon-door, doorway.cpp parent keys/locked) + live
   sidecar census 358 placed / 93 prop / 2 circ.
 * Particles: stock decompile Robot.ExplodeNow burst ids +
   formula (RECOILB m_explosion_size 1.15 -> FIREY case-0
   instant burst range), DebrisManager shatter ids 14-18 +
   mesh-shape, RobotDebris trails; live sidecar bot census
   69 types; L5 flight log death counts.
 * Harness drives pure decisions in staged DLL; bad control
   live 2E7239C8 must FAIL both halves (touch-only doors,
   no D3BotDeath consumer).
 * Ancestry: staged branch contains trichord 7a55c5c,
   fix-all 50a6945, bot-AI 30ef5c5, music 9f663be,
   shoot-doors 9ec2839.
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
STAGED = r"D:\dec26-enginefix1-staged\GameMod.dll"
WT = r"D:\dec26-enginefix1-olmod-wt"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
DLC = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
D3SRC = r"D:\DesLevelObj-master\source_libraries\piccuengine"
DEC = r"C:\Users\admin\full_decompile\Assembly-CSharp.decompiled.cs"
LOG = r"D:\OverloadLogArchive\logs\output_log_20261226_174331_19c25e13.txt"

def run_harness(exe, dll):
    d = tempfile.mkdtemp(prefix="slice1_dll_")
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

def harness_fails(out):
    bad = []
    if "botdeath=True" not in out: bad.append("D3BotDeath type")
    if "receiver=True" not in out: bad.append("door receiver")
    if "decision=True" not in out: bad.append("door decision")
    patches = [l for l in out.splitlines()
               if l.startswith("PATCH ")]
    if len(patches) != 9 or any(not l.endswith("=True")
                                for l in patches):
        bad.append("patch classes %d" % len(patches))
    conv = sup = door = dia = 0
    for line in out.splitlines():
        if line.startswith("CONVERT "):
            conv += 1
            kv = dict(p.split("=", 1) for p in line.split()[1:])
            want = kv["d3"] == "True" and kv["gb"] == "False"
            if (kv["convert"] == "True") != want:
                bad.append(line)
        elif line.startswith("SUPPRESS "):
            sup += 1
            kv = dict(p.split("=", 1) for p in line.split()[1:])
            i = int(kv["id"])
            want = (i in (55, 56, 59, 60, 62, 63, 64, 65),
                    14 <= i <= 18,
                    i in (29, 57, 58, 61))
            got = (kv["instantEmit"] == "True",
                   kv["emit"] == "True",
                   kv["instant"] == "True")
            if got != want: bad.append(line)
        elif line.startswith("DIAMETER "):
            dia += 1
            kv = dict(p.split("=", 1) for p in line.split()[1:])
            b, e = float(kv["bounds"]), float(kv["explosion"])
            want = b if b > 0 else e * 2
            if want <= 0: want = 2.0
            want = min(18.0, max(0.5, want))
            if abs(float(kv["diameter"]) - want) > 0.01:
                bad.append(line)
        elif line.startswith("DOOR "):
            door += 1
            kv = dict(p.split("=", 1) for p in line.split()[1:])
            layer = int(kv["layer"])
            want = (kv["locked"] == "False" and
                    (kv["gb"] == "True" if layer == 21
                     else layer in (9, 11, 12, 13, 15)))
            if (kv["open"] == "True") != want:
                bad.append(line)
    if conv != 4: bad.append("convert cases=%d" % conv)
    if sup != 71: bad.append("suppress cases=%d" % sup)
    if dia != 6: bad.append("diameter cases=%d" % dia)
    if door != 48: bad.append("door cases=%d" % door)
    return bad

def main():
    print("live  ", sha(LIVE))
    print("staged", sha(STAGED), os.path.getsize(STAGED))
    check("live is 2E7239C8 bad control",
          sha(LIVE).startswith("2E7239C8"))
    check("staged differs from live + shootdoors EE0F2326",
          sha(STAGED) != sha(LIVE)
          and not sha(STAGED).startswith("EE0F2326"))

    # Ancestry: nothing live/staged is lost.
    for c, label in [("7a55c5c", "trichord"),
                     ("50a6945", "fixall+AI integrate"),
                     ("30ef5c5", "bot-AI movement"),
                     ("9f663be", "music"),
                     ("4948c7b", "fixall"),
                     ("9ec2839", "shoot-doors")]:
        r = subprocess.run(
            ["git", "-C", WT, "merge-base", "--is-ancestor",
             c, "HEAD"], capture_output=True)
        check("ancestor %s %s" % (c, label), r.returncode == 0)
    r = subprocess.run(["git", "-C", WT, "diff", "--name-only",
                        "9ec2839..HEAD"], capture_output=True,
                       text=True)
    changed = sorted(r.stdout.split())
    print("  changed vs shootdoors:", changed)
    allowed = {
        "GameMod/D3BotDeath.cs", "GameMod/D3DeathExplosion.cs",
        "GameMod/BarrelBlast.cs", "GameMod/GameMod.csproj",
        "tools/build-dec26-enginefix-slice1.bat",
        "tools/verify_dec26_enginefix_slice1.py",
        "tools/verify_dec26_enginefix_slice1_harness.cs",
        "docs/reports/dec26-enginefix-slice1-doors-particles.md",
    }
    check("diff vs shootdoors is slice1 files only",
          set(changed) <= allowed, str(changed))

    # D3 door truth from source.
    gen = open(os.path.join(D3SRC, r"scripts\generic.cpp"),
               errors="replace").read()
    col = open(os.path.join(D3SRC, r"physics\Collide.cpp"),
               errors="replace").read()
    dw = open(os.path.join(D3SRC, r"Descent3\doorway.cpp"),
              errors="replace").read()
    check("D3 GenericDoor EVT_COLLIDE, clutter excluded",
          "GenericDoor::CallEvent" in gen
          and "OBJ_CLUTTER" in gen
          and "MSAFE_DOOR_ACTIVATE" in gen)
    check("D3 weapon-door collision enabled",
          "OBJ_DOOR,\t\t\tOBJ_WEAPON" in col
          and "ENABLE_COLLISION_SPHERE_POLY( OBJ_WEAPON, OBJ_DOOR )"
          in col)
    check("D3 DoorwayOpenable weapon->parent, locked refuses",
          "opener->type == OBJ_WEAPON" in dw
          and "ObjGetUltimateParent" in dw and "DF_LOCKED" in dw)

    # Stock particle mechanism from decompile (bad control
    # mechanism, independent of our code).
    dec = open(DEC, errors="replace").read()
    starts = [i for i in range(len(dec))
              if dec.startswith("public void ExplodeNow()", i)]
    seg = dec[starts[-1]:]
    seg = seg[:seg.index("public void MaybeSpawnExtraSecretPowerup")]
    for token in ["StartAndEmitParticleInstant(60",
                  "StartAndEmitParticleInstant(55",
                  "CreateRandomExplosionFlash",
                  "CreateRandomExplosionCore",
                  "CreateExitExplosion2",
                  "ExplodeProcessMainChildren",
                  "StartParticleInstant(29",
                  "StartParticleInstant(61"]:
        check("stock ExplodeNow has %s" % token, token in seg)
    check("stock debris shatter ids 14/16/17/18 + mesh shape",
          "StartAndEmitParticle(14" in dec
          and "StartAndEmitParticle(16" in dec
          and "StartAndEmitParticle(17" in dec
          and "StartAndEmitParticle(18" in dec
          and "StartParticleWithMeshShape(13" in dec)
    check("stock INSTANT_DISAPPEAR still shatters (must suppress)",
          "case DebrisType.INSTANT_DISAPPEAR:" in dec
          and "ShatterPieceEffect(go.transform, apprx_size * 0.5f)"
          in dec)
    # RECOILB burst math: size 1.15 + 0.15, num3 formula,
    # FIREY case-0 coefficients from decompile lines.
    size = 1.15 + 0.15
    num3 = min(size * size, size) * 1.1
    lo = sum(int(num3 * c) for c in (120, 50, 5, 4))
    hi = sum(int(num3 * c) for c in (180, 80, 8, 6))
    print("  RECOILB FIREY case0 instant burst %d-%d" % (lo, hi))
    check("bad-control burst reaches >=256 instant (hi)",
          hi >= 256 and lo >= 200, "%d-%d" % (lo, hi))

    # Sidecar censuses: doors + bots, all levels.
    tot = dict(placed=0, doors=0, circ=0, pits=0, prop=0)
    bot_types = set(); bot_records = 0; bot_instances = 0
    carriers = set()
    for lvl in range(1, 16):
        j = json.load(open(os.path.join(
            DLC, "d3_sp_level%02d-sidecar.json" % lvl),
            encoding="utf-8"))
        tot["placed"] += len([o for o in j["objects"]
                              if o.get("otype") == 17])
        tot["doors"] += len(j["doors"])
        tot["circ"] += len(j["circular_doors"])
        tot["pits"] += len(j["pits"])
        tot["prop"] += len(j["prop_doors"])
        for rec in j["robots"]:
            bot_types.add(rec["gname"]); bot_records += 1
            carriers.add(rec["enemy_type"])
            bot_instances += len(rec["instances"])
    print("  doors", tot, "bot types", len(bot_types),
          "records", bot_records, "instances", bot_instances,
          "carriers", sorted(carriers))
    check("door census 358/251/2/3/93",
          tot == dict(placed=358, doors=251, circ=2, pits=3,
                      prop=93), str(tot))
    check("bot census 69 types, no GUIDEBOT carrier",
          len(bot_types) == 69 and "GUIDEBOT" not in carriers,
          "%d types" % len(bot_types))

    # L5 flight log anchor: Squid deaths, no bot fireball.
    log = open(LOG, errors="replace").read()
    check("L5 log trichord + prop doors built 8",
          "prop doors built 8" in log
          and "[D3Trichord]" in log)
    check("L5 log no D3BotDeath / Collide-open (bad control)",
          "[D3BotDeath]" not in log
          and "Collide-open" not in log)
    check("L5 log RECOILB leftover deaths present",
          log.count("RECOILB") >= 50,
          "RECOILB lines=%d" % log.count("RECOILB"))

    # Source wiring.
    src = open(os.path.join(WT, r"GameMod\D3BotDeath.cs"),
               errors="replace").read()
    for token in ["D3UpgradeScreen.IsD3Level()",
                  "EnemyType.GUIDEBOT",
                  "BarrelBlast.HasRobotDeathFireball",
                  "playSound: false",
                  "DebrisType.INSTANT_DISAPPEAR",
                  "[D3BotDeath]"]:
        check("D3BotDeath wiring %s" % token, token in src)
    check("props untouched: no Destroyable patch in D3BotDeath",
          "typeof(Destroyable)" not in src)
    death = open(os.path.join(WT, r"GameMod\D3DeathExplosion.cs"),
                 errors="replace").read()
    check("fireball ~1s: 14 frames x 0.07s, quad 1.6x",
          "kFrameTimeS = 0.07f" in death
          and '"aa", 14' in death
          and "kQuadOverDiameter = 1.6f" in death
          and "bool playSound = true" in death)

    # Harness staged vs bad control.
    d = tempfile.mkdtemp(prefix="slice1_harness_")
    try:
        exe = os.path.join(d, "harness.exe")
        r = subprocess.run(
            [CSC, "/nologo", "/out:" + exe,
             os.path.join(
                 WT, r"tools\verify_dec26_enginefix_slice1_harness.cs")],
            capture_output=True, text=True, errors="replace")
        check("harness compiles", r.returncode == 0,
              (r.stdout + r.stderr)[:200])
        rc, out = run_harness(exe, STAGED)
        bad = harness_fails(out)
        check("staged doors+particles truth tables", not bad,
              "; ".join(bad[:4]))
        rc2, out2 = run_harness(exe, LIVE)
        bad2 = harness_fails(out2)
        check("bad control live FAILS both halves",
              len(bad2) >= 4, "fails=%d %s" % (len(bad2), bad2[:4]))
    finally:
        shutil.rmtree(d, ignore_errors=True)

    print("CHECKS %d FAILS %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("FAILED:", FAILS); return 1
    return 0
if __name__ == "__main__":
    sys.exit(main())
