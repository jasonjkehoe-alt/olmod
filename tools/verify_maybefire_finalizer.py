#!/usr/bin/env python
# verify_maybefire_finalizer.py -- one named verifier for the MaybeFire
# Finalizer probe job (Dec 5 2026). Holds every check for the job:
#   pre  phase: build output, Finalizer code in the built DLL,
#        MaybeFire Prefix probe + light probe still present,
#        no-regression markers (purple fix + fire zone), source/branch
#        state, Finalizer does not suppress the exception (void
#        Finalizer, __exception passed by value, never assigned null),
#        MaybeFireProbe.cs + LiveLightProbe.cs untouched, .sp/.zip
#        unchanged, live DLL still the MaybeFire-probe build, game not
#        running.
#   post phase: backup present with the pre-deploy hashes, deployed DLL
#        == built DLL (hash + size), .sp/.zip unchanged, Finalizer +
#        Prefix probe + light + no-regression markers in the DEPLOYED
#        DLL, game not running.
# Read-only: never edits, builds, or deploys anything.
# Usage: C:\Python314\python.exe tools\verify_maybefire_finalizer.py --phase pre|post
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
BACKUP = r"D:\covertd-prop-door-deploy-backup\maybefire-finalizer-2026-12-05"

BASE_DLL_SHA256 = "ef2796a7fe2342d223d450238da600568b8d3cf8dab8386e2b43773a87777d34"
LIVE_SP_SHA256 = "4ecd984689c5e87eeba65280582925722144b491c3c3b407e8ec351119c2ca84"
LIVE_ZIP_SHA256 = "11588df227f3c5a8eeca6c67d3a62e9dc98267349f3b5a034ed73e93f2c03045"

# .NET metadata: type/method names live in the #Strings heap (UTF-8);
# string literals live in the #US heap (UTF-16LE). Search both encodings.
FINALIZER_MARKERS = [
    "[MAYBEFIRE FINALIZER]", "MaybeFireFinalizerPatch",
    "MaybeFireFinalizer", "CheckThrow", "THROW exc=",
    "probe loaded -- logging robot state at the moment MaybeFire throws",
    "finalizer failed (fail open)",
]
PREFIX_PROBE_MARKERS = [
    "[MAYBEFIRE PROBE]", "MaybeFireProbePatch",
    "CheckThrower", "SPAWN matcen=",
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


def phase_pre(built_sha):
    # P1: built DLL exists, changed vs the MaybeFire-probe base.
    ok = os.path.isfile(BUILT_DLL)
    size = os.path.getsize(BUILT_DLL) if ok else 0
    check("P1 built DLL exists and differs from base",
          ok and built_sha != BASE_DLL_SHA256,
          "size=%d sha256=%s" % (size, built_sha) if ok else "missing")
    # P2: Finalizer probe markers in the built DLL.
    data = file_bytes(BUILT_DLL) if ok else b""
    missing = [m for m in FINALIZER_MARKERS if not marker_present(data, m)]
    check("P2 Finalizer probe code in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    # P2b: MaybeFire Prefix probe still present in the built DLL.
    missing = [m for m in PREFIX_PROBE_MARKERS if not marker_present(data, m)]
    check("P2b MaybeFire Prefix probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    # P2c: light probe still present in the built DLL.
    missing = [m for m in LIGHT_PROBE_MARKERS if not marker_present(data, m)]
    check("P2c light probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    # P3: no-regression markers in the built DLL.
    missing = [m for m in NO_REGRESSION_MARKERS if not marker_present(data, m)]
    check("P3 purple fix + fire zone still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NO_REGRESSION_MARKERS))
    # P4: source + branch state.
    src = os.path.join(GAMEMOD, "MaybeFireFinalizer.cs")
    csproj = os.path.join(GAMEMOD, "GameMod.csproj")
    src_ok = os.path.isfile(src)
    inc_ok = False
    try:
        with open(csproj, "r", encoding="utf-8-sig") as f:
            inc_ok = '<Compile Include="MaybeFireFinalizer.cs" />' in f.read()
    except Exception:
        inc_ok = False
    branch, _, _ = git(["branch", "--show-current"])
    head, _, _ = git(["log", "--oneline", "-1"])
    check("P4 source present + csproj include + branch live-light-probe + HEAD c3ee2b3",
          src_ok and inc_ok and branch == "live-light-probe" and head.startswith("c3ee2b3"),
          "src=%s include=%s branch=%s head=%s" % (src_ok, inc_ok, branch, head))
    # P4b: Finalizer does not suppress the exception -- void Finalizer,
    # __exception by value (no ref), never assigned null, never
    # returned; only logs when it threw (ex == null guard); no
    # fire_pos write.
    shape_ok = False
    try:
        with open(src, "r", encoding="utf-8-sig") as f:
            text = f.read()
        shape_ok = ("static void Finalizer(Robot __instance, Exception __exception)" in text
                    and "ref Exception __exception" not in text
                    and "__exception = null" not in text
                    and "static Exception Finalizer" not in text
                    and "return __exception" not in text
                    and "fire_pos =" not in text)
    except Exception:
        shape_ok = False
    check("P4b Finalizer never swallows (void, by-value __exception, never null, no fire_pos write)", shape_ok)
    # P4c/P4d: the two earlier probe files unmodified.
    st, _, _ = git(["status", "--short", "GameMod/MaybeFireProbe.cs"])
    check("P4c MaybeFireProbe.cs untouched", st == "", "status=[%s]" % st)
    st, _, _ = git(["status", "--short", "GameMod/LiveLightProbe.cs"])
    check("P4d LiveLightProbe.cs untouched", st == "", "status=[%s]" % st)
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
    # P6: live DLL still the MaybeFire-probe build; game not running.
    try:
        live_ok = sha256(LIVE_DLL) == BASE_DLL_SHA256
    except Exception:
        live_ok = False
    check("P6 live DLL still MaybeFire-probe build ef2796a7", live_ok)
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
    check("D1 backup DLL is MaybeFire-probe build", dll_ok)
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
    # D4: Finalizer + Prefix probe + light + no-regression markers in
    # the DEPLOYED DLL.
    try:
        data = file_bytes(LIVE_DLL)
    except Exception:
        data = b""
    missing = [m for m in FINALIZER_MARKERS if not marker_present(data, m)]
    check("D4 Finalizer probe code in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(FINALIZER_MARKERS))
    missing = [m for m in PREFIX_PROBE_MARKERS if not marker_present(data, m)]
    check("D4b MaybeFire Prefix probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(PREFIX_PROBE_MARKERS))
    missing = [m for m in LIGHT_PROBE_MARKERS if not marker_present(data, m)]
    check("D4c light probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    missing = [m for m in NO_REGRESSION_MARKERS if not marker_present(data, m)]
    check("D4d purple fix + fire zone in deployed DLL", not missing,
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
    print("verify_maybefire_finalizer.py phase=%s built=%s size=%d" % (args.phase, built_sha, built_size))
    if args.phase == "pre":
        phase_pre(built_sha)
    else:
        phase_post(built_sha, built_size)
    fails = [r for r in results if not r[1]]
    print("RESULT: %d PASS, %d FAIL" % (len(results) - len(fails), len(fails)))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
