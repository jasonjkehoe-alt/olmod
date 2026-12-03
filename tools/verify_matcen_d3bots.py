"""Verifier: staged matcen-D3-bots DLL is live + spawn graft only.
Checks:
  V1  Staged DLL exists; MD5/SHA256/size reported.
  V2  Reflection (probe .ps1): MatcenD3BotFix + 3 patch classes + 7
      helpers present; HarmonyAfter on the SpawnRobotFromMatcenPatch
      orders it AFTER MatcenSkinFix+SpawnRobotFromMatcenPatch (v1 skin
      runs first as fallback); v1 MatcenSkinFix + Rank 3 light-disable
      methods present; Swatter kSwatterHp == 500; FireDamage tunables ==
      D3 numbers; DoorSkinFix exemption UNCHANGED; feature types present.
  V2b Harness (compiled + run here): reflection binding vs the real
      Assembly-CSharp.dll, pure helpers executed on the real compiled
      DLL (PrefabNameFor / IsFxName / ShouldHideBody / ShouldHideFx /
      MaterialsMatchMesh), fail-open statics start empty.
  V3  IL diff vs the LIVE DLL (token-normalized nilhash): zero methods
      only-in-live; ZERO IL-differing methods (no existing method was
      touched); only-in-staged methods are exactly the 10 new
      MatcenD3BotFix methods. (Proves the DLL is live + graft only.)
  V3b IL text (behavior, not source): SpawnRobotFromMatcenPatch Postfix
      calls FindSpawnedRobot + FindMatch + PickSlot + GraftSquidBody and
      logs "d3mesh=1"; GraftSquidBody calls GameObject.SetActive (the
      hide) and AddComponent (the graft child); HideStockVisuals calls
      GetComponentsInChildren; SnapshotPrefabsPatch Prefix clears and
      indexes the snapshot dictionary.
  V4  Live untouched: live DLL / .sp (both locations) / zip (both) / poc
      windows still the known live values.
  V5  Git: branch matcen-d3bots; working tree is exactly
      MatcenD3BotFix.cs (new) + GameMod.csproj (+1 line) + this
      verifier + probe .ps1 + harness + the saved stock inventory (V7
      evidence); MatcenSkinFix.cs NOT modified; no converter changes;
      no upstream (local only, never pushed); HEAD is still the live
      baseline 2e85b4f. DoorProbe2 worktree
      (D:\\swatter-redo-olmod-wt) carries NO MatcenD3BotFix file and its
      csproj does not mention it (untouched by this job).
  V6  Positive FireDoor check: live .sp still carries SCRIPT_DOOR_OPEN
      wiring (parsed) + hash equality with the known live .sp.
  V7  Approach-A disk proof (re-run, not asserted from memory): the
      deployed poc's entity_enemy_RecoilB carries mesh_enemy_squid
      (9 submeshes) + 9 fi_mat_squid_* materials and NO Animator;
      the stock RecoilB (saved inventory, RecoilB section lines 60-263)
      has 29 single-submesh MeshFilters, 21 BoxColliders, 4 _fire_pos,
      1 Animator, every MeshRenderer materials(1)=mat_recoil_1r --
      i.e. there is no single body mesh to swap, which is why the hook
      grafts a child instead of swapping a MeshFilter.
Exit 0 iff every check passes.
"""
import hashlib, subprocess, sys, os, re

_HERE = os.path.dirname(os.path.abspath(__file__))
WT = r"D:\matcen-d3bots-olmod-wt"
DP2_WT = r"D:\swatter-redo-olmod-wt"
DLL = os.path.join(WT, r"GameMod\bin\Release\GameMod.dll")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
PROBE = os.path.join(_HERE, "verify_matcen_d3bots_probe.ps1")
HARNESS_CS = os.path.join(_HERE, "verify_matcen_d3bots_harness.cs")
HARNESS_EXE = r"D:\temp\verify_matcen_d3bots_harness.exe"
CSC = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
ILHASH = os.path.join(WT, r"tools\verify_fire_damage_nilhash.ps1")
CONV_TOOLS = r"D:\descent3-overload-converter\tools"
POC_SCRIPT = r"D:\temp\poc_squid_scoped.py"
STOCK_INV = os.path.join(_HERE, "stock_recoilb_inventory.txt")

