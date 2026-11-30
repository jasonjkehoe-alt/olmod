#!/usr/bin/env python3
# -*- coding: utf-8 -*-
r"""
verify_matcen_washout_fix.py — verifier for the matcen shimmer wash-out fix.

DLL-only fix (Nov 29, 2026): TextureMotionManager.ApplyGlow's unmasked
branch derives the emission colour from the texture's own mean, via the
Unity-free helper GameMod.GlowColorMath.HueMatchedGlowColor, normalised
so its brightest channel equals kGlowPeak (1.5, kGlowColor's peak).
The fixed warm yellow kGlowColor (1.5, 1.125, 0.1875) inverted matcen's
purple hue — emission alone (0.757, 0.337, 0.107) orange-amber, bright
texels clipping to (1.0, 1.0, 0.47) yellow-white. Dimming kGlowColor
alone does NOT fix it (the inversion is in the channel ratios, not the
magnitude); this verifier would FAIL a dim-only change.

NEW vs the Phase-2 converter verifier (tools/verify_matcen_shimmer.py):
that one is a converter verifier with stale baselines (converter
084e9c4, OLMod 2fe1ff3, live DLL 3ef926e9) and converter sections, and
it cannot express this DLL-only check. This is a NEW OLMod verifier
(tools/verify_matcen_washout_fix.py) + harness
(tools/verify_matcen_washout_fix_harness.cs); the converter verifier
is NOT extended. The converter verifier remains the authority for the
.sp / pre-render side; this one is the authority for the DLL glow side.

What it checks (DarkCort only — it builds and runs the DLL there):
  §0 preconditions: worktree, live DLL e5b62abf, live .sp 05ea2bd8,
      baseline 3db8e19 (room79-poke-manager-fix HEAD, the live DLL).
  §1 source + .csproj: GlowColorMath.cs exists and is Unity-free
      (no UnityEngine using / type refs); TextureMotionManager calls
      GlowColorMath.HueMatchedGlowColor in ApplyGlow's unmasked branch
      and falls back to kGlowColor; kGlowColor still (1.5, 1.125,
      0.1875); kGlowPeak == kGlowColor's max channel; the degenerate
      fallback literals match kGlowColor; mask thresholds, frame
      cycling, ping-pong, and the room-79 fix are untouched.
  §2 build: MSBuild Restore + Rebuild, Release, 0 errors, only the
      2 known warnings (CS0162, CS0414).
  §3 DLL strings: the built DLL contains GlowColorMath /
      HueMatchedGlowColor; the live DLL is untouched.
  §4 git scope: the diff vs baseline 3db8e19 touches ONLY
      GameMod/GlowColorMath.cs, GameMod/TextureMotionManager.cs,
      GameMod/GameMod.csproj, tools/verify_matcen_washout_fix.py,
      tools/verify_matcen_washout_fix_harness.cs (no other .cs, no
      .sp, no converter file).
  §5 emission colour (the NEW check): reads the per-texture means
      from the LIVE .sp (05ea2bd8) with the converter's
      inspect_sp_binary.py, re-implements the mask rule and the
      hue-matched glow independently in Python, runs the harness
      against the REAL built DLL, and confirms:
        - matcen is purple-hued: glow B > R > G, peak == 1.5, and
          the new emission (glow x mean) is B > R > G (purple), vs
          the old emission (kGlowColor x mean) which was R > G > B
          (orange-amber);
        - pillar and datascroll are unchanged within +/-0.05 per
          channel (new emission vs old emission);
        - datascroll is byte-identical (diff <= 1e-4);
        - energycenter1 and datapani are still MASKED (the mask
          rule's coverage/dark fractions put them in the masked
          branch, so the hue-matched glow does not apply);
        - the harness output matches the independent Python
          computation within 1e-4 (so the DLL really does what the
          formula says, not just what a comment claims).
      Plus two controls: black mean (0,0,0) -> kGlowColor, and pure
      red (1,0,0) -> (1.5, 0, 0).
  §6 live .sp + live DLL untouched (MD5), staged == built.
  §7 stage: copies the built DLL to
      C:\Users\admin\staging\matcen-washout-fix\GameMod.dll and
      re-runs the harness against the STAGED DLL — it must agree
      with the built DLL (same GLOW lines), and staged == built by
      hash.

Usage (on DarkCort, from the worktree root):
  C:\Python314\python.exe tools\verify_matcen_washout_fix.py
      [--worktree D:\matcen-washout-wt]
      [--sp "C:\ProgramData\Revival\Overload\d3_sp_level01.sp"]
      [--sp-parser D:\descent3-overload-converter\tools\inspect_sp_binary.py]
      [--staging C:\Users\admin\staging\matcen-washout-fix]
  Exit 0 = all checks pass; exit 1 = any FAIL. Prints "N PASS / M FAIL".
  Staged only — this verifier never deploys.
"""
import argparse
import hashlib
import re
import subprocess
import sys
from pathlib import Path

