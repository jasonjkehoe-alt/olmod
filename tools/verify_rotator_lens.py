"""Verifier: staged rotator-lens DLL is merged build + lens only.
Checks:
  V1  DLL exists; MD5/SHA256 reported (expected: the build below).
  V2  Reflection (probe ps1): RotatingLight lens members present
      (LensShouldBeRed / WantLensRed / FindLensMaterial / SetLens +
      m_lensMaterial / m_lensOriginalEmission / m_lensRed / m_lensFound)
      and kLensRed == 1,0,0; the login-alarm tunables + prefix +
      StartLevel patch unchanged; RotatingLight still a MonoBehaviour.
      The probe EXECUTES LensShouldBeRed in the staged DLL for all 8
      (outdoor, loginLevel, alarmOn) combos -- a real run of the
      decision, not a source replica.
  V3  IL diff vs the LIVE merged DLL c8742593 (hash-verified copy next
      to 0Harmony.dll in D:\\temp\\ilcheck\\): zero methods
      only-in-live; every IL-differing method in GameMod.RotatingLight;
      every method only-in-staged in GameMod.RotatingLight.
      (Proves the DLL is merged build + this feature, nothing else.)
  V4  Live untouched: live DLL is c8742593; the 1dcc8854 backup is
      intact; .sp (both locations) / zip / poc hashes still the known
      live values.
  V5  Git: branch rotator-lens-state; the worktree carries exactly the
      lens files (committed or staged); none of them ignored.
  V6  Lens identity from the LIVE poc bundle (UnityPy probe): the
      entity_mine_15 prefab mesh has 4 submeshes; slot 3 is
      mat_prop_fixedrotatinglight02_6, tex prop_tex_yellowligthcc,
      emission 0.8,0.8,0.8, keyword _EMISSION; slots 0-2 emission black.
      (Independent of the fix -- the bundle is not touched by it.)
Exit 0 iff every check passes. Run on DarkCort (needs the live files).
"""
import hashlib, os, re, subprocess, sys

_HERE = os.path.dirname(os.path.abspath(__file__))

DLL = sys.argv[1] if len(sys.argv) > 1 else r"D:\rotator-lens-olmod-wt\GameMod\bin\Release\GameMod.dll"
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
# V3 baseline: the live merged DLL c8742593. The nilhash probe needs
# 0Harmony.dll next to the DLL (else 160 Harmony Transpiler
# state-machine types fail to load and the diff is garbage) -- so V3
# runs against copies in D:\temp\ilcheck\ (hash-verified 0Harmony.dll
# lives there; the backup dir itself is never touched).
BASE_DLL_IL = r"D:\temp\ilcheck\GameMod.dll"
STAGED_DLL_IL = r"D:\temp\ilcheck\GameMod-staged.dll"
BACKUP_1DCC8854 = r"D:\covertd-prop-door-deploy-backup\2026-12-03-dll-merge-deploy\GameMod.dll-1dcc8854"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
PROBE = os.path.join(_HERE, "verify_rotator_lens_probe.ps1")
ILHASH = os.path.join(_HERE, "verify_rotator_lens_nilhash.ps1")
POC_PROBE = os.path.join(_HERE, "probe_rotator_lens_poc.py")
WT = r"D:\rotator-lens-olmod-wt"

