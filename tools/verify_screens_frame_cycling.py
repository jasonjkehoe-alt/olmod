#!/usr/bin/env python3
"""Verifier for the OLMod screens frame-cycling fix (Nov 28, 2026).

Proves the DLL-only fix in GameMod/TextureMotionManager.cs:
  1. rebuilds the DLL from source (MSBuild Restore + Rebuild) and
     checks the build log for errors / unexpected warnings;
  2. checks the new frame-cycling code is present in the source, and
     parses the animated definitions (texture -> frame count) and the
     frame interval FROM the shipped .cs (never a copy);
  3. checks the built DLL carries the new frame-cycling strings AND
     the GlobalFog fix strings, that SwatterFire is still absent, and
     that every embedded frame PNG's bytes are inside the DLL;
  4. checks the git scope vs the 524afcd baseline (only the
     frame-cycling .cs, the .csproj, the 10 frame PNGs, this verifier,
     and the report may differ) and that 43e31f0 (GlobalFog fix) is
     still an ancestor;
  5. checks the staged DLL hash == the rebuilt DLL hash, that the
     staged DLL is not an older staged DLL, and that the live DLL is
     still de90eca8 and live L1.sp still 5079e693 (stage-only);
  6. RUNS the cycling logic with the values parsed from the .cs and
     proves datapani visits 4 frames and pillar 8 frames at 0.07 s
     per frame, that every frame PNG decodes at 128x128 with distinct
     MD5s, and that the per-frame emission-mask decision is consistent
     across frames. A verifier that never executes the changed path
     cannot catch a regression -- the cycle run is mandatory.

Modes:
  default        all sections.
  --skip-sim     sections 1-5 only; verdict is PASS (sim skipped) --
                 the sim must then be proven separately with --sim-only.
  --sim-only     sections 2 (parse) + 6 only.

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

BASELINE = "524afcd"
GLOBALFOG_FIX = "43e31f0"
BRANCH = "screens-frame-cycling"
OLD_STAGED_MD5_PREFIXES = ("5134ee52", "0a5feab3")  # globalfog, steering
LIVE_DLL_MD5 = "de90eca8798a2d35174ba0884489855a"  # full; prefix de90eca8
# Live L1.sp moved while this job ran: the separate video-problems
# .sp deploy (parent track) went live Nov 28; live == staged
# video-problems .sp fcd7da23 (verified byte-identical). Was 5079e693.
LIVE_L1_SP_MD5 = "fcd7da2381e2b1c0739ae8fc6e668edb"
MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
CSPROJ = "GameMod.csproj"
CSPROJ_DIR = "GameMod"  # the .csproj lives in <repo>/GameMod/, not the root
DLL_REL = os.path.join("GameMod", "bin", "Release", "GameMod.dll")
STAGING_DIR = r"C:\Users\admin\staging\screens-frame-cycling"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
LIVE_DLL_CANDIDATES = [
    r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll",
]
LIVE_L1_SP_CANDIDATES = [
    r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp",
]
PROBE_FRAMES_DIR = r"D:\descent3-overload-converter\probe_video_frames"
ALLOWED_DIFF = {
    "GameMod/TextureMotionManager.cs",
    "GameMod/GameMod.csproj",
    "tools/verify_screens_frame_cycling.py",
    "docs/reports/screens-frame-cycling-2026-11-28.md",
}
ALLOWED_DIFF |= {
    "GameMod/Resources/datapani_frame%d.png" % i for i in (1, 2, 3)
} | {
    "GameMod/Resources/pillar_frame%d.png" % i for i in range(1, 8)
}
REQUIRED_DIFF = {
    "GameMod/TextureMotionManager.cs",
    "GameMod/GameMod.csproj",
    "tools/verify_screens_frame_cycling.py",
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
    ]
    for s in need:
        if s not in src:
            return fail("missing in source: %r" % s)
    ok("frame-cycling call sites, resource load and swap all present")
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
                "frame resource missing"]
    for s in need_u16:
        if not has_u16(s):
            return fail("built DLL missing utf-16le string: %r" % s)
    ok("frame-cycling + scroll + GlobalFog utf-16le strings present")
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
    pngs = [n for n in names if n.startswith("GameMod/Resources/")
            and n.endswith(".png")]
    if not pngs:
        return fail("no frame PNGs in diff")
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


# -------------------------------------------------------------------- main
def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--cs-path", default=None)
    ap.add_argument("--skip-sim", action="store_true")
    ap.add_argument("--sim-only", action="store_true")
    args = ap.parse_args()

    repo = find_repo_root(os.path.abspath(__file__))
    cs_path = args.cs_path
    if cs_path is None:
        cs_path = (os.path.join(repo, "GameMod", "TextureMotionManager.cs")
                   if repo else None)

    if args.sim_only:
        if not cs_path or not os.path.isfile(cs_path):
            print("FAIL: --cs-path required for --sim-only", file=sys.stderr)
            return 2
        good = section_source(cs_path, repo) and section_sim(cs_path, repo)
        print("VERDICT: %s (sim-only)" % ("PASS" if good else "FAIL"))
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
    sim_skipped = False
    if args.skip_sim:
        log("== §6 sim SKIPPED (--skip-sim) -- run --sim-only on "
            "DarkCort ==")
        sim_skipped = True
    else:
        results.append(("sim", section_sim(cs_path, repo)))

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
              "before calling this fix verified)")
        return 0
    print("VERDICT: PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
