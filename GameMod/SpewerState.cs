using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Spewer on/off consumer (Wave 2C/3, Dec 14, 2026): the
    // sidecar spewers[] section carries Dallas
    // aTurnOnSpew/aTurnOffSpew state per spewer object. This
    // consumer claims the steam carrier particle system at
    // each consumer-active spewer position, applies the
    // initial state (L1 steam: on at level start, as today;
    // L2 acid-vat spewers: off until their event), and
    // toggles emission when an on/off event is observed on
    // the same routes LevelGoals uses (trigger touch /
    // trigger-face proximity / object damage / object
    // proximity). Flame-jet spewers ARE claimed here since
    // Dec 24 2026 (visual layer claims the .sp jet carrier,
    // damaging layer spawns its own system); the stock
    // SCRIPT DEACTIVATE wiring still deactivates the jet
    // GOs on the fire switches, but emission state here is
    // what the player sees, so FireDamage gates on THIS
    // state (Dec 27 2026), not on jet activeSelf.
    //
    // Guard rule (Dec 27 2026, L1 fire room): an event
    // whose Dallas guard reads user flags/vars is NEVER
    // toggled by route observation -- Observe cannot
    // evaluate Dallas state, and proximity to one fire
    // switch is not the weapon-collide + both-flags guard
    // D3 requires. ScriptState executes those spew_on/
    // spew_off actions with guard_conditions evaluated
    // and calls SetScriptState handle-exact. Unguarded
    // events (trap trigger, steam) still observe as
    // before. Dec 26 S1: save/load reapplies the
    // recorded SpewStates (ScriptState.ReapplyPhysicalStates)
    // over the initial state. Fail-open: no bound
    // sidecar / no active spewers / no carrier found leaves
    // the always-on carriers exactly as today and logs why.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelSpewerState)]
    public class GameplayManager_StartLevel_SpewerState
    {
        static void Postfix()
        {
            try { SpewerState.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[SpewerState] StartLevel postfix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    // Steam material cache (Dec 20): mat_steam_white/black
    // (real D3 smokepuff/black_smoke frames) live in the poc
    // bundle, which PostLoadCleanup's body unloads -- load
    // them in a Prefix while the bundle is still loaded
    // (BotWeapons/LaserLookSound pattern). Fail-open: no
    // material = carrier keeps the poc soft-particle look.
    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    public class UserLevelLoader_PostLoadCleanup_SpewerState
    {
        static void Prefix()
        {
            try { SpewerState.LoadSteamMaterials(); }
            catch (Exception ex)
            {
                Debug.Log("[SpewerState] material cache " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(TriggerBase), "OnTrigger")]
    public class TriggerBase_OnTrigger_SpewerState
    {
        static void Prefix(TriggerBase __instance, Collider other,
            bool ___m_has_triggered)
        {
            try
            {
                SpewerState.OnTriggerPrefix(__instance, other,
                    ___m_has_triggered);
            }
            catch (Exception ex)
            {
                Debug.Log("[SpewerState] trigger prefix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    [HarmonyPriority(789)]
    public class Destroyable_ApplyDamage_SpewerState
    {
        static void Prefix(Destroyable __instance)
        {
            try { SpewerState.OnDestroyableDamage(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[SpewerState] damage prefix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    public static class SpewerState
    {
        private const float kTriggerRadius = 3.0f;
        private const float kObjectRadius = 2.5f;
        private const float kProximityRadius = 3.5f;
        private const float kClaimRadius = 1.5f;

        // Pure state decision (offline-verifier driven):
        // applying an event to a spewer already in that
        // state is a no-op (Dallas turn-on of a running
        // spew restarts it in D3; emission toggling here
        // is idempotent by design so repeated route
        // observations cannot flicker the carrier).
        internal static bool ShouldToggle(bool currentOn,
            bool eventOn)
        {
            return currentOn != eventOn;
        }

        // Pure guard/route decision (offline-verifier
        // driven, Dec 27 2026): may route observation
        // toggle an event with this Dallas guard text?
        // Guards reading qUserFlag/qUserVar need Dallas
        // state Observe does not have -- ScriptState owns
        // those actions (guard_conditions evaluated,
        // SetScriptState handle-exact). A player-weapon
        // collide guard can only be observed by an actual
        // object_damage route, never by proximity. All
        // other guards (unguarded, qObjType actor entry,
        // timer ids) observe exactly as before.
        internal static bool ObservationAllowed(
            string guardText, string routeKind)
        {
            if (string.IsNullOrEmpty(guardText))
                return true;
            string g = guardText.Trim();
            if (g == "1" || g == "true" || g == "True")
                return true;
            if (g.Contains("qUserFlag") ||
                g.Contains("qUserVar"))
                return false;
            if (g.Contains("qObjIsPlayerWeapon") &&
                routeKind != "object_damage")
                return false;
            return true;
        }

        // Pure damage-gate decision (Dec 27 2026): when
        // fire spewer states are tracked at the jets, the
        // zone is live iff any of them is ON -- the same
        // state that drives the visible flames. Jet
        // activeSelf is only the fallback for levels /
        // sidecars with no tracked fire spewers (the jet
        // GO stays active from load until the stock
        // DEACTIVATE wiring fires, so it does NOT track
        // flames-off before the trap or after a switch
        // proximity toggle).
        internal static bool FireZoneLive(
            bool hasTrackedFire, bool anyFireOn,
            bool anyJetActive)
        {
            return hasTrackedFire ? anyFireOn
                : anyJetActive;
        }

        // FireDamage query: are fire spewer states
        // tracked within radius of center, and is any
        // ON? Returns false when none are tracked there
        // (caller falls back to jet activeSelf).
        internal static bool TryGetFireStateNear(
            Vector3 center, float radius, out bool anyOn)
        {
            anyOn = false;
            bool tracked = false;
            foreach (State state in s_states)
            {
                if (!state.Record.Fire)
                    continue;
                if (Vector3.Distance(state.Record.Pos,
                        center) > radius)
                    continue;
                tracked = true;
                if (state.On)
                    anyOn = true;
            }
            return tracked;
        }

        private class State
        {
            public D3Sidecar.SpewerRecord Record;
            // Scripted on/off (Dallas/route/expiry). The
            // FPS slice B distance gate never writes
            // this; FireZoneLive/TryGetFireStateNear
            // read it exactly as before.
            public bool On;
            // FPS slice B gate decision (ranked 4):
            // effective emission = On AND GateNear.
            public bool GateNear = true;
            public List<ParticleSystem> Carriers =
                new List<ParticleSystem>();
            // Dec 27 2026 panel C: hero fireball billboard
            // layer for spawned-only fire spewers.
            public SpewerHeroDriver Hero;
            // D3 spew_life expiry (Time.time); -1 = infinite.
            public float ExpiresAt = -1f;
        }

        // Dec 20 steam tuning: D3 aTurnOnSpew args -> carrier.
        // L1 is exempt: Jason measured its density in flight
        // (BlackSteamDouble black x2 / white /4) against the
        // poc plume shape; D3-true shape there needs a flight
        // A/B first (named earmark). Every other level gets
        // D3 rate/life/size/speed/gravity + real D3 texture.
        private const string kMeasuredSteamLevel =
            "d3_sp_level01";
        private const float kD3Scale = 0.20f; // converter scale
        private const int kMaxParticlesPerVent = 64; // perf
        private const float kMaxRatePerVent = 60f; // perf
        private const int kPfGravity = 0x80;
        private static Material s_matSteamWhite;
        private static Material s_matSteamBlack;
        private static Material s_matFire;
        private static Material s_matPocParticle;
        private static string s_lastFireMat;
        private static Vector3 s_lastFireAxis;

        // Dec 24 2026 flight fix: spawned fire axis is the
        // D3 fvec, never hardcoded up (L7 down / L8/L12
        // sideways are authored D3 data) and never identity
        // +Z (the sideways bug: cone emits along local +Z,
        // fresh GameObject rotation is identity). Missing
        // fvec aims up + loud earmark at spawn, not sideways.
        internal static Vector3 FireAxisFor(
            D3Sidecar.SpewerRecord rec)
        {
            if (rec != null && rec.HasFvec &&
                rec.Fvec.sqrMagnitude > 0.25f)
                return rec.Fvec.normalized;
            return Vector3.up;
        }
        // Dressed like our mine_3 jets (poc census Dec 24:
        // cone 8 deg / radius 0.5, orange gradient, size
        // curve 1.0->1.3->0.9, mat_poc_particle). Dallas
        // rate/size/speed/life stay. Earmark: D3 explosion
        // frame animation (redfire_0.._5) needs a poc sheet;
        // poc rebuild unsafe, soft-particle layer is Jason's
        // "add to ours" look, not explosion fidelity.
        internal const float kFireConeAngle = 8f;
        internal const float kFireConeRadius = 0.5f;
        // Dec 27 2026 panel C (Jason approved): two-layer
        // SpawnFire. Bad control was one soft-disc system
        // at Dallas rate/size, alpha 0.85-0.90 full to 70%
        // life, invented buoyancy gravityModifier -0.35 --
        // the L5 tower cotton discs. Panel C: dense L1
        // soft base + D3 ExplosionAA/BB saturate hero
        // billboards at Dallas interval/life, alpha fade
        // after half-life, gravity 0 unless PF_GRAVITY.
        // Hero alpha trial 0.42 (tune 0.35-0.55 by engine
        // frames): D3 FIREBALL_ALPHA 0.9 blows to white
        // when ~27 saturate frames stack in one column;
        // delivered transparency beats input fidelity.
        // CC/DD/E frames (effect 2/3/4) need a poc
        // rebuild -- AA sibling staged, named earmark.
        internal const float kHeroAlphaTrial = 0.42f;
        internal static string FireMaterialPreference()
        {
            return "mat_poc_particle";
        }

        // Pure math (verifier reflection): base rate
        // ~45/s scaled to footprint (blob diameter m).
        public static float FireBaseRate(float sizeM)
        {
            return Mathf.Clamp(30f * sizeM, 25f, 75f);
        }

        // Pure math: base particle size scale on the
        // 0.9-1.8 m L1 footprint.
        public static float FireBaseSizeScale(float sizeM)
        {
            return Mathf.Clamp(sizeM / 2.5f, 0.55f, 1.15f);
        }

        // Pure math: hero quad metres. D3 draws blob
        // size x1.8 (L5: 5.4 m); panel C render delivered
        // 4.2 m at L5 size, so x1.4 trial.
        public static float HeroQuadM(float sizeM)
        {
            return sizeM * 1.4f;
        }

        // Pure math: D3 val curve (1 to half-life, then
        // linear to 0) x trial alpha.
        public static float HeroAlpha(float normTime)
        {
            float val = normTime < 0.5f ? 1f
                : Mathf.Max(0f, 1f - (normTime - 0.5f) * 2f);
            return kHeroAlphaTrial * val;
        }

        // Pure math: effect_type -> poc frame set.
        // 0 MED_EXPLOSION2 = ExplosionAA exact;
        // 1 SMALL_EXPLOSION2 = ExplosionBB exact;
        // 2 CC / 3 DD / 4 E -> AA (poc earmark).
        public static string HeroSetForEffect(int effect)
        {
            return effect == 1 ? "bb" : "aa";
        }

        // Pure math: gravityModifier, D3 PF_GRAVITY only.
        public static float FireGravityFor(int physFlags)
        {
            return (physFlags & kPfGravity) != 0
                ? 0.66f : 0f;
        }

        internal static void LoadSteamMaterials()
        {
            foreach (AssetBundle bundle in
                AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                if (s_matSteamWhite == null)
                    s_matSteamWhite =
                        bundle.LoadAsset<Material>(
                            "mat_steam_white");
                if (s_matSteamBlack == null)
                    s_matSteamBlack =
                        bundle.LoadAsset<Material>(
                            "mat_steam_black");
                if (s_matPocParticle == null)
                    s_matPocParticle =
                        bundle.LoadAsset<Material>(
                            "mat_poc_particle");
                // Dec 24 2026 fire spewers: real flame
                // material if poc carries it.
                if (s_matFire == null)
                    foreach (string fireName in new[]
                        { "mat_weaponfx_redfire_0",
                          "mat_weaponfx_redfire",
                          "mat_blast_ring_fire" })
                    {
                        s_matFire =
                            bundle.LoadAsset<Material>(
                                fireName);
                        if (s_matFire != null) break;
                    }
            }
            if (s_matSteamWhite != null ||
                s_matSteamBlack != null)
                Debug.Log("[SpewerState] steam materials " +
                    "cached: white=" +
                    (s_matSteamWhite != null) + " black=" +
                    (s_matSteamBlack != null));
        }

        // Pure tuning math (offline-verifier mirror):
        // rate = 1/interval capped; cap = ceil(rate*life)+2
        // capped; size/speed D3 units x0.20.
        internal static void TuningFor(
            D3Sidecar.SpewerRecord rec, out float rate,
            out int cap, out float sizeM, out float speedM)
        {
            rate = Mathf.Min(1f / rec.BlobIntervalS,
                kMaxRatePerVent);
            cap = Mathf.Min(
                Mathf.CeilToInt(rate * rec.BlobLifetimeS) + 2,
                kMaxParticlesPerVent);
            sizeM = rec.BlobSizeD3 * kD3Scale;
            speedM = rec.BlobSpeedD3 * kD3Scale;
        }

        private static readonly List<State> s_states =
            new List<State>();
        private static GameObject s_driver;

        internal static void StartLevel()
        {
            s_states.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Spewers.Count == 0)
            {
                Debug.Log("[SpewerState] no bound sidecar " +
                    "spewers; steam carriers always-on as " +
                    "today.");
                return;
            }
            ParticleSystem[] systems =
                UnityEngine.Object.FindObjectsOfType<
                    ParticleSystem>();
            string levelName = null;
            try { levelName = GameplayManager.Level.FileName; }
            catch (Exception) { }
            bool measuredLevel = levelName != null &&
                levelName.ToLowerInvariant() ==
                    kMeasuredSteamLevel;
            // Distinct claim (Dec 20): co-located streams
            // (LTdeadspew x3) each need their own carrier;
            // the old nearest-wins claim stacked them all on
            // one system and left the rest untoggled.
            var claimed = new HashSet<ParticleSystem>();
            int active = 0;
            int tuned = 0;
            int totalCap = 0;
            foreach (D3Sidecar.SpewerRecord rec in data.Spewers)
            {
                if (!rec.ConsumerActive)
                    continue;
                active++;
                var state = new State
                {
                    Record = rec,
                    On = rec.InitialOn,
                };
                ParticleSystem best = null;
                float bestDist = float.MaxValue;
                foreach (ParticleSystem ps in systems)
                {
                    if (ps == null || claimed.Contains(ps))
                        continue;
                    float d = Vector3.Distance(
                        ps.transform.position, rec.Pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = ps;
                    }
                }
                if (best != null && bestDist <= kClaimRadius)
                {
                    claimed.Add(best);
                    state.Carriers.Add(best);
                    if (!measuredLevel && rec.HasTuning)
                    {
                        TuneCarrier(best, rec);
                        tuned++;
                        float r; int c; float sz; float sp;
                        TuningFor(rec, out r, out c,
                            out sz, out sp);
                        totalCap += c;
                    }
                    Debug.Log("[SpewerState] claimed carrier " +
                        best.gameObject.name + " for " +
                        rec.ObjectName + " at " +
                        bestDist.ToString("F2") + " m, " +
                        "initial " + (state.On ? "ON" : "OFF") +
                        (rec.Fire
                            ? " [carrier-present gate: claimed " +
                              "jet untouched, no panel-C spawn]"
                            : ""));
                }
                else if (rec.Spark)
                {
                    // Dec 26 fixall slice B: COOL_SPARK has
                    // no .sp carrier; spawn a spark particle
                    // system at the Dallas position.
                    ParticleSystem ps = SpawnSpark(rec);
                    if (ps != null)
                    {
                        state.Carriers.Add(ps);
                        tuned++;
                        Debug.Log("[SpewerState] spawned " +
                            "spark spewer " + rec.ObjectName +
                            " effect " + rec.EffectType +
                            " initial " +
                            (state.On ? "ON" : "OFF") + ".");
                    }
                }
                else if (rec.Fire)
                {
                    // Dec 24 2026: flame spewer has no .sp
                    // carrier; spawn our own particle system
                    // at the Dallas position with Dallas
                    // tuning (L4 torches, L5 Flame*).
                    ParticleSystem ps = SpawnFire(rec,
                        out state.Hero);
                    if (ps != null)
                    {
                        state.Carriers.Add(ps);
                        tuned++;
                        Debug.Log("[SpewerState] spawned " +
                            "fire spewer " + rec.ObjectName +
                            " effect " + rec.EffectType +
                            " initial " +
                            (state.On ? "ON" : "OFF") +
                            " axis=" + s_lastFireAxis +
                            " mat=" + (s_lastFireMat ??
                                "steam-white fallback " +
                                "(earmark)") +
                            (rec.HasFvec ? "" :
                                " NO FVEC in sidecar; " +
                                "aimed up (earmark)"));
                    }
                }
                else
                {
                    Debug.Log("[SpewerState] no carrier within " +
                        kClaimRadius + " m of " +
                        rec.ObjectName + " (nearest " +
                        (best == null ? "none"
                            : bestDist.ToString("F2") + " m") +
                        "); state tracked, nothing toggled.");
                }
                ArmExpiry(state);
                state.GateNear =
                    ParticleDistanceGate.DecideAtClaim(
                        rec.Pos);
                s_states.Add(state);
                Apply(state);
            }
            Debug.Log("[SpewerState] " + active + "/" +
                data.Spewers.Count +
                " spewer(s) consumer-active; " + tuned +
                " D3-tuned (total particle cap " + totalCap +
                ")" + (measuredLevel
                    ? " [measured level: poc shape + " +
                      "BlackSteam density kept]"
                    : "") + ".");
            if (s_states.Count > 0)
            {
                s_driver = new GameObject("SpewerStateDriver");
                s_driver.AddComponent<SpewerStateDriver>();
            }
        }

        // COOL_SPARK carrier: small blue-white sparks with
        // gravity, Dallas tuning when carried. Material is
        // the poc particle material tinted blue (the D3
        // bluespark frame sheet is poc-resident; named
        // earmark until a sheet carrier exists).
        internal static bool IsSparkEffect(int effectType)
        {
            return effectType == 16;
        }

        private static ParticleSystem SpawnSpark(
            D3Sidecar.SpewerRecord rec)
        {
            var go = new GameObject(
                "D3SparkSpewer_" + (rec.ObjectName ?? "?"));
            go.transform.position = rec.Pos;
            Vector3 axis = FireAxisFor(rec);
            Vector3 upHint = Mathf.Abs(axis.y) > 0.99f
                ? Vector3.forward : Vector3.up;
            go.transform.rotation =
                Quaternion.LookRotation(axis, upHint);
            ParticleSystem ps =
                go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace =
                ParticleSystemSimulationSpace.World;
            float rate = 12f, sizeM = 0.12f, speedM = 2f;
            float life = 0.6f;
            if (rec.HasTuning)
            {
                int cap;
                TuningFor(rec, out rate, out cap,
                    out sizeM, out speedM);
                main.maxParticles = Math.Max(cap, 16);
                life = Math.Max(0.1f, rec.BlobLifetimeS);
                sizeM = Math.Min(sizeM, 0.35f);
            }
            else main.maxParticles = 48;
            var emission = ps.emission;
            emission.rateOverTime = rate;
            main.startLifetime =
                new ParticleSystem.MinMaxCurve(
                    life * 0.6f, life * 1.2f);
            main.startSpeed =
                new ParticleSystem.MinMaxCurve(
                    speedM * 0.5f, speedM * 1.3f);
            main.startSize =
                new ParticleSystem.MinMaxCurve(
                    sizeM * 0.6f, sizeM * 1.2f);
            main.gravityModifier = 0.9f;
            main.startColor =
                new ParticleSystem.MinMaxGradient(
                    new Color(0.45f, 0.75f, 1.0f, 0.95f),
                    new Color(0.9f, 0.97f, 1.0f, 0.95f));
            var shape = ps.shape;
            shape.shapeType =
                ParticleSystemShapeType.Cone;
            shape.angle = 32f;
            shape.radius = 0.08f;
            ParticleSystemRenderer renderer =
                ps.GetComponent<ParticleSystemRenderer>();
            Material mat = s_matPocParticle ??
                s_matSteamWhite;
            if (renderer != null && mat != null)
                renderer.material = mat;
            return ps;
        }

        private static ParticleSystem SpawnFire(
            D3Sidecar.SpewerRecord rec,
            out SpewerHeroDriver hero)
        {
            hero = null;
            var go = new GameObject(
                "D3FireSpewer_" + (rec.ObjectName ?? "?"));
            go.transform.position = rec.Pos;
            Vector3 axis = FireAxisFor(rec);
            s_lastFireAxis = axis;
            Vector3 upHint = Mathf.Abs(axis.y) > 0.99f
                ? Vector3.forward : Vector3.up;
            go.transform.rotation =
                Quaternion.LookRotation(axis, upHint);
            float dallasRate = 4f, sizeM = 1.6f;
            float speedM = 3f, life = 2f;
            if (rec.HasTuning)
            {
                int cap;
                TuningFor(rec, out dallasRate, out cap,
                    out sizeM, out speedM);
                life = rec.BlobLifetimeS;
            }
            // --- Base layer: dense L1 soft particles ---
            ParticleSystem ps =
                go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace =
                ParticleSystemSimulationSpace.World;
            float baseRate = FireBaseRate(sizeM);
            main.maxParticles = Mathf.CeilToInt(
                baseRate * 1.7f) + 8;
            var emission = ps.emission;
            emission.rateOverTime = baseRate;
            main.startLifetime =
                new ParticleSystem.MinMaxCurve(1.0f, 1.6f);
            float baseSpeed = Mathf.Max(speedM * 0.6f,
                1.2f);
            main.startSpeed = rec.Randomize
                ? new ParticleSystem.MinMaxCurve(
                    baseSpeed * 0.75f, baseSpeed * 1.25f)
                : new ParticleSystem.MinMaxCurve(baseSpeed);
            float ss = FireBaseSizeScale(sizeM);
            main.startSize =
                new ParticleSystem.MinMaxCurve(
                    0.9f * ss, 1.8f * ss);
            main.gravityModifier =
                FireGravityFor(rec.PhysicsFlags);
            main.startColor =
                new ParticleSystem.MinMaxGradient(
                    new Color(1.0f, 0.35f, 0.05f, 0.38f),
                    new Color(1.0f, 0.85f, 0.15f, 0.52f));
            var shape = ps.shape;
            shape.shapeType =
                ParticleSystemShapeType.Cone;
            shape.angle = kFireConeAngle;
            shape.radius = kFireConeRadius * ss;
            var sizeLife = ps.sizeOverLifetime;
            sizeLife.enabled = true;
            sizeLife.size = new ParticleSystem
                .MinMaxCurve(1f, new AnimationCurve(
                    new Keyframe(0f, 1.0f),
                    new Keyframe(0.5f, 1.3f),
                    new Keyframe(1f, 0.9f)));
            var colorLife = ps.colorOverLifetime;
            colorLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(
                            Color.white, 0f),
                        new GradientColorKey(
                            Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f),
                        new GradientAlphaKey(1f, 0.15f),
                        new GradientAlphaKey(0.55f, 0.6f),
                        new GradientAlphaKey(0f, 1f) });
            colorLife.color = new ParticleSystem
                .MinMaxGradient(grad);
            ParticleSystemRenderer renderer =
                ps.GetComponent<ParticleSystemRenderer>();
            Material mat = s_matPocParticle ?? s_matFire ??
                s_matSteamWhite;
            s_lastFireMat = mat != null ? mat.name : null;
            if (renderer != null && mat != null)
            {
                // Clone: queue 3000 + sorting under hero.
                // Poc probe: Particles/Alpha Blended,
                // SrcAlpha/OneMinusSrcAlpha, ZWrite 0.
                Material clone = new Material(mat);
                clone.renderQueue = 3000;
                renderer.material = clone;
                renderer.sortingOrder = 28;
                renderer.shadowCastingMode = UnityEngine
                    .Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }
            // --- Hero layer: D3 fireball billboards ---
            hero = go.AddComponent<SpewerHeroDriver>();
            hero.Init(rec, axis, sizeM, speedM, life,
                dallasRate);
            Debug.Log("[SpewerState] panel-C fire " +
                rec.ObjectName + " effect " +
                rec.EffectType + " set=" +
                HeroSetForEffect(rec.EffectType) +
                " baseRate=" + baseRate.ToString("F0") +
                "/s baseSize=" +
                (0.9f * ss).ToString("F2") + "-" +
                (1.8f * ss).ToString("F2") +
                "m life1-1.6 alphaFade heroInterval=" +
                (dallasRate > 0f
                    ? (1f / dallasRate).ToString("F2")
                    : "?") + "s heroLife=" +
                life.ToString("F1") + "s heroQuad=" +
                HeroQuadM(sizeM).ToString("F2") +
                "m heroAlpha=" + kHeroAlphaTrial +
                " gravity=" +
                FireGravityFor(rec.PhysicsFlags) +
                " axis=" + axis);
            return ps;
        }

        // D3-true carrier tuning (Dec 20). Shape stays the
        // poc cone (gunpoint normal direction is baked into
        // carrier orientation by the converter); size curve
        // on the prefab already grows ~x3 over life, matching
        // D3 smoke growth. Gravity: D3 PF_GRAVITY blobs fall
        // at 32.2 D3 u/s^2 x0.20 = 6.44 m/s^2 -> Unity
        // gravityModifier 0.66; no flag = no gravity (the poc
        // -0.2 buoyant default is not D3).
        private static void TuneCarrier(ParticleSystem ps,
            D3Sidecar.SpewerRecord rec)
        {
            float rate; int cap; float sizeM; float speedM;
            TuningFor(rec, out rate, out cap, out sizeM,
                out speedM);
            var emission = ps.emission;
            emission.rateOverTime = rate;
            var main = ps.main;
            main.maxParticles = cap;
            main.startLifetime = rec.Randomize
                ? new ParticleSystem.MinMaxCurve(
                    rec.BlobLifetimeS * 0.75f,
                    rec.BlobLifetimeS * 1.25f)
                : new ParticleSystem.MinMaxCurve(
                    rec.BlobLifetimeS);
            main.startSpeed = rec.Randomize
                ? new ParticleSystem.MinMaxCurve(
                    speedM * 0.75f, speedM * 1.25f)
                : new ParticleSystem.MinMaxCurve(speedM);
            main.startSize = rec.Randomize
                ? new ParticleSystem.MinMaxCurve(
                    sizeM * 0.75f, sizeM * 1.25f)
                : new ParticleSystem.MinMaxCurve(sizeM);
            main.gravityModifier =
                (rec.PhysicsFlags & kPfGravity) != 0
                    ? 0.66f : 0f;
            // Colour class preserved (BlackSteam gate reads
            // it): white stays bright, black stays dark;
            // alpha toward D3 SMOKE_ALPHA translucency.
            bool black = rec.EffectType == 8;
            main.startColor = black
                ? new ParticleSystem.MinMaxGradient(
                    new Color(0.15f, 0.15f, 0.15f, 0.65f))
                : new ParticleSystem.MinMaxGradient(
                    new Color(0.95f, 0.97f, 1.0f, 0.65f));
            Material mat = black ? s_matSteamBlack
                : s_matSteamWhite;
            if (mat != null)
            {
                ParticleSystemRenderer renderer =
                    ps.GetComponent<ParticleSystemRenderer>();
                if (renderer != null)
                    renderer.material = mat;
                // D3 frame animation: 9 white / 12 black
                // frames over blob life (sheet 3x3 / 4x3).
                var sheet = ps.textureSheetAnimation;
                sheet.enabled = true;
                sheet.numTilesX = black ? 4 : 3;
                sheet.numTilesY = 3;
                sheet.animation =
                    ParticleSystemAnimationType.WholeSheet;
                sheet.frameOverTime =
                    new ParticleSystem.MinMaxCurve(0f, 1f);
            }
        }

        // D3 spew_life: >0 expires that many seconds after
        // turn-on; -1/0 infinite; huge values (1e9 volcano)
        // treated as infinite. Re-armed on every turn-on.
        private static void ArmExpiry(State state)
        {
            float life = state.Record.HasTuning
                ? state.Record.SpewLifeS : -1f;
            state.ExpiresAt = state.On && life > 0f &&
                life < 3600f
                ? Time.time + life : -1f;
        }

        private static void Apply(State state)
        {
            // Compose scripted on/off with the distance
            // gate: scripted ON while gated far emits
            // nothing and resumes on approach; scripted
            // OFF (or spew_life expiry) while near stays
            // off and gate resume cannot resurrect it.
            bool effective =
                ParticleDistanceGate.ComposeParticleEmission(
                    state.On, state.GateNear);
            if (state.Hero != null)
                state.Hero.SetOn(effective);
            foreach (ParticleSystem ps in state.Carriers)
            {
                if (ps == null)
                    continue;
                ParticleSystem.EmissionModule emission =
                    ps.emission;
                emission.enabled = effective;
                if (effective)
                {
                    if (!ps.isPlaying)
                        ps.Play();
                }
                else
                {
                    ps.Stop();
                    ps.Clear();
                }
            }
        }

        private static void Observe(Vector3 pos,
            string routeKind, float radius)
        {
            foreach (State state in s_states)
            {
                foreach (D3Sidecar.GoalEventRecord ev in
                        state.Record.Events)
                {
                    if (!ev.HasPos ||
                        !ev.Routes.Contains(routeKind))
                        continue;
                    if (!ObservationAllowed(ev.GuardText,
                            routeKind))
                        continue;
                    float reach = routeKind ==
                        "trigger_proximity" && ev.RadiusM > 0f
                        ? ev.RadiusM : radius;
                    if (Vector3.Distance(pos, ev.Pos) > reach)
                        continue;
                    if (!ShouldToggle(state.On, ev.On))
                        continue;
                    state.On = ev.On;
                    ArmExpiry(state);
                    Apply(state);
                    Debug.Log("[SpewerState] " +
                        state.Record.ObjectName + " -> " +
                        (state.On ? "ON" : "OFF") + " via " +
                        routeKind + " (script " + ev.Script +
                        " " + (ev.Name ?? "") + ")");
                }
            }
        }

        // External actor observation (Dec 17 2026 Child C):
        // the vat capsule, not the player, enters the trigger.
        // Dallas aTurnOnSpew/aTurnOffSpew (Dec 24 2026):
        // toggle the tracked smoke stream by object name /
        // placed pos. Explosion/flame streams are not
        // tracked here (physical_active false converter-
        // side); an unmatched toggle logs, counts done.
        internal static bool SetScriptState(string name,
            Vector3 pos, bool hasPos, bool on,
            int spewHandle = -1)
        {
            // aTurnOffSpew(handle) addresses by spew_handle.
            if (spewHandle >= 0)
                foreach (State st in s_states)
                    if (st.Record.SpewHandle == spewHandle)
                    {
                        if (ShouldToggle(st.On, on))
                        {
                            st.On = on;
                            Apply(st);
                        }
                        Debug.Log("[SpewerState] script spew" +
                            " handle " + spewHandle + " (" +
                            st.Record.ObjectName + ") -> " +
                            (on ? "ON" : "OFF") + ".");
                        return true;
                    }
            // Dec 27 2026: a name+pos match can be several
            // states (L1 visual + damaging layers share
            // name and position). Toggle ALL of them --
            // the old first-match break left the damaging
            // layer in its previous state on name-addressed
            // toggles. Handle-addressed toggles above are
            // already exact.
            var named = new List<State>();
            State best = null;
            float bestDist = float.MaxValue;
            foreach (State st in s_states)
            {
                if (name != null &&
                    st.Record.ObjectName == name &&
                    (!hasPos || Vector3.Distance(
                        st.Record.Pos, pos) <= 1.5f))
                {
                    named.Add(st);
                    continue;
                }
                if (hasPos)
                {
                    float d = Vector3.Distance(
                        st.Record.Pos, pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = st;
                    }
                }
            }
            if (named.Count > 0)
            {
                foreach (State st in named)
                {
                    if (ShouldToggle(st.On, on))
                    {
                        st.On = on;
                        if (on)
                            ArmExpiry(st);
                        Apply(st);
                    }
                }
                Debug.Log("[SpewerState] script spew " +
                    name + " -> " + (on ? "ON" : "OFF") +
                    " (" + named.Count +
                    " layer(s)).");
                return true;
            }
            if (best == null || (hasPos && bestDist > 1.5f &&
                (name == null ||
                 best.Record.ObjectName != name)))
            {
                Debug.Log("[SpewerState] script spew " + name +
                    " -> " + (on ? "ON" : "OFF") +
                    ": no tracked smoke stream; recorded.");
                return true;
            }
            if (ShouldToggle(best.On, on))
            {
                best.On = on;
                if (on)
                    ArmExpiry(best);
                Apply(best);
            }
            Debug.Log("[SpewerState] script spew " +
                best.Record.ObjectName + " -> " +
                (on ? "ON" : "OFF") + ".");
            return true;
        }

        internal static void ObserveExternal(Vector3 pos)
        {
            Observe(pos, "trigger_proximity", kProximityRadius);
            Observe(pos, "trigger", kTriggerRadius);
        }

        internal static void OnTriggerPrefix(
            TriggerBase instance, Collider other,
            bool hasTriggered)
        {
            if (instance == null || other == null ||
                s_states.Count == 0)
                return;
            if ((instance.m_one_time && hasTriggered) ||
                (other.gameObject.layer == 12 &&
                 !instance.m_player_weapons))
                return;
            Observe(instance.transform.position, "trigger",
                kTriggerRadius);
        }

        internal static void OnDestroyableDamage(
            Destroyable instance)
        {
            if (instance == null || s_states.Count == 0)
                return;
            Observe(instance.transform.position,
                "object_damage", kObjectRadius);
        }

        internal static void TickProximity()
        {
            if (s_states.Count == 0)
                return;
            foreach (State state in s_states)
            {
                if (state.On && state.ExpiresAt > 0f &&
                    Time.time >= state.ExpiresAt)
                {
                    state.On = false;
                    state.ExpiresAt = -1f;
                    Apply(state);
                    Debug.Log("[SpewerState] " +
                        state.Record.ObjectName +
                        " -> OFF (D3 spew_life expired)");
                }
            }
            // FPS slice B gate tick, riding this existing
            // 4 Hz proximity tick: per-spewer hysteresis
            // on the record position (carrier + hero
            // share one decision), Apply only on flips,
            // one summary log line per flip tick.
            // Fail-open near with no player ship.
            Vector3 playerPos;
            bool havePlayer =
                ParticleDistanceGate.TryGetPlayerPos(
                    out playerPos);
            int gatedOff = 0, resumed = 0;
            int near = 0;
            foreach (State state in s_states)
            {
                bool wasNear = state.GateNear;
                bool nowNear = havePlayer
                    ? ParticleDistanceGate.DecideForPos(
                        wasNear, state.Record.Pos, playerPos)
                    : true;
                if (nowNear)
                    near++;
                if (nowNear == wasNear)
                    continue;
                state.GateNear = nowNear;
                Apply(state);
                if (nowNear) resumed++;
                else gatedOff++;
            }
            if (gatedOff > 0 || resumed > 0)
                Debug.Log("[SpewerState] particle gate: " +
                    gatedOff + " gated off, " + resumed +
                    " resumed, near " + near + "/" +
                    s_states.Count + " (off>" +
                    ParticleDistanceGate.OffRadiusM +
                    "m resume<" +
                    ParticleDistanceGate.ResumeRadiusM +
                    "m).");
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null)
                return;
            Vector3 pos = ship.transform.position;
            Observe(pos, "object_proximity", kProximityRadius);
            Observe(pos, "trigger_proximity", kProximityRadius);
        }
    }

    // Panel-C hero layer (Dec 27 2026): pooled D3
    // fireball billboards at Dallas interval/life/speed
    // along fvec. Frame = frames x norm_time (D3
    // viseffect), alpha = trial x val (fade after
    // half-life), saturate/additive queue 3000 ZWrite
    // off sorting 30 -- background stays visible through
    // the flame, nothing opaque blocks view. Gravity
    // only under PF_GRAVITY (6.44 m/s^2 D3-true).
    public class SpewerHeroDriver : MonoBehaviour
    {
        private class Blob
        {
            public GameObject Go;
            public MeshRenderer Renderer;
            public MaterialPropertyBlock Block;
            public Vector3 Vel;
            public float Age;
            public float Life;
            public bool Alive;
        }

        private readonly List<Blob> m_pool =
            new List<Blob>();
        private D3Sidecar.SpewerRecord m_rec;
        private Vector3 m_axis = Vector3.up;
        private float m_sizeM = 1.6f;
        private float m_speedM = 3f;
        private float m_life = 2f;
        private float m_interval = 0.25f;
        private float m_timer;
        private bool m_on;
        private string m_set = "aa";
        private int m_frames;
        private static Mesh s_quad;

        internal void Init(D3Sidecar.SpewerRecord rec,
            Vector3 axis, float sizeM, float speedM,
            float life, float dallasRate)
        {
            m_rec = rec;
            m_axis = axis;
            m_sizeM = sizeM;
            m_speedM = speedM;
            m_life = Mathf.Max(life, 0.1f);
            m_interval = dallasRate > 0f
                ? 1f / dallasRate : 0.25f;
            m_set = SpewerState.HeroSetForEffect(
                rec.EffectType);
            m_frames = D3DeathExplosion.FrameCount(m_set);
            if (s_quad == null)
            {
                s_quad = new Mesh();
                s_quad.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3(0.5f, -0.5f, 0f),
                    new Vector3(0.5f, 0.5f, 0f),
                    new Vector3(-0.5f, 0.5f, 0f),
                };
                s_quad.uv = new[]
                {
                    new Vector2(0f, 0f),
                    new Vector2(1f, 0f),
                    new Vector2(1f, 1f),
                    new Vector2(0f, 1f),
                };
                s_quad.triangles =
                    new[] { 0, 2, 1, 0, 3, 2 };
                s_quad.RecalculateBounds();
            }
            if (m_frames == 0)
                Debug.Log("[SpewerState] hero frames " +
                    "missing set=" + m_set + " for " +
                    rec.ObjectName +
                    "; base layer only (earmark)");
        }

        internal void SetOn(bool on)
        {
            m_on = on;
            if (!on)
                foreach (Blob b in m_pool)
                {
                    b.Alive = false;
                    if (b.Go != null)
                        b.Go.SetActive(false);
                }
        }

        private Blob NextBlob()
        {
            foreach (Blob b in m_pool)
                if (!b.Alive)
                    return b;
            int cap = Mathf.CeilToInt(
                m_life / Mathf.Max(m_interval, 0.01f)) + 2;
            if (m_pool.Count >= cap)
                return null;
            var go = new GameObject("D3FireHeroBlob");
            go.transform.SetParent(transform, false);
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = s_quad;
            MeshRenderer mr =
                go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering
                .ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.sortingOrder = 30;
            var blob = new Blob
            {
                Go = go,
                Renderer = mr,
                Block = new MaterialPropertyBlock(),
            };
            m_pool.Add(blob);
            return blob;
        }

        private void Update()
        {
            // Off (scripted or distance-gated) already
            // killed every blob in SetOn; skip the pool
            // scan + Camera.main lookup entirely.
            if (m_frames == 0 || !m_on)
                return;
            float dt = Time.deltaTime;
            if (m_on)
            {
                m_timer -= dt;
                if (m_timer <= 0f)
                {
                    m_timer = m_interval;
                    SpawnBlob();
                }
            }
            Camera cam = Camera.main;
            foreach (Blob b in m_pool)
            {
                if (!b.Alive)
                    continue;
                b.Age += dt;
                if (b.Age >= b.Life)
                {
                    b.Alive = false;
                    b.Go.SetActive(false);
                    continue;
                }
                if ((m_rec.PhysicsFlags & 0x80) != 0)
                    b.Vel += Vector3.down * 6.44f * dt;
                b.Go.transform.position += b.Vel * dt;
                float norm = b.Age / b.Life;
                int frame = Mathf.Min(m_frames - 1,
                    (int)(norm * m_frames));
                Material mat = D3DeathExplosion
                    .FrameMaterial(m_set, frame);
                if (mat != null &&
                    b.Renderer.sharedMaterial != mat)
                    b.Renderer.sharedMaterial = mat;
                float alpha = SpewerState.HeroAlpha(norm);
                // Saturate shader: src = texA x tintA x 2;
                // tintA = alpha/2 gives coeff alpha
                // (death fireball tintA 0.45 -> D3 0.9).
                b.Block.SetColor("_TintColor", new Color(
                    0.5f, 0.5f, 0.5f, alpha * 0.5f));
                b.Renderer.SetPropertyBlock(b.Block);
                if (cam != null)
                    b.Go.transform.rotation =
                        cam.transform.rotation;
            }
        }

        private void SpawnBlob()
        {
            Blob b = NextBlob();
            if (b == null)
                return;
            float speed = m_speedM;
            float life = m_life;
            float quad = SpewerState.HeroQuadM(m_sizeM);
            if (m_rec.Randomize)
            {
                speed *= UnityEngine.Random.Range(
                    0.75f, 1.25f);
                life *= UnityEngine.Random.Range(
                    0.75f, 1.25f);
                quad *= UnityEngine.Random.Range(
                    0.85f, 1.15f);
            }
            // Small lateral jitter inside cone footprint.
            Vector3 side = Vector3.Cross(m_axis,
                Mathf.Abs(m_axis.y) > 0.99f
                    ? Vector3.forward : Vector3.up)
                .normalized;
            Vector3 up2 = Vector3.Cross(side, m_axis);
            Vector3 jitter = (side * UnityEngine.Random
                    .Range(-0.15f, 0.15f) +
                up2 * UnityEngine.Random.Range(
                    -0.15f, 0.15f)) * m_sizeM;
            b.Go.transform.position =
                transform.position + jitter;
            b.Go.transform.localScale =
                new Vector3(quad, quad, 1f);
            b.Vel = m_axis * speed;
            b.Age = 0f;
            b.Life = life;
            b.Alive = true;
            b.Go.SetActive(true);
        }
    }

    public class SpewerStateDriver : MonoBehaviour
    {
        private float m_timer;

        private void Update()
        {
            try
            {
                m_timer += Time.deltaTime;
                if (m_timer < 0.25f)
                    return;
                m_timer = 0f;
                SpewerState.TickProximity();
            }
            catch (Exception ex)
            {
                Debug.Log("[SpewerState] driver failed: " +
                    ex.ToString());
                enabled = false;
            }
        }
    }
}

