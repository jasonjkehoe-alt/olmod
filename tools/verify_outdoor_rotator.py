"""Verifier: staged outdoor-rotator DLL is live merge #2 + white outdoor only.
Checks:
  V1  DLL exists; MD5/SHA256/size reported (expected: the build below).
  V2  Reflection (probe ps1): kOutdoorColor == 1,1,1 (the fix); every
      other tunable unchanged (indoor red, lens red, alarm, spin rate);
      LensShouldBeRed EXECUTED for all 8 combos (unchanged truth table);
      IsActiveNow EXECUTED for all 8 combos -- outdoor True in every
      state (spins from t=0), indoor+login+alarm-off False (the gating
      still works -- the control).
  V3  IL diff vs the LIVE merge-#2 DLL 67843782 (hash-verified copies in
      D:\\temp\\ilcheck-outdoor\\ -- job-local, so the sibling fire-damage
      job's ilcheck use cannot interleave; 0Harmony.dll copied there):
      zero methods only-in-live, zero only-in-staged, IL-differing
      exactly GameMod.RotatingLight::.cctor (the static field init that
      holds kOutdoorColor). Plus the .cctor IL text: the staged text
      must NOT contain 0.2 (the old orange-red G) while the live text
      does. (Proves the DLL is merge #2 + this color change, nothing else.
      The nilhash script also dumps constructors -- plain GetMethods
      would miss .cctor entirely and the change would be invisible.)
  V4  Live untouched: live DLL is 67843782; the c8742593 backup (merge-#2
      rollback path) and the 1dcc8854 backup intact; .sp (both locations)
      / zip / poc hashes still the known live values.
  V5  Git: branch outdoor-rotator-white; the worktree carries exactly the
      job files (committed or staged); none of them ignored.
Exit 0 iff every check passes. Run on DarkCort (needs the live files).
"""
import hashlib, os, re, subprocess, sys

_HERE = os.path.dirname(os.path.abspath(__file__))

DLL = sys.argv[1] if len(sys.argv) > 1 else r"D:\outdoor-rotator-olmod-wt\GameMod\bin\Release\GameMod.dll"
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
# V3 baseline: the live merge-#2 DLL 67843782. The nilhash probe needs
# 0Harmony.dll next to the DLL (else 160 Harmony Transpiler
# state-machine types fail to load and the diff is garbage) -- so V3
# runs against copies in D:\temp\ilcheck-outdoor\ (hash-verified
# 0Harmony.dll copied there from D:\temp\ilcheck\; the shared ilcheck
# dir itself is never touched).
IL_DIR = r"D:\temp\ilcheck-outdoor"
BASE_DLL_IL = os.path.join(IL_DIR, "GameMod.dll")
STAGED_DLL_IL = os.path.join(IL_DIR, "GameMod-staged.dll")
HARMONY_SRC = r"D:\temp\ilcheck\0Harmony.dll"
BACKUP_C8742593 = r"D:\covertd-prop-door-deploy-backup\2026-12-03-dll-merge-2-deploy\GameMod.dll-c8742593"
BACKUP_1DCC8854 = r"D:\covertd-prop-door-deploy-backup\2026-12-03-dll-merge-deploy\GameMod.dll-1dcc8854"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
PROBE = os.path.join(_HERE, "verify_outdoor_rotator_probe.ps1")
ILHASH = os.path.join(_HERE, "verify_outdoor_rotator_nilhash.ps1")
WT = r"D:\outdoor-rotator-olmod-wt"

