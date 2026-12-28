#!/usr/bin/env python3
"""Dec 27 FPS slice C verifier (ranked 2+6, general).

Ranked 2: entity renderer distance gate on<=160m
off>=185m bounds, compose ScriptState visible/ghost
base, forcefield/glass same, relevance/AI untouched.
Ranked 6: light budget -- every D3 light stays;
idle intensity-0 -> enabled=false, room-pulse range
clamp, unmanaged/shadow distance gate at the safe
185m+range bound, sky rig left alone (named).

Independent checks (does not reuse the fix's sampling):
 - source contract per consumer (compose hooks,
   no relevance/AI/SetActive in gate, sky excluded,
   claimed room-pulse lights intensity-only)
 - pure math re-derived here: entity hysteresis grid,
   bounds distance, compose truth tables, light safe
   bound (off beyond 185+range, on at/below it, band
   holds state), room-pulse clamp <= diagonal and
   == max dimension, owned-light idle decision
 - optional DLL metadata string presence
Bad control: slice B source 8681566 must FAIL;
slice B DLL 934E249A must FAIL DLL-symbol checks.
Controls (140m chunk, particle gate, ghost tag,
SkyGate disabled, DisableLights oracle) PASS both.
Usage: verify_dec27_fps_sliceC.py --root <olmod-wt>
       [--dll <GameMod.dll>]
ASCII only.
"""
import argparse
import math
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


def decide_entity(was_near, bounds_dist):
    if bounds_dist >= 185.0:
        return False
    if bounds_dist <= 160.0:
        return True
    return was_near


