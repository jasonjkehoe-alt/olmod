// D3 LASER look + sound, REWORK (Dec 9, laser rework).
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
// WHY THE DEC 9 SOUND SWAP WAS WRONG (Dec 10 diagnosis, proven on disk):
// the rework fixed the FIELD lookup (UnityAudio.m_sound_effects) but
// indexed the array by SFXCue ordinals: arr[(int)SFXCue.weapon_impulse_lvl0]
// (= 173) and arr[(int)SFXCue.weapon_impulse_lvl2a] (= 175). But the
// array is indexed by SoundEffect, and in SoundEffect space 173 =
// enemy_grunt_alert1 and 175 = enemy_grunt_alert3. So the live build
// NEVER changed the laser fire (the laser reads SoundEffects 416-422,
// untouched) AND clobbered two Grunt alert sounds with the D3 laser clip
// (Grunts played a laser zap as their alert). The "fire sound swapped"
// log line proved the write executed, not that it wrote the right slots.
// The fix indexes by SoundEffect ordinals (416-422, verified against the
// real Assembly-CSharp.dll), re-swaps per tier in ProjectileFirePatch.
// Postfix (LEVEL_0 -> laser1.wav, LEVEL_1+ -> WpnSuperLaserC.wav --
// table.gam: "Laser level 1" -> laser1.wav, "WpnPyroGLSuperLaser" ->
// WpnSuperLaserC.wav), and never writes 173/175.
//
// Gating (Universalization Phase 2b-5, Dec 11): SP only + a bound D3
// sidecar present (D3Sidecar.Get() != null) -- the sidecar's presence
// IS the "is a D3-converted level" signal, replacing the old
// level-name gates (the exact L1 name for the player laser and the
// name-prefix for the bot red laser). The Super Laser pickup position
// comes from pickups[role=super_laser], the single source shared
// with LaserPickupUpgrade. No sidecar / refused sidecar = feature
// OFF, loudly logged by the loader, no literal fallback: the player
// sees the stock Overload Impulse bolt and hears the stock fire
// sound, the pickup keeps its stock model and stock Reflex-unlock
// behaviour, and Gyro bolts stay stock-coloured with stock sound.
// On any other (addon) level load the stock clips are restored, the
// prefab/pooled bolts are restored to stock, and the cached D3
// assets are dropped. Fail-open: every patch is wrapped in
// try/catch. LASER ONLY -- no other weapon is touched (no projdata
// override, no other cue, no other prefab).
//
// BOT RED LASER (Dec 11, Jason's go): the blue Gyro bots first met in
// L1 (D3 RAS1 Light Security Flyer, GRUNTA brain) fired Laser Level 1 -
// Red in D3 (table.gam weapon page: RedLaser.OOF; sound page "Laser
// level 1" -> laser1.wav). In the conversion they fire proj_beam (.sp
// Cmd 10) or proj_enemy_vulcan (robotdata, which ReadPresetData applies
// over the .sp at level init) -- both blue-looking -- and matcen-variant
// GRUNTAs fire proj_impulse, which this file recoloured blue/yellow with
// no owner check. Fix: enemy GRUNTA (non-Swatter) beam/vulcan/impulse
// shots on D3 levels get red-tinted bolts + the D3 laser1 fire sound
// (cue slots swapped in a Fire Prefix, restored in the Postfix, so the
// player's Lancer/Impulse sounds and the Swatter are untouched). The
// player's laser is unchanged.
//
// BOLT FIX (Dec 9-10): the rework swapped the D3 bolt into ALL THREE
// children of stock proj_impulse without resetting their transforms,
// so the 1.87 m Z-bolt became a 1.87 m x 1.87 m starburst (the quads'
// 90-degree Y rotation + (4, 0.2, 1) scale, and _mesh's (20, 0.4, 0.4)
// stretch). ApplyD3BoltVisual hides _quad1/_quad2 and resets _mesh to
// identity (pos 0, rot identity, scale 1), so the bolt renders at its
// true 1.87 m x 0.144 m. The bolt light (c_light) and the trail
// emitter (m_trail_effect_pe via ParticleElement.SetParticleStartColor)
// are tinted to match the tier. The shared s_diagLogged flag is split
// (s_prefabDiagLogged + s_boltLoggedLevel) so the per-shot "bolt swap"
// log actually fires once per tier.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    public static class LaserLookSound
    {
        private const string kTag = "[D3LaserLook]";
        // Super Laser pickup match radius (class (a) tuning, audit
        // section 2.8). The pickup POSITION is level data and comes
        // from the sidecar pickups[role=super_laser] record -- the
        // same record LaserPickupUpgrade gates on.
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
        private static AudioClip s_d3SuperClip; // WpnSuperLaserC.wav (LEVEL_1+ fire sound)
        private static AudioClip s_d3HitClip; // loaded but NOT swapped (see header)
        // SoundEffect slots the laser fire actually reads. UnityAudio.
        // m_sound_effects is indexed by SoundEffect, NOT by SFXCue (Dec 10:
        // the Dec 9 swap wrote SFXCue ordinals 173/175, which are
        // enemy_grunt_alert1/3 in SoundEffect space). Ordinals verified
        // against the real Assembly-CSharp.dll (Dec 10 probe): high_fx1/2/3
        // = 416/417/418 (random pick, vol 0.8-0.9), low_fx1 = 419
        // (weapon_enemy2 / base cue), low_fx2 = 420 (lvl0 low),
        // low_fx3 = 421 (lvl2a low), mid_r3 = 422. Slot 419 IS swapped
        // too: D3 enemy lasers use the same laser sound family, so enemy
        // impulse fire sounding like D3 is correct, not a regression.
        // Declared as const ints (not a static array) so the ordinals are
        // inlined as ldc.i4 constants in the swap methods' IL -- the
        // verifier asserts them there (the check the rework verifier
        // missed).
        private const int kSlotHigh1 = (int)SoundEffect.wep_impulse_fire_high_fx1; // 416
        private const int kSlotHigh2 = (int)SoundEffect.wep_impulse_fire_high_fx2; // 417
        private const int kSlotHigh3 = (int)SoundEffect.wep_impulse_fire_high_fx3; // 418
        private const int kSlotLow1 = (int)SoundEffect.wep_impulse_fire_low_fx1;   // 419
        private const int kSlotLow2 = (int)SoundEffect.wep_impulse_fire_low_fx2;   // 420
        private const int kSlotLow3 = (int)SoundEffect.wep_impulse_fire_low_fx3;   // 421
        private const int kSlotMid = (int)SoundEffect.wep_impulse_fire_mid_r3;     // 422
        // Captured stock clips for the seven fire slots, in slot order
        // (High1, High2, High3, Low1, Low2, Low3, Mid). Captured once,
        // before the first D3 write, so off-level restore is exact.
        private static AudioClip[] s_stockFireClips;
        // Tier whose fire clip is currently installed in the array (-1 =
        // stock / none). The per-shot re-swap only writes on tier change.
        private static int s_soundTier = -1;
        private static bool s_loaded;
        // Split diagnostic flags (Dec 9 bolt fix): the level-load prefab
        // swap and the per-shot bolt swap log independently, so the
        // per-shot log is no longer suppressed by the level-load swap.
        private static bool s_prefabDiagLogged;
        private static int s_boltLoggedLevel = -1;
        // Stock capture for the proj_impulse 3-child visual (captured
        // once, before the first modification, so off-level restore is
        // exact).
        private static bool s_stockCaptured;
        private static Vector3 s_stockMeshPos;
        private static Quaternion s_stockMeshRot;
        private static Vector3 s_stockMeshScale;
        private static Mesh s_stockMeshSharedMesh;
        private static Material[] s_stockMeshSharedMats;
        private static Color s_stockLightColor;
        private static bool s_stockLightFound;
        // Cached reflection for the private trail emitter field.
        private static FieldInfo s_trailField;
        private static bool s_trailFieldResolved;
        // Bot red laser (Dec 11): red material clones cached per source
        // material, original renderer materials per pooled projectile
        // instance (restored when a non-GRUNTA shot reuses the pool
        // slot), and the cue-slot capture for the in-flight shot.
        private static readonly Dictionary<int, Material> s_redMatCache =
            new Dictionary<int, Material>();
        private static readonly Dictionary<int, List<KeyValuePair<MeshRenderer, Material[]>>> s_origMats =
            new Dictionary<int, List<KeyValuePair<MeshRenderer, Material[]>>>();
        private static List<KeyValuePair<int, AudioClip>> s_cueCapture;
        private static bool s_botRedLogged;
        // Level-load lifecycle state (Phase 3): what the last
        // level-load decision installed. s_lifecycleKnown=false
        // until the first PostLoadCleanup/StartLevel decision.
        // The StartLevel re-check acts only on a mismatch, so a
        // D3->D3 reload or respawn never re-resets the sound tier,
        // while a stock load after a D3 level (which never runs
        // PostLoadCleanup) restores stock, and a D3 load whose
        // PostLoadCleanup decision was transient (sidecar geometry
        // not ready) applies at StartLevel instead of staying stock.
        private static bool s_lifecycleKnown;
        private static bool s_lifecycleD3Applied;
        // Stock trail start-colours per pooled ParticleElement
        // (identity hash -> captured gradients; ParticleElement is a
        // plain class, not a Unity Object), captured before the
        // first tint so off-level trail restore is exact.
        private static readonly Dictionary<int, ParticleSystem.MinMaxGradient[]> s_trailOrig =
            new Dictionary<int, ParticleSystem.MinMaxGradient[]>();

        // The D3-level gate (Phase 2b-5): a bound sidecar present
        // for the loaded level. Stock (non-addon) and multiplayer
        // levels return false WITHOUT consulting the loader, so a
        // stock level never earns a sidecar REFUSED log line; an
        // addon level with no sidecar, or a refused one, logs
        // loudly once in the loader and gets stock laser behaviour
        // (feature off, no literal fallback, no half-applied swap:
        // every swap below is behind this gate).
        private static bool IsD3Level()
        {
            try
            {
                if (GameplayManager.IsMultiplayer)
                    return false;
                if (GameplayManager.Level == null ||
                    !GameplayManager.Level.IsAddOn)
                    return false;
                return D3Sidecar.Get() != null;
            }
            catch
            {
                return false;
            }
        }

        // Player laser gate. Was the exact L1 level name; now the
        // same sidecar-presence gate as the bot red laser -- the
        // D3 laser is a general D3 rule, and a converted level
        // with a bound sidecar gets it. Name retained for the
        // call sites below.
        private static bool IsOurLevel()
        {
            return IsD3Level();
        }

        // Pure level-load lifecycle decision (Phase 3), driven
        // directly by the offline verifier truth table:
        //   1 = apply the D3 laser, -1 = restore stock, 0 = no-op.
        // authoritative (PostLoadCleanup, add-on loads only) always
        // installs the full state for the level. The StartLevel
        // re-check (every load, stock included) acts only when the
        // installed state does not match the level being started:
        // D3 applied + non-D3 level = restore (the audit section 4
        // bug: stock loads never run PostLoadCleanup); stock
        // installed + D3 level = apply (loader-timing hardening: a
        // transient sidecar miss at PostLoadCleanup no longer
        // leaves the level stock). Matching state = no-op, so
        // respawn / D3->D3 paths never reset the sound tier here.
        internal static int LifecycleDecision(bool known,
            bool d3Applied, bool isD3, bool authoritative)
        {
            if (authoritative)
                return isD3 ? 1 : -1;
            if (isD3)
                return (known && d3Applied) ? 0 : 1;
            return (known && !d3Applied) ? 0 : -1;
        }

        // Pure gate helpers (no Unity engine calls beyond the
        // Vector3 value type) so the offline verifier harness can
        // drive the exact shipped logic against synthetic sidecar
        // data: feature on iff data is present, and a pickup item
        // is the Super Laser iff it sits within kPickupRadius of
        // a pickups[role=super_laser] record.
        internal static bool HasD3Laser(D3Sidecar.SidecarData data)
        {
            return data != null;
        }

        internal static bool IsSuperLaserPickup(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            return data != null &&
                   data.MatchesSuperLaser(pos, kPickupRadius);
        }

        // A Gyro shot: enemy GRUNTA (RAS1 Light Security Flyer) firing
        // one of its laser-type projectiles. The Swatter shares the
        // GRUNTA brain but is AI_robot_no_move (its D3 laser is green,
        // Level 4) -- excluded. Super GRUNTA fires missile_pod, not in
        // the type list. Stock levels are excluded by IsD3Level.
        private static bool IsBotRedLaserShot(Projectile proj, GameObject owner, ProjTeam team)
        {
            try
            {
                if (proj == null || owner == null || team != ProjTeam.ENEMY)
                    return false;
                if (proj.m_type != ProjPrefab.proj_beam &&
                    proj.m_type != ProjPrefab.proj_enemy_vulcan &&
                    proj.m_type != ProjPrefab.proj_impulse)
                    return false;
                if (!IsD3Level())
                    return false;
                Robot robot = owner.GetComponent<Robot>();
                if (robot == null)
                    robot = owner.GetComponentInParent<Robot>();
                if (robot == null)
                    return false;
                return robot.robot_type == EnemyType.GRUNTA &&
                       !robot.AI_robot_no_move;
            }
            catch
            {
                return false;
            }
        }

        // Red clone of a source material, colour set red on whichever
        // properties the shader exposes. Two material families:
        //  - Stock laser shader (laser_projectile4/5, enemy vulcan /
        //    impulse quads): the visible colour is _CoreColor +
        //    _TintColor (enemy vulcan core is orange-yellow at
        //    _CoreStrength 89) and _MainTex is the streak SHAPE. The
        //    Dec 11 build set only _TintColor and dropped the texture,
        //    leaving a big untextured orange-yellow blob (flight
        //    Dec 11 ~11:24). Set the core red, keep the streak.
        //  - Albedo-style materials (poc D3 bolt body, Standard
        //    shader): a blue body texture multiplied by red goes dark,
        //    so the texture is dropped and _Color/_EmissionColor carry
        //    the red.
        private static Material RedClone(Material src)
        {
            if (src == null) return null;
            int id = src.GetInstanceID();
            Material clone;
            if (s_redMatCache.TryGetValue(id, out clone) && clone != null)
                return clone;
            clone = new Material(src);
            Color red = new Color(1.0f, 0.08f, 0.05f, 1.0f);
            if (clone.HasProperty("_CoreColor"))
            {
                clone.SetColor("_CoreColor", red);
            }
            else if (clone.HasProperty("_MainTex"))
            {
                clone.SetTexture("_MainTex", null);
            }
            if (clone.HasProperty("_Color"))
                clone.SetColor("_Color", red);
            if (clone.HasProperty("_EmissionColor"))
                clone.SetColor("_EmissionColor", red);
            if (clone.HasProperty("_TintColor"))
                clone.SetColor("_TintColor", red);
            s_redMatCache[id] = clone;
            return clone;
        }

        // Tint every renderer on the projectile red, remembering the
        // originals so a later non-GRUNTA shot from the same pool slot
        // can restore them. For proj_impulse the D3 bolt mesh is used
        // (same shape as the player's bolt, red materials).
        private static void ApplyBotRedVisual(Projectile proj)
        {
            try
            {
                if (proj.m_type == ProjPrefab.proj_impulse &&
                    s_blueMesh != null && s_blueMaterials != null)
                {
                    Material[] redMats = new Material[s_blueMaterials.Length];
                    for (int i = 0; i < redMats.Length; i++)
                        redMats[i] = RedClone(s_blueMaterials[i]);
                    int qh;
                    ApplyD3BoltVisual(proj.gameObject, s_blueMesh, redMats, false, out qh);
                }
                int instId = proj.GetInstanceID();
                if (!s_origMats.ContainsKey(instId))
                {
                    List<KeyValuePair<MeshRenderer, Material[]>> orig =
                        new List<KeyValuePair<MeshRenderer, Material[]>>();
                    foreach (MeshRenderer mr in proj.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        if (mr != null)
                            orig.Add(new KeyValuePair<MeshRenderer, Material[]>(mr, mr.sharedMaterials));
                    }
                    s_origMats[instId] = orig;
                }
                foreach (MeshRenderer mr in proj.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (mr == null) continue;
                    Material[] cur = mr.sharedMaterials;
                    Material[] red = new Material[cur.Length];
                    for (int i = 0; i < cur.Length; i++)
                        red[i] = RedClone(cur[i]);
                    mr.sharedMaterials = red;
                }
                if (proj.c_light != null)
                    proj.c_light.color = new Color(1.0f, 0.1f, 0.05f);
                TintTrail(proj, new Color(1.0f, 0.1f, 0.05f));
                if (!s_botRedLogged)
                {
                    s_botRedLogged = true;
                    Debug.Log(kTag + " bot red laser: GRUNTA " + proj.m_type +
                        " bolt tinted red, fire sound laser1");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ApplyBotRedVisual failed (fail open): " + ex.Message);
            }
        }

        // Restore a pooled projectile's original materials (a Swatter
        // or player shot reusing a slot a Gyro reddened).
        private static void RestoreOrigMats(Projectile proj)
        {
            try
            {
                List<KeyValuePair<MeshRenderer, Material[]>> orig;
                if (!s_origMats.TryGetValue(proj.GetInstanceID(), out orig))
                    return;
                foreach (KeyValuePair<MeshRenderer, Material[]> kv in orig)
                {
                    if (kv.Key != null)
                        kv.Key.sharedMaterials = kv.Value;
                }
                s_origMats.Remove(proj.GetInstanceID());
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " RestoreOrigMats failed (fail open): " + ex.Message);
            }
        }

        // The cue Fire will actually play for this shot. proj_impulse:
        // Fire sets weapon_impulse_lvl2a at LEVEL_2A, else
        // weapon_impulse_lvl0 (decompile Projectile.Fire). proj_beam:
        // LEVEL_2B sets weapon_lancer_lvl2b, else the prefab's
        // m_firing_sfx stands. proj_enemy_vulcan: prefab m_firing_sfx.
        private static SFXCue BotFireCue(Projectile proj, WeaponUnlock lvl)
        {
            if (proj.m_type == ProjPrefab.proj_impulse)
                return lvl == WeaponUnlock.LEVEL_2A
                    ? SFXCue.weapon_impulse_lvl2a
                    : SFXCue.weapon_impulse_lvl0;
            if (proj.m_type == ProjPrefab.proj_beam &&
                lvl == WeaponUnlock.LEVEL_2B)
                return SFXCue.weapon_lancer_lvl2b;
            return proj.m_firing_sfx;
        }

        // Prefix half of the bot fire sound: install the D3 laser1 clip
        // into every SoundEffect slot the firing cue reads (cue_data is
        // public; the slots are whatever the preset says, no guessing),
        // capturing the originals for the Postfix restore. The sound
        // plays inside Fire, so the swap must bracket it. Restoring
        // after Fire cannot affect the already-started AudioSource.
        private static void SwapBotCueToLaser1(Projectile proj, WeaponUnlock lvl)
        {
            try
            {
                s_cueCapture = null;
                if (s_d3FireClip == null)
                {
                    LoadAssets();
                    if (s_d3FireClip == null) return;
                }
                AudioClip[] arr = SoundEffectsArray();
                if (arr == null) return;
                SFXCue cue = BotFireCue(proj, lvl);
                if (cue == SFXCue.none) return;
                if (SFXCueManager.cue_data == null ||
                    (int)cue >= SFXCueManager.cue_data.Count)
                    return;
                SFXCueData data = SFXCueManager.cue_data[(int)cue];
                if (data == null) return;
                List<KeyValuePair<int, AudioClip>> capture =
                    new List<KeyValuePair<int, AudioClip>>();
                for (int i = 0; i < data.num_layers && i < data.layers.Length; i++)
                {
                    SFXCueLayer layer = data.layers[i];
                    if (layer == null) continue;
                    for (int j = 0; j < layer.num_elements && j < layer.elements.Length; j++)
                    {
                        SFXCueElement el = layer.elements[j];
                        if (el == null) continue;
                        int slot = (int)el.effect;
                        if (slot < 0 || slot >= arr.Length) continue;
                        bool seen = false;
                        foreach (KeyValuePair<int, AudioClip> kv in capture)
                            if (kv.Key == slot) { seen = true; break; }
                        if (!seen)
                            capture.Add(new KeyValuePair<int, AudioClip>(slot, arr[slot]));
                        arr[slot] = s_d3FireClip;
                    }
                }
                if (capture.Count > 0)
                    s_cueCapture = capture;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SwapBotCueToLaser1 failed (fail open): " + ex.Message);
            }
        }

        private static void RestoreBotCue()
        {
            try
            {
                if (s_cueCapture == null) return;
                AudioClip[] arr = SoundEffectsArray();
                if (arr != null)
                {
                    foreach (KeyValuePair<int, AudioClip> kv in s_cueCapture)
                    {
                        if (kv.Key >= 0 && kv.Key < arr.Length)
                            arr[kv.Key] = kv.Value;
                    }
                }
                s_cueCapture = null;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " RestoreBotCue failed (fail open): " + ex.Message);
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
                    if (s_d3SuperClip == null)
                        s_d3SuperClip = bundle.LoadAsset<AudioClip>("WpnSuperLaserC");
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
                    " super=" + (s_d3SuperClip != null) +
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

        // Write one clip into all seven laser fire slots (416-422) and
        // record the tier it belongs to. Captures the stock clips on first
        // use (before the first D3 write). The slot writes use the
        // kSlot* consts, so the ordinals are ldc.i4 constants in this
        // method's IL -- the verifier asserts 416-422 present, 173/175
        // absent (the check the rework verifier missed).
        private static void InstallFireClip(AudioClip clip, int tier)
        {
            AudioClip[] arr = SoundEffectsArray();
            if (arr == null || clip == null) return;
            if (s_stockFireClips == null)
            {
                s_stockFireClips = new AudioClip[]
                {
                    arr[kSlotHigh1], arr[kSlotHigh2], arr[kSlotHigh3],
                    arr[kSlotLow1], arr[kSlotLow2], arr[kSlotLow3],
                    arr[kSlotMid],
                };
            }
            arr[kSlotHigh1] = clip;
            arr[kSlotHigh2] = clip;
            arr[kSlotHigh3] = clip;
            arr[kSlotLow1] = clip;
            arr[kSlotLow2] = clip;
            arr[kSlotLow3] = clip;
            arr[kSlotMid] = clip;
            s_soundTier = tier;
        }

        private static void SwapFireSound(bool toD3)
        {
            try
            {
                if (toD3)
                {
                    // Level load: the player starts at LEVEL_0 (blue laser).
                    if (s_d3FireClip != null)
                    {
                        InstallFireClip(s_d3FireClip, 0);
                        Debug.Log(kTag + " fire sound swapped to D3 laser1.wav (SoundEffect 416-422)");
                    }
                    else
                    {
                        Debug.Log(kTag + " fire sound NOT swapped: D3 clip is null");
                    }
                }
                else
                {
                    // Another level: restore the captured stock clips.
                    AudioClip[] arr = SoundEffectsArray();
                    if (arr != null && s_stockFireClips != null)
                    {
                        arr[kSlotHigh1] = s_stockFireClips[0];
                        arr[kSlotHigh2] = s_stockFireClips[1];
                        arr[kSlotHigh3] = s_stockFireClips[2];
                        arr[kSlotLow1] = s_stockFireClips[3];
                        arr[kSlotLow2] = s_stockFireClips[4];
                        arr[kSlotLow3] = s_stockFireClips[5];
                        arr[kSlotMid] = s_stockFireClips[6];
                    }
                    s_soundTier = -1;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SwapFireSound failed (fail open): " + ex.Message);
            }
        }

        // Per-tier fire sound (called from ProjectileFirePatch.Postfix when
        // the tier changes): LEVEL_0 -> laser1.wav, LEVEL_1+ ->
        // WpnSuperLaserC.wav. Both cues share slots 416/417/418/422, so the
        // array must be re-swapped when the tier changes. Only the
        // tier-change check runs per shot (cheap int compare); the array
        // write + log run once per tier. The first shot after the R88
        // pickup still plays the old tier's sound (the postfix runs after
        // Fire plays it); every shot after plays the new one.
        private static void SwapFireSoundForTier(WeaponUnlock lvl)
        {
            try
            {
                int tier = (int)lvl;
                if (tier == s_soundTier) return;
                AudioClip clip = IsYellow(lvl) ? s_d3SuperClip : s_d3FireClip;
                if (clip == null) clip = s_d3FireClip; // Super clip missing: fall back to laser1
                if (clip == null) return;
                InstallFireClip(clip, tier);
                Debug.Log(kTag + " fire sound swap: level=" + lvl + " clip=" + clip.name);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SwapFireSoundForTier failed (fail open): " + ex.Message);
            }
        }

        // Swap EVERY MeshFilter/MeshRenderer under a root to the given
        // mesh/materials (includeInactive: the Dec 9 swap took only the
        // first component and missed the rendered bolt). Returns the
        // number of MeshFilters swapped. Used ONLY by SwapPickupMesh
        // (the single-mesh Item); the bolt uses ApplyD3BoltVisual,
        // which hides the stock cross-quads and resets _mesh.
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
        // Apply the D3 bolt visual to a proj_impulse root (prefab or
        // fired instance). Stock proj_impulse carries the bolt in three
        // children: _quad1/_quad2 (perpendicular cross-quads, 90-degree
        // Y rotation, scale (4, 0.2, 1)) and _mesh (core001, 90-degree
        // Y, scale (20, 0.4, 0.4)). The D3 bolt is Z-oriented at true
        // size, so putting it into all three children unmodified made
        // the 1.87 m starburst. Here the two quads are hidden and
        // _mesh is reset to identity (pos 0, rot identity, scale 1),
        // so the bolt renders at its true 1.87 m x 0.144 m. `shared`
        // selects sharedMesh/sharedMaterials (prefab) vs mesh/materials
        // (fired instance). Returns the _mesh Transform (null if not
        // found) and sets quadsHidden to the number of quads hidden.
        // Stock transforms are captured ONCE, before the first
        // modification, so RestoreStockBoltVisual is exact.
        private static Transform ApplyD3BoltVisual(GameObject root, Mesh mesh, Material[] mats, bool shared, out int quadsHidden)
        {
            quadsHidden = 0;
            if (root == null || mesh == null || mats == null) return null;
            try
            {
                Transform meshTr = root.transform.Find("_mesh");
                if (meshTr == null) return null;
                Transform q1 = root.transform.Find("_quad1");
                Transform q2 = root.transform.Find("_quad2");
                if (!s_stockCaptured)
                {
                    s_stockMeshPos = meshTr.localPosition;
                    s_stockMeshRot = meshTr.localRotation;
                    s_stockMeshScale = meshTr.localScale;
                    MeshFilter mf0 = meshTr.GetComponent<MeshFilter>();
                    MeshRenderer mr0 = meshTr.GetComponent<MeshRenderer>();
                    if (mf0 != null) s_stockMeshSharedMesh = mf0.sharedMesh;
                    if (mr0 != null) s_stockMeshSharedMats = mr0.sharedMaterials;
                    Light light = root.GetComponentInChildren<Light>(true);
                    if (light != null)
                    {
                        s_stockLightColor = light.color;
                        s_stockLightFound = true;
                    }
                    s_stockCaptured = true;
                }
                if (q1 != null && q1.gameObject.activeSelf) { q1.gameObject.SetActive(false); quadsHidden++; }
                if (q2 != null && q2.gameObject.activeSelf) { q2.gameObject.SetActive(false); quadsHidden++; }
                meshTr.localPosition = Vector3.zero;
                meshTr.localRotation = Quaternion.identity;
                meshTr.localScale = Vector3.one;
                MeshFilter mf = meshTr.GetComponent<MeshFilter>();
                MeshRenderer mr = meshTr.GetComponent<MeshRenderer>();
                if (mf != null)
                {
                    if (shared) mf.sharedMesh = mesh; else mf.mesh = mesh;
                }
                if (mr != null)
                {
                    if (shared) mr.sharedMaterials = mats; else mr.materials = mats;
                }
                return meshTr;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ApplyD3BoltVisual failed (fail open): " + ex.Message);
                return null;
            }
        }

        // Restore the stock proj_impulse visual on a root (prefab or
        // fired instance): re-enable the cross-quads, restore _mesh's
        // captured transform/mesh/materials, and restore the light
        // colour. No-op if stock was never captured.
        private static void RestoreStockBoltVisual(GameObject root, bool shared)
        {
            if (root == null || !s_stockCaptured) return;
            try
            {
                Transform meshTr = root.transform.Find("_mesh");
                Transform q1 = root.transform.Find("_quad1");
                Transform q2 = root.transform.Find("_quad2");
                if (q1 != null && !q1.gameObject.activeSelf) q1.gameObject.SetActive(true);
                if (q2 != null && !q2.gameObject.activeSelf) q2.gameObject.SetActive(true);
                if (meshTr != null)
                {
                    meshTr.localPosition = s_stockMeshPos;
                    meshTr.localRotation = s_stockMeshRot;
                    meshTr.localScale = s_stockMeshScale;
                    MeshFilter mf = meshTr.GetComponent<MeshFilter>();
                    MeshRenderer mr = meshTr.GetComponent<MeshRenderer>();
                    if (mf != null && s_stockMeshSharedMesh != null)
                    {
                        if (shared) mf.sharedMesh = s_stockMeshSharedMesh; else mf.mesh = s_stockMeshSharedMesh;
                    }
                    if (mr != null && s_stockMeshSharedMats != null)
                    {
                        if (shared) mr.sharedMaterials = s_stockMeshSharedMats; else mr.materials = s_stockMeshSharedMats;
                    }
                }
                if (s_stockLightFound)
                {
                    Light light = root.GetComponentInChildren<Light>(true);
                    if (light != null) light.color = s_stockLightColor;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " RestoreStockBoltVisual failed (fail open): " + ex.Message);
            }
        }

        // Re-colour the projectile's trail emitter to match the bolt
        // (stock trail_impulse / trail_impulse_strong is hardcoded
        // blue). m_trail_effect_pe is a private ParticleElement; its
        // public SetParticleStartColor(Color) re-colours the trail.
        // Fail-open: if the field is missing, the trail stays blue.
        private static ParticleElement TrailElement(Projectile proj)
        {
            if (!s_trailFieldResolved)
            {
                s_trailField = typeof(Projectile).GetField("m_trail_effect_pe",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                s_trailFieldResolved = true;
            }
            if (s_trailField == null || proj == null) return null;
            return s_trailField.GetValue(proj) as ParticleElement;
        }

        private static ParticleSystem[] TrailSystems(ParticleElement pe)
        {
            FieldInfo f = typeof(ParticleElement).GetField("c_ps",
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (f == null) return null;
            return f.GetValue(pe) as ParticleSystem[];
        }

        private static void TintTrail(Projectile proj, Color color)
        {
            try
            {
                ParticleElement pe = TrailElement(proj);
                if (pe == null) return;
                // Capture the stock start-colours before the first
                // tint of this pooled element, so the off-level
                // restore below is exact (Phase 3: trail tint was
                // the one visual never restored).
                int id = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(pe);
                if (!s_trailOrig.ContainsKey(id))
                {
                    ParticleSystem[] ps = TrailSystems(pe);
                    if (ps != null)
                    {
                        ParticleSystem.MinMaxGradient[] orig =
                            new ParticleSystem.MinMaxGradient[ps.Length];
                        for (int i = 0; i < ps.Length; i++)
                            orig[i] = ps[i].main.startColor;
                        s_trailOrig[id] = orig;
                    }
                }
                pe.SetParticleStartColor(color);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " TintTrail failed (fail open): " + ex.Message);
            }
        }

        // Restore a projectile trail's captured stock start-colours.
        // No-op when this element was never tinted by us.
        private static void RestoreTrail(Projectile proj)
        {
            try
            {
                ParticleElement pe = TrailElement(proj);
                if (pe == null) return;
                int id = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(pe);
                ParticleSystem.MinMaxGradient[] orig;
                if (!s_trailOrig.TryGetValue(id, out orig)) return;
                ParticleSystem[] ps = TrailSystems(pe);
                if (ps != null)
                {
                    int n = Math.Min(ps.Length, orig.Length);
                    for (int i = 0; i < n; i++)
                    {
                        ParticleSystem.MainModule main = ps[i].main;
                        main.startColor = orig[i];
                    }
                }
                s_trailOrig.Remove(id);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " RestoreTrail failed (fail open): " + ex.Message);
            }
        }


        // Swap the Super Laser pickup's meshes to the D3 Super Laser
        // POWERUP ITEM model (not a bolt). The Item's visible meshes live
        // under m_mesh_normal / m_mesh_super. Typed-then-nearest
        // (contract section 3): the item must be WEAPON_REFLEX (the
        // runtime type the converter emits the Super Laser as) AND
        // sit within kPickupRadius of a sidecar super_laser record
        // -- radius-only matching could swap a neighbouring pickup
        // on a level with tight powerup spacing. No sidecar / no
        // super_laser record = no swap, stock item model.
        private static void SwapPickupMesh()
        {
            try
            {
                if (s_itemMesh == null || s_itemMaterials == null) return;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.SuperLaserCount == 0) return;
                int swapped = 0;
                foreach (Item item in UnityEngine.Object.FindObjectsOfType<Item>())
                {
                    if (item == null || item.c_transform == null) continue;
                    if (item.m_type != ItemType.WEAPON_REFLEX) continue;
                    if (!IsSuperLaserPickup(data, item.c_transform.position))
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
        // covered. Uses ApplyD3BoltVisual / RestoreStockBoltVisual (hide
        // the stock cross-quads, reset _mesh) -- NOT SwapAllMeshes,
        // which put the Z-bolt into all three stretched children.
        // Logs a one-time diagnostic with the counts.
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
                    int qh;
                    if (mesh != null)
                        ApplyD3BoltVisual(prefab, mesh, mats, true, out qh);
                    else
                        RestoreStockBoltVisual(prefab, true);
                }
                int pooled = 0;
                if (ProjectileManager.proj_list != null && idx < ProjectileManager.proj_list.Length &&
                    ProjectileManager.proj_list[idx] != null)
                {
                    foreach (ProjElement pe in ProjectileManager.proj_list[idx])
                    {
                        if (pe == null || pe.c_proj == null) continue;
                        if (mesh != null)
                        {
                            int qh;
                            if (ApplyD3BoltVisual(pe.c_proj.gameObject, mesh, mats, false, out qh) != null)
                                pooled++;
                        }
                        else
                        {
                            RestoreStockBoltVisual(pe.c_proj.gameObject, false);
                            RestoreTrail(pe.c_proj);
                            pooled++;
                        }
                    }
                }
                if (!s_prefabDiagLogged)
                {
                    s_prefabDiagLogged = true;
                    Debug.Log(kTag + " prefab+pooled swap: mesh=" + (mesh != null ? mesh.name : "STOCK") +
                        " pooledMeshes=" + pooled);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SwapPrefabAndPooled failed (fail open): " + ex.Message);
            }
        }

        // Install the full D3 laser for a D3 level load (assets
        // while the bundle is loaded, pickup mesh, fire sound,
        // bolt prefab/pooled). Idempotent: safe to re-run.
        private static void ApplyD3OnLoad()
        {
            if (LoadAssets())
            {
                SwapPickupMesh();
                SwapFireSound(true);
                // Starting level is LEVEL_0 (blue).
                SwapPrefabAndPooled(s_blueMesh, s_blueMaterials);
            }
            s_lifecycleKnown = true;
            s_lifecycleD3Applied = true;
        }

        // Restore stock everywhere for a non-D3 level load: stock
        // fire sound, stock bolt prefab/pooled meshes + trails,
        // and drop the cached D3 assets (pooled projectiles also
        // restore themselves on their next fire).
        private static void RestoreStockOnLoad()
        {
            SwapFireSound(false);
            SwapPrefabAndPooled(null, null);
            s_blueMesh = null;
            s_blueMaterials = null;
            s_yellowMesh = null;
            s_yellowMaterials = null;
            s_itemMesh = null;
            s_itemMaterials = null;
            s_d3FireClip = null;
            s_d3SuperClip = null;
            s_d3HitClip = null;
            s_soundTier = -1;
            s_loaded = false;
            s_prefabDiagLogged = false;
            s_boltLoggedLevel = -1;
            s_botRedLogged = false;
            s_cueCapture = null;
            s_trailOrig.Clear();
            s_lifecycleKnown = true;
            s_lifecycleD3Applied = false;
        }

        // The single level-load lifecycle entry (Phase 3).
        // authoritative=true from PostLoadCleanup (add-on loads:
        // full install for whichever level this is, while the poc
        // bundle is still loaded). authoritative=false from
        // StartLevel (EVERY load incl. stock, which never runs
        // PostLoadCleanup): acts only on a state mismatch -- see
        // LifecycleDecision. This is the audit section 4 fix
        // (stock level after a D3 level gets the stock laser sound
        // back) plus the loader-timing hardening (a transient
        // sidecar miss at PostLoadCleanup applies at StartLevel).
        private static void OnLevelLoad(bool authoritative, string source)
        {
            bool isD3 = IsD3Level();
            int decision = LifecycleDecision(s_lifecycleKnown,
                s_lifecycleD3Applied, isD3, authoritative);
            if (decision == 0)
                return;
            if (!authoritative)
                Debug.Log(kTag + " " + source + " lifecycle: " +
                    (decision > 0
                        ? "D3 level with stock laser installed -- applying D3 laser (PostLoadCleanup apply missed or transient)"
                        : "non-D3 level with D3 laser installed -- restoring stock laser sound/bolt/trail"));
            if (decision > 0)
                ApplyD3OnLoad();
            else
                RestoreStockOnLoad();
        }

        // Level load (add-on): load the poc laser assets (while
        // the bundle is still loaded), swap the pickup mesh + the
        // fire sound + the bolt prefab/pooled instances on a D3
        // level, restore stock on any other add-on level.
        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixLaser)]
        public static class PostLoadCleanupPatch
        {
            public static void Prefix()
            {
                try
                {
                    OnLevelLoad(true, "PostLoadCleanup");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " PostLoadCleanup prefix failed (fail open): " + ex.Message);
                }
            }
        }

        // Level load (every level, stock included): the lifecycle
        // re-check that PostLoadCleanup cannot provide on stock
        // loads. First StartLevel postfix in the pipeline
        // (LevelLifecycle), so the stock restore lands before any
        // other consumer runs. No-op when the installed state
        // already matches the level (normal D3 load, respawn).
        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelLaser)]
        public static class StartLevelPatch
        {
            public static void Postfix()
            {
                try
                {
                    OnLevelLoad(false, "StartLevel");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " StartLevel postfix failed (fail open): " + ex.Message);
                }
            }
        }

        // Bolt visual: every Impulse shot on our level wears the D3 laser
        // mesh/materials for its level (LEVEL_0 blue, LEVEL_1+ yellow).
        // Off-level, a pooled projectile that still wears a D3 mesh is
        // restored to stock. Uses ApplyD3BoltVisual (hides the stock
        // cross-quads, resets _mesh to identity) -- NOT SwapAllMeshes,
        // which put the Z-bolt into all three stretched children and
        // made the starburst. The bolt light and trail are tinted to
        // match the tier, and the "bolt swap" log fires once per tier.
        [HarmonyPatch(typeof(Projectile), "Fire")]
        public static class ProjectileFirePatch
        {
            // Bot red laser sound: bracket Fire with the cue-slot swap
            // (the sound plays inside Fire). Owner/team are Fire's own
            // parameters, bound by name.
            public static void Prefix(Projectile __instance, GameObject owner,
                ProjTeam team, WeaponUnlock upgrade_lvl)
            {
                try
                {
                    // Battery shots that own their look/sound
                    // (Gyro red, Orbot purple/microwave, Squid
                    // plasma, Swatter green) are BotWeapons'
                    // alone: no cue double-swap. The GRUNTA
                    // red + laser1 branch below is the
                    // no-sidecar/inactive fallback (Wave 1B).
                    if (BotWeapons.DrivenShotOwnsLook(owner))
                        return;
                    if (IsBotRedLaserShot(__instance, owner, team))
                        SwapBotCueToLaser1(__instance, upgrade_lvl);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " Projectile.Fire prefix failed (fail open): " + ex.Message);
                }
            }

            public static void Postfix(Projectile __instance, GameObject owner,
                ProjTeam team, WeaponUnlock upgrade_lvl)
            {
                try
                {
                    // See Prefix: tinted/clipped battery shots
                    // are BotWeapons' alone -- in particular the
                    // pool-restore branch below must not
                    // overwrite a purple/plasma tint with
                    // captured stock materials.
                    if (BotWeapons.DrivenShotOwnsLook(owner))
                        return;
                    // Bot red laser: restore the cue slots, tint the bolt
                    // red, and skip the player-laser logic entirely.
                    if (IsBotRedLaserShot(__instance, owner, team))
                    {
                        RestoreBotCue();
                        if (s_d3FireClip == null)
                            LoadAssets();
                        ApplyBotRedVisual(__instance);
                        return;
                    }
                    // A non-Gyro beam/vulcan shot reusing a reddened pool
                    // slot (Swatter, player Lancer): restore originals.
                    if (__instance != null &&
                        (__instance.m_type == ProjPrefab.proj_beam ||
                         __instance.m_type == ProjPrefab.proj_enemy_vulcan))
                    {
                        RestoreOrigMats(__instance);
                        RestoreTrail(__instance);
                        return;
                    }
                    if (__instance == null || __instance.m_type != ProjPrefab.proj_impulse)
                        return;
                    if (!IsOurLevel())
                    {
                        // Pooled projectile still wearing a D3 mesh /
                        // trail tint on another level: restore stock
                        // (bolt, light colour, trail start-colours).
                        RestoreStockBoltVisual(__instance.gameObject, false);
                        RestoreTrail(__instance);
                        return;
                    }
                    bool yellow = IsYellow(upgrade_lvl);
                    Mesh mesh = yellow ? s_yellowMesh : s_blueMesh;
                    Material[] mats = yellow ? s_yellowMaterials : s_blueMaterials;
                    if (mesh == null || mats == null)
                    {
                        // Level-load hook missed (or bundle not ready):
                        // try once to load, then give up for this shot.
                        if (!LoadAssets()) return;
                        mesh = yellow ? s_yellowMesh : s_blueMesh;
                        mats = yellow ? s_yellowMaterials : s_blueMaterials;
                        if (mesh == null || mats == null) return;
                    }
                    // Per-tier fire sound: re-swap the array when the tier
                    // changes (LEVEL_0 -> laser1, LEVEL_1+ -> Super Laser).
                    // Runs after the clips are loaded (above) and before the
                    // bolt visual, so the sound swaps even if the visual
                    // fails on this shot.
                    SwapFireSoundForTier(upgrade_lvl);
                    int quadsHidden;
                    Transform meshTr = ApplyD3BoltVisual(__instance.gameObject, mesh, mats, false, out quadsHidden);
                    if (meshTr == null) return;
                    Color boltColor = yellow ? new Color(1.0f, 0.95f, 0.25f) : new Color(0.25f, 0.45f, 1.0f);
                    if (__instance.c_light != null)
                        __instance.c_light.color = boltColor;
                    TintTrail(__instance, boltColor);
                    if ((int)upgrade_lvl != s_boltLoggedLevel)
                    {
                        s_boltLoggedLevel = (int)upgrade_lvl;
                        Debug.Log(kTag + " bolt swap: level=" + upgrade_lvl +
                            " mesh=" + mesh.name +
                            " submeshes=" + mesh.subMeshCount + " mats=" + mats.Length +
                            " meshLocalScale=" + meshTr.localScale +
                            " meshLocalRot=" + meshTr.localRotation.eulerAngles +
                            " quadsHidden=" + quadsHidden);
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
