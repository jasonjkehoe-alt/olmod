// D3 LASER look + sound (Dec 9, laser build v3) -- Level 1 only.
//
// LOOK: the D3 red laser bolt + the R88 Superlaser pickup both wear the
// poc's laser mesh/materials (mesh_laser_red + mat_laser_red_0/1/2, built
// by SetupPropAssets.BuildLaserAssets from redlaser.oof). The bolt is
// swapped at fire time (Postfix on Projectile.Fire); the pickup is swapped
// once at level load (Prefix on UserLevelLoader.PostLoadCleanup, same hook
// the matcen/door-skin fixes use -- it runs while the poc bundle is still
// loaded, before PostLoadCleanup's body unloads it).
//
// SOUND: the D3 fire sound (laser1.wav) is swapped into
// SFXCueManager.m_sound_effects[weapon_impulse_lvl0] and [lvl2a] at level
// load, so the Impulse shot plays the D3 laser sound. The hit sound is
// NOT swapped: m_death_sfx is the shared SFXCue.impact_energy, used by
// every energy weapon -- swapping it would change every energy impact
// sound. (Scope §3: hit sound is lower priority / leave stock.)
//
// Gating: SP only + level d3_sp_level01 only. On any other level load the
// stock clips are restored and the cached D3 assets are dropped, so the
// D3 look/sound never leak into another level. Pooled projectiles are
// restored to stock the next time they fire off-level.
// Fail-open: every patch is wrapped in try/catch; a failure logs and
// leaves the stock look/sound in place. LASER ONLY -- no other weapon
// is touched (no projdata override, no other cue, no other prefab).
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

        private static Mesh s_d3Mesh;
        private static Material[] s_d3Materials; // [0]=star, [1]=body, [2]=blob
        private static AudioClip s_d3FireClip;
        private static AudioClip s_d3HitClip; // loaded but NOT swapped (see header)
        private static Mesh s_stockBoltMesh;
        private static Material[] s_stockBoltMaterials;
        private static AudioClip s_stockFireLvl0;
        private static AudioClip s_stockFireLvl2a;
        private static bool s_loaded;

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
            if (s_loaded) return s_d3Mesh != null;
            try
            {
                foreach (AssetBundle bundle in AssetBundle.GetAllLoadedAssetBundles())
                {
                    if (s_d3Mesh == null)
                        s_d3Mesh = bundle.LoadAsset<Mesh>("mesh_laser_red");
                    if (s_d3Materials == null)
                    {
                        Material m0 = bundle.LoadAsset<Material>("mat_laser_red_0");
                        Material m1 = bundle.LoadAsset<Material>("mat_laser_red_1");
                        Material m2 = bundle.LoadAsset<Material>("mat_laser_red_2");
                        if (m0 != null && m1 != null && m2 != null)
                            s_d3Materials = new Material[] { m0, m1, m2 };
                    }
                    if (s_d3FireClip == null)
                        s_d3FireClip = bundle.LoadAsset<AudioClip>("laser1");
                    if (s_d3HitClip == null)
                        s_d3HitClip = bundle.LoadAsset<AudioClip>("Lazor1Hit");
                    if (s_d3Mesh != null && s_d3Materials != null && s_d3FireClip != null)
                        break;
                }
                s_loaded = true;
                Debug.Log(kTag + " assets: mesh=" + (s_d3Mesh != null) +
                    " mats=" + (s_d3Materials != null) +
                    " fire=" + (s_d3FireClip != null) +
                    " hit=" + (s_d3HitClip != null));
                return s_d3Mesh != null;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadAssets failed (fail open): " + ex.Message);
                return false;
            }
        }

        private static AudioClip[] SoundEffectsArray()
        {
            FieldInfo f = typeof(SFXCueManager).GetField("m_sound_effects",
                BindingFlags.NonPublic | BindingFlags.Static);
            return f != null ? (AudioClip[])f.GetValue(null) : null;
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

        // Swap the R88 Superlaser pickup's meshes to the D3 laser mesh.
        // The Item's visible meshes live under m_mesh_normal / m_mesh_super.
        private static void SwapPickupMesh()
        {
            try
            {
                if (s_d3Mesh == null || s_d3Materials == null) return;
                Vector3 target = new Vector3(kPickupX, kPickupY, kPickupZ);
                int swapped = 0;
                foreach (Item item in UnityEngine.Object.FindObjectsOfType<Item>())
                {
                    if (item == null || item.c_transform == null) continue;
                    if (Vector3.Distance(item.c_transform.position, target) > kPickupRadius)
                        continue;
                    foreach (MeshFilter mf in item.GetComponentsInChildren<MeshFilter>())
                    {
                        if (mf != null) mf.mesh = s_d3Mesh;
                    }
                    foreach (MeshRenderer mr in item.GetComponentsInChildren<MeshRenderer>())
                    {
                        if (mr != null) mr.materials = s_d3Materials;
                    }
                    swapped++;
                }
                if (swapped > 0)
                    Debug.Log(kTag + " pickup mesh swapped to D3 laser (" + swapped + " item(s))");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SwapPickupMesh failed (fail open): " + ex.Message);
            }
        }

        // Level load: load the poc laser assets (while the bundle is still
        // loaded), swap the pickup mesh + the fire sound on our level,
        // restore stock everywhere else.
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
                        }
                    }
                    else
                    {
                        // Another level: restore the stock fire sound and
                        // drop the cached D3 assets (pooled projectiles
                        // restore themselves on their next fire).
                        SwapFireSound(false);
                        s_d3Mesh = null;
                        s_d3Materials = null;
                        s_d3FireClip = null;
                        s_d3HitClip = null;
                        s_loaded = false;
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " PostLoadCleanup prefix failed (fail open): " + ex.Message);
                }
            }
        }

        // Bolt visual: every Impulse shot on our level wears the D3 red
        // laser mesh/materials. Off-level, a pooled projectile that still
        // wears the D3 mesh is restored to stock.
        [HarmonyPatch(typeof(Projectile), "Fire")]
        public static class ProjectileFirePatch
        {
            public static void Postfix(Projectile __instance)
            {
                try
                {
                    if (__instance == null || __instance.m_type != ProjPrefab.proj_impulse)
                        return;
                    MeshFilter mf = __instance.GetComponentInChildren<MeshFilter>();
                    MeshRenderer mr = __instance.GetComponentInChildren<MeshRenderer>();
                    if (mf == null || mr == null) return;
                    if (IsOurLevel())
                    {
                        if (s_d3Mesh == null || s_d3Materials == null)
                        {
                            // Level-load hook missed (or bundle not ready):
                            // try once to load, then give up for this shot.
                            if (!LoadAssets()) return;
                        }
                        if (s_stockBoltMesh == null)
                        {
                            s_stockBoltMesh = mf.mesh;
                            s_stockBoltMaterials = mr.materials;
                        }
                        mf.mesh = s_d3Mesh;
                        mr.materials = s_d3Materials;
                    }
                    else if (s_d3Mesh != null && mf.mesh == s_d3Mesh)
                    {
                        // Pooled projectile still wearing the D3 mesh on
                        // another level: restore stock.
                        if (s_stockBoltMesh != null) mf.mesh = s_stockBoltMesh;
                        if (s_stockBoltMaterials != null) mr.materials = s_stockBoltMaterials;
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
