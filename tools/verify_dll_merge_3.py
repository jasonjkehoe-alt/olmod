"""Verifier: merged DLL #3 is live 67843782 + the two Dec-3 follow-up
fixes, nothing else.
Jobs merged (both off 5467d2f, both OLMod local only):
  outdoor-rotator-white (8fd8664), firedamage-3x (9c5694a).
Checks:
  M1  Merged DLL exists; MD5/SHA256/size reported; staging copy identical.
  M2  Reflection (outdoor + matcen + alarm probes vs the merged DLL):
      every fix member present; kOutdoorColor == 1,1,1 (white);
      kDamagePerTick == 6 (3x); LensShouldBeRed + IsActiveNow EXECUTED
      in the DLL for all 8 combos each; alarm tunables unchanged;
      MatcenSkinFix / DisableMatcenLights / Swatter HP 500 survive;
      collider graft + lens members survive.
  M3  Fire-damage harness vs the merged DLL (6.0 expectation, jets-off
      0 damage, 48 geometry cases).
  M4  IL diff merged vs live 67843782 (token-normalized nilhash that
      dumps constructors, 0Harmony adjacent): 0 only-in-live,
      0 only-in-staged; IL-differing exactly the 3-method union
      (RotatingLight::.cctor + ApplyTickDamage + ScanJets); no
      DoorRemoveTest anywhere. Any extra differing method must classify
      as a compiler artifact (expected: none -- VS2022 MSBuild
      reproduces the 5467d2f baseline IL-identically).
  M5  IL text: live .cctor has 0.2 (old orange-red G), staged .cctor
      has none; FireDamagePatch text differs only by ldc.r4 2 -> 6 at
      exactly 3 use sites; GraftSquidBody still reads the poc
      SphereCollider / sets the layer / logs collider=sphere (merge #2
      content survives).
  M6  Live untouched: live DLL 67843782 (MD5 + SHA-256), both login-
      alarm WAVs at the live path, .sp cbfcfe87 both, zip 82e033aa
      both, poc 2c82cc91, c8742593 + 1dcc8854 backups intact.
  M7  Git: branch dll-merge-3-2026-12-03; both job commits + base
      5467d2f are ancestors; door-remove-test is NOT an ancestor;
      working tree clean; no upstream; no DoorRemoveTest string in
      GameMod/ sources (tools/ verifiers may name it in allowlist
      comments).
  M8  FireDoor wiring in live .sp (exactly 1 SCRIPT_DOOR_OPEN).
  M9  Staging dir: exactly GameMod.dll (code-only merge -- no WAVs);
      DLL hash == built DLL; no 0Harmony.dll.
Exit 0 iff every check passes. Run on DarkCort.
"""
import hashlib, shutil, subprocess, sys, os, re
sys.dont_write_bytecode = True  # keep the worktree clean (no tools/__pycache__)

_HERE = os.path.dirname(os.path.abspath(__file__))
WT = r"D:\dll-merge-3-2026-12-03-wt"
DLL = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
    WT, r"GameMod\bin\Release\GameMod.dll")
STAGED_DIR = r"C:\Users\admin\staging\dll-merge-3-2026-12-03"
STAGED_DLL = os.path.join(STAGED_DIR, "GameMod.dll")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
LIVE_DIR = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14"
IL_DIR = r"D:\temp\ilcheck-merge3"
BASE_DLL_IL = os.path.join(IL_DIR, "GameMod.dll")
STAGED_DLL_IL = os.path.join(IL_DIR, "GameMod-staged.dll")
HARMONY_SRC = r"D:\temp\ilcheck\0Harmony.dll"
BACKUP_1DCC8854 = r"D:\covertd-prop-door-deploy-backup\2026-12-03-dll-merge-deploy\GameMod.dll-1dcc8854"
BACKUP_C8742593 = r"D:\covertd-prop-door-deploy-backup\2026-12-03-dll-merge-2-deploy\GameMod.dll-c8742593"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
PROBE_OUTDOOR = os.path.join(_HERE, "verify_outdoor_rotator_probe.ps1")
PROBE_MATCEN = os.path.join(_HERE, "verify_matcen_d3bots_probe.ps1")
PROBE_ALARM = os.path.join(_HERE, "verify_login_alarm_probe.ps1")
ILHASH = os.path.join(_HERE, "verify_outdoor_rotator_nilhash.ps1")
FD_HARNESS = os.path.join(_HERE, "verify_fire_damage_harness.py")
PYTHON = r"C:\Python314\python.exe"
CSC = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"