EXPECTED = {
    "staged_dll_md5": "dbacd1fb0fa655268d9f8be496332e2e",
    "staged_dll_sha256": "382692b2d687135f0322fba7145d084932f71d2d61afc3552c9f31bc64b5c35f",
    "staged_dll_size": 2060288,
    "live_dll_md5": "678437824cd050f63cadd09dd686727b",
    "backup_c8742593_md5": "c8742593b077fa21d479f9e5494ba6a0",
    "backup_1dcc8854_md5": "1dcc8854e9410948ec8818f121122881",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5": "82e033aa",
    "live_poc_win_md5": "2c82cc91",
    "harmony_size": 909824,
    "kSirenFile": "ambsirenbredacrop.wav", "kVoiceFile": "voxl01endlevel.wav",
    "kSirenVolume": "1", "kVoiceVolume": "0.75", "kSirenMaxDistance": "150",
    "kLightRange": "70", "kLightSpotAngle": "60", "kLightIntensity": "2",
    "kDegreesPerSecond": "120", "kOutdoorMaxX": "650",
    "kLightColor": "1,0,0", "kOutdoorColor": "1,1,1",
    "kLensRed": "1,0,0",
}
# LensShouldBeRed(outdoor, loginLevel, alarmOn) -- executed in the DLL.
# Unchanged by this job: the outdoor lens stays white.
LENS_TABLE = {
    "LensRed_FFF": "True",   # indoor, non-login level, alarm off -> on from t=0
    "LensRed_FFT": "True",   # indoor, non-login level, alarm on -> on
    "LensRed_FTF": "False",  # indoor, login level, alarm off -> white, still
    "LensRed_FTT": "True",   # indoor, login level, alarm on -> red, spinning
    "LensRed_TFF": "False",  # outdoor: untouched, always white lens
    "LensRed_TFT": "False",
    "LensRed_TTF": "False",
    "LensRed_TTT": "False",
}
# IsActiveNow(outdoor, loginLevel, alarmOn) -- executed in the DLL.
# Outdoor True in EVERY state (light on, spinning from t=0); the
# indoor+login+alarm-off False is the control that the gating survives.
ACTIVE_TABLE = {
    "Active_FFF": "True",   # indoor, non-login: on from t=0
    "Active_FFT": "True",
    "Active_FTF": "False",  # indoor, login level, alarm off: dark + still
    "Active_FTT": "True",   # indoor, login level, alarm on: on
    "Active_TFF": "True",   # outdoor: always on, every state
    "Active_TFT": "True",
    "Active_TTF": "True",
    "Active_TTT": "True",
}
JOB_FILES = sorted([
    "GameMod/RotatingLights.cs",
    "tools/verify_outdoor_rotator.py",
    "tools/verify_outdoor_rotator_harness.py",
    "tools/verify_outdoor_rotator_nilhash.ps1",
    "tools/verify_outdoor_rotator_probe.ps1",
])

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
got_md5, got_sha, got_size = md5(DLL), sha256(DLL), os.path.getsize(DLL)
print(f"  MD5: {got_md5}")
print(f"  SHA256: {got_sha}")
print(f"  size: {got_size}")
check("staged DLL MD5 == build dbacd1fb...", got_md5 == EXPECTED["staged_dll_md5"], got_md5)
check("staged DLL SHA256 == build 382692b2...", got_sha == EXPECTED["staged_dll_sha256"], got_sha)
check("staged DLL size == 2060288", got_size == EXPECTED["staged_dll_size"], str(got_size))

print("== V2 reflection (outdoor white + spin gate + lens + alarm untouched) ==")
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
check("LoginAlarmState present", kv.get("HasLoginAlarmState") == "True")
check("LoginAlarmAudio present", kv.get("HasLoginAlarmAudio") == "True")
check("TriggerBase prefix present", kv.get("HasTriggerPrefix") == "True")
check("StartLevel login patch present", kv.get("HasStartLevelLoginAlarm") == "True")
check("RotatingLight present", kv.get("HasRotatingLight") == "True")
check("RotatingLight derives MonoBehaviour", kv.get("RotatingLightBase", "") == "UnityEngine.MonoBehaviour")
check("RotatingLights attach present", kv.get("HasRotatingLightsAttach") == "True")
for m in ("HasPulseTriangle", "HasSetAlarm", "HasRestore",
          "HasStartSirenOn", "HasPlayVoiceover",
          "HasIsOutdoorAt", "HasIsActiveNow",
          "HasLensShouldBeRed", "HasWantLensRed",
          "HasFindLensMaterial", "HasSetLens",
          "HasFieldLensMaterial", "HasFieldLensOriginalEmission",
          "HasFieldLensRed", "HasFieldLensFound"):
    check(f"method/field {m}", kv.get(m) == "True", f"got {kv.get(m)}")
for k in ("kSirenFile", "kVoiceFile", "kSirenVolume", "kVoiceVolume",
          "kSirenMaxDistance", "kLightRange", "kLightSpotAngle",
          "kLightIntensity", "kDegreesPerSecond", "kOutdoorMaxX",
          "kLightColor", "kOutdoorColor", "kLensRed"):
    check(f"const {k} == {EXPECTED[k]}", kv.get(k) == EXPECTED[k], f"got {kv.get(k)}")
for k, want in LENS_TABLE.items():
    check(f"executed {k} == {want}", kv.get(k) == want, f"got {kv.get(k)}")
check("IsActiveNow executed (uninitialized instance built)",
      kv.get("HasUninitializedInstance") == "True", f"got {kv.get('HasUninitializedInstance')}")
for k, want in ACTIVE_TABLE.items():
    check(f"executed {k} == {want}", kv.get(k) == want, f"got {kv.get(k)}")

print("== V3 IL diff vs LIVE merge #2 67843782 (token-normalized; must be .cctor-only) ==")
check("live DLL is merge #2 67843782", md5(LIVE_DLL) == EXPECTED["live_dll_md5"], md5(LIVE_DLL))
import shutil
os.makedirs(IL_DIR, exist_ok=True)
shutil.copyfile(HARMONY_SRC, os.path.join(IL_DIR, "0Harmony.dll"))
shutil.copyfile(LIVE_DLL, BASE_DLL_IL)
shutil.copyfile(DLL, STAGED_DLL_IL)
check("IL-check copy of base DLL matches 67843782", md5(BASE_DLL_IL) == EXPECTED["live_dll_md5"])
check("IL-check copy of staged DLL matches build", md5(STAGED_DLL_IL) == EXPECTED["staged_dll_md5"])
check("0Harmony.dll present in job IL dir",
      os.path.exists(os.path.join(IL_DIR, "0Harmony.dll"))
      and os.path.getsize(os.path.join(IL_DIR, "0Harmony.dll")) == EXPECTED["harmony_size"])
