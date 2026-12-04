"""Verifier: FIX-02 Phase 1 sky-rig gate (OLMod) is live merge #3
ab75a29f + exactly the new SkyLightGate file, nothing else.
Checks:
  V1  Live untouched: DLL ab75a29f (MD5 + SHA-256) at the Steam path;
      live .sp 1c47b247 (SHA-256) at both game locations.
  V2  Built DLL exists; MD5/SHA-256/size reported; staging copy identical.
  V3  Reflection probe vs the built DLL: SkyLightGate + StartLevel patch
      + ticker types present; tunables exact; IsSkyRigLight EXECUTED:
      all 7 live sky-rig records True, both fire-room records False,
      Decal samples False, all 5 near-misses False; IsTerrainCubeSize
      truth table 7/7; ShouldEnableSkyLights truth table 5/5.
  V3b Python control: the same matcher re-implemented in Python, run
      over ALL 169 Light components parsed from the live .sp on disk:
      matched == exactly the 7 sky-rig lights (positions/intensities
      listed), fire-room 2 excluded, other 160 excluded.
  V4  IL diff built vs live ab75a29f (token-normalized nilhash that
      dumps constructors, 0Harmony adjacent): 0 only-in-live,
      0 IL-differing, only-in-staged == exactly the 14 methods/ctors
      of the 3 new SkyLightGate types. Any other difference fails.
  V5  IL text: staged SkyLightGate IL contains the rig name string,
      FindSegmentContainingWorldPosition, IsTerrainCubeSize,
      m_player_ship, FindObjectsOfTypeAll.
  V6  Git: branch fix02-sky-gate-2026-12-03; 63a0f74 (live merge #3)
      is an ancestor of HEAD; working tree clean; no upstream
      (local only, never pushed); SkyLightGate.cs + csproj committed.
  V7  Staging dir holds exactly GameMod.dll; DLL hash == built DLL;
      no 0Harmony.dll.
Exit 0 iff every check passes. Run on DarkCort.
"""
import hashlib, shutil, subprocess, sys, os, re
sys.dont_write_bytecode = True  # keep the worktree clean (no tools/__pycache__)

_HERE = os.path.dirname(os.path.abspath(__file__))
WT = r"D:\fix02-sky-gate-wt"
DLL = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
    WT, r"GameMod\bin\Release\GameMod.dll")
STAGED_DIR = r"C:\Users\admin\staging\fix02-sky-gate-2026-12-03"
STAGED_DLL = os.path.join(STAGED_DIR, "GameMod.dll")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
IL_DIR = r"D:\temp\ilcheck-fix02"
BASE_DLL_IL = os.path.join(IL_DIR, "GameMod.dll")
STAGED_DLL_IL = os.path.join(IL_DIR, "GameMod-staged.dll")
HARMONY_BIN = os.path.join(WT, r"GameMod\bin\Release\0Harmony.dll")
HARMONY_SRC = r"D:\temp\ilcheck\0Harmony.dll"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
PROBE = os.path.join(_HERE, "verify_sky_gate_probe.ps1")
ILHASH = os.path.join(_HERE, "verify_outdoor_rotator_nilhash.ps1")
PYTHON = r"C:\Python314\python.exe"

