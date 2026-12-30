using System;
using Overload;

namespace GameMod
{
    // D3 difficulty model (Wave 1C, Dec 13 2026). Source:
    // Descent 3 source Descent3/difficulty.cpp + difficulty.h +
    // difficulty_external.h (Trainee 0, Rookie 1, Hotshot 2,
    // Ace 3, Insane 4). Overload DifficultyLevel is the same
    // ladder plus Insane+ at 5 (NUM_DIFFICULTY_LEVELS=6 in
    // the real Assembly-CSharp.dll, ILSpy Dec 17 2026).
    //
    // BOT TUNING SHIFT REMOVED (Jason, Dec 26 2026 ~07:37 CT:
    // "removing the special tuning to make trainee harder...
    // It's always easier to play on a harder skill level as
    // long as 'insane' is hard for any vet pilot"). The Dec 17
    // +1 tier shift (Trainee played D3 Rookie bot values, etc.)
    // is gone GLOBALLY, all levels: MapLevel is now the
    // identity mapping, each Overload tier = the same D3 tier
    // (Trainee 0 .. Insane 4; Insane+ 5 clamps to D3 Insane,
    // no invented beyond-Insane values). This covers
    // damage-to-robots (effective HP), AI speed/dodge/circle/
    // vis, bot weapon speed and homing -- every consumer of
    // MapLevel below. Shield/energy PICKUP amounts were never
    // shifted and stay identity (MapPickupLevel). Reactor /
    // objective damage stays difficulty-exempt (D3
    // OIF_NO_DIFF_SCALE_DAMAGE; objective_dps unscaled).
    // Stock Overload dl_* scales that are not netted here
    // (dl_player_damage taken, dl_refire, dl_aim, dl_turn)
    // still read the player's chosen Overload difficulty,
    // so the top tiers are not literally identical and
    // Trainee players still take Trainee stock damage --
    // named not-done in the Dec 17 bot-tuning report.
    //
    // What D3 actually scales, verified in source (not assumed):
    //   - AI weapon SPEED: WeaponFire.cpp multiplies projectile
    //     velocity by Diff_ai_weapon_speed for non-player,
    //     non-rebel shooters. Driven shots overwrote velocity
    //     flat, removing both this and stock
    //     dl_enemy_proj_speed_scale/bonus. BotWeapons now
    //     applies the D3 scalar; Hotshot is 1.0, so the
    //     flight-proven baseline speed is unchanged there.
    //   - Homing strength: WeaponFire.cpp Diff_homing_strength.
    //   - Shield/energy pickups: multisafe.cpp
    //     SHIELD_BONUS/ENERGY_BONUS (12) x
    //     Diff_shield_energy_scalar. MAX_SHIELDS/MAX_ENERGY
    //     are 200 in both games, so the amount ports 1:1.
    //   - Damage TO robots: damage.cpp ApplyDamageToGeneric
    //     x Diff_robot_damage {2.75,1.5,1,0.8,0.6}. Wave 3
    //     (Dec 14) named default, Jason's call to change:
    //     ADOPT the D3 table as the net scaling on D3 levels
    //     (RobotDamage.cs), because robot HP is already
    //     D3-true (Wave 1C) -- stock dl_hp_scale
    //     {1.45,1.2,1,0.95,0.9,0.9} (read from the real
    //     Assembly-CSharp static init, Dec 14) would double-
    //     count difficulty against D3 HP. The consumer
    //     multiplies incoming damage by Diff/dl_hp_scale so
    //     the net is exactly the D3 table; Hotshot (the
    //     flight-proven baseline) is 1.0 under both models,
    //     so nothing changes there. Insane+ clamps to D3
    //     Insane (0.6) against stock 0.9.
    //   - AI movement speed: AImain.cpp:3784-3788 init
    //     scaling -- dodge_percent x Diff_ai_dodge_percent,
    //     dodge_vel_percent x Diff_ai_dodge_speed,
    //     max_velocity x Diff_ai_speed (walkers exempt),
    //     max_turn_rate x Diff_ai_rotspeed, circle_distance
    //     x Diff_ai_circle_dist. Track A (Dec 16 2026,
    //     Jason L1 Trainee flight): these were NOT applied,
    //     so stock Overload dl_* speed scales stacked alone
    //     under D3-true speeds -- dl_combat_speed_scale
    //     Trainee 0.6 (Hotshot 1.1) vs D3 Diff_ai_speed
    //     Trainee 0.7 (Hotshot 1.0), dl_path 0.85,
    //     dl_dodge_speed 0.45 vs D3 dodge goal velocity
    //     0.2 x 0.7 = 0.14 of raw. Netting rule, same as
    //     RobotDamage: field values are corrected by
    //     D3/stock so the NET speed is exactly D3 at every
    //     difficulty. Hotshot net combat speed drops 1.1 ->
    //     1.0 of raw (D3-true; named in track-a report).
    //     EvaderDriver sets velocity directly (no stock
    //     scale in that path), so it applies the D3 scalar
    //     alone. Turn rate is applied as a constant
    //     rate by D3BotTurn (Dec 26 2026 slice 4):
    //     max_turn_rate x Diff_ai_rotspeed, walkers
    //     exempt, stock dl_turn no longer in the path.
    //   - Damage TO the player: Diff_player_damage
    //     {0.3,0.6,1,1.5,2} is defined but never used in the
    //     D3 source (ApplyDamageToPlayer applies armor scalars
    //     only). It is deliberately NOT applied -- inventing a
    //     use for it would not be D3. Stock Overload scaling
    //     (PlayerShip.ApplyDamage x dl_player_damage) already
    //     applies hit-side to driven shots, exactly as it does
    //     to stock enemy shots; the damage override in
    //     BotWeapons never removed it. Control finding, Wave
    //     1C report.
    internal static class D3Difficulty
    {
        // difficulty.cpp tables, index = D3 level 0..4.
        private static readonly float[] kAiWeaponSpeed =
            { 0.50f, 0.75f, 1.00f, 1.20f, 1.40f };
        private static readonly float[] kHomingStrength =
            { 0.20f, 0.70f, 1.00f, 1.20f, 1.40f };
        private static readonly float[] kShieldEnergyScalar =
            { 2.25f, 1.50f, 1.00f, 0.75f, 0.50f };
        // difficulty.cpp Diff_ai_dodge_percent, D3
        // levels 0..4 (AImain.cpp:3784 init scaling).
        private static readonly float[] kAiDodgePercent =
            { 0.04f, 0.10f, 1.00f, 1.00f, 1.50f };
        // difficulty.cpp Diff_robot_damage, D3 levels 0..4.
        private static readonly float[] kRobotDamage =
            { 2.75f, 1.50f, 1.00f, 0.80f, 0.60f };
        // Stock GameplayManager.dl_hp_scale, Overload levels
        // 0..5, read from the real Assembly-CSharp.dll static
        // initializer (Dec 14, 2026) -- not the decompile.
        private static readonly float[] kStockHpScale =
            { 1.45f, 1.20f, 1.00f, 0.95f, 0.90f, 0.90f };
        // difficulty.cpp AI movement tables, D3 levels 0..4
        // (AImain.cpp:3784-3788).
        private static readonly float[] kAiSpeed =
            { 0.70f, 0.80f, 1.00f, 1.10f, 1.20f };
        private static readonly float[] kAiDodgeSpeed =
            { 0.20f, 0.30f, 1.00f, 1.25f, 1.50f };
        private static readonly float[] kAiCircleDist =
            { 1.10f, 1.00f, 1.00f, 1.00f, 1.00f };
        // difficulty.cpp Diff_ai_vis_dist, D3 levels 0..4
        // (Dec 16 2026 evening): scales the D3 sight/track
        // awareness distances (500/800 D3 units = 100/160 m
        // at converter SCALE, sidecar ai.overload).
        private static readonly float[] kAiVisDist =
            { 0.80f, 0.90f, 1.00f, 1.10f, 1.20f };
        // Stock dl_* speed scales, Overload levels 0..5,
        // read from the real Assembly-CSharp.dll by
        // reflection (Dec 16, 2026) -- not the decompile.
        private static readonly float[] kStockCombatSpeed =
            { 0.60f, 0.85f, 1.10f, 1.25f, 1.35f, 1.35f };
        private static readonly float[] kStockPathSpeed =
            { 0.85f, 0.95f, 1.05f, 1.10f, 1.15f, 1.15f };
        private static readonly float[] kStockDodgeSpeed =
            { 0.45f, 0.75f, 0.90f, 1.00f, 1.05f, 1.05f };
        private static readonly float[]
            kStockChargerApproachSpeed =
            { 0.70f, 0.90f, 1.10f, 1.30f, 1.40f, 1.40f };