for dll, out in ((BASE_DLL_IL, r"D:\temp\il_live_outdoor.txt"), (STAGED_DLL_IL, r"D:\temp\il_staged_outdoor.txt")):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll])
    open(out, "w").write(rr.stdout)
def parse_il(p):
    d = {}
    for line in open(p):
        if " nil=" in line:
            k, v = line.rstrip("\n").split(" nil=", 1)
            d[k] = v
    return d
a = parse_il(r"D:\temp\il_live_outdoor.txt")
b = parse_il(r"D:\temp\il_staged_outdoor.txt")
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
check("no methods only-in-staged", len(only_staged) == 0)
cctor_keys = [k for k in differing if k.startswith("GameMod.RotatingLight::.cctor")]
check("IL-differing is exactly RotatingLight..cctor",
      len(differing) == 1 and len(cctor_keys) == 1, f"{len(differing)} differing")
# .cctor IL text: the staged text must not contain the old 0.2 (the
# orange-red G); the live text must (independent proof the color moved).
def cctor_text(p):
    lines = open(p).read().splitlines()
    for i, line in enumerate(lines):
        if line.startswith("== GameMod.RotatingLight::.cctor"):
            return lines[i + 1] if i + 1 < len(lines) else ""
    return ""
live_cctor = ""
staged_cctor = ""
for dll, out in ((BASE_DLL_IL, r"D:\temp\il_live_outdoor_cctor.txt"), (STAGED_DLL_IL, r"D:\temp\il_staged_outdoor_cctor.txt")):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, "cctor"])
    open(out, "w").write(rr.stdout)
live_cctor = cctor_text(r"D:\temp\il_live_outdoor_cctor.txt")
staged_cctor = cctor_text(r"D:\temp\il_staged_outdoor_cctor.txt")
print(f"  live .cctor has 0.2: {'0.2' in live_cctor}")
print(f"  staged .cctor has 0.2: {'0.2' in staged_cctor}")
check("live .cctor text contains 0.2 (old orange-red G)", "0.2" in live_cctor)
check("staged .cctor text has no 0.2 (white now)", "0.2" not in staged_cctor)

print("== V4 live untouched ==")
live_md5 = md5(LIVE_DLL)
print(f"  live DLL MD5: {live_md5}")
check("live DLL is still 67843782", live_md5 == EXPECTED["live_dll_md5"], live_md5)
check("c8742593 backup still intact (merge-#2 rollback path)",
      os.path.exists(BACKUP_C8742593) and md5(BACKUP_C8742593) == EXPECTED["backup_c8742593_md5"])
check("1dcc8854 backup still intact (rollback path)",
      os.path.exists(BACKUP_1DCC8854) and md5(BACKUP_1DCC8854) == EXPECTED["backup_1dcc8854_md5"])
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
check("branch is outdoor-rotator-white", r.stdout.strip() == "outdoor-rotator-white")
missing = [f for f in JOB_FILES if not os.path.exists(os.path.join(WT, f))]
check("all job files exist on disk", not missing, "; ".join(missing))
r = run(["git", "-C", WT, "check-ignore"] + JOB_FILES)
ignored = [l for l in r.stdout.splitlines() if l.strip()]
check("no job file is git-ignored", not ignored, "; ".join(ignored))
r = run(["git", "-C", WT, "status", "--short"])
raw_status = [l.split(None, 1)[1] for l in r.stdout.splitlines() if l.strip()]
status_files = []
for f in raw_status:
    if f.endswith("/"):
        for root, _, names in os.walk(os.path.join(WT, f)):
            for n in names:
                status_files.append(os.path.relpath(
                    os.path.join(root, n), WT).replace(os.sep, "/"))
    else:
        status_files.append(f)
status_files = sorted(status_files)
print("  status files: " + "; ".join(status_files))
check("status files are all job files",
      all(f in JOB_FILES for f in status_files), "; ".join(status_files))
r = run(["git", "-C", WT, "rev-parse", "--short", "HEAD"])
head_commit = r.stdout.strip()
print("  HEAD commit: " + head_commit)
r = run(["git", "-C", WT, "show", "--name-only", "--format=", "HEAD"])
head_files = sorted(l for l in r.stdout.splitlines() if l.strip())
print("  HEAD files: " + "; ".join(head_files))
if not status_files:
    check("HEAD files == job files (committed)", head_files == JOB_FILES,
          "; ".join(head_files))
else:
    check("HEAD is the base commit 5467d2f", head_commit == "5467d2f",
          head_commit)

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} "
      f"({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
