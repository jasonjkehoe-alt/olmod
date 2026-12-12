#!/usr/bin/env python3
"""verify_nav_ribbon.py -- NavRibbon build verifier (Dec 11, 2026).

Jason's go Dec 11 ~18:21: build the ribbon. The edge arrow flew
visible Dec 11 ~18:19 and was judged not useful (hides too often,
no "way" guidance). Ribbon = world-space route line through the
correct doorways on NavEdgeArrow's flight-proven pathfinding.

Checks (staged source + staged DLL, live DLL as control):
 1. Width floor in pixels: kRibbonWidth parsed from NavRibbon.cs;
    rendered width at 3/5/10/20 m, default 72-deg vertical FOV
    (DEFAULT_FOV[2] in the decompile), 1080p. Floors chosen so a
    debug-beam-thickness line (0.035 m) FAILS -- the 2-3 px arrow
    lesson applied to a world-space line.
 2. Render-path reachability in source: NavEdgeArrowTicker.Update
    calls NavRibbon.Tick() (the GuidebotDebugBeams.Update no-caller
    pattern is the failure this guards); Toggle hides the ribbon;
    Tick calls NavEdgeArrow.TryUpdateRoute (shared pathfinding, no
    forked BFS in NavRibbon.cs); csproj compiles NavRibbon.cs.
 3. No on-screen hiding: NavRibbon.cs contains no
    WorldToViewportPoint / projection gate. Depth test ON:
    _ZTest 4 in source. Off by default: NavEdgeArrow.Enabled=false.
 4. Staged DLL artifact: metadata strings NavRibbon / TryUpdateRoute
    / LineRenderer present; "route drawn" UTF-16 log string present;
    float32 kRibbonWidth pattern present in IL bytes.
 5. Live DLL control: NavRibbon and "route drawn" ABSENT (ribbon
    does not exist live); NavEdgeArrow present (control is the real
    live build, not a random file).
 6. Route geometry mirror of RebuildPoints: synthetic spawn->key
    chain, len 119 (the Dec 11 flight-log tier=b route length),
    portal centres on a bent route; points = anchor + 118 portal
    centres + goal centre, every consecutive pair spans exactly one
    path leg (no rock-cutting skip). Warp-leg case: a leg with no
    shared portal truncates the line there. No-path case: no points.
 7. Toggle/no-path truth table mirror of Tick: off->hidden,
    on+route->shown, on+no-path->hidden, on+outdoor-route->shown
    (ribbon does not go dark in terrain), goal-reached->hidden.

Flight-only remainder (cannot be proven headless): the line
actually presenting in Jason's rooms at 0.20 m, following it
through the Room 46 doorway outdoors, and whether it reads as a
"way" where the arrow did not. The toggle/route log lines corner
any failure to presentation vs route in one flight.
"""
import math, re, struct, sys

FOV_DEG = 72.0          # DEFAULT_FOV[2], decompile Viewer
SCREEN_H = 1080.0
WIDTH_FLOORS = [(3.0, 40.0), (5.0, 24.0), (10.0, 12.0), (20.0, 6.0)]

fails = []
def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name + ("  " + detail if detail else ""))
    if not ok:
        fails.append(name)

def width_px(width_m, dist_m):
    return width_m / (2.0 * dist_m * math.tan(math.radians(FOV_DEG / 2.0))) * SCREEN_H

def build_points(path, portal_centres, goal_centre):
    """Mirror of NavRibbon.RebuildPoints point sequence.
    portal_centres: dict (from,to) -> centre or None (no shared portal).
    Returns (points, truncated). Point 0 is the anchor placeholder."""
    points = ["ANCHOR"]
    truncated = False
    for i in range(len(path) - 1):
        c = portal_centres.get((path[i], path[i + 1]))
        if c is None:
            truncated = True
            break
        points.append(c)
    if not truncated and goal_centre is not None:
        points.append(goal_centre)
    return points, truncated

def tick_shows(enabled, route_valid, path_len, outdoors, goal_reached):
    """Mirror of NavRibbon.Tick show/hide decision. Outdoors does
    not hide the ribbon (unlike the arrow's dark gate)."""
    if not enabled:
        return False
    if goal_reached or not route_valid or path_len < 2:
        return False
    return True

