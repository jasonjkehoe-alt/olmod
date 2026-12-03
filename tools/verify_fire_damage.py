"""Verifier: staged firedamage-persist DLL is live + FireDamage only, nothing else.
Checks:
  V1  DLL exists; MD5/SHA256 reported.
  V2  Reflection: FireDamagePatch + StartLevelPatch (HarmonyPatch on
      GameplayManager.StartLevel) + FireDamageTicker + IsInColumn +
      ApplyTickDamage present; the 5 tunables equal the D3 numbers.
  V3  IL diff vs the LIVE DLL: no methods only-in-live/staged; every
      IL-differing method is either one of the two FireDamage changes
      (ApplyTickDamage, ScanJets) or a mechanically-classified compiler
      codegen artifact (tools/il_diff_classify.py). The dotnet SDK 7/8
      Roslyn emits different iterator/Transpiler state-machine codegen
      than the older compiler that built live; the classifier proves
      each differing method is exactly that pattern, nothing else.
  V4  Live untouched by THIS job: live DLL is one of the two known live
      hashes (1dcc8854 pre-test, d1ae3130 door-removal test build); .sp
      (both locations) / zip / poc hashes still the known live values.
  V5  Git: branch firedamage-persist; working tree is exactly the
      firedamage-persist files (FireDamage.cs + 4 tools files); no
      converter changes.
  V6  Positive FireDoor check: live .sp still carries SCRIPT_DOOR_OPEN
      wiring (raw count) + hash equality with the known live .sp.
Exit 0 iff every check passes.
"""
import hashlib, subprocess, sys, os

_HERE = os.path.dirname(os.path.abspath(__file__))

DLL = sys.argv[1] if len(sys.argv) > 1 else r"D:\firedamage-persist-olmod-wt\GameMod\bin\Release\GameMod.dll"
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
PROBE = os.path.join(_HERE, "verify_fire_damage_probe.ps1")
ILHASH = os.path.join(_HERE, "verify_fire_damage_nilhash.ps1")
WT = r"D:\firedamage-persist-olmod-wt"

EXPECTED = {
    # Live DLL changed mid-job (Dec 3 15:54): the door-removal test (Jason's
    # GO, MEMORY.md) deployed test DLL d1ae3130 = 1dcc8854 + 9
    # DoorRemoveTestPatch methods, 0 modified methods. Rollback to 1dcc8854
    # follows tonight's flight verdict. Either hash is a legitimate live.
    "live_dll_md5": "d1ae313098c06cac803a5b9d405a86f4",
    "live_dll_md5_pre_test": "1dcc8854e9410948ec8818f121122881",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5": "82e033aa",
    "live_poc_win_md5": "2c82cc91",
    "kFlamePropIndex": "3", "kDamageRadius": "1.2", "kDamageHeight": "12",
    "kDamagePerTick": "2", "kTickInterval": "0.5",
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
    return subprocess.run(cmd, capture_output=True, text=True, timeout=600)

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
check("FireDamagePatch present", kv.get("HasFireDamagePatch") == "True")
check("StartLevelPatch present", kv.get("HasStartLevelPatch") == "True")
check("HarmonyPatch attribute present", kv.get("HarmonyPatchAttrs", "0") >= "1")
check("FireDamageTicker present", kv.get("HasTicker") == "True")
check("Ticker derives MonoBehaviour", kv.get("TickerBase", "") == "UnityEngine.MonoBehaviour")
check("IsInColumn present", kv.get("HasIsInColumn") == "True")
check("ApplyTickDamage present", kv.get("HasApplyTickDamage") == "True")
check("ApplyTickDamage gates on GameObject.activeSelf (Dec 3 fix)", kv.get("HasActiveSelfGate") == "True", f"got {kv.get('HasActiveSelfGate')}")
for k in ("kFlamePropIndex", "kDamageRadius", "kDamageHeight", "kDamagePerTick", "kTickInterval"):
    check(f"const {k} == {EXPECTED[k]}", kv.get(k) == EXPECTED[k], f"got {kv.get(k)}")

print("== V3 IL diff vs LIVE DLL (token-normalized; FireDamage + compiler artifacts only) ==")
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
# Live may carry the temporary door-removal test build (9 additive
# DoorRemoveTestPatch methods, 0 modified methods -- proven Dec 3 by
# classifier: old-live vs new-live, 0 differing). Those are allowed here.
check("no methods only-in-live (except DoorRemoveTest test build)",
      all("DoorRemoveTest" in k for k in only_live),
      f"{len(only_live)} only-in-live: {sorted(only_live)}")
check("only-in-staged methods all FireDamage",
      all("FireDamage" in k for k in only_staged),
      f"{len(only_staged)} new methods: {sorted(only_staged)}")
# Token-level classification of every differing method: the dotnet SDK 7/8
# Roslyn emits different iterator/Transpiler state-machine codegen than the
# older compiler that built live (Dispose field-nulling + state=-2 epilogue
# omitted; initobj of struct fields added). tools/il_diff_classify.py proves
# each differing method is either one of the two FireDamage changes or
# exactly that artifact pattern; any other token in a diff hunk fails it.
for dll, out in ((LIVE_DLL, r"D:\temp\il_live_txt.txt"), (DLL, r"D:\temp\il_staged_txt.txt")):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, ""])
    open(out, "w").write(rr.stdout)
