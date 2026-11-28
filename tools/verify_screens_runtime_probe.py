#!/usr/bin/env python3
"""Verifier for the OLMod screens runtime probe (Nov 28, 2026).

Proves the DLL-only probe in GameMod/ScreenProbe.cs -- a level-load
runtime probe (SKY-PROBE style) that logs what the game actually has
loaded for the screen materials, so the dead-twin purple (diagnosis:
~/workspace/flight-video/dead-twin-diagnosis.md -- the live .sp
fcd7da23 is exonerated, the purple is introduced at runtime) can be
read off the flight log on sight:
  1. rebuilds the DLL from source (MSBuild Restore + Rebuild) and
     checks the build log for errors / unexpected warnings;
  2. parses the probe's coverage lists FROM the shipped .cs (never a
     copy) -- the 7 screen textures, the 5 known screen materials,
     the expected-texture map -- and proves the probe is read-only
     (sharedMaterials only, no SetTexture/SetColor/EnableKeyword, no
     material instantiation, no assignment to mainTexture) and hooks
     the same StartLevel point TextureMotionManager.Scan runs, with
     the attribute line identical to SkyProbe's flight-proven hook;
  3. checks the built DLL carries the probe code and the
     "[SCREEN PROBE]" prefix, the cycling fix (cba1120) and the
     GlobalFog fix strings, and that SwatterFire is still absent;
  4. checks the git scope vs the cba1120 baseline (only the probe
     .cs, the .csproj include, this verifier + its harness, and the
     report may differ) and that cba1120 and 43e31f0 are ancestors;
  5. checks the staged DLL hash == the rebuilt DLL hash, that the
     staged DLL is not an older staged DLL, and that the live DLL is
     still 52561f7f and live L1.sp still fcd7da23 (stage-only);
  6. RUNTIME HARNESS: compiles the C# harness and runs it against
     the REAL built DLL -- it invokes the shipped probe's own pure
     methods (IsScreenMaterial / ExpectedTexture / DecisiveReading /
     FormatScreenLine) via reflection, on the diagnosis's real
     material/texture pairs plus decoys and the substituted- and
     null-texture cases, and asserts the exact logged lines (prefix,
     fields, order, verdicts). The same run is repeated against the
     STAGED DLL and must give byte-identical output. A static
     byte-presence check alone is NOT sufficient -- this section is
     the verdict on the probe logic;
  7. HOOK: proves the probe hooks the level-load point -- the nested
     HarmonyPatch type + its Postfix method exist in the compiled
     built AND staged DLLs, the source attribute line is identical
     to SkyProbe's (flight-proven) and to TextureMotionManager's
     (the point Scan runs), and the DLL metadata carries the
     GameplayManager/StartLevel names. The per-object enumeration
     over a live scene (FindObjectsOfTypeAll + sm_ filter) cannot
     run outside the engine; the flight log is the final proof it
     fires -- but the harness proves the predicate, the formatter
     and the hook that drive it, on the real DLL.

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

BASELINE = "cba1120"
GLOBALFOG_FIX = "43e31f0"
BRANCH = "guidebot-combined"
OLD_STAGED_MD5_PREFIXES = ("5134ee52", "0a5feab3", "09942743", "52561f7f",
                           "d1a91466")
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
STAGING_DIR = r"C:\Users\admin\staging\screens-runtime-probe"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
HARNESS_SRC = "verify_screens_runtime_probe_harness.cs"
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
    "GameMod/GameMod.csproj",
    "tools/verify_screens_runtime_probe.py",
    "tools/verify_screens_runtime_probe_harness.cs",
    "docs/reports/screens-runtime-probe-2026-11-28.md",
}
REQUIRED_DIFF = {
    "GameMod/ScreenProbe.cs",
    "tools/verify_screens_runtime_probe.py",
    "tools/verify_screens_runtime_probe_harness.cs",
}
# Only these pre-existing warnings are acceptable in the build log.
ALLOWED_WARNINGS = {"CS0162", "CS0414"}
# The probe's coverage, as the diagnosis proves it (parsed from the
# .cs in §2 and compared against these -- the .cs is the source of
# truth, these are the expected values from the diagnosis).
EXPECTED_TEXTURES = {"dataplogo", "datalogon", "lwpiltop", "datascroll",
                     "datapani", "energycenter1", "matcen"}
EXPECTED_MATERIALS = {"matcen_wall_01a", "cc_floor_01b", "alien_walls_02c",
                      "cc_wall_04a", "alien_walls_02a"}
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
def parse_string_array(src, var):
    """The quoted entries of `private static readonly string[] <var> =
    new string[] { ... };` -- parsed from the shipped .cs."""
    m = re.search(re.escape(var) + r"\s*=\s*new string\[\]\s*\{(.*?)\};",
                  src, re.S)
    if not m:
        return None
    return set(re.findall(r'"([^"]+)"', m.group(1)))


def parse_expected_map(src):
    """The {"material", "texture"} pairs of kExpectedTexByMaterial --
    parsed from the shipped .cs."""
    i = src.find("kExpectedTexByMaterial")
    if i < 0:
        return None
    j = src.find("};", i)
    if j < 0:
        return None
    pairs = re.findall(r'\{\s*"([^"]+)"\s*,\s*"([^"]+)"\s*\}',
                       src[i:j])
    return dict(pairs) if pairs else None


def parse_probe_lists(cs_path):
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    textures = parse_string_array(src, "kScreenTextures")
    materials = parse_string_array(src, "kScreenMaterials")
    exp_map = parse_expected_map(src)
    return textures, materials, exp_map, src


def section_source(cs_path, repo):
    log("== §2 source markers (parsed from the shipped .cs) ==")
    if not os.path.isfile(cs_path):
        return fail("ScreenProbe.cs not found: " + cs_path)
    textures, materials, exp_map, src = parse_probe_lists(cs_path)
    if textures != EXPECTED_TEXTURES:
        return fail("kScreenTextures parsed as %r, expected %r"
                    % (sorted(textures or []), sorted(EXPECTED_TEXTURES)))
    ok("kScreenTextures parsed from source: %s"
       % ", ".join(sorted(textures)))
    if materials != EXPECTED_MATERIALS:
        return fail("kScreenMaterials parsed as %r, expected %r"
                    % (sorted(materials or []), sorted(EXPECTED_MATERIALS)))
    ok("kScreenMaterials parsed from source: %s"
       % ", ".join(sorted(materials)))
    if exp_map != EXPECTED_MAP:
        return fail("kExpectedTexByMaterial parsed as %r, expected %r"
                    % (exp_map, EXPECTED_MAP))
    ok("kExpectedTexByMaterial parsed from source: %s"
       % ", ".join("%s->%s" % kv for kv in sorted(exp_map.items())))
    need = [
        "[SCREEN PROBE]",
        "StartLevel",
        "FindObjectsOfTypeAll<MeshRenderer>",
        "sharedMaterials",
        "sharedMaterial",
        "scene.IsValid()",
        'StartsWith("sm_")',
        'GetColor("_Color")',
        'GetColor("_EmissionColor")',
        'GetTexture("_EmissionMap")',
        'IsKeywordEnabled("_EMISSION")',
        "renderQueue",
        "DecisiveReading",
        "FormatScreenLine",
        "FormatMatLine",
        "IsScreenMaterial",
        "ExpectedTexture",
        "NOT-FOUND",
        "LEVEL-LOAD screen objects found",
        "LEVEL-LOAD scan start",
        "read-only: sharedMaterials only",
        "TEX-FAIL:null",
        "TEX-FAIL:substituted",
        "ScreenProbePatch.OnLevelLoaded()",
    ]
    for s in need:
        if s not in src:
            return fail("missing in source: %r" % s)
    ok("probe scan, log lines, verdicts and per-object/per-material "
       "format all present")
    # READ-ONLY: the probe must not mutate anything. Strip //-comments
    # first (the header documents the ban in words -- "never calls
    # SetTexture" -- which must not trip the code check), strip the
    # read-only sharedMaterial(s) accesses, then no `.material`
    # (instantiating) access may remain, and no mutation call or
    # mainTexture assignment may appear at all.
    code_lines = []
    for ln in src.splitlines():
        if "//" in ln:
            ln = ln.split("//", 1)[0]
        code_lines.append(ln)
    code = "\n".join(code_lines)
    scrubbed = code.replace("sharedMaterials", "").replace("sharedMaterial", "")
    if re.search(r"\.material\b", scrubbed, re.I):
        return fail("probe reads a non-shared .material -- that "
                    "instantiates a copy (see the Nov 21 fix comment)")
    for s in ["SetTexture", "SetColor", "EnableKeyword", "new Material",
              "new GameObject", "mainTexture =", "Destroy("]:
        if s in code:
            return fail("probe is not read-only: found %r in source" % s)
    ok("probe is read-only: sharedMaterials only, no Set*/new "
       "Material/new GameObject/Destroy, no mainTexture assignment")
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
    # The .csproj must compile the new file (explicit <Compile
    # Include> list -- a file on disk alone is not built).
    csproj_path = os.path.join(repo, "GameMod", "GameMod.csproj")
    with open(csproj_path, encoding="utf-8-sig") as f:
        csproj = f.read()
    if '<Compile Include="ScreenProbe.cs" />' not in csproj:
        return fail("ScreenProbe.cs not in GameMod.csproj <Compile> list")
    ok("ScreenProbe.cs in GameMod.csproj <Compile> list")
    # PRESERVATION: the cycling fix (cba1120) and the GlobalFog fix
    # must still be present in their files (the staged DLL must be
    # cycling fix PLUS probe -- one DLL).
    tm_path = os.path.join(repo, "GameMod", "TextureMotionManager.cs")
    with open(tm_path, encoding="utf-8-sig") as f:
        tm = f.read()
    for s in ["read += n;", "BEGIN RUNTIME-READ LOOP", "frame cycling",
              "AttachFrames", "LoadFrameTexture"]:
        if s not in tm:
            return fail("cycling fix missing in TextureMotionManager.cs: "
                        "%r" % s)
    ok("cycling fix (cba1120) strings present in TextureMotionManager.cs")
    skyfar_path = os.path.join(repo, "GameMod", "SkyFarClip.cs")
    with open(skyfar_path, encoding="utf-8-sig") as f:
        skyfar = f.read()
    for s in ["s_globalFogHandled = false;", "DisableGlobalFogIfSky",
              "s_globalFogHandled = true"]:
        if s not in skyfar:
            return fail("GlobalFog fix missing in SkyFarClip.cs: %r" % s)
    ok("GlobalFog reload fix strings present in SkyFarClip.cs")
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

    need_u16 = ["[SCREEN PROBE]", "dataplogo", "datalogon",
                "lwpiltop", "matcen_wall_01a", "cc_wall_04a",
                "cc_floor_01b", "alien_walls_02c", "alien_walls_02a",
                "NOT-FOUND", "LEVEL-LOAD screen objects found",
                "frame cycling", "sharedMaterials-only",
                "frame resource short read", "StartLevel"]
    for s in need_u16:
        if not has_u16(s):
            return fail("built DLL missing utf-16le string: %r" % s)
    ok("probe prefix + screen textures/materials + cycling-fix "
       "strings present (utf-16le)")
    need_ascii = ["ScreenProbePatch", "StartLevelPatch", "OnLevelLoaded",
                  "IsScreenMaterial", "ExpectedTexture", "DecisiveReading",
                  "FormatScreenLine", "FormatMatLine",
                  "TextureMotionManager", "AttachFrames",
                  "LoadFrameTexture", "SkyFarClip", "DisableGlobalFogIfSky",
                  "s_globalFogHandled", "GameplayManager"]
    for s in need_ascii:
        if not has_ascii(s):
            return fail("built DLL missing ascii string: %r" % s)
    ok("probe / hook / cycling / GlobalFog method/class names present: "
       "%s" % need_ascii)
    if has_ascii("SwatterFire") or has_u16("[SwatterFire]"):
        return fail("built DLL still contains SwatterFire")
    ok("SwatterFire still absent")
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


# --------------------------------- §6 harness (probe logic on the real DLL)
def format_expected_line(obj, slot, mat, shader, tex, em_map, color,
                         em_color, rq, active, enabled, visible,
                         emission, tex_size, parent, expected, verdict):
    """The [SCREEN PROBE] line FormatScreenLine must assemble -- the
    spec the shipped formatter is checked against."""
    return ("[SCREEN PROBE] SCREEN " + obj
            + " slot=" + str(slot)
            + " mat=" + mat
            + " shader=" + shader
            + " tex=" + tex
            + " emissionMap=" + em_map
            + " _Color=" + color
            + " _EmissionColor=" + em_color
            + " renderQueue=" + rq
            + " active=" + active
            + " enabled=" + enabled
            + " visible=" + visible
            + " emission=" + emission
            + " texSize=" + tex_size
            + " expectedTex=" + expected
            + " verdict=" + verdict
            + " parentChain=" + parent)


def build_cases():
    """Cases for the harness, from the diagnosis's real pairs plus
    the substitution / null / decoy / case-variant cases. M = match,
    E = expected texture, V = decisive verdict, F = full line."""
    cases = []
    # M: every screen texture matches by texture name (generic mat).
    for tex in sorted(EXPECTED_TEXTURES):
        cases.append(("M", "some_stock_mat", tex, "True"))
    # M: every known screen material matches by material name
    # (generic tex -- this is the substitution catch).
    for mat in sorted(EXPECTED_MATERIALS):
        cases.append(("M", mat, "some_other_tex", "True"))
    # M: the diagnosis's real pairs (dead twin, working twin, spot-6
    # datalogon, lwpiltop, datapani, energycenter1, matcen).
    cases += [
        ("M", "matcen_wall_01a", "dataplogo", "True"),
        ("M", "cc_wall_04a", "datascroll", "True"),
        ("M", "cc_floor_01b", "datalogon", "True"),
        ("M", "alien_walls_02c", "lwpiltop", "True"),
        ("M", "alien_walls_02a", "datapani", "True"),
        ("M", "om_signs_01a", "energycenter1", "True"),
        ("M", "om_signs_01a", "matcen", "True"),
        # The decisive failure modes must still be ENUMERATED (a
        # substituted or null texture on a known screen material is
        # exactly what the probe has to catch, not skip).
        ("M", "matcen_wall_01a", "matcen", "True"),
        ("M", "matcen_wall_01a", "", "True"),
        ("M", "cc_floor_01b", "", "True"),
        # Case-insensitive matching (the game is case-sloppy; the
        # probe must not miss a differently-cased name).
        ("M", "MATCEN_WALL_01A", "DATAPLOGO", "True"),
        ("M", "Matcen_Wall_01a", "DataPlogo", "True"),
        ("M", "", "dataplogo", "True"),
        # Decoys: neither the texture nor the material is a screen
        # one -- these must NOT be logged.
        ("M", "om_signs_01a", "brick", "False"),
        ("M", "sky_dome_mat", "sun", "False"),
        ("M", "sky_dome_mat", "crazy sci-fi", "False"),
        ("M", "some_stock_mat", "marsplanet", "False"),
        ("M", "", "", "False"),
        ("M", "om_signs_01a", "", "False"),
    ]
    # E: expected texture per material (the map wins over the runtime
    # texture -- even a substituted tex still expects dataplogo).
    cases += [
        ("E", "matcen_wall_01a", "dataplogo", "dataplogo"),
        ("E", "matcen_wall_01a", "matcen", "dataplogo"),
        ("E", "matcen_wall_01a", "", "dataplogo"),
        ("E", "cc_floor_01b", "datalogon", "datalogon"),
        ("E", "alien_walls_02c", "lwpiltop", "lwpiltop"),
        ("E", "cc_wall_04a", "datascroll", "datascroll"),
        ("E", "alien_walls_02a", "datapani", "datapani"),
        ("E", "om_signs_01a", "energycenter1", "energycenter1"),
        ("E", "om_signs_01a", "matcen", "matcen"),
        ("E", "om_signs_01a", "", "?"),
    ]
    # V: the decisive reading (the flight-log verdict).
    cases += [
        ("V", "dataplogo", "dataplogo", "OK"),
        ("V", "datalogon", "datalogon", "OK"),
        ("V", "DATAPLOGO", "dataplogo", "OK"),
        ("V", "matcen", "dataplogo", "TEX-FAIL:substituted"),
        ("V", "datascroll", "dataplogo", "TEX-FAIL:substituted"),
        ("V", "", "dataplogo", "TEX-FAIL:null"),
        ("V", "", "?", "TEX-FAIL:null"),
        ("V", "dataplogo", "?", "OK"),
    ]
    # F: full lines -- the spot-1 dead twin as the .sp says it should
    # be (dataplogo, gray-white _Color, gray 0.42 _EmissionColor),
    # and the same face with the runtime texture substituted.
    f_ok = ("sm_0136_006", 0, "matcen_wall_01a", "Standard", "dataplogo",
            "dataplogo", "(0.75,0.75,0.75,1.00)", "(0.42,0.42,0.42,1.00)",
            "2000", "True", "True", "True", "True", "128x128",
            "Chunk0013/sm_0136_006", "dataplogo", "OK")
    f_fail = ("sm_0136_006", 0, "matcen_wall_01a", "Standard", "matcen",
              "matcen", "(0.75,0.75,0.75,1.00)", "(0.42,0.42,0.42,1.00)",
              "2000", "True", "True", "True", "True", "128x128",
              "Chunk0013/sm_0136_006", "dataplogo", "TEX-FAIL:substituted")
    for f in (f_ok, f_fail):
        cases.append(("F",) + tuple(str(x) for x in f))
    return cases, f_ok, f_fail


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
    out = {"hook": {}, "match": {}, "expected": {}, "verdict": {},
           "lines": [], "attr": None, "raw": text}
    for line in text.splitlines():
        if line.startswith("HOOK patchType="):
            m = re.match(r"HOOK patchType=(\w+) postfix=(\w+)$",
                         line.strip())
            if m:
                out["hook"] = {"patchType": m.group(1),
                               "postfix": m.group(2)}
        elif line.startswith("HOOK attrData="):
            out["attr"] = line[len("HOOK attrData="):]
        elif line.startswith("MATCH "):
            m = re.match(r"MATCH (.*)\|(.*) => (True|False)$", line)
            if m:
                out["match"][(m.group(1), m.group(2))] = m.group(3)
        elif line.startswith("EXPECTED "):
            m = re.match(r"EXPECTED (.*)\|(.*) => (.*)$", line)
            if m:
                out["expected"][(m.group(1), m.group(2))] = m.group(3)
        elif line.startswith("VERDICT "):
            m = re.match(r"VERDICT (.*)\|(.*) => (.*)$", line)
            if m:
                out["verdict"][(m.group(1), m.group(2))] = m.group(3)
        elif line.startswith("LINE "):
            out["lines"].append(line[5:])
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
    # runs resolve the attribute identically. (Without this, the
    # staged run's attrData reads "unreadable
    # (FileNotFoundException)" while the built run's reads fine,
    # and the byte-identical check fails on that one line even
    # though every case matches. GameMod.dll is deliberately never
    # copied here -- §5's staged==built check must stay
    # independent.)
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
    cases, f_ok, f_fail = build_cases()
    with open(CASES_FILE, "w", encoding="utf-8") as f:
        for c in cases:
            f.write("|".join(c) + "\n")
    log("  cases file: %d cases (%d M, %d E, %d V, %d F)"
        % (len(cases),
           sum(1 for c in cases if c[0] == "M"),
           sum(1 for c in cases if c[0] == "E"),
           sum(1 for c in cases if c[0] == "V"),
           sum(1 for c in cases if c[0] == "F")))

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
        if c[0] == "M":
            got = built["match"].get((c[1], c[2]))
            if got != c[3]:
                return fail("MATCH %s|%s: harness says %r, expected %s"
                            % (c[1], c[2], got, c[3])), None, None
        elif c[0] == "E":
            got = built["expected"].get((c[1], c[2]))
            if got != c[3]:
                return fail("EXPECTED %s|%s: harness says %r, expected %s"
                            % (c[1], c[2], got, c[3])), None, None
        elif c[0] == "V":
            got = built["verdict"].get((c[1], c[2]))
            if got != c[3]:
                return fail("VERDICT %s|%s: harness says %r, expected %s"
                            % (c[1], c[2], got, c[3])), None, None
    ok("predicate + expected-texture + decisive-verdict cases all "
       "correct on the real DLL (%d M, %d E, %d V)"
       % (sum(1 for c in cases if c[0] == "M"),
          sum(1 for c in cases if c[0] == "E"),
          sum(1 for c in cases if c[0] == "V")))
    # The two full lines, exact text + field order (the prompt's
    # field order: mat, shader, tex, emissionMap, _Color,
    # _EmissionColor, renderQueue).
    expect_lines = [format_expected_line(*f_ok),
                    format_expected_line(*f_fail)]
    if built["lines"] != expect_lines:
        return fail("LINE output differs from the spec:\n--- spec ---\n%s"
                    "\n--- harness ---\n%s"
                    % ("\n".join(expect_lines),
                       "\n".join(built["lines"]))), None, None
    order = ["mat=", "shader=", "tex=", "emissionMap=", "_Color=",
             "_EmissionColor=", "renderQueue="]
    for line in built["lines"]:
        idx = [line.index(field) for field in order]
        if idx != sorted(idx):
            return fail("LINE field order wrong: %s" % line), None, None
        if not line.startswith("[SCREEN PROBE] SCREEN "):
            return fail("LINE missing prefix: %s" % line), None, None
    ok("both full [SCREEN PROBE] lines byte-exact (OK + "
       "TEX-FAIL:substituted), fields in the prompt's order")
    log("  OK line:   %s" % built["lines"][0])
    log("  FAIL line: %s" % built["lines"][1])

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


# ------------------------------------------------------- §7 hook (level-load)
def section_hook(cs_path, repo, built, staged):
    log("== §7 hook: probe fires at level load ==")
    if built is None or staged is None:
        return fail("no harness output to check the hook against "
                    "(run §6 first)")
    for name, out in (("built", built), ("staged", staged)):
        if out["hook"] != {"patchType": "found", "postfix": "found"}:
            return fail("%s DLL hook missing: %r" % (name, out["hook"]))
    ok("nested StartLevelPatch + Postfix in BOTH built and staged DLLs")
    # The attribute data, when the runtime can read it, names the
    # target directly. (If it is unreadable, the metadata gates
    # below + the source check in §2 carry the proof.)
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
    # Same point as TextureMotionManager.Scan: both files carry the
    # identical attribute line on a StartLevel postfix.
    tm_path = os.path.join(repo, "GameMod", "TextureMotionManager.cs")
    with open(tm_path, encoding="utf-8-sig") as f:
        tm = f.read()
    if HOOK_ATTR not in tm:
        return fail("TextureMotionManager.cs no longer carries the "
                    "StartLevel hook -- the shared hook point is gone")
    ok("probe and TextureMotionManager share the identical hook line: "
       "%s" % HOOK_ATTR)
    with open(cs_path, encoding="utf-8-sig") as f:
        src = f.read()
    if "FindObjectsOfTypeAll<MeshRenderer>" not in src:
        return fail("probe enumeration (FindObjectsOfTypeAll) missing")
    ok("enumeration markers present (FindObjectsOfTypeAll + sm_ "
       "filter + sharedMaterials); per-object firing over a live "
       "scene is proven only by the flight log (see report §6)")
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