def main():
    wt = sys.argv[1] if len(sys.argv) > 1 else r"D:\nav-ribbon-wt"
    dll_path = sys.argv[2] if len(sys.argv) > 2 else wt + r"\GameMod\bin\Release\GameMod.dll"
    live_path = sys.argv[3] if len(sys.argv) > 3 else \
        r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
    ribbon = open(wt + r"\GameMod\NavRibbon.cs", encoding="ascii", errors="replace").read()
    arrow = open(wt + r"\GameMod\NavEdgeArrow.cs", encoding="ascii", errors="replace").read()
    csproj = open(wt + r"\GameMod\GameMod.csproj", encoding="ascii", errors="replace").read()

    # 1. width floor
    m = re.search(r"kRibbonWidth\s*=\s*([0-9.]+)f", ribbon)
    check("source kRibbonWidth present", bool(m))
    width = float(m.group(1)) if m else 0.0
    for dist, floor in WIDTH_FLOORS:
        px = width_px(width, dist)
        check("width visible at %.0f m" % dist, px >= floor,
              "width=%.2f m -> %.1f px at 1080p/FOV72 (floor %.0f px)" % (width, px, floor))
    check("control: debug-beam 0.035 m fails 10 m floor",
          width_px(0.035, 10.0) < 12.0,
          "0.035 m -> %.1f px at 10 m" % width_px(0.035, 10.0))

    # 2. reachability / shared pathfinding
    check("ticker calls NavRibbon.Tick()", "NavRibbon.Tick();" in arrow)
    check("toggle hides ribbon", "NavRibbon.Hide();" in arrow)
    check("Tick uses shared TryUpdateRoute", "NavEdgeArrow.TryUpdateRoute(" in ribbon)
    check("no forked BFS in NavRibbon", "FindShortestPath" not in ribbon)
    check("csproj compiles NavRibbon.cs", '<Compile Include="NavRibbon.cs" />' in csproj)
    check("route API present in arrow", "internal static bool TryUpdateRoute(" in arrow)
    check("outdoor route kept (no ClearTarget in dark branch)",
          "do NOT ClearTarget" in arrow)

    # 3. no hiding, depth on, off default
    check("no on-screen hiding gate", "WorldToViewportPoint" not in ribbon)
    check("depth test ON (_ZTest 4)", 'SetInt("_ZTest", 4)' in ribbon)
    check("own material instance", '"NavRibbonMaterial"' in ribbon)
    check("off by default", "public static bool Enabled = false;" in arrow)
    check("route drawn log present", "route drawn points=" in ribbon)
    check("anchor is nose + forward*2", "kAnchorForward = 2.0f" in ribbon)

    # 4. staged DLL
    dll = open(dll_path, "rb").read()
    for s in (b"NavRibbon", b"TryUpdateRoute", b"LineRenderer"):
        check("staged DLL contains " + s.decode(), s in dll)
    check("staged DLL contains route log string",
          "route drawn".encode("utf-16-le") in dll)
    pat = struct.pack("<f", width)
    check("staged DLL IL float width pattern", pat in dll,
          "float32 %.2f occurrences=%d" % (width, dll.count(pat)))

    # 5. live control
    live = open(live_path, "rb").read()
    check("live control: NavRibbon absent", b"NavRibbon" not in live)
    check("live control: no route log string",
          "route drawn".encode("utf-16-le") not in live)
    check("live control: NavEdgeArrow present (real live build)",
          b"NavEdgeArrow" in live)

    # 6. route geometry: spawn->key len 119 chain (flight-log tier=b)
    path = list(range(220, 220 + 119))          # 119 segments, 118 legs
    centres = {}
    for i in range(len(path) - 1):
        # bent route: portal centres snake in x/z so a rock-cutting
        # straight line would be visibly different from the sequence
        centres[(path[i], path[i + 1])] = (
            float(i), 30.0 + (i % 7), float((i * i) % 50))
    pts, trunc = build_points(path, centres, (736.7, 37.0, 420.5))
    check("len-119 route: point count", len(pts) == 1 + 118 + 1 and not trunc,
          "points=%d (anchor + 118 portals + goal)" % len(pts))
    check("len-119 route: portal sequence matches path legs",
          all(pts[i + 1] == centres[(path[i], path[i + 1])] for i in range(118)))
    check("len-119 route: ends at goal centre", pts[-1] == (736.7, 37.0, 420.5))
    # warp leg truncates, never jumps through rock
    centres2 = dict(centres)
    centres2[(path[40], path[41])] = None
    pts2, trunc2 = build_points(path, centres2, (736.7, 37.0, 420.5))
    check("warp leg truncates line", trunc2 and len(pts2) == 1 + 40,
          "points=%d, goal centre not appended" % len(pts2))
    # short route
    pts3, trunc3 = build_points([10, 11], {(10, 11): (1.0, 2.0, 3.0)}, (4.0, 5.0, 6.0))
    check("short route points", pts3 == ["ANCHOR", (1.0, 2.0, 3.0), (4.0, 5.0, 6.0)]
          and not trunc3)

    # 7. truth table
    cases = [
        ("off + route -> hidden", (False, True, 119, False, False), False),
        ("on + route indoors -> shown", (True, True, 119, False, False), True),
        ("on + route outdoors -> shown (no dark gate)", (True, True, 119, True, False), True),
        ("on + no path -> hidden", (True, False, 0, False, False), False),
        ("on + goal reached -> hidden", (True, False, 0, False, True), False),
        ("on + len<2 -> hidden", (True, True, 1, False, False), False),
    ]
    for name, args, want in cases:
        check("truth: " + name, tick_shows(*args) == want)

    print("RESULT: %s (%d failures)" % ("PASS" if not fails else "FAIL", len(fails)))
    return 1 if fails else 0

if __name__ == "__main__":
    sys.exit(main())
