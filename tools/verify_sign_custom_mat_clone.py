#!/usr/bin/env python3
"""Independent verifier for the dataplogo / custom-material clone-on-write DLL fix (Nov 30, 2026).

Verifies GameMod/CustomMaterialCloneFix.cs in OLMod worktree D:\\sign-custom-mat-clone-wt
(branch sign-custom-mat-clone, local-only, staged ONLY -- DO NOT DEPLOY).

Sections:
  1. Build: standalone MSBuild Restore + Rebuild (Release), 0 errors, allowed warnings only.
  2. Git & Source Scope: ancestor == 1d3d239 (live DLL 6a5427e1), branch has NO upstream,
     remote origin unchanged (main b310179 only), only allowed files modified,
     [SignShader] probe & TextureMotionManager & BlackSteamDouble untouched.
  3. Staging & Live-Untouched Parity: built DLL == staged DLL (MD5 + SHA-256),
     live DLL == 6a5427e1, live L1.sp == 5884ce64 (both ProgramData & Steam DLC),
     live L1.zip == 86599664 (both locations, in-zip .sp == 5884ce64).
  4. C# Reflection + Runtime Harness on REAL built AND staged GameMod.dll vs REAL
     Assembly-CSharp.dll: verifies all 3 Harmony patch targets/fields/params resolve
     on real Assembly-CSharp.dll, reproduces unfixed bug (negative control), and proves
     fixed behavior on all 6 hijacked L1 materials + duplicate transparent1 + working
     controls (datalogon, unmodified stock Overload map, stock prefab, $INTERNAL$:, Cmd 18).
  5. Independent Ground-Truth Audit on live Overload_Data (sharedassets0.assets +
     globalgamemanagers) and live L1.sp (5884ce64): proves exact PPtr identity,
     stock matcen_wall_01a _EmissionColor * 10f == (2.98, 0.35, 4.00, 10.00),
     54/54 Cmd-11 materials have Cmd 29 _MainTex as their very first mutator command
     before any Cmd 10 renderer assignment, and exact 3 overbrighten + 3 security hits.
  6. Regression check: runs existing SignShader probe harness against the NEW staged DLL.

Exit codes: 0 = PASS, 1 = FAIL.
"""
import hashlib
import os
import re
import shutil
import struct
import subprocess
import sys
import zipfile

BASELINE = "1d3d239"
BRANCH = "sign-custom-mat-clone"
LIVE_DLL_MD5 = "6a5427e1f1446ed39bf8f9bcb7d8422e"
LIVE_L1_SP_MD5 = "5884ce649e5a28706068d706c31b577e"
LIVE_L1_ZIP_MD5 = "86599664d74d57d58abd74da3c5f4720"
REMOTE_MAIN_SHA = "b310179"

OVERLOAD_DIR = r"C:\Program Files (x86)\Steam\steamapps\common\Overload"
OVERLOAD_DATA = os.path.join(OVERLOAD_DIR, "Overload_Data")
MANAGED_DIR = os.path.join(OVERLOAD_DATA, "Managed")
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

