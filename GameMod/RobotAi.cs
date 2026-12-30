using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Robot AI consumer (Wave 3 Slice 1, Dec 14 2026):
    // per-instance D3 AI-chunk parameters from the sidecar
    // robots[].ai.overload section (converter ai_record in
    // converters/d3_bot_weapons.py). General mechanism: any
    // D3 robot gname present in any level, identity by the
    // same typed-nearest instance latch as RobotHp (never
    // enemy_type alone -- DRONEA is shared by 19 D3 bots),
    // matcen prods by sidecar matcens[] prod names.
    //
    // Applied (null field = stock value stands, fail-open
    // per field; absent ai / older sidecar = stock brain
    // whole):
    //   AI_fov              floor only: max(current, D3 deg).
    //                       The settled wake triple (FOV 360
    //                       + near sensor + aim 12) is never
    //                       narrowed by this slice.
    //   AI_max_combat_speed / AI_approach_max_speed /
    //   AI_path_move_speed  D3 max_vel x SCALE (x attack %
    //                       for combat), UNcapped since
    //                       slice 6 (D3BotSpeed recomputes
    //                       truth from raw fields; the
    //                       sidecar derived values cap
    //                       at 12), difficulty-netted
    //                       (Track A,
    //                       Dec 16 2026): field = raw x
    //                       Diff_ai_speed / stock dl_*
    //                       scale, so the NET speed stock
    //                       movement applies is exactly
    //                       D3 (D3Difficulty). Before this,
    //                       stock dl_combat Trainee 0.6
    //                       stacked alone under D3 speeds.
    //   m_dodge_speed       0 when D3 dodge_percent is 0
    //                       (never-dodge proven), else
    //                       dodge_vel% x max_vel x SCALE
    //                       netted the same way (stock
    //                       dodge impulse x dl_dodge).
    //   AI_legal_BACKOFF / AI_legal_RUNAWAY
    //                       false when life_preservation 0
    //                       (never-flee proven), else true.
    //   AI_backoff_speed    -flee_vel% x max_vel x SCALE
    //                       x Diff_ai_speed (stock backoff
    //                       has no dl scale of its own).
    //   AI_max_backoff_dist circle_distance x SCALE x
    //                       Diff_ai_circle_dist.
    //   AI_target_lead_scale / AI_target_lead_insane
    //                       lead_accuracy scaled input
    //                       (Dec 26 2026 slice 3):
    //                       2 x lead / dl_aim_overall,
    //                       0 at Trainee, so the
    //                       delivered lead angle is
    //                       D3 (D3Difficulty).
    //   m_firing_spread     D3 half-cone degrees from
    //                       the raw fire_spread fraction
    //                       + difficulty floor (slice
    //                       3; was fraction-as-radians,
    //                       no floor).
    //   AI_awaken_dist      stock x hearing (relative).
    //   AI_pathfind_to_approach_dist
    //                       stock x (0.5 + aggression).
    // Relative fields are computed from a per-instance
    // baseline captured before first apply, so re-apply
    // (ReadPresetData + Start + Reveal) never compounds.
    // GuideBot is excluded (never in robots[]; gate anyway).
    // Super/variant robots whose D3 record matched ARE
    // driven (superthief's generic is its own D3 identity;
    // RobotHp precedent) -- unmatched stock bots keep the
    // stock brain. Turn rate IS applied (Dec 26 2026
    // slice 4): raw max_turn_rate angle-units/s feeds
    // D3BotTurn's constant-rate consumer (turret 0
    // keeps stock root aim, named earmark there).
    // Carried raw in the sidecar, named
    // unapplied: dodge
    // probability (no stock field), melee damage/latency
    // (no stock field), frustration/roaming/curiousity/
    // vision/fight_*/biased flight/avoid-friends.
    // Movement class IS applied (Dec 15 2026): raw
    // movement_type 3 (MC_WALKING) routes to the
    // SurfaceWalker driver -- tangent surface crawl
    // (Dec 16 2026: Evader move-relative toward the
    // last-seen player position at attack speed, idle
    // scrub in place) instead of stock free flight.
    // Awareness range IS applied for ALL D3 bots
    // (Dec 29 2026, Jason L6 flight: wall Pests detect
    // too late, huge chamber any spider should turn/fire
    // on entry; Old Scratch barely comes at him). The
    // Dec 16 turret-only stage left mobile bots on stock
    // awaken 60/63 m + fire 20/25 m (log-proven Pest
    // awaken=60 fire=25 STILL declined-fire LOS-clear at
    // 2.9-25 m; old scratch awaken=63 fire=20) against D3
    // sight 500u=100 m / track 800u=160 m at SCALE 0.20.
    // Now every latched bot: AI_awaken_dist = sight x
    // Diff_ai_vis_dist (80 Trainee .. 120 Insane),
    // AI_fire_dist = min(track x vis, weapon range) when
    // the record carries a weapon range (Pest 121 m);
    // melee/no-weapon records (old scratch) keep stock
    // fire dist -- awaken is their delivered range.
    // Player fire raises LOS bots inside track range to
    // the track awaken tier for ~25 s (4 Hz scan, memory
    // budget rotating cursor). Wake heal radius is
    // AI_awaken_dist, so it extends with this.
    // Hearing no longer scales awaken (converter emits
    // awaken_scale null; the guard below also refuses a
    // zero scale from an older sidecar).
    // Goal logic IS applied for Evader 1 (Dec 15 2026,
    // option D): raw ai_type 2 routes to EvaderDriver
    // (move-relative + get-around at 0.55 x circle,
    // D3 dodge-probability roll); walkers excluded so
    // SurfaceWalker always owns them.
    // Dec 26 2026 bot-AI movement: ranged AIS flyers
    // (ai_type 5) route to the same Evader-style goal
    // as a named earmark (D3 AIT_AIS has no type goals;
    // per-type Dallas/AIGame script classes own them
    // and are unbuilt -- see EvaderDriver header).
    // Dec 26 2026 engine-fix slice 2: Melee1 /
    // Evader2 guard / Stalker wander / small-AIS
    // script classes route to the same driver by
    // data signature (EvaderDriver header); turrets
    // and walkers unchanged, objective SuppressGoal
    // preserved for every kind.
    // Turret class (ai_type 4 / movement 0) is locked
    // AI_robot_no_move here by data, closing the
    // Lance/cons monitr droid gap (no .sp prefab lock).
    // AllRobots* below is the one placed+matcen robot
    // enumeration: RobotManager.m_master_robot_list
    // holds only the matcen/objective population in SP
    // (Dec 17 D3BotProbe, Dec 26 wake-heal census), so
    // any consumer that must see placed bots uses it.
    internal static class RobotAi
    {
        private const string kTag = "[D3RobotAi]";
        private const float kMatchTolerance = 6f;

        private static readonly Dictionary<int,
            D3Sidecar.RobotAiRecord> s_latched =
            new Dictionary<int, D3Sidecar.RobotAiRecord>();
        private static readonly Dictionary<int, float[]>
            s_baseline = new Dictionary<int, float[]>();
        private static string s_latchedLevelTag;
        // Alert range state (Dec 16 2026 turrets; Dec 29
        // all bots): latched bots by instance id, alert
        // expiry per robot, last player-fire time/pos.
        private static readonly Dictionary<int, Robot>
            s_alertBots = new Dictionary<int, Robot>();
        private static int s_alertCursor;
        private static readonly Dictionary<int, float>
            s_alertUntil = new Dictionary<int, float>();
        private static float s_lastPlayerFireAt = -100f;
        private static Vector3 s_lastPlayerFirePos;
        private static GameObject s_driver;
        internal const float kAlertDecayS = 25f;
        internal const float kAlertScanHz = 4f;
        // Stock LOS mask (Robot.VisibilityRaycast): Level,
        // Door, Lava. The cage chunk is re-layered off Level
        // by CageCollision, so this raycast sees through it.
        private const int kLosMask = 67256320;

        // Pure decision (offline-verifier driven): turret
        // class is D3 data, never a gname literal.
        internal static bool IsTurretClass(int? aiType,
            int? movementType)
        {
            return (aiType.HasValue && aiType.Value == 4) ||
                   (movementType.HasValue &&
                    movementType.Value == 0);
        }

        // Placed+matcen robot enumeration (Dec 26 2026).
        // m_master_robot_list is matcen/objective-only in
        // SP; placed bots are invisible to it. Cached
        // active set for per-frame consumers (membership
        // refresh 0.5 s; positions read live off the
        // Robot objects; destroyed entries read as Unity
        // null and every consumer null-checks first).
        private static Robot[] s_allRobotsCache;
        private static float s_allRobotsCacheAt = -100f;
        internal const float kAllRobotsCacheS = 0.5f;
        internal static Robot[] AllRobotsCached()
        {
            if (s_allRobotsCache == null ||
                Time.time - s_allRobotsCacheAt >=
                    kAllRobotsCacheS)
            {
                s_allRobotsCache = UnityEngine.Object
                    .FindObjectsOfType<Robot>();
                s_allRobotsCacheAt = Time.time;
            }
            return s_allRobotsCache ??
                   new Robot[0];
        }

        // Including stock-deactivated (irrelevant-segment)
        // placed bots, scene-filtered so prefabs/assets
        // never enter (HealGhostedRobots precedent).
        // Fresh scan: callers throttle (wake heal 0.5 s,
        // orphan scan, save-load restore once).
        internal static List<Robot>
            AllRobotsIncludingInactive()
        {
            var outList = new List<Robot>();
            foreach (Robot robot in Resources
                         .FindObjectsOfTypeAll<Robot>())
            {
                if (robot == null ||
                    robot.gameObject == null ||
                    robot.gameObject.scene.name == null)
                    continue;
                outList.Add(robot);
            }
            return outList;
        }

        // Pure decisions (offline-verifier driven).
        internal static float FovFloor(float current, float d3Deg)
        {
            return Math.Max(current, d3Deg);
        }

        internal static float ScaledDist(float baseline,
            float scale)
        {
            return baseline * scale;
        }

        // Dec 21 2026 L2 flight: 3 of 16 Tubbs latched
        // awaken=0 from stock .sp entity data (peers 63,
        // most bots 60) -- a bot that can never wake is a
        // stuck bot. Universal floor at the stock default
        // awaken distance; never lowers a real value.
        internal const float kAwakenFloorM = 60f;
        internal static float AwakenFloor(float current)
        {
            return current > 0.01f ? current
                : kAwakenFloorM;
        }


        // Latched D3 AI record for a robot (SuperThief
        // mode driver reads circle/combat/accel from the
        // same sidecar record RobotAi applied).
        internal static bool TryGetAi(Robot robot,
            out D3Sidecar.RobotAiRecord ai)
        {
            ai = null;
            return robot != null && s_latched.TryGetValue(
                robot.GetInstanceID(), out ai);
        }

        private static D3Sidecar.RobotRecord RecordForGname(
            D3Sidecar.SidecarData data, string gname)
        {
            foreach (D3Sidecar.RobotRecord rec in data.Robots)
                if (rec.Gname == gname)
                    return rec;
            return null;
        }

        private static void Apply(Robot robot,
            D3Sidecar.RobotAiRecord ai, string gname, string via)
        {
            int id = robot.GetInstanceID();
            float[] baseline;
            if (!s_baseline.TryGetValue(id, out baseline))
            {
                baseline = new float[] {
                    robot.AI_awaken_dist,
                    robot.AI_pathfind_to_approach_dist,
                };
                s_baseline[id] = baseline;
            }
            if (ai.FovDeg.HasValue)
                robot.AI_fov = FovFloor(robot.AI_fov,
                                        ai.FovDeg.Value);
            int difficulty =
                D3Difficulty.CurrentDifficulty();
            // Slice 6: D3 truth speeds/circle from raw
            // fields (D3BotSpeed), not the converter's
            // capped/clamped derived values. Difficulty
            // netting unchanged, so net delivered speed
            // is D3 at every tier, boss 45 m/s included.
            // Dec 30 Wave C speed diversity: same
            // instance, same factor every latch.
            Vector3 divPos = robot.transform.position;
            float divF = D3BotSpeed.DiversityFactor(
                gname, divPos.x, divPos.y, divPos.z);
            float? combatMps = D3BotSpeed.Diversify(
                D3BotSpeed.CombatMps(ai), divF);
            if (combatMps.HasValue)
                robot.AI_max_combat_speed =
                    D3Difficulty.CombatFieldSpeed(
                        combatMps.Value, difficulty);
            float? approachMps = D3BotSpeed.Diversify(
                D3BotSpeed.ApproachMps(ai), divF);
            if (approachMps.HasValue)
                robot.AI_approach_max_speed =
                    D3Difficulty.ApproachFieldSpeed(
                        approachMps.Value, difficulty,
                        robot.m_is_melee);
            float? pathMps = D3BotSpeed.Diversify(
                D3BotSpeed.PathMps(ai), divF);
            if (pathMps.HasValue)
                robot.AI_path_move_speed =
                    D3Difficulty.PathFieldSpeed(
                        pathMps.Value, difficulty);
            float? dodgeMps = D3BotSpeed.Diversify(
                D3BotSpeed.DodgeMps(ai), divF);
            if (dodgeMps.HasValue)
                robot.m_dodge_speed =
                    D3Difficulty.DodgeFieldSpeed(
                        dodgeMps.Value, difficulty);
            float? backoffMps = D3BotSpeed.Diversify(
                D3BotSpeed.BackoffMps(ai), divF);
            if (backoffMps.HasValue)
                robot.AI_backoff_speed =
                    D3Difficulty.BackoffFieldSpeed(
                        backoffMps.Value, difficulty);
            float? circleM = D3BotSpeed.CircleM(ai);
            if (circleM.HasValue)
                robot.AI_max_backoff_dist =
                    D3Difficulty.CircleDist(
                        circleM.Value, difficulty);
            if (ai.LegalBackoff.HasValue)
                robot.AI_legal_BACKOFF = ai.LegalBackoff.Value;
            if (ai.LegalRunaway.HasValue)
                robot.AI_legal_RUNAWAY = ai.LegalRunaway.Value;
            // Slice 3 accuracy: scale the inputs so the
            // delivered cone/lead are D3 at this tier
            // (identity difficulty, no shift). Rebel
            // team exempts the spread floor (D3) and
            // would lead at Trainee, but stock
            // dl_aim_overall 0 makes that undeliverable
            // by input scaling (Seeker, named earmark).
            bool rebel = D3Difficulty.IsRebelTeam(
                ai.AiFlags);
            float appliedLeadField =
                robot.AI_target_lead_scale;
            if (ai.LeadScale.HasValue)
            {
                float leadField =
                    D3Difficulty.LeadFieldScale(
                        ai.LeadScale.Value, rebel,
                        difficulty);
                robot.AI_target_lead_scale = leadField;
                robot.AI_target_lead_insane = leadField;
                appliedLeadField = leadField;
            }
            robot.AI_fire_angle =
                D3Difficulty.FireAngleDeg(
                    appliedLeadField);
            float? spreadFrac = ai.FireSpreadRaw;
            if (!spreadFrac.HasValue &&
                ai.FiringSpreadDeg.HasValue)
            {
                // Older sidecar: invert the derived
                // fraction-as-radians degrees (exact
                // below the converter 15 deg cap).
                spreadFrac = ai.FiringSpreadDeg.Value *
                    (float)(Math.PI / 180.0);
            }
            if (spreadFrac.HasValue)
                robot.m_firing_spread =
                    D3Difficulty.FiringSpreadHalfConeDeg(
                        spreadFrac.Value, rebel,
                        difficulty);
            // Surface walkers: hearing 0 (Scrubber) must not
            // zero the wake radius -- D3 hearing is one
            // awareness input, not the whole wake distance,
            // and a pinned scrubber that never wakes never
            // scrubs. Stock awaken stands for walkers.
            bool turret = IsTurretClass(ai.AiType,
                                        ai.MovementType);
            if (turret)
            {
                // Dec 26 2026: data-driven stationary
                // lock. The .sp prefab lock covers 6 of
                // 8 turret types; Lance (HULKA donor)
                // and cons monitr droid (DRONEA donor)
                // had no lock and null derived speeds,
                // so only stock carrier behaviour stood
                // between them and flight. D3 data says
                // ai_type 4 / movement 0 / max_vel 0:
                // pin it here for every turret type.
                robot.AI_robot_no_move = true;
                robot.AI_max_combat_speed = 0f;
                robot.AI_approach_max_speed = 0f;
                robot.AI_path_move_speed = 0f;
                robot.m_dodge_speed = 0f;
            }
            if (ai.SightM.HasValue &&
                ai.TrackM.HasValue)
            {
                bool alerted;
                float until;
                alerted = s_alertUntil.TryGetValue(id,
                    out until) && Time.time < until;
                // Persistant (999, D3AiFlags) never
                // lowered by a re-apply.
                if (robot.AI_awaken_dist < 999f)
                    robot.AI_awaken_dist =
                        D3Difficulty.AwakenDist(
                            ai.SightM.Value,
                            ai.TrackM.Value, alerted,
                            difficulty);
                if (ai.WeaponRangeM.HasValue &&
                    ai.WeaponRangeM.Value > 0f)
                    robot.AI_fire_dist =
                        D3Difficulty.FireDist(
                            ai.TrackM.Value,
                            ai.WeaponRangeM, difficulty);
                s_alertBots[id] = robot;
                EnsureDriver();
            }
            else if (ai.AwakenScale.HasValue &&
                ai.AwakenScale.Value > 0f &&
                !SurfaceWalker.IsSurfaceBound(ai.MovementType))
                robot.AI_awaken_dist = ScaledDist(baseline[0],
                                                  ai.AwakenScale.Value);
            robot.AI_awaken_dist =
                AwakenFloor(robot.AI_awaken_dist);
            if (ai.PathfindScale.HasValue)
                robot.AI_pathfind_to_approach_dist =
                    ScaledDist(baseline[1],
                               ai.PathfindScale.Value);
            if (SurfaceWalker.IsSurfaceBound(ai.MovementType))
                SurfaceWalker.Attach(robot, ai, gname);
            else
                EvaderDriver.Attach(robot, ai, gname);
            s_latched[id] = ai;
            // Slice 6 radius consumer: D3 generic size
            // -> hitbox sphere (D3BotRadius). Reveal
            // re-apply passes gname "latched", which the
            // consumer ignores; its ticker holds size.
            D3BotRadius.OnLatched(robot, gname, ai);
            Debug.Log(kTag + " " + gname + " via " + via +
                      " type=" + robot.robot_type +
                      " fov=" + robot.AI_fov +
                      " combat=" + robot.AI_max_combat_speed +
                      " dodge=" + robot.m_dodge_speed +
                      " lead=" + robot.AI_target_lead_scale +
                      " turn=" + (ai.MaxTurnRateRaw.HasValue
                          ? D3BotTurn.TurnRateDegPerSec(
                                ai.MaxTurnRateRaw.Value,
                                ai.MovementType,
                                difficulty).ToString("0.0")
                          : "null") +
                      " fireang=" + robot.AI_fire_angle +
                      " spread=" + robot.m_firing_spread +
                      " awaken=" + robot.AI_awaken_dist +
                      " fire=" + robot.AI_fire_dist +
                      " turret=" + turret +
                      " diff=" + difficulty);
        }

        private static D3Sidecar.RobotRecord MatchRobot(
            D3Sidecar.SidecarData data, Robot robot,
            HashSet<string> claimed, out string claimKey)
        {
            claimKey = null;
            if (robot.m_is_guide_bot)
                return null;
            Vector3 pos = robot.transform.position;
            D3Sidecar.RobotRecord best = null;
            string bestKey = null;
            float bestDist = float.MaxValue;
            foreach (D3Sidecar.RobotRecord rec in data.Robots)
            {
                if (rec.Ai == null)
                    continue;
                if (rec.EnemyType != null &&
                    robot.robot_type.ToString() != rec.EnemyType)
                    continue;
                for (int i = 0; i < rec.Instances.Count; i++)
                {
                    string key = rec.Gname + "#" + i;
                    if (claimed != null && claimed.Contains(key))
                        continue;
                    float d = Vector3.Distance(
                        pos, rec.Instances[i].Pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = rec;
                        bestKey = key;
                    }
                }
            }
            if (best == null || bestDist > kMatchTolerance)
                return null;
            claimKey = bestKey;
            return best;
        }

        // Save-load restore (D3SaveRobotIdentity): apply
        // D3 AI under the known gname; the respawned bot
        // may sit far from its placed instance, so the
        // 6 m nearest-instance match does not apply.
        internal static bool ForceApplySaveLoad(Robot robot,
            string gname)
        {
            if (robot == null || robot.m_is_guide_bot ||
                string.IsNullOrEmpty(gname))
                return false;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return false;
            foreach (D3Sidecar.RobotRecord rec in data.Robots)
            {
                if (rec.Gname == gname && rec.Ai != null)
                {
                    if (data.LevelTag != s_latchedLevelTag)
                    {
                        s_latched.Clear();
                        s_latchedLevelTag = data.LevelTag;
                    }
                    Apply(robot, rec.Ai, gname, "SaveLoad");
                    return true;
                }
            }
            return false;
        }

        private static void LevelScan(string via)
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Robots.Count == 0)
                return;
            if (data.LevelTag != s_latchedLevelTag)
            {
                s_latched.Clear();
                s_baseline.Clear();
                s_alertBots.Clear();
                s_alertUntil.Clear();
                s_latchedLevelTag = data.LevelTag;
            }
            Robot[] robots =
                UnityEngine.Object.FindObjectsOfType<Robot>();
            if (robots == null || robots.Length == 0)
                return;
            var pairs = new List<KeyValuePair<float, Robot>>();
            foreach (Robot robot in robots)
            {
                if (robot == null || robot.m_is_guide_bot)
                    continue;
                string key;
                D3Sidecar.RobotRecord rec =
                    MatchRobot(data, robot, null, out key);
                if (rec == null)
                    continue;
                float best = float.MaxValue;
                foreach (var inst in rec.Instances)
                {
                    float d = Vector3.Distance(
                        robot.transform.position, inst.Pos);
                    if (d < best) best = d;
                }
                pairs.Add(new KeyValuePair<float, Robot>(best, robot));
            }
            pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
            var claimed = new HashSet<string>();
            int patched = 0;
            foreach (KeyValuePair<float, Robot> pair in pairs)
            {
                string key;
                D3Sidecar.RobotRecord rec = MatchRobot(
                    data, pair.Value, claimed, out key);
                if (rec == null)
                    continue;
                claimed.Add(key);
                Apply(pair.Value, rec.Ai, rec.Gname, via);
                patched++;
            }
            if (patched > 0)
                Debug.Log(kTag + " patched " + patched +
                          " robot(s) via " + via + " on " +
                          data.LevelTag);
        }

        private static void EnsureDriver()
        {
            if (s_driver != null)
                return;
            s_driver = new GameObject("D3RobotAiAlertDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<RobotAiAlertDriver>();
        }

        // Player fire note (Projectile.Fire postfix below):
        // stamp only; the 4 Hz scan does the LOS work so a
        // held trigger never raycasts per bolt.
        internal static void NotePlayerFire(Vector3 pos)
        {
            if (s_alertBots.Count == 0)
                return;
            s_lastPlayerFireAt = Time.time;
            s_lastPlayerFirePos = pos;
        }

        internal static void AlertScan()
        {
            if (!LevelSession.InGameplay())
                return;
            if (s_alertBots.Count == 0)
                return;
            int difficulty =
                D3Difficulty.CurrentDifficulty();
            float vis = D3Difficulty.AiVisDist(difficulty);
            var dead = new List<int>();
            // Bundle A memory budget: at most BudgetFor
            // (kMemory) bot reconsiderations per scan,
            // rotating cursor; rest defer to next scan
            // (0.25 s bounded), never dropped.
            var keys = new List<int>(s_alertBots.Keys);
            int cap = D3FrameBudget.Enabled
                ? D3FrameBudget.BudgetFor(
                    D3FrameBudget.kMemory)
                : int.MaxValue;
            int start = keys.Count > 0
                ? s_alertCursor % keys.Count : 0;
            int processed = 0;
            for (int idx = 0; idx < keys.Count; idx++)
            {
                int key = keys[(start + idx) % keys.Count];
                if (processed >= cap)
                {
                    D3FrameBudget.TryAcquire(
                        D3FrameBudget.kMemory);
                    continue;
                }
                processed++;
                D3FrameBudget.TryAcquire(
                    D3FrameBudget.kMemory);
                var kv = new KeyValuePair<int, Robot>(
                    key, s_alertBots[key]);
                Robot robot = kv.Value;
                D3Sidecar.RobotAiRecord ai;
                if (robot == null || robot.transform == null ||
                    !s_latched.TryGetValue(kv.Key, out ai) ||
                    !ai.SightM.HasValue || !ai.TrackM.HasValue)
                {
                    dead.Add(kv.Key);
                    continue;
                }
                float track = ai.TrackM.Value * vis;
                bool alerted = false;
                float until;
                if (s_alertUntil.TryGetValue(kv.Key, out until)
                    && Time.time < until)
                    alerted = true;
                // Raise: recent player fire, inside track
                // range, LOS clear. Decay: expiry restores
                // the sight tier on the next scan.
                if (!alerted &&
                    Time.time - s_lastPlayerFireAt <=
                        1f / kAlertScanHz + 0.05f)
                {
                    Vector3 rp = robot.transform.position;
                    float d = Vector3.Distance(rp,
                        s_lastPlayerFirePos);
                    if (d <= track &&
                        !Physics.Linecast(rp,
                            s_lastPlayerFirePos, kLosMask))
                    {
                        s_alertUntil[kv.Key] =
                            Time.time + kAlertDecayS;
                        alerted = true;
                        Debug.Log(kTag + " alert raise bot" +
                            " dist=" + d.ToString("F1") +
                            " awaken=" + track.ToString("F1") +
                            " decayS=" + kAlertDecayS);
                    }
                }
                // Persistant 999 (D3AiFlags) is never
                // reset to the sight/track tier here.
                if (robot.AI_awaken_dist >= 999f)
                    continue;
                float want = D3Difficulty.AwakenDist(
                    ai.SightM.Value, ai.TrackM.Value,
                    alerted, difficulty);
                if (Math.Abs(robot.AI_awaken_dist - want) >
                    0.01f)
                    robot.AI_awaken_dist = want;
            }
            s_alertCursor += Math.Max(1, processed);
            foreach (int id in dead)
            {
                s_alertBots.Remove(id);
                s_alertUntil.Remove(id);
            }
        }

        [HarmonyPatch(typeof(Projectile), "Fire")]
        internal static class PlayerFirePatch
        {
            private static void Postfix(Projectile __instance,
                ProjTeam team)
            {
                try
                {
                    if (team == ProjTeam.PLAYER &&
                        __instance != null &&
                        __instance.transform != null)
                        NotePlayerFire(
                            __instance.transform.position);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " player-fire note " +
                        "failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(RobotManager), "ReadPresetData")]
        internal static class ReadPresetDataPatch
        {
            private static void Postfix(GameObject[] robot_prefab)
            {
                try
                {
                    if (robot_prefab != null)
                        return;
                    LevelScan("ReadPresetData");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " ReadPresetData postfix " +
                              "failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(Robot), "Start")]
        internal static class RobotStartPatch
        {
            private static void Postfix(Robot __instance)
            {
                try
                {
                    if (__instance == null ||
                        __instance.m_is_guide_bot)
                        return;
                    D3Sidecar.SidecarData data = D3Sidecar.Get();
                    if (data == null || data.Robots.Count == 0)
                        return;
                    string key;
                    D3Sidecar.RobotRecord rec = MatchRobot(
                        data, __instance, null, out key);
                    if (rec == null)
                        return;
                    Apply(__instance, rec.Ai, rec.Gname,
                          "Robot.Start");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " Robot.Start postfix " +
                              "failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(Robot), "RevealRobot")]
        internal static class RevealRobotPatch
        {
            private static void Postfix(Robot __instance)
            {
                try
                {
                    D3Sidecar.RobotAiRecord ai;
                    if (__instance == null ||
                        !s_latched.TryGetValue(
                            __instance.GetInstanceID(), out ai))
                        return;
                    Apply(__instance, ai, "latched",
                          "RevealRobot");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " RevealRobot postfix " +
                              "failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(Robot), "SpawnRobotFromMatcen")]
        internal static class SpawnRobotFromMatcenPatch
        {
            private static void Postfix(Vector3 spawn_position,
                RobotMatcen matcen)
            {
                try
                {
                    if (matcen == null)
                        return;
                    D3Sidecar.SidecarData data = D3Sidecar.Get();
                    if (data == null || data.Robots.Count == 0)
                        return;
                    Vector3 mpos = matcen.transform != null
                        ? matcen.transform.position
                        : spawn_position;
                    D3Sidecar.MatcenRecord best = null;
                    float bestDist = float.MaxValue;
                    foreach (D3Sidecar.MatcenRecord rec in
                             data.Matcens)
                    {
                        float d = Vector3.Distance(mpos, rec.Pos);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = rec;
                        }
                    }
                    if (best == null || bestDist > 6f)
                        return;
                    Robot[] robots = UnityEngine.Object
                        .FindObjectsOfType<Robot>();
                    Robot spawned = null;
                    float sd = float.MaxValue;
                    foreach (Robot robot in robots)
                    {
                        // Same wrong-bot guard as RobotHp
                        // (Dec 14 overnight): an already-latched
                        // placed bot is not the matcen spawn.
                        if (robot == null || robot.m_is_guide_bot ||
                            s_latched.ContainsKey(
                                robot.GetInstanceID()))
                            continue;
                        float d = Vector3.Distance(
                            robot.transform.position, spawn_position);
                        if (d < sd)
                        {
                            sd = d;
                            spawned = robot;
                        }
                    }
                    if (spawned == null || sd > 6f)
                        return;
                    D3Sidecar.RobotRecord r1 = best.Prod1 != null
                        ? RecordForGname(data, best.Prod1) : null;
                    D3Sidecar.RobotRecord r2 = best.Prod2 != null
                        ? RecordForGname(data, best.Prod2) : null;
                    string prod = MatcenProduction
                        .RotationProdFor(matcen) ??
                        RobotHp.ChooseProd(
                        best.Prod1, best.Prod2,
                        r1 != null ? r1.EnemyType : null,
                        r2 != null ? r2.EnemyType : null,
                        spawned.robot_type.ToString());
                    if (prod == null)
                        return;
                    D3Sidecar.RobotRecord record =
                        RecordForGname(data, prod);
                    if (record == null || record.Ai == null)
                        return;
                    Apply(spawned, record.Ai, prod,
                          "matcen spawn");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " SpawnRobotFromMatcen " +
                              "postfix failed (fail open): " +
                              ex.Message);
                }
            }
        }
    }

    public class RobotAiAlertDriver : MonoBehaviour
    {
        private float m_next;
        private void Update()
        {
            if (Time.time < m_next)
                return;
            m_next = Time.time + 1f / RobotAi.kAlertScanHz;
            try { RobotAi.AlertScan(); }
            catch (Exception ex)
            {
                Debug.Log("[D3RobotAi] alert scan failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }
}