EXPECTED = {
    "live_dll_md5": "1dcc8854e9410948ec8818f121122881",
    "live_dll_sha256": "0b985bf46de413182598e4cab463317b3132892a34a6760ad59921f560f9ec9f",
    "staged_dll_md5": "6a95edd77a20e8c259e9976f1316ad44",
    "staged_dll_sha256": "b2d57e1dc81553877239ee1451ce630def3cc59f99dcb85984d2a8d4ec326b6b",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5_prefix": "82e033aa",
    "live_poc_win_md5_prefix": "2c82cc91",
    "kSwatterHp": "500",
    "kFlamePropIndex": "3", "kDamageRadius": "1.2", "kDamageHeight": "12",
    "kDamagePerTick": "2", "kTickInterval": "0.5",
}

EXPECTED_ONLY_STAGED = {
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

print("== V1 staged DLL ==")
print(f"  path: {DLL}")
print(f"  exists: {os.path.exists(DLL)}")
if not os.path.exists(DLL):
    print("FAIL: DLL missing"); sys.exit(1)
print(f"  MD5: {md5(DLL)}")
print(f"  SHA256: {sha256(DLL)}")
print(f"  size: {os.path.getsize(DLL)}")
check("staged DLL MD5 is 6a95edd7...", md5(DLL) == EXPECTED["staged_dll_md5"], md5(DLL))
check("staged DLL SHA256 is b2d57e1d...", sha256(DLL) == EXPECTED["staged_dll_sha256"], sha256(DLL)[:16])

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
check("MatcenD3BotFix present", kv.get("HasMatcenD3BotFix") == "True")
for n in ("PrefabNameFor", "IsFxName", "ShouldHideBody", "ShouldHideFx",
          "MaterialsMatchMesh", "HideStockVisuals", "GraftSquidBody"):
    check(f"helper present: {n}", kv.get(f"Has{n}") == "True")
for tn in ("GameMod.MatcenD3BotFix+SnapshotPrefabsPatch",
           "GameMod.MatcenD3BotFix+LoadSidecarPatch2",
           "GameMod.MatcenD3BotFix+SpawnRobotFromMatcenPatch"):
    check(f"patch class present: {tn}", kv.get(f"HasType[{tn}]") == "True")
check("SpawnRobotFromMatcenPatch Postfix present", kv.get("HasSpawnPostfix") == "True")
check("SpawnRobotFromMatcenPatch Postfix sig (Vector3, Quaternion, Int32, Int32, RobotMatcen) -> Void",
      kv.get("SpawnPostfixSig", "") == "Void Postfix(UnityEngine.Vector3, UnityEngine.Quaternion, Int32, Int32, RobotMatcen)",
      kv.get("SpawnPostfixSig", ""))
check("SnapshotPrefabsPatch Prefix present", kv.get("HasSnapshotPrefix") == "True")
check("SnapshotPrefabsPatch Prefix sig injects Dictionary<Guid, Object>",
      "Dictionary`2[System.Guid,UnityEngine.Object]" in kv.get("SnapshotPrefixSig", ""),
      kv.get("SnapshotPrefixSig", ""))
check("LoadSidecarPatch2 Postfix present", kv.get("HasLoadSidecarPostfix") == "True")
check("HarmonyAfter attribute present on SpawnRobotFromMatcenPatch",
      kv.get("HarmonyAfterCount") == "1", f"got {kv.get('HarmonyAfterCount')}")
after = kv.get("HarmonyAfter.after", "") or kv.get("HarmonyAfter.After", "")
check("HarmonyAfter orders AFTER MatcenSkinFix+SpawnRobotFromMatcenPatch (v1 skin first)",
      "GameMod.MatcenSkinFix+SpawnRobotFromMatcenPatch" in after, after)
check("MatcenSkinFix present (v1 survives)", kv.get("HasMatcenSkinFix") == "True")
check("DisableMatcenLights present (Rank 3 survives)", kv.get("HasDisableMatcenLights") == "True")
check("ShouldDisableMatcenLight present (Rank 3 survives)", kv.get("HasShouldDisableMatcenLight") == "True")
for tn in ("GameMod.MatcenSkinFix+SnapshotClonesPatch",
           "GameMod.MatcenSkinFix+LoadSidecarPatch",
           "GameMod.MatcenSkinFix+SpawnRobotFromMatcenPatch"):
    check(f"v1 patch class present: {tn}", kv.get(f"HasType[{tn}]") == "True")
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

print("== V2b harness (compile + run vs real Assembly-CSharp.dll) ==")
if os.path.exists(HARNESS_CS):
    rc = run([CSC, "/nologo", f"/out:{HARNESS_EXE}", HARNESS_CS])
    print(f"  csc rc={rc.returncode}")
    if rc.stdout.strip():
        print("  csc stdout: " + rc.stdout.strip()[:300])
    if rc.stderr.strip():
        print("  csc stderr: " + rc.stderr.strip()[:300])
    check("harness compiles (csc rc=0)", rc.returncode == 0)
    if rc.returncode == 0:
        hr = run([HARNESS_EXE, DLL, MANAGED, os.path.join(WT, r"GameMod\bin\Release")])
        for line in hr.stdout.splitlines():
            print("    " + line)
        if hr.stderr.strip():
            print("  harness stderr: " + hr.stderr.strip()[:300])
        check("harness rc=0", hr.returncode == 0, f"rc={hr.returncode}")
        check("harness reports PASS", "HARNESS: PASS" in hr.stdout)
        m = re.search(r"HARNESS: PASS \((\d+)/(\d+) checks\)", hr.stdout)
        check("harness ran all its checks", m is not None and m.group(1) == m.group(2),
              m.group(0) if m else "no HARNESS line")
else:
    check("harness source present", False, HARNESS_CS)

print("== V3 IL diff vs LIVE DLL (token-normalized; must be MatcenD3BotFix-only) ==")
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
check("ZERO IL-differing methods (no existing method touched)", len(differing) == 0,
      "; ".join(differing))
check("only-in-staged methods are exactly the 10 new MatcenD3BotFix methods",
      set(only_staged) == EXPECTED_ONLY_STAGED,
      "; ".join(sorted(set(only_staged) ^ EXPECTED_ONLY_STAGED)))
check("all only-in-staged methods are MatcenD3BotFix",
      len(only_staged) > 0 and all(k.startswith("GameMod.MatcenD3BotFix") for k in only_staged))

print("== V3b IL text (behavior, not source) ==")
def il_text(dll, filt):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, filt])
    return rr.stdout
