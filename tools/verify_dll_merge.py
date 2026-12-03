"""Verifier: merged DLL is live 1dcc8854 + the four Dec-3 jobs, nothing else.
Jobs merged (all off 2e85b4f, all OLMod local only):
  matcen-d3bots (263590a), pickup-popin (ab86bbe),
  firedamage-persist (223a3e9), login-alarm (41f7174).
Checks:
  M1  Merged DLL exists; MD5/SHA256/size reported; staging copy identical.
  M2  Reflection (the four probe scripts vs the merged DLL): every job's
      types/methods/tunables present.
  M3  Matcen harness (compiled + run vs the merged DLL): 55/55.
  M4  Fire-damage harness vs the merged DLL: PASS (incl. jets-off case).
  M5  IL diff merged vs base 1dcc8854 (token-normalized nilhash):
      0 only-in-live; only-in-staged == exactly the union
      (10 MatcenD3BotFix + 1 PickupPopin + 27 login-alarm = 38);
      IL-differing == exactly the union (2 FireDamage + 3 RotatingLights
      = 5); no DoorRemoveTest anywhere. Any extra differing method is
      run through the il_diff_classify token rule and must classify as
      a compiler artifact (expected: none -- VS2022 MSBuild reproduces
      the 2e85b4f baseline IL-identically, per the login-alarm proof).
  M6  IL text (behavior): matcen spawn Postfix calls + graft/hide calls
      (same assertions as the matcen verifier's V3b).
  M7  Live untouched: live DLL 1dcc8854, .sp cbfcfe87 both, zip 82e033aa
      both, poc 2c82cc91.
  M8  Git: branch dll-merge-2026-12-03; all four job commits are
      ancestors; door-remove-test is NOT an ancestor; working tree
      clean; no upstream; no DoorRemoveTest string in GameMod/ sources
      (tools/ verifiers may name it in allowlist comments).
  M9  FireDoor wiring in live .sp (exactly 1 SCRIPT_DOOR_OPEN).
  M10 Staging dir: exactly GameMod.dll + 2 WAVs; DLL hash == built DLL;
      WAV MD5s == the login-alarm verified values; no 0Harmony.dll.
  M11 Pop-in positives: target resolves in the game assembly; exactly
      1 PickupPopin method in merged; DoorInRelevantSegment untouched.
Exit 0 iff every check passes. Run on DarkCort.
"""
import hashlib, subprocess, sys, os, re
sys.dont_write_bytecode = True  # keep the worktree clean (no tools/__pycache__)

_HERE = os.path.dirname(os.path.abspath(__file__))
WT = r"D:\dll-merge-2026-12-03-wt"
DLL = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
    WT, r"GameMod\bin\Release\GameMod.dll")
STAGED_DIR = r"C:\Users\admin\staging\dll-merge-2026-12-03"
STAGED_DLL = os.path.join(STAGED_DIR, "GameMod.dll")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
BASE_DLL_IL = r"D:\temp\ilcheck\GameMod.dll"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
PROBE_MATCEN = os.path.join(_HERE, "verify_matcen_d3bots_probe.ps1")
PROBE_POPIN = os.path.join(_HERE, "verify_pickup_popin_probe.ps1")
TARGET_POPIN = os.path.join(_HERE, "verify_pickup_popin_target.ps1")
PROBE_FIRE = os.path.join(_HERE, "verify_fire_damage_probe.ps1")
PROBE_ALARM = os.path.join(_HERE, "verify_login_alarm_probe.ps1")
ILHASH = os.path.join(_HERE, "verify_fire_damage_nilhash.ps1")
HARNESS_CS = os.path.join(_HERE, "verify_matcen_d3bots_harness.cs")
HARNESS_EXE = r"D:\temp\verify_dll_merge_matcen_harness.exe"
CSC = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
FIRE_HARNESS = os.path.join(_HERE, "verify_fire_damage_harness.py")

