#!/usr/bin/env python3
"""Verifier for the GuideBot seg-87 steering fix (Nov 29-30, 2026).

Proves the DLL-only fix in GameMod/GuidebotSteering.cs:
  * P0: Case B gate instrumentation on the 87->88 leg (logs
    GetPortalCentre's result + the four Case B gate inputs, throttled
    to once per 50 frames) -- the flight log settles why Case B never
    fired (MaybeAdvanceSegment has already moved the dest to seg 89's
    centre by the time HoldPortalLine runs, so the dest~toCentre gate
    fails and Case C fires instead).
  * P1: the seg-87 waypoint chute (3 waypoints, 87->88 forward leg
    only) that routes the bot east around the protruding west-wall
    rib face in room 26, then north through the 87->88 portal's east
    side into seg 89.

Sections (modeled on the Nov 29 seg-1389 verifier):
  1. rebuilds the DLL from source (MSBuild Restore + Rebuild, Release)
     and checks the build log for errors / unexpected warnings;
  2. checks the new seg-87 chute + P0 instrumentation code is present
     in the source (waypoints parsed FROM the .cs, not hardcoded), the
     seg-8 chute and the descent chute are still there, and FrameCycle
     is NOT in this file (the matcen/pillar/datapani cycling code is
     untouched);
  3. checks the built DLL carries the new steering strings AND the
     matcen/pillar/datapani cycling strings, and that the DataClaw
     code (committed in the wash-out HEAD 2caae3a) IS present while
     the side-chat HostageBillboard WIP is still absent (this job was
     built in a clean worktree -- the concurrent hostages WIP must not
     leak into this DLL);
  4. checks the git scope vs the 8a9f81d baseline (only the steering
     .cs, this verifier, and the report may differ);
  5. checks the staged DLL hash == the rebuilt DLL hash, that the
     staged DLL is not the old wash-out DLL (53c6d193), and that the
     live DLL is still 53c6d193 (stage-only: NOT deployed);
  6. RUNS the steering sim with the waypoints parsed FROM the .cs
     (the shipped values, not a copy) against the LIVE .sp collision
     world (the Nov 19 dmesh gives the WRONG answer for the rib face)
     and proves the baseline (stock + resync + Case C, no chute)
     STUCKs at seg 87 on the rib face -- from both the flight-log
     entry point and the flight-log stall point -- and the fix
     REACHES seg 828 from both starts. A verifier that never executes
     the changed path cannot catch a regression -- the sim run is
     mandatory.

Baseline-control note (honest): the PRISTINE steer_sim.py does NOT
reproduce the seg-87 stall (it REACHES seg 828 from the entry in
1.1 s) -- it lacks both the 18 m/s entry momentum that carries the
bot east into the rib shadow and the HoldPortalLine Case C clamp
that pins the aim north. The control here is therefore the sim
driver's own baseline mode (stock + DLL resync + Case C, no chute),
which reproduces the stall at the flight-log position (440.3, 54.8,
504.0) on the chunk-129 rib face. If the fixture could not produce
a stall, the fix run would be vacuous -- the baseline STUCK is what
validates the fixture. The sim is kinematic (constant 8 m/s toward
the aim, with sliding); it cannot reproduce the 50/50 AddForce flip,
which is proven by the flight log (7,515 / 7,515 dest lines), not
by the sim.

Modes:
  default        all sections; section 6 requires a sim dir, else FAIL.
  --skip-sim     sections 1-5 only; verdict is PASS (sim skipped) --
                 the sim must then be proven separately with --sim-only.
  --sim-only     section 6 only (plus the waypoint parse from the .cs).
  --cs-path P    GuidebotSteering.cs (default: <repo>/GameMod/...)
  --sim-dir D    seg-87 sim work dir (default:
                 ~/workspace/flight-video/seg87-fix-work, else <repo>/tools)
  --repo-dir D   OLMod repo/worktree root (default: inferred from
                 this file).

Exit codes: 0 = PASS (all sections run and green; with --skip-sim the
verdict is explicitly PASS-sim-skipped), 1 = FAIL, 2 = usage error.

Runs on DarkCort (sections 1-5) and on the VM (section 6). The sim
needs the live .sp + the .overload graph + the live collision dmesh;
none of those go into git -- run section 6 on the VM.
"""
import argparse
import hashlib
import json
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile

BASELINE = "8a9f81d"
BRANCH = "guidebot-seg87-fix"
OLD_STAGED_WASHOUT_MD5 = "53c6d193"  # 8-char prefix, as reported
LIVE_DLL_MD5 = "53c6d1936fda57cbf4c1634f18b971bb"  # full; prefix 53c6d193
MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
CSPROJ = "GameMod.csproj"
CSPROJ_DIR = "GameMod"  # the .csproj lives in <repo>/GameMod/, not the root
DLL_REL = os.path.join("GameMod", "bin", "Release", "GameMod.dll")
STAGING_DIR = r"C:\Users\admin\staging\guidebot-seg87-fix"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
# Candidate deployed (live) DLL locations; at least one must exist with
# the live MD5, and none may carry a different hash.
LIVE_DLL_CANDIDATES = [
    r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll",
]
ALLOWED_DIFF = {
    "GameMod/GuidebotSteering.cs",
    "tools/verify_guidebot_seg87_steering_fix.py",
    "docs/reports/guidebot-seg87-fix-2026-11-29.md",
}
REQUIRED_DIFF = {
    "GameMod/GuidebotSteering.cs",
    "tools/verify_guidebot_seg87_steering_fix.py",
}
# Only these pre-existing warnings are acceptable in the build log.
ALLOWED_WARNINGS = {"CS0162", "CS0414"}
WAYPOINT_RE = re.compile(
    r"new Vector3\(\s*([-\d.]+)f\s*,\s*([-\d.]+)f\s*,\s*([-\d.]+)f\s*\)")
SEG8_BLOCK_RE = re.compile(
    r"kChuteWaypoints = new Vector3\[\]\s*\{(.*?)\};", re.S)
DESCENT_BLOCK_RE = re.compile(
    r"kDescentWaypoints = new Vector3\[\]\s*\{(.*?)\};", re.S)
SEG87_BLOCK_RE = re.compile(
    r"kSeg87ChuteWaypoints = new Vector3\[\]\s*\{(.*?)\};", re.S)
EXPECTED_SEG87_WPS = [(441.2, 54.9, 503.75), (442.45, 54.9, 505.0),
                      (444.43, 54.9, 505.84)]
STALL_POS = (440.2, 54.9, 504.0)


def log(msg):
    print(msg, flush=True)


def fail(msg):
    log("  FAIL: " + msg)
    return False


def ok(msg):
    log("  ok: " + msg)
    return True


def run(cmd, cwd=None, timeout=1200, env=None):
    return subprocess.run(cmd, cwd=cwd, timeout=timeout, env=env,
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          text=True, errors="replace")


