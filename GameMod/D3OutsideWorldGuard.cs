using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Outside-world log flood guard (Dec 26 2026, L5
    // flight slice): 40,340 lines of stock
    // "Warning: Robot entity_enemy_RecoilB(Clone) (Robot)
    // is outside the world!" in one L5 attempt, from just
    // after R4's death to the fail restart, ~65% of the
    // log. Mechanism (decompile 1.1.1886.0):
    // RobotManager.ActivateRobot runs the relevance sweep
    // for asleep/lurking or inactive robots and calls
    // RobotInRelevantSegment, which -- when the robot is
    // not believed-valid -- calls
    // FindSegmentContainingWorldPosition; on -1 (position
    // in no segment: inside reactor/wall geometry or off
    // the segment mesh) it Debug.Logs the warning and
    // returns false, every sweep, i.e. per frame, for as
    // long as that robot sits asleep/lurking outside the
    // segment mesh. RecoilB is the Squid carrier; the
    // flood bot is a released objective Squid that went
    // asleep/lurking outside a segment and never
    // reactivated (named earmark: the stuck bot itself;
    // its position/mode were not in the stock line).
    //
    // Fix, D3 sidecar-bound SP levels only (same
    // D3UpgradeScreen.IsD3Level gate as D3Trichord;
    // vanilla untouched): intercept exactly the -1 case
    // and return stock's false without the per-frame
    // line, logging once per robot instance with
    // position/mode/submode/hp so the next flight names
    // the stuck bot. Every other case runs stock
    // unchanged (the segment lookup is repeated by
    // stock, which then sets m_current_segment itself).
    internal static class D3OutsideWorldGuard
    {
        private const string kTag = "[D3OutsideWorld]";
        private static readonly HashSet<int> s_logged =
            new HashSet<int>();

        // Pure (verifier): intercept only the D3-level
        // outside-segment case; believed-valid robots and
        // in-segment robots always run stock.
        internal static bool ShouldIntercept(bool isD3,
            bool believedValid, int segment)
        {
            return isD3 && !believedValid && segment == -1;
        }

        internal static bool Prefix(Robot robot,
            ref bool __result)
        {
            try
            {
                if (robot == null ||
                    robot.m_believed_valid_current_segment)
                    return true;
                if (!D3UpgradeScreen.IsD3Level())
                    return true;
                int segment = RobotManager
                    .FindSegmentContainingWorldPosition(
                        robot.transform.localPosition,
                        robot.m_current_segment);
                if (!ShouldIntercept(true, false, segment))
                    return true;
                int id = robot.GetInstanceID();
                if (s_logged.Add(id))
                {
                    Debug.Log(kTag + " robot outside segment " +
                        "mesh (stock warning suppressed, " +
                        "once per robot): " +
                        robot.gameObject.name +
                        " pos=" +
                        robot.transform.localPosition +
                        " mode=" + robot.AI_mode +
                        " submode=" + robot.AI_submode +
                        " hp=" + robot.m_hp +
                        " active=" +
                        robot.gameObject.activeSelf);
                }
                __result = false;
                return false;
            }
            catch (Exception)
            {
                // Fail open to stock, flood included.
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(RobotManager),
        "RobotInRelevantSegment")]
    internal class D3OutsideWorldGuard_RobotManager
    {
        static bool Prefix(Robot robot, ref bool __result)
        {
            return D3OutsideWorldGuard.Prefix(robot,
                ref __result);
        }
    }
}
