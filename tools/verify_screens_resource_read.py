#!/usr/bin/env python3
"""Verifier for the OLMod screens frame-resource read fix (Nov 28, 2026).

Proves the DLL-only fix in GameMod/TextureMotionManager.cs -- the read
loop in LoadFrameTexture never did 'read += n', so every frame failed
with a spurious short read (0/N) and frame cycling never ran in-game
(flight log output_log_2026-11-28_flight-mismatch.txt: 28 short-read
lines, all (0/N); zero successful cycling lines):
  1. rebuilds the DLL from source (MSBuild Restore + Rebuild) and
     checks the build log for errors / unexpected warnings;
  2. checks the fixed read loop is present in the source ('read += n',
     defensive Position guard), and parses the animated definitions
     (texture -> frame count) and the frame interval FROM the shipped
     .cs (never a copy);
  3. checks the built DLL carries the new frame-cycling strings AND
     the GlobalFog fix strings, that SwatterFire is still absent, and
     that every embedded frame PNG's bytes are inside the DLL;
  4. checks the git scope vs the faf514a baseline (only the
     frame-read .cs, this verifier + its harness, and the report may
     differ) and that 43e31f0 (GlobalFog fix) is still an ancestor;
  5. checks the staged DLL hash == the rebuilt DLL hash, that the
     staged DLL is not an older staged DLL, and that the live DLL is
     still 52561f7f and live L1.sp still fcd7da23 (stage-only);
  6. RUNS the cycling logic with the values parsed from the .cs and
     proves datapani visits 4 frames and pillar 8 frames at 0.07 s
     per frame, that every frame PNG decodes at 128x128 with distinct
     MD5s, and that the per-frame emission-mask decision is consistent
     across frames. A verifier that never executes the changed path
     cannot catch a regression -- the cycle run is mandatory.
  7. RUNTIME READ (the gap that let this bug ship): compiles the C#
     harness (tools/verify_screens_resource_read_harness.cs) and runs
     it against the REAL built DLL's manifest resources. The harness
     reads each frame with the EXACT loop shipped in the .cs -- the
     verifier first checks the loop text in the .cs and in the harness
     are identical, so the harness cannot drift from the shipped code.
     Control first: the harness's buggy mode (the OLD loop, no
     'read += n') must reproduce the flight symptom -- read=0 for
     every frame -- proving the harness can see the bug. Then fixed
     mode must read every frame fully (read == stream length ==
     source PNG size), with MD5 == the source PNG, and the bytes it
     read must decode as 128x128 PNGs (the LoadImage-equivalent
     proof). The same fixed-mode run is repeated against the STAGED
     DLL and must give identical per-frame MD5s. A static
     byte-presence check or a frame-index sim alone is NOT sufficient
     -- this section is the verdict on the fix.

Modes:
  default        all sections.
  --skip-runtime sections 1-6 only; verdict is PASS (runtime skipped) --
                 the runtime read must then be proven separately with
                 --runtime-only.
  --runtime-only sections 2 (parse) + 7 only.

Exit codes: 0 = PASS, 1 = FAIL, 2 = usage error.

Runs on DarkCort (all sections). The frame PNGs it reads are the
embedded resources in <repo>/GameMod/Resources/ and the probe frames
in D:\\descent3-overload-converter\\probe_video_frames\\.
"""
import argparse
import hashlib
import math
import os
import re
import subprocess
import sys