EXPECTED = {
    "live_dll_md5": "1dcc8854e9410948ec8818f121122881",
    "live_dll_sha256": "0b985bf46de413182598e4cab463317b3132892a34a6760ad59921f560f9ec9f",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5_prefix": "82e033aa",
    "live_poc_win_md5_prefix": "2c82cc91",
    "siren_wav_md5": "e482697503b0465452f44d77b66b7b32",
    "voice_wav_md5": "8c4eec30ddb8e0b2616441820ac97604",
    "kSwatterHp": "500",
    "kFlamePropIndex": "3", "kDamageRadius": "1.2", "kDamageHeight": "12",
    "kDamagePerTick": "2", "kTickInterval": "0.5",
    "kPrimaryConsolePos": "800.93,23.33,451.18",
    "kPrimaryGateRadius": "5", "kSearchRadius": "2",
    "kSirenFile": "ambsirenbredacrop.wav", "kVoiceFile": "voxl01endlevel.wav",
    "kSirenVolume": "1", "kVoiceVolume": "0.75", "kSirenMaxDistance": "150",
    "kLightRange": "70", "kLightSpotAngle": "60", "kLightIntensity": "2",
    "kDegreesPerSecond": "120", "kOutdoorMaxX": "650",
    "kLightColor": "1,0,0", "kOutdoorColor": "1,0.2,0",
}

