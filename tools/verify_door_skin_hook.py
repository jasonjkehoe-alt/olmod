#!/usr/bin/env python3
"""Independent verifier for the door-skin DLL hook (Nov 30, 2026).

Verifies GameMod/DoorSkinFix.cs in OLMod worktree D:\\door-skin-hook-olmod-wt
(branch door-skin-hook, local-only, staged ONLY -- DO NOT DEPLOY, DO NOT PUSH).

Sections:
  1. Build: standalone MSBuild Restore + Rebuild (Release), 0 errors, allowed warnings only.
     (Dec 1 DoorProbe3 job: GameMod/DoorProbe3.cs added + DoorSkinFix.cs arming call + csproj include; live DLL 14686a3e.)
     (Dec 2 door-DLL job: DoorPropMirror.cs StateFraction (mirror desync) + HideDoorLights (ALIEN2 glow) + corrected Covert 1 speeds 0.89x/0.64x; live DLL 67961266.)
  2. Git & Source Scope: ancestor == 3147715 (the sign-fix commit the live
     DLL line descends from), branch has NO upstream,
     only allowed files modified, CustomMaterialCloneFix.cs byte-unchanged.
  3. Staging & Live-Untouched Parity: built DLL == staged DLL (MD5 + SHA-256),
     live DLL == 67961266 (the DoorProbe3 probe DLL, deployed Dec 1
     ~18:46),
     live L1.sp == ab68b288 (both ProgramData & Steam DLC),
     live .zip in-zip .sp == ab68b288 (zip MD5 23ead35b). NOTE Dec 2 ~05:00:
     live moved 14686a3e -> 67961266 by the DoorProbe3 deploy (Dec 1
     ~18:46) and 24d7ba46 -> ab68b288 by the stay-fix deploy (Dec 1
     ~19:41); this verifier guards the CURRENT live state, i.e. live
     must still be ab68b288 / 67961266 after this job runs.
  4. C# Reflection + Runtime Harness on REAL built AND staged GameMod.dll vs REAL
     Assembly-CSharp.dll: sidecar parsing (9 entries), GUID resolution, _automap /
     null-slot / glow untouched, fail-open without the sidecar, position matching,
     trans-panel multi-material re-skin (ShouldSkinGlowRenderer), AND the
     prop-door mirror (DoorPropMirror pure helpers: first/second-door
     position gates, COB_DOOR leaf lookup with fallbacks,
     state+timer open fraction (StateFraction -- Dec 2, the
     Animator-normalizedTime drive is DELETED: a mid-close re-open
     leaves normalizedTime running away past 1 while the state is
     OPEN, which pinned the prop shut on a passable door), D3 timing
     constants, hide atomic on the prop existing, covdlock latch
     lookup + 3.97 m slide on the same fraction (3.54 m inherited
     from the leaf + 0.43 m of its own), AND the Covert 1 mirror:
     first Covert 1 door position gate, PTMC Covert 1 type gate,
     door1sean leaf lookup Door_1..Door_4, simultaneous 4-way split
     distances, per-state Animator speed open 0.89x / close 0.64x
     (corrected Dec 2 -- the 1.38x/1.0x speeds were computed with the
     controller's 1.5x state speed assumed 1.0), center leaf Door_5
     never moved independently, AND the ALIEN2 light disable (Dec 2:
     HideDoorLights + DisableDoorLights + IsAlien2Prefab -- every
     matched ALIEN2 door's stock Point lights off, security lights
     kept)).
  5. Sample Sidecar: generated in the pinned format; GUIDs match
     _det_guid_bytes("door_skin:PTMC Covert D") / ("door_skin:PTMC Covert 1").
     Source-shape guards: per-renderer sharedMaterial assignment for the
     normal case; the ONLY sharedMaterials array writes allowed are inside
     TrySkinGlowRenderer (trans-panel fix, nulls preserved) and
     TryFillSlots (slot fill fix, Dec 1: nulls filled with the
     clone + stock-listed later slots replaced with the clone, so the
     FACTORY1 sliding panels' slot-2 stripewarning_01 hazard trim gets
     the clone; slot 0 + nulls + stock-listed slots only, every other
     slot preserved);
     _automap + glow guards present, snapshot Prefix present
     (PostLoadCleanup clears m_assetDatabaseAssets, L152769).
     Prop-mirror guards: the mirror never writes materials (no
     sharedMaterials write in DoorPropMirror.cs); .enabled=false
     appears exactly four times (HideDoorRenderers + HideDoorLights +
     the KeepHidden Postfix's renderer + light re-hide) and
     .enabled=true appears exactly five times (one setup-failure
     rollback per door type -- Covert D + Covert 1, each 'stock door
     restored', restoring renderers AND lights -- plus the
     HideDoorLights atomicity rollback); the hide is atomic on the
     prop being found; the stock Animator is slowed to 0.5 (0.5 s
     clip -> 1.0 s D3 open/close) for the Covert D doors (the
     Covert 1 door gets per-state speed open 0.89x / close 0.64x
     instead -- corrected Dec 2); the [DoorSkin] summary line is
     unchanged. Dec 2 guards: StateFraction exists and OpenFraction
     is GONE (no normalizedTime read in either motion Update); the
     ALIEN2 light disable (HideDoorLights + DisableDoorLights +
     IsSecurityLight + FindEntryFor merge + HiddenDoorEntry.lights +
     IsAlien2Prefab in DoorSkinFix + the skin-pass call); the
     corrected Covert 1 clip constants (open 1.0 s / close 0.9667 s,
     state speed 1.5, effective clips 0.667 / 0.644 s).
  6. Regression: existing sign-clone harness (verify_sign_custom_mat_clone_harness.cs)
     PASS on the NEW staged DLL (CustomMaterialCloneFix still works).
  7. DoorProbe3 (Dec 1): source-shape read-only guards on the new probe
     file + the DoorSkinFix arming call + the csproj include, and a
     byte-string check that the BUILT DLL carries the probe tag and the
     logged field names (ASCII + UTF-16LE). Harness Part 6 covers the
     probe semantics (patch attributes, void Prefixes, timer fields
     against the real Assembly-CSharp.dll, pure helpers).

Exit codes: 0 = PASS, 1 = FAIL.
"""
import hashlib
import os
import re
import shutil
import subprocess
import sys
import uuid
import zipfile

BASELINE = "3147715"
BRANCH = "door-skin-hook"
# Live state at job start (Dec 2 ~05:00, verified on disk by certutil):
# DLL 67961266 (DoorProbe3 probe, deployed Dec 1 ~18:46),
# .sp ab68b288 (stay-fix reconvert, deployed Dec 1 ~19:41, zip 23ead35b).
# Updated from 14686a3e / 24d7ba46 -- a disclosed update; live was
# verified on disk (certutil MD5 + SHA-256) before this job ran.
LIVE_DLL_MD5 = "67961266b04e51044c27dbf732cd692a"
LIVE_DLL_SHA256 = "ed42ad6df8a161150ead9cae39d4e9d95a961f2465f86b90f733e5a248ffd26a"
LIVE_L1_SP_MD5 = "ab68b288fb2a7b1ff8a2738dee7dfb50"

OVERLOAD_DIR = r"C:\Program Files (x86)\Steam\steamapps\common\Overload"
MANAGED_DIR = os.path.join(OVERLOAD_DIR, "Overload_Data", "Managed")
LIVE_DLL = os.path.join(OVERLOAD_DIR, "olmod-0.5.14", "GameMod.dll")
LIVE_SP_PATHS = [
    r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp",
    os.path.join(OVERLOAD_DIR, "DLC", "d3_sp_level01.sp"),
]
LIVE_ZIP_PATHS = [
    r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip",
    os.path.join(OVERLOAD_DIR, "DLC", "d3_sp_level01.zip"),
]

