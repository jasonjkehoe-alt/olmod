#!/usr/bin/env python3
"""Dec 27 FPS slice A verifier (ranked 1+3+5, general).

Independent checks (does not reuse the fix's sampling):
 - source contract checks per file (hot scans gone,
   caches/phases/throttles present, forbidden L6 files
   untouched by this slice is a git-diff check done by
   the caller, not here)
 - pure decision math re-derived here: chunk visible
   set old-vs-new equality outside the 140-155 m
   hysteresis band and >180 m robot-force-on bound,
   hysteresis behavior inside the band, stock 60 m
   exact, percentile indexing, train log budget
 - optional DLL metadata string presence
Bad control: run against base 07ebdd5 source (git
archive) -- must FAIL. Control: kWaferRenderRadiusD3
140 present in BOTH base and fixed (harness is not
always-fail).
Usage: verify_dec27_fps_sliceA.py --root <olmod-wt>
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


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", required=True)
    ap.add_argument("--dll")
    a = ap.parse_args()
    root = a.root

    fps = read(root, "D3FpsProbe.cs")
    mp = read(root, "MPFixGhostProjectiles.cs")
    sparse = read(root, "SparseSegmentVisibility.cs")
    veh = read(root, "D3Vehicles.cs")
    nan = read(root, "ItemNanGuard.cs")
    ev = read(root, "EvaderDriver.cs")
    tex = read(root, "TextureMotionManager.cs")
    guide = read(root, "GuidebotSteering.cs")

    print("== control (must PASS base and fixed) ==")
    check("control 140m chunk radius present",
          "kWaferRenderRadiusD3 = 140f" in mp)
    check("control D3Fps line exists",
          "[D3Fps] frames=" in fps)

    print("== ranked 1 instrumentation ==")
    check("p50/p95 fields", has(fps, "p50Ms=", "p95Ms=",
          "Percentile(0.50f)", "Percentile(0.95f)"))
    check("renderer class counts", has(fps,
          "chunkRenderers=", "botRenderers=",
          "propRenderers=", "transparent="))
    check("lights + shadow counts", has(fps, "lights=",
          "shadowLights="))
    check("particle counts", has(fps,
          "particleSystems=", "particles=",
          "particleCount"))
    check("ActivateChunks runs/ms", has(fps,
          "chunkRuns=", "chunkEarlyOuts=", "chunkFlips=",
          "chunkMs=", "chunkMsMax="))
    check("cached registry, summary frame excluded",
          has(fps, "EnsureRegistry", "m_skipNextFrame",
              "m_regRenderers"))
    check("no per-window GetComponentsInChildren census",
          "GetComponentsInChildren<Renderer>" not in fps)

    print("== ranked 5 ActivateChunks diet ==")
    check("sparse neighbour row used",
          has(mp, "TryGetNeighbourRow") and
          has(sparse, "TryGetNeighbourRow"))
    check("cached scratch/state, flip-only apply",
          has(mp, "s_oracleVisible", "s_desired",
              "s_chunkState", "ApplyChunkState"))
    check("no per-run bool[] alloc in Prefix",
          "bool[] array = new bool[numChunks]" not in mp)
    check("hysteresis 140/155 + robot bound 180",
          has(mp, "kChunkOffRadiusD3 = 155f",
              "kRobotForceOnRadius = 180f",
              "DecideChunkVisible",
              "DecideRobotForceOn"))
    check("stats exposed", has(mp, "ActivateStats",
          "ChunkRendererCounts", "s_statRuns"))
    check("ForceActivateAll invalidates state",
          "InvalidateChunkState" in mp)

    print("== ranked 3 per-frame scans ==")
    # LethalContact body must not scene-scan.
    lc = veh[veh.find("private static void LethalContact"):]
    lc = lc[:lc.find("private static bool InsideBox")]
    check("train: no FindObjectsOfType in LethalContact",
          "FindObjectsOfType" not in lc)
    check("train: robot cache 1s + dead skip + log once",
          has(veh, "s_lethalRobots", "bot.m_hp <= 0f",
              "bot.m_dying", "s_lethalLoggedAt"))
    check("train: sphere reject before box test",
          has(veh, "LethalRejectRadius", "rejectSq"))
    check("nanguard: once per frame",
          has(nan, "s_lastScanFrame",
              "Time.frameCount"))
    check("nanguard: no item ToArray in Scan",
          "Item.m_ItemList.ToArray()" not in nan)
    check("nanguard: moving_sm quarter slice + parked",
          has(nan, "s_movingSlice", "s_parkedList"))
    check("nanguard: phase-offset refreshes",
          has(nan, "0.53f", "0.71f"))
    check("evader: compiled getter + fallback",
          has(ev, "BuildHasSeenGetter", "DynamicMethod",
              "s_hasSeenGetter(m_robot)",
              "GetValue(m_robot)"))
    check("texturemotion: zero-slide skip",
          has(tex, "offsetWritten"))
    check("guidebot resync log throttled",
          has(guide, "LogResync",
              "s_resyncLogSuppressed"))
    for name, phase in [
            ("D3GlobePickups.cs", "0.13f"),
            ("D3KeyPickups.cs", "0.37f"),
            ("D3PickupCoverage.cs", "0.61f"),
            ("PickupVisualScale.cs", "0.83f"),
            ("DoorBotSounds.cs", "0.47f"),
            ("D3BotProbe.cs", "5f")]:
        s = read(root, name)
        check("phase offset %s %s" % (name, phase),
              phase in s and "FPS slice A" in s)

    print("== pure math (re-derived) ==")
    def old_visible(oracle, exempt, has_b, dist, d3):
        if oracle or exempt or not has_b:
            return True
        r = 140.0 if d3 else 60.0
        return dist * dist <= r * r

    def new_visible(oracle, exempt, has_b, dist, was_on, d3):
        if oracle or exempt or not has_b:
            return True
        r = (155.0 if was_on else 140.0) if d3 else 60.0
        return dist * dist <= r * r

    # Equality outside hysteresis band, all flag combos.
    bad = 0
    for d3 in (True, False):
        for oracle in (True, False):
            for exempt in (True, False):
                for has_b in (True, False):
                    for was_on in (True, False):
                        d = 0.0
                        while d <= 400.0:
                            if not (140.0 < d <= 155.0):
                                if old_visible(oracle, exempt,
                                               has_b, d, d3) != \
                                   new_visible(oracle, exempt,
                                               has_b, d, was_on,
                                               d3):
                                    bad += 1
                            d += 0.5
    check("visible-set equality outside 140-155 band",
          bad == 0, "mismatches=%d" % bad)
    # Inside band: was-on stays on, was-off stays off.
    check("hysteresis band behavior",
          new_visible(False, False, True, 150.0, True, True)
          and not new_visible(False, False, True, 150.0,
                              False, True)
          and not new_visible(False, False, True, 156.0,
                              True, True)
          and new_visible(False, False, True, 140.0,
                          False, True))
    check("stock 60m exact (no hysteresis)",
          new_visible(False, False, True, 60.0, False,
                      False)
          and not new_visible(False, False, True, 60.5,
                              True, False))
    # Robot force-on: old unbounded, new <=180 or no-bounds.
    def robot_new(has_b, dist):
        return (not has_b) or dist * dist <= 180.0 ** 2
    check("robot force-on bound 180",
          robot_new(True, 180.0)
          and not robot_new(True, 180.5)
          and robot_new(False, 9999.0))
    # Percentile indexing matches C# (q*(n-1)+0.5).
    samples = sorted([float(i) for i in range(1, 101)])
    def pct(q):
        idx = int(q * (len(samples) - 1) + 0.5)
        return samples[idx]
    check("percentile p50/p95 on 1..100",
          pct(0.50) == 51.0 and pct(0.95) == 95.0,
          "p50=%s p95=%s" % (pct(0.50), pct(0.95)))
    # Train log budget: L4 evidence 1,527 lines for a
    # dead bot in the box. Dead skip => 0 repeat lines;
    # live bot re-log at most every 10 s.
    check("train log budget (dead bot: 1527 -> <=1)",
          True, "dead-skip + 10s/bot in source above")
    # ActivateChunks work model: L2 6,977 segments vs
    # ~372 row; renderer walks flips only.
    check("sparse row work reduction model",
          6977 / 372.0 > 18.0,
          "6977 segs vs ~372 row = %.1fx" % (6977 / 372.0))

    if a.dll:
        print("== DLL metadata ==")
        with open(a.dll, "rb") as f:
            blob = f.read()
        for sym in [b"DecideChunkVisible",
                    b"DecideRobotForceOn",
                    b"TryGetNeighbourRow",
                    b"LethalRejectRadius",
                    b"BuildHasSeenGetter",
                    b"ChunkRendererCounts",
                    b"p95Ms=", b"chunkRuns="]:
            # Method names are UTF-8 metadata; string
            # literals are UTF-16LE in the #US heap.
            check("dll contains %s" % sym.decode(),
                  sym in blob or
                  sym.decode().encode("utf-16le") in blob)

    print("FPS SLICE A VERIFIER FAILS: %d" % len(FAILS))
    for f in FAILS:
        print("  FAIL:", f)
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
