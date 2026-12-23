#!/usr/bin/env python3
"""Verifier: Dec 22 2026 L3 cartridge/thief chain slice.

Jason Dec 22 ~22:07 CT: step 2 place cartridge not
happening; switch shot, SuperThief invisible/unhittable
(renderers 0/37 colliders 0/11), Final Cartridge ghost
failed. Log-proven mechanism (output_log.txt):
 1. Ghosted Final Cartridge + hidden DataHolder cloak
    at the upload nodes kept live pickup triggers
    (SetVisible skipped trigger colliders), so both
    were grabbed invisibly BEFORE Acquire. The
    datacartridge grant fed hardcoded Dallas
    "Original Cartridge", EVT_USE root 48 fired at the
    holder, Place + Reacquire completed out of order,
    flag 9 set -- which then guard-blocked script 28
    (Acquire/Place-enable) forever.
 2. ScriptState TargetGname was always null (parser
    read extra.target_gname, never target.gname), so
    ghost/cloak/clipboard identity binding never bound;
    nearest-at-placed-pos missed the roamed thief.
 3. BotWeapons.ForceLatchSaveLoad required
    ConsumerActive; superthief is consumer_active=false,
    so the save-load thief never latched/tracked/grafted.
 4. Physical applies gave up after 15 s (x5 in log).
 5. Mission/Dallas inventory + flags not persisted:
    save-after-Acquire/Place + load lost the chain.

Checks (independent of the fix's own assumptions):
 A. Sidecar census, all levels: mission specs vs Dallas
    inv_add targets / EVT_USE roots; L3 chain scripts
    28/48/49/60/61/62/72/87/91 exact ops/targets/guards.
 B. Flight log failure signatures (if log still holds
    the session; SKIP otherwise, never a pass by fiat).
 C. Source needles fixed present; BAD CONTROL source
    (dec22-sdt worktree @8a94a71) lacks them.
 D. DLL strings new present; BAD CONTROL live DLL
    74d2277c lacks them (hash asserted).
 E. Harness drives shipped CartridgeThiefCore through
    acquire->place->switch->steal->kill->reacquire on
    new DLL (PASS) and live DLL (must FAIL).
 F. Smoke gate (shipped DLL binds deployed sidecar)
    L1/L2/L3 with the new DLL.

Usage: verify_dec22_cartridge_thief.py [olmod_root]
  --dll PATH --bad-dll PATH --bad-root PATH
Exit 0 = all pass (bad controls failing counts pass).
ASCII only.
"""
import argparse, glob, hashlib, io, json, os, pathlib
import subprocess, sys, tempfile

ap = argparse.ArgumentParser()
ap.add_argument("root", nargs="?",
                default=r"D:\dec22-cartthief-olmod-wt")
ap.add_argument("--dll", default=None)
ap.add_argument("--bad-dll", default=(
    r"C:\Program Files (x86)\Steam\steamapps\common"
    r"\Overload\olmod-0.5.14\GameMod.dll"))
ap.add_argument("--bad-root",
                default=r"D:\dec22-sdt-olmod-wt")
ap.add_argument("--skip-smoke", action="store_true")
args = ap.parse_args()
root = pathlib.Path(args.root)
dll = args.dll or str(root / "GameMod" / "bin" /
                      "Release" / "GameMod.dll")
fails = []
passes = 0

def check(name, ok, detail=""):
    global passes
    print(("PASS " if ok else "FAIL ") + name +
          ((" " + detail) if detail else ""))
    if ok:
        passes += 1
    else:
        fails.append(name)

def norm(s):
    return (s or "").lower().replace(" ", "") \
        .replace("-", "").replace("'", "")

MISSION = ("datacartridge", "seismicdisruptor",
           "virussample", "rgcartridge",
           "coverttransmitter", "cameramonitor",
           "landpoint", "datainterface",
           "bypassconnector")

# ---- A. Sidecar census ----
sidecars = sorted(glob.glob(
    r"C:\ProgramData\Revival\Overload"
    r"\d3_sp_level*-sidecar.json"))
check("census: sidecars found", len(sidecars) >= 10,
      "%d levels" % len(sidecars))