# --- expected state (from the investigation + the live build) --------------
BASELINE = "3db8e19"
LIVE_DLL_MD5 = "e5b62abfda8622bcd3efc7ef4ce0c5eb"   # room-79 fix, live DLL (SHA-256 bb1153ff...)
LIVE_SP_MD5 = "05ea2bd80cbc3b18f1bb9dbeaf3567d8"   # live L1 .sp
KGLOW = (1.5, 1.125, 0.1875)                     # kGlowColor, unchanged
KGLOW_PEAK = 1.5
# Mask rule (TextureMotionManager, unchanged by this fix):
MASK_BRIGHT = 450          # brightness (r+g+b, 0-765) >= 450 = bright core
MASK_DARK = 100            # brightness < 100 = dark field
MASK_MIN_COV = 0.05
MASK_MAX_COV = 0.80
MASK_MIN_DARK_FRAC = 0.10
# Textures the investigation measured (live .sp 05ea2bd8). The verifier
# re-reads the means from the .sp at runtime and uses these only as a
# sanity check that it is reading the right .sp (within +/-0.01).
KNOWN_MEANS = {
    "matcen": (0.504442, 0.299554, 0.572455),
    "pillar": (0.724242, 0.560510, 0.0),
    "datascroll": (0.123472, 0.0, 0.0),
    "datapani": (0.127652, 0.114254, 0.206063),
    "energycenter1": (0.407766, 0.400697, 0.074023),
}
# Which textures the mask rule puts in which branch (from the .sp means).
# matcen / pillar / datascroll are UNMASKED (hue-matched glow applies);
# energycenter1 / datapani are MASKED (kMaskGlowColor, unaffected).
UNMASKED = ["matcen", "pillar", "datascroll"]
MASKED = ["energycenter1", "datapani"]
# Tolerance for the "unchanged" regression check (new vs old emission).
UNCHANGED_TOL = 0.05
# Tolerance for harness-vs-Python agreement (float32 rounding).
HARNESS_TOL = 1e-4

MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
ALLOWED_WARNINGS = {"CS0162", "CS0414"}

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


def run(cmd, cwd=None):
    """Run a command, return (rc, stdout, stderr) as text."""
    p = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True,
                       errors="replace")
    return p.returncode, p.stdout, p.stderr


def strip_comments(code):
    """Remove // line comments and /* */ block comments from C# source,
    so marker checks do not trip on words that only appear in comments
    (e.g. "UnityEngine" in GlowColorMath.cs's header comment)."""
    code = re.sub(r"//.*", "", code)
    code = re.sub(r"/\*.*?\*/", "", code, flags=re.S)
    return code


def hue_matched_glow(mean):
    """Independent Python implementation of GlowColorMath.HueMatchedGlowColor."""
    peak = max(mean)
    if peak <= 0:
        return KGLOW
    scale = KGLOW_PEAK / peak
    return tuple(c * scale for c in mean)


def old_emission(mean):
    """The OLD unmasked emission: kGlowColor x mean."""
    return tuple(KGLOW[i] * mean[i] for i in range(3))


def mask_built(bright_frac, dark_frac):
    """Re-implementation of the BuildEmissionMask decision rule."""
    return (MASK_MIN_COV <= bright_frac <= MASK_MAX_COV
            and dark_frac >= MASK_MIN_DARK_FRAC)


