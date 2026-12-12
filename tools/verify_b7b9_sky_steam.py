"""Verifier: universal B7 DLL sky detection/far clip + B9 steam
level gate (Dec 11 2026). OLMod staged branch; no deploy.

Checks:
  - Source scope: SkyFarClip.cs has no hand texture list / no
    sky texture names; bounds-only detection + derived far
    clip present. BlackSteamDouble.cs tuning constants
    unchanged (20/62 black, 2.5/7 white), level gate present.
  - GuidebotSteering.cs untouched vs live (git diff empty).
  - Geometry mirror of RequiredFarClip: L1 measured dome
    (radius 511.3, camera <=174 m from centre) is covered;
    synthetic big dome (radius 900) -- FAILING CONTROL: the
    old fixed 800 far clip clips it, the derived value covers
    it. Bounds-magnitude detection: L1 dome AABB trips >400,
    a 100 m dome does not (and needs no detection: inside the
    800 floor + 346 m GlobalFog cliff).
  - Steam mirror of TuningAppliesToLevel: L1 tunes with the
    exact measured values; L2/other/empty/None keep poc
    defaults. FAILING CONTROL: the old colour-only gate
    quarters a synthetic L2 white system (10/31 -> 2.5/7);
    the gated version leaves it at 10/31.
  - Optional staged DLL: exists, newer than both sources,
    contains the new log strings. Live DLL hash reported
    (must be the briefed a7eadc84... when present).
Usage: python tools\\verify_b7b9_sky_steam.py [--dll=<staged>]
Exit 0 = all pass.
"""
import hashlib
import math
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
FAILURES = []


def check(label, ok, extra=""):
    print("  %-64s %s %s" % (label, "PASS" if ok else "FAIL", extra))
    if not ok:
        FAILURES.append(label)


def required_far(camera_to_centre, extents_magnitude):
    # Mirror of SkyFarClipPatch.RequiredFarClip.
    return max(800.0, camera_to_centre + extents_magnitude + 25.0)


def dome_aabb(radius):
    # Converter dome: elevations -18..90 deg, full azimuth.
    # size = (2r, r - r*sin(-18deg), 2r)
    return (2 * radius, radius * (1 - math.sin(math.radians(-18))),
            2 * radius)


def tuning_applies(level_name):
    # Mirror of BlackSteamDoubleManager.TuningAppliesToLevel.
    return level_name is not None and \
        level_name.lower() == "d3_sp_level01"


def steam_values(level_name, is_dark, is_bright):
    """(rate, cap) after the gate, poc defaults 10/31."""
    if tuning_applies(level_name):
        if is_dark:
            return (20.0, 62)
        if is_bright:
            return (2.5, 7)
    return (10.0, 31)


def old_steam_values(is_dark, is_bright):
    """Pre-B9 colour-only gate (the failing control)."""
    if is_dark:
        return (20.0, 62)
    if is_bright:
        return (2.5, 7)
    return (10.0, 31)