t = il_text(DLL, "MatcenD3BotFix+SpawnRobotFromMatcenPatch")
check("Spawn Postfix IL calls FindSpawnedRobot (v1 lookup)", "FindSpawnedRobot" in t,
      "not found in Postfix IL")
check("Spawn Postfix IL calls FindMatch (sidecar gate)", "FindMatch" in t,
      "not found in Postfix IL")
check("Spawn Postfix IL calls PickSlot (slot from robot_type)", "PickSlot" in t,
      "not found in Postfix IL")
check("Spawn Postfix IL calls GraftSquidBody", "GraftSquidBody" in t,
      "not found in Postfix IL")
check("Spawn Postfix IL logs 'd3mesh=1'", "d3mesh=1" in t, "log string not in IL text")
g = il_text(DLL, "MatcenD3BotFix::GraftSquidBody")
check("GraftSquidBody IL calls HideStockVisuals (the hide pass)", "HideStockVisuals" in g,
      "HideStockVisuals not in GraftSquidBody IL")
check("GraftSquidBody IL calls AddComponent (the graft child)", "AddComponent" in g,
      "AddComponent not in GraftSquidBody IL")
check("GraftSquidBody IL reads sharedMesh (poc mesh)", "sharedMesh" in g,
      "sharedMesh not in GraftSquidBody IL")
