#!/usr/bin/env python3
"""Verifier: GlassGuard (Dec 16, 2026 L1 bottom-glass regression).

Checks, independent of the fix's own claims:
 1. GlassGuard.cs exists, is in GameMod.csproj, binds sidecar
    glass[] panes (mine 39/40), re-asserts renderer/collider/
    vulnerable state, blocks non-player energy damage, logs
    bind state + blocked hits + breaks.
 2. D3Sidecar.cs parses glass[] with per-record degrade (no
    whole-sidecar refusal for a malformed glass record).
 3. No level literals in GlassGuard.cs (no room/seg/pos numbers
    from L1/L2), bot laser bolt code untouched by this change
    (GlassGuard does not reference bolt visuals).
 4. Built DLL contains GlassGuard strings; the pre-fix live DLL
    (bad control, snapshot extra-GameMod.dll) does not.
 5. Live sidecars carry glass[]: L1 8 panes, L2 52 panes, all
    role breakable_glass / tex Dirty glass.

Usage: python verify_glass_guard_2026_12_16.py [dll] [bad_dll]
Defaults: GameMod/bin/Release/GameMod.dll and the Dec 16
evening pre-HUD snapshot DLL as bad control.
"""
import json
import os
import sys

OLMOD = r"C:\Users\admin\olmod"
BAD_DLL = (r"D:\merge-fix-branches-wt\level-history"
           r"\deploy-snapshots\20261216-184920-d3_sp_level01"
           r"\extra-GameMod.dll")
SIDECARS = [
    (r"C:\ProgramData\Revival\Overload"
     r"\d3_sp_level01-sidecar.json", 8),
    (r"C:\ProgramData\Revival\Overload"
     r"\d3_sp_level02-sidecar.json", 52),
]

fails = []


def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name +
          ((" -- " + detail) if detail else ""))
    if not ok:
        fails.append(name)


def read(path):
    with open(path, encoding="utf-8", errors="replace") as f:
        return f.read()


def main():
    dll = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
        OLMOD, "GameMod", "bin", "Release", "GameMod.dll")
    bad = sys.argv[2] if len(sys.argv) > 2 else BAD_DLL

    src_path = os.path.join(OLMOD, "GameMod", "GlassGuard.cs")
    check("GlassGuard.cs exists", os.path.exists(src_path))
    src = read(src_path) if os.path.exists(src_path) else ""
    csproj = read(os.path.join(OLMOD, "GameMod",
                               "GameMod.csproj"))
    check("GlassGuard in csproj",
          'Compile Include="GlassGuard.cs"' in csproj)
    for token in ("[GlassGuard]", "data.Glass",
                  "kGlassMineQuad = 39", "kGlassMineHex = 40",
                  "ShouldBlockGlassDamage", "IsEnergyWeapon",
                  "blocked energy damage to glass",
                  "glass broken at", "renderer-on",
                  "collider-on", "material-restored",
                  "PrioStartLevelGlassGuard"):
        check("GlassGuard contains " + token, token in src)
    # No L1/L2 literals: room numbers, segnums, coordinates.
    for lit in ("617.576", "49.601", "58.172", "seg 590",
                "room 60", "568", "314"):
        check("no level literal " + lit, lit not in src)
    check("bolt visuals untouched",
          "mesh_laser" not in src and "BoltVisual" not in src)

    sidecar_src = read(os.path.join(OLMOD, "GameMod",
                                    "D3Sidecar.cs"))
    check("D3Sidecar GlassRecord", "class GlassRecord"
          in sidecar_src)
    check("D3Sidecar glass parse degrade",
          "glass: skipped" in sidecar_src and
          "breakable_glass" in sidecar_src)

    def dll_has(path, token):
        if not os.path.exists(path):
            return None
        data = open(path, "rb").read()
        return token.encode("utf-16-le") in data or \
            token.encode() in data

    for token in ("[GlassGuard]", "blocked energy damage",
                  "glass broken at"):
        check("DLL contains " + token,
              dll_has(dll, token) is True, dll)
        check("bad control DLL lacks " + token,
              dll_has(bad, token) is False, bad)

    for path, want in SIDECARS:
        if not os.path.exists(path):
            check("sidecar exists " + path, False)
            continue
        data = json.load(open(path, encoding="utf-8"))
        glass = data.get("glass") or []
        check("sidecar glass count %s == %d" % (path, want),
              len(glass) == want, "got %d" % len(glass))
        check("sidecar glass roles/tex " + path,
              all(g.get("role") == "breakable_glass" and
                  g.get("tex") == "Dirty glass"
                  for g in glass))

    print("GLASS GUARD VERIFIER: " +
          ("PASS" if not fails else
           "FAIL (%d)" % len(fails)))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