STAGING_DIR = r"C:\Users\admin\staging\sign-custom-mat-clone"
STAGED_DLL = os.path.join(STAGING_DIR, "GameMod.dll")
ALLOWED_DIFF = {
    "GameMod/CustomMaterialCloneFix.cs",
    "GameMod/GameMod.csproj",
    "tools/verify_sign_custom_mat_clone.py",
    "tools/verify_sign_custom_mat_clone_harness.cs",
    "docs/reports/sign-antigravity-diagnosis-2026-11-30.md",
}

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
            fail(f"MSBuild Restore failed rc={r1.returncode}")

        r2 = run([MSBUILD, "GameMod.csproj", "/t:Rebuild", "/p:Configuration=Release",
                  "/p:OverloadDir=" + OVERLOAD_DIR, "/v:minimal"],
                 cwd=os.path.join(repo, "GameMod"))
        with open(os.path.join(STAGING_DIR, "build.log"), "w", encoding="utf-8") as f:
            f.write(r2.stdout)
        warns = sorted(set(re.findall(r"warning (CS\d+)", r2.stdout)))
        bad_warns = [w for w in warns if w not in ALLOWED_WARNINGS]
        if r2.returncode == 0 and ": error" not in r2.stdout and not bad_warns and os.path.isfile(built_dll):
            ok(f"MSBuild Rebuild rc=0, 0 errors, warnings={warns}")
        else:
            fail(f"MSBuild Rebuild failed rc={r2.returncode} bad_warns={bad_warns}")

    # Copy built DLL to staging ONLY (never touch live!)
    if os.path.isfile(built_dll):
        shutil.copy2(built_dll, STAGED_DLL)

    # ------------------------------------------------------------ §2 Git Scope
    print("\n== §2 Git & Source Scope (OLMod LOCAL ONLY) ==")
    r_br = run(["git", "-C", repo, "rev-parse", "--abbrev-ref", "HEAD"])
    br = r_br.stdout.strip()
    if br == BRANCH:
        ok(f"branch == {BRANCH}")
    else:
        fail(f"expected branch {BRANCH}, got {br}")

    r_anc = run(["git", "-C", repo, "merge-base", "--is-ancestor", BASELINE, "HEAD"])
    if r_anc.returncode == 0:
        ok(f"baseline {BASELINE} (live DLL 6a5427e1) is an ancestor")
    else:
        fail(f"baseline {BASELINE} is NOT an ancestor")

    r_up = run(["git", "-C", repo, "config", "--get", f"branch.{BRANCH}.remote"])
    if r_up.returncode != 0 or not r_up.stdout.strip():
        ok(f"branch {BRANCH} has NO upstream remote (LOCAL ONLY)")
    else:
        fail(f"branch {BRANCH} has unexpected upstream: {r_up.stdout.strip()}")

    r_diff = run(["git", "-C", repo, "diff", "--name-only", BASELINE])
    r_untr = run(["git", "-C", repo, "ls-files", "--others", "--exclude-standard"])
    changed = {x.strip() for x in (r_diff.stdout.splitlines() + r_untr.stdout.splitlines()) if x.strip()}
    unexpected = sorted(changed - ALLOWED_DIFF)
    if not unexpected:
        ok(f"changed/new files strictly within allowed scope ({len(changed)} file(s))")
    else:
        fail(f"unexpected files modified/added vs {BASELINE}: {unexpected}")

    src_path = os.path.join(repo, "GameMod", "CustomMaterialCloneFix.cs")
    src_txt = open(src_path, "r", encoding="utf-8-sig").read()
    if "clone.name = orig.name;" in src_txt and "catch (Exception ex)" in src_txt and "WeakReference" in src_txt:
        ok("source preserves clone.name = orig.name, fail-open catch blocks, WeakReference loader scope")
    else:
        fail("source missing required safety markers")

    # Verify ScreenProbe.cs NOT modified vs baseline
    r_spdiff = run(["git", "-C", repo, "diff", BASELINE, "--", "GameMod/ScreenProbe.cs",
                    "GameMod/TextureMotionManager.cs", "GameMod/BlackSteamDouble.cs"])
    if not r_spdiff.stdout.strip():
        ok("ScreenProbe.cs ([SignShader]), TextureMotionManager.cs, BlackSteamDouble.cs byte-unchanged vs live baseline")
    else:
        fail("existing probe/manager files were modified")

    # ---------------------------------------------- §3 Staging & Live Untouched
    print("\n== §3 Staging & Live-Untouched Parity ==")
    b_md5, b_sha = md5_file(built_dll), sha256_file(built_dll)
    s_md5, s_sha = md5_file(STAGED_DLL), sha256_file(STAGED_DLL)
    if b_md5 == s_md5 and b_sha == s_sha and s_md5 != LIVE_DLL_MD5:
        ok(f"built == staged DLL (MD5 {s_md5}, SHA-256 {s_sha}, {os.path.getsize(STAGED_DLL)} B), distinct from live")
    else:
        fail(f"built/staged mismatch or equals live: built={b_md5} staged={s_md5}")

    live_dll_md5 = md5_file(LIVE_DLL)
    if live_dll_md5 == LIVE_DLL_MD5:
        ok(f"live GameMod.dll UNTOUCHED (MD5 {live_dll_md5})")
    else:
        fail(f"live GameMod.dll changed! expected {LIVE_DLL_MD5}, got {live_dll_md5}")

    for p in LIVE_SP_PATHS:
        m = md5_file(p)
        if m == LIVE_L1_SP_MD5:
            ok(f"live .sp UNTOUCHED: {p} (MD5 {m})")
        else:
            fail(f"live .sp mismatch at {p}: {m}")

    for p in LIVE_ZIP_PATHS:
        m = md5_file(p)
        with zipfile.ZipFile(p, "r") as zf:
            in_md5 = hashlib.md5(zf.read("d3_sp_level01.sp")).hexdigest()
        if m == LIVE_L1_ZIP_MD5 and in_md5 == LIVE_L1_SP_MD5:
            ok(f"live .zip UNTOUCHED: {p} (MD5 {m}, in-zip .sp {in_md5})")
        else:
            fail(f"live .zip mismatch at {p}: zip={m} in_sp={in_md5}")

    # -------------------------------------------------- §4 C# Runtime Harness
    print("\n== §4 C# Reflection + Runtime Harness (REAL Built & Staged DLLs vs Assembly-CSharp.dll) ==")
    csc = find_csc()
    if not csc:
        fail("csc.exe not found")
    else:
        harness_src = os.path.join(repo, "tools", "verify_sign_custom_mat_clone_harness.cs")
        harness_exe = os.path.join(STAGING_DIR, "harness.exe")
        rc = run([csc, "/nologo", "/out:" + harness_exe, harness_src])
        if rc.returncode != 0:
            fail(f"harness compile failed: {rc.stdout}")
        else:
            ok("compiled C# harness with " + os.path.basename(csc))
            extra_dep_dir = os.path.join(OVERLOAD_DIR, "olmod-0.5.14")
            r_built = run([harness_exe, built_dll, MANAGED_DIR, extra_dep_dir])
            r_staged = run([harness_exe, STAGED_DLL, MANAGED_DIR, extra_dep_dir])
            with open(os.path.join(STAGING_DIR, "harness-output.log"), "w", encoding="utf-8") as f:
                f.write(r_staged.stdout)
            if r_built.returncode == 0 and r_staged.returncode == 0 and r_built.stdout == r_staged.stdout:
                m_sum = re.search(r"SUMMARY: pass=(\d+) fail=(\d+)", r_staged.stdout)
                ok(f"harness PASS on BOTH built and staged DLL (byte-identical output; {m_sum.group(0) if m_sum else '?'})")
            else:
                fail(f"harness FAILED: built_rc={r_built.returncode} staged_rc={r_staged.returncode}\n--- BUILT ---\n{r_built.stdout}\n--- STAGED ---\n{r_staged.stdout}")

    # ---------------------------- §5 Independent Overload_Data + Live .sp Audit
    print("\n== §5 Independent Ground-Truth Audit (Overload_Data + Live .sp 5884ce64) ==")
    import UnityPy
    sys.path.insert(0, r"D:\descent3-overload-converter\converters")
    from d3_sp import _sp_read_all_commands

    env = UnityPy.load(
        os.path.join(OVERLOAD_DATA, "sharedassets0.assets"),
        os.path.join(OVERLOAD_DATA, "resources.assets"),
        os.path.join(OVERLOAD_DATA, "globalgamemanagers"),
    )
    fmap = {os.path.basename(k).lower(): v for k, v in env.files.items()}
    sa0 = fmap["sharedassets0.assets"]
    ggm = fmap["globalgamemanagers"]

    # ResourceManager lookup for matcen_wall_01a
    rm_matcen_pptr = None
    for obj in ggm.objects.values():
        if obj.type.name == "ResourceManager":
            for path, pptr in obj.read_typetree()["m_Container"]:
                if path.lower() == "matcen_wall_01a/matcen_wall_01a":
                    fid = pptr["m_FileID"]
                    pid = pptr["m_PathID"]
                    fn = ggm.name.lower() if fid == 0 else os.path.basename(ggm.externals[fid - 1].path).lower()
                    rm_matcen_pptr = (fn, pid)

    # Parse GameManager (1135) m_overbrighten_materials and SecurityManager (1142) m_security_materials
    def parse_pptr_array(raw, offset):
        n = struct.unpack_from("<i", raw, offset)[0]
        offset += 4
        out = [struct.unpack_from("<iq", raw, offset + i * 12) for i in range(n)]
        return out, offset + n * 12

    def resolve_sa0(fid, pid):
        if pid == 0:
            return None
        fn = sa0.name.lower() if fid == 0 else os.path.basename(sa0.externals[fid - 1].path).lower()
        return (fn, pid)

    gm_raw = sa0.objects[1135].get_raw_data()
    pos = 28
    nlen = struct.unpack_from("<i", gm_raw, pos)[0]; pos += 4 + ((nlen + 3) & ~3)
    _, pos = parse_pptr_array(gm_raw, pos)  # ui_render_layer
    pos += 36  # 3 pptrs
    ob_pptrs, pos = parse_pptr_array(gm_raw, pos)
    _, pos = parse_pptr_array(gm_raw, pos)  # distortion
    pos += 12  # robot_super_shader
    sec_mgr_pptr = struct.unpack_from("<iq", gm_raw, pos)

    sm_raw = sa0.objects[1142].get_raw_data()
    pos2 = 28
    nlen2 = struct.unpack_from("<i", sm_raw, pos2)[0]; pos2 += 4 + ((nlen2 + 3) & ~3)
    _, pos2 = parse_pptr_array(sm_raw, pos2)  # m_all_doors
    sec_pptrs, pos2 = parse_pptr_array(sm_raw, pos2)

    ob_names = {}
    for idx, (fid, pid) in enumerate(ob_pptrs):
        r = resolve_sa0(fid, pid)
        if r:
            nm = fmap[r[0]].objects[r[1]].read_typetree()["m_Name"]
            ob_names[nm] = (idx, r)
    sec_names = {}
    for idx, (fid, pid) in enumerate(sec_pptrs):
        r = resolve_sa0(fid, pid)
        if r:
            nm = fmap[r[0]].objects[r[1]].read_typetree()["m_Name"]
            sec_names[nm] = (idx, r)

    # Verify matcen_wall_01a exact PPtr + stock color * 10 == (2.98, 0.35, 4.00, 10.00)
    mt_tree = sa0.objects[86].read_typetree()
    em = dict(mt_tree["m_SavedProperties"]["m_Colors"])["_EmissionColor"]
    em10 = (round(em["r"] * 10, 2), round(em["g"] * 10, 2), round(em["b"] * 10, 2), round(em["a"] * 10, 2))
    if sec_mgr_pptr == (0, 1142) and rm_matcen_pptr == ("sharedassets0.assets", 86) and ob_names.get("matcen_wall_01a") == (26, ("sharedassets0.assets", 86)) and em10 == (2.98, 0.35, 4.00, 10.00):
        ok(f"UnityPy ground truth: Resources.Load == m_overbrighten[26] == (sharedassets0.assets, 86), stock _EmissionColor*10 == {em10}")
    else:
        fail(f"UnityPy ground truth mismatch: rm={rm_matcen_pptr} ob={ob_names.get('matcen_wall_01a')} em10={em10}")

    # Verify live .sp 54/54 Cmd 11 ordering invariant and exact collisions
    _, _, _, cmds = _sp_read_all_commands(LIVE_SP_PATHS[0])
    mat_guids = {}
    first_mut = {}
    assign_before_mut = []
    last_mut_idx = {}
    for idx, (cid, raw, args) in enumerate(cmds):
        if cid == 11:
            mat_guids[args[0]] = args[2]
        elif cid in (19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32):
            mg = args[0]
            if mg in mat_guids:
                if mg not in first_mut:
                    first_mut[mg] = (cid, args[1])
                last_mut_idx[mg] = idx
        elif cid == 10 and args[1] in ("sharedMaterials", "sharedMaterial"):
            val = args[4]
            for mg in mat_guids:
                if mg in val and idx < last_mut_idx.get(mg, -1):
                    assign_before_mut.append((mat_guids[mg], idx))

    all_cmd29_first = all(v == (29, "_MainTex") for v in first_mut.values()) and len(first_mut) == len(mat_guids) == 54
    sp_ob = sorted(set(mat_guids.values()) & set(ob_names.keys()))
    sp_sec = sorted(set(mat_guids.values()) & set(sec_names.keys()))
    if all_cmd29_first and not assign_before_mut and sp_ob == ["matcen_wall_01a", "om_signs_01e", "om_signs_ambient_01a"] and sp_sec == ["om_signs_01a", "om_signs_01b", "om_signs_01c"]:
        ok(f"live .sp invariant: 54/54 Cmd-11 GUIDs run Cmd29(_MainTex) first before any Cmd10; collisions ob={sp_ob}, sec={sp_sec}")
    else:
        fail(f"live .sp invariant failed: all_cmd29_first={all_cmd29_first} assign_before={assign_before_mut} ob={sp_ob} sec={sp_sec}")

    # ---------------------------------------------- §6 Existing Probe Regression
    print("\n== §6 Regression: Existing SignShader Probe Harness on NEW Staged DLL ==")
    probe_harness_src = r"D:\sign-shader-probe-wt\tools\verify_sign_shader_probe_harness.cs"
    if os.path.isfile(probe_harness_src) and csc:
        probe_exe = os.path.join(STAGING_DIR, "probe_regression_harness.exe")
        cases_file = os.path.join(STAGING_DIR, "probe_regression_cases.txt")
        with open(cases_file, "w", encoding="utf-8") as f:
            f.write("K|_EMISSION|_EMISSION\n")
            f.write("K|_EMISSION,_METALLICGLOSSMAP,_NORMALMAP|_EMISSION,_METALLICGLOSSMAP,_NORMALMAP\n")
            f.write("G|1.0|1.0|(1.000,1.000)\n")
            f.write("M|matcen_wall_01a|dataplogo|True\n")
            f.write("M|cc_floor_01b|datalogon|True\n")
            f.write("M|alien_ceiling_01a|rr plain3|False\n")
        rc_p = run([csc, "/nologo", "/out:" + probe_exe, probe_harness_src])
        if rc_p.returncode == 0:
            rp = run([probe_exe, STAGED_DLL, cases_file])
            if rp.returncode == 0 and "HOOK patchType=found postfix=found" in rp.stdout and "MATCH matcen_wall_01a|dataplogo => True" in rp.stdout:
                ok("SignShader probe harness PASS on NEW staged DLL (probe intact)")
            else:
                fail(f"SignShader probe harness FAILED on NEW staged DLL: {rp.stdout}")
        else:
            fail(f"SignShader probe harness compile failed: {rc_p.stdout}")
    else:
        fail("SignShader probe harness source not found for regression check")

    print(f"\n=== OVERALL VERDICT: {'PASS' if FAIL_COUNT == 0 else 'FAIL'} ({PASS_COUNT} passed, {FAIL_COUNT} failed) ===")
    return 0 if FAIL_COUNT == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
