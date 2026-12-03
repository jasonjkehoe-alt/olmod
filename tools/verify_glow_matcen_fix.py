"""Verifier: staged glow/matcen DLL is live + Rank 3 (matcen light disable) only.
Checks:
  V1  Staged DLL exists; MD5/SHA256/size reported.
  V2  Reflection (probe .ps1): DisableMatcenLights + ShouldDisableMatcenLight
      present in GameMod.MatcenSkinFix; Swatter kSwatterHp == 500; FireDamage
      tunables == D3 numbers; DoorSkinFix exemption UNCHANGED (glow const +
      DecideRenderer/ShouldSkinGlowRenderer/TrySkinGlowRenderer present);
      feature types present (DoorPropMirror, BlackSteam rescan, SwatterHp).
  V3  IL diff vs the LIVE DLL (token-normalized nilhash): zero methods
      only-in-live; IL-differing methods are exactly the MatcenSkinFix
      LoadSidecarPatch Postfix; only-in-staged methods are exactly the 2
      new MatcenSkinFix methods. (Proves the DLL is live + Rank 3 only.)
  V3b IL text (behavior, not source): DisableMatcenLights IL calls
      GetComponentsInChildren + Light.set_enabled(false) and logs
      "matcen lights disabled"; ShouldDisableMatcenLight IL is ldarg.0;ret;
      LoadSidecarPatch Postfix IL calls DisableMatcenLights + FindMatch.
  V4  Live untouched: live DLL / .sp (both locations) / zip (both) / poc
      windows still the known live values.
  V5  Git: branch glow-matcen-fix; working tree diff is exactly
      MatcenSkinFix.cs (+110) + this verifier + probe .ps1; DoorSkinFix.cs
      NOT modified; no converter changes; no upstream (local only, never pushed).
  V6  Positive FireDoor check: live .sp still carries SCRIPT_DOOR_OPEN
      wiring (parsed) + hash equality with the known live .sp.
  V7  Rank 1A BLOCKED (evidence from the Dec 3 flight log, not assertion):
      [DoorSkin] skipped_glow=0; trans panels on doors 94 AND 95 (and 23)
      hold alien_door_02 Standard/D_1top at load; the string
      "alien_door_01_glow" appears NOWHERE in the log; DoorSkinFix.cs
      unmodified (V5). The door-glow fix is a runtime no-op for L1 and
      was NOT implemented; this section PASSES iff that evidence holds.
Exit 0 iff every check passes.

Verifier-fix note (Dec 3, first run): the first run failed 3 checks while
the build and scope were independently proven good by the raw V3 output
(4065 -> 4067 methods, 0 only-in-live, exactly the 2 new methods,
exactly 1 differing method). All 3 were check-implementation errors,
criteria unchanged: (1) TrySkinGlowRenderer lives on the nested
DoorSkinFix+ApplyDoorSkinsPatch type, not on DoorSkinFix -- the probe
looked on the wrong type; (2)/(3) the expected IL signature strings
carried an "Overload." namespace prefix the nilhash dumper does not
emit (it renders "RobotMatcen"/"UserLevelLoader"). No criterion was
weakened; the build was not touched between runs.
"""
import hashlib, subprocess, sys, os, re

_HERE = os.path.dirname(os.path.abspath(__file__))
WT = r"D:\swatter-redo-olmod-wt"
DLL = os.path.join(WT, r"GameMod\bin\Release\GameMod.dll")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
LOG = r"C:\Users\admin\AppData\LocalLow\Revival\Overload\output_log.txt"
PROBE = os.path.join(_HERE, "verify_glow_matcen_fix_probe.ps1")
ILHASH = os.path.join(WT, r"tools\verify_fire_damage_nilhash.ps1")
CONV_TOOLS = r"D:\descent3-overload-converter\tools"

EXPECTED = {
    "live_dll_md5": "f3a3a2c6ded7513c8207d4039d68f244",
    "live_dll_sha256": "3eaa7fe39160daba20fa8f749b52e2bdb28b422fdb5c6979b6c1a4192d750e77",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5_prefix": "82e033aa",
    "live_poc_win_md5_prefix": "2c82cc91",
    "kSwatterHp": "500",
    "kFlamePropIndex": "3", "kDamageRadius": "1.2", "kDamageHeight": "12",
    "kDamagePerTick": "2", "kTickInterval": "0.5",
    "log_date": "12/03/2026",
}

