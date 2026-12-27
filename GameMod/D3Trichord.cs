using System;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 trichord thrust stacking (Dec 26 2026, Jason go:
    // trichord-only, keep cruise). Descent 3 thrust is the
    // plain vector sum of the three axes, each at full
    // thrust, no normalization (object.cpp axis sum; ship
    // page full_thrust/drag): two-axis cruise is sqrt(2)x
    // and three-axis sqrt(3)x single-axis. Stock Overload
    // caps that almost to nothing: PlayerShip.
    // FixedUpdateProcessControlsInternal builds move_dir
    // from cc_move_vec (forward x m_forward_boost 1.05 when
    // not boosting; boost sets forward to 1.6/1.75 and
    // scales slides x m_boost_slide 0.75), then applies the
    // trichord falloff -- magnitude above
    // tc_falloff_start[opt_trichord] (1.05/1.05/1.1/1.75;
    // boost speed while boosting) is compressed to
    // start + (mag-start)^0.86 * tc_falloff_spd[opt]
    // (0.02/0.01/0.35/0.5), then cruise is scaled by
    // tc_anti_boost[opt] (1/1.25/1.16/1). At the default
    // setting 1 that holds cruise at ~14.2 m/s one axis,
    // ~14.3 three axes, boost ~17.3 any axes (slide force
    // 27 upgrade 0 / drag 2.5): diagonal thrust does not
    // stack, so D3 levels flown the D3 way take ~1.54x the
    // reactor-leg time (dec26-l5-travel-scale.md).
    //
    // Fix, D3 sidecar-bound SP levels only (the existing
    // D3UpgradeScreen.IsD3Level consumer: add-on level,
    // sidecar pair bound, never MP/challenge; vanilla
    // Overload untouched, no level-name gate): rescale the
    // stock thrust vector at PlayerShip.ScaleMoveDir --
    // the single call site sits after the falloff,
    // low-speed bonus, overdrive and stun scaling and
    // before the weapon-wheel scaling and AddForce, so
    // those modifiers keep applying proportionally and
    // the JoystickRotationFix transpiler (turn locals
    // only) and MPColliderSwap postfix (MP only) in the
    // same tick are unaffected. The scale factor is
    // desired/stock move magnitude, both computed from
    // the same axis inputs: it is 1.0 for single-axis
    // forward cruise and single-axis boost (cruise stays
    // 14.2 m/s, boost 17.3), sqrt(2) two-axis and
    // sqrt(3) three-axis cruise, and boost slides stack
    // at full cruise slide thrust instead of the stock
    // 0.75 penalty (D3 afterburner multiplies forward
    // thrust only; slide thrust is unchanged). No
    // blanket multiplier: partial analog input stacks
    // by its own vector magnitude.
    //
    // Axis equality: the cruise unit is the stock
    // forward unit (m_forward_boost 1.05 x tc_anti_boost
    // setting-1 1.25 = 1.3125), so every axis cruises at
    // the same 14.2 m/s on a D3 level whatever the
    // player's trichord setting -- the setting's
    // single-axis trade (setting 3: 19.4 trichord /
    // 11.3 single) is a stock-Overload choice that D3
    // levels replace with D3 stacking at kept cruise.
    // Boost slide unit is the anti-boost unit 1.25, so
    // trichord boost (25.8 m/s upgrade 0) stays above
    // trichord cruise (24.6) instead of dragging below
    // it. Dec 26 2026 slice 3: the boost forward unit
    // is D3 x1.6 times the tank punch scalar
    // (D3Economy: x1.8 above 90% tank, ramp to x1.0
    // at 80%), and sustained duty is the D3 tank
    // cycle 5 s burn / 2.5 s recharge = 67% (was the
    // stock 44% heat cycle).
    //
    // Named limits: mouse-slide input (cc_mouse_raw
    // folded into the stock axes) is not in cc_move_vec,
    // so a mouse-only diagonal gets no stacking (fails
    // toward stock, never overshoots); the charge-attack
    // slide penalty (m_charge_timer) is left stock;
    // thruster upgrades scale every speed by the stock
    // slide-force ratio, as today.
    internal static class D3Trichord
    {
        private const string kTag = "[D3Trichord]";

        // Stock constants (PlayerShip static ctor /
        // fields, decompile 1.1.1886.0; verifier re-derives
        // the speed table from these).
        internal const float kForwardBoost = 1.05f;
        internal const float kBoostSlide = 0.75f;
        internal const float kAntiBoostTc1 = 1.25f;
        internal const float kCruiseUnit =
            kForwardBoost * kAntiBoostTc1; // 1.3125
        internal const float kBoostSlideUnit = kAntiBoostTc1;
        internal const float kSlideForceUpg0 = 27f;
        internal const float kShipDrag = 2.5f;

        private static readonly float[] kFalloffStart =
            new float[] { 1.05f, 1.05f, 1.1f, 1.75f };
        private static readonly float[] kAntiBoost =
            new float[] { 1f, 1.25f, 1.16f, 1f };
        private static readonly float[] kFalloffSpd =
            new float[] { 0.02f, 0.01f, 0.35f, 0.5f };

        private static string s_loggedLevel;

        private static float ClampAxis(float v)
        {
            if (v > 1f) return 1f;
            if (v < -1f) return -1f;
            return v;
        }

        // Pure (verifier): stock move magnitude after the
        // trichord falloff + anti-boost, from raw axis
        // inputs x=slide, y=up, z=forward. Mirrors
        // FixedUpdateProcessControlsInternal exactly for
        // the cc_move_vec path (cc_max_move clamp applied
        // by the caller, as stock does).
        internal static float StockMoveMag(float x, float y,
            float z, bool boosting, float boostSpeed,
            int optTrichord)
        {
            int opt = optTrichord;
            if (opt < 0) opt = 0;
            if (opt > 3) opt = 3;
            if (boosting)
            {
                x *= kBoostSlide;
                y *= kBoostSlide;
                z = boostSpeed;
            }
            else
            {
                if (z > 0f)
                    z *= kForwardBoost;
                if (opt == 3 &&
                    x * x + y * y + z * z <
                        kForwardBoost * kForwardBoost)
                {
                    x *= kForwardBoost;
                    y *= kForwardBoost;
                }
            }
            float mag = (float)Math.Sqrt(
                x * x + y * y + z * z);
            float start = boosting
                ? boostSpeed : kFalloffStart[opt];
            if (mag > start)
            {
                mag = start + (float)Math.Pow(
                    mag - start, 0.86) * kFalloffSpd[opt];
            }
            if (!boosting)
                mag *= kAntiBoost[opt];
            return mag;
        }

        // Pure (verifier): D3-stacked move magnitude.
        // Cruise: axis-equal unit x input vector length
        // (1 axis 1.3125, 2 axes sqrt2x, 3 axes sqrt3x).
        // Boost: forward at boost speed, slides at full
        // cruise slide unit (no 0.75 penalty).
        internal static float DesiredMoveMag(float x,
            float y, float z, bool boosting,
            float boostSpeed)
        {
            x = ClampAxis(x);
            y = ClampAxis(y);
            z = ClampAxis(z);
            if (boosting)
            {
                return (float)Math.Sqrt(
                    boostSpeed * boostSpeed +
                    kBoostSlideUnit * kBoostSlideUnit *
                        (x * x + y * y));
            }
            return kCruiseUnit * (float)Math.Sqrt(
                x * x + y * y + z * z);
        }

        // Pure (verifier): thrust rescale factor. 1.0 =
        // stock stands (single-axis forward cruise/boost,
        // no input). Never negative, never a blanket
        // multiplier -- it is the ratio of the two
        // magnitudes above for the same inputs.
        internal static float ThrustScale(float x, float y,
            float z, bool boosting, float boostSpeed,
            int optTrichord)
        {
            float stock = StockMoveMag(x, y, z, boosting,
                boostSpeed, optTrichord);
            if (stock <= 0.0001f)
                return 1f;
            float desired = DesiredMoveMag(x, y, z,
                boosting, boostSpeed);
            if (desired <= 0.0001f)
                return 1f;
            return desired / stock;
        }

        // Pure (verifier): terminal speed for a move
        // magnitude at a slide force (upgrade 0 = 27).
        internal static float TerminalSpeed(float moveMag,
            float slideForce)
        {
            return moveMag * slideForce / kShipDrag;
        }

        internal static void Apply(PlayerShip ship,
            ref Vector3 moveDir)
        {
            try
            {
                if (ship == null || ship.c_player == null)
                    return;
                // D3 missions only; vanilla/MP/CM stock.
                if (!D3UpgradeScreen.IsD3Level())
                    return;
                if (ship.m_charge_timer > 0f)
                    return;
                Player player = ship.c_player;
                Vector3 mv = player.cc_move_vec;
                float x = mv.x;
                float y = mv.y;
                float z = mv.z;
                if (player.cc_max_move)
                {
                    // Stock clamp, same axes stock clamps.
                    x = ClampAxis(x * 1.2f);
                    z = ClampAxis(z * 1.2f);
                }
                bool boosting = ship.m_boosting;
                // Slice 3 economy: D3 boost forward is
                // x1.6 with the tank punch scalar on top
                // (D3Economy, object.cpp). The stock
                // boost-speed upgrade 1.75 does not
                // apply on D3 levels (upgrade screen
                // removed; an old save carrying it keeps
                // only the stock direction weighting,
                // magnitude is D3-true here).
                float boostSpeed = D3Economy.kBoostForward *
                    D3Economy.PunchScalarCurrent();
                if (Player.CheatSmashy)
                    boostSpeed += 0.7f;
                int opt = player.m_player_control_options
                    != null
                    ? player.m_player_control_options
                        .opt_trichord
                    : 1;
                float scale = ThrustScale(x, y, z,
                    boosting, boostSpeed, opt);
                if (scale == 1f)
                    return;
                moveDir = moveDir * scale;
                string level = null;
                try
                {
                    level = GameplayManager.Level != null
                        ? GameplayManager.Level.FileName
                        : null;
                }
                catch (Exception) { }
                if (level != null &&
                    level != s_loggedLevel)
                {
                    s_loggedLevel = level;
                    Debug.Log(kTag + " D3 trichord stacking " +
                        "active on " + level +
                        " (cruise unit " + kCruiseUnit +
                        ", 1-axis cruise kept, diagonal " +
                        "sqrt2/sqrt3, boost slides full)");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " apply failed (fail open " +
                    "to stock thrust): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(PlayerShip), "ScaleMoveDir")]
    internal class D3Trichord_PlayerShip_ScaleMoveDir
    {
        static void Prefix(PlayerShip __instance,
            ref Vector3 move_dir)
        {
            D3Trichord.Apply(__instance, ref move_dir);
        }
    }
}
