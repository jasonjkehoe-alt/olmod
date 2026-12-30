using System;

namespace GameMod
{
    // Bot speed truth (Dec 26 2026 engine-fix slice 6,
    // final): the converter derived speeds in the sidecar
    // (ai.overload) are capped -- combat/approach/path/
    // backoff at 12 m/s, dodge at 8 m/s, circle clamped
    // 2-20 m (converters/d3_bot_weapons.py ai_record).
    // Census L1-L15 (69 types): combat distorted 21
    // types/536 placed (L11 Stinger Boss D3 45.0 -> 12,
    // Hood 27 -> 12, old scratch 24 -> 12, Thiefbot
    // 23.8 -> 12), approach 12/153, dodge 27/617,
    // backoff 3/32, circle 11/269 (Spyhunter 40 -> 20,
    // nomad ufo 36 -> 20, Stinger 22 -> 20, small
    // circles floored to 2). Slice 2 retained the caps
    // as named earmarks; this slice removes them by
    // compensation: every consumer reads the D3 truth
    // recomputed here from the raw generic fields the
    // sidecar already carries (max_vel, attack/flee/
    // dodge percents, circle_distance, max_delta_vel),
    // so no reconvert is needed and delivered speed =
    // D3 max_vel x scale x percent, difficulty-netted
    // by the existing D3Difficulty field/goal scalars.
    //
    // Scale recovery: approach/combat/dodge/backoff are
    // exact only below their caps; circle only strictly
    // inside the 2-20 clamp. The old RecordScale fell
    // back to backoff_dist/circle even at the clamp
    // bounds, which delivered Joshbot accel 70 m/s^2
    // (truth 7.0, scale read as 2.0 from the 2 m floor)
    // and Stinger/nomad-ufo accel at 0.91x/0.56x. The
    // rescue is the record's own sight/track distance:
    // D3 sight 500 / track 800 units x scale, emitted
    // on every ai_record, never capped. Order below
    // prefers exact speed fields, then sight, then
    // interior circle; the clamped-circle ratio is
    // never used.
    //
    // Fallback: a record without raw fields (older
    // sidecar) delivers the capped derived value --
    // named, ratio < 1, never silently upgraded.
    // Turrets (max_vel 0) derive null speeds exactly
    // as before; RobotAi pins them stationary.
    // Accel is max_delta_vel x scale, NOT difficulty
    // scaled (AImain.cpp AIInit difficulty block scales
    // max_velocity/dodge/circle/turn, not
    // max_delta_velocity); walker max_velocity is
    // likewise difficulty-exempt there.
    internal static class D3BotSpeed
    {
        // Converter caps (ai_record), for exactness
        // tests only -- never applied to delivered
        // values in this slice.
        internal const float kLegacySpeedCapMps = 12.0f;
        internal const float kLegacyDodgeCapMps = 8.0f;
        internal const float kLegacyCircleFloorM = 2.0f;
        internal const float kLegacyCircleCeilingM = 20.0f;
        // D3 awareness distances, D3 units (AImain
        // MAX_SEE/TRACK; converter AI_SIGHT_M/TRACK_M
        // are these x scale).
        internal const float kSightD3 = 500.0f;
        internal const float kTrackD3 = 800.0f;