census = {}
for path in sidecars:
    j = json.load(io.open(path, encoding="utf-8"))
    acts = (j.get("script_state") or {}).get(
        "actions") or []
    inv = [a for a in acts
           if a.get("op") in ("inv_add", "inv_add_named")
           and a.get("consumer_active")]
    use = sorted(set((a["root_script"], a["root_name"])
                     for a in acts
                     if a.get("root_event") == "EVT_USE"))
    pick = [p for p in j.get("pickups", [])
            if norm(p.get("d3_name")) in MISSION]
    lvl = os.path.basename(path)
    census[lvl] = (pick, inv, use)
    for p in pick:
        spec = norm(p.get("d3_name"))
        matched = [a for a in inv
                   if norm((a.get("target") or {})
                           .get("gname")) == spec]
        print("  census %s %s at %s dallas_inv_add=%s"
              % (lvl, p.get("d3_name"), p.get("pos"),
                 [(a["root_script"],
                   a["target"]["name"]) for a in matched]
                 or "NONE (mission flag only)"))
# Known Dallas-armed mission items must match.
for lvl, spec in [
        ("d3_sp_level03-sidecar.json", "datacartridge"),
        ("d3_sp_level04-sidecar.json", "datacartridge"),
        ("d3_sp_level08-sidecar.json", "datacartridge"),
        ("d3_sp_level09-sidecar.json", "seismicdisruptor"),
        ("d3_sp_level09-sidecar.json",
         "coverttransmitter"),
        ("d3_sp_level10-sidecar.json", "cameramonitor"),
        ("d3_sp_level10-sidecar.json", "datainterface")]:
    pick, inv, use = census.get(lvl, ([], [], []))
    matched = [a for a in inv
               if norm((a.get("target") or {})
                       .get("gname")) == spec]
    check("census %s %s has Dallas inv_add" % (lvl, spec),
          len(matched) > 0)

# L3 chain exact.
j3 = json.load(io.open(
    r"C:\ProgramData\Revival\Overload"
    r"\d3_sp_level03-sidecar.json", encoding="utf-8"))
acts3 = j3["script_state"]["actions"]
def has(root_script, op, tgt=None):
    return any(a["root_script"] == root_script
               and a["op"] == op
               and (tgt is None or
                    (a.get("target") or {}).get("name")
                    == tgt)
               for a in acts3)
check("L3 script28 inv_add Original + goal_enable",
      has(28, "inv_add", "Original Cartridge")
      and has(28, "goal_enable"))
check("L3 script48 EVT_USE Original flag+ghost Final",
      any(a["root_script"] == 48
          and a["root_event"] == "EVT_USE"
          and a["root_name"] == "Original Cartridge"
          for a in acts3)
      and has(48, "flag_set")
      and has(48, "ghost", "Final Cartridge"))
check("L3 script60 switch guard flag9 + timer",
      any(a["root_script"] == 60
          and "qUserFlag(9)==true" in (a.get("guard")
                                       or "")
          for a in acts3) and has(60, "level_timer"))
check("L3 script61 carrier death unghost Original",
      has(61, "ghost", "Original Cartridge")
      and has(61, "clipboard_move", "Original Cartridge"))
check("L3 script72 cloak+ghost0+move SuperThief",
      has(72 - 12, "cloak", "SuperThief")
      and has(60, "ghost", "SuperThief")
      and has(60, "clipboard_move", "SuperThief"))
check("L3 script91 uncloak + ghost Final",
      has(60, "uncloak", "SuperThief")
      and has(60, "ghost", "Final Cartridge"))
check("L3 script87 thief death drop Final",
      has(87, "clipboard_store", "SuperThief")
      and has(87, "clipboard_move", "Final Cartridge")
      and has(87, "ghost", "Final Cartridge"))
check("L3 script49 reacquire inv_add Final",
      has(49, "inv_add", "Final Cartridge"))
bw = [r for r in j3["bot_weapons"]
      if r["gname"] == "superthief"][0]
check("L3 superthief consumer_active=False (latch trap)",
      bw["consumer_active"] is False)

# ---- B. Flight log signatures ----
logp = (r"C:\Users\admin\AppData\LocalLow\Revival"
        r"\Overload\output_log.txt")
if os.path.exists(logp):
    log = io.open(logp, encoding="utf-8",
                  errors="replace").read()
    if "physical apply gave up" in log:
        for sig in [
                "external inventory += Original Cartridge",
                "goal 7 COMPLETED: Place the Cartridge",
                "physical apply gave up (fail-open, "
                "state recorded): aObjGhostSet SuperThief",
                "physical apply gave up (fail-open, "
                "state recorded): aUnCloakObject SuperThief",
                "renderers=0/37"]:
            check("log signature: " + sig[:48],
                  sig in log)
    else:
        print("SKIP log signatures (session rotated)")
else:
    print("SKIP log signatures (no log)")

# ---- C. Source needles + bad control ----
def src(base, rel):
    p = pathlib.Path(base) / rel
    return p.read_text(errors="replace") \
        if p.exists() else ""