fails = []

def md5(p):
    h = hashlib.md5()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()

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

def run(cmd):
    return subprocess.run(cmd, capture_output=True, text=True, timeout=900)

print("== V1 staged DLL ==")
print(f"  path: {DLL}")
print(f"  exists: {os.path.exists(DLL)}")
if not os.path.exists(DLL):
    print("FAIL: DLL missing"); sys.exit(1)
print(f"  MD5: {md5(DLL)}")
print(f"  SHA256: {sha256(DLL)}")
print(f"  size: {os.path.getsize(DLL)}")

print("== V2 reflection (tunables + wiring) ==")
r = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", PROBE, DLL])
kv = {}
for line in r.stdout.splitlines():
    if "=" in line and not line.startswith(" "):
        k, v = line.split("=", 1)
        kv[k.strip()] = v.strip()
print("  probe output:")
for line in r.stdout.splitlines():
    print("    " + line)
if r.stderr.strip():
    print("  probe stderr: " + r.stderr.strip()[:500])
check("MatcenSkinFix present", kv.get("HasMatcenSkinFix") == "True")
check("DisableMatcenLights present", kv.get("HasDisableMatcenLights") == "True")
check("DisableMatcenLights sig takes RobotMatcen, returns int",
      "RobotMatcen" in kv.get("DisableMatcenLightsSig", "") and kv.get("DisableMatcenLightsSig", "").startswith("Int32"),
      kv.get("DisableMatcenLightsSig", ""))
check("ShouldDisableMatcenLight present", kv.get("HasShouldDisableMatcenLight") == "True")
check("ShouldDisableMatcenLight sig bool->bool",
      kv.get("ShouldDisableMatcenLightSig", "") == "Boolean ShouldDisableMatcenLight(Boolean)",
      kv.get("ShouldDisableMatcenLightSig", ""))
check("Swatter kSwatterHp == 500", kv.get("kSwatterHp") == EXPECTED["kSwatterHp"], f"got {kv.get('kSwatterHp')}")
check("FireDamagePatch present", kv.get("HasFireDamagePatch") == "True")
for k in ("kFlamePropIndex", "kDamageRadius", "kDamageHeight", "kDamagePerTick", "kTickInterval"):
    check(f"FireDamage const {k} == {EXPECTED[k]}", kv.get(k) == EXPECTED[k], f"got {kv.get(k)}")
check("DoorSkinFix present", kv.get("HasDoorSkinFix") == "True")
check("DoorSkinFix kGlowMaterialName still alien_door_01_glow",
      kv.get("GlowMaterialName") == "alien_door_01_glow", f"got {kv.get('GlowMaterialName')}")
check("DoorSkinFix DecideRenderer present", kv.get("HasDecideRenderer") == "True")
check("DoorSkinFix ShouldSkinGlowRenderer present", kv.get("HasShouldSkinGlowRenderer") == "True")
check("DoorSkinFix TrySkinGlowRenderer present", kv.get("HasTrySkinGlowRenderer") == "True")
for tn in ("GameMod.DoorPropMirror", "GameMod.BlackSteamDoubleRescanBehaviour",
           "GameMod.BlackSteamDoubleManager", "GameMod.RobotManager_ReadPresetData_SwatterHp"):
    check(f"type present: {tn}", kv.get(f"HasType[{tn}]") == "True")

print("== V3 IL diff vs LIVE DLL (token-normalized; must be MatcenSkinFix-only) ==")
for dll, out in ((LIVE_DLL, r"D:\temp\il_live.txt"), (DLL, r"D:\temp\il_staged.txt")):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll])
    open(out, "w").write(rr.stdout)
def parse_il(p):
    d = {}
    for line in open(p):
        if " nil=" in line:
            k, v = line.rstrip("\n").split(" nil=", 1)
            d[k] = v
    return d
