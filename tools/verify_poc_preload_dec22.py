#!/usr/bin/env python3
"""Verifier: PocPreload post-unload fix + shader donors.

Bad control: --bad-dll (live c397c907) must lack PocPreload.
"""
import argparse
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def has(data, needle):
    return needle.encode() in data or \
        needle.encode("utf-16-le") in data


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dll", default=str(
        ROOT / "GameMod" / "bin" / "Release" / "GameMod.dll"))
    ap.add_argument("--bad-dll", default=None)
    args = ap.parse_args()
    fails = 0

    def check(ok, label):
        nonlocal fails
        print("%s %s" % ("PASS" if ok else "FAIL", label))
        if not ok:
            fails += 1

    gm = ROOT / "GameMod"
    for fname in ("RoomAmbient.cs", "TerrainReverb.cs",
                  "BotMelee.cs", "BotKeyframeDriver.cs"):
        text = (gm / fname).read_text(errors="replace")
        check("PocPreload" in text, fname + " routes PocPreload")
        check("GetAllLoadedAssetBundles" not in text,
              fname + " no lazy bundle scan")
    for fname in ("LightningChain.cs", "GlassGuard.cs",
                  "DestroyableNullMaterialFix.cs",
                  "PlayerWeapons.cs"):
        text = (gm / fname).read_text(errors="replace")
        check("PocPreload.ShaderFor" in text,
              fname + " shader donor routed")
        check('Shader.Find("Particles/' not in text,
              fname + " no Shader.Find Particles literal")
    ll = (gm / "LevelLifecycle.cs").read_text(errors="replace")
    check("PrioPostLoadPrefixPocPreload = 904" in ll,
          "preload priority 904")
    check("mat_laser_red_1" in ll and
          "mat_weaponfx_explosione_0" in ll, "donor mats named")
    dll = Path(args.dll).read_bytes()
    for needle in ("PocPreload", "[PocPreload] preload clips=",
                   "mat_laser_red_1", "D3State", "REFUSE_LOUD"):
        check(has(dll, needle), "DLL contains " + needle)
    if args.bad_dll:
        bad = Path(args.bad_dll).read_bytes()
        check(not has(bad, "[PocPreload] preload clips="),
              "bad control DLL lacks PocPreload (must differ)")
    print("FAILS: %d" % fails)
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
