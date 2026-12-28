using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // D3 generic-death explosion (Dec 20 2026, Jason: L3
    // antennas "just disappear; in real Descent 3 they
    // explode").
    //
    // D3 truth (table.gam + fireball.cpp, converter
    // d3_barrel_blasts.py carries the sourcing): a generic
    // death with DF_FIREBALL/DF_BREAKS_APART shows the
    // fireball sprite animation and plays the object
    // explode sound (empty slot = DefaultRobotExplode1/2
    // at 50/50).  Collectortarget (the antenna target,
    // HP 50, destroyable) has death_types probability 0,
    // so GenerateDefaultDeath applies: DF_FIREBALL +
    // DF_BREAKS_APART, delay 0, instant.  Its page impact
    // is 0/0/0 -- NO shockwave damage; the explosion is
    // visual + sound only, and this file adds no damage
    // for it.  (Barrels keep their BarrelBlast shockwave;
    // this adds the missing D3 fireball visual/sound on
    // top of the stock carrier particles.)
    //
    // Art is the real D3 hog art, never procedural:
    // ExplosionAA.oaf (14 frames) + ExplosionBB.oaf (13)
    // + SmokePuff.oaf (9), 64x64, frametime 0.07 s, staged
    // by tools/stage_explosion_assets.py into poc materials
    // mat_explosion_<set>_<i> (napalm-blob recipe:
    // AA/BB saturate/additive Dec 22 B slice, smoke alpha, neutral
    // tint).  Sound is the real DefaultRobotExplode1b/2b
    // pair already in the poc (Wave 2B), played positional
    // at the sound-page distances scaled x0.20 (min
    // 150/140 -> 30/28 m, max 300/310 -> 60/62 m, import
    // volume 1.0).
    //
    // Universal consumer: Spawn(pos, diameterM, label) --
    // diameter comes from the dying object's own bounds at
    // the call site, no level literals.  Callers:
    // LightningChain collector/tower death, BarrelBlast
    // bound-clutter death, and (Dec 26 2026) D3BotDeath
    // bot deaths -- stock burst/debris suppressed there,
    // fireball spawned silent because DoorBotSounds
    // already swaps the bot death cue (one explode sound).
    // Fail-open: missing poc assets log once
    // and spawn nothing (stock behaviour stands).
    // Dec 27 2026 hybrid trial: transparency contract --
    // AA/BB saturate/additive (SrcAlpha/One, dst=1),
    // smoke alpha, blast ring additive, all queue 3000
    // ZWrite off depth-tested, sorting smoke 20 <
    // fireball 30 < ring 40; frame textures Bilinear +
    // aniso 4 (poc probe: filter Bilinear, aniso 1, no
    // mips, queue 3000, ZWrite 0, zTest LEqual). Nothing
    // here writes depth or renders opaque.
    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixRescueChain)]
    public class UserLevelLoader_PostLoadCleanup_D3DeathExplosion
    {
        static void Prefix()
        {
            try { D3DeathExplosion.PreloadPocAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[D3DeathExplosion] poc preload " +
                    "failed: " + ex);
            }
        }
    }

    internal static class D3DeathExplosion
    {
        private const string kTag = "[D3DeathExplosion]";
        // .oaf frametime for all three sets (measured).
        internal const float kFrameTimeS = 0.07f;
        // The fireball art fills ~60% of the 64x64 frame
        // (render proof Dec 20), so the quad is larger than
        // the visible fireball diameter the caller asks for.
        internal const float kQuadOverDiameter = 1.6f;

        private static readonly Dictionary<string, Material[]>
            s_frames = new Dictionary<string, Material[]>();
        private static readonly List<AudioClip> s_clips =
            new List<AudioClip>();
        private static Mesh s_quadMesh;
        private static Material s_ringMat;
        private static Mesh s_ringMesh;
        private static bool s_missingLogged;

        // Pure math (verifier reflection): quad size for a
        // requested visible fireball diameter.
        public static float QuadSizeM(float diameterM)
        {
            return diameterM * kQuadOverDiameter;
        }

        // Pure math: frame index at elapsed time, -1 when
        // the animation is finished (no looping).
        public static int FrameIndex(float elapsedS,
            int frameCount, float frameTimeS)
        {
            if (frameCount <= 0 || frameTimeS <= 0f ||
                elapsedS < 0f)
                return -1;
            int idx = (int)(elapsedS / frameTimeS);
            return idx >= frameCount ? -1 : idx;
        }

        // Pure math: D3 default explode pair pick (50/50).
        public static int ClipIndex(float rng01, int count)
        {
            if (count <= 0)
                return -1;
            int pick = (int)(rng01 * count);
            if (pick < 0) pick = 0;
            if (pick >= count) pick = count - 1;
            return pick;
        }

        // Dec 27 2026 SpawnFire hero layer: frame
        // material access for spewer billboards (AA/BB
        // saturate clones, queue 3000, ZWrite off).
        internal static int FrameCount(string setKey)
        {
            PreloadPocAssets();
            Material[] arr;
            return s_frames.TryGetValue(setKey, out arr)
                ? arr.Length : 0;
        }

        internal static Material FrameMaterial(
            string setKey, int index)
        {
            Material[] arr;
            if (!s_frames.TryGetValue(setKey, out arr) ||
                arr.Length == 0)
                return null;
            if (index < 0) index = 0;
            if (index >= arr.Length)
                index = arr.Length - 1;
            return arr[index];
        }

        internal static void PreloadPocAssets()
        {
            // Retry saturate on already-loaded fireball
            // frames if an earlier preload ran without a
            // donor shader (idempotent, Dec 22 audit).
            foreach (string key in new[] { "aa", "bb" })
            {
                Material[] arr;
                if (s_frames.TryGetValue(key, out arr))
                {
                    var list = new List<Material>(arr);
                    if (NapalmStream.SaturateInPlace(list))
                        s_frames[key] = list.ToArray();
                }
            }
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                foreach (KeyValuePair<string, int> set in
                         new[] {
                             new KeyValuePair<string, int>(
                                 "aa", 14),
                             new KeyValuePair<string, int>(
                                 "bb", 13),
                             new KeyValuePair<string, int>(
                                 "smoke", 9),
                         })
                {
                    if (s_frames.ContainsKey(set.Key))
                        continue;
                    var mats = new List<Material>();
                    for (int i = 0; i < set.Value; i++)
                    {
                        Material m = bundle.LoadAsset<Material>(
                            "mat_explosion_" + set.Key + "_" + i);
                        if (m == null)
                            break;
                        mats.Add(m);
                    }
                    if (mats.Count == set.Value)
                    {
                        // Dec 22 2026 B slice: D3 fireball draw
                        // is saturate/additive (FIREBALL_ALPHA
                        // 0.9), not alpha-blended. AA/BB are
                        // fireballs -> saturate clones (napalm
                        // mechanism); smoke stays alpha.
                        if (set.Key == "aa" || set.Key == "bb")
                            NapalmStream.SaturateInPlace(mats);
                        foreach (Material m in mats)
                        {
                            m.renderQueue = 3000;
                            Texture tex = m.mainTexture;
                            if (tex != null)
                            {
                                tex.filterMode =
                                    FilterMode.Bilinear;
                                if (tex.anisoLevel < 4)
                                    tex.anisoLevel = 4;
                            }
                        }
                        s_frames[set.Key] = mats.ToArray();
                        Debug.Log(kTag + " preloaded " +
                            set.Key + " frames=" + mats.Count
                            + " shader=" + mats[0].shader.name
                            + " queue=" + mats[0].renderQueue
                            + " filter=Bilinear aniso>=4");
                    }
                }
                if (s_clips.Count == 0)
                {
                    foreach (string name in new[]
                             { "DefaultRobotExplode1b",
                               "DefaultRobotExplode2b" })
                    {
                        AudioClip clip =
                            bundle.LoadAsset<AudioClip>(name);
                        if (clip != null)
                            s_clips.Add(clip);
                    }
                    if (s_clips.Count > 0)
                        Debug.Log(kTag + " preloaded explode " +
                            "clips=" + s_clips.Count);
                }
                if (s_ringMat == null)
                {
                    Material ring = bundle.LoadAsset<Material>(
                        "mat_blast_ring_fire");
                    if (ring != null)
                    {
                        s_ringMat = new Material(ring);
                        s_ringMat.renderQueue = 3000;
                        Texture tex = s_ringMat.mainTexture;
                        if (tex != null)
                        {
                            tex.filterMode =
                                FilterMode.Bilinear;
                            if (tex.anisoLevel < 4)
                                tex.anisoLevel = 4;
                        }
                        Debug.Log(kTag + " preloaded blast" +
                            " ring shader="
                            + s_ringMat.shader.name
                            + " queue=3000");
                    }
                }
            }
        }

        private static Mesh QuadMesh()
        {
            if (s_quadMesh != null)
                return s_quadMesh;
            var mesh = new Mesh();
            mesh.name = "D3DeathExplosionQuad";
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
            };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(1f, 1f), new Vector2(0f, 1f),
            };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.bounds = new Bounds(Vector3.zero,
                new Vector3(4f, 4f, 4f));
            s_quadMesh = mesh;
            return mesh;
        }

        // Spawn the D3 death fireball at pos.  diameterM is
        // the visible fireball diameter (caller's bounds).
        internal static void Spawn(Vector3 pos,
            float diameterM, string label,
            bool playSound = true)
        {
            try
            {
                Material[] aa, bb, smoke;
                if (!s_frames.TryGetValue("aa", out aa) ||
                    !s_frames.TryGetValue("bb", out bb) ||
                    !s_frames.TryGetValue("smoke", out smoke))
                {
                    // Bundle may still be loaded on a late
                    // first call; try once, then fail open.
                    PreloadPocAssets();
                    if (!s_frames.TryGetValue("aa", out aa))
                    {
                        if (!s_missingLogged)
                        {
                            s_missingLogged = true;
                            Debug.Log(kTag + " explosion " +
                                "materials missing; stock " +
                                "death visual stands " +
                                "(earmark)");
                        }
                        return;
                    }
                    s_frames.TryGetValue("bb", out bb);
                    s_frames.TryGetValue("smoke", out smoke);
                }
                float d = Mathf.Max(0.5f, diameterM);
                var root = new GameObject(
                    "D3DeathExplosion_" + label);
                root.transform.position = pos;
                var driver = root.AddComponent<
                    D3DeathExplosionDriver>();
                driver.Begin(pos, d, aa, bb, smoke);
                // Positional default explode sound, 50/50,
                // sound-page distances x0.20.
                int pick = playSound ? ClipIndex(
                    UnityEngine.Random.value, s_clips.Count)
                    : -1;
                if (pick >= 0)
                {
                    AudioSource src =
                        root.AddComponent<AudioSource>();
                    src.playOnAwake = false;
                    // D3 linear falloff (slice 4).
                    D3AudioFalloff.Configure(src,
                        pick == 0 ? 30f : 28f,
                        pick == 0 ? 60f : 62f);
                    src.volume = 1f;
                    src.PlayOneShot(s_clips[pick], 1f);
                }
                Debug.Log(kTag + " explosion " + label +
                    " at " + pos.ToString("0.0") +
                    " diameter=" + d.ToString("0.0") +
                    "m clip=" + pick);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " spawn failed (fail " +
                    "open): " + ex.Message);
            }
        }

        // Explode clip only, no D3 sprite (Dec 27
        // flight2 bound props/buildings: Overload
        // burst visual, D3 explode sound retained).
        internal static void PlayExplodeClipAt(
            Vector3 pos, string label)
        {
            try
            {
                if (s_clips.Count == 0)
                    PreloadPocAssets();
                int pick = ClipIndex(
                    UnityEngine.Random.value,
                    s_clips.Count);
                if (pick < 0) return;
                var root = new GameObject(
                    "D3ExplodeClip_" + label);
                root.transform.position = pos;
                AudioSource src =
                    root.AddComponent<AudioSource>();
                src.playOnAwake = false;
                D3AudioFalloff.Configure(src,
                    pick == 0 ? 30f : 28f,
                    pick == 0 ? 60f : 62f);
                src.volume = 1f;
                src.PlayOneShot(s_clips[pick], 1f);
                UnityEngine.Object.Destroy(root,
                    s_clips[pick].length + 0.5f);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " clip failed (fail "
                    + "open): " + ex.Message);
            }
        }

        // Smoke-only puff (DF_DEBRIS_SMOKES / delay smokes):
        // alpha queue 3000 ZWrite off, sorting 20.
        internal static void SpawnSmoke(Vector3 pos,
            float diameterM, string label)
        {
            try
            {
                Material[] smoke;
                if (!s_frames.TryGetValue("smoke", out smoke))
                {
                    PreloadPocAssets();
                    if (!s_frames.TryGetValue("smoke",
                            out smoke))
                        return;
                }
                var root = new GameObject(
                    "D3DeathSmoke_" + label);
                root.transform.position = pos;
                var driver = root.AddComponent<
                    D3DeathExplosionDriver>();
                driver.BeginSmoke(pos,
                    Mathf.Max(0.4f, diameterM), smoke);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " smoke spawn failed"
                    + " (fail open): " + ex.Message);
            }
        }

        // DF_BLAST_RING: additive annulus, radius grows
        // 0 -> radiusM over DAMAGE_RING_TIME 1.5 s, alpha
        // fades, queue 3000 ZWrite off sorting 40,
        // camera-facing (never an opaque disc).
        internal static void SpawnBlastRing(Vector3 pos,
            float radiusM, string label)
        {
            try
            {
                if (s_ringMat == null)
                    PreloadPocAssets();
                if (s_ringMat == null)
                {
                    Debug.Log(kTag + " blast ring material"
                        + " missing; ring skipped (earmark)");
                    return;
                }
                var go = new GameObject(
                    "D3BlastRing_" + label);
                go.transform.position = pos;
                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = RingMesh();
                var mr = go.AddComponent<MeshRenderer>();
                Material mat = new Material(s_ringMat);
                mat.renderQueue = 3000;
                mr.sharedMaterial = mat;
                mr.sortingOrder = 40;
                mr.shadowCastingMode = UnityEngine.Rendering
                    .ShadowCastingMode.Off;
                mr.receiveShadows = false;
                var driver = go.AddComponent<
                    D3BlastRingDriver>();
                driver.Begin(radiusM, mat);
                Debug.Log(kTag + " blast ring " + label
                    + " radius=" + radiusM.ToString("0.0")
                    + "m time=1.5s shader=" + mat.shader.name
                    + " queue=3000");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " blast ring failed"
                    + " (fail open): " + ex.Message);
            }
        }

        private static Mesh RingMesh()
        {
            if (s_ringMesh != null)
                return s_ringMesh;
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
            s_ringMesh = new Mesh
            {
                vertices = verts,
                uv = uvs,
                colors = colors,
                triangles = tris,
            };
            s_ringMesh.RecalculateBounds();
            return s_ringMesh;
        }

        // Upward explosion column (Dec 20 2026, L3
        // center tower): stacked D3 fireballs rising
        // heightM, diameter tapering -- the tower does
        // not just disappear. Pure count helper for the
        // verifier.
        public static int ColumnCount(float heightM)
        {
            int n = (int)(heightM / 2.5f);
            if (n < 3) n = 3;
            if (n > 8) n = 8;
            return n;
        }

        internal static void SpawnColumn(Vector3 basePos,
            float heightM, float diameterM, string label)
        {
            int n = ColumnCount(heightM);
            for (int i = 0; i < n; i++)
            {
                float f = n <= 1 ? 0f : i / (float)(n - 1);
                Vector3 pos = basePos + Vector3.up *
                    (2f + f * heightM) +
                    UnityEngine.Random.insideUnitSphere *
                    (1.5f * f);
                float d = diameterM * (1.15f - 0.55f * f);
                Spawn(pos, d, label + "-" + i);
            }
            Debug.Log(kTag + " column " + label +
                " count=" + n + " height=" + heightM +
                "m");
        }

        internal static Mesh SharedQuadMesh()
        {
            return QuadMesh();
        }
    }

    // One explosion: main AA fireball, offset BB blast,
    // delayed smaller AA secondary (breaks-apart read),
    // rising smoke puff, decaying orange point light.
    // Billboards copy camera rotation (napalm precedent).
    internal class D3DeathExplosionDriver : MonoBehaviour
    {
        private class Sprite
        {
            public GameObject Go;
            public MeshRenderer Mr;
            public Material[] Frames;
            public float DelayS, FrameTimeS, RiseM;
            public Vector3 BasePos;
        }

        private readonly List<Sprite> m_sprites =
            new List<Sprite>();
        private Light m_light;
        private float m_started, m_diameter, m_lifeS;

        internal void Begin(Vector3 pos, float diameterM,
            Material[] aa, Material[] bb, Material[] smoke)
        {
            m_started = Time.time;
            m_diameter = diameterM;
            // Smoke tail decides total life.
            m_lifeS = 0.35f + (smoke != null
                ? smoke.Length * 0.09f : 0f) + 0.2f;
            AddSprite(aa, pos, diameterM, 0f,
                D3DeathExplosion.kFrameTimeS, 0f, 30);
            if (bb != null)
                AddSprite(bb,
                    pos + UnityEngine.Random.insideUnitSphere
                        * diameterM * 0.18f,
                    diameterM * 0.85f, 0.05f,
                    D3DeathExplosion.kFrameTimeS, 0f, 30);
            AddSprite(aa,
                pos + Vector3.up * diameterM * 0.35f
                    + UnityEngine.Random.insideUnitSphere
                        * diameterM * 0.15f,
                diameterM * 0.55f, 0.14f,
                D3DeathExplosion.kFrameTimeS, 0f, 30);
            if (smoke != null)
                AddSprite(smoke, pos, diameterM * 1.15f,
                    0.35f, 0.09f, diameterM * 0.45f, 20);
            var lightGo = new GameObject("ExplosionLight");
            lightGo.transform.SetParent(transform, false);
            m_light = lightGo.AddComponent<Light>();
            m_light.type = LightType.Point;
            m_light.color = new Color(1f, 0.55f, 0.2f);
            m_light.range = diameterM * 4f;
            m_light.intensity = 2.2f;
        }

        internal void BeginSmoke(Vector3 pos,
            float diameterM, Material[] smoke)
        {
            m_started = Time.time;
            m_diameter = diameterM;
            m_lifeS = smoke.Length * 0.09f + 0.2f;
            AddSprite(smoke, pos, diameterM, 0f, 0.09f,
                diameterM * 0.45f, 20);
        }

        private void AddSprite(Material[] frames, Vector3 pos,
            float diameterM, float delayS, float frameTimeS,
            float riseM, int sortingOrder)
        {
            if (frames == null || frames.Length == 0)
                return;
            var go = new GameObject("ExplosionSprite");
            go.transform.position = pos;
            float q = D3DeathExplosion.QuadSizeM(diameterM);
            go.transform.localScale = new Vector3(q, q, q);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh =
                D3DeathExplosion.SharedQuadMesh();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new Material[] { frames[0] };
            mr.sortingOrder = sortingOrder;
            mr.shadowCastingMode = UnityEngine.Rendering
                .ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.enabled = false;
            m_sprites.Add(new Sprite
            {
                Go = go, Mr = mr, Frames = frames,
                DelayS = delayS, FrameTimeS = frameTimeS,
                RiseM = riseM, BasePos = pos,
            });
        }

        private void LateUpdate()
        {
            float elapsed = Time.time - m_started;
            if (elapsed >= m_lifeS)
            {
                foreach (Sprite s in m_sprites)
                    if (s.Go != null)
                        Destroy(s.Go);
                Destroy(gameObject);
                return;
            }
            Camera cam = Camera.main;
            foreach (Sprite s in m_sprites)
            {
                if (s.Go == null)
                    continue;
                int idx = D3DeathExplosion.FrameIndex(
                    elapsed - s.DelayS, s.Frames.Length,
                    s.FrameTimeS);
                if (idx < 0)
                {
                    s.Mr.enabled = false;
                    continue;
                }
                s.Mr.enabled = true;
                if (cam != null)
                    s.Go.transform.rotation =
                        cam.transform.rotation;
                if (s.RiseM > 0f)
                {
                    float f = (elapsed - s.DelayS) /
                        (s.Frames.Length * s.FrameTimeS);
                    s.Go.transform.position = s.BasePos +
                        Vector3.up * s.RiseM *
                        Mathf.Clamp01(f);
                }
                Material[] cur = s.Mr.sharedMaterials;
                if (cur.Length != 1 || cur[0] != s.Frames[idx])
                    s.Mr.sharedMaterials =
                        new Material[] { s.Frames[idx] };
            }
            if (m_light != null)
            {
                float f = Mathf.Clamp01(elapsed / 0.55f);
                m_light.intensity = 2.2f * (1f - f);
                m_light.enabled = f < 1f;
            }
        }
    }

    internal class D3BlastRingDriver : MonoBehaviour
    {
        private float m_started, m_radius;
        private Material m_mat;
        internal void Begin(float radiusM, Material mat)
        {
            m_started = Time.time;
            m_radius = radiusM;
            m_mat = mat;
        }
        private void LateUpdate()
        {
            float elapsed = Time.time - m_started;
            if (elapsed >= 1.5f)
            {
                Destroy(gameObject);
                return;
            }
            float f = elapsed / 1.5f;
            float r = Mathf.Max(0.01f, m_radius * f);
            transform.localScale = new Vector3(r, r, r);
            Camera cam = Camera.main;
            if (cam != null)
                transform.rotation = cam.transform.rotation;
            if (m_mat != null
                && m_mat.HasProperty("_TintColor"))
                m_mat.SetColor("_TintColor",
                    new Color(0.5f, 0.5f, 0.5f,
                        0.45f * (1f - f)));
        }
    }
}