EXPECTED = {
    "live_dll_md5": "678437824cd050f63cadd09dd686727b",
    "live_dll_sha256": "215c85edb916c0e9b756ffe21967d11ce6b655bfb43c27619eadbe5317846a6a",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5_prefix": "82e033aa",
    "live_poc_win_md5_prefix": "2c82cc91",
    "backup_1dcc8854_md5": "1dcc8854e9410948ec8818f121122881",
    "backup_c8742593_md5": "c8742593b077fa21d479f9e5494ba6a0",
    "siren_wav_md5": "e482697503b0465452f44d77b66b7b32",
    "voice_wav_md5": "8c4eec30ddb8e0b2616441820ac97604",
    "harmony_size": 909824,
    "kSwatterHp": "500",
    "kFlamePropIndex": "3", "kDamageRadius": "1.2", "kDamageHeight": "12",
    "kDamagePerTick": "6", "kTickInterval": "0.5",
    "kPrimaryConsolePos": "800.93,23.33,451.18",
    "kPrimaryGateRadius": "5", "kSearchRadius": "2",
    "kSirenFile": "ambsirenbredacrop.wav", "kVoiceFile": "voxl01endlevel.wav",
    "kSirenVolume": "1", "kVoiceVolume": "0.75", "kSirenMaxDistance": "150",
    "kLightRange": "70", "kLightSpotAngle": "60", "kLightIntensity": "2",
    "kDegreesPerSecond": "120", "kOutdoorMaxX": "650",
    "kLightColor": "1,0,0", "kOutdoorColor": "1,1,1",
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
# IsActiveNow(outdoor, loginLevel, alarmOn) -- executed in the DLL.
ACTIVE_TABLE = {
    "Active_FFF": "True",    # indoor, non-login level: on from t=0
    "Active_FFT": "True",
    "Active_FTF": "False",   # indoor, login level, alarm off: dark + still (control)
    "Active_FTT": "True",    # indoor, login level, alarm on: on + spinning
    "Active_TFF": "True",    # outdoor: on + spinning in EVERY state
    "Active_TFT": "True",
    "Active_TTF": "True",
    "Active_TTT": "True",
}
EXPECTED_DIFFERING_PAIRS = {
    ("GameMod.RotatingLight", ".cctor"),
    ("GameMod.FireDamagePatch", "ApplyTickDamage"),
    ("GameMod.FireDamagePatch", "ScanJets"),
}
JOB_COMMITS = {
    "outdoor-rotator-white": "8fd8664",
    "firedamage-3x": "9c5694a",
    "base dll-merge-2-2026-12-03": "5467d2f",
}
VERIFIER_COMMIT = "46ee24c"  # filled in after the first commit (see M7)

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

def run(cmd, timeout=900):
    return subprocess.run(cmd, capture_output=True, text=True, timeout=timeout)

def probe(ps1, dll):
    r = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ps1, dll])
    kv = {}
    for line in r.stdout.splitlines():
        if "=" in line and not line.startswith(" "):
            k, v = line.split("=", 1)
            kv[k.strip()] = v.strip()
    return kv, r.stdout, r.stderr

print("== M1 merged DLL ==")
print(f"  path: {DLL}")
print(f"  exists: {os.path.exists(DLL)}")
if not os.path.exists(DLL):
    print("FAIL: DLL missing"); sys.exit(1)
print(f"  MD5: {md5(DLL)}")
print(f"  SHA256: {sha256(DLL)}")
print(f"  size: {os.path.getsize(DLL)}")
check("staging copy is byte-identical to the built DLL",
      os.path.exists(STAGED_DLL) and md5(STAGED_DLL) == md5(DLL),
      md5(STAGED_DLL) if os.path.exists(STAGED_DLL) else "missing")

