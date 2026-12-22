using HarmonyLib;
using Overload;
using System;
using UnityEngine;

namespace GameMod
{
    // D3 GuideBot F4 command menu skeleton (Dec 21 2026, Slice B;
    // applied on OLMod a56d16f with Jason's fresh-checkout approval
    // Dec 21 07:14 CT). Flight proof owed. See report
    // guidebot-sound-deployed-2026-12-21.md.
    //
    // D3 (manual p30-32): F4 menu, Shift+number quick commands:
    // exit ship, return to ship, find objective/shield/energy/
    // powerup/my powerups/robot/thief/marker, escort, repair,
    // rename, use item, chatter toggle.
    //
    // This skeleton wires only commands with a proven stock API
    // path in this codebase:
    //   1 Find Objective: Robot.FindNextGuidebotObjective(true)
    //     -> Robot.m_guidebot_goal (GuidebotAutoExit precedent;
    //     stock DoModeGuidebot applies via GuidebotSetGoal).
    //   2 Return to Ship: m_guidebot_goal = GO_TO_PLAYER
    //     (enum proven; GuidebotSetGoal handling UNPROVEN --
    //     earmark, verify in flight/log before trusting).
    //   3 Escort/Wait: m_guidebot_goal = WANDER_NEAR_PLAYER
    //     (same earmark).
    //   8 Chatter toggle: local flag only (no consumer yet).
    // Find shield/energy/powerup/robot/thief/marker, exit ship,
    // repair, rename, use item: menu entries present, command
    // logs "not wired" -- named earmarks, never faked. Wiring
    // find-* needs a proven way to set the special goal segment
    // without stock lead logic overwriting it each tick; that
    // probe is the next job, not guessed here.
    //
    // Driver pattern mirrors D3HudDriver (MonoBehaviour Update +
    // OnGUI, DontDestroyOnLoad). Spawned from a DoModeGuidebot
    // prefix so it exists only once a GuideBot is live. F4 is
    // unbound in current GameMod (grep: no KeyCode.F4). Menu
    // does not pause the game (D3 does not either for F4 list
    // selection by number key). Fail-open: any exception logs
    // once and disables the menu, stock guidebot untouched.
    [HarmonyPatch(typeof(Robot), "DoModeGuidebot")]
    [HarmonyPriority(500)]
    public class Robot_DoModeGuidebot_GuideBotCommandsSpawn
    {
        static void Prefix(Robot __instance)
        {
            try
            {
                if (__instance.m_is_guide_bot)
                    GuideBotCommands.EnsureDriver();
            }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotCommands] spawn failed: " +
                    ex.Message);
            }
        }
    }

    // Combined bigger wheel (Dec 22 2026, Jason go, slice D):
    // stock HOLOGUIDE hold opens the stock wheel; this overlay
    // draws a bigger 12-sector wheel on the same surface (one
    // bot, one surface, controller stick via WHEEL_* analog).
    // Sectors 0-7 are the stock commands verbatim (same goal
    // assignments/flags as IssueGuidebotCommandFromWheel);
    // 8 Return to Ship, 9 Escort/Wait, 10 Chatter, 11 Legs
    // A/B are the D3/batch extras that are actually wired.
    // Unwired D3 commands (find shield/energy/powerup/robot/
    // thief/marker, exit, repair, rename, use item) stay
    // named earmarks on the F4 alias, never faked on the
    // wheel. F4 remains as alias until Jason flight-proves
    // the wheel complete. Selection: WHEEL analog stick;
    // no wheel input = stock move-direction command stands
    // (stock behaviour preserved exactly). On release the
    // IssueGuidebotCommandFromWheel prefix consumes our
    // pending sector and skips stock issue.
    [HarmonyPatch(typeof(PlayerShip),
        "IssueGuidebotCommandFromWheel")]
    public class PlayerShip_IssueGuidebot_CombinedWheel
    {
        static bool Prefix(ref bool __result)
        {
            try
            {
                if (GuideBotCommands.ConsumeWheelSector())
                {
                    __result = true;
                    return false;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotWheel] issue failed (stock " +
                    "stands): " + ex.Message);
            }
            return true;
        }
    }

    internal static class GuideBotCommands
    {
        internal static readonly string[] WheelLabels =
        {
            "Find Objective", "Energy Center", "Find Robot",
            "Cryotube", "Go Away", "Powerup", "Energy/Ammo",
            "Armor", "Return to Ship", "Escort/Wait",
            "Chatter", "Legs A/B",
        };
        private static int s_wheelSector = -1;
        private static int s_wheelPending = -1;
        private static float s_wheelPendingAt;
        private static bool s_wheelOpen;

        // Pure angle->sector (0 = top, clockwise, 12 sectors).
        internal static int SectorForAngle(float x, float y)
        {
            if (x * x + y * y < 0.04f)
                return -1;
            double deg = Math.Atan2(x, y) * 180.0 / Math.PI;
            if (deg < 0) deg += 360.0;
            return (int)((deg + 15.0) / 30.0) % 12;
        }

        internal static bool ConsumeWheelSector()
        {
            if (s_wheelPending < 0)
                return false;
            if (Time.time - s_wheelPendingAt > 2f)
            {
                s_wheelPending = -1;
                return false;
            }
            int sector = s_wheelPending;
            s_wheelPending = -1;
            ExecuteWheelSector(sector);
            Robot.m_guidebot_command = -1;
            return true;
        }

        private static void ExecuteWheelSector(int sector)
        {
            Debug.Log("[GuideBotWheel] sector " + sector + " " +
                WheelLabels[sector]);
            try
            {
                GameplayManager.AddHUDMessage("GUIDEBOT: " +
                    WheelLabels[sector].ToUpper());
            }
            catch (Exception) { }
            switch (sector)
            {
                case 0: Command(1); break;
                case 1:
                    GuidebotGoalRouter.Deactivate("wheel energy");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.GO_TO_ENERGY_CENTER;
                    Robot.m_player_reached_energy_center = false;
                    break;
                case 2:
                    GuidebotGoalRouter.Deactivate("wheel robot");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.GO_TO_ROBOT;
                    Robot.m_player_killed_guidebot_robot = false;
                    Robot.m_guidebot_find_robot_again =
                        (float)GameplayManager.m_game_time + 1.5f;
                    break;
                case 3:
                    GuidebotGoalRouter.Deactivate("wheel cryo");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.GO_TO_CRYOTUBE;
                    Robot.m_player_reached_cryotube = false;
                    break;
                case 4:
                    GuidebotGoalRouter.Deactivate("wheel away");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.GO_AWAY;
                    break;
                case 5:
                    GuidebotGoalRouter.Deactivate("wheel powerup");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.GO_TO_POWERUP;
                    Robot.m_player_picked_up_guidebot_powerup =
                        false;
                    break;
                case 6:
                    GuidebotGoalRouter.Deactivate("wheel e/a");
                    Robot.m_guidebot_goal = AIGuidebotSubmodeType
                        .GO_TO_ENERGY_OR_AMMO;
                    Robot.m_player_picked_up_guidebot_powerup =
                        false;
                    break;
                case 7:
                    GuidebotGoalRouter.Deactivate("wheel armor");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.GO_TO_ARMOR;
                    Robot.m_player_picked_up_guidebot_powerup =
                        false;
                    break;
                case 8: Command(2); break;
                case 9: Command(3); break;
                case 10: Command(8); break;
                case 11: ToggleLegsAb(); break;
            }
            if (sector != 4 && sector < 8)
                Robot.m_guidebot_go_away = false;
        }

        private static void TickWheel()
        {
            Player player = GameManager.m_local_player;
            bool open = player != null &&
                player.c_player_ship != null &&
                player.c_player_ship.m_wheel_select_state ==
                    WheelSelectState.GUIDEBOT &&
                Robot.GuidebotAlive;
            if (open)
            {
                float x = Controls.AnalogValue(
                    CCInput.WHEEL_LEFT, CCInput.WHEEL_RIGHT, false);
                float y = Controls.AnalogValue(
                    CCInput.WHEEL_DOWN, CCInput.WHEEL_UP, false);
                int sector = SectorForAngle(x, y);
                if (sector >= 0)
                    s_wheelSector = sector;
                s_wheelOpen = true;
            }
            else if (s_wheelOpen)
            {
                s_wheelOpen = false;
                if (s_wheelSector >= 0)
                {
                    s_wheelPending = s_wheelSector;
                    s_wheelPendingAt = Time.time;
                    s_wheelSector = -1;
                }
            }
        }

        private static GameObject s_driver;
        private static bool s_open;
        private static bool s_chatter = true;
        private static bool s_failed;

        internal static void EnsureDriver()
        {
            if (s_driver != null || s_failed)
                return;
            s_driver = new GameObject("GuideBotCommandsDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<GuideBotCommandsDriver>();
            Debug.Log("[GuideBotCommands] F4 menu driver live " +
                "(skeleton: objective/return/escort/chatter " +
                "wired, find-* earmarked)");
        }

        internal static void Tick()
        {
            try { TickInner(); }
            catch (Exception ex)
            {
                if (!s_failed)
                    Debug.Log("[GuideBotCommands] tick failed, " +
                        "menu disabled (fail open): " + ex.Message);
                s_failed = true;
                s_open = false;
            }
        }

        private static void TickInner()
        {
            if (s_failed)
                return;
            TickWheel();
            // Dec 22 2026 A/B: F6 toggles universal <-> hand
            // GuideBot legs live (rollback without redeploy).
            if (Input.GetKeyDown(KeyCode.F6))
            {
                ToggleLegsAb();
                return;
            }
            if (Input.GetKeyDown(KeyCode.F4))
            {
                s_open = !s_open;
                Debug.Log("[GuideBotCommands] F4 menu " +
                    (s_open ? "open" : "closed"));
                return;
            }
            if (!s_open)
                return;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                s_open = false;
                return;
            }
            for (int n = 1; n <= 9; n++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha0 + n))
                {
                    Command(n);
                    s_open = false;
                    return;
                }
            }
        }

        internal static void ToggleLegsAb()
        {
            try
            {
                D3Sidecar.SidecarData sc = D3Sidecar.Get();
                if (sc == null || !sc.GuidebotLegsAbAvailable)
                {
                    Debug.Log("[GuideBotCommands] F6 legs A/B: " +
                        "no A/B sections on this level");
                    return;
                }
                string next = sc.GuidebotLegsMode == "universal"
                    ? "hand" : "universal";
                if (sc.ApplyGuidebotLegsMode(next))
                {
                    Robot_DoPathfindMovement_GuidebotSteering
                        .ClearCrossingsTableCache();
                    GuidebotGoalRouter.Deactivate(
                        "F6 legs A/B -> " + next);
                    Debug.Log("[GuideBotCommands] F6 legs A/B -> " +
                        next + " (legs=" + sc.GuidebotLegs.Count +
                        ", crossings source=" +
                        (sc.GuidebotCrossings != null
                            ? sc.GuidebotCrossings.Source : "none") +
                        ")");
                    try
                    {
                        GameplayManager.AddHUDMessage(
                            "GUIDEBOT LEGS: " + next.ToUpper());
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotCommands] F6 toggle failed: " +
                    ex.Message);
            }
        }

        private static void Command(int n)
        {
            switch (n)
            {
                case 1:
                    if (GuidebotGoalRouter.ShouldHandleFindObjective())
                    {
                        GuidebotGoalRouter.ActivateCurrentGoal(Robot.m_guidebot);
                        break;
                    }
                    int next = Robot.FindNextGuidebotObjective(
                        force_find: true);
                    if (next == -1)
                    {
                        Debug.Log("[GuideBotCommands] find " +
                            "objective: none remaining");
                        return;
                    }
                    Robot.m_guidebot_goal =
                        (AIGuidebotSubmodeType)next;
                    Debug.Log("[GuideBotCommands] find objective" +
                        " -> " + (AIGuidebotSubmodeType)next);
                    break;
                case 2:
                    GuidebotGoalRouter.Deactivate("F4 return to ship");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.GO_TO_PLAYER;
                    Debug.Log("[GuideBotCommands] return to ship" +
                        " (GO_TO_PLAYER goal; SetGoal handling " +
                        "unproven earmark)");
                    break;
                case 3:
                    GuidebotGoalRouter.Deactivate("F4 escort/wait");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.WANDER_NEAR_PLAYER;
                    Debug.Log("[GuideBotCommands] escort/wait " +
                        "(WANDER_NEAR_PLAYER goal; unproven " +
                        "earmark)");
                    break;
                case 8:
                    s_chatter = !s_chatter;
                    Debug.Log("[GuideBotCommands] chatter " +
                        (s_chatter ? "allowed" : "disallowed") +
                        " (flag only, no consumer yet)");
                    break;
                default:
                    Debug.Log("[GuideBotCommands] command " + n +
                        " not wired yet (find shield/energy/" +
                        "powerup/robot/thief/marker, exit, " +
                        "repair, rename, use item are named " +
                        "earmarks; see report)");
                    break;
            }
        }

        internal static void DrawMenu()
        {
            if (s_failed)
                return;
            if (s_wheelOpen)
                DrawWheel();
            if (!s_open)
                return;
            string[] lines =
            {
                "GUIDEBOT (F4)",
                "1 Find Objective",
                "2 Return to Ship",
                "3 Escort / Wait",
                "4 Find Shield (not wired)",
                "5 Find Energy (not wired)",
                "6 Find Powerup (not wired)",
                "7 Find Robot/Thief (not wired)",
                "8 Chatter " + (s_chatter ? "on" : "off"),
                "9 Exit/Repair/Rename (not wired)",
                "Esc close",
            };
            GUI.Box(new Rect(40, 40, 320, 24 * lines.Length + 16),
                string.Join("\n", lines));
        }

        private static void DrawWheel()
        {
            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;
            float radius = Mathf.Min(Screen.width,
                Screen.height) * 0.34f;
            var style = new GUIStyle(GUI.skin.label);
            style.alignment = TextAnchor.MiddleCenter;
            style.fontSize = 20;
            for (int i = 0; i < 12; i++)
            {
                double a = i * Math.PI / 6.0;
                float x = cx + (float)Math.Sin(a) * radius;
                float y = cy - (float)Math.Cos(a) * radius;
                style.normal.textColor = i == s_wheelSector
                    ? Color.yellow : Color.white;
                GUI.Label(new Rect(x - 110, y - 16, 220, 32),
                    (i == s_wheelSector ? "> " : "") +
                    WheelLabels[i], style);
            }
            style.normal.textColor = Color.cyan;
            GUI.Label(new Rect(cx - 160, cy - 16, 320, 32),
                s_wheelSector >= 0
                    ? WheelLabels[s_wheelSector]
                    : "GUIDEBOT (stick to select)", style);
        }
    }

    public class GuideBotCommandsDriver : MonoBehaviour
    {
        private void Update() { GuideBotCommands.Tick(); }
        private void OnGUI() { GuideBotCommands.DrawMenu(); }
    }
}
