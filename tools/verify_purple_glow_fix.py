#!/usr/bin/env python3
"""Independent verifier for the purple-glow fix (DoorSkinFix ClearRegistry ordering bug, Dec 4, 2026).

Verifies the Rank 1 OLMod fix in worktree D:\\purple-glow-fix-wt
(branch purple-glow-fix, based on 6a2c2f3 / ancestor 636ebf2, LOCAL ONLY,
STAGED ONLY -- DO NOT DEPLOY).

Sections:
  1. Source & Git Scope:
     - Branch == purple-glow-fix, NO upstream remote (LOCAL ONLY).
     - Both 636ebf2 (live 486a1a53) and 6a2c2f3 (bake-lights HEAD) are ancestors.
     - Changed/untracked files vs 6a2c2f3 strictly within allowed scope.
     - DoorSkinFix.cs: exact 1-line move of DoorPropMirror.ClearRegistry() before Loop 1.
     - DoorPropMirror.cs: false SetDoorRenderers comment removed, ShouldTrackDoorLight,
       ShouldRehideLight, intensity=0f, trackedLights= logging present.
     - Regression files byte-unchanged vs 6a2c2f3 (ScreenProbe.cs, TextureMotionManager.cs,
       BlackSteamDouble.cs, MatcenSkinFix.cs, SkyLightGate.cs).
  2. Build (MSBuild Restore + Rebuild, Release):
     - 0 errors, allowed warnings only (CS0162, CS0414).
     - Copies built DLL to C:\\Users\\admin\\staging\\purple-glow-fix-2026-12-04\\GameMod.dll.
  3. Live-Untouched & Staging Parity (full SHA-256 + MD5 re-measured on disk):
     - Live GameMod.dll UNTOUCHED (486a1a53... / 9c3082fe...).
     - Live L1.sp UNTOUCHED at BOTH ProgramData and Steam DLC (ff5bd2dd... / c023777b...).
     - Live L1.zip UNTOUCHED (a2bcef04... / f7b60678...), in-zip .sp == ff5bd2dd...,
       doorskin sidecar carries 7 ALIEN2 + 2 FACTORY1 doors.
     - Built DLL == Staged DLL (SHA-256 + MD5 + size), distinct from live 486a1a53 & bake fbb281d3.
     - No stray 0Harmony.dll in staging dir.
  4. Full Token-Normalized IL Diff (tools/verify_outdoor_rotator_nilhash.ps1):
     - Live 486a1a53 copied to scratch (never modified); 0Harmony.dll copied adjacent and deleted after.
     - vs bake-lights (fbb281d3, parent 6a2c2f3): 0 only-in-base, exact 2 new pure helpers
       (ShouldTrackDoorLight, ShouldRehideLight), exact 4 differing methods
       (ApplyDoorSkinsPatch::Postfix, HideDoorLights, SetupCovert1Door, KeepHiddenPatch::Postfix).
     - vs live (486a1a53, 636ebf2): same + preserved SkyLightGate::Postfix from 6a2c2f3.
     - Explicit nilhash byte-identity check on regression anchors ([SignShader], TextureMotionManager,
       BlackSteamDoubleManager, MatcenSkinFix, door-mirror motions, ShouldDisableLight).
  5. C# Reflection + IL + Runtime Simulation Harness (REAL Assembly-CSharp.dll):
     - Runs in --expect-live-bug mode on copy of live 486a1a53 (proves bug IS live!).
     - Runs in normal mode on copy of live 486a1a53 and proves rc != 0 (verifier catches live bug!).
     - Runs in normal mode on BOTH built and staged DLLs (rc == 0, byte-identical output).
  6. Regression Re-Run of Existing OLMod Harnesses against NEW Staged DLL:
     - verify_door_skin_hook_harness.cs PASS.
     - verify_sign_custom_mat_clone_harness.cs PASS.

Exit codes: 0 = PASS, 1 = FAIL.
"""
import hashlib
import os
import re
import shutil
import subprocess
import sys
import zipfile

sys.dont_write_bytecode = True