BASELINE = "faf514a"
GLOBALFOG_FIX = "43e31f0"
BRANCH = "guidebot-combined"
OLD_STAGED_MD5_PREFIXES = ("5134ee52", "0a5feab3", "09942743", "52561f7f")
LIVE_DLL_MD5 = "52561f7f8e7d0c6b509d7cabef07ee0e"  # full; prefix 52561f7f
LIVE_L1_SP_MD5 = "fcd7da2381e2b1c0739ae8fc6e668edb"
MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
CSC_CANDIDATES = [
    r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe",
]
CSPROJ = "GameMod.csproj"
CSPROJ_DIR = "GameMod"  # the .csproj lives in <repo>/GameMod/, not the root
DLL_REL = os.path.join("GameMod", "bin", "Release", "GameMod.dll")
STAGING_DIR = r"C:\Users\admin\staging\screens-resource-read-fix"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
HARNESS_SRC = "verify_screens_resource_read_harness.cs"
HARNESS_EXE = os.path.join(STAGING_DIR, "harness.exe")
LIVE_DLL_CANDIDATES = [
    r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll",
]
LIVE_L1_SP_CANDIDATES = [
    r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp",
]
PROBE_FRAMES_DIR = r"D:\descent3-overload-converter\probe_video_frames"
ALLOWED_DIFF = {
    "GameMod/TextureMotionManager.cs",
    "tools/verify_screens_resource_read.py",
    "tools/verify_screens_resource_read_harness.cs",
    "docs/reports/screens-resource-read-fix-2026-11-28.md",
}
REQUIRED_DIFF = {
    "GameMod/TextureMotionManager.cs",
    "tools/verify_screens_resource_read.py",
    "tools/verify_screens_resource_read_harness.cs",
}
# Only these pre-existing warnings are acceptable in the build log.
ALLOWED_WARNINGS = {"CS0162", "CS0414"}
# Frame-0 MD5s from the independent Nov 28 OAF re-run (probe_video_oaf5):
# the bundle texture must be pixel-identical to D3 frame 0.
FRAME0_MD5 = {
    "datapani": "56a45341db64c3bdf8828895e4bb0b0e",
    "pillar": "1a364082c853600d4fdce12222c62e79",
}
ANIMATED_DEF_RE = re.compile(
    r"new AnimatedDef\(\s*\"(\w+)\"\s*,\s*(\d+)\s*\)")
INTERVAL_RE = re.compile(
    r"private const float kFrameInterval = ([0-9.]+)f;")
FRAME_RESOURCES = (
    ["datapani_frame%d" % i for i in (1, 2, 3)] +
    ["pillar_frame%d" % i for i in range(1, 8)]
)
LOOP_BEGIN = "BEGIN RUNTIME-READ LOOP"
LOOP_END = "END RUNTIME-READ LOOP"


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


def extract_loop_block(text, where):
    """The lines between the RUNTIME-READ LOOP markers, whitespace-
    normalised per line (indentation differs between the .cs and the
    harness; the code must be identical). Returns None if missing."""
    lines = text.splitlines()
    start = end = None
    for i, line in enumerate(lines):
        if LOOP_BEGIN in line:
            start = i
        if LOOP_END in line:
            end = i
            break
    if start is None or end is None or end <= start:
        return None
    block = [ln.strip() for ln in lines[start + 1:end]]
    return "\n".join(ln for ln in block if ln)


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
    log("  built DLL: %s  MD5 %s  SHA-256 %s  (%d bytes)"
        % (dll, md5(dll), sha256(dll), os.path.getsize(dll)))
    return True


# ------------------------------------------------------- §2 source markers
def parse_animated_defs(cs_path):
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    defs = {}
    for name, count in ANIMATED_DEF_RE.findall(src):
        defs[name.lower()] = int(count)
    m = INTERVAL_RE.search(src)
    interval = float(m.group(1)) if m else None
    return defs, interval, src