EXPECTED = {
    "live_dll_md5": "ab75a29fc7cc8c8629adbb9ee7bc8839",
    "live_dll_sha256": "e837dde8c14147efdf2e5cbf8b75464c80c72b6c56dfef6f881e9b03f978630c",
    "live_sp_sha256": "1c47b247c256cda8969e5314bcff26431c2e80841ae7ca89bb21aee5eaf65e41",
    "harmony_size": 909824,
    "base_branch": "dll-merge-3-2026-12-03",
    "base_commit": "63a0f74",
    "branch": "fix02-sky-gate-2026-12-03",
}
# New types only: 12 methods/ctors, nothing else may appear or differ.
EXPECTED_ONLY_STAGED = {
    ("GameMod.SkyLightGate", "FmtVec"),
    ("GameMod.SkyLightGate", "FmtColor"),
    ("GameMod.SkyLightGate", "IsSkyRigLight"),
    ("GameMod.SkyLightGate", "IsTerrainCubeSize"),
    ("GameMod.SkyLightGate", "IsOutdoorSegment"),
    ("GameMod.SkyLightGate", "ShouldEnableSkyLights"),
    ("GameMod.SkyLightGate", "OnLevelLoaded"),
    ("GameMod.SkyLightGate", "Tick"),
    ("GameMod.SkyLightGate", "EnsureTicker"),
    ("GameMod.SkyLightGate", ".cctor"),
    ("GameMod.GameplayManager_StartLevel_SkyLightGate", "Postfix"),
    ("GameMod.GameplayManager_StartLevel_SkyLightGate", ".ctor"),
    ("GameMod.SkyGateTicker", "Update"),
    ("GameMod.SkyGateTicker", ".ctor"),
}
MATCH_TABLE = {
    "Match_Sky1": "True", "Match_Sky2": "True", "Match_Sky3": "True",
    "Match_Sky4": "True", "Match_Sky5": "True", "Match_Sky6": "True",
    "Match_SkyBounce": "True",
    "Match_FireOrange": "False", "Match_FireRed": "False",
    "Match_DecalPoint": "False", "Match_DecalSpot": "False",
    "Match_NearWrongName": "False", "Match_NearRange18": "False",
    "Match_NearHardShadow": "False", "Match_NearWhiteColor": "False",
    "Match_NearIntenOnly": "False",
    "Match_IntenNotMatched": "True",
}
CUBE_TABLE = {
    "Cube_16_8_16": "True", "Cube_15_7_15": "True", "Cube_17_9_17": "True",
    "Cube_14_8_16": "False", "Cube_16_10_16": "False",
    "Cube_20_10_20": "False", "Cube_0_0_0": "False",
}
GATE_TABLE = {
    "Gate_SegNeg1_OutdoorFalse": "True",
    "Gate_SegNeg1_OutdoorTrue": "True",
    "Gate_Seg5_OutdoorTrue": "True",
    "Gate_Seg5_OutdoorFalse": "False",
    "Gate_Seg0_OutdoorFalse": "False",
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

print("== V1 live untouched (DLL ab75a29f + .sp 1c47b247) ==")
check("live DLL still ab75a29f (MD5)", md5(LIVE_DLL) == EXPECTED["live_dll_md5"], md5(LIVE_DLL))
check("live DLL SHA256 still e837dde8...",
      sha256(LIVE_DLL) == EXPECTED["live_dll_sha256"], sha256(LIVE_DLL)[:16])
check("live .sp (ProgramData) still 1c47b247 (SHA256)",
      sha256(SP_A) == EXPECTED["live_sp_sha256"], sha256(SP_A)[:16])
check("live .sp (DLC) still 1c47b247 (SHA256)",
      sha256(SP_B) == EXPECTED["live_sp_sha256"], sha256(SP_B)[:16])

print("== V2 built DLL ==")
print(f"  path: {DLL}")
print(f"  exists: {os.path.exists(DLL)}")
if not os.path.exists(DLL):
    print("FAIL: DLL missing"); sys.exit(1)
print(f"  MD5: {md5(DLL)}")
print(f"  SHA256: {sha256(DLL)}")
print(f"  size: {os.path.getsize(DLL)}")
check("built DLL differs from live (new code present)", md5(DLL) != EXPECTED["live_dll_md5"])
check("staging copy is byte-identical to the built DLL",
      os.path.exists(STAGED_DLL) and md5(STAGED_DLL) == md5(DLL),
      md5(STAGED_DLL) if os.path.exists(STAGED_DLL) else "missing")

print("== V3 reflection probe vs the built DLL (matcher + gate executed) ==")
kv, out, err = probe(PROBE, DLL)
for line in out.splitlines():
    print("    " + line)
if err.strip():
    print("  probe stderr: " + err.strip()[:800])
check("SkyLightGate present", kv.get("HasSkyLightGate") == "True")
check("StartLevel patch present", kv.get("HasStartLevelPatch") == "True")
check("SkyGateTicker present", kv.get("HasSkyGateTicker") == "True")
check("SkyGateTicker derives MonoBehaviour",
      kv.get("SkyGateTickerBase", "") == "UnityEngine.MonoBehaviour")
for m in ("HasOnLevelLoaded", "HasTick", "HasIsSkyRigLight",
          "HasIsTerrainCubeSize", "HasIsOutdoorSegment",
          "HasShouldEnableSkyLights", "HasTickerUpdate"):
    check(f"method present: {m}", kv.get(m) == "True", f"got {kv.get(m)}")
check("kSkyRigLightName == entity_light_no_shadow",
      kv.get("kSkyRigLightName") == "entity_light_no_shadow", kv.get("kSkyRigLightName"))
check("kSkyRigRange == 150", kv.get("kSkyRigRange") == "150", kv.get("kSkyRigRange"))
check("kSkyRigColor == 1,0.96,0.9", kv.get("kSkyRigColor") == "1,0.96,0.9", kv.get("kSkyRigColor"))
check("kFireRoomLightName == entity_light_point",
      kv.get("kFireRoomLightName") == "entity_light_point", kv.get("kFireRoomLightName"))
check("kTickInterval == 0.25", kv.get("kTickInterval") == "0.25", kv.get("kTickInterval"))
for k, want in MATCH_TABLE.items():
    check(f"executed {k} == {want}", kv.get(k) == want, f"got {kv.get(k)}")
for k, want in CUBE_TABLE.items():
    check(f"executed {k} == {want}", kv.get(k) == want, f"got {kv.get(k)}")
for k, want in GATE_TABLE.items():
    check(f"executed {k} == {want}", kv.get(k) == want, f"got {kv.get(k)}")

print("== V3b python control: matcher over ALL live .sp Light components ==")
sys.path.insert(0, r"D:\emissive-rescue-p0-wt\tools")
import verify_emissive_rescue as ver
res = ver.material_emissions(SP_A)
sp = res["sp"]
gos = sp.get("game_objects", {})
comps = sp.get("components", {})
transforms = sp.get("transforms", {})

def py_match(name, rng, shadows, color):
    if name != "entity_light_no_shadow":
        return False
    if rng is None or abs(rng - 150.0) > 0.01:
        return False
    # shadows parses as {'__enum__': 'UnityEngine.LightShadows', 'value': 0}
    # (0 == None) or a bare 0/None.
    sh_val = shadows.get("value") if isinstance(shadows, dict) else shadows
    if sh_val not in (None, 0):
        return False
    if color is None or len(color) < 3:
        return False
    return (abs(color[0] - 1.0) <= 0.02 and abs(color[1] - 0.96) <= 0.02
            and abs(color[2] - 0.90) <= 0.02)

def pval(props, k):
    v = props.get(k)
    return v.get("value") if isinstance(v, dict) else v

matched, fire, other = [], [], []
n_lights = 0
for guid, comp in comps.items():
    if not (isinstance(comp, dict) and comp.get("type") == "Light"):
        continue
    n_lights += 1
    go = gos.get(comp.get("go_guid", ""), {})
    nm = go.get("name", "?") if isinstance(go, dict) else "?"
    props = comp.get("properties", {}) if isinstance(comp, dict) else {}
    rng = pval(props, "range")
    inten = pval(props, "intensity")
    col = pval(props, "color")
    sh = pval(props, "shadows")
    pos = None
    if isinstance(go, dict) and go.get("transform_guid"):
        tr = transforms.get(go["transform_guid"], {})
        pos = tr.get("position") if isinstance(tr, dict) else None
    rec = (nm, rng, inten, col, sh, pos)
    if py_match(nm, rng, sh, col):
        matched.append(rec)
    elif nm == "entity_light_point":
        fire.append(rec)
    else:
        other.append(rec)
print(f"  Light components in live .sp: {n_lights}")
print(f"  matched sky-rig: {len(matched)}")
for nm, rng, inten, col, sh, pos in matched:
    print(f"    {nm} range={rng} int={inten} color={col} pos={pos}")
print(f"  fire-room entity_light_point (excluded): {len(fire)}")
for nm, rng, inten, col, sh, pos in fire:
    print(f"    {nm} range={rng} int={inten} color={col} pos={pos}")
print(f"  other lights (excluded): {len(other)}")
check("live .sp has exactly 169 Light components", n_lights == 169, f"got {n_lights}")
check("python matcher finds exactly 7 sky-rig lights", len(matched) == 7,
      f"got {len(matched)}")
check("all 7 matched are range 150.0",
      all(m[1] == 150.0 for m in matched))
check("matched intensities are 6x 1.2 + 1x 0.5 (grid + bounce)",
      sorted([round(m[2], 2) for m in matched]) == [0.5, 1.2, 1.2, 1.2, 1.2, 1.2, 1.2],
      str(sorted([m[2] for m in matched])))
check("fire-room lights excluded (exactly 2, ranges 15/25)",
      len(fire) == 2 and sorted([f[1] for f in fire]) == [15.0, 25.0],
      f"got {len(fire)}")
check("other lights excluded (160)", len(other) == 160, f"got {len(other)}")

print("== V4 IL diff built vs live ab75a29f (token-normalized; new types only) ==")
os.makedirs(IL_DIR, exist_ok=True)
harm_src = HARMONY_BIN if os.path.exists(HARMONY_BIN) else HARMONY_SRC
shutil.copyfile(harm_src, os.path.join(IL_DIR, "0Harmony.dll"))
shutil.copyfile(LIVE_DLL, BASE_DLL_IL)
shutil.copyfile(DLL, STAGED_DLL_IL)
check("IL-check copy of base DLL matches ab75a29f",
      os.path.exists(BASE_DLL_IL) and md5(BASE_DLL_IL) == EXPECTED["live_dll_md5"],
      md5(BASE_DLL_IL) if os.path.exists(BASE_DLL_IL) else "missing")
check("IL-check copy of staged DLL matches built DLL",
      os.path.exists(STAGED_DLL_IL) and md5(STAGED_DLL_IL) == md5(DLL),
      md5(STAGED_DLL_IL) if os.path.exists(STAGED_DLL_IL) else "missing")
check("0Harmony.dll present in ilcheck dir",
      os.path.exists(os.path.join(IL_DIR, "0Harmony.dll"))
      and os.path.getsize(os.path.join(IL_DIR, "0Harmony.dll")) == EXPECTED["harmony_size"])
for dll, out in ((BASE_DLL_IL, r"D:\temp\il_fix02_live.txt"), (STAGED_DLL_IL, r"D:\temp\il_fix02_staged.txt")):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll])
    open(out, "w").write(rr.stdout)