def sp_texture_stats(sp_path, parser_path):
    """Read {name: (meanR, meanG, meanB, bright_frac, dark_frac)} from a .sp
    via the converter's inspect_sp_binary.py, patched to keep pixels."""
    src = parser_path.read_text(encoding="utf-8")
    old = ('            pixels = reader.read_array(reader.read_color32)\n'
           '            textures[tex_guid] = {\n'
           '                "name": tname,\n'
           '                "width": w,\n'
           '                "height": h,\n'
           '                "format": fmt,\n'
           '            }')
    if src.count(old) != 1:
        raise AssertionError("inspect_sp_binary.py patch anchor not found "
                             "(expected exactly 1 occurrence)")
    src = src.replace(old, old[:-len('            }')] +
                      '                "pixels": pixels,\n            }')
    g = {"__name__": "inspect_sp_binary_patched"}
    exec(compile(src, str(parser_path), "exec"), g)
    parsed = g["parse_sp_binary"](sp_path)
    out = {}
    for guid, t in parsed["textures"].items():
        px = t.get("pixels") or []
        if not px:
            continue
        n = len(px)
        mr = sum(p[0] for p in px) / (255.0 * n)
        mg = sum(p[1] for p in px) / (255.0 * n)
        mb = sum(p[2] for p in px) / (255.0 * n)
        bright = sum(1 for p in px if p[0] + p[1] + p[2] >= MASK_BRIGHT) / n
        dark = sum(1 for p in px if p[0] + p[1] + p[2] < MASK_DARK) / n
        out[t["name"].lower()] = (mr, mg, mb, bright, dark)
    return out


# ---------------------------------------------------------------- §0
def section0(worktree, sp_path, parser_path, staging):
    print("== §0 preconditions ==")
    if not worktree.is_dir():
        fail("worktree not found: %s" % worktree)
    else:
        ok("worktree exists: %s" % worktree)
    gm = worktree / "GameMod"
    if not (gm / "TextureMotionManager.cs").is_file():
        fail("TextureMotionManager.cs missing")
    else:
        ok("TextureMotionManager.cs present")
    if not (gm / "GlowColorMath.cs").is_file():
        fail("GlowColorMath.cs missing (new helper class)")
    else:
        ok("GlowColorMath.cs present")
    if not (worktree / "tools" / "verify_matcen_washout_fix.py").is_file():
        fail("verifier not in worktree tools/")
    else:
        ok("verifier in worktree tools/")
    if not (worktree / "tools" / "verify_matcen_washout_fix_harness.cs").is_file():
        fail("harness not in worktree tools/")
    else:
        ok("harness in worktree tools/")
    if not sp_path.is_file():
        fail("live .sp not found: %s" % sp_path)
    else:
        got = md5_of(sp_path)
        if got == LIVE_SP_MD5:
            ok("live .sp MD5 %s" % got)
        else:
            fail("live .sp MD5 %s != expected %s" % (got, LIVE_SP_MD5))
    if not parser_path.is_file():
        fail(".sp parser not found: %s" % parser_path)
    else:
        ok(".sp parser present: %s" % parser_path)
    live_dll = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll")
    if not live_dll.is_file():
        fail("live DLL not found: %s" % live_dll)
    else:
        got = md5_of(live_dll)
        if got == LIVE_DLL_MD5:
            ok("live DLL MD5 %s (room-79 fix)" % got)
        else:
            fail("live DLL MD5 %s != expected %s (room-79 fix)" % (got, LIVE_DLL_MD5))
    rc, out, _ = run(["git", "rev-parse", "HEAD"], cwd=str(worktree))
    if rc != 0:
        fail("git rev-parse HEAD failed in worktree")
    else:
        ok("worktree HEAD %s" % out.strip()[:12])