        // Level scale recovered per record (header).
        // Pure, offline-verifier driven.
        internal static float? RecordScale(
            D3Sidecar.RobotAiRecord ai)
        {
            if (ai == null)
                return null;
            float? s;
            s = ScaleFrom(ai.ApproachSpeed, ai.MaxVelRaw,
                          kLegacySpeedCapMps);
            if (s.HasValue) return s;
            if (ai.CombatSpeed.HasValue &&
                ai.MaxVelRaw.HasValue &&
                ai.AttackVelPercent.HasValue &&
                ai.AttackVelPercent.Value > 0f)
            {
                s = ScaleFrom(ai.CombatSpeed,
                    ai.MaxVelRaw.Value *
                        ai.AttackVelPercent.Value,
                    kLegacySpeedCapMps);
                if (s.HasValue) return s;
            }
            if (ai.DodgeSpeed.HasValue &&
                ai.MaxVelRaw.HasValue &&
                ai.DodgeVelPercent.HasValue &&
                ai.DodgeVelPercent.Value > 0f)
            {
                s = ScaleFrom(ai.DodgeSpeed,
                    ai.MaxVelRaw.Value *
                        ai.DodgeVelPercent.Value,
                    kLegacyDodgeCapMps);
                if (s.HasValue) return s;
            }
            if (ai.BackoffSpeed.HasValue &&
                ai.MaxVelRaw.HasValue &&
                ai.FleeVelPercent.HasValue &&
                ai.FleeVelPercent.Value > 0f)
            {
                s = ScaleFrom(
                    Math.Abs(ai.BackoffSpeed.Value),
                    ai.MaxVelRaw.Value *
                        ai.FleeVelPercent.Value,
                    kLegacySpeedCapMps);
                if (s.HasValue) return s;
            }
            // Sight/track rescue: never capped.
            if (ai.SightM.HasValue &&
                ai.SightM.Value > 0f)
                return ai.SightM.Value / kSightD3;
            if (ai.TrackM.HasValue &&
                ai.TrackM.Value > 0f)
                return ai.TrackM.Value / kTrackD3;
            // Interior circle only: at the floor/ceiling
            // the ratio is the clamp, not the scale.
            if (ai.CircleDistanceRaw.HasValue &&
                ai.CircleDistanceRaw.Value > 0f &&
                ai.BackoffDist.HasValue &&
                ai.BackoffDist.Value >
                    kLegacyCircleFloorM + 0.001f &&
                ai.BackoffDist.Value <
                    kLegacyCircleCeilingM - 0.001f)
                return ai.BackoffDist.Value /
                       ai.CircleDistanceRaw.Value;
            return null;
        }

        private static float? ScaleFrom(float? derivedMps,
            float? rawD3, float capMps)
        {
            if (!derivedMps.HasValue || !rawD3.HasValue)
                return null;
            return ScaleFrom(derivedMps.Value, rawD3.Value,
                             capMps);
        }

        private static float? ScaleFrom(float derivedMps,
            float rawD3, float capMps)
        {
            if (derivedMps <= 0f || rawD3 <= 0f ||
                derivedMps >= capMps - 0.001f)
                return null;
            return derivedMps / rawD3;
        }

        // D3 base speed m/s: max_vel x scale. Null when
        // the generic is stationary (max_vel 0/absent)
        // or scale is unrecoverable.
        internal static float? BaseSpeedMps(
            D3Sidecar.RobotAiRecord ai)
        {
            if (ai == null || !ai.MaxVelRaw.HasValue ||
                ai.MaxVelRaw.Value <= 0f)
                return null;
            float? scale = RecordScale(ai);
            if (!scale.HasValue)
                return null;
            return ai.MaxVelRaw.Value * scale.Value;
        }

        // Combat (attack) speed truth; fallback is the
        // capped derived field (older sidecar).
        internal static float? CombatMps(
            D3Sidecar.RobotAiRecord ai)
        {
            float? baseSpeed = BaseSpeedMps(ai);
            if (baseSpeed.HasValue &&
                ai.AttackVelPercent.HasValue &&
                ai.AttackVelPercent.Value > 0f)
                return baseSpeed.Value *
                       ai.AttackVelPercent.Value;
            return ai != null ? ai.CombatSpeed : null;
        }

        // Approach/path (normal) speed truth.
        internal static float? ApproachMps(
            D3Sidecar.RobotAiRecord ai)
        {
            float? baseSpeed = BaseSpeedMps(ai);
            if (baseSpeed.HasValue)
                return baseSpeed;
            return ai != null ? ai.ApproachSpeed : null;
        }

        internal static float? PathMps(
            D3Sidecar.RobotAiRecord ai)
        {
            float? baseSpeed = BaseSpeedMps(ai);
            if (baseSpeed.HasValue)
                return baseSpeed;
            return ai != null ? ai.PathSpeed : null;
        }

