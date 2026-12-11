#!/usr/bin/env python3
"""verify_nav_arrow_render.py -- NavEdgeArrow render-path verifier (Dec 11, 2026).

Diagnosis: ~/workspace/flight-video/nav-arrow-render-diagnosis-2026-12-11.md
Root cause: UIManager.DrawSpriteUIRotated multiplies w/h by the sprite's
atlas size (decompile DrawSpriteUIRotated: w *= m_sprite_size[tex].x).
Sprite 81 is 29x53 atlas px (InitAtlas0: m_coordinates[81] width 29,
height 53). UI space is 1280x768 (SIDE_OFFSET 640, TOP_OFFSET 384).
Old kChevronSize 0.02 -> full extent 1.16 x 2.12 UI units = 2-3 px speck.
Control: HOLOGUIDE wheel draws sprite 81 at 0.12 (decompile:145368).

Checks (staged source + staged DLL, live DLL as failing control):
 1. kChevronSize parsed from source; full extent >= 12 x 24 UI units.
 2. Draw reachability in source: HarmonyPatch UIElement.DrawHUD postfix
    calls NavEdgeArrow.Draw(); Draw() calls DrawSpriteUIRotated with
    kChevronSize; on-screen hiding gate present in TryProjectTarget.
 3. Staged DLL artifact: metadata strings DrawSpriteUIRotated /
    NavEdgeArrow / "arrow drawn" present; float32 kChevronSize pattern
    present in IL bytes.
 4. Live DLL control: "arrow drawn" absent; old size 0.02 extent fails
    the visibility threshold (the flight symptom, reproduced in numbers).
 5. Clamp/hiding truth table reimplementing TryProjectTarget math:
    on-screen hide, right/top clamp to ring, behind flip, dead-behind up.

Flight-only remainder (cannot be proven headless): the quad actually
presenting on Jason's display at the clamped edge position.
"""
import re, struct, sys

SPRITE_W, SPRITE_H = 29, 53          # InitAtlas0 m_coordinates[81]
UI_W, UI_H = 1280.0, 768.0           # SIDE_OFFSET 640, TOP_OFFSET 384
EDGE_MARGIN = 28.0                   # kEdgeMargin in source
MIN_W, MIN_H = 12.0, 24.0            # visibility floor, UI units

fails = []
def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name + ("  " + detail if detail else ""))
    if not ok:
        fails.append(name)

def extent(size):
    return 2 * size * SPRITE_W, 2 * size * SPRITE_H

def project(vx, vy, vz):
    """Mirror of TryProjectTarget (NavEdgeArrow.cs). Returns (uiPos, hide)."""
    ox, oy = vx - 0.5, vy - 0.5
    behind = vz <= 0
    if behind:
        ox, oy = -ox, -oy
    half_w, half_h = UI_W / 2, UI_H / 2
    ux, uy = ox * UI_W, -oy * UI_H
    if not behind and abs(ux) <= half_w - EDGE_MARGIN and abs(uy) <= half_h - EDGE_MARGIN:
        return None, True
    if abs(ux) < 0.0001 and abs(uy) < 0.0001:
        ux, uy = 0.0, -1.0
    s = min((half_w - EDGE_MARGIN) / abs(ux) if ux else 1e9,
            (half_h - EDGE_MARGIN) / abs(uy) if uy else 1e9)
    return (ux * s, uy * s), False

def main():
    src_path = sys.argv[1] if len(sys.argv) > 1 else r"D:\phase2b4-doorprop-wt\GameMod\NavEdgeArrow.cs"
    dll_path = sys.argv[2] if len(sys.argv) > 2 else r"D:\phase2b4-doorprop-wt\GameMod\bin\Release\GameMod.dll"
    live_path = sys.argv[3] if len(sys.argv) > 3 else r"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll"
    src = open(src_path, encoding="ascii", errors="replace").read()

    m = re.search(r"kChevronSize\s*=\s*([0-9.]+)f", src)
    check("source kChevronSize present", bool(m))
    size = float(m.group(1)) if m else 0.0
    w, h = extent(size)
    check("chevron extent visible", w >= MIN_W and h >= MIN_H,
          "size=%.2f extent=%.1fx%.1f UI units (floor %.0fx%.0f)" % (size, w, h, MIN_W, MIN_H))

    check("DrawHUD harmony patch", '[HarmonyPatch(typeof(UIElement), "DrawHUD")]' in src)
    check("postfix calls Draw()", "NavEdgeArrow.Draw();" in src)
    check("Draw calls DrawSpriteUIRotated(kChevronSize)",
          bool(re.search(r"DrawSpriteUIRotated\(uiPos, kChevronSize, kChevronSize", src)))
    check("hiding gate present", "target on screen: hide the arrow" in src)
    check("draw transition log present", "arrow drawn uiPos=" in src)

    dll = open(dll_path, "rb").read()
    for s in (b"DrawSpriteUIRotated", b"NavEdgeArrow"):
        check("staged DLL contains " + s.decode(), s in dll)
    check("staged DLL contains draw log string", "arrow drawn".encode("utf-16-le") in dll)
    pat = struct.pack("<f", size)
    check("staged DLL IL float size pattern", pat in dll,
          "float32 %.2f occurrences=%d" % (size, dll.count(pat)))

    live = open(live_path, "rb").read()
    check("live control: no draw log string", "arrow drawn".encode("utf-16-le") not in live)
    lw, lh = extent(0.02)
    check("live control: old 0.02 extent fails visibility", lw < MIN_W and lh < MIN_H,
          "old extent=%.2fx%.2f UI units (~2-3 px at 1080p)" % (lw, lh))
    check("live control: DrawSpriteUIRotated present (draw ran, speck-sized)",
          b"DrawSpriteUIRotated" in live)

    cases = [
        ("on-screen centre hides", (0.5, 0.5, 5.0), None),
        ("off right clamps x=612", (1.4, 0.5, 5.0), (612.0, 0.0)),
        ("off top clamps y=-356", (0.5, 1.4, 5.0), (0.0, -356.0)),
        ("behind-right flips to left edge", (0.9, 0.5, -5.0), (-612.0, 0.0)),
        ("dead behind points up", (0.5, 0.5, -5.0), (0.0, -356.0)),
    ]
    for name, vp, want in cases:
        got, hide = project(*vp)
        if want is None:
            check("clamp: " + name, hide)
        else:
            ok = (not hide and abs(got[0] - want[0]) < 0.6 and abs(got[1] - want[1]) < 0.6)
            check("clamp: " + name, ok, "got=%s want=%s" % (got, want))

    print("RESULT: %s (%d failures)" % ("PASS" if not fails else "FAIL", len(fails)))
    return 1 if fails else 0

if __name__ == "__main__":
    sys.exit(main())