check("GraftSquidBody IL reads sharedMaterials (poc materials)", "sharedMaterials" in g,
      "sharedMaterials not in GraftSquidBody IL")
h = il_text(DLL, "MatcenD3BotFix::HideStockVisuals")
check("HideStockVisuals IL calls GetComponentsInChildren", "GetComponentsInChildren" in h,
      "not found in HideStockVisuals IL")
check("HideStockVisuals IL calls GameObject.SetActive (the hide)", "SetActive" in h,
      "SetActive not in HideStockVisuals IL")
s = il_text(DLL, "MatcenD3BotFix+SnapshotPrefabsPatch")
check("SnapshotPrefabsPatch Prefix IL clears the snapshot", "Clear" in s,
      "Clear not in Prefix IL")
check("SnapshotPrefabsPatch Prefix IL indexes the snapshot dict", "set_Item" in s,
      "set_Item not in Prefix IL")

print("== V4 live untouched ==")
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

print("== V5 git (OLMod worktree, local only) ==")
r = run(["git", "-C", WT, "branch", "--show-current"])
print(f"  branch: {r.stdout.strip()}")
check("branch is matcen-d3bots", r.stdout.strip() == "matcen-d3bots")
r = run(["git", "-C", WT, "status", "--short"])
print("  status:")
for line in r.stdout.splitlines():
    print("    " + line)
lines = [l for l in r.stdout.splitlines() if l.strip()]
changed = sorted(l.split(None, 1)[1] for l in lines)
check("working tree has exactly the graft files",
      changed == [
          "GameMod/GameMod.csproj",
          "GameMod/MatcenD3BotFix.cs",
          "tools/stock_recoilb_inventory.txt",
          "tools/verify_matcen_d3bots.py",
          "tools/verify_matcen_d3bots_harness.cs",
          "tools/verify_matcen_d3bots_probe.ps1"],
      "; ".join(lines))
r = run(["git", "-C", WT, "diff", "--numstat"])
print("  diff --numstat: " + r.stdout.strip().replace("\n", " | "))
check("GameMod.csproj diff is +1/-0",
      "1\t0\tGameMod/GameMod.csproj" in r.stdout, r.stdout.strip())
