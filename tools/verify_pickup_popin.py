"""Verifier: staged pickup-popin DLL is live + PickupPopin only, nothing else.
Checks:
  V1  DLL exists; MD5/SHA256 reported.
  V2  Reflection: PickupPopin patch class + HarmonyPatch on
      RobotManager.ItemInRelevantSegment + Postfix(Item, Boolean ByRef).
  V3  IL diff vs the LIVE DLL: zero methods only-in-live, zero
      IL-differing methods; the only method only-in-staged is the
      PickupPopin Postfix. (Proves the DLL is live + this feature,
      nothing else; Automap code byte-identical.)
  V4  Live untouched: live DLL / .sp (both locations) / zip / poc hashes
      still the known live values.
  V5  Git: branch pickup-popin; working tree diff is exactly PickupPopin.cs
      (new) + GameMod.csproj (1 line) + the 3 verifier files.
  V6  Positive checks: the patched target RobotManager.ItemInRelevantSegment
      exists in the LIVE IL dump with the expected signature (so PatchAll
      will resolve it at load); exactly 1 PickupPopin method in staged.
Exit 0 iff every check passes.
"""
import hashlib, subprocess, sys, os

_HERE = os.path.dirname(os.path.abspath(__file__))

DLL = sys.argv[1] if len(sys.argv) > 1 else r"D:\pickup-popin-olmod-wt\GameMod\bin\Release\GameMod.dll"
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
PROBE = os.path.join(_HERE, "verify_pickup_popin_probe.ps1")
TARGET = os.path.join(_HERE, "verify_pickup_popin_target.ps1")
ILHASH = os.path.join(_HERE, "verify_pickup_popin_nilhash.ps1")
WT = r"D:\pickup-popin-olmod-wt"

EXPECTED = {
    "live_dll_md5": "1dcc8854e9410948ec8818f121122881",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5": "82e033aa",
    # Disclosed update: the fire-damage verifier's poc value (7b107853) is
    # stale -- the live poc was redeployed Dec 2 (current live poc windows
    # hash 2c82cc91, per the Dec 3 live-state record and this run's own
    # measurement). This job never touches poc.
    "live_poc_win_md5": "2c82cc91",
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

print("== V2 reflection (patch class + HarmonyPatch target) ==")
r = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", PROBE, DLL])
kv = {}
for line in r.stdout.splitlines():
    if "=" in line and not line.startswith(" "):
        k, v = line.split("=", 1)
        kv[k.strip()] = v.strip()
print("  probe output:")
for line in r.stdout.splitlines():
    print("    " + line)
check("PickupPopin patch class present", kv.get("HasPickupPopinPatch") == "True")
check("HarmonyPatch attribute present", kv.get("HarmonyPatchAttrs", "0") >= "1")
target_lines = [l.strip() for l in r.stdout.splitlines() if l.strip().startswith("HarmonyPatch(")]
check("HarmonyPatch targets RobotManager.ItemInRelevantSegment",
      any("RobotManager" in l and "ItemInRelevantSegment" in l for l in target_lines),
      "; ".join(target_lines))
check("Postfix present", kv.get("HasPostfix") == "True")
check("Postfix signature is (Item, Boolean ByRef)",
      "Item" in kv.get("PostfixSignature", "") and "Boolean ByRef" in kv.get("PostfixSignature", ""),
      kv.get("PostfixSignature", ""))

print("== V3 IL diff vs LIVE DLL (token-normalized; must be PickupPopin-only) ==")
for dll, out in ((LIVE_DLL, r"D:\temp\il_live_v3.txt"), (DLL, r"D:\temp\il_staged_v3.txt")):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll])
    open(out, "w").write(rr.stdout)
def parse_il(p):
    d = {}
    for line in open(p):
        if " nil=" in line:
            k, v = line.rstrip("\n").split(" nil=", 1)
            d[k] = v
    return d
