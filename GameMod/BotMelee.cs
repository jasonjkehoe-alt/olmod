// BotMelee.cs -- D3 engine melee + script burst weapons
// (Dec 20 2026, Jason: "Tubbs red power burst at close range
// / swing -- is it a 2nd weapon, visual missing?").
//
// D3 truth (source-verified, D:\temp\Descent3-src):
// - Tubbs has NO armed battery. The red burst is a script
//   weapon: scripts/AIGame.cpp Tubbs::DoNotify creates a
//   TubbsHitBlast weapon object at gunpoint 0 on
//   AIN_MELEE_ATTACK_FRAME with attack_num 0 (attack 1 is
//   the plain swing). Weapon page: invisible, life 0.0001,
//   WF_BLAST_RING|WF_PLANAR_BLAST, explode_image
//   BlastRingRed, explode_size 60 / explode_time 0.9 (ring
//   outer radius 0 -> 12 m at SCALE 0.20, annulus inner
//   radius half the outer, saturate/additive, vertex alpha
//   0 inner -> 1-lifenorm outer, viseffect.cpp
//   DrawVisBlastRing), impact_size 90 / impact_time 0.9
//   (18 m concussive front), impact damage 10/10,
//   impact_force 3000, light 7.5 x (0.5,0.25,0.25), sound
//   DefaultBuildingExplode.
// - Engine melee (Descent3/AImain.cpp AiMelee /
//   do_melee_attack): AIF_MELEE1/2 gated, facing dot >= 0.8,
//   MeleeHitOk predictive range (centre dist within obj
//   size + target size + 0.9*AI_MAX_MELEE_RANGE), attack
//   random 50/50 when both flags set, at melee-anim end
//   AIN_MELEE_ATTACK_FRAME fires unconditionally (burst
//   spawns even if the player backed out), then melee
//   damage[attack] lands only if the surface gap (centre
//   dist - obj size - target size) <= AI_MAX_MELEE_RANGE
//   (5 D3 units = 1 m), Tear01/Tear02 hit sound, next swing
//   after melee_latency[attack]. Tubbs: damage 15/15,
//   latency 3.0/4.5 s, size 6.8638 (1.3728 m), swing cycles
//   0.7/0.5 s, Chop swing / Ha! recoil anim sounds.
// - Same pattern elsewhere (converter census): Creeper
//   attack 1 -> CreeperBlastRing (weapon page absent from
//   both hogs, census only), Lifter/AlienBoss melee-hit ->
//   LifterHitBlast. Armed melee bots (Stinger, superthief)
//   are census records; the stock carrier impulse stands
//   for them (named earmark, Dec 20 report).
//
// Consumer: sidecar bot_weapons[].melee, consumer_active
// re-derived at parse (unarmed in D3 or active burst).
// Identity is BotWeapons' latch (per-instance, matcen
// aware), never enemy_type alone. Stock charger/claw
// impulse damage is suppressed for driven robots (it would
// double-hit: 7-9 dmg every ~0.2 s on contact vs D3 15 per
// 3-4.5 s swing). Push force (impact_force) is not applied
// -- BarrelBlast precedent, named earmark. Burst centre is
// the robot centre + forward offset (gunpoint 0 transform
// is not resolved on the stock rig; named deviation).
// Fail-open everywhere: no record / missing clip or
// material = that piece stays silent/invisible, damage
// and timing still D3.
using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    internal static class BotMelee
    {
        internal const string kTag = "[D3Melee]";
        // Pyro-GL generic size 6.676 D3 units x SCALE 0.20.
        internal const float kPlayerSizeM = 1.3352f;
        private const float kFacingDot = 0.8f;

        // ---- Pure decisions (offline-verifier driven) ----

        // D3 attack pick: both flags = 50/50 random, one flag
        // = that attack, none = -1.
        internal static int ChooseAttack(bool attack0,
            bool attack1, float rng01)
        {
            if (attack0 && attack1)
                return rng01 < 0.5f ? 0 : 1;
            if (attack0)
                return 0;
            if (attack1)
                return 1;
            return -1;
        }

        // Surface gap between the two collision spheres.
        internal static float GapM(float centreDistM,
            float sizeM, float targetSizeM)
        {
            return centreDistM - sizeM - targetSizeM;
        }

        // MeleeHitOk predictive start range: gap within
        // 0.9 * AI_MAX_MELEE_RANGE (velocity prediction in
        // D3 is not modelled; named deviation).
        internal static bool InSwingRange(float centreDistM,
            float sizeM, float rangeGapM)
        {
            return GapM(centreDistM, sizeM, kPlayerSizeM) <=
                0.9f * rangeGapM;
        }

        // do_melee_attack hit test at swing end.
        internal static bool MeleeHit(float centreDistM,
            float sizeM, float rangeGapM)
        {
            return GapM(centreDistM, sizeM, kPlayerSizeM) <=
                rangeGapM;
        }

        // DrawVisBlastRing: outer radius grows linearly
        // 0 -> explode_size over explode_time; inner radius
        // is half the outer.
        internal static float RingOuterRadiusM(float elapsedS,
            float ringRadiusM, float ringTimeS)
        {
            if (ringRadiusM <= 0f || ringTimeS <= 0f)
                return 0f;
            float f = elapsedS / ringTimeS;
            if (f < 0f) f = 0f;
            if (f > 1f) f = 1f;
            return ringRadiusM * f;
        }

        // Outer-rim vertex alpha 1-lifenorm (inner rim 0).
        internal static float RingAlpha(float elapsedS,
            float ringTimeS)
        {
            if (ringTimeS <= 0f)
                return 0f;
            float f = 1f - elapsedS / ringTimeS;
            if (f < 0f) f = 0f;
            if (f > 1f) f = 1f;
            return f;
        }

        // Burst material name from the D3 explode image:
        // BlastRingRed -> mat_blast_ring_red (poc
        // BuildBlastRings). Null when not a blast-ring image.
        internal static string RingMaterialName(
            string explodeImage)
        {
            if (string.IsNullOrEmpty(explodeImage) ||
                !explodeImage.StartsWith("BlastRing",
                    StringComparison.OrdinalIgnoreCase) ||
                explodeImage.Length <= 9)
                return null;
            return "mat_blast_ring_" +
                explodeImage.Substring(9).ToLowerInvariant();
        }

        // ---- Runtime state ----

        private class BotState
        {
            public Robot Robot;
            public string Gname;
            public D3Sidecar.BotMeleeRecord Melee;
            public float NextSwingAt;
            public int SwingAttack = -1;
            public float SwingEndsAt;
            public AudioSource Source;
        }

        private class BurstFx
        {
            public GameObject Go;
            public Material Mat;
            public Light Light;
            public Vector3 Center;
            public GameObject Owner;
            public D3Sidecar.BotMeleeBurstRecord Burst;
            public float StartAt;
            public readonly HashSet<int> Hit =
                new HashSet<int>();
            public Robot[] Robots;
        }

        private static readonly Dictionary<int, BotState>
            s_bots = new Dictionary<int, BotState>();
        private static readonly List<BurstFx> s_fx =
            new List<BurstFx>();
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static readonly Dictionary<string, Material>
            s_ringMats = new Dictionary<string, Material>();
        private static GameObject s_tickerGo;
        private static Mesh s_annulus;

        internal static bool IsDriven(Robot robot)
        {
            return robot != null &&
                s_bots.ContainsKey(robot.GetInstanceID());
        }

        internal static void OnLatched(Robot robot, string gname)
        {
            try
            {
                if (robot == null || gname == null)
                    return;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return;
                D3Sidecar.BotMeleeRecord melee = null;
                foreach (D3Sidecar.BotWeaponsRecord rec in
                         data.BotWeapons)
                {
                    if (rec.Gname == gname)
                    {
                        melee = rec.Melee;
                        break;
                    }
                }
                if (melee == null || !melee.ConsumerActive)
                    return;
                int id = robot.GetInstanceID();
                if (s_bots.ContainsKey(id))
                    return;
                var state = new BotState
                {
                    Robot = robot,
                    Gname = gname,
                    Melee = melee,
                    NextSwingAt = 0f,
                };
                s_bots[id] = state;
                EnsureTicker();
                Debug.Log(kTag + " driving " + gname +
                    " melee dmg=" + melee.Damage[0] + "/" +
                    melee.Damage[1] + " latency=" +
                    melee.LatencyS[0] + "/" + melee.LatencyS[1] +
                    (melee.Burst != null &&
                        melee.Burst.ConsumerActive
                        ? " burst=" + melee.Burst.Weapon +
                            " (" + melee.Burst.Trigger +
                            " attack " + melee.Burst.AttackNum +
                            ")"
                        : " no burst"));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " OnLatched failed (fail open): "
                    + ex.Message);
            }
        }

        internal static void ClearAll(string why)
        {
            if (s_bots.Count > 0 || s_fx.Count > 0)
                Debug.Log(kTag + " clearing melee state (" +
                    why + "), driven=" + s_bots.Count);
            foreach (BurstFx fx in s_fx)
                DestroyFx(fx);
            s_fx.Clear();
            s_bots.Clear();
            s_clips.Clear();
            s_ringMats.Clear();
        }

        private static void EnsureTicker()
        {
            if (s_tickerGo != null)
                return;
            s_tickerGo = new GameObject("D3BotMeleeTicker");
            UnityEngine.Object.DontDestroyOnLoad(s_tickerGo);
            s_tickerGo.AddComponent<BotMeleeTicker>();
        }

        // ---- Clips / materials (poc bundle) ----

        private static AudioClip ClipFor(string clipName)
        {
            if (string.IsNullOrEmpty(clipName))
                return null;
            AudioClip clip;
            if (s_clips.TryGetValue(clipName, out clip))
                return clip;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                clip = bundle.LoadAsset<AudioClip>(clipName);
                if (clip != null)
                    break;
            }
            s_clips[clipName] = clip;
            if (clip == null)
                Debug.Log(kTag + " clip " + clipName +
                    " not in poc bundle (silent, fail open)");
            return clip;
        }

        private static Material RingMaterialFor(string matName)
        {
            if (matName == null)
                return null;
            Material mat;
            if (s_ringMats.TryGetValue(matName, out mat))
                return mat;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                mat = bundle.LoadAsset<Material>(matName);
                if (mat != null)
                    break;
            }
            s_ringMats[matName] = mat;
            if (mat == null)
                Debug.Log(kTag + " material " + matName +
                    " not in poc bundle (burst invisible, " +
                    "fail open)");
            return mat;
        }

        private static void PlaySound(BotState state,
            D3Sidecar.BotMeleeSoundRecord sound)
        {
            if (sound == null || state.Robot == null)
                return;
            AudioClip clip = ClipFor(sound.Clip);
            if (clip == null)
                return;
            if (state.Source == null)
            {
                var go = new GameObject("D3MeleeSound");
                go.transform.SetParent(
                    state.Robot.transform, false);
                state.Source = go.AddComponent<AudioSource>();
                state.Source.spatialBlend = 1f;
                state.Source.minDistance = 2f;
                state.Source.maxDistance = 60f;
                state.Source.rolloffMode =
                    AudioRolloffMode.Linear;
            }
            float vol = sound.Volume;
            if (vol < 0f) vol = 0f;
            if (vol > 1f) vol = 1f;
            state.Source.PlayOneShot(clip, vol);
        }

        // ---- Swing state machine ----

        internal static void Tick()
        {
            if (s_bots.Count == 0 && s_fx.Count == 0)
                return;
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                Vector3 playerPos = ship != null
                    ? ship.transform.position
                    : Vector3.zero;
                var dead = new List<int>();
                foreach (KeyValuePair<int, BotState> kv in s_bots)
                {
                    BotState state = kv.Value;
                    if (state.Robot == null ||
                        state.Robot.m_dying)
                    {
                        dead.Add(kv.Key);
                        continue;
                    }
                    TickBot(state, ship, playerPos);
                }
                foreach (int id in dead)
                    s_bots.Remove(id);
                for (int i = s_fx.Count - 1; i >= 0; i--)
                {
                    if (TickFx(s_fx[i], ship))
                    {
                        DestroyFx(s_fx[i]);
                        s_fx.RemoveAt(i);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " tick failed (fail open): " +
                    ex.Message);
            }
        }

        private static void TickBot(BotState state,
            PlayerShip ship, Vector3 playerPos)
        {
            Robot robot = state.Robot;
            D3Sidecar.BotMeleeRecord melee = state.Melee;
            float now = Time.time;

            if (state.SwingAttack >= 0)
            {
                if (now < state.SwingEndsAt)
                    return;
                int attack = state.SwingAttack;
                state.SwingAttack = -1;
                state.NextSwingAt = now + melee.LatencyS[attack];
                FinishSwing(state, attack, ship, playerPos);
                return;
            }

            if (ship == null || now < state.NextSwingAt)
                return;
            Vector3 toPlayer = playerPos -
                robot.transform.position;
            float dist = toPlayer.magnitude;
            if (!InSwingRange(dist, melee.SizeM,
                    melee.RangeGapM))
                return;
            bool alert = dist <= robot.AI_awaken_dist ||
                robot.m_hp < robot.m_hp_starting - 0.01f;
            if (!alert)
                return;
            if (dist > 0.001f)
            {
                float dot = Vector3.Dot(
                    robot.transform.forward, toPlayer / dist);
                if (dot < kFacingDot)
                    return;
            }
            int pick = ChooseAttack(melee.Attacks[0],
                melee.Attacks[1], UnityEngine.Random.value);
            if (pick < 0)
                return;
            float cycle = melee.SwingCycleS[pick];
            if (cycle <= 0f)
                cycle = 0.7f;
            state.SwingAttack = pick;
            state.SwingEndsAt = now + cycle;
            PlaySound(state, melee.SwingSounds[pick]);
            BotKeyframeDriver.SetAnimOverride(robot,
                pick == 0 ? BotKeyframeDriver.AS_MELEE1
                          : BotKeyframeDriver.AS_MELEE2,
                cycle);
            Debug.Log(kTag + " " + state.Gname + " swing " +
                pick + " dist=" + dist.ToString("0.00"));
        }

        private static void FinishSwing(BotState state,
            int attack, PlayerShip ship, Vector3 playerPos)
        {
            Robot robot = state.Robot;
            D3Sidecar.BotMeleeRecord melee = state.Melee;
            float dist = ship != null
                ? Vector3.Distance(robot.transform.position,
                    playerPos)
                : float.MaxValue;
            bool hit = ship != null && MeleeHit(dist,
                melee.SizeM, melee.RangeGapM);

            // AIN_MELEE_ATTACK_FRAME: burst spawns at swing
            // end whether or not the swing connects.
            D3Sidecar.BotMeleeBurstRecord burst = melee.Burst;
            if (burst != null && burst.ConsumerActive &&
                burst.Trigger == "attack_frame" &&
                (burst.AttackNum < 0 ||
                    burst.AttackNum == attack))
                SpawnBurst(state, burst);

            if (hit)
            {
                float damage = melee.Damage[attack];
                if (damage >= 1f)
                {
                    Vector3 dir = playerPos -
                        robot.transform.position;
                    if (dir.sqrMagnitude > 0.0001f)
                        dir.Normalize();
                    else
                        dir = Vector3.up;
                    ship.ApplyDamage(new DamageInfo
                    {
                        owner = robot.gameObject,
                        damage = damage,
                        stun_multiplier = 0f,
                        push_force = 0f,
                        push_torque = 0f,
                        pos = robot.transform.position,
                        push_dir = dir,
                        type = DamageType.GENERIC,
                        weapon = ProjPrefab.none,
                    });
                    Debug.Log(kTag + " " + state.Gname +
                        " melee hit attack " + attack +
                        " dmg=" + damage + " dist=" +
                        dist.ToString("0.00"));
                }
                // AIN_MELEE_HIT burst (Lifter/AlienBoss).
                if (burst != null && burst.ConsumerActive &&
                    burst.Trigger == "melee_hit" &&
                    (burst.AttackNum < 0 ||
                        burst.AttackNum == attack))
                    SpawnBurst(state, burst);
                string hitClip = melee.HitSoundClips[
                    UnityEngine.Random.value < 0.5f ? 0 : 1];
                PlaySound(state,
                    new D3Sidecar.BotMeleeSoundRecord
                    {
                        Clip = hitClip, Volume = 1f,
                    });
            }

            PlaySound(state, melee.RecoilSounds[attack]);
            BotKeyframeDriver.SetAnimOverride(robot,
                attack == 0 ? BotKeyframeDriver.AS_MELEE1_RECOIL
                            : BotKeyframeDriver.AS_MELEE2_RECOIL,
                0.35f);
        }

        // ---- Burst visual + shockwave ----

        private static void SpawnBurst(BotState state,
            D3Sidecar.BotMeleeBurstRecord burst)
        {
            Robot robot = state.Robot;
            // Gunpoint 0 approximated: centre + forward
            // offset inside the collision sphere.
            Vector3 center = robot.transform.position +
                robot.transform.forward *
                    (state.Melee.SizeM * 0.5f);
            var fx = new BurstFx
            {
                Center = center,
                Owner = robot.gameObject,
                Burst = burst,
                StartAt = Time.time,
                Robots = UnityEngine.Object
                    .FindObjectsOfType<Robot>(),
            };
            if (burst.RingRadiusM > 0f && burst.RingTimeS > 0f)
            {
                Material src = RingMaterialFor(
                    RingMaterialName(burst.ExplodeImage));
                if (src != null)
                {
                    fx.Go = new GameObject("D3BlastRing");
                    fx.Go.transform.position = center;
                    // Planar blast: ring normal = robot
                    // forward (WF_PLANAR_BLAST fvec).
                    fx.Go.transform.rotation = Quaternion
                        .LookRotation(robot.transform.forward);
                    var filter = fx.Go
                        .AddComponent<MeshFilter>();
                    filter.sharedMesh = AnnulusMesh();
                    var renderer = fx.Go
                        .AddComponent<MeshRenderer>();
                    fx.Mat = new Material(src);
                    renderer.sharedMaterial = fx.Mat;
                    renderer.shadowCastingMode = UnityEngine
                        .Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                }
            }
            if (burst.LightRangeM > 0f)
            {
                var lightGo = new GameObject("D3BlastLight");
                lightGo.transform.position = center;
                fx.Light = lightGo.AddComponent<Light>();
                fx.Light.type = LightType.Point;
                fx.Light.color = burst.LightColor;
                fx.Light.range = burst.LightRangeM;
                fx.Light.intensity = 2f;
                if (fx.Go == null)
                    fx.Go = lightGo;
                else
                    lightGo.transform.SetParent(
                        fx.Go.transform, false);
            }
            s_fx.Add(fx);
            PlaySound(state, burst.Sound);
            Debug.Log(kTag + " " + state.Gname + " burst " +
                burst.Weapon + " ring=" + burst.RingRadiusM +
                "m/" + burst.RingTimeS + "s impact=" +
                burst.ImpactRadiusM + "m dmg=" +
                burst.ImpactPlayerDamage);
        }

        // Unit annulus in XY plane, outer radius 1, inner
        // 0.5 (DrawVisBlastRing). UV: u around, v 0 outer /
        // 1 inner (texture radial profile). Vertex alpha 1
        // outer / 0 inner; overall fade rides tint alpha.
        private static Mesh AnnulusMesh()
        {
            if (s_annulus != null)
                return s_annulus;
            const int segs = 64;
            var verts = new Vector3[segs * 2];
            var uvs = new Vector2[segs * 2];
            var colors = new Color[segs * 2];
            var tris = new int[segs * 6];
            for (int i = 0; i < segs; i++)
            {
                float a = i * Mathf.PI * 2f / segs;
                float c = Mathf.Cos(a), s = Mathf.Sin(a);
                verts[i * 2] = new Vector3(c, s, 0f);
                verts[i * 2 + 1] =
                    new Vector3(c * 0.5f, s * 0.5f, 0f);
                uvs[i * 2] = new Vector2(i / (float)segs, 0f);
                uvs[i * 2 + 1] =
                    new Vector2(i / (float)segs, 1f);
                colors[i * 2] = new Color(1f, 1f, 1f, 1f);
                colors[i * 2 + 1] = new Color(1f, 1f, 1f, 0f);
                int n = (i + 1) % segs;
                tris[i * 6 + 0] = i * 2;
                tris[i * 6 + 1] = n * 2;
                tris[i * 6 + 2] = i * 2 + 1;
                tris[i * 6 + 3] = n * 2;
                tris[i * 6 + 4] = n * 2 + 1;
                tris[i * 6 + 5] = i * 2 + 1;
            }
            s_annulus = new Mesh
            {
                vertices = verts,
                uv = uvs,
                colors = colors,
                triangles = tris,
            };
            s_annulus.RecalculateBounds();
            return s_annulus;
        }

        private static bool TickFx(BurstFx fx, PlayerShip ship)
        {
            D3Sidecar.BotMeleeBurstRecord burst = fx.Burst;
            float elapsed = Time.time - fx.StartAt;
            float life = Mathf.Max(burst.RingTimeS,
                burst.ImpactTimeS);
            if (fx.Go != null && burst.RingRadiusM > 0f)
            {
                float r = RingOuterRadiusM(elapsed,
                    burst.RingRadiusM, burst.RingTimeS);
                fx.Go.transform.localScale =
                    new Vector3(r, r, r);
                if (fx.Mat != null)
                {
                    Color tint = fx.Mat.GetColor("_TintColor");
                    tint.a = 0.5f * RingAlpha(elapsed,
                        burst.RingTimeS);
                    fx.Mat.SetColor("_TintColor", tint);
                }
            }
            if (fx.Light != null)
                fx.Light.intensity = 2f * RingAlpha(elapsed,
                    Mathf.Max(burst.RingTimeS, 0.01f));

            // Concussive front (MakeShockwave): expanding
            // radius, linear falloff, each target once.
            float front = BarrelBlast.FrontRadius(
                burst.ImpactRadiusM, burst.ImpactTimeS,
                elapsed);
            if (ship != null && burst.ImpactPlayerDamage > 0f)
            {
                TryBurstHit(fx, ship.gameObject,
                    ship.transform.position, front,
                    burst.ImpactPlayerDamage, delegate
                    {
                        ship.ApplyDamage(BurstInfo(fx,
                            ship.gameObject,
                            burst.ImpactPlayerDamage,
                            Vector3.Distance(fx.Center,
                                ship.transform.position)));
                    });
            }
            if (fx.Robots != null &&
                burst.ImpactGenericDamage > 0f)
            {
                foreach (Robot robot in fx.Robots)
                {
                    if (robot == null || robot.m_dying ||
                        robot.m_is_guide_bot ||
                        robot.gameObject == fx.Owner)
                        continue;
                    Robot captured = robot;
                    TryBurstHit(fx, robot.gameObject,
                        robot.transform.position, front,
                        burst.ImpactGenericDamage, delegate
                        {
                            captured.ApplyDamage(BurstInfo(fx,
                                captured.gameObject,
                                burst.ImpactGenericDamage,
                                Vector3.Distance(fx.Center,
                                    captured.transform
                                        .position)));
                        });
                }
            }
            return elapsed >= life;
        }

        private static void TryBurstHit(BurstFx fx,
            GameObject target, Vector3 pos, float front,
            float maxDamage, Action apply)
        {
            int id = target.GetInstanceID();
            if (fx.Hit.Contains(id))
                return;
            float dist = Vector3.Distance(fx.Center, pos);
            if (dist > front)
                return;
            fx.Hit.Add(id);
            if (BarrelBlast.BlastDamage(maxDamage, dist,
                    fx.Burst.ImpactRadiusM) > 0f)
                apply();
        }

        private static DamageInfo BurstInfo(BurstFx fx,
            GameObject target, float maxDamage, float distM)
        {
            Vector3 dir = target.transform.position - fx.Center;
            if (dir.sqrMagnitude > 0.0001f)
                dir.Normalize();
            else
                dir = Vector3.up;
            return new DamageInfo
            {
                owner = fx.Owner,
                damage = BarrelBlast.BlastDamage(maxDamage,
                    distM, fx.Burst.ImpactRadiusM),
                stun_multiplier = 0f,
                push_force = 0f,
                push_torque = 0f,
                pos = fx.Center,
                push_dir = dir,
                type = DamageType.EXPLOSIVE,
                weapon = ProjPrefab.none,
            };
        }

        private static void DestroyFx(BurstFx fx)
        {
            if (fx.Go != null)
                UnityEngine.Object.Destroy(fx.Go);
            if (fx.Light != null &&
                fx.Light.gameObject != fx.Go)
                UnityEngine.Object.Destroy(fx.Light.gameObject);
            if (fx.Mat != null)
                UnityEngine.Object.Destroy(fx.Mat);
        }

        // Stock carrier impulse suppression for driven
        // robots: D3 melee replaces it whole (see header).
        [HarmonyPatch(typeof(Robot), "ApplyChargerImpulse")]
        public static class ChargerImpulsePatch
        {
            public static bool Prefix(Robot __instance)
            {
                return !IsDriven(__instance);
            }
        }

        [HarmonyPatch(typeof(Robot), "ApplyClawImpulse")]
        public static class ClawImpulsePatch
        {
            public static bool Prefix(Robot __instance)
            {
                return !IsDriven(__instance);
            }
        }
    }

    public class BotMeleeTicker : MonoBehaviour
    {
        private void Update()
        {
            BotMelee.Tick();
        }
    }
}
