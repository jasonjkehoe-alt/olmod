#!/usr/bin/env python
# verify_maybefire_fix.py -- one named verifier for the MaybeFire
# index fix job (Dec 5 2026). Holds every check for the job:
#   pre  phase: build output, fix code in the built DLL (markers +
#        shape: void Prefix, never swallows, no fire_pos write,
#        graft reset present), MaybeFire Prefix probe + Finalizer
#        probe + light probe still present, no-regression markers
#        (purple fix + fire zone), source/branch state,
#        MaybeFireProbe.cs + MaybeFireFinalizer.cs + LiveLightProbe.cs
#        untouched, repro harness passes (re-run), .sp/.zip
#        unchanged, live DLL still the probe build, game not running.
#   post phase: backup present with the pre-deploy hashes, deployed DLL
#        == built DLL (hash + size), .sp/.zip unchanged, fix +
#        Prefix probe + Finalizer + light + no-regression markers in
#        the DEPLOYED DLL, game not running.
# Read-only: never edits, builds, or deploys anything (the repro
# re-run only executes the standalone harness; it touches no game
# file).
# Usage: C:\Python314\python.exe tools\verify_maybefire_fix.py --phase pre|post
# Exit code 0 = all checks PASS; 1 = any FAIL.

import argparse
import hashlib
import os
import subprocess
import sys

OLMOD = r"C:\Users\admin\olmod"
GAMEMOD = os.path.join(OLMOD, "GameMod")
BUILT_DLL = os.path.join(GAMEMOD, "bin", "Release", "GameMod.dll")
LIVE_DLL = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
SP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.sp"
SP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.sp"
ZIP_STEAM = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_sp_level01.zip"
ZIP_PD = r"C:\ProgramData\Revival\Overload\d3_sp_level01.zip"
BACKUP = r"D:\covertd-prop-door-deploy-backup\maybefire-fix-2026-12-05"
REPRO_PROJ = r"D:\temp\maybefire_repro\MaybeFireRepro.csproj"

BASE_DLL_SHA256 = "3562238e003836117b73a5eddf6ca3c7504e39e9212cc2d59cbaa97db57c4d34"
LIVE_SP_SHA256 = "4ecd984689c5e87eeba65280582925722144b491c3c3b407e8ec351119c2ca84"
LIVE_ZIP_SHA256 = "11588df227f3c5a8eeca6c67d3a62e9dc98267349f3b5a034ed73e93f2c03045"

# .NET metadata: type/method names live in the #Strings heap (UTF-8);
# string literals live in the #US heap (UTF-16LE). Search both encodings.
FIX_MARKERS = [
    "[MAYBEFIRE FIX]", "MaybeFireIndexFix",
    "NormalizeIndex", "TryNormalizeFirePosIndex", "ResetFirePosIndex",
    "NormalizeBeforeFire", "WRAPPED type=",
    "fix loaded -- MaybeFire fire_pos_index wrapped",
]
PREFIX_PROBE_MARKERS = [
    "[MAYBEFIRE PROBE]", "MaybeFireProbePatch",
    "CheckThrower", "SPAWN matcen=",
]
FINALIZER_MARKERS = [
    "[MAYBEFIRE FINALIZER]", "MaybeFireFinalizerPatch",
    "MaybeFireFinalizer", "CheckThrow", "THROW exc=",
]
LIGHT_PROBE_MARKERS = [
    "[LIVE LIGHT AUDIT]", "LiveLightProbePatch",
    "DumpAudit", "TeleportToExitTube",
]
NO_REGRESSION_MARKERS = [
    "HideDoorLights", "ClearRegistry",      # purple fix (DoorSkinFix)
    "ComputeZone", "IsInZone",             # fire zone (FireDamage)
]

results = []


def check(name, ok, detail=""):
    results.append((name, bool(ok), detail))
    print(("PASS " if ok else "FAIL ") + name + ((" -- " + detail) if detail else ""))


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def file_bytes(path):
    with open(path, "rb") as f:
        return f.read()


def marker_present(data, marker):
    return (marker.encode("utf-8") in data) or (marker.encode("utf-16-le") in data)


def git(args):
    p = subprocess.run(["git"] + args, cwd=OLMOD, capture_output=True, text=True)
    return p.stdout.strip(), p.stderr.strip(), p.returncode


def game_running():
    p = subprocess.run(["tasklist", "/FI", "IMAGENAME eq Overload.exe"],
                       capture_output=True, text=True)
    return "Overload.exe" in p.stdout


def repro_passes():
    try:
        p = subprocess.run(["dotnet", "run", "--project", REPRO_PROJ,
                            "-c", "Release", "--nologo"],
                           capture_output=True, text=True, timeout=180)
        return p.returncode == 0 and "REPRO PASS" in p.stdout, p.stdout.strip().splitlines()[-1] if p.stdout.strip() else ""
    except Exception as ex:
        return False, str(ex)