EXPECTED_MATCEN_ONLY_STAGED = {
    "GameMod.MatcenD3BotFix::GraftSquidBody [System.Nullable`1[GameMod.MatcenD3BotFix+GraftCounts] GraftSquidBody(Robot, UnityEngine.GameObject)]",
    "GameMod.MatcenD3BotFix::HideStockVisuals [GraftCounts HideStockVisuals(Robot)]",
    "GameMod.MatcenD3BotFix::IsFxName [Boolean IsFxName(System.String)]",
    "GameMod.MatcenD3BotFix::MaterialsMatchMesh [Boolean MaterialsMatchMesh(Int32, UnityEngine.Material[])]",
    "GameMod.MatcenD3BotFix::PrefabNameFor [System.String PrefabNameFor(Overload.EnemyType)]",
    "GameMod.MatcenD3BotFix::ShouldHideBody [Boolean ShouldHideBody(System.String, Boolean)]",
    "GameMod.MatcenD3BotFix::ShouldHideFx [Boolean ShouldHideFx(System.String, Boolean, Boolean)]",
    "GameMod.MatcenD3BotFix+LoadSidecarPatch2::Postfix [Void Postfix(UserLevelLoader)]",
    "GameMod.MatcenD3BotFix+SnapshotPrefabsPatch::Prefix [Void Prefix(UserLevelLoader, System.Collections.Generic.Dictionary`2[System.Guid,UnityEngine.Object])]",
    "GameMod.MatcenD3BotFix+SpawnRobotFromMatcenPatch::Postfix [Void Postfix(UnityEngine.Vector3, UnityEngine.Quaternion, Int32, Int32, RobotMatcen)]",
}
EXPECTED_POPIN_ONLY_STAGED = {
    "GameMod.PickupPopin_RobotManager_ItemInRelevantSegment::Postfix [Void Postfix(Item, Boolean ByRef)]",
}
ALARM_NEW_PREFIXES = (
    "GameMod.LoginAlarm", "GameMod.RotatingLight",
    "GameMod.GameplayManager_StartLevel_RotatingLights",
    "GameMod.TriggerBase_OnTrigger_LoginAlarm",
    "GameMod.GameplayManager_StartLevel_LoginAlarm",
)
EXPECTED_DIFFERING_PAIRS = {
    ("GameMod.FireDamagePatch", "ApplyTickDamage"),
    ("GameMod.FireDamagePatch", "ScanJets"),
    ("GameMod.RotatingLight", "Start"),
    ("GameMod.RotatingLight", "Update"),
    ("GameMod.GameplayManager_StartLevel_RotatingLights", "PostfixInner"),
}
JOB_COMMITS = {
    "matcen-d3bots": "263590a",
    "pickup-popin": "ab86bbe",
    "firedamage-persist": "223a3e9",
    "login-alarm": "41f7174",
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

print("== M2 reflection (all four jobs vs the merged DLL) ==")
print("  -- matcen probe --")
kv, out, err = probe(PROBE_MATCEN, DLL)
for line in out.splitlines():
    print("    " + line)
if err.strip():
    print("  probe stderr: " + err.strip()[:500])
check("MatcenD3BotFix present", kv.get("HasMatcenD3BotFix") == "True")
for n in ("PrefabNameFor", "IsFxName", "ShouldHideBody", "ShouldHideFx",
          "MaterialsMatchMesh", "HideStockVisuals", "GraftSquidBody"):
    check(f"matcen helper present: {n}", kv.get(f"Has{n}") == "True")
for tn in ("GameMod.MatcenD3BotFix+SnapshotPrefabsPatch",
           "GameMod.MatcenD3BotFix+LoadSidecarPatch2",
           "GameMod.MatcenD3BotFix+SpawnRobotFromMatcenPatch"):
    check(f"matcen patch class present: {tn}", kv.get(f"HasType[{tn}]") == "True")
check("HarmonyAfter orders AFTER v1 MatcenSkinFix spawn patch",
      kv.get("HarmonyAfterCount") == "1" and
      "GameMod.MatcenSkinFix+SpawnRobotFromMatcenPatch" in (
          kv.get("HarmonyAfter.after", "") or kv.get("HarmonyAfter.After", "")),
      kv.get("HarmonyAfter.after", "") or kv.get("HarmonyAfter.After", ""))
check("MatcenSkinFix present (v1 survives)", kv.get("HasMatcenSkinFix") == "True")
check("DisableMatcenLights present (Rank 3 survives)", kv.get("HasDisableMatcenLights") == "True")
check("Swatter kSwatterHp == 500", kv.get("kSwatterHp") == EXPECTED["kSwatterHp"], f"got {kv.get('kSwatterHp')}")
check("FireDamagePatch present (matcen probe cross-check)", kv.get("HasFireDamagePatch") == "True")
for k in ("kFlamePropIndex", "kDamageRadius", "kDamageHeight", "kDamagePerTick", "kTickInterval"):
    check(f"FireDamage const {k} == {EXPECTED[k]}", kv.get(k) == EXPECTED[k], f"got {kv.get(k)}")
check("DoorSkinFix exemption still alien_door_01_glow",
      kv.get("GlowMaterialName") == "alien_door_01_glow", f"got {kv.get('GlowMaterialName')}")
print("  -- popin probe --")
kv2, out2, err2 = probe(PROBE_POPIN, DLL)
for line in out2.splitlines():
    print("    " + line)
check("PickupPopin patch class present", kv2.get("HasPickupPopinPatch") == "True")
check("PickupPopin HarmonyPatch attrs >= 1", kv2.get("HarmonyPatchAttrs", "0") >= "1")
target_lines = [l.strip() for l in out2.splitlines() if l.strip().startswith("HarmonyPatch(")]
check("PickupPopin HarmonyPatch targets RobotManager.ItemInRelevantSegment",
      any("RobotManager" in l and "ItemInRelevantSegment" in l for l in target_lines),
      "; ".join(target_lines))
check("PickupPopin Postfix present", kv2.get("HasPostfix") == "True")
check("PickupPopin Postfix sig (Item, Boolean ByRef)",
      "Item" in kv2.get("PostfixSignature", "") and "Boolean ByRef" in kv2.get("PostfixSignature", ""),
      kv2.get("PostfixSignature", ""))
print("  -- firedamage probe --")
kv3, out3, err3 = probe(PROBE_FIRE, DLL)
for line in out3.splitlines():
    print("    " + line)
check("FireDamagePatch present", kv3.get("HasFireDamagePatch") == "True")
check("FireDamage StartLevelPatch present", kv3.get("HasStartLevelPatch") == "True")
check("FireDamageTicker present", kv3.get("HasTicker") == "True")
check("FireDamage IsInColumn present", kv3.get("HasIsInColumn") == "True")
check("FireDamage ApplyTickDamage present", kv3.get("HasApplyTickDamage") == "True")
check("FireDamage ApplyTickDamage gates on activeSelf", kv3.get("HasActiveSelfGate") == "True",
      f"got {kv3.get('HasActiveSelfGate')}")
for k in ("kFlamePropIndex", "kDamageRadius", "kDamageHeight", "kDamagePerTick", "kTickInterval"):
    check(f"FireDamage const {k} == {EXPECTED[k]}", kv3.get(k) == EXPECTED[k], f"got {kv3.get(k)}")
print("  -- login-alarm probe --")
kv4, out4, err4 = probe(PROBE_ALARM, DLL)
for line in out4.splitlines():
    print("    " + line)
if err4.strip():
    print("  probe stderr: " + err4.strip()[:500])
check("LoginAlarmState present", kv4.get("HasLoginAlarmState") == "True")
check("LoginAlarmAudio present", kv4.get("HasLoginAlarmAudio") == "True")
check("TriggerBase login prefix present", kv4.get("HasTriggerPrefix") == "True")
check("StartLevel login patch present", kv4.get("HasStartLevelLoginAlarm") == "True")
check("RotatingLight present", kv4.get("HasRotatingLight") == "True")
for m in ("HasPulseTriangle", "HasSetAlarm", "HasIsLoginLevel", "HasRestore",
          "HasStartSirenOn", "HasPlayVoiceover", "HasLoadClips",
          "HasIsOutdoorAt", "HasIsActiveNow"):
    check(f"alarm method {m}", kv4.get(m) == "True")
for k in ("kPrimaryConsolePos", "kPrimaryGateRadius", "kSearchRadius",
          "kSirenFile", "kVoiceFile", "kSirenVolume", "kVoiceVolume",
          "kSirenMaxDistance", "kLightRange", "kLightSpotAngle",
          "kLightIntensity", "kDegreesPerSecond", "kOutdoorMaxX",
          "kLightColor", "kOutdoorColor"):
    check(f"alarm const {k} == {EXPECTED[k]}", kv4.get(k) == EXPECTED[k], f"got {kv4.get(k)}")

print("== M3 matcen harness (compile + run vs the merged DLL) ==")
rc = run([CSC, "/nologo", f"/out:{HARNESS_EXE}", HARNESS_CS])
print(f"  csc rc={rc.returncode}")
if rc.stdout.strip():
    print("  csc stdout: " + rc.stdout.strip()[:300])
if rc.stderr.strip():
    print("  csc stderr: " + rc.stderr.strip()[:300])
check("matcen harness compiles (csc rc=0)", rc.returncode == 0)
if rc.returncode == 0:
    hr = run([HARNESS_EXE, DLL, MANAGED, os.path.join(WT, r"GameMod\bin\Release")])
    for line in hr.stdout.splitlines():
        print("    " + line)
    if hr.stderr.strip():
        print("  harness stderr: " + hr.stderr.strip()[:300])
    check("matcen harness rc=0", hr.returncode == 0, f"rc={hr.returncode}")
    check("matcen harness reports PASS", "HARNESS: PASS" in hr.stdout)
    m = re.search(r"HARNESS: PASS \((\d+)/(\d+) checks\)", hr.stdout)
    check("matcen harness ran all its checks (55/55)", m is not None and m.group(1) == m.group(2) == "55",
          m.group(0) if m else "no HARNESS line")

print("== M4 fire-damage harness vs the merged DLL ==")
hr = run([sys.executable, FIRE_HARNESS, DLL], timeout=900)
for line in hr.stdout.splitlines():
    print("    " + line)
if hr.stderr.strip():
    print("  harness stderr: " + hr.stderr.strip()[:500])
check("fire-damage harness rc=0", hr.returncode == 0, f"rc={hr.returncode}")
check("fire-damage harness reports PASS", "HARNESS: PASS" in hr.stdout)

print("== M5 IL diff merged vs base 1dcc8854 (token-normalized; union only) ==")
check("IL-check copy of base DLL matches 1dcc8854",
      os.path.exists(BASE_DLL_IL) and md5(BASE_DLL_IL) == EXPECTED["live_dll_md5"],
      md5(BASE_DLL_IL) if os.path.exists(BASE_DLL_IL) else "missing")
for dll, out in ((BASE_DLL_IL, r"D:\temp\il_merge_live.txt"), (DLL, r"D:\temp\il_merge_staged.txt")):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll])
    open(out, "w").write(rr.stdout)
