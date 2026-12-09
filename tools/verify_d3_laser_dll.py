#!/usr/bin/env python3
"""Check the staged GameMod.dll for the D3 laser pickup patch (Dec 9, 2026).
Verifies on disk (strings/IL inspection, not by reading the source back):
- the LaserPickupUpgrade patch type is in the DLL
- the HUD string, level gate, and R88 position constants are present
- the patch does NOT call UnlockWeapon for Reflex (no Reflex unlock)
- the beeline code from the previous HEAD is still present (build on top)
Usage: python verify_d3_laser_dll.py [path-to-GameMod.dll]
"""
import hashlib
import struct
import sys

DLL = sys.argv[1] if len(sys.argv) > 1 else r"C:\Users\admin\olmod\GameMod\bin\Release\GameMod.dll"

fails = []


def check(name, ok, detail=""):
    print("  %-58s %s %s" % (name, "PASS" if ok else "FAIL", detail))
    if not ok:
        fails.append(name)


def main():
    d = open(DLL, "rb").read()
    print("DLL: %s" % DLL)
    print("size: %d B  sha256: %s" % (len(d), hashlib.sha256(d).hexdigest()))
    u = lambda s: s.encode("utf-16-le")
    check("patch type LaserPickupUpgrade_Item_OnTriggerEnter present",
          b"LaserPickupUpgrade_Item_OnTriggerEnter" in d)
    check("HUD string LASER UPGRADED present", u("LASER UPGRADED") in d)
    check("level gate d3_sp_level01 present", u("d3_sp_level01") in d)
    check("log tag [LaserPickupUpgrade] present", u("[LaserPickupUpgrade]") in d)
    for v in (735.5594, 37.8575, 482.9797):
        check("position constant %s present" % v, struct.pack("<f", v) in d)
    # The patch must set IMPULSE LEVEL_1 via the m_weapon_level field; the
    # field name is in the metadata as an ASCII member ref.
    check("m_weapon_level member ref present", b"m_weapon_level" in d)
    # No Reflex unlock: the patch must NOT add an UnlockWeapon call.
    # "UnlockWeapon" already appears in the DLL from pre-existing code
    # (MatchModeRace, MPSpew, etc. call it) — so the honest check is
    # differential: the count must be UNCHANGED vs the pre-patch DLL.
    live = r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
    old = open(live, "rb").read()
    check("no new UnlockWeapon call (count unchanged vs live DLL)",
          d.count(b"UnlockWeapon") == old.count(b"UnlockWeapon"),
          "old=%d new=%d" % (old.count(b"UnlockWeapon"), d.count(b"UnlockWeapon")))
    # Beeline code still present (build on top of b8192d4): the beeline
    # patch type name is in the DLL metadata.
    check("beeline patch type still present (build on top of HEAD)",
          b"GuidebotSteering" in d or b"TerrainBeeline" in d or b"Beeline" in d)
    print("FAILURES: %d %s" % (len(fails), fails))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