MSBUILD = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
CSC_CANDIDATES = [
    r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe",
]
ALLOWED_WARNINGS = {"CS0162", "CS0414"}

STAGING_DIR = r"C:\Users\admin\staging\door-guidebot-overnight\door-dll"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
SIGN_WORKTREE = r"D:\sign-custom-mat-clone-wt"
ALLOWED_DIFF = {
    # White-steam-halve job (Dec 1): BlackSteamDouble.cs is THAT job's
    # intended change (the byte-unchanged guard below exempts it, with
    # the reason stated there); the black-steam verifier + that job's
    # report stay in scope. THIS job (covertd-prop-door-2, Dec 1)
    # adds its own report below. THIS job (DoorProbe3, Dec 1) adds
    # GameMod/DoorProbe3.cs + the DoorSkinFix arming call + the csproj
    # include + this verifier + the harness Part 6 + its report.
    "GameMod/BlackSteamDouble.cs",
    "tools/verify_black_steam_double.py",
    "docs/reports/white-steam-halve-2026-12-01.md",
    "docs/reports/white-steam-rescan-2026-12-01.md",
    "docs/reports/covertd-prop-door-2-dll-2026-12-01.md",
    "docs/reports/covertd-prop-door-covert1-1-dll-2026-12-01.md",
    "docs/reports/door-probe3-2026-12-01.md",
    "GameMod/DoorSkinFix.cs",
    "GameMod/DoorPropMirror.cs",
    "GameMod/DoorProbe.cs",
    "GameMod/DoorProbe2.cs",
    "GameMod/DoorProbe3.cs",
    "GameMod/GameMod.csproj",
    "tools/verify_door_skin_hook.py",
    "tools/verify_door_skin_hook_harness.cs",
    "docs/reports/covertd-prop-door-dll-2026-12-01.md",
    "docs/reports/door-dll-fixes-2026-12-02.md",
    "docs/reports/covertd-prop-door-latch-2026-12-01.md",
    "docs/reports/covertd-prop-door-latch2-2026-12-01.md",
    "docs/reports/door-skin-hook-dll-2026-11-30.md",
    "docs/reports/door-skin-alien2-fix-2026-11-30.md",
    "docs/reports/door-skin-pink-investigation-2026-11-30.md",
    "docs/reports/door-skin-pink-followup-2026-11-30.md",
    "docs/reports/door-skin-pink-shader-2026-11-30.md",
    "docs/reports/door-skin-pink-white-2026-11-30.md",
    "docs/reports/door-skin-pink-realclone-2026-12-01.md",
}

# _det_guid_bytes("door_skin:<type>") -- uuid5, namespace d3a0b000-0000-5000-8000-000000000000
_DET_NS = uuid.UUID("d3a0b000-0000-5000-8000-000000000000")
GUID_COVERT_D = str(uuid.uuid5(_DET_NS, "door_skin:PTMC Covert D"))
GUID_COVERT_1 = str(uuid.uuid5(_DET_NS, "door_skin:PTMC Covert 1"))