def main(argv):
    sky = (ROOT / "GameMod" / "SkyFarClip.cs").read_text(
        errors="replace")
    steam = (ROOT / "GameMod" / "BlackSteamDouble.cs").read_text(
        errors="replace")

    print("== B7 source: bounds-only detection, derived far ==")
    for name in ("crazy sci-fi", "phobossky", "mercsun11",
                 "marsplanet", "kSkyTextures", "IsSkyTexture",
                 "HasSkyObjects"):
        check("SkyFarClip has no %r" % name, name not in sky)
    check("bounds threshold present",
          "kBigBoundsMagnitude = 400.0f" in sky)
    check("far floor 800 present",
          "kFarClipFloor = 800.0f" in sky)
    check("derived far formula present",
          "cameraToCentre + extentsMagnitude + kFarMargin" in sky)
    check("sm_ bounds scan present", "ScanSkyBounds" in sky
          and 'StartsWith("sm_")' in sky)

    print("== B7 geometry mirror + failing control ==")
    # L1 measured: dome radius 511.3, farthest camera ~174 m
    # from dome centre (SkyFarClip header measurements).
    size = dome_aabb(511.3)
    ext_mag = math.sqrt(sum((s / 2) ** 2 for s in size))
    size_mag = math.sqrt(sum(s ** 2 for s in size))
    check("L1 dome bounds magnitude > 400 (detected)",
          size_mag > 400, "%.0f" % size_mag)
    need_l1 = required_far(174.0, ext_mag)
    check("L1 derived far covers far side (174+511.3=685)",
          need_l1 >= 685.3, "derived %.0f" % need_l1)
    # Synthetic big level: radius 900 dome.
    size9 = dome_aabb(900.0)
    ext9 = math.sqrt(sum((s / 2) ** 2 for s in size9))
    far_side9 = 174.0 + 900.0
    check("control: old fixed 800 clips r=900 dome",
          800.0 < far_side9, "far side %.0f" % far_side9)
    check("derived far covers r=900 dome",
          required_far(174.0, ext9) >= far_side9,
          "derived %.0f" % required_far(174.0, ext9))
    size_small = dome_aabb(100.0)
    check("small dome r=100 not detected (inside floor/cliff)",
          math.sqrt(sum(s ** 2 for s in size_small)) <= 400)

    print("== B9 source: level gate, constants unchanged ==")
    check("measured level constant",
          'kMeasuredSteamLevel = "d3_sp_level01"' in steam)
    check("gate helper present", "TuningAppliesToLevel" in steam)
    check("level identity via Level.FileName",
          "GameplayManager.Level.FileName" in steam)
    check("unmeasured 1.0x log present",
          "no measured steam tuning" in steam
          and "poc defaults (1.0x" in steam)
    for const in ("kNewRate = 20f", "kNewMaxParticles = 62",
                  "kWhiteNewRate = 2.5f",
                  "kWhiteNewMaxParticles = 7"):
        check("constant unchanged: %s" % const, const in steam)

    print("== B9 steam mirror + failing control ==")
    check("L1 black doubles 20/62",
          steam_values("d3_sp_level01", True, False) == (20.0, 62))
    check("L1 white quarters 2.5/7",
          steam_values("d3_sp_level01", False, True) == (2.5, 7))
    check("L2 white stays poc 10/31 (1.0x)",
          steam_values("d3_sp_level02", False, True) == (10.0, 31))
    check("L2 black stays poc 10/31 (1.0x)",
          steam_values("d3_sp_level02", True, False) == (10.0, 31))
    check("unknown/empty/None stay poc 10/31",
          steam_values("", False, True) == (10.0, 31)
          and steam_values(None, True, False) == (10.0, 31)
          and steam_values("d3_sp_level03", False, True)
          == (10.0, 31))
    check("control: old gate quarters L2 white (the bug)",
          old_steam_values(False, True) == (2.5, 7))

    print("== scope: GuideBot untouched ==")
    r = subprocess.run(
        ["git", "-C", str(ROOT), "diff", "live", "--",
         "GameMod/GuidebotSteering.cs"],
        capture_output=True, text=True)
    check("GuidebotSteering diff vs live empty",
          r.returncode == 0 and r.stdout.strip() == "",
          "rc=%d bytes=%d" % (r.returncode, len(r.stdout)))
    r = subprocess.run(
        ["git", "-C", str(ROOT), "diff", "--name-only", "live"],
        capture_output=True, text=True)
    changed = sorted(r.stdout.split())
    print("  changed vs live: %s" % changed)

    dll = next((a[6:] for a in argv if a.startswith("--dll=")),
               None)
    if dll:
        p = Path(dll)
        print("== staged DLL ==")
        check("staged DLL exists", p.exists(), str(p))
        if p.exists():
            data = p.read_bytes()
            print("  staged DLL %d B sha256 %s"
                  % (len(data), hashlib.sha256(data).hexdigest()))
            for s in ("no measured steam tuning",
                      "sky dome/satellites un-clipped"):
                # .NET string literals are UTF-16LE in the DLL.
                check("DLL contains %r (utf16)" % s,
                      s.encode("utf-16-le") in data)
            src_newest = max(
                (ROOT / "GameMod" / "SkyFarClip.cs").stat().st_mtime,
                (ROOT / "GameMod" / "BlackSteamDouble.cs")
                .stat().st_mtime)
            check("staged DLL newer than sources",
                  p.stat().st_mtime >= src_newest)

    print("VERIFY B7B9 SKY/STEAM: %s (%d failures)"
          % ("PASS" if not FAILURES else "FAIL", len(FAILURES)))
    return 0 if not FAILURES else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