def parse_il(p):
    d = {}
    for line in open(p):
        if " nil=" in line:
            k, v = line.rstrip("\n").split(" nil=", 1)
            d[k] = v
    return d
a = parse_il(r"D:\temp\il_merge_live.txt")
b = parse_il(r"D:\temp\il_merge_staged.txt")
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
def pair_of(key):
    t = key.split("::", 1)[0]
    rest = key.split("::", 1)[1]
    name = rest.split(" [", 1)[0]
    return (t, name)
check("no methods only-in-live", len(only_live) == 0, "; ".join(sorted(only_live)[:5]))
check("no DoorRemoveTest anywhere in the merged dump",
      not any("DoorRemoveTest" in k for k in b),
      "; ".join(k for k in b if "DoorRemoveTest" in k)[:200])
matcen_new = {k for k in only_staged if k.startswith("GameMod.MatcenD3BotFix")}
popin_new = {k for k in only_staged if "PickupPopin" in k}
alarm_new = {k for k in only_staged if type_of(k).startswith(ALARM_NEW_PREFIXES)}
check("only-in-staged matcen part is exactly the 10 MatcenD3BotFix methods",
      matcen_new == EXPECTED_MATCEN_ONLY_STAGED,
      "; ".join(sorted(matcen_new ^ EXPECTED_MATCEN_ONLY_STAGED)))