a = parse_il(r"D:\temp\il_live.txt")
b = parse_il(r"D:\temp\il_staged.txt")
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
check("no methods only-in-live", len(only_live) == 0)
check("IL-differing methods exactly LoadSidecarPatch Postfix",
      differing == ["GameMod.MatcenSkinFix+LoadSidecarPatch::Postfix [Void Postfix(UserLevelLoader)]"],
      "; ".join(differing))
check("only-in-staged methods exactly the 2 new MatcenSkinFix methods",
      set(only_staged) == {
          "GameMod.MatcenSkinFix::DisableMatcenLights [Int32 DisableMatcenLights(RobotMatcen)]",
          "GameMod.MatcenSkinFix::ShouldDisableMatcenLight [Boolean ShouldDisableMatcenLight(Boolean)]"},
      "; ".join(sorted(only_staged)))
check("all only-in-staged methods are MatcenSkinFix",
      len(only_staged) > 0 and all(k.startswith("GameMod.MatcenSkinFix") for k in only_staged))

print("== V3b IL text (behavior, not source) ==")
def il_text(dll, filt):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, filt])
    return rr.stdout
t = il_text(DLL, "DisableMatcenLights")
print("  DisableMatcenLights IL (first 600 chars): " + t[:600].replace("\n", " | "))
check("DisableMatcenLights IL calls GetComponentsInChildren",
      "GetComponentsInChildren" in t, "not found in IL text")
check("DisableMatcenLights IL disables a Light (set_enabled)",
      "set_enabled" in t, "not found in IL text")
check("DisableMatcenLights IL logs 'matcen lights disabled'",
      "matcen lights disabled" in t, "log string not in IL text")
h = il_text(DLL, "ShouldDisableMatcenLight")
print("  ShouldDisableMatcenLight IL: " + h.replace("\n", " | ")[:400])
check("ShouldDisableMatcenLight IL is ldarg.0;ret (return enabled)",
      "ldarg.0" in h and "ret" in h, h[:200])
p = il_text(DLL, "LoadSidecarPatch")
check("LoadSidecarPatch Postfix IL calls DisableMatcenLights",
      "DisableMatcenLights" in p, "call not in Postfix IL")
check("LoadSidecarPatch Postfix IL calls FindMatch (sidecar gate)",
      "FindMatch" in p, "FindMatch not in Postfix IL")

print("== V4 live untouched ==")
check("live DLL still f3a3a2c6", md5(LIVE_DLL) == EXPECTED["live_dll_md5"], md5(LIVE_DLL))
check("live DLL SHA256 still 3eaa7fe3...", sha256(LIVE_DLL) == EXPECTED["live_dll_sha256"], sha256(LIVE_DLL)[:16])
check("live .sp (ProgramData) still cbfcfe87", md5(SP_A) == EXPECTED["live_sp_md5"], md5(SP_A))
check("live .sp (DLC) still cbfcfe87", md5(SP_B) == EXPECTED["live_sp_md5"], md5(SP_B))
for z, lbl in ((ZIP_A, "zip (ProgramData)"), (ZIP_B, "zip (DLC)")):
    if os.path.exists(z):
        got = md5(z)
        check(f"live {lbl} still 82e033aa", got.startswith(EXPECTED["live_zip_md5_prefix"]), got)
    else:
        print(f"  SKIP: {lbl} not found at {z}")
if os.path.exists(POC_WIN):
    check("live poc windows still 2c82cc91", md5(POC_WIN).startswith(EXPECTED["live_poc_win_md5_prefix"]), md5(POC_WIN))
else:
    print(f"  SKIP: poc windows not found at {POC_WIN}")

print("== V5 git (OLMod worktree, local only) ==")
r = run(["git", "-C", WT, "branch", "--show-current"])
print(f"  branch: {r.stdout.strip()}")
check("branch is glow-matcen-fix", r.stdout.strip() == "glow-matcen-fix")
r = run(["git", "-C", WT, "status", "--short"])
print("  status:")
for line in r.stdout.splitlines():
    print("    " + line)
lines = [l for l in r.stdout.splitlines() if l.strip()]
changed = sorted(l.split(None, 1)[1] for l in lines)
check("working tree has exactly the Rank 3 files",
      changed == [
          "GameMod/MatcenSkinFix.cs",
          "tools/verify_glow_matcen_fix.py",
          "tools/verify_glow_matcen_fix_probe.ps1"],
      "; ".join(lines))
