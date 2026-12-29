using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Surface-bound walker driver (Dec 15 2026 pin; tangent
    // crawl Dec 16 2026, Jason L2 flight: Scrubbers on the
    // wall static-awesome, but in D3 they roam the surface).
    //
    // D3 ground truth (Descent3-src), checked Dec 16:
    //   - movement_type 3 = MC_WALKING, subtype 3 =
    //     Non-restricted (walls/ceilings allowed)
    //     (AImain.cpp:1610-1619). Walker path direction has
    //     the up component removed (aipath.cpp:360-363);
    //     physics strips velocity along orient.uvec every
    //     cycle and recomputes orientation from ground
    //     points (physics.cpp:1992-2005, 2033-2035).
    //   - Scrubber generic: ai_type 2 (Evader 1), roaming
    //     0, curiousity 0, aggression 0, frustration 0,
    //     life_preservation 0, circle_distance 0,
    //     max_vel 25, attack_vel_percent 0.2,
    //     flee_vel_percent 0.2, max_delta_vel 25 (live L2
    //     sidecar, 17 instances). Roaming/curiousity have
    //     NO consumer in D3 source (only copied at init,
    //     AImain.cpp:3632-3644; curiousity only gates
    //     scripted AIE_CURIOUS enablers) -- they are not
    //     why a Scrubber moves.
    //   - The motion is the Evader 1 goal: AIG_MOVE_
    //     RELATIVE_OBJ at attack speed, enablers awareness
    //     > AWARE_BARELY and last-see/hear <= 25 s
    //     (AIGoal.cpp:1297-1298, 1339-1358). Idle/unaware:
    //     no enabled goal, scrub in place. Aware:
    //     MOVE_RELATIVE (AImain.cpp:4934-5059) -- inside
    //     0.7 x circle_distance move away at flee speed;
    //     inside circle distance strafe along +/-rvec in
    //     2 s blocks for walkers (+r,-r,-r,+r; the +/-
    //     uvec blocks collapse to -/+rvec, lines
    //     4983-4999) with same-type repulsion inside
    //     30 D3 units (5004-5046); outside circle distance
    //     move toward the last-seen target position.
    //     Scrubber circle_distance is 0, so its D3 motion
    //     is the tangent-projected crawl toward the
    //     player's last-seen position at attack speed
    //     25 x 0.2 x 0.2 scale = 1.0 m/s (sidecar
    //     combat_speed), which reads as random surface
    //     roaming from the player's seat.
    //   - Orientation (AIDoOrientDefault, AImain.cpp:
    //     4362-4381): aggression < 0.4 or barely aware ->
    //     orient to velocity; else face the target. Up
    //     stays the surface normal (walker physics).
    //   - Walker max_velocity / turn rate are exempt from
    //     difficulty scaling (AImain.cpp:3786-3787), so
    //     crawl speeds here are raw D3, no D3Difficulty
    //     netting. Accel cap is max_delta_vel x scale
    //     (AIMoveTowardsDir, EvaderDriver precedent).
    //   - Stalker (ai_type 1) walkers get AIG_WANDER_
    //     AROUND (AIGoal.cpp:1307-1315); fear wander
    //     (AImain.cpp:5922-5960) needs life_preservation
    //     > 0. Both are tangent here. A walker with
    //     roaming > 0 but no D3 goal above wanders at
    //     attack speed -- named interpretation of a dead
    //     D3 field; no placed L1/L2 walker has roaming
    //     > 0, so it changes nothing today.
    //
    // Universal, data-driven: keyed ONLY by sidecar
    // robots[].ai.raw (movement_type/subtype, ai_type,
    // percents, aggression, roaming, life_preservation)
    // plus ai.overload speeds. Never gname or level.
    // Stock AI movement stays off (AI_robot_no_move, zero
    // speeds, combat modes illegal); this driver owns
    // position/rotation, re-asserted every LateUpdate
    // like the Dec 15 pin. Surface attachment is probed,
    // not assumed: down-probe along -up at the candidate
    // point, forward spherecast for inside corners
    // (floor->wall), forward-down probes for convex
    // edges. No surface found = stop at the edge and
    // scrub (never fall off, never fly). Named not-done:
    // D3 PhysComputeWalkerPosOrient ground-point port,
    // walker pathfinding around obstacles (tangent
    // straight-line only, wedges stop at edges),
    // Evader 2 guard-area
    // exactness (approximated below). Death untouched:
    // driver releases when dying/dead. Fail-open: any
    // exception logs once and the pin stands.
    internal static class SurfaceWalker
    {
        internal const string kTag = "[D3SurfaceWalker]";
        // aistruct_external.h AIT_STALKER / AIT_EVADER1/2.
        internal const int kAiTypeStalker = 1;
        internal const int kAiTypeEvader1 = 2;
        internal const int kAiTypeEvader2 = 3;
        // AIGoal.cpp Evader enabler last-see window.
        internal const float kAwareWindowS = 25f;
        // AImain.cpp MOVE_RELATIVE flee band factor.
        internal const float kFleeBandFactor = 0.7f;
        // AImain.cpp walker same-type repulsion, D3 units.
        internal const float kRepelDistD3 = 30f;

        internal enum Band
        {
            Idle = 0,
            Approach = 1,
            Strafe = 2,
            Flee = 3,
            Wander = 4,
            Home = 5,
        }

        // Pure decisions (offline-verifier driven).
        internal static bool IsSurfaceBound(int? movementType)
        {
            return movementType.HasValue &&
                   movementType.Value == 3; // MC_WALKING
        }

        // Goal band for one frame. circleM <= 0 = D3
        // circle_distance 0 (no strafe/flee bands, the
        // Scrubber case). inCircle carries the
        // AIStatusCircleFrame hysteresis state.
        internal static Band GoalBand(int? aiType, bool aware,
            float distToTarget, float circleM, bool inCircle,
            float roaming, float distFromHome)
        {
            if (aiType.HasValue &&
                aiType.Value == kAiTypeStalker)
                return Band.Wander;
            if (aiType.HasValue &&
                (aiType.Value == kAiTypeEvader1 ||
                 aiType.Value == kAiTypeEvader2))
            {
                if (!aware)
                {
                    // Evader 2 guards its area: crawl home
                    // when displaced and unaware.
                    if (aiType.Value == kAiTypeEvader2 &&
                        distFromHome > 2f)
                        return Band.Home;
                    return Band.Idle;
                }
                if (circleM > 0f &&
                    distToTarget <
                        kFleeBandFactor * circleM)
                    return Band.Flee;
                if (circleM > 0f && inCircle)
                    return Band.Strafe;
                return Band.Approach;
            }
            if (roaming > 0f)
                return Band.Wander;
            return Band.Idle;
        }

        // Walker strafe sign per 2 s axis block
        // (AImain.cpp:4983-4999): +r, -r, -r, +r.
        internal static float StrafeSign(int axis)
        {
            return (axis == 0 || axis == 3) ? 1f : -1f;
        }

        // Level scale / flee / accel truth (slice 6:
        // D3BotSpeed owns derivation from raw fields;
        // walker max_velocity is difficulty-exempt in
        // D3, AImain AIInit, so no difficulty scalar
        // is applied to walker speeds here).
        internal static float? RecoverScale(
            D3Sidecar.RobotAiRecord ai)
        {
            return D3BotSpeed.RecordScale(ai);
        }

        internal static float? FleeSpeedMps(
            D3Sidecar.RobotAiRecord ai)
        {
            float? backoff = D3BotSpeed.BackoffMps(ai);
            return backoff.HasValue
                ? (float?)Math.Abs(backoff.Value) : null;
        }

        internal static float? AccelMps2(
            D3Sidecar.RobotAiRecord ai)
        {
            return D3BotSpeed.AccelMps2(ai);
        }

        // Flee-band speed by type (Dec 29 2026 audit):
        // Evader1 MOVE_RELATIVE is GF_SPEED_ATTACK in
        // every band incl. flee (AIGoal.cpp:1343;
        // move_away's flee scale is dead code,
        // AImain.cpp:1849); Evader2 guard retreat is
        // the normal-speed get-around blend; other
        // walkers keep the D3 flee percent (script
        // GF_SPEED_FLEE wander/fear goals). Pure.
        internal static float FleeBandSpeed(int? aiType,
            float attackSpeed, float normalSpeed,
            float fleeSpeed)
        {
            if (aiType.HasValue &&
                aiType.Value == kAiTypeEvader1)
                return attackSpeed;
            if (aiType.HasValue &&
                aiType.Value == kAiTypeEvader2)
                return normalSpeed;
            return fleeSpeed;
        }

        // Tangent projection (aipath.cpp walker dir):
        // strip the up component, normalize; zero when
        // the goal is straight off the surface.
        internal static Vector3 TangentDir(Vector3 to,
                                           Vector3 up)
        {
            Vector3 t = to - Vector3.Dot(to, up) * up;
            if (t.sqrMagnitude < 0.000001f)
                return Vector3.zero;
            return t.normalized;
        }

        // Walking subtype surface-angle gate
        // (AImain.cpp:1618-1619): 0 Restricted Flat,
        // 1 Restricted Low-angle, 2 Restricted
        // High-angle, 3 Non-restricted. dot is
        // newNormal . currentUp.
        internal static bool SubtypeAllowsAngle(
            int? subtype, float dot)
        {
            if (!subtype.HasValue)
                return true;
            switch (subtype.Value)
            {
                case 0: return dot > 0.9f;
                case 1: return dot > 0.5f;
                case 2: return dot > -0.5f;
                default: return true; // 3 non-restricted
            }
        }

        internal static void Attach(Robot robot,
            D3Sidecar.RobotAiRecord ai, string gname)
        {
            if (robot == null || robot.m_is_guide_bot)
                return;
            SurfaceWalkerMotion motion =
                robot.GetComponent<SurfaceWalkerMotion>();
            if (motion == null)
            {
                motion = robot.gameObject
                    .AddComponent<SurfaceWalkerMotion>();
                motion.Init(robot, gname);
            }
            motion.Configure(ai);
            motion.Enforce();
        }
    }

    internal class SurfaceWalkerMotion : MonoBehaviour
    {
        private static readonly List<SurfaceWalkerMotion>
            s_all = new List<SurfaceWalkerMotion>();
        // Private Robot.m_has_seen_player (EvaderDriver
        // precedent): D3 awareness > AWARE_BARELY proxy.
        private static readonly FieldInfo s_hasSeenField =
            AccessTools.Field(typeof(Robot),
                              "m_has_seen_player");
        private static bool s_loggedNoSeenField;

        private Robot m_robot;
        private string m_gname;
        private Vector3 m_home;
        private Vector3 m_pos;
        private Vector3 m_up;
        private Vector3 m_heading;
        private Vector3 m_vel;
        private float m_standOff = 0.35f;
        private bool m_standOffProbed;

        private int? m_aiType;
        private int? m_subtype;
        private float m_attackSpeed;
        private float m_fleeSpeed;
        private float m_wanderSpeed;
        private float m_accel;
        private float m_circleM;
        private float m_aggression;
        private float m_roaming;
        private float m_lifePreservation;
        private float m_scale;
        // D3 constant turn rate deg/s (slice 4;
        // walker exempt from difficulty scaling).
        // 240 fallback only when the sidecar carries
        // no raw turn rate (older sidecar).
        private float m_turnRateDegPerSec = 240f;
        private float m_hpStart;

        private Vector3 m_targetPos;
        private float m_targetTime = -100f;
        private bool m_hasTarget;
        private Vector3 m_lastSeePos;
        private float m_lastSeeTime = -100f;
        private bool m_everSeen;
        private bool m_inCircle;
        private int m_phaseOffset;
        private Vector3 m_wanderDir;
        private float m_wanderTill;
        private float m_fearTill = -100f;
        private bool m_loggedFail;
        private bool m_loggedCrawl;
        private bool m_loggedEdge;

        internal void Init(Robot robot, string gname)
        {
            m_robot = robot;
            m_gname = gname;
            m_home = robot.transform.position;
            m_pos = m_home;
            m_up = robot.transform.up;
            m_heading = robot.transform.forward;
            m_hpStart = robot.m_hp;
            m_phaseOffset =
                Math.Abs(robot.GetInstanceID()) % 8;
            if (!s_all.Contains(this))
                s_all.Add(this);
            Debug.Log(SurfaceWalker.kTag + " " + gname +
                      " surface-bound at " + m_pos +
                      " up=" + m_up);
        }

        internal void Configure(D3Sidecar.RobotAiRecord ai)
        {
            if (ai == null)
                return;
            m_aiType = ai.AiType;
            m_subtype = ai.MovementSubtype;
            float? combatTruth = D3BotSpeed.CombatMps(ai);
            m_attackSpeed = combatTruth.HasValue
                ? combatTruth.Value : 0f;
            float? approachTruth =
                D3BotSpeed.ApproachMps(ai);
            m_wanderSpeed = approachTruth.HasValue &&
                            approachTruth.Value > 0f
                ? approachTruth.Value : m_attackSpeed;
            float? flee = SurfaceWalker.FleeSpeedMps(ai);
            m_fleeSpeed = SurfaceWalker.FleeBandSpeed(
                m_aiType, m_attackSpeed, m_wanderSpeed,
                flee.HasValue ? flee.Value
                              : m_attackSpeed);
            float? accel = SurfaceWalker.AccelMps2(ai);
            m_accel = accel.HasValue ? accel.Value : 0f;
            float? circleTruth = D3BotSpeed.CircleM(ai);
            m_circleM = circleTruth.HasValue
                ? circleTruth.Value : 0f;
            m_aggression = ai.Aggression.HasValue
                ? ai.Aggression.Value : 0f;
            m_roaming = ai.Roaming.HasValue
                ? ai.Roaming.Value : 0f;
            m_lifePreservation =
                ai.LifePreservation.HasValue
                    ? ai.LifePreservation.Value : 0f;
            float? scale = SurfaceWalker.RecoverScale(ai);
            m_scale = scale.HasValue ? scale.Value : 0f;
            if (ai.MaxTurnRateRaw.HasValue &&
                ai.MaxTurnRateRaw.Value > 0f)
                m_turnRateDegPerSec =
                    D3BotTurn.TurnRateDegPerSec(
                        ai.MaxTurnRateRaw.Value,
                        ai.MovementType, 2);
            Debug.Log(SurfaceWalker.kTag + " " + m_gname +
                " crawl ai_type=" + m_aiType +
                " subtype=" + m_subtype +
                " attack=" + m_attackSpeed +
                " flee=" + m_fleeSpeed +
                " accel=" + m_accel +
                " circle_m=" + m_circleM +
                " roam=" + m_roaming +
                " aggr=" + m_aggression);
        }

        internal void Enforce()
        {
            if (m_robot == null)
                return;
            m_robot.AI_robot_no_move = true;
            m_robot.AI_max_combat_speed = 0f;
            m_robot.AI_approach_max_speed = 0f;
            m_robot.AI_path_move_speed = 0f;
            m_robot.m_dodge_speed = 0f;
            m_robot.AI_legal_BACKOFF = false;
            m_robot.AI_legal_RUNAWAY = false;
            m_robot.AI_legal_CIRCLE = false;
            m_robot.AI_legal_CHARGER = false;
            m_robot.AI_legal_GETBEHIND = false;
            m_robot.AI_legal_ZOOM = false;
            m_robot.AI_legal_CLAW = false;
        }

        internal void SetTargetPos(Vector3 pos)
        {
            m_targetPos = pos;
            m_targetTime = Time.time;
            m_hasTarget = true;
        }

        private bool HasSeen()
        {
            if (s_hasSeenField == null)
            {
                if (!s_loggedNoSeenField)
                {
                    s_loggedNoSeenField = true;
                    Debug.Log(SurfaceWalker.kTag +
                        " m_has_seen_player not found;" +
                        " crawl off (pin stands)");
                }
                return false;
            }
            object v = s_hasSeenField.GetValue(m_robot);
            return v is bool && (bool)v;
        }

        private bool Aware()
        {
            if (m_robot.AI_mode == AIModeType.ASLEEP ||
                m_robot.AI_mode == AIModeType.DYING)
                return false;
            if (!HasSeen())
                return false;
            bool visible = false;
            try { visible = m_robot.TargetVisible(); }
            catch { visible = false; }
            // Last-seen updates only on actual sight, or
            // close range (near-sensor proxy, 12 m named):
            // stock awaken radius is 60 m on the Scrubber
            // carrier, and seeding from wake alone would
            // crawl it through walls toward a player it
            // never perceived (D3 hearing 0). D3 awareness
            // is sight/hearing, not wake radius.
            bool close = m_hasTarget &&
                Time.time - m_targetTime <= 0.5f &&
                Vector3.Distance(m_pos, m_targetPos) <= 12f;
            if ((visible || close) && m_hasTarget)
            {
                m_lastSeePos = m_targetPos;
                m_lastSeeTime = Time.time;
                m_everSeen = true;
            }
            return m_everSeen &&
                   Time.time - m_lastSeeTime <=
                       SurfaceWalker.kAwareWindowS;
        }

        private void LateUpdate()
        {
            try { LateUpdateInner(); }
            catch (Exception ex)
            {
                if (!m_loggedFail)
                {
                    m_loggedFail = true;
                    Debug.Log(SurfaceWalker.kTag + " " +
                        m_gname +
                        " LateUpdate failed (pin stands): " +
                        ex.Message);
                }
                // Fail open to the Dec 15 pin.
                transform.position = m_pos;
            }
        }

        private float m_farAccumDt;
        private float m_nextFarTickAt;

        private void LateUpdateInner()
        {
            if (m_robot == null || m_robot.m_dying ||
                m_robot.m_hp <= 0f)
                return;
            // Dec 28 squeeze2: far walkers (>120 m from
            // player, not seen within the aware window)
            // run the crawl step at 10 Hz with accumulated
            // dt instead of raycasting every frame.
            // Movement speed/heading preserved; step size
            // grows, edge probes still gate each step.
            // Near or aware walkers are untouched.
            {
                float frameDt = Time.deltaTime;
                if (frameDt <= 0f || frameDt > 0.25f)
                    frameDt = 0.016f;
                bool recentlyAware = Time.time -
                    m_lastSeeTime <=
                    SurfaceWalker.kAwareWindowS;
                PlayerShip ship = null;
                try
                {
                    if (GameManager.m_local_player != null)
                        ship = GameManager.m_local_player
                            .c_player_ship;
                }
                catch { ship = null; }
                bool far = ship != null &&
                    Vector3.Distance(m_pos,
                        ship.transform.position) > 120f;
                if (far && !recentlyAware)
                {
                    m_farAccumDt += frameDt;
                    Enforce();
                    transform.position = m_pos;
                    if (Time.time < m_nextFarTickAt)
                        return;
                    m_nextFarTickAt = Time.time + 0.1f +
                        (Math.Abs(GetInstanceID()) % 10)
                        * 0.01f;
                    float accum = m_farAccumDt;
                    m_farAccumDt = 0f;
                    LateUpdateStep(accum);
                    return;
                }
                m_farAccumDt = 0f;
            }
            LateUpdateStep(0f);
        }

        private void LateUpdateStep(float dtOverride)
        {
            // Dec 21: NaN-quarantined walker must not crawl
            // while the guard holds it (visible statue /
            // re-NaN source). Guard owns position till
            // recovery.
            if (ItemNanGuard.IsQuarantined(
                    m_robot.GetInstanceID()))
                return;
            Enforce();
            float dt = dtOverride > 0f
                ? dtOverride : Time.deltaTime;
            if (dt <= 0f)
                dt = 0.016f;
            if (dtOverride <= 0f && dt > 0.25f)
                dt = 0.016f;
            if (!m_standOffProbed)
                ProbeStandOff();

            bool aware = Aware();
            Vector3 toTarget = m_lastSeePos - m_pos;
            float dist = toTarget.magnitude;
            m_inCircle = EvaderDriver.NextInCircle(
                m_inCircle, dist, m_circleM);
            float distHome =
                Vector3.Distance(m_pos, m_home);

            // Fear wander (AImain.cpp AIDoFreud, simplified
            // named): badly hurt + life_preservation > 0
            // flees along the surface for 5 + 10 x lp s.
            if (aware && m_lifePreservation > 0f &&
                m_hpStart > 0f &&
                m_robot.m_hp / m_hpStart <
                    m_lifePreservation &&
                Time.time >= m_fearTill &&
                UnityEngine.Random.value <
                    m_lifePreservation)
                m_fearTill = Time.time + 5f +
                    10f * m_lifePreservation;

            SurfaceWalker.Band band =
                SurfaceWalker.GoalBand(m_aiType, aware,
                    dist, m_circleM, m_inCircle,
                    m_roaming, distHome);
            if (Time.time < m_fearTill)
                band = SurfaceWalker.Band.Flee;

            Vector3 dir = Vector3.zero;
            float speed = 0f;
            switch (band)
            {
                case SurfaceWalker.Band.Approach:
                {
                    Vector3 t = SurfaceWalker.TangentDir(
                        toTarget, m_up);
                    // Arrived at the tangent projection of
                    // the target: scrub, don't orbit.
                    float tangentDist =
                        (toTarget -
                         Vector3.Dot(toTarget, m_up) *
                             m_up).magnitude;
                    if (t != Vector3.zero &&
                        tangentDist > 0.3f)
                    {
                        dir = t;
                        speed = m_attackSpeed;
                    }
                    break;
                }
                case SurfaceWalker.Band.Flee:
                {
                    Vector3 t = SurfaceWalker.TangentDir(
                        -toTarget, m_up);
                    if (t != Vector3.zero)
                    {
                        dir = t;
                        speed = m_fleeSpeed;
                    }
                    break;
                }
                case SurfaceWalker.Band.Strafe:
                {
                    int axis = EvaderDriver.StrafeAxis(
                        Time.time, m_phaseOffset);
                    Vector3 right = Vector3.Cross(
                        m_up, m_heading).normalized;
                    dir = right *
                        SurfaceWalker.StrafeSign(axis);
                    dir = RepelBlend(dir);
                    speed = m_attackSpeed;
                    break;
                }
                case SurfaceWalker.Band.Wander:
                {
                    if (Time.time >= m_wanderTill ||
                        m_wanderDir == Vector3.zero)
                        PickWanderDir();
                    dir = SurfaceWalker.TangentDir(
                        m_wanderDir, m_up);
                    speed = m_aiType.HasValue &&
                            m_aiType.Value ==
                                SurfaceWalker
                                    .kAiTypeStalker
                        ? m_wanderSpeed : m_attackSpeed;
                    break;
                }
                case SurfaceWalker.Band.Home:
                {
                    Vector3 t = SurfaceWalker.TangentDir(
                        m_home - m_pos, m_up);
                    if (t != Vector3.zero &&
                        distHome > 0.3f)
                    {
                        dir = t;
                        speed = m_attackSpeed;
                    }
                    break;
                }
            }

            // Velocity toward goal velocity, accel-capped
            // (AIMoveTowardsDir). No proven accel = direct.
            Vector3 goalVel = dir * speed;
            m_vel = m_accel > 0f
                ? Vector3.MoveTowards(m_vel, goalVel,
                                      m_accel * dt)
                : goalVel;
            m_vel = SurfaceWalker.TangentDir(m_vel, m_up) *
                    m_vel.magnitude;

            if (m_vel.sqrMagnitude > 0.000001f)
            {
                if (!m_loggedCrawl)
                {
                    m_loggedCrawl = true;
                    Debug.Log(SurfaceWalker.kTag + " " +
                        m_gname + " crawling (band=" +
                        band + " speed=" +
                        m_vel.magnitude + ")");
                }
                Step(m_vel * dt, band);
            }

            // Orientation: up = surface normal; heading to
            // velocity (aggression < 0.4 / unaware) or to
            // target (AIDoOrientDefault).
            Vector3 heading = m_heading;
            if (aware && m_aggression >= 0.4f)
            {
                Vector3 t = SurfaceWalker.TangentDir(
                    toTarget, m_up);
                if (t != Vector3.zero)
                    heading = t;
            }
            else if (m_vel.sqrMagnitude > 0.0001f)
            {
                heading = m_vel.normalized;
            }
            heading = SurfaceWalker.TangentDir(heading,
                                               m_up);
            if (heading != Vector3.zero)
                m_heading = heading;
            // Dec 17 2026 L2 flight: 31,571 "Look rotation
            // viewing vector is zero" lines from one frame
            // onward. A zero m_heading (convex-edge Step can
            // set it when dir is parallel to the new normal)
            // makes LookRotation warn every frame and the
            // walker dumb. Never orient on a zero heading:
            // keep the current rotation instead.
            if (m_heading == Vector3.zero)
            {
                transform.position = m_pos;
                return;
            }
            Quaternion targetRot = Quaternion.LookRotation(
                m_heading, m_up);
            transform.position = m_pos;
            transform.rotation = Quaternion.RotateTowards(
                transform.rotation, targetRot,
                m_turnRateDegPerSec * dt);
            Rigidbody rb = m_robot.c_rigidbody;
            if (rb != null)
            {
                rb.velocity = m_vel;
                rb.angularVelocity = Vector3.zero;
            }
        }

        private void PickWanderDir()
        {
            float ang = UnityEngine.Random.value *
                        Mathf.PI * 2f;
            Vector3 right = Vector3.Cross(m_up, m_heading)
                .normalized;
            m_wanderDir = m_heading * Mathf.Cos(ang) +
                          right * Mathf.Sin(ang);
            float interval = m_roaming > 0f
                ? 8f / m_roaming : 6f;
            m_wanderTill = Time.time + interval *
                (0.5f + UnityEngine.Random.value);
        }

        // Same-type repulsion inside 30 D3 units
        // (AImain.cpp:5004-5046), strafe band only.
        private Vector3 RepelBlend(Vector3 dir)
        {
            float repelM = m_scale > 0f
                ? SurfaceWalker.kRepelDistD3 * m_scale
                : 6f;
            Vector3 d = Vector3.zero;
            float closest = float.MaxValue;
            s_all.RemoveAll(m => m == null);
            foreach (SurfaceWalkerMotion other in s_all)
            {
                if (other == this ||
                    other.m_gname != m_gname)
                    continue;
                Vector3 away = m_pos - other.m_pos;
                float dist = away.magnitude;
                if (dist < 0.001f || dist >= repelM)
                    continue;
                closest = Math.Min(closest, dist);
                d += (1f - dist / repelM) *
                     (away / dist);
            }
            if (d == Vector3.zero ||
                closest == float.MaxValue)
                return dir;
            float scale = 1f - closest / repelM;
            Vector3 blended = scale *
                SurfaceWalker.TangentDir(d, m_up) +
                (1f - scale) * dir;
            Vector3 t = SurfaceWalker.TangentDir(
                blended, m_up);
            return t == Vector3.zero ? dir : t;
        }

        private bool IsSelfOrBot(Collider col)
        {
            if (col == null)
                return true;
            if (col.transform.IsChildOf(transform))
                return true;
            if (col.GetComponentInParent<Robot>() != null)
                return true;
            if (col.GetComponentInParent<PlayerShip>() !=
                null)
                return true;
            return false;
        }

        private void ProbeStandOff()
        {
            m_standOffProbed = true;
            RaycastHit[] hits = Physics.RaycastAll(
                m_pos + m_up * 0.05f, -m_up, 2f);
            float best = float.MaxValue;
            foreach (RaycastHit hit in hits)
            {
                if (IsSelfOrBot(hit.collider))
                    continue;
                if (Vector3.Dot(hit.normal, m_up) < 0.5f)
                    continue;
                if (hit.distance < best)
                    best = hit.distance;
            }
            if (best != float.MaxValue)
                m_standOff = Mathf.Clamp(best - 0.05f,
                                         0.1f, 1.2f);
            else
                Debug.Log(SurfaceWalker.kTag + " " +
                    m_gname + " no surface under placed" +
                    " pos; standOff default " +
                    m_standOff);
        }

        // Advance one step staying attached. Probes in
        // order: forward wall (inside corner), down at
        // candidate (slope/ceiling), forward-down
        // (convex edge). No surface = edge stop.
        private void Step(Vector3 step,
                          SurfaceWalker.Band band)
        {
            Vector3 dir = step.normalized;
            float len = step.magnitude;
            Vector3 candidate = m_pos + step;

            // 1. Inside corner: a wall ahead becomes the
            // new surface (floor->wall, wall->ceiling).
            float radius = Math.Max(0.15f,
                                    m_standOff * 0.7f);
            RaycastHit[] fhits = Physics.SphereCastAll(
                m_pos + m_up * m_standOff, radius, dir,
                len + radius);
            RaycastHit fbest = default(RaycastHit);
            bool ffound = false;
            foreach (RaycastHit hit in fhits)
            {
                if (IsSelfOrBot(hit.collider))
                    continue;
                float dot = Vector3.Dot(hit.normal, m_up);
                if (dot > 0.7f)
                    continue; // same surface, not a wall
                if (!ffound ||
                    hit.distance < fbest.distance)
                {
                    fbest = hit;
                    ffound = true;
                }
            }
            if (ffound &&
                fbest.distance <= len + radius * 0.5f)
            {
                float dot = Vector3.Dot(fbest.normal,
                                        m_up);
                if (SurfaceWalker.SubtypeAllowsAngle(
                        m_subtype, dot))
                {
                    m_up = fbest.normal;
                    m_pos = fbest.point +
                            fbest.normal * m_standOff;
                    m_heading = SurfaceWalker.TangentDir(
                        m_heading, m_up);
                    if (m_heading == Vector3.zero)
                        m_heading = SurfaceWalker
                            .TangentDir(dir, m_up);
                    return;
                }
                EdgeStop(band);
                return;
            }

            // 2. Down-probe at candidate.
            if (DownProbe(candidate, m_up, out Vector3 p2,
                          out Vector3 n2))
            {
                m_pos = p2;
                m_up = n2;
                return;
            }

            // 3. Convex edge: surface continues past the
            // lip with a rotated normal.
            foreach (float ahead in
                     new float[] { 0.2f, 0.4f, 0.6f })
            {
                Vector3 probeAt = candidate + dir * ahead;
                if (DownProbe(probeAt, m_up,
                              out Vector3 p3,
                              out Vector3 n3) &&
                    Vector3.Dot(n3, m_up) < 0.7f)
                {
                    m_pos = p3;
                    m_up = n3;
                    m_heading = SurfaceWalker.TangentDir(
                        dir, m_up);
                    return;
                }
            }
            EdgeStop(band);
        }

        private bool DownProbe(Vector3 at, Vector3 up,
            out Vector3 pos, out Vector3 normal)
        {
            pos = m_pos;
            normal = m_up;
            float probeUp = 0.8f;
            RaycastHit[] hits = Physics.RaycastAll(
                at + up * probeUp, -up, probeUp + 1f);
            RaycastHit best = default(RaycastHit);
            bool found = false;
            foreach (RaycastHit hit in hits)
            {
                if (IsSelfOrBot(hit.collider))
                    continue;
                float dot = Vector3.Dot(hit.normal, up);
                if (dot < -0.2f)
                    continue; // underside, not our surface
                if (!SurfaceWalker.SubtypeAllowsAngle(
                        m_subtype, dot))
                    continue;
                if (!found || hit.distance < best.distance)
                {
                    best = hit;
                    found = true;
                }
            }
            if (!found)
                return false;
            normal = best.normal;
            pos = best.point + best.normal * m_standOff;
            return true;
        }

        private void EdgeStop(SurfaceWalker.Band band)
        {
            m_vel = Vector3.zero;
            if (band == SurfaceWalker.Band.Wander)
                m_wanderTill = 0f; // repick heading
            if (!m_loggedEdge)
            {
                m_loggedEdge = true;
                Debug.Log(SurfaceWalker.kTag + " " +
                    m_gname + " edge stop at " + m_pos +
                    " (no surface ahead; scrubbing)");
            }
        }

        private void OnDestroy()
        {
            s_all.Remove(this);
        }
    }

    // Target carrier (EvaderDriver precedent):
    // m_target_pos is private; UpdateTargetInfo postfix
    // carries it. No-op without a walker component.
    [HarmonyPatch(typeof(Robot), "UpdateTargetInfo")]
    internal static class SurfaceWalkerTargetPatch
    {
        private static void Postfix(Robot __instance,
                                    Vector3 ___m_target_pos)
        {
            try
            {
                if (__instance == null)
                    return;
                SurfaceWalkerMotion m = __instance
                    .GetComponent<SurfaceWalkerMotion>();
                if (m != null)
                    m.SetTargetPos(___m_target_pos);
            }
            catch (Exception ex)
            {
                Debug.Log(SurfaceWalker.kTag +
                    " UpdateTargetInfo postfix failed" +
                    " (fail open): " + ex.Message);
            }
        }
    }
}
