using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Dec 27 2026 L6 flight2 (Jason): D3 bot explosion
    // ART removed -- Overload explosions instead. Death
    // data retained (timing/size/sound/damage/delay/
    // shockwave/debris); visual T2 waived-by-Jason,
    // never green. SpawnOverloadBurst is the one burst
    // consumer (bots, bound props/switches, buildings).
    // Missile smoke trails untouched (not death FX).
    //
    // D3 bot-death hybrid explosion (Dec 26 2026 fireball,
    // Dec 27 2026 C-lite trial, Jason go ~12:00 CT;
    // dec27-explosion-options.md).
    //
    // A (live before this trial): stock burst/debris/shatter
    // suppressed, D3 fireball sprite hero, 0 particles, bot
    // vanishes. C-lite keeps that hero (real D3 art, size,
    // timing, D3 explode sound via DoorBotSounds) and adds
    // Unity depth where D3 was flat, plus the D3 death
    // behaviour that was skipped:
    //   * capped sparks: stock spark ids only (55
    //     exp_sparks1 + 64 exp_trails_spark1, FXExpElement
    //     enum in the stock decompile), total
    //     clamp(round(20*diameter_m),30,90). Burst ids
    //     60 streaks / 62,63 fire trails / 65 turbulent,
    //     shatter 14-18, alien/super/boss 29/57/58/61,
    //     ExplosionManager flash/core/exit and stock
    //     RobotDebris trails stay suppressed -- nothing
    //     doubles, no room fill.
    //   * DF_BREAKS_APART: a few largest visible graft
    //     submeshes cloned at death, velocity/spin, fade
    //     ~0.8 s (through a rolled death delay as the
    //     dying wreck, fading in the last 0.8 s).
    //   * Per-type death_types for all 69 sidecar bot
    //     types (D3BotDeathData, generated from table.gam
    //     by tools/gen_d3_bot_death.py): KillObject
    //     probability roll, delay, flags; impact
    //     size/time/damage shockwave via the proven
    //     BarrelBlast wave; DF_BLAST_RING ring (1.5 s,
    //     radius = D3 size, fireball.cpp
    //     CreateObjectBlastRing inside-room), DF_EXPL_
    //     SMALL/MEDIUM/LARGE fireball diameter
    //     2*size*scale (0.5/1.0/1.6, CreateObjectFireball),
    //     DF_DEBRIS_SMOKES smoke puffs, delay sparks/
    //     smokes/fireballs while a delayed death runs.
    //     Explode sound per type already rides the
    //     sidecar (DoorBotSounds: 68/69 default pair,
    //     1 explode slot); it plays at ExplodeNow, so a
    //     delayed outcome's boom precedes its fireball
    //     (named earmark, no double boom).
    //   * Transparency (Jason Dec 27 add): nothing opaque
    //     blocking view. Fireball AA/BB saturate/additive
    //     (SrcAlpha/One, dst coefficient 1, queue 3000,
    //     ZWrite off -- NapalmStream donor clone, verified
    //     in poc probe), smoke alpha queue 3000 ZWrite
    //     off, blast ring additive queue 3000, debris
    //     Particles/Alpha Blended clones queue 3000
    //     ZWrite off alpha 0.9 -> 0 (Standard alpha recipe
    //     renders opaque in this build, GlassGuard
    //     precedent -- never used here), sparks stock
    //     particle prefabs. Sorting orders smoke 20 <
    //     debris 25 < fireball 30 < ring 40, all depth-
    //     tested (LEqual) so walls/bots/props occlude
    //     correctly and the explosion never writes depth
    //     over what is behind it.
    //   * GuideBot and stock boss-stage (m_is_boss)
    //     excluded: stock death stands (split/lockdown/
    //     blur untouched). D3 boss gnames on ordinary
    //     carriers convert by their table row.
    //     BarrelBlast-bound robot carriers: suppression +
    //     sparks/debris here, fireball/shockwave/ring
    //     stay BarrelBlast's (no double). Drops,
    //     triggered_on_death, master-list removal, destroy
    //     timer all stock.
    //
    // Named earmarks: GenerateDefaultDeath slow branch
    // (37/69 all-zero pages: delay sparks 3 s / death anim)
    // not recreated -- default remainder is instant
    // fireball+breaks+debris-smokes, because the stock
    // corpse/drops/triggers already fired at ExplodeNow;
    // dying-body tumble/flying/antigrav during delay is
    // approximated by the debris wreck; contact/debris-
    // timeout flag variants (DF_CONTACT_*, DF_DEBRIS_
    // FIREBALL/BLAST_RING/REMAINS, DF_REMAINS) are logged
    // in flags but only debris-smokes is visualised;
    // spark prefab lifetime is Unity asset data (envelope
    // engine-owed); explode-sound timing on delayed
    // outcomes (above).
    internal static class D3BotDeath
    {
        private const string kTag = "[D3BotDeath]";

        // deathinfo_external.h flags.
        internal const int DF_DELAY_SPARKS = 0x0000004;
        internal const int DF_DELAY_SMOKES = 0x0000010;
        internal const int DF_DELAY_FIREBALL = 0x0200000;
        internal const int DF_FIREBALL = 0x0000020;
        internal const int DF_BREAKS_APART = 0x0000040;
        internal const int DF_BLAST_RING = 0x0000080;
        internal const int DF_EXPL_MEDIUM = 0x0000400;
        internal const int DF_EXPL_LARGE = 0x0000800;
        internal const int DF_EXPL_SIZE_MASK = 0x0000C00;
        internal const int DF_DEBRIS_SMOKES = 0x0010000;
        // GenerateDefaultDeath always-set flags (damage.cpp),
        // minus contact/debris-fireball variants (earmark).
        internal const int kDefaultFlags = DF_FIREBALL
            | DF_BREAKS_APART | DF_DEBRIS_SMOKES;
        internal const float kScale = 0.20f;
        internal const int kSparkIdMain = 55; // exp_sparks1
        internal const int kSparkIdTrail = 64; // exp_trails_spark1
        internal const int kSparkIdMinor = 56; // exp_sparks_minor1
        internal const int kQueueTransparent = 3000;
        internal const int kSortSmoke = 20;
        internal const int kSortDebris = 25;
        internal const int kSortFireball = 30;
        internal const int kSortRing = 40;
        internal const float kDebrisFadeS = 0.8f;
        internal const float kDebrisAlpha0 = 0.9f;

        // Pure decisions (verifier reflection).
        public static bool ShouldConvert(bool isD3Level,
            bool isGuideBot, bool isBossStage)
        {
            return isD3Level && !isGuideBot && !isBossStage;
        }

        // Dec 26 slice-1 harness signature, kept.
        public static bool ShouldConvert(bool isD3Level,
            bool isGuideBot)
        {
            return ShouldConvert(isD3Level, isGuideBot, false);
        }

        public static bool SuppressInstantEmitId(int ppIdx)
        {
            return ppIdx == 55 || ppIdx == 56 || ppIdx == 59
                || ppIdx == 60 || ppIdx == 62 || ppIdx == 63
                || ppIdx == 64 || ppIdx == 65;
        }

        public static bool SuppressEmitId(int ppIdx)
        {
            return ppIdx >= 14 && ppIdx <= 18;
        }

        public static bool SuppressInstantParticleId(int ppIdx)
        {
            return ppIdx == 29 || ppIdx == 57 || ppIdx == 58
                || ppIdx == 61;
        }

        // Capped spark garnish (options C): total per death.
        public static int SparkCount(float diameterM)
        {
            int n = (int)Math.Round(20.0 * diameterM);
            if (n < 30) n = 30;
            if (n > 90) n = 90;
            return n;
        }

        // Split total across spark ids only (55 main, 64 rest).
        public static int SparkMainCount(int total)
        {
            return (total * 3 + 3) / 4;
        }

        // Overload burst sizing (Dec 27 flight2 spec):
        // visualDia clamp(dia,0.5,3.5), total
        // clamp(round(35*visualDia),40,120), ids
        // 55/60/62/63/64/65 mix 30/15/15/15/10/15;
        // small (<1.2) ids 55/62/64 at 50/30/20.
        // Flash/core at most one each, scale
        // clamp(visualDia/2.2,0.5,1.6) (probe: stock
        // CreateRandomExplosionFlash/Core(Transform,
        // scale=1, sim_speed=1) reflection-verified).
        public static float VisualDiameterM(float diaM)
        {
            if (diaM < 0.5f) return 0.5f;
            if (diaM > 3.5f) return 3.5f;
            return diaM;
        }
        public static int BurstTotal(float visualDiaM)
        {
            int n = (int)Math.Round(
                35.0 * VisualDiameterM(visualDiaM));
            if (n < 40) n = 40;
            if (n > 120) n = 120;
            return n;
        }
        public static int[] BurstIds()
        {
            return new[] { 55, 60, 62, 63, 64, 65 };
        }
        public static int[] BurstCounts(float visualDiaM)
        {
            float v = VisualDiameterM(visualDiaM);
            int total = BurstTotal(v);
            double[] mix = v < 1.2f
                ? new[] { 0.50, 0.0, 0.30, 0.0, 0.20, 0.0 }
                : new[] { 0.30, 0.15, 0.15, 0.15, 0.10,
                          0.15 };
            var counts = new int[6];
            var frac = new double[6];
            int assigned = 0;
            for (int i = 0; i < 6; i++)
            {
                double exact = total * mix[i];
                counts[i] = (int)Math.Floor(exact);
                frac[i] = exact - counts[i];
                assigned += counts[i];
            }
            while (assigned < total)
            {
                int best = -1; double bf = -1;
                for (int i = 0; i < 6; i++)
                    if (mix[i] > 0 && frac[i] > bf)
                    { bf = frac[i]; best = i; }
                counts[best]++; frac[best] = -1;
                assigned++;
            }
            return counts;
        }
        public static float FlashCoreScale(float visualDiaM)
        {
            float sc = VisualDiameterM(visualDiaM) / 2.2f;
            if (sc < 0.5f) sc = 0.5f;
            if (sc > 1.6f) sc = 1.6f;
            return sc;
        }
        // Building/clutch vanish burst + bound prop burst.
        public static float BuildingVisualDiaM(float maxDimM)
        {
            float v = maxDimM * 0.35f;
            if (v < 1.2f) v = 1.2f;
            if (v > 3.5f) v = 3.5f;
            return v;
        }
        public static float BoundVisualDiaM(float maxDimM)
        {
            float v = maxDimM * 1.2f;
            if (v < 1.2f) v = 1.2f;
            if (v > 3.5f) v = 3.5f;
            return v;
        }

        public static float DiameterM(float boundsMaxDimM,
            float explosionSize)
        {
            float d = boundsMaxDimM > 0f
                ? boundsMaxDimM
                : explosionSize * 2f;
            if (d <= 0f)
                d = 2f;
            if (d < 0.5f)
                d = 0.5f;
            if (d > 18f)
                d = 18f;
            return d;
        }

        // D3 fireball diameter: expl_size = size * scale * 2
        // (CreateObjectFireball), size = generic radius.
        public static float ExplScale(int flags)
        {
            int sz = flags & DF_EXPL_SIZE_MASK;
            if (sz == DF_EXPL_LARGE) return 1.6f;
            if (sz == DF_EXPL_MEDIUM) return 1.0f;
            return 0.5f;
        }

        public static float FireballDiameterM(float sizeD3,
            int flags, float boundsMaxDimM,
            float explosionSize)
        {
            if (sizeD3 > 0f)
            {
                float d = 2f * (sizeD3 * kScale)
                    * ExplScale(flags);
                if (d < 0.5f) d = 0.5f;
                if (d > 18f) d = 18f;
                return d;
            }
            return DiameterM(boundsMaxDimM, explosionSize);
        }

        // Blast ring radius inside-room = object size
        // (CreateObjectBlastRing), DAMAGE_RING_TIME 1.5 s.
        public static float RingRadiusM(float sizeD3,
            float diameterM)
        {
            float r = sizeD3 > 0f ? sizeD3 * kScale
                : diameterM * 0.5f;
            if (r < 0.4f) r = 0.4f;
            if (r > 9f) r = 9f;
            return r;
        }

        public static int DebrisCount(float diameterM)
        {
            int n = (int)Math.Round(diameterM * 2.0);
            if (n < 3) n = 3;
            if (n > 6) n = 6;
            return n;
        }

        public static float DebrisLifeS(float delayS)
        {
            return (delayS > 0f ? delayS : 0f) + kDebrisFadeS;
        }

        // Debris alpha: 0.9, fading in the last 0.8 s to 0.
        // Never opaque, never depth-writing (material side).
        public static float DebrisAlpha(float elapsedS,
            float lifeS)
        {
            if (lifeS <= 0f || elapsedS >= lifeS)
                return 0f;
            float fadeStart = lifeS - kDebrisFadeS;
            if (elapsedS <= fadeStart)
                return kDebrisAlpha0;
            float f = 1f - (elapsedS - fadeStart)
                / kDebrisFadeS;
            return kDebrisAlpha0 * (f < 0f ? 0f : f);
        }

        public static bool ShockwaveApplies(int flags,
            float impactSizeD3, float impactDamage)
        {
            return (flags & (DF_FIREBALL | DF_BREAKS_APART)) != 0
                && impactSizeD3 > 0f && impactDamage > 0f;
        }

        // KillObject roll over a row's outcomes; remainder =
        // default death (instant, kDefaultFlags).
        public static void RollOutcome(
            D3BotDeathData.Outcome[] outcomes,
            int roll1to100, float frac,
            out int flags, out float delayS,
            out bool isDefault)
        {
            flags = kDefaultFlags;
            delayS = 0f;
            isDefault = true;
            if (outcomes == null)
                return;
            int acc = 0;
            foreach (D3BotDeathData.Outcome oc in outcomes)
            {
                acc += oc.Probability;
                if (roll1to100 <= acc)
                {
                    float f = frac < 0f ? 0f
                        : (frac > 1f ? 1f : frac);
                    flags = oc.Flags;
                    delayS = oc.DelayMinS
                        + (oc.DelayMaxS - oc.DelayMinS) * f;
                    isDefault = false;
                    return;
                }
            }
        }

        private class DebrisSpec
        {
            public Mesh Mesh;
            public Material[] Materials;
            public Vector3 Pos;
            public Quaternion Rot;
            public Vector3 Scale;
            public float SizeM;
        }

        private class Frame
        {
            public int RobotId;
            public Vector3 Pos;
            public Quaternion Rot;
            public Vector3 Vel;
            public float BoundsM;
            public float ExplosionSize;
            public string Label;
            public string Gname;
            public D3BotDeathData.Row Row;
            public int Flags;
            public float DelayS;
            public bool IsDefault;
            public bool BarrelOwnsFireball;
            public int SuppressedAtStart;
            public List<DebrisSpec> Debris;
        }

        private class Pending
        {
            public Frame Frame;
            public float FinalAt;
            public float NextDelayFxAt;
            public int DelayFxCount;
        }

        private static readonly List<Frame> s_frames =
            new List<Frame>();
        private static readonly List<Pending> s_pending =
            new List<Pending>();
        private static int s_suppressedTotal;
        private static GameObject s_driverGo;

        private static int s_suppressDepth;
        private static int s_burstEmitDepth;
        internal static bool SuppressionActive
        {
            get
            {
                return s_frames.Count > 0
                    || s_suppressDepth > 0;
            }
        }
        // Suppression frame for bound Destroyable stock
        // ExplodeNow (props/switches double explosion:
        // stock particles + our burst). Caller brackets
        // prefix/postfix; burst emits bypass below.
        internal static void BeginSuppression()
        { s_suppressDepth++; }
        internal static void EndSuppression()
        {
            if (s_suppressDepth > 0) s_suppressDepth--;
        }
        internal static bool BurstEmitActive
        {
            get { return s_burstEmitDepth > 0; }
        }

        internal static void CountSuppressed(int n)
        {
            s_suppressedTotal += n;
        }

        private static float BoundsMaxDim(Robot robot,
            out List<DebrisSpec> debris)
        {
            debris = new List<DebrisSpec>();
            try
            {
                Renderer[] rends = robot
                    .GetComponentsInChildren<Renderer>(true);
                bool have = false;
                Bounds bb = new Bounds();
                var specs = new List<DebrisSpec>();
                foreach (Renderer r in rends)
                {
                    if (r == null || !r.enabled
                        || !r.gameObject.activeInHierarchy)
                        continue;
                    if (r.gameObject.name.StartsWith(
                            "D3StockHidden_"))
                        continue;
                    MeshRenderer mr = r as MeshRenderer;
                    if (mr == null
                        && !(r is SkinnedMeshRenderer))
                        continue;
                    if (!have)
                    {
                        bb = r.bounds;
                        have = true;
                    }
                    else
                        bb.Encapsulate(r.bounds);
                    if (mr != null)
                    {
                        MeshFilter mf = mr.GetComponent<
                            MeshFilter>();
                        if (mf != null && mf.sharedMesh != null
                            && mr.sharedMaterials != null
                            && mr.sharedMaterials.Length > 0)
                        {
                            specs.Add(new DebrisSpec
                            {
                                Mesh = mf.sharedMesh,
                                Materials = mr.sharedMaterials,
                                Pos = mr.transform.position,
                                Rot = mr.transform.rotation,
                                Scale = mr.transform.lossyScale,
                                SizeM = Mathf.Max(r.bounds.size.x,
                                    Mathf.Max(r.bounds.size.y,
                                        r.bounds.size.z)),
                            });
                        }
                    }
                }
                specs.Sort((a, b) =>
                    b.SizeM.CompareTo(a.SizeM));
                debris = specs;
                if (!have)
                    return 0f;
                return Mathf.Max(bb.size.x,
                    Mathf.Max(bb.size.y, bb.size.z));
            }
            catch
            {
                return 0f;
            }
        }

        internal static void BeginDeath(Robot robot)
        {
            if (robot == null)
                return;
            bool guide = robot.robot_type
                == EnemyType.GUIDEBOT;
            if (!ShouldConvert(
                    D3UpgradeScreen.IsD3Level(), guide,
                    robot.m_is_boss))
            {
                if (D3UpgradeScreen.IsD3Level())
                    Debug.Log(kTag + " excluded "
                        + robot.robot_type
                        + " guide=" + guide
                        + " bossStage=" + robot.m_is_boss
                        + " (stock death stands)");
                return;
            }
            List<DebrisSpec> debris;
            float maxDim = BoundsMaxDim(robot, out debris);
            string gname = D3BotRadius.GnameFor(robot);
            D3BotDeathData.Row row = null;
            if (!string.IsNullOrEmpty(gname))
                D3BotDeathData.ByGname.TryGetValue(
                    gname, out row);
            int flags;
            float delay;
            bool isDefault;
            RollOutcome(row != null ? row.Outcomes : null,
                UnityEngine.Random.Range(1, 101),
                UnityEngine.Random.value,
                out flags, out delay, out isDefault);
            Vector3 vel = Vector3.zero;
            try
            {
                Rigidbody rb = robot.GetComponent<Rigidbody>();
                if (rb != null)
                    vel = rb.velocity;
            }
            catch { }
            s_frames.Add(new Frame
            {
                RobotId = robot.GetInstanceID(),
                Pos = robot.transform.position,
                Rot = robot.transform.rotation,
                Vel = vel,
                BoundsM = maxDim,
                ExplosionSize = robot.m_explosion_size,
                Label = !string.IsNullOrEmpty(gname)
                    ? gname : robot.robot_type.ToString(),
                Gname = gname,
                Row = row,
                Flags = flags,
                DelayS = delay,
                IsDefault = isDefault,
                BarrelOwnsFireball =
                    BarrelBlast.HasRobotDeathFireball(robot),
                SuppressedAtStart = s_suppressedTotal,
                Debris = debris,
            });
        }

        internal static void EndDeath(Robot robot)
        {
            if (s_frames.Count == 0)
                return;
            Frame frame = s_frames[s_frames.Count - 1];
            if (robot != null
                && frame.RobotId != robot.GetInstanceID())
                return;
            s_frames.RemoveAt(s_frames.Count - 1);
            int suppressed = s_suppressedTotal
                - frame.SuppressedAtStart;
            float diameter = FireballDiameterM(
                frame.Row != null ? frame.Row.SizeD3 : 0f,
                frame.Flags, frame.BoundsM,
                frame.ExplosionSize);
            int sparks = SparkCount(diameter);
            int debrisN = SpawnDebris(frame, diameter,
                frame.DelayS);
            if (frame.BarrelOwnsFireball)
            {
                // BarrelBlast robot: ONE burst total
                // (BlastBound), debris here, no second
                // burst/sparks (Dec 27 flight2).
                Debug.Log(kTag + " " + frame.Label
                    + " diameter=" + diameter.ToString("0.0")
                    + "m debris=" + debrisN
                    + " suppressed=" + suppressed
                    + " burst=BarrelBlast-one flags=0x"
                    + frame.Flags.ToString("X"));
                return;
            }
            if (frame.DelayS > 0.05f)
            {
                s_pending.Add(new Pending
                {
                    Frame = frame,
                    FinalAt = Time.time + frame.DelayS,
                    NextDelayFxAt = Time.time + 0.25f,
                });
                EnsureDriver();
                Debug.Log(kTag + " " + frame.Label
                    + " dying delay="
                    + frame.DelayS.ToString("0.00")
                    + "s flags=0x" + frame.Flags.ToString("X")
                    + " diameter=" + diameter.ToString("0.0")
                    + "m debris=" + debrisN
                    + " suppressed=" + suppressed
                    + " default=" + frame.IsDefault
                    + " unknown=" + (frame.Row == null));
                return;
            }
            FinalExplode(frame, diameter, sparks, debrisN,
                suppressed);
        }

        private static void FinalExplode(Frame frame,
            float diameter, int sparks, int debrisN,
            int suppressed)
        {
            // DF_FIREBALL unset = no burst (D3 death
            // data retained; art is Overload now).
            bool fireball = (frame.Flags & DF_FIREBALL) != 0;
            int burst = 0;
            if (fireball)
                burst = SpawnOverloadBurst(frame.Pos,
                    frame.Rot, diameter, frame.Label);
            bool ring = (frame.Flags & DF_BLAST_RING) != 0;
            bool shock = frame.Row != null
                && ShockwaveApplies(frame.Flags,
                    frame.Row.ImpactSizeD3,
                    frame.Row.ImpactDamage);
            if (shock)
                BarrelBlast.StartWaveInternal(frame.Pos, null,
                    frame.Row.ImpactSizeD3 * kScale,
                    frame.Row.ImpactTimeS,
                    frame.Row.ImpactDamage,
                    frame.Row.ImpactDamage,
                    frame.Label + " death");
            int smokePuffs = 0;
            Debug.Log(kTag + " " + frame.Label
                + " diameter=" + diameter.ToString("0.0")
                + "m sparks=" + sparks
                + " debris=" + debrisN
                + " fireball=" + fireball
                + " ring=" + ring
                + " shockwave=" + shock
                + (shock
                    ? " impactR="
                        + (frame.Row.ImpactSizeD3 * kScale)
                            .ToString("0.0")
                        + "m dmg="
                        + frame.Row.ImpactDamage.ToString("0")
                    : "")
                + " burst=" + burst
                + " delay=" + frame.DelayS.ToString("0.00")
                + " flags=0x" + frame.Flags.ToString("X")
                + " default=" + frame.IsDefault
                + " unknown=" + (frame.Row == null)
                + " suppressed=" + suppressed);
        }

        private static readonly HashSet<int>
            s_probedIds = new HashSet<int>();
        private static readonly HashSet<int>
            s_droppedIds = new HashSet<int>();

        // Probe stock particle prefab blend/ZWrite/
        // lifetime/radius once per id; drop failing
        // ids (opaque blend, ZWrite on, lifetime >3 s,
        // missing prefab/system). Reflection for
        // particle_prefabs (field accessibility is not
        // in the decompile contract).
        private static bool ProbeBurstId(int id)
        {
            if (s_probedIds.Contains(id))
                return !s_droppedIds.Contains(id);
            s_probedIds.Add(id);
            string why = null;
            string detail = "";
            try
            {
                object psm = ParticleManager.psm[0];
                System.Reflection.FieldInfo fi = psm
                    .GetType().GetField("particle_prefabs",
                        System.Reflection.BindingFlags.Public
                        | System.Reflection.BindingFlags
                            .NonPublic
                        | System.Reflection.BindingFlags
                            .Instance);
                GameObject[] prefabs = fi == null ? null
                    : fi.GetValue(psm) as GameObject[];
                GameObject prefab = prefabs != null
                    && id >= 0 && id < prefabs.Length
                    ? prefabs[id] : null;
                if (prefab == null)
                    why = "no prefab";
                else
                {
                    ParticleSystem ps = prefab
                        .GetComponentInChildren
                            <ParticleSystem>(true);
                    if (ps == null)
                        why = "no ParticleSystem";
                    else
                    {
                        float life = ps.main.startLifetime
                            .constantMax;
                        float size = ps.main.startSize
                            .constantMax;
                        float radius = ps.shape.radius;
                        detail = "life=" + life.ToString(
                                "0.00")
                            + "s size=" + size.ToString(
                                "0.00")
                            + " radius=" + radius.ToString(
                                "0.00");
                        if (life > 3.0f)
                            why = "lifetime>3s";
                        ParticleSystemRenderer rend = ps
                            .GetComponent
                                <ParticleSystemRenderer>();
                        Material mat = rend == null ? null
                            : rend.sharedMaterial;
                        if (mat != null)
                        {
                            detail += " shader="
                                + mat.shader.name
                                + " queue="
                                + mat.renderQueue;
                            if (mat.HasProperty("_ZWrite"))
                            {
                                float zw = mat.GetFloat(
                                    "_ZWrite");
                                detail += " zwrite=" + zw;
                                if (zw > 0.5f)
                                    why = "ZWrite on";
                            }
                            if (mat.HasProperty("_SrcBlend")
                                && mat.HasProperty(
                                    "_DstBlend"))
                            {
                                float src = mat.GetFloat(
                                    "_SrcBlend");
                                float dst = mat.GetFloat(
                                    "_DstBlend");
                                detail += " blend=" + src
                                    + "/" + dst;
                                // One/Zero = opaque.
                                if (src == 1f && dst == 0f)
                                    why = "opaque blend";
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                why = "probe failed: " + ex.Message;
            }
            if (why != null)
            {
                s_droppedIds.Add(id);
                Debug.Log(kTag + " burst probe id " + id
                    + " DROPPED (" + why + ") " + detail);
                return false;
            }
            Debug.Log(kTag + " burst probe id " + id
                + " ok " + detail);
            return true;
        }

        // One Overload explosion burst. flashCore =
        // at most one stock flash + one core.
        internal static int SpawnOverloadBurst(
            Vector3 pos, Quaternion rot, float visualDiaM,
            string label, bool flashCore = true)
        {
            float v = VisualDiameterM(visualDiaM);
            int[] ids = BurstIds();
            int[] counts = BurstCounts(v);
            int emitted = 0;
            s_burstEmitDepth++;
            try
            {
                for (int i = 0; i < ids.Length; i++)
                {
                    if (counts[i] <= 0) continue;
                    if (!ProbeBurstId(ids[i]))
                        continue;
                    ParticleManager.psm[0]
                        .StartAndEmitParticleInstant(
                            ids[i], pos, rot, counts[i]);
                    emitted += counts[i];
                }
                if (flashCore)
                {
                    var go = new GameObject(
                        "OverloadBurst_" + label);
                    go.transform.position = pos;
                    go.transform.rotation = rot;
                    float sc = FlashCoreScale(v);
                    ExplosionManager
                        .CreateRandomExplosionFlash(
                            go.transform, sc, 1f);
                    ExplosionManager
                        .CreateRandomExplosionCore(
                            go.transform, sc, 1f);
                    UnityEngine.Object.Destroy(go);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " burst failed (fail "
                    + "open): " + ex.Message);
            }
            finally { s_burstEmitDepth--; }
            Debug.Log(kTag + " overload burst " + label
                + " visualDia=" + v.ToString("0.0")
                + "m emitted=" + emitted + "/"
                + BurstTotal(v) + " flashCore="
                + flashCore + " scale="
                + FlashCoreScale(v).ToString("0.00"));
            return emitted;
        }

        private static void SpawnSparks(Vector3 pos,
            Quaternion rot, int total)
        {
            try
            {
                int main = SparkMainCount(total);
                ParticleManager.psm[0]
                    .StartAndEmitParticleInstant(
                        kSparkIdMain, pos, rot, main);
                if (total - main > 0)
                    ParticleManager.psm[0]
                        .StartAndEmitParticleInstant(
                            kSparkIdTrail, pos, rot,
                            total - main);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " sparks failed (fail open): "
                    + ex.Message);
            }
        }

        // Breaks-apart debris: largest graft submeshes,
        // transparent alpha clones (queue 3000, ZWrite off
        // in the Particles/Alpha Blended shader), velocity
        // + spin, fade in the last 0.8 s. No colliders.
        private static int SpawnDebris(Frame frame,
            float diameter, float delayS)
        {
            if ((frame.Flags & DF_BREAKS_APART) == 0
                && !frame.BarrelOwnsFireball)
                return 0;
            if (frame.Debris == null
                || frame.Debris.Count == 0)
                return 0;
            Shader alpha = PocPreload.ShaderFor(
                "Particles/Alpha Blended");
            int want = DebrisCount(diameter);
            int n = Math.Min(want, frame.Debris.Count);
            float life = DebrisLifeS(delayS);
            int spawned = 0;
            for (int i = 0; i < n; i++)
            {
                DebrisSpec spec = frame.Debris[i];
                try
                {
                    var go = new GameObject(
                        "D3DeathDebris_" + frame.Label);
                    go.transform.position = spec.Pos;
                    go.transform.rotation = spec.Rot;
                    go.transform.localScale = spec.Scale;
                    var mf = go.AddComponent<MeshFilter>();
                    mf.sharedMesh = spec.Mesh;
                    var mr = go.AddComponent<MeshRenderer>();
                    var mats = new Material[
                        spec.Materials.Length];
                    for (int m = 0; m < mats.Length; m++)
                    {
                        Material src = spec.Materials[m];
                        Material clone = src != null
                            ? new Material(src)
                            : new Material(alpha);
                        if (alpha != null)
                        {
                            Texture tex = clone.mainTexture;
                            clone.shader = alpha;
                            clone.mainTexture = tex;
                        }
                        clone.renderQueue =
                            kQueueTransparent;
                        if (clone.HasProperty("_TintColor"))
                            clone.SetColor("_TintColor",
                                new Color(0.5f, 0.5f, 0.5f,
                                    kDebrisAlpha0 * 0.5f));
                        mats[m] = clone;
                    }
                    mr.sharedMaterials = mats;
                    mr.sortingOrder = kSortDebris;
                    mr.shadowCastingMode = UnityEngine
                        .Rendering.ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    var driver = go.AddComponent<
                        D3DeathDebrisDriver>();
                    Vector3 dir = (spec.Pos - frame.Pos);
                    if (dir.sqrMagnitude < 0.01f)
                        dir = UnityEngine.Random
                            .insideUnitSphere;
                    driver.Begin(
                        frame.Vel * 0.5f
                            + dir.normalized
                                * UnityEngine.Random
                                    .Range(1.0f, 2.5f)
                            + Vector3.up
                                * UnityEngine.Random
                                    .Range(0.2f, 1.0f),
                        UnityEngine.Random.insideUnitSphere
                            * 180f,
                        life, mats);
                    spawned++;
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " debris piece failed"
                        + " (fail open): " + ex.Message);
                }
            }
            return spawned;
        }

        private static void EnsureDriver()
        {
            if (s_driverGo != null)
                return;
            s_driverGo = new GameObject("D3BotDeathDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driverGo);
            s_driverGo.AddComponent<D3BotDeathTicker>();
        }

        internal static void Tick()
        {
            for (int i = s_pending.Count - 1; i >= 0; i--)
            {
                Pending p = s_pending[i];
                Frame frame = p.Frame;
                if (Time.time >= p.FinalAt)
                {
                    s_pending.RemoveAt(i);
                    float diameter = FireballDiameterM(
                        frame.Row != null
                            ? frame.Row.SizeD3 : 0f,
                        frame.Flags, frame.BoundsM,
                        frame.ExplosionSize);
                    FinalExplode(frame, diameter,
                        SparkCount(diameter),
                        DebrisCount(diameter), 0);
                    continue;
                }
                if (Time.time < p.NextDelayFxAt)
                    continue;
                p.NextDelayFxAt = Time.time + 0.25f;
                p.DelayFxCount++;
                try
                {
                    if ((frame.Flags & DF_DELAY_SPARKS) != 0)
                        ParticleManager.psm[0]
                            .StartAndEmitParticleInstant(
                                kSparkIdMinor, frame.Pos,
                                frame.Rot, 6);
                    if (((frame.Flags & DF_DELAY_SMOKES) != 0
                        || (frame.Flags
                            & DF_DELAY_FIREBALL) != 0)
                        && p.DelayFxCount % 2 == 0)
                        SpawnOverloadBurst(frame.Pos,
                            frame.Rot, 1.0f,
                            frame.Label + "-dying",
                            flashCore: false);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " delay fx failed"
                        + " (fail open): " + ex.Message);
                }
            }
        }
    }

    internal class D3BotDeathTicker : MonoBehaviour
    {
        private void Update()
        {
            try { D3BotDeath.Tick(); }
            catch (Exception ex)
            {
                Debug.Log("[D3BotDeath] tick failed: "
                    + ex.Message);
            }
        }
    }

    internal class D3DeathDebrisDriver : MonoBehaviour
    {
        private Vector3 m_vel;
        private Vector3 m_spin;
        private float m_born, m_life;
        private Material[] m_mats;

        internal void Begin(Vector3 vel, Vector3 spinDegPerS,
            float lifeS, Material[] mats)
        {
            m_vel = vel;
            m_spin = spinDegPerS;
            m_life = lifeS;
            m_mats = mats;
            m_born = Time.time;
        }

        private void Update()
        {
            float elapsed = Time.time - m_born;
            if (elapsed >= m_life)
            {
                Destroy(gameObject);
                return;
            }
            float dt = Time.deltaTime;
            m_vel += Vector3.down * 2.0f * dt;
            m_vel *= (1f - 0.6f * dt);
            transform.position += m_vel * dt;
            transform.Rotate(m_spin * dt, Space.World);
            float alpha = D3BotDeath.DebrisAlpha(
                elapsed, m_life);
            if (m_mats != null)
                foreach (Material m in m_mats)
                    if (m != null
                        && m.HasProperty("_TintColor"))
                        m.SetColor("_TintColor",
                            new Color(0.5f, 0.5f, 0.5f,
                                alpha * 0.5f));
        }
    }

    [HarmonyPatch(typeof(Robot), "ExplodeNow")]
    public class Robot_ExplodeNow_D3BotDeath
    {
        static void Prefix(Robot __instance)
        {
            try { D3BotDeath.BeginDeath(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[D3BotDeath] begin failed"
                    + " (fail open): " + ex.Message);
            }
        }

        static Exception Finalizer(Exception __exception,
            Robot __instance)
        {
            try { D3BotDeath.EndDeath(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[D3BotDeath] end failed"
                    + " (fail open): " + ex.Message);
            }
            return __exception;
        }
    }

    [HarmonyPatch(typeof(ParticleSubManager),
        "StartAndEmitParticleInstant")]
    public class ParticleSubManager_InstantEmit_D3BotDeath
    {
        static bool Prefix(int pp_idx, int emit_count)
        {
            if (!D3BotDeath.BurstEmitActive
                && D3BotDeath.SuppressionActive
                && D3BotDeath.SuppressInstantEmitId(pp_idx))
            {
                D3BotDeath.CountSuppressed(emit_count);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(ParticleSubManager),
        "StartAndEmitParticle")]
    public class ParticleSubManager_Emit_D3BotDeath
    {
        static bool Prefix(int pp_idx, int emit_count,
            ref ParticleElement __result)
        {
            if (D3BotDeath.SuppressionActive
                && D3BotDeath.SuppressEmitId(pp_idx))
            {
                D3BotDeath.CountSuppressed(emit_count);
                __result = null;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(ParticleSubManager),
        "StartParticleInstant")]
    public class ParticleSubManager_Instant_D3BotDeath
    {
        static bool Prefix(int pp_idx)
        {
            if (D3BotDeath.SuppressionActive
                && D3BotDeath.SuppressInstantParticleId(pp_idx))
            {
                D3BotDeath.CountSuppressed(1);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(ExplosionManager),
        "CreateRandomExplosionFlash")]
    public class ExplosionManager_Flash_D3BotDeath
    {
        static bool Prefix()
        {
            if (D3BotDeath.BurstEmitActive
                || !D3BotDeath.SuppressionActive)
                return true;
            D3BotDeath.CountSuppressed(1);
            return false;
        }
    }

    [HarmonyPatch(typeof(ExplosionManager),
        "CreateRandomExplosionCore",
        new Type[] { typeof(Transform), typeof(float),
            typeof(float) })]
    public class ExplosionManager_Core_D3BotDeath
    {
        static bool Prefix()
        {
            if (D3BotDeath.BurstEmitActive
                || !D3BotDeath.SuppressionActive)
                return true;
            D3BotDeath.CountSuppressed(1);
            return false;
        }
    }

    [HarmonyPatch(typeof(ExplosionManager),
        "CreateExitExplosion2")]
    public class ExplosionManager_Exit_D3BotDeath
    {
        static bool Prefix()
        {
            if (D3BotDeath.BurstEmitActive
                || !D3BotDeath.SuppressionActive)
                return true;
            D3BotDeath.CountSuppressed(1);
            return false;
        }
    }

    [HarmonyPatch(typeof(DebrisManager),
        "AssignDebrisPropsExecute")]
    public class DebrisManager_Execute_D3BotDeath
    {
        static void Prefix(ref DebrisType dt)
        {
            if (D3BotDeath.SuppressionActive)
                dt = DebrisType.INSTANT_DISAPPEAR;
        }
    }

    [HarmonyPatch(typeof(DebrisManager),
        "ShatterPieceEffect")]
    public class DebrisManager_Shatter_D3BotDeath
    {
        static bool Prefix()
        {
            if (D3BotDeath.BurstEmitActive
                || !D3BotDeath.SuppressionActive)
                return true;
            D3BotDeath.CountSuppressed(1);
            return false;
        }
    }
}
