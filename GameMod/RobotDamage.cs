using System;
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

        internal static void StartLevel()
        {
            s_active = false;
            s_correction = 1.0f;
            try
            {
                if (GameplayManager.IsMultiplayer ||
                    GameplayManager.Level == null ||
                    !GameplayManager.Level.IsAddOn ||
                    D3Sidecar.Get() == null)
                    return;
                int difficulty =
                    D3Difficulty.CurrentDifficulty();
                s_correction =
                    D3Difficulty.RobotDamageCorrection(difficulty);
                s_active = true;
                Debug.Log("[D3RobotDamage] Diff_robot_damage " +
                    "net scalar " +
                    D3Difficulty.RobotDamageScalar(difficulty) +
                    " at difficulty " + difficulty +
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
            if (!s_active || robot == null ||
                robot.m_is_guide_bot || di.force_death)
                return;
            if (s_correction != 1.0f)
                di.damage *= s_correction;
        }
    }
}