r = run([sys.executable, os.path.join(_HERE, "il_diff_classify.py"),
         r"D:\temp\il_live_txt.txt", r"D:\temp\il_staged_txt.txt", "DoorRemoveTest"])
print("  classifier output:")
for line in r.stdout.splitlines():
    print("    " + line)
check("IL-diff classifier: differing == 2 FireDamage + compiler artifacts only",
      r.returncode == 0, r.stderr.strip()[:200])

print("== V4 live untouched (by THIS job) ==")
_live_md5 = md5(LIVE_DLL)
print(f"  live DLL MD5: {_live_md5}")
print("  (1dcc8854 = pre-test live; d1ae3130 = door-removal test build, deployed")
print("   Dec 3 15:54 by the Expert Agent on Jason's GO; rollback follows the flight.)")
check("live DLL is a known live (1dcc8854 pre-test or d1ae3130 test build)",
      _live_md5 in (EXPECTED["live_dll_md5"], EXPECTED["live_dll_md5_pre_test"]), _live_md5)
check("live .sp (ProgramData) still cbfcfe87", md5(SP_A) == EXPECTED["live_sp_md5"], md5(SP_A))
check("live .sp (DLC) still cbfcfe87", md5(SP_B) == EXPECTED["live_sp_md5"], md5(SP_B))
for z, lbl in ((ZIP_A, "zip (ProgramData)"), (ZIP_B, "zip (DLC)")):
    if os.path.exists(z):
        got = md5(z)
        check(f"live {lbl} still 82e033aa", got.startswith(EXPECTED["live_zip_md5"]), got)
    else:
        print(f"  SKIP: {lbl} not found at {z}")
if os.path.exists(POC_WIN):
    check("live poc windows still 2c82cc91", md5(POC_WIN).startswith(EXPECTED["live_poc_win_md5"]), md5(POC_WIN))
else:
    print(f"  SKIP: poc windows not found at {POC_WIN}")

print("== V5 git (OLMod worktree, local only) ==")
r = run(["git", "-C", WT, "branch", "--show-current"])
print(f"  branch: {r.stdout.strip()}")
check("branch is firedamage-persist", r.stdout.strip() == "firedamage-persist")
r = run(["git", "-C", WT, "status", "--short"])
print("  status:")
for line in r.stdout.splitlines():
    print("    " + line)
lines = [l for l in r.stdout.splitlines() if l.strip()]
check("working tree has exactly the firedamage-persist files",
      sorted(l.split(None, 1)[1] for l in lines) == [
          "GameMod/FireDamage.cs",
          "tools/il_diff_classify.py",
          "tools/verify_fire_damage.py", "tools/verify_fire_damage_harness.py",
          "tools/verify_fire_damage_probe.ps1"],
      "; ".join(lines))
r = run(["git", "-C", WT, "diff", "--stat"])
print("  diff --stat: " + r.stdout.strip().replace("\n", " | "))

print("== V6 FireDoor wiring still present in live .sp ==")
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
    print(f"    {name} {gid} links={links}")
check("exactly 1 SCRIPT_DOOR_OPEN GO (FireDoor wiring)", len(door_open_gos) == 1)
check("SCRIPT_DOOR_OPEN GO links to a door GO",
      len(door_open_gos) == 1 and len(door_open_gos[0][2]) == 1 and bool(door_open_gos[0][2][0]))

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} ({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