# ---------------------------------------------------------------- §1
def section1(worktree):
    print("== §1 source + .csproj ==")
    gm = worktree / "GameMod"
    tmm = (gm / "TextureMotionManager.cs").read_text(encoding="utf-8")
    gcm = (gm / "GlowColorMath.cs").read_text(encoding="utf-8")
    csproj = (gm / "GameMod.csproj").read_text(encoding="utf-8")

    # 1a. GlowColorMath.cs is Unity-free (comments stripped first — the
    # header comment legitimately mentions "UnityEngine" and "Color").
    gcm_code = strip_comments(gcm)
    if "UnityEngine" in gcm_code:
        fail("GlowColorMath.cs references UnityEngine (must stay Unity-free)")
    else:
        ok("GlowColorMath.cs has no UnityEngine reference (code only)")
    if re.search(r"\b(Texture|Texture2D|Color|Material|GameObject|Debug)\b", gcm_code):
        fail("GlowColorMath.cs references a Unity type")
    else:
        ok("GlowColorMath.cs references no Unity type (code only)")
    m = re.search(r"public static float\[\] HueMatchedGlowColor\(float meanR, float meanG, float meanB\)", gcm)
    if m:
        ok("GlowColorMath.HueMatchedGlowColor(float, float, float) -> float[] present")
    else:
        fail("GlowColorMath.HueMatchedGlowColor signature missing/wrong")
    m = re.search(r"public const float kGlowPeak = ([\d.]+)f;", gcm)
    if m and abs(float(m.group(1)) - KGLOW_PEAK) < 1e-9:
        ok("GlowColorMath.kGlowPeak == %.1f" % KGLOW_PEAK)
    else:
        fail("GlowColorMath.kGlowPeak missing or != %.1f" % KGLOW_PEAK)
    # Degenerate fallback literals match kGlowColor.
    if re.search(r"return new float\[\] \{ 1\.5f, 1\.125f, 0\.1875f \};", gcm):
        ok("degenerate fallback literals == kGlowColor (1.5, 1.125, 0.1875)")
    else:
        fail("degenerate fallback literals do not match kGlowColor")

    # 1b. TextureMotionManager calls the helper in the unmasked branch.
    if "GlowColorMath.HueMatchedGlowColor(meanR, meanG, meanB)" in tmm:
        ok("ApplyGlow unmasked branch calls GlowColorMath.HueMatchedGlowColor")
    else:
        fail("ApplyGlow does not call GlowColorMath.HueMatchedGlowColor")
    if "HueMatchedGlowColor" in tmm and "GlowColorMath.HueMatchedGlowColor" not in tmm:
        fail("TextureMotionManager still defines/calls its own HueMatchedGlowColor")
    if re.search(r"m\.SetColor\(\"_EmissionColor\", kGlowColor\);", tmm):
        ok("unmasked-branch fallback to kGlowColor still present")
    else:
        fail("unmasked-branch kGlowColor fallback missing")
    if "TryGetMeanColor(m.mainTexture" in tmm:
        ok("TryGetMeanColor(m.mainTexture, ...) call present")
    else:
        fail("TryGetMeanColor call missing from ApplyGlow")

    # 1c. kGlowColor unchanged; mask thresholds unchanged; no dim-only change.
    # Anchor to the full declaration: a bare "kGlowColor = new Color"
    # also matches inside kMaskGlowColor ("Mas[k]GlowColor").
    m = re.search(r"private static readonly Color kGlowColor = new Color\(([\d.]+)f, ([\d.]+)f, ([\d.]+)f\)", tmm)
    kg = tuple(float(x) for x in m.groups()) if m else None
    if kg == KGLOW:
        ok("kGlowColor unchanged (1.5, 1.125, 0.1875) — not a dim-only change")
    else:
        fail("kGlowColor changed to %s (expected %s)" % (kg, KGLOW))
    for name, val in [("kMaskBrightnessThreshold", "450"),
                      ("kMaskDarkBrightness", "100"),
                      ("kMaskMinCoverage", "0.05f"),
                      ("kMaskMaxCoverage", "0.80f"),
                      ("kMaskMinDarkFraction", "0.10f")]:
        if re.search(re.escape(name) + r"\s*=\s*" + re.escape(val), tmm):
            ok("mask constant %s == %s (unchanged)" % (name, val))
        else:
            fail("mask constant %s changed (expected %s)" % (name, val))
    m = re.search(r"kMaskGlowColor = new Color\(([\d.]+)f, ([\d.]+)f, ([\d.]+)f\)", tmm)
    if m and tuple(float(x) for x in m.groups()) == (1.0, 0.65, 0.0):
        ok("kMaskGlowColor unchanged (1.0, 0.65, 0.0)")
    else:
        fail("kMaskGlowColor changed")

    # 1d. Frame cycling / ping-pong / room-79 fix untouched.
    if "ComputeFrameIndex" in tmm and ("ping-pong" in tmm or "AttachFrames" in tmm):
        ok("frame cycling / ping-pong markers present")
    else:
        fail("frame cycling / ping-pong markers missing")
    r79 = (gm / "Room79PokeFix.cs").read_text(encoding="utf-8") if (gm / "Room79PokeFix.cs").is_file() else ""
    if "sm_0065_" in r79:
        ok("Room79PokeFix.cs still has the sm_0065_ instance names")
    else:
        fail("Room79PokeFix.cs changed (room-79 fix must be untouched)")
    if "CombinedProbe" in tmm or "TrapdoorMotion" in tmm:
        fail("TextureMotionManager.cs references probe/trapdoor code (scope creep)")
    else:
        ok("no probe/trapdoor references in TextureMotionManager.cs")

    # 1e. .csproj includes the new file.
    if '<Compile Include="GlowColorMath.cs" />' in csproj:
        ok("GameMod.csproj includes GlowColorMath.cs")
    else:
        fail("GameMod.csproj does not include GlowColorMath.cs")
    if '<Compile Include="TextureMotionManager.cs" />' in csproj:
        ok("GameMod.csproj still includes TextureMotionManager.cs")
    else:
        fail("GameMod.csproj lost TextureMotionManager.cs")


