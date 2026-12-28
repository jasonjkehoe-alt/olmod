using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 shield/energy/ammo pickup visuals (Dec 17 2026, Jason:
    // "nothing Overload should be 2x, only D3 assets"). The shield
    // and energy globes were stock Overload models scaled 2x by
    // PickupVisualScale; now the real D3 models graft over them at
    // the same universal 2x, exactly like the afterburner twin-tube
    // and missile packs:
    //   Shield         Shield.OOF        $rotate=2.0 s/rev
    //   Energy         Energy.OOF        3 submodels $rotate=1,1,4
    //   Vauss clip     vaussclip.OOF     $rotate=2
    //   MassDriverAmmo MassDriverAmmo.OOF $rotate=2
    //   NapalmTank     NapalmTank.OOF    $rotate=2
    //   Rapidfire      rapidfiret3.OOF   3 submodels; centre
    //                    box $rotate=2, barrels parented to it
    //                    in the OOF, so all three spin at 2
    //                    s/rev as one rigid assembly (Dec 17
    //                    2026: L2 hangar-ceiling pickup; carrier
    //                    TEMP_RAPID, behaviour D3Rapidfire)
    // (table.gam generics type 7, models[0]; exported per-submodel
    // by converter tools/export_globe_items.py, built into the poc
    // by SetupPropAssets.BuildGlobeItems as mesh_<key>_item_sub<i>
    // + mat_<key>_item_sub<i>_<j>.) There is no single D3 ammo
    // globe -- POWERUP_AMMO items are per-weapon ammo identities,
    // so each grafts its own model, matched by sidecar pickups[]
    // d3_name + position. Shield/energy also graft by item type
    // when no sidecar record matches (bot drops), but a record
    // with a different d3_name at that position (Cloak,
    // Invulnerability, Converter, buddy items -- fallback
    // identities riding the stock globe) is never grafted over:
    // those stay stock at 1x (PickupVisualScale skips ungrafted
    // POWERUP_SHIELD/ENERGY/AMMO) until their own D3 models graft
    // in a later job. Pickup grants/amounts/trigger/light are
    // untouched; only renderers swap. Fail-open: missing poc
    // assets leave the stock globe at 1x and log loudly.
    // Shield texture is Shield.oaf (8 frames @0.07 s); the driver
    // cycles the shared material's main + emission texture.
    internal static class D3GlobePickups
    {
        private const string kTag = "[D3Globes]";
        internal const string kVisualChildName = "D3GlobeVisual";
        private const float kGateRadius = 2.0f;

        internal class GlobeSpec
        {
            public string Key;
            public string D3Name;
            public float[] RotateSecondsPerRev; // per submodel
        }

        // Pure table (offline-verifier driven; mirrors
        // tools/globe_items_manifest.json from the export).
        internal static readonly GlobeSpec[] kSpecs =
        {
            new GlobeSpec { Key = "shield", D3Name = "Shield",
                RotateSecondsPerRev = new float[] { 2.0f } },
            new GlobeSpec { Key = "energy", D3Name = "Energy",
                RotateSecondsPerRev = new float[] { 1.0f, 1.0f, 4.0f } },
            new GlobeSpec { Key = "vaussclip", D3Name = "Vauss clip",
                RotateSecondsPerRev = new float[] { 2.0f } },
            new GlobeSpec { Key = "massdriverammo",
                D3Name = "MassDriverAmmo",
                RotateSecondsPerRev = new float[] { 2.0f } },
            new GlobeSpec { Key = "napalmtank", D3Name = "NapalmTank",
                RotateSecondsPerRev = new float[] { 2.0f } },
            new GlobeSpec { Key = "rapidfire",
                D3Name = "Rapidfire",
                RotateSecondsPerRev =
                    new float[] { 2.0f, 2.0f, 2.0f } },
        };

        private class LoadedSpec
        {
            public GlobeSpec Spec;
            public Mesh[] Meshes;
            public Material[][] Materials;
        }

        private static readonly Dictionary<string, LoadedSpec> s_loaded =
            new Dictionary<string, LoadedSpec>();
        private static Texture2D[] s_shieldFrames;
        private static Material s_shieldMaterial;
        private static bool s_loadFailed;
        private static bool s_missingLogged;
        private static GameObject s_driver;
        private static D3Sidecar.SidecarData s_data;
        private static int s_shieldFrame;
        private static float s_nextFrame;
        // TEMP_RAPID decision log once per item instance per
        // level (Dec 17 2026 graft-miss probe): type, pos,
        // nearest sidecar record + distance, DecideSpec
        // result, spec loaded or not.
        private static readonly HashSet<int> s_rapidLogged =
            new HashSet<int>();

        // Pure identity decision: which spec (if any) grafts onto
        // an item, given its type and the d3_name of the sidecar
        // record at its position (null = no record matched).
        internal static GlobeSpec DecideSpec(string itemType,
            string recordD3Name)
        {
            if (recordD3Name != null)
            {
                foreach (GlobeSpec spec in kSpecs)
                    if (string.Equals(spec.D3Name, recordD3Name,
                            StringComparison.OrdinalIgnoreCase))
                        return spec;
                return null; // other D3 identity: never graft over
            }
            if (itemType == "POWERUP_SHIELD")
                return kSpecs[0];
            if (itemType == "POWERUP_ENERGY")
                return kSpecs[1];
            return null;
        }

        // Dec 25 2026 L3 cartridge: a scripted item moved
        // by Dallas (clipboard_move to the thief death
        // spot) leaves its sidecar record behind, so the
        // by-type bot-drop rule re-grafted the cartridge
        // carrier (POWERUP_ENERGY) as a yellow Energy
        // globe and hid the cartridge graft. Any item
        // already wearing a D3 graft keeps that identity
        // wherever scripts move it; by-type grafting is
        // only for ungrafted stock drops.
        internal static GlobeSpec DecideSpecGuarded(
            string itemType, string recordD3Name,
            bool hasAnyGraft)
        {
            if (hasAnyGraft)
                return null;
            return DecideSpec(itemType, recordD3Name);
        }

        internal static bool HasAnyGraft(Transform root)
        {
            return root != null &&
                (root.Find(kVisualChildName) != null ||
                 root.Find("D3PickupVisual") != null ||
                 root.Find("D3KeyVisual") != null ||
                 root.Find("D3MissileVisual") != null ||
                 root.Find("D3QuadLaserVisual") != null ||
                 root.Find("D3AfterburnerVisual") != null);
        }

        internal static float SpinDegreesPerSecond(
            float rotateSecondsPerRev)
        {
            if (rotateSecondsPerRev <= 0f)
                return 0f;
            return 360f / rotateSecondsPerRev;
        }

        internal static void PreloadVisualAssets()
        {
            // Clear the cache every level load (Dec 17 2026
            // Rapidfire graft miss): a stale 5-identity load
            // from an earlier level/bundle in the same process
            // must never persist into the next level. Jason's
            // L2 flight log showed "5 identities" with no
            // incomplete line and 42/44 grafts -- the loader
            // had taken the first bundle carrying the shield
            // mesh (an older poc without Rapidfire) and the
            // cached result stood. Reloading per level plus
            // the union-across-bundles load below closes both
            // halves; per-spec logging makes any future miss
            // name the spec, bundle and reason.
            s_loaded.Clear();
            s_shieldFrames = null;
            s_shieldMaterial = null;
            s_loadFailed = false;
            s_missingLogged = false;
            LoadVisualAssets();
        }

        // Pure union decision (offline-verifier driven):
        // perBundle[b][s] = spec s loads complete from
        // bundle b. Result[s] = loads from ANY bundle. The
        // old first-bundle-with-shield-mesh rule is the
        // [true x5, false] + [true x6] -> 5/6 failure this
        // replaces; union gives 6/6.
        internal static bool[] MergeSpecAvailability(
            bool[][] perBundle)
        {
            int n = kSpecs.Length;
            bool[] merged = new bool[n];
            if (perBundle == null)
                return merged;
            foreach (bool[] bundle in perBundle)
            {
                if (bundle == null)
                    continue;
                for (int s = 0; s < n && s < bundle.Length; s++)
                    if (bundle[s])
                        merged[s] = true;
            }
            return merged;
        }

        private static bool LoadVisualAssets()
        {
            if (s_loaded.Count == kSpecs.Length &&
                s_shieldFrames != null)
                return true;
            if (s_loadFailed)
                return s_loaded.Count > 0;
            try
            {
                // Union across ALL loaded bundles (Dec 17 2026):
                // several poc bundles can be loaded at once
                // (loose ProgramData + DLC + in-zip, possibly
                // from different deploys). Taking the first
                // bundle with the shield mesh silently capped
                // us at that bundle's identity set (5/6, no
                // Rapidfire). Now each spec loads from the
                // first bundle that carries it complete, and
                // every spec logs loaded/skipped + reason.
                int bundleIndex = 0;
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    bundleIndex++;
                    if (bundle == null)
                        continue;
                    if (bundle.LoadAsset<Mesh>(
                            "mesh_shield_item_sub0") == null)
                        continue;
                    string bundleName = bundle.name;
                    foreach (GlobeSpec spec in kSpecs)
                    {
                        if (s_loaded.ContainsKey(spec.Key))
                            continue;
                        int n = spec.RotateSecondsPerRev.Length;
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
                                "_item_sub" + sub);
                            if (mesh == null)
                            {
                                skipReason = "mesh_" + spec.Key +
                                    "_item_sub" + sub + " null";
                                break;
                            }
                            if (mesh.subMeshCount == 0)
                            {
                                skipReason = "mesh_" + spec.Key +
                                    "_item_sub" + sub +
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
                                        "_item_sub" + sub +
                                        "_" + i);
                                if (loaded.Materials[sub][i] ==
                                        null)
                                    skipReason = "mat_" +
                                        spec.Key + "_item_sub" +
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
                        if (spec.Key == "shield")
                            s_shieldMaterial =
                                loaded.Materials[0][0];
                        Debug.Log(kTag + " spec " + spec.Key +
                            " loaded from bundle '" +
                            bundleName + "' (#" + bundleIndex +
                            ") subs=" + n);
                    }
                    if (s_shieldFrames == null)
                    {
                        Texture2D[] frames = new Texture2D[8];
                        for (int f = 0; f < 8; f++)
                            frames[f] =
                                bundle.LoadAsset<Texture2D>(
                                    "Shield_frame" + f);
                        if (Array.IndexOf(frames, null) < 0)
                            s_shieldFrames = frames;
                    }
                    if (s_loaded.Count == kSpecs.Length &&
                        s_shieldFrames != null)
                        break;
                }
                if (s_loaded.Count > 0)
                {
                    string missing = "";
                    foreach (GlobeSpec spec in kSpecs)
                        if (!s_loaded.ContainsKey(spec.Key))
                            missing += (missing.Length > 0
                                ? "," : "") + spec.Key;
                    Debug.Log(kTag + " poc globe visuals loaded: " +
                        s_loaded.Count + " identities" +
                        (missing.Length > 0
                            ? " MISSING " + missing +
                              " (stock stands for those, " +
                              "fail open)"
                            : "") +
                        ", shield frames=" +
                        (s_shieldFrames == null ? 0 : 8));
                    if (s_shieldFrames == null)
                        Debug.Log(kTag + " Shield.oaf frames " +
                            "incomplete in poc; shield texture " +
                            "static frame 0 (fail open).");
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
            s_rapidLogged.Clear();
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
            s_driver = new GameObject("D3GlobePickupsDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<D3GlobePickupsDriver>();
        }

        internal static void TickFrameOnly()
        {
            // Shield.oaf cycle: 8 frames @0.07 s (D3 frame_time).
            if (s_shieldFrames != null && s_shieldMaterial != null &&
                Time.time >= s_nextFrame)
            {
                s_nextFrame = Time.time + 0.07f;
                s_shieldFrame = (s_shieldFrame + 1) % 8;
                Texture2D frame = s_shieldFrames[s_shieldFrame];
                s_shieldMaterial.mainTexture = frame;
                if (s_shieldMaterial.HasProperty("_EmissionMap"))
                    s_shieldMaterial.SetTexture("_EmissionMap", frame);
            }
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
            TickFrameOnly();
            if (s_data != null)
                ApplyAll("rescan");
        }

        // Shared PickupMatch helper (Dec 18 2026): 0.5 m
        // runner-up margin; ambiguous -> MISS, no graft.
        // No record in gate -> recordName null (by-type
        // graft for bot drops, unchanged).
        private static string RecordD3NameAt(
            D3Sidecar.SidecarData data, Vector3 pos,
            out bool ambiguous)
        {
            PickupMatch.Result match = PickupMatch.Match(
                data, pos, kGateRadius, null);
            ambiguous = match.Ambiguous;
            if (ambiguous)
                Debug.Log(kTag + " MISS graft at " + pos +
                    " " + PickupMatch.Describe(match) +
                    " (ambiguous, no graft)");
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
                            "(mesh_shield_item_sub0 not in any " +
                            "loaded bundle); stock globes stand " +
                            "at 1x (fail open).");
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
                    string type = item.m_type.ToString();
                    if (type != "POWERUP_SHIELD" &&
                        type != "POWERUP_ENERGY" &&
                        type != "POWERUP_AMMO" &&
                        type != "TEMP_RAPID")
                        continue;
                    if (HasAnyGraft(item.transform))
                        continue;
                    bool ambiguous;
                    string recordName = RecordD3NameAt(s_data,
                        item.transform.position, out ambiguous);
                    GlobeSpec spec = ambiguous
                        ? null
                        : DecideSpecGuarded(type, recordName,
                            HasAnyGraft(item.transform));
                    if (type == "TEMP_RAPID" &&
                        s_rapidLogged.Add(
                            item.GetInstanceID()))
                    {
                        float nearest = -1f;
                        string nearestName = null;
                        foreach (D3Sidecar.PickupRecord rec in
                                 s_data.Pickups)
                        {
                            float d = Vector3.Distance(rec.Pos,
                                item.transform.position);
                            if (nearest < 0f || d < nearest)
                            {
                                nearest = d;
                                nearestName = rec.D3Name;
                            }
                        }
                        Debug.Log(kTag + " TEMP_RAPID decision " +
                            "at " + item.transform.position +
                            " record=" + (recordName ?? "null") +
                            " nearest=" +
                            (nearestName ?? "null") + "@" +
                            nearest.ToString("F2") +
                            "m spec=" +
                            (spec == null ? "null" : spec.Key) +
                            " loaded=" + (spec != null &&
                                s_loaded.ContainsKey(spec.Key)));
                    }
                    if (spec == null)
                        continue;
                    LoadedSpec loadedSpec;
                    if (!s_loaded.TryGetValue(spec.Key,
                            out loadedSpec))
                    {
                        Debug.Log(kTag + " spec " + spec.Key +
                            " decided but NOT loaded at " +
                            item.transform.position +
                            " (stock stands, fail open)");
                        continue;
                    }
                    if (ApplyVisual(item, loadedSpec))
                        grafted++;
                }
                if (grafted > 0)
                    Debug.Log(kTag + " " + when + ": grafted " +
                        grafted + " D3 globe visual(s) on " +
                        s_data.LevelTag);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ApplyAll failed (fail open): " +
                    ex.Message);
            }
        }

        // Spawned-item graft (Dec 22 2026 matcen powerup
        // spawner): identity is known exactly, no proximity
        // record needed. Fail-open: no spec/assets = stock.
        internal static bool GraftGlobeVisual(Item item,
            string d3Name)
        {
            try
            {
                if (item == null || item.transform == null ||
                    d3Name == null)
                    return false;
                if (item.transform.Find(kVisualChildName) !=
                    null)
                    return true;
                GlobeSpec spec = DecideSpec(
                    item.m_type.ToString(), d3Name);
                if (spec == null)
                    return false;
                if (!LoadVisualAssets())
                    return false;
                LoadedSpec loaded;
                if (!s_loaded.TryGetValue(spec.Key,
                        out loaded))
                    return false;
                return ApplyVisual(item, loaded);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " GraftGlobeVisual failed " +
                    "(fail open): " + ex.Message);
                return false;
            }
        }

        private static bool ApplyVisual(Item item, LoadedSpec loaded)
        {
            Transform root = item.transform;
            int hiddenRenderers = 0;
            foreach (MeshRenderer mr in
                     item.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr != null && mr.enabled &&
                    !D3PickupCoverage.IsUnderGraft(
                        mr.transform, root))
                {
                    mr.enabled = false;
                    hiddenRenderers++;
                }
            }
            foreach (ParticleSystem ps in
                     item.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (ps != null && ps.gameObject.activeSelf)
                    ps.gameObject.SetActive(false);
            }
            GameObject visual = new GameObject(kVisualChildName);
            visual.layer = item.gameObject.layer;
            visual.transform.SetParent(root, false);
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            visual.transform.localScale =
                Vector3.one * PickupVisualScale.kScale;
            for (int s = 0; s < loaded.Meshes.Length; s++)
            {
                GameObject sub = new GameObject(
                    "sub" + s);
                sub.layer = item.gameObject.layer;
                sub.transform.SetParent(visual.transform, false);
                MeshFilter filter = sub.AddComponent<MeshFilter>();
                filter.sharedMesh = loaded.Meshes[s];
                MeshRenderer renderer =
                    sub.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = loaded.Materials[s];
                D3GlobeSpinner spinner =
                    sub.AddComponent<D3GlobeSpinner>();
                spinner.DegreesPerSecond = SpinDegreesPerSecond(
                    loaded.Spec.RotateSecondsPerRev[s]);
            }
            // Submodels spin themselves at their D3 $rotate rates;
            // the stock whole-item rotator stands down so rates
            // stay exact (Energy star vs spheres).
            item.m_rotate_speed = 0f;
            Debug.Log(kTag + " grafted " + loaded.Spec.D3Name +
                " (" + loaded.Spec.Key + ") at " +
                item.transform.position + " hiddenRenderers=" +
                hiddenRenderers + " scale=" +
                PickupVisualScale.kScale);
            return true;
        }
    }

    public class D3GlobeSpinner : MonoBehaviour
    {
        public float DegreesPerSecond;
        private void Update()
        {
            if (DegreesPerSecond != 0f)
                transform.Rotate(0f,
                    DegreesPerSecond * Time.deltaTime, 0f,
                    Space.Self);
        }
    }

    public class D3GlobePickupsDriver : MonoBehaviour
    {
        // FPS slice A: phase-offset 1 s rescans so the
        // four pickup rescans + NanGuard sweeps do not
        // stack on one frame (worst-frame spikes).
        // StartLevel already bound; first rescan delay
        // is safe. Globe phase 0.13 s.
        private float m_nextRescan = -1f;
        private void Update()
        {
            try
            {
                // Frame cycle every frame; item rescan 1 s (late
                // spawns/drops), same cadence as PickupVisualScale.
                if (m_nextRescan < 0f)
                    m_nextRescan = Time.time + 0.13f;
                if (Time.time >= m_nextRescan)
                {
                    m_nextRescan = Time.time + 1f;
                    D3GlobePickups.Tick();
                }
                else
                {
                    D3GlobePickups.TickFrameOnly();
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Globes] driver failed: " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixGlobes)]
    internal static class D3GlobePickups_PostLoadCleanup
    {
        private static void Prefix()
        {
            try { D3GlobePickups.PreloadVisualAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Globes] PostLoadCleanup failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelGlobes)]
    internal static class D3GlobePickups_StartLevel
    {
        private static void Postfix()
        {
            try { D3GlobePickups.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Globes] StartLevel failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }
}