BASE_COMMIT = "6a2c2f3"
LIVE_COMMIT = "636ebf2"
BRANCH = "purple-glow-fix"

LIVE_DLL_SHA256 = "486a1a530ac0e7f62c8da9476beccdc1ea1932b1294d3fd33db310aa4839b7ab"
LIVE_DLL_MD5 = "9c3082fe332248c37d7647dd0fc0c1e0"
BAKE_DLL_SHA256 = "fbb281d37263914fee973b9675afa9012a8a988fa8edbe8bf25891fd9cb259ed"
LIVE_SP_SHA256 = "ff5bd2ddfeae35059ce0ddc331a827791c9e30239d378775774c3a361333ca17"
LIVE_SP_MD5 = "c023777b26f29eef381fab88968ca3e0"
LIVE_ZIP_SHA256 = "a2bcef04cfb361e197c33e245ed538d3c16a9cca698d1ece55c26a8eb99fbf42"
LIVE_ZIP_MD5 = "f7b60678af455c5dc933abb3775e9738"
ACS_SHA256 = "843d64175512ddbe698449eee7a474a3ac29c3e5209f08e672893c8298f37bcf"

OVERLOAD_DIR = r"C:\Program Files (x86)\Steam\steamapps\common\Overload"
MANAGED_DIR = os.path.join(OVERLOAD_DIR, "Overload_Data", "Managed")
LIVE_DLL = os.path.join(OVERLOAD_DIR, "olmod-0.5.14", "GameMod.dll")
BAKE_DLL = r"C:\Users\admin\staging\bake-lights-2026-12-04\GameMod.dll"
LIVE_SP_PATHS = [
    r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp",
    os.path.join(OVERLOAD_DIR, "DLC", "d3_sp_level01.sp"),
]
LIVE_ZIP_PATH = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"

MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
CSC_CANDIDATES = [
    r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe",
]
ALLOWED_WARNINGS = {"CS0162", "CS0414"}

STAGING_DIR = r"C:\Users\admin\staging\purple-glow-fix-2026-12-04"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
SCRATCH_IL_DIR = r"D:\temp\ilcheck-purple-glow-verifier"

ALLOWED_DIFF = {
    "GameMod/DoorSkinFix.cs",
    "GameMod/DoorPropMirror.cs",
    "tools/verify_purple_glow_fix.py",
    "tools/verify_purple_glow_fix_harness.cs",
}

EXPECTED_ONLY_NEW = [
    "GameMod.DoorPropMirror::ShouldRehideLight",
    "GameMod.DoorPropMirror::ShouldTrackDoorLight",
]
EXPECTED_DIFF_VS_BAKE = [
    "GameMod.DoorPropMirror+KeepHiddenPatch::Postfix",
    "GameMod.DoorPropMirror::HideDoorLights",
    "GameMod.DoorPropMirror::SetupCovert1Door",
    "GameMod.DoorSkinFix+ApplyDoorSkinsPatch::Postfix",
]
EXPECTED_DIFF_VS_LIVE = sorted(EXPECTED_DIFF_VS_BAKE + [
    "GameMod.GameplayManager_StartLevel_SkyLightGate::Postfix",
])

REGRESSION_ANCHORS = [
    "GameMod.ScreenProbePatch+StartLevelPatch::Postfix",
    "GameMod.TextureMotionManager::Start",
    "GameMod.TextureMotionManager::ApplyGlow",
    "GameMod.BlackSteamDoubleManager::Start",
    "GameMod.BlackSteamDoubleManager::ScanAndApply",
    "GameMod.MatcenSkinFix::DisableMatcenLights",
    "GameMod.MatcenSkinFix::SkinRobot",
    "GameMod.Covert1DoorPropMirrorMotion::Update",
    "GameMod.DoorPropMirrorMotion::Update",
    "GameMod.DoorPropMirror::ShouldDisableLight",
]

PASS_COUNT = 0
FAIL_COUNT = 0


def ok(msg):
    global PASS_COUNT
    PASS_COUNT += 1
    print("  PASS:", msg)
    return True


