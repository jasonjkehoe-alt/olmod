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
    }

    internal class D3WeaponExplosionDriver : MonoBehaviour
    {
        private GameObject m_go;
        private MeshRenderer m_mr;
        private Material[] m_frames;
        private float m_started, m_durationS;

        internal void Begin(Vector3 pos, float quadM,
            float durationS, Material[] frames)
        {
            m_started = Time.time;
            m_durationS = durationS;
            m_frames = frames;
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

        private void LateUpdate()
        {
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