        // multisafe.cpp SHIELD_BONUS / ENERGY_BONUS.
        internal const float kShieldEnergyBonus = 12f;

        // Overload difficulty (0..5) -> D3 BOT difficulty
        // (0..4): identity, D3-true tiers (Dec 26 2026 shift
        // removal, header note): 0 Trainee, 1 Rookie,
        // 2 Hotshot, 3 Ace, 4 Insane, 5 Insane+ clamps to
        // D3 Insane. Pure, offline-verifier driven.
        internal static int MapLevel(int overloadDifficulty)
        {
            if (overloadDifficulty < 0) return 0;
            if (overloadDifficulty > 4) return 4;
            return overloadDifficulty;
        }

        // Shield/energy pickup mapping: identity (pickups
        // are not bots), 5 clamped to 4. Pure.
        internal static int MapPickupLevel(
            int overloadDifficulty)
        {
            if (overloadDifficulty < 0) return 0;
            if (overloadDifficulty > 4) return 4;
            return overloadDifficulty;
        }

        internal static float AiWeaponSpeed(int overloadDifficulty)
        {
            return kAiWeaponSpeed[MapLevel(overloadDifficulty)];
        }

        internal static float AiDodgePercent(
            int overloadDifficulty)
        {
            return kAiDodgePercent[
                MapLevel(overloadDifficulty)];
        }

