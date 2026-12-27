#!/usr/bin/env python3
"""Dec 26 2026 shoot-to-open doors verifier (one script).

D3 truth (independent, read from source on disk): GenericDoor
EVT_COLLIDE opens any openable door for any collider except
clutter (scripts/generic.cpp), weapon-door collision enabled
(physics/Collide.cpp), DoorwayOpenable resolves weapon ->
parent keys (Descent3/doorway.cpp); DF_LOCKED refuses,
DF_BLASTABLE is the separate destroy route (door.h).
Ours: native stock doors already shoot-open (layer 12);
custom prop/circular slabs were proximity-only. Census from
live sidecars (independent of the code): placed/doors/circ/
prop per level. Harness drives the pure decision in the
staged DLL; bad control live 2E7239C8 must FAIL (no method).
Second-level cases: L13 prop x62, L2 circular TransferDoor.
ASCII only."""
import hashlib, json, os, shutil, subprocess, sys, tempfile
FAILS = []; CHECKS = [0]
def check(name, ok, detail=""):
    CHECKS[0] += 1
    print("  %-66s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok: FAILS.append(name)
def sha(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""): h.update(c)
    return h.hexdigest().upper()
LIVE = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
STAGED = r"C:\dec26-shootdoors-staged\GameMod.dll"
WT = r"C:\dec26-shootdoors-olmod-wt"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
DLC = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"
D3SRC = r"D:\DesLevelObj-master\source_libraries\piccuengine"
LOG = r"D:\OverloadLogArchive\logs\output_log_20261226_174331_19c25e13.txt"

def run_harness(exe, dll):
    d = tempfile.mkdtemp(prefix="shootdoors_dll_")
    dst = os.path.join(d, "GameMod.dll"); shutil.copyfile(dll, dst)
    harm = os.path.join(os.path.dirname(LIVE), "0Harmony.dll")
    if os.path.exists(harm): shutil.copyfile(harm, os.path.join(d, "0Harmony.dll"))
    for n in os.listdir(MANAGED):
        if n.endswith(".dll") and (n.startswith("UnityEngine")
                or n.startswith("Assembly-CSharp")
                or n in ("DotNetZip.dll", "Newtonsoft.Json.dll",
                         "Rewired_Core.dll")):
            shutil.copyfile(os.path.join(MANAGED, n), os.path.join(d, n))
    r = subprocess.run([exe, dst], capture_output=True, text=True,
                       errors="replace", timeout=300)
    return r.returncode, r.stdout + r.stderr

def expected(layer, locked, gb):
    if locked: return False
    if layer == 21: return gb
    return layer in (9, 11, 12, 13, 15)

def harness_fails(out):
    bad = []
    if "receiver=True" not in out: bad.append("receiver type")
    if "decision=True" not in out: bad.append("decision method")
    if "tryCollideOpen=True" not in out: bad.append("TryCollideOpen")
    seen = 0
    for line in out.splitlines():
        if line.startswith("CASE "):
            seen += 1
            kv = dict(p.split("=", 1) for p in line.split()[1:])
            want = expected(int(kv["layer"]),
                            kv["locked"] == "True",
                            kv["gb"] == "True")
            if (kv["open"] == "True") != want:
                bad.append(line)
    if seen != 48: bad.append("cases=%d!=48" % seen)
    return bad

def main():
    print("live  ", sha(LIVE)); print("staged", sha(STAGED),
          os.path.getsize(STAGED))
    check("live is 2E7239C8 bad control",
          sha(LIVE).startswith("2E7239C8"))
    check("staged differs from live", sha(STAGED) != sha(LIVE))

    # D3 source truth, read independently.
    gen = open(os.path.join(D3SRC, r"scripts\generic.cpp"),
               errors="replace").read()
    check("D3 GenericDoor EVT_COLLIDE + clutter exclusion",
          "GenericDoor::CallEvent" in gen
          and "OBJ_CLUTTER" in gen
          and "MSAFE_DOOR_ACTIVATE" in gen)
    col = open(os.path.join(D3SRC, r"physics\Collide.cpp"),
               errors="replace").read()
    check("D3 weapon-door collision enabled + EVT_COLLIDE dispatch",
          "OBJ_DOOR,\t\t\tOBJ_WEAPON" in col
          and "ENABLE_COLLISION_SPHERE_POLY( OBJ_WEAPON, OBJ_DOOR )" in col
          and "Osiris_CallEvent(A,EVT_COLLIDE" in col)
    dw = open(os.path.join(D3SRC, r"Descent3\doorway.cpp"),
              errors="replace").read()
    check("D3 DoorwayOpenable weapon->parent keys, locked refuses",
          "opener->type == OBJ_WEAPON" in dw
          and "ObjGetUltimateParent" in dw
          and "DF_LOCKED" in dw)
    dh = open(os.path.join(D3SRC, r"Descent3\door.h"),
              errors="replace").read()
    check("D3 door flags blastable/seethrough only",
          "DF_BLASTABLE" in dh and "DF_SEETHROUGH" in dh)

    # Census from live sidecars.
    tot = dict(placed=0, doors=0, circ=0, pits=0, prop=0)
    per = {}
    bad_script = []
    for lvl in range(1, 16):
        j = json.load(open(os.path.join(
            DLC, "d3_sp_level%02d-sidecar.json" % lvl),
            encoding="utf-8"))
        placed = [o for o in j["objects"] if o.get("otype") == 17]
        per[lvl] = (len(placed), len(j["doors"]),
                    len(j["circular_doors"]), len(j["pits"]),
                    len(j["prop_doors"]))
        tot["placed"] += len(placed); tot["doors"] += len(j["doors"])
        tot["circ"] += len(j["circular_doors"])
        tot["pits"] += len(j["pits"]); tot["prop"] += len(j["prop_doors"])
        for rec in j["prop_doors"] + j["circular_doors"]:
            snd = rec.get("sounds") or {}
            if (snd.get("script_name") or "").lower() != "generic.dll" \
               or snd.get("blastable"):
                bad_script.append((lvl, rec.get("d3_type")))
    print("  census", tot, "L5", per[5], "L13", per[13], "L2", per[2])
    check("census placed358 doors251 circ2 pits3 prop93",
          tot == dict(placed=358, doors=251, circ=2, pits=3, prop=93),
          str(tot))
    check("L5 placed29 doors21 prop8 (Big Door x7 + ExitDoor)",
          per[5] == (29, 21, 0, 0, 8), str(per[5]))
    check("second level L13 prop62 + L2 circ1",
          per[13][4] == 62 and per[2][2] == 1,
          "L13=%s L2=%s" % (per[13], per[2]))
    check("all prop/circ generic.dll non-blastable",
          not bad_script, str(bad_script[:4]))

    # L5 log anchor.
    log = open(LOG, errors="replace").read()
    check("L5 log prop doors built 8 + trichord active",
          "prop doors built 8" in log
          and "[D3Trichord] D3 trichord stacking active on "
              "d3_sp_level05" in log)
    check("L5 log no swallowed-damage / collide-open (touch only)",
          "Swallowed damage" not in log
          and "Collide-open" not in log)

    # Source wiring in staged worktree.
    src = open(os.path.join(WT, r"GameMod\CircularDoor.cs"),
               errors="replace").read()
    check("receiver attached InitCommon + InitPropDoor",
          src.count("AttachHitReceiver(m_parts[i]") == 1
          and src.count("AttachHitReceiver(fill, this)") == 1)
    check("receiver forwards collision+trigger, locked refuses",
          "OnCollisionEnter" in src and "OnTriggerEnter" in src
          and "CollideOpenDecision" in src)
    check("damage route opens then swallows",
          "TryCollideOpen(" in src
          and "Swallowed damage on circular-door marker" in src)

    # Harness: staged vs bad control live.
    d = tempfile.mkdtemp(prefix="shootdoors_harness_")
    exe = os.path.join(d, "harness.exe")
    r = subprocess.run([CSC, "/nologo", "/out:" + exe,
                        os.path.join(WT, r"tools\verify_dec26_shootdoors_harness.cs")],
                       capture_output=True, text=True, errors="replace")
    check("harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[:200])
    rc, out = run_harness(exe, STAGED)
    bad = harness_fails(out)
    check("staged decision truth table 48 cases", not bad,
          "; ".join(bad[:4]))
    rc2, out2 = run_harness(exe, LIVE)
    bad2 = harness_fails(out2)
    check("bad control live FAILS (touch-only, no receiver)",
          len(bad2) >= 3, "fails=%d %s" % (len(bad2), bad2[:3]))

    print("CHECKS %d FAILS %d" % (CHECKS[0], len(FAILS)))
    if FAILS:
        print("FAILED:", FAILS); return 1
    return 0
if __name__ == "__main__":
    sys.exit(main())
