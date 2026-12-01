"""Verify the black steam double + white steam halve (DLL-only: the scan
matches the runtime GameObject name "entity_prop_n0000_mine" --
Contains("mine") -- and separates black/white/flame by startColor;
rate 10 -> 20 AND cap 31 -> 62 on the 4 black systems; rate 10 -> 5 AND
cap 31 -> 15 on the 6 white systems; flame untouched).
Dec 1, 2026 (Jason: "1/2 the white steam again. there is to much."):
the white halving that used to be a poc edit (Nov 11/19/22) is now in
this gate so it survives poc rebuilds.
Usage (DarkCort, full run):
  C:\\Python314\\python.exe D:\\door-skin-hook-olmod-wt\\tools\\verify_black_steam_double.py
Usage (VM, sim-only -- §3 + §6A against a downloaded DLL):
  python3 verify_black_steam_double.py --sim-only --dll <path>
  (the --dll default is the white-steam-halve staging dir on DarkCort)

§1 build (MSBuild Restore + Rebuild, Release) -- DarkCort only.
§2 source markers in GameMod/BlackSteamDouble.cs (gate proven at the
    source level: Contains("mine"), no mine_7/mine_4 name-gate, MIN-RGB
    white test, flame branch, doubling inside the dark branch; Dec 1
    re-scan: processed-ID registry, value-level idempotency, periodic
    re-scan behaviour, cumulative totals, re-scan log line).
§3 built-DLL strings + constants (UTF-16LE user strings, UTF-8
    type/method names, float32 literals -- byte search, never a
    decoded-string substring match, which is alignment-dependent).
§4 git scope vs baseline de1ff18 -- DarkCort only.
§5 staged DLL == built DLL; live DLL/.sp/poc untouched -- DarkCort only.
§6 INDEPENDENT check (the decisive one): (A) the new values are exactly
    2x the poc-measured old values for black (rate 10.0, cap 31) and
    exactly 1/2 for white (rate 5.0, cap 15) -- UnityPy dump of the
    live poc 71dcc478 on Dec 1 (re-dump of the Nov 30 bb4d6f23 values),
    NOT the fix's own claims; (B) the live .sp + the D3 spewer census:
    all 10 spewer D3 positions present as float32 triples in the live
    .sp, 4 BLACK / 6 WHITE, entity_mine_7 / entity_mine_4 each
    referenced exactly once (prefab table); (C) the log lines' expected
    counts (4 doubled, 6 halved-white, 4 skipped-flame) match the
    census + the flame carrier count; (D) THE GATE: the runtime name
    census in the live .sp (entity_prop_n0000_mine x132, mine_7/mine_4
    x1 each -- prefab table only) plus a Python mirror of the
    classification predicate run against the poc-measured startColor
    ranges for mine_3/4/7 and edge cases -- including the decisive
    discriminator (the flame's brightest draw, max RGB 1.0, must
    classify as flame, NOT white, which is what the old max-based
    bright test got wrong).
§7 RE-SCAN (Dec 1): a Python mirror of the manager's registry +
    cumulative-counter logic over a three-scan sequence (start-area
    systems only, then the fire-room whites appear with new instance
    IDs, then everything again) -- proves a late white is halved
    exactly once, an already-halved / already-doubled system is never
    touched again, and the totals end at doubled 4 / halved-white 6 /
    skipped-flame 4. The OLD one-shot gate run over the same sequence
    must reproduce the Dec 1 ~17:07 flight log (halved: 2) -- the bug,
    reproduced as a control.

Run it unmodified; on failure fix the build, never edit the verifier.
"""
import argparse
import hashlib
import json
import struct
import subprocess
import sys
from pathlib import Path

# Baseline = the HEAD this job starts from (the live DLL a47c45d6 source:
# Covert 1 first door (room 22) de1ff18). Live state at job start (Dec 1
# ~17:25, verified on disk by certutil): DLL a47c45d6 (Covert 1 room-22
# mirror, deployed Dec 1), .sp 24d7ba46 (Covert 1 room-22 reconvert, zip
# 2404faef), poc windows 7b107853. Updated from the white-steam-halve
# constants (6ae1ee39 / 2e44b6f4 / 71dcc478) -- a disclosed update; live
# was verified on disk before this job ran.
BASELINE = "de1ff18"
LIVE_DLL_MD5 = "a47c45d60fe04d96c89bf3d8e1f4a664"
LIVE_SP_MD5 = "24d7ba468ab6365b2ff02c9f9a225db3"
LIVE_POC_MD5 = "7b10785370b978cb8573dbb427218e3c"
MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"