        internal static float HomingStrength(int overloadDifficulty)
        {
            return kHomingStrength[MapLevel(overloadDifficulty)];
        }

        internal static float ShieldEnergyScalar(
            int overloadDifficulty)
        {
            return kShieldEnergyScalar[
                MapPickupLevel(overloadDifficulty)];
        }

        // Driven-shot speed: D3 recipe speed x D3 difficulty
        // weapon-speed scalar. Pure.
        internal static float DrivenSpeed(float recipeSpeedMps,
            int overloadDifficulty)
        {
            return recipeSpeedMps *
                   AiWeaponSpeed(overloadDifficulty);
        }

        // Driven-shot homing: recipe homing x D3 scalar. A
        // dumbfire recipe (0) stays dumbfire at every level.
        // Pure.
        internal static float DrivenHoming(float recipeHoming,
            int overloadDifficulty)
        {
            return recipeHoming *
                   HomingStrength(overloadDifficulty);
        }

        // Shield/Energy pickup amount at this difficulty.
        // Pure.
        internal static float ShieldEnergyAmount(
            int overloadDifficulty)
        {
            return kShieldEnergyBonus *
                   ShieldEnergyScalar(overloadDifficulty);
        }

        // Net D3 damage-to-robots scalar at this Overload
        // difficulty. Pure.
        internal static float RobotDamageScalar(
            int overloadDifficulty)
        {
            return kRobotDamage[MapLevel(overloadDifficulty)];
        }

        // Multiplier applied to incoming robot damage so the
        // net scaling (stock dl_hp_scale hit-side x this)
        // equals the D3 Diff_robot_damage table (identity
        // MapLevel, Dec 26 2026). Pure. Overload Trainee
        // net 2.75 (correction 2.75/1.45), Rookie net 1.5
        // (1.5/1.2), Hotshot net 1.0, Ace net 0.8, Insane
        // and Insane+ net 0.6.
        internal static float RobotDamageCorrection(
            int overloadDifficulty)
        {
            int stock = overloadDifficulty;
            if (stock < 0) stock = 0;
            if (stock > 5) stock = 5;
            return RobotDamageScalar(overloadDifficulty) /
                   kStockHpScale[stock];
        }

        // Stock GameplayManager.dl_destroyable_hp_scale,
        // Overload levels 0..5 (decompile + real DLL static
        // init agree). Destroyable.ApplyDamage multiplies
        // incoming damage by this.
        private static readonly float[] kStockDestroyableScale =
            { 1.2f, 1.1f, 1.0f, 0.9f, 0.8f, 0.8f };

        // Multiplier applied to barrel-blast damage into a
        // Destroyable so the net scaling equals the D3
        // Diff_robot_damage table (D3 ApplyDamageToGeneric
        // scales clutter exactly like robots). Pure.
        // Stock delivered-damage multiplier itself
        // (dl_destroyable_hp_scale), for guards that
        // must decide on delivered, not raw, damage.
        internal static float StockDestroyableScale(
            int overloadDifficulty)
        {
            return kStockDestroyableScale[
                StockIndex(overloadDifficulty)];
        }

        internal static float DestroyableDamageCorrection(
            int overloadDifficulty)
        {
            return RobotDamageScalar(overloadDifficulty) /
                   kStockDestroyableScale[
                       StockIndex(overloadDifficulty)];
        }

