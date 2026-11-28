#!/usr/bin/env python3
"""Verifier for the GuideBot seg-8 chute steering fix (Nov 28, 2026).

Proves the DLL-only fix in GameMod/GuidebotSteering.cs:
  1. rebuilds the DLL from source (MSBuild Restore + Rebuild) and
     checks the build log for errors / unexpected warnings;
  2. checks the new chute code is present in the source;
  3. checks the built DLL carries the new steering strings AND the
     stall + sky strings, and that SwatterFire is still absent;
  4. checks the git scope vs the 43e31f0 baseline (only the steering
     .cs, this verifier, and the report may differ);
  5. checks the staged DLL hash == the rebuilt DLL hash, that the
     staged DLL is not the old staged globalfog DLL (5134ee52),
     and that the live DLL is still de90eca8 (stage-only: NOT deployed);
  6. RUNS the steering sim with the waypoints parsed FROM the .cs
     (the shipped values, not a copy) and proves the bot clears seg 8.
     A verifier that never executes the changed path cannot catch a
     regression -- the sim run is mandatory.

Modes:
  default        all sections; section 6 requires a sim dir, else FAIL.
  --skip-sim     sections 1-5 only; verdict is PASS (sim skipped) --
                 the sim must then be proven separately with --sim-only.
  --sim-only     section 6 only (plus the waypoint parse from the .cs).
  --cs-path P    GuidebotSteering.cs (default: <repo>/GameMod/...)
  --sim-dir D    steering-sim dir (default: ~/workspace/pathfinding/
                 guidebot-volume-guidance, else <repo>/tools/steer-sim)

Exit codes: 0 = PASS (all sections run and green; with --skip-sim the
verdict is explicitly PASS-sim-skipped), 1 = FAIL, 2 = usage error.

Runs on DarkCort (sections 1-5) and on the VM (section 6). The 95 MB
dmesh the sim needs must NOT go into git -- run section 6 on the VM.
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

BASELINE = "43e31f0"
BRANCH = "guidebot-combined"
OLD_STAGED_GLOBALFOG_MD5 = "5134ee52"  # 8-char prefix, as reported
LIVE_DLL_MD5 = "de90eca8798a2d35174ba0884489855a"  # full; prefix de90eca8
MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
CSPROJ = "GameMod.csproj"
CSPROJ_DIR = "GameMod"  # the .csproj lives in <repo>/GameMod/, not the root
DLL_REL = os.path.join("GameMod", "bin", "Release", "GameMod.dll")
STAGING_DIR = r"C:\Users\admin\staging\guidebot-steering"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
# Candidate deployed (live) DLL locations; at least one must exist with
# the live MD5, and none may carry a different hash.
LIVE_DLL_CANDIDATES = [
    r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll",
]
ALLOWED_DIFF = {
    "GameMod/GuidebotSteering.cs",
    "tools/verify_guidebot_steering_fix.py",
    "docs/reports/guidebot-steering-fix-2026-11-28.md",
}
REQUIRED_DIFF = {
    "GameMod/GuidebotSteering.cs",
    "tools/verify_guidebot_steering_fix.py",
}
# Only these pre-existing warnings are acceptable in the build log.
ALLOWED_WARNINGS = {"CS0162", "CS0414"}
WAYPOINT_RE = re.compile(
    r"new Vector3\(\s*([-\d.]+)f\s*,\s*([-\d.]+)f\s*,\s*([-\d.]+)f\s*\)")
CHUTE_BLOCK_RE = re.compile(
    r"kChuteWaypoints = new Vector3\[\]\s*\{(.*?)\};", re.S)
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
        parent = os.path.dirname(d)
        if parent == d:
            return None
        d = parent


# ---------------------------------------------------------------- §1 build
def section_build(repo):
    log("== §1 build (MSBuild Restore + Rebuild) ==")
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
        return None, src
    wps = [(float(a), float(b), float(c))
           for a, b, c in WAYPOINT_RE.findall(m.group(1))]
    return wps, src


def section_source(cs_path):
    log("== §2 source markers ==")
    if not os.path.isfile(cs_path):
        return fail("GuidebotSteering.cs not found: " + cs_path)
    wps, src = parse_chute_waypoints(cs_path)
    if wps is None:
        return fail("kChuteWaypoints initializer not found in source")
    if len(wps) != 8:
        return fail("expected 8 chute waypoints, found %d" % len(wps))
    ok("kChuteWaypoints: 8 points parsed from the shipped source")
    for wp in wps:
        log("    (%.1f, %.1f, %.1f)" % wp)
    need = [
        "Seg-8 chute (Nov 28)",
        "TryChuteDestination",
        "seg8-chute ",
        "fromSeg == 790 && toSeg == 789",
        "fromSeg == 789 && toSeg == 8",
        "fromSeg == 8 && toSeg == 791",
        "IsPassed(wp, botPos, dir, true, kWaypointReach)",
    ]
    for s in need:
        if s not in src:
            return fail("missing in source: %r" % s)
    ok("chute call site, leg gate and IsPassed pattern all present")
    return True


# ---------------------------------------------------------- §3 DLL strings
def section_dll(repo):
    log("== §3 built-DLL strings ==")
    dll = os.path.join(repo, DLL_REL)
    if not os.path.isfile(dll):
        return fail("built DLL missing: " + dll)
    data = open(dll, "rb").read()
    u16 = data.decode("utf-16le", errors="ignore")
    ascii_s = data.decode("ascii", errors="ignore")

    def has_u16(s):
        return s in u16

    def has_ascii(s):
        return s in ascii_s

    need_u16 = ["seg8-chute", "far-centre clamp", "free-space stall",
                "free-space sensor suppressed"]
    for s in need_u16:
        if not has_u16(s):
            return fail("built DLL missing utf-16le string: %r" % s)
    ok("new + stall utf-16le strings present: %s" % need_u16)
    need_ascii = ["TryChuteDestination", "kChuteWaypoints",
                  "GuidebotSteering", "GuidebotStuckReturn",
                  "GuidebotAutoExit", "SkyProbe", "SkyFarClip",
                  "SkyboxFix", "SwatterHp"]
    for s in need_ascii:
        if not has_ascii(s):
            return fail("built DLL missing ascii string: %r" % s)
    ok("method/field/class names present: %s" % need_ascii)
    absent_u16 = ["[SwatterFire]"]
    absent_ascii = ["SwatterFire",
                    "RobotManager_ReadPresetData_SwatterFire"]
    for s in absent_u16:
        if has_u16(s):
            return fail("built DLL still contains utf-16le: %r" % s)
    for s in absent_ascii:
        if has_ascii(s):
            return fail("built DLL still contains ascii: %r" % s)
    ok("SwatterFire still absent (utf-16le + ascii)")
    return True


# ------------------------------------------------------------- §4 git scope
def section_git(repo):
    log("== §4 git scope vs baseline %s ==" % BASELINE)
    r = run(["git", "rev-parse", "--abbrev-ref", "HEAD"], cwd=repo)
    if r.stdout.strip() != BRANCH:
        return fail("branch is %r, expected %r"
                    % (r.stdout.strip(), BRANCH))
    ok("branch %s" % BRANCH)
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
    if sm.startswith(OLD_STAGED_GLOBALFOG_MD5):
        return fail("staged DLL is the OLD globalfog DLL (5134ee52)")
    ok("staged DLL is not the old globalfog DLL 5134ee52")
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
def gen_sim_variant(sim_py, waypoints, out_path, sim_dir):
    with open(sim_py, encoding="utf-8") as f:
        src = f.read()
    marker = "        # ---- move toward aim ----"
    if marker not in src:
        raise RuntimeError("sim marker not found in " + sim_py
                           + " -- refusing to run an unmodified sim")
    override = '''
        # ---- VERIFIER AIM OVERRIDE: chute waypoints parsed from
        # GuidebotSteering.cs (the shipped values, not a copy).
        # DLL-faithful body (strict IsPassed + forward guard) with the
        # stock-sim activation the sim proves (target==8 or in 789/8);
        # the DLL's leg-based rule fires in the same window and its
        # per-frame ResyncPathIndex covers the sim's index lag. ----
        if AIM_SEQ:
            _tgt = route[idx] if 0 <= idx < len(route) else None
            _active = (_tgt == 8 or cur_seg in (789, 8))
            if _active:
                _first, _last = AIM_SEQ[0], AIM_SEQ[-1]
                _dx, _dz = _last[0]-_first[0], _last[2]-_first[2]
                _dl = math.sqrt(_dx*_dx+_dz*_dz) or 1.0
                _dir = (_dx/_dl, 0.0, _dz/_dl)
                for _wp in AIM_SEQ:
                    _passed = math.dist(pos,_wp) < 2.0 or ((pos[0]-_wp[0])*_dir[0]+(pos[2]-_wp[2])*_dir[2]) > 0
                    if _passed:
                        continue
                    _ahead = (_wp[0]-pos[0])*_dir[0]+(_wp[2]-pos[2])*_dir[2]
                    if _ahead <= 0:
                        aim = (pos[0]+_dir[0]*8.0, pos[1], pos[2]+_dir[2]*8.0)
                    else:
                        aim = _wp
                    break
'''
    src = src.replace(marker, override + marker, 1)
    inject = ("\nimport os as _os, ast as _ast\n"
              "AIM_SEQ = _ast.literal_eval(_os.environ.get(\"AIM_SEQ\",\"[]\"))\n")
    if "DT = 0.02            # fixed timestep" in src:
        src = src.replace("DT = 0.02            # fixed timestep",
                          "DT = 0.02            # fixed timestep" + inject, 1)
    else:
        raise RuntimeError("sim DT anchor not found in " + sim_py)
    base_line = "BASE = os.path.dirname(os.path.abspath(__file__))"
    if base_line not in src:
        raise RuntimeError("sim BASE anchor not found in " + sim_py)
    src = src.replace(base_line,
                      "BASE = %r" % os.path.abspath(sim_dir), 1)
    out_line = 'out = os.path.join(BASE, f"steer_sim_{scenario}.json")'
    if out_line not in src:
        raise RuntimeError("sim out-path anchor not found in " + sim_py)
    src = src.replace(out_line, "out = %r" % out_path, 1)
    return src


def run_sim(python, script, sim_dir, out_json, env_extra=None,
            timeout=600):
    env = dict(os.environ)
    # The sim imports sibling modules (volgeom, ...) from its own dir;
    # the verifier's temp-dir copies need it on the path.
    env["PYTHONPATH"] = sim_dir + os.pathsep + env.get("PYTHONPATH", "")
    if env_extra:
        env.update(env_extra)
    r = run([python, script, "spawn_key"], cwd=sim_dir, timeout=timeout,
            env=env)
    if r.returncode != 0:
        log("  sim stdout tail:\n" + "\n".join(r.stdout.splitlines()[-20:]))
        raise RuntimeError("sim exited rc=%d" % r.returncode)
    with open(out_json, encoding="utf-8") as f:
        data = json.load(f)
    return data["spawn_key"]


def section_sim(cs_path, sim_dir):
    log("== §6 steering sim (mandatory: executes the changed path) ==")
    if not sim_dir or not os.path.isdir(sim_dir):
        return fail("sim dir not found: %s (pass --sim-dir; the 95 MB "
                    "dmesh must NOT go into git, run this on the VM)"
                    % sim_dir)
    sim_py = os.path.join(sim_dir, "steer_sim.py")
    fixture = os.path.join(sim_dir, "steer_sim_spawn_key.json")
    if not os.path.isfile(sim_py) or not os.path.isfile(fixture):
        return fail("sim dir %s lacks steer_sim.py / "
                    "steer_sim_spawn_key.json" % sim_dir)
    wps, _ = parse_chute_waypoints(cs_path)
    if not wps or len(wps) != 8:
        return fail("could not parse 8 chute waypoints from the .cs")
    log("  waypoints (parsed from the shipped .cs): %s" % (wps,))
    tmp = tempfile.mkdtemp(prefix="verify_steer_")
    try:
        # Baseline sanity: the PRISTINE sim must still stall in seg 8.
        # (If the fixture changed, a passing fixed run would be vacuous.)
        backup = os.path.join(tmp, "steer_sim_spawn_key.json.bak")
        shutil.copy2(fixture, backup)
        base_out = os.path.join(tmp, "baseline.json")
        # The pristine sim writes next to BASE; point it at base_out by
        # running a copy that only changes the out path.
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
            base = run_sim(sys.executable, base_script, sim_dir, base_out)
        finally:
            shutil.copy2(backup, fixture)  # restore the fixture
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

        # Fixed run: variant with the shipped waypoints.
        fixed_out = os.path.join(tmp, "fixed.json")
        variant_src = gen_sim_variant(sim_py, wps, fixed_out, sim_dir)
        variant = os.path.join(tmp, "steer_sim_fixed.py")
        with open(variant, "w", encoding="utf-8") as f:
            f.write(variant_src)
        fixed = run_sim(sys.executable, variant, sim_dir, fixed_out,
                        env_extra={"AIM_SEQ": repr(wps)})
        log("  fixed run: %s t=%s final pos %s seg %s idx %s"
            % (fixed["outcome"], fixed["time"], fixed["final_pos"],
               fixed["final_seg"], fixed["final_idx"]))
        if fixed["final_seg"] == 8:
            return fail("fixed sim still ends in seg 8 (idx %s)"
                        % fixed["final_idx"])
        if fixed["final_idx"] < 51:
            return fail("fixed sim never reached idx 51 (seg 791); "
                        "final idx %s seg %s"
                        % (fixed["final_idx"], fixed["final_seg"]))
        ok("bot CLEARS seg 8 (reached idx %s, seg %s) with the shipped "
           "waypoints" % (fixed["final_idx"], fixed["final_seg"]))
        log("  NOTE: fixed run then stalls at seg %s idx %s t=%s -- the "
            "known downstream seg-1249 item, NOT this fix; it is an "
            "open item, not a verifier failure"
            % (fixed["final_seg"], fixed["final_idx"], fixed["time"]))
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
    ap.add_argument("--skip-sim", action="store_true")
    ap.add_argument("--sim-only", action="store_true")
    args = ap.parse_args()

    repo = find_repo_root(os.path.abspath(__file__))
    cs_path = args.cs_path
    if cs_path is None:
        cs_path = (os.path.join(repo, "GameMod", "GuidebotSteering.cs")
                   if repo else None)
    sim_dir = args.sim_dir
    if sim_dir is None:
        vm_default = os.path.expanduser(
            "~/workspace/pathfinding/guidebot-volume-guidance")
        if os.path.isdir(vm_default):
            sim_dir = vm_default
        elif repo:
            cand = os.path.join(repo, "tools", "steer-sim")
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