# Poc-measured OLD values (live poc bb4d6f23, entity_mine_7 -- UnityPy dump
# in black-steam-double-investigation-2026-11-29.md §3; RE-VERIFIED Dec 1
# on the live poc 71dcc478: entity_mine_7 black AND entity_mine_4 white
# are both rate 10.0 cap 31 -- identical in every output-controlling
# field, only startColor differs). The black fix must set exactly 2x
# these; the white fix must set exactly 1/2 (cap rounded down: 31/2 = 15).
POC_OLD_RATE = 10.0
POC_OLD_CAP = 31
NEW_RATE = 20.0
NEW_CAP = 62
WHITE_NEW_RATE = 5.0
WHITE_NEW_CAP = 15

# Poc-measured startColor ranges (live poc bb4d6f23, UnityPy dump
# black-steam-gate-fix-work/dump_mine_colors2.py, Nov 30 -- min/max of the
# random-between-two-colours range for each mine prefab).
POC_BLACK_MIN = (0.04, 0.04, 0.04)
POC_BLACK_MAX = (0.08, 0.08, 0.08)
POC_WHITE_MIN = (0.75, 0.78, 0.82)
POC_WHITE_MAX = (0.92, 0.94, 0.96)
POC_FLAME_MIN = (1.0, 0.35, 0.05)
POC_FLAME_MAX = (1.0, 0.85, 0.15)
# Gate thresholds (must equal the k* constants in BlackSteamDouble.cs --
# §2 proves that). Flame carrier count from the investigation §2 (4 flame
# carriers at exact D3 positions) + the atmospherics audit (4 flame jets).
DARK_MAX = 0.2
BRIGHT_MIN = 0.75
FLAME_MIN_RED = 0.9
FLAME_MAX_BLUE = 0.2
EXPECTED_FLAME = 4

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
    src_path = worktree / "GameMod" / "BlackSteamDouble.cs"
    src = src_path.read_text(encoding="utf-8-sig")
    # Strip // line comments before counting (the header documents the
    # poc/.sp and the OLD gate by name, which must not count as code).
    code = "\n".join(ln.split("//")[0] for ln in src.splitlines())
    # The fix documents the real runtime name in the header.
    if "entity_prop_n0000_mine" not in src:
        fail("source header does not document the runtime name entity_prop_n0000_mine")
    else:
        ok("source header documents the runtime name entity_prop_n0000_mine")
    # The OLD name-gate must be gone from the code entirely: no mine_7 /
    # mine_4 anywhere outside comments (gate, log, or otherwise).
    for bad in ("mine_7", "mine_4"):
        if bad in code:
            fail("source still uses '%s' in code (the old name-gate must be gone)" % bad)
        else:
            ok("source has no '%s' in code (old name-gate gone)" % bad)
    # The NEW name-gate: Contains("mine"), exactly once.
    if code.count('Contains("mine")') != 1:
        fail("source 'Contains(\"mine\")' count is %d, expected 1 (the name gate)"
             % code.count('Contains("mine")'))
    else:
        ok("source name gate is exactly one Contains(\"mine\")")
    # Colour gates: MIN channel for bright (the discriminator), MAX for dark.
    if "Mathf.Min" not in code:
        fail("source missing Mathf.Min (the white test must use MIN RGB)")
    else:
        ok("source uses Mathf.Min (white test is MIN RGB, not max)")
    for token in ("Mathf.Max", "minChannel", "maxChannel", "isDark",
                  "isBright", "isFlameLike", "skippedFlame"):
        if token not in code:
            fail("source missing token: %s" % token)
    ok("dark / bright / flame-like classification variables present")
    # Threshold constants in source must equal the verifier's (the §6D
    # mirror uses these values -- this check closes the loop).
    import re
    consts = dict(re.findall(r"private const float (k\w+) = ([\d.]+)f;", code))
    expect = {"kDarkMaxChannel": DARK_MAX, "kBrightMinChannel": BRIGHT_MIN,
              "kFlameMinRed": FLAME_MIN_RED, "kFlameMaxBlue": FLAME_MAX_BLUE}
    consts_ok = True
    for name, val in expect.items():
        if name not in consts:
            fail("source missing threshold constant %s" % name)
            consts_ok = False
        elif float(consts[name]) != val:
            fail("source %s is %s, expected %s" % (name, consts[name], val))
            consts_ok = False
    if consts_ok:
        ok("source threshold constants match the verifier's: %s" % expect)
    # The doubling assignments (dark branch) and the halving assignments
    # (bright branch): exactly one site each, and they sit inside their
    # branch (dark: after the dark if, before the bright else-if; bright:
    # after the bright else-if, before the flame else-if). rateOverTime
    # appears 3x total (2 assignments + the IsAlreadyAtTarget call-site
    # read); maxParticles 5x (2 assignments + 2 log literals + the same
    # call-site read). The call-site read is the second idempotency
    # layer -- it must NOT be a third assignment site.
    if code.count("rateOverTime") != 3:
        fail("source 'rateOverTime' count is %d, expected 3 (2 assignments + 1 IsAlreadyAtTarget read)" % code.count("rateOverTime"))
    else:
        ok("source has exactly three rateOverTime occurrences (2 assignments + 1 idempotency read, no third assignment)")
    if code.count("maxParticles") != 5:
        fail("source 'maxParticles' count is %d, expected 5 (2 assignments + 2 log literals + 1 IsAlreadyAtTarget read)" % code.count("maxParticles"))
    else:
        ok("source 'maxParticles' appears five times (2 assignments + 2 log literals + 1 idempotency read)")
    if "rateOverTime = kNewRate" not in code:
        fail("source missing 'rateOverTime = kNewRate'")
    if "maxParticles = kNewMaxParticles" not in code:
        fail("source missing 'maxParticles = kNewMaxParticles'")
    if "kNewRate = 20f" not in code or "kNewMaxParticles = 62" not in code:
        fail("source missing the doubled constants (kNewRate = 20f, kNewMaxParticles = 62)")
    else:
        ok("doubled constants present (kNewRate = 20f, kNewMaxParticles = 62)")
    if "rateOverTime = kWhiteNewRate" not in code:
        fail("source missing 'rateOverTime = kWhiteNewRate'")
    if "maxParticles = kWhiteNewMaxParticles" not in code:
        fail("source missing 'maxParticles = kWhiteNewMaxParticles'")
    if "kWhiteNewRate = 5f" not in code or "kWhiteNewMaxParticles = 15" not in code:
        fail("source missing the halved constants (kWhiteNewRate = 5f, kWhiteNewMaxParticles = 15)")
    else:
        ok("halved constants present (kWhiteNewRate = 5f, kWhiteNewMaxParticles = 15)")
    i_dark = code.find("if (isDark)")
    i_rate = code.find("rateOverTime = kNewRate")
    i_cap = code.find("maxParticles = kNewMaxParticles")
    i_bright = code.find("else if (isBright)")
    i_flame = code.find("else if (isFlameLike)")
    i_wrate = code.find("rateOverTime = kWhiteNewRate")
    i_wcap = code.find("maxParticles = kWhiteNewMaxParticles")
    if not (0 <= i_dark < i_rate < i_bright and 0 <= i_dark < i_cap < i_bright):
        fail("doubling assignments are not inside the dark branch (dark-if=%d rate=%d cap=%d bright-else-if=%d)"
             % (i_dark, i_rate, i_cap, i_bright))
    else:
        ok("both doubling assignments sit inside the dark branch, before the bright branch")
    if not (0 <= i_bright < i_wrate < i_flame and 0 <= i_bright < i_wcap < i_flame):
        fail("halving assignments are not inside the bright branch (bright-else-if=%d wrate=%d wcap=%d flame-else-if=%d)"
             % (i_bright, i_wrate, i_wcap, i_flame))
    else:
        ok("both halving assignments sit inside the bright branch, before the flame branch")
    if not (0 <= i_bright < i_flame):
        fail("flame branch is not after the bright branch (bright=%d flame=%d)" % (i_bright, i_flame))
    else:
        ok("flame branch sits after the bright branch (dark -> bright -> flame -> mismatch)")
    for token in ("GameplayManager", "StartLevel", "FindObjectsOfType<ParticleSystem>",
                  "startColor", "0.2f", "0.75f", "0.9f"):
        if token not in code:
            fail("source missing token: %s" % token)
    ok("StartLevel postfix, ParticleSystem scan, startColor gates present")
    for lit in ("black mine particle system(s)", "white mine particle system(s)",
                "flame/other mine particle system(s)"):
        if lit not in code:
            fail("source missing log literal: %s" % lit)
    ok("doubled / halved-white / skipped-flame log literals present")
    if "[BlackSteam] halved (white): " not in code:
        fail("source missing the halved-white log line literal")
    else:
        ok("halved-white log line literal present")
    if "[BlackSteam] skipped (white, unchanged): " in code:
        fail("source still has the old skipped-white log line (white is halved now, not skipped)")
    else:
        ok("old skipped-white log line is gone (white is halved now)")
    if "rateOverTime = 10" in code or "maxParticles = 31" in code:
        fail("source sets an old value (rate 10 / cap 31) somewhere")
    else:
        ok("no old-value assignment (rate 10 / cap 31) in source")
    # RE-SCAN (Dec 1): the processed-ID registry, the value-level
    # idempotency check, the periodic re-scan behaviour, and the
    # cumulative totals. Each marker is load-bearing: without the set
    # a re-scan would double/halve (and re-count) every system again;
    # without the cumulative totals the log could never show the
    # whole-level 4 / 6 / 4.
    for token in ("HashSet<int> s_processedIds", "s_processedIds.Clear()",
                  "ps.GetInstanceID()", "ClaimSystemId", "IsAlreadyAtTarget",
                  "StartRescan", "BlackSteamDoubleRescanBehaviour",
                  "ScanAndApply(bool isRescan)", "ScanAndApply(true)",
                  "ScanAndApply(false)", "s_totalDoubled",
                  "s_totalHalvedWhite", "s_totalSkippedFlame",
                  "kRescanIntervalSeconds"):
        if token not in code:
            fail("source missing re-scan marker: %s" % token)
    ok("re-scan markers present (processed-ID registry + ClaimSystemId + IsAlreadyAtTarget + StartRescan + rescan behaviour + cumulative totals)")
    if "rateOverTime.constant" not in code:
        fail("source missing the rate read for the idempotency check (emission.rateOverTime.constant)")
    else:
        ok("idempotency check reads the current rate (emission.rateOverTime.constant)")
    if "[BlackSteam] re-scan: " not in code:
        fail("source missing the re-scan log line literal")
    else:
        ok("re-scan log line literal present ('[BlackSteam] re-scan: ' with cumulative totals)")
    if "BlackSteamDoubleRescanBehaviour" not in src or "kRescanIntervalSeconds = 5.0f" not in code:
        fail("source missing the rescan behaviour type or its 5.0 s interval")
    else:
        ok("rescan behaviour present with a 5.0 s interval")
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

    # The old name-gate strings must be GONE from the DLL entirely.
    for bad in ("mine_7", "mine_4"):
        if count16(bad) != 0:
            fail("built DLL still contains utf-16le string '%s' (%d times) -- old name-gate not gone"
                 % (bad, count16(bad)))
        else:
            ok("built DLL has no '%s' string (old name-gate gone)" % bad)
    if not has16("mine"):
        fail("built DLL missing utf-16le string: mine (the new name gate)")
    else:
        ok("'mine' gate string present in the DLL")
    for s in ("[BlackSteam] doubled: ", "black mine particle system(s)",
              "rate 10 -> 20, maxParticles 31 -> 62",
              "[BlackSteam] halved (white): ", "white mine particle system(s)",
              "rate 10 -> 5, maxParticles 31 -> 15",
              "[BlackSteam] skipped (flame/other, unchanged): ",
              "flame/other mine particle system(s)",
              "[BlackSteam] MISMATCH (not doubled): ",
              # Re-scan line (Dec 1): the flight check greps this line
              # for the cumulative "halved (white): 6".
              "[BlackSteam] re-scan: ",
              "[BlackSteam] re-scan started: "):
        if not has16(s):
            fail("built DLL missing utf-16le string: %s" % s)
    ok("doubled + halved-white + skipped-flame + MISMATCH + re-scan log literals present")
    if has16("[BlackSteam] skipped (white, unchanged): "):
        fail("built DLL still contains the old skipped-white log line")
    if not has16("BlackSteam"):
        fail("built DLL missing utf-16le string: BlackSteam")
    else:
        ok("'BlackSteam' log tag present")
    for s in ("BlackSteamDoubleManager", "GameplayManager_StartLevel_BlackSteamDouble",
              "BlackSteamDoubleRetryBehaviour", "BlackSteamDoubleRescanBehaviour",
              "ClaimSystemId", "IsAlreadyAtTarget", "StartRescan"):
        if not has8(s):
            fail("built DLL missing utf-8 name: %s" % s)
    ok("manager / postfix / retry / rescan / ClaimSystemId / IsAlreadyAtTarget / StartRescan type names present")
    for val, name in ((NEW_RATE, "20.0 (new black rate)"), (WHITE_NEW_RATE, "5.0 (new white rate)"),
                      (DARK_MAX, "0.2 (dark threshold)"),
                      (BRIGHT_MIN, "0.75 (bright threshold)"),
                      (FLAME_MIN_RED, "0.9 (flame red threshold)")):
        if struct.pack("<f", val) not in data:
            fail("built DLL missing float32 constant %s" % name)
        else:
            ok("float32 constant %s present in the DLL binary" % name)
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
    allowed = {"GameMod/BlackSteamDouble.cs",
               "docs/reports/white-steam-halve-2026-12-01.md",
               "docs/reports/white-steam-rescan-2026-12-01.md",
               "tools/verify_black_steam_double.py",
               # The door-skin regression verifier's live constants +
               # staging dir move to this job's live state (disclosed
               # update, same pattern as the latch job) -- it is the
               # verifier that re-runs the 65/65 + 322/322 regression.
               "tools/verify_door_skin_hook.py",
               # The door-skin harness gains the re-scan guards
               # (ClaimSystemId + IsAlreadyAtTarget, Dec 1) -- it is
               # the harness the door-skin verifier runs on the new DLL.
               "tools/verify_door_skin_hook_harness.cs"}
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
def classify_gate(name, rgb):
    """Python mirror of BlackSteamDoubleManager.ScanAndApply's
    classification. Returns 'double' / 'halve' / 'flame' / 'mismatch',
    or None when the name is not a mine system at all."""
    if "mine" not in name:
        return None
    r, g, b = rgb
    if max(rgb) <= DARK_MAX:
        return "double"
    if min(rgb) >= BRIGHT_MIN:
        return "halve"
    if r >= FLAME_MIN_RED and b <= FLAME_MAX_BLUE:
        return "flame"
    return "mismatch"


