"""Verifier: staged login-alarm DLL is live + alarm only, nothing else.
Checks:
  V1  DLL exists; MD5/SHA256 reported.
  V2  Reflection: LoginAlarmState + LoginAlarmAudio + TriggerBase prefix
      + StartLevel login patch (HarmonyPatch attrs) + RotatingLight
      (MonoBehaviour); the D3 tunables equal the decoded values
      (red 70 m, 120 deg/s, 2 s pulse, x<650 outdoor split, siren
      150 m, voice 0.75).
  V3  IL diff vs the BASE DLL 1dcc8854 (hash-verified backup -- live is
      currently the authorized door-remove-test DLL d1ae3130): zero
      methods only-in-live; every IL-differing method belongs to the
      two modified types (RotatingLight,
      GameplayManager_StartLevel_RotatingLights); every method
      only-in-staged belongs to an alarm type.
      (Proves the DLL is base + this feature, nothing else.)
  V4  Live untouched: live DLL is 1dcc8854 or the authorized door-test
      d1ae3130; the 1dcc8854 backup is intact; .sp (both locations) /
      zip / poc hashes still the known live values.
  V5  Git: branch login-alarm; the worktree carries exactly the
      login-alarm files (committed or staged); none of them ignored.
  V6  Rotator split from the LIVE .sp: 15 entity_prop_n0000_mine GOs
      (prefab c442f5715ae37c5da9444f462a19c60f), 14 indoor x>=650,
      1 outdoor x<650 at (580.5058, 34.7574, 445.2091); all indoor
      within siren 150 m of the login switch.
Exit 0 iff every check passes. Run on DarkCort (needs the live files).
"""
import hashlib, math, os, subprocess, sys

_HERE = os.path.dirname(os.path.abspath(__file__))

DLL = sys.argv[1] if len(sys.argv) > 1 else r"D:\login-alarm-olmod-wt\GameMod\bin\Release\GameMod.dll"
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
# V3 baseline: the 1dcc8854 DLL. Live is currently the authorized
# door-remove-test DLL (d1ae3130, deployed Dec 3 ~15:55, rollback
# built in), so the baseline is the hash-verified backup of 1dcc8854,
# NOT the currently-live file. NB: the nilhash probe needs
# 0Harmony.dll next to the DLL (else 160 Harmony Transpiler
# state-machine types fail to load and the diff is garbage) -- so V3
# runs against a COPY of the backup placed next to 0Harmony.dll in
# D:\temp\ilcheck\ (the backup dir itself is never touched).
BASE_DLL = r"D:\covertd-prop-door-deploy-backup\2026-12-03-door-remove-test\GameMod.dll.1dcc8854"
BASE_DLL_IL = r"D:\temp\ilcheck\GameMod.dll"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
PROBE = os.path.join(_HERE, "verify_login_alarm_probe.ps1")
ILHASH = os.path.join(_HERE, "verify_login_alarm_nilhash.ps1")
WT = r"D:\login-alarm-olmod-wt"
SWITCH = (800.9277, 23.329, 451.1752)
ROTATOR_PREFAB = "c442f5715ae37c5da9444f462a19c60f"
OUTDOOR_POS = (580.5058, 34.7574, 445.2091)

