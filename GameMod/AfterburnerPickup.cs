using System;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 afterburner pickup (Dec 13, 2026, Jason): in Descent 3
    // the ship starts WITHOUT an afterburner; the Afterburner
    // powerup (in L1, the upgrade globe at the fire-room centre)
    // grants it. Overload's stock ship has boost from spawn:
    // Player.InitializeForNewGame sets m_unlock_boost = true
    // (IL-verified, Assembly-CSharp 1.1.1886.0) and
    // PlayerShip.FixedUpdateProcessControlsInternal gates the
    // USE_BOOST input on that field. Serialize/Deserialize carry
    // it in saves.
    //
    // General, data-driven: a level whose bound D3 sidecar has
    // pickups[role=afterburner] records (converter: D3 object
    // named Afterburner, emitted as the stock UPGRADE_L1 globe)
    // starts with m_unlock_boost = false; touching that globe
    // grants the afterburner instead of the stock upgrade point.
    // A level with no afterburner record (or no/refused sidecar,
    // or multiplayer) is untouched stock -- boost as today.
    //
    // State across death/restart/save-load is derived from the
    // world, not from a saved flag of ours: at StartLevel, if
    // the afterburner item still exists at its sidecar position
    // it has not been collected (fresh start, checkpoint before
    // the globe, or a save from before pickup -- including old
    // saves whose serialized m_unlock_boost is still the stock
    // true), so boost is stripped; if the item is gone it was
    // collected (save/checkpoint after pickup), so boost is
    // granted. A short ticker re-asserts the derived state for
    // the first seconds so a late Deserialize/Initialize order
    // cannot fail open to the standard afterburner, then stops:
    // after that only the pickup changes the state. Known
    // limits, named: buying the stock ship boost upgrade with
    // upgrade points before the globe is overridden until the
    // globe (the D3 model Jason asked for; the points are not
    // refunded), and a same-level reload that respawns the item
    // while keeping a post-pickup checkpoint would re-strip
    // boost until the globe is re-touched -- the item-presence
    // rule is the authority either way.
    //
    // Visual (Dec 14, 2026, Jason): the pickup wears the D3
    // Afterburner powerup object (table.gam generic
    // "Afterburner", Afterburner2.OOF) spinning as original,
    // not the stock upgrade globe. The poc bundle carries it as
    // loose assets mesh_afterburner_item +
    // mat_afterburner_item_<i> (SetupPropAssets.
    // BuildAfterburnerItem, the BuildLaserItem pattern); here
    // the globe's renderers/particles are hidden and the D3
    // mesh is grafted as one child at the item origin (the D3
    // submodel pivot), so trigger, light, level collider,
    // pickup logic and item-presence state are all untouched.
    // Spin: the OOF submodel props are "$rotate=2" with
    // movement_type 1 (rotation); in the Outrage polymodel
    // convention $rotate is seconds per complete revolution,
    // so 180 deg/s. Stock Item.UpdateDynamic already rotates
    // the whole item root about the vertical (Y) axis at
    // m_rotate_speed deg/s (IL-verified: Rotate() returns
    // Euler(0, m_rotation, 0)), so the graft only sets that
    // field -- no second spinner to fight the stock one. The
    // stock green globe light is recoloured afterburner
    // orange (intensity/range/fade untouched). Fail-open: if
    // the poc assets are missing the globe stays exactly as
    // Dec 13 and the logic is unaffected (loudly logged once).
    //
    // Asset-load timing (Dec 14 flight miss): the poc bundle is
    // UNLOADED by UserLevelLoader.PostLoadCleanup's body, which
    // runs before GameplayManager.StartLevel (LevelLifecycle).
    // The first build only scanned loaded bundles at StartLevel
    // + the 10 s ticker -- always too late, so LoadAsset never
    // found the mesh and the globe stood, silently. The assets
    // Sound (Dec 17 2026, Jason: the afterburner has a
    // sound in D3): table.gam sound page "AfterBurner"
    // (AftrBrnr3.wav, looped, loop region [85756,97791),
    // import_volume 0.61, min 10 / max 275 D3 units),
    // loop-baked into the poc as AftrBrnr3_loop by
    // tools/stage_afterburner_clip.py (which asserts those
    // page values, so the constants below cannot drift
    // from D3 data silently). Mechanism: stock boost
    // already loops SoundEffect.boost_loop1 (slot 2) with
    // a volume ramp in PlayerShip.UpdateBoostLoop, so on a
    // D3 level we swap that slot's clip + slot volume
    // (UnityAudio m_sound_effects / m_sound_effects_volume,
    // the LaserLookSound pattern) and keep the stock ramp,
    // fade-out and boost_end cue. No boost at spawn is
    // unchanged: m_unlock_boost still gates USE_BOOST, so
    // the loop cannot start before the pickup grants it
    // (levels with no afterburner record keep stock boost
    // and simply sound D3). Stock/MP levels restore the
    // captured stock clip+volume exactly.
    // are therefore PRELOADED in a PostLoadCleanup Prefix while
    // the bundle is still loaded (the LaserLookSound.LoadAssets
    // pattern; unloadAllLoadedObjects is false, so the cached
    // mesh/materials survive the unload). The graft itself
    // stays at StartLevel/ticker, where the item is present.
    internal static class AfterburnerPickup
    {
        private const string kTag = "[AfterburnerPickup]";
        internal const float kGateRadius = 2.0f;
        private const float kEnforceSeconds = 10f;
        // D3 Afterburner2.OOF submodel props "$rotate=2":
        // seconds per complete revolution (Outrage polymodel
        // convention), about the vertical axis.
        internal const float kD3RotateSecondsPerRev = 2.0f;
        internal const string kVisualChildName =
            "D3AfterburnerVisual";

        private static bool s_active;
        private static bool s_collected;
        private static float s_enforceUntil;
        private static GameObject s_driver;
        private static D3Sidecar.SidecarData s_data;
        private static Mesh s_visualMesh;
        private static Material[] s_visualMaterials;
        private static bool s_visualLoadFailed;
        private static bool s_visualMissingLogged;
        // Afterburner loop sound (Dec 17 2026): D3 page
        // values asserted by the staging tool/verifier.
        internal const string kBoostClipName =
            "AftrBrnr3_loop";
        internal const float kBoostImportVolume = 0.61f;
        private const int kBoostSlot =
            (int)SoundEffect.boost_loop1; // 2
        private static AudioClip s_boostClip;
        private static AudioClip s_stockBoostClip;
        private static float s_stockBoostVolume = 1f;
        private static bool s_boostSoundInstalled;

        // Pure start-state decision (offline-verifier driven):
        // returns the m_unlock_boost value to assert, or null
        // to leave the stock value untouched.
        internal static bool? DecideStartUnlock(
            int afterburnerRecords, bool itemPresent,
            bool isMultiplayer)
        {
            if (isMultiplayer || afterburnerRecords <= 0)
                return null;
            return !itemPresent;
        }

        // Visual scale (Dec 14 evening, Jason): D3 pickup
        // objects read small against Overload's, so the grafted
        // twin-tube renders at 2x its previous size. Spin,
        // light, trigger and pickup logic are unchanged; only
        // the visual child's localScale moves.
        // Normalized to the one universal pickup scale
        // (Dec 16 2026 evening): already 2x, never 4x.
        internal const float kVisualScale =
            PickupVisualScale.kScale;

        // Pure spin-rate decision (offline-verifier driven):
        // $rotate seconds/rev -> Item.m_rotate_speed deg/s.
        internal static float SpinDegreesPerSecond(
            float rotateSecondsPerRev)
        {
            if (rotateSecondsPerRev <= 0f)
                return 0f;
            return 360f / rotateSecondsPerRev;
        }

        internal static bool IsAfterburnerPickup(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            return data != null &&
                   data.MatchesAfterburner(pos, kGateRadius);
        }

        // Instance identity (Dec 21 2026): the bound
        // afterburner carrier grants at any displacement;
        // proximity is the spawned-item fallback. The
        // Dec 21 L2 carrier went NaN early and was
        // deactivated, so boost seemed missing all level.
        internal static bool IsAfterburnerItem(
            D3Sidecar.SidecarData data, Item item)
        {
            if (item == null || item.transform == null ||
                item.m_type != ItemType.UPGRADE_L1)
                return false;
            PickupIdentity.Bound b =
                PickupIdentity.ForItem(item);
            if (b != null && b.Role == "afterburner")
                return true;
            return IsAfterburnerPickup(data,
                item.transform.position);
        }

        internal static void StartLevel()
        {
            s_active = false;
            s_collected = false;
            s_data = null;
            s_visualMissingLogged = false;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            if (GameplayManager.IsMultiplayer ||
                GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
            {
                RestoreBoostSound();
                CampaignCarry.NoteDerived(
                    CampaignCarry.DerivedAfterburner,
                    "AfterburnerPickup");
                return;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
            {
                RestoreBoostSound();
                Debug.Log(kTag + " no sidecar; stock boost " +
                    "and stock boost sound stand.");
                return;
            }
            InstallBoostSound();
            if (data.AfterburnerCount == 0)
            {
                Debug.Log(kTag + " no afterburner record; " +
                    "stock boost stands (D3 boost sound).");
                CampaignCarry.NoteDerived(
                    CampaignCarry.DerivedAfterburner,
                    "AfterburnerPickup");
                return;
            }
            string levelTag = null;
            try { levelTag = GameplayManager.Level.FileName; }
            catch (Exception) { }
            PickupIdentity.BindAll(data, levelTag);
            bool itemPresent = ItemPresent(data);
            bool? unlock = DecideStartUnlock(
                data.AfterburnerCount, itemPresent, false);
            if (!unlock.HasValue)
            {
                CampaignCarry.NoteDerived(
                    CampaignCarry.DerivedAfterburner,
                    "AfterburnerPickup");
                return;
            }
            s_active = true;
            s_collected = unlock.Value;
            s_data = data;
            ApplyUnlock(unlock.Value, "StartLevel itemPresent=" +
                itemPresent);
            ApplyVisuals(data);
            s_enforceUntil = Time.time + kEnforceSeconds;
            s_driver = new GameObject("AfterburnerPickupDriver");
            s_driver.AddComponent<AfterburnerPickupDriver>();
            CampaignCarry.NoteDerived(
                CampaignCarry.DerivedAfterburner,
                "AfterburnerPickup");
        }

        private static bool ItemPresent(
            D3Sidecar.SidecarData data)
        {
            foreach (Item item in
                     UnityEngine.Object.FindObjectsOfType<Item>())
            {
                if (item == null || item.transform == null)
                    continue;
                if (IsAfterburnerItem(data, item))
                    return true;
            }
            return false;
        }

        private static void ApplyUnlock(bool unlock, string why)
        {
            Player player = GameManager.m_local_player;
            if (player == null)
            {
                Debug.Log(kTag + " no local player yet (" + why +
                    "); ticker will re-assert.");
                return;
            }
            if (player.m_unlock_boost != unlock)
            {
                player.m_unlock_boost = unlock;
                Debug.Log(kTag + " m_unlock_boost=" + unlock +
                    " (" + why + ")");
            }
            if (!unlock && player.c_player_ship != null)
                player.c_player_ship.m_boosting = false;
        }

        internal static void Tick()
        {
            if (!s_active)
                return;
            if (Time.time > s_enforceUntil)
            {
                if (s_driver != null)
                {
                    UnityEngine.Object.Destroy(s_driver);
                    s_driver = null;
                }
                return;
            }
            ApplyUnlock(s_collected, "ticker enforce");
            // Re-assert the visual inside the same window: a
            // late-spawned/respawned item (or a bundle that was
            // not ready at StartLevel) still gets the D3 object;
            // ApplyVisual is idempotent per item.
            if (s_data != null)
                ApplyVisuals(s_data);
        }

        // ---- D3 visual graft (fail-open to the globe) ----

        // Called from the PostLoadCleanup Prefix, while the poc
        // bundle is still loaded (see header). A fresh add-on
        // load re-arms the incomplete-materials latch so a poc
        // fixed between loads is picked up; cached assets from
        // an earlier load are kept (they survive bundle unload).
        internal static void PreloadVisualAssets()
        {
            s_visualLoadFailed = false;
            LoadVisualAssets();
            LoadBoostClip();
        }

        private static void LoadBoostClip()
        {
            if (s_boostClip != null)
                return;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    if (bundle == null)
                        continue;
                    AudioClip clip =
                        bundle.LoadAsset<AudioClip>(
                            kBoostClipName);
                    if (clip != null)
                    {
                        s_boostClip = clip;
                        Debug.Log(kTag + " poc boost clip " +
                            "loaded: " + clip.name);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadBoostClip failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static bool BoostSoundArrays(
            out AudioClip[] clips, out float[] volumes)
        {
            clips = null;
            volumes = null;
            try
            {
                UnityAudio audio = GameManager.m_audio;
                if (audio == null)
                    return false;
                FieldInfo fc = typeof(UnityAudio).GetField(
                    "m_sound_effects",
                    BindingFlags.NonPublic |
                    BindingFlags.Instance);
                FieldInfo fv = typeof(UnityAudio).GetField(
                    "m_sound_effects_volume",
                    BindingFlags.NonPublic |
                    BindingFlags.Instance);
                if (fc == null || fv == null)
                    return false;
                clips = (AudioClip[])fc.GetValue(audio);
                volumes = (float[])fv.GetValue(audio);
                return clips != null && volumes != null &&
                    kBoostSlot < clips.Length &&
                    kBoostSlot < volumes.Length;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " BoostSoundArrays failed " +
                    "(fail open): " + ex.Message);
                return false;
            }
        }

        private static void InstallBoostSound()
        {
            LoadBoostClip();
            if (s_boostClip == null)
            {
                Debug.Log(kTag + " boost clip " +
                    kBoostClipName + " not staged; stock " +
                    "boost sound stands (named debt).");
                return;
            }
            AudioClip[] clips;
            float[] volumes;
            if (!BoostSoundArrays(out clips, out volumes))
                return;
            if (!s_boostSoundInstalled)
            {
                s_stockBoostClip = clips[kBoostSlot];
                s_stockBoostVolume = volumes[kBoostSlot];
            }
            clips[kBoostSlot] = s_boostClip;
            volumes[kBoostSlot] = kBoostImportVolume;
            s_boostSoundInstalled = true;
            Debug.Log(kTag + " boost sound swapped to D3 " +
                "AfterBurner (AftrBrnr3_loop, slot " +
                kBoostSlot + ", vol=" +
                kBoostImportVolume + ").");
        }

        private static void RestoreBoostSound()
        {
            if (!s_boostSoundInstalled)
                return;
            AudioClip[] clips;
            float[] volumes;
            if (BoostSoundArrays(out clips, out volumes))
            {
                clips[kBoostSlot] = s_stockBoostClip;
                volumes[kBoostSlot] = s_stockBoostVolume;
            }
            s_boostSoundInstalled = false;
            Debug.Log(kTag + " boost sound restored stock.");
        }

        private static bool LoadVisualAssets()
        {
            if (s_visualMesh != null && s_visualMaterials != null &&
                s_visualMaterials.Length > 0 &&
                s_visualMaterials[0] != null)
                return true;
            if (s_visualLoadFailed)
                return false;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    if (bundle == null)
                        continue;
                    Mesh mesh = bundle.LoadAsset<Mesh>(
                        "mesh_afterburner_item");
                    if (mesh == null)
                        continue;
                    Material[] mats =
                        new Material[mesh.subMeshCount];
                    bool complete = mesh.subMeshCount > 0;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        mats[i] = bundle.LoadAsset<Material>(
                            "mat_afterburner_item_" + i);
                        if (mats[i] == null)
                            complete = false;
                    }
                    if (!complete)
                    {
                        Debug.Log(kTag + " poc afterburner mesh " +
                            "found but materials incomplete (" +
                            mesh.subMeshCount + " submeshes); " +
                            "globe visual stands (fail open).");
                        s_visualLoadFailed = true;
                        return false;
                    }
                    s_visualMesh = mesh;
                    s_visualMaterials = mats;
                    Debug.Log(kTag + " poc afterburner visual " +
                        "loaded: mesh=" + mesh.name +
                        " submeshes=" + mesh.subMeshCount);
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadVisualAssets failed " +
                    "(fail open): " + ex.Message);
            }
            // Not found in any loaded bundle. At StartLevel this
            // is expected if the PostLoadCleanup preload missed
            // (bundle already unloaded by then); ApplyVisuals
            // logs it loudly once instead of failing silent.
            return false;
        }

        private static void ApplyVisuals(
            D3Sidecar.SidecarData data)
        {
            try
            {
                if (!LoadVisualAssets())
                {
                    if (!s_visualMissingLogged)
                    {
                        s_visualMissingLogged = true;
                        Debug.Log(kTag + " visual assets missing " +
                            "(mesh_afterburner_item not in any " +
                            "loaded bundle; preload runs in the " +
                            "PostLoadCleanup prefix); globe " +
                            "visual stands (fail open).");
                    }
                    return;
                }
                foreach (Item item in
                         UnityEngine.Object.FindObjectsOfType<Item>())
                {
                    if (item == null || item.transform == null)
                        continue;
                    if (!IsAfterburnerItem(data, item))
                        continue;
                    ApplyVisual(item);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ApplyVisuals failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static void ApplyVisual(Item item)
        {
            Transform root = item.transform;
            if (root.Find(kVisualChildName) != null)
                return;
            // Hide the stock globe: every existing renderer and
            // ambient particle system. Trigger, level collider,
            // light and the Item itself stay stock, so pickup
            // and item-presence logic cannot tell the difference.
            int hiddenRenderers = 0;
            foreach (MeshRenderer mr in
                     item.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr != null && mr.enabled)
                {
                    mr.enabled = false;
                    hiddenRenderers++;
                }
            }
            int hiddenParticles = 0;
            foreach (ParticleSystem ps in
                     item.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (ps != null && ps.gameObject.activeSelf)
                {
                    ps.gameObject.SetActive(false);
                    hiddenParticles++;
                }
            }
            GameObject visual = new GameObject(kVisualChildName);
            visual.layer = item.gameObject.layer;
            visual.transform.SetParent(root, false);
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            visual.transform.localScale =
                Vector3.one * kVisualScale;
            MeshFilter filter = visual.AddComponent<MeshFilter>();
            filter.sharedMesh = s_visualMesh;
            MeshRenderer renderer =
                visual.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = s_visualMaterials;
            // D3 spin via the stock item rotator (Y axis).
            item.m_rotate_speed = SpinDegreesPerSecond(
                kD3RotateSecondsPerRev);
            // Stock globe light is green; the D3 object is
            // orange/blue. Colour only -- intensity, range and
            // the distance fade stay stock.
            Light itemLight =
                item.GetComponentInChildren<Light>(true);
            if (itemLight != null)
                itemLight.color = new Color(1.0f, 0.55f, 0.2f);
            Debug.Log(kTag + " visual grafted: D3 afterburner " +
                "object replaces globe (hidden renderers=" +
                hiddenRenderers + " particles=" + hiddenParticles +
                ", spin=" + item.m_rotate_speed +
                " deg/s Y, visualScale=" + kVisualScale + ").");
        }

        // Campaign carry (Dec 20 2026): the collected flag
        // carries across a mission level transition instead
        // of re-deriving from the new level's placed pickup.
        internal static bool CampaignCollected
        {
            get { return s_active && s_collected; }
        }

        internal static bool CampaignRestore(bool collected)
        {
            if (!collected)
                return true; // nothing to restore
            if (!s_active)
                return false; // consumer not bound yet; retry
            s_collected = true;
            s_enforceUntil = Time.time + kEnforceSeconds;
            ApplyUnlock(true, "campaign carry");
            Debug.Log(kTag + " campaign carry restored: " +
                "afterburner collected.");
            return true;
        }

        internal static void OnCollected(Player player)
        {
            s_active = true;
            s_collected = true;
            s_enforceUntil = Time.time + kEnforceSeconds;
            if (player != null)
                player.m_unlock_boost = true;
            Debug.Log(kTag + " afterburner granted.");
        }

        // Dev grant (Dec 22 2026, Jason): uConsole
        // "d3boost" grants the afterburner in an active
        // D3 sidecar level (the d3gun quad pattern). The
        // grant rides the collected flag, so a save made
        // after it carries identity via D3SaveIdentity.
        internal static void DevGrantCommand()
        {
            try
            {
                if (!s_active)
                {
                    Debug.Log(kTag + " d3boost: not an"
                        + " active D3 afterburner level.");
                    return;
                }
                OnCollected(GameManager.m_local_player);
                Debug.Log(kTag + " dev grant afterburner");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " d3boost failed: "
                    + ex.Message);
            }
        }
    }

    public class AfterburnerPickupDriver : MonoBehaviour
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
                AfterburnerPickup.Tick();
            }
            catch (Exception ex)
            {
                Debug.Log("[AfterburnerPickup] driver failed: " +
                    ex.ToString());
                enabled = false;
            }
        }
    }

    // Preload the poc visual assets while the bundle is still
    // loaded: PostLoadCleanup's body unloads it, and StartLevel
    // (below) runs after that (LevelLifecycle phase order).
    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(
        LevelLifecycle.PrioPostLoadPrefixAfterburner)]
    public class AfterburnerPickup_PostLoadCleanup
    {
        static void Prefix()
        {
            try { AfterburnerPickup.PreloadVisualAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[AfterburnerPickup] PostLoadCleanup " +
                    "prefix failed (fail open): " + ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelAfterburner)]
    public class GameplayManager_StartLevel_AfterburnerPickup
    {
        static void Postfix()
        {
            try { AfterburnerPickup.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[AfterburnerPickup] StartLevel " +
                    "postfix failed: " + ex.ToString());
            }
        }
    }

    // The globe itself: same structure as LaserPickupUpgrade
    // (guards, guidebot bookkeeping, AddXP, flag tail), with
    // the grant swapped: afterburner, no upgrade point.
    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    public class AfterburnerPickup_Item_OnTriggerEnter
    {
        private static readonly MethodInfo s_playItemPickupFX =
            typeof(Item).GetMethod("PlayItemPickupFX",
                BindingFlags.NonPublic | BindingFlags.Instance);

        static bool Prefix(Item __instance, Collider other)
        {
            try { return PrefixInner(__instance, other); }
            catch (Exception ex)
            {
                Debug.Log("[AfterburnerPickup] prefix failed: " +
                    ex.ToString());
                return true;
            }
        }

        static bool PrefixInner(Item __instance, Collider other)
        {
            if (GameplayManager.IsMultiplayer) return true;
            if (__instance == null ||
                __instance.m_type != ItemType.UPGRADE_L1)
                return true;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return true;
            if (!AfterburnerPickup.IsAfterburnerItem(
                    D3Sidecar.Get(), __instance))
                return true;

            // Matched afterburner identity (Dec 18 2026
            // quad-fix class): PickupReach gate, never a
            // silent stock consume.
            PlayerShip component = other == null ||
                other.attachedRigidbody == null ? null
                : other.attachedRigidbody
                    .GetComponent<PlayerShip>();
            if (component == null ||
                component.c_player == null)
            {
                PickupReach.LogRefuse("[AfterburnerPickup]",
                    "afterburner", __instance,
                    other != null ? other.transform.position
                        : __instance.transform.position,
                    false, false, "no-player-ship");
                return false;
            }
            Player c_player = component.c_player;
            Vector3 playerPos = component.transform.position;
            float dist = Vector3.Distance(playerPos,
                __instance.transform.position);
            bool reachable = PickupReach.IsReachable(
                __instance, other);
            if (PickupReach.Decide(true, reachable,
                    component.m_dying, dist) ==
                PickupReach.kRefuseLog)
            {
                PickupReach.LogRefuse("[AfterburnerPickup]",
                    "afterburner", __instance, playerPos,
                    reachable, component.m_dying,
                    component.m_dying ? "dying"
                        : "unreachable-beyond-3m");
                return false; // item left, stock skipped
            }
            if (!reachable)
                PickupReach.LogBypass("[AfterburnerPickup]",
                    "afterburner", __instance, playerPos);

            if (Robot.m_guidebot_powerup_goal == ItemType.NUM ||
                __instance.m_type ==
                    Robot.m_guidebot_powerup_goal ||
                (Robot.m_guidebot_powerup_goal ==
                    ItemType.POWERUP_ENERGY &&
                 __instance.m_type == ItemType.POWERUP_AMMO))
            {
                Robot.m_player_picked_up_guidebot_powerup = true;
            }

            c_player.AddXP(1);
            bool flag;
            if (!c_player.m_unlock_boost)
            {
                AfterburnerPickup.OnCollected(c_player);
                SFXCueManager.PlayCue2D(SFXCue.ui_upgrade,
                    0.8f, 0f);
                c_player.CallTargetAddHUDMessage(
                    c_player.connectionToClient,
                    Loc.LSN("AFTERBURNER"), -1, priority: false);
                flag = true;
            }
            else
            {
                // Already have the afterburner (determination
                // said collected but the globe is here): consume
                // as energy, no upgrade point either way.
                AfterburnerPickup.OnCollected(c_player);
                flag = c_player.AddEnergy(20f);
            }

            GameplayManager.AddStatsPowerup(__instance.m_type,
                __instance.m_secret);
            if (flag)
            {
                if (__instance.m_secret)
                    c_player.AddXP(2);
                if (GameplayManager.IsMultiplayerActive)
                {
                    c_player.CallRpcPlayItemPickupFX(
                        __instance.m_type, __instance.m_super);
                }
                else
                {
                    s_playItemPickupFX.Invoke(__instance,
                        new object[] { c_player });
                }
                foreach (ScriptBase item in
                         __instance.triggered_on_pickup)
                {
                    item.SendMessage("ActivateScriptLink", null,
                        SendMessageOptions.DontRequireReceiver);
                }
                if (__instance.m_spawn_point > -1 &&
                    __instance.m_spawn_point <
                        Item.HasLiveItem.Length)
                {
                    Item.HasLiveItem[__instance.m_spawn_point] =
                        false;
                }
                RobotManager.RemoveItemFromList(__instance);
                UnityEngine.Object.Destroy(__instance.c_go);
            }
            else
            {
                __instance.m_secret = false;
            }
            return false;
        }
    }
}
