using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Diff_robot_damage consumer (Wave 3, Dec 14, 2026).
    // Named default (D3Difficulty header): on a bound D3 SP
    // level, net damage-to-robots scaling is the D3 table
    // {2.75,1.5,1,0.8,0.6}, not stock dl_hp_scale -- robot
    // HP is D3-true since Wave 1C, so stock scaling would
    // double-count difficulty. Stock applies dl_hp_scale
    // hit-side inside Robot.ApplyDamage (IL-verified on the
    // real Assembly-CSharp, Dec 14), so this prefix scales
    // incoming damage by Diff/dl_hp_scale and the net is
    // exactly D3. Hotshot correction is 1.0: the
    // flight-proven baseline is unchanged.
    //
    // Scope mirrors damage.cpp ApplyDamageToGeneric: every
    // non-scripted hit on a generic scales, whoever fired
    // (player, bot, explosion). force_death is the scripted
    // analogue and is not scaled. The GuideBot is excluded
    // (friendly; RobotHp excludes it too). Multiplayer and
    // stock levels: stock scaling stands.
    //
    // Track A (Dec 16 2026, Jason L1 Trainee: everything
    // one-shot, slow/easy bots): the net damage scalar is
    // D3-exact (laser 7.5 x 2.75 = 20.6/bolt at Trainee;
    // RAS 55 = 3 bolts, Swatter 500 = 25 bolts -- not a
    // literal one-shot), but the correction inflated
    // di.damage before stock ApplyDamage computed stun
    // from it (di.damage x stun_multiplier x
    // dl_robot_stun Trainee 1.3), so Trainee hits stun-
    // locked bots far beyond stock -- D3 has no such
    // freeze. stun_multiplier is divided by the same
    // correction so stun sees the raw weapon damage.
    // First hit per robot is logged (hp before, raw and
    // net damage) so the next flight log proves
    // shots-to-kill instead of relying on feel.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelRobotDamage)]
    public class GameplayManager_StartLevel_RobotDamage
    {
        static void Postfix()
        {
            try { RobotDamage.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3RobotDamage] StartLevel postfix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(Robot), "ApplyDamage")]
    public class Robot_ApplyDamage_RobotDamage
    {
        static void Prefix(Robot __instance, ref DamageInfo di)
        {
            try { RobotDamage.Scale(__instance, ref di); }
            catch (Exception ex)
            {
                Debug.Log("[D3RobotDamage] prefix failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    public static class RobotDamage
    {
        private static bool s_active;
        private static float s_correction = 1.0f;
        private static int s_difficulty;
        private static readonly HashSet<int> s_firstHitLogged =
            new HashSet<int>();

        internal static void StartLevel()
        {
            s_active = false;
            s_correction = 1.0f;
            s_firstHitLogged.Clear();
            try
            {
                if (GameplayManager.IsMultiplayer ||
                    GameplayManager.Level == null ||
                    !GameplayManager.Level.IsAddOn ||
                    D3Sidecar.Get() == null)
                    return;
                int difficulty =
                    D3Difficulty.CurrentDifficulty();
                s_difficulty = difficulty;
                s_correction =
                    D3Difficulty.RobotDamageCorrection(difficulty);
                s_active = true;
                Debug.Log("[D3RobotDamage] Diff_robot_damage " +
                    "net scalar " +
                    D3Difficulty.RobotDamageScalar(difficulty) +
                    " at difficulty " + difficulty +
                    " (D3 bot tier " +
                    D3Difficulty.MapLevel(difficulty) +
                    ", D3-true tiers Dec 26 2026)" +
                    " (correction x" + s_correction +
                    " over stock dl_hp_scale)");
            }
            catch (Exception ex)
            {
                s_active = false;
                Debug.Log("[D3RobotDamage] StartLevel failed " +
                    "(stock scaling stands): " + ex.Message);
            }
        }

        internal static void Scale(Robot robot, ref DamageInfo di)
        {
            // Universal NaN firewall (Dec 18 crash): stock
            // ApplyDamage normalizes push_dir; a zero/NaN
            // dir (blast at centre, burn/lightning ticks)
            // made velocity NaN. Sanitize every hit.
            if (float.IsNaN(di.damage) ||
                float.IsInfinity(di.damage))
                di.damage = 0f;
            if (float.IsNaN(di.push_force) ||
                float.IsInfinity(di.push_force))
                di.push_force = 0f;
            Vector3 pd = di.push_dir;
            if (float.IsNaN(pd.x) || float.IsNaN(pd.y) ||
                float.IsNaN(pd.z) ||
                float.IsInfinity(pd.x) ||
                float.IsInfinity(pd.y) ||
                float.IsInfinity(pd.z) ||
                pd.sqrMagnitude < 0.0001f)
                di.push_dir = Vector3.up;
            // Dec 28 bundle5: first hit ends neutral
            // passivity (D3AiFlags), even on stock levels
            // of the registry (empty there, cheap).
            if (robot != null && !di.force_death)
                D3AiFlags.NoteShot(robot);
            if (!s_active || robot == null ||
                robot.m_is_guide_bot || di.force_death)
                return;
            if (s_firstHitLogged.Add(robot.GetInstanceID()))
                Debug.Log("[D3RobotDamage] first hit " +
                    robot.robot_type + " hp_before=" +
                    robot.m_hp + "/" + robot.m_hp_starting +
                    " raw_damage=" + di.damage +
                    " net_damage=" + (di.damage *
                        D3Difficulty.RobotDamageScalar(
                            s_difficulty)) +
                    " difficulty=" + s_difficulty +
                    " name=" + robot.name +
                    " pos=(" +
                    robot.transform.position.x.ToString("F1") +
                    "," +
                    robot.transform.position.y.ToString("F1") +
                    "," +
                    robot.transform.position.z.ToString("F1") +
                    ") seg=" + robot.SegmentIndex);
            if (s_correction != 1.0f)
            {
                di.damage *= s_correction;
                // Stock stun is computed from di.damage;
                // de-inflate so the correction does not
                // stun-lock bots at low difficulty.
                di.stun_multiplier /= s_correction;
            }
        }
    }
}