def section_source(cs_path, repo):
    log("== §2 source markers (parsed from the shipped .cs) ==")
    if not os.path.isfile(cs_path):
        return fail("TextureMotionManager.cs not found: " + cs_path)
    defs, interval, src = parse_animated_defs(cs_path)
    if defs != {"datapani": 4, "pillar": 8}:
        return fail("AnimatedDefs parsed as %r, expected "
                    "{'datapani': 4, 'pillar': 8}" % (defs,))
    ok("AnimatedDefs parsed from source: datapani=4 frames, pillar=8 frames")
    if interval is None or abs(interval - 0.07) > 1e-9:
        return fail("kFrameInterval parsed as %r, expected 0.07" % (interval,))
    ok("kFrameInterval parsed from source: 0.07 s")
    need = [
        "AttachFrames",
        "LoadFrameTexture",
        "TryGetAnimatedDef",
        "GetManifestResourceStream",
        "LoadImage",
        "GameMod.Resources.",
        "_frame",
        "sm.material.mainTexture = sm.frames[fi]",
        "frame cycling",
        "animated-only",
        "sharedMaterials-only",
        "frame resource short read",
    ]
    for s in need:
        if s not in src:
            return fail("missing in source: %r" % s)
    ok("frame-cycling call sites, resource load and swap all present")
    # THE FIX: the read loop must advance 'read' -- the missing
    # 'read += n' is the whole bug (flight log: short read (0/N) x28).
    if "read += n;" not in src:
        return fail("the fixed read loop is missing 'read += n;' -- "
                    "the flight bug is still in the source")
    ok("fixed read loop present: 'read += n;'")
    if "stream.CanSeek && stream.Position != 0" not in src:
        return fail("defensive Position guard missing from the read loop")
    ok("defensive Position guard present (fresh manifest stream starts "
       "at 0; a non-zero start can no longer masquerade as a short read)")
    if LOOP_BEGIN not in src or LOOP_END not in src:
        return fail("RUNTIME-READ LOOP markers missing in the .cs")
    if extract_loop_block(src, "the .cs") is None:
        return fail("could not extract the read-loop block from the .cs")
    ok("RUNTIME-READ LOOP markers present in the .cs")
    # The PNG decoder lives in UnityEngine.ImageConversionModule, not
    # CoreModule (Texture2D.LoadImage does not exist in the referenced
    # assemblies) -- the .csproj must reference that module.
    csproj_path = os.path.join(repo, "GameMod", "GameMod.csproj")
    with open(csproj_path, encoding="utf-8-sig") as f:
        csproj = f.read()
    for s in ["UnityEngine.ImageConversionModule",
              r"Managed\UnityEngine.ImageConversionModule.dll"]:
        if s not in csproj:
            return fail("ImageConversionModule reference missing in "
                        "GameMod.csproj: %r" % s)
    if "ImageConversion.LoadImage" not in src:
        return fail("ImageConversion.LoadImage call missing in source")
    ok("ImageConversionModule referenced; ImageConversion.LoadImage used")
    # GlobalFog reload fix must still be present (SkyFarClip.cs).
    sky_path = os.path.join(repo, "GameMod", "SkyFarClip.cs")
    if not os.path.isfile(sky_path):
        return fail("SkyFarClip.cs not found: " + sky_path)
    with open(sky_path, encoding="utf-8-sig") as f:
        sky = f.read()
    for s in ["s_globalFogHandled = false;", "DisableGlobalFogIfSky",
              "s_globalFogHandled = true"]:
        if s not in sky:
            return fail("GlobalFog fix missing in SkyFarClip.cs: %r" % s)
    ok("GlobalFog reload fix strings present in SkyFarClip.cs")
    return True


# ---------------------------------------------------------- §3 DLL strings
def section_dll(repo):
    log("== §3 built-DLL strings + embedded frame bytes ==")
    dll = os.path.join(repo, DLL_REL)
    if not os.path.isfile(dll):
        return fail("built DLL missing: " + dll)
    data = open(dll, "rb").read()
    # NOTE: do NOT decode the whole file as utf-16le and substring-search
    # it -- a user string starting at an ODD byte offset decodes
    # misaligned and is missed even though its bytes are present
    # (that false-negative bit 'sharedMaterials-only' on the first run).
    # Search for the utf-16le byte sequence directly instead.
    ascii_s = data.decode("ascii", errors="ignore")

    def has_u16(s):
        return s.encode("utf-16le") in data

    def has_ascii(s):
        return s in ascii_s

    need_u16 = ["frame cycling", "sharedMaterials-only", "GlobalFog",
                "animated-only", "LoadImage failed",
                "frame resource missing", "frame resource short read"]
    for s in need_u16:
        if not has_u16(s):
            return fail("built DLL missing utf-16le string: %r" % s)
    ok("frame-cycling + scroll + GlobalFog utf-16le strings present "
       "(fail-open short-read logging retained)")
    need_ascii = ["AttachFrames", "LoadFrameTexture", "TryGetAnimatedDef",
                  "TextureMotionManager", "TextureMotionBehaviour",
                  "SkyFarClip", "DisableGlobalFogIfSky",
                  "s_globalFogHandled", "SwatterHp", "ImageConversion",
                  "LoadImage"]
    for s in need_ascii:
        if not has_ascii(s):
            return fail("built DLL missing ascii string: %r" % s)
    ok("method/field/class names present: %s" % need_ascii)
    if has_ascii("SwatterFire") or has_u16("[SwatterFire]"):
        return fail("built DLL still contains SwatterFire")
    ok("SwatterFire still absent")
    # Embedded resources: manifest names + the PNG bytes themselves.
    res_dir = os.path.join(repo, "GameMod", "Resources")
    missing = []
    for name in sorted(os.listdir(res_dir)):
        if not name.endswith("_frame1.png") and "_frame" not in name:
            continue
        if not name.endswith(".png"):
            continue
        res_name = "GameMod.Resources." + name
        if not has_ascii(res_name):
            missing.append("manifest name " + res_name)
        png = open(os.path.join(res_dir, name), "rb").read()
        if png not in data:
            missing.append("PNG bytes " + name)
    if missing:
        return fail("embedded frame missing from DLL: %s" % missing)
    n = len([f for f in os.listdir(res_dir)
             if "_frame" in f and f.endswith(".png")])
    if n != 10:
        return fail("expected 10 embedded frame PNGs, found %d" % n)
    ok("all 10 embedded frame PNGs present in DLL "
       "(manifest names + exact PNG bytes)")
    return True


