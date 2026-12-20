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
// table.gam values) bind at StartLevel to the nearest
// PropGeneric with the record mine index that carries a live
// Destroyable (unselected containers have none and never
// blast). Destroyable.ExplodeNow postfix starts the generic
// shockwave + script-weapon shockwave. Destroyable.
// StartExploding postfix forces ExplodeNow immediately for
// bound records with death_delay 0 whose carrier is REACTOR
// (napalm): D3 death is instant, the REACTOR visual is kept,
// the 5 s stock burn is not D3.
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
            public PropGeneric Prop;
            public Destroyable[] Destroyables;
            public bool Blasted;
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
            s_waves.Clear();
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
            Debug.Log(kTag + " bound " + s_bound.Count + " of "
                + data.BarrelBlasts.Count
                + " barrel blast record(s) ("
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

        // Napalm REACTOR carrier: D3 death delay is 0, stock
        // burn is 5 s. Force the explosion now, keep visual.
        [HarmonyPatch(typeof(Destroyable), "StartExploding")]
        public static class StartExplodingPatch
        {
            static void Postfix(Destroyable __instance)
            {
                try
                {
                    Bound bound;
                    if (__instance == null ||
                        !s_byDestroyable.TryGetValue(
                            __instance.GetInstanceID(), out bound))
                        return;
                    if (bound.Record.DeathDelayMaxS > 0f)
                        return;
                    if (__instance.m_explode_type !=
                        Destroyable.ExplodeType.REACTOR)
                        return;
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

        [HarmonyPatch(typeof(Destroyable), "ExplodeNow")]
        public static class ExplodeNowPatch
        {
            static void Postfix(Destroyable __instance)
            {
                try
                {
                    Bound bound;
                    if (__instance == null ||
                        !s_byDestroyable.TryGetValue(
                            __instance.GetInstanceID(), out bound))
                        return;
                    if (bound.Blasted)
                        return;
                    bound.Blasted = true;
                    Vector3 center =
                        __instance.transform.position;
                    GameObject owner = __instance.gameObject;
                    D3Sidecar.BarrelBlastRecord r = bound.Record;
                    if (r.RadiusM > 0f && r.ImpactDamage > 0f &&
                        r.ShockwaveProbability > 0)
                    {
                        // Probability < 100 would need the D3
                        // death roll; every placed-clutter page
                        // measured is 100 (default death). Roll
                        // honestly if a future page differs.
                        if (r.ShockwaveProbability >= 100 ||
                            UnityEngine.Random.Range(1, 101) <=
                                r.ShockwaveProbability)
                        {
                            StartWave(center, owner, r.RadiusM,
                                r.ImpactTimeS, r.ImpactDamage,
                                r.ImpactDamage,
                                r.Gname + " death");
                        }
                    }
                    // D3 death fireball visual/sound (Dec 20
                    // 2026): every bound clutter generic dies
                    // DF_FIREBALL in D3; stock carrier
                    // particles alone were the placeholder.
                    // Diameter from the prop's own bounds.
                    float boomDia = 2.2f;
                    Renderer[] rends = bound.Prop == null
                        ? null
                        : bound.Prop.gameObject
                            .GetComponentsInChildren<Renderer>(
                                true);
                    if (rends != null && rends.Length > 0)
                    {
                        Bounds bb = rends[0].bounds;
                        foreach (Renderer rend in rends)
                            bb.Encapsulate(rend.bounds);
                        float maxDim = Mathf.Max(bb.size.x,
                            Mathf.Max(bb.size.y, bb.size.z));
                        boomDia = Mathf.Clamp(maxDim * 2.2f,
                            1.2f, 4.0f);
                    }
                    D3DeathExplosion.Spawn(center, boomDia,
                        r.Gname);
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
                catch (Exception ex)
                {
                    Debug.Log(kTag + " ExplodeNow failed "
                        + "(fail open): " + ex.Message);
                }
            }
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