# ---------------------------------------------------------------- §2
def section2(worktree):
    print("== §2 build (MSBuild Restore + Rebuild, Release) ==")
    proj = worktree / "GameMod" / "GameMod.csproj"
    rc, out, err = run([MSBUILD, str(proj), "/t:Restore",
                        "/p:Configuration=Release", "/p:Platform=AnyCPU",
                        "/v:minimal", "/nologo"], cwd=str(worktree))
    if rc != 0:
        fail("MSBuild Restore failed (rc=%d): %s" % (rc, (err or out)[-500:]))
        return None
    ok("MSBuild Restore succeeded")
    rc, out, err = run([MSBUILD, str(proj), "/t:Rebuild",
                        "/p:Configuration=Release", "/p:Platform=AnyCPU",
                        "/v:minimal", "/nologo"], cwd=str(worktree))
    combined = out + err
    errs = re.findall(r"error [A-Z]+\d+:", combined)
    warns = re.findall(r"warning ([A-Z]+\d+):", combined)
    if rc != 0 or errs:
        fail("MSBuild Rebuild failed (rc=%d, errors=%s)" % (rc, errs[:5]))
        return None
    ok("MSBuild Rebuild succeeded, 0 errors")
    unknown = sorted(set(warns) - ALLOWED_WARNINGS)
    if unknown:
        fail("unexpected warnings: %s (allowed: %s)" % (unknown, sorted(ALLOWED_WARNINGS)))
    else:
        ok("only the 2 known warnings present: %s" % sorted(set(warns)))
    built = worktree / "GameMod" / "bin" / "Release" / "GameMod.dll"
    if not built.is_file():
        fail("built DLL not found: %s" % built)
        return None
    ok("built DLL: %s (MD5 %s)" % (built, md5_of(built)))
    return built


# ---------------------------------------------------------------- §3
def section3(built):
    print("== §3 DLL strings ==")
    data = built.read_bytes()
    for s in (b"GlowColorMath", b"HueMatchedGlowColor", b"TryGetMeanColor"):
        if s in data:
            ok("built DLL contains %r" % s.decode())
        else:
            fail("built DLL missing %r" % s.decode())
    # The built DLL must differ from the live DLL (the fix is in it).
    live = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll")
    if md5_of(built) == md5_of(live):
        fail("built DLL is byte-identical to the live DLL (fix not in it)")
    else:
        ok("built DLL differs from the live DLL (fix present)")