EXPECTED = {
    "staged_dll_md5": "00f06813135dd1258437b1a518fe322b",
    "staged_dll_sha256": "9603e18fbf7904cf028616fdf0cdccae4a7e6279f97e1521a15de326f4f45f55",
    "staged_dll_size": 2059776,
    "live_dll_md5": "c8742593b077fa21d479f9e5494ba6a0",
    "backup_1dcc8854_md5": "1dcc8854e9410948ec8818f121122881",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5": "82e033aa",
    "live_poc_win_md5": "2c82cc91",
    "kSirenFile": "ambsirenbredacrop.wav", "kVoiceFile": "voxl01endlevel.wav",
    "kSirenVolume": "1", "kVoiceVolume": "0.75", "kSirenMaxDistance": "150",
    "kLightRange": "70", "kLightSpotAngle": "60", "kLightIntensity": "2",
    "kDegreesPerSecond": "120", "kOutdoorMaxX": "650",
    "kLightColor": "1,0,0", "kOutdoorColor": "1,0.2,0",
    "kLensRed": "1,0,0",
}
# LensShouldBeRed(outdoor, loginLevel, alarmOn) -- executed in the DLL.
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
JOB_FILES = sorted([
    "GameMod/RotatingLights.cs",
    "tools/probe_rotator_lens_poc.py",
    "tools/verify_rotator_lens.py",
    "tools/verify_rotator_lens_harness.py",
    "tools/verify_rotator_lens_nilhash.ps1",
    "tools/verify_rotator_lens_probe.ps1",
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
check("staged DLL MD5 == build 00f06813...", got_md5 == EXPECTED["staged_dll_md5"], got_md5)
check("staged DLL SHA256 == build 9603e18f...", got_sha == EXPECTED["staged_dll_sha256"], got_sha)
check("staged DLL size == 2059776", got_size == EXPECTED["staged_dll_size"], str(got_size))

print("== V2 reflection (lens members + alarm untouched + executed decision) ==")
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

print("== V3 IL diff vs LIVE merged DLL c8742593 (token-normalized; must be lens-only) ==")
check("live DLL is the merged build c8742593", md5(LIVE_DLL) == EXPECTED["live_dll_md5"], md5(LIVE_DLL))
import shutil
shutil.copyfile(LIVE_DLL, BASE_DLL_IL)
shutil.copyfile(DLL, STAGED_DLL_IL)
check("IL-check copy of base DLL matches c8742593", md5(BASE_DLL_IL) == EXPECTED["live_dll_md5"])
check("IL-check copy of staged DLL matches build", md5(STAGED_DLL_IL) == EXPECTED["staged_dll_md5"])
check("0Harmony.dll present in ilcheck dir",
      os.path.exists(r"D:\temp\ilcheck\0Harmony.dll"))
for dll, out in ((BASE_DLL_IL, r"D:\temp\il_live.txt"), (STAGED_DLL_IL, r"D:\temp\il_staged.txt")):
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
check("no methods only-in-live", len(only_live) == 0)
check("IL-differing methods only in GameMod.RotatingLight",
      len(differing) > 0 and all(type_of(k) == "GameMod.RotatingLight" for k in differing),
      f"{len(differing)} differing")
check("only-in-staged methods only in GameMod.RotatingLight",
      len(only_staged) > 0 and all(type_of(k) == "GameMod.RotatingLight" for k in only_staged),
      f"{len(only_staged)} new methods")

print("== V4 live untouched ==")
live_md5 = md5(LIVE_DLL)
print(f"  live DLL MD5: {live_md5}")
check("live DLL is still c8742593", live_md5 == EXPECTED["live_dll_md5"], live_md5)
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
check("branch is rotator-lens-state", r.stdout.strip() == "rotator-lens-state")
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
    check("HEAD is the base commit dda1aae", head_commit == "dda1aae",
          head_commit)

print("== V6 lens identity from LIVE poc bundle (UnityPy) ==")
r = run([r"C:\Python314\python.exe", POC_PROBE])
print("  poc probe output:")
for line in r.stdout.splitlines():
    print("    " + line)
if r.stderr.strip():
    print("  poc probe stderr: " + r.stderr.strip()[:500])
check("poc probe exit 0", r.returncode == 0, f"rc={r.returncode}")
mesh = {}
slots = {}
for line in r.stdout.splitlines():
    m = re.match(r"MESH name=(\S+) submeshes=(\d+)", line)
    if m:
        mesh = {"name": m.group(1), "submeshes": int(m.group(2))}
    m = re.match(r"SLOT (\d+) mat=(\S+) tex=(\S+) emission=([\d.]+),([\d.]+),([\d.]+) keyword=(\S+)", line)
    if m:
        slots[int(m.group(1))] = {
            "mat": m.group(2), "tex": m.group(3),
            "emission": (float(m.group(4)), float(m.group(5)), float(m.group(6))),
            "keyword": m.group(7)}
check("mesh is mesh_prop_fixedrotatinglight02",
      mesh.get("name") == "mesh_prop_fixedrotatinglight02", str(mesh))
check("mesh has 4 submeshes", mesh.get("submeshes") == 4, str(mesh.get("submeshes")))
check("4 material slots", len(slots) == 4, f"got {len(slots)}")
for i in (0, 1, 2):
    check(f"slot {i} emission black (not the lens)",
          slots.get(i, {}).get("emission") == (0.0, 0.0, 0.0),
          str(slots.get(i)))
lens = slots.get(3, {})
check("slot 3 mat is mat_prop_fixedrotatinglight02_6",
      lens.get("mat") == "mat_prop_fixedrotatinglight02_6", str(lens.get("mat")))
check("slot 3 tex is prop_tex_yellowligthcc",
      lens.get("tex") == "prop_tex_yellowligthcc", str(lens.get("tex")))
check("slot 3 emission is 0.8,0.8,0.8 (near-white, why it reads white)",
      lens.get("emission") is not None and all(
          abs(c - 0.8) < 0.001 for c in lens["emission"]),
      str(lens.get("emission")))
check("slot 3 keyword is _EMISSION",
      lens.get("keyword") == "_EMISSION", str(lens.get("keyword")))

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} ({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
