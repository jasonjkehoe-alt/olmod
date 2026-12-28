// BarrelBlast.cs -- D3 barrel/crate death blast + chain reaction
// (Dec 17 2026 napalm-barrels job, Jason go).
//
// D3 TRUTH (source + table.gam, converter d3_barrel_blasts.py
// carries the full sourcing): every generic death with
// DF_FIREBALL/DF_BREAKS_APART fires a concussive shockwave
// (fireball.cpp DestroyObject -> MakeShockwave ->
// DoConcussiveForce). Front expands centre -> impact_size over
// impact_time; each object is damaged once when the front
// passes, damage * (1 - dist/impact_size), line-of-sight
// required (walls/doors block). Napalmbarrel 50 D3 units /
// 1.5 s / 55 damage (= 10 m radius at SCALE 0.20), Greybarrel
// 50/1.0/25, Barrelstack1 60/0.8/25, Barrel01 20/0.8/15,
// fragcrate 15/0.5/15, plus the clutter.cpp script weapons
// (NapalmBarrel weapon 28.6/0.4/1.5, FragBarrel 35/0.1/5).
// Death delay is 0 (death_types probability 0 on every barrel
// page -> GenerateDefaultDeath, instant). Chain reaction is
// emergent: neighbouring clutter takes generic damage, dies,
// fires its own shockwave; hop delay = front travel time
// (L2 napalm cluster 5.08 m spacing -> 0.76 s/hop, 27.1 raw
// damage vs HP 10, chain guaranteed).
//
// BEFORE THIS FILE: stock Destroyable.ExplodeNow is particles/
// sound/debris only (decompile-verified) -- barrel blast
// damage was exactly 0 to player, bots and other barrels, and
// napalm burned 5 s (stock REACTOR timer) before popping.
//
// HOW: sidecar barrel_blasts[] records (per placed instance,
// table.gam values) bind at StartLevel: prop_clutter by
// nearest PropGeneric with the record mine index carrying a
// live Destroyable (unselected containers have none and
// never blast); reactorturret/switch_destroyable (mine -1,
// Dec 20 2026 universal destroyable death) by nearest
// unbound Destroyable of the carrier explode type.
// Destroyable.ExplodeNow postfix spawns D3DeathExplosion for
// every bound record, plus the generic shockwave iff impact
// > 0 and the KillObject death_outcomes roll carries
// DF_FIREBALL/DF_BREAKS_APART, plus script-weapon shockwave.
// StartExploding rolls the outcome once and honours the D3
// death delay (finaltank 0.8-1.2 s, Citytrash delayed
// deaths); delay-0 REACTOR carriers ExplodeNow immediately
// (napalm/small repeater: the 5 s stock burn is not D3).
//
// DAMAGE ROUTING / DIFFICULTY (D3 source):
//   - Player: PlayerShip.ApplyDamage EXPLOSIVE. D3 applies no
//     difficulty scale to player blast damage
//     (Diff_player_damage unused in source); stock
//     dl_player_damage hit-side scaling stands, same precedent
//     as BotWeapons/FireDamage. Named deviation.
//   - Robots: Robot.ApplyDamage EXPLOSIVE; RobotDamage prefix
//     nets Diff_robot_damage exactly as D3 ApplyDamageToGeneric
//     does. GuideBot excluded (its D3 death/respawn handling
//     is not converted; protecting the flight-proven route).
//   - Destroyables (bound clutter, ALIEN_POD/REACTOR grates,
//     NONE glass panes): pre-corrected by
//     D3Difficulty.DestroyableDamageCorrection so net =
//     Diff_robot_damage over stock dl_destroyable_hp_scale,
//     matching D3 generic scaling. GlassGuard still gates
//     glass by type (EXPLOSIVE breaks breakable panes,
//     unbreakable panes block everything).
//   - dist is centre distance (D3 subtracts hit-object size;
//     no size field is carried, so ours is slightly
//     conservative at point blank). Push force
//     (impact_force = damage*50 in D3) is not applied --
//     named not-done. Submunition projectiles
//     (NapalmBarrelPart2 blobs, frag particles) are not
//     converted -- named not-done; the deterministic
//     shockwaves are the blast.
//
// Fail-open throughout: no sidecar records = stock behaviour.
using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    public static class BarrelBlast
    {
        private const string kTag = "[BarrelBlast]";
        // Same LOS mask as RobotAi turret alert / sound
        // occlusion (level geometry layers).
        private const int kLosMask = 67256320;
        private const float kMatchToleranceM = 2.0f;

        // Pure math (verifier reflection): D3 linear falloff.
        public static float BlastDamage(float maxDamage,
            float distM, float radiusM)
        {
            if (radiusM <= 0f || maxDamage <= 0f)
                return 0f;
            if (distM <= 0f)
                return maxDamage;
            if (distM >= radiusM)
                return 0f;
            return maxDamage * (1f - distM / radiusM);
        }

        // Pure math: shockwave front radius at elapsed time.
        // impact_time 0 = instant full radius (D3
        // DoConcussiveForce direct path).
        public static float FrontRadius(float radiusM,
            float impactTimeS, float elapsedS)
        {
            if (impactTimeS <= 0f)
                return radiusM;
            float f = radiusM * (elapsedS / impactTimeS);
            return f > radiusM ? radiusM : f;
        }

        // Pure math: chain hop delay for a neighbour at distM.
        public static float ChainDelayS(float radiusM,
            float impactTimeS, float distM)
        {
            if (radiusM <= 0f || impactTimeS <= 0f)
                return 0f;
            return impactTimeS * distM / radiusM;
        }

        internal class Bound
        {
            public D3Sidecar.BarrelBlastRecord Record;
            public PropGeneric Prop; // null for mine -1 carriers
            public Destroyable[] Destroyables;
            public Robot Robot; // robot carrier
            public bool Blasted;
            // KillObject roll (Dec 20 2026), taken once at
            // StartExploding/ExplodeNow.
            public bool Rolled;
            public float RolledDelayS;
            public bool RolledShockwave;
        }

        // Dec 26 2026 D3BotDeath: robot carriers bound
        // here already get their D3 death fireball (and
        // shockwave) from BlastBound, possibly delayed;
        // the bot-death consumer suppresses stock particles
        // for them but must not spawn a second fireball.
        internal static bool HasRobotDeathFireball(
            Robot robot)
        {
            return robot != null && s_byRobot != null
                && s_byRobot.ContainsKey(
                    robot.GetInstanceID());
        }

        private class PendingExplode
        {
            public Destroyable Target;
            public Bound Bound;
            public float AtTime;
        }

        private static readonly List<PendingExplode> s_pending =
            new List<PendingExplode>();

        // HatchHandlePress exclusion: a SWITCH Destroyable
        // bound here (guys, destroyable switches) must die,
        // never press-latch.
        internal static bool IsBound(Destroyable d)
        {
            return d != null && s_byDestroyable.ContainsKey(
                d.GetInstanceID());
        }

        // Pure math (verifier reflection): KillObject roll.
        // roll1to100 in 1..100, frac in 0..1 for delay lerp.
        // Returns delay seconds; shockwave via out param.
        // Empty outcome table = legacy default (delay from
        // min/max, shockwave by probability).
        internal static float RollDeathOutcome(
            List<D3Sidecar.DeathOutcomeRecord> outcomes,
            int roll1to100, float frac, out bool shockwave)
        {
            shockwave = true;
            if (outcomes == null || outcomes.Count == 0)
                return 0f;
            int acc = 0;
            foreach (var oc in outcomes)
            {
                acc += oc.Probability;
                if (roll1to100 <= acc)
                {
                    shockwave = oc.Shockwave;
                    float f = frac < 0f ? 0f
                        : (frac > 1f ? 1f : frac);
                    return oc.DelayMinS
                        + (oc.DelayMaxS - oc.DelayMinS) * f;
                }
            }
            return 0f;
        }

        private static void RollOnce(Bound bound)
        {
            if (bound.Rolled)
                return;
            bound.Rolled = true;
            var r = bound.Record;
            if (r.DeathOutcomes != null
                && r.DeathOutcomes.Count > 0)
            {
                bool shock;
                bound.RolledDelayS = RollDeathOutcome(
                    r.DeathOutcomes,
                    UnityEngine.Random.Range(1, 101),
                    UnityEngine.Random.value, out shock);
                bound.RolledShockwave = shock;
            }
            else
            {
                bound.RolledDelayS = r.DeathDelayMaxS > 0f
                    ? UnityEngine.Random.Range(
                        r.DeathDelayMinS, r.DeathDelayMaxS)
                    : 0f;
                bound.RolledShockwave =
                    r.ShockwaveProbability >= 100
                    || UnityEngine.Random.Range(1, 101)
                        <= r.ShockwaveProbability;
            }
        }

        private class Shockwave
        {
            public Vector3 Center;
            public GameObject Owner;
            public float RadiusM;
            public float ImpactTimeS;
            public float PlayerDamage;
            public float GenericDamage;
            public string Label;
            public float StartAt;
            public readonly HashSet<int> Hit =
                new HashSet<int>();
            public Robot[] Robots;
            public Destroyable[] Destroyables;
            public float NextScanAt;
        }

        private static readonly List<Bound> s_bound =
            new List<Bound>();
        private static readonly Dictionary<int, Bound>
            s_byDestroyable = new Dictionary<int, Bound>();
        private static readonly Dictionary<int, Bound>
            s_byRobot = new Dictionary<int, Bound>();
        private static readonly List<Shockwave> s_waves =
            new List<Shockwave>();
        private static GameObject s_tickerGo;

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelBarrelBlast)]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try { Bind(); }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " bind failed (fail open): "
                        + ex.Message);
                }
            }
        }

        internal static void Bind()
        {
            s_bound.Clear();
            s_byDestroyable.Clear();
            s_byRobot.Clear();
            s_waves.Clear();
            s_pending.Clear();
            s_pendingBlasts.Clear();
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.BarrelBlasts == null ||
                data.BarrelBlasts.Count == 0)
            {
                Debug.Log(kTag + " no sidecar barrel_blasts "
                    + "records -- barrels stay stock (no blast)");
                return;
            }
            var props = new List<PropGeneric>();
            foreach (PropGeneric prop in
                UnityEngine.Object.FindObjectsOfType<PropGeneric>())
            {
                if (prop != null)
                    props.Add(prop);
            }
            // Greedy nearest matching within the record's mine
            // index, each prop/record used once (GlassGuard
            // pattern; clusters sit ~2-5 m apart).
            var pairs = new List<KeyValuePair<float,
                KeyValuePair<int, int>>>();
            for (int i = 0; i < data.BarrelBlasts.Count; i++)
            {
                for (int j = 0; j < props.Count; j++)
                {
                    if (props[j].m_index !=
                        data.BarrelBlasts[i].MineIndex)
                        continue;
                    float d = Vector3.Distance(
                        data.BarrelBlasts[i].Pos,
                        props[j].transform.position);
                    if (d <= kMatchToleranceM)
                        pairs.Add(new KeyValuePair<float,
                            KeyValuePair<int, int>>(d,
                            new KeyValuePair<int, int>(i, j)));
                }
            }
            pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
            var usedRec = new HashSet<int>();
            var usedProp = new HashSet<int>();
            int noDestroyable = 0;
            foreach (var pair in pairs)
            {
                int i = pair.Value.Key;
                int j = pair.Value.Value;
                if (usedRec.Contains(i) || usedProp.Contains(j))
                    continue;
                PropGeneric prop = props[j];
                Destroyable[] dests = prop.gameObject
                    .GetComponentsInChildren<Destroyable>(true);
                if (dests == null || dests.Length == 0)
                {
                    // Inert scenery (unselected container):
                    // record consumed, no blast -- D3 container
                    // is only destroyable when wired.
                    usedRec.Add(i);
                    usedProp.Add(j);
                    noDestroyable++;
                    continue;
                }
                usedRec.Add(i);
                usedProp.Add(j);
                var bound = new Bound
                {
                    Record = data.BarrelBlasts[i],
                    Prop = prop,
                    Destroyables = dests,
                };
                s_bound.Add(bound);
                foreach (Destroyable d in dests)
                {
                    if (d != null)
                        s_byDestroyable[d.GetInstanceID()] = bound;
                }
            }
            int mineBound = s_bound.Count;
            // Phase 2 (Dec 20 2026 universal destroyable
            // death): mine -1 carriers (reactorturret stock
            // props, destroyable switches) bind the nearest
            // UNBOUND Destroyable of the carrier explode type
            // within 3 m (turret floor-snap moves the .sp
            // prop up to 2 m from the D3 pos). Greedy global
            // nearest; already-bound (class A) Destroyables
            // and mine_31/circular markers are never claimed,
            // so no double death.
            var destsAll = new List<Destroyable>();
            foreach (Destroyable d in
                UnityEngine.Object.FindObjectsOfType<Destroyable>())
            {
                if (d != null
                    && !s_byDestroyable.ContainsKey(
                        d.GetInstanceID())
                    && d.m_special_index != 31
                    && d.m_special_index != 33)
                    destsAll.Add(d);
            }
            var pairs2 = new List<KeyValuePair<float,
                KeyValuePair<int, int>>>();
            for (int i = 0; i < data.BarrelBlasts.Count; i++)
            {
                if (usedRec.Contains(i)
                    || data.BarrelBlasts[i].MineIndex >= 0
                    || data.BarrelBlasts[i].Carrier == "robot")
                    continue;
                Destroyable.ExplodeType want =
                    data.BarrelBlasts[i].Carrier
                        == "switch_destroyable"
                    ? Destroyable.ExplodeType.SWITCH
                    : Destroyable.ExplodeType.REACTOR;
                for (int j = 0; j < destsAll.Count; j++)
                {
                    if (destsAll[j].m_explode_type != want)
                        continue;
                    float d = Vector3.Distance(
                        data.BarrelBlasts[i].Pos,
                        destsAll[j].transform.position);
                    if (d <= 3.0f)
                        pairs2.Add(new KeyValuePair<float,
                            KeyValuePair<int, int>>(d,
                            new KeyValuePair<int, int>(i, j)));
                }
            }
            pairs2.Sort((a, b) => a.Key.CompareTo(b.Key));
            var usedDest = new HashSet<int>();
            foreach (var pair in pairs2)
            {
                int i = pair.Value.Key;
                int j = pair.Value.Value;
                if (usedRec.Contains(i) || usedDest.Contains(j))
                    continue;
                usedRec.Add(i);
                usedDest.Add(j);
                Destroyable dest = destsAll[j];
                var bound = new Bound
                {
                    Record = data.BarrelBlasts[i],
                    Prop = null,
                    Destroyables = new Destroyable[] { dest },
                };
                s_bound.Add(bound);
                s_byDestroyable[dest.GetInstanceID()] = bound;
            }
            // Phase 3 (Dec 20 2026 tank/turret robots):
            // carrier "robot" binds the nearest unbound Robot
            // within 3 m of the D3 placed pos (stationary
            // floor-snap moves the robot up to 2 m; walkers
            // sit exact). Greedy global nearest, guidebot
            // never claimed.
            int robotBound = 0;
            var robotsAll = new List<Robot>();
            foreach (Robot robot in
                UnityEngine.Object.FindObjectsOfType<Robot>())
            {
                if (robot != null && !robot.m_is_guide_bot
                    && !s_byRobot.ContainsKey(
                        robot.GetInstanceID()))
                    robotsAll.Add(robot);
            }
            var pairs3 = new List<KeyValuePair<float,
                KeyValuePair<int, int>>>();
            for (int i = 0; i < data.BarrelBlasts.Count; i++)
            {
                if (usedRec.Contains(i)
                    || data.BarrelBlasts[i].Carrier != "robot")
                    continue;
                for (int j = 0; j < robotsAll.Count; j++)
                {
                    float d = Vector3.Distance(
                        data.BarrelBlasts[i].Pos,
                        robotsAll[j].transform.position);
                    if (d <= 3.0f)
                        pairs3.Add(new KeyValuePair<float,
                            KeyValuePair<int, int>>(d,
                            new KeyValuePair<int, int>(i, j)));
                }
            }
            pairs3.Sort((a, b) => a.Key.CompareTo(b.Key));
            var usedRobot = new HashSet<int>();
            foreach (var pair in pairs3)
            {
                int i = pair.Value.Key;
                int j = pair.Value.Value;
                if (usedRec.Contains(i) || usedRobot.Contains(j))
                    continue;
                usedRec.Add(i);
                usedRobot.Add(j);
                Robot robot = robotsAll[j];
                var bound = new Bound
                {
                    Record = data.BarrelBlasts[i],
                    Prop = null,
                    Destroyables = null,
                    Robot = robot,
                };
                s_bound.Add(bound);
                s_byRobot[robot.GetInstanceID()] = bound;
                robotBound++;
            }
            Debug.Log(kTag + " bound " + s_bound.Count + " of "
                + data.BarrelBlasts.Count
                + " destroyable-death record(s) ("
                + mineBound + " mine/prop_clutter, "
                + (s_bound.Count - mineBound)
                + " nearest-Destroyable, "
                + robotBound + " robot-carrier, "
                + noDestroyable + " inert/no-Destroyable, "
                + (data.BarrelBlasts.Count - usedRec.Count)
                + " unmatched)");
            EnsureTicker();
        }

        private static void EnsureTicker()
        {
            if (s_tickerGo != null)
                return;
            s_tickerGo = new GameObject("BarrelBlastTicker");
            s_tickerGo.AddComponent<BarrelBlastTicker>();
            UnityEngine.Object.DontDestroyOnLoad(s_tickerGo);
        }

        // Death delay (Dec 20 2026): roll the KillObject
        // outcome once. REACTOR carrier: delay 0 = ExplodeNow
        // now (napalm/small repeater, stock 5 s burn is not
        // D3); delay > 0 = ExplodeNow at the D3 delay
        // (finaltank 0.8-1.2 s). Non-REACTOR delay > 0
        // (Citytrash): prefix skips the stock instant
        // explode and schedules ExplodeNow at the D3 delay;
        // if stock never calls StartExploding for that type
        // the death stays instant (fail-open, logged by
        // absence). Delay 0 non-REACTOR: stock path stands.
        [HarmonyPatch(typeof(Destroyable), "StartExploding")]
        public static class StartExplodingPatch
        {
            static bool Prefix(Destroyable __instance)
            {
                try
                {
                    Bound bound;
                    if (__instance == null ||
                        !s_byDestroyable.TryGetValue(
                            __instance.GetInstanceID(), out bound))
                        return true;
                    RollOnce(bound);
                    if (__instance.m_explode_type ==
                            Destroyable.ExplodeType.REACTOR
                        || bound.RolledDelayS <= 0.05f)
                        return true;
                    ScheduleExplode(__instance, bound);
                    return false;
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " StartExploding prefix "
                        + "failed (fail open): " + ex.Message);
                    return true;
                }
            }

            static void Postfix(Destroyable __instance)
            {
                try
                {
                    Bound bound;
                    if (__instance == null ||
                        !s_byDestroyable.TryGetValue(
                            __instance.GetInstanceID(), out bound))
                        return;
                    RollOnce(bound);
                    if (__instance.m_explode_type !=
                        Destroyable.ExplodeType.REACTOR)
                        return;
                    if (bound.RolledDelayS > 0.05f)
                    {
                        ScheduleExplode(__instance, bound);
                        return;
                    }
                    Debug.Log(kTag + " " + bound.Record.Gname
                        + " instant death (D3 delay 0, stock "
                        + "REACTOR burn skipped) at "
                        + __instance.transform.position);
                    __instance.ExplodeNow();
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " StartExploding failed "
                        + "(fail open): " + ex.Message);
                }
            }
        }

        private static void ScheduleExplode(
            Destroyable target, Bound bound)
        {
            // No re-kill during the D3 death delay; the
            // scheduled ExplodeNow is direct, not damage.
            target.m_invulnerable = true;
            s_pending.Add(new PendingExplode
            {
                Target = target,
                Bound = bound,
                AtTime = Time.time + bound.RolledDelayS,
            });
            Debug.Log(kTag + " " + bound.Record.Gname
                + " death delay " 
                + bound.RolledDelayS.ToString("F2")
                + "s (D3 KillObject roll) at "
                + target.transform.position);
            EnsureTicker();
        }

        [HarmonyPatch(typeof(Destroyable), "ExplodeNow")]
        public static class ExplodeNowPatch
        {
            // Suppression frame (Dec 27 flight2): bound
            // props/switches double-exploded (stock
            // particles + D3 fireball). Suppress stock
            // burst/flash/core/shatter for the stock
            // call; BlastBound emits ONE Overload burst.
            static void Prefix(Destroyable __instance)
            {
                try
                {
                    if (__instance != null
                        && s_byDestroyable.ContainsKey(
                            __instance.GetInstanceID()))
                        D3BotDeath.BeginSuppression();
                }
                catch (Exception) { }
            }

            static void Postfix(Destroyable __instance)
            {
                try
                {
                    Bound bound;
                    if (__instance == null ||
                        !s_byDestroyable.TryGetValue(
                            __instance.GetInstanceID(), out bound))
                        return;
                    BlastBound(bound,
                        __instance.transform.position,
                        __instance.gameObject,
                        bound.Prop != null
                            ? bound.Prop.gameObject
                            : __instance.gameObject,
                        playClip: true);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " ExplodeNow failed "
                        + "(fail open): " + ex.Message);
                }
                finally
                {
                    try
                    {
                        if (__instance != null
                            && s_byDestroyable.ContainsKey(
                                __instance.GetInstanceID()))
                            D3BotDeath.EndSuppression();
                    }
                    catch (Exception) { }
                }
            }
        }

        // Shared death blast (Dec 20 2026): Destroyable
        // carriers and robot carriers (tank/turret robots)
        // land here. Center is the death position, so a
        // walker tank blasts where it dies.
        private static void BlastBound(Bound bound,
            Vector3 center, GameObject owner,
            GameObject renderSource,
            bool playClip = false)
        {
                if (bound.Blasted)
                    return;
                bound.Blasted = true;
                RollOnce(bound);
                // center/owner/renderSource supplied by
                // the carrier (Destroyable or Robot).
                D3Sidecar.BarrelBlastRecord r = bound.Record;
                // Shockwave iff D3 impact > 0 and the
                // KillObject outcome carries
                // DF_FIREBALL/DF_BREAKS_APART. Impact-0
                // classes (Squatcrate, guys, cameras,
                // small repeater) get fireball only.
                if (r.RadiusM > 0f && r.ImpactDamage > 0f
                    && bound.RolledShockwave)
                {
                    StartWave(center, owner, r.RadiusM,
                        r.ImpactTimeS, r.ImpactDamage,
                        r.ImpactDamage,
                        r.Gname + " death");
                }
                // D3 death fireball visual/sound (Dec 20
                // 2026): every bound clutter generic dies
                // DF_FIREBALL in D3; stock carrier
                // particles alone were the placeholder.
                // Diameter from the prop's own bounds.
                float boomDia = 2.2f;
                Vector3 boomCenter = center;
                Renderer[] rends = renderSource != null
                    ? renderSource
                        .GetComponentsInChildren<Renderer>(
                            true)
                    : null;
                if (rends != null && rends.Length > 0)
                {
                    Bounds bb = rends[0].bounds;
                    foreach (Renderer rend in rends)
                        bb.Encapsulate(rend.bounds);
                    float maxDim = Mathf.Max(bb.size.x,
                        Mathf.Max(bb.size.y, bb.size.z));
                    // Fireball covers the dying object
                    // (Dec 20 2026 room-164 datasphere:
                    // 12x14x15 m model died behind a 4.0 m
                    // puff -- old Clamp(maxDim*2.2,1.2,4.0)
                    // cap). Centre is the bounds centre,
                    // not the transform origin.
                    boomDia = D3BotDeath
                        .BoundVisualDiaM(maxDim);
                    boomCenter = bb.center;
                    Debug.Log(kTag + " death fireball " +
                        r.Gname + " maxDim=" +
                        maxDim.ToString("F2") +
                        " diameter=" +
                        boomDia.ToString("F2") +
                        " centre=" + boomCenter + ".");
                }
                // One Overload burst (Dec 27 flight2);
                // explode clip retained for Destroyable
                // carriers, robot carriers already play
                // theirs via DoorBotSounds.
                D3BotDeath.SpawnOverloadBurst(boomCenter,
                    Quaternion.identity, boomDia, r.Gname);
                if (playClip)
                    D3DeathExplosion.PlayExplodeClipAt(
                        boomCenter, r.Gname);
                if (r.ScriptWeaponRadiusM > 0f &&
                    (r.ScriptWeaponPlayerDamage > 0f ||
                     r.ScriptWeaponGenericDamage > 0f))
                {
                    StartWave(center, owner,
                        r.ScriptWeaponRadiusM,
                        r.ScriptWeaponImpactTimeS,
                        r.ScriptWeaponPlayerDamage,
                        r.ScriptWeaponGenericDamage,
                        r.Gname + " script weapon "
                            + r.ScriptWeaponName);
                }
        }

        // Robot carrier death (Dec 20 2026 tank/turret):
        // stock robot death is instant (D3Flight2Fixes), so
        // a D3 death delay > 0 (finaltank 0.8-1.2 s)
        // schedules the blast at the delay from the death
        // position; delay 0 blasts now. Earmark: the corpse
        // is gone during the delay, unlike D3's dying tank.
        [HarmonyPatch(typeof(Robot), "ExplodeNow")]
        public static class RobotExplodeNowPatch
        {
            static void Postfix(Robot __instance)
            {
                try
                {
                    Bound bound;
                    if (__instance == null ||
                        !s_byRobot.TryGetValue(
                            __instance.GetInstanceID(), out bound))
                        return;
                    if (bound.Blasted)
                        return;
                    RollOnce(bound);
                    Vector3 center =
                        __instance.transform.position;
                    if (bound.RolledDelayS > 0.05f)
                    {
                        bound.Blasted = true;
                        s_pendingBlasts.Add(new PendingBlast
                        {
                            Bound = bound,
                            Center = center,
                            AtTime = Time.time +
                                bound.RolledDelayS,
                        });
                        Debug.Log(kTag + " " +
                            bound.Record.Gname +
                            " robot death blast delayed " +
                            bound.RolledDelayS.ToString("F2") +
                            "s at " + center);
                        EnsureTicker();
                        return;
                    }
                    BlastBound(bound, center,
                        __instance.gameObject,
                        __instance.gameObject);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " robot ExplodeNow " +
                        "failed (fail open): " + ex.Message);
                }
            }
        }

        private class PendingBlast
        {
            public Bound Bound;
            public Vector3 Center;
            public float AtTime;
        }

        private static readonly List<PendingBlast>
            s_pendingBlasts = new List<PendingBlast>();

        // Dec 27 2026 hybrid bot death: same proven wave
        // for per-type impact shockwaves (no second
        // implementation). BarrelBlast-bound carriers keep
        // their own BlastBound wave; caller gates doubles.
        internal static void StartWaveInternal(Vector3 center,
            GameObject owner, float radiusM,
            float impactTimeS, float playerDamage,
            float genericDamage, string label)
        {
            StartWave(center, owner, radiusM, impactTimeS,
                playerDamage, genericDamage, label);
        }

        private static void StartWave(Vector3 center,
            GameObject owner, float radiusM, float impactTimeS,
            float playerDamage, float genericDamage, string label)
        {
            var wave = new Shockwave
            {
                Center = center,
                Owner = owner,
                RadiusM = radiusM,
                ImpactTimeS = impactTimeS,
                PlayerDamage = playerDamage,
                GenericDamage = genericDamage,
                Label = label,
                StartAt = Time.time,
            };
            ScanTargets(wave);
            s_waves.Add(wave);
            Debug.Log(kTag + " shockwave " + label + " at "
                + center + " radius=" + radiusM.ToString("F2")
                + "m time=" + impactTimeS.ToString("F2")
                + "s playerDmg=" + playerDamage
                + " genericDmg=" + genericDamage);
            EnsureTicker();
        }

        private static void ScanTargets(Shockwave wave)
        {
            wave.Robots =
                UnityEngine.Object.FindObjectsOfType<Robot>();
            wave.Destroyables = UnityEngine.Object
                .FindObjectsOfType<Destroyable>();
            wave.NextScanAt = Time.time + 0.25f;
        }

        internal static void Tick()
        {
            for (int i = s_pendingBlasts.Count - 1; i >= 0; i--)
            {
                if (Time.time < s_pendingBlasts[i].AtTime)
                    continue;
                PendingBlast pend = s_pendingBlasts[i];
                s_pendingBlasts.RemoveAt(i);
                try
                {
                    // Blasted was set at schedule time; the
                    // shared body re-checks it, so clear for
                    // the actual blast.
                    pend.Bound.Blasted = false;
                    BlastBound(pend.Bound, pend.Center, null,
                        null);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " delayed robot blast " +
                        "failed (fail open): " + ex.Message);
                }
            }
            for (int i = s_pending.Count - 1; i >= 0; i--)
            {
                if (Time.time < s_pending[i].AtTime)
                    continue;
                PendingExplode pend = s_pending[i];
                s_pending.RemoveAt(i);
                try
                {
                    if (pend.Target != null
                        && !pend.Bound.Blasted)
                        pend.Target.ExplodeNow();
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " delayed ExplodeNow "
                        + "failed (fail open): " + ex.Message);
                }
            }
            if (s_waves.Count == 0)
                return;
            try
            {
                for (int i = s_waves.Count - 1; i >= 0; i--)
                {
                    if (TickWave(s_waves[i]))
                        s_waves.RemoveAt(i);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " tick failed (fail open): "
                    + ex.Message);
                s_waves.Clear();
            }
        }

        // Returns true when the wave is finished.
        private static bool TickWave(Shockwave wave)
        {
            float elapsed = Time.time - wave.StartAt;
            float front = FrontRadius(wave.RadiusM,
                wave.ImpactTimeS, elapsed);
            if (Time.time >= wave.NextScanAt)
                ScanTargets(wave);

            // Player
            PlayerShip ship = GameManager.m_player_ship;
            if (ship != null)
            {
                TryHit(wave, ship.gameObject,
                    ship.transform.position, front,
                    wave.PlayerDamage, target =>
                    {
                        ship.ApplyDamage(MakeInfo(wave,
                            target, wave.PlayerDamage,
                            Vector3.Distance(wave.Center,
                                ship.transform.position)));
                    });
            }
            // Robots
            if (wave.Robots != null)
            {
                foreach (Robot robot in wave.Robots)
                {
                    if (robot == null || robot.m_dying ||
                        robot.m_is_guide_bot)
                        continue;
                    Robot captured = robot;
                    TryHit(wave, robot.gameObject,
                        robot.transform.position, front,
                        wave.GenericDamage, target =>
                        {
                            captured.ApplyDamage(MakeInfo(
                                wave, target,
                                wave.GenericDamage,
                                Vector3.Distance(wave.Center,
                                    captured.transform.position)));
                        });
                }
            }
            // Destroyables: bound clutter (any carrier type),
            // ALIEN_POD/REACTOR (grates, unbound barrels),
            // NONE (glass panes). Unbound SWITCH (switches,
            // circular-door markers, containers) excluded.
            if (wave.Destroyables != null)
            {
                float correction =
                    D3Difficulty.DestroyableDamageCorrection(
                        D3Difficulty.CurrentDifficulty());
                foreach (Destroyable dest in wave.Destroyables)
                {
                    if (dest == null || dest.m_dying ||
                        !dest.m_alive || dest.m_invulnerable)
                        continue;
                    if (dest.gameObject == wave.Owner)
                        continue;
                    bool bound = s_byDestroyable.ContainsKey(
                        dest.GetInstanceID());
                    if (!bound &&
                        dest.m_explode_type !=
                            Destroyable.ExplodeType.ALIEN_POD &&
                        dest.m_explode_type !=
                            Destroyable.ExplodeType.REACTOR &&
                        dest.m_explode_type !=
                            Destroyable.ExplodeType.NONE)
                        continue;
                    Destroyable captured = dest;
                    TryHit(wave, dest.gameObject,
                        dest.transform.position, front,
                        wave.GenericDamage, target =>
                        {
                            float dist = Vector3.Distance(
                                wave.Center,
                                captured.transform.position);
                            DamageInfo di = MakeInfo(wave,
                                target, wave.GenericDamage,
                                dist);
                            // Net Diff_robot_damage over stock
                            // dl_destroyable_hp_scale.
                            di.damage *= correction;
                            captured.ApplyDamage(di);
                        });
                }
            }
            return elapsed >= wave.ImpactTimeS;
        }

        private static DamageInfo MakeInfo(Shockwave wave,
            GameObject target, float maxDamage, float distM)
        {
            Vector3 dir = target.transform.position - wave.Center;
            // Zero-vector push_dir normalized by stock
            // ApplyDamage -> NaN velocity (Dec 18 crash).
            if (dir.sqrMagnitude > 0.0001f)
                dir.Normalize();
            else
                dir = Vector3.up;
            return new DamageInfo
            {
                owner = wave.Owner,
                damage = BlastDamage(maxDamage, distM,
                    wave.RadiusM),
                stun_multiplier = 0f,
                push_force = 0f,
                push_torque = 0f,
                pos = wave.Center,
                push_dir = dir,
                type = DamageType.EXPLOSIVE,
                weapon = ProjPrefab.none,
            };
        }

        private static void TryHit(Shockwave wave,
            GameObject targetGo, Vector3 targetPos, float front,
            float maxDamage, Action<GameObject> apply)
        {
            if (targetGo == null || maxDamage <= 0f)
                return;
            int id = targetGo.GetInstanceID();
            if (wave.Hit.Contains(id))
                return;
            float dist = Vector3.Distance(wave.Center, targetPos);
            if (dist > front || dist > wave.RadiusM)
                return;
            // Front has passed this object: D3 marks it damaged
            // whether or not LOS then blocks the damage.
            wave.Hit.Add(id);
            if (BlastDamage(maxDamage, dist, wave.RadiusM) <= 0f)
                return;
            if (dist > 0.01f)
            {
                Vector3 start = wave.Center +
                    (targetPos - wave.Center).normalized * 0.05f;
                if (Physics.Linecast(start, targetPos, kLosMask))
                {
                    Debug.Log(kTag + " " + wave.Label
                        + " blocked by geometry: "
                        + targetGo.name + " dist="
                        + dist.ToString("F2"));
                    return;
                }
            }
            Debug.Log(kTag + " " + wave.Label + " hit "
                + targetGo.name + " dist=" + dist.ToString("F2")
                + "m damage=" + BlastDamage(maxDamage, dist,
                    wave.RadiusM).ToString("F1") + " raw");
            apply(targetGo);
        }
    }

    public class BarrelBlastTicker : MonoBehaviour
    {
        void Update()
        {
            BarrelBlast.Tick();
        }
    }
}