print("== M2 reflection (outdoor + matcen + alarm probes vs the merged DLL) ==")
print("  -- outdoor probe --")
kv, out, err = probe(PROBE_OUTDOOR, DLL)
for line in out.splitlines():
    print("    " + line)
if err.strip():
    print("  probe stderr: " + err.strip()[:500])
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
    check(f"outdoor/lens method/field {m}", kv.get(m) == "True", f"got {kv.get(m)}")
for k in ("kSirenFile", "kVoiceFile", "kSirenVolume", "kVoiceVolume",
          "kSirenMaxDistance", "kLightRange", "kLightSpotAngle",
          "kLightIntensity", "kDegreesPerSecond", "kOutdoorMaxX",
          "kLightColor", "kOutdoorColor", "kLensRed"):
    check(f"outdoor const {k} == {EXPECTED[k]}", kv.get(k) == EXPECTED[k], f"got {kv.get(k)}")
for k, want in LENS_TABLE.items():
    check(f"executed {k} == {want}", kv.get(k) == want, f"got {kv.get(k)}")
check("IsActiveNow executed (uninitialized instance built)",
      kv.get("HasUninitializedInstance") == "True", f"got {kv.get('HasUninitializedInstance')}")
for k, want in ACTIVE_TABLE.items():
    check(f"executed {k} == {want}", kv.get(k) == want, f"got {kv.get(k)}")
print("  -- matcen probe --")
kv2, out2, err2 = probe(PROBE_MATCEN, DLL)
for line in out2.splitlines():
    print("    " + line)
if err2.strip():
    print("  probe stderr: " + err2.strip()[:500])
check("MatcenD3BotFix present", kv2.get("HasMatcenD3BotFix") == "True")
for n in ("PrefabNameFor", "IsFxName", "ShouldHideBody", "ShouldHideFx",
          "MaterialsMatchMesh", "HideStockVisuals", "GraftSquidBody"):
    check(f"matcen helper present: {n}", kv2.get(f"Has{n}") == "True")
for tn in ("GameMod.MatcenD3BotFix+SnapshotPrefabsPatch",
           "GameMod.MatcenD3BotFix+LoadSidecarPatch2",
           "GameMod.MatcenD3BotFix+SpawnRobotFromMatcenPatch"):
    check(f"matcen patch class present: {tn}", kv2.get(f"HasType[{tn}]") == "True")
check("HarmonyAfter orders AFTER v1 MatcenSkinFix spawn patch",
      kv2.get("HarmonyAfterCount") == "1" and
      "GameMod.MatcenSkinFix+SpawnRobotFromMatcenPatch" in (
          kv2.get("HarmonyAfter.after", "") or kv2.get("HarmonyAfter.After", "")),
      kv2.get("HarmonyAfter.after", "") or kv2.get("HarmonyAfter.After", ""))
check("MatcenSkinFix present (v1 survives)", kv2.get("HasMatcenSkinFix") == "True")
check("DisableMatcenLights present (Rank 3 survives)", kv2.get("HasDisableMatcenLights") == "True")
check("Swatter kSwatterHp == 500", kv2.get("kSwatterHp") == EXPECTED["kSwatterHp"], f"got {kv2.get('kSwatterHp')}")
check("FireDamagePatch present (matcen probe cross-check)", kv2.get("HasFireDamagePatch") == "True")
for k in ("kFlamePropIndex", "kDamageRadius", "kDamageHeight", "kDamagePerTick", "kTickInterval"):
    check(f"FireDamage const {k} == {EXPECTED[k]}", kv2.get(k) == EXPECTED[k], f"got {kv2.get(k)}")
check("DoorSkinFix exemption still alien_door_01_glow",
      kv2.get("GlowMaterialName") == "alien_door_01_glow", f"got {kv2.get('GlowMaterialName')}")
print("  -- login-alarm probe --")
kv3, out3, err3 = probe(PROBE_ALARM, DLL)
for line in out3.splitlines():
    print("    " + line)
if err3.strip():
    print("  probe stderr: " + err3.strip()[:500])
