// D3 LASER look + sound, REWORK (Dec 9, laser rework) -- Level 1 only.
//
// Settled D3 colors (blue start, yellow after the tower Super Laser
// pickup -- Jason's in-game check Dec 9 ~17:47 CT; D3 source: the ship's
// BATTERY fires 'Laser Level 2 - Blue' at start and 'Laser Level 5
// -Yellow' after the Super Laser pickup; laser_level is dead code; red
// is never shot).
//
// LOOK: LEVEL_0 fires the BLUE bolt (mesh_laser_blue +
// mat_laser_blue_0/1/2); LEVEL_1 fires the YELLOW bolt (mesh_laser_yellow
// + mat_laser_yellow_0/1/2). The level comes from the Fire method's
// upgrade_lvl parameter (data-driven table: LEVEL_0 blue, LEVEL_1+
// yellow -- P1). The R88 Superlaser pickup wears the D3 Super Laser
// POWERUP ITEM model (mesh_superlaser_item + mat_superlaser_item_0/1/2)
// -- NOT a bolt (Dec 9 used the redlaser bolt; Flight 15 called it
// "pointy weird").
//
// WHY THE DEC 9 LOOK FAILED (Flight 15): the Projectile.Fire postfix
// swapped only the FIRST MeshFilter/MeshRenderer found via
// GetComponentInChildren (which excludes inactive children), on the
// pooled instance only, with no diagnostic logging. The Flight 15 log
// proves the patch applied (no Harmony error, no exception) and the
// assets loaded (mesh=True), yet the bolt was unchanged while the same
// mesh/materials rendered visibly on the pickup -- so the postfix's
// single-component swap never reached the rendered bolt. The rework
// swaps ALL MeshFilters/Renderers (includeInactive), the shared prefab,
// and all pooled instances at level load, and logs a one-time
// diagnostic so the next flight proves what was swapped.
//
// WHY THE DEC 9 SOUND FAILED (Flight 15): SoundEffectsArray() did
// typeof(SFXCueManager).GetField("m_sound_effects", NonPublic|Static).
// But m_sound_effects is a PRIVATE INSTANCE field on UnityAudio, not on
// SFXCueManager (a static class with no such field). GetField returned
// null, so the swap silently no-op'd -- the Flight 15 log has NO "fire
// sound swapped" line even though the clip loaded (fire=True). The
// rework resolves the clip array from GameManager.m_audio (the
// UnityAudio instance) via
// typeof(UnityAudio).GetField("m_sound_effects", NonPublic|Instance).
// The cue indices are unchanged: LEVEL_0/LEVEL_1 fire
// weapon_impulse_lvl0, LEVEL_2A fires weapon_impulse_lvl2a (verified in
// Projectile.Fire, decompile:88148-88152). Hit sound NOT swapped
// (m_death_sfx is the shared impact_energy cue).
//
// Gating: SP only + level d3_sp_level01 only. On any other level load
// the stock clips are restored, the prefab/pooled bolts are restored to
// stock, and the cached D3 assets are dropped. Fail-open: every patch
// is wrapped in try/catch. LASER ONLY -- no other weapon is touched
// (no projdata override, no other cue, no other prefab).
using System;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    public static class LaserLookSound
    {
        private const string kTag = "[D3LaserLook]";
        private const string kLevel = "d3_sp_level01";
        // R88 Superlaser pickup (same position as LaserPickupUpgrade).
        private const float kPickupX = 735.5594f;
        private const float kPickupY = 37.8575f;
        private const float kPickupZ = 482.9797f;
        private const float kPickupRadius = 2.0f;

        // LEVEL_0 -> blue, LEVEL_1+ -> yellow (D3: start blue, Super
        // Laser yellow). One-line table -- a future level is a one-line
        // change, not a new patch (P1).
        private static bool IsYellow(WeaponUnlock lvl)
        {
            return lvl >= WeaponUnlock.LEVEL_1;
        }

        private static Mesh s_blueMesh;
        private static Material[] s_blueMaterials; // [0]=star, [1]=body, [2]=blob
        private static Mesh s_yellowMesh;
        private static Material[] s_yellowMaterials;
        private static Mesh s_itemMesh;
        private static Material[] s_itemMaterials; // Super Laser powerup item
        private static AudioClip s_d3FireClip;
        private static AudioClip s_d3HitClip; // loaded but NOT swapped (see header)
        private static Mesh s_stockBoltMesh;
        private static Material[] s_stockBoltMaterials;
        // Per-component stock capture for the shared prefab restore
        // (the prefab may carry more than one mesh/material set).
        private static Mesh[] s_stockPrefabMeshes;
        private static Material[][] s_stockPrefabMats;
        private static AudioClip s_stockFireLvl0;
        private static AudioClip s_stockFireLvl2a;
        private static bool s_loaded;
        private static bool s_diagLogged;

        private static bool IsOurLevel()
        {
            try
            {
                return !GameplayManager.IsMultiplayer &&
                       GameplayManager.LevelFileName == kLevel;
            }
            catch
            {
                return false;
            }
        }

        // Load the laser assets from the already-loaded poc bundle. Runs in
        // the PostLoadCleanup Prefix, while the bundle is still loaded
        // (PostLoadCleanup's body unloads the bundles afterwards, but
        // unloadAllLoadedObjects is false, so the loaded assets survive).
        // Scans every loaded bundle for the asset name, so it does not
        // depend on the bundle's name being "poc".
        private static bool LoadAssets()
        {
            if (s_loaded) return s_blueMesh != null && s_yellowMesh != null;
            try
            {
                foreach (AssetBundle bundle in AssetBundle.GetAllLoadedAssetBundles())
                {
                    if (s_blueMesh == null)
                        s_blueMesh = bundle.LoadAsset<Mesh>("mesh_laser_blue");
                    if (s_blueMaterials == null)
                    {
                        Material m0 = bundle.LoadAsset<Material>("mat_laser_blue_0");
                        Material m1 = bundle.LoadAsset<Material>("mat_laser_blue_1");
                        Material m2 = bundle.LoadAsset<Material>("mat_laser_blue_2");
                        if (m0 != null && m1 != null && m2 != null)
                            s_blueMaterials = new Material[] { m0, m1, m2 };
                    }
                    if (s_yellowMesh == null)
                        s_yellowMesh = bundle.LoadAsset<Mesh>("mesh_laser_yellow");
                    if (s_yellowMaterials == null)
                    {
                        Material m0 = bundle.LoadAsset<Material>("mat_laser_yellow_0");
                        Material m1 = bundle.LoadAsset<Material>("mat_laser_yellow_1");
                        Material m2 = bundle.LoadAsset<Material>("mat_laser_yellow_2");
                        if (m0 != null && m1 != null && m2 != null)
                            s_yellowMaterials = new Material[] { m0, m1, m2 };
                    }
                    if (s_itemMesh == null)
                        s_itemMesh = bundle.LoadAsset<Mesh>("mesh_superlaser_item");
                    if (s_itemMaterials == null)
                    {
                        Material m0 = bundle.LoadAsset<Material>("mat_superlaser_item_0");
                        Material m1 = bundle.LoadAsset<Material>("mat_superlaser_item_1");
                        Material m2 = bundle.LoadAsset<Material>("mat_superlaser_item_2");
                        if (m0 != null && m1 != null && m2 != null)
                            s_itemMaterials = new Material[] { m0, m1, m2 };
                    }
                    if (s_d3FireClip == null)
                        s_d3FireClip = bundle.LoadAsset<AudioClip>("laser1");
                    if (s_d3HitClip == null)
                        s_d3HitClip = bundle.LoadAsset<AudioClip>("Lazor1Hit");
                    if (s_blueMesh != null && s_blueMaterials != null &&
                        s_yellowMesh != null && s_yellowMaterials != null &&
                        s_itemMesh != null && s_itemMaterials != null &&
                        s_d3FireClip != null)
                        break;
                }
                s_loaded = true;
                Debug.Log(kTag + " assets: blueMesh=" + (s_blueMesh != null) +
                    " blueMats=" + (s_blueMaterials != null) +
                    " yellowMesh=" + (s_yellowMesh != null) +
                    " yellowMats=" + (s_yellowMaterials != null) +
                    " itemMesh=" + (s_itemMesh != null) +
                    " itemMats=" + (s_itemMaterials != null) +
                    " fire=" + (s_d3FireClip != null) +
                    " hit=" + (s_d3HitClip != null));
                return s_blueMesh != null && s_yellowMesh != null;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadAssets failed (fail open): " + ex.Message);
                return false;
            }
        }

        // The fire-sound clip array lives on the UnityAudio singleton
        // (GameManager.m_audio), as the private INSTANCE field
        // m_sound_effects -- NOT on SFXCueManager, and NOT static. The
        // Dec 9 build looked it up on SFXCueManager with Static binding,
        // got null, and silently swapped nothing (Flight 15: no "fire
        // sound swapped" log line). This is the fix.
        private static AudioClip[] SoundEffectsArray()
        {
            try
            {
                UnityAudio audio = GameManager.m_audio;
                if (audio == null)
                {
                    Debug.Log(kTag + " SoundEffectsArray: GameManager.m_audio is null");
                    return null;
                }
                FieldInfo f = typeof(UnityAudio).GetField("m_sound_effects",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (f == null)
                {
                    Debug.Log(kTag + " SoundEffectsArray: m_sound_effects field not found on UnityAudio");
                    return null;
                }
                return (AudioClip[])f.GetValue(audio);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SoundEffectsArray failed (fail open): " + ex.Message);
                return null;
            }
        }

        private static void SwapFireSound(bool toD3)
        {
            try
            {
                AudioClip[] arr = SoundEffectsArray();
                if (arr == null) return;
                int i0 = (int)SFXCue.weapon_impulse_lvl0;
                int i2a = (int)SFXCue.weapon_impulse_lvl2a;
                if (toD3)
                {
                    if (s_stockFireLvl0 == null) s_stockFireLvl0 = arr[i0];
                    if (s_stockFireLvl2a == null) s_stockFireLvl2a = arr[i2a];
                    if (s_d3FireClip != null)
                    {
                        arr[i0] = s_d3FireClip;
                        arr[i2a] = s_d3FireClip;
                        Debug.Log(kTag + " fire sound swapped to D3 laser1.wav");
                    }
                    else
                    {
                        Debug.Log(kTag + " fire sound NOT swapped: D3 clip is null");
                    }
                }
                else
                {
                    if (s_stockFireLvl0 != null) arr[i0] = s_stockFireLvl0;
                    if (s_stockFireLvl2a != null) arr[i2a] = s_stockFireLvl2a;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SwapFireSound failed (fail open): " + ex.Message);
            }
        }

        // Swap EVERY MeshFilter/MeshRenderer under a root to the given
        // mesh/materials (includeInactive: the Dec 9 swap took only the
        // first component and missed the rendered bolt). Returns the
        // number of MeshFilters swapped.
        private static int SwapAllMeshes(GameObject root, Mesh mesh, Material[] mats)
        {
            int n = 0;
            if (root == null || mesh == null || mats == null) return 0;
            foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf != null) { mf.mesh = mesh; n++; }
            }
            foreach (MeshRenderer mr in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr != null) mr.materials = mats;
            }
            return n;
        }

        // Swap the R88 Superlaser pickup's meshes to the D3 Super Laser
        // POWERUP ITEM model (not a bolt). The Item's visible meshes live
        // under m_mesh_normal / m_mesh_super.
        private static void SwapPickupMesh()
        {
            try
            {
                if (s_itemMesh == null || s_itemMaterials == null) return;
                Vector3 target = new Vector3(kPickupX, kPickupY, kPickupZ);
                int swapped = 0;
                foreach (Item item in UnityEngine.Object.FindObjectsOfType<Item>())
                {
                    if (item == null || item.c_transform == null) continue;
                    if (Vector3.Distance(item.c_transform.position, target) > kPickupRadius)
                        continue;
                    swapped += SwapAllMeshes(item.gameObject, s_itemMesh, s_itemMaterials);
                }
                if (swapped > 0)
                    Debug.Log(kTag + " pickup mesh swapped to D3 Super Laser item (" + swapped + " mesh(es))");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SwapPickupMesh failed (fail open): " + ex.Message);
            }
        }

        // Swap the shared proj_impulse prefab + all pooled instances to
        // the given mesh/materials (or restore stock when mesh is null).
        // The prefab is ProjectileManager.proj_prefabs; pooled instances
        // are ProjectileManager.proj_list. This is the belt-and-braces
        // for the per-shot Fire postfix: the bolt is correct even before
        // the first shot, and any path that does not go through Fire is
        // covered. Stock is captured per-component so the restore is
        // exact. Logs a one-time diagnostic with the counts.
        private static void SwapPrefabAndPooled(Mesh mesh, Material[] mats)
        {
            try
            {
                int idx = (int)ProjPrefab.proj_impulse;
                GameObject prefab = null;
                if (ProjectileManager.proj_prefabs != null && idx < ProjectileManager.proj_prefabs.Length)
                    prefab = ProjectileManager.proj_prefabs[idx];
                if (prefab != null)
                {
                    MeshFilter[] pfs = prefab.GetComponentsInChildren<MeshFilter>(true);
                    MeshRenderer[] prs = prefab.GetComponentsInChildren<MeshRenderer>(true);
                    if (mesh != null)
                    {
                        if (s_stockPrefabMeshes == null)
                        {
                            s_stockPrefabMeshes = new Mesh[pfs.Length];
                            for (int i = 0; i < pfs.Length; i++)
                                s_stockPrefabMeshes[i] = pfs[i] != null ? pfs[i].sharedMesh : null;
                            s_stockPrefabMats = new Material[prs.Length][];
                            for (int i = 0; i < prs.Length; i++)
                                s_stockPrefabMats[i] = prs[i] != null ? prs[i].sharedMaterials : null;
                            if (pfs.Length > 0 && pfs[0] != null) s_stockBoltMesh = pfs[0].sharedMesh;
                            if (prs.Length > 0 && prs[0] != null) s_stockBoltMaterials = prs[0].sharedMaterials;
                        }
                        foreach (MeshFilter mf in pfs)
                        {
                            if (mf != null) mf.sharedMesh = mesh;
                        }
                        foreach (MeshRenderer mr in prs)
                        {
                            if (mr != null) mr.sharedMaterials = mats;
                        }
                    }
                    else if (s_stockPrefabMeshes != null)
                    {
                        for (int i = 0; i < pfs.Length && i < s_stockPrefabMeshes.Length; i++)
                        {
                            if (pfs[i] != null && s_stockPrefabMeshes[i] != null)
                                pfs[i].sharedMesh = s_stockPrefabMeshes[i];
                        }
                        for (int i = 0; i < prs.Length && i < s_stockPrefabMats.Length; i++)
                        {
                            if (prs[i] != null && s_stockPrefabMats[i] != null)
                                prs[i].sharedMaterials = s_stockPrefabMats[i];
                        }
                    }
                }
                int pooled = 0;
                if (ProjectileManager.proj_list != null && idx < ProjectileManager.proj_list.Length &&
                    ProjectileManager.proj_list[idx] != null)
                {
                    foreach (ProjElement pe in ProjectileManager.proj_list[idx])
                    {
                        if (pe == null || pe.c_proj == null) continue;
                        if (mesh != null)
                            pooled += SwapAllMeshes(pe.c_proj.gameObject, mesh, mats);
                        else if (s_stockBoltMesh != null)
                            pooled += SwapAllMeshes(pe.c_proj.gameObject, s_stockBoltMesh, s_stockBoltMaterials);
                    }
                }
                if (!s_diagLogged)
                {
                    s_diagLogged = true;
                    Debug.Log(kTag + " prefab+pooled swap: mesh=" + (mesh != null ? mesh.name : "STOCK") +
                        " pooledMeshes=" + pooled);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SwapPrefabAndPooled failed (fail open): " + ex.Message);
            }
        }

        // Level load: load the poc laser assets (while the bundle is still
        // loaded), swap the pickup mesh + the fire sound + the bolt
        // prefab/pooled instances on our level, restore stock everywhere
        // else.
        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        public static class PostLoadCleanupPatch
        {
            public static void Prefix()
            {
                try
                {
                    if (IsOurLevel())
                    {
                        if (LoadAssets())
                        {
                            SwapPickupMesh();
                            SwapFireSound(true);
                            // Starting level is LEVEL_0 (blue).
                            SwapPrefabAndPooled(s_blueMesh, s_blueMaterials);
                        }
                    }
                    else
                    {
                        // Another level: restore the stock fire sound, the
                        // stock bolt prefab/pooled meshes, and drop the
                        // cached D3 assets (pooled projectiles restore
                        // themselves on their next fire).
                        SwapFireSound(false);
                        SwapPrefabAndPooled(null, null);
                        s_blueMesh = null;
                        s_blueMaterials = null;
                        s_yellowMesh = null;
                        s_yellowMaterials = null;
                        s_itemMesh = null;
                        s_itemMaterials = null;
                        s_d3FireClip = null;
                        s_d3HitClip = null;
                        s_stockPrefabMeshes = null;
                        s_stockPrefabMats = null;
                        s_loaded = false;
                        s_diagLogged = false;
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " PostLoadCleanup prefix failed (fail open): " + ex.Message);
                }
            }
        }

        // Bolt visual: every Impulse shot on our level wears the D3 laser
        // mesh/materials for its level (LEVEL_0 blue, LEVEL_1+ yellow).
        // Off-level, a pooled projectile that still wears a D3 mesh is
        // restored to stock. Swaps ALL mesh components (the Dec 9 swap
        // took only the first and missed the rendered bolt).
        [HarmonyPatch(typeof(Projectile), "Fire")]
        public static class ProjectileFirePatch
        {
            public static void Postfix(Projectile __instance, WeaponUnlock upgrade_lvl)
            {
                try
                {
                    if (__instance == null || __instance.m_type != ProjPrefab.proj_impulse)
                        return;
                    if (!IsOurLevel())
                    {
                        if (s_blueMesh != null || s_yellowMesh != null)
                        {
                            // Pooled projectile still wearing a D3 mesh on
                            // another level: restore stock.
                            if (s_stockBoltMesh != null)
                                SwapAllMeshes(__instance.gameObject, s_stockBoltMesh, s_stockBoltMaterials);
                        }
                        return;
                    }
                    Mesh mesh = IsYellow(upgrade_lvl) ? s_yellowMesh : s_blueMesh;
                    Material[] mats = IsYellow(upgrade_lvl) ? s_yellowMaterials : s_blueMaterials;
                    if (mesh == null || mats == null)
                    {
                        // Level-load hook missed (or bundle not ready):
                        // try once to load, then give up for this shot.
                        if (!LoadAssets()) return;
                        mesh = IsYellow(upgrade_lvl) ? s_yellowMesh : s_blueMesh;
                        mats = IsYellow(upgrade_lvl) ? s_yellowMaterials : s_blueMaterials;
                        if (mesh == null || mats == null) return;
                    }
                    int n = SwapAllMeshes(__instance.gameObject, mesh, mats);
                    if (!s_diagLogged)
                    {
                        s_diagLogged = true;
                        Debug.Log(kTag + " bolt swap: level=" + upgrade_lvl +
                            " mesh=" + mesh.name + " meshesSwapped=" + n);
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " Projectile.Fire postfix failed (fail open): " + ex.Message);
                }
            }
        }
    }
}