r = run(["git", "-C", WT, "diff", "--name-only"])
check("MatcenSkinFix.cs NOT modified", "GameMod/MatcenSkinFix.cs" not in r.stdout, r.stdout.strip())
check("DoorSkinFix.cs NOT modified", "GameMod/DoorSkinFix.cs" not in r.stdout, r.stdout.strip())
r = run(["git", "-C", WT, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"])
check("no upstream (local only, never pushed)", r.returncode != 0, r.stdout.strip() or "no upstream")
r = run(["git", "-C", WT, "log", "--oneline", "-1"])
print("  HEAD: " + r.stdout.strip())
check("HEAD is still the live baseline 2e85b4f", r.stdout.strip().startswith("2e85b4f"), r.stdout.strip())
r = run(["git", "-C", WT, "diff", "GameMod/GameMod.csproj"])
added = [l for l in r.stdout.splitlines() if l.startswith("+") and not l.startswith("+++")]
removed = [l for l in r.stdout.splitlines() if l.startswith("-") and not l.startswith("---")]
check("csproj diff adds only the MatcenD3BotFix.cs line",
      added == ['+    <Compile Include="MatcenD3BotFix.cs" />'] and removed == [],
      f"added={added} removed={removed}")
print("  DoorProbe2 worktree untouched check:")
r = run(["git", "-C", DP2_WT, "rev-parse", "HEAD"])
print(f"    DoorProbe2 HEAD: {r.stdout.strip()}")
dp2_csproj = os.path.join(DP2_WT, r"GameMod\GameMod.csproj")
dp2_file = os.path.join(DP2_WT, r"GameMod\MatcenD3BotFix.cs")
check("DoorProbe2 worktree has NO MatcenD3BotFix.cs", not os.path.exists(dp2_file))
if os.path.exists(dp2_csproj):
    txt = open(dp2_csproj, errors="replace").read()
    check("DoorProbe2 csproj does not mention MatcenD3BotFix", "MatcenD3BotFix" not in txt)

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

print("== V7 approach-A disk proof (re-run poc inventory + saved stock inventory) ==")
if os.path.exists(POC_SCRIPT):
    rr = run(["C:\\Python314\\python.exe", POC_SCRIPT], timeout=600)
    open(r"D:\temp\poc_scoped_rerun.txt", "w").write(rr.stdout)
    out = rr.stdout
    print(f"  poc script rc={rr.returncode} output lines={len(out.splitlines())}")
    if rr.stderr.strip():
        print("  poc script stderr: " + rr.stderr.strip()[:500])
    check("poc entity_enemy_RecoilB found", "entity_enemy_RecoilB NOT FOUND" not in out)
    m = re.search(r"MESH mesh_enemy_squid attrs:.*\n.*\nsubmesh count: (\d+)", out)
    check("mesh_enemy_squid has 9 submeshes", m is not None and m.group(1) == "9",
          m.group(0)[:120] if m else "no mesh_enemy_squid block")
    check("poc body MeshRenderer carries 9 fi_mat_squid_* materials",
          "materials(9)=['fi_mat_squid_0" in out and "fi_mat_squid_8" in out,
          "materials(9) line not found")
    check("poc RecoilB has NO Animator (nothing to animate)", "Animator" not in out,
          f"Animator lines: {out.count('Animator')}")
    check("poc RecoilB has _fire_pos0 and _fire_pos1",
          "_fire_pos0" in out and "_fire_pos1" in out)
    check("poc RecoilB root Transform is pos 0 scale 1.0 (vs stock root scale 1.08)",
          re.search(r"GO entity_enemy_RecoilB\n  - Transform pos=\(0\.0000, 0\.0000, 0\.0000\) scale=\(1\.0000, 1\.0000, 1\.0000\)", out) is not None)
else:
    print(f"  SKIP: poc script not found at {POC_SCRIPT}")
    check("poc inventory script present on DarkCort", False)
if os.path.exists(STOCK_INV):
    txt = open(STOCK_INV, errors="replace").read().splitlines()
    sec = txt[59:263]  # RecoilB section, lines 60-263 (1-based)
    sec_txt = "\n".join(sec)
    check("stock RecoilB section has 29 MeshFilters", sec_txt.count("MeshFilter") == 29,
          f"got {sec_txt.count('MeshFilter')}")
    check("stock RecoilB section has 21 BoxColliders", sec_txt.count("BoxCollider") == 21,
          f"got {sec_txt.count('BoxCollider')}")
    check("stock RecoilB section has 4 _fire_pos", sec_txt.count("_fire_pos") == 4,
          f"got {sec_txt.count('_fire_pos')}")
    check("stock RecoilB has exactly 1 Animator (on bot_Recoil_B)",
          sec_txt.count("Animator") == 1, f"got {sec_txt.count('Animator')}")
    check("stock RecoilB every MeshRenderer is materials(1)=mat_recoil_1r",
          sec_txt.count("MeshRenderer materials(1)") == 29 and "mat_recoil_1r" in sec_txt,
          f"materials(1) lines: {sec_txt.count('MeshRenderer materials(1)')}")
    print("  verdict: no single body mesh exists to swap -- the graft (hide")
    print("  stock visuals + add one D3SquidBody child) is the correct")
    print("  shape of approach A for this bot; a 1:1 MeshFilter swap is")
    print("  impossible on disk.")
else:
    print(f"  SKIP: stock inventory not found at {STOCK_INV}")
    check("saved stock inventory present", False)

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} ({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