        // Dodge goal speed truth. dodge_percent 0 is
        // never-dodge proof and stays exactly 0.
        internal static float? DodgeMps(
            D3Sidecar.RobotAiRecord ai)
        {
            if (ai == null)
                return null;
            if (ai.DodgePercent.HasValue &&
                ai.DodgePercent.Value <= 0f)
                return 0f;
            float? baseSpeed = BaseSpeedMps(ai);
            if (baseSpeed.HasValue &&
                ai.DodgeVelPercent.HasValue)
                return baseSpeed.Value *
                       ai.DodgeVelPercent.Value;
            return ai.DodgeSpeed;
        }

        // Backoff (flee) speed truth, signed negative
        // like the derived field; null when the bot
        // never flees (life_preservation 0 / no flee
        // percent), matching ai_record.
        internal static float? BackoffMps(
            D3Sidecar.RobotAiRecord ai)
        {
            if (ai == null)
                return null;
            float? baseSpeed = BaseSpeedMps(ai);
            if (baseSpeed.HasValue &&
                ai.FleeVelPercent.HasValue &&
                ai.FleeVelPercent.Value > 0f &&
                (!ai.LifePreservation.HasValue ||
                 ai.LifePreservation.Value > 0f))
                return -baseSpeed.Value *
                       ai.FleeVelPercent.Value;
            return ai.BackoffSpeed;
        }

        // Circle distance truth in metres: raw x scale,
        // NO 2 m floor, NO 20 m ceiling (slice 2
        // earmarks retired). Null when D3 circle is
        // 0/absent. D3 circle distance is a GAP
        // (dist_to_target_actual subtracts both sizes,
        // AImain.cpp:3901); band consumers convert.
        internal static float? CircleM(
            D3Sidecar.RobotAiRecord ai)
        {
            if (ai == null ||
                !ai.CircleDistanceRaw.HasValue ||
                ai.CircleDistanceRaw.Value <= 0f)
                return null;
            float? scale = RecordScale(ai);
            if (!scale.HasValue)
                return ai.BackoffDist;
            return ai.CircleDistanceRaw.Value *
                   scale.Value;
        }

        // Acceleration cap m/s^2: max_delta_vel x
        // scale (header: no difficulty scalar).
        internal static float? AccelMps2(
            D3Sidecar.RobotAiRecord ai)
        {
            if (ai == null || !ai.MaxDeltaVel.HasValue ||
                ai.MaxDeltaVel.Value <= 0f)
                return null;
            float? scale = RecordScale(ai);
            if (!scale.HasValue)
                return null;
            return ai.MaxDeltaVel.Value * scale.Value;
        }

        // Per-instance speed diversity (Dec 30 Wave C):
        // D3 bots of one type do not all fly at exactly
        // max_vel; known-not-done list carries +/-8%.
        // Deterministic hash of gname + placed position
        // (rounded 0.1 m) so re-apply, save/load and
        // scratch reload deliver the SAME factor for the
        // same instance -- never compounding, never a
        // fresh random roll per latch. Pure.
        internal const float kDiversityBand = 0.08f;
        internal static float DiversityFactor(string gname,
            float x, float y, float z)
        {
            unchecked
            {
                int h = 2166136261u.GetHashCode();
                string key = (gname ?? "?") + "|" +
                    Math.Round(x * 10f) + "|" +
                    Math.Round(y * 10f) + "|" +
                    Math.Round(z * 10f);
                for (int i = 0; i < key.Length; i++)
                {
                    h ^= key[i];
                    h *= 16777619;
                }
                float u = (h & 0xFFFF) / 65535f; // 0..1
                return 1f - kDiversityBand +
                    2f * kDiversityBand * u;
            }
        }
        internal static float? Diversify(float? speed,
            float factor)
        {
            return speed.HasValue
                ? speed.Value * factor : (float?)null;
        }

        // Delivered/D3 ratio for a capped derived value
        // vs truth (registry/verifier arithmetic).
        // Pure.
        internal static float DeliveredRatio(
            float delivered, float truth)
        {
            if (truth <= 0f)
                return 1f;
            return delivered / truth;
        }
    }
}