        private static int StockIndex(int overloadDifficulty)
        {
            if (overloadDifficulty < 0) return 0;
            if (overloadDifficulty > 5) return 5;
            return overloadDifficulty;
        }

        // D3 Diff_ai_speed at this difficulty. Pure.
        internal static float AiSpeed(int overloadDifficulty)
        {
            return kAiSpeed[MapLevel(overloadDifficulty)];
        }

        // D3 Diff_ai_dodge_speed at this difficulty. Pure.
        internal static float AiDodgeSpeed(
            int overloadDifficulty)
        {
            return kAiDodgeSpeed[
                MapLevel(overloadDifficulty)];
        }

        // D3 Diff_ai_circle_dist at this difficulty. Pure.
        internal static float AiCircleDist(
            int overloadDifficulty)
        {
            return kAiCircleDist[
                MapLevel(overloadDifficulty)];
        }

        // Evader goal speeds (combat/flee) are set as
        // velocity directly, no stock scale in that path:
        // net = raw x Diff_ai_speed. Pure.
        internal static float EvaderGoalSpeed(float rawSpeed,
            int overloadDifficulty)
        {
            return rawSpeed * AiSpeed(overloadDifficulty);
        }

        // D3 dodge goal velocity: dodge_vel_percent scaled
        // by Diff_ai_dodge_speed AND max_velocity scaled by
        // Diff_ai_speed (AImain.cpp:3785-3786), so the
        // scalar on the raw dodge speed is the product.
        // D3 Trainee 0.14, Rookie 0.24, Hotshot 1.0,
        // Ace 1.375, Insane 1.8 (identity tiers). Pure.
        internal static float DodgeGoalScalar(
            int overloadDifficulty)
        {
            return AiDodgeSpeed(overloadDifficulty) *
                   AiSpeed(overloadDifficulty);
        }

        internal static float DodgeGoalSpeed(float rawSpeed,
            int overloadDifficulty)
        {
            return rawSpeed *
                   DodgeGoalScalar(overloadDifficulty);
        }

        // RobotAi field corrections: stock movement
        // multiplies the field by its dl_* scale hit-side
        // (DoModeApproach/Circle/Zigzag use
        // CombatSpeedScale, DoPathFollow dl_path, stock
        // Dodge impulse dl_dodge_speed), so the field is
        // set to raw x D3/stock and the net is exactly D3.
        // Pure.
        internal static float CombatFieldSpeed(float rawSpeed,
            int overloadDifficulty)
        {
            return rawSpeed * AiSpeed(overloadDifficulty) /
                   kStockCombatSpeed[
                       StockIndex(overloadDifficulty)];
        }

        // Approach uses CombatSpeedScale for non-melee and
        // dl_charger_approach_speed_scale for melee
        // (DoModeApproach). Pure.
        internal static float ApproachFieldSpeed(
            float rawSpeed, int overloadDifficulty,
            bool melee)
        {
            float stock = melee
                ? kStockChargerApproachSpeed[
                      StockIndex(overloadDifficulty)]
                : kStockCombatSpeed[
                      StockIndex(overloadDifficulty)];
            return rawSpeed * AiSpeed(overloadDifficulty) /
                   stock;
        }

        internal static float PathFieldSpeed(float rawSpeed,
            int overloadDifficulty)
        {
            return rawSpeed * AiSpeed(overloadDifficulty) /
                   kStockPathSpeed[
                       StockIndex(overloadDifficulty)];
        }

        // Objective-driver path speed (Dec 26 2026): the
        // script-state objective driver sets velocity
        // directly, so no stock dl_path scale applies in
        // that path -- net = sidecar path_speed (D3
        // max_vel x SCALE) x Diff_ai_speed, exactly the
        // net stock path movement applies to the
        // PathFieldSpeed field. Squid raw 8 m/s gives
        // Trainee 5.6 / Rookie 6.4 / Hotshot 8.0 / Ace
        // 8.8 / Insane 9.6 (D3 28/32/40/44/48 u/s x 0.20).
        // Before this the driver used a fixed 8 m/s at
        // every tier (Hotshot speed on Trainee). A raw
        // 0/missing path speed stays 0 here; the driver
        // falls back to its legacy constant. Pure.
        internal static float ObjectivePathSpeed(
            float rawPathSpeedMps, int overloadDifficulty)
        {
            if (rawPathSpeedMps <= 0f)
                return 0f;
            return rawPathSpeedMps *
                   AiSpeed(overloadDifficulty);
        }

