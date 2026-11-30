#!/usr/bin/env python3
"""verify_combined_probe.py -- verify the combined-probe staged DLL.

Checks, all against the staged GameMod.dll (default
C:\\Users\\admin\\staging\\combined-probe\\GameMod.dll):
  1. The DLL exists; record size + MD5, and confirm it is byte-identical
     to the worktree build output.
  2. The probe log literals are present in the DLL. .NET user-string
     literals are stored UTF-16LE in the #US heap (method/type names are
     UTF-8), so the search uses the right encoding per kind -- see the
     Nov 29 AGENTS.md lesson: a plain ASCII byte search misses UTF-16LE
     literals.
  3. Regression: the trapdoor + earlier lineage is still in the DLL
     (TrapdoorMotion / ConsoleMotion / DataClawMotion / Room79PokeFix).
  4. The .csproj includes CombinedProbe.cs.
  5. The report documents the exact log line formats.

Usage:
  python tools\\verify_combined_probe.py [--dll PATH] [--keep]
Exit code 0 only when every check passes.
"""

import hashlib
import os
import sys

WORKTREE = r"D:\combined-probe-wt"
STAGED_DLL = r"C:\Users\admin\staging\combined-probe\GameMod.dll"
BUILD_DLL = os.path.join(WORKTREE, r"GameMod\bin\Release\GameMod.dll")
CSPROJ = os.path.join(WORKTREE, r"GameMod\GameMod.csproj")
REPORT = os.path.join(WORKTREE, r"docs\reports\combined-probe-2026-11-29.md")

# Log literals (must appear as .NET user strings -> UTF-16LE).
UTF16_LITERALS = [
    "[KEY PROBE]",
    "[POS LOG]",
    " OnTriggerEnter: collider=",
    " OnTriggerEnter result: unlock_after=",
    " level loaded: scene=",
    " proximity: dist=",
    " key gone (picked up or destroyed) at t=",
    " started: interval=1.0s scene=",
    " inside_trigger_volume=",
    " reachable=",
    " seg_fresh=",
    " trigger_radius=",
    " seg_stored=",
    " light_intensity=",
    " dist_from_expected=",
    " special_goal=",
    " submode=",
]

# Type / method names (metadata, UTF-8).
UTF8_NAMES = [
    "CombinedProbeManager",
    "CombinedProbeBehaviour",
    "Item_OnTriggerEnter_CombinedProbe",
    "GameplayManager_StartLevel_CombinedProbe",
]

# Regression: earlier lineage still present in the DLL (UTF-16LE log
# literals and UTF-8 type names).
REGRESSION_UTF16 = ["[Trapdoor]", "[ConsoleMotion]", "[DataClawMotion]", "[Room79Poke]"]
REGRESSION_UTF8 = ["TrapdoorMotion", "ConsoleMotion", "DataClawMotion", "Room79PokeFix"]

# Format documentation the report must contain (exact log-line prefixes).
REPORT_FORMATS = [
    "[KEY PROBE] level loaded:",
    "[KEY PROBE] OnTriggerEnter:",
    "[KEY PROBE] OnTriggerEnter result:",
    "[KEY PROBE] proximity:",
    "[KEY PROBE] key gone",
    "[POS LOG] started:",
    "[POS LOG] t=",
]


def md5_of(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main():
    dll = STAGED_DLL
    args = sys.argv[1:]
    if "--dll" in args:
        dll = args[args.index("--dll") + 1]

    passed = 0
    failed = 0

    def check(name, ok, detail=""):
        nonlocal passed, failed
        if ok:
            passed += 1
            print("PASS  %s %s" % (name, detail))
        else:
            failed += 1
            print("FAIL  %s %s" % (name, detail))

    # 1. DLL exists + hash + byte-identical to build output.
    if not os.path.isfile(dll):
        check("staged DLL exists", False, dll)
        print("RESULT: %d passed, %d failed" % (passed, failed))
        return 1
    staged_md5 = md5_of(dll)
    size = os.path.getsize(dll)
    check("staged DLL exists", True, "%s (%d B, MD5 %s)" % (dll, size, staged_md5))
    if os.path.isfile(BUILD_DLL):
        build_md5 = md5_of(BUILD_DLL)
        check("staged DLL == build output", staged_md5 == build_md5,
              "build MD5 %s" % build_md5)
    else:
        check("build output exists", False, BUILD_DLL)

    with open(dll, "rb") as f:
        data = f.read()

    def u16(s):
        return s.encode("utf-16-le")

    def u8(s):
        return s.encode("utf-8")

    # 2. Probe log literals (UTF-16LE).
    for lit in UTF16_LITERALS:
        check("UTF-16LE literal %r" % lit, u16(lit) in data)
    # 3. Type / method names (UTF-8).
    for name in UTF8_NAMES:
        check("UTF-8 name %r" % name, u8(name) in data)
    # 4. Regression: earlier lineage still present.
    for lit in REGRESSION_UTF16:
        check("regression UTF-16LE %r" % lit, u16(lit) in data)
    for name in REGRESSION_UTF8:
        check("regression UTF-8 %r" % name, u8(name) in data)

    # 5. .csproj includes the new file.
    if os.path.isfile(CSPROJ):
        csproj = open(CSPROJ, encoding="utf-8").read()
        check("csproj includes CombinedProbe.cs",
              '<Compile Include="CombinedProbe.cs" />' in csproj)
    else:
        check("csproj exists", False, CSPROJ)

    # 6. Report documents the formats.
    if os.path.isfile(REPORT):
        report = open(REPORT, encoding="utf-8").read()
        for fmt in REPORT_FORMATS:
            check("report documents %r" % fmt, fmt in report)
        check("report states staged MD5", staged_md5 in report)
    else:
        check("report exists", False, REPORT)

    print("RESULT: %d passed, %d failed" % (passed, failed))
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
