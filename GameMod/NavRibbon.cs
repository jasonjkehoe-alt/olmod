using Overload;
using System;
using UnityEngine;

namespace GameMod
{
    // NavRibbon -- world-space route line, the second half of the
    // nav-aid design (spec ~/workspace/flight-video/
    // nav-ribbon-edge-arrow-spec-2026-12-10.md, SHA-256 c86e3210).
    //
    // Jason's go Dec 11, 2026 ~18:21 ("Build the ribbon"), after the
    // edge arrow's first visible flight (Dec 11 ~18:19): arrow seen,
    // verdict NOT USEFUL -- "hide to often and it never pointed to
    // any 'way' no guidice in what it was doing". The arrow's flaws
    // are design flaws for 6DOF, not bugs: screen-edge direction is
    // meaningless under arbitrary roll, on-screen hiding removes the
    // guidance exactly when every doorway looks alike, and it points
    // through walls (direction, not route). The ribbon answers all
    // three: a line IN THE WORLD, through the correct doorways,
    // followable like a road. NO on-screen hiding -- occlusion is
    // natural and the line is simply there when you look at the
    // corridor it threads.
    //
    // Route source: NavEdgeArrow's flight-proven pathfinding, shared,
    // not forked (tier a/b, goal key seg 752 / exit seg 775 no-bot,
    // is_guide_bot door flag, 0.5 s / segment-change recompute).
    // NavEdgeArrow.TryUpdateRoute owns goal + path; this file only
    // turns the segment chain into portal-centre points and draws
    // them. Unlike the arrow, the ribbon does NOT go dark outdoors:
    // the tier-b route crosses terrain (spawn->key len 119), and
    // Jason must be able to follow it through the Room 46 doorway.
    //
    // Rendering machinery: the GuidebotDebugBeams pattern (one
    // LineRenderer created once, repositioned in place, Sprites/
    // Default material, alpha blend, no cull, no depth WRITE) with
    // its OWN material instance so the ribbon never touches the
    // debug beams. GuidebotDebugBeams.Update itself has no caller
    // (spec finding) -- this ribbon's render path is wired for real:
    // NavEdgeArrowTicker.Update (created on StartLevel, DontDestroy-
    // OnLoad, the ticker that already polls F5 every frame) calls
    // NavRibbon.Tick() every frame. Proven in the verifier by source
    // reachability + DLL strings; the toggle/route log lines corner
    // any residual failure in one flight.
    //
    // Depth test: ON (spec: "occluded by geometry normally. Do not
    // render through walls"). _ZTest = 4 (LessEqual). The visible
    // stretch of line in the rooms you can see is the guidance; the
    // rest waits behind walls instead of X-raying through rock and
    // repeating the beeline's mistake in visual form. To flip to
    // through-wall X-ray, set _ZTest to 8 (Always) in EnsureLine --
    // one number, deliberately not a runtime toggle in v1.
    //
    // Width: 0.20 m (spec range 0.15-0.25; the debug route beam's
    // 0.035 m is speck-class -- the 2-3 px arrow lesson). At the
    // game's default 72-degree vertical FOV (DEFAULT_FOV[2],
    // decompile Viewer) and 1080p, 0.20 m subtends ~50 px at 3 m,
    // ~30 px at 5 m, ~15 px at 10 m, ~7 px at 20 m -- plainly
    // visible across a room without walling off the doorway view.
    // Colour cyan-white (spec), alpha 0.85: distinct from debug
    // green/magenta and from HUD enemy red.
    //
    // Points: ship nose (position + forward * 2 m, the
    // TeleportForward precedent) -> portal centre of every leg of
    // the route -> goal segment centre. Full route, not the spec's
    // 8-portal cap: with depth test ON the beyond-wall stretch is
    // invisible anyway, and a line that ENDS mid-route would repeat
    // the arrow's "no way" complaint. A leg with no shared portal
    // (warp leg) TRUNCATES the line there -- never a straight jump
    // through rock (the no-path rule, applied per leg). No path at
    // all -> nothing shown.
    //
    // Toggle: F5 toggles arrow + ribbon together (spec decision,
    // Jason Dec 10 ~21:44), off by default. NavEdgeArrow.Toggle
    // hides the ribbon on toggle-off; Tick hides it whenever the
    // route is invalid.
    internal static class NavRibbon
    {
        // Metres. See header for the pixel proof; do not shrink
        // toward debug-beam thickness (0.035 m ~ 2.6 px at 10 m).
        private const float kRibbonWidth = 0.20f;
        private static readonly Color kRibbonColor =
            new Color(0.35f, 0.95f, 1.0f, 0.85f);
        private const float kAnchorForward = 2.0f;

        private static GameObject s_root;
        private static LineRenderer s_line;
        private static Material s_material;
        // Route identity the current points were built for; rebuild
        // only when it changes (anchor point still tracks the nose
        // every frame).
        private static string s_routeKey = null;
        private static bool s_shownLogged = false;
        private static bool s_hiddenLogged = false;

