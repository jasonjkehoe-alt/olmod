using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // NavEdgeArrow -- edge-of-screen navigation arrow, v1 (indoor-only).
    //
    // Jason's call, Dec 10, 2026 evening ("Arrow-first gets something
    // flyable sooner"). Spec:
    // ~/workspace/flight-video/nav-ribbon-edge-arrow-spec-2026-12-10.md
    // (SHA-256 c86e3210). This build is the ARROW ONLY -- the ribbon is a
    // separate later job and is not built here.
    //
    // What it does: while toggled on, it projects the NEXT PORTAL on the
    // player's path to the goal onto the screen; when the portal is
    // off-screen (or behind the ship) it draws a chevron (sprite 81)
    // clamped to a ring around the screen edge, pointing outward toward
    // the portal. When the portal is on-screen the arrow hides. When
    // there is no path it shows NOTHING -- never a straight-line arrow
    // through rock (the no-path rule; the beeline's failure in Flights
    // 15/16 is what this rule exists to prevent).
    //
    // Activation (scope update, Jason Dec 10 ~21:44): TOGGLE on/off on
    // F5 -- press once to show, press again to hide. The same single
    // F5 toggle will control the ribbon when it is built later. This
    // supersedes the build prompt's always-on activation. Off by default
    // until the player presses F5.
    //
    // F5 CONFLICT (verified on disk, decompile): F5 is the game's own
    // default binding for CCInput.RECENTER_VR (index 32) and
    // CCInput.MENU_RECENTER (index 53). On a desktop non-VR setup both
    // are effectively no-ops, so pressing F5 toggles the arrow and
    // recenters nothing visible -- but it IS a shared key. Flight check:
    // confirm nothing unexpected happens on F5; Jason can split the keys
    // later if he wants. (The spec's suggested check,
    // MPAudioTaunts.IsKeyCodeAlreadyUsed, only checks OLMod's own audio
    // taunt keybinds, not the game's CCInput defaults -- the decompile
    // defaults table is the real check, and it finds the conflict.)
    //
    // Citations (all verified on disk before building):
    // - HUD hook: [HarmonyPatch(typeof(UIElement), "DrawHUD")] Postfix,
    //   the HUDVelocity.cs precedent.
    // - Chevron: UIManager.DrawSpriteUIRotated(..., 81), sprite 81 proven
    //   twice as a rotatable arrow (HOLOGUIDE wheel, decompile:145368;
    //   MPTeamsEnemyArrow.cs). Rotation formula is the wheel's own
    //   calibration: rotation = phi + PI/2 where phi = atan2(dx, -dy)
    //   makes sprite 81 point along UI direction (dx, dy); the team
    //   arrow confirms it (rotation 3*PI/2 = 4.712389f points straight
    //   down, MPTeamsEnemyArrow.cs:15-21).
    // - Projection: Camera.main.WorldToViewportPoint. CORRECTION to the
    //   spec: its flare citation (decompile:9026) is ProFlareBatch's own
    //   GameCamera field, not the gameplay camera. The gameplay camera
    //   is Camera.main (game use: decompile:37704, :54979; OLMod use:
    //   HostageBillboard.cs, LiveLightProbe.cs, SkyFarClip.cs). Same
    //   WorldToViewportPoint call, correct camera.
    // - Path: Pathfinding.FindShortestPath with the IndoorBfsDistance
    //   blocking pattern (GuidebotSteering.cs:842-885) but a REAL int[1000]
    //   path buffer instead of null, and is_guide_bot: FALSE -- this is
    //   the PLAYER's path, so doors the player cannot use must not be
    //   traversed (FindShortestPath skips RobotCanUse=false doors when
    //   is_guide_bot is false, decompile FindShortestPath body).
    // - Next portal: GetPortalCentre (GuidebotSteering.cs:4412-4458).
    //   It is a PRIVATE static method of
    //   Robot_DoPathfindMovement_GuidebotSteering, so it is reached by
    //   reflection (the LaserLookSound precedent for private members),
    //   fail-open: if reflection fails the arrow hides. Its body never
    //   reads its Robot parameter, so null is safe. Path order is
    //   start->end (StorePath1, decompile:71195), so path[0] is the
    //   player's segment and the next leg is path[0] -> path[1].
    // - Goal: the existing GuideBot goal logic, read not picked
    //   (Robot.m_guidebot_goal_segment, falling back to
    //   m_guidebot_special_goal_segment, GuidebotSteering.cs:1332-1335;
    //   parked-bot fallback via Robot.FindNextGuidebotObjective,
    //   decompile:92811). Player picks goals via the stock HOLOGUIDE
    //   wheel -- no new goal UI.
    // - UI coordinates are centre-relative, y down, in the game's own
    //   units (SCREEN_CENTER = Vector2.zero, decompile:129872; edges
    //   UIManager.UI_LEFT/UI_RIGHT/UI_TOP/UI_BOTTOM). Viewport->UI:
    //   uiX = (vp.x - 0.5) * uiWidth, uiY = (0.5 - vp.y) * uiHeight.
    // - Ticker shape: GuidebotDebugBeamsTicker / LiveLightProbeTicker
    //   (StartLevel postfix, DontDestroyOnLoad, Input.GetKeyDown poll).
    //
    // What this build deliberately does NOT do: no ribbon (separate job),
    // no pathfinding change (the 266-269 pocket stall and the
    // terrain->indoor BFS gap are separate jobs -- this arrow DISPLAYS
    // the path, it does not fix it), no GuideBot change, no converter /
    // .sp / .zip / poc change, no deploy.
    internal static class NavEdgeArrow
    {
        public static bool Enabled = false;

        private const int kChevronSprite = 81;
        private const float kChevronSize = 0.02f;
        private const float kEdgeMargin = 28f;
        private const float kRecomputeInterval = 0.5f;
        private const int kPathBufferSize = 1000;
        private const float kMaxPathDistance = 9999f;

        private static GameObject s_tickerGo;
        private static LevelData s_level;
        private static int s_goalSeg = -1;
        private static int s_playerSeg = -1;
        private static readonly int[] s_path = new int[kPathBufferSize];
        private static int s_pathLen = 0;
        private static bool s_pathValid = false;
        private static Vector3 s_targetCentre = Vector3.zero;
        private static bool s_targetValid = false;
        private static float s_lastRecomputeTime = -9999f;
        private static bool s_parkedResolved = false;
        private static int s_parkedGoalSeg = -1;
        private static Camera s_camera;
        private static MethodInfo s_portalCentreMethod;
        private static bool s_portalCentreResolved;

        public static void Toggle()
        {
            Enabled = !Enabled;
            if (!Enabled)
                ClearTarget();
            Debug.Log("[NavEdgeArrow] nav arrow " + (Enabled ? "ON (F5 to turn off)" : "OFF"));
        }

        private static void ClearTarget()
        {
            s_pathValid = false;
            s_targetValid = false;
        }

        private static void ResetCache(LevelData ld)
        {
            s_level = ld;
            s_goalSeg = -1;
            s_playerSeg = -1;
            s_pathLen = 0;
            s_pathValid = false;
            s_targetValid = false;
            s_lastRecomputeTime = -9999f;
            s_parkedResolved = false;
            s_parkedGoalSeg = -1;
            s_camera = null;
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try
                {
                    EnsureTicker();
                }
                catch (Exception ex)
                {
                    Debug.Log("[NavEdgeArrow] level-load hook failed (fail open): " + ex.ToString());
                }
            }
        }

        private static void EnsureTicker()
        {
            if (s_tickerGo != null)
                return;
            s_tickerGo = new GameObject("NavEdgeArrowTicker");
            s_tickerGo.AddComponent<NavEdgeArrowTicker>();
            UnityEngine.Object.DontDestroyOnLoad(s_tickerGo);
            Debug.Log("[NavEdgeArrow] loaded -- F5 toggles the nav arrow (off by default). " +
                "Note: F5 is also the game's default RECENTER_VR / MENU_RECENTER key; " +
                "on desktop non-VR both are no-ops.");
        }

        // Polls F5 (toggle the arrow) every frame. Created on level load
        // by the StartLevel postfix; DontDestroyOnLoad so it survives
        // reloads. (Same ticker shape as GuidebotDebugBeams /
        // LiveLightProbe / SkyFarClip.)
        public class NavEdgeArrowTicker : MonoBehaviour
        {
            void Update()
            {
                try
                {
                    if (Input.GetKeyDown(KeyCode.F5))
                        Toggle();
                }
                catch (Exception ex)
                {
                    Debug.Log("[NavEdgeArrow] ticker failed: " + ex.ToString());
                }
            }
        }

        // The DrawHUD entry point. Cheap no-op when toggled off.
        internal static void Draw()
        {
            if (!Enabled)
                return;
            try
            {
                if (GameplayManager.IsMultiplayerActive)
                    return;
                if (GameManager.m_local_player != null && GameManager.m_local_player.m_spectator)
                    return;
                LevelData ld = GameManager.m_level_data;
                PlayerShip ship = GameManager.m_player_ship;
                if (ld == null || ship == null)
                    return;
                if (!object.ReferenceEquals(ld, s_level))
                    ResetCache(ld);
                if (s_camera == null)
                {
                    try { s_camera = Camera.main; } catch (Exception) { s_camera = null; }
                }
                if (s_camera == null)
                    return;

                int goalSeg = ResolveGoal();
                if (goalSeg < 0)
                {
                    ClearTarget();
                    return;
                }
                int playerSeg = PlayerSegment(ship);
                if (playerSeg < 0)
                {
                    ClearTarget();
                    return;
                }
                // Indoor-only v1: outdoors (terrain cube) the arrow goes
                // dark under the no-path rule.
                if (Robot_DoPathfindMovement_GuidebotSteering.IsTerrainCube(playerSeg))
                {
                    ClearTarget();
                    return;
                }
                if (playerSeg == goalSeg)
                {
                    // Goal reached: the parked-goal fallback must re-resolve
                    // the NEXT objective instead of caching this one forever.
                    s_parkedResolved = false;
                    ClearTarget();
                    return;
                }

                if (playerSeg != s_playerSeg || goalSeg != s_goalSeg ||
                    GameplayManager.m_total_time - s_lastRecomputeTime >= kRecomputeInterval)
                {
                    RecomputePath(playerSeg, goalSeg);
                }
                if (!s_pathValid || !s_targetValid)
                    return;

                Vector2 uiPos;
                float rotation;
                if (!TryProjectTarget(out uiPos, out rotation))
                    return;
                UIManager.DrawSpriteUIRotated(uiPos, kChevronSize, kChevronSize,
                    rotation, UIManager.m_col_ui4, 1f, kChevronSprite);
            }
            catch (Exception ex)
            {
                Debug.Log("[NavEdgeArrow] draw failed: " + ex.ToString());
            }
        }

        private static int PlayerSegment(PlayerShip ship)
        {
            try
            {
                MovingObject mo = ship.GetMovingObject();
                if (mo != null)
                {
                    int seg = mo.CurrentSegmentIndex;
                    if (seg >= 0)
                        return seg;
                }
            }
            catch (Exception) { }
            try
            {
                return ship.SegmentIndex;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        // Read the goal the GuideBot system already has; do not pick one.
        // Live fields first (bot active, or the player picked a wheel goal);
        // parked-bot fallback resolves the next objective ONCE per level so
        // FindNextGuidebotObjective (which fires GuidebotCommandAnalytics)
        // is never called every 0.5 s.
        private static int ResolveGoal()
        {
            try
            {
                int g = Robot.m_guidebot_goal_segment;
                if (g >= 0)
                {
                    s_parkedResolved = false;
                    return g;
                }
                g = Robot.m_guidebot_special_goal_segment;
                if (g >= 0)
                {
                    s_parkedResolved = false;
                    return g;
                }
            }
            catch (Exception) { }

            if (s_parkedResolved)
                return s_parkedGoalSeg;
            s_parkedResolved = true;
            s_parkedGoalSeg = -1;
            try
            {
                Robot bot = Robot.m_guidebot;
                if (bot == null)
                    return -1;
                int obj = Robot.FindNextGuidebotObjective(force_find: true);
                if (obj == 3)
                {
                    // FindSegmentContainingKey already stored the key
                    // segment in m_guidebot_special_goal_segment when
                    // the key is reachable.
                    s_parkedGoalSeg = Robot.m_guidebot_special_goal_segment;
                }
                else if (obj == 7)
                {
                    s_parkedGoalSeg = GameplayManager.GetBossOrReactorSeg();
                }
                else if (obj == 13)
                {
                    int seg1 = -1;
                    int seg2 = -1;
                    if (bot.FindSegmentContainingExit(ref seg1, ref seg2))
                        s_parkedGoalSeg = (seg1 >= 0) ? seg1 : seg2;
                }
                // 16/17 (surface / alien ship) and -1: no goal for v1.
            }
            catch (Exception ex)
            {
                Debug.Log("[NavEdgeArrow] goal resolve failed: " + ex.ToString());
            }
            return s_parkedGoalSeg;
        }

        // The player's path, with the IndoorBfsDistance blocking pattern
        // (GuidebotSteering.cs:842-885): active forcefield segments plus
        // all terrain cubes are blocked, then restored. Deltas from that
        // function: a REAL int[1000] path buffer instead of null, and
        // is_guide_bot FALSE (player path -- doors the player cannot use
        // must not be traversed).
        private static void RecomputePath(int playerSeg, int goalSeg)
        {
            s_playerSeg = playerSeg;
            s_goalSeg = goalSeg;
            s_lastRecomputeTime = GameplayManager.m_total_time;
            s_pathValid = false;
            s_targetValid = false;
            List<int> flipped = null;
            List<PathfindingType> orig = null;
            try
            {
                LevelData ld = GameManager.m_level_data;
                List<int> blocked = new List<int>(
                    Pathfinding_FindShortestPath_ForcefieldAware.ActiveForcefieldSegments());
                if (ld != null && ld.Segments != null)
                {
                    for (int i = 0; i < ld.Segments.Length; i++)
                    {
                        if (Robot_DoPathfindMovement_GuidebotSteering.IsTerrainCube(i))
                            blocked.Add(i);
                    }
                }
                Pathfinding_FindShortestPath_ForcefieldAware.BlockForcefieldSegments(
                    blocked, playerSeg, goalSeg, out flipped, out orig);
                Pathfinding_FindShortestPath_ForcefieldAware.s_ffPass2Guard = true;
                try
                {
                    int len;
                    float dist;
                    bool ok = Pathfinding.FindShortestPath(playerSeg, goalSeg, -1,
                        kMaxPathDistance, s_path, out len, out dist, false);
                    if (!ok || len < 2)
                        return; // NO PATH: draw nothing. Never fall back
                                // to the goal direction.
                    s_pathLen = len;
                    s_pathValid = true;
                }
                finally
                {
                    Pathfinding_FindShortestPath_ForcefieldAware.s_ffPass2Guard = false;
                }
                // Next portal on the path: leg path[0] (= playerSeg) ->
                // path[1]. StorePath1 orders the path start->end.
                Vector3 centre;
                if (!TryGetPortalCentre(s_path[0], s_path[1], out centre))
                    return; // no shared portal (e.g. warp leg): draw nothing.
                s_targetCentre = centre;
                s_targetValid = true;
            }
            catch (Exception ex)
            {
                Debug.Log("[NavEdgeArrow] path recompute failed: " + ex.ToString());
                s_pathValid = false;
                s_targetValid = false;
            }
            finally
            {
                Pathfinding_FindShortestPath_ForcefieldAware.RestoreForcefieldSegments(flipped, orig);
            }
        }

        // GetPortalCentre is a PRIVATE static method of
        // Robot_DoPathfindMovement_GuidebotSteering, so it is reached by
        // reflection (the LaserLookSound precedent for private members),
        // fail-open: if reflection fails the arrow hides. Its body never
        // reads its Robot parameter, so null is safe.
        private static bool TryGetPortalCentre(int fromSeg, int toSeg, out Vector3 centre)
        {
            centre = Vector3.zero;
            if (!s_portalCentreResolved)
            {
                s_portalCentreResolved = true;
                try
                {
                    s_portalCentreMethod = typeof(Robot_DoPathfindMovement_GuidebotSteering).GetMethod(
                        "GetPortalCentre", BindingFlags.NonPublic | BindingFlags.Static);
                    if (s_portalCentreMethod == null)
                        Debug.Log("[NavEdgeArrow] GetPortalCentre not found (reflection) -- arrow disabled");
                }
                catch (Exception ex)
                {
                    Debug.Log("[NavEdgeArrow] GetPortalCentre reflection failed: " + ex.ToString());
                    s_portalCentreMethod = null;
                }
            }
            if (s_portalCentreMethod == null)
                return false;
            try
            {
                object[] args = new object[] { null, fromSeg, toSeg, Vector3.zero };
                bool ok = (bool)s_portalCentreMethod.Invoke(null, args);
                if (ok)
                    centre = (Vector3)args[3];
                return ok;
            }
            catch (Exception ex)
            {
                Debug.Log("[NavEdgeArrow] GetPortalCentre invoke failed: " + ex.ToString());
                return false;
            }
        }

        // Project the cached portal centre to UI space, flip behind-camera
        // points, clamp to the screen-edge ring, and compute the chevron
        // rotation. Returns false when there is nothing to draw (target on
        // screen -- the arrow hides).
        private static bool TryProjectTarget(out Vector2 uiPos, out float rotation)
        {
            uiPos = Vector2.zero;
            rotation = 0f;
            if (s_camera == null)
                return false;
            Vector3 vp = s_camera.WorldToViewportPoint(s_targetCentre);
            float ox = vp.x - 0.5f;
            float oy = vp.y - 0.5f;
            bool behind = vp.z <= 0f;
            if (behind)
            {
                // WorldToViewportPoint mirrors behind-camera points through
                // the centre; negate the offset BEFORE clamping or the
                // arrow points the wrong way (the classic edge-arrow bug).
                ox = -ox;
                oy = -oy;
            }
            float uiW = UIManager.UI_RIGHT - UIManager.UI_LEFT;
            float uiH = UIManager.UI_BOTTOM - UIManager.UI_TOP;
            float halfW = uiW * 0.5f;
            float halfH = uiH * 0.5f;
            float ux = ox * uiW;
            float uy = -oy * uiH;
            if (!behind && Mathf.Abs(ux) <= halfW - kEdgeMargin &&
                Mathf.Abs(uy) <= halfH - kEdgeMargin)
            {
                return false; // target on screen: hide the arrow.
            }
            // Clamp to the screen-edge ring. For a behind target the flipped
            // offset can be inside the screen; scaling OUT to the ring is
            // intended (the arrow sits on the edge, pointing the way to turn).
            if (Mathf.Abs(ux) < 0.0001f && Mathf.Abs(uy) < 0.0001f)
            {
                ux = 0f;
                uy = -1f; // dead behind: point up (turn around).
            }
            float sx = (halfW - kEdgeMargin) / Mathf.Abs(ux);
            float sy = (halfH - kEdgeMargin) / Mathf.Abs(uy);
            float s = Mathf.Min(sx, sy);
            ux *= s;
            uy *= s;
            // Rotation: the HOLOGUIDE wheel calibration -- rotation =
            // phi + PI/2 where phi = atan2(dx, -dy) makes sprite 81 point
            // along UI direction (dx, dy).
            float phi = Mathf.Atan2(ux, -uy);
            rotation = phi + Mathf.PI * 0.5f;
            uiPos = new Vector2(ux, uy);
            return true;
        }
    }

    [HarmonyPatch(typeof(UIElement), "DrawHUD")]
    internal class NavEdgeArrow_UIElement_DrawHUD
    {
        static void Postfix(UIElement __instance)
        {
            NavEdgeArrow.Draw();
        }
    }
}