# ---------------------------------------------------------------- §4
def section4(worktree):
    print("== §4 git scope (diff vs baseline %s) ==" % BASELINE)
    rc, out, err = run(["git", "diff", "--name-only", BASELINE], cwd=str(worktree))
    if rc != 0:
        fail("git diff vs %s failed: %s" % (BASELINE, err.strip()[:200]))
        return
    rc2, out2, _ = run(["git", "status", "--porcelain"], cwd=str(worktree))
    changed = set(out.split()) | set(
        l[3:] for l in out2.splitlines() if l.startswith("?? "))
    allowed = {
        "GameMod/GlowColorMath.cs",
        "GameMod/TextureMotionManager.cs",
        "GameMod/GameMod.csproj",
        "tools/verify_matcen_washout_fix.py",
        "tools/verify_matcen_washout_fix_harness.cs",
        "docs/reports/matcen-washout-fix-2026-11-29.md",
    }
    extra = sorted(c for c in changed if c not in allowed)
    missing = sorted(c for c in allowed if c not in changed and c != "docs/reports/matcen-washout-fix-2026-11-29.md")
    if extra:
        fail("out-of-scope files changed vs %s: %s" % (BASELINE, extra))
    else:
        ok("no out-of-scope files changed vs %s" % BASELINE)
    if missing:
        fail("expected files missing from the diff: %s" % missing)
    else:
        ok("all expected files present in the diff")
    rc, out, _ = run(["git", "diff", "--stat", BASELINE, "--",
                      "GameMod/TextureMotionManager.cs"], cwd=str(worktree))
    print("    TextureMotionManager.cs diff stat: %s" % out.strip().replace("\n", " | "))


