using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Full Evader goal driver (Dec 15 2026, Jason option D
    // from the bot-brains audit): D3 Evader 1 bots get D3
    // goal logic instead of stock Overload mode selection,
    // plus the D3 dodge-probability consumer.
    //
    // D3 source ground truth (Descent3-src):
    //   - AIT_EVADER1 = 2 (aistruct_external.h:76).
    //   - GoalInitTypeGoals Evader 1 (AIGoal.cpp:1339-1358):
    //     AIG_MOVE_RELATIVE_OBJ at attack speed (enablers:
    //     awareness > AWARE_BARELY, last-see <= 25 s) plus,
    //     when circle_distance > 0, AIG_GET_AROUND_OBJ blend
    //     goal (influence 3.0) enabled near and circling at
    //     0.55 x circle_distance.
    //   - MOVE_RELATIVE (AImain.cpp:4934-5059): inside
    //     0.7 x circle_distance move away from the target at
    //     flee speed; inside circle distance strafe in 2 s
    //     axis blocks (+right, -right, +up, -up, phase by
    //     (Gametime + OBJNUM) % 8); outside circle distance
    //     move toward the last-seen target position.
    //   - GET_AROUND (AImain.cpp:4629-4659 + AiGoalAvoid
    //     4075-4120): avoid direction blended with scale
    //     influence x (radius - dist) / radius inside the
    //     0.55 x circle radius.
    //   - Dodge (AImain.cpp:3043-3064): on the player
    //     firing, awareness + FOV check, then
    //     rand < dodge_percent (difficulty-scaled at init,
    //     AImain.cpp:3784, difficulty.cpp
    //     Diff_ai_dodge_percent) adds AIG_DODGE_OBJ at dodge
    //     speed. compute_dodge_dir (1870-1929) only dodges
    //     a shot whose closest approach is within
    //     max(2 x bot size + shot size, 5 D3 units), for
    //     1 + rand x 3 x life_preservation seconds.
    //   - Acceleration (AIMoveTowardsDir, AImain.cpp:
    //     1707-1733): velocity moves toward goal velocity
    //     capped at Frametime x max_delta_velocity, so
    //     max_delta_velocity IS D3 units/s^2 and scales by
    //     the level scale like every other velocity. This
    //     driver steers with that cap. Turn rate is NOT
    //     applied: max_turn_rate feeds AITurnTowardsDir's
    //     angle arithmetic whose angle unit is not proven
    //     from source, and stock aim rotation stands
    //     (named not-done).
    //
    // Universal, data-driven: keyed ONLY by sidecar
    // robots[].ai.raw fields (ai_type, movement_type,
    // dodge_percent, ai_flags, circle_distance, fov,
    // life_preservation, max_delta_vel) plus the derived
    // ai.overload speeds/distances RobotAi already latches.
    // Never gname or level. No converter change: the raw
    // block has carried these fields since Wave 3.
    //
    // Scope guards:
    //   - Goal driver for ai_type 2 (Evader 1, D3-true
    //     type goals above) and, since Dec 26 2026, for
    //     ranged AIS flyers (ai_type 5) as a NAMED
    //     EARMARK: D3 GoalInitTypeGoals AIT_AIS adds no
    //     goals at all (AIGoal.cpp:1397-1398, verified
    //     Descent3-src f5ba8c2) -- each AIS type's
    //     Dallas/AIGame script class owns its movement
    //     and those classes are unbuilt (SuperThief is
    //     the one bespoke consumer, ThiefSteal). Placed
    //     stinger(CED) therefore sat COWARD firing
    //     Concussions at 3.8 m (Dec 26 L5 log: 24
    //     declined-fire probes / 3 positions, wake heal
    //     0). Until per-type script classes land, a
    //     ranged AIS flyer with a real D3 standoff
    //     (circle_distance >= 20) flies the Evader-style
    //     move-relative + get-around goal from its own
    //     raw data (circle/combat/flee/accel), which is
    //     what its D3 script class approximates in
    //     combat. Objective assignment suppresses the
    //     goal (SuppressGoal, matcen reactor bots);
    //     superthief/Thiefbot are excluded (bespoke
    //     drivers would fight this velocity). Unarmed
    //     or small-circle AIS (Sickle family circle 16,
    //     Barnswallow 10, Nomadskiffgreen 5, Seeker 0)
    //     keep stock + placed wake heal: claw/ferry/
    //     script positioning, not circle-strafe.
    //     Evader 2 / Stalker / Melee keep stock goals
    //     -- named not-done.
    //   - movement_type 3 (MC_WALKING) never attaches:
    //     SurfaceWalker owns those bots (tangent crawl,
    //     Dec 16 2026; Scrubber is ai_type 2 in D3 data
    //     and must not be flown by this driver).
    //   - AI_robot_no_move bots are never driven.
    //   - Outside circle distance the stock APPROACH /
    //     PATHFIND navigation stands (D3's move-toward
    //     last-seen through its own path system; stock
    //     pathfinding is the Overload equivalent and
    //     wedging straight-line velocity into walls would
    //     be worse, not more D3). Inside circle distance
    //     this driver owns movement and the stock combat
    //     modes (CIRCLE/ZIGZAG/CHARGER/GETBEHIND/ZOOM/
    //     CLAW/BACKOFF) are illegal + redirected.
    //     Track A (Dec 16 2026, Jason L1 Trainee: bots
    //     slow, easy to hit, not evading vs D3): the Dec
    //     16 log shows only 10/42 RAS ever drove -- combat
    //     happens outside the 5 m circle, where the banned
    //     stock combat modes left straight APPROACH whose
    //     force tapers as min(dist/2, approach x
    //     dl_combat 0.6) and drag bleeds what is left.
    //     D3 MOVE_RELATIVE outside circle moves toward
    //     the target at attack speed with the accel cap,
    //     no taper, and circle status has hysteresis
    //     (AIStatusCircleFrame: enter <= circle, exit
    //     > 1.5 x circle). This driver now does both:
    //     hysteresis bands, and outside the band with the
    //     target VISIBLE it drives the approach at D3
    //     attack speed (visible = straight line is clear;
    //     not visible = stock pathfind stands, no
    //     wall-wedging). Goal/dodge/circle values are
    //     difficulty-scaled per AImain.cpp:3784-3788
    //     (D3Difficulty); before this they were raw
    //     Hotshot values at every difficulty while stock
    //     dl_* scales stacked underneath the approach.
    //   - Dodge probability applies to any latched bot
    //     whose D3 data says it dodges (AIF_DODGE flag +
    //     dodge_percent > 0), as in D3; stock dodge
    //     trigger is disabled on those bots so the D3
    //     roll is the only trigger. Bots without the flag
    //     or with percent 0 keep stock behaviour.
    //     Suppression is per-bot (MaybeDodge prefix below):
    //     the stock gate RobotManager.AI_dodge_enabled is
    //     a STATIC global (Cecil gate, Dec 16 2026 -- the
    //     old probe looked for it on Robot, where it does
    //     not exist, so stock dodge coexisted with the D3
    //     roll). Setting the static false would disable
    //     stock dodge for EVERY robot -- including
    //     non-dodge D3 bots and, persisting in-session,
    //     stock/MP levels loaded afterwards -- so it is
    //     never touched; the prefix skips MaybeDodge only
    //     on bots this driver dodge-drives.
    //   - Firing, aiming, wake, death, matcen spawn and
    //     GuideBot are untouched. FOV narrowing is not
    //     changed (Jason's open call); the raw D3 FOV cos
    //     is used only for the dodge check, as in D3.
    //   - Fail-open: missing fields, missing reflection
    //     target or any exception leaves stock behaviour
    //     and logs once per bot.
    internal static class EvaderDriver
    {
        internal const string kTag = "[D3Evader]";
        // aistruct_external.h AIT_EVADER1.
        internal const int kAiTypeEvader1 = 2;
        // aistruct_external.h AIT_AIS (script-driven).
        internal const int kAiTypeAis = 5;
        // Dec 26 2026 AIS earmark gate: raw D3
        // circle_distance floor for a circle-strafe
        // standoff (20 units = 4 m at level scale).
        // Below it the type's D3 positioning is
        // claw/ferry/script, not standoff circling.
        internal const float kAisMinCircleRaw = 20f;
        // aistruct_external.h AIF_DODGE.
        internal const int kAifDodge = 0x00000080;
        // AIGoal.cpp Evader 1 get-around radius factor.
        internal const float kGetAroundFactor = 0.55f;
        // AIGoal.cpp get-around goal influence.
        internal const float kGetAroundInfluence = 3.0f;
        // AImain.cpp MOVE_RELATIVE flee band factor.
        internal const float kFleeBandFactor = 0.7f;
        // AImain.cpp MIN_DODGE_DIST, D3 units.
        internal const float kMinDodgeDistD3 = 5.0f;
        // AImain.cpp NO_DODGE_SIZE_MULTIPLIER.
        internal const float kDodgeSizeMultiplier = 2.0f;

        // Pure decisions (offline-verifier driven).
        internal static bool IsEvaderGoal(
            D3Sidecar.RobotAiRecord ai)
        {
            return ai != null && ai.AiType.HasValue &&
                   ai.AiType.Value == kAiTypeEvader1 &&
                   !SurfaceWalker.IsSurfaceBound(
                       ai.MovementType);
        }

        // Pure decision (offline-verifier driven):
        // ranged AIS flyer generic goal (Dec 26 2026
        // earmark, header). Data gates only, plus the
        // two bespoke-driver gnames whose own velocity
        // drivers must never fight this one
        // (ThiefSteal identity precedent).
        internal static bool IsAisGenericGoal(
            D3Sidecar.RobotAiRecord ai, string gname)
        {
            return ai != null && ai.AiType.HasValue &&
                   ai.AiType.Value == kAiTypeAis &&
                   ai.MovementType.HasValue &&
                   ai.MovementType.Value == 1 &&
                   ai.CircleDistanceRaw.HasValue &&
                   ai.CircleDistanceRaw.Value >=
                       kAisMinCircleRaw &&
                   ai.WeaponRangeM.HasValue &&
                   ai.WeaponRangeM.Value > 0f &&
                   gname != "superthief" &&
                   gname != "Thiefbot";
        }

        internal static bool IsGoalDriven(
            D3Sidecar.RobotAiRecord ai, string gname)
        {
            return IsEvaderGoal(ai) ||
                   IsAisGenericGoal(ai, gname);
        }

        internal static bool IsDodgeEligible(
            D3Sidecar.RobotAiRecord ai)
        {
            return ai != null &&
                   ai.DodgePercent.HasValue &&
                   ai.DodgePercent.Value > 0f &&
                   ai.AiFlags.HasValue &&
                   (ai.AiFlags.Value & kAifDodge) != 0 &&
                   ai.DodgeSpeed.HasValue &&
                   ai.DodgeSpeed.Value > 0f &&
                   !SurfaceWalker.IsSurfaceBound(
                       ai.MovementType);
        }

        // Circle distance in metres: ai.overload
        // backoff_dist IS circle_distance x level scale
        // (converter derivation, RobotAi), so it is the
        // scaled circle distance directly. Null when the
        // D3 circle distance is 0/absent (no get-around
        // goal in D3 either).
        internal static float? CircleDistM(
            D3Sidecar.RobotAiRecord ai)
        {
            if (ai == null || !ai.BackoffDist.HasValue ||
                ai.BackoffDist.Value <= 0f)
                return null;
            return ai.BackoffDist.Value;
        }

        internal static float GetAroundRadiusM(float circleM)
        {
            return kGetAroundFactor * circleM;
        }

        // Level scale recovered per record as
        // backoff_dist / circle_distance (both
        // sidecar-carried), never a hardcoded constant.
        internal static float? RecordScale(
            D3Sidecar.RobotAiRecord ai)
        {
            if (ai == null ||
                !ai.CircleDistanceRaw.HasValue ||
                ai.CircleDistanceRaw.Value <= 0f ||
                !ai.BackoffDist.HasValue ||
                ai.BackoffDist.Value <= 0f)
                return null;
            return ai.BackoffDist.Value /
                   ai.CircleDistanceRaw.Value;
        }

        // Acceleration cap m/s^2: raw max_delta_vel is
        // D3 units/s^2; level scale is recovered per
        // record as backoff_dist / circle_distance (both
        // sidecar-carried), never a hardcoded 0.20.
        internal static float? AccelMps2(
            D3Sidecar.RobotAiRecord ai)
        {
            if (ai == null || !ai.MaxDeltaVel.HasValue ||
                ai.MaxDeltaVel.Value <= 0f ||
                !ai.CircleDistanceRaw.HasValue ||
                ai.CircleDistanceRaw.Value <= 0f ||
                !ai.BackoffDist.HasValue ||
                ai.BackoffDist.Value <= 0f)
                return null;
            float? scale = RecordScale(ai);
            if (!scale.HasValue)
                return null;
            return ai.MaxDeltaVel.Value * scale.Value;
        }

        // Effective dodge probability at a difficulty:
        // raw percent x Diff_ai_dodge_percent, clamped.
        internal static float DodgeProbability(
            float rawPercent, int overloadDifficulty)
        {
            float p = rawPercent *
                D3Difficulty.AiDodgePercent(
                    overloadDifficulty);
            if (p < 0f) return 0f;
            if (p > 1f) return 1f;
            return p;
        }

        // AIStatusCircleFrame hysteresis (AImain.cpp:
        // 4028-4048): enter at dist <= circle, exit only
        // at dist > 1.5 x circle. Pure.
        internal static bool NextInCircle(bool inCircle,
            float dist, float circleM)
        {
            if (circleM <= 0f)
                return false;
            if (inCircle)
                return dist <= 1.5f * circleM;
            return dist <= circleM;
        }

        // MOVE_RELATIVE strafe axis block (AImain.cpp
        // 4970-4999): 2 s blocks, phase offset per bot
        // (D3 OBJNUM). Returns 0=+right 1=-right 2=+up
        // 3=-up. Pure.
        internal static int StrafeAxis(float time,
                                       int phaseOffset)
        {
            int gtime = (int)time + phaseOffset;
            int block = ((gtime % 8) + 8) % 8;
            return block / 2;
        }

        internal static void Attach(Robot robot,
            D3Sidecar.RobotAiRecord ai, string gname)
        {
            if (robot == null || robot.m_is_guide_bot ||
                ai == null)
                return;
            bool goal = IsGoalDriven(ai, gname);
            bool dodge = IsDodgeEligible(ai);
            if (!goal && !dodge)
                return;
            if (goal && !CircleDistM(ai).HasValue)
            {
                // D3 Evader with circle_distance 0 gets
                // move-relative only; without a scaled
                // circle distance we cannot place the
                // bands, so stock stands (loud, once per
                // attach) unless dodge alone applies.
                Debug.Log(kTag + " " + gname +
                    " goal bot with no circle distance;" +
                    " goal driver off (stock stands)" +
                    (dodge ? ", dodge on" : ""));
                goal = false;
                if (!dodge)
                    return;
            }
            if (goal && !AccelMps2(ai).HasValue)
            {
                Debug.Log(kTag + " " + gname +
                    " goal bot with no proven accel cap;" +
                    " goal driver off (stock stands)" +
                    (dodge ? ", dodge on" : ""));
                goal = false;
                if (!dodge)
                    return;
            }
            EvaderMotion motion =
                robot.GetComponent<EvaderMotion>();
            if (motion == null)
            {
                motion = robot.gameObject
                    .AddComponent<EvaderMotion>();
                motion.Init(robot, gname);
            }
            motion.Configure(ai, goal, dodge);
        }

        // Stock dodge trigger suppression, per bot (see
        // header): Robot.MaybeDodge is the stock trigger
        // and its only global gate is the static
        // RobotManager.AI_dodge_enabled, which must stay
        // true for every non-D3-dodge robot. Skip the
        // stock trigger only where the D3 dodge roll
        // replaces it; fail open to stock on any error.
        [HarmonyPatch(typeof(Robot), "MaybeDodge")]
        internal static class MaybeDodgePatch
        {
            private static bool Prefix(Robot __instance)
            {
                try
                {
                    if (__instance == null)
                        return true;
                    if (ScriptState.IsGhostedRobot(
                            __instance))
                        return false;
                    EvaderMotion motion = __instance
                        .GetComponent<EvaderMotion>();
                    return motion == null ||
                           !motion.DodgeDriven;
                }
                catch
                {
                    return true;
                }
            }
        }
    }

    internal class EvaderMotion : MonoBehaviour
    {
        private static readonly List<EvaderMotion> s_all =
            new List<EvaderMotion>();
        // Private Robot.m_has_seen_player (RelentlessGoblin
        // precedent): D3 awareness > AWARE_BARELY proxy.
        private static readonly FieldInfo s_hasSeenField =
            AccessTools.Field(typeof(Robot),
                              "m_has_seen_player");
        private static bool s_loggedNoSeenField;

        private Robot m_robot;
        private string m_gname;
        private bool m_goal;
        private bool m_suppressGoal;
        private bool m_dodge;
        private float m_circleM;
        private float m_combatSpeed;
        private float m_fleeSpeed;
        private float m_accel;
        private float m_dodgePercent;
        private float m_dodgeSpeed;
        private float m_fovCos;
        private float m_lifePreservation;
        private float m_scale;
        private int m_phaseOffset;
        private Vector3 m_targetPos;
        private float m_targetTime = -100f;
        private bool m_hasTarget;
        private Vector3 m_dodgeDir;
        private float m_dodgeTill = -100f;
        private bool m_inCircle;
        private bool m_loggedFail;
        private bool m_loggedDrive;

        internal void Init(Robot robot, string gname)
        {
            m_robot = robot;
            m_gname = gname;
            m_phaseOffset =
                Math.Abs(robot.GetInstanceID()) % 8;
            if (!s_all.Contains(this))
                s_all.Add(this);
        }

        internal void Configure(D3Sidecar.RobotAiRecord ai,
                                bool goal, bool dodge)
        {
            m_goal = goal;
            m_dodge = dodge;
            float? scale = EvaderDriver.RecordScale(ai);
            m_scale = scale.HasValue ? scale.Value : 0f;
            float? accel = EvaderDriver.AccelMps2(ai);
            if (accel.HasValue)
                m_accel = accel.Value;
            int difficulty =
                D3Difficulty.CurrentDifficulty();
            if (goal)
            {
                m_circleM = D3Difficulty.CircleDist(
                    EvaderDriver.CircleDistM(ai).Value,
                    difficulty);
                // Velocity is set directly here, so the
                // D3 scalar applies alone (no stock dl_*
                // in this path). Fallback: RobotAi already
                // difficulty-netted the field; convert it
                // back to the D3 goal velocity.
                m_combatSpeed = ai.CombatSpeed.HasValue
                    ? D3Difficulty.EvaderGoalSpeed(
                          ai.CombatSpeed.Value, difficulty)
                    : D3Difficulty.CombatGoalFromField(
                          m_robot.AI_max_combat_speed,
                          difficulty);
                m_fleeSpeed = ai.BackoffSpeed.HasValue
                    ? D3Difficulty.EvaderGoalSpeed(
                          Math.Abs(ai.BackoffSpeed.Value),
                          difficulty)
                    : m_combatSpeed;
                m_accel = EvaderDriver.AccelMps2(ai).Value;
                EnforceLegality();
            }
            if (dodge)
            {
                m_dodgePercent = ai.DodgePercent.Value;
                m_dodgeSpeed = D3Difficulty.DodgeGoalSpeed(
                    ai.DodgeSpeed.Value, difficulty);
                m_fovCos = ai.FovCos.HasValue
                    ? ai.FovCos.Value : -1f;
                m_lifePreservation =
                    ai.LifePreservation.HasValue
                        ? ai.LifePreservation.Value : 0f;
                // Stock dodge trigger is suppressed for
                // this bot by MaybeDodgePatch (per-bot);
                // RobotManager.AI_dodge_enabled is a
                // static global and is never touched.
            }
            Debug.Log(EvaderDriver.kTag + " " + m_gname +
                " attached ai_type=" +
                (ai.AiType.HasValue
                    ? ai.AiType.Value.ToString() : "?") +
                " goal=" + m_goal +
                " dodge=" + m_dodge +
                " circle_m=" + m_circleM +
                " getaround_m=" +
                EvaderDriver.GetAroundRadiusM(m_circleM) +
                " combat=" + m_combatSpeed +
                " accel=" + m_accel +
                " dodge_pct=" + m_dodgePercent +
                " dodge_speed=" + m_dodgeSpeed +
                " diff=" + difficulty);
        }

        // Stock combat modes that contradict Evader goals
        // become illegal; APPROACH/PATHFIND/SEARCHING and
        // the life-preservation RUNAWAY legality RobotAi
        // set stand.
        private void EnforceLegality()
        {
            m_robot.AI_legal_CIRCLE = false;
            m_robot.AI_legal_ZIGZAG = false;
            m_robot.AI_legal_CHARGER = false;
            m_robot.AI_legal_GETBEHIND = false;
            m_robot.AI_legal_ZOOM = false;
            m_robot.AI_legal_CLAW = false;
            m_robot.AI_legal_BACKOFF = false;
        }

        internal bool GoalDriven { get { return m_goal; } }

        // Dec 25 2026: Dallas persistent objective
        // (aAIFlags 64 + ai_set_target building) owns
        // steering; Evader player-circle must not fight
        // it (L5 flight: bots clustered/died slowly,
        // never reached reactors). Dodge still stands.
        internal void SuppressGoal(bool suppress)
        {
            m_suppressGoal = suppress;
        }

        internal bool DodgeDriven { get { return m_dodge; } }

        internal void SetTargetPos(Vector3 pos)
        {
            if (!FiniteVec(pos))
                return;
            m_targetPos = pos;
            m_targetTime = Time.time;
            m_hasTarget = true;
        }

        private bool Awake_()
        {
            if (m_robot == null || m_robot.m_dying ||
                m_robot.m_hp <= 0f ||
                m_robot.AI_robot_no_move ||
                m_robot.m_is_guide_bot)
                return false;
            // Dallas-ghosted: inert, no goal/dodge
            // steering (Dec 23 2026 ghosted mercenaries
            // drove at the player invisibly).
            if (ScriptState.IsGhostedRobot(m_robot))
                return false;
            if (m_robot.AI_mode == AIModeType.ASLEEP ||
                m_robot.AI_mode == AIModeType.DYING)
                return false;
            if (s_hasSeenField == null)
            {
                if (!s_loggedNoSeenField)
                {
                    s_loggedNoSeenField = true;
                    Debug.Log(EvaderDriver.kTag +
                        " m_has_seen_player not found;" +
                        " driver off (fail open, stock" +
                        " stands)");
                }
                return false;
            }
            object v = s_hasSeenField.GetValue(m_robot);
            return v is bool && (bool)v;
        }

        private void FixedUpdate()
        {
            try { FixedUpdateInner(); }
            catch (Exception ex)
            {
                if (!m_loggedFail)
                {
                    m_loggedFail = true;
                    Debug.Log(EvaderDriver.kTag + " " +
                        m_gname + " FixedUpdate failed" +
                        " (fail open, stock stands): " +
                        ex.Message);
                }
                enabled = false;
            }
        }

        private void FixedUpdateInner()
        {
            // Dec 21: NaN-quarantined bot: guard owns it
            // till bounded recovery (ItemNanGuard).
            if (m_robot != null &&
                ItemNanGuard.IsQuarantined(
                    m_robot.GetInstanceID()))
                return;
            if (!Awake_())
                return;
            Rigidbody rb = m_robot.c_rigidbody;
            if (rb == null)
                return;

            Vector3 desired;
            float speed;
            if (Time.time < m_dodgeTill)
            {
                desired = m_dodgeDir;
                speed = m_dodgeSpeed;
            }
            else if (m_goal && !m_suppressGoal && m_hasTarget &&
                     Time.time - m_targetTime <= 0.5f)
            {
                Vector3 pos = transform.position;
                Vector3 toTarget = m_targetPos - pos;
                float dist = toTarget.magnitude;
                if (dist < 0.01f)
                    return;
                m_inCircle = EvaderDriver.NextInCircle(
                    m_inCircle, dist, m_circleM);
                if (!m_inCircle)
                {
                    // MOVE_RELATIVE outside circle: toward
                    // the target at attack speed. Visible
                    // only -- not visible, stock pathfind
                    // stands (no straight-line wall wedge).
                    if (!m_robot.TargetVisible())
                        return;
                    desired = toTarget / dist;
                    speed = m_combatSpeed;
                    Steer(rb, desired, speed);
                    return;
                }
                Vector3 dir;
                if (dist < EvaderDriver.kFleeBandFactor *
                           m_circleM)
                {
                    // MOVE_RELATIVE flee band.
                    dir = -toTarget / dist;
                    speed = m_fleeSpeed;
                }
                else
                {
                    int axis = EvaderDriver.StrafeAxis(
                        Time.time, m_phaseOffset);
                    if (axis == 0)
                        dir = transform.right;
                    else if (axis == 1)
                        dir = -transform.right;
                    else if (axis == 2)
                        dir = transform.up;
                    else
                        dir = -transform.up;
                    speed = m_combatSpeed;
                }
                // GET_AROUND blend inside 0.55 x circle.
                float radius =
                    EvaderDriver.GetAroundRadiusM(m_circleM);
                if (dist < radius)
                {
                    Vector3 avoid = AvoidDir(pos, rb);
                    if (avoid != Vector3.zero)
                    {
                        float scale =
                            EvaderDriver.kGetAroundInfluence *
                            (radius - dist) / radius;
                        dir = dir + avoid * scale;
                    }
                }
                if (dir.sqrMagnitude < 0.0001f)
                    return;
                desired = dir.normalized;
            }
            else
            {
                return;
            }

            Steer(rb, desired, speed);
        }

        private static bool FiniteVec(Vector3 v)
        {
            return !(float.IsNaN(v.x) ||
                     float.IsInfinity(v.x) ||
                     float.IsNaN(v.y) ||
                     float.IsInfinity(v.y) ||
                     float.IsNaN(v.z) ||
                     float.IsInfinity(v.z));
        }

        private void Steer(Rigidbody rb, Vector3 desired,
                           float speed)
        {
            if (!m_loggedDrive)
            {
                m_loggedDrive = true;
                Debug.Log(EvaderDriver.kTag + " " + m_gname +
                    " driving (first goal/dodge steer)");
            }
            // AIMoveTowardsDir: velocity toward goal
            // velocity, delta capped by accel x frametime.
            // Stock Robot.FixedUpdate AddForce + rigidbody
            // drag act on the same body; they do not
            // overwrite this velocity (verified in the
            // decompile, Dec 16 2026).
            // NaN firewall (Dec 16 2026 crash flight): a
            // non-finite desired/velocity must never be
            // written back into the rigidbody.
            if (!FiniteVec(desired) || !FiniteVec(rb.velocity))
            {
                rb.velocity = Vector3.zero;
                return;
            }
            Vector3 goalVel = desired * speed;
            rb.velocity = Vector3.MoveTowards(
                rb.velocity, goalVel,
                m_accel > 0f
                    ? m_accel * Time.fixedDeltaTime
                    : float.MaxValue);
        }

        // AiGoalAvoid (AImain.cpp:4075-4120) against the
        // target, relative velocity bot - player.
        private Vector3 AvoidDir(Vector3 pos, Rigidbody rb)
        {
            Vector3 toAvoid = m_targetPos - pos;
            Vector3 playerVel = Vector3.zero;
            PlayerShip ship = GameManager.m_player_ship;
            if (ship != null && ship.c_rigidbody != null)
                playerVel = ship.c_rigidbody.velocity;
            Vector3 mdir = rb.velocity - playerVel;
            if (Mathf.Abs(mdir.x) < 0.1f &&
                Mathf.Abs(mdir.y) < 0.1f &&
                Mathf.Abs(mdir.z) < 0.1f)
                return -toAvoid.normalized;
            mdir = mdir.normalized;
            float temp = Vector3.Dot(mdir, toAvoid);
            if (temp <= 0f)
                return -toAvoid.normalized;
            Vector3 vtemp = -(toAvoid - temp * mdir);
            float radius =
                EvaderDriver.GetAroundRadiusM(m_circleM);
            // D3 quirk kept: vtemp is not normalized here.
            Vector3 apnt = m_targetPos + radius * vtemp;
            Vector3 adir = apnt - pos;
            if (adir.sqrMagnitude < 0.0001f)
                return Vector3.zero;
            return adir.normalized;
        }

        // Player fired a projectile: D3 dodge roll for
        // every eligible bot (AImain.cpp:3043-3064).
        internal static void OnPlayerFired(Vector3 projPos,
                                           Vector3 projVel)
        {
            s_all.RemoveAll(m => m == null);
            foreach (EvaderMotion m in s_all)
            {
                try { m.TryDodge(projPos, projVel); }
                catch (Exception ex)
                {
                    if (!m.m_loggedFail)
                    {
                        m.m_loggedFail = true;
                        Debug.Log(EvaderDriver.kTag + " " +
                            m.m_gname + " dodge failed" +
                            " (fail open): " + ex.Message);
                    }
                }
            }
        }

        private void TryDodge(Vector3 projPos,
                              Vector3 projVel)
        {
            if (!m_dodge || Time.time < m_dodgeTill ||
                !Awake_())
                return;
            float p = EvaderDriver.DodgeProbability(
                m_dodgePercent,
                D3Difficulty.CurrentDifficulty());
            if (UnityEngine.Random.value >= p)
                return;
            Vector3 pos = transform.position;
            if (!FiniteVec(pos) || !FiniteVec(projPos) ||
                !FiniteVec(projVel))
                return;
            // D3 FOV check: vec to target vs facing.
            Vector3 toPlayer = projPos - pos;
            if (toPlayer.sqrMagnitude > 0.0001f &&
                Vector3.Dot(toPlayer.normalized,
                            transform.forward) < m_fovCos)
                return;
            // compute_dodge_dir (AImain.cpp:1870-1929),
            // distances in metres (D3 units x scale via
            // the bot's own circle scale when goal-driven;
            // dodge-only bots use the same 5-unit floor
            // at the record scale stored in m_circleM,
            // else the unscaled floor is skipped and the
            // size term governs when scale is unknown).
            Vector3 vecToObj = pos - projPos;
            if (projVel.sqrMagnitude < 0.0001f)
                return;
            Vector3 motion = projVel.normalized;
            float proj = Vector3.Dot(motion, vecToObj);
            if (proj <= 0f)
                return;
            Vector3 dpoint = projPos + proj * motion;
            Vector3 dodgeVec = pos - dpoint;
            float closest = dodgeVec.magnitude;
            float botRadius = 0f;
            Collider col = GetComponent<Collider>();
            if (col != null)
                botRadius = col.bounds.extents.magnitude;
            float maxDist = Math.Max(
                EvaderDriver.kDodgeSizeMultiplier * botRadius,
                EvaderDriver.kMinDodgeDistD3 * m_scale);
            if (closest > maxDist)
                return;
            m_dodgeDir = closest > 0.0001f
                ? dodgeVec / closest
                : transform.right;
            m_dodgeTill = Time.time + 1.0f +
                UnityEngine.Random.value *
                3.0f * m_lifePreservation;
            Debug.Log(EvaderDriver.kTag + " " + m_gname +
                " dodge roll passed p=" + p +
                " closest=" + closest +
                " till=+" + (m_dodgeTill - Time.time) + "s");
        }

        private void OnDestroy()
        {
            s_all.Remove(this);
        }
    }

    // Target carrier: m_target_pos is private; the
    // UpdateTargetInfo postfix is the carrier
    // (SwatterAim precedent). No-op without a component.
    [HarmonyPatch(typeof(Robot), "UpdateTargetInfo")]
    internal static class EvaderUpdateTargetInfoPatch
    {
        private static void Postfix(Robot __instance,
                                    Vector3 ___m_target_pos)
        {
            try
            {
                if (__instance == null)
                    return;
                EvaderMotion m =
                    __instance.GetComponent<EvaderMotion>();
                if (m != null)
                    m.SetTargetPos(___m_target_pos);
            }
            catch (Exception ex)
            {
                Debug.Log(EvaderDriver.kTag +
                    " UpdateTargetInfo postfix failed" +
                    " (fail open): " + ex.Message);
            }
        }
    }

    // Mode-selection replacement: a goal-driven Evader
    // never enters the stock combat modes its D3 goals
    // replace; redirect to APPROACH (stock navigation
    // closes to circle distance, then the driver owns
    // movement). CHARGER has a legality flag but no
    // AIModeType member (compile-proven), so legality
    // alone covers it. All other transitions pass.
    [HarmonyPatch(typeof(Robot), "set_AI_mode")]
    internal static class EvaderSetAiModePatch
    {
        private static void Prefix(Robot __instance,
                                   ref AIModeType mode)
        {
            try
            {
                if (__instance == null ||
                    __instance.m_dying)
                    return;
                EvaderMotion m =
                    __instance.GetComponent<EvaderMotion>();
                if (m == null || !m.GoalDriven)
                    return;
                if (mode == AIModeType.CIRCLE ||
                    mode == AIModeType.ZIGZAG ||
                    mode == AIModeType.GETBEHIND ||
                    mode == AIModeType.ZOOM ||
                    mode == AIModeType.CLAW ||
                    mode == AIModeType.BACKOFF)
                    mode = AIModeType.APPROACH;
            }
            catch (Exception ex)
            {
                Debug.Log(EvaderDriver.kTag +
                    " set_AI_mode prefix failed" +
                    " (fail open): " + ex.Message);
            }
        }
    }

    // Player projectile fired: D3 dodge notify.
    [HarmonyPatch(typeof(Projectile), "Fire")]
    internal static class EvaderProjectileFirePatch
    {
        private static void Postfix(Projectile __instance,
                                    GameObject owner,
                                    ProjTeam team)
        {
            try
            {
                if (__instance == null ||
                    team != ProjTeam.PLAYER)
                    return;
                Vector3 vel = __instance.c_rigidbody != null
                    ? __instance.c_rigidbody.velocity
                    : Vector3.zero;
                EvaderMotion.OnPlayerFired(
                    __instance.transform.position, vel);
            }
            catch (Exception ex)
            {
                Debug.Log(EvaderDriver.kTag +
                    " Projectile.Fire postfix failed" +
                    " (fail open): " + ex.Message);
            }
        }
    }
}