check("LoginAlarmState present (alarm probe)", kv3.get("HasLoginAlarmState") == "True")
check("LoginAlarmAudio present (alarm probe)", kv3.get("HasLoginAlarmAudio") == "True")
check("TriggerBase login prefix present (alarm probe)", kv3.get("HasTriggerPrefix") == "True")
check("StartLevel login patch present (alarm probe)", kv3.get("HasStartLevelLoginAlarm") == "True")
check("RotatingLight present (alarm probe)", kv3.get("HasRotatingLight") == "True")
for m in ("HasPulseTriangle", "HasSetAlarm", "HasIsLoginLevel", "HasRestore",
          "HasStartSirenOn", "HasPlayVoiceover", "HasLoadClips",
          "HasIsOutdoorAt", "HasIsActiveNow"):
    check(f"alarm method {m}", kv3.get(m) == "True")
for k in ("kPrimaryConsolePos", "kPrimaryGateRadius", "kSearchRadius",
          "kSirenFile", "kVoiceFile", "kSirenVolume", "kVoiceVolume",
          "kSirenMaxDistance", "kLightRange", "kLightSpotAngle",
          "kLightIntensity", "kDegreesPerSecond", "kOutdoorMaxX",
          "kLightColor", "kOutdoorColor"):
    check(f"alarm const {k} == {EXPECTED[k]}", kv3.get(k) == EXPECTED[k], f"got {kv3.get(k)}")

print("== M3 fire-damage harness vs the merged DLL ==")
hr = run([PYTHON, FD_HARNESS, DLL])
for line in hr.stdout.splitlines():
    print("    " + line)
if hr.stderr.strip():
    print("  harness stderr: " + hr.stderr.strip()[:500])
check("fire-damage harness rc=0", hr.returncode == 0, f"rc={hr.returncode}")
check("fire-damage harness reports PASS", "HARNESS: PASS" in hr.stdout)
check("fire-damage harness ran the 6.0 const (12.0 HP/s per jet)",
      "12.0 HP/s per jet" in hr.stdout)
check("fire-damage harness jets-off case: 0 still damage",
      "0 still damage" in hr.stdout)

print("== M4 IL diff merged vs live 67843782 (token-normalized; union only) ==")
os.makedirs(IL_DIR, exist_ok=True)
shutil.copyfile(HARMONY_SRC, os.path.join(IL_DIR, "0Harmony.dll"))
shutil.copyfile(LIVE_DLL, BASE_DLL_IL)
shutil.copyfile(DLL, STAGED_DLL_IL)
check("IL-check copy of base DLL matches 67843782",
      os.path.exists(BASE_DLL_IL) and md5(BASE_DLL_IL) == EXPECTED["live_dll_md5"],
      md5(BASE_DLL_IL) if os.path.exists(BASE_DLL_IL) else "missing")
check("IL-check copy of staged DLL matches built DLL",
      os.path.exists(STAGED_DLL_IL) and md5(STAGED_DLL_IL) == md5(DLL),
      md5(STAGED_DLL_IL) if os.path.exists(STAGED_DLL_IL) else "missing")
check("0Harmony.dll present in ilcheck-merge3 dir",
      os.path.exists(os.path.join(IL_DIR, "0Harmony.dll"))
      and os.path.getsize(os.path.join(IL_DIR, "0Harmony.dll")) == EXPECTED["harmony_size"])
for dll, out in ((BASE_DLL_IL, r"D:\temp\il_merge3_live.txt"), (STAGED_DLL_IL, r"D:\temp\il_merge3_staged.txt")):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll])
    open(out, "w").write(rr.stdout)
def parse_il(p):
    d = {}
    for line in open(p):
        if " nil=" in line:
            k, v = line.rstrip("\n").split(" nil=", 1)
            d[k] = v
    return d
a = parse_il(r"D:\temp\il_merge3_live.txt")
b = parse_il(r"D:\temp\il_merge3_staged.txt")
only_live = set(a) - set(b)
only_staged = set(b) - set(a)
differing = [k for k in a if k in b and a[k] != b[k]]
print(f"  base methods={len(a)} merged methods={len(b)}")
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
def name_of(key):
    return key.split("::", 1)[1].split(" [", 1)[0]
