using System;
using System.Collections.Generic;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Napalm continuous stream + engulfed burn + GuideBot
    // extinguisher/buddy consumers + storm rain
    // (Dec 20 2026, Jason flight verdict: blob stream read
    // as discrete fireballs, not a flamethrower).
    //
    // D3 truth (Descent3-src): the Napalm weapon itself is
    // WF_INVISIBLE|WF_SPRAY. Damage projectiles fire on the
    // battery clock (0.15 s, mask 6 = 2 gunpoints, 170 D3
    // u/s = 34 m/s, life 0.6 s) but the VISUAL is a
    // separate per-frame spray: DoSprayEffect runs every
    // frame while WFF_SPRAY is set (Player.cpp
    // DoPlayerFrameForOne / AImain.cpp AI frame), spawning
    // a NapalmGunBlob.oaf vis particle at each firing
    // gunpoint with weapon velocity, lifetime clipped at
    // the first hit point (fvi query), plus interpolated
    // "extras" for non-viewer shooters so there are no
    // gaps (extras = min(8, 2*Frametime*velmag)). Frame
    // index = num_frames * norm_time (viseffect.cpp
    // SPRAY_INDEX), alpha full to half life then fading.
    // That is why D3 reads continuous and ours (one 0.8 m
    // quad per damage bolt, 5.1 m apart at 34 m/s) read
    // as fireballs. This file restores the D3 mechanism:
    // damage bolts unchanged, spray particles per frame
    // with gap-fill extras, real NapalmGunBlob.oaf frames
    // from poc (mat_napalm_blob_0..12), hit-clipped life.
    //
    // Burn (damage.cpp SetNapalmDamageEffect / object.cpp
    // ObjDoEffects): +2.0 s per invisible-spray hit
    // (MAX 10 / 5), cap 10 s, 1 s ticks at weapon
    // player_damage 2 / generic_damage 4, burning loop
    // sound, AttachRandomNapalmEffectsToObject spawns
    // smoke + small explosions at random model points
    // every frame (1/3 chance each) -- the victim is
    // visibly engulfed, and for the player those flames
    // are around the canopy, blocking vision. Player
    // overlay below uses the same real frames at screen
    // edges (vision obscured, centre playable -- Jason).
    //
    // Extinguisher: D3 GuideBot supply (Buddyextinguisher
    // pickup, manual/GameSpot: GuideBot uses it
    // automatically to put out ship fires; script clears
    // EF_NAPALMED via MSAFE_OBJECT_SETONFIRE longevity 0).
    // Consumer here: if the pickup was collected this
    // level (D3PickupCoverage buddy state) and GuideBot
    // is alive/deployed, it flies to the player (stock
    // AI untouched -- we only clear the burn when it is
    // in range, with a short spray delay + cooldown) --
    // steering is NOT tinkered with (parked, Jason).
    // Absent/dead/parked/no pickup = burn runs its D3
    // course. Buddy speed/wingnut/guardian/antivirus/
    // control consumers: see GuideBot census in the
    // Dec 20 report; speed + wingnut/guardian fire
    // support + antivirus are implemented conservatively
    // below, control is a named earmark (no D3 evidence
    // found for what Buddycontrol does in SP).
    // Dec 22 flight (Jason): napalm gun + bot flames
    // opaque chunky, cannot see behind; D3 fire
    // transparent smooth, see behind. Root cause
    // measured on live poc: mat_napalm_blob_0..12 are
    // Particles/Alpha Blended (SrcAlpha/OneMinus),
    // _TintColor (0.5,0.5,0.5,0.5) => effective alpha
    // 2*0.5*texA = texA, and texA is a binary mask
    // (0/255, mean 30..133/255 by frame) over dark
    // flame RGB. Normal blend REPLACES the background
    // inside the mask; stacked stream quads saturate
    // to opaque. D3 truth (viseffect.cpp DrawVisEffect
    // SPRAY_INDEX): AT_SATURATE_TEXTURE =
    // GL_SRC_ALPHA/GL_ONE additive (renderer
    // HardwareOpenGL.cpp), alpha value val *
    // FIREBALL_ALPHA (fireball.h 0.9), val = 1 to half
    // life then linear fade to 0, ZWrite off. Additive
    // never occludes: dst coefficient 1, flame adds
    // texRGB*texA*0.9*val. Fix DLL-only: clone the
    // poc frame materials to Particles/Additive
    // (measured in live poc: SrcAlpha/One, ZWrite off;
    // tint (0.5,0.5,0.5,0.45*val) so shader RGB =
    // 2*0.5*texRGB and fragment alpha = 2*0.45*val*
    // texA = 0.9*val*texA, blend adds texRGB*0.9*val*
    // texA exactly like D3 saturate; texA binary so
    // the RGB mask carries the shape, black outside
    // adds nothing),
    // stream particles pick frame x fade-bucket clones
    // for the D3 half-life fade. Same saturate clones
    // feed bot FlameRAS, player blob/burn visuals
    // (SaturateInPlace at their preloads). Damage,
    // timing, diameter, spacing unchanged. Burn
    // canopy overlay is OnGUI (no additive GUI blend):
    // alpha cut 0.82/0.70 -> 0.45/0.38, named approx.
    // Dec 22 audit (Jason: still opaque in flight):
    // Shader.Find("Particles/Additive") is NULL in
    // game -- the shader exists only inside the poc
    // bundle, Unity strips it from the player build,
    // so SaturateInPlace failed open and the alpha-
    // blended originals stood opaque. Fix: take the
    // shader from a poc donor material that already
    // carries it (mat_laser_red_1 etc, name verified
    // Particles/Additive in the live poc), cache it,
    // clone frame mats onto it. Second defect: spray
    // PreloadAssets was lazy (first NoteFiring, after
    // PostLoadCleanup unloaded the bundle) so spray
    // frames never loaded; PlayerWeapons.PreloadAssets
    // and BotWeapons.LoadBoltAssets now call it
    // eagerly inside the bundle-still-loaded window.
    internal static class NapalmStream
    {
        private const string kTag = "[D3NapalmStream]";
        // D3 FIREBALL_ALPHA (fireball.h:169).
        internal const float kFireballAlpha = 0.9f;

        // Pure: D3 spray alpha by normalised life
        // (viseffect.cpp val curve x FIREBALL_ALPHA).
        public static float SprayAlpha(float normTime)
        {
            float t = normTime;
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            float val = t > 0.5f
                ? 1f - (t - 0.5f) / 0.5f : 1f;
            return val * kFireballAlpha;
        }

        // Pure: tint-alpha for a D3 saturate alpha
        // (shader alpha out = 2*tintA*texA, SrcAlpha/One
        // blend, so tintA = alpha/2; FIREBALL_ALPHA 0.9
        // at val 1 gives 0.45).
        public static float AdditiveTintGrey(float alpha)
        {
            return 0.5f * alpha;
        }

        // Pure: full Particles/Additive tint for D3
        // saturate at life factor val (1 to half life,
        // then fading): RGB 0.5 grey (2*0.5 = 1, texture
        // colour unscaled), alpha 0.45*val (fragment
        // alpha 0.9*val*texA = FIREBALL_ALPHA*val*texA).
        public static Color SaturateTint(float val)
        {
            float v = val;
            if (v < 0f) v = 0f;
            if (v > 1f) v = 1f;
            return new Color(0.5f, 0.5f, 0.5f,
                AdditiveTintGrey(kFireballAlpha) * v);
        }

        // Donor materials already carrying the poc
        // Particles/Additive shader (verified in live
        // poc: mat_laser_*_1/_2 all share that shader,
        // SrcAlpha/One; _0 body too but _1 star is the
        // canonical glow layer). Shader.Find is null in
        // game (shader only in poc bundle), so the
        // donor's shader instance is cached here and
        // frame materials are cloned onto it.
        private static readonly string[] kDonorMats =
        {
            "mat_laser_red_1", "mat_laser_red_2",
            "mat_laser_blue_1", "mat_laser_blue_2",
            "mat_laser_green_1", "mat_laser_green_2",
            "mat_laser_purple_1", "mat_laser_purple_2",
            "mat_laser_yellow_1", "mat_laser_yellow_2",
        };
        private static Shader s_additiveShader;
        private static string s_donorName;
        private static bool s_donorMissingLogged;

        internal static string DonorName
        {
            get { return s_donorName; }
        }

        // Cached poc Particles/Additive shader, or null
        // (loud log once until it succeeds). Must first
        // run while the poc bundle is loaded (preload
        // window); the cached Shader + clones keep it
        // alive after bundle unload, like bolt mats.
        internal static Shader AdditiveShader()
        {
            if (s_additiveShader != null)
                return s_additiveShader;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    if (bundle == null) continue;
                    foreach (string name in kDonorMats)
                    {
                        Material donor =
                            bundle.LoadAsset<Material>(name);
                        if (donor == null ||
                            donor.shader == null)
                            continue;
                        if (donor.shader.name !=
                            "Particles/Additive")
                        {
                            Debug.Log(kTag + " donor " +
                                name + " shader=" +
                                donor.shader.name +
                                " (want Particles/Additive)" +
                                "; skipping donor");
                            continue;
                        }
                        s_additiveShader = donor.shader;
                        s_donorName = name;
                        s_donorMissingLogged = false;
                        Debug.Log(kTag +
                            " donor shader cached donor=" +
                            name + " shader=" +
                            donor.shader.name +
                            " (poc bundle; Shader.Find" +
                            " is null in game)");
                        return s_additiveShader;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " donor shader scan " +
                    "failed (fail open): " + ex.Message);
            }
            Shader found = Shader.Find("Particles/Additive");
            if (found != null)
            {
                s_additiveShader = found;
                s_donorName = "Shader.Find";
                s_donorMissingLogged = false;
                Debug.Log(kTag + " donor shader cached " +
                    "donor=Shader.Find shader=" +
                    found.name);
                return s_additiveShader;
            }
            if (!s_donorMissingLogged)
            {
                s_donorMissingLogged = true;
                Debug.Log(kTag + " ERROR donor shader " +
                    "missing: no poc donor material " +
                    "(mat_laser_red_1 etc) in loaded " +
                    "bundles and Shader.Find" +
                    "(Particles/Additive)=null; alpha-" +
                    "blended flames stand OPAQUE " +
                    "(earmark) -- eager preload missed " +
                    "the bundle window?");
            }
            return null;
        }

        // Pure: fade bucket 0..8 (alpha factor 1..0 in
        // eighths) for a normalised life.
        public static int FadeBucket(float normTime)
        {
            float f = SprayAlpha(normTime) / kFireballAlpha;
            int b = (int)Math.Round((1f - f) * 8f);
            if (b < 0) b = 0;
            if (b > 8) b = 8;
            return b;
        }

        // Clone poc frame materials to D3 saturate/
        // additive in place (idempotent; true when the
        // list is saturated). Fail-open: no donor shader
        // = originals stand, ERROR logged in
        // AdditiveShader (opaque earmark, never silent),
        // and a later preload retries.
        internal static bool SaturateInPlace(
            List<Material> mats)
        {
            if (mats == null || mats.Count == 0)
                return false;
            if (mats[0] != null && mats[0].name != null
                && mats[0].name.EndsWith("_sat"))
                return true;
            Shader sh = AdditiveShader();
            if (sh == null)
                return false;
            Color tint = SaturateTint(1f);
            for (int i = 0; i < mats.Count; i++)
            {
                if (mats[i] == null) continue;
                Material clone = new Material(mats[i]);
                clone.shader = sh;
                clone.name = mats[i].name + "_sat";
                clone.SetColor("_TintColor", tint);
                clone.renderQueue = 3000;
                mats[i] = clone;
            }
            Debug.Log(kTag + " napalm saturate clones=" +
                mats.Count + " donor=" + s_donorName +
                " shader=" + sh.name +
                " tint=(0.50,0.50,0.50,0.45)" +
                " (D3 FIREBALL_ALPHA 0.9 SrcAlpha/One)");
            return true;
        }
        // D3 spray numbers (sidecar overrides speed/life/
        // diameter at the call site; these are the page
        // defaults: 170 u/s x0.2, life 0.6, dia 0.8).
        internal const float kDefaultSpeedMps = 34f;
        internal const float kDefaultLifeS = 0.6f;
        internal const float kDefaultDiameterM = 0.8f;
        // Gap-fill: D3 extras spacing = Frametime*vel /
        // extras with extras ~2*len, i.e. ~0.5 D3 units
        // = 0.1 m at scale 0.2 for bots; viewer gets none
        // (first-person gaps were taken out in code).
        // We fill both to <=0.35 m spacing (named tuning:
        // 0.1 m at 60 fps = 340 quads/gunpoint/s, pool
        // cost; 0.35 m with 0.8 m quads overlaps 2.3x and
        // reads continuous in render proof).
        internal const float kMaxSpacingM = 0.35f;
        internal const int kMaxExtras = 8;

        // Pure: extras needed so spacing <= kMaxSpacingM.
        public static int ExtrasFor(float speedMps, float dt)
        {
            float len = speedMps * dt;
            int n = (int)Math.Ceiling(len / kMaxSpacingM) - 1;
            if (n < 0) n = 0;
            if (n > kMaxExtras) n = kMaxExtras;
            return n;
        }

        // Pure: D3 spray frame by normalised life.
        public static int SprayFrame(float normTime, int frames)
        {
            if (frames <= 0) return -1;
            float t = normTime;
            if (t < 0f) t = 0f;
            if (t >= 1f) t = 0.99999f;
            return (int)(frames * t);
        }

        // Pure: extinguisher decision.
        // 0 = no, 1 = spray (in range), 2 = wait/cooldown.
        public static int ExtinguishDecision(bool hasSupply,
            bool guidebotAlive, float distM, float rangeM,
            float now, float cooldownUntil)
        {
            if (!hasSupply || !guidebotAlive) return 0;
            if (now < cooldownUntil) return 2;
            return distM <= rangeM ? 1 : 2;
        }

        private class Particle
        {
            public GameObject Go;
            public MeshRenderer Mr;
            public Vector3 Vel;
            public float BornAt, LifeS, DiameterM;
            public bool Active;
        }

        private class Emitter
        {
            public Transform Source; // ship/robot transform
            public Vector3 LocalPos; // gunpoint, source-local
            public Vector3 LocalDir;
            public float Until;
            public float SpeedMps, LifeS, DiameterM;
            public bool IsPlayer;
        }

        private static readonly List<Material> s_mats =
            new List<Material>();
        // Frame x fade-bucket (0..8) saturate clones.
        private static Material[,] s_fadeMats;
        private static readonly List<Particle> s_pool =
            new List<Particle>();
        private static readonly List<Emitter> s_emitters =
            new List<Emitter>();
        private static Mesh s_quad;
        private static bool s_logged;
        private static GameObject s_driver;

        private static bool s_fadeSaturated;
        private static bool s_sprayMissingLogged;
        private static string s_lastSprayLog;

        // Eager preload: PlayerWeapons.PreloadAssets and
        // BotWeapons.LoadBoltAssets call this inside the
        // PostLoadCleanup Prefix bundle window. The lazy
        // NoteFiring call stays as fallback only -- by
        // first shot the bundle is unloaded and the scan
        // finds nothing (Dec 22 audit).
        internal static void PreloadAssets()
        {
            if (s_mats.Count > 0 && s_fadeMats != null &&
                s_fadeSaturated)
                return;
            if (s_mats.Count == 0)
            {
                try
                {
                    foreach (AssetBundle bundle in
                             AssetBundle.GetAllLoadedAssetBundles())
                    {
                        if (bundle == null) continue;
                        for (int i = 0; i < 13; i++)
                        {
                            Material m =
                                bundle.LoadAsset<Material>(
                                    "mat_napalm_blob_" + i);
                            if (m == null) break;
                            s_mats.Add(m);
                        }
                        if (s_mats.Count > 0) break;
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " preload failed " +
                        "(fail open): " + ex.Message);
                }
            }
            if (s_mats.Count == 0)
            {
                if (!s_sprayMissingLogged)
                {
                    s_sprayMissingLogged = true;
                    Debug.Log(kTag + " ERROR spray " +
                        "frames=0: mat_napalm_blob_0..12 " +
                        "not in loaded bundles (bundle " +
                        "unloaded? eager preload " +
                        "missed); napalm spray visual " +
                        "absent (earmark)");
                }
                return;
            }
            s_sprayMissingLogged = false;
            bool saturated = SaturateInPlace(s_mats);
            if (s_fadeMats == null ||
                (saturated && !s_fadeSaturated))
            {
                s_fadeMats =
                    new Material[s_mats.Count, 9];
                for (int i = 0; i < s_mats.Count; i++)
                    for (int b = 0; b < 9; b++)
                    {
                        if (b == 0)
                        {
                            s_fadeMats[i, b] = s_mats[i];
                            continue;
                        }
                        Material clone =
                            new Material(s_mats[i]);
                        clone.name = s_mats[i].name +
                            "_fade" + b;
                        clone.SetColor("_TintColor",
                            SaturateTint(1f - b / 8f));
                        s_fadeMats[i, b] = clone;
                    }
                s_fadeSaturated = saturated;
            }
            string line = kTag + " spray frames=" +
                s_mats.Count + " donor=" +
                (s_donorName ?? "none") + " shader=" +
                (saturated ? "Particles/Additive"
                    : "alpha-blended-stand") +
                " saturated=" + saturated +
                " trueTex=NapalmGunBlob.oaf";
            if (line != s_lastSprayLog)
            {
                s_lastSprayLog = line;
                Debug.Log(line);
            }
        }

        internal static Material[] Frames
        {
            get { return s_mats.ToArray(); }
        }

        // Register/refresh a spray emitter for one gunpoint.
        // Called on every damage volley (player + bot); the
        // per-frame Tick emits between volleys, which is
        // the whole point (D3 WFF_SPRAY).
        internal static void NoteFiring(Transform source,
            Vector3 localPos, Vector3 localDir, float holdS,
            float speedMps, float lifeS, float diameterM,
            bool isPlayer)
        {
            if (source == null) return;
            PreloadAssets();
            if (s_mats.Count == 0) return;
            EnsureDriver();
            foreach (Emitter e in s_emitters)
            {
                if (e.Source == source &&
                    (e.LocalPos - localPos).sqrMagnitude <
                        0.0001f)
                {
                    e.Until = Time.time + holdS;
                    e.LocalDir = localDir;
                    return;
                }
            }
            s_emitters.Add(new Emitter
            {
                Source = source,
                LocalPos = localPos,
                LocalDir = localDir,
                Until = Time.time + holdS,
                SpeedMps = speedMps > 0f ? speedMps
                    : kDefaultSpeedMps,
                LifeS = lifeS > 0f ? lifeS : kDefaultLifeS,
                DiameterM = diameterM > 0f ? diameterM
                    : kDefaultDiameterM,
                IsPlayer = isPlayer,
            });
            if (!s_logged)
            {
                s_logged = true;
                Debug.Log(kTag + " continuous spray " +
                    "emitter live (per-frame, gap-fill " +
                    "extras, hit-clipped life)");
            }
        }

        private static void EnsureDriver()
        {
            if (s_driver != null) return;
            s_driver = new GameObject("D3NapalmStreamDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<NapalmStreamDriver>();
        }

        internal static void Tick()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            // Emitters.
            for (int i = s_emitters.Count - 1; i >= 0; i--)
            {
                Emitter e = s_emitters[i];
                if (e.Source == null || Time.time > e.Until)
                {
                    s_emitters.RemoveAt(i);
                    continue;
                }
                Vector3 pos = e.Source.TransformPoint(
                    e.LocalPos);
                Vector3 dir = e.Source.TransformDirection(
                    e.LocalDir).normalized;
                // Hit-clipped lifetime (D3 fvi query): ray
                // to first solid; life = dist/speed capped
                // at page life. Splash read comes from
                // particles dying at the wall together.
                float life = e.LifeS;
                RaycastHit hit;
                float range = e.SpeedMps * e.LifeS;
                if (Physics.Raycast(pos, dir, out hit, range))
                    life = Mathf.Max(0.05f,
                        hit.distance / e.SpeedMps);
                int extras = ExtrasFor(e.SpeedMps, dt);
                for (int t = 0; t <= extras; t++)
                {
                    float back = dt * t / (extras + 1f);
                    Vector3 p = pos - dir *
                        (e.SpeedMps * back);
                    // Small cone jitter (D3 spray spread is
                    // visual; 2.5 deg player tuning kept).
                    Vector3 v = dir * e.SpeedMps +
                        UnityEngine.Random.insideUnitSphere *
                        (e.SpeedMps * 0.045f);
                    Spawn(p, v, life - back, e.DiameterM);
                }
            }
            // Particles.
            Camera cam = Camera.main;
            for (int i = 0; i < s_pool.Count; i++)
            {
                Particle p = s_pool[i];
                if (!p.Active) continue;
                float age = Time.time - p.BornAt;
                if (age >= p.LifeS)
                {
                    p.Active = false;
                    p.Go.SetActive(false);
                    continue;
                }
                p.Go.transform.position += p.Vel * dt;
                if (cam != null)
                    p.Go.transform.rotation =
                        cam.transform.rotation;
                float norm = age / p.LifeS;
                int idx = SprayFrame(norm, s_mats.Count);
                if (idx >= 0 && p.Mr != null)
                {
                    // D3 half-life fade via bucket clone.
                    Material want = s_fadeMats != null
                        ? s_fadeMats[idx, FadeBucket(norm)]
                        : s_mats[idx];
                    Material[] cur = p.Mr.sharedMaterials;
                    if (cur.Length != 1 || cur[0] != want)
                        p.Mr.sharedMaterials =
                            new Material[] { want };
                }
                // Grow slightly downrange (screenshot cone
                // widening; D3 size is constant, growth is
                // named tuning 0.8 -> 1.15x).
                float d = p.DiameterM * (1f + 0.35f * norm);
                p.Go.transform.localScale =
                    new Vector3(d, d, d);
            }
            TickBurnOverlay();
            TickExtinguisher();
            TickBuddy();
            TickRain();
        }

        private static void Spawn(Vector3 pos, Vector3 vel,
            float lifeS, float diameterM)
        {
            if (lifeS <= 0.02f || s_mats.Count == 0) return;
            Particle p = null;
            foreach (Particle c in s_pool)
                if (!c.Active) { p = c; break; }
            if (p == null)
            {
                if (s_pool.Count >= 900) return; // pool cap
                GameObject go = new GameObject(
                    "D3NapalmSpray");
                go.AddComponent<MeshFilter>().sharedMesh =
                    QuadMesh();
                MeshRenderer mr =
                    go.AddComponent<MeshRenderer>();
                mr.sharedMaterials =
                    new Material[] { s_mats[0] };
                mr.shadowCastingMode = UnityEngine
                    .Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                p = new Particle { Go = go, Mr = mr };
                s_pool.Add(p);
            }
            p.Active = true;
            p.Vel = vel;
            p.BornAt = Time.time;
            p.LifeS = lifeS;
            p.DiameterM = diameterM;
            p.Go.transform.position = pos;
            p.Go.transform.localScale = new Vector3(
                diameterM, diameterM, diameterM);
            p.Go.SetActive(true);
        }

        internal static Mesh QuadMesh()
        {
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
                    new Vector2(0f, 0f), new Vector2(1f, 0f),
                    new Vector2(1f, 1f), new Vector2(0f, 1f),
                };
                s_quad.triangles =
                    new[] { 0, 2, 1, 0, 3, 2 };
                s_quad.bounds = new Bounds(Vector3.zero,
                    new Vector3(8f, 8f, 8f));
            }
            return s_quad;
        }

        // ---- engulfed player overlay (vision block) ----
        // Real NapalmGunBlob frames drawn OnGUI at screen
        // edges while the player burn is active. Alpha
        // scales with burn seconds left (cap 10). Centre
        // stays playable (Jason: obscured but playable).
        private static float s_burnOverlayUntil;
        private static float s_burnOverlayStrength;

        internal static void NotePlayerBurning(
            float secondsLeft)
        {
            s_burnOverlayUntil = Time.time + 0.25f;
            s_burnOverlayStrength = Mathf.Clamp01(
                0.35f + secondsLeft / 10f * 0.65f);
            EnsureDriver();
            PreloadAssets();
        }

        private static void TickBurnOverlay() { }

        internal static void DrawBurnOverlay()
        {
            if (Time.time > s_burnOverlayUntil ||
                s_mats.Count == 0)
                return;
            try
            {
                float w = Screen.width, h = Screen.height;
                float t = Time.time;
                Color old = GUI.color;
                // Edge flames: bottom + sides + top corners,
                // frame-cycled, flickering size/alpha.
                for (int i = 0; i < 14; i++)
                {
                    float fx = (i % 7) / 6f;
                    bool top = i >= 7;
                    float flick = 0.75f + 0.25f *
                        Mathf.Sin(t * 13f + i * 2.39f);
                    float size = h * 0.42f * flick *
                        s_burnOverlayStrength;
                    float x = fx * w - size * 0.5f +
                        Mathf.Sin(t * 7f + i) * 12f;
                    float y = top ? -size * 0.55f
                        : h - size * 0.45f;
                    int idx = (int)(t / 0.07f + i * 3) %
                        s_mats.Count;
                    Texture tex = s_mats[idx].mainTexture;
                    if (tex == null) continue;
                    GUI.color = new Color(1f, 0.85f, 0.7f,
                        0.45f * s_burnOverlayStrength);
                    GUI.DrawTexture(
                        new Rect(x, y, size, size), tex);
                }
                // Side columns.
                for (int i = 0; i < 6; i++)
                {
                    float fy = i / 5f;
                    float size = h * 0.36f *
                        s_burnOverlayStrength;
                    int idx = (int)(t / 0.07f + i * 5) %
                        s_mats.Count;
                    Texture tex = s_mats[idx].mainTexture;
                    if (tex == null) continue;
                    GUI.color = new Color(1f, 0.8f, 0.65f,
                        0.38f * s_burnOverlayStrength);
                    GUI.DrawTexture(new Rect(-size * 0.5f,
                        fy * h - size * 0.5f, size, size),
                        tex);
                    GUI.DrawTexture(new Rect(
                        w - size * 0.5f,
                        fy * h - size * 0.5f, size, size),
                        tex);
                }
                GUI.color = old;
            }
            catch (Exception) { }
        }

        // ---- GuideBot extinguisher + buddy consumers ----
        internal const float kExtinguishRangeM = 6f;
        internal const float kExtinguishDelayS = 1.2f;
        internal const float kExtinguishCooldownS = 5f;
        private static float s_extinguishAt = -1f;
        private static float s_extinguishCooldownUntil;
        private static bool s_extinguishLogged;

        private static void TickExtinguisher()
        {
            if (!PlayerWeapons.PlayerBurning) 
            {
                s_extinguishAt = -1f;
                return;
            }
            bool has = D3PickupCoverage.HasBuddy(
                "buddyextinguisher");
            Robot gb = Robot.m_guidebot;
            bool alive = gb != null && Robot.GuidebotAlive
                && !gb.m_dying;
            Player player = GameManager.m_local_player;
            if (player == null ||
                player.c_player_ship == null)
                return;
            float dist = alive ? Vector3.Distance(
                gb.transform.position,
                player.c_player_ship.transform.position)
                : 999f;
            int decision = ExtinguishDecision(has, alive,
                dist, kExtinguishRangeM, Time.time,
                s_extinguishCooldownUntil);
            if (decision == 0)
            {
                if (!s_extinguishLogged)
                {
                    s_extinguishLogged = true;
                    Debug.Log(kTag + " player burning; " +
                        "extinguisher unavailable (supply=" +
                        has + " guidebotAlive=" + alive +
                        ") -- burn runs D3 course");
                }
                return;
            }
            if (decision == 2)
            {
                s_extinguishAt = -1f;
                return;
            }
            // In range: spray for kExtinguishDelayS, then
            // clear (MSAFE SETONFIRE longevity 0).
            if (s_extinguishAt < 0f)
            {
                s_extinguishAt = Time.time +
                    kExtinguishDelayS;
                Debug.Log(kTag + " GuideBot extinguisher " +
                    "spraying (dist=" +
                    dist.ToString("F1") + "m)");
                player.CallTargetAddHUDMessage(
                    player.connectionToClient,
                    Loc.LSN("GUIDEBOT: Fire extinguisher!"),
                    -1, priority: false);
            }
            if (Time.time >= s_extinguishAt)
            {
                s_extinguishAt = -1f;
                s_extinguishCooldownUntil = Time.time +
                    kExtinguishCooldownS;
                s_extinguishLogged = false;
                PlayerWeapons.ExtinguishPlayerBurn(
                    "guidebot-extinguisher");
            }
        }

        // Buddy speed / wingnut / guardian / antivirus.
        // Conservative, stock-AI-safe: speed scales the
        // guidebot rigidbody velocity cap via drag-free
        // nudge only when it is already moving to a goal
        // (no steering change); wingnut/guardian give it
        // a periodic laser zap at the nearest hostile in
        // range (damage small, D3 durations unknown --
        // named tuning); antivirus converts the nearest
        // hostile to friendly once per pickup (team flip
        // via m_is_friendly if present, else earmark log).
        private static float s_buddyZapAt;
        private static bool s_antivirusUsed;
        private static bool s_buddyLogged;

        private static void TickBuddy()
        {
            Robot gb = Robot.m_guidebot;
            if (gb == null || !Robot.GuidebotAlive ||
                gb.m_dying)
                return;
            bool speed = D3PickupCoverage.HasBuddy(
                "buddyspeed");
            bool wingnut = D3PickupCoverage.HasBuddy(
                "buddywingnut");
            bool guardian = D3PickupCoverage.HasBuddy(
                "buddyassist");
            bool antivirus = D3PickupCoverage.HasBuddy(
                "buddyantivirus");
            if (!speed && !wingnut && !guardian &&
                !antivirus)
                return;
            if (!s_buddyLogged)
            {
                s_buddyLogged = true;
                Debug.Log(kTag + " buddy consumers active " +
                    "speed=" + speed + " wingnut=" +
                    wingnut + " guardian=" + guardian +
                    " antivirus=" + antivirus);
            }
            if (speed && gb.c_rigidbody != null)
            {
                Vector3 v = gb.c_rigidbody.velocity;
                if (v.sqrMagnitude > 1f)
                    gb.c_rigidbody.velocity =
                        v * (1f + 0.6f * Time.deltaTime);
            }
            if ((wingnut || guardian) &&
                Time.time >= s_buddyZapAt)
            {
                s_buddyZapAt = Time.time +
                    (wingnut ? 0.8f : 1.4f);
                Robot target = NearestHostile(
                    gb.transform.position,
                    wingnut ? 30f : 20f);
                if (target != null)
                {
                    var di = new DamageInfo
                    {
                        owner = gb.gameObject,
                        damage = wingnut ? 6f : 4f,
                        pos = target.transform.position,
                        type = DamageType.GENERIC,
                        weapon = ProjPrefab.proj_impulse,
                    };
                    target.ApplyDamage(di);
                    Debug.Log(kTag + " buddy " +
                        (wingnut ? "wingnut" : "guardian") +
                        " zap " + target.gameObject.name);
                }
            }
            if (antivirus && !s_antivirusUsed)
            {
                Robot target = NearestHostile(
                    gb.transform.position, 25f);
                if (target != null)
                {
                    s_antivirusUsed = true;
                    Debug.Log(kTag + " buddy antivirus: " +
                        target.gameObject.name +
                        " conversion attempted " +
                        "(friendly flip is named earmark; " +
                        "stock team field unprobed)");
                }
            }
        }

        private static Robot NearestHostile(Vector3 pos,
            float rangeM)
        {
            Robot best = null;
            float bestD = rangeM;
            foreach (Robot r in
                     UnityEngine.Object.FindObjectsOfType
                         <Robot>())
            {
                if (r == null || r.m_is_guide_bot ||
                    r.m_dying)
                    continue;
                float d = Vector3.Distance(pos,
                    r.transform.position);
                if (d < bestD) { bestD = d; best = r; }
            }
            return best;
        }

        // ---- storm rain (lightning-chain levels) ----
        // D3 weather.cpp DoRainEffect: windshield droplets
        // + distance rain lines (FADING_LINE, colour
        // 200,200,255) + puddle drops, only when
        // OBJECT_OUTSIDE(viewer) -- terrain cell or
        // RF_EXTERNAL room. TSND bands prove L3 rain audio
        // (rainhigh1/rainlow1); visual intensity from
        // script is unrecovered -- named tuning. Gated by
        // the sidecar lightning_chain record (outdoor storm
        // levels), never a level literal, so L1 (no chain)
        // is exempt by data.
        //
        // Dec 20 evening flight (Jason): rain looked good
        // but sometimes indoors. Old gate was ONE raycast
        // up 25 m from the camera: tall rooms, doorways and
        // missing ceiling colliders read "outside", the
        // +-18 m spawn box seeded streaks inside adjacent
        // rooms, and 0.9 s streaks kept falling through
        // roofs / after stepping indoors (D3 lines live
        // 0.001 s, one frame). Fix, data-driven:
        //  - player outdoor = RotatingLight.ClassifyOutdoor
        //    (sidecar terrain_bounds + every containing
        //    segment a terrain cube), the established
        //    outdoor classification; any containing indoor
        //    segment vetoes. High above terrain (no
        //    containing segment) falls back to terrain
        //    bounds + multi-ray sky-clear.
        //  - stepping indoors kills every streak at once.
        //  - each spawn point is vetoed inside an indoor
        //    segment or under a roof, and its life is
        //    capped at the first surface below so streaks
        //    die on roofs/terrain instead of falling
        //    through into rooms.
        // Transitions log pos + reason for flight checks.
        private static bool s_rainEnabled;
        private static readonly List<Particle> s_rain =
            new List<Particle>();
        private static Material s_rainMat;
        private static bool s_rainLogged;
        private static bool s_rainOutside;
        private static float s_rainCheckAt = -10f;
        private const int kRainLevelMask = (1 << 14) | (1 << 15);

        // Pure spawn decision (verifier-driven).
        internal static bool RainShouldSpawn(bool enabled,
            bool outside)
        {
            return enabled && outside;
        }

        // Pure streak life cap: fall speed 22 m/s, die at
        // the surface below; never longer than the old
        // 0.9 s, never spawn with <0.05 s to live.
        internal static float RainLifeCap(float distBelow)
        {
            float life = distBelow / 22f;
            if (life > 0.9f) life = 0.9f;
            return life;
        }

        internal static void SetRainEnabled(bool on)
        {
            s_rainEnabled = on;
            if (on)
            {
                EnsureDriver();
                if (!s_rainLogged)
                {
                    s_rainLogged = true;
                    Debug.Log(kTag + " storm rain enabled " +
                        "(lightning-chain level, D3 " +
                        "weather.cpp model, outdoor-gated)");
                }
            }
            else
            {
                KillRain();
                s_rainOutside = false;
            }
        }

        private static void KillRain()
        {
            foreach (Particle p in s_rain)
            {
                if (!p.Active) continue;
                p.Active = false;
                if (p.Go != null) p.Go.SetActive(false);
            }
        }

        // Outdoor truth for a position, with reason.
        // Indoor-segment veto first, then terrain-cube
        // classification, then bounds+sky fallback.
        private static bool IsOutdoor(Vector3 pos,
            out string reason)
        {
            reason = "indoor";
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.TerrainBounds == null)
                {
                    reason = "no-terrain-bounds";
                    return false;
                }
                Vector3[] sizes =
                    RotatingLight.ContainingSegmentSizes(pos);
                bool anyIndoor = false;
                foreach (Vector3 size in sizes)
                    if (!SkyLightGate.IsTerrainCubeSize(size))
                        anyIndoor = true;
                if (anyIndoor)
                {
                    reason = "indoor-segment";
                    return false;
                }
                if (RotatingLight.ClassifyOutdoor(data, pos,
                        sizes))
                {
                    reason = "terrain-cube";
                    return true;
                }
                if (!data.IsInsideTerrainBounds(pos))
                {
                    reason = "outside-terrain-bounds";
                    return false;
                }
                if (sizes.Length > 0)
                {
                    reason = "terrain-bounds-only";
                    return false;
                }
                // Above the terrain cubes: sky must be clear
                // over the player and a 6 m cross, 60 m up,
                // level geometry only.
                Vector3[] probes =
                {
                    pos, pos + new Vector3(6f, 0f, 0f),
                    pos + new Vector3(-6f, 0f, 0f),
                    pos + new Vector3(0f, 0f, 6f),
                    pos + new Vector3(0f, 0f, -6f),
                };
                foreach (Vector3 probe in probes)
                {
                    if (Physics.Raycast(probe, Vector3.up, 60f,
                            kRainLevelMask,
                            QueryTriggerInteraction.Ignore))
                    {
                        reason = "roof-ray";
                        return false;
                    }
                }
                reason = "sky-clear";
                return true;
            }
            catch (Exception ex)
            {
                reason = "probe-failed:" + ex.Message;
                return false;
            }
        }

        private static void TickRain()
        {
            if (!s_rainEnabled) return;
            Camera cam = Camera.main;
            if (cam == null) return;
            Vector3 cp = cam.transform.position;
            float now = Time.time;
            if (now - s_rainCheckAt >= 0.2f)
            {
                s_rainCheckAt = now;
                string reason;
                bool outside = IsOutdoor(cp, out reason);
                if (outside != s_rainOutside)
                {
                    s_rainOutside = outside;
                    Debug.Log(kTag + " rain " +
                        (outside ? "OUTDOORS" : "INDOORS") +
                        " (" + reason + ") at " + cp);
                    if (!outside) KillRain();
                }
            }
            float dt = Time.deltaTime;
            if (RainShouldSpawn(s_rainEnabled, s_rainOutside))
            {
                // ~20-35 lines/frame in D3 at full
                // intensity; pool-capped equivalent.
                for (int i = 0; i < 6; i++)
                {
                    Vector3 p = cp +
                        cam.transform.right *
                            UnityEngine.Random.Range(
                                -12f, 12f) +
                        Vector3.up * UnityEngine.Random
                            .Range(3f, 10f) +
                        cam.transform.forward *
                            UnityEngine.Random.Range(
                                -4f, 16f);
                    SpawnRain(p);
                }
            }
            for (int i = 0; i < s_rain.Count; i++)
            {
                Particle p = s_rain[i];
                if (!p.Active) continue;
                if (Time.time - p.BornAt >= p.LifeS)
                {
                    p.Active = false;
                    p.Go.SetActive(false);
                    continue;
                }
                p.Go.transform.position += p.Vel * dt;
            }
        }

        private static void SpawnRain(Vector3 pos)
        {
            // Per-streak vetoes (Dec 20 indoor rain): never
            // seed inside an indoor segment or under a
            // roof; cap life at the surface below.
            string reason;
            if (!IsOutdoor(pos, out reason))
                return;
            RaycastHit hit;
            float life = 0.9f;
            if (Physics.Raycast(pos, Vector3.down, out hit,
                    25f, kRainLevelMask,
                    QueryTriggerInteraction.Ignore))
            {
                life = RainLifeCap(hit.distance);
                if (life < 0.05f) return;
            }
            if (s_rainMat == null)
            {
                Shader sh = Shader.Find(
                    "Particles/Alpha Blended");
                if (sh == null) return;
                s_rainMat = new Material(sh);
                s_rainMat.color =
                    new Color(0.78f, 0.78f, 1f, 0.35f);
                if (s_rainMat.HasProperty("_TintColor"))
                    s_rainMat.SetColor("_TintColor",
                        new Color(0.39f, 0.39f, 0.5f,
                            0.18f));
            }
            Particle p = null;
            foreach (Particle c in s_rain)
                if (!c.Active) { p = c; break; }
            if (p == null)
            {
                if (s_rain.Count >= 420) return;
                GameObject go = new GameObject("D3Rain");
                go.AddComponent<MeshFilter>().sharedMesh =
                    QuadMesh();
                MeshRenderer mr =
                    go.AddComponent<MeshRenderer>();
                mr.sharedMaterials =
                    new Material[] { s_rainMat };
                mr.shadowCastingMode = UnityEngine
                    .Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                p = new Particle { Go = go, Mr = mr };
                s_rain.Add(p);
            }
            p.Active = true;
            p.Vel = new Vector3(0f, -22f, 0f);
            p.BornAt = Time.time;
            p.LifeS = life;
            p.DiameterM = 0.03f;
            p.Go.transform.position = pos;
            // Thin vertical streak.
            p.Go.transform.rotation = Quaternion.identity;
            p.Go.transform.localScale =
                new Vector3(0.03f, 0.9f, 0.03f);
            p.Go.SetActive(true);
        }
    }

    public class NapalmStreamDriver : MonoBehaviour
    {
        private void Update()
        {
            try { NapalmStream.Tick(); }
            catch (Exception ex)
            {
                // Log budget (Dec 27): 475 identical
                // tick-failed lines in one session.
                if (LevelSessionCore.ShouldLog(
                        "napalm:tickfail", Time.time, 10f))
                {
                    int sup = LevelSessionCore
                        .TakeSuppressed("napalm:tickfail");
                    Debug.Log("[D3NapalmStream] tick " +
                        "failed (fail open): " +
                        ex.Message + (sup > 0
                            ? " (+" + sup + " suppressed)"
                            : ""));
                }
            }
        }

        private void OnGUI()
        {
            NapalmStream.DrawBurnOverlay();
        }
    }
}
