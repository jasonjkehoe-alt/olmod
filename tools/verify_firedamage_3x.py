"""Verifier: firedamage-3x staged DLL is live merge #2 + const 6.0 only.
Checks:
  V1  DLL exists; MD5/SHA256 reported.
  V2  Reflection: FireDamagePatch + StartLevelPatch + FireDamageTicker +
      IsInColumn + ApplyTickDamage present; the 5 tunables equal the
      expected values (kDamagePerTick == 6, Jason's 3x tuning Dec 3 2026);
      ApplyTickDamage gates on GameObject.activeSelf.
  V3  IL diff vs the LIVE DLL (67843782, token-normalized nilhash):
      0 methods only-in-live, 0 only-in-staged; differing exactly
      {ApplyTickDamage, ScanJets} -- the two methods that reference
      kDamagePerTick -- and the ONLY token change inside them is the
      float literal ldc.r4 2 -> 6 (exactly 3 use sites). No compiler
      artifacts: the VS2022 MSBuild toolchain is IL-identical to live
      on a clean rebuild (proven by the merge #2 verifier).
  V4  Live untouched by THIS job: live DLL is 67843782; .sp (both
      locations) / zip / poc hashes still the known live values.
  V5  Git: branch firedamage-3x; working tree is exactly the
      firedamage-3x files (FireDamage.cs + harness + this verifier);
      no converter changes.
  V6  Positive FireDoor check: live .sp still carries SCRIPT_DOOR_OPEN
      wiring (raw count) + hash equality with the known live .sp.
Exit 0 iff every check passes.
"""
import hashlib, subprocess, sys, os

_HERE = os.path.dirname(os.path.abspath(__file__))

DLL = sys.argv[1] if len(sys.argv) > 1 else r"D:\firedamage-3x-olmod-wt\GameMod\bin\Release\GameMod.dll"
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
PROBE = os.path.join(_HERE, "verify_fire_damage_probe.ps1")
ILHASH = os.path.join(_HERE, "verify_fire_damage_nilhash.ps1")
WT = r"D:\firedamage-3x-olmod-wt"

EXPECTED = {
    "live_dll_md5": "678437824cd050f63cadd09dd686727b",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5": "82e033aa",
    "live_poc_win_md5": "2c82cc91",
    "kFlamePropIndex": "3", "kDamageRadius": "1.2", "kDamageHeight": "12",
    "kDamagePerTick": "6", "kTickInterval": "0.5",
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

print("== V3 IL diff vs LIVE DLL (token-normalized; const change only) ==")
def nilhash(dll):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll])
    d = {}
    for line in rr.stdout.splitlines():
        if " nil=" in line:
            k, v = line.split(" nil=", 1)
            d[k] = v
    return d
a = nilhash(LIVE_DLL)
b = nilhash(DLL)
only_live = sorted(set(a) - set(b))
only_staged = sorted(set(b) - set(a))
differing = sorted(k for k in a if k in b and a[k] != b[k])
print(f"  live methods={len(a)} staged methods={len(b)}")
print(f"  only-in-live: {len(only_live)} {only_live}")
print(f"  only-in-staged: {len(only_staged)} {only_staged}")
print(f"  IL-differing: {len(differing)} {differing}")
check("no methods only-in-live", len(only_live) == 0, str(only_live))
check("no methods only-in-staged", len(only_staged) == 0, str(only_staged))
check("IL-differing exactly {ApplyTickDamage, ScanJets}",
      differing == ["GameMod.FireDamagePatch::ApplyTickDamage [Void ApplyTickDamage()]",
                    "GameMod.FireDamagePatch::ScanJets [Void ScanJets()]"],
      str(differing))
def il_text(dll):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, "FireDamagePatch"])
    return rr.stdout
live_text = il_text(LIVE_DLL)
staged_text = il_text(DLL)
n_lit = live_text.count("ldc.r4:2;")
check("live FireDamagePatch text has exactly 3 ldc.r4:2 use sites", n_lit == 3, f"got {n_lit}")
check("only token change is the float literal 2 -> 6",
      live_text.replace("ldc.r4:2;", "ldc.r4:6;") == staged_text)

print("== V4 live untouched (by THIS job) ==")
_live_md5 = md5(LIVE_DLL)
print(f"  live DLL MD5: {_live_md5}")
check("live DLL is merge #2 (67843782)", _live_md5 == EXPECTED["live_dll_md5"], _live_md5)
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
check("branch is firedamage-3x", r.stdout.strip() == "firedamage-3x")
r = run(["git", "-C", WT, "status", "--short"])
print("  status:")
for line in r.stdout.splitlines():
    print("    " + line)
lines = [l for l in r.stdout.splitlines() if l.strip()]
check("working tree has exactly the firedamage-3x files",
      sorted(l.split(None, 1)[1] for l in lines) == [
          "GameMod/FireDamage.cs",
          "tools/verify_fire_damage_harness.py",
          "tools/verify_firedamage_3x.py"],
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
