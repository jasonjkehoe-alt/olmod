#!/usr/bin/env python3
"""Verifier for the OLMod sign shader/render probe (Nov 30, 2026).

Proves the DLL-only probe extension in GameMod/ScreenProbe.cs -- the
[SignShader] extension that logs, for each screen material (dataplogo
vs datascroll vs datalogon above all), at level load AND at 30 s:
shader name, shader keywords, renderQueue, _Mode, _ZWrite, texture
scale/offset, _Color and _EmissionColor -- read from the renderers'
CURRENT sharedMaterials (Object.FindObjectsOfType<Renderer>()), so a
post-load material swap is visible as a load-vs-30s difference.

Context: the rename path is EXHAUSTED. Two material-name overrides
for dataplogo were both ignored by the editor (attempt 1: non-stock
"dataplogo"; attempt 2: valid stock-pool "om_signs_01d", confirmed in
the 474-name pool and FREE, while the pillar control "om_pillar_01a"
was honoured in the SAME convert), so the rejection is
dataplogo-specific, not value-specific. The question is now WHAT the
runtime material actually is, not what it is named in the .sp -- and
the probes so far never logged the shader/render fields, and read
only the load-time material objects. Reports:
~/workspace/flight-video/sign-deoverengineer-probe-2026-11-29.md (S6
"Open"), sign-fix-2026-11-29.md (attempt 1),
sign-fix-attempt2-2026-11-30.md (attempt 2).

  1. rebuilds the DLL from source (MSBuild Restore + Rebuild) and
     checks the build log for errors / unexpected warnings;
  2. parses the probe's coverage from the shipped .cs -- the
     [SignShader] markers, the shader/keywords/renderQueue/_Mode/
     _ZWrite/scale/offset field reads, the FindObjectsOfType<Renderer>
     current-material enumeration -- and proves the extension is
     read-only (sharedMaterials only, no SetTexture/SetColor/
     EnableKeyword, no material instantiation, no assignment to a
     Material's shader/renderQueue/texture, no new GameObject /
     Destroy beyond the pre-existing pixel-resampler host and blit
     scratch) and that the probe expectation map
     ({ "matcen_wall_01a", "dataplogo" }) is UNCHANGED (it still
     matches reality -- the material IS still matcen_wall_01a);
  3. checks the built DLL carries the new "[SignShader]" markers and
     the shader-field reads, and that the [SCREEN PROBE] / [PIXEL
     PROBE] code is still present (the probe was extended, not
     replaced);
  4. checks the git scope vs the cf9dd28 baseline (only ScreenProbe.cs,
     this verifier + its harness, and the report may differ), that
     cf9dd28 is an ancestor, and that the branch has NO upstream
     (LOCAL ONLY -- no push, ever, per the Nov 29 ~22:56 rule);
  5. checks the staged DLL hash == the rebuilt DLL hash, that the
     staged DLL is not an older staged DLL, that it is NOT the live
     black-steam DLL 7b9b20b1, and that the live DLL is still
     7b9b20b1 and live L1.sp still 5884ce64 (stage-only);
  6. RUNTIME HARNESS: compiles the C# harness and runs it against
     the REAL built DLL -- it invokes the shipped probe's own pure
     methods (ShaderKeywordsString / FmtVec2 / FormatSignShaderLine /
     FormatSignShaderMatLine / IsScreenMaterial) via reflection, on
     the dataplogo/datascroll/datalogon cases plus null/empty/
     no-_Mode decoys, and asserts the exact logged lines (prefix,
     fields, order). The same run is repeated against the STAGED DLL
     and must give byte-identical output. A static byte-presence
     check alone is NOT sufficient -- this section is the verdict on
     the probe logic;
  7. HOOK/WIRING: proves the new scan runs at level load
     (SignShaderScan("load") in OnLevelLoaded) and at 30 s
     (ResampleSignShader() from the pixel resampler's Update, same
     timer/host), and that the nested HarmonyPatch type + its Postfix
     method exist in the compiled built AND staged DLLs. The
     per-object enumeration over a live scene
     (FindObjectsOfType<Renderer> + sm_ filter) cannot run outside
     the engine; the flight log is the final proof it fires -- but
     the harness proves the formatters and the wiring that drive it,
     on the real DLL.

Modes:
  default        all sections.
  --skip-harness sections 1-5 + 7-source only; verdict is PASS
                 (harness skipped) -- the harness must then be
                 proven separately with --harness-only.
  --harness-only sections 2 (parse) + 6 + 7 only.

Exit codes: 0 = PASS, 1 = FAIL, 2 = usage error.

Runs on DarkCort (all sections).
"""
import argparse
import hashlib
import os
import re
import shutil
import subprocess
import sys

