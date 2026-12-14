using Overload;

namespace GameMod
{
    // D3 difficulty model (Wave 1C, Dec 13 2026). Source:
    // Descent 3 source Descent3/difficulty.cpp + difficulty.h +
    // difficulty_external.h (Trainee 0, Rookie 1, Hotshot 2,
    // Ace 3, Insane 4). Overload DifficultyLevel is the same
    // ladder plus Insane+ at 5 (Hotshot 2 / Ace 3 / Insane 4
    // per GameplayManager achievements), so the mapping is
    // identity with 5 clamped to 4.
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
    //     x Diff_robot_damage {2.75,1.5,1,0.8,0.6}. NOT
    //     applied here: stock dl_hp_scale already scales all
    //     robot damage hit-side, and replacing it would change
    //     every player weapon, which is outside the driven-
    //     shot scope. Named open decision in the Wave 1C
    //     report; Hotshot is 1.0 under both models.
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

        // multisafe.cpp SHIELD_BONUS / ENERGY_BONUS.
        internal const float kShieldEnergyBonus = 12f;

        // Overload difficulty (0..5) -> D3 difficulty (0..4).
        // Pure, offline-verifier driven.
        internal static int MapLevel(int overloadDifficulty)
        {
            if (overloadDifficulty < 0) return 0;
            if (overloadDifficulty > 4) return 4;
            return overloadDifficulty;
        }

        internal static float AiWeaponSpeed(int overloadDifficulty)
        {
            return kAiWeaponSpeed[MapLevel(overloadDifficulty)];
        }

        internal static float HomingStrength(int overloadDifficulty)
        {
            return kHomingStrength[MapLevel(overloadDifficulty)];
        }

        internal static float ShieldEnergyScalar(
            int overloadDifficulty)
        {
            return kShieldEnergyScalar[MapLevel(overloadDifficulty)];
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

        internal static int CurrentDifficulty()
        {
            return (int)GameplayManager.DifficultyLevel;
        }
    }
}