# ------------------------------------------------------------- §4 git scope
def section_git(repo):
    log("== §4 git scope vs baseline %s (GlobalFog fix %s) ==" % (
        BASELINE, GLOBALFOG_FIX))
    r = run(["git", "rev-parse", "--abbrev-ref", "HEAD"], cwd=repo)
    if r.stdout.strip() != BRANCH:
        return fail("branch is %r, expected %r"
                    % (r.stdout.strip(), BRANCH))
    ok("branch %s" % BRANCH)
    for base in (BASELINE, GLOBALFOG_FIX):
        r = run(["git", "merge-base", "--is-ancestor", base, "HEAD"],
                cwd=repo)
        if r.returncode != 0:
            return fail("baseline %s is NOT an ancestor of HEAD "
                        "(history was rewritten?)" % base)
    ok("baselines %s and %s are ancestors of HEAD" % (BASELINE,
                                                      GLOBALFOG_FIX))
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
    for old in OLD_STAGED_MD5_PREFIXES:
        if sm.startswith(old):
            return fail("staged DLL is an OLD staged DLL (%s)" % old)
    ok("staged DLL is not an older staged DLL %s"
       % (OLD_STAGED_MD5_PREFIXES,))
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
                        "-- it may have been deployed over!"
                        % (path, h, LIVE_DLL_MD5))
    ok("live DLL untouched (MD5 %s) at: %s"
       % (LIVE_DLL_MD5, [p for p, _ in found]))
    found_sp = []
    for cand in LIVE_L1_SP_CANDIDATES:
        if os.path.isfile(cand):
            found_sp.append((cand, md5(cand)))
    if not found_sp:
        return fail("no live L1.sp found at %s -- verify by hand"
                    % LIVE_L1_SP_CANDIDATES)
    for path, h in found_sp:
        if h != LIVE_L1_SP_MD5:
            return fail("live L1.sp at %s has MD5 %s, expected %s -- "
                        "it changed outside the video-problems deploy!"
                        % (path, h, LIVE_L1_SP_MD5))
    ok("live L1.sp untouched (MD5 %s) at: %s"
       % (LIVE_L1_SP_MD5, [p for p, _ in found_sp]))
    return True


# ------------------------------------------------- §6 cycle proof (the run)
def frame_index_at(t, interval, count):
    # Mirrors TextureMotionBehaviour.Update exactly:
    #   int fi = (int)(m_time / frameInterval) % frames.Length
    return int(t / interval) % count


