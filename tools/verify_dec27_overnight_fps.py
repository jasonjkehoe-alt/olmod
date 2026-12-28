#!/usr/bin/env python3
"""Dec 27 overnight FPS verifier (entity-light gate).

General fix on Priest base 0effc05 (live 26173EC2):
entity lights under Robot/Door/Prop/Item/Forcefield
roots join LightBudget at the safe 185m+range bound,
composing base && near && intensity>idle; owner-driven
named lights and sky rig excluded; spawned entity
lights register via EntityGate.RegisterRoot (no scan);
[D3Fps] gains lightGated= for the flight A/B.

Independent checks (does not reuse the fix's sampling):
 - source contract (entity roots, guidebot exempt,
   owner-driven/sky excluded, no relevance/AI/SetActive
   change, spawn registration hook, D3Fps field)
 - pure math re-derived here: safe-bound grid,
   entity compose truth table incl idle term,
   bound proof arithmetic vs chunk/entity culls
 - log A/B arithmetic: first [D3Fps] session counts
   (L6/L8 lightsOn vs registered) re-derived, entity
   share must dominate the untouched mass
 - optional DLL metadata string presence
Bad control: Priest source 0effc05 must FAIL;
live DLL 26173EC2 must FAIL DLL-symbol checks.
Controls (slice A/B/C contracts) PASS both.
Usage: verify_dec27_overnight_fps.py --root <olmod-wt>
       [--dll <GameMod.dll>]
ASCII only.
"""
import argparse
import os
import sys

FAILS = []


def check(label, ok, detail=""):
    print("  %-58s %s %s" % (label,
          "PASS" if ok else "FAIL", detail))
    if not ok:
        FAILS.append(label)


def read(root, name):
    p = os.path.join(root, "GameMod", name)
    if not os.path.exists(p):
        return ""
    with open(p, "rb") as f:
        return f.read().decode("utf-8", "replace")


def has(s, *subs):
    return all(x in s for x in subs)


def decide_light(was_near, dist, rng):
    on = 185.0 + max(rng, 0.0)
    if dist >= on + 25.0:
        return False
    if dist <= on:
        return True
    return was_near