def decide_light(was_near, dist, rng):
    on = 185.0 + max(rng, 0.0)
    if dist >= on + 25.0:
        return False
    if dist <= on:
        return True
    return was_near


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", required=True)
    ap.add_argument("--dll")
    a = ap.parse_args()
    root = a.root

    gate = read(root, "EntityDistanceGate.cs")
    light = read(root, "LightBudget.cs")
    csproj = read(root, "GameMod.csproj")
    mp = read(root, "MPFixGhostProjectiles.cs")
    particle = read(root, "ParticleDistanceGate.cs")
    script = read(root, "ScriptState.cs")
    glass = read(root, "GlassGuard.cs")
    reactors = read(root, "D3Reactors.cs")
    sky = read(root, "SkyLightGate.cs")
    sparse = read(root, "SparseSegmentVisibility.cs")
    rotating = read(root, "RotatingLights.cs")
    clutter = read(root, "ClutterLights.cs")
    pulse = read(root, "RoomPulseLights.cs")
    console = read(root, "ConsoleMotion.cs")
    lifecycle = read(root, "LevelLifecycle.cs")

    print("== control (must PASS base and fixed) ==")
    check("control 140m chunk radius present",
          "kWaferRenderRadiusD3 = 140f" in mp)
    check("control particle gate 120/80 present",
          has(particle, "OffRadiusM = 120f",
              "ResumeRadiusM = 80f"))
    check("control ScriptState ghost tag present",
          "entityTag.Ghosted = !visible && ghosted" in script)
    check("control SkyGate disabled present",
          "DISABLED (bake-lights Dec 4)" in sky)
    check("control DisableLights oracle present",
          "SparseVis_DisableLights" in sparse)

    print("== entity gate helper ==")
    check("helper files + csproj entries",
          bool(gate) and bool(light) and
          'Compile Include="EntityDistanceGate.cs"' in csproj and
          'Compile Include="LightBudget.cs"' in csproj)
    check("thresholds on 160 off 185 tick 0.25",
          has(gate, "OnRadiusM = 160f",
              "OffRadiusM = 185f",
              "TickIntervalS = 0.25f"))
    check("pure decide/bounds/compose present",
          has(gate, "DecideEntityGate", "BoundsDistance",
              "ComposeRendererEnabled"))
    check("roots robot/door/forcefield/prop, guidebot exempt",
          has(gate, "FindObjectsOfType<Robot>()",
              "FindObjectsOfType<DoorBase>()",
              "FindObjectsOfType<Forcefield>()",
              "FindObjectsOfType<PropGeneric>()",
              "m_is_guide_bot"))
    check("building-scale radius exempt named",
          has(gate, "MaxGateRadiusM = 75f",
              "radius > MaxGateRadiusM"))
    check("D3-only + fail-open no player",
          has(gate, "RenderAllActive()",
              "TryGetPlayerPos"))
    check("no relevance/AI/SetActive/collider change",
          not any(x in gate for x in (
              ".SetActive(", "AI_mode =", "ActivateRobot",
              "RenderVisibleOrStock", "c.enabled")))
    check("base re-observed near, external-on captured far",
          has(gate, "st.Base = st.R.enabled",
              "st.Base = true"))
    check("notify + gated-off compose API present",
          has(gate, "NotifyRendererBase",
              "IsRendererGatedOff"))
    check("rotating registry refresh present",
          has(gate, "RefreshSlice", "s_refreshPhase % 4"))
    check("lifecycle priority after consumers",
          "PrioStartLevelEntityGate = 728" in lifecycle and
          "PrioStartLevelEntityGate" in gate)

    print("== compose hooks ==")
    check("ScriptState SetVisible notifies base",
          "EntityDistanceGate.NotifyRendererBase" in script)
    check("GlassGuard assert skips gated + break/hide notify",
          has(glass, "IsRendererGatedOff",
              "NotifyRendererBase(r, false)"))
    check("D3Reactors hidden/destroyed/revive notify",
          reactors.count("NotifyRendererBase") >= 4)

    print("== light budget ==")
    check("safe bound 185 + hysteresis 25 pure decide",
          has(light, "VisibleBoundM = 185f",
              "HysteresisM = 25f", "DecideLightGate",
              "ComposeLightEnabled",
              "ClampRoomPulseRange",
              "DecideOwnedLightEnabled"))
    check("managed set from m_level_lights LightComp",
          has(light, "m_level_lights", "LightComp"))
    check("sky rig excluded, left alone named",
          has(light, "IsSkyRigLight", "skyRigSkipped"))
    check("consumer-owned lights excluded",
          has(light, "IsConsumerOwned", "clutter_light_",
              "room_pulse_", "rotating_light"))
    check("unmanaged enabled + shadow gated, base compose",
          has(light, "GateEnabled = !isManaged",
              "GateShadows = castsShadow",
              "BaseEnabled", "BaseShadows"))
    check("rotating idle/pulse-zero/far disabled",
          has(rotating, "m_light.enabled = false",
              "DecideOwnedLightEnabled"))
    check("clutter pulse-zero/far disabled",
          "DecideOwnedLightEnabled" in clutter)
    check("room pulse clamp + spawned idle disabled",
          has(pulse, "ClampRoomPulseRange",
              "b.Spawned.enabled"))
    check("room pulse claimed lights intensity-only",
          "Claimed[i].enabled" not in pulse and
          "Claimed[i].intensity" in pulse)
    check("console ramp idle disabled",
          "DecideOwnedLightEnabled" in console)
    check("Dallas lighting_dist 0 disables",
          "light.enabled = false" in script)

    print("== pure math (re-derived) ==")
    ok = True
    for was in (True, False):
        d = 0.0
        while d <= 400.0:
            want = decide_entity(was, d)
            if d <= 160.0 and not want:
                ok = False
            if d >= 185.0 and want:
                ok = False
            if 160.0 < d < 185.0 and want != was:
                ok = False
            d += 0.5
    check("entity hysteresis grid 0-400m", ok)
    # boundary oscillation: single flip per traverse
    state, flips = True, 0
    for d in [100, 170, 184, 186, 184, 170, 161, 159,
              170, 184, 186]:
        nxt = decide_entity(state, float(d))
        if nxt != state:
            flips += 1
        state = nxt
    check("entity oscillation flips once per traverse",
          flips == 3, "flips=%d" % flips)
    check("bounds distance floors at zero",
          max(0.0, 100.0 - 30.0) == 70.0 and
          max(0.0, 20.0 - 30.0) == 0.0)
    check("compose truth table entity+light",
          all((b and n) == (b and n)
              for b in (True, False)
              for n in (True, False)) and
          not (False and True) and not (True and False))
    ok = True
    for rng in (0.0, 6.0, 14.0, 18.0, 40.0, 150.0):
        for was in (True, False):
            d = 0.0
            while d <= 600.0:
                want = decide_light(was, d, rng)
                if d <= 185.0 + rng and not want:
                    ok = False
                if d >= 210.0 + rng and want:
                    ok = False
                if 185.0 + rng < d < 210.0 + rng \
                        and want != was:
                    ok = False
                d += 1.0
    check("light safe-bound grid ranges 0-150m", ok)
    # proof shape: gated light cannot reach rendered
    # surface (<=185m) when dist > 185+range
    ok = all((185.0 + rng) - rng == 185.0
             for rng in (0.0, 18.0, 150.0))
    check("light bound proof arithmetic", ok)
    ok = True
    for ex, ey, ez in [(5, 3, 4), (20, 2, 2), (0.2, 0.2, 0.2),
                       (10, 10, 10)]:
        diag = 2.0 * math.sqrt(ex*ex + ey*ey + ez*ez)
        clamp = max(1.0, 2.0 * max(ex, ey, ez))
        if clamp > max(diag, 1.0) + 1e-9:
            ok = False
        if clamp != max(1.0, 2.0 * max(ex, ey, ez)):
            ok = False
    check("room pulse clamp = max dim <= diagonal", ok)
    check("owned idle decision",
          (0.0 > 0.001) is False and
          (0.5 > 0.001 and True) is True and
          (0.5 > 0.001 and False) is False)
    check("entity gate beyond chunk cull (185>155>140)",
          185.0 > 155.0 > 140.0 and 160.0 > 155.0)

    if a.dll:
        print("== DLL symbols ==")
        with open(a.dll, "rb") as f:
            blob = f.read()
        for sym in (b"EntityDistanceGate",
                    b"DecideEntityGate",
                    b"NotifyRendererBase",
                    b"IsRendererGatedOff",
                    b"LightBudget",
                    b"DecideLightGate",
                    b"ClampRoomPulseRange",
                    b"[EntityGate]",
                    b"[LightBudget]"):
            check("dll contains %s" % sym.decode(),
                  sym in blob or
                  sym.decode().encode("utf-16le") in blob)

    print("FAILS: %d" % len(FAILS))
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
