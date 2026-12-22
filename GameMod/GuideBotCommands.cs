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

    internal static class GuideBotCommands
    {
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
            if (!s_open || s_failed)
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
    }

    public class GuideBotCommandsDriver : MonoBehaviour
    {
        private void Update() { GuideBotCommands.Tick(); }
        private void OnGUI() { GuideBotCommands.DrawMenu(); }
    }
}