def pair_of(key):
    return (type_of(key), name_of(key))
check("no methods only-in-live", len(only_live) == 0, "; ".join(sorted(only_live)[:5]))
check("no methods only-in-staged", len(only_staged) == 0, "; ".join(sorted(only_staged)))
check("no DoorRemoveTest anywhere in the merged dump",
      not any("DoorRemoveTest" in k for k in b),
      "; ".join(k for k in b if "DoorRemoveTest" in k)[:200])
diff_pairs = {pair_of(k) for k in differing}
check("IL-differing == exactly the 3-method union (.cctor + ApplyTickDamage + ScanJets)",
      diff_pairs == EXPECTED_DIFFERING_PAIRS and len(differing) == 3,
      "; ".join(sorted(f"{t}::{n}" for t, n in diff_pairs ^ EXPECTED_DIFFERING_PAIRS)))
extra = [k for k in differing if pair_of(k) not in EXPECTED_DIFFERING_PAIRS]
if extra:
    sys.path.insert(0, _HERE)
    import il_diff_classify as CL
    live_txt = CL.parse(r"D:\temp\il_merge3_live.txt")
    staged_txt = CL.parse(r"D:\temp\il_merge3_staged.txt")
    for k in extra:
        ok, reason = CL.classify(live_txt.get(k, ""), staged_txt.get(k, ""))
        check(f"extra differing method {k} classifies as compiler artifact", ok, reason)
else:
    print("  no extra differing methods -- nothing to classify (VS2022 baseline is clean)")

print("== M5 IL text (outdoor .cctor + fire const + merge #2 survival) ==")
def il_text(dll, filt):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, filt])
    return rr.stdout
def cctor_text(p):
    lines = open(p).read().splitlines()
    for i, line in enumerate(lines):
        if line.startswith("== GameMod.RotatingLight::.cctor"):
            return lines[i + 1] if i + 1 < len(lines) else ""
    return ""
for dll, out in ((BASE_DLL_IL, r"D:\temp\il_merge3_live_cctor.txt"), (STAGED_DLL_IL, r"D:\temp\il_merge3_staged_cctor.txt")):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, "cctor"])
    open(out, "w").write(rr.stdout)
live_cctor = cctor_text(r"D:\temp\il_merge3_live_cctor.txt")
staged_cctor = cctor_text(r"D:\temp\il_merge3_staged_cctor.txt")
print(f"  live .cctor has 0.2: {'0.2' in live_cctor}")
print(f"  staged .cctor has 0.2: {'0.2' in staged_cctor}")
check("live .cctor text contains 0.2 (old orange-red G)", "0.2" in live_cctor)
check("staged .cctor text has no 0.2 (white now)", "0.2" not in staged_cctor)
live_fd = il_text(BASE_DLL_IL, "FireDamagePatch")
staged_fd = il_text(STAGED_DLL_IL, "FireDamagePatch")
n_lit = live_fd.count("ldc.r4:2;")
check("live FireDamagePatch text has exactly 3 ldc.r4:2 use sites", n_lit == 3, f"got {n_lit}")
check("only token change in FireDamagePatch text is the float literal 2 -> 6",
      live_fd.replace("ldc.r4:2;", "ldc.r4:6;") == staged_fd)
g = il_text(STAGED_DLL_IL, "MatcenD3BotFix::GraftSquidBody")
for token in ("SphereCollider", "set_layer", "GetComponent[SphereCollider]",
              "get_center", "set_center", "get_radius", "set_radius",
              "get_isTrigger", "set_isTrigger"):
    check(f"GraftSquidBody IL contains {token}", token in g, token if token not in g else "")
check("GraftSquidBody IL calls AddComponent", "AddComponent" in g)
p = il_text(STAGED_DLL_IL, "SpawnRobotFromMatcenPatch::Postfix")
check("spawn Postfix IL logs collider=sphere", "collider=sphere" in p)

