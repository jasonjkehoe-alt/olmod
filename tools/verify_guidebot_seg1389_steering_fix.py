#!/usr/bin/env python3
"""Verifier for the GuideBot seg-1389 steering fix (Nov 29, 2026).

Proves the DLL-only fix in GameMod/GuidebotSteering.cs:
  * the lift reachability guard in LiftDestinationForTerrain (the
    chunk-11 slab no longer lifts the dest above a ceiling), and
  * the descent chute (4 waypoints, 1355->1354->1353->1352->1414->1711)
    that bypasses the buried cells 1353/1352 on the descent to the
    tower complex.

Sections (modeled on the Nov 28 seg-8 verifier):
  1. rebuilds the DLL from source (MSBuild Restore + Rebuild, Release)
     and checks the build log for errors / unexpected warnings;
  2. checks the new lift-guard + descent-chute code is present in the
     source (waypoints parsed FROM the .cs, not hardcoded), the seg-8
     chute is still there, and FrameCycle is NOT in this file (the
     matcen/pillar/datapani cycling code is untouched);
  3. checks the built DLL carries the new steering strings AND the
     matcen/pillar/datapani cycling strings, and that the DataClaw
     code (committed in HEAD 009fd1e) IS present while the side-chat
     HostageBillboard WIP is still absent (this job was built in a
     clean worktree -- the concurrent hostages WIP must not leak into
     this DLL);
  4. checks the git scope vs the 009fd1e baseline (only the steering
     .cs, this verifier, and the report may differ);
  5. checks the staged DLL hash == the rebuilt DLL hash, that the
     staged DLL is not the old matcen DLL (294b5aa2), and that the
     live DLL is still 294b5aa2 (stage-only: NOT deployed);
  6. RUNS the steering sim with the waypoints parsed FROM the .cs
     (the shipped values, not a copy) against the LIVE .sp collision
     world (the dmesh cannot reproduce the slab pin) and proves the
     bot clears seg 8, clears 1389 (no slab pin), flies the descent
     chute, and REACHES the tower-complex entrance (seg 1711).
     A verifier that never executes the changed path cannot catch a
     regression -- the sim run is mandatory.

Scope note (honest): the bot does NOT reach the key room (seg 752)
in this run. It stalls at seg 268/269 inside the tower complex -- a
solid-wall / maze blockage discovered only because the 1389 + descent
fixes let the bot reach the tower for the first time. That indoor
blockage is a SEPARATE job (tower-complex route proving); §6 asserts
reaching 1711 and records 268/269 as OPEN, not as a failure.

Modes:
  default        all sections; section 6 requires a sim dir, else FAIL.
  --skip-sim     sections 1-5 only; verdict is PASS (sim skipped) --
                 the sim must then be proven separately with --sim-only.
  --sim-only     section 6 only (plus the waypoint parse from the .cs).
  --cs-path P    GuidebotSteering.cs (default: <repo>/GameMod/...)
  --sim-dir D    Phase 1 sim work dir (default:
                 ~/workspace/guidebot-stall/work, else <repo>/tools)
  --steer-sim-dir D  steer_sim.py dir for the baseline control
                 (default: ~/workspace/pathfinding/guidebot-volume-
                 guidance)
  --repo-dir D   OLMod repo/worktree root (default: inferred from
                 this file). Sections 1-5 run in a CLEAN worktree
                 (only GuidebotSteering.cs differs) because the main
                 tree carries the concurrent side-chat hostages WIP.
                 Baseline is 009fd1e (the DataClaw pilot commit);
                 the 1389 work was rebased onto it per the prompt
                 (preserve every newer commit, work on top of HEAD).

Exit codes: 0 = PASS (all sections run and green; with --skip-sim the
verdict is explicitly PASS-sim-skipped), 1 = FAIL, 2 = usage error.

Runs on DarkCort (sections 1-5) and on the VM (section 6). The sim
needs the live .sp + the .overload graph + the dmesh; none of those go
into git -- run section 6 on the VM.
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

BASELINE = "009fd1e"
BRANCH = "guidebot-combined"
OLD_STAGED_MATCEN_MD5 = "294b5aa2"  # 8-char prefix, as reported
LIVE_DLL_MD5 = "294b5aa250189aa49bb67438fc43c64c"  # full; prefix 294b5aa2
MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
CSPROJ = "GameMod.csproj"
CSPROJ_DIR = "GameMod"  # the .csproj lives in <repo>/GameMod/, not the root
DLL_REL = os.path.join("GameMod", "bin", "Release", "GameMod.dll")
STAGING_DIR = r"C:\Users\admin\staging\guidebot-seg1389-steering-fix"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
# Candidate deployed (live) DLL locations; at least one must exist with
# the live MD5, and none may carry a different hash.
LIVE_DLL_CANDIDATES = [
    r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll",
]
ALLOWED_DIFF = {
    "GameMod/GuidebotSteering.cs",
    "tools/verify_guidebot_seg1389_steering_fix.py",
    "docs/reports/guidebot-seg1389-steering-fix-2026-11-29.md",
}
REQUIRED_DIFF = {
    "GameMod/GuidebotSteering.cs",
    "tools/verify_guidebot_seg1389_steering_fix.py",
}
# Only these pre-existing warnings are acceptable in the build log.
ALLOWED_WARNINGS = {"CS0162", "CS0414"}
WAYPOINT_RE = re.compile(
    r"new Vector3\(\s*([-\d.]+)f\s*,\s*([-\d.]+)f\s*,\s*([-\d.]+)f\s*\)")
CHUTE_BLOCK_RE = re.compile(
    r"kChuteWaypoints = new Vector3\[\]\s*\{(.*?)\};", re.S)
DESCENT_BLOCK_RE = re.compile(
    r"kDescentWaypoints = new Vector3\[\]\s*\{(.*?)\};", re.S)
STALL_POS = (488.68, 46.5, 553.47)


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
def parse_chute_waypoints(cs_path):
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    m = CHUTE_BLOCK_RE.search(src)
    if not m:
        return None, None, src
    wps = [(float(a), float(b), float(c))
           for a, b, c in WAYPOINT_RE.findall(m.group(1))]
    m2 = DESCENT_BLOCK_RE.search(src)
    if not m2:
        return wps, None, src
    dwps = [(float(a), float(b), float(c))
            for a, b, c in WAYPOINT_RE.findall(m2.group(1))]
    return wps, dwps, src


def section_source(cs_path):
    log("== §2 source markers ==")
    if not os.path.isfile(cs_path):
        return fail("GuidebotSteering.cs not found: " + cs_path)
    wps, dwps, src = parse_chute_waypoints(cs_path)
    if wps is None:
        return fail("kChuteWaypoints initializer not found in source")
    if len(wps) != 8:
        return fail("expected 8 seg-8 chute waypoints, found %d" % len(wps))
    ok("kChuteWaypoints: 8 points parsed from the shipped source")
    if dwps is None:
        return fail("kDescentWaypoints initializer not found in source")
    if len(dwps) != 4:
        return fail("expected 4 descent waypoints, found %d" % len(dwps))
    ok("kDescentWaypoints: 4 points parsed from the shipped source")
    for wp in dwps:
        log("    (%.1f, %.1f, %.1f)" % wp)
    need = [
        "TryChuteDestination",
        "TryDescentDestination",
        "DescentOrderIndex",
        "descent-chute ",
        "kDescentWaypoints",
        # lift guard: raycast from the bot to the lifted dest
        "LiftDestinationForTerrain",
        "raycast from the bot",
        # descent leg gate (order-based, forward only)
        "1355", "1354", "1353", "1352", "1414", "1711",
    ]
    for s in need:
        if s not in src:
            return fail("missing in source: %r" % s)
    ok("descent call site, order gate, lift guard and log tag present")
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
    # substring silently vanishes (that is how 'descent-chute' was
    # missed on the first run even though the bytes are in the DLL).
    # Byte search is alignment-independent and is the correct check.

    def has_u16(s):
        return s.encode("utf-16-le") in data

    def has_ascii(s):
        return s.encode("ascii") in data

    need_u16 = ["descent-chute", "seg8-chute"]
    for s in need_u16:
        if not has_u16(s):
            return fail("built DLL missing utf-16le string: %r" % s)
    ok("new + seg-8 chute utf-16le strings present: %s" % need_u16)
    need_ascii = ["TryDescentDestination", "kDescentWaypoints",
                  "LiftDestinationForTerrain", "TryChuteDestination",
                  "kChuteWaypoints", "GuidebotSteering",
                  # matcen/pillar/datapani cycling (regression)
                  "FrameCycle", "AnimatedDef",
                  "matcen_frame23", "pillar_frame7", "datapani_frame3",
                  # DataClaw pilot (committed in HEAD 009fd1e)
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
    # A clean build worktree is a detached HEAD at the baseline; the
    # main tree is on the branch. Both are acceptable here.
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
    if sm.startswith(OLD_STAGED_MATCEN_MD5):
        return fail("staged DLL is the OLD matcen DLL (294b5aa2)")
    ok("staged DLL is not the old matcen DLL 294b5aa2")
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
def run_cmd(cmd, cwd=None, timeout=600, env=None):
    return subprocess.run(cmd, cwd=cwd, timeout=timeout, env=env,
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          text=True, errors="replace")


def section_sim(cs_path, sim_dir, steer_sim_dir):
    log("== §6 steering sim (mandatory: executes the changed path) ==")
    if not sim_dir or not os.path.isdir(sim_dir):
        return fail("sim dir not found: %s (pass --sim-dir; the live .sp "
                    "and the .overload graph must NOT go into git, run "
                    "this on the VM)" % sim_dir)
    fix_script = os.path.join(sim_dir, "phase1_sim_test.py")
    if not os.path.isfile(fix_script):
        return fail("sim dir %s lacks phase1_sim_test.py" % sim_dir)
    wps, dwps, _ = parse_chute_waypoints(cs_path)
    if not wps or len(wps) != 8:
        return fail("could not parse 8 seg-8 chute waypoints from the .cs")
    if not dwps or len(dwps) != 4:
        return fail("could not parse 4 descent waypoints from the .cs")
    log("  waypoints (parsed from the shipped .cs): seg-8 %d, descent %s"
        % (len(wps), dwps))
    tmp = tempfile.mkdtemp(prefix="verify_seg1389_")
    try:
        # Baseline control: the PRISTINE sim must still stall in seg 8.
        # (If the fixture changed, a passing fixed run would be vacuous.)
        if not steer_sim_dir or not os.path.isdir(steer_sim_dir):
            return fail("steer-sim dir not found: %s (pass "
                        "--steer-sim-dir)" % steer_sim_dir)
        sim_py = os.path.join(steer_sim_dir, "steer_sim.py")
        fixture = os.path.join(steer_sim_dir, "steer_sim_spawn_key.json")
        if not os.path.isfile(sim_py) or not os.path.isfile(fixture):
            return fail("steer-sim dir %s lacks steer_sim.py / "
                        "steer_sim_spawn_key.json" % steer_sim_dir)
        backup = os.path.join(tmp, "steer_sim_spawn_key.json.bak")
        shutil.copy2(fixture, backup)
        base_out = os.path.join(tmp, "baseline.json")
        with open(sim_py, encoding="utf-8") as f:
            base_src = f.read()
        out_line = ('out = os.path.join(BASE, '
                    'f"steer_sim_{scenario}.json")')
        if out_line not in base_src:
            return fail("sim out-path anchor not found (baseline)")
        base_src = base_src.replace(out_line, "out = %r" % base_out, 1)
        base_script = os.path.join(tmp, "steer_sim_baseline.py")
        with open(base_script, "w", encoding="utf-8") as f:
            f.write(base_src)
        try:
            env = dict(os.environ)
            env["PYTHONPATH"] = (steer_sim_dir + os.pathsep
                                 + env.get("PYTHONPATH", ""))
            r = run_cmd([sys.executable, base_script, "spawn_key"],
                        cwd=steer_sim_dir, timeout=600, env=env)
            if r.returncode != 0:
                log("  baseline sim stdout tail:\n"
                    + "\n".join(r.stdout.splitlines()[-20:]))
                return fail("baseline sim exited rc=%d" % r.returncode)
        finally:
            shutil.copy2(backup, fixture)  # restore the fixture
        with open(base_out, encoding="utf-8") as f:
            base = json.load(f)["spawn_key"]
        if base["outcome"] != "STUCK" or base["final_seg"] != 8 \
                or base["final_idx"] != 50:
            return fail("baseline sim did NOT reproduce the stall: "
                        "%s t=%s seg %s idx %s (expected STUCK seg 8 "
                        "idx 50)" % (base["outcome"], base["time"],
                                     base["final_seg"], base["final_idx"]))
        d = math.dist(base["final_pos"], STALL_POS)
        if d > 0.5:
            return fail("baseline stall pos %s is %.2f m from the known "
                        "stall %s" % (base["final_pos"], d, STALL_POS))
        ok("baseline reproduces the stall: STUCK t=%s seg 8 idx 50 at "
           "%s (%.2f m from the known stall point)"
           % (base["time"], base["final_pos"], d))

        # Fixed run: phase1 sim (lift guard + descent chute + seg-8
        # chute + live route) against the LIVE .sp collision world.
        env = dict(os.environ)
        env["CS_PATH"] = os.path.abspath(cs_path)
        r = run_cmd([sys.executable, fix_script], cwd=sim_dir,
                    timeout=900, env=env)
        if r.returncode != 0:
            log("  fix sim stdout tail:\n"
                + "\n".join(r.stdout.splitlines()[-25:]))
            return fail("fix sim exited rc=%d" % r.returncode)
        m = re.search(r"^SUMMARY: (.*)$", r.stdout, re.M)
        if not m:
            log("  fix sim stdout tail:\n"
                + "\n".join(r.stdout.splitlines()[-25:]))
            return fail("fix sim printed no SUMMARY line")
        summary = m.group(1)
        log("  fix sim SUMMARY: " + summary)
        kv = dict(p.split("=", 1) for p in summary.split()
                  if "=" in p)
        if kv.get("reached_1711") != "True":
            return fail("fix sim did NOT reach the tower-complex "
                        "entrance (seg 1711): %s" % summary)
        if kv.get("seg8_cleared") != "True":
            return fail("fix sim did NOT clear seg 8: %s" % summary)
        if kv.get("slab_pin") != "False":
            return fail("fix sim still pins on the chunk-11 slab: %s"
                        % summary)
        ok("bot CLEARS seg 8, clears 1389 (no slab pin), flies the "
           "descent chute and REACHES seg 1711 (tower-complex "
           "entrance) with the shipped waypoints")
        stall_seg = kv.get("final_stall_seg")
        log("  NOTE: fixed run then stalls at seg %s -- the known "
            "downstream seg-268/269 indoor-wall item, NOT this fix; "
            "it is an open item, not a verifier failure" % stall_seg)
        return True
    except RuntimeError as e:
        return fail(str(e))
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


# -------------------------------------------------------------------- main
def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--cs-path", default=None)
    ap.add_argument("--sim-dir", default=None)
    ap.add_argument("--steer-sim-dir", default=None)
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
        vm_default = os.path.expanduser("~/workspace/guidebot-stall/work")
        if os.path.isdir(vm_default):
            sim_dir = vm_default
        elif repo:
            cand = os.path.join(repo, "tools")
            sim_dir = cand if os.path.isdir(cand) else None
    steer_sim_dir = args.steer_sim_dir
    if steer_sim_dir is None:
        vm_default = os.path.expanduser(
            "~/workspace/pathfinding/guidebot-volume-guidance")
        if os.path.isdir(vm_default):
            steer_sim_dir = vm_default

    if args.sim_only:
        if not cs_path or not os.path.isfile(cs_path):
            print("FAIL: --cs-path required for --sim-only", file=sys.stderr)
            return 2
        good = section_source(cs_path) and section_sim(
            cs_path, sim_dir, steer_sim_dir)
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
        results.append(("sim", section_sim(cs_path, sim_dir,
                                           steer_sim_dir)))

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
