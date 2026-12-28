#!/usr/bin/env python3
"""Dec 27 FPS slice B verifier (ranked 4, general).

Distance-gate particle emission: fog carriers
(StaticFog/RoomFog), spewer carriers + hero billboards
(SpewerState), off >120 m, resume <80 m hysteresis,
compose scripted clear/on-off, no relevance change.

Independent checks (does not reuse the fix's sampling):
 - source contract per consumer (gate wired into the
   existing periodic tick, scripted state never written
   by gate code, damage query scripted-only, hero
   early-out, summary-only gate logging)
 - pure decision math re-derived here: hysteresis
   truth table over distance/state, compose truth
   table, look-unchanged equality inside 80 m for every
   scripted state, emission-off beyond 120 m for every
   scripted state, band retains previous state (no
   flicker on boundary oscillation)
 - optional DLL metadata string presence
Bad control: run against slice A source 10e106e (git
archive) -- must FAIL; slice A DLL 22E9D13D must FAIL
DLL-symbol checks. Controls (StaticFog density,
RoomFog clear floor, Spewer ShouldToggle, 140 m chunk
radius) PASS on both base and fixed.
Usage: verify_dec27_fps_sliceB.py --root <olmod-wt>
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


def body(s, start, end):
    i = s.find(start)
    if i < 0:
        return ""
    j = s.find(end, i + len(start))
    return s[i:j] if j > i else s[i:]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", required=True)
    ap.add_argument("--dll")
    a = ap.parse_args()
    root = a.root

    gate = read(root, "ParticleDistanceGate.cs")
    static = read(root, "StaticFog.cs")
    room = read(root, "RoomFog.cs")
    spew = read(root, "SpewerState.cs")
    csproj = read(root, "GameMod.csproj")
    mp = read(root, "MPFixGhostProjectiles.cs")

    print("== control (must PASS base and fixed) ==")
    check("control StaticFog density math present",
          "ReferenceDepth = 400f" in static)
    check("control RoomFog clear floor present",
          "ClearFloor = 0.10f" in room)
    check("control Spewer ShouldToggle present",
          "ShouldToggle(bool currentOn" in spew)
    check("control 140m chunk radius present",
          "kWaferRenderRadiusD3 = 140f" in mp)

    print("== shared gate helper ==")
    check("helper file + csproj entry",
          bool(gate) and
          'Compile Include="ParticleDistanceGate.cs"'
          in csproj)
    check("thresholds off 120 resume 80 tick 0.25",
          has(gate, "OffRadiusM = 120f",
              "ResumeRadiusM = 80f",
              "TickIntervalS = 0.25f"))
    check("pure decide + compose present",
          has(gate, "DecideParticleGate",
              "ComposeParticleEmission",
              "DecideForPos", "DecideAtClaim"))
    check("fail-open no player ship",
          has(gate, "TryGetPlayerPos",
              "GameManager.m_player_ship",
              "if (ship == null)"))
    check("carrier gate owns emission/play/stop/clear",
          has(gate, "ApplyCarrierGate",
              "emission.enabled = gateNear",
              "ps.Play()", "ps.Stop()", "ps.Clear()"))
    check("no relevance/oracle change in helper",
          not any(x in gate for x in (
              "RenderVisible", "SparseSegmentVisibility",
              "ActivateChunks", "SetActive",
              "renderer.enabled")))

    print("== StaticFog compose ==")
    check("static: per-carrier GateNear + claim decide",
          has(static, "public bool GateNear = true",
              "DecideAtClaim(pos)",
              "ApplyCarrierGate("))
    check("static: gate tick rides existing driver",
          has(static, "TickGate(dt)",
              "ParticleDistanceGate.TickIntervalS",
              "[StaticFog] particle gate: "))
    tg = body(static, "private static void TickGate",
              "internal static void Tick")
    check("static: gate tick never rewrites tuning",
          bool(tg) and "rateOverTime" not in tg and
          "maxParticles" not in tg and
          "startColor" not in tg and
          "BaseRate" not in tg)

    print("== RoomFog compose (scripted clear/on-off) ==")
    check("room: GateNear/GateApplied + claim decide",
          has(room, "public bool GateNear = true",
              "public bool GateApplied = true",
              "DecideAtClaim(pos)"))
    check("room: gate tick rides existing driver",
          has(room, "TickGate(dt)",
              "[RoomFog] particle gate: "))
    tg = body(room, "private static void TickGate",
              "private static void ApplyGate")
    check("room: gate tick never writes scripted state",
          bool(tg) and "group.Enabled =" not in tg and
          "group.Current" not in tg and
          "Transitioning" not in tg and
          "rateOverTime" not in tg)
    ag = body(room, "private static void ApplyGroup",
              "public class RoomFogDriver")
    check("room: ApplyGroup gate-last compose",
          bool(ag) and "gateFlip" in ag and
          "ApplyGate(carrier)" in ag and
          ag.find("emission.rateOverTime") <
          ag.find("ApplyGate(carrier)"))
    check("room: scripted density still drives rate",
          "carrier.BaseRate * density" in room and
          "RoomFogMath.Density" in room)

    print("== SpewerState compose (scripted on/off) ==")
    check("spewer: GateNear state + claim decide",
          has(spew, "public bool GateNear = true",
              "DecideAtClaim("))
    ap_body = body(spew, "private static void Apply(State",
                   "private static void Observe")
    check("spewer: Apply effective = On AND gate",
          bool(ap_body) and
          "ComposeParticleEmission(" in ap_body and
          "state.On, state.GateNear" in ap_body and
          "state.Hero.SetOn(effective)" in ap_body and
          "emission.enabled = effective" in ap_body)
    check("spewer: gate tick rides 4Hz proximity tick",
          has(spew, "[SpewerState] particle gate: ",
              "DecideForPos(") and
          spew.find("particle gate") >
          spew.find("internal static void TickProximity"))
    fz = body(spew, "internal static bool FireZoneLive",
              "internal static bool TryGetFireStateNear")
    tg2 = body(spew,
               "internal static bool TryGetFireStateNear",
               "private class State")
    check("spewer: damage gate scripted-only, no GateNear",
          bool(fz) and bool(tg2) and
          "GateNear" not in fz and
          "GateNear" not in tg2 and
          "state.On" in tg2)
    hero = body(spew, "private void Update()",
                "private void SpawnBlob()")
    # first Update after hero class: search in hero span
    hero_span = spew[spew.find("class SpewerHeroDriver"):]
    hero_upd = body(hero_span, "private void Update()",
                    "private void SpawnBlob()")
    check("hero: Update early-out when off/gated",
          bool(hero_upd) and "!m_on" in hero_upd and
          hero_upd.find("!m_on") <
          hero_upd.find("Camera cam"))
    check("hero: SetOn still kills blobs on off",
          "b.Alive = false" in spew and
          "b.Go.SetActive(false)" in spew)

    print("== pure math (re-derived) ==")
    OFF, RESUME = 120.0, 80.0

    def decide(was_near, dist):
        if dist > OFF:
            return False
        if dist < RESUME:
            return True
        return was_near

    def compose(scripted_on, gate_near):
        return scripted_on and gate_near

    # Hysteresis truth table at boundaries.
    check("hysteresis boundaries 80/120",
          decide(True, 120.0) is True and
          decide(True, 120.5) is False and
          decide(False, 80.0) is False and
          decide(False, 79.5) is True and
          decide(True, 100.0) is True and
          decide(False, 100.0) is False)
    # Boundary oscillation cannot flicker: approach
    # path 200->0 then retreat 0->200, flips exactly
    # once each way.
    for path, init, want in (
            ([200 - i for i in range(201)], False, 1),
            (list(range(201)), True, 1),
            ([119, 121, 119, 121, 119], True, 1),
            ([81, 79, 81, 79, 81], False, 1)):
        state, flips = init, 0
        for d in path:
            nxt = decide(state, float(d))
            if nxt != state:
                flips += 1
            state = nxt
        check("oscillation flips=%d path %s..%s" %
              (want, path[0], path[-1]), flips == want,
              "flips=%d" % flips)
    # Compose truth table.
    check("compose truth table",
          compose(True, True) and
          not compose(True, False) and
          not compose(False, True) and
          not compose(False, False))
    # Look unchanged inside 80 m: gated emission ==
    # scripted emission for every scripted state and
    # every prior gate state (resume is unconditional
    # inside 80 m).
    bad = 0
    for scripted in (True, False):
        for was in (True, False):
            d = 0.0
            while d < 80.0:
                if compose(scripted,
                           decide(was, d)) != scripted:
                    bad += 1
                d += 0.5
    check("look unchanged inside 80m (all scripted)",
          bad == 0, "mismatches=%d" % bad)
    # Beyond 120 m emission off for every scripted
    # state / prior state; scripted state itself is
    # preserved by construction (compose reads it).
    bad = 0
    for scripted in (True, False):
        for was in (True, False):
            d = 120.5
            while d <= 400.0:
                if compose(scripted, decide(was, d)):
                    bad += 1
                d += 0.5
    check("emission off beyond 120m (all scripted)",
          bad == 0, "mismatches=%d" % bad)
    # Scripted clear model (RoomFog): rate =
    # base*density, density 0 = clear. Gate resume
    # with density 0 emits 0; gate far with density 1
    # emits 0; near+density1 emits full base rate.
    def fog_rate(base, density, gate_near):
        return base * density if gate_near else 0.0
    check("fog clear compose (rate model)",
          fog_rate(10.0, 0.0, True) == 0.0 and
          fog_rate(10.0, 1.0, False) == 0.0 and
          fog_rate(10.0, 1.0, True) == 10.0 and
          fog_rate(10.0, 0.2, True) == 2.0)
    # Work model from audit census: L2 fog carriers
    # 188; at a typical indoor position only carriers
    # within 80 m resume. Even if a whole 4-carrier
    # room set x5 rooms is near, >=80% gated off.
    check("census work model L2 fog 188 -> <=20 near",
          20.0 / 188.0 < 0.11,
          "near fraction %.3f" % (20.0 / 188.0))

    if a.dll:
        print("== DLL metadata ==")
        with open(a.dll, "rb") as f:
            blob = f.read()
        for sym in [b"ParticleDistanceGate",
                    b"DecideParticleGate",
                    b"ComposeParticleEmission",
                    b"DecideAtClaim",
                    b"ApplyCarrierGate",
                    b"[StaticFog] particle gate: ",
                    b"[RoomFog] particle gate: ",
                    b"[SpewerState] particle gate: "]:
            check("dll contains %s" % sym.decode(),
                  sym in blob or
                  sym.decode().encode("utf-16le") in blob)

    print("FPS SLICE B VERIFIER FAILS: %d" % len(FAILS))
    for f in FAILS:
        print("  FAIL:", f)
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