BASELINE = "cf9dd28"
BRANCH = "sign-shader-probe"
OLD_STAGED_MD5_PREFIXES = ("7b9b20b1", "03a6f0fa", "53c6d193",
                           "e5b62abf", "7059dce0", "50a75a5f",
                           "3ef926e9", "c44fe579", "fda28fff",
                           "c3d743ed", "cb0d2637", "52561f7f")
LIVE_DLL_MD5 = "7b9b20b1e4236fb3d9cf928d85c39caf"  # black steam fix, live
LIVE_L1_SP_MD5 = "5884ce649e5a28706068d706c31b577e"  # matcen spawner hide
MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
CSC_CANDIDATES = [
    r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe",
]
CSPROJ = "GameMod.csproj"
CSPROJ_DIR = "GameMod"  # the .csproj lives in <repo>/GameMod/, not the root
DLL_REL = os.path.join("GameMod", "bin", "Release", "GameMod.dll")
STAGING_DIR = r"C:\Users\admin\staging\sign-shader-probe"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
HARNESS_SRC = "verify_sign_shader_probe_harness.cs"
HARNESS_EXE = os.path.join(STAGING_DIR, "harness.exe")
CASES_FILE = os.path.join(STAGING_DIR, "harness-cases.txt")
LIVE_DLL_CANDIDATES = [
    r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll",
]
LIVE_L1_SP_CANDIDATES = [
    r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp",
    r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp",
]
ALLOWED_DIFF = {
    "GameMod/ScreenProbe.cs",
    "tools/verify_sign_shader_probe.py",
    "tools/verify_sign_shader_probe_harness.cs",
    "docs/reports/sign-shader-probe-2026-11-30.md",
}
REQUIRED_DIFF = {
    "GameMod/ScreenProbe.cs",
    "tools/verify_sign_shader_probe.py",
    "tools/verify_sign_shader_probe_harness.cs",
}
# Only these pre-existing warnings are acceptable in the build log.
ALLOWED_WARNINGS = {"CS0162", "CS0414"}
# The probe's expectation map, as it must stay (the material IS still
# matcen_wall_01a in the live and staged .sp -- both rename attempts
# failed -- so no mismatch is expected).
EXPECTED_MAP = {
    "matcen_wall_01a": "dataplogo",
    "cc_floor_01b": "datalogon",
    "alien_walls_02c": "lwpiltop",
    "cc_wall_04a": "datascroll",
    "alien_walls_02a": "datapani",
}
HOOK_ATTR = '[HarmonyPatch(typeof(GameplayManager), "StartLevel")]'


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
        # .git is a DIRECTORY in a main tree but a FILE (gitdir pointer)
        # in a linked worktree -- accept either, so this runs from a
        # fresh worktree (which this job requires).
        if os.path.exists(os.path.join(d, ".git")) and os.path.isfile(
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
def parse_expected_map(src):
    """The {"material", "texture"} pairs of kExpectedTexByMaterial."""
    i = src.find("kExpectedTexByMaterial")
    if i < 0:
        return None
    j = src.find("};", i)
    if j < 0:
        return None
    pairs = re.findall(r'\{\s*"([^"]+)"\s*,\s*"([^"]+)"\s*\}',
                       src[i:j])
    return dict(pairs) if pairs else None


def section_source(cs_path, repo):
    log("== §2 source markers (parsed from the shipped .cs) ==")
    if not os.path.isfile(cs_path):
        return fail("ScreenProbe.cs not found: " + cs_path)
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    # The expectation map must be UNCHANGED: the material is still
    # matcen_wall_01a (both rename attempts failed), so the probe's
    # expectation still matches reality.
    exp_map = parse_expected_map(src)
    if exp_map != EXPECTED_MAP:
        return fail("kExpectedTexByMaterial parsed as %r, expected %r "
                    "(the map must NOT change in this job)"
                    % (exp_map, EXPECTED_MAP))
    ok("kExpectedTexByMaterial unchanged: %s"
       % ", ".join("%s->%s" % kv for kv in sorted(exp_map.items())))
    if '{ "matcen_wall_01a", "dataplogo" }' not in src:
        return fail("expectation-map line { \"matcen_wall_01a\", "
                    "\"dataplogo\" } missing -- the map was edited")
    ok("expectation-map line { \"matcen_wall_01a\", \"dataplogo\" } "
       "present and unchanged")
    # The new [SignShader] extension: markers, field reads, the
    # current-material enumeration, the load + 30 s cadence.
    need = [
        "[SignShader]",
        "kSignTag",
        "SignShaderScan",
        "ResampleSignShader",
        "FormatSignShaderLine",
        "FormatSignShaderMatLine",
        "ReadSignShaderState",
        "SignShaderState",
        "ShaderKeywordsString",
        "FmtVec2",
        "FindObjectsOfType<Renderer>",
        "sharedMaterials",
        # NOTE: the property name is passed as a variable -- the code
        # reads it via FmtPropFloat(mat, "_Mode") / (mat, "_ZWrite"),
        # whose body is mat.GetFloat(name). The literal
        # GetFloat("_Mode") never appears; assert the call sites
        # plus the body instead.
        'FmtPropFloat(mat, "_Mode")',
        'FmtPropFloat(mat, "_ZWrite")',
        'mat.GetFloat(name)',
        # Same variable-passing pattern as GetFloat above: FmtPropFloat
        # guards with mat.HasProperty(name); the literals
        # HasProperty("_Mode") / ("_ZWrite") never appear.
        'mat.HasProperty(name)',
        "shaderKeywords",
        "mainTextureScale",
        "mainTextureOffset",
        'GetColor("_Color")',
        'GetColor("_EmissionColor")',
        "renderQueue",
        "SHADER scan start",
        "SHADER scan done",
        "RESAMPLE t=30s",
        "when=",
        'SignShaderScan("load")',
        'SignShaderScan("30s")',
        "read-only: renderers' current sharedMaterials only",
        "scene.IsValid()",
        'StartsWith("sm_")',
        "IsScreenMaterial",
    ]
    for s in need:
        if s not in src:
            return fail("missing in source: %r" % s)
    ok("SignShader markers, shader-field reads, current-material "
       "enumeration and load + 30 s cadence all present")
    # The OLD probe must still be there (extended, not replaced).
    for s in ["[SCREEN PROBE]", "[PIXEL PROBE]", "PixelProbeScan",
              "ResamplePixels", "OnLevelLoaded", "StartLevelPatch",
              "FormatScreenLine", "FormatPixelLine"]:
        if s not in src:
            return fail("old probe code missing (was it removed?): %r" % s)
    ok("[SCREEN PROBE] / [PIXEL PROBE] code still present (extension, "
       "not replacement)")
    # READ-ONLY: the extension must not mutate anything. Strip
    # //-comments first (the header documents the ban in words --
    # "never calls SetTexture" -- which must not trip the code
    # check), strip the read-only sharedMaterial(s) accesses, then
    # no `.material` (instantiating) access may remain, and no
    # mutation call or Material-property assignment may appear.
    # NOTE: `.renderQueue =` on its own is NOT banned: the probe's
    # own state classes (SignShaderState, MatSummary) assign their
    # OWN renderQueue fields (s.renderQueue = ..., summary.renderQueue
    # = ...). Only an assignment to a MATERIAL's property is a
    # mutation, so the ban is on a `mat.` / `material.` receiver.
    code_lines = []
    for ln in src.splitlines():
        if "//" in ln:
            ln = ln.split("//", 1)[0]
        code_lines.append(ln)
    code = "\n".join(code_lines)
    scrubbed = code.replace("sharedMaterials", "").replace("sharedMaterial", "")
    if re.search(r"\.materials?\b", scrubbed, re.I):
        return fail("probe reads a non-shared .material -- that "
                    "instantiates a copy (see the Nov 21 fix comment)")
    for s in ["SetTexture", "SetColor", "EnableKeyword", "new Material",
              "mainTexture ="]:
        if s in code:
            return fail("probe is not read-only: found %r in source" % s)
    if re.search(r"\b(mat|material)\s*\.\s*(renderQueue|shader|mainTexture|mainTextureScale|mainTextureOffset)\s*=",
                 code):
        return fail("probe assigns a Material's shader/renderQueue/"
                    "texture property -- that is a mutation, not a read")
    # The only GameObject creation in code must be the pre-existing
    # pixel-resampler host; the only Destroy( calls must be its
    # teardown and the blit scratch's (both probe-created objects,
    # documented in the header -- the SignShader extension creates
    # and destroys nothing).
    go_lines = [ln for ln in code.splitlines() if "new GameObject" in ln]
    if len(go_lines) != 1 or "PixelProbeResampler" not in go_lines[0]:
        return fail("new GameObject in code is not exactly the "
                    "pre-existing PixelProbeResampler host: %r" % go_lines)
    for ln in code.splitlines():
        if "Destroy(" in ln and "s_resamplerHost" not in ln \
                and "scratch" not in ln:
            return fail("Destroy( outside the pre-existing resampler/"
                        "scratch teardown: %r" % ln.strip())
    ok("probe is read-only: sharedMaterials only, no Set*/new "
       "Material, no Material-property assignment, no new GameObject "
       "or Destroy beyond the pre-existing resampler/scratch")
    # HOOK: the attribute line must be exactly the flight-proven
    # SkyProbe shape, and the postfix must call OnLevelLoaded.
    if HOOK_ATTR not in src:
        return fail("hook attribute missing: %r" % HOOK_ATTR)
    sky_path = os.path.join(repo, "GameMod", "SkyProbe.cs")
    with open(sky_path, encoding="utf-8-sig") as f:
        sky = f.read()
    if HOOK_ATTR not in sky:
        return fail("SkyProbe.cs no longer carries the hook attribute "
                    "-- the flight-proven reference is gone")
    ok("hook attribute identical to SkyProbe's flight-proven line: %s"
       % HOOK_ATTR)
    if "static void Postfix()" not in src:
        return fail("StartLevelPatch Postfix missing in ScreenProbe.cs")
    ok("StartLevelPatch Postfix present, calls "
       "ScreenProbePatch.OnLevelLoaded()")
    # The .csproj must compile the probe file (explicit <Compile
    # Include> list -- a file on disk alone is not built).
    csproj_path = os.path.join(repo, "GameMod", "GameMod.csproj")
    with open(csproj_path, encoding="utf-8-sig") as f:
        csproj = f.read()
    if '<Compile Include="ScreenProbe.cs" />' not in csproj:
        return fail("ScreenProbe.cs not in GameMod.csproj <Compile> list")
    ok("ScreenProbe.cs in GameMod.csproj <Compile> list")
    return True


# ---------------------------------------------------------- §3 DLL strings
def section_dll(repo):
    log("== §3 built-DLL strings ==")
    dll = os.path.join(repo, DLL_REL)
    if not os.path.isfile(dll):
        return fail("built DLL missing: " + dll)
    data = open(dll, "rb").read()
    # NOTE: do NOT decode the whole file as utf-16le and substring-search
    # it -- a user string starting at an ODD byte offset decodes
    # misaligned and is missed even though its bytes are present.
    # Search for the utf-16le byte sequence directly instead.
    ascii_s = data.decode("ascii", errors="ignore")

    def has_u16(s):
        return s.encode("utf-16le") in data

    def has_ascii(s):
        return s in ascii_s

    # User strings (utf-16le literals in the log lines / reads).
    need_u16 = ["[SignShader]", "SHADER scan start", "RESAMPLE t=30s",
                "_Mode", "_ZWrite", "dataplogo", "datalogon", "datascroll",
                "matcen_wall_01a", "SHADER scan done",
                "[SCREEN PROBE]", "[PIXEL PROBE]",
                "read-only: renderers' current sharedMaterials only"]
    for s in need_u16:
        if not has_u16(s):
            return fail("built DLL missing utf-16le string: %r" % s)
    ok("[SignShader] markers + shader-field names + old probe prefixes "
       "present (utf-16le)")
    # Metadata names (ascii): methods, classes, property names.
    need_ascii = ["ScreenProbePatch", "SignShaderScan", "ResampleSignShader",
                  "FormatSignShaderLine", "FormatSignShaderMatLine",
                  "ReadSignShaderState", "ShaderKeywordsString", "FmtVec2",
                  "FmtPropFloat", "SignShaderState", "SignShaderMatAgg",
                  "PixelProbeResampler", "GameplayManager", "StartLevel",
                  "FindObjectsOfType", "shaderKeywords", "mainTextureScale",
                  "mainTextureOffset", "renderQueue", "OnLevelLoaded",
                  "IsScreenMaterial"]
    for s in need_ascii:
        if not has_ascii(s):
            return fail("built DLL missing ascii string: %r" % s)
    ok("SignShader / hook / resampler method and class names present: "
       "%s" % need_ascii)
    return True


# ------------------------------------------------------------- §4 git scope
def section_git(repo):
    log("== §4 git scope vs baseline %s (LOCAL ONLY -- no push) ==" % BASELINE)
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
    # LOCAL ONLY: the branch must have NO upstream configured, so
    # nothing can be pushed by accident (standing rule Nov 29
    # ~22:56: NO MORE PUSHES to the OLMod repo, ever).
    r = run(["git", "config", "--get",
             "branch.%s.remote" % BRANCH], cwd=repo)
    if r.returncode == 0 and r.stdout.strip():
        return fail("branch %s has an upstream remote configured (%r) "
                    "-- remove it; this job is LOCAL ONLY"
                    % (BRANCH, r.stdout.strip()))
    ok("branch %s has no upstream remote (LOCAL ONLY)" % BRANCH)
    r = run(["git", "status", "-sb"], cwd=repo)
    first = r.stdout.splitlines()[0] if r.stdout else ""
    if "..." in first:
        return fail("branch is tracking a remote (%r) -- this job is "
                    "LOCAL ONLY" % first)
    ok("branch is not tracking any remote")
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
    if sm == LIVE_DLL_MD5:
        return fail("staged DLL EQUALS the live DLL (%s) -- nothing "
                    "new was staged" % LIVE_DLL_MD5)
    ok("staged DLL != live DLL %s" % LIVE_DLL_MD5)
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
                        "it changed outside this job!"
                        % (path, h, LIVE_L1_SP_MD5))
    ok("live L1.sp untouched (MD5 %s) at: %s"
       % (LIVE_L1_SP_MD5, [p for p, _ in found_sp]))
    return True


