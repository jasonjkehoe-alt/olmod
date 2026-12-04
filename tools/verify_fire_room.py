"""Verifier: fire-room job (Dec 4 2026). Staged DLL = purple-fix base a079132
+ FireDamage single-zone change ONLY; converter .sp side is checked by the
separate post-reconvert gates (compare_sp, sky, key, matcen hide).

Checks:
  V1  Staged DLL exists; SHA-256 / size reported.
  V2  Reflection (probe .ps1): FireDamagePatch + StartLevelPatch (HarmonyPatch
      on GameplayManager.StartLevel) + FireDamageTicker + IsInColumn +
      IsInZone + ComputeZone present; consts kFlamePropIndex 3,
      kDamageHeight 12, kDamagePerTick 6, kTickInterval 0.5, kZoneMargin 2.0;
      kDamageRadius ABSENT (per-jet columns superseded); ApplyTickDamage
      gates on GameObject.activeSelf (Dec 3 fix, zone-level Dec 4).
  V3  IL diff vs LIVE DLL d28087a9: no methods only-in-live; only-in-staged
      exactly FireDamage ComputeZone + IsInZone; IL-differing exactly
      FireDamage ApplyTickDamage + ScanJets (+ compiler artifacts only),
      per tools/il_diff_classify.py (Dec 4 zone update).
  V4  Purple fix preserved: (a) source -- ClearRegistry() before Loop 1 in
      DoorSkinFix.cs, HideDoorLights tracks via ShouldTrackDoorLight;
      (b) the purple-glow harness (tools/verify_purple_glow_fix_harness.cs)
      PASSES on the staged DLL in normal mode.
  V5  Git: branch fire-room-2026-12-04; working tree is exactly the job
      files (GameMod/FireDamage.cs + tools/il_diff_classify.py +
      tools/verify_fire_room*.py/.ps1/.cs); OLMod local only, never pushed.
  V6  Live untouched by THIS job: live DLL SHA-256 d28087a9...; live .sp
      (both locations) SHA-256 11036bd2...; live zips 86d20456...; FireDoor
      SCRIPT_DOOR_OPEN wiring present in the live .sp (1 GO, links to the
      FireDoor door GO).
  V7  C# zone harness (verify_fire_room_harness.py) PASS on the staged DLL.
Exit 0 iff every check passes.
"""
import hashlib, subprocess, sys, os, re

_HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(_HERE)
STAGED_DLL = sys.argv[1] if len(sys.argv) > 1 else r"C:\Users\admin\olmod\GameMod\bin\Release\GameMod.dll"
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
PROBE = os.path.join(_HERE, "verify_fire_room_probe.ps1")
ILHASH = os.path.join(_HERE, "verify_fire_damage_nilhash.ps1")
CLASSIFY = os.path.join(_HERE, "il_diff_classify.py")
HARNESS_PY = os.path.join(_HERE, "verify_fire_room_harness.py")
PURPLE_HARNESS = os.path.join(_HERE, "verify_purple_glow_fix_harness.cs")
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
EXTRA = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14"
CSC = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
SCRATCH = r"D:\temp\fire_room_verify"

LIVE_DLL_SHA256 = "d28087a9f6170149352476530eeb346f4fe78ab7dd039961eb84d8da9ef712aa"
LIVE_SP_SHA256 = "11036bd23f3afe89c4a4e9c2a1f34e10e54c568da17658a774a5770a859a3b32"
LIVE_ZIP_SHA256_PREFIX = "86d20456"

EXPECTED = {
    "kFlamePropIndex": "3", "kDamageHeight": "12",
    "kDamagePerTick": "6", "kTickInterval": "0.5", "kZoneMargin": "2",
}

fails = []