print("== M6 live untouched ==")
check("live DLL still 67843782", md5(LIVE_DLL) == EXPECTED["live_dll_md5"], md5(LIVE_DLL))
check("live DLL SHA256 still 215c85ed...", sha256(LIVE_DLL) == EXPECTED["live_dll_sha256"], sha256(LIVE_DLL)[:16])
check("live siren WAV MD5", md5(os.path.join(LIVE_DIR, "ambsirenbredacrop.wav")) == EXPECTED["siren_wav_md5"])
check("live voice WAV MD5", md5(os.path.join(LIVE_DIR, "voxl01endlevel.wav")) == EXPECTED["voice_wav_md5"])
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
check("1dcc8854 backup still intact (rollback path)",
      os.path.exists(BACKUP_1DCC8854) and md5(BACKUP_1DCC8854) == EXPECTED["backup_1dcc8854_md5"])
check("c8742593 backup still intact (merge-#2 rollback path)",
      os.path.exists(BACKUP_C8742593) and md5(BACKUP_C8742593) == EXPECTED["backup_c8742593_md5"])

print("== M7 git (merge branch, local only) ==")
r = run(["git", "-C", WT, "branch", "--show-current"])
print(f"  branch: {r.stdout.strip()}")
check("branch is dll-merge-3-2026-12-03", r.stdout.strip() == "dll-merge-3-2026-12-03")
r = run(["git", "-C", WT, "rev-parse", "--short", "HEAD"])
print(f"  HEAD: {r.stdout.strip()}")
rr = run(["git", "-C", WT, "merge-base", "--is-ancestor", VERIFIER_COMMIT, "HEAD"])
check(f"verifier commit {VERIFIER_COMMIT} is an ancestor of HEAD", rr.returncode == 0)
r = run(["git", "-C", WT, "status", "--porcelain"])
print("  status:")
for line in r.stdout.splitlines():
    print("    " + line)
check("working tree clean", r.stdout.strip() == "", r.stdout.strip()[:200])
for job, commit in JOB_COMMITS.items():
    rr = run(["git", "-C", WT, "merge-base", "--is-ancestor", commit, "HEAD"])
    check(f"job commit {job} ({commit}) is an ancestor of HEAD", rr.returncode == 0)
rr = run(["git", "-C", WT, "branch", "--list", "door-remove-test"])
has_drt_branch = rr.stdout.strip() != ""
print(f"  door-remove-test branch exists in this clone: {has_drt_branch}")
if has_drt_branch:
    rr = run(["git", "-C", WT, "merge-base", "--is-ancestor", "door-remove-test", "HEAD"])
    check("door-remove-test is NOT an ancestor of HEAD", rr.returncode != 0)
else:
    check("door-remove-test branch does not exist in this clone (nothing to leak)", True)
rr = run(["git", "-C", WT, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"])
check("no upstream (local only, never pushed)", rr.returncode != 0, rr.stdout.strip() or "no upstream")
rr = run(["git", "-C", WT, "grep", "-l", "DoorRemoveTest", "HEAD", "--", "GameMod"])
check("no DoorRemoveTest string in the merged GameMod sources (tools/ verifiers may name it in allowlist comments)", rr.stdout.strip() == "", rr.stdout.strip()[:200])
r = run(["git", "-C", WT, "log", "--oneline", "-6"])
print("  log:")
for line in r.stdout.splitlines():
    print("    " + line)

print("== M8 FireDoor wiring still present in live .sp ==")
sys.path.insert(0, _HERE)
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

print("== M9 staging dir ==")
names = sorted(os.listdir(STAGED_DIR)) if os.path.isdir(STAGED_DIR) else []
print(f"  staging files: {names}")
check("staging dir holds exactly GameMod.dll (code-only merge, no WAVs)",
      names == ["GameMod.dll"],
      "; ".join(names))
check("staging DLL == built DLL (MD5)", md5(STAGED_DLL) == md5(DLL),
      md5(STAGED_DLL) if os.path.exists(STAGED_DLL) else "missing")
check("staging DLL SHA256 == built DLL",
      sha256(STAGED_DLL) == sha256(DLL),
      sha256(STAGED_DLL)[:16] if os.path.exists(STAGED_DLL) else "missing")
check("no 0Harmony.dll in staging (GameMod.dll only)",
      not os.path.exists(os.path.join(STAGED_DIR, "0Harmony.dll")))

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} ({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