def section_sim(cs_path, repo):
    log("== §6 cycle proof (drives the shipped cycling rule) ==")
    defs, interval, _src = parse_animated_defs(cs_path)
    if defs != {"datapani": 4, "pillar": 8} or interval is None:
        return fail("could not parse AnimatedDefs/interval from source")
    log("  shipped values: datapani=%d frames, pillar=%d frames, "
        "interval=%.2f s" % (defs["datapani"], defs["pillar"], interval))

    # 6a. Drive the frame-index rule over 2.0 s at 1 ms steps and prove
    # the visit order, the dwell per frame, and the cycle periods.
    for name, count, period in (("datapani", 4, 0.28), ("pillar", 8, 0.56)):
        # Record every frame transition in (0, 2.0] s. The trailing
        # partial dwell (run ends at 2.0 s mid-frame) is excluded: only
        # complete dwells between transitions are checked.
        seen = [0]
        trans_times = []
        prev = 0
        t = 0.001
        step = 0.001
        while t <= 2.0 + 1e-9:
            fi = frame_index_at(t, interval, count)
            if fi != prev:
                seen.append(fi)
                trans_times.append(t)
                prev = fi
            t += step
        # Visit order must be 0,1,...,N-1 repeating from the start.
        expect = [i % count for i in range(len(seen))]
        if seen != expect:
            return fail("%s visit order %s, expected %s"
                        % (name, seen[:12], expect[:12]))
        # Transitions land on multiples of 0.07 s, one per frame.
        if len(trans_times) != int(2.0 // interval):
            return fail("%s: %d transitions in 2.0 s, expected %d"
                        % (name, len(trans_times), int(2.0 // interval)))
        for k, tt in enumerate(trans_times):
            if abs(tt - (k + 1) * interval) > 0.002:
                return fail("%s transition %d at t=%.3f s, expected %.3f s"
                            % (name, k + 1, tt, (k + 1) * interval))
        dwells = [b - a for a, b in zip([0.0] + trans_times[:-1],
                                       trans_times)]
        for d in dwells:
            if abs(d - interval) > 0.002:
                return fail("%s dwell %.4f s, expected ~0.07 s"
                            % (name, d))
        ok("%s: frames visit %s in order, each held 0.07 s "
           "(%d transitions in 2.0 s, period %.2f s)"
           % (name, list(range(count)), len(trans_times), period))
        # First cycle completes back at frame 0 at exactly one period.
        if frame_index_at(period, interval, count) != 0:
            return fail("%s not back at frame 0 at t=%.2f s" % (name,
                                                                period))
        log("  %s: frame 0 again at t=%.2f s (period %.2f s)"
            % (name, period, period))

    # 6b. Frame PNGs decode, are 128x128, all distinct, frame 0 is the
    # bundle texture (MD5 == the D3 frame-0 MD5 from the OAF re-run),
    # and the embedded copies are byte-identical to the probe frames.
    try:
        from PIL import Image
    except ImportError:
        return fail("PIL not available -- cannot decode frame PNGs")
    res_dir = os.path.join(repo, "GameMod", "Resources")
    for name, count in sorted(defs.items()):
        hashes = []
        for i in range(count):
            if i == 0:
                p = os.path.join(PROBE_FRAMES_DIR,
                                 "%s_frame0.png" % name)
            else:
                p = os.path.join(res_dir, "%s_frame%d.png" % (name, i))
            if not os.path.isfile(p):
                return fail("frame PNG missing: " + p)
            with Image.open(p) as im:
                if im.size != (128, 128):
                    return fail("%s frame %d size %s, expected (128, 128)"
                                % (name, i, im.size))
                im.load()
            h = md5(p)
            hashes.append(h)
            if i == 0 and h != FRAME0_MD5[name]:
                return fail("%s frame 0 MD5 %s, expected %s (not the "
                            "bundle texture)" % (name, h, FRAME0_MD5[name]))
            if i > 0:
                probe = os.path.join(PROBE_FRAMES_DIR,
                                     "%s_frame%d.png" % (name, i))
                if md5(probe) != h:
                    return fail("embedded %s frame %d differs from the "
                                "probe frame" % (name, i))
        if len(set(hashes)) != count:
            return fail("%s frames not all distinct: %s" % (name, hashes))
        ok("%s: %d frames decode at 128x128, all distinct MD5s, "
           "frame 0 == bundle texture (%s...)"
           % (name, count, FRAME0_MD5[name][:8]))
        log("    MD5s: %s" % ", ".join(h[:8] for h in hashes))

    # 6c. Emission-mask decision is consistent across frames (mirrors
    # BuildEmissionMask: coverage in [0.05, 0.80] and dark >= 0.10).
    # datapani must mask on every frame (glow follows the per-frame
    # mask); pillar must mask on NO frame (glow follows the frame).
    for name, count, want_mask in (("datapani", 4, True),
                                   ("pillar", 8, False)):
        for i in range(count):
            p = (os.path.join(PROBE_FRAMES_DIR, "%s_frame%d.png" % (name, i))
                 if i == 0 else
                 os.path.join(res_dir, "%s_frame%d.png" % (name, i)))
            with Image.open(p) as im:
                px = list(im.convert("RGB").getdata())
            n = len(px)
            cov = sum(1 for t in px if sum(t) >= 450) / n
            dark = sum(1 for t in px if sum(t) < 100) / n
            masked = 0.05 <= cov <= 0.80 and dark >= 0.10
            if masked != want_mask:
                return fail("%s frame %d mask=%s (cov=%.3f dark=%.3f), "
                            "expected %s" % (name, i, masked, cov, dark,
                                            want_mask))
        ok("%s: mask decision %s on all %d frames "
           "(emission follows %s)"
           % (name, "MASK" if want_mask else "UNMASKED", count,
              "the per-frame mask" if want_mask else "the frame itself"))

    # 6d. Scroll and cycle compose (pillar): at t=0.36 s the UV offset
    # is wrap(-0.2 * 0.36) = 0.928 while the frame is 5 -- the same
    # m_time drives both, as in Update(). (t=0.36, not an exact 0.07
    # multiple: at exact multiples the frame is ambiguous by one tick
    # in float arithmetic, in C# as in Python.)
    t = 0.36
    fi = frame_index_at(t, interval, defs["pillar"])
    off = (-0.2 * t) % 1.0
    if fi != 5 or abs(off - 0.928) > 1e-9:
        return fail("pillar at t=0.36: frame %d offset %.4f, expected "
                    "frame 5 offset 0.928" % (fi, off))
    ok("pillar at t=0.36 s: frame 5 AND scroll offset 0.928 "
       "-- scroll and cycle compose on the same clock")
    # Static screens are untouched: no AnimatedDef for them, and the
    # scroll entries for datascroll/energycenter1 are unchanged (the
    # .sp/.zip were never touched by this job -- the live zip still
    # lists exactly datascroll, energycenter1, pillar).
    if set(defs) != {"datapani", "pillar"}:
        return fail("AnimatedDefs cover more than datapani/pillar: %s"
                    % sorted(defs))
    ok("static screens (dataplogo/datalogon/lwpiltop) have no AnimatedDef "
       "-- untouched by construction")
    return True


# ------------------------------------------- §7 runtime read (the new gap)
def run_harness(csc, dll_path, out_dir, mode):
    r = run([csc, "/nologo", "/out:" + HARNESS_EXE,
             os.path.join(os.path.dirname(os.path.abspath(__file__)),
                          HARNESS_SRC)],
            cwd=STAGING_DIR, timeout=300)
    # NOTE: the compile above runs once per call; it is cheap and keeps
    # each run self-contained. (The exe is overwritten identically.)
    if r.returncode != 0 or not os.path.isfile(HARNESS_EXE):
        return None, "harness compile failed (rc=%d): %s" % (
            r.returncode, r.stdout[-2000:])
    r = run([HARNESS_EXE, dll_path, out_dir, mode], timeout=300)
    return r, None


def parse_harness_output(text):
    """FRAME <resName> length=<L> read=<R> md5=<hash> per line."""
    frames = {}
    for line in text.splitlines():
        m = re.match(r"FRAME (\S+) length=(\d+) read=(\d+) md5=([0-9a-f]{32})$",
                     line.strip())
        if m:
            frames[m.group(1)] = (int(m.group(2)), int(m.group(3)),
                                  m.group(4))
    return frames


def section_runtime(cs_path, repo):
    log("== §7 runtime read (real DLL manifest resources, shipped loop) ==")
    csc = None
    for cand in CSC_CANDIDATES:
        if os.path.isfile(cand):
            csc = cand
            break
    if csc is None:
        return fail("no csc.exe found at any of %s" % CSC_CANDIDATES)
    ok("csc found: %s" % csc)
    harness_src = os.path.join(repo, "tools", HARNESS_SRC)
    if not os.path.isfile(harness_src):
        return fail("harness source missing: " + harness_src)
    with open(harness_src, encoding="utf-8-sig") as f:
        harness_text = f.read()
    _defs, _interval, cs_src = parse_animated_defs(cs_path)
    cs_block = extract_loop_block(cs_src, "the .cs")
    hs_block = extract_loop_block(harness_text, "the harness")
    if cs_block is None:
        return fail("no RUNTIME-READ LOOP block in the .cs")
    if hs_block is None:
        return fail("no RUNTIME-READ LOOP block in the harness")
    if cs_block != hs_block:
        return fail("harness loop != shipped .cs loop -- the harness "
                    "would not be testing the shipped code:\n--- .cs ---\n"
                    "%s\n--- harness ---\n%s" % (cs_block, hs_block))
    ok("harness runs the shipped loop verbatim (loop text identical)")
    if "read += n;" not in hs_block:
        return fail("harness fixed loop is missing 'read += n;'")
    if "ReadAllBuggy" not in harness_text or "read += n;" in \
            harness_text.split("ReadAllBuggy")[1].split("}")[0]:
        # The buggy control must NOT contain the increment.
        return fail("harness buggy control is not the old loop")
    ok("harness carries both the fixed loop and the old-loop control")

    dll = os.path.join(repo, DLL_REL)
    res_dir = os.path.join(repo, "GameMod", "Resources")

    # 7a. CONTROL: the OLD loop against the real DLL must reproduce the
    # flight symptom -- read=0 for every frame (short read (0/N)).
    # If the control reads anything, the harness cannot see the bug and
    # a fixed-mode PASS would be meaningless.
    buggy_dir = os.path.join(STAGING_DIR, "harness-buggy")
    r, err = run_harness(csc, dll, buggy_dir, "buggy")
    if err is not None:
        return fail(err)
    if r.returncode != 0:
        return fail("harness (buggy mode) rc=%d: %s" % (r.returncode,
                                                        r.stdout[-2000:]))
    buggy = parse_harness_output(r.stdout)
    if len(buggy) != len(FRAME_RESOURCES):
        return fail("buggy-mode harness reported %d frames, expected %d: %s"
                    % (len(buggy), len(FRAME_RESOURCES), r.stdout[-2000:]))
    for name in FRAME_RESOURCES:
        res = "GameMod.Resources." + name + ".png"
        length, read, _h = buggy[res]
        if read != 0:
            return fail("CONTROL FAILED: buggy loop read %d/%d bytes of %s "
                        "-- the harness cannot reproduce the flight bug"
                        % (read, length, res))
    ok("CONTROL: old loop reproduces the flight bug -- read=0 for all "
       "%d frames (short read (0/N), as in the flight log)"
       % len(FRAME_RESOURCES))

    # 7b. FIXED loop against the BUILT dll: every frame reads fully,
    # MD5 == the source PNG, and the bytes the harness read decode as
    # 128x128 PNGs (the LoadImage-equivalent proof: the bytes are a
    # valid decodable PNG, so ImageConversion.LoadImage succeeds).
    try:
        from PIL import Image
    except ImportError:
        return fail("PIL not available -- cannot decode harness output")
    fixed_dir = os.path.join(STAGING_DIR, "harness-fixed")
    r, err = run_harness(csc, dll, fixed_dir, "fixed")
    if err is not None:
        return fail(err)
    if r.returncode != 0:
        return fail("harness (fixed mode) rc=%d: %s" % (r.returncode,
                                                        r.stdout[-2000:]))
    fixed = parse_harness_output(r.stdout)
    if len(fixed) != len(FRAME_RESOURCES):
        return fail("fixed-mode harness reported %d frames, expected %d"
                    % (len(fixed), len(FRAME_RESOURCES)))
    for name in FRAME_RESOURCES:
        res = "GameMod.Resources." + name + ".png"
        length, read, h = fixed[res]
        src_png = os.path.join(res_dir, name + ".png")
        expect_md5 = md5(src_png)
        expect_len = os.path.getsize(src_png)
        if read != length or length != expect_len:
            return fail("%s: read %d of stream length %d (source PNG %d "
                        "bytes) -- short read persists" % (res, read,
                                                          length, expect_len))
        if h != expect_md5:
            return fail("%s: harness MD5 %s != source PNG MD5 %s"
                        % (res, h, expect_md5))
        out_png = os.path.join(fixed_dir, name + ".png")
        with Image.open(out_png) as im:
            if im.size != (128, 128):
                return fail("%s: harness bytes decode at %s, expected "
                            "(128, 128)" % (res, im.size))
            im.load()
        log("  %s: read %d/%d bytes, MD5 %s -- decodes 128x128"
            % (res, read, length, h[:8]))
    ok("FIXED loop reads all %d frames fully from the real DLL "
       "(byte counts == source PNG sizes, MD5s match, all decode "
       "128x128 -- LoadImage-equivalent proof)" % len(FRAME_RESOURCES))

    # 7c. Same fixed-mode run against the STAGED dll: identical evidence.
    staged_dir = os.path.join(STAGING_DIR, "harness-staged")
    r, err = run_harness(csc, STAGED_DLL, staged_dir, "fixed")
    if err is not None:
        return fail(err)
    if r.returncode != 0:
        return fail("harness (staged DLL) rc=%d: %s" % (r.returncode,
                                                        r.stdout[-2000:]))
    staged = parse_harness_output(r.stdout)
    if staged != fixed:
        return fail("staged-DLL harness evidence differs from built-DLL "
                    "evidence:\nbuilt=%s\nstaged=%s" % (fixed, staged))
    ok("staged DLL gives identical runtime-read evidence (all %d frames)"
       % len(FRAME_RESOURCES))
    log("  expected flight log after deploy:")
    log("    [TextureMotion] frame cycling 'datapani': 4 frames @ 0.07s (masked)")
    log("    [TextureMotion] frame cycling 'pillar': 8 frames @ 0.07s (unmasked)")
    log("    (and NO 'short read' / 'failed to load - scroll-only fallback' lines)")
    return True


# -------------------------------------------------------------------- main
def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--cs-path", default=None)
    ap.add_argument("--skip-runtime", action="store_true")
    ap.add_argument("--runtime-only", action="store_true")
    args = ap.parse_args()

    repo = find_repo_root(os.path.abspath(__file__))
    cs_path = args.cs_path
    if cs_path is None:
        cs_path = (os.path.join(repo, "GameMod", "TextureMotionManager.cs")
                   if repo else None)

    if args.runtime_only:
        if not cs_path or not os.path.isfile(cs_path):
            print("FAIL: --cs-path required for --runtime-only", file=sys.stderr)
            return 2
        good = section_source(cs_path, repo) and section_runtime(cs_path,
                                                                 repo)
        print("VERDICT: %s (runtime-only)" % ("PASS" if good else "FAIL"))
        return 0 if good else 1

    if repo is None:
        print("FAIL: could not find the OLMod repo root", file=sys.stderr)
        return 2
    if not cs_path or not os.path.isfile(cs_path):
        print("FAIL: TextureMotionManager.cs not found", file=sys.stderr)
        return 2

    results = []
    results.append(("build", section_build(repo)))
    results.append(("source", section_source(cs_path, repo)))
    results.append(("dll", section_dll(repo)))
    results.append(("git", section_git(repo)))
    results.append(("staged", section_staged(repo)))
    results.append(("sim", section_sim(cs_path, repo)))
    runtime_skipped = False
    if args.skip_runtime:
        log("== §7 runtime read SKIPPED (--skip-runtime) -- run "
            "--runtime-only on DarkCort ==")
        runtime_skipped = True
    else:
        results.append(("runtime", section_runtime(cs_path, repo)))

    bad = [name for name, good in results if not good]
    print()
    print("Section results: %s"
          % ", ".join("%s=%s" % (n, "PASS" if g else "FAIL")
                      for n, g in results))
    if bad:
        print("VERDICT: FAIL (%s)" % ", ".join(bad))
        return 1
    if runtime_skipped:
        print("VERDICT: PASS (runtime skipped -- prove it with "
              "--runtime-only before calling this fix verified)")
        return 0
    print("VERDICT: PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