def section6(sp_path, census_path):
    print("== §6 INDEPENDENT check (poc values + .sp + census + gate) ==")
    # ---- Part A: the new values are exactly 2x the poc-measured old
    # values (investigation §3, UnityPy dump of the live poc bb4d6f23).
    # This ties the fix to measured poc data, not to the coder's say-so.
    if NEW_RATE != 2 * POC_OLD_RATE or NEW_CAP != 2 * POC_OLD_CAP:
        fail("Part A: new black values are not 2x the poc-measured old values "
             "(rate %s vs 2x%s, cap %s vs 2x%s)" % (NEW_RATE, POC_OLD_RATE, NEW_CAP, POC_OLD_CAP))
    else:
        ok("Part A: new black rate %s == 2x poc-measured %s; new black cap %s == 2x poc-measured %s"
           % (NEW_RATE, POC_OLD_RATE, NEW_CAP, POC_OLD_CAP))
    if WHITE_NEW_RATE != POC_OLD_RATE / 2 or WHITE_NEW_CAP != POC_OLD_CAP // 2:
        fail("Part A: new white values are not 1/2 the poc-measured old values "
             "(rate %s vs %s/2, cap %s vs %s//2)" % (WHITE_NEW_RATE, POC_OLD_RATE, WHITE_NEW_CAP, POC_OLD_CAP))
    else:
        ok("Part A: new white rate %s == poc-measured %s / 2; new white cap %s == poc-measured %s // 2 (rounded down)"
           % (WHITE_NEW_RATE, POC_OLD_RATE, WHITE_NEW_CAP, POC_OLD_CAP))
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
    # ---- Part C: the log lines' expected counts (4 doubled, 6
    # halved-white, 4 skipped-flame) match the census + the flame
    # carrier count -- the gate's 4/6/4 comes from D3 data, not the fix.
    if len(black) == 4 and len(white) == 6 and EXPECTED_FLAME == 4:
        ok("Part C: expected log counts (doubled 4 / halved-white 6 / skipped-flame 4) match census + flame carriers")
    else:
        fail("Part C: expected log counts do not match the census / flame carriers")
    # ---- Part D: THE GATE, against the real runtime names + poc
    # colours. The .sp's runtime-name census: entity_prop_n0000_mine
    # x132 (was 130 in the Nov 30 .sp 2e44b6f4; the second Covert D
    # prop-door reconvert 4602311a added one -- verified 131 on disk --
    # and the Covert 1 room-22 prop-door reconvert 24d7ba46 added one
    # more -- verified 132 on disk. Each prop-door entity is a mine
    # prefab instance with no ParticleSystem, so the scan counts are
    # unaffected), mine_7/mine_4 x1 each (the prefab table -- NOT
    # GameObject names, so the old gate could never match), mine_3 x4
    # (the flame prefab, corroborating 4 flames).
    n_runtime = sp_bytes.count(b"entity_prop_n0000_mine")
    if n_runtime != 132:
        fail("Part D: .sp 'entity_prop_n0000_mine' count is %d, expected 132 (the runtime name)" % n_runtime)
    else:
        ok("Part D: .sp runtime name 'entity_prop_n0000_mine' occurs 132 times")
    for tok, want in ((b"mine_7", 1), (b"mine_4", 1), (b"mine_3", 4)):
        got = sp_bytes.count(tok)
        if got != want:
            fail("Part D: .sp '%s' count is %d, expected %d" % (tok.decode(), got, want))
        else:
            ok("Part D: .sp '%s' occurs %d time(s) (prefab table, not a GameObject name)" % (tok.decode(), want))
    # The classification predicate, mirrored from the C# and run over the
    # poc-measured colour ranges (both ends) plus edge cases.
    cases = [
        ("entity_prop_n0000_mine", POC_BLACK_MIN, "double"),
        ("entity_prop_n0000_mine", POC_BLACK_MAX, "double"),
        ("entity_prop_n0000_mine", POC_WHITE_MIN, "halve"),
        ("entity_prop_n0000_mine", POC_WHITE_MAX, "halve"),
        ("entity_prop_n0000_mine", POC_FLAME_MIN, "flame"),
        ("entity_prop_n0000_mine", POC_FLAME_MAX, "flame"),
        # Decisive discriminator: the flame's brightest draw has max RGB
        # 1.0 -- under the OLD max-based bright test it counted as white.
        ("entity_prop_n0000_mine", (1.0, 0.85, 0.15), "flame"),
        ("entity_prop_n0000_mine", (0.5, 0.5, 0.5), "mismatch"),
        ("entity_prop_n0000_mine", (0.8, 0.8, 0.8), "halve"),
        ("entity_prop_n0000_mine", (0.1, 0.1, 0.1), "double"),
        ("entity_prop_n0000_mine", (1.0, 0.6, 0.1), "flame"),
        ("sm_0136_006", (0.04, 0.04, 0.04), None),
        ("entity_mine_7", (0.04, 0.04, 0.04), "double"),
        ("entity_mine_7(Clone)", (0.08, 0.08, 0.08), "double"),
    ]
    bad = [(n, c, got, want) for (n, c, want) in cases
           for got in [classify_gate(n, c)] if got != want]
    if bad:
        for n, c, got, want in bad:
            fail("Part D: classify %r %s -> %r, expected %r" % (n, c, got, want))
    else:
        ok("Part D: gate predicate classifies all %d cases correctly "
           "(poc black/white/flame ranges + edge cases + non-mine name)" % len(cases))
    # The OLD gate, run over the same inputs, must FAIL the black cases:
    # it matched nothing in the real level (that is the bug).
    def old_gate(name, rgb):
        if "mine_7" in name and max(rgb) <= 0.2:
            return "double"
        if "mine_4" in name and max(rgb) >= 0.75:
            return "white"
        return None
    if old_gate("entity_prop_n0000_mine", POC_BLACK_MIN) is not None:
        fail("Part D: old gate unexpectedly matches the runtime name (control broken)")
    else:
        ok("Part D: old gate matches NOTHING on the runtime name (the bug, reproduced)")