SAMPLE_SIDECAR_LINES = [
    "DOORSKIN_DATA",
    "9",
    "444.54,51.09,530.41|PTMC Covert D|FACTORY1|%s|metalbeam_01,metalbeam_01a,stripewarning_01" % GUID_COVERT_D,
    "530.16,51.09,576.81|PTMC Covert D|FACTORY1|%s|metalbeam_01,metalbeam_01a,stripewarning_01" % GUID_COVERT_D,
    "530.11,58.43,576.79|PTMC Covert 1|ALIEN2|%s|alien_door_02,alien_door_01_glow" % GUID_COVERT_1,
    "694.16,59.21,459.81|PTMC Covert 1|ALIEN2|%s|alien_door_02,alien_door_01_glow" % GUID_COVERT_1,
    "694.16,59.21,442.60|PTMC Covert 1|ALIEN2|%s|alien_door_02,alien_door_01_glow" % GUID_COVERT_1,
    "530.26,54.75,620.17|PTMC Covert 1|ALIEN2|%s|alien_door_02,alien_door_01_glow" % GUID_COVERT_1,
    "795.78,49.04,451.17|PTMC Covert 1|ALIEN2|%s|alien_door_02,alien_door_01_glow" % GUID_COVERT_1,
    "735.66,59.21,419.04|PTMC Covert 1|ALIEN2|%s|alien_door_02,alien_door_01_glow" % GUID_COVERT_1,
    "735.66,59.21,483.30|PTMC Covert 1|ALIEN2|%s|alien_door_02,alien_door_01_glow" % GUID_COVERT_1,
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


def md5_file(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def sha256_file(path):
    h = hashlib.sha256()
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


def main():
    repo = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    os.makedirs(STAGING_DIR, exist_ok=True)
    built_dll = os.path.join(repo, "GameMod", "bin", "Release", "GameMod.dll")

    # ---------------------------------------------------------------- §1 Build
    print("== §1 Build (MSBuild Restore + Rebuild, Release) ==")
    if not os.path.isfile(MSBUILD):
        fail("MSBuild not found at " + MSBUILD)
    else:
        r1 = run([MSBUILD, "GameMod.csproj", "/t:Restore", "/p:Configuration=Release",
                  "/p:OverloadDir=" + OVERLOAD_DIR, "/v:minimal"],
                 cwd=os.path.join(repo, "GameMod"))
        with open(os.path.join(STAGING_DIR, "build-restore.log"), "w", encoding="utf-8") as f:
            f.write(r1.stdout)
        if r1.returncode == 0:
            ok("MSBuild Restore rc=0")
        else:
            fail("MSBuild Restore failed rc=%d" % r1.returncode)

        r2 = run([MSBUILD, "GameMod.csproj", "/t:Rebuild", "/p:Configuration=Release",
                  "/p:OverloadDir=" + OVERLOAD_DIR, "/v:minimal"],
                 cwd=os.path.join(repo, "GameMod"))
        with open(os.path.join(STAGING_DIR, "build.log"), "w", encoding="utf-8") as f:
            f.write(r2.stdout)
        warns = sorted(set(re.findall(r"warning (CS\d+)", r2.stdout)))
        bad_warns = [w for w in warns if w not in ALLOWED_WARNINGS]
        if r2.returncode == 0 and ": error" not in r2.stdout and not bad_warns and os.path.isfile(built_dll):
            ok("MSBuild Rebuild rc=0, 0 errors, warnings=%s" % (warns,))
        else:
            fail("MSBuild Rebuild failed rc=%d bad_warns=%s" % (r2.returncode, bad_warns))

    # Copy built DLL to staging ONLY (never touch live!)
    if os.path.isfile(built_dll):
        shutil.copy2(built_dll, STAGED_DLL)

    # ------------------------------------------------------------ §2 Git Scope
    print("\n== §2 Git & Source Scope (OLMod LOCAL ONLY) ==")
    r_br = run(["git", "-C", repo, "rev-parse", "--abbrev-ref", "HEAD"])
    br = r_br.stdout.strip()
    if br == BRANCH:
        ok("branch == %s" % BRANCH)
    else:
        fail("expected branch %s, got %s" % (BRANCH, br))

    r_anc = run(["git", "-C", repo, "merge-base", "--is-ancestor", BASELINE, "HEAD"])
    if r_anc.returncode == 0:
        ok("baseline %s (sign-fix commit, ancestor of live DLL 67961266) is an ancestor" % BASELINE)
    else:
        fail("baseline %s is NOT an ancestor" % BASELINE)

    r_up = run(["git", "-C", repo, "config", "--get", "branch.%s.remote" % BRANCH])
    if r_up.returncode != 0 or not r_up.stdout.strip():
        ok("branch %s has NO upstream remote (LOCAL ONLY)" % BRANCH)
    else:
        fail("branch %s has unexpected upstream: %s" % (BRANCH, r_up.stdout.strip()))

    r_diff = run(["git", "-C", repo, "diff", "--name-only", BASELINE])
    r_untr = run(["git", "-C", repo, "ls-files", "--others", "--exclude-standard"])
    changed = {x.strip() for x in (r_diff.stdout.splitlines() + r_untr.stdout.splitlines()) if x.strip()}
    unexpected = sorted(changed - ALLOWED_DIFF)
    if not unexpected:
        ok("changed/new files strictly within allowed scope (%d file(s))" % len(changed))
    else:
        fail("unexpected files modified/added vs %s: %s" % (BASELINE, unexpected))

    src_path = os.path.join(repo, "GameMod", "DoorSkinFix.cs")
    src_txt = open(src_path, "r", encoding="utf-8-sig").read()
    if "catch (Exception ex)" in src_txt and "FindObjectsOfType<DoorBase>" in src_txt:
        ok("source has fail-open catch blocks and DoorBase enumeration")
    else:
        fail("source missing required safety markers")

    # BlackSteamDouble.cs is EXEMPT here on purpose: the white-steam
    # job's entire change is in that file (white halving in the steam
    # gate). The other three must still be byte-unchanged vs the
    # baseline.
    r_spdiff = run(["git", "-C", repo, "diff", BASELINE, "--", "GameMod/CustomMaterialCloneFix.cs",
                    "GameMod/TextureMotionManager.cs", "GameMod/ScreenProbe.cs"])
    if not r_spdiff.stdout.strip():
        ok("CustomMaterialCloneFix.cs, TextureMotionManager.cs, ScreenProbe.cs byte-unchanged vs live baseline (BlackSteamDouble.cs exempt: the white-steam job's change, retained)")
    else:
        fail("existing fix/manager files were modified")

    # ---------------------------------------------- §3 Staging & Live Untouched
    print("\n== §3 Staging & Live-Untouched Parity ==")
    b_md5, b_sha = md5_file(built_dll), sha256_file(built_dll)
    s_md5, s_sha = md5_file(STAGED_DLL), sha256_file(STAGED_DLL)
    if b_md5 == s_md5 and b_sha == s_sha and s_md5 != LIVE_DLL_MD5:
        ok("built == staged DLL (MD5 %s, SHA-256 %s, %d B), distinct from live" % (s_md5, s_sha, os.path.getsize(STAGED_DLL)))
    else:
        fail("built/staged mismatch or equals live: built=%s staged=%s" % (b_md5, s_md5))

    live_dll_md5 = md5_file(LIVE_DLL)
    live_dll_sha = sha256_file(LIVE_DLL)
    if live_dll_md5 == LIVE_DLL_MD5 and live_dll_sha == LIVE_DLL_SHA256:
        ok("live GameMod.dll UNTOUCHED (MD5 %s)" % live_dll_md5)
    else:
        fail("live GameMod.dll changed! expected %s, got %s" % (LIVE_DLL_MD5, live_dll_md5))

    for p in LIVE_SP_PATHS:
        m = md5_file(p)
        if m == LIVE_L1_SP_MD5:
            ok("live .sp UNTOUCHED: %s (MD5 %s)" % (p, m))
        else:
            fail("live .sp mismatch at %s: %s" % (p, m))

    for p in LIVE_ZIP_PATHS:
        with zipfile.ZipFile(p, "r") as zf:
            in_md5 = hashlib.md5(zf.read("d3_sp_level01.sp")).hexdigest()
        if in_md5 == LIVE_L1_SP_MD5:
            ok("live .zip in-zip .sp == live .sp: %s (zip MD5 %s)" % (p, md5_file(p)))
        else:
            fail("live .zip in-zip .sp mismatch at %s: %s" % (p, in_md5))

    # -------------------------------------------------- §4 C# Runtime Harness
    print("\n== §4 C# Reflection + Runtime Harness (REAL Built & Staged DLLs vs Assembly-CSharp.dll) ==")
    csc = find_csc()
    if not csc:
        fail("csc.exe not found")
    else:
        harness_src = os.path.join(repo, "tools", "verify_door_skin_hook_harness.cs")
        harness_exe = os.path.join(STAGING_DIR, "harness.exe")
        rc = run([csc, "/nologo", "/out:" + harness_exe, harness_src])
        if rc.returncode != 0:
            fail("harness compile failed: %s" % rc.stdout)
        else:
            ok("compiled C# harness with " + os.path.basename(csc))
            extra_dep_dir = os.path.join(OVERLOAD_DIR, "olmod-0.5.14")
            r_built = run([harness_exe, built_dll, MANAGED_DIR, extra_dep_dir])
            r_staged = run([harness_exe, STAGED_DLL, MANAGED_DIR, extra_dep_dir])
            with open(os.path.join(STAGING_DIR, "harness-output.log"), "w", encoding="utf-8") as f:
                f.write(r_staged.stdout)
            if r_built.returncode == 0 and r_staged.returncode == 0 and r_built.stdout == r_staged.stdout:
                m_sum = re.search(r"SUMMARY: pass=(\d+) fail=(\d+)", r_staged.stdout)
                ok("harness PASS on BOTH built and staged DLL (byte-identical output; %s)" % (m_sum.group(0) if m_sum else "?"))
            else:
                fail("harness FAILED: built_rc=%d staged_rc=%d\n--- BUILT ---\n%s\n--- STAGED ---\n%s"
                     % (r_built.returncode, r_staged.returncode, r_built.stdout, r_staged.stdout))

    # ---------------------------------------------- §5 Sample Sidecar + Guards
    print("\n== §5 Sample Sidecar + Source-Shape Guards ==")
    if GUID_COVERT_D == "f016ff75-b1b2-5090-8398-f6dabfa35150" and GUID_COVERT_1 == "1f3e8d03-15b4-5314-baee-2d74c773b939":
        ok("GUIDs match _det_guid_bytes: Covert D %s, Covert 1 %s" % (GUID_COVERT_D, GUID_COVERT_1))
    else:
        fail("GUID mismatch: D=%s 1=%s" % (GUID_COVERT_D, GUID_COVERT_1))

    sample_path = os.path.join(STAGING_DIR, "d3_sp_level01-doorskin.txt")
    with open(sample_path, "w", encoding="utf-8", newline="") as f:
        f.write("\r\n".join(SAMPLE_SIDECAR_LINES) + "\r\n")
    raw = open(sample_path, "rb").read()
    lines = raw.decode("utf-8").split("\r\n")
    entries = [ln for ln in lines if ln and not ln.startswith("DOORSKIN_DATA") and ln != "9"]
    if raw.count(b"\r\n") == 11 and len(entries) == 9 and lines[0] == "DOORSKIN_DATA" and lines[1] == "9":
        ok("sample sidecar written (CRLF, header + count 9 + 9 entries): %s" % sample_path)
    else:
        fail("sample sidecar malformed: CRLF=%d entries=%d" % (raw.count(b"\r\n"), len(entries)))
    bad_guid = [ln for ln in entries if GUID_COVERT_D not in ln and GUID_COVERT_1 not in ln]
    if not bad_guid:
        ok("every sample entry carries its type GUID (D=%s / 1=%s)" % (GUID_COVERT_D[:8], GUID_COVERT_1[:8]))
    else:
        fail("sample entries missing GUID: %s" % bad_guid)

    # Source-shape guards: per-renderer assignment for the normal case.
    # The ONLY sharedMaterials array writes allowed are inside
    # TrySkinGlowRenderer (trans-panel fix, Nov 30 -- preserves null
    # slots) and TryFillSlots (slot fill fix, Dec 1 -- fills null slots
    # with the clone and replaces stock-listed later slots with the
    # clone). Any array write outside those two helpers fails the
    # guard. TrySkinGlowRenderer must preserve nulls (ternary on
    # mats[i] != null); TryFillSlots must replace slot 0 + null slots
    # + stock-listed later slots only (BuildSlotFillReplacement, which
    # takes entry.stockMaterials) and preserve every other slot.
    if "renderer.sharedMaterial = clone;" in src_txt:
        ok("source assigns per-renderer sharedMaterial for the normal case")
    else:
        fail("source-shape guard failed: per-renderer sharedMaterial assignment missing")
    arr_writes = [m.start() for m in re.finditer(r"\.sharedMaterials\s*=", src_txt)]
    # The array writes must be exactly two: one inside
    # TrySkinGlowRenderer, one inside TryFillSlots. Both helpers
    # live in the nested ApplyDoorSkinsPatch class, so their methods
    # (and closing braces) sit at 12 spaces, not 8 -- the span regex
    # must use 12 spaces or the glow span swallows the fill helper too.
    m_glow = re.search(r"private static bool TrySkinGlowRenderer\(.*?^            \}", src_txt, re.MULTILINE | re.DOTALL)
    m_fill = re.search(r"private static bool TryFillSlots\(.*?^            \}", src_txt, re.MULTILINE | re.DOTALL)
    guards_ok = False
    if len(arr_writes) == 2 and m_glow is not None and m_fill is not None:
        g_start, g_end = m_glow.span()
        f_start, f_end = m_fill.span()
        in_glow = [w for w in arr_writes if g_start <= w <= g_end]
        in_fill = [w for w in arr_writes if f_start <= w <= f_end]
        if len(in_glow) == 1 and len(in_fill) == 1:
            g_body = src_txt[g_start:g_end]
            f_body = src_txt[f_start:f_end]
            # Glow helper preserves nulls; fill helper uses the
            # replacement map (slot 0 + nulls + stock-listed later
            # slots, via BuildSlotFillReplacement with the stock list).
            if "(mats[i] != null) ? clone : null" in g_body and "BuildSlotFillReplacement(names, stockMaterials)" in f_body:
                guards_ok = True
    if guards_ok:
        ok("the ONLY sharedMaterials array writes are inside TrySkinGlowRenderer (nulls preserved) and TryFillSlots (nulls filled + stock-listed later slots replaced via BuildSlotFillReplacement)")
    else:
        fail("source-shape guard failed: sharedMaterials array writes not confined to TrySkinGlowRenderer + TryFillSlots (writes=%d)" % len(arr_writes))
    if "sharedMaterials[" not in src_txt:
        ok("no sharedMaterials[...] index write anywhere (array is built, then assigned whole)")
    else:
        fail("source-shape guard failed: sharedMaterials[...] index write present")
    if '"_automap"' in src_txt and "alien_door_01_glow" in src_txt and "GetComponentsInChildren<MeshRenderer>(true)" in src_txt:
        ok("source has _automap + glow guards and GetComponentsInChildren<MeshRenderer>(true)")
    else:
        fail("source missing _automap/glow guards or plural renderer fetch")
    if "SnapshotClonesPatch" in src_txt and "s_cloneSnapshot" in src_txt and "m_assetDatabaseAssets.Clear()" in src_txt:
        ok("source documents + implements the clone snapshot (PostLoadCleanup clears the dict, L152769)")
    else:
        fail("source missing snapshot Prefix for the cleared-dict deviation")
    if "Mission.LoadAddonData" in src_txt and "FindAddonFile" in src_txt:
        ok("source reads the sidecar via Mission.LoadAddonData (texturemotion precedent, FindAddonFile for loose)")
    else:
        fail("source missing LoadAddonData sidecar read")

    # REAL-CLONE FIX guards (Nov 30): the Covert 1 clone from Cmd 11 is a
    # green Diffuse fallback (alien_door_02 not in ResourceDatabase), so
    # the hook must build a real Standard-shader copy from the stock
    # material on the door. The fix is present iff: a pure fallback
    # detector (IsFallbackCloneDesc) exists, a real-clone builder exists
    # that copies the stock material (new Material(stock)) + pastes the
    # D3 texture + resets _EmissionColor to black, and ApplySkinToDoor
    # replaces the snapshot entry with the real clone. The builder must
    # NOT add a sharedMaterials array write (the §5 guard above already
    # enforces exactly one, inside TrySkinGlowRenderer).
    if "IsFallbackCloneDesc" in src_txt and "BuildRealCloneFromStock" in src_txt:
        ok("source has the real-clone fix (IsFallbackCloneDesc + BuildRealCloneFromStock)")
    else:
        fail("source-shape guard failed: real-clone fix helpers missing")
    if "new Material(stock)" in src_txt and 'SetColor("_EmissionColor", Color.black)' in src_txt:
        ok("real-clone builder copies the stock material (new Material(stock)) and resets _EmissionColor to black")
    else:
        fail("source-shape guard failed: real-clone builder must copy stock + reset _EmissionColor to black")
    if "s_cloneSnapshot[entry.cloneGuid] = real;" in src_txt:
        ok("real clone replaces the snapshot entry (later doors of the type resolve it directly)")
    else:
        fail("source-shape guard failed: snapshot entry not replaced with the real clone")

    # SLOT FILL FIX guards (Dec 1 null-fill, extended Dec 1 P0): the
    # FACTORY1 sliding doors carry a null material in slot 1 (stock
    # prefab, m_PathID == 0) and a null slot renders error-magenta. The
    # hook must fill null slots with the clone on SKINNED renderers:
    # pure helpers ShouldFillSlots + BuildSlotFillReplacement, a runtime
    # TryFillSlots called from the Skin case with entry.stockMaterials,
    # a filledNull counter surfaced as filled_null= in the summary line.
    # P0: the fill ALSO replaces a later slot whose material is in the
    # entry's stock list (the sliding panels' slot-2 stripewarning_01
    # hazard trim -- the D3 door has no hazard stripes), counted by a
    # filledStock counter surfaced as filled_stock= (expected 4 in L1).
    # The fill replaces slot 0 + null slots + stock-listed slots ONLY;
    # every other slot is preserved. No converter change: the sidecar
    # ALREADY lists stripewarning_01 in the Covert D stock list.
    if "ShouldFillSlots" in src_txt and "BuildSlotFillReplacement" in src_txt and "TryFillSlots" in src_txt:
        ok("source has the slot fill fix (ShouldFillSlots + BuildSlotFillReplacement + TryFillSlots)")
    else:
        fail("source-shape guard failed: slot fill helpers missing")
    if "filledNull" in src_txt and "filled_null=" in src_txt:
        ok("null-fill counter (filledNull) surfaced as filled_null= in the summary line")
    else:
        fail("source-shape guard failed: filledNull counter / filled_null= summary field missing")
    if "filledStock" in src_txt and "filled_stock=" in src_txt:
        ok("stock-slot counter (filledStock) surfaced as filled_stock= in the summary line (stripe slots replaced)")
    else:
        fail("source-shape guard failed: filledStock counter / filled_stock= summary field missing")
    if "IsStockMaterial" in src_txt and "BuildSlotFillReplacement(string[] materialNames, List<string> stockMaterials)" in src_txt:
        ok("slot fill builder takes the entry stock list (BuildSlotFillReplacement names + stockMaterials, via IsStockMaterial)")
    else:
        fail("source-shape guard failed: slot fill builder must take the stock list (stock-listed later slots drive the stripe replacement)")
    if "TryFillSlots(renderer, entry.stockMaterials, clone, ref counts)" in src_txt:
        ok("Skin case calls TryFillSlots(renderer, entry.stockMaterials, clone, ref counts) before falling back to the single-slot sharedMaterial assignment")
    else:
        fail("source-shape guard failed: Skin case must call TryFillSlots with entry.stockMaterials")

    # PROBE NULL-SLOT guard (Nov 30): reading Renderer.materials
    # instantiates a null shared slot into a white Standard material
    # (the white FACTORY1 panels). DoorProbe2 must never read
    # .materials on a renderer whose shared array has a null slot.
    probe2_path = os.path.join(repo, "GameMod", "DoorProbe2.cs")
    probe2_txt = open(probe2_path, "r", encoding="utf-8-sig").read()
    if "sharedHasNull" in probe2_txt and "skipped (shared has null slot" in probe2_txt:
        ok("DoorProbe2 skips the .materials read where shared has a null slot (truly read-only)")
    else:
        fail("source-shape guard failed: DoorProbe2 must skip .materials on null-slot renderers")

    # PROP-DOOR MIRROR guards (Dec 1, benchmark, first door only;
    # GENERALIZED Dec 1 to ALL Covert D prop doors -- first + second):
    # the mirror hides each prop door's stock FACTORY1 renderers and
    # animates the visible D3 Covert D prop (converter-built from
    # covertd.OOF) to mirror the stock door with D3 timing. The
    # guards pin the design: the mirror never writes materials (no
    # sharedMaterials write in DoorPropMirror.cs -- the §5 guard above
    # counts exactly two array writes in DoorSkinFix.cs only);
    # .enabled=false appears exactly four times (HideDoorRenderers +
    # HideDoorLights + the KeepHidden Postfix's renderer + light
    # re-hide) and .enabled=true appears exactly five times (one
    # setup-failure rollback per door type -- Covert D + Covert 1,
    # each restoring renderers AND lights -- plus the HideDoorLights
    # atomicity rollback); the 'stock door restored' log line appears
    # exactly twice (one per setup path);
    # the hide is atomic on the prop being found (no prop ->
    # stock door left visible); the stock Animator is slowed to 0.5
    # (0.5 s clip -> 1.0 s D3 open/close); the Postfix calls
    # TrySetupForFirstDoor after the skin loop; the [DoorSkin]
    # summary line is unchanged. Covert 1 guards (Dec 1, first Covert 1
    # door, room 22): the mirror pins the first Covert 1 door position
    # (530.11, 58.43, 576.79) + mine 27 + the D3 split distances (top
    # +2.551 / bottom -1.477 / left -1.603 / right +1.738 m, simultaneous,
    # same fraction) + the per-state speeds (open 0.89x / close 0.64x,
    # open 0.75 s / close 1.0 s -- corrected Dec 2); the center leaf Door_5 is NEVER moved
    # independently (no Covert1CenterOffset, no m_center -- it rides
    # Door_1); TrySetupForDoor looks the Covert 1 prop up FIRST
    # (FindPropCovert1 before the Covert D FindProp, so the Covert D
    # fallback leaf lookup can never claim a Covert 1 prop); the
    # Covert D guards (leaf 3.54, latch 3.97, Animator 0.5x) still
    # hold; ApplySkinToDoor hands a door to the mirror on
    # IsCovert1PropDoor(entry.d3Type) as well as IsPropDoor(matchPos).
    mirror_path = os.path.join(repo, "GameMod", "DoorPropMirror.cs")
    mirror_txt = open(mirror_path, "r", encoding="utf-8-sig").read()
    if "444.54f, 51.09f, 530.41f" in mirror_txt and "kTravelM = 3.54f" in mirror_txt:
        ok("prop mirror pins the first-door position (444.54, 51.09, 530.41) and D3 travel 3.54 m")
    else:
        fail("source-shape guard failed: prop mirror must pin the first-door position + 3.54 m travel")
    if "530.16f, 51.09f, 576.81f" in mirror_txt and "kSecondDoorPos" in mirror_txt:
        ok("prop mirror pins the second-door position (530.16, 51.09, 576.81) as kSecondDoorPos")
    else:
        fail("source-shape guard failed: prop mirror must pin the second-door position (530.16, 51.09, 576.81)")
    if "IsSecondDoor" in mirror_txt and "IsPropDoor" in mirror_txt and "DoorLabel" in mirror_txt:
        ok("prop mirror generalizes the position gates (IsSecondDoor + IsPropDoor + DoorLabel -- first/second door identified separately in the log)")
    else:
        fail("source-shape guard failed: prop mirror must generalize the position gates (IsSecondDoor + IsPropDoor + DoorLabel)")
    if "s_hiddenDoors" in mirror_txt and "HiddenDoorEntry" in mirror_txt and "RemoveEntryFor" in mirror_txt:
        ok("prop mirror keeps one hide-registry entry per door (HiddenDoorEntry list s_hiddenDoors + RemoveEntryFor -- a re-setup can never double-hide)")
    else:
        fail("source-shape guard failed: prop mirror must keep one hide-registry entry per door (s_hiddenDoors / HiddenDoorEntry / RemoveEntryFor)")
    if "FindProp(Vector3 targetPos" in mirror_txt and "IsWithinTolerance(c.position, targetPos)" in mirror_txt and "IsWithinTolerance(t.position, targetPos)" in mirror_txt:
        ok("prop mirror looks the prop up at the door being set up (FindProp takes the door's target position -- each door finds only its own prop)")
    else:
        fail("source-shape guard failed: FindProp must take the door's target position (per-door lookup)")
    if "TrySetupForDoor(DoorBase door, GameObject doorRoot)" in mirror_txt and "TrySetupForFirstDoor" not in mirror_txt:
        ok("prop mirror setup is the generalized TrySetupForDoor (the first-door-only TrySetupForFirstDoor is gone -- the rename IS this job's generalization)")
    else:
        fail("source-shape guard failed: TrySetupForDoor must replace TrySetupForFirstDoor")
    if "kOpenDurationS = 1.0f" in mirror_txt and "kCloseDurationS = 1.0f" in mirror_txt and "kStayOpenS = 3.0f" in mirror_txt:
        ok("prop mirror pins D3 timing (open 1.0 s / close 1.0 s / stay 3.0 s)")
    else:
        fail("source-shape guard failed: prop mirror must pin D3 timing 1.0 / 1.0 / 3.0 s")
    if "kAnimatorSpeed = 0.5f" in mirror_txt and "anim.speed = kAnimatorSpeed" in mirror_txt:
        ok("prop mirror slows the stock Animator to 0.5 (0.5 s clip -> 1.0 s D3 open/close)")
    else:
        fail("source-shape guard failed: prop mirror must set Animator.speed = 0.5")
    if ".sharedMaterials =" not in mirror_txt and "sharedMaterials[" not in mirror_txt:
        ok("prop mirror never writes materials (no sharedMaterials write in DoorPropMirror.cs)")
    else:
        fail("source-shape guard failed: DoorPropMirror.cs must not write materials")
    n_disable = len(re.findall(r"\.enabled\s*=\s*false", mirror_txt))
    n_enable = len(re.findall(r"\.enabled\s*=\s*true", mirror_txt))
    n_restored = mirror_txt.count("stock door restored")
    if n_disable == 4 and n_enable == 5 and n_restored == 2:
        ok(".enabled=false appears exactly 4x in DoorPropMirror.cs (HideDoorRenderers + HideDoorLights + KeepHidden renderer + light re-hide); .enabled=true appears exactly 5x (one setup-failure rollback per door type restoring renderers AND lights + the HideDoorLights atomicity rollback); 'stock door restored' appears exactly 2x (one per setup path)")
    else:
        fail("source-shape guard failed: expected exactly 4x .enabled=false and 5x .enabled=true (restored=2) in DoorPropMirror.cs, got %d / %d (restored=%d)" % (n_disable, n_enable, n_restored))
    if "prop NOT found" in mirror_txt and "stock door left visible" in mirror_txt:
        ok("prop mirror is atomic on the prop existing (no prop -> stock door left visible, no hide, no mirror)")
    else:
        fail("source-shape guard failed: prop mirror must fail open when the prop is absent")
    if "SetDoorRenderers" in mirror_txt and "typeof(RobotManager)" in mirror_txt:
        ok("prop mirror patches RobotManager.SetDoorRenderers (hide persists across chunk re-activation)")
    else:
        fail("source-shape guard failed: prop mirror must patch RobotManager.SetDoorRenderers")
    if "DoorPropMirror.TrySetupForDoor(propDoors[i], propDoorRoots[i])" in src_txt and "DoorPropMirror.ClearRegistry()" in src_txt:
        ok("DoorSkinFix Postfix clears the registry once per level load, then calls DoorPropMirror.TrySetupForDoor per prop door after the skin loop")
    else:
        fail("source-shape guard failed: DoorSkinFix Postfix must ClearRegistry once, then call TrySetupForDoor per prop door after the skin loop")
    if "DoorPropMirror.IsPropDoor(matchPos)" in src_txt:
        ok("ApplySkinToDoor returns the root only for prop doors (DoorPropMirror.IsPropDoor(matchPos)) -- every other door returns null")
    else:
        fail("source-shape guard failed: ApplySkinToDoor must gate the mirror root on DoorPropMirror.IsPropDoor(matchPos)")
    if "COB_DOOR" in mirror_txt and "FindLeafIndex" in mirror_txt:
        ok("prop mirror finds the moving leaf by name (COB_DOOR, with fallbacks via FindLeafIndex)")
    else:
        fail("source-shape guard failed: prop mirror must find the leaf by COB_DOOR name + FindLeafIndex fallbacks")
    if "kLatchTravelM = kTravelM + kLatchOwnTravelM" in mirror_txt and "kLatchOwnTravelM = 0.43f" in mirror_txt and "COVDLOCK" in mirror_txt:
        ok("prop mirror pins the D3 latch slide (covdlock +X 3.97 m = 3.54 m leaf + 0.43 m own -- .oof parent is COB_DOOR)")
    else:
        fail("source-shape guard failed: prop mirror must pin the latch slide 3.97 m = 3.54 + 0.43 (covdlock)")
    if "FindLatchIndex" in mirror_txt and "LatchOffset" in mirror_txt:
        ok("prop mirror finds the latch by name (FindLatchIndex) and slides it with the leaf (LatchOffset)")
    else:
        fail("source-shape guard failed: prop mirror must find the latch (FindLatchIndex) and slide it (LatchOffset)")
    if "latch '" in mirror_txt and "(\" + kTravelM + \" leaf + \" + kLatchOwnTravelM + \" own)" in mirror_txt and "latch NOT found" in mirror_txt:
        ok("prop mirror logs the latch in the setup line (found: latch '...' slide +X 3.97 m (3.54 leaf + 0.43 own); absent: latch NOT found, leaf mirror only)")
    else:
        fail("source-shape guard failed: prop mirror must log the latch status in the [DoorPropMirror] setup line")

    # COVERT 1 MIRROR guards (Dec 1, first Covert 1 door, room 22,
    # Portal 102 -- Jason's go Dec 1 ~16:58, one door at a time,
    # simultaneous 4-way split, per-state Animator speed). The
    # contract is fixed: mine 27 (door1sean.OOF), first-door position
    # (530.11, 58.43, 576.79), D3 split distances top +2.551 /
    # bottom -1.477 / left -1.603 / right +1.738 m on the SAME
    # fraction, per-state speeds open 0.89x / close 0.64x (open
    # 0.75 s / close 1.0 s, stay 3.0 s shared -- corrected Dec 2:
    # the 1.38x/1.0x speeds were computed with the controller's 1.5x
    # state speed assumed 1.0; asset-proven clip lengths open 1.0 s /
    # close 0.9667 s, effective clips 0.667 / 0.644 s), center leaf
    # Door_5 nested under Door_1 and NEVER moved independently.
    if "530.11f, 58.43f, 576.79f" in mirror_txt and "kCovert1FirstDoorPos" in mirror_txt and "kCovert1MineIndex = 27" in mirror_txt:
        ok("Covert 1 mirror pins the first Covert 1 door position (530.11, 58.43, 576.79) as kCovert1FirstDoorPos and the prop mine index 27 (door1sean.OOF)")
    else:
        fail("source-shape guard failed: Covert 1 mirror must pin the first-door position (530.11, 58.43, 576.79) + mine 27")
    if "IsCovert1FirstDoor" in mirror_txt and "IsCovert1PropDoor" in mirror_txt and 'kCovert1TypeName = "PTMC Covert 1"' in mirror_txt:
        ok("Covert 1 mirror keys by prop type, not by room (IsCovert1FirstDoor + IsCovert1PropDoor on sidecar type \"PTMC Covert 1\" -- any Covert 1 door with a door1sean prop gets mirrored)")
    else:
        fail("source-shape guard failed: Covert 1 mirror must key by prop type (IsCovert1FirstDoor + IsCovert1PropDoor(\"PTMC Covert 1\"))")
    if "kCovert1TopTravelM = 2.551f" in mirror_txt and "kCovert1BottomTravelM = 1.477f" in mirror_txt and "kCovert1LeftTravelM = 1.603f" in mirror_txt and "kCovert1RightTravelM = 1.738f" in mirror_txt:
        ok("Covert 1 mirror pins the D3 split distances (top +2.551 / bottom -1.477 / left -1.603 / right +1.738 m, simultaneous, same fraction)")
    else:
        fail("source-shape guard failed: Covert 1 mirror must pin the split distances +2.551 / -1.477 / -1.603 / +1.738 m")
    if "kCovert1OpenSpeed = 0.89f" in mirror_txt and "kCovert1CloseSpeed = 0.64f" in mirror_txt and "kCovert1OpenDurationS = 0.75f" in mirror_txt and "kCovert1CloseDurationS = 1.0f" in mirror_txt:
        ok("Covert 1 mirror pins the per-state Animator speeds (open 0.89x -> 0.75 s open, close 0.64x -> 1.0 s close; stay 3.0 s shared -- corrected Dec 2)")
    else:
        fail("source-shape guard failed: Covert 1 mirror must pin per-state speeds open 0.89x / close 0.64x (open 0.75 s / close 1.0 s)")
    if "kCovert1OpenClipS = 1.0f" in mirror_txt and "kCovert1CloseClipS = 0.9667f" in mirror_txt and "kCovert1StateSpeed = 1.5f" in mirror_txt and "kCovert1OpenClipEffectiveS = 0.667f" in mirror_txt and "kCovert1CloseClipEffectiveS = 0.644f" in mirror_txt:
        ok("Covert 1 mirror pins the corrected ALIEN2 clip constants (open clip 1.0 s / close clip 0.9667 s, controller state speed 1.5, effective clips 0.667 / 0.644 s -- asset-proven Dec 2, resources.assets path_ids 4258/4303/5578)")
    else:
        fail("source-shape guard failed: Covert 1 mirror must pin the corrected clip constants (open 1.0 s / close 0.9667 s / state speed 1.5 / effective 0.667 / 0.644 s)")
    if "Covert1AnimatorSpeed" in mirror_txt and "Covert1DoorPropMirrorMotion" in mirror_txt:
        ok("Covert 1 mirror sets the Animator speed per state every frame (Covert1AnimatorSpeed, driven by the Covert1DoorPropMirrorMotion Update)")
    else:
        fail("source-shape guard failed: Covert 1 mirror must set the Animator speed per state (Covert1AnimatorSpeed + Covert1DoorPropMirrorMotion)")
    if "Covert1TopOffset" in mirror_txt and "Covert1BottomOffset" in mirror_txt and "Covert1LeftOffset" in mirror_txt and "Covert1RightOffset" in mirror_txt:
        ok("Covert 1 mirror slides the four leaves in local space (Covert1Top/Bottom/Left/RightOffset -- localPosition + local axes, yaw-180 safe)")
    else:
        fail("source-shape guard failed: Covert 1 mirror must offset all four leaves in local space (Covert1Top/Bottom/Left/RightOffset)")
    if "FindCovert1LeafIndices" in mirror_txt and "FindPropCovert1" in mirror_txt and "Door_1" in mirror_txt and "Door_4" in mirror_txt:
        ok("Covert 1 mirror finds the prop by its door1sean leaves (FindPropCovert1 + FindCovert1LeafIndices over Door_1..Door_4)")
    else:
        fail("source-shape guard failed: Covert 1 mirror must find the prop by its Door_1..Door_4 leaves (FindPropCovert1 + FindCovert1LeafIndices)")
    if "FindPropCovert1(doorPos" in mirror_txt and "SetupCovert1Door" in mirror_txt:
        ok("TrySetupForDoor looks the Covert 1 prop up FIRST (FindPropCovert1 before the Covert D FindProp -- the Covert D fallback leaf lookup can never claim a Covert 1 prop)")
    else:
        fail("source-shape guard failed: TrySetupForDoor must dispatch Covert 1 first (FindPropCovert1 + SetupCovert1Door)")
    if "Covert1CenterOffset" not in mirror_txt and "m_center" not in mirror_txt and "Door_5" in mirror_txt:
        ok("center leaf Door_5 is NEVER moved independently (no Covert1CenterOffset, no m_center -- it rides Door_1 nested; Door_5 appears only in the nesting check + log)")
    else:
        fail("source-shape guard failed: the center leaf Door_5 must never be moved independently (no Covert1CenterOffset / m_center allowed)")
    c1_door5_local = [ln for ln in mirror_txt.splitlines() if "Door_5" in ln and "localPosition" in ln]
    if not c1_door5_local:
        ok("no Door_5 line touches localPosition (the center leaf has no offset of its own anywhere in the source)")
    else:
        fail("source-shape guard failed: a Door_5 line writes localPosition: %s" % c1_door5_local[:1])
    if "IsCovert1PropDoor(entry.d3Type)" in src_txt:
        ok("ApplySkinToDoor hands a door to the mirror on its Covert 1 TYPE as well as its position (IsCovert1PropDoor(entry.d3Type) -- the mirror is keyed by prop type, not by room)")
    else:
        fail("source-shape guard failed: ApplySkinToDoor must gate the mirror root on IsCovert1PropDoor(entry.d3Type) as well as IsPropDoor(matchPos)")
    if "anim.speed = kCovert1OpenSpeed" in mirror_txt and "anim.speed = kAnimatorSpeed" in mirror_txt:
        ok("Covert D setup still sets the single 0.5x speed (anim.speed = kAnimatorSpeed) -- per-state speed is Covert 1 only, never applied to the Covert D doors")
    else:
        fail("source-shape guard failed: Covert D setup must keep its single 0.5x speed (anim.speed = kAnimatorSpeed) alongside the Covert 1 per-state speed")

    # DEC 2 MIRROR-DESYNC guards: the prop is driven from the
    # DoorAnimating state machine + the mirror's transition clock,
    # NEVER from the Animator's normalizedTime. OpenFraction is
    # DELETED (its door_close_rev branch assumed the state's
    # normalized time equals the clip position -- false for the
    # reversed state, log-proven on portals 91/102); StateFraction
    # replaces it; neither motion Update reads normalizedTime; both
    # motion components carry the transition-clock fields.
    if "internal static float StateFraction(" in mirror_txt and "OpenFraction(" not in mirror_txt and "StateFraction(animState, elapsed" in mirror_txt:
        ok("mirror drives the prop from the state machine (StateFraction exists, OpenFraction is GONE -- the normalizedTime drive is deleted, not kept)")
    else:
        fail("source-shape guard failed: StateFraction must exist and OpenFraction must be gone (no normalizedTime drive)")
    # Count normalizedTime occurrences that are NOT in comments:
    # the fraction must never be read from the Animator. (Comments
    # explain why it is not used; code must not touch it.)
    norm_code_lines = [ln for ln in mirror_txt.splitlines() if "normalizedTime" in ln and ln.strip() and not ln.strip().startswith("//")]
    if not norm_code_lines:
        ok("no code line reads Animator.normalizedTime (the mirror's fraction comes from the state machine + transition clock only -- comments explaining the removal are allowed)")
    else:
        fail("source-shape guard failed: a code line still reads normalizedTime: %s" % norm_code_lines[:1])
    if "m_prevAnimState" in mirror_txt and "m_stateEnterTime" in mirror_txt and "m_fractionAtEntry" in mirror_txt and "StateFraction(animState, elapsed, m_fractionAtEntry" in mirror_txt:
        ok("both motion components carry the transition clock (m_prevAnimState + m_stateEnterTime + m_fractionAtEntry, StateFraction(animState, elapsed, m_fractionAtEntry, ...))")
    else:
        fail("source-shape guard failed: the motion components must carry the transition clock (m_prevAnimState / m_stateEnterTime / m_fractionAtEntry)")

    # DEC 2 ALIEN2-GLOW guards: the stock ALIEN2 prefab's 8 Point
    # lights go off with its renderers (HideDoorLights -- ALL lights
    # found, D3 doors carry none), with the same rollback/rehide
    # discipline as the renderers. The skin hook disables the lights
    # on EVERY matched ALIEN2 door (IsAlien2Prefab on the sidecar's
    # prefab field), not just prop doors. Security lights
    # (c_security_lights) are never disabled.
    if "private static Light[] HideDoorLights(" in mirror_txt and "internal static int DisableDoorLights(" in mirror_txt and "internal static bool ShouldDisableLight(" in mirror_txt and "IsSecurityLight" in mirror_txt and "internal static HiddenDoorEntry FindEntryFor(" in mirror_txt:
        ok("light helpers exist (HideDoorLights + DisableDoorLights + ShouldDisableLight + IsSecurityLight + FindEntryFor)")
    else:
        fail("source-shape guard failed: the light helpers must exist (HideDoorLights / DisableDoorLights / ShouldDisableLight / IsSecurityLight / FindEntryFor)")
    if "internal Light[] lights;" in mirror_txt and "entry.lights" in mirror_txt and "e.lights" in mirror_txt:
        ok("HiddenDoorEntry carries the disabled lights (internal Light[] lights -- registered, merged, and re-hidden like the renderers)")
    else:
        fail("source-shape guard failed: HiddenDoorEntry must carry Light[] lights (entry.lights / e.lights)")
    if "lights re-hidden" in mirror_txt and "rehiddenLights" in mirror_txt:
        ok("KeepHiddenPatch re-disables the lights (lights re-hidden -- a lights-only entry is not skipped by an empty renderer list)")
    else:
        fail("source-shape guard failed: KeepHiddenPatch must re-disable the lights (lights re-hidden / rehiddenLights)")
    if "(disabled -- D3 doors carry no lights)" in mirror_txt and "(left enabled)" not in mirror_txt:
        ok("setup log lines report the lights as disabled (no '(left enabled)' remains -- the glow fix is in the log text too)")
    else:
        fail("source-shape guard failed: the setup log lines must say the lights are disabled ('(disabled -- D3 doors carry no lights)', no '(left enabled)')")
    if 'kAlien2PrefabName = "ALIEN2"' in src_txt and "internal static bool IsAlien2Prefab(" in src_txt and "IsAlien2Prefab(entry.prefab)" in src_txt and "DoorPropMirror.DisableDoorLights(door, root, DoorPropMirror.DoorLabel(matchPos))" in src_txt:
        ok("skin hook disables the lights on every matched ALIEN2 door (IsAlien2Prefab(entry.prefab) -> DoorPropMirror.DisableDoorLights -- all 7 ALIEN2 doors, not just prop doors)")
    else:
        fail("source-shape guard failed: DoorSkinFix must gate the light disable on IsAlien2Prefab(entry.prefab) and call DoorPropMirror.DisableDoorLights")

    # ---------------------------------------------- §6 Sign-Fix Regression
    print("\n== §6 Regression: Existing Sign-Clone Harness on NEW Staged DLL ==")
    sign_harness_src = os.path.join(SIGN_WORKTREE, "tools", "verify_sign_custom_mat_clone_harness.cs")
    if os.path.isfile(sign_harness_src) and csc:
        sign_exe = os.path.join(STAGING_DIR, "sign_regression_harness.exe")
        rc_s = run([csc, "/nologo", "/out:" + sign_exe, sign_harness_src])
        if rc_s.returncode == 0:
            extra_dep_dir = os.path.join(OVERLOAD_DIR, "olmod-0.5.14")
            rs = run([sign_exe, STAGED_DLL, MANAGED_DIR, extra_dep_dir])
            if rs.returncode == 0 and "SUMMARY: pass=62 fail=0" in rs.stdout:
                ok("sign-clone harness PASS (62/62) on NEW staged DLL (CustomMaterialCloneFix intact)")
            else:
                fail("sign-clone harness FAILED on NEW staged DLL: rc=%d\n%s" % (rs.returncode, rs.stdout))
        else:
            fail("sign-clone harness compile failed: %s" % rc_s.stdout)
    else:
        fail("sign-clone harness source not found for regression check")

    # ---------------------------------------------- §7 DoorProbe3 (Dec 1)
    # Read-only guards on the new probe file: it must contain ONLY
    # logging code. The three Harmony Prefixes return void (a Prefix
    # can only skip the original by returning false -- the harness
    # Part 6 proves void + no ref/out params on the compiled DLL);
    # the timers are read via cached reflection (GetField), never via
    # Harmony ___ injection (a missing ___ field would fail PatchAll
    # for the whole DLL); the probe never calls OpenDoor/ForceClose,
    # never writes anim.speed, never touches a renderer or a material,
    # never activates/deactivates anything.
    print("\n== §7 DoorProbe3 Read-Only Guards + DLL Strings ==")
    probe_path = os.path.join(repo, "GameMod", "DoorProbe3.cs")
    if not os.path.isfile(probe_path):
        fail("DoorProbe3.cs missing from GameMod/")
    else:
        probe_txt = open(probe_path, "r", encoding="utf-8-sig").read()
        if 'kTag = "[DoorProbe3]"' in probe_txt and "LogAllDoors" in probe_txt and "DoorProbe3Ticker" in probe_txt:
            ok("DoorProbe3.cs present: kTag [DoorProbe3] + LogAllDoors + DoorProbe3Ticker")
        else:
            fail("DoorProbe3.cs missing tag / LogAllDoors / ticker")
        if "FormatSnapshot" in probe_txt and "CallerFromFrames" in probe_txt and "ShouldCollapseCall" in probe_txt:
            ok("DoorProbe3.cs has the pure helpers (FormatSnapshot + CallerFromFrames + ShouldCollapseCall)")
        else:
            fail("DoorProbe3.cs missing pure helpers")
        if probe_txt.count("private static void Prefix") == 3 and "private static bool Prefix" not in probe_txt:
            ok("exactly three Prefixes, all void (none can skip the original by returning false)")
        else:
            fail("DoorProbe3.cs must have exactly three void Prefixes (got %d void, bool present=%s)" % (probe_txt.count("private static void Prefix"), "private static bool Prefix" in probe_txt))
        if "GetField(\"m_open_timer\"" in probe_txt and "GetField(\"m_close_timer\"" in probe_txt:
            ok("timers read via cached reflection (GetField m_open_timer / m_close_timer -- no Harmony ___ injection)")
        else:
            fail("DoorProbe3.cs must read the timers via reflection GetField, not ___ injection")
        if "___m_open_timer" not in probe_txt and "___m_close_timer" not in probe_txt:
            ok("no Harmony ___ injection of the timer fields (a missing ___ field would fail PatchAll for the whole DLL)")
        else:
            fail("DoorProbe3.cs must not inject the timer fields via ___")
        bad_invokes = [m for m in (".OpenDoor(", ".ForceClose(") if m in probe_txt]
        if not bad_invokes:
            ok("probe never CALLS OpenDoor / ForceClose (it only patches them for logging)")
        else:
            fail("DoorProbe3.cs invokes %s -- a read-only probe must never call a door method" % bad_invokes)
        if not re.search(r"anim\.speed\s*=", probe_txt):
            ok("probe never writes anim.speed (speed is read only)")
        else:
            fail("DoorProbe3.cs assigns anim.speed -- forbidden for a read-only probe")
        # Write/call regexes, not plain mentions: the header comment
        # itself names the prohibition (".enabled / sharedMaterial
        # write, no SetActive"), so a substring check would trip on
        # the comment. What is forbidden is an actual write or call.
        if not re.search(r"\.enabled\s*=", probe_txt) and not re.search(r"\.sharedMaterials?\s*=", probe_txt) and not re.search(r"\.SetActive\s*\(", probe_txt):
            ok("probe never writes renderer.enabled / sharedMaterial(s) and never calls SetActive (no renderer or material writes)")
        else:
            fail("DoorProbe3.cs writes a renderer/material or calls SetActive -- forbidden for a read-only probe")
        if not re.search(r"m_open_timer\s*=(?!=)", probe_txt) and not re.search(r"m_close_timer\s*=(?!=)", probe_txt):
            ok("probe never assigns m_open_timer / m_close_timer (reflection reads only)")
        else:
            fail("DoorProbe3.cs assigns a timer field -- forbidden for a read-only probe")
        if "DoorProbe3.LogAllDoors(\"load\")" in src_txt and "DoorProbe3.Arm()" in src_txt:
            ok("DoorSkinFix Postfix arms the probe at load (DoorProbe3.LogAllDoors(load) + Arm(), next to DoorProbe/DoorProbe2)")
        else:
            fail("DoorSkinFix.cs must arm DoorProbe3 at load (LogAllDoors + Arm)")
        csproj_path = os.path.join(repo, "GameMod", "GameMod.csproj")
        csproj_txt = open(csproj_path, "r", encoding="utf-8-sig").read()
        if '<Compile Include="DoorProbe3.cs" />' in csproj_txt:
            ok("csproj includes DoorProbe3.cs (the probe compiles into the DLL)")
        else:
            fail("GameMod.csproj must include DoorProbe3.cs")
        # Byte-string check on the BUILT DLL: .NET string literals live
        # in the #US heap as UTF-16; type names live in #Strings as
        # ASCII. The probe tag + the logged field names must be present
        # in at least one encoding.
        built_bytes = open(built_dll, "rb").read()
        missing = []
        for s in ("[DoorProbe3]", "m_open_timer", "m_close_timer", "DoorProbe3Ticker", "OpenDoor", "ForceClose", "OnCollisionEnter"):
            if s.encode("ascii") not in built_bytes and s.encode("utf-16-le") not in built_bytes:
                missing.append(s)
        if not missing:
            ok("built DLL carries the probe tag + logged field names ([DoorProbe3], m_open_timer, m_close_timer, DoorProbe3Ticker, OpenDoor, ForceClose, OnCollisionEnter)")
        else:
            fail("built DLL missing probe strings: %s" % missing)

    print("\n=== OVERALL VERDICT: %s (%d passed, %d failed) ===" % ("PASS" if FAIL_COUNT == 0 else "FAIL", PASS_COUNT, FAIL_COUNT))
    return 0 if FAIL_COUNT == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
