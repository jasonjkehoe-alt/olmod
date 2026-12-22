using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // GuideBot D3 reskin (Dec 22 2026, Jason go): real
    // Buddybot.oof model/textures/animation replacing the stock
    // Overload hologuide body on D3 sidecar levels.
    //
    // Assets: poc loose mesh_buddybot_sub<i> (pivot-local,
    // scale 0.20, 16 submodels / 111 tris, bounds
    // 0.77x0.78x0.53 m) + mat_buddybot_sub<i>_<j>, built by
    // SetupPropAssets.BuildBuddybot from
    // tools/export_bot_rig.py buddybot. Hierarchy parents /
    // offsets below are that rig JSON verbatim (D3 submodel
    // chain, offset_m = D3 offset x 0.20). Forward is +Z
    // (gunpoints world +Z, same convention as enemy rigs).
    //
    // Animation: sidecar keyframes[] GuideBot record (D3
    // PANI/RANI tracks, 13 tracks; idle/alert frames 0-5
    // cycle 1.8 s, anim2 frames 6-12 cycle 1.0 s) driven by
    // KeyframePlayer.PlayOn on the moving_smN hierarchy.
    // Converter carrier buddybot.oof -> general (Dec 22);
    // levels whose sidecar lacks the record get the static
    // D3 pose (named earmark, log line).
    //
    // Pickup state: Overload has no GuideBot pickup item
    // (hologuide is virtual, deployed from the ship); the D3
    // buddy powerup pickups already wear real D3 art
    // (D3PickupCoverage buddy x6). Deployed state is this
    // graft. $facing blue-flare quad alpha-blends, no
    // billboarding (named earmark, buddyassist precedent).
    //
    // Fail-open: poc assets missing / any exception = stock
    // GuideBot untouched, logged once. Stock renderers are
    // hidden only after the full hierarchy builds.
    //
    // Preload (Dec 22 2026 fix, Jason L3 flight: stock green
    // hologuide, log "poc buddybot assets missing"): the graft
    // runs from DoModeGuidebot, long after PostLoadCleanup's
    // body unloaded the poc bundle, so the bundle scan found
    // nothing and s_failed latched for the session. Assets are
    // now PRELOADED + cached in a PostLoadCleanup Prefix while
    // the bundle is still loaded (SpewerState/BotWeapons
    // pattern); s_failed re-arms every level load.
    [HarmonyPatch(typeof(Robot), "DoModeGuidebot")]
    [HarmonyPriority(490)]
    public class Robot_DoModeGuidebot_GuideBotReskin
    {
        static void Prefix(Robot __instance)
        {
            try
            {
                if (__instance.m_is_guide_bot)
                    GuideBotReskin.Ensure(__instance);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotReskin] failed (stock " +
                    "stands): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(
        LevelLifecycle.PrioPostLoadPrefixGuideBotReskin)]
    public class UserLevelLoader_PostLoadCleanup_GuideBotReskin
    {
        static void Prefix()
        {
            try { GuideBotReskin.Preload(); }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotReskin] PostLoadCleanup " +
                    "preload failed (fail open): " + ex.Message);
            }
        }
    }

    internal static class GuideBotReskin
    {
        private const string kTag = "[GuideBotReskin]";
        private const string kChildName = "D3BuddybotVisual";
        private static readonly HashSet<int> s_done =
            new HashSet<int>();
        private static bool s_failed;
        private static Mesh[] s_meshes;
        private static Material[][] s_mats;
        private static string s_lastMissing;

        // Rig chain verbatim from enemy_buddybot_rig.json.
        private static readonly int[] kParents =
        {
            -1, 0, 0, 2, 3, 4, 5, 6, 3, 0, 9, 10, 10, 12, 0, 0
        };
        private static readonly float[,] kOffsets =
        {
            { -0.010511f, -0.013165f, 0.132365f },
            { 0.01088f, 0.004352f, 0f },
            { 0.013056f, -0.002176f, 0f },
            { 0.303002f, -0.149083f, -0.075094f },
            { 0.001102f, 0.16343f, -0.156176f },
            { -0.000528f, 0f, 0.015023f },
            { -0.001292f, 0f, 0.005875f },
            { -0.00209f, -0.003588f, 0.186106f },
            { -0.056499f, 0.186758f, -0.006926f },
            { 0.01088f, -0.015232f, 0f },
            { -0.308522f, -0.136027f, -0.075094f },
            { 0.056499f, 0.186758f, -0.006926f },
            { 0.069238f, 0.094122f, -0.110218f },
            { 0f, 0f, 0f },
            { 0.010326f, 0.004352f, -0.216676f },
            { 0.006095f, 0.030839f, -0.34117f },
        };

        // PostLoadCleanup Prefix: bundle still loaded. Re-arm
        // the per-level failure latch, then cache the buddybot
        // meshes/materials so the DoModeGuidebot graft (after
        // the bundle unload) finds them. Log line lands before
        // StartLevel -- the smoke gate checks that ordering.
        internal static void Preload()
        {
            s_failed = false;
            s_done.Clear();
            Mesh[] meshes;
            Material[][] mats;
            if (LoadAssets(out meshes, out mats))
            {
                s_meshes = meshes;
                s_mats = mats;
                int matCount = 0;
                foreach (Material[] m in mats)
                    matCount += m.Length;
                Debug.Log(kTag + " preloaded buddybot assets " +
                    "in PostLoadCleanup prefix: " +
                    meshes.Length + " meshes, " + matCount +
                    " materials (before StartLevel)");
            }
            else
            {
                s_meshes = null;
                s_mats = null;
                Debug.Log(kTag + " preload: poc buddybot " +
                    "assets missing (first missing: " +
                    (s_lastMissing ?? "?") + "); graft will " +
                    "retry/fail open this level");
            }
        }

        internal static void Ensure(Robot bot)
        {
            if (s_failed || bot == null || bot.c_go == null)
                return;
            int id = bot.GetInstanceID();
            if (s_done.Contains(id))
                return;
            if (GameplayManager.IsMultiplayer)
                return;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return; // stock level: untouched
            if (bot.transform.Find(kChildName) != null)
            {
                s_done.Add(id);
                return;
            }
            Mesh[] meshes = s_meshes;
            Material[][] mats = s_mats;
            if (meshes == null || mats == null)
            {
                // No preload cache (stock-load path / preload
                // miss): one live bundle scan as fallback.
                if (!LoadAssets(out meshes, out mats))
                {
                    s_failed = true;
                    Debug.Log(kTag + " poc buddybot assets " +
                        "missing (first missing: " +
                        (s_lastMissing ?? "?") + "); stock " +
                        "GuideBot stands (fail open, re-arms " +
                        "next level)");
                    return;
                }
                s_meshes = meshes;
                s_mats = mats;
            }
            var root = new GameObject(kChildName);
            root.transform.SetParent(bot.transform, false);
            var nodes = new GameObject[kParents.Length];
            for (int i = 0; i < kParents.Length; i++)
            {
                var node = new GameObject("moving_sm" + i);
                Transform parent = kParents[i] >= 0
                    ? nodes[kParents[i]].transform
                    : root.transform;
                node.transform.SetParent(parent, false);
                node.transform.localPosition = new Vector3(
                    kOffsets[i, 0], kOffsets[i, 1],
                    kOffsets[i, 2]);
                node.layer = 11;
                var mf = node.AddComponent<MeshFilter>();
                mf.sharedMesh = meshes[i];
                var mr = node.AddComponent<MeshRenderer>();
                mr.sharedMaterials = mats[i];
                nodes[i] = node;
            }
            // Hide stock body only now the D3 hierarchy exists.
            int hidden = 0;
            foreach (Renderer r in
                     bot.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null ||
                    r.transform.IsChildOf(root.transform))
                    continue;
                r.enabled = false;
                hidden++;
            }
            s_done.Add(id);
            Debug.Log(kTag + " Buddybot.oof grafted: " +
                kParents.Length + " submodels, stock renderers " +
                "hidden=" + hidden);
            // D3 animation tracks (idle/alert 0-5 @1.8 s).
            try
            {
                D3Sidecar.KeyframeRecord rec =
                    KeyframePlayer.RecordForGname(data, "GuideBot");
                bool played = rec != null &&
                    KeyframePlayer.PlayOn(rec, root.transform,
                        0f, 5f, 1.8f, true);
                Debug.Log(kTag + " animation " +
                    (played
                        ? "D3 idle/alert frames 0-5 cycle 1.8s"
                        : "no playable GuideBot keyframe record " +
                          "on this level; static D3 pose " +
                          "(named earmark)"));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " animation bind failed " +
                    "(static D3 pose): " + ex.Message);
            }
        }

        private static bool LoadAssets(out Mesh[] meshes,
            out Material[][] mats)
        {
            s_lastMissing = null;
            meshes = new Mesh[kParents.Length];
            mats = new Material[kParents.Length][];
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                bool ok = true;
                for (int i = 0; i < kParents.Length; i++)
                {
                    Mesh mesh = bundle.LoadAsset<Mesh>(
                        "mesh_buddybot_sub" + i);
                    if (mesh == null || mesh.subMeshCount == 0)
                    {
                        if (s_lastMissing == null)
                            s_lastMissing =
                                "mesh_buddybot_sub" + i;
                        ok = false;
                        break;
                    }
                    var m = new Material[mesh.subMeshCount];
                    for (int j = 0; j < mesh.subMeshCount; j++)
                    {
                        m[j] = bundle.LoadAsset<Material>(
                            "mat_buddybot_sub" + i + "_" + j);
                        if (m[j] == null)
                        {
                            if (s_lastMissing == null)
                                s_lastMissing =
                                    "mat_buddybot_sub" + i +
                                    "_" + j;
                            ok = false;
                            break;
                        }
                    }
                    if (!ok)
                        break;
                    meshes[i] = mesh;
                    mats[i] = m;
                }
                if (ok)
                    return true;
            }
            return false;
        }
    }
}