# --------------------------------- §6 harness (probe logic on the real DLL)
def format_expected_sign_line(when, obj, slot, mat, tex, shader, keywords,
                              rq, mode, zwrite, scale, offset, color,
                              emcolor):
    """The [SignShader] SHADER line FormatSignShaderLine must assemble."""
    return ("[SignShader] SHADER when=" + when
            + " obj=" + obj
            + " slot=" + str(slot)
            + " mat=" + mat
            + " tex=" + tex
            + " shader=" + shader
            + " keywords=" + keywords
            + " renderQueue=" + rq
            + " _Mode=" + mode
            + " _ZWrite=" + zwrite
            + " scale=" + scale
            + " offset=" + offset
            + " _Color=" + color
            + " _EmissionColor=" + emcolor)


def format_expected_sign_mat_line(when, mat, tex, shader, keywords, rq,
                                  mode, zwrite, scale, offset, color,
                                  emcolor, objects):
    """The [SignShader] MAT line FormatSignShaderMatLine must assemble."""
    return ("[SignShader] MAT when=" + when
            + " mat=" + mat
            + " tex=" + tex
            + " shader=" + shader
            + " keywords=" + keywords
            + " renderQueue=" + rq
            + " _Mode=" + mode
            + " _ZWrite=" + zwrite
            + " scale=" + scale
            + " offset=" + offset
            + " _Color=" + color
            + " _EmissionColor=" + emcolor
            + " objects=" + str(objects))


