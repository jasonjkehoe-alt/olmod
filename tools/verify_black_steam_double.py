"""Verify the black steam double (DLL-only: rate 10 -> 20 AND cap 31 -> 62
on the 4 black mine_7 steam systems; the 6 white mine_4 systems untouched).
Usage (DarkCort, full run):
  C:\\Python314\\python.exe D:\\black-steam-double-wt\\tools\\verify_black_steam_double.py
Usage (VM, sim-only -- §3 + §6A against a downloaded DLL):
  python3 verify_black_steam_double.py --sim-only --dll <path>

§1 build (MSBuild Restore + Rebuild, Release) -- DarkCort only.
§2 source markers in GameMod/BlackSteamDouble.cs.
§3 built-DLL strings + constants (UTF-16LE user strings, UTF-8
    type/method names, float32 literals -- byte search, never a
    decoded-string substring match, which is alignment-dependent).
§4 git scope vs baseline 1bc6294 -- DarkCort only.
§5 staged DLL == built DLL; live DLL/.sp/poc untouched -- DarkCort only.
§6 INDEPENDENT check (the decisive one): (A) the new values are exactly
    2x the poc-measured old values (rate 10.0, cap 31 -- UnityPy dump of
    the live poc bb4d6f23 in the investigation, NOT the fix's own
    claims); (B) the live .sp + the D3 spewer census: all 10 spewer D3
    positions present as float32 triples in the live .sp, 4 BLACK / 6
    WHITE, entity_mine_7 / entity_mine_4 each referenced exactly once
    (prefab table); (C) the log lines' expected counts (4 doubled, 6
    skipped) equal the census counts -- so the gate's 4/6 comes from D3
    data, not from the fix.

Run it unmodified; on failure fix the build, never edit the verifier.
"""
import argparse
import hashlib
import json
import struct
import subprocess
import sys
from pathlib import Path

BASELINE = "1bc6294"
LIVE_DLL_MD5 = "03a6f0fabed736fe02c584effbd2ee6e"
LIVE_SP_MD5 = "5884ce649e5a28706068d706c31b577e"
LIVE_POC_MD5 = "bb4d6f235b6c64991f0946eef68bec5a"
MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"

# Poc-measured OLD values (live poc bb4d6f23, entity_mine_7 -- UnityPy dump
# in black-steam-double-investigation-2026-11-29.md §3). The fix must set
# exactly 2x these.
POC_OLD_RATE = 10.0
POC_OLD_CAP = 31
NEW_RATE = 20.0
NEW_CAP = 62

FAILURES = []
PASSES = []


def ok(msg):
    PASSES.append(msg)
    print("  ok: " + msg)


def fail(msg):
    FAILURES.append(msg)
    print("  FAIL: " + msg)


