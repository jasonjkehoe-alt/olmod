using System;
using System.Collections.Generic;
using System.Reflection;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 homing consumer (Dec 20, 2026, Jason: homing
    // missile misses a stationary Swatter in L2).
    //
    // Root audit: the shot rode the stock HUNTER carrier
    // with sidecar strength 2.0 (named tuning). Stock
    // steering is RotateTowards(cur_strength *
    // FIXED_FT_RATIO) degrees per fixed tick; SP fixed
    // frametime is 1/120 s, so 2.0 = 240 deg/s -- nearly
    // 4x the D3 Homing turn rate (full_rotthrust 11500
    // angle-units/s = 63.2 deg/s, WeaponFire.cpp
    // HomingTurnTowardObj -> AITurnTowardsDir, angle is
    // uint16, 65536 = 360 deg). Turn was not the miss:
    // simulation of the stock path hits a stationary
    // target at every range/angle where lock is held.
    // The miss class is lock acquisition/keeping:
    // stock FindEnemyTarget scores sqrt(max_dist-dist)
    // * dot^6 (a nearer off-axis bot can steal the
    // lock), re-finds every 0.15 s and drops the lock
    // (cur_strength reset to 0, re-ramp at the carrier
    // acquire_speed) whenever CanSeeTarget's ray to the
    // robot ORIGIN first-hits terrain, and aims at the
    // origin. D3 instead: acquire every 0.20 s after a
    // 0.1 s delay, best dot wins, cone = weapon
    // homing_fov, range 500 D3 units = 100 m, LOS to
    // the object centre (dist minus sizes), close
    // range 15 units needs no LOS, lead = 0.1 * target
    // velocity, homing only while thrust lasts
    // (thrust_time), targets = robots / players /
    // buildings with AI (a stationary Swatter turret
    // is a valid D3 lock target). Mega carries
    // PF_HOMING in D3 but our sidecar homing block was
    // null and ApplyShot zeroed it; Smart's main
    // missile has PF_HOMING clear (its spawn homers
    // home) but we gave the main missile strength 2.0.
    // The HUNTER carrier also adds a corkscrew wobble
    // (m_no_target_strength) D3 does not have, scaled
    // by cur_strength.
    //
    // This consumer implements the D3 rules directly
    // for tracked D3 homing shots (player secondaries
    // Homing/Mega/Cyclone + Smart/Cyclone spawn homers,
    // EMD primary) and disables stock homing on them
    // (m_homing_strength = 0, carrier accel/drag/wobble
    // neutralised). Every number comes from the
    // sidecar weapon page (homing_fov, thrust_time,
    // phys mass/drag/full_thrust/rotdrag/
    // full_rotthrust); no D3 constants in code beyond
    // the WeaponFire.cpp source rules above and the
    // 0.2 D3-unit scale the sidecar already uses.
    // Bot homing ("Robot homing", Stinger/superthief
    // L3/L4) is unmapped in the converter recipe table
    // (consumer inactive, stock carrier stands) --
    // named earmark, separate weapon-mapping job.
    //
    // Dec 28 unit3 (Jason go, weapon renders audit):
    // (1) candidate UNION: m_robot_list alone silently
    // missed grafted bots in whole sessions (masterList
    // =0 beside 61-108 active robots, 0 locks Dec 27eve
    // -28); Acquire now unions m_robot_list +
    // m_master_robot_list + cached FindObjectsOfType
    // <Robot> (refresh <=0.5 s), deduped, and every
    // NO-LOCK end logs a reject tally (dead/cloaked/
    // guidebot/range/cone/los/chaff + candidate counts
    // per source + nearest dist/dot) so one flight
    // names the reject class. Turn numbers unchanged
    // (63.2 deg/s Homing is D3; do not mask with turn).
    // (2) enemy-team shots (Cyclone main + Swarm, see
    // D3Cyclone) acquire the PLAYER ship with the same
    // cone/range/LOS rules; chaff pre-empts acquisition
    // only (D3: 25% per chunk in cone, established lock
    // never stolen -- the roll runs in Acquire only).
    internal static class D3Homing
    {
        private const string kTag = "[D3Homing]";
        // WeaponFire.cpp source rules.
        private const float kAcquireDelayS = 0.1f;
        private const float kAcquireIntervalS = 0.20f;
        private const float kLosRecheckS = 0.25f;
        private const float kCloseDistM = 3.0f; // 15 units
        private const float kLeadS = 0.1f;
        private const float kScale = 0.2f;

        internal class Shot
        {
            public Projectile Proj;
            public string Name;
            public float FovDot;
            public float MaxDistM;
            public float ThrustTimeS;
            public float SpeedMps;
            public float TerminalSpeedMps;
            public float SpeedTauS;
            public float TurnDegPerSec;
            public float TurnTauS;
            public float AgeS;
            public float OmegaDegPerSec;
            public float NextAcquireS;
            public float NextLosS;
            public Robot Target;
            public Vector3 TargetCenter;
            public float TargetRadiusM;
            public bool EverLocked;
            public bool NoLockLogged;
            // Dec 28 unit3: enemy-team shot targets the
            // player ship, not robots.
            public bool EnemyTeam;
            public bool TargetIsPlayer;
            // Reject tally (unit3): cumulative over every
            // acquire attempt of this shot.
            public int AcquireAttempts;
            public int CandList;
            public int CandMaster;
            public int CandFind;
            public int CandUnion;
            public int RejDead;
            public int RejCloaked;
            public int RejGuidebot;
            public int RejRange;
            public int RejCone;
            public int RejLos;
            public int RejChaff;
            public float NearestDistM = -1f;
            public float NearestDot = -2f;
            public bool ChaffLogged;
        }

        // Pure (offline-verifier driven): D3 chaff
        // pre-lock chance for n chunks in the acquire
        // cone, 25% each independent.
        internal static float ChaffPreLockChance(int chunks)
        {
            if (chunks <= 0)
                return 0f;
            return 1f - (float)Math.Pow(0.75, chunks);
        }

        // Pure: union size of three candidate sources
        // given their counts and pairwise overlaps is
        // not derivable -- the runtime dedupes by
        // instance id; this is the harness-checkable
        // bound the log must satisfy.
        internal static bool UnionCountSane(int list,
            int master, int find, int union)
        {
            int max = Math.Max(list,
                Math.Max(master, find));
            return union >= max
                && union <= list + master + find;
        }

        private static readonly List<Shot> s_shots =
            new List<Shot>();
        // Cached FindObjectsOfType<Robot> fallback
        // source (unit3), refreshed at most every 0.5 s
        // and only while a player-team shot is acquiring.
        private static Robot[] s_findCache;
        private static float s_findCacheAt = -10f;
        private static readonly Dictionary<string, FieldInfo>
            s_fieldCache = new Dictionary<string, FieldInfo>();

        // D3 angle units: uint16, 65536 = 360 deg.
        // rotdrag == 0: AITurnTowardsDir turns at
        // full_rotthrust angle-units/s directly.
        // rotdrag > 0: bang-bang rotthrust, rotvel
        // terminal = full_rotthrust / rotdrag
        // (physics.cpp PhysicsApplyConstRotForce).
        internal static float TurnDegPerSec(
            float fullRotthrust, float rotdrag)
        {
            if (fullRotthrust <= 0f)
                return 0f;
            float units = rotdrag > 0f
                ? fullRotthrust / rotdrag
                : fullRotthrust;
            return units * 360f / 65536f;
        }

        internal static float TauS(float mass, float drag)
        {
            return drag > 0f && mass > 0f
                ? mass / drag : 0f;
        }

        internal static float TerminalSpeedMps(
            float fullThrust, float drag, float fallbackMps)
        {
            return drag > 0f && fullThrust > 0f
                ? fullThrust / drag * kScale
                : fallbackMps;
        }

        internal static void Clear()
        {
            s_shots.Clear();
            s_findCache = null;
            s_findCacheAt = -10f;
        }

        internal static void Track(Projectile proj, string name,
            float fovDot, float maxDistM, float thrustTimeS,
            float speedMps, float fullRotthrust, float rotdrag,
            float mass, float drag, float fullThrust,
            bool enemyTeam = false)
        {
            if (proj == null)
                return;
            float turn = TurnDegPerSec(fullRotthrust, rotdrag);
            if (turn <= 0f)
                return;
            // Re-track replaces (pool reuse).
            for (int i = s_shots.Count - 1; i >= 0; i--)
                if (s_shots[i].Proj == proj)
                    s_shots.RemoveAt(i);
            var shot = new Shot
            {
                Proj = proj,
                Name = name ?? "homing",
                FovDot = fovDot,
                MaxDistM = maxDistM > 0f ? maxDistM : 100f,
                ThrustTimeS = thrustTimeS,
                SpeedMps = speedMps,
                TerminalSpeedMps = TerminalSpeedMps(
                    fullThrust, drag, speedMps),
                SpeedTauS = TauS(mass, drag),
                TurnDegPerSec = turn,
                TurnTauS = TauS(mass, rotdrag),
                AgeS = 0f,
                OmegaDegPerSec = rotdrag > 0f ? 0f : turn,
                NextAcquireS = kAcquireDelayS,
                EnemyTeam = enemyTeam,
            };
            s_shots.Add(shot);
            SuppressCarrier(proj);
            Debug.Log(kTag + " tracked " + shot.Name +
                " fov_dot=" + shot.FovDot +
                " max_dist=" + shot.MaxDistM +
                " turn_dps=" + turn.ToString("0.0") +
                " speed=" + speedMps +
                " terminal=" +
                shot.TerminalSpeedMps.ToString("0.0") +
                " thrust=" + thrustTimeS +
                " team=" + (enemyTeam ? "enemy" : "player"));
        }

        // Stock carrier behaviours D3 does not have:
        // stock homing, carrier acceleration, rigidbody
        // drag, HUNTER corkscrew wobble.
        internal static void SuppressCarrier(Projectile proj)
        {
            if (proj == null)
                return;
            proj.m_homing_strength = 0f;
            SetPrivateFloat(proj, "m_homing_cur_strength", 0f);
            SetPrivateFloat(proj, "m_no_target_strength", 0f);
            proj.m_acceleration = 0f;
            if (proj.c_rigidbody != null)
            {
                proj.c_rigidbody.drag = 0f;
                proj.c_rigidbody.angularVelocity =
                    Vector3.zero;
            }
        }

        private static void SetPrivateFloat(object obj,
            string name, float value)
        {
            try
            {
                FieldInfo f;
                if (!s_fieldCache.TryGetValue(name, out f))
                {
                    f = obj.GetType().GetField(name,
                        BindingFlags.NonPublic |
                        BindingFlags.Public |
                        BindingFlags.Instance);
                    s_fieldCache[name] = f;
                }
                if (f != null)
                    f.SetValue(obj, value);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SetPrivateFloat " + name +
                    " failed (fail open): " + ex.Message);
            }
        }

        private static bool TargetCenter(Robot robot,
            out Vector3 center, out float radiusM)
        {
            center = robot.transform.position;
            radiusM = 1f;
            Collider[] cols =
                robot.GetComponentsInChildren<Collider>();
            bool any = false;
            Bounds bounds = new Bounds(center, Vector3.zero);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] == null || !cols[i].enabled ||
                    cols[i].isTrigger)
                    continue;
                if (!any)
                {
                    bounds = cols[i].bounds;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(cols[i].bounds);
                }
            }
            if (any)
            {
                center = bounds.center;
                radiusM = Mathf.Max(bounds.extents.x,
                    Mathf.Max(bounds.extents.y,
                        bounds.extents.z));
            }
            return any;
        }

        // D3 LOS: fvi to the object centre; a blocker
        // only counts in front of the target body.
        // Stock CanSeeTarget required the first hit to
        // be a child of the target, so terrain touching
        // the robot origin read as blocked.
        private static bool HasLos(Vector3 from, Robot robot,
            Vector3 center, float radiusM, float distM)
        {
            if (distM - radiusM < kCloseDistM)
                return true;
            Vector3 dir = center - from;
            if (dir.sqrMagnitude < 0.0001f)
                return true;
            dir.Normalize();
            int mask = 1 | (1 << robot.gameObject.layer) |
                0x4000 | 0x4000000 | 0x20000;
            RaycastHit hit;
            if (!Physics.Raycast(from, dir, out hit,
                    distM, mask))
                return true;
            if (hit.collider != null &&
                hit.collider.transform.IsChildOf(
                    robot.transform))
                return true;
            return hit.distance >= distM - radiusM;
        }

        // Candidate union (unit3): stock lists plus a
        // cached scene scan, deduped by instance id.
        // Counts per source land on the shot for the
        // NO-LOCK tally.
        private static List<Robot> Candidates(Shot shot)
        {
            var seen = new HashSet<int>();
            var union = new List<Robot>();
            var list = RobotManager.m_robot_list;
            shot.CandList = list == null ? 0 : list.Count;
            if (list != null)
                foreach (Robot r in list)
                    if (r != null &&
                        seen.Add(r.GetInstanceID()))
                        union.Add(r);
            var master = RobotManager.m_master_robot_list;
            shot.CandMaster =
                master == null ? 0 : master.Count;
            if (master != null)
                foreach (Robot r in master)
                    if (r != null &&
                        seen.Add(r.GetInstanceID()))
                        union.Add(r);
            if (s_findCache == null ||
                Time.time - s_findCacheAt > 0.5f)
            {
                s_findCache =
                    UnityEngine.Object
                        .FindObjectsOfType<Robot>();
                s_findCacheAt = Time.time;
            }
            shot.CandFind =
                s_findCache == null ? 0 : s_findCache.Length;
            if (s_findCache != null)
                foreach (Robot r in s_findCache)
                    if (r != null &&
                        seen.Add(r.GetInstanceID()))
                        union.Add(r);
            shot.CandUnion = union.Count;
            return union;
        }

        private static Robot Acquire(Shot shot, Vector3 pos,
            Vector3 nose, out Vector3 center,
            out float radiusM)
        {
            center = Vector3.zero;
            radiusM = 1f;
            shot.AcquireAttempts++;
            if (shot.EnemyTeam)
                return AcquirePlayer(shot, pos, nose,
                    out center, out radiusM);
            Robot best = null;
            float bestDot = -2f;
            foreach (Robot robot in Candidates(shot))
            {
                if (robot == null || !robot.alive)
                {
                    shot.RejDead++;
                    continue;
                }
                if (robot.m_cloaked_robot)
                {
                    shot.RejCloaked++;
                    continue;
                }
                if (robot.m_is_guide_bot)
                {
                    shot.RejGuidebot++;
                    continue;
                }
                Vector3 c;
                float r;
                TargetCenter(robot, out c, out r);
                Vector3 to = c - pos;
                float dist = to.magnitude;
                if (dist < 0.01f)
                {
                    shot.RejRange++;
                    continue;
                }
                float dot = Vector3.Dot(nose, to / dist);
                if (shot.NearestDistM < 0f ||
                    dist < shot.NearestDistM)
                {
                    shot.NearestDistM = dist;
                    shot.NearestDot = dot;
                }
                if (dist - r >= shot.MaxDistM)
                {
                    shot.RejRange++;
                    continue;
                }
                if (dot <= shot.FovDot)
                {
                    shot.RejCone++;
                    continue;
                }
                if (!HasLos(pos, robot, c, r, dist))
                {
                    shot.RejLos++;
                    continue;
                }
                if (dot <= bestDot)
                    continue;
                best = robot;
                bestDot = dot;
                center = c;
                radiusM = r;
            }
            return best;
        }

        // Enemy-team acquire (unit3 Cyclone/Swarm): the
        // player ship under the same cone/range/LOS
        // rules, chaff pre-lock roll first (D3: chaff
        // pre-empts acquisition, never steals a lock --
        // this runs only while unlocked).
        private static Robot AcquirePlayer(Shot shot,
            Vector3 pos, Vector3 nose, out Vector3 center,
            out float radiusM)
        {
            center = Vector3.zero;
            radiusM = 1f;
            shot.CandList = shot.CandMaster =
                shot.CandFind = 0;
            shot.CandUnion = 1;
            Player player = GameManager.m_local_player;
            PlayerShip ship = player == null
                ? null : player.c_player_ship;
            if (ship == null || ship.m_dying)
            {
                shot.RejDead++;
                return null;
            }
            center = ship.transform.position;
            Vector3 to = center - pos;
            float dist = to.magnitude;
            if (dist < 0.01f)
            {
                shot.RejRange++;
                return null;
            }
            float dot = Vector3.Dot(nose, to / dist);
            shot.NearestDistM = dist;
            shot.NearestDot = dot;
            if (dist - radiusM >= shot.MaxDistM)
            {
                shot.RejRange++;
                return null;
            }
            if (dot <= shot.FovDot)
            {
                shot.RejCone++;
                return null;
            }
            // Chaff pre-lock: chunks inside the acquire
            // cone each pre-empt at 25% (D3 AIGame).
            int chunksInCone = 0;
            foreach (Vector3 chunk in
                     D3Countermeasures
                         .ChaffChunkPositions())
            {
                Vector3 tc = chunk - pos;
                float cd = tc.magnitude;
                if (cd > 0.01f && cd - 1f < shot.MaxDistM &&
                    Vector3.Dot(nose, tc / cd) >
                        shot.FovDot)
                    chunksInCone++;
            }
            if (chunksInCone > 0 &&
                UnityEngine.Random.value <
                    ChaffPreLockChance(chunksInCone))
            {
                shot.RejChaff++;
                if (!shot.ChaffLogged)
                {
                    shot.ChaffLogged = true;
                    Debug.Log(kTag + " " + shot.Name +
                        " chaff pre-lock chunks=" +
                        chunksInCone + " chance=" +
                        ChaffPreLockChance(chunksInCone)
                            .ToString("0.00") +
                        " dist=" + dist.ToString("0.0"));
                }
                return null;
            }
            if (!HasLosPoint(pos, center, radiusM, dist,
                    ship.gameObject))
            {
                shot.RejLos++;
                return null;
            }
            shot.TargetIsPlayer = true;
            return null; // lock carried by TargetIsPlayer
        }

        // LOS to a point target (player ship): blocker
        // counts only in front of the target body,
        // same margin rule as robot HasLos.
        private static bool HasLosPoint(Vector3 from,
            Vector3 center, float radiusM, float distM,
            GameObject targetGo)
        {
            if (distM - radiusM < kCloseDistM)
                return true;
            Vector3 dir = center - from;
            if (dir.sqrMagnitude < 0.0001f)
                return true;
            dir.Normalize();
            int mask = 1 | 0x4000 | 0x4000000 | 0x20000;
            if (targetGo != null)
                mask |= 1 << targetGo.layer;
            RaycastHit hit;
            if (!Physics.Raycast(from, dir, out hit,
                    distM, mask))
                return true;
            if (hit.collider != null && targetGo != null &&
                hit.collider.transform.IsChildOf(
                    targetGo.transform))
                return true;
            return hit.distance >= distM - radiusM;
        }

        private static string RejectTally(Shot shot)
        {
            return "attempts=" + shot.AcquireAttempts +
                " cand=list:" + shot.CandList +
                "/master:" + shot.CandMaster +
                "/find:" + shot.CandFind +
                "/union:" + shot.CandUnion +
                " rej=dead:" + shot.RejDead +
                ",cloaked:" + shot.RejCloaked +
                ",guidebot:" + shot.RejGuidebot +
                ",range:" + shot.RejRange +
                ",cone:" + shot.RejCone +
                ",los:" + shot.RejLos +
                ",chaff:" + shot.RejChaff +
                " nearest=" +
                (shot.NearestDistM < 0f
                    ? "none"
                    : shot.NearestDistM.ToString("0.0") +
                      "m dot=" +
                      shot.NearestDot.ToString("0.00"));
        }

        internal static void Tick(float dt)
        {
            if (s_shots.Count == 0 || dt <= 0f)
                return;
            for (int i = s_shots.Count - 1; i >= 0; i--)
            {
                Shot shot = s_shots[i];
                Projectile proj = shot.Proj;
                if (proj == null || !proj.m_alive ||
                    proj.c_rigidbody == null)
                {
                    if (!shot.EverLocked && !shot.NoLockLogged)
                        Debug.Log(kTag + " " + shot.Name +
                            " ended with NO LOCK age=" +
                            shot.AgeS.ToString("0.00") +
                            " " + RejectTally(shot));
                    s_shots.RemoveAt(i);
                    continue;
                }
                shot.AgeS += dt;
                SuppressCarrier(proj);
                Vector3 vel = proj.c_rigidbody.velocity;
                float speed = vel.magnitude;
                if (speed < 0.01f)
                    continue;
                Vector3 nose = vel / speed;

                bool thrusting = shot.ThrustTimeS <= 0f ||
                    shot.AgeS < shot.ThrustTimeS;
                if (thrusting && shot.SpeedTauS > 0f &&
                    shot.TerminalSpeedMps > 0f)
                {
                    float k = 1f - Mathf.Exp(
                        -dt / shot.SpeedTauS);
                    shot.SpeedMps +=
                        (shot.TerminalSpeedMps -
                            shot.SpeedMps) * k;
                }
                if (shot.TurnTauS > 0f)
                {
                    float k = 1f - Mathf.Exp(
                        -dt / shot.TurnTauS);
                    shot.OmegaDegPerSec +=
                        (shot.TurnDegPerSec -
                            shot.OmegaDegPerSec) * k;
                }
                else
                {
                    shot.OmegaDegPerSec = shot.TurnDegPerSec;
                }

                if (thrusting && shot.AgeS >= kAcquireDelayS)
                {
                    Vector3 pos = proj.transform.position;
                    if (shot.TargetIsPlayer)
                    {
                        Player pl = GameManager
                            .m_local_player;
                        PlayerShip ship = pl == null
                            ? null : pl.c_player_ship;
                        bool keepP = ship != null &&
                            !ship.m_dying;
                        Vector3 cP = keepP
                            ? ship.transform.position
                            : Vector3.zero;
                        float distP = keepP
                            ? (cP - pos).magnitude : 0f;
                        float dotP = keepP && distP > 0.01f
                            ? Vector3.Dot(nose,
                                (cP - pos) / distP)
                            : -1f;
                        keepP = keepP &&
                            dotP > shot.FovDot &&
                            distP - shot.TargetRadiusM <
                                shot.MaxDistM;
                        if (keepP &&
                            shot.AgeS >= shot.NextLosS)
                        {
                            shot.NextLosS =
                                shot.AgeS + kLosRecheckS;
                            keepP = HasLosPoint(pos, cP,
                                shot.TargetRadiusM, distP,
                                ship.gameObject);
                        }
                        if (keepP)
                        {
                            shot.TargetCenter = cP;
                        }
                        else
                        {
                            Debug.Log(kTag + " " +
                                shot.Name +
                                " lock dropped target=player" +
                                " dist=" +
                                distP.ToString("0.0") +
                                " dot=" +
                                dotP.ToString("0.00"));
                            shot.TargetIsPlayer = false;
                            shot.NextAcquireS = shot.AgeS +
                                kAcquireIntervalS;
                        }
                    }
                    if (shot.Target != null)
                    {
                        Robot robot = shot.Target;
                        Vector3 c;
                        float r;
                        TargetCenter(robot, out c, out r);
                        shot.TargetCenter = c;
                        shot.TargetRadiusM = r;
                        Vector3 to = c - pos;
                        float dist = to.magnitude;
                        float dot = dist > 0.01f
                            ? Vector3.Dot(nose, to / dist)
                            : -1f;
                        bool keep = robot.alive &&
                            !robot.m_cloaked_robot &&
                            dot > shot.FovDot &&
                            dist - r < shot.MaxDistM;
                        if (keep && shot.AgeS >= shot.NextLosS)
                        {
                            shot.NextLosS =
                                shot.AgeS + kLosRecheckS;
                            keep = HasLos(pos, robot, c, r,
                                dist);
                        }
                        if (!keep)
                        {
                            Debug.Log(kTag + " " + shot.Name +
                                " lock dropped target=" +
                                robot.gameObject.name +
                                " dist=" +
                                dist.ToString("0.0") +
                                " dot=" + dot.ToString("0.00"));
                            shot.Target = null;
                            shot.NextAcquireS = shot.AgeS +
                                kAcquireIntervalS;
                        }
                    }
                    if (shot.Target == null &&
                        !shot.TargetIsPlayer &&
                        shot.AgeS >= shot.NextAcquireS)
                    {
                        shot.NextAcquireS = shot.AgeS +
                            kAcquireIntervalS;
                        Vector3 c;
                        float r;
                        Robot robot = Acquire(shot, pos, nose,
                            out c, out r);
                        if (robot != null ||
                            shot.TargetIsPlayer)
                        {
                            shot.Target = robot;
                            shot.TargetCenter = c;
                            shot.TargetRadiusM = r;
                            shot.EverLocked = true;
                            shot.NextLosS = shot.AgeS +
                                kLosRecheckS;
                            float dist =
                                (c - pos).magnitude;
                            Debug.Log(kTag + " " + shot.Name +
                                " LOCK target=" +
                                (robot != null
                                    ? robot.gameObject.name
                                    : "player") +
                                " dist=" +
                                dist.ToString("0.0") +
                                " age=" +
                                shot.AgeS.ToString("0.00") +
                                " cand=union:" +
                                shot.CandUnion);
                        }
                    }
                }
                else if (!thrusting &&
                    (shot.Target != null ||
                     shot.TargetIsPlayer))
                {
                    shot.Target = null;
                    shot.TargetIsPlayer = false;
                }

                Vector3 dir = nose;
                if (shot.Target != null ||
                    shot.TargetIsPlayer)
                {
                    Vector3 targetVel = Vector3.zero;
                    if (shot.Target != null &&
                        shot.Target.c_rigidbody != null)
                        targetVel =
                            shot.Target.c_rigidbody.velocity;
                    else if (shot.TargetIsPlayer)
                    {
                        Player pl2 = GameManager
                            .m_local_player;
                        PlayerShip ship2 = pl2 == null
                            ? null : pl2.c_player_ship;
                        if (ship2 != null &&
                            ship2.c_rigidbody != null)
                            targetVel =
                                ship2.c_rigidbody.velocity;
                        if (ship2 != null)
                            shot.TargetCenter =
                                ship2.transform.position;
                    }
                    Vector3 aim = shot.TargetCenter +
                        targetVel * kLeadS -
                        proj.transform.position;
                    if (aim.sqrMagnitude > 0.0001f)
                    {
                        Vector3 want = aim.normalized;
                        float maxRad = shot.OmegaDegPerSec *
                            Mathf.Deg2Rad * dt;
                        dir = Vector3.RotateTowards(nose, want,
                            maxRad, 0f);
                    }
                }
                float outSpeed = shot.SpeedMps > 0f
                    ? shot.SpeedMps : speed;
                proj.c_rigidbody.velocity = dir * outSpeed;
                if (dir.sqrMagnitude > 0.0001f)
                    proj.transform.rotation =
                        Quaternion.LookRotation(dir);
            }
        }
    }
}