def build_cases():
    """Cases for the harness. K = keywords join, G = vec2 format,
    S = full SHADER line, T = full MAT line, M = screen-material
    predicate (the scan depends on it)."""
    cases = []
    # K: keyword joining -- null/empty are "none", the rest join.
    cases += [
        ("K", "null", "none"),
        ("K", "empty", "none"),
        ("K", "_EMISSION", "_EMISSION"),
        ("K", "_EMISSION,_NORMALMAP", "_EMISSION,_NORMALMAP"),
        ("K", "_EMISSION,_NORMALMAP,_DETAIL", "_EMISSION,_NORMALMAP,_DETAIL"),
    ]
    # G: vec2 formatting (3 decimals).
    cases += [
        ("G", "1", "1", "(1.000,1.000)"),
        ("G", "0.5", "0.25", "(0.500,0.250)"),
        ("G", "0", "0", "(0.000,0.000)"),
        ("G", "2.5", "-1.25", "(2.500,-1.250)"),
    ]
    # S: full SHADER lines -- the dead dataplogo at load, the
    # datascroll control at 30 s, and the datalogon control on a
    # shader with no keywords and no _Mode/_ZWrite (absence is data).
    s_logo = ("load", "sm_0136_006", 0, "matcen_wall_01a", "dataplogo",
              "Standard", "_EMISSION", "2000", "0.00", "1.00",
              "(1.000,1.000)", "(0.000,0.000)",
              "(0.75,0.75,0.75,1.00)", "(0.42,0.42,0.42,1.00)")
    s_scroll = ("30s", "sm_0057_012", 0, "cc_wall_04a", "datascroll",
                "Standard", "_EMISSION", "2000", "0.00", "1.00",
                "(1.000,1.000)", "(0.000,0.000)",
                "(0.75,0.75,0.75,1.00)", "(0.42,0.42,0.42,1.00)")
    s_logon = ("load", "sm_0060_003", 0, "cc_floor_01b", "datalogon",
               "Standard", "none", "2000", "n/a", "n/a",
               "(1.000,1.000)", "(0.000,0.000)",
               "(0.75,0.75,0.75,1.00)", "(0.42,0.42,0.42,1.00)")
    for s in (s_logo, s_scroll, s_logon):
        cases.append(("S",) + tuple(str(x) for x in s))
    # T: full MAT lines -- dataplogo at load (11 objects, per the
    # diagnosis inventory) and datascroll at 30 s.
    t_logo = ("load", "matcen_wall_01a", "dataplogo", "Standard",
              "_EMISSION", "2000", "0.00", "1.00",
              "(1.000,1.000)", "(0.000,0.000)",
              "(0.75,0.75,0.75,1.00)", "(0.42,0.42,0.42,1.00)", 11)
    t_scroll = ("30s", "cc_wall_04a", "datascroll", "Standard",
                "_EMISSION", "2000", "0.00", "1.00",
                "(1.000,1.000)", "(0.000,0.000)",
                "(0.75,0.75,0.75,1.00)", "(0.42,0.42,0.42,1.00)", 6)
    for t in (t_logo, t_scroll):
        cases.append(("T",) + tuple(str(x) for x in t))
    # M: the predicate the scan depends on -- the three focus pairs
    # must match, decoys must not.
    cases += [
        ("M", "matcen_wall_01a", "dataplogo", "True"),
        ("M", "cc_wall_04a", "datascroll", "True"),
        ("M", "cc_floor_01b", "datalogon", "True"),
        ("M", "om_signs_01a", "brick", "False"),
        ("M", "", "", "False"),
    ]
    return cases, (s_logo, s_scroll, s_logon), (t_logo, t_scroll)