def parse_il(p):
    d = {}
    for line in open(p):
        if " nil=" in line:
            k, v = line.rstrip("\n").split(" nil=", 1)
            d[k] = v
    return d
a = parse_il(r"D:\temp\il_fix02_live.txt")
b = parse_il(r"D:\temp\il_fix02_staged.txt")
only_live = set(a) - set(b)
only_staged = set(b) - set(a)
differing = [k for k in a if k in b and a[k] != b[k]]
print(f"  base methods={len(a)} staged methods={len(b)}")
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
check("no IL-differing methods (no existing method touched)", len(differing) == 0,
      "; ".join(sorted(differing)[:5]))
staged_pairs = {pair_of(k) for k in only_staged}
check("only-in-staged == exactly the 14 methods/ctors of the 3 new SkyLightGate types",
      staged_pairs == EXPECTED_ONLY_STAGED and len(only_staged) == 14,
      "; ".join(sorted(f"{t}::{n}" for t, n in staged_pairs ^ EXPECTED_ONLY_STAGED)))

print("== V5 IL text (staged SkyLightGate) ==")
def il_text(dll, filt):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, filt])
    return rr.stdout
g = il_text(STAGED_DLL_IL, "SkyLightGate")
for token in ("entity_light_no_shadow", "FindSegmentContainingWorldPosition",
              "IsTerrainCubeSize", "m_player_ship", "FindObjectsOfTypeAll",
              "entity_light_point"):
    check(f"SkyLightGate IL contains {token}", token in g)
