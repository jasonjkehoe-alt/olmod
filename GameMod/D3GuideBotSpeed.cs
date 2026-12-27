using System;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 GuideBot speed + deactivate/energy truth
    // (Dec 26 2026 engine-fix slice 5).
    //
    // Stock Overload hologuide (decompile 1.1.1886.0,
    // Robot.SpawnGuidebot / DoPathfindMovement /
    // DoModeGuidebot): AI_path_move_speed = 20,
    // rigidbody drag = 1.5, and the path force is
    //   accel = 20 * factor, terminal = accel / drag
    //   lead (any submode but GO_TO_PLAYER):
    //     factor = 1.5 - min(20, target_dist)/20
    //     player close: 1.5 -> terminal 20.0 m/s
    //     player 10 m:  1.0 -> terminal 13.3 m/s
    //     player >=20 m behind: 0.5 -> 6.7 m/s
    //   follow (GO_TO_PLAYER):
    //     factor = min(20, target_dist)/20
    //     far: 1.0 -> 13.3 m/s, 10 m: 0.5 -> 6.7,
    //     5 m: 0.25 -> 3.3 (arrival shaping)
    // The lead shape is backwards for a D3 GuideBot:
    // the farther the player falls behind, the slower
    // the bot leads, down to 6.7 m/s -- under half
    // player cruise (14.2) -- so it cannot lead a
    // D3 level at D3 pace and the player must either
    // wait on it or outrun its route.
    //
    // D3 truth: the GuideBot is a physical robot with
    // a max_velocity cap (AImain.cpp AIMoveTowardsDir:
    // goal_velocity = dir * max_velocity * scale;
    // AIDetermineSpeed normal scale 1.0). At the
    // converter 0.20 scale the delivered cap is
    // 12 m/s, independent of player distance. This
    // consumer delivers that cap on D3 sidecar-bound
    // SP levels only (D3UpgradeScreen.IsD3Level;
    // vanilla/MP/CM stock):
    //   lead/goal submodes: terminal 12.0 m/s flat.
    //     Near-player lead slows from stock 20 to the
    //     D3 cap; behind-player lead rises 6.7 -> 12.
    //   follow GO_TO_PLAYER: terminal
    //     min(12, 1.2 * target_dist): 12 at >=10 m,
    //     6.0 at 5 m, 2.4 at 2 m -- arrival shaping
    //     kept, far follow capped 13.3 -> 12.
    //   wander/start: min(12, stock terminal) --
    //     near-player wander calm preserved, never
    //     above cap.
    //   GO_AWAY (return/deactivate by command): lead
    //     shape, 12 flat, so a commanded return is
    //     not the 6.7 crawl either.
    //
    // Mechanism, route behavior preserved: a postfix
    // on Robot.DoPathfindMovement adds only the
    // corrective force (desiredAccel - stockAccel)
    // along the same destination direction stock just
    // used. AI_path_move_speed itself is never
    // written, so every steering reader that derives
    // desired speed from it (GuidebotSteering
    // autopilot maxSpd, GuidebotBnodeNav Aim) sees
    // the exact stock field, and destinations,
    // waypoints, portal lines, funnel/reach radii
    // and goal routing are byte-for-byte the existing
    // behavior. Only the delivered terminal speed
    // changes. Aim/turn is untouched (slice 4 turn
    // consumer already excludes the GuideBot).
    //
    // Deactivate/energy truth: stock hologuide drains
    // player energy every DoModeGuidebot tick
    // (dl_hologuide_energy_rate[difficulty] per
    // second) and auto-deactivates (GO_AWAY,
    // "DEACTIVATING TO SAVE ENERGY...") when the 30 s
    // m_guidebot_deactivate_timer expires in
    // GO_TO_PLAYER / WANDER_NEAR_PLAYER. D3 has
    // neither: the GuideBot is an inventory robot
    // (Player.cpp ROBOT_GUIDEBOT), no energy drain
    // anywhere in Descent3-src, no deactivate timer;
    // it returns only on command. On D3 levels this
    // consumer therefore refunds the exact stock
    // drain each tick (rate read by reflection, same
    // table stock reads; refund = rate *
    // FRAMETIME_FIXED, restoring the pre-drain value
    // with no cap invention) and holds the deactivate
    // timer at game_time + 30 in a DoModeGuidebot
    // prefix, so the expiry branch can never fire.
    // Commanded GO_AWAY / return-to-ship, wheel
    // commands, goal routing and the existing
    // steering timer refreshes are untouched (the
    // refreshes become harmless no-ops in effect).
    //
    // Named limits: terminal speed is the delivered
    // cap; acceleration to it is still stock-shaped
    // (force/drag exponential, tau = 1/1.5 s), not
    // D3 max_delta_velocity stepping. Arrival
    // overshoot at a goal is still governed by the
    // existing steering destination shaping, now at
    // up to 12 m/s indoors where stock behind-player
    // lead gave 6.7 -- engine/flight proof owed.
    // Difficulty does not scale the cap (D3
    // Diff_ai_speed would scale a robot max_velocity;
    // the GuideBot cap is delivered flat 12 at every
    // tier, matching the task spec; revisit only on
    // flight evidence).
    internal static class D3GuideBotSpeed
    {
        private const string kTag = "[D3GuideBotSpeed]";

        // Delivered D3 cap and stock constants
        // (decompile SpawnGuidebot: path speed 20,
        // drag 1.5).
        internal const float kCapMps = 12f;
        internal const float kStockPathSpeed = 20f;
        internal const float kDrag = 1.5f;
        // Follow arrival slope: cap reached at 10 m.
        internal const float kFollowSlope = 1.2f;

        // Mode classes for the pure decisions.
        internal const int kModeLead = 0;
        internal const int kModeFollow = 1;
        internal const int kModeWander = 2;

        private static string s_loggedLevel;
        private static FieldInfo s_energyRateField;
        private static bool s_energyRateLookedUp;
        private static FieldInfo s_deactivateTimerField;
        private static bool s_deactivateTimerLookedUp;

        // Pure (verifier): stock force factor exactly
        // as DoPathfindMovement computes it.
        internal static float StockFactor(bool goToPlayer,
            float targetDist)
        {
            float d = Math.Min(20f,
                Math.Max(0f, targetDist));
            return goToPlayer
                ? d / 20f
                : 1.5f - d / 20f;
        }

        // Pure (verifier): stock terminal speed.
        internal static float StockTerminal(bool goToPlayer,
            float targetDist)
        {
            return kStockPathSpeed *
                StockFactor(goToPlayer, targetDist) / kDrag;
        }

        // Pure (verifier): mode class from submode.
        internal static int ModeClass(
            AIGuidebotSubmodeType submode)
        {
            if (submode ==
                    AIGuidebotSubmodeType.GO_TO_PLAYER)
                return kModeFollow;
            if (submode ==
                    AIGuidebotSubmodeType.WANDER_NEAR_PLAYER ||
                submode == AIGuidebotSubmodeType.START ||
                submode == AIGuidebotSubmodeType.NONE)
                return kModeWander;
            return kModeLead;
        }

        // Pure (verifier): delivered D3 terminal speed.
        internal static float DesiredTerminal(int modeClass,
            float targetDist)
        {
            float d = Math.Max(0f, targetDist);
            if (modeClass == kModeFollow)
                return Math.Min(kCapMps, kFollowSlope * d);
            if (modeClass == kModeWander)
                return Math.Min(kCapMps,
                    StockTerminal(false, d));
            return kCapMps;
        }

        // Pure (verifier): corrective acceleration the
        // postfix adds along the destination direction
        // (desired terminal * drag - stock accel).
        // Positive behind-player lead, negative when
        // stock would exceed the cap.
        internal static float CorrectiveAccel(int modeClass,
            float targetDist)
        {
            bool goToPlayer = modeClass == kModeFollow;
            float stockAccel = kStockPathSpeed *
                StockFactor(goToPlayer, targetDist);
            return DesiredTerminal(modeClass, targetDist) *
                kDrag - stockAccel;
        }

        // Pure (verifier): delivered terminal after the
        // corrective force, from stock arithmetic.
        internal static float DeliveredTerminal(
            int modeClass, float targetDist)
        {
            bool goToPlayer = modeClass == kModeFollow;
            float accel = kStockPathSpeed *
                StockFactor(goToPlayer, targetDist) +
                CorrectiveAccel(modeClass, targetDist);
            return accel / kDrag;
        }

        // Pure (verifier): energy refund per tick,
        // exact stock drain reversal.
        internal static float EnergyRefund(float ratePerS,
            float dt)
        {
            return ratePerS * dt;
        }

        internal static bool ShouldDrive(bool isD3Level,
            bool isGuideBot)
        {
            return isD3Level && isGuideBot;
        }

        private static void LogOnce(string what)
        {
            string level = null;
            try
            {
                level = GameplayManager.Level != null
                    ? GameplayManager.Level.FileName
                    : null;
            }
            catch (Exception) { }
            if (level != null && level != s_loggedLevel)
            {
                s_loggedLevel = level;
                Debug.Log(kTag + " " + what + " on " +
                    level + " (cap " + kCapMps +
                    " m/s lead/follow, no energy drain, " +
                    "no auto-deactivate)");
            }
        }

        // Postfix corrective force. Fail-open: any
        // failure leaves stock movement standing.
        internal static void ApplyCorrective(Robot bot)
        {
            try
            {
                if (bot == null || !ShouldDrive(
                        D3UpgradeScreen.IsD3Level(),
                        bot.m_is_guide_bot))
                    return;
                if (bot.c_rigidbody == null)
                    return;
                Vector3 dest =
                    bot.m_next_destination_position;
                Vector3 toDest =
                    dest - bot.transform.position;
                if (toDest.sqrMagnitude < 0.01f)
                    return;
                toDest.Normalize();
                int mode = ModeClass(
                    Robot.AI_guidebot_submode);
                float accel = CorrectiveAccel(mode,
                    bot.m_target_dist);
                if (Math.Abs(accel) < 0.001f)
                    return;
                bot.c_rigidbody.AddForce(toDest *
                    (accel * bot.c_rigidbody.mass));
                LogOnce("D3 GuideBot speed active");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " corrective failed " +
                    "(fail open stock): " + ex.Message);
            }
        }

        // Prefix: hold the deactivate timer in the
        // future so stock expiry (GO_AWAY + energy
        // message) can never fire on a D3 level.
        internal static void HoldDeactivateTimer()
        {
            try
            {
                if (!D3UpgradeScreen.IsD3Level())
                    return;
                if (!s_deactivateTimerLookedUp)
                {
                    s_deactivateTimerLookedUp = true;
                    s_deactivateTimerField =
                        AccessTools.Field(typeof(Robot),
                            "m_guidebot_deactivate_timer");
                }
                if (s_deactivateTimerField != null)
                    s_deactivateTimerField.SetValue(null,
                        (float)GameplayManager.m_game_time +
                        30f);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " deactivate hold " +
                    "failed: " + ex.Message);
            }
        }

        // Postfix: refund the exact stock energy drain
        // DoModeGuidebot just subtracted.
        internal static void RefundEnergy()
        {
            try
            {
                if (!D3UpgradeScreen.IsD3Level())
                    return;
                if (!s_energyRateLookedUp)
                {
                    s_energyRateLookedUp = true;
                    s_energyRateField = AccessTools.Field(
                        typeof(GameplayManager),
                        "dl_hologuide_energy_rate");
                }
                if (s_energyRateField == null)
                    return;
                float[] rates = s_energyRateField
                    .GetValue(null) as float[];
                if (rates == null || rates.Length == 0)
                    return;
                int diff = (int)GameplayManager
                    .DifficultyLevel;
                if (diff < 0) diff = 0;
                if (diff >= rates.Length)
                    diff = rates.Length - 1;
                Player player = GameManager.m_local_player;
                if (player == null)
                    return;
                player.m_energy = (float)player.m_energy +
                    EnergyRefund(rates[diff],
                        RUtility.FRAMETIME_FIXED);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " energy refund " +
                    "failed: " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Robot), "DoPathfindMovement")]
    internal class D3GuideBotSpeed_DoPathfindMovement
    {
        static void Postfix(Robot __instance)
        {
            D3GuideBotSpeed.ApplyCorrective(__instance);
        }
    }

    [HarmonyPatch(typeof(Robot), "DoModeGuidebot")]
    internal class D3GuideBotSpeed_DoModeGuidebot
    {
        static void Prefix()
        {
            D3GuideBotSpeed.HoldDeactivateTimer();
        }

        static void Postfix()
        {
            D3GuideBotSpeed.RefundEnergy();
        }
    }
}
