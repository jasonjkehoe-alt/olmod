using System;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 bot turn rate (Dec 26 2026 engine-fix slice 4,
    // ranked modifier #4). D3 truth (AImain.cpp
    // AITurnTowardsDir/AITurnTowardsMatrix): a bot turns
    // toward its goal direction at a CONSTANT angular
    // rate, max_turn_rate angle-units/s (65536/turn),
    // scaled by Diff_ai_rotspeed {0.7,0.8,1,1.1,1.2}
    // at init -- walkers (MT_WALKING) exempt from the
    // difficulty scale. No turn when the goal is inside
    // a 1-degree deadband (5 degrees for size > 32 D3
    // units); otherwise the step is min(goal angle,
    // rate x dt), snapping the last partial step.
    // max_delta_turn_rate has no consumer in AImain.cpp
    // (copied at init only), so there is no angular
    // acceleration ramp to reproduce. Census L1-L15:
    // 69 types, 61 mobile 4.4-197.8 deg/s, median
    // 90.6; 8 turret types carry 0 (their D3 aim is
    // turret-submodel rotation, not body turn).
    //
    // Stock delivered instead: Robot.AimTowardsTarget /
    // AimTowardsPoint rotate by
    // min(angle x 0.01 x bank, 0.3 deg) x aim_str x
    // FIXED_FT_RATIO per call -- a proportional settle.
    // Delivered angular velocity (aim_str 3) caps near
    // 108 deg/s at large angle but decays with the
    // remaining angle (36 deg/s at 10 deg, 3.6 at
    // 1 deg), so the final settle crawls where D3
    // arrives at full rate and stops. The D3 value was
    // carried raw in the sidecar and never applied;
    // stock dl_turn_rate_scale {0.85..1.25} and the
    // carrier aim_str stood in its place.
    //
    // This consumer replaces the stock step for latched
    // D3 robots (RobotAi.TryGetAi, placed/matcen/
    // save-load/reveal identity) on D3 SP levels only:
    // minimal rotation of the current orientation
    // toward the goal direction (AITurnTowardsDir
    // shape -- forward moves, no stock side-bank roll),
    // capped at the D3 rate. AimTowardsTarget keeps
    // stock lead (MaybeLeadTarget, slice 3 scaling)
    // and the cloaked/wind-tunnel fail-opens; the
    // aim_str argument, dl_turn and dl_charger_turn
    // multipliers no longer modify a D3 bot's turn.
    // Turret-class bots (rate 0) keep stock root aim:
    // freezing the root would freeze the stock fire
    // gate (m_target_angle_diff from root forward)
    // for every turret without a head driver -- the
    // D3 turret-submodel aim (Diff_ai_turret_speed)
    // is a named earmark, SwatterAim head snap
    // included. GuideBot is never latched and keeps
    // stock steering. Surface walkers turn in
    // SurfaceWalker at this same rate (was an invented
    // 240 deg/s cap).
    internal static class D3BotTurn
    {
        private const string kTag = "[D3BotTurn]";

        // difficulty.cpp Diff_ai_rotspeed, D3 0..4.
        private static readonly float[] kRotSpeed =
            { 0.70f, 0.80f, 1.00f, 1.10f, 1.20f };

        internal const float kAngleUnitsPerTurn = 65536f;
        internal const float kDeadbandDeg = 1f;
        internal const float kBigDeadbandDeg = 5f;
        internal const float kBigSizeD3 = 32f;
        // Converter SCALE: D3 units to metres.
        internal const float kScale = 0.20f;

        // Delivered constant rate in deg/s for a raw
        // sidecar max_turn_rate. Pure. Walker exempt
        // from difficulty scaling (AImain.cpp:3787);
        // Insane+ clamps to D3 Insane, identity tiers.
        internal static float TurnRateDegPerSec(
            float rawUnits, int? movementType,
            int overloadDifficulty)
        {
            if (rawUnits <= 0f)
                return 0f;
            float deg = rawUnits / kAngleUnitsPerTurn
                        * 360f;
            if (movementType.HasValue &&
                movementType.Value == 3)
                return deg;
            return deg * kRotSpeed[
                D3Difficulty.MapLevel(
                    overloadDifficulty)];
        }

        // AITurnTowardsDir deadband. Pure.
        internal static float DeadbandDeg(float sizeD3)
        {
            return sizeD3 > kBigSizeD3
                ? kBigDeadbandDeg : kDeadbandDeg;
        }

        // One constant-rate step toward the goal.
        // Pure: 0 inside the deadband, else
        // min(angle, rate x dt) -- full rate until
        // arrival, then snap. No proportional decay.
        internal static float StepDeg(float angleDeg,
            float rateDegPerSec, float dt,
            float deadbandDeg)
        {
            if (angleDeg <= deadbandDeg ||
                rateDegPerSec <= 0f || dt <= 0f)
                return 0f;
            float step = rateDegPerSec * dt;
            return step < angleDeg ? step : angleDeg;
        }

        // Time to bring the goal inside the deadband
        // at constant rate (aim lag). Pure.
        internal static float AimLagSeconds(
            float angleDeg, float rateDegPerSec,
            float deadbandDeg)
        {
            if (angleDeg <= deadbandDeg)
                return 0f;
            if (rateDegPerSec <= 0f)
                return float.PositiveInfinity;
            return (angleDeg - deadbandDeg) /
                   rateDegPerSec;
        }

        // Stock proportional step oracle (decompile
        // AimTowardsTarget/Point): per-call degrees
        // for a fixed step dt. Pure; verifier/bad-
        // control arithmetic, not a runtime path.
        internal static float StockStepDeg(
            float angleDeg, float aimStr, float dt)
        {
            float a = angleDeg * 0.01f;
            if (a > 0.3f) a = 0.3f;
            return a * aimStr * (dt * 120f);
        }

        // Drive decision. Pure: only a latched D3 bot
        // with a positive D3 rate on a D3 SP level;
        // turrets (0), GuideBot and stock bots keep
        // the stock consumer.
        internal static bool ShouldDrive(bool isD3Level,
            bool latched, bool isGuideBot,
            float rateDegPerSec)
        {
            return isD3Level && latched && !isGuideBot &&
                   rateDegPerSec > 0f;
        }

        // ---- Runtime ----

        private static MethodInfo s_leadMethod;
        private static bool s_leadProbed;
        private static bool s_loggedActive;

        private static bool TryRate(Robot robot,
            out float rateDegPerSec,
            out D3Sidecar.RobotAiRecord ai)
        {
            rateDegPerSec = 0f;
            ai = null;
            if (robot == null || robot.m_is_guide_bot)
                return false;
            if (!RobotAi.TryGetAi(robot, out ai) ||
                ai == null || !ai.MaxTurnRateRaw.HasValue)
                return false;
            rateDegPerSec = TurnRateDegPerSec(
                ai.MaxTurnRateRaw.Value, ai.MovementType,
                D3Difficulty.CurrentDifficulty());
            return ShouldDrive(
                D3UpgradeScreen.IsD3Level(), true, false,
                rateDegPerSec);
        }

        private static float SizeD3(Robot robot)
        {
            try
            {
                Collider col =
                    robot.GetComponent<Collider>();
                if (col == null)
                    return 0f;
                Vector3 e = col.bounds.extents;
                float r = Math.Max(e.x,
                    Math.Max(e.y, e.z));
                return r / kScale;
            }
            catch
            {
                return 0f;
            }
        }

        // Rotate the robot toward goalDir at the D3
        // constant rate for one stock aim call. dt is
        // FRAMETIME_FIXED, the same per-call step the
        // stock FIXED_FT_RATIO scaling assumes.
        private static void TurnToward(Robot robot,
            Vector3 goalDir, float rateDegPerSec)
        {
            if (goalDir.sqrMagnitude < 0.0001f)
                return;
            goalDir.Normalize();
            Transform tr = robot.transform;
            Vector3 forward = tr.forward;
            float angle = Vector3.Angle(forward,
                                        goalDir);
            float step = StepDeg(angle, rateDegPerSec,
                RUtility.FRAMETIME_FIXED,
                DeadbandDeg(SizeD3(robot)));
            if (step <= 0f)
                return;
            Quaternion desired =
                Quaternion.FromToRotation(forward,
                                         goalDir) *
                tr.rotation;
            Quaternion next = Quaternion.RotateTowards(
                tr.rotation, desired, step);
            Rigidbody rb = robot.c_rigidbody;
            if (rb != null)
                rb.MoveRotation(next);
            else
                tr.rotation = next;
            if (!s_loggedActive)
            {
                s_loggedActive = true;
                Debug.Log(kTag + " constant-rate turn" +
                          " active (first rate " +
                          rateDegPerSec.ToString("0.0") +
                          " deg/s)");
            }
        }

        // Stock lead, preserved exactly (slice 3 field
        // scaling feeds it): private MaybeLeadTarget
        // by cached reflection, fail-open to the raw
        // target diff.
        private static Vector3 LeadDiff(Robot robot,
            Vector3 targetDiff)
        {
            try
            {
                if (!s_leadProbed)
                {
                    s_leadProbed = true;
                    s_leadMethod = typeof(Robot).GetMethod(
                        "MaybeLeadTarget",
                        BindingFlags.NonPublic |
                        BindingFlags.Instance);
                }
                if (s_leadMethod == null)
                    return targetDiff;
                object[] args =
                    new object[] { Vector3.zero };
                s_leadMethod.Invoke(robot, args);
                return (Vector3)args[0];
            }
            catch
            {
                return targetDiff;
            }
        }

        internal static bool AimTargetPrefix(Robot robot,
            Vector3 targetDiff, bool inWindTunnel)
        {
            try
            {
                if (inWindTunnel)
                    return true;
                float rate;
                D3Sidecar.RobotAiRecord ai;
                if (!TryRate(robot, out rate, out ai))
                    return true;
                Vector3 diff = targetDiff;
                bool cloaked = false;
                try
                {
                    cloaked = GameManager.m_local_player
                        .m_cloaked;
                }
                catch { }
                if (!cloaked)
                    diff = LeadDiff(robot, diff);
                if (diff.magnitude <= 0.1f)
                    return false;
                TurnToward(robot, diff, rate);
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " AimTowardsTarget" +
                          " fail-open: " + ex.Message);
                return true;
            }
        }

        internal static bool AimPointPrefix(Robot robot,
            Vector3 pos, bool inWindTunnel)
        {
            try
            {
                if (inWindTunnel)
                    return true;
                float rate;
                D3Sidecar.RobotAiRecord ai;
                if (!TryRate(robot, out rate, out ai))
                    return true;
                Vector3 diff = pos -
                    robot.transform.position;
                if (diff.magnitude <= 0.1f)
                    return false;
                TurnToward(robot, diff, rate);
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " AimTowardsPoint" +
                          " fail-open: " + ex.Message);
                return true;
            }
        }

        // AITurnTowardsMatrix shape: full desired
        // orientation (forward + up), same constant
        // rate cap on the total angle.
        internal static bool AimPointUpPrefix(
            Robot robot, Vector3 pos, Vector3 up)
        {
            try
            {
                float rate;
                D3Sidecar.RobotAiRecord ai;
                if (!TryRate(robot, out rate, out ai))
                    return true;
                Vector3 diff = pos -
                    robot.transform.position;
                if (diff.magnitude <= 0.1f)
                    return false;
                Quaternion desired =
                    Quaternion.LookRotation(
                        diff.normalized, up);
                Transform tr = robot.transform;
                float angle = Quaternion.Angle(
                    tr.rotation, desired);
                float step = StepDeg(angle, rate,
                    RUtility.FRAMETIME_FIXED,
                    DeadbandDeg(SizeD3(robot)));
                if (step > 0f)
                {
                    Quaternion next =
                        Quaternion.RotateTowards(
                            tr.rotation, desired, step);
                    Rigidbody rb = robot.c_rigidbody;
                    if (rb != null)
                        rb.MoveRotation(next);
                    else
                        tr.rotation = next;
                }
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag +
                          " AimTowardsPointWithUpVector" +
                          " fail-open: " + ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Robot), "AimTowardsTarget")]
    internal class D3BotTurn_Robot_AimTowardsTarget
    {
        static bool Prefix(Robot __instance,
            Vector3 ___m_target_diff,
            bool ___m_in_wind_tunnel)
        {
            return D3BotTurn.AimTargetPrefix(__instance,
                ___m_target_diff, ___m_in_wind_tunnel);
        }
    }

    [HarmonyPatch(typeof(Robot), "AimTowardsPoint")]
    internal class D3BotTurn_Robot_AimTowardsPoint
    {
        static bool Prefix(Robot __instance, Vector3 pos,
            bool ___m_in_wind_tunnel)
        {
            return D3BotTurn.AimPointPrefix(__instance,
                pos, ___m_in_wind_tunnel);
        }
    }

    [HarmonyPatch(typeof(Robot),
        "AimTowardsPointWithUpVector")]
    internal class D3BotTurn_Robot_AimPointUp
    {
        static bool Prefix(Robot __instance, Vector3 pos,
            Vector3 up_vector)
        {
            return D3BotTurn.AimPointUpPrefix(__instance,
                pos, up_vector);
        }
    }
}
