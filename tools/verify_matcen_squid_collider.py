"""Verifier: staged matcen-squid-collider DLL is merged build + collider fix only.
Checks:
  V1  Staged DLL exists; MD5/SHA256/size reported (expected: MD5
      4a1f28dd..., SHA-256 211c2af3..., the build of this worktree).
  V2  IL text (nilhash filter): GraftSquidBody reads the poc body's
      SphereCollider (GetComponent[SphereCollider] + get_center /
      get_radius / get_isTrigger), sets the graft child's layer
      (set_layer), and adds a SphereCollider (AddComponent +
      SphereCollider + set_center / set_radius / set_isTrigger);
      the spawn Postfix log line carries "collider=sphere".
  V2b Harness (compiled + run here):
      (a) the NEW hit-simulation harness vs the real staged DLL: matrix
          facts + C1-C8 (stock part HIT, _level_collider MISS, poc body
          HIT, graft-as-shipped MISS, graft-fixed HIT, no-layer-set
          MISS, enemy-proj sanity, symmetry) -- all must PASS.
      (b) the matcen 55/55 harness re-run vs the new DLL (regression:
          the fix must not disturb the graft helpers).
  V3  IL diff vs the LIVE merged DLL c8742593 (token-normalized
      nilhash): zero methods only-in-live, zero only-in-staged, and
      IL-differing is EXACTLY {GraftSquidBody, SpawnRobotFromMatcenPatch
      Postfix} (the log-line string lives in the Postfix). Proves the
      DLL is the merged build + the collider fix only.
  V4  Live untouched: live DLL still c8742593 (MD5 + SHA-256), both
      login-alarm WAVs still at the live path with their MD5s, .sp
      cbfcfe87 at BOTH locations (hash equality is the FireDoor proof),
      zips 82e033aa at BOTH, poc windows 2c82cc91.
  V5  Git: branch matcen-squid-collider; HEAD is dda1aae (the merge);
      working tree is exactly MatcenD3BotFix.cs (modified) + the new
      tools files; MatcenSkinFix.cs / DoorSkinFix.cs / FireDamage.cs /
      LoginAlarm.cs NOT modified; no upstream (local only, never push).
  V6  Matrix + poc re-verification from the shipped files
      (verify_matrix_poc.py, UnityPy): layer names, matrix rows, poc
      body collider values, stock _level_collider layer/isTrigger.
Exit 0 iff every check passes.
"""
import hashlib, subprocess, sys, os, re

_HERE = os.path.dirname(os.path.abspath(__file__))
WT = r"D:\matcen-collider-olmod-wt"
DLL = os.path.join(WT, r"GameMod\bin\Release\GameMod.dll")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
LIVE_DIR = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14"
SP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
SP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
ZIP_A = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
ZIP_B = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
POC_WIN = r"C:\ProgramData\Revival\Overload\poc\windows\poc"
HARNESS_CS = os.path.join(_HERE, "verify_matcen_squid_collider_harness.cs")
HARNESS_EXE = r"D:\temp\verify_matcen_squid_collider_harness.exe"
MATCEN_HARNESS_CS = os.path.join(_HERE, "verify_matcen_d3bots_harness.cs")
MATCEN_HARNESS_EXE = r"D:\temp\verify_matcen_d3bots_harness.exe"
CSC = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
ILHASH = os.path.join(_HERE, "verify_fire_damage_nilhash.ps1")
V6_SCRIPT = r"D:\temp\verify_matrix_poc.py"

EXPECTED = {
    "staged_dll_md5": "4a1f28dd7d9f530f53e97e2349cddd5d",
    "staged_dll_sha256": "211c2af32c2436703980ebddbb7474a6923831f18af30949f914693ffbd61665",
    "live_dll_md5": "c8742593b077fa21d479f9e5494ba6a0",
    "live_dll_sha256": "7bfe88b2726a8b2146febdb49e38847ff4d7d7eb252cbf40a2330e9bf778f523",
    "live_sp_md5": "cbfcfe870e6add089db11ea89780f8bc",
    "live_zip_md5_prefix": "82e033aa",
    "live_poc_win_md5_prefix": "2c82cc91",
    "siren_md5": "e482697503b0465452f44d77b66b7b32",
    "voice_md5": "8c4eec30ddb8e0b2616441820ac97604",
}