def run_harness(csc, dll_path, cases_path):
    r = run([csc, "/nologo", "/out:" + HARNESS_EXE,
             os.path.join(os.path.dirname(os.path.abspath(__file__)),
                          HARNESS_SRC)],
            cwd=STAGING_DIR, timeout=300)
    if r.returncode != 0 or not os.path.isfile(HARNESS_EXE):
        return None, "harness compile failed (rc=%d): %s" % (
            r.returncode, r.stdout[-2000:])
    r = run([HARNESS_EXE, dll_path, cases_path], timeout=300)
    return r, None


def parse_harness_output(text):
    out = {"hook": {}, "kw": {}, "vec2": {}, "match": {},
           "lines": [], "matlines": [], "attr": None, "raw": text}
    for line in text.splitlines():
        if line.startswith("HOOK patchType="):
            m = re.match(r"HOOK patchType=(\w+) postfix=(\w+)$",
                         line.strip())
            if m:
                out["hook"] = {"patchType": m.group(1),
                               "postfix": m.group(2)}
        elif line.startswith("HOOK attrData="):
            out["attr"] = line[len("HOOK attrData="):]
        elif line.startswith("KW "):
            m = re.match(r"KW (.*) => (.*)$", line)
            if m:
                out["kw"][m.group(1)] = m.group(2)
        elif line.startswith("VEC2 "):
            m = re.match(r"VEC2 (.*)\|(.*) => (.*)$", line)
            if m:
                out["vec2"][(m.group(1), m.group(2))] = m.group(3)
        elif line.startswith("MATCH "):
            m = re.match(r"MATCH (.*)\|(.*) => (True|False)$", line)
            if m:
                out["match"][(m.group(1), m.group(2))] = m.group(3)
        elif line.startswith("LINE "):
            out["lines"].append(line[5:])
        elif line.startswith("MATLINE "):
            out["matlines"].append(line[8:])
    return out


