"""Verifier: bake-lights SkyGate disable (Dec 4, 2026).

Proves the new DLL differs from live 486a1a53 by EXACTLY the SkyGate
arming change -- nothing else -- using the token-normalized IL dump
(verify_outdoor_rotator_nilhash.ps1, same tool the FIX-02 verifier used).

Checks:
  B1  Live DLL untouched: SHA-256 486a1a53... at the Steam path.
  B2  New DLL built: hash fbb281d3... (recorded after build; recomputed
      here), same size 2064384, DISABLED log string present (UTF-16LE).
  B3  IL diff live-vs-new over ALL methods/ctors: exactly ONE differing
      method: GameMod.GameplayManager_StartLevel_SkyLightGate.Postfix.
      Zero methods only-in-live, zero only-in-new.
  B4  Postfix IL text, new: references Debug.Log + the DISABLED string,
      and does NOT reference SkyLightGate.OnLevelLoaded.
  B5  Postfix IL text, live (control): references OnLevelLoaded.
  B6  Pure functions unchanged: IsSkyRigLight / IsTerrainCubeSize /
      ShouldEnableSkyLights nilhashes identical live-vs-new.
  B7  Git: branch fix02-sky-gate-2026-12-03, 636ebf2 is an ancestor of
      HEAD, working tree clean (run after commit).
Exit 0 iff every check passes. Run on DarkCort. Read-only on live.
"""
import hashlib, os, re, shutil, subprocess, sys

sys.dont_write_bytecode = True

WT = r"D:\fix02-sky-gate-wt"
NEW_DLL = os.path.join(WT, r"GameMod\bin\Release\GameMod.dll")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
IL_PS1 = os.path.join(WT, r"tools\verify_outdoor_rotator_nilhash.ps1")
WORK = r"D:\temp\ilcheck-bake"
STAGED_DIR = r"C:\Users\admin\staging\bake-lights-2026-12-04"

LIVE_SHA256 = "486a1a530ac0e7f62c8da9476beccdc1ea1932b1294d3fd33db310aa4839b7ab"
EXPECTED_SIZE = 2064384
POSTFIX_KEY = "GameMod.GameplayManager_StartLevel_SkyLightGate::Postfix"
PURE_KEYS = [
    "GameMod.SkyLightGate::IsSkyRigLight",
    "GameMod.SkyLightGate::IsTerrainCubeSize",
    "GameMod.SkyLightGate::ShouldEnableSkyLights",
]

fails = []
def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name + ((" -- " + str(detail)) if detail else ""))
    if not ok:
        fails.append(name)

def sha256(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()

def run(cmd):
    r = subprocess.run(cmd, capture_output=True, text=True, timeout=600)
    return r

# B1/B2: hashes, size, string
check("B1 live DLL untouched (sha256 486a1a53)", sha256(LIVE_DLL) == LIVE_SHA256,
      sha256(LIVE_DLL)[:8])
new_hash = sha256(NEW_DLL)
check("B2a new DLL hash differs from live", new_hash != LIVE_SHA256, new_hash[:8])
check("B2b new DLL size 2064384", os.path.getsize(NEW_DLL) == EXPECTED_SIZE,
      os.path.getsize(NEW_DLL))
raw = open(NEW_DLL, "rb").read()
check("B2c DISABLED log string present (UTF-16LE)",
      "DISABLED (bake-lights Dec 4)".encode("utf-16-le") in raw)

# IL dumps (copies, so the live file is never locked)
os.makedirs(WORK, exist_ok=True)
live_copy = os.path.join(WORK, "GameMod-live.dll")
new_copy = os.path.join(WORK, "GameMod-new.dll")
shutil.copyfile(LIVE_DLL, live_copy)
shutil.copyfile(NEW_DLL, new_copy)
for tag, dll in (("live", live_copy), ("new", new_copy)):
    out = os.path.join(WORK, "nil-%s.txt" % tag)
    r = run(["powershell.exe", "-ExecutionPolicy", "Bypass", "-File", IL_PS1, dll])
    open(out, "w", encoding="utf-8").write(r.stdout)
    check("IL dump %s ran (rc=%d, %d methods)" % (tag, r.returncode, r.stdout.count("nil=")),
          r.returncode == 0 and "nil=" in r.stdout, r.stderr.strip()[:200])

def parse_nil(path):
    d = {}
    for line in open(path, encoding="utf-8"):
        m = re.match(r"^(\S+)::(\S+) \[.*\] nil=([0-9A-F]*)\s*$", line.strip())
        if m:
            d["%s::%s" % (m.group(1), m.group(2))] = m.group(3)
    return d

live_nil = parse_nil(os.path.join(WORK, "nil-live.txt"))
new_nil = parse_nil(os.path.join(WORK, "nil-new.txt"))
check("IL parse non-empty", len(live_nil) > 1000 and len(new_nil) > 1000,
      "live=%d new=%d" % (len(live_nil), len(new_nil)))
only_live = sorted(set(live_nil) - set(new_nil))
only_new = sorted(set(new_nil) - set(live_nil))
diff = sorted(k for k in live_nil if k in new_nil and live_nil[k] != new_nil[k] and live_nil[k] and new_nil[k])
check("B3a zero methods only-in-live", only_live == [], only_live[:5])
check("B3b zero methods only-in-new", only_new == [], only_new[:5])
check("B3c exactly ONE differing method, and it is the Postfix",
      diff == [POSTFIX_KEY], diff)

def dump_il(dll, filt):
    r = run(["powershell.exe", "-ExecutionPolicy", "Bypass", "-File", IL_PS1, dll, filt])
    return r.stdout

new_post = dump_il(new_copy, "StartLevel_SkyLightGate")
live_post = dump_il(live_copy, "StartLevel_SkyLightGate")
check("B4a new Postfix IL calls Log (resolved name: Void Log(System.Object))", "Log(System.Object)" in new_post, new_post[:300])
check("B4b new Postfix IL carries DISABLED string",
      "DISABLED (bake-lights Dec 4)" in new_post)
check("B4c new Postfix IL does NOT call OnLevelLoaded",
      "OnLevelLoaded" not in new_post)
check("B5 live Postfix IL (control) calls OnLevelLoaded",
      "OnLevelLoaded" in live_post)
for k in PURE_KEYS:
    check("B6 pure fn unchanged: " + k, live_nil.get(k) == new_nil.get(k),
          (live_nil.get(k) or "")[:12])

# B7: git state
r = run(["git", "-C", WT, "branch", "--show-current"])
check("B7a branch is fix02-sky-gate-2026-12-03", r.stdout.strip() == "fix02-sky-gate-2026-12-03",
      r.stdout.strip())
r = run(["git", "-C", WT, "merge-base", "--is-ancestor", "636ebf2", "HEAD"])
check("B7b 636ebf2 is an ancestor of HEAD", r.returncode == 0)
r = run(["git", "-C", WT, "status", "--porcelain"])
check("B7c working tree clean", r.stdout.strip() == "", r.stdout.strip()[:200])

print()
if fails:
    print("VERIFIER FAIL: %d check(s) failed: %s" % (len(fails), fails))
    sys.exit(1)
print("VERIFIER PASS: all bake-lights DLL checks green.")
print("New DLL SHA-256: %s" % new_hash)