check("only-in-staged popin part is exactly the 1 PickupPopin Postfix",
      popin_new == EXPECTED_POPIN_ONLY_STAGED,
      "; ".join(sorted(popin_new ^ EXPECTED_POPIN_ONLY_STAGED)))
check("only-in-staged alarm part is 27 methods, all alarm types",
      len(alarm_new) == 27 and all(
          type_of(k).startswith(ALARM_NEW_PREFIXES) for k in alarm_new),
      f"{len(alarm_new)} alarm methods")
check("only-in-staged == exactly the 38-method union (nothing else)",
      only_staged == matcen_new | popin_new | alarm_new and len(only_staged) == 38,
      f"total {len(only_staged)}")
diff_pairs = {pair_of(k) for k in differing}
check("IL-differing == exactly the 5-method union (2 FireDamage + 3 RotatingLights)",
      diff_pairs == EXPECTED_DIFFERING_PAIRS and len(differing) == 5,
      "; ".join(sorted(f"{t}::{n}" for t, n in diff_pairs ^ EXPECTED_DIFFERING_PAIRS)))
# Any differing method outside the known union must classify as a compiler
# artifact under the proven token rule (il_diff_classify.classify); expected: none.
extra = [k for k in differing if pair_of(k) not in EXPECTED_DIFFERING_PAIRS]
if extra:
    for dll, out in ((BASE_DLL_IL, r"D:\temp\il_merge_live_txt.txt"), (DLL, r"D:\temp\il_merge_staged_txt.txt")):
        rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, ""])
        open(out, "w").write(rr.stdout)
    sys.path.insert(0, _HERE)
    import il_diff_classify as CL
    live_txt = CL.parse(r"D:\temp\il_merge_live_txt.txt")
    staged_txt = CL.parse(r"D:\temp\il_merge_staged_txt.txt")
    for k in extra:
        ok, reason = CL.classify(live_txt.get(k, ""), staged_txt.get(k, ""))
        check(f"extra differing method {k} classifies as compiler artifact", ok, reason)
else:
    print("  no extra differing methods -- nothing to classify (VS2022 baseline is clean)")

print("== M6 IL text (matcen graft behavior on the merged DLL) ==")
def il_text(dll, filt):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, filt])
    return rr.stdout