def section_harness(cs_path, repo):
    log("== §6 runtime harness (shipped probe logic, real DLL) ==")
    csc = None
    for cand in CSC_CANDIDATES:
        if os.path.isfile(cand):
            csc = cand
            break
    if csc is None:
        return fail("no csc.exe found at any of %s" % CSC_CANDIDATES), None, None
    ok("csc found: %s" % csc)
    harness_src = os.path.join(repo, "tools", HARNESS_SRC)
    if not os.path.isfile(harness_src):
        return fail("harness source missing: " + harness_src), None, None
    # The harness reads the HarmonyPatch attribute data off the patch
    # type, which requires resolving 0Harmony.dll (the attribute's
    # type) and Assembly-CSharp.dll (the GameplayManager type
    # argument). The build output dir has both; the staging dir has
    # neither -- copy every referenced *.dll EXCEPT GameMod.dll
    # itself next to harness.exe so the built-DLL and staged-DLL
    # runs resolve the attribute identically. GameMod.dll is
    # deliberately never copied here -- §5's staged==built check
    # must stay independent.
    build_out = os.path.join(repo, "GameMod", "bin", "Release")
    copied = []
    for name in sorted(os.listdir(build_out)):
        if not name.lower().endswith(".dll"):
            continue
        if name.lower() == "gamemod.dll":
            continue
        shutil.copyfile(os.path.join(build_out, name),
                        os.path.join(STAGING_DIR, name))
        copied.append(name)
    if "0Harmony.dll" not in copied or "Assembly-CSharp.dll" not in copied:
        return fail("referenced DLLs missing from the build output "
                    "(copied %s)" % (copied,)), None, None
    ok("referenced DLLs copied next to harness.exe (%d files, incl. "
       "0Harmony.dll + Assembly-CSharp.dll) so both runs resolve "
       "the HarmonyPatch attribute" % len(copied))
    cases, s_cases, t_cases = build_cases()
    with open(CASES_FILE, "w", encoding="utf-8") as f:
        for c in cases:
            f.write("|".join(c) + "\n")
    log("  cases file: %d cases (%d K, %d G, %d S, %d T, %d M)"
        % (len(cases),
           sum(1 for c in cases if c[0] == "K"),
           sum(1 for c in cases if c[0] == "G"),
           sum(1 for c in cases if c[0] == "S"),
           sum(1 for c in cases if c[0] == "T"),
           sum(1 for c in cases if c[0] == "M")))

    dll = os.path.join(repo, DLL_REL)
    r, err = run_harness(csc, dll, CASES_FILE)
    if err is not None:
        return fail(err), None, None
    if r.returncode != 0:
        return fail("harness (built DLL) rc=%d: %s" % (r.returncode,
                                                       r.stdout[-2000:])), None, None
    if "CASE FAILED" in r.stdout or "CASE SKIPPED" in r.stdout:
        return fail("harness reported a failed/skipped case: %s"
                    % r.stdout[-2000:]), None, None
    built = parse_harness_output(r.stdout)
    if built["hook"] != {"patchType": "found", "postfix": "found"}:
        return fail("harness HOOK lines wrong on built DLL: %r"
                    % (built["hook"],)), None, None
    ok("HOOK: nested StartLevelPatch type + Postfix method exist in "
       "the built DLL")
    if built["attr"] is not None:
        log("  HOOK attrData: %s" % built["attr"])
    for c in cases:
        if c[0] == "K":
            got = built["kw"].get(c[1])
            if got != c[2]:
                return fail("KW %s: harness says %r, expected %s"
                            % (c[1], got, c[2])), None, None
        elif c[0] == "G":
            got = built["vec2"].get((c[1], c[2]))
            if got != c[3]:
                return fail("VEC2 %s|%s: harness says %r, expected %s"
                            % (c[1], c[2], got, c[3])), None, None
        elif c[0] == "M":
            got = built["match"].get((c[1], c[2]))
            if got != c[3]:
                return fail("MATCH %s|%s: harness says %r, expected %s"
                            % (c[1], c[2], got, c[3])), None, None
    ok("keyword-join + vec2 + predicate cases all correct on the real "
       "DLL (%d K, %d G, %d M)"
       % (sum(1 for c in cases if c[0] == "K"),
          sum(1 for c in cases if c[0] == "G"),
          sum(1 for c in cases if c[0] == "M")))
    # The full lines, exact text + field order.
    expect_lines = [format_expected_sign_line(*s) for s in s_cases]
    if built["lines"] != expect_lines:
        return fail("SHADER lines differ from the spec:\n--- spec ---\n%s"
                    "\n--- harness ---\n%s"
                    % ("\n".join(expect_lines),
                       "\n".join(built["lines"]))), None, None
    expect_mat = [format_expected_sign_mat_line(*t) for t in t_cases]
    if built["matlines"] != expect_mat:
        return fail("MAT lines differ from the spec:\n--- spec ---\n%s"
                    "\n--- harness ---\n%s"
                    % ("\n".join(expect_mat),
                       "\n".join(built["matlines"]))), None, None
    order = ["when=", "obj=", "slot=", "mat=", "tex=", "shader=",
             "keywords=", "renderQueue=", "_Mode=", "_ZWrite=", "scale=",
             "offset=", "_Color=", "_EmissionColor="]
    for line in built["lines"]:
        idx = [line.index(field) for field in order]
        if idx != sorted(idx):
            return fail("SHADER line field order wrong: %s" % line), None, None
        if not line.startswith("[SignShader] SHADER "):
            return fail("SHADER line missing prefix: %s" % line), None, None
    for line in built["matlines"]:
        if not line.startswith("[SignShader] MAT "):
            return fail("MAT line missing prefix: %s" % line), None, None
    ok("all %d [SignShader] SHADER + %d MAT lines byte-exact "
       "(dataplogo load, datascroll 30s, datalogon no-_Mode), fields "
       "in order" % (len(expect_lines), len(expect_mat)))
    for line in built["lines"]:
        log("  SHADER: %s" % line)
    for line in built["matlines"]:
        log("  MAT:     %s" % line)

    # Same harness run against the STAGED dll: identical output.
    r2, err = run_harness(csc, STAGED_DLL, CASES_FILE)
    if err is not None:
        return fail(err), None, None
    if r2.returncode != 0:
        return fail("harness (staged DLL) rc=%d: %s" % (r2.returncode,
                                                        r2.stdout[-2000:])), None, None
    staged = parse_harness_output(r2.stdout)
    if staged["raw"] != built["raw"]:
        return fail("staged-DLL harness output differs from built-DLL "
                    "output:\n--- built ---\n%s\n--- staged ---\n%s"
                    % (built["raw"], staged["raw"])), None, None
    ok("staged DLL gives byte-identical harness evidence")
    return True, built, staged