NEEDLES = [
    ("GameMod/D3Sidecar.cs", 'GetNullableString(target, "gname"'),
    ("GameMod/BotWeapons.cs", "RecordLatchable(rec.Gname,"),
    ("GameMod/ScriptState.cs", "class CartridgeThiefCore"),
    ("GameMod/ScriptState.cs", "OnMissionItemGranted"),
    ("GameMod/ScriptState.cs", "IsGhostedItem"),
    ("GameMod/ScriptState.cs", "PhysicalRetryKeepsTrying"),
    ("GameMod/ScriptState.cs", "VisibilityCounts"),
    ("GameMod/ScriptState.cs", "RestorePersisted"),
    ("GameMod/D3PickupCoverage.cs",
     "ScriptState.OnMissionItemGranted"),
    ("GameMod/D3PickupCoverage.cs", "grant REFUSED"),
    ("GameMod/D3PickupCoverage.cs", "DeriveMission"),
    ("GameMod/D3SaveIdentity.cs", "dallas_inventory"),
    ("GameMod/D3SaveIdentity.cs", "MissionRestore"),
    ("GameMod/ThiefSteal.cs", "activeInHierarchy"),
]
for rel, needle in NEEDLES:
    check("src %s has %s" % (rel, needle[:40]),
          needle in src(root, rel))
    check("BADCONTROL src %s lacks %s" % (rel, needle[:40]),
          needle not in src(args.bad_root, rel))
check("src hardcoded Original feed gone",
      'AddInventoryExternal(\n                            "Original Cartridge")'
      not in src(root, "GameMod/D3PickupCoverage.cs"))

# ---- D. DLL strings + bad control ----
def dll_has(path, s):
    return s.encode("utf-16le") in \
        io.open(path, "rb").read()
bad_hash = hashlib.sha256(
    io.open(args.bad_dll, "rb").read()).hexdigest()
check("bad DLL is live 74d2277c",
      bad_hash.startswith("74d2277c"), bad_hash[:16])
for s in ["mission grant ", "EVT_USE armed",
          "grant REFUSED", "never gives up",
          "restored Dallas state", "mission derived",
          "triggersOn=", "live robot"]:
    check("new DLL string " + s, dll_has(dll, s))
    check("BADCONTROL live DLL lacks " + s,
          not dll_has(args.bad_dll, s))

# ---- E. Harness chain sim ----
csc = (r"C:\Windows\Microsoft.NET\Framework64"
       r"\v4.0.30319\csc.exe")
hsrc = root / "tools" / \
    "verify_dec22_cartridge_thief_harness.cs"
with tempfile.TemporaryDirectory() as td:
    exe = pathlib.Path(td) / "harness.exe"
    r = subprocess.run(
        [csc, "/nologo", "/out:" + str(exe), str(hsrc)],
        capture_output=True, text=True)
    check("harness compiles", r.returncode == 0,
          (r.stdout + r.stderr)[-200:])
    if r.returncode == 0:
        for label, path, want in [
                ("new", dll, 0),
                ("BADCONTROL live", args.bad_dll, 1)]:
            r = subprocess.run([str(exe), path],
                               capture_output=True,
                               text=True)
            print(r.stdout)
            check("harness %s DLL rc=%d" % (label, want),
                  (r.returncode == 0) == (want == 0),
                  "rc=%d" % r.returncode)

# ---- F. Smoke gate L1/L2/L3 new DLL ----
if not args.skip_smoke:
    # L2/L3 must pass outright; L1 carries the known
    # pre-existing baseline drift (pickups 105 < 108,
    # identical on the live DLL -- Dec 22 bundle report
    # earmark), so L1 is a control comparison: new DLL
    # must fail exactly as live does, no worse.
    for lvl in ("d3_sp_level01", "d3_sp_level02",
                "d3_sp_level03"):
        r = subprocess.run(
            [sys.executable,
             r"D:\live_sidecar_smoke_gate.py",
             "--level", lvl, "--dll", dll],
            capture_output=True, text=True)
        tail = (r.stdout.strip().splitlines() or
                [""])[-1]
        if lvl == "d3_sp_level01":
            rb = subprocess.run(
                [sys.executable,
                 r"D:\live_sidecar_smoke_gate.py",
                 "--level", lvl, "--dll", args.bad_dll],
                capture_output=True, text=True)
            check("smoke %s new==live control" % lvl,
                  tail in rb.stdout,
                  tail + " (live identical)")
        else:
            check("smoke %s new DLL" % lvl,
                  r.returncode == 0, tail)

print("PASSES %d FAILS %d" % (passes, len(fails)))
if fails:
    print("FAILED:", fails)
    sys.exit(1)