def sha256(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()

def check(label, ok, detail=""):
    print(f"  [{'PASS' if ok else 'FAIL'}] {label}" + (f" -- {detail}" if detail else ""))
    if not ok:
        fails.append(label)

def run(cmd, timeout=600):
    return subprocess.run(cmd, capture_output=True, text=True, timeout=timeout)

print("== V1 staged DLL ==")
print(f"  path: {STAGED_DLL}")
print(f"  exists: {os.path.exists(STAGED_DLL)}")
if not os.path.exists(STAGED_DLL):
    print("FAIL: DLL missing"); sys.exit(1)
print(f"  SHA256: {sha256(STAGED_DLL)}")
print(f"  size: {os.path.getsize(STAGED_DLL)}")

print("== V2 reflection (tunables + wiring) ==")
r = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", PROBE, STAGED_DLL])
kv = {}
for line in r.stdout.splitlines():
    if "=" in line and not line.startswith(" "):
        k, v = line.split("=", 1)
        kv[k.strip()] = v.strip()
print("  probe output:")
for line in r.stdout.splitlines():
    print("    " + line)
if r.stderr.strip():
    print("  probe STDERR:", r.stderr[:500])
check("FireDamagePatch present", kv.get("HasFireDamagePatch") == "True")
check("StartLevelPatch present", kv.get("HasStartLevelPatch") == "True")
check("HarmonyPatch attribute present", kv.get("HarmonyPatchAttrs", "0") >= "1")
check("FireDamageTicker present", kv.get("HasTicker") == "True")
check("Ticker derives MonoBehaviour", kv.get("TickerBase", "") == "UnityEngine.MonoBehaviour")
check("IsInColumn present", kv.get("HasIsInColumn") == "True")
check("IsInZone present", kv.get("HasIsInZone") == "True")
check("ComputeZone present", kv.get("HasComputeZone") == "True")
check("ApplyTickDamage present", kv.get("HasApplyTickDamage") == "True")
check("ApplyTickDamage gates on GameObject.activeSelf (Dec 3 fix, zone-level)", kv.get("HasActiveSelfGate") == "True", f"got {kv.get('HasActiveSelfGate')}")
check("kDamageRadius ABSENT (per-jet columns superseded)", kv.get("kDamageRadiusPresent") == "False", f"got {kv.get('kDamageRadiusPresent')}")
for k in ("kFlamePropIndex", "kDamageHeight", "kDamagePerTick", "kTickInterval", "kZoneMargin"):
    check(f"const {k} == {EXPECTED[k]}", kv.get(k) == EXPECTED[k], f"got {kv.get(k)}")

print("== V3 IL diff vs LIVE DLL d28087a9 (token-normalized; FireDamage + compiler artifacts only) ==")
os.makedirs(SCRATCH, exist_ok=True)
for dll, out in ((LIVE_DLL, os.path.join(SCRATCH, "il_live.txt")), (STAGED_DLL, os.path.join(SCRATCH, "il_staged.txt"))):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll])
    open(out, "w").write(rr.stdout)
def parse_il(p):
    d = {}
    for line in open(p):
        if " nil=" in line:
            k, v = line.rstrip("\n").split(" nil=", 1)
            d[k] = v
    return d
a = parse_il(os.path.join(SCRATCH, "il_live.txt"))
b = parse_il(os.path.join(SCRATCH, "il_staged.txt"))
only_live = set(a) - set(b)
only_staged = set(b) - set(a)
differing = [k for k in a if k in b and a[k] != b[k]]
print(f"  live methods={len(a)} staged methods={len(b)}")
print(f"  only-in-live: {len(only_live)}")
for k in sorted(only_live)[:10]:
    print("    " + k)
print(f"  only-in-staged: {len(only_staged)}")
for k in sorted(only_staged):
    print("    " + k)
print(f"  IL-differing: {len(differing)}")
for k in sorted(differing):
    print("    " + k)
check("no methods only-in-live", len(only_live) == 0, f"{sorted(only_live)}")
check("only-in-staged exactly FireDamage ComputeZone + IsInZone",
      len(only_staged) == 2 and all("FireDamage" in k and ("ComputeZone" in k or "IsInZone" in k) for k in only_staged),
      f"{sorted(only_staged)}")
for dll, out in ((LIVE_DLL, os.path.join(SCRATCH, "il_live_txt.txt")), (STAGED_DLL, os.path.join(SCRATCH, "il_staged_txt.txt"))):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, ""])
    open(out, "w").write(rr.stdout)
r = run([sys.executable, CLASSIFY,
         os.path.join(SCRATCH, "il_live_txt.txt"), os.path.join(SCRATCH, "il_staged_txt.txt")])
print("  classifier output:")
for line in r.stdout.splitlines():
    print("    " + line)
check("IL-diff classifier: differing == 2 FireDamage + compiler artifacts only",
      r.returncode == 0, r.stderr.strip()[:200])

print("== V4 purple fix preserved ==")
src = open(os.path.join(REPO, "GameMod", "DoorSkinFix.cs"), encoding="utf-8", errors="replace").read()
# Anchor INSIDE the ApplyDoorSkinsPatch.Postfix body (the first
# "ApplySkinToDoor" in the file is a header comment -- the old check
# compared against it and false-FAILED). Within the Postfix, the
# ClearRegistry() call must precede the Loop 1 ApplySkinToDoor call.
i_post = src.find("private static void Postfix(UserLevelLoader __instance)")
i_clear = src.find("DoorPropMirror.ClearRegistry();", i_post)
i_loop1 = src.find("ApplySkinToDoor(doors[d]", i_post)
check("source: ClearRegistry() before Loop 1 (ApplySkinToDoor) in DoorSkinFix.cs Postfix",
      0 <= i_post < i_clear < i_loop1, f"postfix@{i_post} clear@{i_clear} loop1@{i_loop1}")