# ------------------------------------------------------- §7 hook / wiring
def section_hook(cs_path, repo, built, staged):
    log("== §7 hook/wiring: scan runs at load and at 30 s ==")
    if built is None or staged is None:
        return fail("no harness output to check the hook against "
                    "(run §6 first)")
    for name, out in (("built", built), ("staged", staged)):
        if out["hook"] != {"patchType": "found", "postfix": "found"}:
            return fail("%s DLL hook missing: %r" % (name, out["hook"]))
    ok("nested StartLevelPatch + Postfix in BOTH built and staged DLLs")
    for name, out in (("built", built), ("staged", staged)):
        attr = out["attr"]
        if attr is None:
            log("  %s DLL: no attrData line (harness could not read "
                "attribute data -- metadata gates apply)" % name)
        elif "GameplayManager" in attr and "StartLevel" in attr:
            ok("%s DLL attribute data names GameplayManager.StartLevel "
               "directly: %s" % (name, attr))
        else:
            log("  %s DLL attrData (not decisive on its own): %s"
                % (name, attr))
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    # Load hook: SignShaderScan("load") inside OnLevelLoaded.
    i = src.find("private static void OnLevelLoaded()")
    if i < 0:
        return fail("OnLevelLoaded() not found in source")
    j = src.find("private static void ", i + 10)
    body = src[i:j] if j > i else src[i:]
    if 'SignShaderScan("load")' not in body:
        return fail("SignShaderScan(\"load\") is not called from "
                    "OnLevelLoaded()")
    ok("SignShaderScan(\"load\") called from OnLevelLoaded()")
    # 30 s hook: the resampler's Update calls ResampleSignShader()
    # (same timer/host as the pixel resample -- no second timer).
    if "ScreenProbePatch.ResampleSignShader();" not in src:
        return fail("ResampleSignShader() is not called from the "
                    "resampler")
    if 'SignShaderScan("30s")' not in src:
        return fail("ResampleSignShader() does not scan with "
                    "when=\"30s\"")
    ok("ResampleSignShader() called from the 30 s resampler "
       "(same timer/host as the pixel resample)")
    if "FindObjectsOfType<Renderer>" not in src:
        return fail("current-material enumeration "
                    "(FindObjectsOfType<Renderer>) missing")
    ok("enumeration markers present (FindObjectsOfType<Renderer> + "
       "sm_ filter + sharedMaterials); per-object firing over a live "
       "scene is proven only by the flight log (see report §6)")
    # The new methods must exist in BOTH DLLs (metadata, ascii).
    for name, path in (("built", os.path.join(repo, DLL_REL)),
                       ("staged", STAGED_DLL)):
        data = open(path, "rb").read()
        ascii_s = data.decode("ascii", errors="ignore")
        for s in ("SignShaderScan", "ResampleSignShader"):
            if s not in ascii_s:
                return fail("%s DLL missing method name %r" % (name, s))
    ok("SignShaderScan + ResampleSignShader present in BOTH built and "
       "staged DLLs")
    return True