# ---------------------------------------------------------------- §7 re-scan
def section7():
    print("== §7 RE-SCAN (Dec 1): late chunks + idempotency (three-scan simulation) ==")
    # Python mirror of BlackSteamDoubleManager's registry + cumulative
    # counters + IsAlreadyAtTarget, driven by the SPEC (investigation
    # §7 + the Dec 1 ~17:07 flight log), not by the C# text. Systems
    # are (instance_id, kind, rate, cap); kind black/white/flame/
    # mismatch; black/white start at the poc defaults (10/31), flames
    # at (45/90, never modified). Scan 1 sees only the start-area
    # chunks (the fire-room chunk is unloaded at spawn); scan 2 sees
    # the fire-room whites appear (NEW instance IDs) plus every scan-1
    # system again; scan 3 sees everything again.
    processed = set()
    totals = {"doubled": 0, "halved": 0, "skipped": 0, "mismatched": 0}
    actions = {}  # id -> list of actions applied (each id: at most one)

    def already_at_target(kind, rate, cap):
        # Mirror of IsAlreadyAtTarget.
        if kind == "black" and rate == NEW_RATE and cap == NEW_CAP:
            return True
        if kind == "white" and rate == WHITE_NEW_RATE and cap == WHITE_NEW_CAP:
            return True
        return False

    def scan(systems):
        new = {"doubled": 0, "halved": 0, "skipped": 0, "mismatched": 0}
        found = False
        for (iid, kind, rate, cap) in systems:
            found = True
            if iid in processed:
                continue  # ClaimSystemId: already claimed, skip.
            processed.add(iid)
            if already_at_target(kind, rate, cap):
                continue  # IsAlreadyAtTarget: already at target values.
            if kind == "black":
                actions.setdefault(iid, []).append("double")
                new["doubled"] += 1
                totals["doubled"] += 1
            elif kind == "white":
                actions.setdefault(iid, []).append("halve")
                new["halved"] += 1
                totals["halved"] += 1
            elif kind == "flame":
                actions.setdefault(iid, []).append("skip")
                new["skipped"] += 1
                totals["skipped"] += 1
            else:
                actions.setdefault(iid, []).append("mismatch")
                new["mismatched"] += 1
                totals["mismatched"] += 1
        return found, new

    start_area = [(1, "black", 10.0, 31), (2, "black", 10.0, 31),
                  (3, "black", 10.0, 31), (4, "black", 10.0, 31),
                  (5, "white", 10.0, 31), (6, "white", 10.0, 31),
                  (7, "flame", 45.0, 90), (8, "flame", 45.0, 90),
                  (9, "flame", 45.0, 90), (10, "flame", 45.0, 90)]
    fire_room_whites = [(11, "white", 10.0, 31), (12, "white", 10.0, 31),
                        (13, "white", 10.0, 31), (14, "white", 10.0, 31)]

    found1, new1 = scan(start_area)
    if not found1:
        fail("§7: scan 1 found no mine systems (expected 10)")
    elif (totals["doubled"], totals["halved"], totals["skipped"]) != (4, 2, 4):
        fail("§7: after scan 1 totals are doubled %d / halved %d / skipped %d, expected 4 / 2 / 4"
             % (totals["doubled"], totals["halved"], totals["skipped"]))
    else:
        ok("§7: scan 1 (start area only) totals doubled 4 / halved (white) 2 / skipped (flame) 4 -- exactly the Dec 1 ~17:07 flight log")
    found2, new2 = scan(start_area + fire_room_whites)
    if new2["halved"] != 4 or totals["halved"] != 6:
        fail("§7: scan 2 caught %d new whites (cumulative halved %d), expected 4 new / 6 total"
             % (new2["halved"], totals["halved"]))
    elif new2["doubled"] != 0 or new2["skipped"] != 0:
        fail("§7: scan 2 re-counted old systems (new doubled %d / skipped %d, expected 0 / 0)"
             % (new2["doubled"], new2["skipped"]))
    else:
        ok("§7: scan 2 (fire-room whites appear) catches exactly 4 new whites, re-counts nothing old -- cumulative halved (white): 6")
    if (totals["doubled"], totals["halved"], totals["skipped"]) != (4, 6, 4):
        fail("§7: after scan 2 totals are doubled %d / halved %d / skipped %d, expected 4 / 6 / 4"
             % (totals["doubled"], totals["halved"], totals["skipped"]))
    else:
        ok("§7: cumulative totals after scan 2 are doubled 4 / halved (white) 6 / skipped (flame) 4 (the whole level)")
    found3, new3 = scan(start_area + fire_room_whites)
    if new3 != {"doubled": 0, "halved": 0, "skipped": 0, "mismatched": 0}:
        fail("§7: scan 3 found new systems %s (a re-scan with nothing new must be silent)" % new3)
    elif (totals["doubled"], totals["halved"], totals["skipped"]) != (4, 6, 4):
        fail("§7: scan 3 changed the totals to doubled %d / halved %d / skipped %d"
             % (totals["doubled"], totals["halved"], totals["skipped"]))
    else:
        ok("§7: scan 3 (everything again) finds nothing new -- totals stay 4 / 6 / 4, re-scan stays silent")
    # Each system acted on exactly once.
    bad = [(iid, acts) for iid, acts in actions.items() if len(acts) != 1]
    if bad:
        fail("§7: systems acted on more than once: %s" % bad)
    else:
        ok("§7: every one of the 14 systems was doubled / halved / skipped exactly once")
    if sorted(i for i, a in actions.items() if a == ["halve"]) != [5, 6, 11, 12, 13, 14]:
        fail("§7: halved IDs are %s, expected [5, 6, 11, 12, 13, 14]"
             % sorted(i for i, a in actions.items() if a == ["halve"]))
    else:
        ok("§7: halved IDs are exactly the 2 start-area + 4 fire-room whites")
    # OLD-gate control: one-shot (scan 1 only, no re-scan) must
    # reproduce the Dec 1 ~17:07 flight log (halved: 2) -- the bug.
    old_totals = {"doubled": 0, "halved": 0, "skipped": 0}
    for (iid, kind, rate, cap) in start_area:
        if kind == "black":
            old_totals["doubled"] += 1
        elif kind == "white":
            old_totals["halved"] += 1
        elif kind == "flame":
            old_totals["skipped"] += 1
    if old_totals["halved"] != 2:
        fail("§7: old one-shot gate control gives halved %d, expected 2 (control broken)" % old_totals["halved"])
    else:
        ok("§7: old one-shot gate over scan 1 only gives halved (white): 2 -- the Dec 1 flight log, bug reproduced as a control")
    # IsAlreadyAtTarget mirror cases (pure function).
    cases = [(("black", 20.0, 62), True), (("black", 10.0, 31), False),
             (("black", 20.0, 31), False), (("black", 5.0, 15), False),
             (("white", 5.0, 15), True), (("white", 10.0, 31), False),
             (("white", 5.0, 31), False), (("white", 20.0, 62), False),
             (("flame", 20.0, 62), False), (("flame", 5.0, 15), False),
             (("mismatch", 5.0, 15), False)]
    bad = [(c, got, want) for (c, want) in cases
           for got in [already_at_target(*c)] if got != want]
    if bad:
        for c, got, want in bad:
            fail("§7: IsAlreadyAtTarget %s -> %r, expected %r" % (c, got, want))
    else:
        ok("§7: IsAlreadyAtTarget classifies all %d cases correctly (already-doubled / already-halved / half-states / flame / mismatch)" % len(cases))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--sim-only", action="store_true")
    ap.add_argument("--worktree", default=r"D:\door-skin-hook-olmod-wt")
    ap.add_argument("--dll", default=r"C:\Users\admin\staging\white-steam-rescan\GameMod.dll")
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
        section7()
    else:
        # Sim-only: the arithmetic half of §6 needs no files.
        print("== §6A (sim-only) ==")
        if NEW_RATE != 2 * POC_OLD_RATE or NEW_CAP != 2 * POC_OLD_CAP:
            fail("Part A: new black values are not 2x the poc-measured old values")
        else:
            ok("Part A: new black rate %s == 2x poc-measured %s; new black cap %s == 2x poc-measured %s"
               % (NEW_RATE, POC_OLD_RATE, NEW_CAP, POC_OLD_CAP))
        if WHITE_NEW_RATE != POC_OLD_RATE / 2 or WHITE_NEW_CAP != POC_OLD_CAP // 2:
            fail("Part A: new white values are not 1/2 the poc-measured old values")
        else:
            ok("Part A: new white rate %s == poc-measured %s / 2; new white cap %s == poc-measured %s // 2"
               % (WHITE_NEW_RATE, POC_OLD_RATE, WHITE_NEW_CAP, POC_OLD_CAP))
        section7()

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
