using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 security key / pass visuals (Dec 17 2026 evening, Jason:
    // "all keys use L1 security pass model; L2 has special
    // per-level passes, different keys"). The converter's
    // identity-blind d3_post swap puts every SECURITY_KEY on the
    // entity_item_d3_key prefab (level0key.OOF, L1's PASSKEY), so
    // L2's four passes -- and every other level's key -- wore
    // L1's model. Real D3 art rule: each identity grafts its own
    // table.gam model (type 7, models[0]), derived from the
    // converter SP_KEY_GNAMES taxonomy by
    // tools/export_key_items.py, built into the poc by
    // SetupPropAssets.BuildKeyItems as mesh_<slug>_key_sub<i> +
    // mat_<slug>_key_sub<i>_<j>:
    //   G-1 Security Pass / Equipment Room Key
    //       keycardprisongreen.OOF ("G-1" marking)
    //   R-1 Security Pass   keycardprisonred.OOF
    //   Y-1 Security Pass   keycardprisonyellow.OOF
    //   X-1 Security Pass   keycardprisonbad.OOF ("X" marking)
    //   Bivouackey          bivouackey.OOF
    //   Damkey/-2/-3/-4     damkey.OOF
    //   KeyCardIndustrial / Data Vault Key  keycar~1.OOF
    //   Lev1badkey          lev1badkey.OOF
    //   Forcefieldpasskey1  forcefieldpasskey.OOF
    //   Sanctumkey          sanctumkey.OOF ($glow point
    //                       submodels have no faces; skipped)
    //   Builders'/Collectors'/Priest's Icon  *key.OOF
    // Level0key has no spec on purpose: L1's key already wears
    // its true model as the d3_key prefab and stands untouched
    // (proven light/emission/spin). Identity comes from the
    // sidecar pickups[] record (role=security_key + d3_name) at
    // the item's position -- the same record ForcefieldGates
    // uses for pass ownership -- never from the level tag, so
    // any level's key grafts by its D3 name alone.
    //
    // Scale is 1x always (Jason Dec 17: keys back to original
    // size, never the 2x pickup scale); PickupVisualScale's
    // DecideScale KEY_SECURITY row returns 1 and IsGraftChild
    // knows D3KeyVisual, so its rescan normalizes this child to
    // exactly 1. Spin: the stock item rotator stands (m_rotate_
    // speed untouched) so every key spins exactly as today; the
    // OOF $rotate rates (1.5-2 s/rev) are recorded in
    // tools/key_items_manifest.json but not applied -- named
    // earmark, Jason asked for the models. Trigger/light/grant
    // untouched; only renderers swap. Fail-open: missing poc
    // assets or no sidecar record leave the d3_key model
    // standing and log loudly.
    internal static class D3KeyPickups
    {
        private const string kTag = "[D3Keys]";
        internal const string kVisualChildName = "D3KeyVisual";
        private const float kGateRadius = 2.0f;

        internal class KeySpec
        {
            public string Key;
            public string[] D3Names;
            public int SubCount;
        }

        // Pure table (offline-verifier driven; mirrors
        // tools/key_items_manifest.json graft entries).
        internal static readonly KeySpec[] kSpecs =
        {
            new KeySpec { Key = "bivouackey", SubCount = 1,
                D3Names = new string[] { "Bivouackey" } },
            new KeySpec { Key = "builderskey", SubCount = 1,
                D3Names = new string[] { "Builders' Icon" } },
            new KeySpec { Key = "collectorskey", SubCount = 1,
                D3Names = new string[] { "Collectors' Icon" } },
            new KeySpec { Key = "damkey", SubCount = 1,
                D3Names = new string[] { "Damkey", "Damkey-2",
                    "Damkey-3", "Damkey-4" } },
            new KeySpec { Key = "forcefieldpasskey", SubCount = 1,
                D3Names = new string[] { "Forcefieldpasskey1" } },
            new KeySpec { Key = "keycar1", SubCount = 1,
                D3Names = new string[] { "Data Vault Key",
                    "KeyCardIndustrial" } },
            new KeySpec { Key = "keycardprisonbad", SubCount = 1,
                D3Names = new string[] { "X-1 Security Pass" } },
            new KeySpec { Key = "keycardprisongreen", SubCount = 1,
                D3Names = new string[] { "Equipment Room Key",
                    "G-1 Security Pass" } },
            new KeySpec { Key = "keycardprisonred", SubCount = 1,
                D3Names = new string[] { "R-1 Security Pass" } },
            new KeySpec { Key = "keycardprisonyellow", SubCount = 1,
                D3Names = new string[] { "Y-1 Security Pass" } },
            new KeySpec { Key = "lev1badkey", SubCount = 1,
                D3Names = new string[] { "Lev1badkey" } },
            new KeySpec { Key = "priestskey", SubCount = 1,
                D3Names = new string[] { "Priest's Icon" } },
            new KeySpec { Key = "sanctumkey", SubCount = 1,
                D3Names = new string[] { "Sanctumkey" } },
        };

        private class LoadedSpec
        {
            public KeySpec Spec;
            public Mesh[] Meshes;
            public Material[][] Materials;
        }

        private static readonly Dictionary<string, LoadedSpec>
            s_loaded = new Dictionary<string, LoadedSpec>();
        private static bool s_loadFailed;
        private static bool s_missingLogged;
        private static GameObject s_driver;
        private static D3Sidecar.SidecarData s_data;
        // Decision log once per item instance per level: type,
        // pos, record name, spec, loaded or not.
        private static readonly HashSet<int> s_logged =
            new HashSet<int>();

        // Pure identity decision: which spec (if any) grafts
        // onto a KEY_SECURITY item, given the d3_name of the
        // sidecar security_key record at its position (null =
        // no record matched). Level0key and unknown identities
        // return null: the d3_key model stands.
        internal static KeySpec DecideSpec(string recordD3Name)
        {
            if (recordD3Name == null)
                return null;
            foreach (KeySpec spec in kSpecs)
                foreach (string name in spec.D3Names)
                    if (string.Equals(name, recordD3Name,
                            StringComparison.OrdinalIgnoreCase))
                        return spec;
            return null;
        }

        internal static void PreloadVisualAssets()
        {
            // Reload per level, union across bundles (the
            // D3GlobePickups Dec 17 graft-miss lesson: a stale
            // or first-bundle-only load silently caps the
            // identity set).
            s_loaded.Clear();
            s_loadFailed = false;
            s_missingLogged = false;
            LoadVisualAssets();
        }

        private static bool LoadVisualAssets()
        {
            if (s_loaded.Count == kSpecs.Length)
                return true;
            if (s_loadFailed)
                return s_loaded.Count > 0;
            try
            {
                int bundleIndex = 0;
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    bundleIndex++;
                    if (bundle == null)
                        continue;
                    if (bundle.LoadAsset<Mesh>(
                            "mesh_keycardprisongreen_key_sub0")
                            == null)
                        continue;
                    string bundleName = bundle.name;
                    foreach (KeySpec spec in kSpecs)
                    {
                        if (s_loaded.ContainsKey(spec.Key))
                            continue;
                        int n = spec.SubCount;
                        LoadedSpec loaded = new LoadedSpec
                        {
                            Spec = spec,
                            Meshes = new Mesh[n],
                            Materials = new Material[n][],
                        };
                        string skipReason = null;
                        for (int sub = 0; sub < n; sub++)
                        {
                            Mesh mesh = bundle.LoadAsset<Mesh>(
                                "mesh_" + spec.Key +
                                "_key_sub" + sub);
                            if (mesh == null)
                            {
                                skipReason = "mesh_" + spec.Key +
                                    "_key_sub" + sub + " null";
                                break;
                            }
                            if (mesh.subMeshCount == 0)
                            {
                                skipReason = "mesh_" + spec.Key +
                                    "_key_sub" + sub +
                                    " subMeshCount=0";
                                break;
                            }
                            loaded.Meshes[sub] = mesh;
                            loaded.Materials[sub] =
                                new Material[mesh.subMeshCount];
                            for (int i = 0;
                                 i < mesh.subMeshCount; i++)
                            {
                                loaded.Materials[sub][i] =
                                    bundle.LoadAsset<Material>(
                                        "mat_" + spec.Key +
                                        "_key_sub" + sub +
                                        "_" + i);
                                if (loaded.Materials[sub][i] ==
                                        null)
                                    skipReason = "mat_" +
                                        spec.Key + "_key_sub" +
                                        sub + "_" + i + " null";
                            }
                            if (skipReason != null)
                                break;
                        }
                        if (skipReason != null)
                        {
                            Debug.Log(kTag + " spec " + spec.Key +
                                " skipped in bundle '" +
                                bundleName + "' (#" +
                                bundleIndex + "): " +
                                skipReason);
                            continue;
                        }
                        s_loaded[spec.Key] = loaded;
                        Debug.Log(kTag + " spec " + spec.Key +
                            " loaded from bundle '" +
                            bundleName + "' (#" + bundleIndex +
                            ") subs=" + n);
                    }
                    if (s_loaded.Count == kSpecs.Length)
                        break;
                }
                if (s_loaded.Count > 0)
                {
                    string missing = "";
                    foreach (KeySpec spec in kSpecs)
                        if (!s_loaded.ContainsKey(spec.Key))
                            missing += (missing.Length > 0
                                ? "," : "") + spec.Key;
                    Debug.Log(kTag + " poc key visuals loaded: " +
                        s_loaded.Count + " identities" +
                        (missing.Length > 0
                            ? " MISSING " + missing +
                              " (d3_key model stands for " +
                              "those, fail open)"
                            : ""));
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadVisualAssets failed " +
                    "(fail open): " + ex.Message);
            }
            s_loadFailed = true;
            return false;
        }

        internal static void StartLevel()
        {
            s_data = null;
            s_logged.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            if (GameplayManager.IsMultiplayer)
                return;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return;
            s_data = data;
            ApplyAll("startlevel");
            s_driver = new GameObject("D3KeyPickupsDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<D3KeyPickupsDriver>();
        }

        internal static void SessionReset()
        {
            s_data = null;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
        }

        internal static void Tick()
        {
            if (!LevelSession.InGameplay())
                return;
            if (s_data != null)
                ApplyAll("rescan");
        }

        private static string RecordD3NameAt(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            // Shared PickupMatch helper (Dec 18 2026).
            PickupMatch.Result match = PickupMatch.Match(
                data, pos, kGateRadius,
                rec => rec.Role == "security_key");
            if (match.Ambiguous)
                Debug.Log(kTag + " MISS graft at " + pos +
                    " " + PickupMatch.Describe(match) +
                    " (ambiguous, d3_key model stands)");
            return match.Record != null
                ? match.Record.D3Name : null;
        }

        private static void ApplyAll(string when)
        {
            try
            {
                if (!LoadVisualAssets())
                {
                    if (!s_missingLogged)
                    {
                        s_missingLogged = true;
                        Debug.Log(kTag + " visual assets missing " +
                            "(mesh_keycardprisongreen_key_sub0 " +
                            "not in any loaded bundle); d3_key " +
                            "model stands (fail open).");
                    }
                    return;
                }
                if (Item.m_ItemList == null)
                    return;
                int grafted = 0;
                foreach (Item item in Item.m_ItemList.ToArray())
                {
                    if (item == null || item.transform == null)
                        continue;
                    if (item.m_type != ItemType.KEY_SECURITY)
                        continue;
                    if (item.transform.Find(kVisualChildName)
                            != null)
                        continue;
                    string recordName = RecordD3NameAt(s_data,
                        item.transform.position);
                    KeySpec spec = DecideSpec(recordName);
                    if (s_logged.Add(item.GetInstanceID()))
                        Debug.Log(kTag + " KEY_SECURITY decision " +
                            "at " + item.transform.position +
                            " record=" + (recordName ?? "null") +
                            " spec=" +
                            (spec == null ? "null" : spec.Key) +
                            " loaded=" + (spec != null &&
                                s_loaded.ContainsKey(spec.Key)));
                    if (spec == null)
                        continue;
                    LoadedSpec loadedSpec;
                    if (!s_loaded.TryGetValue(spec.Key,
                            out loadedSpec))
                    {
                        Debug.Log(kTag + " spec " + spec.Key +
                            " decided but NOT loaded at " +
                            item.transform.position +
                            " (d3_key model stands, fail open)");
                        continue;
                    }
                    if (ApplyVisual(item, loadedSpec,
                            recordName))
                        grafted++;
                }
                if (grafted > 0)
                    Debug.Log(kTag + " " + when + ": grafted " +
                        grafted + " D3 key visual(s) on " +
                        s_data.LevelTag);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ApplyAll failed (fail open): " +
                    ex.Message);
            }
        }

        // Dec 27 2026 L6 icon placement: recreate the
        // real D3 key model as a standalone graft clone
        // (no Item, no colliders) when the stock
        // KEY_SECURITY grant destroyed the placed item
        // and the Dallas held-placement script needs the
        // icon back for its pedestal. Dallas name ->
        // spec key (BuildersKey/collectorskey exact
        // lowercase; PriestKey -> priestskey). Null =
        // no spec / assets missing (fail open, core
        // placed-pos state still drives the door guard).
        internal static GameObject CreateKeyGraftClone(
            string dallasName, Vector3 pos)
        {
            try
            {
                if (dallasName == null ||
                    !LoadVisualAssets())
                    return null;
                string key = dallasName.ToLowerInvariant()
                    .Replace(" ", "").Replace("'", "");
                if (key == "priestkey")
                    key = "priestskey";
                LoadedSpec loaded;
                if (!s_loaded.TryGetValue(key, out loaded))
                {
                    Debug.Log(kTag + " graft clone " +
                        dallasName + " spec " + key +
                        " not loaded (fail open).");
                    return null;
                }
                GameObject root = new GameObject(
                    "D3HeldIcon_" + dallasName);
                root.transform.position = pos;
                D3EntityTag tag = root
                    .AddComponent<D3EntityTag>();
                tag.CustomName = dallasName;
                GameObject visual = new GameObject(
                    kVisualChildName);
                visual.transform.SetParent(
                    root.transform, false);
                visual.transform.localPosition =
                    Vector3.zero;
                visual.transform.localRotation =
                    Quaternion.identity;
                visual.transform.localScale = Vector3.one;
                for (int sub = 0;
                     sub < loaded.Meshes.Length; sub++)
                {
                    GameObject subGo = new GameObject(
                        "sub" + sub);
                    subGo.transform.SetParent(
                        visual.transform, false);
                    MeshFilter filter = subGo
                        .AddComponent<MeshFilter>();
                    filter.sharedMesh = loaded.Meshes[sub];
                    MeshRenderer renderer = subGo
                        .AddComponent<MeshRenderer>();
                    renderer.sharedMaterials =
                        loaded.Materials[sub];
                }
                Debug.Log(kTag + " graft clone " +
                    dallasName + " (" + key + ") at " +
                    pos + " scale=1.");
                return root;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " graft clone failed " +
                    "(fail open): " + ex.Message);
                return null;
            }
        }

        private static bool ApplyVisual(Item item,
            LoadedSpec loaded, string recordName)
        {
            Transform root = item.transform;
            int hiddenRenderers = 0;
            foreach (MeshRenderer mr in
                     item.GetComponentsInChildren<MeshRenderer>(
                         true))
            {
                if (mr != null && mr.enabled)
                {
                    mr.enabled = false;
                    hiddenRenderers++;
                }
            }
            // Dec 27 L6 comb: stock item glow particles
            // STAND. Disabling them left the 1x icon
            // models (1-2 m) with no find feedback --
            // Jason could not spot the Builders' Icon
            // from ~29 m. The glow is the stock pickup
            // beacon every other item keeps.
            GameObject visual = new GameObject(kVisualChildName);
            visual.layer = item.gameObject.layer;
            visual.transform.SetParent(root, false);
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            // Keys/passes are 1x always (Jason Dec 17), never
            // PickupVisualScale.kScale.
            visual.transform.localScale = Vector3.one;
            for (int s = 0; s < loaded.Meshes.Length; s++)
            {
                GameObject sub = new GameObject("sub" + s);
                sub.layer = item.gameObject.layer;
                sub.transform.SetParent(visual.transform, false);
                MeshFilter filter = sub.AddComponent<MeshFilter>();
                filter.sharedMesh = loaded.Meshes[s];
                MeshRenderer renderer =
                    sub.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = loaded.Materials[s];
            }
            // m_rotate_speed untouched: the stock item rotator
            // spins the graft exactly as it spun the d3_key
            // model (see header earmark on OOF $rotate).
            Debug.Log(kTag + " grafted " + recordName +
                " (" + loaded.Spec.Key + ") at " +
                item.transform.position + " hiddenRenderers=" +
                hiddenRenderers + " scale=1");
            return true;
        }
    }

    public class D3KeyPickupsDriver : MonoBehaviour
    {
        // FPS slice A phase offset 0.37 s (see
        // D3GlobePickupsDriver). StartLevel bound.
        private float m_nextRescan = -1f;
        private void Update()
        {
            try
            {
                // Item rescan 1 s (late spawns), same cadence
                // as D3GlobePickups / PickupVisualScale.
                if (m_nextRescan < 0f)
                    m_nextRescan = Time.time + 0.37f;
                if (Time.time >= m_nextRescan)
                {
                    m_nextRescan = Time.time + 1f;
                    D3KeyPickups.Tick();
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Keys] driver failed: " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixKeys)]
    internal static class D3KeyPickups_PostLoadCleanup
    {
        private static void Prefix()
        {
            try { D3KeyPickups.PreloadVisualAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Keys] PostLoadCleanup failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelKeys)]
    internal static class D3KeyPickups_StartLevel
    {
        private static void Postfix()
        {
            try { D3KeyPickups.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Keys] StartLevel failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }
}