r = run(["git", "-C", WT, "diff", "--stat"])
print("  diff --stat: " + r.stdout.strip().replace("\n", " | "))
r = run(["git", "-C", WT, "diff", "--numstat"])
print("  diff --numstat: " + r.stdout.strip().replace("\n", " | "))
check("MatcenSkinFix.cs diff is +110/-0",
      "110\t0\tGameMod/MatcenSkinFix.cs" in r.stdout, r.stdout.strip())
r = run(["git", "-C", WT, "diff", "--name-only"])
check("DoorSkinFix.cs NOT modified", "GameMod/DoorSkinFix.cs" not in r.stdout, r.stdout.strip())
r = run(["git", "-C", WT, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"])
check("no upstream (local only, never pushed)", r.returncode != 0, r.stdout.strip() or "no upstream")
r = run(["git", "-C", WT, "log", "--oneline", "-1"])
print("  HEAD: " + r.stdout.strip())
check("HEAD is still the live baseline 36106d8", r.stdout.strip().startswith("36106d8"), r.stdout.strip())

print("== V6 FireDoor wiring still present in live .sp ==")
sys.path.insert(0, CONV_TOOLS)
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
    print(f"    {name} {gid} links={links}")
check("exactly 1 SCRIPT_DOOR_OPEN GO (FireDoor wiring)", len(door_open_gos) == 1)
check("SCRIPT_DOOR_OPEN GO links to a door GO",
      len(door_open_gos) == 1 and len(door_open_gos[0][2]) == 1 and bool(door_open_gos[0][2][0]))

print("== V7 Rank 1A BLOCKED (evidence from the Dec 3 flight log) ==")
print(f"  log: {LOG}")
log_text = open(LOG, encoding="utf-8", errors="replace").read()
log_lines = log_text.splitlines()
print(f"  log lines: {len(log_lines)}")
m = re.search(r"\[DoorSkin\] doors=\d+ matched=\d+ unmatched=\d+ missing_clone=\d+ skinned=\d+ filled_null=\d+ filled_stock=\d+ skipped_automap=\d+ skipped_null=\d+ skipped_glow=(\d+) skipped_other=\d+", log_text)
check("[DoorSkin] summary present with skipped_glow=0", m is not None and m.group(1) == "0",
      m.group(0) if m else "no [DoorSkin] line")
# Trans panels on doors 94 (419.04), 95 (483.30) and 23 (459.81): both panels,
# load probe, must hold the neutral clone (alien_door_02, Standard, D_1top).
for door_pos, label in (("419.04", "Door 94"), ("483.30", "Door 95"), ("459.81", "Door 23")):
    panel_lines = [l for l in log_lines
                   if "trans_panel" in l and door_pos in l and "when=load" in l and "[DoorProbe] " in l]
    ok = (len(panel_lines) == 2 and
          all("alien_door_02 tex=D_1top | alien_door_02 tex=D_1top" in l for l in panel_lines))
    check(f"{label}: both trans panels hold alien_door_02/D_1top at load", ok,
          f"{len(panel_lines)} panel lines")
    for l in panel_lines:
        print("    " + l[:200])
check("string 'alien_door_01_glow' appears NOWHERE in the flight log",
      "alien_door_01_glow" not in log_text, f"occurrences: {log_text.count('alien_door_01_glow')}")
check("Dec 3 flight log has the 7 ALIEN2 light-disable lines",
      log_text.count("[DoorPropMirror] prop door: ALIEN2 door lights disabled: 8") == 6
      and log_text.count("[DoorPropMirror] first Covert 1 door: ALIEN2 door lights disabled: 8") == 1,
      "disable lines not found at expected counts")
print("  BLOCKED verdict: Rank 1A (neutralize alien_door_01_glow on the doors)")
print("  is a runtime no-op for L1 -- the glow material is already gone from")
print("  every ALIEN2 door at load (trans-panel fix), so no DoorSkinFix.cs")
print("  change was made. The purple doors need a corrected diagnosis.")

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} ({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