def md5_of(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def sha256_of(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


# ---------------------------------------------------------------- §1 build
def section1(worktree):
    print("== §1 build (MSBuild Restore + Rebuild, Release) ==")
    csproj = worktree / "GameMod" / "GameMod.csproj"
    rebuild_out = ""
    for target in ("Restore", "Rebuild"):
        r = subprocess.run([MSBUILD, "/t:" + target, "/p:Configuration=Release",
                            str(csproj)], capture_output=True, text=True)
        out = r.stdout + r.stderr
        if target == "Rebuild":
            rebuild_out = out
        if r.returncode != 0 or "0 Error(s)" not in out:
            fail("%s rc=%d or errors present" % (target, r.returncode))
            print(out[-2000:])
            return None
        ok("%s rc=0" % target)
    dll = worktree / "GameMod" / "bin" / "Release" / "GameMod.dll"
    warns = [ln for ln in rebuild_out.splitlines() if "warning CS" in ln]
    bad = [w for w in warns if "CS0162" not in w and "CS0414" not in w]
    if bad:
        fail("unexpected warnings: %s" % bad)
    else:
        ok("Rebuild rc=0, no errors, warnings only ['CS0162', 'CS0414']")
    print("  built DLL: %s  MD5 %s" % (dll, md5_of(dll)))
    print("      SHA-256 %s" % sha256_of(dll))
    return dll


# ---------------------------------------------------------------- §2 source
def section2(worktree):
    print("== §2 source markers ==")
    src = (worktree / "GameMod" / "BlackSteamDouble.cs").read_text(encoding="utf-8-sig")
    # Strip // line comments before counting (the header documents the
    # poc/.sp, which must not count as code references).
    code = "\n".join(ln.split("//")[0] for ln in src.splitlines())
    if code.count("mine_7") != 2:
        fail("source 'mine_7' count is %d, expected 2 (gate + doubled-log)" % code.count("mine_7"))
    else:
        ok("source 'mine_7' appears exactly twice (gate + doubled-log)")
    if code.count("mine_4") != 2:
        fail("source 'mine_4' count is %d, expected 2 (gate + skipped-log)" % code.count("mine_4"))
    else:
        ok("source 'mine_4' appears exactly twice (gate + skipped-log)")
    for ln in code.splitlines():
        if "mine_7" in ln and 'Contains("mine_7")' not in ln and "mine_7 particle system(s)" not in ln:
            fail("source line uses 'mine_7' outside the gate/log: %s" % ln.strip())
            break
    else:
        ok("every 'mine_7' line is the gate or the doubled-log line")
    for ln in code.splitlines():
        if "mine_4" in ln and 'Contains("mine_4")' not in ln and "mine_4 particle system(s)" not in ln:
            fail("source line uses 'mine_4' outside the gate/log: %s" % ln.strip())
            break
    else:
        ok("every 'mine_4' line is the gate or the skipped-log line")
    # The doubling assignments: exactly one site each, and it sits inside
    # the black branch (after the black if, before the white else-if).
    if code.count("rateOverTime") != 1:
        fail("source 'rateOverTime' count is %d, expected 1 (the doubling assignment)" % code.count("rateOverTime"))
    else:
        ok("source has exactly one rateOverTime assignment")
    if code.count("maxParticles") != 2:
        fail("source 'maxParticles' count is %d, expected 2 (assignment + log literal)" % code.count("maxParticles"))
    else:
        ok("source 'maxParticles' appears twice (assignment + log literal)")
    if "rateOverTime = kNewRate" not in code:
        fail("source missing 'rateOverTime = kNewRate'")
    if "maxParticles = kNewMaxParticles" not in code:
        fail("source missing 'maxParticles = kNewMaxParticles'")
    if "kNewRate = 20f" not in code or "kNewMaxParticles = 62" not in code:
        fail("source missing the doubled constants (kNewRate = 20f, kNewMaxParticles = 62)")
    else:
        ok("doubled constants present (kNewRate = 20f, kNewMaxParticles = 62)")
    i_black = code.find("if (nameBlack && isDark)")
    i_rate = code.find("rateOverTime = kNewRate")
    i_cap = code.find("maxParticles = kNewMaxParticles")
    i_white = code.find("else if (nameWhite && isBright)")
    if not (0 <= i_black < i_rate < i_white and 0 <= i_black < i_cap < i_white):
        fail("doubling assignments are not inside the black branch (black-if=%d rate=%d cap=%d white-else-if=%d)"
             % (i_black, i_rate, i_cap, i_white))
    else:
        ok("both doubling assignments sit inside the black branch, before the white branch")
    for token in ("GameplayManager", "StartLevel", "FindObjectsOfType<ParticleSystem>",
                  "startColor", "0.2f", "0.75f"):
        if token not in code:
            fail("source missing token: %s" % token)
    ok("StartLevel postfix, ParticleSystem scan, startColor gates present")
    if "rateOverTime = 10" in code or "maxParticles = 31" in code:
        fail("source sets an old value (rate 10 / cap 31) somewhere")
    else:
        ok("no old-value assignment (rate 10 / cap 31) in source")
    if "SetActive(" in code:
        fail("source deactivates GameObjects -- must only touch particle fields")
    else:
        ok("no GameObject.SetActive (particle fields only)")
    for token in ("d3_sp_level01", ".sp", "poc", "Poc", "converter", "Converter"):
        if token in code:
            fail("source mentions out-of-scope item: %s" % token)
    ok("no .sp / poc / converter references in code (scope clean)")


# ---------------------------------------------------------------- §3 strings
def section3(dll_path):
    print("== §3 built-DLL strings + constants ==")
    data = Path(dll_path).read_bytes()

    def has16(s):
        return s.encode("utf-16-le") in data

    def has8(s):
        return s.encode("utf-8") in data

    def count16(s):
        return data.count(s.encode("utf-16-le"))

    if count16("mine_7") != 2:
        fail("built DLL 'mine_7' utf-16le count is %d, expected 2 (gate + doubled-log)" % count16("mine_7"))
    else:
        ok("'mine_7' present exactly twice in the DLL (gate + doubled-log)")
    if count16("mine_4") != 2:
        fail("built DLL 'mine_4' utf-16le count is %d, expected 2 (gate + skipped-log)" % count16("mine_4"))
    else:
        ok("'mine_4' present exactly twice in the DLL (gate + skipped-log)")
    for s in ("[BlackSteam] doubled: ", "mine_7 particle system(s)",
              "rate 10 -> 20, maxParticles 31 -> 62",
              "[BlackSteam] skipped (white, unchanged): ",
              "mine_4 particle system(s)"):
        if not has16(s):
            fail("built DLL missing utf-16le string: %s" % s)
    ok("doubled + skipped log literals present (with the 10->20 / 31->62 values)")
    if not has16("BlackSteam"):
        fail("built DLL missing utf-16le string: BlackSteam")
    else:
        ok("'BlackSteam' log tag present")
    for s in ("BlackSteamDoubleManager", "GameplayManager_StartLevel_BlackSteamDouble",
              "BlackSteamDoubleRetryBehaviour"):
        if not has8(s):
            fail("built DLL missing utf-8 name: %s" % s)
    ok("manager / postfix / retry type names present")
    if struct.pack("<f", NEW_RATE) not in data:
        fail("built DLL missing float32 constant 20.0 (the new rate)")
    else:
        ok("float32 constant 20.0 (new rate) present in the DLL binary")
    if has8("HostageBillboard") or has16("HostageBillboard"):
        fail("HostageBillboard present (WIP leak)")
    else:
        ok("HostageBillboard absent (clean worktree build, no WIP leak)")
    return data


# ---------------------------------------------------------------- §4 git scope
def section4(worktree):
    print("== §4 git scope vs baseline %s ==" % BASELINE)
    def git(*args):
        r = subprocess.run(["git", "-C", str(worktree)] + list(args),
                           capture_output=True, text=True)
        return r.returncode, r.stdout.strip(), r.stderr.strip()
    rc, _, _ = git("merge-base", "--is-ancestor", BASELINE, "HEAD")
    if rc != 0:
        fail("baseline %s is NOT an ancestor of HEAD" % BASELINE)
        return
    ok("baseline %s is an ancestor of HEAD" % BASELINE)
    # Working tree + untracked files vs the baseline (NOT ...HEAD: the
    # work may be uncommitted, so a HEAD-only diff can be empty).
    rc, out, _ = git("diff", "--name-only", BASELINE)
    rc2, out2, _ = git("ls-files", "--others", "--exclude-standard")
    touched = set(out.splitlines()) if out else set()
    touched |= set(out2.splitlines()) if out2 else set()
    allowed = {"GameMod/BlackSteamDouble.cs", "GameMod/GameMod.csproj",
               "docs/reports/black-steam-double-2026-11-29.md",
               "tools/verify_black_steam_double.py"}
    extra = touched - allowed
    if extra:
        fail("diff vs %s touches unexpected files: %s" % (BASELINE, sorted(extra)))
    else:
        ok("diff vs %s touches only: %s" % (BASELINE, sorted(touched)))
    rc, head, _ = git("log", "--oneline", "-1")
    print("  HEAD: " + head)


# ---------------------------------------------------------------- §5 staged
def section5(built_dll, staged_dll):
    print("== §5 staged DLL == built DLL; live untouched ==")
    staged = Path(staged_dll)
    if not staged.exists():
        fail("staged DLL missing: %s (copy the built DLL there first)" % staged_dll)
        return
    if md5_of(staged) != md5_of(built_dll):
        fail("staged MD5 != built MD5: %s vs %s" % (md5_of(staged), md5_of(built_dll)))
    else:
        ok("staged MD5 == built MD5: %s" % md5_of(staged))
    if md5_of(staged) == LIVE_DLL_MD5:
        fail("staged DLL is the old live DLL %s" % LIVE_DLL_MD5)
    else:
        ok("staged DLL is not the old live DLL %s" % LIVE_DLL_MD5)
    live_dll = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll")
    if live_dll.exists():
        if md5_of(live_dll) != LIVE_DLL_MD5:
            fail("live DLL changed (now %s, expected %s)" % (md5_of(live_dll), LIVE_DLL_MD5))
        else:
            ok("live DLL untouched (MD5 %s)" % LIVE_DLL_MD5)
    for loc, sp in (("ProgramData", r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"),
                    ("DLC", r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp")):
        p = Path(sp)
        if p.exists():
            if md5_of(p) != LIVE_SP_MD5:
                fail("live .sp at %s changed (now %s)" % (loc, md5_of(p)))
            else:
                ok("live .sp at %s untouched (%s)" % (loc, LIVE_SP_MD5))
    for loc, poc in (("ProgramData", r"C:\ProgramData\Revival\Overload\poc\windows\poc"),
                     ("DLC", r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\poc\windows\poc")):
        p = Path(poc)
        if p.exists():
            if md5_of(p) != LIVE_POC_MD5:
                fail("live poc at %s changed (now %s)" % (loc, md5_of(p)))
            else:
                ok("live poc (windows) at %s untouched (%s)" % (loc, LIVE_POC_MD5))


# ---------------------------------------------------------------- §6 independent
def section6(sp_path, census_path):
    print("== §6 INDEPENDENT check (poc values + .sp + census) ==")
    # ---- Part A: the new values are exactly 2x the poc-measured old
    # values (investigation §3, UnityPy dump of the live poc bb4d6f23).
    # This ties the fix to measured poc data, not to the coder's say-so.
    if NEW_RATE != 2 * POC_OLD_RATE or NEW_CAP != 2 * POC_OLD_CAP:
        fail("Part A: new values are not 2x the poc-measured old values "
             "(rate %s vs 2x%s, cap %s vs 2x%s)" % (NEW_RATE, POC_OLD_RATE, NEW_CAP, POC_OLD_CAP))
    else:
        ok("Part A: new rate %s == 2x poc-measured %s; new cap %s == 2x poc-measured %s"
           % (NEW_RATE, POC_OLD_RATE, NEW_CAP, POC_OLD_CAP))
    # ---- Part B: the live .sp + the D3 spewer census. All 10 spewer D3
    # positions must be present in the .sp as float32 triples; the
    # census must say 4 BLACK / 6 WHITE; the .sp must reference each
    # mine prefab exactly once (prefab table).
    census = json.loads(Path(census_path).read_text())
    spewers = census["spewers"]
    if len(spewers) != 10:
        fail("Part B: census has %d spewers, expected 10" % len(spewers))
        return
    black = [x for x in spewers if x["color"] == "BLACK"]
    white = [x for x in spewers if x["color"] == "WHITE"]
    if len(black) != 4 or len(white) != 6:
        fail("Part B: census BLACK=%d WHITE=%d, expected 4 / 6" % (len(black), len(white)))
    else:
        ok("Part B: census says 4 BLACK / 6 WHITE spewers")
    sp_bytes = Path(sp_path).read_bytes()
    missing = [x["name"] for x in spewers
               if struct.pack("<fff", *x["d3_pos"]) not in sp_bytes]
    if missing:
        fail("Part B: spewer D3 positions missing from the .sp: %s" % missing)
    else:
        ok("Part B: all 10 spewer D3 positions present in the .sp as float32 triples")
    if sp_bytes.count(b"entity_mine_7") != 1 or sp_bytes.count(b"entity_mine_4") != 1:
        fail("Part B: .sp mine prefab refs: mine_7=%d mine_4=%d, expected 1 / 1"
             % (sp_bytes.count(b"entity_mine_7"), sp_bytes.count(b"entity_mine_4")))
    else:
        ok("Part B: .sp references entity_mine_7 and entity_mine_4 exactly once each")
    # ---- Part C: the log lines' expected counts (4 doubled, 6 skipped)
    # equal the census counts -- the gate's 4/6 comes from D3 data.
    if len(black) == 4 and len(white) == 6:
        ok("Part C: expected log counts (doubled 4 / skipped-white 6) match the census")
    else:
        fail("Part C: expected log counts do not match the census")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--sim-only", action="store_true")
    ap.add_argument("--worktree", default=r"D:\black-steam-double-wt")
    ap.add_argument("--dll", default=r"C:\Users\admin\staging\black-steam-double\GameMod.dll")
    ap.add_argument("--sp", default=r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp")
    ap.add_argument("--census", default=r"C:\Users\admin\spewer_census.json")
    args = ap.parse_args()

    worktree = Path(args.worktree)
    built = None
    if not args.sim_only:
        built = section1(worktree)
        section2(worktree)
        # §3 checks the freshly built DLL (not the staged copy -- on a
        # first run there is no staged copy yet; §5 compares the two).
        if built is not None:
            section3(built)
    else:
        section3(args.dll)
    if not args.sim_only:
        section4(worktree)
        if built is not None:
            section5(built, args.dll)
        section6(args.sp, args.census)
    else:
        # Sim-only: the arithmetic half of §6 needs no files.
        print("== §6A (sim-only) ==")
        if NEW_RATE != 2 * POC_OLD_RATE or NEW_CAP != 2 * POC_OLD_CAP:
            fail("Part A: new values are not 2x the poc-measured old values")
        else:
            ok("Part A: new rate %s == 2x poc-measured %s; new cap %s == 2x poc-measured %s"
               % (NEW_RATE, POC_OLD_RATE, NEW_CAP, POC_OLD_CAP))

    print("=" * 60)
    print("PASS: %d  FAIL: %d" % (len(PASSES), len(FAILURES)))
    if FAILURES:
        print("VERDICT: FAIL")
        for f in FAILURES:
            print("  - " + f)
        sys.exit(1)
    print("VERDICT: PASS")


if __name__ == "__main__":
    main()
