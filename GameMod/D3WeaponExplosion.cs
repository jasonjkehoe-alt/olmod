using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // D3 weapon explosion art consumer (Dec 21 2026,
    // overnight L1 weapon slice).  The sidecar has carried
    // each secondary's weapon-page explode_image /
    // explode_time / explode_size_m since Dec 16, but the
    // explosion visual was the stock carrier's (named
    // earmark in PlayerSecondaries).  Art is now staged in
    // poc: every distinct explode_image/smoke/particle name
    // on the 88 table.gam weapon pages, real hog .oaf/.ogf
    // frames as mat_weaponfx_<key>_<i> (converter
    // tools/stage_weapon_fx_assets.py, 38 sets / 200
    // frames; BlastRing* keeps its annulus consumer in
    // BotMelee, SAMPLE TEXTURE unresolved in D3 data).
    //
    // Spawn(pos, explodeImage, diameterM, durationS,
    // label): billboard quad cycling the set's frames over
    // the D3 explode_time (frame time = duration / frames;
    // single-frame .ogf hits hold for the duration),
    // diameter = D3 explode_size at converter scale.
    // Fail-open: unknown image / missing poc set logs once
    // per image and spawns nothing (stock carrier
    // explosion stands).  No damage, no light: the carrier
    // blast/light already fired in Projectile.Explode.
    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixRescueChain)]
    public class UserLevelLoader_PostLoadCleanup_D3WeaponExplosion
    {
        static void Prefix()
        {
            try { D3WeaponExplosion.PreloadPocAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[D3WeaponExplosion] poc preload " +
                    "failed: " + ex);
            }
        }
    }

    internal static class D3WeaponExplosion
    {
        private const string kTag = "[D3WeaponExplosion]";
        private const int kMaxFrames = 32;

        private static readonly Dictionary<string, Material[]>
            s_frames = new Dictionary<string, Material[]>();
        private static readonly HashSet<string> s_missLogged =
            new HashSet<string>();
        private static bool s_preloaded;

        // Pure: sidecar explode_image -> poc set key
        // (lowercase alnum, mirrors stage script key_for).
        public static string KeyFor(string explodeImage)
        {
            if (string.IsNullOrEmpty(explodeImage))
                return null;
            var chars = new List<char>();
            foreach (char c in explodeImage)
            {
                if (c >= 'A' && c <= 'Z')
                    chars.Add((char)(c + 32));
                else if ((c >= 'a' && c <= 'z') ||
                         (c >= '0' && c <= '9'))
                    chars.Add(c);
            }
            return chars.Count == 0
                ? null : new string(chars.ToArray());
        }

        // Pure: frame index over the D3 explode_time,
        // -1 when finished.  Single frame holds.
        public static int FrameIndex(float elapsedS,
            int frameCount, float durationS)
        {
            if (frameCount <= 0 || durationS <= 0f ||
                elapsedS < 0f || elapsedS >= durationS)
                return -1;
            if (frameCount == 1)
                return 0;
            int idx = (int)(elapsedS / durationS * frameCount);
            return idx >= frameCount ? frameCount - 1 : idx;
        }

        // Pure: quad diameter.  D3 explode_size is the
        // sprite size; floor keeps tiny hits visible.
        public static float QuadSizeM(float diameterM)
        {
            return Mathf.Max(0.3f, diameterM);
        }

        internal static void PreloadPocAssets()
        {
            if (s_preloaded)
                return;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                // Probe the known secondary/primary sets by
                // loading frame 0.. until a miss; sets are
                // discovered from material names in bundle.
                foreach (string assetName in
                         bundle.GetAllAssetNames())
                {
                    string file = assetName;
                    int slash = file.LastIndexOf('/');
                    if (slash >= 0)
                        file = file.Substring(slash + 1);
                    if (!file.StartsWith("mat_weaponfx_"))
                        continue;
                    string rest = file.Substring(
                        "mat_weaponfx_".Length);
                    int dot = rest.LastIndexOf('.');
                    if (dot > 0)
                        rest = rest.Substring(0, dot);
                    int us = rest.LastIndexOf('_');
                    if (us <= 0)
                        continue;
                    string key = rest.Substring(0, us);
                    if (s_frames.ContainsKey(key))
                        continue;
                    var mats = new List<Material>();
                    for (int i = 0; i < kMaxFrames; i++)
                    {
                        Material m = bundle.LoadAsset<Material>(
                            "mat_weaponfx_" + key + "_" + i);
                        if (m == null)
                            break;
                        mats.Add(m);
                    }
                    if (mats.Count > 0)
                        s_frames[key] = mats.ToArray();
                }
            }
            if (s_frames.Count > 0)
            {
                s_preloaded = true;
                int frames = 0;
                foreach (Material[] m in s_frames.Values)
                    frames += m.Length;
                Debug.Log(kTag + " preloaded sets=" +
                    s_frames.Count + " frames=" + frames);
            }
        }

        internal static void Spawn(Vector3 pos,
            string explodeImage, float diameterM,
            float durationS, string label)
        {
            try
            {
                string key = KeyFor(explodeImage);
                if (key == null || durationS <= 0f)
                    return;
                Material[] frames;
                if (!s_frames.TryGetValue(key, out frames))
                {
                    PreloadPocAssets();
                    if (!s_frames.TryGetValue(key, out frames))
                    {
                        if (s_missLogged.Add(key))
                            Debug.Log(kTag + " no poc set for " +
                                explodeImage + " (key " + key +
                                "); stock carrier explosion " +
                                "stands (earmark)");
                        return;
                    }
                }
                var root = new GameObject(
                    "D3WeaponExplosion_" + label);
                root.transform.position = pos;
                var driver = root.AddComponent<
                    D3WeaponExplosionDriver>();
                driver.Begin(pos, QuadSizeM(diameterM),
                    durationS, frames);
                Debug.Log(kTag + " " + label + " image=" +
                    explodeImage + " frames=" + frames.Length +
                    " diameter=" + diameterM.ToString("0.0") +
                    "m duration=" + durationS.ToString("0.00") +
                    "s at " + pos.ToString("0.0"));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " spawn failed (fail open): " +
                    ex.Message);
            }
        }

        // Spawn-submunition visual (Dec 22 2026 frag):
        // billboard following the projectile for its D3
        // life, cycling the spawn page's particle/
        // fire_image frame set (frag particles:
        // orangespark, 6 frames staged in poc).  Before
        // this the submunition visual was hidden outright
        // (HideVisual, stock flak) -- Jason fired Frag,
        // the burst ran (log count=20) and no fragments
        // were visible.  Fail-open on missing set.
        internal static bool SpawnFollow(Projectile proj,
            string art, float sizeM, float lifeS,
            string label)
        {
            try
            {
                string key = KeyFor(art);
                if (key == null || proj == null
                        || lifeS <= 0f)
                    return false;
                Material[] frames;
                if (!s_frames.TryGetValue(key, out frames))
                {
                    PreloadPocAssets();
                    if (!s_frames.TryGetValue(key,
                            out frames))
                    {
                        if (s_missLogged.Add(key))
                            Debug.Log(kTag + " no poc set "
                                + "for spawn art " + art
                                + " (key " + key + "); "
                                + "submunition visual "
                                + "hidden (earmark)");
                        return false;
                    }
                }
                var root = new GameObject(
                    "D3SpawnVisual_" + label);
                root.transform.position =
                    proj.transform.position;
                var driver = root.AddComponent<
                    D3WeaponExplosionDriver>();
                driver.BeginFollow(proj.transform,
                    QuadSizeM(sizeM), lifeS, frames);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " spawn visual failed "
                    + "(fail open): " + ex.Message);
                return false;
            }
        }

        // Trail puff (class 11): same staged frame sets,
        // growing quad over the puff life.  Quiet on miss
        // (Spawn already logs the set miss once).
        internal static bool SpawnPuff(Vector3 pos,
            string smoke, string label)
        {
            try
            {
                string key = KeyFor(smoke);
                if (key == null)
                    return false;
                Material[] frames;
                if (!s_frames.TryGetValue(key, out frames))
                {
                    PreloadPocAssets();
                    if (!s_frames.TryGetValue(key, out frames))
                    {
                        if (s_missLogged.Add(key))
                            Debug.Log(kTag + " no poc set for " +
                                smoke + " (key " + key +
                                "); no trail puff (earmark)");
                        return false;
                    }
                }
                var root = new GameObject(
                    "D3WeaponTrailPuff_" + label);
                root.transform.position = pos;
                var driver = root.AddComponent<
                    D3WeaponExplosionDriver>();
                driver.Begin(pos,
                    D3WeaponTrail.TrailPuffSizeM(0f),
                    D3WeaponTrail.TrailPuffLifeS, frames,
                    D3WeaponTrail.TrailPuffSizeM(1f));
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " puff failed (fail open): " +
                    ex.Message);
                return false;
            }
        }
    }

    // D3 secondary smoke-trail consumer (class 11, Dec 22
    // 2026).  Weapon-page smoke name rides the sidecar
    // (PlayerSecondaryRecord.Smoke, parsed since Dec 16,
    // never consumed): rsa for Homing/Smart/Mega/Napalm
    // Rocket/Black Shark, empty for the other five.  Real
    // D3 art only: rsa.oaf 3 frames staged Dec 21 in poc
    // (mat_weaponfx_rsa_*).  Stock carrier trail renderers
    // are disabled by the mesh graft, so this fills the
    // gap rather than doubling.  Puff cadence/size/life
    // are NOT on the D3 weapon page (no trail rate field
    // carried): distance-interval puffs are the named
    // approximation, flight-tunable, like ClutterLights
    // intensity.  Fail-open everywhere; cap tracked shots.
    internal static class D3WeaponTrail
    {
        private const string kTag = "[D3WeaponTrail]";
        // Render-proof tuned Dec 22: 0.4 m / 0.5 s / 1.0 m
        // read as a solid opaque band offline; sparser,
        // shorter, smaller puffs keep the D3 smoke read
        // without hiding the missile.  Flight-tunable.
        internal const float kIntervalM = 0.6f;
        internal const float kPuffLifeS = 0.35f;
        internal const float kPuffStartM = 0.3f;
        internal const float kPuffEndM = 0.8f;
        internal const int kMaxTracked = 64;

        private class State
        {
            public Projectile Proj;
            public string Smoke;
            public string Label;
            public Vector3 LastPos;
            public float AccumM;
            public int Puffs;
        }

        private static readonly Dictionary<int, State>
            s_tracked = new Dictionary<int, State>();

        // Pure decisions (offline-verifier driven).
        // Dec 28 2026 Jason reversal: remove D3 missile
        // trails entirely, Overload defaults only
        // (supersedes Dec 27 smoke-kept). ShouldTrack is
        // now always false: no rsa puffs for player
        // secondaries, Cyclone or Swarm; the stock
        // Overload trail particle/renderer on the carrier
        // is the trail (BotWeapons no longer suppresses
        // it for missile-class shots). Missile
        // transparency is untouched.
        public static bool ShouldTrack(string smoke)
        {
            return false;
        }

        public static float TrailPuffLifeS
        {
            get { return kPuffLifeS; }
        }

        public static float TrailPuffSizeM(float frac)
        {
            float f = frac < 0f ? 0f : (frac > 1f ? 1f : frac);
            return kPuffStartM + (kPuffEndM - kPuffStartM) * f;
        }

        // Puffs owed for accumulated travel; remainder kept
        // by caller (accum - due*interval).
        public static int PuffsDue(float accumM,
            float intervalM)
        {
            if (accumM < intervalM || intervalM <= 0f)
                return 0;
            return (int)(accumM / intervalM);
        }

        internal static void Track(Projectile proj,
            string smoke, string label)
        {
            try
            {
                if (proj == null || !ShouldTrack(smoke))
                    return;
                if (s_tracked.Count >= kMaxTracked &&
                    !s_tracked.ContainsKey(
                        proj.GetInstanceID()))
                {
                    Debug.Log(kTag + " cap " + kMaxTracked +
                        " reached; not tracking " + label);
                    return;
                }
                s_tracked[proj.GetInstanceID()] = new State
                {
                    Proj = proj,
                    Smoke = smoke,
                    Label = label,
                    LastPos = proj.transform.position,
                    AccumM = 0f,
                    Puffs = 0,
                };
                Debug.Log(kTag + " tracking " + label +
                    " smoke=" + smoke);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Track failed (fail open): " +
                    ex.Message);
            }
        }

        internal static void Untrack(Projectile proj)
        {
            if (proj == null)
                return;
            State st;
            if (s_tracked.TryGetValue(proj.GetInstanceID(),
                    out st))
            {
                s_tracked.Remove(proj.GetInstanceID());
                Debug.Log(kTag + " untrack " + st.Label +
                    " puffs=" + st.Puffs);
            }
        }

        internal static void Tick()
        {
            if (s_tracked.Count == 0)
                return;
            try
            {
                var dead = new List<int>();
                foreach (KeyValuePair<int, State> kv in
                         s_tracked)
                {
                    State st = kv.Value;
                    Projectile proj = st.Proj;
                    if (proj == null || !proj.m_alive)
                    {
                        dead.Add(kv.Key);
                        continue;
                    }
                    Vector3 pos = proj.transform.position;
                    st.AccumM += Vector3.Distance(
                        st.LastPos, pos);
                    st.LastPos = pos;
                    int due = PuffsDue(st.AccumM, kIntervalM);
                    if (due <= 0)
                        continue;
                    st.AccumM -= due * kIntervalM;
                    // One puff per tick at the current pos:
                    // a fast missile owes several intervals
                    // per frame, spawning them stacked reads
                    // as one blob; the interval still gates
                    // cadence by distance.
                    if (D3WeaponExplosion.SpawnPuff(pos,
                            st.Smoke, st.Label))
                        st.Puffs++;
                }
                foreach (int id in dead)
                    s_tracked.Remove(id);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Tick failed (fail open): " +
                    ex.Message);
                s_tracked.Clear();
            }
        }
    }

    internal class D3WeaponExplosionDriver : MonoBehaviour
    {
        private GameObject m_go;
        private MeshRenderer m_mr;
        private Material[] m_frames;
        private float m_started, m_durationS;
        private float m_quadM, m_growToM;
        private Transform m_follow;

        internal void Begin(Vector3 pos, float quadM,
            float durationS, Material[] frames,
            float growToM = 0f)
        {
            m_started = Time.time;
            m_durationS = durationS;
            m_frames = frames;
            m_quadM = quadM;
            m_growToM = growToM;
            m_go = new GameObject("WeaponExplosionSprite");
            m_go.transform.position = pos;
            m_go.transform.localScale =
                new Vector3(quadM, quadM, quadM);
            var mf = m_go.AddComponent<MeshFilter>();
            mf.sharedMesh =
                D3DeathExplosion.SharedQuadMesh();
            m_mr = m_go.AddComponent<MeshRenderer>();
            m_mr.sharedMaterials =
                new Material[] { frames[0] };
            m_mr.enabled = false;
        }

        internal void BeginFollow(Transform follow,
            float quadM, float durationS,
            Material[] frames)
        {
            Begin(follow != null ? follow.position
                : Vector3.zero, quadM, durationS, frames);
            m_follow = follow;
        }

        private void LateUpdate()
        {
            if (m_follow != null && m_go != null)
                m_go.transform.position =
                    m_follow.position;
            float elapsed = Time.time - m_started;
            int idx = D3WeaponExplosion.FrameIndex(elapsed,
                m_frames.Length, m_durationS);
            if (idx < 0)
            {
                if (m_go != null)
                    Destroy(m_go);
                Destroy(gameObject);
                return;
            }
            m_mr.enabled = true;
            if (m_growToM > 0f && m_durationS > 0f)
            {
                float frac = Mathf.Clamp01(
                    elapsed / m_durationS);
                float size = m_quadM +
                    (m_growToM - m_quadM) * frac;
                m_go.transform.localScale =
                    new Vector3(size, size, size);
            }
            Camera cam = Camera.main;
            if (cam != null)
                m_go.transform.rotation =
                    cam.transform.rotation;
            Material[] cur = m_mr.sharedMaterials;
            if (cur.Length != 1 || cur[0] != m_frames[idx])
                m_mr.sharedMaterials =
                    new Material[] { m_frames[idx] };
        }
    }
}