EXPECTED_DIFFERING = {
    "GameMod.MatcenD3BotFix::GraftSquidBody [System.Nullable`1[GameMod.MatcenD3BotFix+GraftCounts] GraftSquidBody(Robot, UnityEngine.GameObject)]",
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

def run(cmd, timeout=900, cwd=None):
    return subprocess.run(cmd, capture_output=True, text=True, timeout=timeout, cwd=cwd)

print("== V1 staged DLL ==")
print(f"  path: {DLL}")
print(f"  exists: {os.path.exists(DLL)}")
if not os.path.exists(DLL):
    print("FAIL: DLL missing"); sys.exit(1)
print(f"  MD5: {md5(DLL)}")
print(f"  SHA256: {sha256(DLL)}")
print(f"  size: {os.path.getsize(DLL)}")
check("staged DLL MD5 is 4a1f28dd...", md5(DLL) == EXPECTED["staged_dll_md5"], md5(DLL))
check("staged DLL SHA256 is 211c2af3...", sha256(DLL) == EXPECTED["staged_dll_sha256"], sha256(DLL)[:16])

print("== V2 IL text: GraftSquidBody adds a layer-11 sphere from the poc body ==")
def il_text(dll, filt):
    r = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll, filt])
    return r.stdout
graft_il = il_text(DLL, "MatcenD3BotFix::GraftSquidBody")
for token in ("SphereCollider", "set_layer", "GetComponent[SphereCollider]",
              "get_center", "set_center", "get_radius", "set_radius",
              "get_isTrigger", "set_isTrigger"):
    check(f"GraftSquidBody IL contains {token}", token in graft_il, token if token not in graft_il else "")
check("GraftSquidBody IL calls AddComponent", "AddComponent" in graft_il)
postfix_il = il_text(DLL, "SpawnRobotFromMatcenPatch::Postfix")
check("spawn Postfix IL logs collider=sphere", "collider=sphere" in postfix_il)

print("== V2b harness: hit simulation + matcen 55/55 regression ==")
rc = run([CSC, "/nologo", f"/out:{HARNESS_EXE}", HARNESS_CS])
print(f"  hit-sim harness csc rc={rc.returncode}")
if rc.stdout.strip():
    print("  csc stdout: " + rc.stdout.strip()[:300])
if rc.stderr.strip():
    print("  csc stderr: " + rc.stderr.strip()[:300])
check("hit-sim harness compiles (csc rc=0)", rc.returncode == 0)
if rc.returncode == 0:
    hr = run([HARNESS_EXE, DLL, MANAGED])
    for line in hr.stdout.splitlines():
        print("    " + line)
    if hr.stderr.strip():
        print("  harness stderr: " + hr.stderr.strip()[:300])
    check("hit-sim harness rc=0", hr.returncode == 0, f"rc={hr.returncode}")
    check("hit-sim harness reports PASS", "HARNESS: PASS" in hr.stdout)
    m = re.search(r"HARNESS: PASS \((\d+)/(\d+) checks\)", hr.stdout)
    check("hit-sim harness ran all its checks", m is not None and m.group(1) == m.group(2),
          m.group(0) if m else "no HARNESS line")
rc = run([CSC, "/nologo", f"/out:{MATCEN_HARNESS_EXE}", MATCEN_HARNESS_CS])
print(f"  matcen harness csc rc={rc.returncode}")
if rc.stdout.strip():
    print("  csc stdout: " + rc.stdout.strip()[:300])
if rc.stderr.strip():
    print("  csc stderr: " + rc.stderr.strip()[:300])
check("matcen harness compiles (csc rc=0)", rc.returncode == 0)
if rc.returncode == 0:
    hr = run([MATCEN_HARNESS_EXE, DLL, MANAGED, os.path.join(WT, r"GameMod\bin\Release")])
    for line in hr.stdout.splitlines():
        print("    " + line)
    if hr.stderr.strip():
        print("  harness stderr: " + hr.stderr.strip()[:300])
    check("matcen harness rc=0", hr.returncode == 0, f"rc={hr.returncode}")
    check("matcen harness reports PASS 55/55", "HARNESS: PASS (55/55 checks)" in hr.stdout)

print("== V3 IL diff vs LIVE merged DLL c8742593 (token-normalized) ==")
for dll, out in ((LIVE_DLL, r"D:\temp\il_live_collider.txt"), (DLL, r"D:\temp\il_staged_collider.txt")):
    rr = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ILHASH, dll])
    open(out, "w").write(rr.stdout)
def parse_il(p):
    d = {}
    for line in open(p):
        if " nil=" in line:
            k, v = line.rstrip("\n").split(" nil=", 1)
            d[k] = v
    return d