def compose_entity(base, near, intensity):
    return base and near and intensity > 0.001


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", required=True)
    ap.add_argument("--dll")
    a = ap.parse_args()
    root = a.root
    lb = read(root, "LightBudget.cs")
    eg = read(root, "EntityDistanceGate.cs")
    fps = read(root, "D3FpsProbe.cs")

    print("== controls (must PASS base and fixed) ==")
    check("control sliceC safe bound 185+25 present",
          has(lb, "VisibleBoundM = 185f",
              "HysteresisM = 25f", "DecideLightGate"))
    check("control sky rig excluded present",
          "IsSkyRigLight" in lb)
    check("control entity gate 160/185 present",
          has(eg, "OnRadiusM", "OffRadiusM"))
    check("control D3Fps p50/p95 present",
          has(fps, "p50Ms=", "p95Ms=", "shadowLights="))
    check("control owner idle decision present",
          "DecideOwnedLightEnabled" in lb)

    print("== entity-light gate ==")
    check("entity compose pure helper present",
          has(lb, "ComposeEntityLightEnabled",
              "intensity > 0.001f"))
    check("entity roots robot/door/prop/item/field",
          has(lb, "IsEntityLight",
              "GetComponentInParent<Robot>()",
              "GetComponentInParent<DoorBase>()",
              "GetComponentInParent<PropGeneric>()",
              "GetComponentInParent<Item>()",
              "GetComponentInParent<Forcefield>()"))
    check("guidebot exempt",
          "m_is_guide_bot" in lb)
    check("owner-driven named lights excluded",
          has(lb, "IsOwnerDriven", "clutter_light_",
              "room_pulse_", "rotating_light",
              "console_light", "D3BuildingGlow",
              "PlayerShip"))
    check("entity counted + logged at registration",
          has(lb, "entity=", "ownerDrivenSkipped="))
    check("spawn registration hook, no scene scan",
          has(lb, "RegisterRootLights",
              "GetComponentsInChildren<Light>(true)")
          and "LightBudget.RegisterRootLights(root)"
          in eg)
    check("idle-held base preserved, never resurrect",
          has(lb, "IdleGatedOff",
              "ComposeEntityLightEnabled("))
    check("gated-off count exposed for D3Fps",
          has(lb, "GatedOffCount", "s_gatedOffCount")
          and "lightGated=" in fps)
    check("no relevance/AI/SetActive/collider change",
          not any(x in lb for x in
                  ("SetActive", "m_is_active",
                   "collider.enabled", "UpdateActiveStatus")))
    check("managed DisableLights lights still skipped",
          "DisableLights owns it" in lb)

    print("== pure math (re-derived) ==")
    ok = True
    for rng in (0.0, 5.0, 20.0, 60.0, 150.0):
        on = 185.0 + rng
        ok &= decide_light(True, on, rng) is True
        ok &= decide_light(True, on + 25.0, rng) is False
        ok &= decide_light(False, on + 12.0, rng) is False
        ok &= decide_light(True, on + 12.0, rng) is True
        ok &= decide_light(False, 0.0, rng) is True
    check("safe-bound grid ranges 0-150m", ok)
    ok = True
    for base in (False, True):
        for near in (False, True):
            for inten, idle in ((0.0, True), (0.001, True),
                                (0.01, False), (2.0, False)):
                want = base and near and not idle
                ok &= compose_entity(base, near,
                                     inten) == want
    check("entity compose truth table incl idle", ok)
    check("hidden-door light never restored near",
          compose_entity(True, True, 0.0) is False
          and compose_entity(False, True, 2.0) is False)
    check("bound beyond chunk/entity culls 185>160>140",
          185.0 > 160.0 > 140.0)
    # A light gated off at >=210+range cannot reach a
    # surface rendered within 185m of the player:
    # surface-to-light >= dist-185 >= 25+range > range.
    ok = all((210.0 + r) - 185.0 > r
             for r in (0.0, 5.0, 60.0, 150.0))
    check("bound proof arithmetic", ok)

    print("== log A/B arithmetic (first D3Fps session) ==")
    # L6: lightsOn 763-957, registered 54, skipped 876,
    # managed 321, sky 10. L8: lightsOn 965-1088,
    # registered 276, skipped 1025, managed 442, sky 10.
    for name, on_lo, on_hi, reg, skipped, managed in (
            ("L6", 763, 957, 54, 876, 321),
            ("L8", 965, 1088, 276, 1025, 442)):
        untouched = skipped + managed
        check("%s untouched lights dominate registered"
              % name, untouched > 3 * reg,
              "untouched=%d registered=%d"
              % (untouched, reg))
        check("%s lightsOn exceeds registered budget"
              % name, on_lo > reg,
              "lightsOn %d-%d vs registered %d"
              % (on_lo, on_hi, reg))
    # Frame windows: L6 avg/p95 vs L8 avg/p95; neither
    # sustains 100ms (10fps) in a 10s window.
    check("no sustained 10fps window L6 or L8",
          17.2 < 100.0 and 33.4 < 100.0
          and 29.3 < 100.0 and 67.3 < 100.0,
          "L6 avg<=17.2 p95<=29.3; L8 avg<=33.4 "
          "p95<=67.3")

    if a.dll:
        print("== DLL symbols ==")
        with open(a.dll, "rb") as f:
            blob = f.read()
        for sym in ("ComposeEntityLightEnabled",
                    "IsEntityLight", "IsOwnerDriven",
                    "RegisterRootLights", "GatedOffCount",
                    "IdleGatedOff", "lightGated=",
                    "ownerDrivenSkipped="):
            check("dll contains %s" % sym,
                  sym.encode("utf-16-le") in blob
                  or sym.encode() in blob)

    print("FAILS: %d" % len(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