def md5(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def find_repo_root(start):
    d = os.path.abspath(start)
    while True:
        if os.path.isdir(os.path.join(d, ".git")) and os.path.isfile(
                os.path.join(d, CSPROJ_DIR, CSPROJ)):
            return d
        # a git worktree has a .git FILE, not a dir
        if os.path.isfile(os.path.join(d, ".git")) and os.path.isfile(
                os.path.join(d, CSPROJ_DIR, CSPROJ)):
            return d
        parent = os.path.dirname(d)
        if parent == d:
            return None
        d = parent


# ---------------------------------------------------------------- §1 build
def section_build(repo):
    log("== §1 build (MSBuild Restore + Rebuild, Release) ==")
    if not os.path.isfile(MSBUILD):
        return fail("MSBuild not found at " + MSBUILD)
    os.makedirs(STAGING_DIR, exist_ok=True)
    restore_log = os.path.join(STAGING_DIR, "build-restore.log")
    build_log = os.path.join(STAGING_DIR, "build.log")
    r = run([MSBUILD, CSPROJ, "/t:Restore", "/p:Configuration=Release",
             "/v:minimal"],
            cwd=os.path.join(repo, CSPROJ_DIR), timeout=900)
    with open(restore_log, "w", encoding="utf-8", errors="replace") as f:
        f.write(r.stdout)
    if r.returncode != 0:
        return fail("Restore failed (rc=%d); see %s" % (r.returncode,
                                                        restore_log))
    ok("Restore rc=0")
    r = run([MSBUILD, CSPROJ, "/t:Rebuild", "/p:Configuration=Release",
             "/v:minimal"],
            cwd=os.path.join(repo, CSPROJ_DIR), timeout=900)
    with open(build_log, "w", encoding="utf-8", errors="replace") as f:
        f.write(r.stdout)
    if r.returncode != 0:
        return fail("Rebuild failed (rc=%d); see %s" % (r.returncode,
                                                        build_log))
    if ": error" in r.stdout:
        return fail("Rebuild rc=0 but error lines in log; see " + build_log)
    dll = os.path.join(repo, DLL_REL)
    if not os.path.isfile(dll):
        return fail("built DLL missing: " + dll)
    warns = sorted(set(re.findall(r"warning (CS\d+)", r.stdout)))
    bad = [w for w in warns if w not in ALLOWED_WARNINGS]
    if bad:
        return fail("unexpected build warnings: %s (allowed: %s); see %s"
                    % (bad, sorted(ALLOWED_WARNINGS), build_log))
    ok("Rebuild rc=0, no errors, warnings only %s"
       % (warns or "none",))
    log("  built DLL: %s  MD5 %s  SHA-256 %s"
        % (dll, md5(dll), sha256(dll)))
    return True


# ------------------------------------------------------- §2 source markers
def parse_waypoints(cs_path):
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()

    def block(rx):
        m = rx.search(src)
        if not m:
            return None
        return [(float(a), float(b), float(c))
                for a, b, c in WAYPOINT_RE.findall(m.group(1))]

    return block(SEG8_BLOCK_RE), block(DESCENT_BLOCK_RE), \
        block(SEG87_BLOCK_RE), src


def section_source(cs_path):
    log("== §2 source markers ==")
    if not os.path.isfile(cs_path):
        return fail("GuidebotSteering.cs not found: " + cs_path)
    wps8, dwps, wps87, src = parse_waypoints(cs_path)
    if wps87 is None:
        return fail("kSeg87ChuteWaypoints initializer not found in source")
    if len(wps87) != 3:
        return fail("expected 3 seg-87 chute waypoints, found %d"
                    % len(wps87))
    for got, exp in zip(wps87, EXPECTED_SEG87_WPS):
        if math.dist(got, exp) > 0.01:
            return fail("seg-87 waypoint %s != expected %s" % (got, exp))
    ok("kSeg87ChuteWaypoints: 3 points parsed from the shipped source: %s"
       % (wps87,))
    if wps8 is None or len(wps8) != 8:
        return fail("seg-8 chute waypoints missing/wrong count: %s" % wps8)
    ok("kChuteWaypoints: 8 points still present (seg-8 regression)")
    if dwps is None or len(dwps) != 4:
        return fail("descent waypoints missing/wrong count: %s" % dwps)
    ok("kDescentWaypoints: 4 points still present (1389 regression)")
    need = [
        "TrySeg87ChuteDestination",
        "kSeg87ChuteWaypoints",
        "seg87-chute ",
        "TryChuteDestination",
        "TryDescentDestination",
        # P0 instrumentation: Case B gate log on the 87->88 leg
        "seg87 Case B gate",
        "s_lastSeg87CaseBLogFrame",
    ]
    for s in need:
        if s not in src:
            return fail("missing in source: %r" % s)
    ok("seg-87 call site, P0 Case B gate log, seg-8 + descent present")
    # Cycling regression (source level): the matcen/pillar/datapani
    # FrameCycle code is NOT in this file -- it must not have been
    # touched by this job. (The DLL-level check in §3 confirms the
    # cycling code is still present in the build.)
    if "FrameCycle" in src or "AnimatedDef" in src:
        return fail("FrameCycle/AnimatedDef found in GuidebotSteering.cs "
                    "-- this job must not touch the cycling code")
    ok("FrameCycle/AnimatedDef absent from GuidebotSteering.cs "
       "(cycling code untouched)")
    return True


# ---------------------------------------------------------- §3 DLL strings
def section_dll(repo):
    log("== §3 built-DLL strings ==")
    dll = os.path.join(repo, DLL_REL)
    if not os.path.isfile(dll):
        return fail("built DLL missing: " + dll)
    data = open(dll, "rb").read()
    # Search for the UTF-16LE BYTES directly. Decoding the whole file
    # as utf-16le and substring-matching is alignment-dependent: a
    # string stored at an odd byte offset misaligns the decode and the
    # substring silently vanishes. Byte search is alignment-independent.

    def has_u16(s):
        return s.encode("utf-16-le") in data

    def has_ascii(s):
        return s.encode("ascii") in data

    need_u16 = ["seg87-chute", "seg8-chute", "descent-chute"]
    for s in need_u16:
        if not has_u16(s):
            return fail("built DLL missing utf-16le string: %r" % s)
    ok("new + seg-8 + descent chute utf-16le strings present: %s" % need_u16)
    need_ascii = ["TrySeg87ChuteDestination", "kSeg87ChuteWaypoints",
                  "TryChuteDestination", "kChuteWaypoints",
                  "TryDescentDestination", "kDescentWaypoints",
                  "LiftDestinationForTerrain", "GuidebotSteering",
                  # matcen/pillar/datapani cycling (regression)
                  "FrameCycle", "AnimatedDef",
                  "matcen_frame23", "pillar_frame7", "datapani_frame3",
                  # DataClaw pilot (committed in the wash-out HEAD)
                  "DataClawMotion"]
    for s in need_ascii:
        if not has_ascii(s):
            return fail("built DLL missing ascii string: %r" % s)
    ok("method/field/cycling/DataClaw names present: %s" % need_ascii)
    absent_ascii = ["HostageBillboard"]
    for s in absent_ascii:
        if has_ascii(s):
            return fail("built DLL contains ascii (must be absent): %r" % s)
    ok("HostageBillboard absent (clean worktree build, no WIP leak)")
    return True


# ------------------------------------------------------------- §4 git scope
def section_git(repo):
    log("== §4 git scope vs baseline %s ==" % BASELINE)
    r = run(["git", "rev-parse", "--abbrev-ref", "HEAD"], cwd=repo)
    branch = r.stdout.strip()
    if branch not in (BRANCH, "HEAD"):
        return fail("branch is %r, expected %r or detached HEAD"
                    % (branch, BRANCH))
    ok("branch %s" % branch)
    r = run(["git", "merge-base", "--is-ancestor", BASELINE, "HEAD"],
            cwd=repo)
    if r.returncode != 0:
        return fail("baseline %s is NOT an ancestor of HEAD "
                    "(history was rewritten?)" % BASELINE)
    ok("baseline %s is an ancestor of HEAD" % BASELINE)
    r1 = run(["git", "diff", "--name-only", BASELINE, "HEAD"], cwd=repo)
    r2 = run(["git", "status", "--porcelain", "-uall"], cwd=repo)
    names = set(r1.stdout.split())
    for line in r2.stdout.splitlines():
        # status lines are "XY <path>" (or "XY <old> -> <new>")
        parts = line[3:].split(" -> ")
        names.add(parts[-1].strip().strip('"'))
    names.discard("")
    if not REQUIRED_DIFF <= names:
        return fail("required files missing from diff: %s (have %s)"
                    % (sorted(REQUIRED_DIFF - names), sorted(names)))
    extra = names - ALLOWED_DIFF
    if extra:
        return fail("diff touches files outside the allowed set: %s"
                    % sorted(extra))
    ok("diff vs %s touches only: %s" % (BASELINE, sorted(names)))
    return True


# ----------------------------------------------- §5 staged == built + live
def section_staged(repo):
    log("== §5 staged DLL == built DLL; live untouched ==")
    built = os.path.join(repo, DLL_REL)
    if not os.path.isfile(built):
        return fail("built DLL missing: " + built)
    if not os.path.isfile(STAGED_DLL):
        return fail("staged DLL missing: %s (stage it first: copy the "
                    "built DLL there)" % STAGED_DLL)
    bm, sm = md5(built), md5(STAGED_DLL)
    if bm != sm:
        return fail("staged MD5 %s != built MD5 %s" % (sm, bm))
    ok("staged MD5 == built MD5: %s" % bm)
    log("  staged SHA-256: %s" % sha256(STAGED_DLL))
    if sm.startswith(OLD_STAGED_WASHOUT_MD5):
        return fail("staged DLL is the OLD wash-out DLL (53c6d193)")
    ok("staged DLL is not the old wash-out DLL 53c6d193")
    found = []
    for cand in LIVE_DLL_CANDIDATES:
        if os.path.isfile(cand):
            found.append((cand, md5(cand)))
    if not found:
        return fail("no live DLL found at any candidate path %s -- "
                    "verify the live DLL by hand before staging"
                    % LIVE_DLL_CANDIDATES)
    for path, h in found:
        if h != LIVE_DLL_MD5:
            return fail("live DLL at %s has MD5 %s, expected %s "
                        "-- it may have been deployed over!" % (path, h,
                                                                LIVE_DLL_MD5))
    ok("live DLL untouched (MD5 %s) at: %s"
       % (LIVE_DLL_MD5, [p for p, _ in found]))
    return True


# ----------------------------------------------------------------- §6 sim
def run_cmd(cmd, cwd=None, timeout=900, env=None):
    return subprocess.run(cmd, cwd=cwd, timeout=timeout, env=env,
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          text=True, errors="replace")


def section_sim(cs_path, sim_dir):
    log("== §6 steering sim (mandatory: executes the changed path) ==")
    if not sim_dir or not os.path.isdir(sim_dir):
        return fail("sim dir not found: %s (pass --sim-dir; the live .sp "
                    "and the .overload graph must NOT go into git, run "
                    "this on the VM)" % sim_dir)
    sim_script = os.path.join(sim_dir, "seg87_sim_test.py")
    if not os.path.isfile(sim_script):
        return fail("sim dir %s lacks seg87_sim_test.py" % sim_dir)
    wps8, dwps, wps87, _ = parse_waypoints(cs_path)
    if not wps87 or len(wps87) != 3:
        return fail("could not parse 3 seg-87 chute waypoints from the .cs")
    for got, exp in zip(wps87, EXPECTED_SEG87_WPS):
        if math.dist(got, exp) > 0.01:
            return fail("seg-87 waypoint %s != expected %s" % (got, exp))
    log("  waypoints (parsed from the shipped .cs): seg-87 %s" % (wps87,))
    env = dict(os.environ)
    env["CS_PATH"] = os.path.abspath(cs_path)
    r = run_cmd([sys.executable, sim_script], cwd=sim_dir,
                timeout=900, env=env)
    if r.returncode != 0:
        log("  sim stdout tail:\n"
            + "\n".join(r.stdout.splitlines()[-25:]))
        return fail("sim exited rc=%d" % r.returncode)
    m = re.search(r"^SUMMARY: (.*)$", r.stdout, re.M)
    if not m:
        log("  sim stdout tail:\n"
            + "\n".join(r.stdout.splitlines()[-25:]))
        return fail("sim printed no SUMMARY line")
    summary = m.group(1)
    log("  sim SUMMARY: " + summary)
    kv = dict(p.split("=", 1) for p in summary.split() if "=" in p)
    need_true = ["baseline_entry_stuck87", "baseline_stallpt_stuck87",
                 "fix_entry_reached828", "fix_stallpt_reached828"]
    for k in need_true:
        if kv.get(k) != "True":
            return fail("sim flag %s is not True: %s" % (k, summary))
    ok("baseline STUCKs at seg 87 (entry + stall point) on the rib face; "
       "fix REACHES seg 828 from both starts with the shipped waypoints")
    # The fix-from-stallpt run grazes the rib once on the way out (the
    # bot starts pinned against it at the stall point) -- that is the
    # escape, not a pin; the fix-from-entry run has zero rib contacts.
    # Both are recorded in the sim results JSON, not asserted here.
    return True


# -------------------------------------------------------------------- main
def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--cs-path", default=None)
    ap.add_argument("--sim-dir", default=None)
    ap.add_argument("--repo-dir", default=None)
    ap.add_argument("--skip-sim", action="store_true")
    ap.add_argument("--sim-only", action="store_true")
    args = ap.parse_args()

    repo = args.repo_dir or find_repo_root(os.path.abspath(__file__))
    cs_path = args.cs_path
    if cs_path is None:
        cs_path = (os.path.join(repo, "GameMod", "GuidebotSteering.cs")
                   if repo else None)
    sim_dir = args.sim_dir
    if sim_dir is None:
        vm_default = os.path.expanduser(
            "~/workspace/flight-video/seg87-fix-work")
        if os.path.isdir(vm_default):
            sim_dir = vm_default
        elif repo:
            cand = os.path.join(repo, "tools")
            sim_dir = cand if os.path.isdir(cand) else None

    if args.sim_only:
        if not cs_path or not os.path.isfile(cs_path):
            print("FAIL: --cs-path required for --sim-only", file=sys.stderr)
            return 2
        good = section_source(cs_path) and section_sim(cs_path, sim_dir)
        print("VERDICT: %s (sim-only)" % ("PASS" if good else "FAIL"))
        return 0 if good else 1

    if repo is None:
        print("FAIL: could not find the OLMod repo root", file=sys.stderr)
        return 2
    if not cs_path or not os.path.isfile(cs_path):
        print("FAIL: GuidebotSteering.cs not found", file=sys.stderr)
        return 2

    results = []
    results.append(("build", section_build(repo)))
    results.append(("source", section_source(cs_path)))
    results.append(("dll", section_dll(repo)))
    results.append(("git", section_git(repo)))
    results.append(("staged", section_staged(repo)))
    sim_skipped = False
    if args.skip_sim:
        log("== §6 sim SKIPPED (--skip-sim) -- run --sim-only on the VM ==")
        sim_skipped = True
    else:
        results.append(("sim", section_sim(cs_path, sim_dir)))

    bad = [name for name, good in results if not good]
    print()
    print("Section results: %s"
          % ", ".join("%s=%s" % (n, "PASS" if g else "FAIL")
                      for n, g in results))
    if bad:
        print("VERDICT: FAIL (%s)" % ", ".join(bad))
        return 1
    if sim_skipped:
        print("VERDICT: PASS (sim skipped -- prove it with --sim-only "
              "on the VM before calling this fix verified)")
        return 0
    print("VERDICT: PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
