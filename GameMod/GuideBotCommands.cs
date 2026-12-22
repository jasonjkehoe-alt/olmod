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
    // Dec 22 2026 (L3 flight: "menu comes up, commands don't
    // act"): every menu entry now acts or is not on the menu.
    //   1 Find Objective: GuidebotGoalRouter (universal route
    //     tiers; L1 canonical spawn->key stock path preserved).
    //   2 Return to Ship: router Player target (tracks ship) --
    //     the old code set only m_guidebot_goal, which stock
    //     GuidebotSetGoal overwrote; submode is what acts.
    //   3 Escort/Wait: AI_guidebot_submode = WANDER_NEAR_PLAYER
    //     (same fix; goal enum alone did nothing).
    //   4/5/6 Find Shield/Energy/Powerup: nearest live item of
    //     that type -> router Command target (same route tiers
    //     as Find Objective, incl. terrain/outdoor staging).
    //   7 Find Robot/Thief: thief if live, else nearest robot.
    //   8 Chatter toggle: consumer is the router's phase HUD
    //     messages (waiting/coming-back/come-on).
    // Exit ship / repair / rename / use item / find marker have
    // no honest implementation (bot always out, no supplies or
    // markers in converted levels) and are NOT on the menu --
    // removed Dec 22 instead of "(not wired)" entries Jason
    // could press to no effect. Every command gives HUD
    // feedback, including none-found / unreachable.
    // Shift+1..8 are D3 quick commands (no menu needed).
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

    internal static class GuideBotCommands
    {
        private static GameObject s_driver;
        private static bool s_open;
        private static bool s_chatter = true;
        internal static bool ChatterEnabled { get { return s_chatter; } }
        private static bool s_failed;

        internal static void EnsureDriver()
        {
            if (s_driver != null || s_failed)
                return;
            s_driver = new GameObject("GuideBotCommandsDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<GuideBotCommandsDriver>();
            Debug.Log("[GuideBotCommands] F4 menu driver live " +
                "(1-8 wired Dec 22; unwired D3 entries removed)");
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
            // D3 quick commands: Shift+number, menu closed.
            if (!s_open && (Input.GetKey(KeyCode.LeftShift) ||
                    Input.GetKey(KeyCode.RightShift)))
            {
                for (int n = 1; n <= 8; n++)
                    if (Input.GetKeyDown(KeyCode.Alpha0 + n))
                    {
                        Command(n);
                        return;
                    }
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

        private static void Hud(string msg)
        {
            try { GameplayManager.AddHUDMessage(msg, -1, true); }
            catch (Exception) { }
            Debug.Log("[GuideBotCommands] " + msg);
        }

        private static Robot Bot()
        {
            return Robot.m_guidebot;
        }

        // Nearest live item matching a predicate, from the bot.
        private static bool FindLiveItem(
            Func<Item, bool> match, out Vector3 pos, out int seg,
            out string label)
        {
            pos = Vector3.zero; seg = -1; label = null;
            Robot bot = Bot();
            if (bot == null || RobotManager.m_master_item_list == null)
                return false;
            Vector3 from = bot.transform.position;
            float best = float.MaxValue;
            for (int i = 0; i < RobotManager.m_master_item_list.Count; i++)
            {
                Item it = RobotManager.m_master_item_list[i];
                if (it == null || it.gameObject == null ||
                    !it.gameObject.activeInHierarchy || !match(it))
                    continue;
                float d = Vector3.Distance(from, it.transform.position);
                if (d < best)
                {
                    best = d;
                    pos = it.transform.position;
                    seg = it.m_current_segment;
                    label = it.m_type.ToString();
                }
            }
            return seg >= 0 || best < float.MaxValue;
        }

        private static bool FindLiveRobot(out Vector3 pos, out int seg,
            out string label)
        {
            pos = Vector3.zero; seg = -1; label = null;
            Robot bot = Bot();
            if (bot == null || RobotManager.m_master_robot_list == null)
                return false;
            Vector3 from = bot.transform.position;
            float best = float.MaxValue;
            float bestThief = float.MaxValue;
            Vector3 thiefPos = Vector3.zero;
            int thiefSeg = -1;
            for (int i = 0; i < RobotManager.m_master_robot_list.Count; i++)
            {
                Robot r = RobotManager.m_master_robot_list[i];
                if (r == null || r.m_is_guide_bot || r.c_go == null ||
                    !r.c_go.activeInHierarchy || r.m_hp <= 0f)
                    continue;
                float d = Vector3.Distance(from, r.transform.position);
                string name = r.c_go.name != null
                    ? r.c_go.name.ToLowerInvariant() : "";
                if (name.Contains("thief") && d < bestThief)
                {
                    bestThief = d;
                    thiefPos = r.transform.position;
                    thiefSeg = r.SegmentIndex;
                }
                if (d < best)
                {
                    best = d;
                    pos = r.transform.position;
                    seg = r.SegmentIndex;
                    label = "ROBOT";
                }
            }
            if (thiefSeg >= 0 || bestThief < float.MaxValue)
            {
                pos = thiefPos; seg = thiefSeg; label = "THIEF";
                return true;
            }
            return best < float.MaxValue;
        }

        private static void FindTarget(string title, bool found,
            Vector3 pos, int seg, string label)
        {
            Robot bot = Bot();
            if (bot == null)
            {
                Hud("GUIDEBOT NOT DEPLOYED");
                return;
            }
            if (!found)
            {
                Hud("NO " + title.ToUpperInvariant() + " FOUND");
                return;
            }
            bool outdoor = seg >= 0 &&
                Robot_DoPathfindMovement_GuidebotSteering
                    .IsTerrainCube(seg) &&
                Robot_DoPathfindMovement_GuidebotSteering
                    .ResolveAnchorSegment(pos, seg) == seg;
            bool ok = GuidebotGoalRouter.ActivateTarget(bot, pos, seg,
                outdoor, title + (label != null ? " (" + label + ")" : ""),
                -1, -1, GuidebotGoalRouter.TargetKind.Command);
            if (!ok)
                Hud(title.ToUpperInvariant() + " UNREACHABLE");
        }

        private static void Command(int n)
        {
            Robot bot = Bot();
            switch (n)
            {
                case 1:
                    if (GuidebotGoalRouter.ShouldHandleFindObjective())
                    {
                        if (!GuidebotGoalRouter.ActivateCurrentGoal(bot))
                            Hud("OBJECTIVE UNREACHABLE / NONE ACTIVE");
                        break;
                    }
                    int next = Robot.FindNextGuidebotObjective(
                        force_find: true);
                    if (next == -1)
                    {
                        Hud("NO OBJECTIVE REMAINING");
                        return;
                    }
                    Robot.m_guidebot_goal =
                        (AIGuidebotSubmodeType)next;
                    Hud("FIND OBJECTIVE: " +
                        (AIGuidebotSubmodeType)next);
                    break;
                case 2:
                {
                    // Return to Ship: router Player target tracks
                    // the ship through the same route tiers.
                    PlayerShip ship = GameManager.m_player_ship;
                    if (bot == null || ship == null)
                    {
                        Hud("GUIDEBOT NOT DEPLOYED");
                        break;
                    }
                    bool ok = GuidebotGoalRouter.ActivateTarget(bot,
                        ship.transform.position, ship.SegmentIndex,
                        ship.SegmentIndex >= 0 &&
                            Robot_DoPathfindMovement_GuidebotSteering
                                .IsTerrainCube(ship.SegmentIndex),
                        "Return to Ship", -1, -1,
                        GuidebotGoalRouter.TargetKind.Player);
                    if (!ok)
                    {
                        // Fallback that still acts: stock submode.
                        GuidebotGoalRouter.Deactivate("F4 return fallback");
                        Robot.AI_guidebot_submode =
                            AIGuidebotSubmodeType.GO_TO_PLAYER;
                        Robot.m_guidebot_goal =
                            AIGuidebotSubmodeType.NONE;
                        Robot.m_guidebot_lead_mode =
                            Robot.GuidebotLeadModes.TO_PLAYER;
                        Hud("RETURNING TO SHIP");
                    }
                    break;
                }
                case 3:
                    GuidebotGoalRouter.Deactivate("F4 escort/wait");
                    Robot.AI_guidebot_submode =
                        AIGuidebotSubmodeType.WANDER_NEAR_PLAYER;
                    Robot.m_guidebot_goal = AIGuidebotSubmodeType.NONE;
                    Robot.m_guidebot_lead_mode =
                        Robot.GuidebotLeadModes.TO_PLAYER;
                    Hud("GUIDEBOT ESCORTING / WAITING");
                    break;
                case 4:
                {
                    Vector3 pos; int seg; string label;
                    bool found = FindLiveItem(
                        it => it.m_type == ItemType.POWERUP_SHIELD,
                        out pos, out seg, out label);
                    FindTarget("Shield", found, pos, seg, label);
                    break;
                }
                case 5:
                {
                    Vector3 pos; int seg; string label;
                    bool found = FindLiveItem(
                        it => it.m_type == ItemType.POWERUP_ENERGY ||
                              it.m_type == ItemType.POWERUP_AMMO,
                        out pos, out seg, out label);
                    FindTarget("Energy", found, pos, seg, label);
                    break;
                }
                case 6:
                {
                    Vector3 pos; int seg; string label;
                    bool found = FindLiveItem(
                        it => it.m_type != ItemType.NONE &&
                              it.m_type != ItemType.NUM &&
                              it.m_type != ItemType.KEY_SECURITY,
                        out pos, out seg, out label);
                    FindTarget("Powerup", found, pos, seg, label);
                    break;
                }
                case 7:
                {
                    Vector3 pos; int seg; string label;
                    bool found = FindLiveRobot(out pos, out seg, out label);
                    FindTarget("Robot", found, pos, seg, label);
                    break;
                }
                case 8:
                    s_chatter = !s_chatter;
                    Hud("GUIDEBOT CHATTER " +
                        (s_chatter ? "ON" : "OFF"));
                    break;
                default:
                    Hud("NO GUIDEBOT COMMAND " + n +
                        " (1-8; exit/repair/rename/marker not in D3 levels)");
                    break;
            }
        }

        internal static void DrawMenu()
        {
            if (!s_open || s_failed)
                return;
            string[] lines =
            {
                "GUIDEBOT (F4)",
                "1 Find Objective",
                "2 Return to Ship",
                "3 Escort / Wait",
                "4 Find Shield",
                "5 Find Energy",
                "6 Find Powerup",
                "7 Find Robot/Thief",
                "8 Chatter " + (s_chatter ? "on" : "off"),
                "Shift+1-8 quick commands",
                "Esc close",
            };
            GUI.Box(new Rect(40, 40, 320, 24 * lines.Length + 16),
                string.Join("\n", lines));
        }
    }

    public class GuideBotCommandsDriver : MonoBehaviour
    {
        private void Update() { GuideBotCommands.Tick(); }
        private void OnGUI() { GuideBotCommands.DrawMenu(); }
    }
}
