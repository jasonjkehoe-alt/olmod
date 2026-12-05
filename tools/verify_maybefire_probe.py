#!/usr/bin/env python
# verify_maybefire_probe.py -- one named verifier for the MaybeFire
# logging probe job (Dec 5 2026). Holds every check for the job:
#   pre  phase: build output, MaybeFire probe code in the built DLL,
#        light probe still present, no-regression markers (purple fix
#        + fire zone), source/branch state, logging-only source shape
#        (void Prefix, no return false), LiveLightProbe.cs untouched,
#        .sp/.zip unchanged, live DLL still the light-probe build,
#        game not running.
#   post phase: backup present with the pre-deploy hashes, deployed DLL
#        == built DLL (hash + size), .sp/.zip unchanged, MaybeFire +
#        light + no-regression markers in the DEPLOYED DLL, game not
#        running.
# Read-only: never edits, builds, or deploys anything.
# Usage: C:\Python314\python.exe tools\verify_maybefire_probe.py --phase pre|post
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
BACKUP = r"D:\covertd-prop-door-deploy-backup\maybefire-probe-2026-12-05"

BASE_DLL_SHA256 = "b06a443fdc897047acd89e1dda8bee295d0189b93cbd9ee5481663b8c5bd799f"
LIVE_SP_SHA256 = "4ecd984689c5e87eeba65280582925722144b491c3c3b407e8ec351119c2ca84"
LIVE_ZIP_SHA256 = "11588df227f3c5a8eeca6c67d3a62e9dc98267349f3b5a034ed73e93f2c03045"

# .NET metadata: type/method names live in the #Strings heap (UTF-8);
# string literals live in the #US heap (UTF-16LE). Search both encodings.
MAYBEFIRE_MARKERS = [
    "[MAYBEFIRE PROBE]", "EMPTY fire_pos len=",
    "probe loaded -- logging robots with empty fire_pos",
    "MaybeFireProbePatch", "MaybeFirePatch",
    "CheckThrower", "CheckSpawn", "SPAWN matcen=",
    "fire_pos_index",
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
    # P1: built DLL exists, changed vs the light-probe base.
    ok = os.path.isfile(BUILT_DLL)
    size = os.path.getsize(BUILT_DLL) if ok else 0
    check("P1 built DLL exists and differs from base",
          ok and built_sha != BASE_DLL_SHA256,
          "size=%d sha256=%s" % (size, built_sha) if ok else "missing")
    # P2: MaybeFire probe markers in the built DLL.
    data = file_bytes(BUILT_DLL) if ok else b""
    missing = [m for m in MAYBEFIRE_MARKERS if not marker_present(data, m)]
    check("P2 MaybeFire probe code in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(MAYBEFIRE_MARKERS))
    # P2b: light probe still present in the built DLL.
    missing = [m for m in LIGHT_PROBE_MARKERS if not marker_present(data, m)]
    check("P2b light probe still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    # P3: no-regression markers in the built DLL.
    missing = [m for m in NO_REGRESSION_MARKERS if not marker_present(data, m)]
    check("P3 purple fix + fire zone still in built DLL", ok and not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(NO_REGRESSION_MARKERS))
    # P4: source + branch state.
    src = os.path.join(GAMEMOD, "MaybeFireProbe.cs")
    csproj = os.path.join(GAMEMOD, "GameMod.csproj")
    src_ok = os.path.isfile(src)
    inc_ok = False
    try:
        with open(csproj, "r", encoding="utf-8-sig") as f:
            inc_ok = '<Compile Include="MaybeFireProbe.cs" />' in f.read()
    except Exception:
        inc_ok = False
    branch, _, _ = git(["branch", "--show-current"])
    head, _, _ = git(["log", "--oneline", "-1"])
    check("P4 source present + csproj include + branch live-light-probe + HEAD 2549a68",
          src_ok and inc_ok and branch == "live-light-probe" and head.startswith("2549a68"),
          "src=%s include=%s branch=%s head=%s" % (src_ok, inc_ok, branch, head))
    # P4b: logging-only source shape -- void Prefix (original always
    # runs), no bool Prefix, no 'return false' anywhere in the file.
    shape_ok = False
    try:
        with open(src, "r", encoding="utf-8-sig") as f:
            text = f.read()
        shape_ok = ("static void Prefix(Robot __instance)" in text
                    and "static bool Prefix" not in text
                    and "return false" not in text
                    and "fire_pos =" not in text)
    except Exception:
        shape_ok = False
    check("P4b probe is logging-only (void Prefix, no return false, no fire_pos write)", shape_ok)
    # P4c: LiveLightProbe.cs unmodified (no diff, no staged change).
    st, _, _ = git(["status", "--short", "GameMod/LiveLightProbe.cs"])
    check("P4c LiveLightProbe.cs untouched", st == "", "status=[%s]" % st)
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
    # P6: live DLL still the light-probe build; game not running.
    try:
        live_ok = sha256(LIVE_DLL) == BASE_DLL_SHA256
    except Exception:
        live_ok = False
    check("P6 live DLL still light-probe build b06a443f", live_ok)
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
    check("D1 backup DLL is light-probe build", dll_ok)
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
    # D4: probe + no-regression markers in the DEPLOYED DLL.
    try:
        data = file_bytes(LIVE_DLL)
    except Exception:
        data = b""
    missing = [m for m in MAYBEFIRE_MARKERS if not marker_present(data, m)]
    check("D4 MaybeFire probe code in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(MAYBEFIRE_MARKERS))
    missing = [m for m in LIGHT_PROBE_MARKERS if not marker_present(data, m)]
    check("D4b light probe in deployed DLL", not missing,
          "missing=%s" % missing if missing else "all %d markers present" % len(LIGHT_PROBE_MARKERS))
    missing = [m for m in NO_REGRESSION_MARKERS if not marker_present(data, m)]
    check("D4c purple fix + fire zone in deployed DLL", not missing,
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
    print("verify_maybefire_probe.py phase=%s built=%s size=%d" % (args.phase, built_sha, built_size))
    if args.phase == "pre":
        phase_pre(built_sha)
    else:
        phase_post(built_sha, built_size)
    fails = [r for r in results if not r[1]]
    print("RESULT: %d PASS, %d FAIL" % (len(results) - len(fails), len(fails)))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