        // Stock dodge impulse = m_dodge_speed x
        // dl_dodge_speed_scale; net impulse = D3 dodge
        // goal velocity. A raw 0 (never-dodge) stays 0.
        // Pure.
        internal static float DodgeFieldSpeed(float rawSpeed,
            int overloadDifficulty)
        {
            if (rawSpeed <= 0f)
                return 0f;
            return rawSpeed *
                   DodgeGoalScalar(overloadDifficulty) /
                   kStockDodgeSpeed[
                       StockIndex(overloadDifficulty)];
        }

        // AI_backoff_speed is used with NO stock dl scale
        // (DoModeBackoff MoveTowardsTarget2 direct), so
        // the field itself carries the D3 scalar. Pure.
        internal static float BackoffFieldSpeed(
            float rawSpeed, int overloadDifficulty)
        {
            return rawSpeed * AiSpeed(overloadDifficulty);
        }

        // AI_max_backoff_dist / Evader circle distance:
        // raw x Diff_ai_circle_dist. Pure.
        internal static float CircleDist(float rawDist,
            int overloadDifficulty)
        {
            return rawDist *
                   AiCircleDist(overloadDifficulty);
        }

        // Inverse of CombatFieldSpeed: recover the D3
        // goal velocity from a difficulty-netted field
        // value (Evader fallback when the sidecar carries
        // no combat speed). Pure.
        internal static float CombatGoalFromField(
            float fieldSpeed, int overloadDifficulty)
        {
            return fieldSpeed * kStockCombatSpeed[
                StockIndex(overloadDifficulty)];
        }

        // D3 Diff_ai_vis_dist at this difficulty. Pure.
        internal static float AiVisDist(int overloadDifficulty)
        {
            return kAiVisDist[MapLevel(overloadDifficulty)];
        }

        // Turret-class awaken distance: sight x vis, or
        // track x vis while alerted by player fire. Pure.
        internal static float AwakenDist(float sightM,
            float trackM, bool alerted,
            int overloadDifficulty)
        {
            return (alerted ? trackM : sightM) *
                   AiVisDist(overloadDifficulty);
        }

        // Turret-class fire distance: track x vis capped by
        // the weapon's own range (speed x life); a missing
        // weapon range (unarmed/older sidecar) leaves the
        // track tier uncapped. Pure.
        internal static float FireDist(float trackM,
            float? weaponRangeM, int overloadDifficulty)
        {
            float track = trackM *
                AiVisDist(overloadDifficulty);
            if (weaponRangeM.HasValue &&
                weaponRangeM.Value > 0f &&
                weaponRangeM.Value < track)
                return weaponRangeM.Value;
            return track;
        }

        // ---- Bot fire spread + target lead (Dec 26
        // 2026 engine-fix slice 3, ranked modifier #3).
        // D3 truth: WeaponFire.cpp FireWeaponFromObject
        // -- fire_spread is a FRACTION, not radians.
        // Total cone angle-units (65536/turn) =
        // max(fire_spread, Diff_ai_min_fire_spread[d])
        // x fs(d), fs interpolating MAX_FIRE_SPREAD
        // 16768 at Trainee to MIN_FIRE_SPREAD 5000 at
        // Insane; the difficulty floor {0.30,0.15,0,0,0}
        // is exempt for rebel-team bots. Each axis
        // (pitch/heading/bank) draws uniform
        // +-half-cone. Lead: AImain.cpp
        // AIDetermineAimPoint -- Trainee non-rebel aims
        // at the target position (zero lead); Rookie+
        // aim = pos + vel x dt x lead_accuracy (thrust
        // prediction instead at Hotshot+ when
        // lead >= 0.4 and visibility mostly+; not
        // reproduced, named earmark).
        // Stock delivered instead: m_firing_spread is a
        // per-axis max angle in degrees fed to
        // RUtility.AngleRandomize (insideUnitCircle
        // disc, no bank), and the converter had read
        // the D3 fraction as radians (squid 1.15 deg
        // vs D3 Hotshot half-cone 0.60) with no floor,
        // so Trainee bots were far too accurate.
        // LeadScaleFactor = Lerp(lead_scale,
        // lead_insane, dl_aim_insane) x dl_aim_overall
        // {0,0.2,0.4,0.8,1,1} x time, and
        // MaybeLeadTarget builds aim diff as
        // 2*diff + vel*LeadScaleFactor (the diff is
        // double-counted), halving the delivered lead
        // angle. Scale-input compensation: spread
        // field = D3 half-cone degrees (max cone
        // exact; disc vs square+bank shape is a named
        // earmark, per-axis RMS ratio 0.866), lead
        // fields (both, so the insane lerp is flat) =
        // 2 x lead_accuracy / dl_aim_overall, zero at
        // Trainee. Rebel Trainee lead cannot be
        // delivered by input scaling (stock overall 0
        // multiplies any field to 0; Seeker only,
        // named earmark). Insane+ clamps to D3 Insane
        // for spread and lead, identity tiers, no
        // difficulty shift (Jason Dec 26).
        private static readonly float[] kMinFireSpread =
            { 0.30f, 0.15f, 0f, 0f, 0f };
        // Stock dl_aim_overall_scale, Overload 0..5
        // (decompile GameplayManager static init).
        private static readonly float[] kStockAimOverall =
            { 0f, 0.2f, 0.4f, 0.8f, 1f, 1f };
        internal const float kMaxFireSpreadUnits = 16768f;
        internal const float kMinFireSpreadUnits = 5000f;
        internal const int kRebelTeamMask = 0x00030000;
        internal const int kRebelTeamValue = 0x00010000;