# ---------------------------------------------------------------- §5
def section5(worktree, built, sp_path, parser_path):
    print("== §5 emission colour (the NEW check) ==")
    harness_src = worktree / "tools" / "verify_matcen_washout_fix_harness.cs"
    harness_exe = worktree / "tools" / "verify_matcen_washout_fix_harness.exe"
    rc, out, err = run([CSC, "/nologo", "/target:exe",
                        "/out:" + str(harness_exe), str(harness_src)],
                       cwd=str(worktree / "tools"))
    if rc != 0 or not harness_exe.is_file():
        fail("harness compile failed (rc=%d): %s" % (rc, (err or out)[-400:]))
        return None
    ok("harness compiled: %s" % harness_exe)

    # §5a: means + mask decision from the live .sp.
    try:
        stats = sp_texture_stats(sp_path, parser_path)
    except Exception as ex:
        fail(".sp parse failed: %s" % ex)
        return None
    for name in list(KNOWN_MEANS):
        if name not in stats:
            fail(".sp has no texture %r" % name)
            return None
    for name, known in KNOWN_MEANS.items():
        got = stats[name][:3]
        if all(abs(got[i] - known[i]) <= 0.01 for i in range(3)):
            ok(".sp mean %s = (%.4f, %.4f, %.4f) (matches the live .sp)" % (name, *got))
        else:
            fail(".sp mean %s = (%.4f, %.4f, %.4f), expected ~(%.4f, %.4f, %.4f)"
                 % (name, *got, *known))
            return None
    for name in UNMASKED + MASKED:
        mr, mg, mb, bright, dark = stats[name]
        built_mask = mask_built(bright, dark)
        print("    %s: bright %.1f%% dark %.1f%% -> %s"
              % (name, 100 * bright, 100 * dark,
                 "MASKED" if built_mask else "unmasked"))
        if name in UNMASKED and built_mask:
            fail("%s should be UNMASKED but the mask rule builds a mask" % name)
        if name in MASKED and not built_mask:
            fail("%s should be MASKED but the mask rule skips it" % name)
    ok("mask branch per texture matches the investigation (matcen/pillar/datascroll unmasked, energycenter1/datapani masked)")

    # §5b: harness vs the real built DLL, vs the independent Python math.
    cases = []
    for name in UNMASKED:
        m = stats[name][:3]
        cases.append("%s:%.6f,%.6f,%.6f" % (name, m[0], m[1], m[2]))
    cases.append("control-black:0,0,0")
    cases.append("control-red:1,0,0")
    rc, out, err = run([str(harness_exe), str(built)] + cases,
                       cwd=str(worktree / "tools"))
    if rc != 0:
        fail("harness failed (rc=%d): %s" % (rc, (err or out)[-400:]))
        return None
    glow = {}
    for line in out.splitlines():
        m = re.match(r"GLOW (\S+) mean=\(([^)]+)\) glow=\(([^)]+)\) peak=([0-9.eE+-]+)", line)
        if m:
            glow[m.group(1)] = tuple(float(x) for x in m.group(3).split(","))
    if len(glow) != len(cases):
        fail("harness returned %d GLOW lines, expected %d" % (len(glow), len(cases)))
        return None
    ok("harness returned %d GLOW lines from the built DLL" % len(glow))
    for name in UNMASKED:
        expected = hue_matched_glow(stats[name][:3])
        got = glow[name]
        if all(abs(got[i] - expected[i]) <= HARNESS_TOL for i in range(3)):
            ok("harness %s glow (%.4f, %.4f, %.4f) matches Python (%.4f, %.4f, %.4f)"
               % (name, *got, *expected))
        else:
            fail("harness %s glow (%.4f, %.4f, %.4f) != Python (%.4f, %.4f, %.4f)"
                 % (name, *got, *expected))
    if all(abs(glow["control-black"][i] - KGLOW[i]) <= HARNESS_TOL for i in range(3)):
        ok("control-black -> kGlowColor (%.3f, %.3f, %.3f)" % glow["control-black"])
    else:
        fail("control-black -> %s, expected kGlowColor %s" % (glow["control-black"], KGLOW))
    if all(abs(glow["control-red"][i] - (1.5, 0.0, 0.0)[i]) <= HARNESS_TOL for i in range(3)):
        ok("control-red (1,0,0) -> (1.5, 0, 0)")
    else:
        fail("control-red -> %s, expected (1.5, 0, 0)" % (glow["control-red"],))

    # §5c: the colour verdicts.
    m = stats["matcen"][:3]
    g = glow["matcen"]
    new_em = tuple(g[i] * m[i] for i in range(3))
    old_em = old_emission(m)
    print("    matcen: glow (%.4f, %.4f, %.4f) peak %.4f; new emission (%.4f, %.4f, %.4f); old emission (%.4f, %.4f, %.4f)"
          % (g[0], g[1], g[2], max(g), new_em[0], new_em[1], new_em[2],
             old_em[0], old_em[1], old_em[2]))
    if g[2] > g[0] > g[1] and abs(max(g) - KGLOW_PEAK) <= 1e-4:
        ok("matcen glow is purple-hued B>R>G with peak %.1f" % KGLOW_PEAK)
    else:
        fail("matcen glow (%.4f, %.4f, %.4f) is not purple B>R>G peak %.1f"
             % (g[0], g[1], g[2], KGLOW_PEAK))
    if new_em[2] > new_em[0] > new_em[1]:
        ok("matcen new emission (%.3f, %.3f, %.3f) is purple B>R>G (was R>G>B orange-amber)"
           % new_em)
    else:
        fail("matcen new emission (%.3f, %.3f, %.3f) is not purple B>R>G" % new_em)
    if old_em[0] > old_em[1] > old_em[2]:
        ok("old emission confirmed orange-amber R>G>B (%.3f, %.3f, %.3f) — the bug this fix removes"
           % old_em)
    else:
        fail("old emission (%.3f, %.3f, %.3f) is not R>G>B — the baseline is wrong"
             % old_em)
    for name in ("pillar", "datascroll"):
        mm = stats[name][:3]
        new_e = tuple(glow[name][i] * mm[i] for i in range(3))
        old_e = old_emission(mm)
        diffs = [abs(new_e[i] - old_e[i]) for i in range(3)]
        print("    %s: new emission (%.4f, %.4f, %.4f) vs old (%.4f, %.4f, %.4f), max diff %.4f"
              % (name, *new_e, *old_e, max(diffs)))
        if max(diffs) <= UNCHANGED_TOL:
            ok("%s emission unchanged within +/-%.2f (max diff %.4f)" % (name, UNCHANGED_TOL, max(diffs)))
        else:
            fail("%s emission changed by %.4f (> +/-%.2f)" % (name, max(diffs), UNCHANGED_TOL))
    mm = stats["datascroll"][:3]
    new_e = tuple(glow["datascroll"][i] * mm[i] for i in range(3))
    old_e = old_emission(mm)
    if all(abs(new_e[i] - old_e[i]) <= 1e-4 for i in range(3)):
        ok("datascroll emission byte-identical (diff <= 1e-4)")
    else:
        fail("datascroll emission not byte-identical: %s vs %s" % (new_e, old_e))
    return glow, cases


