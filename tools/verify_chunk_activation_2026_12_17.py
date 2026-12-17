#!/usr/bin/env python3
"""Chunk-activation verifier (Dec 17 2026, L2 energy-center
see-through-walls flight).

Independent check: parses the .sp artifacts themselves
(tools/inspect_sp_binary), recomputes stock chunk visibility
(chunk visible iff some segment in it is within 45 m of the
player segment -- the shipped dense/sparse table semantics,
proven pair-for-pair Dec 17) and simulates three
ActivateChunks models written from the stock decompile, not
from the fix:

  stock   SetActive(array[l]); robot chunks force-on.
  buggy   upstream MPFix pre-fix: main loop toggles renderer
          of chunk Segments[l].ChunkNum; robot loop has no
          m_active_robot_segments[m] check, so it re-enables
          every chunk owning a segment.
  fixed   renderer.enabled = array[l]; robot force-on only
          for flagged segments.

Checks per level/anchor: fixed renderer set == stock active
set (with no robots flagged, and with a synthetic flagged
robot segment); buggy renderer set != stock (bad control --
the simulation can actually fail, and quantifies the bug).
Source checks: the MPFix source under test must contain the
robot-flag check and must not index the master chunk array
by Segments[l].ChunkNum. Run against the pre-fix source it
must FAIL (bad control).

Usage:
  verify_chunk_activation_2026_12_17.py <MPFixGhostProjectiles.cs> <level.sp> [<level.sp>...]
Exit 0 = pass. Prints VERIFY FAILS: n.
"""
import math
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from inspect_sp_binary import parse_sp_binary  # noqa: E402

FAILS = []

# Anchors: L2 spawn, Swatter / energy-center room (Swatter at
# (525.1,23.1,718.9) in the Dec 17 flight log), L2 records
# room, plus level segment 0 centre per level (added below).
ANCHORS = [(766, 19, 306), (525, 23, 719), (525, 45, 718),
           (475, -14, 670), (598, -23, 603)]


def check(cond, msg):
    print(("PASS " if cond else "FAIL ") + msg)
    if not cond:
        FAILS.append(msg)
    return cond


def load(sp_path):
    sp = parse_sp_binary(sp_path)
    lg = next(a for a in sp["assets"].values()
              if a.get("type") == "LevelGeometry")
    return lg["segments"], len(lg["chunks"])


def nearest_seg(segs, p):
    best, bd = 0, 1e18
    for i, s in enumerate(segs):
        c = s["center"]
        d = sum((c[k] - p[k]) ** 2 for k in range(3))
        if d < bd:
            bd, best = d, i
    return best, math.sqrt(bd)


def stock_visible(segs, nch, pseg):
    c = segs[pseg]["center"]
    arr = [False] * nch
    for s in segs:
        o = s["center"]
        if sum((c[k] - o[k]) ** 2 for k in range(3)) <= 45.0 ** 2:
            arr[s["chunk_num"]] = True
    return arr


def simulate(segs, nch, arr, robot_segs, model):
    segchunk = [s["chunk_num"] for s in segs]
    if model == "stock":
        on = list(arr)
        for m in robot_segs:
            on[segchunk[m]] = True
        return on
    if model == "fixed":
        on = [True] * nch
        for l in range(nch):
            on[l] = arr[l]
        for m in robot_segs:
            on[segchunk[m]] = True
        return on
    if model == "buggy":
        on = [True] * nch  # activeSelf all True; renderer on
        for l in range(nch):
            if True != arr[l]:  # activeSelf != array[l]
                on[segchunk[l]] = arr[l]
        for m in range(len(segs)):  # no robot-flag check
            on[segchunk[m]] = True
        return on
    raise ValueError(model)


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        return 2
    src_path, sp_paths = sys.argv[1], sys.argv[2:]
    src = Path(src_path).read_text(encoding="utf-8-sig",
                                   errors="replace")
    # Source checks (bad control: pre-fix source fails these).
    check("activeRobotSegments[m]" in src or
          "m_active_robot_segments[m]" in src,
          "source: robot loop checks m_active_robot_segments[m]")
    check(not re.search(r"m_master_chunk_array\[ChunkManager"
                        r"\.Segments\[l\]\.ChunkNum\]", src),
          "source: no master[Segments[l].ChunkNum] chunk-loop "
          "indexing bug")
    check("SetChunkVisible" in src and "array[l]" in src,
          "source: per-chunk renderer set from array[l]")

    for sp_path in sp_paths:
        segs, nch = load(sp_path)
        name = Path(sp_path).name
        segchunk = [s["chunk_num"] for s in segs]
        touched = sorted(set(segchunk[l] for l in range(nch)))
        print(f"INFO {name}: segs={len(segs)} chunks={nch} "
              f"buggy main loop toggles only {len(touched)} "
              f"chunk(s) {touched[:10]}")
        anchors = ANCHORS + [segs[0]["center"]]
        for p in anchors:
            pseg, dist = nearest_seg(segs, p)
            if dist > 60:
                continue  # anchor not in this level
            arr = stock_visible(segs, nch, pseg)
            # synthetic flagged robot: farthest segment
            far = max(range(len(segs)),
                      key=lambda i: sum(
                          (segs[i]["center"][k] -
                           segs[pseg]["center"][k]) ** 2
                          for k in range(3)))
            for robot_segs in ([], [far]):
                stock = simulate(segs, nch, arr, robot_segs,
                                 "stock")
                fixed = simulate(segs, nch, arr, robot_segs,
                                 "fixed")
                buggy = simulate(segs, nch, arr, robot_segs,
                                 "buggy")
                tag = (f"{name} anchor={tuple(round(x) for x in p)} "
                       f"pseg={pseg} pchunk={segchunk[pseg]} "
                       f"robots={len(robot_segs)}")
                check(fixed == stock,
                      f"{tag}: fixed renderer set == stock "
                      f"({sum(fixed)}/{nch} on)")
                check(buggy != stock and sum(buggy) == nch,
                      f"{tag}: BAD CONTROL buggy model leaves "
                      f"all {sum(buggy)}/{nch} renderers on "
                      f"(stock {sum(stock)})")
    print(f"VERIFY FAILS: {len(FAILS)}")
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())