def fail(msg):
    global FAIL_COUNT
    FAIL_COUNT += 1
    print("  FAIL:", msg)
    return False


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def md5_file(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def run(cmd, cwd=None, timeout=600):
    return subprocess.run(
        cmd, cwd=cwd, timeout=timeout,
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
        text=True, errors="replace",
    )


def find_csc():
    for c in CSC_CANDIDATES:
        if os.path.isfile(c):
            return c
    return None


def parse_nil(text):
    d = {}
    for line in text.splitlines():
        m = re.match(r"^(\S+)::(\S+) \[.*\] nil=([0-9A-F]*)\s*$", line.strip())
        if m:
            d[f"{m.group(1)}::{m.group(2)}"] = m.group(3)
    return d


def main():
    repo = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    os.makedirs(STAGING_DIR, exist_ok=True)
    built_dll = os.path.join(repo, "GameMod", "bin", "Release", "GameMod.dll")
    il_ps1 = os.path.join(repo, "tools", "verify_outdoor_rotator_nilhash.ps1")

    # --------------------------------------------------------- §1 Source & Git
    print("== §1 Git & Source Scope (OLMod LOCAL ONLY) ==")
    br = run(["git", "-C", repo, "rev-parse", "--abbrev-ref", "HEAD"]).stdout.strip()
    if br == BRANCH:
        ok(f"branch == {BRANCH}")
    else:
        fail(f"expected branch {BRANCH}, got {br}")

    for anc, desc in [(LIVE_COMMIT, "live 486a1a53 commit"), (BASE_COMMIT, "bake-lights HEAD commit")]:
        r_anc = run(["git", "-C", repo, "merge-base", "--is-ancestor", anc, "HEAD"])
        if r_anc.returncode == 0:
            ok(f"{anc} ({desc}) is an ancestor of HEAD")
        else:
            fail(f"{anc} ({desc}) is NOT an ancestor of HEAD")

    r_up = run(["git", "-C", repo, "config", "--get", f"branch.{BRANCH}.remote"])
    if r_up.returncode != 0 or not r_up.stdout.strip():
        ok(f"branch {BRANCH} has NO upstream remote (LOCAL ONLY)")
    else:
        fail(f"branch {BRANCH} has unexpected upstream: {r_up.stdout.strip()}")

    r_diff = run(["git", "-C", repo, "diff", "--name-only", BASE_COMMIT])
    r_untr = run(["git", "-C", repo, "ls-files", "--others", "--exclude-standard"])
    changed = {x.strip() for x in (r_diff.stdout.splitlines() + r_untr.stdout.splitlines()) if x.strip()}
    unexpected = sorted(changed - ALLOWED_DIFF)
    if not unexpected:
        ok(f"changed/new files strictly within allowed scope: {sorted(changed)}")
    else:
        fail(f"unexpected files modified/added vs {BASE_COMMIT}: {unexpected}")

    # DoorSkinFix.cs: strictly 1-line move of ClearRegistry() before Loop 1
    r_dsf = run(["git", "-C", repo, "diff", "-U0", BASE_COMMIT, "--", "GameMod/DoorSkinFix.cs"]).stdout
    added_dsf = [l[1:].strip() for l in r_dsf.splitlines() if l.startswith("+") and not l.startswith("+++")]
    rem_dsf = [l[1:].strip() for l in r_dsf.splitlines() if l.startswith("-") and not l.startswith("---")]
    if added_dsf == ["DoorPropMirror.ClearRegistry();"] and rem_dsf == ["DoorPropMirror.ClearRegistry();"]:
        ok("DoorSkinFix.cs diff is strictly the 1-line move of DoorPropMirror.ClearRegistry()")
    else:
        fail(f"DoorSkinFix.cs diff not a 1-line move: +{added_dsf} -{rem_dsf}")

    dsf_txt = open(os.path.join(repo, "GameMod", "DoorSkinFix.cs"), encoding="utf-8-sig").read()
    pos_clear = dsf_txt.find("DoorPropMirror.ClearRegistry();")
    pos_skin = dsf_txt.find("ApplySkinToDoor(doors[d]")
    pos_setup = dsf_txt.find("DoorPropMirror.TrySetupForDoor(")
    if 0 < pos_clear < pos_skin < pos_setup:
        ok("DoorSkinFix.cs source order: ClearRegistry() < ApplySkinToDoor() < TrySetupForDoor()")
    else:
        fail(f"DoorSkinFix.cs source order wrong: clear={pos_clear} skin={pos_skin} setup={pos_setup}")

    dpm_txt = open(os.path.join(repo, "GameMod", "DoorPropMirror.cs"), encoding="utf-8-sig").read()
    setup_c1_start = dpm_txt.find("internal static bool SetupCovert1Door(")
    setup_c1_end = dpm_txt.find("private static bool FindPropCovert1(", setup_c1_start)
    setup_c1_body = dpm_txt[setup_c1_start:setup_c1_end] if setup_c1_start > 0 and setup_c1_end > setup_c1_start else ""
    if ("SetDoorRenderers touches renderers only" not in dpm_txt and
            "ShouldTrackDoorLight" in dpm_txt and
            "ShouldRehideLight" in dpm_txt and
            "l.intensity = 0f;" in dpm_txt and
            "ls[j].intensity = 0f;" in dpm_txt and
            'lights on door: ' not in setup_c1_body and
            'trackedLights=" + trackedLights' in setup_c1_body):
        ok("DoorPropMirror.cs source checks passed (false comment fixed, intensity=0f, trackedLights= logged)")
    else:
        fail("DoorPropMirror.cs missing required source markers or still contains false comment")

    r_reg = run(["git", "-C", repo, "diff", BASE_COMMIT, "--",
                 "GameMod/ScreenProbe.cs", "GameMod/TextureMotionManager.cs",
                 "GameMod/BlackSteamDouble.cs", "GameMod/MatcenSkinFix.cs",
                 "GameMod/SkyLightGate.cs"])
    if not r_reg.stdout.strip():
        ok("ScreenProbe.cs, TextureMotionManager.cs, BlackSteamDouble.cs, MatcenSkinFix.cs, SkyLightGate.cs byte-unchanged vs 6a2c2f3")
    else:
        fail("regression files modified vs 6a2c2f3")

    # --------------------------------------------------------------- §2 Build
    print("\n== §2 Build (MSBuild Restore + Rebuild, Release) ==")
    if not os.path.isfile(MSBUILD):
        fail("MSBuild not found at " + MSBUILD)
    else:
        r1 = run([MSBUILD, "GameMod.csproj", "/t:Restore", "/p:Configuration=Release",
                  "/p:OverloadDir=" + OVERLOAD_DIR, "/v:minimal"],
                 cwd=os.path.join(repo, "GameMod"))
        open(os.path.join(STAGING_DIR, "build-restore.log"), "w", encoding="utf-8").write(r1.stdout)
        if r1.returncode == 0:
            ok("MSBuild Restore rc=0")
        else:
            fail(f"MSBuild Restore failed rc={r1.returncode}")

        r2 = run([MSBUILD, "GameMod.csproj", "/t:Rebuild", "/p:Configuration=Release",
                  "/p:OverloadDir=" + OVERLOAD_DIR, "/v:minimal"],
                 cwd=os.path.join(repo, "GameMod"))
        open(os.path.join(STAGING_DIR, "build.log"), "w", encoding="utf-8").write(r2.stdout)
        warns = sorted(set(re.findall(r"warning (CS\d+)", r2.stdout)))
        bad_warns = [w for w in warns if w not in ALLOWED_WARNINGS]
        if r2.returncode == 0 and ": error" not in r2.stdout and not bad_warns and os.path.isfile(built_dll):
            ok(f"MSBuild Rebuild rc=0, 0 errors, warnings={warns}")
        else:
            fail(f"MSBuild Rebuild failed rc={r2.returncode} bad_warns={bad_warns}")

    if os.path.isfile(built_dll):
        shutil.copy2(built_dll, STAGED_DLL)

    # ---------------------------------------------- §3 Live Untouched & Stage
    print("\n== §3 Staging & Live-Untouched Parity (Full SHA-256 + MD5) ==")
    b_sha, b_md5 = sha256_file(built_dll), md5_file(built_dll)
    s_sha, s_md5 = sha256_file(STAGED_DLL), md5_file(STAGED_DLL)
    if b_sha == s_sha and b_md5 == s_md5 and s_sha != LIVE_DLL_SHA256 and s_sha != BAKE_DLL_SHA256:
        ok(f"built == staged DLL (SHA-256 {s_sha}, MD5 {s_md5}, {os.path.getsize(STAGED_DLL)} B)")
    else:
        fail(f"built/staged mismatch or collides with baseline: built={b_sha[:12]} staged={s_sha[:12]}")

    if not os.path.exists(os.path.join(STAGING_DIR, "0Harmony.dll")):
        ok("no stray 0Harmony.dll in staging directory")
    else:
        fail("stray 0Harmony.dll found in staging directory")

    live_sha, live_md5 = sha256_file(LIVE_DLL), md5_file(LIVE_DLL)
    if live_sha == LIVE_DLL_SHA256 and live_md5 == LIVE_DLL_MD5:
        ok(f"live GameMod.dll UNTOUCHED (SHA-256 {live_sha[:16]}..., MD5 {live_md5[:12]}...)")
    else:
        fail(f"live GameMod.dll changed! got sha256={live_sha} md5={live_md5}")

    acs_sha = sha256_file(os.path.join(MANAGED_DIR, "Assembly-CSharp.dll"))
    if acs_sha == ACS_SHA256:
        ok(f"Assembly-CSharp.dll verified (SHA-256 {acs_sha[:16]}...)")
    else:
        fail(f"Assembly-CSharp.dll hash mismatch: {acs_sha}")

    for p in LIVE_SP_PATHS:
        sp_s, sp_m = sha256_file(p), md5_file(p)
        if sp_s == LIVE_SP_SHA256 and sp_m == LIVE_SP_MD5:
            ok(f"live .sp UNTOUCHED: {p} (SHA-256 {sp_s[:16]}...)")
        else:
            fail(f"live .sp mismatch at {p}: {sp_s}")

    z_sha, z_md5 = sha256_file(LIVE_ZIP_PATH), md5_file(LIVE_ZIP_PATH)
    with zipfile.ZipFile(LIVE_ZIP_PATH, "r") as zf:
        in_sp_sha = hashlib.sha256(zf.read("d3_sp_level01.sp")).hexdigest()
        ds_txt = zf.read("d3_sp_level01-doorskin.txt").decode("utf-8", errors="replace")
        alien2_n = sum(1 for l in ds_txt.splitlines() if "|ALIEN2|" in l)
        fac1_n = sum(1 for l in ds_txt.splitlines() if "|FACTORY1|" in l)
    if z_sha == LIVE_ZIP_SHA256 and z_md5 == LIVE_ZIP_MD5 and in_sp_sha == LIVE_SP_SHA256 and alien2_n == 7 and fac1_n == 2:
        ok(f"live .zip UNTOUCHED (SHA-256 {z_sha[:16]}..., in-zip .sp {in_sp_sha[:16]}..., doorskin: 7 ALIEN2 + 2 FACTORY1)")
    else:
        fail(f"live .zip / doorskin check failed: z={z_sha[:12]} in_sp={in_sp_sha[:12]} a2={alien2_n} f1={fac1_n}")

    # ---------------------------------------------- §4 Full IL Diff (nilhash)
    print("\n== §4 Full Token-Normalized IL Diff (Live 486a1a53 & Bake fbb281d3 vs Staged) ==")
    os.makedirs(SCRATCH_IL_DIR, exist_ok=True)
    live_copy = os.path.join(SCRATCH_IL_DIR, "GameMod-live.dll")
    bake_copy = os.path.join(SCRATCH_IL_DIR, "GameMod-bake.dll")
    staged_copy = os.path.join(SCRATCH_IL_DIR, "GameMod-staged.dll")
    harmony_src = os.path.join(OVERLOAD_DIR, "olmod-0.5.14", "0Harmony.dll")
    if not os.path.isfile(harmony_src):
        harmony_src = os.path.join(repo, "GameMod", "0Harmony.dll")
    harmony_copy = os.path.join(SCRATCH_IL_DIR, "0Harmony.dll")

    shutil.copyfile(LIVE_DLL, live_copy)
    shutil.copyfile(BAKE_DLL, bake_copy)
    shutil.copyfile(STAGED_DLL, staged_copy)
    shutil.copyfile(harmony_src, harmony_copy)

    nils = {}
    try:
        for tag, path in [("live", live_copy), ("bake", bake_copy), ("staged", staged_copy)]:
            r_il = run(["powershell.exe", "-ExecutionPolicy", "Bypass", "-File", il_ps1, path])
            if r_il.returncode == 0 and "nil=" in r_il.stdout:
                nils[tag] = parse_nil(r_il.stdout)
                ok(f"IL nilhash dump {tag}: {len(nils[tag])} methods/ctors")
            else:
                fail(f"IL nilhash dump {tag} failed rc={r_il.returncode}: {r_il.stdout[:200]}")

        if "bake" in nils and "staged" in nils:
            only_bake = sorted(set(nils["bake"]) - set(nils["staged"]))
            only_new = sorted(set(nils["staged"]) - set(nils["bake"]))
            diff_bake = sorted(k for k in nils["bake"] if k in nils["staged"]
                               and nils["bake"][k] != nils["staged"][k]
                               and nils["bake"][k] and nils["staged"][k])
            if only_bake == [] and only_new == EXPECTED_ONLY_NEW and diff_bake == EXPECTED_DIFF_VS_BAKE:
                ok(f"IL diff vs bake-lights (6a2c2f3) exact: 0 removed, 2 helpers added, 4 methods modified")
            else:
                fail(f"IL diff vs bake mismatch: only_bake={only_bake} only_new={only_new} diff={diff_bake}")

        if "live" in nils and "staged" in nils:
            only_live = sorted(set(nils["live"]) - set(nils["staged"]))
            only_new_l = sorted(set(nils["staged"]) - set(nils["live"]))
            diff_live = sorted(k for k in nils["live"] if k in nils["staged"]
                               and nils["live"][k] != nils["staged"][k]
                               and nils["live"][k] and nils["staged"][k])
            if only_live == [] and only_new_l == EXPECTED_ONLY_NEW and diff_live == EXPECTED_DIFF_VS_LIVE:
                ok(f"IL diff vs live 486a1a53 (636ebf2) exact: 0 removed, 2 helpers added, 4 purple-glow + 1 preserved SkyGate Postfix modified")
            else:
                fail(f"IL diff vs live mismatch: only_live={only_live} only_new={only_new_l} diff={diff_live}")

            # Explicit regression nilhash checks
            reg_ok = True
            for anchor in REGRESSION_ANCHORS:
                lh = nils["live"].get(anchor)
                sh = nils["staged"].get(anchor)
                if not lh or lh != sh:
                    fail(f"regression anchor changed or missing: {anchor} live={lh} staged={sh}")
                    reg_ok = False
            if reg_ok:
                ok(f"all {len(REGRESSION_ANCHORS)} regression anchor methods byte-identical in IL vs live 486a1a53")
    finally:
        if os.path.exists(harmony_copy):
            os.remove(harmony_copy)

    if not os.path.exists(harmony_copy):
        ok("cleaned up temporary 0Harmony.dll in scratch dir")
    else:
        fail("failed to delete temporary 0Harmony.dll in scratch dir")

    # ---------------------------------------------- §5 C# Runtime Harness
    print("\n== §5 C# Reflection + IL-Order + Runtime Simulation Harness ==")
    csc = find_csc()
    if not csc:
        fail("csc.exe not found")
    else:
        harness_src = os.path.join(repo, "tools", "verify_purple_glow_fix_harness.cs")
        harness_exe = os.path.join(SCRATCH_IL_DIR, "purple_glow_harness.exe")
        rc = run([csc, "/nologo", "/out:" + harness_exe, harness_src])
        if rc.returncode != 0:
            fail(f"harness compile failed: {rc.stdout}")
        else:
            ok("compiled verify_purple_glow_fix_harness.cs with " + os.path.basename(csc))
            extra_dep_dir = os.path.join(OVERLOAD_DIR, "olmod-0.5.14")

            # 5a: Live 486a1a53 negative control (--expect-live-bug)
            r_live_bug = run([harness_exe, live_copy, MANAGED_DIR, extra_dep_dir, "--expect-live-bug"])
            if r_live_bug.returncode == 0 and "LIVE BUG CONFIRMED" in r_live_bug.stdout:
                ok("live 486a1a53 copy CONFIRMED to contain the ClearRegistry + HideDoorLights bug")
            else:
                fail(f"live 486a1a53 bug check FAILED (rc={r_live_bug.returncode}):\n{r_live_bug.stdout}")

            # 5b: Prove verifier rejects live 486a1a53 in normal mode
            r_live_rej = run([harness_exe, live_copy, MANAGED_DIR, extra_dep_dir])
            if r_live_rej.returncode != 0:
                ok("harness correctly REJECTS unfixed live 486a1a53 in normal mode (rc != 0)")
            else:
                fail("harness FALSE-PASSED on unfixed live 486a1a53!")

            # 5c: Built & Staged DLLs in normal mode
            r_built = run([harness_exe, built_dll, MANAGED_DIR, extra_dep_dir])
            r_staged = run([harness_exe, STAGED_DLL, MANAGED_DIR, extra_dep_dir])
            open(os.path.join(STAGING_DIR, "harness-output.log"), "w", encoding="utf-8").write(r_staged.stdout)
            open(os.path.join(STAGING_DIR, "harness-live-control.log"), "w", encoding="utf-8").write(r_live_bug.stdout)

            if r_built.returncode == 0 and r_staged.returncode == 0 and r_built.stdout == r_staged.stdout:
                m_sum = re.search(r"SUMMARY: pass=(\d+) fail=(\d+)", r_staged.stdout)
                ok(f"harness PASS on BOTH built and staged DLL (byte-identical output; {m_sum.group(0) if m_sum else '?'})")
            else:
                fail(f"harness FAILED: built_rc={r_built.returncode} staged_rc={r_staged.returncode}\n{r_staged.stdout}")

            # ----------------------------------- §6 Existing Regression Suites
            print("\n== §6 Regression Re-Run of Existing OLMod Harnesses on Staged DLL ==")
            for hname in ["verify_door_skin_hook_harness.cs", "verify_sign_custom_mat_clone_harness.cs"]:
                hsrc = os.path.join(repo, "tools", hname)
                hexe = os.path.join(SCRATCH_IL_DIR, hname.replace(".cs", ".exe"))
                rcomp = run([csc, "/nologo", "/out:" + hexe, hsrc])
                if rcomp.returncode != 0:
                    fail(f"regression harness {hname} compile failed: {rcomp.stdout[:300]}")
                    continue
                rreg = run([hexe, STAGED_DLL, MANAGED_DIR, extra_dep_dir])
                m_sum = re.search(r"SUMMARY: pass=(\d+) fail=(\d+)", rreg.stdout)
                if rreg.returncode == 0:
                    ok(f"regression {hname} PASS on staged DLL ({m_sum.group(0) if m_sum else 'rc=0'})")
                else:
                    fail(f"regression {hname} FAILED on staged DLL rc={rreg.returncode}\n{rreg.stdout[-800:]}")

    # Final summary
    print(f"\n=== FINAL SUMMARY: PASS={PASS_COUNT} FAIL={FAIL_COUNT} ===")
    print(f"Staged DLL: {STAGED_DLL}")
    print(f"Staged SHA-256: {s_sha}")
    print(f"Staged MD5    : {s_md5}")
    return 0 if FAIL_COUNT == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