# ---------------------------------------------------------------- §6
def section6(sp_path):
    print("== §6 live .sp + live DLL untouched ==")
    got = md5_of(sp_path)
    if got == LIVE_SP_MD5:
        ok("live .sp still MD5 %s (untouched)" % got)
    else:
        fail("live .sp changed: %s != %s" % (got, LIVE_SP_MD5))
    live = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll")
    got = md5_of(live)
    if got == LIVE_DLL_MD5:
        ok("live DLL still MD5 %s (untouched — staged only)" % got)
    else:
        fail("live DLL changed: %s != %s" % (got, LIVE_DLL_MD5))


# ---------------------------------------------------------------- §7
def section7(worktree, built, glow_built, cases, staging):
    print("== §7 stage ==")
    staging.mkdir(parents=True, exist_ok=True)
    staged = staging / "GameMod.dll"
    staged.write_bytes(built.read_bytes())
    if md5_of(staged) == md5_of(built):
        ok("staged DLL == built DLL (MD5 %s)" % md5_of(staged))
    else:
        fail("staged DLL != built DLL")
        return
    ok("staged: %s" % staged)
    # Harness against the STAGED DLL — must agree with the built DLL.
    harness_exe = worktree / "tools" / "verify_matcen_washout_fix_harness.exe"
    # Same inputs as §5 (the live .sp means + the two controls), so the
    # staged-vs-built comparison is exact, not hostage to rounding.
    rc, out, err = run([str(harness_exe), str(staged)] + cases,
                       cwd=str(worktree / "tools"))
    if rc != 0:
        fail("harness vs staged DLL failed (rc=%d): %s" % (rc, (err or out)[-400:]))
        return
    glow_staged = {}
    for line in out.splitlines():
        m = re.match(r"GLOW (\S+) mean=\(([^)]+)\) glow=\(([^)]+)\) peak=", line)
        if m:
            glow_staged[m.group(1)] = tuple(float(x) for x in m.group(3).split(","))
    agree = True
    for name in ("matcen", "pillar", "datascroll", "control-black", "control-red"):
        if name not in glow_staged:
            fail("staged harness missing %s" % name)
            agree = False
        elif any(abs(glow_staged[name][i] - glow_built[name][i]) > HARNESS_TOL for i in range(3)):
            fail("staged DLL %s glow %s != built DLL %s" % (name, glow_staged[name], glow_built[name]))
            agree = False
    if agree:
        ok("staged DLL harness output agrees with the built DLL (all 5 cases)")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--worktree", default=r"D:\matcen-washout-wt")
    ap.add_argument("--sp", default=r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp")
    ap.add_argument("--sp-parser",
                    default=r"D:\descent3-overload-converter\tools\inspect_sp_binary.py")
    ap.add_argument("--staging", default=r"C:\Users\admin\staging\matcen-washout-fix")
    args = ap.parse_args()
    worktree = Path(args.worktree)
    sp_path = Path(args.sp)
    parser_path = Path(args.sp_parser)
    staging = Path(args.staging)

    section0(worktree, sp_path, parser_path, staging)
    section1(worktree)
    built = section2(worktree)
    if built is not None:
        section3(built)
    section4(worktree)
    glow_built = None
    cases_built = None
    if built is not None:
        glow_built, cases_built = section5(worktree, built, sp_path, parser_path)
    section6(sp_path)
    if built is not None and glow_built is not None:
        section7(worktree, built, glow_built, cases_built, staging)

    print("== result: %d PASS / %d FAIL ==" % (len(PASSES), len(FAILURES)))
    if FAILURES:
        print("FAILURES:")
        for f in FAILURES:
            print("  - " + f)
        return 1
    print("ALL CHECKS PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