EXPECTED = {
    "live_dll_md5": "1dcc8854e9410948ec8818f121122881",
    "door_test_dll_md5": "d1ae313098c06cac803a5b9d405a86f4",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5": "82e033aa",
    "live_poc_win_md5": "2c82cc91",
    "kPrimaryConsolePos": "800.93,23.33,451.18",
    "kPrimaryGateRadius": "5", "kSearchRadius": "2",
    "kSirenFile": "ambsirenbredacrop.wav", "kVoiceFile": "voxl01endlevel.wav",
    "kSirenVolume": "1", "kVoiceVolume": "0.75", "kSirenMaxDistance": "150",
    "kLightRange": "70", "kLightSpotAngle": "60", "kLightIntensity": "2",
    "kDegreesPerSecond": "120", "kOutdoorMaxX": "650",
    "kLightColor": "1,0,0", "kOutdoorColor": "1,0.2,0",
}
JOB_FILES = sorted([
    "GameMod/GameMod.csproj", "GameMod/LoginAlarm.cs",
    "GameMod/RotatingLights.cs",
    "staged_sounds/ambsirenbredacrop.wav", "staged_sounds/voxl01endlevel.wav",
    "tools/inspect_sp_binary.py", "tools/verify_login_alarm.py",
    "tools/verify_login_alarm_harness.py",
    "tools/verify_login_alarm_nilhash.ps1",
    "tools/verify_login_alarm_probe.ps1",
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
check("LoginAlarmState present", kv.get("HasLoginAlarmState") == "True")
check("LoginAlarmAudio present", kv.get("HasLoginAlarmAudio") == "True")
check("TriggerBase prefix present", kv.get("HasTriggerPrefix") == "True")
check("Trigger HarmonyPatch attrs >= 1", kv.get("TriggerHarmonyPatchAttrs", "0") >= "1")
check("StartLevel login patch present", kv.get("HasStartLevelLoginAlarm") == "True")
check("StartLevel HarmonyPatch attrs >= 1", kv.get("StartLevelHarmonyPatchAttrs", "0") >= "1")
check("RotatingLight present", kv.get("HasRotatingLight") == "True")
check("RotatingLight derives MonoBehaviour", kv.get("RotatingLightBase", "") == "UnityEngine.MonoBehaviour")
check("RotatingLights attach present", kv.get("HasRotatingLightsAttach") == "True")
for m in ("HasPulseTriangle", "HasSetAlarm", "HasIsLoginLevel", "HasRestore",
          "HasStartSirenOn", "HasPlayVoiceover", "HasLoadClips",
          "HasIsOutdoorAt", "HasIsActiveNow"):
    check(f"method {m}", kv.get(m) == "True")
for k in ("kPrimaryConsolePos", "kPrimaryGateRadius", "kSearchRadius",
          "kSirenFile", "kVoiceFile", "kSirenVolume", "kVoiceVolume",
          "kSirenMaxDistance", "kLightRange", "kLightSpotAngle",
          "kLightIntensity", "kDegreesPerSecond", "kOutdoorMaxX",
          "kLightColor", "kOutdoorColor"):
    check(f"const {k} == {EXPECTED[k]}", kv.get(k) == EXPECTED[k], f"got {kv.get(k)}")

print("== V3 IL diff vs BASE DLL 1dcc8854 (token-normalized; must be alarm-only) ==")
check("IL-check copy of base DLL matches 1dcc8854",
      os.path.exists(BASE_DLL_IL) and md5(BASE_DLL_IL) == EXPECTED["live_dll_md5"])
for dll, out in ((BASE_DLL_IL, r"D:\temp\il_live.txt"), (DLL, r"D:\temp\il_staged.txt")):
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
def type_of(key):
    return key.split("::", 1)[0]
ALLOWED_DIFF_TYPES = {
    "GameMod.RotatingLight",
    "GameMod.GameplayManager_StartLevel_RotatingLights",
}
ALLOWED_NEW_PREFIXES = (
    "GameMod.LoginAlarm", "GameMod.RotatingLight",
    "GameMod.GameplayManager_StartLevel_RotatingLights",
    "GameMod.TriggerBase_OnTrigger_LoginAlarm",
    "GameMod.GameplayManager_StartLevel_LoginAlarm",
)
check("no methods only-in-live", len(only_live) == 0)
check("IL-differing methods only in the 2 modified types",
      all(type_of(k) in ALLOWED_DIFF_TYPES for k in differing),
      f"{len(differing)} differing")
check("only-in-staged methods all alarm types",
      len(only_staged) > 0 and all(
          type_of(k).startswith(ALLOWED_NEW_PREFIXES) for k in only_staged),
      f"{len(only_staged)} new methods")

print("== V4 live untouched ==")
# Live is currently the AUTHORIZED door-remove-test DLL (d1ae3130,
# deployed Dec 3 ~15:55 with rollback built in); it reverts to
# 1dcc8854 after the flight verdict. Either value is acceptable --
# anything else means something else touched live.
live_md5 = md5(LIVE_DLL)
print(f"  live DLL MD5: {live_md5}")
check("live DLL is 1dcc8854 or the authorized door-test d1ae3130",
      live_md5 in (EXPECTED["live_dll_md5"], EXPECTED["door_test_dll_md5"]),
      live_md5)
check("1dcc8854 backup still intact (rollback path)",
      os.path.exists(BASE_DLL) and md5(BASE_DLL) == EXPECTED["live_dll_md5"])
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
check("branch is login-alarm", r.stdout.strip() == "login-alarm")
missing = [f for f in JOB_FILES if not os.path.exists(os.path.join(WT, f))]
check("all job files exist on disk", not missing, "; ".join(missing))
r = run(["git", "-C", WT, "check-ignore"] + JOB_FILES)
ignored = [l for l in r.stdout.splitlines() if l.strip()]
check("no job file is git-ignored", not ignored, "; ".join(ignored))
r = run(["git", "-C", WT, "status", "--short"])
raw_status = [l.split(None, 1)[1] for l in r.stdout.splitlines() if l.strip()]
# git lists untracked directories as "dir/" -- expand to the files under them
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
    # committed state: the HEAD commit must be exactly this job's files
    check("HEAD files == job files (committed)", head_files == JOB_FILES,
          "; ".join(head_files))
else:
    # uncommitted state: HEAD must still be the base commit 2e85b4f
    check("HEAD is the base commit 2e85b4f", head_commit == "2e85b4f",
          head_commit)

print("== V6 rotator split from LIVE .sp ==")
sys.path.insert(0, os.path.join(WT, "tools"))
import inspect_sp_binary as I
from pathlib import Path
parsed = I.parse_sp_binary(Path(SP_A))
gos = parsed.get("game_objects", {})
trs = parsed.get("transforms", {})
rows = []
for tr_guid, tr in trs.items():
    go = gos.get(tr.get("go_guid", ""), {})
    if go.get("prefab") == ROTATOR_PREFAB:
        pos = tr.get("properties", {}).get("position", {}).get("value")
        if pos:
            rows.append((go.get("name"), tuple(pos)))
print(f"  entity_prop_n0000_mine GOs in live .sp: {len(rows)}")
check("15 rotator GOs in live .sp", len(rows) == 15, f"got {len(rows)}")
check("all 15 named entity_prop_n0000_mine",
      all(n == "entity_prop_n0000_mine" for n, _ in rows))
indoor = [p for _, p in rows if p[0] >= 650.0]
outdoor = [p for _, p in rows if p[0] < 650.0]
check("14 indoor (x>=650)", len(indoor) == 14, f"got {len(indoor)}")
check("1 outdoor (x<650)", len(outdoor) == 1, f"got {len(outdoor)}")
if outdoor:
    check("outdoor at (580.5058, 34.7574, 445.2091)",
          all(abs(a - b) < 0.001 for a, b in zip(outdoor[0], OUTDOOR_POS)),
          str(outdoor[0]))
dists = sorted(math.dist(p, SWITCH) for p in indoor)
if dists:
    print(f"  indoor rotator distance from login switch: "
          f"nearest {dists[0]:.2f} m, farthest {dists[-1]:.2f} m")
    check("nearest indoor rotator ~28.35 m", abs(dists[0] - 28.35) < 0.5, f"{dists[0]:.2f}")
    check("farthest indoor rotator ~101.05 m", abs(dists[-1] - 101.05) < 0.5, f"{dists[-1]:.2f}")
    check("all indoor rotators within siren 150 m", all(d < 150.0 for d in dists))

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} ({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