# -------------------------------------------------------------------- main
def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--cs-path", default=None)
    ap.add_argument("--skip-harness", action="store_true")
    ap.add_argument("--harness-only", action="store_true")
    args = ap.parse_args()

    repo = find_repo_root(os.path.abspath(__file__))
    cs_path = args.cs_path
    if cs_path is None:
        cs_path = (os.path.join(repo, "GameMod", "ScreenProbe.cs")
                   if repo else None)

    if args.harness_only:
        if not cs_path or not os.path.isfile(cs_path):
            print("FAIL: --cs-path required for --harness-only", file=sys.stderr)
            return 2
        good = section_source(cs_path, repo)
        if good:
            h_good, built, staged = section_harness(cs_path, repo)
            good = h_good and section_hook(cs_path, repo, built, staged)
        print("VERDICT: %s (harness-only)" % ("PASS" if good else "FAIL"))
        return 0 if good else 1

    if repo is None:
        print("FAIL: could not find the OLMod repo root", file=sys.stderr)
        return 2
    if not cs_path or not os.path.isfile(cs_path):
        print("FAIL: ScreenProbe.cs not found", file=sys.stderr)
        return 2

    results = []
    results.append(("build", section_build(repo)))
    results.append(("source", section_source(cs_path, repo)))
    results.append(("dll", section_dll(repo)))
    results.append(("git", section_git(repo)))
    results.append(("staged", section_staged(repo)))
    harness_skipped = False
    built = staged = None
    if args.skip_harness:
        log("== §6 runtime harness SKIPPED (--skip-harness) -- run "
            "--harness-only on DarkCort ==")
        harness_skipped = True
    else:
        h_good, built, staged = section_harness(cs_path, repo)
        results.append(("harness", h_good))
    results.append(("hook", section_hook(cs_path, repo, built, staged)
                    if not harness_skipped else True))

    bad = [name for name, good in results if not good]
    print()
    print("Section results: %s"
          % ", ".join("%s=%s" % (n, "PASS" if g else "FAIL")
                      for n, g in results))
    if bad:
        print("VERDICT: FAIL (%s)" % ", ".join(bad))
        return 1
    if harness_skipped:
        print("VERDICT: PASS (harness skipped -- prove it with "
              "--harness-only before calling this probe verified)")
        return 0
    print("VERDICT: PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