t = il_text(DLL, "MatcenD3BotFix+SpawnRobotFromMatcenPatch")
check("Spawn Postfix IL calls FindSpawnedRobot", "FindSpawnedRobot" in t)
check("Spawn Postfix IL calls FindMatch", "FindMatch" in t)
check("Spawn Postfix IL calls PickSlot", "PickSlot" in t)
check("Spawn Postfix IL calls GraftSquidBody", "GraftSquidBody" in t)
check("Spawn Postfix IL logs 'd3mesh=1'", "d3mesh=1" in t)
g = il_text(DLL, "MatcenD3BotFix::GraftSquidBody")
check("GraftSquidBody IL calls HideStockVisuals", "HideStockVisuals" in g)
check("GraftSquidBody IL calls AddComponent", "AddComponent" in g)
check("GraftSquidBody IL reads sharedMesh", "sharedMesh" in g)
check("GraftSquidBody IL reads sharedMaterials", "sharedMaterials" in g)
h = il_text(DLL, "MatcenD3BotFix::HideStockVisuals")
check("HideStockVisuals IL calls GetComponentsInChildren", "GetComponentsInChildren" in h)
check("HideStockVisuals IL calls GameObject.SetActive", "SetActive" in h)
s = il_text(DLL, "MatcenD3BotFix+SnapshotPrefabsPatch")
check("SnapshotPrefabsPatch Prefix IL clears the snapshot", "Clear" in s)
check("SnapshotPrefabsPatch Prefix IL indexes the snapshot dict", "set_Item" in s)

print("== M7 live untouched ==")
check("live DLL still 1dcc8854", md5(LIVE_DLL) == EXPECTED["live_dll_md5"], md5(LIVE_DLL))
check("live DLL SHA256 still 0b985bf4...", sha256(LIVE_DLL) == EXPECTED["live_dll_sha256"], sha256(LIVE_DLL)[:16])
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

print("== M8 git (merge branch, local only) ==")
r = run(["git", "-C", WT, "branch", "--show-current"])
print(f"  branch: {r.stdout.strip()}")
check("branch is dll-merge-2026-12-03", r.stdout.strip() == "dll-merge-2026-12-03")
r = run(["git", "-C", WT, "status", "--porcelain"])
print("  status:")
for line in r.stdout.splitlines():
    print("    " + line)
check("working tree clean", r.stdout.strip() == "", r.stdout.strip()[:200])
r = run(["git", "-C", WT, "rev-parse", "--short", "HEAD"])
print(f"  HEAD: {r.stdout.strip()}")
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

print("== M9 FireDoor wiring still present in live .sp ==")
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

print("== M10 staging dir ==")
names = sorted(os.listdir(STAGED_DIR)) if os.path.isdir(STAGED_DIR) else []
print(f"  staging files: {names}")
check("staging dir holds exactly GameMod.dll + 2 WAVs",
      names == ["GameMod.dll", "ambsirenbredacrop.wav", "voxl01endlevel.wav"],
      "; ".join(names))
check("staging DLL == built DLL (MD5)", md5(STAGED_DLL) == md5(DLL),
      md5(STAGED_DLL) if os.path.exists(STAGED_DLL) else "missing")
check("staging siren WAV MD5 == verified e4826975...",
      md5(os.path.join(STAGED_DIR, "ambsirenbredacrop.wav")) == EXPECTED["siren_wav_md5"])
check("staging voice WAV MD5 == verified 8c4eec30...",
      md5(os.path.join(STAGED_DIR, "voxl01endlevel.wav")) == EXPECTED["voice_wav_md5"])
check("no 0Harmony.dll in staging (GameMod.dll + WAVs only)",
      not os.path.exists(os.path.join(STAGED_DIR, "0Harmony.dll")))

print("== M11 pop-in positives ==")
r = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", TARGET_POPIN])
tkv = {}
for line in r.stdout.splitlines():
    if "=" in line and not line.startswith(" "):
        k, v = line.split("=", 1)
        tkv[k.strip()] = v.strip()
for line in r.stdout.splitlines():
    print("    " + line)
check("RobotManager type resolves in game assembly", tkv.get("RobotManagerFound") == "True")
check("target RobotManager.ItemInRelevantSegment resolves (private static)",
      tkv.get("TargetFound") == "True")
check("target signature is Boolean ItemInRelevantSegment(Item)",
      tkv.get("TargetSignature", "") == "Boolean ItemInRelevantSegment(Item)",
      tkv.get("TargetSignature", ""))
pp_methods = [k for k in b if "PickupPopin" in k]
check("exactly 1 PickupPopin method in merged DLL", len(pp_methods) == 1, "; ".join(pp_methods))
check("DoorInRelevantSegment untouched (not in differing)",
      not any("DoorInRelevantSegment" in k for k in differing))

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} ({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