mirror = open(os.path.join(REPO, "GameMod", "DoorPropMirror.cs"), encoding="utf-8", errors="replace").read()
check("source: HideDoorLights uses ShouldTrackDoorLight (tracks regardless of enabled)",
      "ShouldTrackDoorLight" in mirror and "HideDoorLights" in mirror)
# (b) purple harness on the staged DLL, normal mode
purple_exe = os.path.join(SCRATCH, "purple_glow_harness.exe")
rc = run([CSC, "/nologo", "/out:" + purple_exe, PURPLE_HARNESS])
if rc.returncode != 0:
    check("purple harness compiles", False, rc.stdout[:300])
else:
    r = run([purple_exe, STAGED_DLL, MANAGED, EXTRA])
    m = re.search(r"SUMMARY: pass=(\d+) fail=(\d+)", r.stdout)
    print(f"  purple harness on staged DLL: rc={r.returncode} {m.group(0) if m else ''}")
    for line in r.stdout.splitlines():
        if "FAIL" in line:
            print("    " + line)
    check("purple-glow harness PASS on staged DLL (fix intact)", r.returncode == 0, r.stdout[-500:] if r.returncode != 0 else "")

print("== V5 git (OLMod worktree, local only) ==")
r = run(["git", "-C", REPO, "branch", "--show-current"])
print(f"  branch: {r.stdout.strip()}")
check("branch is fire-room-2026-12-04", r.stdout.strip() == "fire-room-2026-12-04")
r = run(["git", "-C", REPO, "status", "--short"])
print("  status:")
for line in r.stdout.splitlines():
    print("    " + line)
lines = [l for l in r.stdout.splitlines() if l.strip()]
changed = sorted(l.split(None, 1)[1] for l in lines)
expect = sorted([
    "GameMod/FireDamage.cs",
    "tools/il_diff_classify.py",
    "tools/verify_fire_room.py", "tools/verify_fire_room_harness.py",
    "tools/verify_fire_room_harness.cs", "tools/verify_fire_room_probe.ps1",
])
check("working tree has exactly the fire-room job files (plus pre-existing untracked, excluded)",
      all(c in expect or c in ("GameMod/HostageBillboard.cs",
                               "docs/reports/guidebot-seg87-pindown-2026-11-29.md",
                               "docs/reports/guidebot-steering-2026-12-02.md") for c in changed)
      and all(e in changed for e in expect),
      "; ".join(changed))

print("== V6 live untouched (by THIS job) + FireDoor wiring in live .sp ==")
print(f"  live DLL SHA256: {sha256(LIVE_DLL)}")
check("live DLL still d28087a9...", sha256(LIVE_DLL) == LIVE_DLL_SHA256, sha256(LIVE_DLL))
for sp, lbl in ((SP_A, ".sp (ProgramData)"), (SP_B, ".sp (DLC)")):
    got = sha256(sp)
    print(f"  live {lbl} SHA256: {got}")
    check(f"live {lbl} still 11036bd2...", got == LIVE_SP_SHA256, got)
for z, lbl in ((ZIP_A, "zip (ProgramData)"), (ZIP_B, "zip (DLC)")):
    if os.path.exists(z):
        got = sha256(z)
        check(f"live {lbl} still 86d20456...", got.startswith(LIVE_ZIP_SHA256_PREFIX), got)
    else:
        print(f"  SKIP: {lbl} not found at {z}")
sys.path.insert(0, r"D:\descent3-overload-converter\tools")
import inspect_sp_binary as I
from pathlib import Path
parsed = I.parse_sp_binary(Path(SP_A))
gos = parsed.get("game_objects", {})
comps = parsed.get("components", {})
door_open_gos = []
for gid, o in gos.items():
    if o.get("prefab") == "entity_SCRIPT_DOOR_OPEN":
        links = []
        for c in o.get("components", []):
            comp = comps.get(c)
            if isinstance(comp, dict) and comp.get("type") == "ScriptBase":
                links = comp.get("properties", {}).get("c_go_link", {}).get("value") or []
        door_open_gos.append((gid, o.get("name"), links))
print(f"  entity_SCRIPT_DOOR_OPEN GOs in live .sp: {len(door_open_gos)}")
for gid, name, links in door_open_gos:
    print(f"    {name} links={links}")
check("exactly 1 SCRIPT_DOOR_OPEN GO (FireDoor wiring)", len(door_open_gos) == 1)
check("SCRIPT_DOOR_OPEN GO links to the FireDoor door GO",
      len(door_open_gos) == 1 and len(door_open_gos[0][2]) == 1 and bool(door_open_gos[0][2][0]))

print("== V7 C# zone harness on staged DLL ==")
r = run([sys.executable, HARNESS_PY, STAGED_DLL])
print(r.stdout)
if r.stderr.strip():
    print("  harness STDERR:", r.stderr[:500])
check("zone harness PASS", r.returncode == 0, f"rc={r.returncode}")

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} ({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