        // Called every frame by NavEdgeArrowTicker.Update. Cheap
        // no-op while toggled off (one bool check + hide-once).
        internal static void Tick()
        {
            try
            {
                if (!NavEdgeArrow.Enabled)
                {
                    Hide();
                    return;
                }
                int[] path;
                int len;
                int goalSeg;
                int tier;
                int generation;
                if (!NavEdgeArrow.TryUpdateRoute(out path, out len,
                        out goalSeg, out tier, out generation) || len < 2)
                {
                    Hide();
                    LogHidden();
                    return;
                }
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null || ship.transform == null)
                {
                    Hide();
                    return;
                }
                EnsureLine();
                if (s_line == null)
                    return;
                // Route identity: level generation + goal/tier/len +
                // a hash of the whole segment chain, so a mid-route
                // change (forcefield drops, tier flips) rebuilds
                // even when the first leg is unchanged, and a level
                // change never reuses stale portal centres.
                int hash = 17;
                for (int i = 0; i < len; i++)
                    hash = hash * 31 + path[i];
                string key = generation + "|" + goalSeg + "|" + tier +
                    "|" + len + "|" + hash;
                if (key != s_routeKey)
                {
                    s_routeKey = key;
                    RebuildPoints(path, len, goalSeg, tier);
                }
                // Anchor tracks the nose every frame; the portal
                // centres are static for a given route.
                if (s_line.positionCount > 0)
                    s_line.SetPosition(0, ship.transform.position +
                        ship.transform.forward * kAnchorForward);
                s_line.enabled = s_line.positionCount >= 2;
                if (s_line.enabled)
                    LogShown(goalSeg, tier, len);
                else
                    LogHidden();
            }
            catch (Exception ex)
            {
                Debug.Log("[NavRibbon] tick failed: " + ex.ToString());
            }
        }

        internal static void Hide()
        {
            try
            {
                if (s_line != null)
                    s_line.enabled = false;
            }
            catch (Exception) { }
            s_routeKey = null;
            s_shownLogged = false;
        }

        // Points: [0] anchor placeholder (set per-frame in Tick),
        // [1..] portal centre per leg, final point goal centre.
        // Truncates at the first leg with no shared portal.
        private static void RebuildPoints(int[] path, int len,
            int goalSeg, int tier)
        {
            // Upper bound: anchor + (len-1) portal centres + goal.
            Vector3[] points = new Vector3[len + 1];
            int count = 1; // anchor slot
            bool truncated = false;
            for (int i = 0; i + 1 < len; i++)
            {
                Vector3 centre;
                if (!NavEdgeArrow.TryPortalCentre(path[i], path[i + 1],
                        out centre))
                {
                    truncated = true;
                    break;
                }
                points[count++] = centre;
            }
            if (!truncated)
            {
                Vector3 goalCentre;
                if (TrySegmentCentre(goalSeg, out goalCentre))
                    points[count++] = goalCentre;
            }
            s_line.positionCount = count;
            for (int i = 1; i < count; i++)
                s_line.SetPosition(i, points[i]);
            Debug.Log("[NavRibbon] route drawn points=" + count +
                " goal=" + goalSeg + " tier=" + (tier == 1 ? "a" : "b") +
                " len=" + len + " width=" +
                kRibbonWidth.ToString("F2") +
                (truncated ? " truncated=no-shared-portal" : ""));
            s_shownLogged = true;
            s_hiddenLogged = false;
        }

        private static bool TrySegmentCentre(int seg, out Vector3 centre)
        {
            centre = Vector3.zero;
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return false;
                if (seg < 0 || seg >= ld.Segments.Length)
                    return false;
                centre = ld.Segments[seg].Center;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void LogShown(int goalSeg, int tier, int len)
        {
            // RebuildPoints already logs the route on every route
            // change; this covers re-show after a hidden stretch
            // with an unchanged route key.
            if (s_shownLogged)
                return;
            s_shownLogged = true;
            s_hiddenLogged = false;
            Debug.Log("[NavRibbon] route shown goal=" + goalSeg +
                " tier=" + (tier == 1 ? "a" : "b") + " len=" + len);
        }

        private static void LogHidden()
        {
            if (s_hiddenLogged)
                return;
            s_hiddenLogged = true;
            s_shownLogged = false;
            Debug.Log("[NavRibbon] route hidden (no path)");
        }

        private static void EnsureLine()
        {
            if (s_root != null && s_line != null)
                return;
            EnsureMaterial();
            s_root = new GameObject("NavRibbon");
            UnityEngine.Object.DontDestroyOnLoad(s_root);
            s_line = s_root.AddComponent<LineRenderer>();
            s_line.useWorldSpace = true;
            s_line.positionCount = 0;
            s_line.startColor = kRibbonColor;
            s_line.endColor = kRibbonColor;
            s_line.startWidth = kRibbonWidth;
            s_line.endWidth = kRibbonWidth;
            ((Renderer)s_line).material = s_material;
            s_line.enabled = false;
        }

        // Own material instance, GuidebotDebugBeams settings plus
        // explicit depth test ON (_ZTest 4 = LessEqual; set 8 =
        // Always for through-wall X-ray -- see header).
        private static void EnsureMaterial()
        {
            if (s_material != null)
                return;
            Shader shader = Shader.Find("Sprites/Default") ??
                Shader.Find("Hidden/Internal-Colored");
            s_material = new Material(shader);
            s_material.name = "NavRibbonMaterial";
            s_material.SetInt("_SrcBlend", 5);
            s_material.SetInt("_DstBlend", 10);
            s_material.SetInt("_Cull", 0);
            s_material.SetInt("_ZWrite", 0);
            s_material.SetInt("_ZTest", 4);
        }
    }
}
