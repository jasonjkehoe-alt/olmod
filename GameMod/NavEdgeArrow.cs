using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // NavEdgeArrow -- edge-of-screen navigation arrow, v2 (outdoor leg).
    //
    // Jason's call, Dec 10, 2026 evening ("Arrow-first gets something
    // flyable sooner"). Spec:
    // ~/workspace/flight-video/nav-ribbon-edge-arrow-spec-2026-12-10.md
    // (SHA-256 c86e3210). This build is the ARROW ONLY -- the ribbon is a
    // separate later job and is not built here.
    //
    // v2 (this build): the OUTDOOR LEG, per the flight diagnosis
    // ~/workspace/flight-video/nav-edge-arrow-flight-diagnosis-2026-12-10.md
    // (SHA-256 a84f4ab2), section 8. v1's indoor-only BFS could not find
    // any path from spawn (seg 217) to the key (seg 752) -- the two
    // indoor buildings connect only through outdoor terrain -- so the
    // arrow stayed dark for the whole opening stretch (flight Dec 10
    // ~22:26, "F5 did nothing", while the toggle itself worked).
    //
    // v3 (this build): the KEY GOAL, per the v2 flight diagnosis
    // ~/workspace/flight-video/nav-edge-arrow-v2-flight-diagnosis-2026-12-10.md
    // (SHA-256 08454a6e). v2 fixed the path but the v2 flight failed
    // on the GOAL: Jason pressed F5 but never released the GuideBot,
    // and the arrow only pointed at the GuideBot's goal fields -- with
    // no bot, ResolveGoal() returned -1 and Draw() returned silently
    // before RecomputePath, with no log line (zero of the five v2
    // diagnostic lines fired). v3 resolves the goal from the level
    // itself when there is no bot: the Security Key (KEY_SECURITY
    // Item, m_current_segment) while it is in the level, the exit
    // (DoorExit portal scan, stock FindSegmentContainingExit) once
    // it is picked up. Plus a sixth log line on the goalSeg < 0
    // return, so the next no-goal flight is diagnosable.
    //
    // v4 (this build): the DOOR FLAG, per the v3 flight diagnosis
    // ~/workspace/flight-video/nav-edge-arrow-v3-flight-diagnosis-2026-12-11.md
    // (SHA-256 a250cb2d). v3's goal worked but the arrow still never
    // drew: BOTH tiers called FindShortestPath with
    // is_guide_bot: false, and with that flag stock BFS refuses every
    // door portal whose door has not yet been opened
    // (DoorBase.RobotCanUse getter == HasBeenOpened -- NOT
    // "the player can use this door"). Spawn->key crosses door
    // portals 91, 1345, 1336, all unopened at spawn, so both tiers
    // failed on a fresh load. v4 passes is_guide_bot: true for both
    // tiers (traverses ordinary unopened doors; GuidebotCantPass
    // still blocks doors locked above the player's unlock level and
    // unopened secret doors), sets the forcefield-aware prefix guard
    // around BOTH tiers, level-gates trust in the live static goal
    // fields (they survive level changes and carried L1's key seg
    // 752 into L2), logs the goal source on change, and revalidates
    // a cached exit goal against key presence.
    //
    // v5 (this build): the RENDER SIZE, per the render diagnosis
    // ~/workspace/flight-video/nav-arrow-render-diagnosis-2026-12-11.md.
    // v4's logic was flight-proven end to end (toggle, goal, path,
    // hiding all logged Dec 11 ~16:16) but the arrow was never seen:
    // DrawSpriteUIRotated multiplies w/h by the sprite's atlas size,
    // and sprite 81 is only 29x53 atlas pixels (InitAtlas0), so the
    // old kChevronSize 0.02 drew a ~1.2x2.1 UI-unit speck (2-3 px)
    // on the 1280x768 UI space. The HOLOGUIDE wheel draws the same
    // sprite at 0.12. v5 uses 0.40 (full extent ~23x42 UI units)
    // and logs the first drawn frame per transition.
    //
    // v6 (ribbon job, Jason Dec 11 ~18:21): the arrow flew visible
    // and Jason's verdict was NOT USEFUL (hides too often, no "way"
    // guidance -- 6DOF design flaw, not a bug). NavRibbon.cs now
    // draws the world-space route line on this file's proven
    // pathfinding; F5 toggles both. Arrow touches in v6, all of
    // them: Toggle hides the ribbon + log names both; the ticker
    // calls NavRibbon.Tick() every frame; the outdoor dark branch
    // no longer ClearTargets (ribbon needs the terrain route; Draw
    // still returns before drawing); TryUpdateRoute/TryPortalCentre
    // expose the shared route. Arrow draw logic otherwise untouched.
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
    //   path buffer instead of null, and is_guide_bot: TRUE (v4).
    //   CORRECTION (v3 flight diagnosis): is_guide_bot: false does NOT
    //   mean "player path" -- it makes stock BFS skip every door portal
    //   whose RobotCanUse is false, and RobotCanUse's getter returns
    //   HasBeenOpened, so every UNOPENED door is a wall on a fresh
    //   load. is_guide_bot: true traverses ordinary unopened doors
    //   while GuidebotCantPass still blocks doors locked above the
    //   player's unlock level and unopened secret doors -- the
    //   closest stock semantics to a player-usable route.
    //   v2, tiered (diagnosis section 8): tier (a) blocks the active
    //   forcefield segments plus TRUE outdoor terrain cubes
    //   (IsOutdoorTerrainCube -- the Flight 20 predicate, NOT the
    //   v1 IsTerrainCube, which also blocked 11 INDOOR cubes like 1041);
    //   tier (b) falls back to the stock BFS with NO blocking. The arrow
    //   points at the NEXT PORTAL of whichever tier's path, never at the
    //   goal directly. If neither tier finds a path, it shows nothing
    //   (the no-path rule still holds).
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
    //   wheel -- no new goal UI. v3: when there is NO bot at all
    //   (goal fields -1, Robot.m_guidebot null), the goal comes from
    //   the level itself -- the KEY_SECURITY Item's m_current_segment
    //   (CombinedProbeManager.FindKeyItem, same scan), and after the
    //   key is picked up, the exit via the DoorExit portal scan
    //   (stock FindSegmentContainingExit, decompile:93083).
    // - UI coordinates are centre-relative, y down, in the game's own
    //   units (SCREEN_CENTER = Vector2.zero, decompile:129872; edges
    //   UIManager.UI_LEFT/UI_RIGHT/UI_TOP/UI_BOTTOM). Viewport->UI:
    //   uiX = (vp.x - 0.5) * uiWidth, uiY = (0.5 - vp.y) * uiHeight.
    // - Ticker shape: GuidebotDebugBeamsTicker / LiveLightProbeTicker
    //   (StartLevel postfix, DontDestroyOnLoad, Input.GetKeyDown poll).
    //
    // What this build deliberately does NOT do: no ribbon (separate job),
    // no pathfinding change (the 266-269 pocket stall is a separate job --
    // this arrow DISPLAYS the path, it does not fix it), no GuideBot
    // change, no converter / .sp / .zip / poc change, no deploy.
    internal static class NavEdgeArrow
    {
        public static bool Enabled = false;

        private const int kChevronSprite = 81;
        // DrawSpriteUIRotated scales w/h by the sprite's atlas size
        // (sprite 81 = 29x53 px, InitAtlas0), so this is NOT UI units:
        // 0.40 -> half-extents 11.6 x 21.2 UI units on the 1280x768
        // UI space. The old 0.02 was a 2-3 px speck (v5 diagnosis).
        private const float kChevronSize = 0.40f;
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
        private static int s_pathTier = 0; // 0 = none, 1 = tier (a) strict, 2 = tier (b) stock fallback
        private static bool s_tierPathFound = false; // any tier found a path (even if its first leg had no shared portal)
        private static Vector3 s_targetCentre = Vector3.zero;
        private static bool s_targetValid = false;
        private static float s_lastRecomputeTime = -9999f;
        private static bool s_parkedResolved = false;
        private static int s_parkedGoalSeg = -1;
        private static Item s_parkedKeyItem;
        private static bool s_parkedGoalIsKey = false;
        private static bool s_parkedGoalIsExit = false;
        // v4 goal hygiene: the LevelData for which the live static
        // goal fields (Robot.m_guidebot_goal_segment / _special_) were
        // first accepted -- i.e. first seen with a bot present in
        // THIS level. The statics survive level changes (nothing
        // clears them: not ResetCache, not DestroyGuideBot, not
        // InitGuidebotForLevel), so before this level is recorded
        // they are ignored, not trusted. The Robot statics
        // themselves are never cleared from here (gating is safer
        // than mutating stock state other systems may read).
        private static LevelData s_liveGoalLevel;
        private static string s_lastGoalSourceKey = null;
        private static float s_lastExitRevalidateTime = -9999f;
        // Reason the goal could not be resolved, for the LogNoGoal
        // line (v3): "bot-null key-not-found", "bot-null key-inactive",
        // "bot-null key-segment-unresolved", "bot-null no-exit",
        // "bot-objective-unhandled:<obj>", "resolve-exception".
        private static string s_noGoalReason = null;
        private static Camera s_camera;
        // Bumped on every level change (ResetCache) so the ribbon
        // never reuses portal centres from a previous level whose
        // route key happens to collide.
        private static int s_routeGeneration = 0;
        private static MethodInfo s_portalCentreMethod;
        private static bool s_portalCentreResolved;

        // Log throttling (diagnosis section 9): six [NavEdgeArrow]
        // lines, each fired only on a state transition, and at most
        // once per 5 s while the state persists -- a 0.5 s recompute
        // cadence must not spam the log.
        private const float kLogThrottleSeconds = 5f;
        private static int s_ffBlockedCount = 0;
        private static int s_terrainBlockedCount = 0;
        private static string s_lastFailKey = null;
        private static float s_lastFailLogTime = -9999f;
        private static string s_lastPathLogKey = null;
        private static float s_lastPathLogTime = -9999f;
        private static bool s_darkLogged = false;
        private static string s_lastNoPortalKey = null;
        private static float s_lastNoPortalLogTime = -9999f;
        private static bool s_hideLogged = false;
        private static bool s_drawLogged = false;
        private static string s_lastNoGoalKey = null;
        private static float s_lastNoGoalLogTime = -9999f;

        public static void Toggle()
        {
            Enabled = !Enabled;
            if (!Enabled)
            {
                ClearTarget();
                NavRibbon.Hide();
            }
            Debug.Log("[NavEdgeArrow] nav arrow + ribbon " + (Enabled ? "ON (F5 to turn off)" : "OFF"));
        }

        private static void ClearTarget()
        {
            s_pathValid = false;
            s_pathTier = 0;
            s_targetValid = false;
            s_drawLogged = false;
        }

        private static void ResetCache(LevelData ld)
        {
            s_routeGeneration++;
            s_level = ld;
            s_goalSeg = -1;
            s_playerSeg = -1;
            s_pathLen = 0;
            s_pathValid = false;
            s_pathTier = 0;
            s_tierPathFound = false;
            s_targetValid = false;
            s_lastRecomputeTime = -9999f;
            s_parkedResolved = false;
            s_parkedGoalSeg = -1;
            s_parkedKeyItem = null;
            s_parkedGoalIsKey = false;
            s_parkedGoalIsExit = false;
            s_liveGoalLevel = null;
            s_lastGoalSourceKey = null;
            s_lastExitRevalidateTime = -9999f;
            s_noGoalReason = null;
            s_camera = null;
            s_ffBlockedCount = 0;
            s_terrainBlockedCount = 0;
            s_lastFailKey = null;
            s_lastFailLogTime = -9999f;
            s_lastPathLogKey = null;
            s_lastPathLogTime = -9999f;
            s_darkLogged = false;
            s_lastNoPortalKey = null;
            s_lastNoPortalLogTime = -9999f;
            s_hideLogged = false;
            s_lastNoGoalKey = null;
            s_lastNoGoalLogTime = -9999f;
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelNavEdgeArrow)]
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
                    // Ribbon render path: wired here, every frame,
                    // on the ticker that already polls F5 (the
                    // GuidebotDebugBeams no-caller pattern is what
                    // this avoids). Cheap no-op while toggled off.
                    NavRibbon.Tick();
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
                    // v3: this return had NO log line, which is why
                    // the v2 flight (no bot, no goal) showed zero
                    // diagnostic lines while the toggle worked.
                    LogNoGoal();
                    ClearTarget();
                    return;
                }
                s_lastNoGoalKey = null; // goal resolved: re-arm the once-per-transition log.
                s_noGoalReason = null;
                int playerSeg = PlayerSegment(ship);
                if (playerSeg < 0)
                {
                    ClearTarget();
                    return;
                }
                // Outdoors the arrow goes dark under the no-path rule --
                // but v2 uses the TRUE outdoor predicate
                // (IsOutdoorTerrainCube, the Flight 20 predicate). v1's
                // IsTerrainCube also fired on 11 indoor cubes like 1041
                // (diagnosis section 8.1), darkening the arrow indoors.
                if (Robot_DoPathfindMovement_GuidebotSteering.IsOutdoorTerrainCube(playerSeg))
                {
                    // Arrow dark outdoors -- but do NOT ClearTarget:
                    // the ribbon follows the tier-b route through
                    // terrain (Room 46 doorway) and needs the route
                    // TryUpdateRoute computed. Draw() still returns
                    // before drawing, so no stale arrow can show.
                    LogDark(playerSeg);
                    return;
                }
                s_darkLogged = false; // left the dark state: re-arm the once-per-entry log.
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
                {
                    LogOnScreenHide();
                    s_drawLogged = false; // hidden: next draw logs again.
                    return;
                }
                s_hideLogged = false; // arrow drawn: re-arm the once-per-transition log.
                if (!s_drawLogged)
                {
                    s_drawLogged = true;
                    Debug.Log("[NavEdgeArrow] arrow drawn uiPos=(" +
                        uiPos.x.ToString("F1") + "," + uiPos.y.ToString("F1") +
                        ") size=" + kChevronSize.ToString("F2"));
                }
                UIManager.DrawSpriteUIRotated(uiPos, kChevronSize, kChevronSize,
                    rotation, UIManager.m_col_ui4, 1f, kChevronSprite);
            }
            catch (Exception ex)
            {
                Debug.Log("[NavEdgeArrow] draw failed: " + ex.ToString());
            }
        }

        // Shared route update for the ribbon (NavRibbon.Tick, every
        // frame): same guards, goal resolution, and recompute
        // cadence as Draw(), minus the camera requirement and minus
        // the outdoor dark gate -- the ribbon follows the route
        // through terrain where the arrow goes dark. Returns true
        // when a valid route exists. `path` is the live s_path
        // buffer: read it immediately, do not retain it.
        internal static bool TryUpdateRoute(out int[] path, out int len,
            out int goalSeg, out int tier, out int generation)
        {
            path = s_path;
            len = 0;
            goalSeg = -1;
            tier = 0;
            generation = s_routeGeneration;
            try
            {
                if (GameplayManager.IsMultiplayerActive)
                    return false;
                if (GameManager.m_local_player != null && GameManager.m_local_player.m_spectator)
                    return false;
                LevelData ld = GameManager.m_level_data;
                PlayerShip ship = GameManager.m_player_ship;
                if (ld == null || ship == null)
                    return false;
                if (!object.ReferenceEquals(ld, s_level))
                    ResetCache(ld);
                generation = s_routeGeneration;
                goalSeg = ResolveGoal();
                if (goalSeg < 0)
                {
                    LogNoGoal();
                    ClearTarget();
                    return false;
                }
                s_lastNoGoalKey = null;
                s_noGoalReason = null;
                int playerSeg = PlayerSegment(ship);
                if (playerSeg < 0)
                {
                    ClearTarget();
                    return false;
                }
                if (playerSeg == goalSeg)
                {
                    s_parkedResolved = false;
                    ClearTarget();
                    return false;
                }
                if (playerSeg != s_playerSeg || goalSeg != s_goalSeg ||
                    GameplayManager.m_total_time - s_lastRecomputeTime >= kRecomputeInterval)
                {
                    RecomputePath(playerSeg, goalSeg);
                }
                len = s_pathLen;
                tier = s_pathTier;
                return s_pathValid;
            }
            catch (Exception ex)
            {
                Debug.Log("[NavEdgeArrow] route update failed: " + ex.ToString());
                return false;
            }
        }

        // Portal centre for one route leg, for the ribbon's points.
        internal static bool TryPortalCentre(int fromSeg, int toSeg,
            out Vector3 centre)
        {
            return TryGetPortalCentre(fromSeg, toSeg, out centre);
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
        // Live fields first (bot active, or the player picked a wheel goal)
        // -- but ONLY once they have been accepted for THIS level (v4):
        // the live statics survive level changes and save restores, so
        // an un-gated read carried L1's key seg 752 into L2 and showed
        // the exit (775) before bot release on a fresh L1 load. Trust
        // is established the first time a bot is present in this
        // level; before that, live fields are ignored and the goal
        // comes from the level itself. Parked-bot fallback resolves
        // the next objective ONCE per level so
        // FindNextGuidebotObjective (which fires GuidebotCommandAnalytics)
        // is never called every 0.5 s. v3: when there is NO bot at all,
        // the goal comes from the level itself (ResolveNoBotGoal) --
        // the key while it is out there, the exit once it is picked up.
        // Every return goes through NoteGoal so the goal SOURCE is
        // logged on change (v4; its absence is why the 775-first
        // source could not be pinned from the v3 flight log alone).
        private static int ResolveGoal()
        {
            bool botPresent = false;
            try { botPresent = Robot.m_guidebot != null; }
            catch (Exception) { }
            if (botPresent && s_level != null &&
                !object.ReferenceEquals(s_liveGoalLevel, s_level))
                s_liveGoalLevel = s_level;
            bool liveTrusted = s_level != null &&
                object.ReferenceEquals(s_liveGoalLevel, s_level);
            if (liveTrusted)
            {
                try
                {
                    int g = Robot.m_guidebot_goal_segment;
                    if (g >= 0)
                    {
                        ClearParkedCache();
                        return NoteGoal("live-goal", g);
                    }
                    g = Robot.m_guidebot_special_goal_segment;
                    if (g >= 0)
                    {
                        ClearParkedCache();
                        return NoteGoal("live-special", g);
                    }
                }
                catch (Exception) { }
            }

            if (s_parkedResolved)
            {
                // A cached KEY goal must be re-validated: the key may
                // have been picked up since we cached it.
                if (s_parkedGoalIsKey &&
                    (s_parkedKeyItem == null || !s_parkedKeyItem.m_active))
                {
                    ClearParkedCache();
                }
                // A cached EXIT goal must be re-validated against key
                // presence (v4): an exit cached while the key was
                // still out there (the 775-first route) was never
                // re-checked, so the arrow would point at the exit
                // for the whole level. Throttled to the recompute
                // cadence -- FindKeyItem is a scene scan.
                else if (s_parkedGoalIsExit &&
                    GameplayManager.m_total_time - s_lastExitRevalidateTime >= kRecomputeInterval)
                {
                    s_lastExitRevalidateTime = GameplayManager.m_total_time;
                    Item key = FindKeyItem();
                    if (key != null && key.m_active && KeySegment(key) >= 0)
                        ClearParkedCache();
                    else
                        return NoteGoal("parked-cache-exit", s_parkedGoalSeg);
                }
                else
                    return NoteGoal(s_parkedGoalIsKey ? "parked-cache-key" :
                        (s_parkedGoalIsExit ? "parked-cache-exit" : "parked-cache"),
                        s_parkedGoalSeg);
            }
            s_parkedResolved = true;
            s_parkedGoalSeg = -1;
            s_parkedKeyItem = null;
            s_parkedGoalIsKey = false;
            s_parkedGoalIsExit = false;
            try
            {
                Robot bot = Robot.m_guidebot;
                if (bot == null)
                {
                    // No bot: resolve the goal from the level itself
                    // (v3). Never calls FindNextGuidebotObjective:
                    // it dereferences m_guidebot on entry and would
                    // NullReferenceException without a bot.
                    int noBotGoal = ResolveNoBotGoal();
                    return NoteGoal(s_parkedGoalIsKey ? "no-bot-key" :
                        (s_parkedGoalIsExit ? "no-bot-exit" : "no-bot-none"),
                        noBotGoal);
                }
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
                    {
                        s_parkedGoalSeg = (seg1 >= 0) ? seg1 : seg2;
                        s_parkedGoalIsExit = s_parkedGoalSeg >= 0;
                    }
                }
                // 16/17 (surface / alien ship) and -1: no goal for v1.
                if (s_parkedGoalSeg < 0)
                    s_noGoalReason = "bot-objective-unhandled:" + obj;
                return NoteGoal("bot-objective:" + obj, s_parkedGoalSeg);
            }
            catch (Exception ex)
            {
                s_noGoalReason = "resolve-exception";
                Debug.Log("[NavEdgeArrow] goal resolve failed: " + ex.ToString());
            }
            return NoteGoal("resolve-exception", s_parkedGoalSeg);
        }

        private static void ClearParkedCache()
        {
            s_parkedResolved = false;
            s_parkedGoalSeg = -1;
            s_parkedKeyItem = null;
            s_parkedGoalIsKey = false;
            s_parkedGoalIsExit = false;
        }

        // Goal-source log (v4): one line whenever the (source, seg)
        // pair changes, so the next flight log says WHERE the goal
        // came from -- live fields, parked cache, no-bot key/exit,
        // or bot objective -- instead of leaving it to inference.
        private static int NoteGoal(string source, int seg)
        {
            string key = source + "|" + seg;
            if (key != s_lastGoalSourceKey)
            {
                s_lastGoalSourceKey = key;
                Debug.Log("[NavEdgeArrow] goal source=" + source + " seg=" + seg);
            }
            return seg;
        }

        // Bot-independent goal (v3, flight diagnosis section 7): the
        // arrow must work with F5 alone -- the GuideBot is never
        // released in the v2 flight, so the goal fields are -1 and
        // Robot.m_guidebot is null. Resolve the goal from the level
        // itself, in the stock objective order: the Security Key while
        // it is in the level, the exit once it is picked up. Caches
        // once per level (same s_parkedResolved pattern as the bot
        // fallback); a cached key goal is re-validated by ResolveGoal().
        // NOTE: the boss/reactor objective (stock obj 7) is NOT in this
        // chain -- D3 L1 has no boss or reactor, and the prompt names
        // the exit as the post-key goal. When a bot IS released, the
        // bot path above still handles obj 7 via the live fields.
        private static int ResolveNoBotGoal()
        {
            Item key = FindKeyItem();
            if (key != null && key.m_active)
            {
                int keySeg = KeySegment(key);
                if (keySeg >= 0)
                {
                    s_parkedKeyItem = key;
                    s_parkedGoalIsKey = true;
                    s_parkedGoalSeg = keySeg;
                    return keySeg;
                }
                s_noGoalReason = "bot-null key-segment-unresolved";
                return -1;
            }
            if (key != null)
                s_noGoalReason = "bot-null key-inactive";
            else
                s_noGoalReason = "bot-null key-not-found";
            int exitSeg = FindExitSegment();
            if (exitSeg >= 0)
            {
                // Exit fallback. In a NO-KEY level this is also the
                // goal from the start (current behaviour, kept --
                // whether a no-key level should point at the exit,
                // go dark, or walk the security passes is Jason's
                // call, still open; diagnosis section 6).
                s_parkedGoalSeg = exitSeg;
                s_parkedGoalIsExit = true;
                return exitSeg;
            }
            s_noGoalReason += " no-exit";
            return -1;
        }

        // The KEY_SECURITY item in the loaded level (there is exactly
        // one in D3 L1). Matches on m_type only -- no name or prefab
        // assumption, so a renamed/rebuilt key is still found.
        // (CombinedProbeManager.FindKeyItem, same scan.)
        private static Item FindKeyItem()
        {
            try
            {
                Item[] items = UnityEngine.Object.FindObjectsOfType<Item>();
                if (items == null)
                    return null;
                foreach (Item item in items)
                {
                    if (item == null)
                        continue;
                    if (item.m_type == ItemType.KEY_SECURITY)
                        return item;
                }
            }
            catch (Exception) { }
            return null;
        }

        // The key's segment: the game's own per-Item stored segment,
        // fresh-computed from the key's position when stale.
        // (CombinedProbeManager.FindSegment, same call.)
        private static int KeySegment(Item key)
        {
            try
            {
                int seg = key.m_current_segment;
                if (seg >= 0)
                    return seg;
                LevelData ld = GameManager.m_level_data;
                if (ld == null)
                    return -1;
                return ld.FindSegmentContainingWorldPosition(KeyPosition(key), -1);
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private static Vector3 KeyPosition(Item item)
        {
            if (item == null)
                return Vector3.zero;
            if (item.c_transform != null)
                return item.c_transform.position;
            if (item.transform != null)
                return item.transform.position;
            return Vector3.zero;
        }

        // The exit segment, without a bot (v3): the exact stock
        // FindSegmentContainingExit scan (Robot, decompile:93083) --
        // the portal whose DoorData is a DoorExit -- reimplemented
        // here because that method is an instance method on Robot.
        // Master first (the approach side), slave as fallback. If no
        // DoorExit portal is wired, fall back to the level's own
        // ExitSegment markers (Start side). L1 data, verified against
        // the live .sp: portal 1345 (master 775 = Start, slave 1003
        // = End) -- both mechanisms agree on 775.
        private static int FindExitSegment()
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Portals == null)
                    return -1;
                foreach (PortalData portal in ld.Portals)
                {
                    if (portal == null)
                        continue;
                    if (portal.DoorData is DoorExit)
                    {
                        if (portal.MasterSegmentIndex >= 0)
                            return portal.MasterSegmentIndex;
                        return portal.SlaveSegmentIndex;
                    }
                }
                if (ld.Segments == null)
                    return -1;
                for (int i = 0; i < ld.Segments.Length; i++)
                {
                    if (ld.Segments[i].ExitSegment == ExitSegmentType.Start)
                        return i;
                }
            }
            catch (Exception) { }
            return -1;
        }

        // The player's path, tiered (v2, diagnosis section 8).
        // Tier (a) -- strict: the IndoorBfsDistance blocking pattern
        // (GuidebotSteering.cs:842-885) with the corrected predicate --
        // active forcefield segments plus TRUE outdoor terrain cubes
        // (IsOutdoorTerrainCube). Tier (b) -- stock fallback: plain
        // FindShortestPath with NO blocking at all. Both tiers use a REAL
        // int[1000] path buffer and is_guide_bot TRUE (v4 -- see the
        // header correction: FALSE makes every unopened door a wall
        // because RobotCanUse == HasBeenOpened; TRUE traverses
        // ordinary unopened doors while GuidebotCantPass still blocks
        // locked/secret doors).
        // Why two tiers: at spawn, while Forcefield #1 is up, the ONLY
        // graph path to the key goes through forcefield seg 1706, so
        // tier (a) finds nothing -- tier (b) points at the stock route's
        // next portal, leading the player TO the forcefield, the correct
        // immediate objective. Once the field drops, tier (a) takes over
        // and points at the key. If NEITHER tier finds a path, the arrow
        // shows nothing (the no-path rule: never a straight line through
        // rock). Each tier fully restores what it flipped, so the tiers
        // are independent.
        private static void RecomputePath(int playerSeg, int goalSeg)
        {
            s_playerSeg = playerSeg;
            s_goalSeg = goalSeg;
            s_lastRecomputeTime = GameplayManager.m_total_time;
            s_pathValid = false;
            s_pathTier = 0;
            s_tierPathFound = false;
            s_targetValid = false;
            s_ffBlockedCount = 0;
            s_terrainBlockedCount = 0;
            // Tier (a): forcefield segments + true outdoor terrain cubes.
            if (TryTier(playerSeg, goalSeg, true, 1))
                return;
            // Tier (b): stock BFS, no blocking. The arrow points at its
            // next portal, never at the goal directly.
            if (TryTier(playerSeg, goalSeg, false, 2))
                return;
            // Neither tier found a path -- UNLESS a tier found a path
            // whose first leg has no shared portal (already logged as
            // line 4 by that tier): then the failure is a portal
            // failure, not a path failure. Either way: draw nothing.
            if (!s_tierPathFound)
                LogNoPath(playerSeg, goalSeg);
        }

        // One tier attempt. strict=true is tier (a) -- block the active
        // forcefield segments plus true outdoor terrain cubes;
        // strict=false is tier (b) -- stock BFS, no blocking at all.
        // Returns true when a path was found AND its first leg resolved
        // to a shared portal (s_pathValid / s_targetValid set). A failed
        // tier leaves clean flags for the next tier.
        private static bool TryTier(int playerSeg, int goalSeg, bool strict, int tier)
        {
            List<int> flipped = null;
            List<PathfindingType> orig = null;
            try
            {
                if (strict)
                {
                    LevelData ld = GameManager.m_level_data;
                    List<int> blocked = new List<int>(
                        Pathfinding_FindShortestPath_ForcefieldAware.ActiveForcefieldSegments());
                    s_ffBlockedCount = blocked.Count;
                    int terrainCount = 0;
                    if (ld != null && ld.Segments != null)
                    {
                        for (int i = 0; i < ld.Segments.Length; i++)
                        {
                            if (Robot_DoPathfindMovement_GuidebotSteering.IsOutdoorTerrainCube(i))
                            {
                                blocked.Add(i);
                                terrainCount++;
                            }
                        }
                    }
                    s_terrainBlockedCount = terrainCount;
                    Pathfinding_FindShortestPath_ForcefieldAware.BlockForcefieldSegments(
                        blocked, playerSeg, goalSeg, out flipped, out orig);
                }
                // v4: the guard is set for BOTH tiers, not just the
                // strict one. The forcefield-aware Harmony prefix
                // intercepts is_guide_bot: true calls; without the
                // guard, tier (b) would trigger the GuideBot two-pass
                // logic -- wrong mechanism, double BFS, steering log
                // spam, blurred tier semantics. Previous value is
                // restored, never assumed false.
                bool prevGuard = Pathfinding_FindShortestPath_ForcefieldAware.s_ffPass2Guard;
                Pathfinding_FindShortestPath_ForcefieldAware.s_ffPass2Guard = true;
                try
                {
                    int len;
                    float dist;
                    bool ok = Pathfinding.FindShortestPath(playerSeg, goalSeg, -1,
                        kMaxPathDistance, s_path, out len, out dist, true);
                    if (!ok || len < 2)
                        return false; // NO PATH in this tier.
                    s_tierPathFound = true;
                    s_pathLen = len;
                    s_pathTier = tier;
                    // Next portal on the path: leg path[0] (= playerSeg)
                    // -> path[1]. StorePath1 orders the path start->end.
                    Vector3 centre;
                    if (!TryGetPortalCentre(s_path[0], s_path[1], out centre))
                    {
                        // Path found but its first leg has no shared
                        // portal (e.g. warp leg): draw nothing. The
                        // other tier may still resolve a portal.
                        LogNoPortal(s_path[0], s_path[1]);
                        s_pathTier = 0;
                        return false;
                    }
                    s_targetCentre = centre;
                    s_targetValid = true;
                    s_pathValid = true;
                    LogPath(playerSeg, goalSeg, tier, len, dist);
                    return true;
                }
                finally
                {
                    Pathfinding_FindShortestPath_ForcefieldAware.s_ffPass2Guard = prevGuard;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[NavEdgeArrow] path tier " + tier + " failed: " + ex.ToString());
                s_pathValid = false;
                s_targetValid = false;
                s_pathTier = 0;
                s_pathLen = 0;
                return false;
            }
            finally
            {
                Pathfinding_FindShortestPath_ForcefieldAware.RestoreForcefieldSegments(flipped, orig);
            }
        }

        // The portal index shared by two segments: the first side of
        // fromSeg whose portal index matches a side of toSeg -- the same
        // side-matching GetPortalCentre does. -1 when they share no
        // portal. Used only for the path log line.
        private static int FindSharedPortal(int fromSeg, int toSeg)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return -1;
                if (fromSeg < 0 || fromSeg >= ld.Segments.Length ||
                    toSeg < 0 || toSeg >= ld.Segments.Length)
                    return -1;
                int[] fromPorts = ld.Segments[fromSeg].Portals;
                int[] toPorts = ld.Segments[toSeg].Portals;
                if (fromPorts == null || toPorts == null)
                    return -1;
                int n = fromPorts.Length < 6 ? fromPorts.Length : 6;
                int m = toPorts.Length < 6 ? toPorts.Length : 6;
                for (int i = 0; i < n; i++)
                {
                    if (fromPorts[i] < 0)
                        continue;
                    for (int j = 0; j < m; j++)
                    {
                        if (toPorts[j] < 0)
                            continue;
                        if (fromPorts[i] == toPorts[j])
                            return fromPorts[i];
                    }
                }
                return -1;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        // Five [NavEdgeArrow] log lines (diagnosis section 9), each
        // transition-throttled: a line fires when its key changes, and
        // at most once per 5 s while the key persists, so the 0.5 s
        // recompute cadence does not spam the log. (Section 9 said
        // "once per recompute" for the success line; this build
        // throttles it instead -- ~2 lines/sec of success spam would
        // bury the log. The key still changes on every route change,
        // so no route change is ever missed.)
        private static void LogNoPath(int playerSeg, int goalSeg)
        {
            string key = playerSeg + "->" + goalSeg;
            float now = GameplayManager.m_total_time;
            if (key == s_lastFailKey && now - s_lastFailLogTime < kLogThrottleSeconds)
                return;
            s_lastFailKey = key;
            s_lastFailLogTime = now;
            Debug.Log("[NavEdgeArrow] no path " + playerSeg + "->" + goalSeg +
                " (blocked FF=" + s_ffBlockedCount + " terrain=" + s_terrainBlockedCount + ")");
        }

        private static void LogPath(int playerSeg, int goalSeg, int tier, int len, float dist)
        {
            int portal = FindSharedPortal(s_path[0], s_path[1]);
            string key = tier + "|" + s_path[1] + "|" + portal + "|" + len;
            float now = GameplayManager.m_total_time;
            if (key == s_lastPathLogKey && now - s_lastPathLogTime < kLogThrottleSeconds)
                return;
            s_lastPathLogKey = key;
            s_lastPathLogTime = now;
            Debug.Log("[NavEdgeArrow] path " + playerSeg + "->" + goalSeg +
                " tier=" + (tier == 1 ? "a" : "b") + " len=" + len +
                " dist=" + dist.ToString("F0") + " next=" + s_path[1] + " portal=" + portal);
        }

        private static void LogDark(int playerSeg)
        {
            if (s_darkLogged)
                return;
            s_darkLogged = true;
            Debug.Log("[NavEdgeArrow] dark: player in terrain cube " + playerSeg);
        }

        private static void LogNoPortal(int fromSeg, int toSeg)
        {
            string key = fromSeg + "->" + toSeg;
            float now = GameplayManager.m_total_time;
            if (key == s_lastNoPortalKey && now - s_lastNoPortalLogTime < kLogThrottleSeconds)
                return;
            s_lastNoPortalKey = key;
            s_lastNoPortalLogTime = now;
            Debug.Log("[NavEdgeArrow] no shared portal " + fromSeg + "->" + toSeg);
        }

        private static void LogOnScreenHide()
        {
            if (s_hideLogged)
                return;
            s_hideLogged = true;
            Debug.Log("[NavEdgeArrow] target on-screen, hiding");
        }

        // Sixth [NavEdgeArrow] log line (v3): the goalSeg < 0 return
        // in Draw() had NO log line, which is why the v2 flight
        // (bot never released, no goal) showed zero diagnostic lines
        // while the toggle worked. Transition-throttled on the
        // reason, same 5 s cap as the other keyed lines, so a
        // persistent no-goal state logs at most once per 5 s. This
        // line is also the direct discriminator for the diagnosis's
        // (A)-vs-(B) question: if it fires, Draw() runs.
        private static void LogNoGoal()
        {
            string reason = s_noGoalReason;
            if (reason == null)
                reason = "unknown";
            string key = reason;
            float now = GameplayManager.m_total_time;
            if (key == s_lastNoGoalKey && now - s_lastNoGoalLogTime < kLogThrottleSeconds)
                return;
            s_lastNoGoalKey = key;
            s_lastNoGoalLogTime = now;
            Debug.Log("[NavEdgeArrow] no goal (" + reason + ")");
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