        internal static bool IsRebelTeam(int? aiFlags)
        {
            return aiFlags.HasValue &&
                   (aiFlags.Value & kRebelTeamMask) ==
                       kRebelTeamValue;
        }

        // D3 fs(d): cone scale in angle units.
        // Pure.
        internal static float FireSpreadUnits(
            int overloadDifficulty)
        {
            float diffScale =
                MapLevel(overloadDifficulty) / 4f;
            return kMaxFireSpreadUnits * (1f - diffScale) +
                   kMinFireSpreadUnits * diffScale;
        }

        // Delivered half-cone degrees for the stock
        // m_firing_spread field. Pure.
        internal static float FiringSpreadHalfConeDeg(
            float fireSpreadFraction, bool rebel,
            int overloadDifficulty)
        {
            float frac = fireSpreadFraction;
            if (frac < 0f) frac = 0f;
            float floor = rebel ? 0f
                : kMinFireSpread[
                      MapLevel(overloadDifficulty)];
            if (frac < floor) frac = floor;
            float totalDeg = frac *
                FireSpreadUnits(overloadDifficulty) /
                65536f * 360f;
            return totalDeg * 0.5f;
        }

        // Stock lead field value (set both
        // AI_target_lead_scale and AI_target_lead_
        // insane) so the delivered lead angle equals
        // D3 lead_accuracy: stock multiplies by
        // dl_aim_overall and double-counts the target
        // diff, hence 2/overall. Trainee non-rebel is
        // D3 zero lead; rebel Trainee also lands 0
        // here (stock overall 0, named earmark).
        // Pure.
        internal static float LeadFieldScale(
            float leadAccuracy, bool rebel,
            int overloadDifficulty)
        {
            int d3 = MapLevel(overloadDifficulty);
            if (leadAccuracy <= 0f)
                return 0f;
            if (d3 == 0 && !rebel)
                return 0f;
            float overall = kStockAimOverall[
                StockIndex(overloadDifficulty)];
            if (overall <= 0f)
                return 0f;
            return 2f * leadAccuracy / overall;
        }

        // D3 fire gate (Dec 29 2026 audit): ai_fire
        // fires when gun-normal dot target >=
        // DEFAULT_FIRE_DOT 0.93 (AImain.cpp:5114,
        // 5380) = 21.57 degrees, seen/heard < 2 s.
        // Stock MaybeFire gates m_target_angle_diff
        // < AI_fire_angle, where the carrier preset
        // value (25-45 deg) is doubled in effect
        // because UpdateTargetInfo halves the angle
        // diff whenever AI_target_lead_scale > 0 --
        // bots fired up to ~90 deg off-axis. Deliver
        // the D3 gate: fire_angle = 21.57, halved
        // when our lead field is positive so the
        // raw-angle gate stays 21.57 at every tier.
        // Custom per-battery aiming dots
        // (WBF_USE_CUSTOM_FOV) are not in the
        // sidecar; the D3 default is the general
        // value. Pure.
        internal const float kD3FireDot = 0.93f;
        internal static float FireAngleDeg(
            float leadField)
        {
            float deg = (float)(Math.Acos(kD3FireDot)
                                * 180.0 / Math.PI);
            return leadField > 0f ? deg * 0.5f : deg;
        }

        internal static int CurrentDifficulty()
        {
            return (int)GameplayManager.DifficultyLevel;
        }
    }
}