check("SkyLightGate IL sets Light.enabled (the toggle)",
      "set_enabled" in g)

print("== V6 git (fix02 branch off live merge #3, local only) ==")
r = run(["git", "-C", WT, "branch", "--show-current"])
print(f"  branch: {r.stdout.strip()}")
check("branch is fix02-sky-gate-2026-12-03", r.stdout.strip() == EXPECTED["branch"])
r = run(["git", "-C", WT, "rev-parse", "--short", "HEAD"])
print(f"  HEAD: {r.stdout.strip()}")
rr = run(["git", "-C", WT, "merge-base", "--is-ancestor", EXPECTED["base_commit"], "HEAD"])
check(f"live merge-#3 commit {EXPECTED['base_commit']} is an ancestor of HEAD", rr.returncode == 0)
rr = run(["git", "-C", WT, "merge-base", "--is-ancestor", "63a0f74", "HEAD"])
check("63a0f74 is an ancestor of HEAD", rr.returncode == 0)
r = run(["git", "-C", WT, "status", "--porcelain"])
print("  status:")
for line in r.stdout.splitlines():
    print("    " + line)
check("working tree clean", r.stdout.strip() == "", r.stdout.strip()[:200])
rr = run(["git", "-C", WT, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"])
check("no upstream (local only, never pushed)", rr.returncode != 0, rr.stdout.strip() or "no upstream")
rr = run(["git", "-C", WT, "ls-files", "GameMod/SkyLightGate.cs", "GameMod/GameMod.csproj",
          "tools/verify_fix02_sky_gate.py", "tools/verify_sky_gate_probe.ps1"])
check("SkyLightGate.cs + csproj + verifier + probe are committed",
      sorted(rr.stdout.split()) == sorted(["GameMod/SkyLightGate.cs", "GameMod/GameMod.csproj",
          "tools/verify_fix02_sky_gate.py", "tools/verify_sky_gate_probe.ps1"]),
      rr.stdout.strip().replace("\n", ", "))
r = run(["git", "-C", WT, "log", "--oneline", "-4"])
print("  log:")
for line in r.stdout.splitlines():
    print("    " + line)

print("== V7 staging dir ==")
names = sorted(os.listdir(STAGED_DIR)) if os.path.isdir(STAGED_DIR) else []
print(f"  staging files: {names}")
check("staging dir holds exactly GameMod.dll (code-only job, no WAVs)",
      names == ["GameMod.dll"], "; ".join(names))
check("staging DLL == built DLL (MD5)", md5(STAGED_DLL) == md5(DLL),
      md5(STAGED_DLL) if os.path.exists(STAGED_DLL) else "missing")
check("staging DLL SHA256 == built DLL",
      sha256(STAGED_DLL) == sha256(DLL),
      sha256(STAGED_DLL)[:16] if os.path.exists(STAGED_DLL) else "missing")
check("no 0Harmony.dll in staging (GameMod.dll only)",
      not os.path.exists(os.path.join(STAGED_DIR, "0Harmony.dll")))

print(f"== VERIFIER: {'PASS' if not fails else 'FAIL'} ({len(fails)} failures: {fails}) ==")
sys.exit(1 if fails else 0)