a = parse_il(r"D:\temp\il_live_collider.txt")
b = parse_il(r"D:\temp\il_staged_collider.txt")
only_live = set(a) - set(b)
only_staged = set(b) - set(a)
differing = set(k for k in a if k in b and a[k] != b[k])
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
check("only-in-live == 0", len(only_live) == 0, str(sorted(only_live)[:3]))
check("only-in-staged == 0", len(only_staged) == 0, str(sorted(only_staged)[:3]))
check("IL-differing is exactly {GraftSquidBody, spawn Postfix}", differing == EXPECTED_DIFFERING,
      str(sorted(differing)))

print("== V4 live untouched ==")
check("live DLL MD5 is c8742593...", md5(LIVE_DLL) == EXPECTED["live_dll_md5"], md5(LIVE_DLL))
check("live DLL SHA256 is 7bfe88b2...", sha256(LIVE_DLL) == EXPECTED["live_dll_sha256"], sha256(LIVE_DLL)[:16])
check("live siren WAV MD5", md5(os.path.join(LIVE_DIR, "ambsirenbredacrop.wav")) == EXPECTED["siren_md5"])
check("live voice WAV MD5", md5(os.path.join(LIVE_DIR, "voxl01endlevel.wav")) == EXPECTED["voice_md5"])
check("live .sp A MD5 is cbfcfe87...", md5(SP_A) == EXPECTED["live_sp_md5"], md5(SP_A))
check("live .sp B MD5 is cbfcfe87...", md5(SP_B) == EXPECTED["live_sp_md5"], md5(SP_B))
check("live zip A prefix 82e033aa", md5(ZIP_A).startswith(EXPECTED["live_zip_md5_prefix"]), md5(ZIP_A)[:8])
check("live zip B prefix 82e033aa", md5(ZIP_B).startswith(EXPECTED["live_zip_md5_prefix"]), md5(ZIP_B)[:8])
check("live poc windows prefix 2c82cc91", md5(POC_WIN).startswith(EXPECTED["live_poc_win_md5_prefix"]), md5(POC_WIN)[:8])

print("== V5 git state ==")
g = run(["git", "branch", "--show-current"], timeout=60, cwd=WT)
check("branch is matcen-squid-collider", g.stdout.strip() == "matcen-squid-collider", g.stdout.strip())
g = run(["git", "log", "--oneline", "-1"], timeout=60, cwd=WT)
check("HEAD is dda1aae (the merge)", g.stdout.strip().startswith("dda1aae"), g.stdout.strip())
g = run(["git", "status", "--porcelain"], timeout=60, cwd=WT)
print("  status:")
for line in g.stdout.splitlines():
    print("    " + line)
changed = set()
for line in g.stdout.splitlines():
    if len(line) > 3:
        changed.add(line[3:].strip())
expected_changed = {
    "GameMod/MatcenD3BotFix.cs",
    "tools/verify_matcen_squid_collider.py",
    "tools/verify_matcen_squid_collider_harness.cs",
    "tools/verify_matrix_poc.py",
    "tools/collider_layer_inventory.py",
    "tools/layer_matrix_inventory.py",
}
# NOTE: tools/verify_matcen_d3bots_harness.cs and
# tools/verify_fire_damage_nilhash.ps1 are already TRACKED at HEAD --
# the verifier runs those tracked copies, so they are NOT in the
# changed set.
check("working tree is exactly the fix + verifier files", changed == expected_changed,
      "extra=" + str(sorted(changed - expected_changed)) + " missing=" + str(sorted(expected_changed - changed)))
for f in ("GameMod/MatcenSkinFix.cs", "GameMod/DoorSkinFix.cs", "GameMod/FireDamage.cs",
          "GameMod/LoginAlarm.cs", "GameMod/RotatingLights.cs"):
    check(f"{f} NOT modified", f not in changed)
g = run(["git", "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"], timeout=60, cwd=WT)
check("branch has no upstream tracking branch (local only)", g.returncode != 0, g.stdout.strip())
g = run(["git", "branch", "-r", "--contains", "matcen-squid-collider"], timeout=60, cwd=WT)
check("branch not pushed to any remote", g.stdout.strip() == "", g.stdout.strip())

print("== V6 matrix + poc re-verification from shipped files ==")
r = run(["C:\\Python314\\python.exe", V6_SCRIPT], timeout=600)
for line in r.stdout.splitlines():
    print("    " + line)
if r.stderr.strip():
    print("  V6 stderr: " + r.stderr.strip()[:500])
check("V6 script rc=0", r.returncode == 0, f"rc={r.returncode}")
check("V6 reports PASS", "V6: PASS" in r.stdout)

print()
if fails:
    print(f"VERIFIER: FAIL ({len(fails)} failures)")
    for f in fails:
        print("  - " + f)
    sys.exit(1)
print("VERIFIER: PASS (0 failures)")