def phase_pre(built_sha):
    # P1: built DLL exists, changed vs the probe base.
    ok = os.path.isfile(BUILT_DLL)
    size = os.path.getsize(BUILT_DLL) if ok else 0
    check("P1 built DLL exists and differs from probe base",
          ok and built_sha != BASE_DLL_SHA256,
          "size=%d sha256=%s" % (size, built_sha) if ok else "missing")
    # P2: fix markers in the built DLL.
    data = file_bytes(BUILT_DLL) if ok else b""
    missing = [m for m in FIX_MARKERS if not marker_present(data, m)]
    check("P2 fix code in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FIX_MARKERS))
    # P2b: MaybeFire Prefix probe still present in the built DLL.
    missing = [m for m in PREFIX_PROBE_MARKERS if not marker_present(data, m)]
    check("P2b MaybeFire Prefix probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    # P2c: MaybeFire Finalizer probe still present in the built DLL.
    missing = [m for m in FINALIZER_MARKERS if not marker_present(data, m)]
    check("P2c MaybeFire Finalizer probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    # P2d: light probe still present in the built DLL.
    missing = [m for m in LIGHT_PROBE_MARKERS if not marker_present(data, m)]
    check("P2d light probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    # P3: no-regression markers in the built DLL.
    missing = [m for m in NO_REGRESSION_MARKERS if not marker_present(data, m)]
    check("P3 purple fix + fire zone still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NO_REGRESSION_MARKERS))
    # P4: source + branch state.
    src = os.path.join(GAMEMOD, "MaybeFireIndexFix.cs")
    csproj = os.path.join(GAMEMOD, "GameMod.csproj")
    src_ok = os.path.isfile(src)
    inc_ok = False
    try:
        with open(csproj, "r", encoding="utf-8-sig") as f:
            inc_ok = '<Compile Include="MaybeFireIndexFix.cs" />' in f.read()
    except Exception:
        inc_ok = False
    branch, _, _ = git(["branch", "--show-current"])
    head, _, _ = git(["log", "--oneline", "-1"])
    # HEAD must descend from the base commit 1e11ee4 (the Finalizer
    # probe) -- i.e. the fix commit sits on top of it. Checked by
    # ancestry, not by an exact hash, so amending the fix commit
    # (e.g. a message fix) does not invalidate the check.
    _, _, anc_rc = git(["merge-base", "--is-ancestor", "1e11ee4", "HEAD"])
    check("P4 source present + csproj include + branch live-light-probe + HEAD descends from 1e11ee4",
          src_ok and inc_ok and branch == "live-light-probe" and anc_rc == 0,
          "src=%s include=%s branch=%s head=%s ancestor_rc=%d" % (src_ok, inc_ok, branch, head, anc_rc))
    # P4b: fix shape -- void Prefix on MaybeFire (original always
    # runs), no bool return / no __result suppression, no blanket
    # try/catch around MaybeFire (the Prefix only guards its own
    # normalise, fail-open), no fire_pos write (only the private
    # index is written), graft reset call present.
    # The "no return" check is scoped to the Prefix method body
    # (brace-matched): the helper methods legitimately return bool,
    # so a whole-file "return false" check would be wrong.
    def prefix_body(text):
        sig = "static void Prefix(Robot __instance)"
        i = text.find(sig)
        if i < 0:
            return None
        j = text.find("{", i)
        if j < 0:
            return None
        depth = 0
        k = j
        while k < len(text):
            if text[k] == "{":
                depth += 1
            elif text[k] == "}":
                depth -= 1
                if depth == 0:
                    return text[j:k + 1]
            k += 1
        return None
    shape_ok = False
    graft_ok = False
    try:
        with open(src, "r", encoding="utf-8-sig") as f:
            text = f.read()
        body = prefix_body(text)
        shape_ok = (body is not None
                    and "return" not in body
                    and "bool Prefix" not in text
                    and "__result" not in text
                    and "fire_pos =" not in text
                    and "NormalizeIndex" in text
                    and "index % length" in text)
    except Exception:
        shape_ok = False
    try:
        with open(os.path.join(GAMEMOD, "MatcenD3BotFix.cs"), "r", encoding="utf-8-sig") as f:
            graft_ok = "MaybeFireIndexFix.ResetFirePosIndex(robot);" in f.read()
    except Exception:
        graft_ok = False
    check("P4b fix shape (void Prefix, never swallows, no fire_pos write, wrap is index %= Length)", shape_ok)
    check("P4c graft resets fire_pos_index to 0 after replacing fire_pos", graft_ok)
    # P4d/P4e/P4f: the three earlier probe files unmodified.
    st, _, _ = git(["status", "--short", "GameMod/MaybeFireProbe.cs"])
    check("P4d MaybeFireProbe.cs untouched", st == "", "status=[%s]" % st)
    st, _, _ = git(["status", "--short", "GameMod/MaybeFireFinalizer.cs"])
    check("P4e MaybeFireFinalizer.cs untouched", st == "", "status=[%s]" % st)
    st, _, _ = git(["status", "--short", "GameMod/LiveLightProbe.cs"])
    check("P4f LiveLightProbe.cs untouched", st == "", "status=[%s]" % st)
    # P4g: repro harness passes (re-run: throws before, does not
    # throw after, pair fires, all cases).
    rp, last = repro_passes()
    check("P4g repro harness passes (throws before, no throw after, pair fires)", rp, last)
    # P5: .sp/.zip unchanged at both locations.
    try:
        sp_ok = sha256(SP_STEAM) == LIVE_SP_SHA256 and sha256(SP_PD) == LIVE_SP_SHA256
    except Exception:
        sp_ok = False
    try:
        zip_ok = sha256(ZIP_STEAM) == LIVE_ZIP_SHA256 and sha256(ZIP_PD) == LIVE_ZIP_SHA256
    except Exception:
        zip_ok = False
    check("P5 .sp unchanged at both locations", sp_ok)
    check("P5b .zip unchanged at both locations", zip_ok)
    # P6: live DLL still the probe build; game not running.
    try:
        live_ok = sha256(LIVE_DLL) == BASE_DLL_SHA256
    except Exception:
        live_ok = False
    check("P6 live DLL still probe build 3562238e", live_ok)
    check("P6b game not running", not game_running())


def phase_post(built_sha, built_size):
    # D1: backup present with the pre-deploy hashes.
    b_dll = os.path.join(BACKUP, "GameMod.dll")
    b_sp = os.path.join(BACKUP, "d3_sp_level01.sp")
    b_zip = os.path.join(BACKUP, "d3_sp_level01.zip")
    try:
        dll_ok = sha256(b_dll) == BASE_DLL_SHA256
    except Exception:
        dll_ok = False
    try:
        sp_ok = sha256(b_sp) == LIVE_SP_SHA256
    except Exception:
        sp_ok = False
    try:
        zip_ok = sha256(b_zip) == LIVE_ZIP_SHA256
    except Exception:
        zip_ok = False
    check("D1 backup DLL is probe build 3562238e", dll_ok)
    check("D1b backup .sp matches live", sp_ok)
    check("D1c backup .zip matches live", zip_ok)
    # D2: deployed DLL == built DLL (hash + size).
    try:
        dep_sha = sha256(LIVE_DLL)
        dep_size = os.path.getsize(LIVE_DLL)
    except Exception:
        dep_sha, dep_size = "", 0
    check("D2 deployed DLL == built DLL", dep_sha == built_sha and dep_size == built_size,
          "deployed=%s size=%d built=%s size=%d" % (dep_sha, dep_size, built_sha, built_size))
    # D3: .sp/.zip unchanged at both locations.
    try:
        sp_ok = sha256(SP_STEAM) == LIVE_SP_SHA256 and sha256(SP_PD) == LIVE_SP_SHA256
    except Exception:
        sp_ok = False
    try:
        zip_ok = sha256(ZIP_STEAM) == LIVE_ZIP_SHA256 and sha256(ZIP_PD) == LIVE_ZIP_SHA256
    except Exception:
        zip_ok = False
    check("D3 .sp unchanged at both locations", sp_ok)
    check("D3b .zip unchanged at both locations", zip_ok)
    # D4: fix + Prefix probe + Finalizer + light + no-regression
    # markers in the DEPLOYED DLL.
    try:
        data = file_bytes(LIVE_DLL)
    except Exception:
        data = b""
    missing = [m for m in FIX_MARKERS if not marker_present(data, m)]
    check("D4 fix code in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FIX_MARKERS))
    missing = [m for m in PREFIX_PROBE_MARKERS if not marker_present(data, m)]
    check("D4b MaybeFire Prefix probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    missing = [m for m in FINALIZER_MARKERS if not marker_present(data, m)]
    check("D4c MaybeFire Finalizer probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    missing = [m for m in LIGHT_PROBE_MARKERS if not marker_present(data, m)]
    check("D4d light probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    missing = [m for m in NO_REGRESSION_MARKERS if not marker_present(data, m)]
    check("D4e purple fix + fire zone in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NO_REGRESSION_MARKERS))
    # D5: game not running (checked at deploy time; re-confirm now).
    check("D5 game not running", not game_running())


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--phase", choices=["pre", "post"], required=True)
    args = ap.parse_args()
    built_sha = ""
    built_size = 0
    if os.path.isfile(BUILT_DLL):
        built_sha = sha256(BUILT_DLL)
        built_size = os.path.getsize(BUILT_DLL)
    print("verify_maybefire_fix.py phase=%s built=%s size=%d" % (args.phase, built_sha, built_size))
    if args.phase == "pre":
        phase_pre(built_sha)
    else:
        phase_post(built_sha, built_size)
    fails = [r for r in results if not r[1]]
    print("RESULT: %d PASS, %d FAIL" % (len(results) - len(fails), len(fails)))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