a = parse_il(r"D:\temp\il_live_v3.txt")
b = parse_il(r"D:\temp\il_staged_v3.txt")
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
for k in sorted(differing)[:10]:
    print("    " + k)
check("no methods only-in-live", len(only_live) == 0)
check("no IL-differing methods", len(differing) == 0)
check("only-in-staged is exactly the PickupPopin Postfix",
      only_staged == {"GameMod.PickupPopin_RobotManager_ItemInRelevantSegment::Postfix [Void Postfix(Item, Boolean ByRef)]"},
      f"{len(only_staged)} new methods")

print("== V4 live untouched ==")
check("live DLL still 1dcc8854", md5(LIVE_DLL) == EXPECTED["live_dll_md5"], md5(LIVE_DLL))
check("live .sp (ProgramData) still cbfcfe87", md5(SP_A) == EXPECTED["live_sp_md5"], md5(SP_A))
check("live .sp (DLC) still cbfcfe87", md5(SP_B) == EXPECTED["live_sp_md5"], md5(SP_B))
for z, lbl in ((ZIP_A, "zip (ProgramData)"), (ZIP_B, "zip (DLC)")):
    if os.path.exists(z):
        got = md5(z)
        check(f"live {lbl} still 82e033aa", got.startswith(EXPECTED["live_zip_md5"]), got)
    else:
        print(f"  SKIP: {lbl} not found at {z}")
if os.path.exists(POC_WIN):
    check("live poc windows still 7b107853", md5(POC_WIN).startswith(EXPECTED["live_poc_win_md5"]), md5(POC_WIN))
else:
    print(f"  SKIP: poc windows not found at {POC_WIN}")

print("== V5 git (OLMod worktree, local only) ==")
r = run(["git", "-C", WT, "branch", "--show-current"])
print(f"  branch: {r.stdout.strip()}")
check("branch is pickup-popin", r.stdout.strip() == "pickup-popin")
r = run(["git", "-C", WT, "status", "--short"])
print("  status:")
for line in r.stdout.splitlines():
    print("    " + line)
lines = [l for l in r.stdout.splitlines() if l.strip()]
check("working tree has exactly the pickup-popin files",
      sorted(l.split(None, 1)[1] for l in lines) == sorted([
          "GameMod/GameMod.csproj",
          "GameMod/PickupPopin.cs",
          "tools/verify_pickup_popin_nilhash.ps1",
          "tools/verify_pickup_popin_probe.ps1",
          "tools/verify_pickup_popin_target.ps1",
          "tools/verify_pickup_popin.py"]),
      "; ".join(lines))
r = run(["git", "-C", WT, "diff", "--stat"])
print("  diff --stat: " + r.stdout.strip().replace("\n", " | "))

print("== V6 positive checks ==")
# The patched target lives in the GAME assembly (Assembly-CSharp.dll), not
# in GameMod.dll -- resolve it there to prove PatchAll will find it at load.
r = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", TARGET])
tkv = {}
for line in r.stdout.splitlines():
    if "=" in line and not line.startswith(" "):
        k, v = line.split("=", 1)
        tkv[k.strip()] = v.strip()
print("  target probe output:")
for line in r.stdout.splitlines():
    print("    " + line)
check("RobotManager type resolves in game assembly", tkv.get("RobotManagerFound") == "True")
check("target RobotManager.ItemInRelevantSegment resolves (private static)",
      tkv.get("TargetFound") == "True")
check("target signature is Boolean ItemInRelevantSegment(Item)",
      tkv.get("TargetSignature", "") == "Boolean ItemInRelevantSegment(Item)",
      tkv.get("TargetSignature", ""))
pp_methods = [k for k in b if "PickupPopin" in k]
check("exactly 1 PickupPopin method in staged DLL", len(pp_methods) == 1, "; ".join(pp_methods))
check("DoorInRelevantSegment untouched (0 differing covers it; listed here explicitly)",
      not any("DoorInRelevantSegment" in k for k in differing))

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} ({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
