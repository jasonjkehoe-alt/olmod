using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 player secondaries identity core (Dec 16, 2026).
    // Jason: "all the missiles are still overload missiles.
    // I guess we need to convert those over to Descent 3 and
    // their images as well."
    //
    // 10 D3 secondaries (weapon.h MAX_SECONDARY_WEAPONS 10,
    // ship weapons 10-19) on 8 Overload MissileType carriers,
    // mirroring the primaries identity layer: Homing/Guided
    // share HUNTER, Impact Mortar/Napalm Rocket share
    // TIMEBOMB; cycling walks D3 identities so a shared
    // carrier toggles. Carrier map is sidecar data
    // (player_secondaries[]), behaviour numbers are the D3
    // weapon page; this file carries no D3 constants.
    //
    // Fire path: stock MaybeFireMissile fires the carrier
    // (its blast/spawn/vortex/mine behaviour is the carrier
    // class the identity was mapped to), then the
    // Projectile.Fire postfix grafts the real D3 flight
    // model (stock carrier hidden whole, gate 6), page
    // light (gate 5), D3 damage/speed/life/homing, and
    // submunition count/type (Smart homers, Frag particles,
    // Napalm blobs). Guided missiles steer at the player's
    // aim in Tick (D3 PF_GUIDED). Pickup items wear the D3
    // pickup model; HUD name carries D3 name + exact ammo;
    // HUD/icon textures preload from poc (tex_<key>_hud /
    // tex_<key>_icon) for the cockpit HUD consumer.
    //
    // Named approximations (earmarks, flight-tunable):
    // blast radius is the carrier's (no radius field on
    // Projectile; D3 explode_size_m rides the sidecar for
    // the record), explosion art is the D3 explode_image
    // set staged in poc (Dec 21 2026 D3WeaponExplosion;
    // smoke trail rsa consumed Dec 22 class 11 via
    // D3WeaponTrail, five smoke identities),
    // Smart burst is capped to the D3 spawn_count with
    // spawn-page numbers (Dec 29; stock Nova pattern
    // spawns 15/18 minis); Cyclone/Mega/Impact spawn
    // is the carrier's hard-coded pattern (Explode() spawns
    // by prefab type only; m_spawn_proj_* is never read),
    // homing strength is the primaries named tuning, mines
    // (ProxMine/Betty/Seeker) are countermeasures, not
    // secondary identities -- Gunboy covers that slot.
    //
    // Gate: SP addon level with player_secondaries[].
    // Absent/refused/older sidecar = stock missiles whole.
    // MP untouched. Poc assets preload in PostLoadCleanup
    // Prefix (Dec 14 lesson); missing assets log loud and
    // fail open to the stock visual, never silent.
    internal static class PlayerSecondaries
    {
        private const string kTag = "[D3Missiles]";
        private const string kVisualName = "D3MissileVisual";
        internal const float kGateRadius = 2.0f;
        private const float kEnforceSeconds = 10f;

        private static bool s_active;
        private static D3Sidecar.SidecarData s_data;
        private static readonly bool[] s_owned = new bool[10];
        private static readonly int[] s_ammo = new int[10];
        private static readonly int[] s_step = new int[10];
        private static int s_selected = -1;
        private static int s_pendingIdentity = -1;
        private static int s_firedIdentity = -1;
        // Dec 30 2026 duplicate suppression (Jason museum:
        // Homing double-fired Overload + D3, Cyclone left
        // purple pod residue): stock HUNTER fires a pair
        // and MISSILE_POD a volley inside one
        // MaybeFireMissile call; only the first shot was
        // grafted, the rest flew stock. One D3 identity =
        // one projectile per trigger (D3 multi-spawn
        // excepted): later player shots in the same
        // MaybeFireMissile window are muted + killed.
        private static bool s_inFireWindow;
        private static int s_suppressedDuplicates;
        private static readonly HashSet<int>
            s_wallExplodeTracked = new HashSet<int>();
        private static float s_enforceUntil;
        private static GameObject s_driver;
        // Cue-swap capture for the in-flight missile shot
        // (Dec 17 2026 audio volumes; BotWeapons pattern).
        private static List<KeyValuePair<int, AudioClip>>
            s_cueCapture;
        private static List<KeyValuePair<SFXCueElement,
            float[]>> s_cueVolCapture;
        private static readonly Dictionary<string, Mesh>
            s_meshes = new Dictionary<string, Mesh>();
        private static readonly Dictionary<string, Material[]>
            s_meshMats = new Dictionary<string, Material[]>();
        private static readonly Dictionary<string, Texture2D>
            s_art = new Dictionary<string, Texture2D>();
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static readonly HashSet<string> s_missLogged =
            new HashSet<string>();
        private static readonly List<Projectile> s_guided =
            new List<Projectile>();
        private static readonly Dictionary<int, float>
            s_guidedSpeed = new Dictionary<int, float>();
        // Spawn-on-explode consumer (Dec 20 2026, Jason:
        // Frag "doesn't work quite right"). Stock
        // Projectile.Explode() hard-codes submunitions by
        // prefab type (devastator/smart/timebomb only) and
        // never reads m_spawn_proj_count/type, so the Frag
        // particles x20 and Napalm Rocket blobs x10 set in
        // ApplyShot never spawned. Worse, Frag rides
        // CREEPER: stock Fire() gives it random torque +
        // rigidbody.drag 0.8 (35 m/s decays to a crawl) and
        // ProcessCollision bounces it off walls (only robot
        // layers explode) -- a proximity mine, not a D3
        // dumbfire fragment missile. Fix, universal by
        // kind: neutralise carrier drag/torque/accel,
        // explode on wall impact, and spawn the D3 spawn
        // page's count/damage/speed/life ourselves on
        // Explode (wall, robot, or lifetime expiry).
        private class SpawnState
        {
            public string Kind;
            public string Name;
            public int Count;
            public float GenericDamage;
            public float SpeedMps;
            public float LifeS;
            public string ArtImage;
            public float SizeM;
            public Player OwnerPlayer;
        }
        private static readonly Dictionary<int, SpawnState>
            s_spawnTracked = new Dictionary<int, SpawnState>();
        // Weapon explosion art (Dec 21 2026): every D3
        // secondary shot tracked by instance id so the
        // Explode postfix can spawn its explode_image
        // set at the burst point.  Removed on Explode;
        // pooled reuse overwrites at ApplyShot.
        private class ExplodeState
        {
            public string Name;
            public string Image;
            public float SizeM;
            public float TimeS;
            // Dec 29 2026 triage splash: D3 weapon-page
            // impact shockwave (damage/radius/time),
            // previously dropped entirely (Concussion
            // 19/6.4m, Homing 20/5.6m delivered 0).
            public float ImpactGenericDamage;
            public float ImpactPlayerDamage;
            public float ImpactSizeM;
            public float ImpactTimeS;
            public float DamageFactor;
            // Dec 30 Black Shark gravity well page fields.
            public float GravityTimeS;
            public float GravitySizeM;
            public float GravityGenericDamage;
            public float GravityPlayerDamage;
            public string Kind;
        }
        private class GravityWell
        {
            public Vector3 Pos;
            public float Until;
            public float RadiusM;
            public float GenericDamage;
            public float PlayerDamage;
            public float TimeS;
            public string Name;
            public string Image;
            public float ExplodeSizeM;
            public float NextArtAt;
            public int PulledRobots;
            public bool PulledPlayer;
        }
        private static readonly List<GravityWell>
            s_gravityWells = new List<GravityWell>();
        // Pure: splash wave fires iff D3 impact radius
        // and some impact damage are carried.
        internal static bool SplashDue(float impactSizeM,
            float impactGeneric, float impactPlayer)
        {
            return impactSizeM > 0f &&
                (impactGeneric > 0f || impactPlayer > 0f);
        }
        internal static float SplashDamage(float impact,
            float factor)
        {
            return impact * factor;
        }
        // Duplicate gate (Dec 30): a player shot inside
        // the MaybeFireMissile window after the D3 main
        // already fired is a stock carrier extra.
        internal static bool IsDuplicateShot(bool inWindow,
            bool mainFired, bool playerTeam)
        {
            return inWindow && mainFired && playerTeam;
        }
        // Black Shark well pull (named tuning accel,
        // D3 radius/time/damage ride the page): strongest
        // at centre, zero at rim, capped so a ship at
        // the rim still feels the suck-in Jason asked
        // for without a teleport snap at centre.
        internal const float kGravityPullMaxMps2 = 42f;
        internal static float GravityPullAccel(float distM,
            float radiusM)
        {
            if (radiusM <= 0f || distM >= radiusM)
                return 0f;
            float frac = 1f - Math.Max(0f, distM) / radiusM;
            return kGravityPullMaxMps2 * (0.25f + 0.75f * frac);
        }
        internal static float GravityDps(float totalDamage,
            float timeS)
        {
            return timeS > 0f ? totalDamage / timeS : 0f;
        }
        // Swarm body scale: D3 Swarm size_m 1.0 vs Cyclone
        // main size 2.3598 (sidecar pages); interim body
        // is the real D3 Cyclone mesh at Swarm size until
        // swarm.OOF reaches poc (named earmark).
        internal static float SwarmBodyScale(float swarmSizeM,
            float mainSizeM)
        {
            return mainSizeM > 0f && swarmSizeM > 0f
                ? swarmSizeM / mainSizeM : 0.42f;
        }
        private static readonly Dictionary<int, ExplodeState>
            s_explodeTracked =
                new Dictionary<int, ExplodeState>();
        private static SpawnState s_pendingSpawn;
        private static bool s_spawnLogged;
        // Smart burst cap (Dec 29 2026): carrier instance
        // -> D3 spawn_count, armed in the Explode prefix
        // (minis fire synchronously inside stock Explode,
        // before any postfix). Kept minis get the spawn
        // page; extras over the cap are killed trail-first.
        private static readonly Dictionary<int, int>
            s_smartCarriers = new Dictionary<int, int>();
        private static int s_smartBurstRemaining;
        private static float s_smartBurstUntil;
        private static int s_smartBurstKept;
        private static int s_smartBurstKilled;

        private class OrigLight
        {
            public Color Color;
            public float Range;
            public float Intensity;
        }
        private static readonly Dictionary<int, OrigLight>
            s_origLights = new Dictionary<int, OrigLight>();

        // ---- pure decisions (offline-verifier driven) ----

        // D3 pickup grant: pool after grant; accepted=false
        // when already owned and pool full (item stays).
        internal static int GrantDecision(bool owned, int pool,
            int maxAmmo, int ammoCount, out bool accepted)
        {
            int grant = Math.Max(0, ammoCount);
            int capped = maxAmmo > 0
                ? Math.Min(maxAmmo, pool + grant)
                : pool + grant;
            accepted = !owned || capped > pool;
            return capped;
        }

        // Identity cycle: next owned identity with ammo,
        // D3 index order (shared carrier toggles naturally).
        internal static int CycleNext(bool[] owned, int[] ammo,
            int current, bool prev)
        {
            for (int step = 1; step <= 10; step++)
            {
                int idx = ((current + (prev ? -step : step))
                    % 10 + 10) % 10;
                if (owned[idx] && ammo[idx] > 0)
                    return idx;
            }
            return current;
        }

        // Save/death re-derivation (primaries rule): owned
        // when a placed pickup is absent (collected), or no
        // pickup placed but carrier unlocked in the save.
        internal static bool DeriveOwned(int placed, int present,
            bool carrierUnlockedInSave)
        {
            if (placed > 0)
                return present < placed;
            return carrierUnlockedInSave;
        }

        // Pickup visual key (Dec 16, 2026 missile packs):
        // a placed pickup whose D3 name is the identity's
        // pack generic (4packConc etc, sidecar pickup_pack)
        // wears the pack model; anything else the single.
        // Pure decision, offline-verifier driven.
        internal static string PickupVisualKey(
            D3Sidecar.PlayerSecondaryRecord sec, string d3Name)
        {
            if (sec == null)
                return null;
            if (!string.IsNullOrEmpty(
                    sec.PickupPackGeneric) &&
                !string.IsNullOrEmpty(
                    sec.PickupPackItemMeshKey) &&
                string.Equals(d3Name,
                    sec.PickupPackGeneric,
                    StringComparison.OrdinalIgnoreCase))
                return sec.PickupPackItemMeshKey;
            return sec.MeshKey + "_item";
        }

        // Which kinds get the D3 spawn consumer: kinds whose
        // carrier has no hard-coded Explode spawn matching
        // the D3 spawn page. Smart (nova pattern), Cyclone
        // (pod swarm), Mega (devastator minis) and Impact
        // Mortar (timebomb blast) keep carrier behaviour,
        // named earmark in the header.
        internal static bool SpawnConsumerKind(string kind)
        {
            // Cyclone added Dec 28 unit3: shared
            // D3Cyclone consumer spawns Swarm x6 on
            // timeout both sides (carrier MISSILE_POD
            // spawns nothing). Smart/Mega/Impact keep
            // carrier behaviour, named earmark.
            return kind == "frag"
                || kind == "napalm_rocket"
                || kind == "cyclone";
        }

        // Guided steer cap (Dec 28 unit3, named tuning):
        // D3 remote-pilot input rate is the player's
        // hand; interim aim-direction steer caps turn
        // at 120 deg/s. Pure, verifier driven.
        internal const float kGuidedTurnDegPerSec = 120f;
        internal static float GuidedMaxTurnRad(float dt)
        {
            return kGuidedTurnDegPerSec *
                (float)Math.PI / 180f * dt;
        }

        // Wall-impact explode gate: stock creeper/timebomb
        // bounce off everything except damage layers
        // (11 robot, 9, 16, 18) and special layers 24
        // (forcefield/lava handling) / 26 (lava). D3 Frag
        // and Napalm Rocket explode on any solid impact.
        internal static bool WallExplodeLayer(int layer)
        {
            return layer != 11 && layer != 9
                && layer != 16 && layer != 18
                && layer != 24 && layer != 26;
        }

        internal static bool TryCarrier(string name,
            out MissileType carrier)
        {
            switch (name)
            {
                case "FALCON": carrier = MissileType.FALCON; return true;
                case "MISSILE_POD": carrier = MissileType.MISSILE_POD; return true;
                case "HUNTER": carrier = MissileType.HUNTER; return true;
                case "CREEPER": carrier = MissileType.CREEPER; return true;
                case "NOVA": carrier = MissileType.NOVA; return true;
                case "DEVASTATOR": carrier = MissileType.DEVASTATOR; return true;
                case "TIMEBOMB": carrier = MissileType.TIMEBOMB; return true;
                case "VORTEX": carrier = MissileType.VORTEX; return true;
                default: carrier = MissileType.FALCON; return false;
            }
        }

        internal static D3Sidecar.PlayerSecondaryRecord Record(
            D3Sidecar.SidecarData data, int index)
        {
            if (data == null)
                return null;
            foreach (D3Sidecar.PlayerSecondaryRecord rec
                     in data.PlayerSecondaries)
                if (rec.Index == index)
                    return rec;
            return null;
        }

        // ---- lifecycle ----

        // Dec 29 2026: clear the miss-log latch before the
        // explicit-poc-load preload rerun (LevelLifecycle).
        // Museum log: every mesh/art/clip miss latched
        // against the unloaded bundle, then grafted 0/28
        // even after poc loaded. Asset caches merge.
        internal static void ClearMissLatches()
        {
            s_missLogged.Clear();
        }

        internal static void PreloadAssets()
        {
            // PostLoadCleanup Prefix: bundle still loaded.
            string[] keys = {
                "concussion", "homing", "impactmortar", "smart",
                "mega", "frag", "guided", "napalmrocket",
                "cyclone", "blackshark" };
            try
            {
                foreach (string key in keys)
                {
                    LoadMeshSet(key);
                    LoadMeshSet(key + "_item");
                    // Only these four identities have a
                    // D3 pack generic/model.
                    if (key == "concussion" ||
                        key == "homing" || key == "frag" ||
                        key == "guided")
                        LoadMeshSet(key + "_pack_item");
                    LoadArt("tex_" + key + "_hud");
                    LoadArt("tex_" + key + "_icon");
                }
                // Swarm model attempt (unit3): not in poc
                // yet, logs the earmark once; a future poc
                // export lights it up with no code change.
                LoadMeshSet("swarm");
                // SmartPlasmaHomers fire_image plasma.OOF
                // (Dec 29): green plasma mesh for the kept
                // Smart minis.
                LoadMeshSet("plasma");
                LoadClip("Missile1");
                LoadClip("Missile3");
                Debug.Log(kTag + " preloaded meshes=" +
                    s_meshes.Count + " art=" + s_art.Count +
                    " clips=" + s_clips.Count);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " preload failed (fail open): " +
                    ex.Message);
            }
        }

        private static void LoadMeshSet(string key)
        {
            if (s_meshes.ContainsKey(key))
                return;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                Mesh mesh = bundle.LoadAsset<Mesh>("mesh_" + key);
                if (mesh == null)
                    continue;
                var mats = new List<Material>();
                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    Material mat = bundle.LoadAsset<Material>(
                        "mat_" + key + "_" + i);
                    if (mat == null)
                        break;
                    mats.Add(mat);
                }
                if (mats.Count == mesh.subMeshCount)
                {
                    s_meshes[key] = mesh;
                    s_meshMats[key] = mats.ToArray();
                }
                else if (s_missLogged.Add("mesh:" + key))
                    Debug.Log(kTag + " mesh " + key + " mats " +
                        mats.Count + "/" + mesh.subMeshCount +
                        "; stock visual stands (earmark).");
                break;
            }
            if (!s_meshes.ContainsKey(key) &&
                s_missLogged.Add("mesh:" + key))
                Debug.Log(kTag + " mesh_" + key +
                    " not in poc; stock visual stands (earmark).");
        }

        private static void LoadArt(string name)
        {
            if (s_art.ContainsKey(name))
                return;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                Texture2D tex =
                    bundle.LoadAsset<Texture2D>(name);
                if (tex != null)
                {
                    s_art[name] = tex;
                    return;
                }
            }
            if (s_missLogged.Add("art:" + name))
                Debug.Log(kTag + " " + name +
                    " not in poc (earmark).");
        }

        private static void LoadClip(string name)
        {
            if (s_clips.ContainsKey(name))
                return;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                AudioClip clip =
                    bundle.LoadAsset<AudioClip>(name);
                if (clip != null)
                {
                    s_clips[name] = clip;
                    return;
                }
            }
            if (s_missLogged.Add("clip:" + name))
                Debug.Log(kTag + " clip " + name +
                    " not in poc; stock cue stands (earmark).");
        }

        // HUD/icon art for the cockpit HUD consumer.
        internal static Texture2D HudArt(int index)
        {
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, index);
            Texture2D tex;
            if (rec != null && s_art.TryGetValue(
                    "tex_" + rec.MeshKey + "_hud", out tex))
                return tex;
            return null;
        }

        internal static Texture2D IconArt(int index)
        {
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, index);
            Texture2D tex;
            if (rec != null && s_art.TryGetValue(
                    "tex_" + rec.MeshKey + "_icon", out tex))
                return tex;
            return null;
        }

        internal static void StartLevel()
        {
            s_active = false;
            s_data = null;
            s_selected = -1;
            s_pendingIdentity = -1;
            s_guided.Clear();
            s_inFireWindow = false;
            s_suppressedDuplicates = 0;
            s_wallExplodeTracked.Clear();
            s_gravityWells.Clear();
            s_guidedSpeed.Clear();
            D3GuidedPilot.Exit("level start/load");
            s_smartCarriers.Clear();
            s_smartBurstRemaining = 0;
            s_smartBurstUntil = 0f;
            D3Homing.Clear();
            D3Cyclone.Clear();
            s_spawnTracked.Clear();
            s_pendingSpawn = null;
            s_origLights.Clear();
            for (int i = 0; i < 10; i++)
            {
                s_owned[i] = false;
                s_ammo[i] = 0;
                s_step[i] = 0;
            }
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            if (GameplayManager.IsMultiplayer ||
                GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
            {
                CampaignCarry.NoteDerived(
                    CampaignCarry.DerivedPlayerSecondaries,
                    "PlayerSecondaries");
                return;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null ||
                data.PlayerSecondaries.Count != 10)
            {
                Debug.Log(kTag + " no player_secondaries " +
                    "section; stock missiles stand.");
                if (data != null)
                    CampaignCarry.NoteDerived(
                        CampaignCarry.DerivedPlayerSecondaries,
                        "PlayerSecondaries");
                return;
            }
            s_data = data;
            s_active = true;
            DeriveFromWorld(data);
            ApplyCarrierState("StartLevel");
            s_enforceUntil = Time.time + kEnforceSeconds;
            s_driver = new GameObject("PlayerSecondariesDriver");
            s_driver.AddComponent<PlayerSecondariesDriver>();
            ApplyPickupVisuals(data);
            Debug.Log(kTag + " active: owned=[" + OwnedList() +
                "] selected=" + s_selected);
            CampaignCarry.NoteDerived(
                CampaignCarry.DerivedPlayerSecondaries,
                "PlayerSecondaries");
        }

        // Campaign carry (Dec 20 2026): snapshot/restore of
        // the D3 secondary identity layer across a mission
        // level transition (shared-carrier ownership and
        // ammo cannot re-derive from the stock save).
        internal static void CampaignSnapshot(
            out bool[] owned, out int[] ammo,
            out int selected)
        {
            owned = (bool[])s_owned.Clone();
            ammo = (int[])s_ammo.Clone();
            selected = s_selected;
        }

        internal static bool CampaignRestore(bool[] owned,
            int[] ammo, int selected)
        {
            if (!s_active || s_data == null || owned == null)
                return false;
            for (int i = 0; i < 10 && i < owned.Length; i++)
            {
                D3Sidecar.PlayerSecondaryRecord rec =
                    Record(s_data, i);
                int maxAmmo = rec == null ? 0 : rec.MaxAmmo;
                int carryAmmo = ammo != null && i < ammo.Length
                    ? ammo[i] : 0;
                s_ammo[i] = CampaignCarry.MergeAmmo(owned[i],
                    carryAmmo, s_owned[i], s_ammo[i], maxAmmo);
                s_owned[i] = CampaignCarry.MergeOwned(owned[i],
                    s_owned[i]);
            }
            if (selected >= 0 && selected < 10 &&
                s_owned[selected])
                s_selected = selected;
            ApplyCarrierState("campaign carry");
            s_enforceUntil = Time.time + kEnforceSeconds;
            Debug.Log(kTag + " campaign carry restored: " +
                "owned=[" + OwnedList() + "] selected=" +
                s_selected);
            return true;
        }

        private static string OwnedList()
        {
            var names = new List<string>();
            for (int i = 0; i < 10; i++)
                if (s_owned[i])
                    names.Add(i + ":" + s_ammo[i]);
            return string.Join(",", names.ToArray());
        }

        private static void DeriveFromWorld(
            D3Sidecar.SidecarData data)
        {
            Player player = GameManager.m_local_player;
            int[] placed = new int[10];
            int[] present = new int[10];
            foreach (D3Sidecar.PickupRecord rec in data.Pickups)
                if (rec.Role == "player_secondary" &&
                    rec.PlayerSecondaryIndex >= 0)
                    placed[rec.PlayerSecondaryIndex]++;
            foreach (Item item in
                     UnityEngine.Object.FindObjectsOfType<Item>())
            {
                if (item == null || item.transform == null)
                    continue;
                D3Sidecar.PickupRecord rec = MatchPickup(data,
                    item.transform.position, item.m_type);
                if (rec != null)
                    present[rec.PlayerSecondaryIndex]++;
            }
            for (int i = 0; i < 10; i++)
            {
                D3Sidecar.PlayerSecondaryRecord rec =
                    Record(data, i);
                bool carrierUnlocked = false;
                if (player != null && rec != null)
                {
                    MissileType carrier;
                    if (TryCarrier(rec.Carrier, out carrier))
                        carrierUnlocked =
                            player.m_missile_level[(int)carrier] !=
                            WeaponUnlock.LOCKED;
                }
                // Shared carrier unlock alone cannot prove
                // which identity was owned; only derive from
                // it when no pickup of either shared identity
                // is placed (named rule).
                if (rec != null && rec.SharedCarrier)
                {
                    int sharedPlaced = 0;
                    foreach (D3Sidecar.PlayerSecondaryRecord r2
                             in data.PlayerSecondaries)
                        if (r2.Carrier == rec.Carrier)
                            sharedPlaced += placed[r2.Index];
                    if (sharedPlaced > 0)
                        carrierUnlocked = false;
                }
                s_owned[i] = DeriveOwned(placed[i], present[i],
                    carrierUnlocked);
                if (s_owned[i] && rec != null)
                {
                    int collectedAmmo = 0;
                    foreach (D3Sidecar.PickupRecord p
                             in data.Pickups)
                        if (p.Role == "player_secondary" &&
                            p.PlayerSecondaryIndex == i &&
                            p.D3AmmoCount > 0 &&
                            !ItemPresentAt(data, p.Pos))
                            collectedAmmo += p.D3AmmoCount;
                    s_ammo[i] = Math.Min(rec.MaxAmmo,
                        collectedAmmo);
                }
            }
            s_selected = -1;
            for (int i = 0; i < 10; i++)
                if (s_owned[i] && s_ammo[i] > 0)
                {
                    s_selected = i;
                    break;
                }
            if (s_selected < 0)
                for (int i = 0; i < 10; i++)
                    if (s_owned[i])
                    {
                        s_selected = i;
                        break;
                    }
        }

        private static bool ItemPresentAt(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            foreach (Item item in
                     UnityEngine.Object.FindObjectsOfType<Item>())
            {
                if (item == null || item.transform == null)
                    continue;
                if (Vector3.Distance(item.transform.position,
                        pos) <= kGateRadius)
                    return true;
            }
            return false;
        }

        // Carrier-typed match (Dec 16 2026 evening): stock
        // item type must equal the record carrier, so a
        // neighbouring Vauss/Energy item can never wear a
        // missile graft or grant missile ammo by proximity.
        internal static D3Sidecar.PickupRecord MatchPickup(
            D3Sidecar.SidecarData data, Vector3 pos,
            ItemType itemType)
        {
            // Shared PickupMatch helper (Dec 18 2026):
            // 0.5 m runner-up margin among carrier-matching
            // secondary records; ambiguous -> MISS, no graft/
            // grant over a wrong identity.
            PickupMatch.Result match = PickupMatch.Match(
                data, pos, kGateRadius,
                rec => rec.Role == "player_secondary" &&
                       rec.PlayerSecondaryIndex >= 0 &&
                       PlayerWeapons.CarrierMatches(rec,
                           itemType));
            if (match.Ambiguous)
                Debug.Log(kTag + " MISS match at " + pos +
                    " " + PickupMatch.Describe(match));
            return match.Record;
        }

        // Spawned-item graft (Dec 22 2026 matcen powerup
        // spawner): identity record is bound exactly, no
        // proximity match needed. Fail-open: missing
        // mesh/record = stock carrier stands.
        internal static bool GraftPickupVisual(Item item,
            D3Sidecar.PickupRecord rec,
            D3Sidecar.SidecarData data)
        {
            try
            {
                if (item == null || item.transform == null ||
                    rec == null || data == null)
                    return false;
                if (item.transform.Find(kVisualName) != null)
                    return true;
                D3Sidecar.PlayerSecondaryRecord sec =
                    Record(data, rec.PlayerSecondaryIndex);
                if (sec == null)
                    return false;
                string key = PickupVisualKey(sec, rec.D3Name);
                Mesh mesh;
                Material[] mats;
                if (!s_meshes.TryGetValue(key, out mesh) ||
                    !s_meshMats.TryGetValue(key, out mats))
                {
                    Debug.Log(kTag + " pickup visual " + key +
                        " missing for spawned " + rec.D3Name +
                        "; stock item stands (earmark).");
                    return false;
                }
                foreach (Renderer mr in
                         item.GetComponentsInChildren<Renderer>(
                             true))
                    mr.enabled = false;
                foreach (ParticleSystem ps in
                         item.GetComponentsInChildren<
                             ParticleSystem>(true))
                    ps.Stop();
                var go = new GameObject(kVisualName);
                go.transform.SetParent(item.transform, false);
                go.transform.localScale = Vector3.one *
                    PickupVisualScale.kScale;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterials =
                    mats;
                Debug.Log(kTag + " pickup visual grafted " +
                    key + " on spawned " + rec.D3Name +
                    " at " + item.transform.position);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " GraftPickupVisual failed " +
                    "(fail open): " + ex.Message);
                return false;
            }
        }

        // Pickup items wear the D3 pickup model (quad-laser
        // graft precedent): hide stock renderers/particles,
        // graft mesh_<key>_item at the item origin.
        private static void ApplyPickupVisuals(
            D3Sidecar.SidecarData data)
        {
            int grafted = 0, secondaries = 0;
            foreach (D3Sidecar.PickupRecord r in data.Pickups)
                if (r.Role == "player_secondary")
                    secondaries++;
            foreach (Item item in
                     UnityEngine.Object.FindObjectsOfType<Item>())
            {
                if (item == null || item.transform == null)
                    continue;
                D3Sidecar.PickupRecord rec = MatchPickup(data,
                    item.transform.position, item.m_type);
                if (rec == null)
                    continue;
                D3Sidecar.PlayerSecondaryRecord sec =
                    Record(data, rec.PlayerSecondaryIndex);
                if (sec == null)
                    continue;
                string key = PickupVisualKey(sec,
                    rec.D3Name);
                Mesh mesh;
                Material[] mats;
                if (!s_meshes.TryGetValue(key, out mesh) ||
                    !s_meshMats.TryGetValue(key, out mats))
                {
                    if (s_missLogged.Add("item:" + key))
                        Debug.Log(kTag + " pickup visual " + key +
                            " missing; stock item stands " +
                            "(earmark).");
                    continue;
                }
                if (item.transform.Find(kVisualName) != null)
                    continue;
                foreach (Renderer mr in
                         item.GetComponentsInChildren<Renderer>(
                             true))
                    mr.enabled = false;
                foreach (ParticleSystem ps in
                         item.GetComponentsInChildren<
                             ParticleSystem>(true))
                    ps.Stop();
                var go = new GameObject(kVisualName);
                go.transform.SetParent(item.transform, false);
                go.transform.localScale = Vector3.one *
                    PickupVisualScale.kScale;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterials =
                    mats;
                grafted++;
                Debug.Log(kTag + " pickup visual grafted " + key +
                    " at " + item.transform.position);
            }
            Debug.Log(kTag + " pickup visuals grafted " +
                grafted + " of " + secondaries +
                " secondaries");
        }

        // Pin carrier unlocks/ammo to identity ownership:
        // owned carriers LEVEL_0 with the selected identity's
        // pool mirrored (stock HUD/fire read it), unowned
        // carriers LOCKED so stock cycling cannot surface a
        // missile D3 has not granted.
        private static void ApplyCarrierState(string why)
        {
            Player player = GameManager.m_local_player;
            if (player == null || s_data == null)
                return;
            var carrierOwned = new Dictionary<MissileType, bool>();
            for (int i = 0; i < 10; i++)
            {
                D3Sidecar.PlayerSecondaryRecord rec =
                    Record(s_data, i);
                MissileType carrier;
                if (rec == null ||
                    !TryCarrier(rec.Carrier, out carrier))
                    continue;
                bool cur;
                carrierOwned.TryGetValue(carrier, out cur);
                carrierOwned[carrier] = cur || s_owned[i];
            }
            foreach (KeyValuePair<MissileType, bool> kv
                     in carrierOwned)
            {
                player.m_missile_level[(int)kv.Key] = kv.Value
                    ? WeaponUnlock.LEVEL_0
                    : WeaponUnlock.LOCKED;
                if (!kv.Value)
                    player.m_missile_ammo[(int)kv.Key] = 0;
            }
            if (s_selected >= 0)
            {
                D3Sidecar.PlayerSecondaryRecord sel =
                    Record(s_data, s_selected);
                MissileType selCarrier;
                if (sel != null &&
                    TryCarrier(sel.Carrier, out selCarrier))
                {
                    player.Networkm_missile_type = selCarrier;
                    player.m_missile_ammo[(int)selCarrier] =
                        s_ammo[s_selected];
                }
            }
            player.UpdateCurrentMissileName();
        }

        internal static void Tick()
        {
            TickGravityWells(Time.deltaTime);
            D3Homing.Tick(Time.deltaTime);
            D3Cyclone.Tick();
            D3WeaponTrail.Tick();
            // Guided steering (Dec 28 unit3): ABOVE the
            // s_active gate (mirror D3Homing.Tick), steer
            // toward the ship aim DIRECTION, never a
            // fixed point. The old cam+forward*60 point
            // capped guidance at ~60 m and orbited it
            // (audit sim, bad control). D3 truth: remote
            // pilot, speed 14 m/s, thrust 30 s (~420 m);
            // camera + input capture is the named
            // earmark spec in the unit3 report. Interim:
            // nose RotateTowards camera forward at
            // kGuidedTurnDegPerSec, speed renormalised
            // to the page speed every tick.
            if (s_guided.Count > 0)
            {
                Camera cam = Camera.main;
                for (int i = s_guided.Count - 1; i >= 0; i--)
                {
                    Projectile proj = s_guided[i];
                    if (proj == null || !proj.m_alive ||
                        proj.c_rigidbody == null)
                    {
                        if (proj != null)
                            s_guidedSpeed.Remove(
                                proj.GetInstanceID());
                        s_guided.RemoveAt(i);
                        continue;
                    }
                    if (cam == null)
                        continue;
                    Vector3 vel = proj.c_rigidbody.velocity;
                    float speed = vel.magnitude;
                    if (speed < 0.01f)
                        continue;
                    float pageSpeed;
                    if (!s_guidedSpeed.TryGetValue(
                            proj.GetInstanceID(),
                            out pageSpeed) || pageSpeed <= 0f)
                        pageSpeed = speed;
                    D3Homing.SuppressCarrier(proj);
                    // Remote-pilot owns this missile
                    // (Dec 29); aim-steer is the VR/MP
                    // fallback for unpiloted guided shots.
                    if (D3GuidedPilot.IsPiloting(proj))
                        continue;
                    Vector3 nose = vel / speed;
                    Vector3 want = cam.transform.forward;
                    Vector3 dir = Vector3.RotateTowards(
                        nose, want,
                        GuidedMaxTurnRad(Time.deltaTime),
                        0f);
                    proj.c_rigidbody.velocity =
                        dir.normalized * pageSpeed;
                    proj.transform.rotation =
                        Quaternion.LookRotation(dir);
                }
            }
            if (!s_active)
                return;
            if (Time.time <= s_enforceUntil)
                ApplyCarrierState("ticker");
        }

        internal static string HudName()
        {
            if (!s_active || s_selected < 0)
                return null;
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, s_selected);
            if (rec == null)
                return null;
            return rec.Name.ToUpperInvariant() + " " +
                s_ammo[s_selected];
        }

        // Dec 29 2026 weapon-template banner: stock
        // MissileSelectFX names the CARRIER ("MISSILE POD
        // SELECTED" for Cyclone, "NOVA" for Smart, "HUNTER"
        // for both Homing and Guided). The postfix below
        // relabels with the selected D3 identity. Pure
        // form, harness-driven for all 10 secondaries.
        internal static string SelectedBanner(string d3Name)
        {
            if (string.IsNullOrEmpty(d3Name))
                return null;
            return d3Name.ToUpperInvariant() + " SELECTED";
        }

        internal static string BannerName()
        {
            if (!s_active || s_selected < 0)
                return null;
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, s_selected);
            if (rec == null)
                return null;
            return SelectedBanner(rec.Name);
        }

        internal static bool IsActive
        {
            get { return s_active; }
        }

        // D3 reticle battery state (Dec 21 2026): gpMask =
        // gunpoints the selected secondary occupies (union
        // of its battery masks), onMask = gunpoints lit
        // now (current firing mask when ammo remains;
        // D3 reticle_mask hud.cpp:1762). No selection or
        // inactive identity layer = no elements.
        internal static void ReticleMasks(out int gpMask,
            out int onMask)
        {
            gpMask = 0;
            onMask = 0;
            if (!s_active || s_selected < 0)
                return;
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, s_selected);
            if (rec == null || rec.Masks == null ||
                rec.Masks.Length == 0)
                return;
            foreach (int m in rec.Masks)
                gpMask |= m;
            if (s_ammo[s_selected] > 0)
                onMask = rec.Masks[s_step[s_selected] %
                    rec.Masks.Length];
            onMask &= gpMask;
        }

        // ---- Thief inventory API (Dec 17 2026) ----
        // ThiefSteal drives these; D3 rules live there.
        // Index is the D3 secondary identity 0-9 (ship
        // weapon 10-19 minus 10). The identity pool
        // s_ammo is the ONLY pool: the stock
        // m_missile_ammo array is a mirror of the selected
        // carrier only (ApplyCarrierState), so stealing
        // from the mirror desyncs / reads 0 for every
        // non-selected identity -- the Dec 17 flight gap.
        internal static int ThiefAmmo(int index)
        {
            return s_active && index >= 0 && index <= 9
                ? s_ammo[index] : 0;
        }

        internal static int ThiefStealAmmo(int index,
            int amount)
        {
            if (!s_active || index < 0 || index > 9
                || amount <= 0)
                return 0;
            int taken = Math.Min(amount, s_ammo[index]);
            if (taken <= 0)
                return 0;
            s_ammo[index] -= taken;
            ApplyCarrierState("thief stole");
            Debug.Log(kTag + " thief stole idx=" + index
                + " amount=" + taken + " pool="
                + s_ammo[index]);
            if (s_selected == index
                && s_ammo[index] <= 0)
            {
                int next = CycleNext(s_owned, s_ammo,
                    index, false);
                if (next != index && s_ammo[next] > 0)
                    SelectIdentity(next,
                        "thief stole selected dry");
            }
            return taken;
        }

        internal static void ThiefReturnAmmo(int index,
            int amount)
        {
            if (!s_active || index < 0 || index > 9
                || amount <= 0)
                return;
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, index);
            int cap = rec != null && rec.MaxAmmo > 0
                ? rec.MaxAmmo : int.MaxValue;
            s_owned[index] = true;
            s_ammo[index] = Math.Min(cap,
                s_ammo[index] + amount);
            ApplyCarrierState("thief returned");
            Debug.Log(kTag + " thief returned idx=" + index
                + " amount=" + amount + " pool="
                + s_ammo[index]);
        }

        internal static string ThiefName(int index)
        {
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, index);
            return rec != null && rec.Name != null
                ? rec.Name : "secondary " + index;
        }

        internal static string ThiefCarrier(int index)
        {
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, index);
            return rec != null ? rec.Carrier : null;
        }

        internal static int Selected
        {
            get { return s_selected; }
        }

        internal static bool Cycle(bool prev)
        {
            if (!s_active)
                return false;
            int current = s_selected < 0 ? 0 : s_selected;
            int next = CycleNext(s_owned, s_ammo, current, prev);
            if (next != s_selected && s_owned[next])
                SelectIdentity(next, prev ? "cycle prev"
                    : "cycle next");
            return true; // identity layer owns cycling here
        }

        internal static void SelectIdentity(int index, string why)
        {
            if (!s_active || index < 0 || index > 9 ||
                !s_owned[index])
                return;
            s_selected = index;
            Player player = GameManager.m_local_player;
            ApplyCarrierState(why);
            if (player != null && player.c_player_ship != null)
            {
                player.c_player_ship.MissileSelectFX();
                player.c_player_ship
                    .SetRefireDelayAfterMissileSwitch();
            }
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, index);
            Debug.Log(kTag + " selected " + index + " " +
                (rec != null ? rec.Name : "?") + " (" + why +
                ") ammo=" + s_ammo[index]);
        }

        // Dev grant for flight proof: uConsole
        // "d3missile <index|name|all>". Gated to an active
        // D3 identity level; never MP.
        internal static void DevGrantCommand()
        {
            try
            {
                if (!s_active)
                {
                    Debug.Log(kTag + " d3missile: identity core " +
                        "not active on this level.");
                    return;
                }
                string arg = uConsole.GetNumParameters() > 0
                    ? uConsole.GetString() : "all";
                for (int i = 0; i < 10; i++)
                {
                    D3Sidecar.PlayerSecondaryRecord rec =
                        Record(s_data, i);
                    if (rec == null)
                        continue;
                    if (arg != "all" && arg != i.ToString() &&
                        !string.Equals(arg, rec.Name,
                            StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(arg, rec.MeshKey,
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    s_owned[i] = true;
                    s_ammo[i] = rec.MaxAmmo;
                    Debug.Log(kTag + " dev grant " + i + " " +
                        rec.Name + " ammo=" + s_ammo[i]);
                    if (arg != "all")
                        SelectIdentity(i, "dev grant");
                }
                if (s_selected < 0)
                    SelectIdentity(0, "dev grant");
                ApplyCarrierState("dev grant");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " d3missile failed: " +
                    ex.Message);
            }
        }

        // ---- pickup grant ----

        private static readonly MethodInfo s_itemIsReachable =
            typeof(Item).GetMethod("ItemIsReachable",
                BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo s_playItemPickupFX =
            typeof(Item).GetMethod("PlayItemPickupFX",
                BindingFlags.NonPublic | BindingFlags.Instance);

        internal static bool TryGrantPickup(Item item,
            Collider other)
        {
            if (!s_active || item == null)
                return false;
            D3Sidecar.PickupRecord rec = MatchPickup(s_data,
                item.transform.position, item.m_type);
            if (rec == null)
                return false;
            if (other == null || other.attachedRigidbody == null)
                return false;
            PlayerShip ship =
                other.attachedRigidbody.GetComponent<PlayerShip>();
            if (ship == null || ship.c_player == null)
                return false;
            bool reachable = (bool)s_itemIsReachable.Invoke(item,
                new object[] { other });
            if (!reachable || ship.m_dying)
                return false;
            int idx = rec.PlayerSecondaryIndex;
            D3Sidecar.PlayerSecondaryRecord sec =
                Record(s_data, idx);
            if (sec == null)
                return false;
            bool wasOwned = s_owned[idx];
            bool accepted;
            int pool = GrantDecision(wasOwned, s_ammo[idx],
                sec.MaxAmmo, Math.Max(0, rec.D3AmmoCount),
                out accepted);
            if (!accepted)
            {
                // D3: full pool, item stays, HUD says so
                // (multisafe.cpp + D3.STR, D3PickupFull).
                D3PickupFull.Show(ship.c_player,
                    D3PickupFull.SecondaryMessage(idx));
                return true; // full: leave item, skip stock
            }
            s_ammo[idx] = pool;
            s_owned[idx] = true;
            Player player = ship.c_player;
            if (s_selected < 0 || s_ammo[s_selected] <= 0)
                SelectIdentity(idx, "pickup auto-select");
            // Stock pickup tail (primaries template).
            if (Robot.m_guidebot_powerup_goal == ItemType.NUM ||
                item.m_type == Robot.m_guidebot_powerup_goal)
                Robot.m_player_picked_up_guidebot_powerup = true;
            player.AddXP(1);
            if (item.m_secret)
                player.AddXP(2);
            GameplayManager.AddStatsPowerup(item.m_type,
                item.m_secret);
            s_playItemPickupFX.Invoke(item,
                new object[] { player });
            foreach (ScriptBase script in item.triggered_on_pickup)
                script.SendMessage("ActivateScriptLink", null,
                    SendMessageOptions.DontRequireReceiver);
            if (item.m_spawn_point > -1 &&
                item.m_spawn_point < Item.HasLiveItem.Length)
                Item.HasLiveItem[item.m_spawn_point] = false;
            RobotManager.RemoveItemFromList(item);
            UnityEngine.Object.Destroy(item.c_go);
            ApplyCarrierState("pickup");
            player.CallTargetAddHUDMessage(
                player.connectionToClient,
                sec.Name.ToUpperInvariant() +
                (wasOwned ? " AMMO " + pool : " ACQUIRED"),
                -1, priority: false);
            Debug.Log(kTag + " pickup idx=" + idx + " " +
                sec.Name + " pool=" + pool + " owned=[" +
                OwnedList() + "] selected=" + s_selected);
            return true;
        }

        // ---- fire ----

        // MaybeFireMissile prefix: arm the pending identity
        // so the Projectile.Fire postfix knows which D3
        // missile the carrier shot is; stock firing, refire
        // and ammo decrement proceed, then we re-mirror.
        internal static void BeforeFireMissile(PlayerShip ship)
        {
            s_pendingIdentity = -1;
            s_firedIdentity = -1;
            s_inFireWindow = true;
            s_suppressedDuplicates = 0;
            if (!s_active || ship == null ||
                ship.c_player == null || s_selected < 0)
                return;
            if (ship.c_player != GameManager.m_local_player)
                return;
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, s_selected);
            MissileType carrier;
            if (rec == null ||
                !TryCarrier(rec.Carrier, out carrier) ||
                ship.c_player.m_missile_type != carrier ||
                s_ammo[s_selected] <= 0)
                return;
            s_pendingIdentity = s_selected;
        }

        internal static void AfterFireMissile(PlayerShip ship)
        {
            s_inFireWindow = false;
            // Only a shot that actually fired (Projectile.Fire
            // ran) decrements; a refire-blocked press does not.
            if (s_firedIdentity < 0)
            {
                s_pendingIdentity = -1;
                return;
            }
            int idx = s_firedIdentity;
            s_firedIdentity = -1;
            // Stock decremented the mirrored carrier pool;
            // identity pool follows (one missile per shot;
            // Cyclone pack is one pack, D3 ammo_usage 1).
            if (s_ammo[idx] > 0)
                s_ammo[idx]--;
            s_step[idx]++;
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, idx);
            if (rec != null && rec.Waits.Length > 0 &&
                ship != null)
            {
                float wait = rec.Waits[
                    s_step[idx] % rec.Waits.Length];
                SetPrivateFloat(ship, "m_refire_missile_time",
                    wait);
            }
            ApplyCarrierState("fired");
            Debug.Log(kTag + " fired " + idx + " " +
                (rec != null ? rec.Name : "?") + " ammo left=" +
                s_ammo[idx] + " projectiles=1" +
                " suppressed_duplicates=" +
                s_suppressedDuplicates);
            s_pendingIdentity = -1;
            if (s_ammo[idx] <= 0)
            {
                int next = CycleNext(s_owned, s_ammo, idx,
                    false);
                if (next != idx && s_ammo[next] > 0)
                    SelectIdentity(next, "ammo dry");
            }
        }

        // Fire sound (Dec 17 2026 audio volumes; Jason:
        // missiles way too loud). Before this the D3 clip
        // played as an extra 2D one-shot at volume 1.0 ON
        // TOP of the unsuppressed stock carrier cue -- two
        // launch sounds at once. Now the D3 clip is swapped
        // into the carrier's firing cue for the duration of
        // Projectile.Fire (the cue plays inside Fire;
        // BotWeapons SwapCue pattern), layer 0 at the D3
        // sound-page import_volume and other layers silenced
        // (each stock layer plays one element, so swapping
        // every layer at stock volume duplicated the clip).
        // No staged D3 clip = stock cue stands whole.
        internal static void BeforeFireShot(Projectile proj,
            GameObject owner, ProjTeam team)
        {
            s_cueCapture = null;
            s_cueVolCapture = null;
            // Duplicate carrier extra: mute its stock cue
            // (volumes captured + zeroed, restored in
            // AfterFireShot) so the pair/volley is silent.
            if (IsDuplicateShot(s_inFireWindow,
                    s_firedIdentity >= 0,
                    team == ProjTeam.PLAYER) && proj != null)
            {
                MuteCue(proj);
                return;
            }
            if (!s_active || s_pendingIdentity < 0 ||
                team != ProjTeam.PLAYER || proj == null)
                return;
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, s_pendingIdentity);
            if (rec == null ||
                string.IsNullOrEmpty(rec.FireSoundFile))
                return; // D3 page silent: carrier cue stands
            string stem = rec.FireSoundFile;
            int dot = stem.LastIndexOf('.');
            if (dot > 0)
                stem = stem.Substring(0, dot);
            AudioClip clip;
            if (!s_clips.TryGetValue(stem, out clip) ||
                clip == null)
            {
                if (s_missLogged.Add("clip:" + stem))
                    Debug.Log(kTag + " fire clip " + stem +
                        " missing; stock cue stands (earmark).");
                return;
            }
            AudioClip[] arr = SoundEffectsArray();
            if (arr == null)
                return;
            SFXCue cue = proj.m_firing_sfx;
            if (cue == SFXCue.none ||
                SFXCueManager.cue_data == null ||
                (int)cue >= SFXCueManager.cue_data.Count)
                return;
            SFXCueData data =
                SFXCueManager.cue_data[(int)cue];
            if (data == null)
                return;
            var capture = new List<KeyValuePair<int,
                AudioClip>>();
            var volCapture = new List<KeyValuePair<
                SFXCueElement, float[]>>();
            for (int i = 0; i < data.num_layers &&
                 i < data.layers.Length; i++)
            {
                SFXCueLayer layer = data.layers[i];
                if (layer == null) continue;
                for (int j = 0; j < layer.num_elements &&
                     j < layer.elements.Length; j++)
                {
                    SFXCueElement el = layer.elements[j];
                    if (el == null) continue;
                    int slot = (int)el.effect;
                    if (slot < 0 || slot >= arr.Length)
                        continue;
                    bool seen = false;
                    foreach (KeyValuePair<int, AudioClip> kv
                             in capture)
                        if (kv.Key == slot)
                        { seen = true; break; }
                    if (!seen)
                        capture.Add(new KeyValuePair<int,
                            AudioClip>(slot, arr[slot]));
                    arr[slot] = clip;
                    volCapture.Add(new KeyValuePair<
                        SFXCueElement, float[]>(el,
                        new float[] { el.vol_min,
                            el.vol_max }));
                    float v = i == 0
                        ? rec.FireSoundVolume : 0f;
                    el.vol_min = v;
                    el.vol_max = v;
                }
            }
            if (capture.Count > 0)
            {
                s_cueCapture = capture;
                s_cueVolCapture = volCapture;
                Debug.Log(kTag + " fire cue swapped to " +
                    stem + " vol=" + rec.FireSoundVolume);
            }
        }

        private static void MuteCue(Projectile proj)
        {
            try
            {
                SFXCue cue = proj.m_firing_sfx;
                if (cue == SFXCue.none ||
                    SFXCueManager.cue_data == null ||
                    (int)cue >= SFXCueManager.cue_data.Count)
                    return;
                SFXCueData data =
                    SFXCueManager.cue_data[(int)cue];
                if (data == null)
                    return;
                var volCapture = new List<KeyValuePair<
                    SFXCueElement, float[]>>();
                for (int i = 0; i < data.num_layers &&
                     i < data.layers.Length; i++)
                {
                    SFXCueLayer layer = data.layers[i];
                    if (layer == null) continue;
                    for (int j = 0; j < layer.num_elements &&
                         j < layer.elements.Length; j++)
                    {
                        SFXCueElement el = layer.elements[j];
                        if (el == null) continue;
                        volCapture.Add(new KeyValuePair<
                            SFXCueElement, float[]>(el,
                            new float[] { el.vol_min,
                                el.vol_max }));
                        el.vol_min = 0f;
                        el.vol_max = 0f;
                    }
                }
                if (volCapture.Count > 0)
                    s_cueVolCapture = volCapture;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " mute duplicate cue " +
                    "failed (fail open): " + ex.Message);
            }
        }

        internal static void AfterFireShot()
        {
            if (s_cueVolCapture != null)
            {
                foreach (KeyValuePair<SFXCueElement, float[]>
                         kv in s_cueVolCapture)
                {
                    kv.Key.vol_min = kv.Value[0];
                    kv.Key.vol_max = kv.Value[1];
                }
                s_cueVolCapture = null;
            }
            if (s_cueCapture != null)
            {
                AudioClip[] arr = SoundEffectsArray();
                if (arr != null)
                    foreach (KeyValuePair<int, AudioClip> kv
                             in s_cueCapture)
                        if (kv.Key >= 0 &&
                            kv.Key < arr.Length)
                            arr[kv.Key] = kv.Value;
                s_cueCapture = null;
            }
        }

        private static AudioClip[] SoundEffectsArray()
        {
            try
            {
                UnityAudio audio = GameManager.m_audio;
                if (audio == null)
                    return null;
                System.Reflection.FieldInfo f =
                    typeof(UnityAudio).GetField(
                        "m_sound_effects",
                        System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Instance);
                if (f == null)
                    return null;
                return (AudioClip[])f.GetValue(audio);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SoundEffectsArray failed " +
                    "(fail open): " + ex.Message);
                return null;
            }
        }

        // Projectile.Fire postfix: graft D3 identity onto
        // the carrier shot; pool restore for every other
        // shot reusing the slot.
        internal static void ApplyShot(Projectile proj,
            GameObject owner, ProjTeam team)
        {
            if (proj == null)
                return;
            // Duplicate carrier extra (Dec 30): stock
            // HUNTER pair / MISSILE_POD volley second+
            // shots die trail-first, muted in
            // BeforeFireShot. One projectile per trigger.
            if (IsDuplicateShot(s_inFireWindow,
                    s_firedIdentity >= 0,
                    team == ProjTeam.PLAYER))
            {
                s_suppressedDuplicates++;
                D3MissileTrail.KillTrails(proj);
                HideVisual(proj);
                RestoreOrigLight(proj);
                proj.DieNoExplode();
                Debug.Log(kTag + " suppressed duplicate" +
                    " carrier shot type=" + proj.m_type +
                    " count=" + s_suppressedDuplicates);
                return;
            }
            // Cyclone Swarm shot (unit3 shared consumer):
            // graft page numbers + D3Homing + rsa trail,
            // hide stock carrier (pool reuse re-enables
            // via HideVisual below).
            if (team == ProjTeam.PLAYER &&
                D3Cyclone.TryApplySwarmShot(proj, team))
            {
                // Dec 30 (Jason: Cyclone shoot nothing):
                // swarm body was hidden whole, only trail
                // + light stood. mesh_swarm is not in poc
                // (earmark, poc rebuild needs Jason go):
                // interim body = real D3 Cyclone mesh at
                // Swarm size scale + page light, stock
                // carrier hidden by ApplyMeshVisual. If
                // the mesh is missing, carrier stands
                // visible rather than invisible.
                float scale = SwarmBodyScale(1.0f, 2.3598f);
                if (!ApplyMeshVisual(proj, "cyclone",
                        scale))
                {
                    foreach (Renderer mr in
                             proj.GetComponentsInChildren<
                                 Renderer>(true))
                        mr.enabled = true;
                }
                ApplyWeaponLight(proj,
                    new Color(0.5f, 0.5f, 1f), 5f);
                return;
            }
            // Submunition fired by SpawnSubmunitions: apply
            // the D3 spawn page numbers.  Visual: real D3
            // spawn art billboard following the shot
            // (Dec 22 2026 frag -- orangespark IS staged
            // in poc as mat_weaponfx_orangespark_*; the
            // old HideVisual-only path made the 20 frag
            // fragments invisible in Jason's flight).
            // Stock flak mesh stays hidden underneath.
            if (s_pendingSpawn != null
                && team == ProjTeam.PLAYER
                && proj.m_type == ProjPrefab.proj_flak_cannon)
            {
                SpawnState sp = s_pendingSpawn;
                s_pendingSpawn = null;
                SetPrivateFloat(proj, "m_damage",
                    sp.GenericDamage);
                proj.m_damage_robot = sp.GenericDamage;
                proj.m_damage_player = sp.GenericDamage;
                if (sp.LifeS > 0f)
                    SetPrivateFloat(proj, "m_lifetime",
                        sp.LifeS);
                if (sp.SpeedMps > 0f
                    && proj.c_rigidbody != null)
                {
                    Vector3 vel = proj.c_rigidbody.velocity;
                    if (vel.sqrMagnitude > 0.0001f)
                        proj.c_rigidbody.velocity =
                            vel.normalized * sp.SpeedMps;
                    proj.c_rigidbody.drag = 0f;
                    proj.c_rigidbody.angularVelocity =
                        Vector3.zero;
                }
                proj.m_homing_strength = 0f;
                HideVisual(proj);
                D3WeaponExplosion.SpawnFollow(proj,
                    sp.ArtImage, sp.SizeM,
                    sp.LifeS > 0f ? sp.LifeS : 1f,
                    sp.Name ?? sp.Kind);
                RestoreOrigLight(proj);
                return;
            }
            if (!s_active || s_pendingIdentity < 0 ||
                team != ProjTeam.PLAYER)
            {
                // Smart/Cyclone spawn homers (Dec 20 2026):
                // carrier submunitions fired by Explode
                // reach here with no pending identity.
                // D3 spawn pages carry PF_HOMING
                // (SmartPlasmaHomers fov -0.7071, Swarm);
                // track them with the D3 consumer. Spawn
                // phys fields are absent in older
                // sidecars: fall back to the main page
                // phys + carrier speed (named earmark,
                // converter now emits spawn phys).
                bool smartKept = false;
                if (s_active && team == ProjTeam.PLAYER &&
                    s_data != null &&
                    proj.m_type ==
                        ProjPrefab.missile_smart_mini)
                {
                    // Cyclone Swarm is D3Cyclone-owned
                    // (unit3); only Smart carrier minis
                    // track here.
                    D3Sidecar.PlayerSecondaryRecord parent =
                        Record(s_data, 3);
                    // Smart burst cap (Dec 29): stock Nova
                    // Explode spawns 15 minis (18 at
                    // LEVEL_2B); D3 Smart spawns exactly
                    // spawn_count (5) green homers. Extras
                    // die trail-first so no stale streak
                    // detaches into the world.
                    bool burstArmed =
                        D3TrailSyncCore.BurstArmed(
                            Time.time, s_smartBurstUntil);
                    if (D3TrailSyncCore
                            .SmartMiniDecision(burstArmed,
                                s_smartBurstRemaining) == 0)
                    {
                        s_smartBurstKilled++;
                        D3MissileTrail.KillTrails(proj);
                        HideVisual(proj);
                        proj.DieNoExplode();
                        return;
                    }
                    if (burstArmed)
                    {
                        s_smartBurstRemaining--;
                        s_smartBurstKept++;
                        smartKept = true;
                    }
                    if (parent != null &&
                        parent.SpawnCount > 0)
                    {
                        // Spawn-page numbers (Dec 29):
                        // dmg 30 / player 20, speed
                        // 16 m/s, life 6 s, green plasma
                        // mesh + light -- stock Nova mini
                        // numbers/visual no longer stand.
                        if (burstArmed)
                        {
                            SetPrivateFloat(proj,
                                "m_damage",
                                parent.SpawnGenericDamage);
                            proj.m_damage_robot =
                                parent.SpawnGenericDamage;
                            proj.m_damage_player =
                                parent.SpawnPlayerDamage > 0f
                                ? parent.SpawnPlayerDamage
                                : parent
                                    .SpawnGenericDamage;
                            if (parent.SpawnLifeS > 0f)
                                SetPrivateFloat(proj,
                                    "m_lifetime",
                                    parent.SpawnLifeS);
                            if (parent.SpawnSpeedMps > 0f &&
                                proj.c_rigidbody != null)
                            {
                                Vector3 mvel =
                                    proj.c_rigidbody
                                        .velocity;
                                if (mvel.sqrMagnitude >
                                    0.0001f)
                                    proj.c_rigidbody
                                        .velocity =
                                        mvel.normalized *
                                        parent
                                            .SpawnSpeedMps;
                            }
                            ApplyMeshVisual(proj,
                                "plasma");
                            ApplyWeaponLight(proj,
                                parent.LightColor,
                                parent.LightRangeM);
                        }
                        float velMag = proj.c_rigidbody !=
                            null
                            ? proj.c_rigidbody.velocity
                                .magnitude : 0f;
                        bool spawnPhys =
                            parent.SpawnPhysFullRotthrust >
                            0f;
                        D3Homing.Track(proj,
                            parent.SpawnName ?? parent.Name,
                            parent.SpawnHomingFov,
                            100f,
                            parent.SpawnThrustTimeS > 0f
                                ? parent.SpawnThrustTimeS
                                : parent.HomingThrustTimeS,
                            spawnPhys
                                ? parent.SpawnSpeedMps
                                : velMag,
                            spawnPhys
                                ? parent
                                    .SpawnPhysFullRotthrust
                                : parent.PhysFullRotthrust,
                            spawnPhys
                                ? parent.SpawnPhysRotdrag
                                : parent.PhysRotdrag,
                            spawnPhys
                                ? parent.SpawnPhysMass
                                : parent.PhysMass,
                            spawnPhys
                                ? parent.SpawnPhysDrag
                                : 0f,
                            spawnPhys
                                ? parent
                                    .SpawnPhysFullThrust
                                : 0f);
                    }
                }
                if (!smartKept)
                {
                    HideVisual(proj);
                    RestoreOrigLight(proj);
                }
                return;
            }
            D3Sidecar.PlayerSecondaryRecord rec =
                Record(s_data, s_pendingIdentity);
            if (rec == null)
                return;
            s_explodeTracked[proj.GetInstanceID()] =
                new ExplodeState
                {
                    Name = rec.Name,
                    Image = rec.ExplodeImage,
                    SizeM = rec.ExplodeSizeM,
                    TimeS = rec.ExplodeTimeS,
                    ImpactGenericDamage =
                        rec.ImpactGenericDamage,
                    ImpactPlayerDamage =
                        rec.ImpactPlayerDamage,
                    ImpactSizeM = rec.ImpactSizeM,
                    ImpactTimeS = rec.ImpactTimeS,
                    DamageFactor = rec.DamageFactor,
                    GravityTimeS = rec.GravityTimeS,
                    GravitySizeM = rec.GravitySizeM,
                    GravityGenericDamage =
                        rec.GenericDamage,
                    GravityPlayerDamage =
                        rec.PlayerDamage,
                    Kind = rec.Kind,
                };
            // Black Shark (num_bounces 0): wall impact
            // explodes + opens the well; stock VORTEX
            // carrier bounced ~4x (Jason museum).
            if (rec.Kind == "blackshark")
                s_wallExplodeTracked.Add(
                    proj.GetInstanceID());
            // D3 smoke trail (class 11): weapon-page smoke
            // name (rsa for Homing/Smart/Mega/Napalm Rocket/
            // Black Shark) drives D3WeaponTrail puffs from
            // the staged real D3 rsa.oaf frames.
            if (D3WeaponTrail.ShouldTrack(rec.Smoke))
                D3WeaponTrail.Track(proj, rec.Smoke,
                    rec.Name);
            float factor = rec.DamageFactor;
            SetPrivateFloat(proj, "m_damage",
                rec.GenericDamage * factor);
            proj.m_damage_robot = rec.GenericDamage * factor;
            proj.m_damage_player = rec.PlayerDamage * factor;
            if (rec.LifeS > 0f)
                SetPrivateFloat(proj, "m_lifetime", rec.LifeS);
            if (rec.SpeedMps > 0f && proj.c_rigidbody != null)
            {
                Vector3 vel = proj.c_rigidbody.velocity;
                if (vel.sqrMagnitude > 0.0001f)
                    proj.c_rigidbody.velocity =
                        vel.normalized * rec.SpeedMps;
            }
            // Dec 30 class fix (Mega chugging/slow):
            // stock carrier drag/accel/torque fought the
            // D3 page speed (DEVASTATOR lobbed carrier).
            // D3 page speed + homing thrust own motion;
            // carrier physics neutralised on every main.
            if (proj.c_rigidbody != null)
            {
                proj.c_rigidbody.drag = 0f;
                proj.c_rigidbody.angularVelocity =
                    Vector3.zero;
            }
            proj.m_acceleration = 0f;
            // D3 homing (Dec 20 2026): PF_HOMING on the
            // weapon page decides, not the kind table.
            // Homing/Mega/Cyclone/Guided carry it; Smart
            // main does not (its spawn homers do, tracked
            // above); Mega's homing block was null in
            // older sidecars so page fields are the
            // fallback. Guided stays player-steered.
            // Stock carrier homing is disabled on every
            // D3 secondary; D3Homing steers tracked
            // shots at the D3 turn rate.
            const int kPfHoming = 0x80000;
            bool pageHoming =
                (rec.PhysFlags & kPfHoming) != 0;
            if (rec.Guided)
            {
                D3Homing.SuppressCarrier(proj);
                proj.m_lockon_sound = false;
            }
            else if (pageHoming)
            {
                proj.m_lockon_sound = true;
                D3Homing.Track(proj, rec.Name,
                    rec.HasHoming
                        ? rec.HomingFovDot
                        : rec.PageHomingFov,
                    rec.HasHoming
                        ? rec.HomingMaxDistM : 100f,
                    rec.HomingThrustTimeS > 0f
                        ? rec.HomingThrustTimeS
                        : rec.PageThrustTimeS,
                    rec.SpeedMps,
                    rec.PhysFullRotthrust,
                    rec.PhysRotdrag,
                    rec.PhysMass,
                    rec.PhysDrag,
                    rec.PhysFullThrust);
            }
            else
            {
                D3Homing.SuppressCarrier(proj);
            }
            // Submunitions (D3 spawn page): Smart homers
            // ride the carrier nova pattern; Frag particles
            // and Napalm blobs are spawned by our Explode
            // consumer below (stock never reads the spawn
            // fields -- see SpawnState note). The fields are
            // still set for the record / MP data readers.
            if (rec.SpawnCount > 0)
            {
                if (rec.Kind == "smart")
                {
                    proj.m_spawn_proj_count = rec.SpawnCount;
                    proj.m_spawn_proj_type =
                        ProjPrefab.missile_smart_mini;
                }
                else if (SpawnConsumerKind(rec.Kind))
                {
                    proj.m_spawn_proj_count = rec.SpawnCount;
                    proj.m_spawn_proj_type =
                        ProjPrefab.proj_flak_cannon;
                }
                // Cyclone/Mega/Impact spawn is the carrier's
                // own swarm/blast class; count stands.
            }
            if (rec.Kind == "cyclone" &&
                rec.SpawnCount > 0)
            {
                // Shared Swarm spawn consumer (unit3):
                // timeout ring, both sides. Carrier
                // physics neutralised like other spawn
                // kinds; main homing already tracked
                // above via PF_HOMING page fields.
                if (proj.c_rigidbody != null)
                {
                    proj.c_rigidbody.drag = 0f;
                    proj.c_rigidbody.angularVelocity =
                        Vector3.zero;
                }
                proj.m_acceleration = 0f;
                D3Cyclone.TrackMain(proj, false, owner,
                    rec);
            }
            else if (SpawnConsumerKind(rec.Kind)
                && rec.SpawnCount > 0)
            {
                // Neutralise the mine/lobbed carrier physics
                // stock Fire() just applied (creeper: drag
                // 0.8 + random torque; timebomb: roll/bounce
                // + slow-mo/stun on explode). D3 Frag is a
                // straight dumbfire at page speed; Napalm
                // Rocket likewise explodes on impact.
                if (proj.c_rigidbody != null)
                {
                    proj.c_rigidbody.drag = 0f;
                    proj.c_rigidbody.angularVelocity =
                        Vector3.zero;
                }
                proj.m_acceleration = 0f;
                Player ownerPlayer = owner != null
                    ? owner.GetComponent<Player>() : null;
                s_spawnTracked[proj.GetInstanceID()] =
                    new SpawnState
                    {
                        Kind = rec.Kind,
                        Name = rec.Name,
                        Count = rec.SpawnCount,
                        GenericDamage =
                            rec.SpawnGenericDamage,
                        SpeedMps = rec.SpawnSpeedMps,
                        LifeS = rec.SpawnLifeS,
                        ArtImage =
                            !string.IsNullOrEmpty(
                                rec.SpawnParticle)
                            ? rec.SpawnParticle
                            : rec.SpawnFireImage,
                        SizeM = rec.SpawnSizeM,
                        OwnerPlayer = ownerPlayer,
                    };
            }
            if (rec.Kind == "smart" &&
                rec.SpawnCount > 0)
                s_smartCarriers[proj.GetInstanceID()] =
                    rec.SpawnCount;
            if (rec.Guided && !s_guided.Contains(proj))
            {
                s_guided.Add(proj);
                s_guidedSpeed[proj.GetInstanceID()] =
                    rec.SpeedMps;
                // Remote-pilot camera (Dec 29); VR/MP
                // fall back to aim-direction steer.
                bool piloting = D3GuidedPilot.Begin(
                    proj, rec.SpeedMps);
                Debug.Log(kTag + " guided tracked speed=" +
                    rec.SpeedMps + " life=" + rec.LifeS +
                    " steer=" + (piloting
                        ? "remote-pilot" : "direction") +
                    " turn_cap=" +
                    kGuidedTurnDegPerSec + "dps");
            }
            // First shot consumes the pending identity:
            // spawn submunitions firing later in the same
            // MaybeFireMissile call are not the main missile.
            s_firedIdentity = s_pendingIdentity;
            s_pendingIdentity = -1;
            ApplyMeshVisual(proj, rec.MeshKey);
            ApplyWeaponLight(proj, rec.LightColor,
                rec.LightRangeM);
            Debug.Log(kTag + " shot grafted " + rec.Name +
                " mesh=" + rec.MeshKey + " dmg=" +
                rec.GenericDamage + " speed=" + rec.SpeedMps +
                " life=" + rec.LifeS + " carrier=" +
                rec.Carrier + " prefab=" + proj.m_type +
                " gravity=" + rec.GravityTimeS + "s/" +
                rec.GravitySizeM + "m");
        }

        // ProcessCollision prefix gate: tracked Frag /
        // Napalm Rocket hitting a wall explodes (D3)
        // instead of bouncing like the creeper/timebomb
        // carrier. Robot-layer hits run stock (direct
        // damage + Explode, whose postfix spawns).
        internal static bool BeforeCollision(Projectile proj,
            GameObject collider)
        {
            if (proj == null || collider == null
                || (!s_spawnTracked.ContainsKey(
                        proj.GetInstanceID()) &&
                    !s_wallExplodeTracked.Contains(
                        proj.GetInstanceID())))
                return true;
            if (!WallExplodeLayer(collider.layer))
                return true;
            proj.Explode(false);
            return false;
        }

        // Explode prefix (Dec 29): arm the Smart burst
        // cap before stock Explode spawns its 15/18 minis
        // synchronously; guided pilot exits on explode.
        internal static void BeforeExplode(Projectile proj)
        {
            if (proj == null)
                return;
            int count;
            if (s_smartCarriers.TryGetValue(
                    proj.GetInstanceID(), out count))
            {
                s_smartCarriers.Remove(
                    proj.GetInstanceID());
                s_smartBurstRemaining = count;
                s_smartBurstUntil = Time.time +
                    D3TrailSyncCore
                        .kSmartBurstWindowS;
                s_smartBurstKept = 0;
                s_smartBurstKilled = 0;
            }
        }

        // Explode postfix: spawn the D3 submunitions once.
        // Directions are a uniform sphere burst (D3 frag
        // particles / napalm blobs spray outward from the
        // burst point; per-particle drag is not carried in
        // the sidecar spawn block -- named earmark).
        internal static void AfterExplode(Projectile proj)
        {
            if (proj == null)
                return;
            // D3 explode_image visual (Dec 21 2026) for
            // every tracked secondary, spawn-kind or not.
            D3WeaponTrail.Untrack(proj);
            D3GuidedPilot.OnMissileExploded(proj);
            if (s_smartBurstKept + s_smartBurstKilled > 0 &&
                proj.m_type == ProjPrefab.missile_smart)
            {
                Debug.Log(kTag + " smart burst kept=" +
                    s_smartBurstKept + " killed=" +
                    s_smartBurstKilled +
                    " (D3 spawn_count cap)");
                s_smartBurstKept = 0;
                s_smartBurstKilled = 0;
                s_smartBurstUntil = 0f;
                s_smartBurstRemaining = 0;
            }
            // Cyclone main (unit3): timeout spawns Swarm
            // ring, impact does not. Either way handled.
            bool cycloneMain =
                D3Cyclone.AfterExplode(proj);
            ExplodeState ex;
            if (s_explodeTracked.TryGetValue(
                    proj.GetInstanceID(), out ex))
            {
                s_explodeTracked.Remove(proj.GetInstanceID());
                Vector3 epos = proj.c_transform != null
                    ? proj.c_transform.position
                    : proj.transform.position;
                if (!string.IsNullOrEmpty(ex.Image))
                    D3WeaponExplosion.Spawn(epos, ex.Image,
                        ex.SizeM, ex.TimeS, ex.Name);
                // D3 impact shockwave via the proven
                // BarrelBlast wave (linear falloff, LOS,
                // front expansion over impact_time).
                if (SplashDue(ex.ImpactSizeM,
                        ex.ImpactGenericDamage,
                        ex.ImpactPlayerDamage))
                    BarrelBlast.StartWaveInternal(epos,
                        proj.gameObject, ex.ImpactSizeM,
                        ex.ImpactTimeS,
                        SplashDamage(
                            ex.ImpactPlayerDamage,
                            ex.DamageFactor),
                        SplashDamage(
                            ex.ImpactGenericDamage,
                            ex.DamageFactor),
                        ex.Name + " impact");
                s_wallExplodeTracked.Remove(
                    proj.GetInstanceID());
                if (ex.GravityTimeS > 0f &&
                    ex.GravitySizeM > 0f)
                    StartGravityWell(epos, ex);
            }
            SpawnState sp;
            if (!s_spawnTracked.TryGetValue(
                    proj.GetInstanceID(), out sp))
                return;
            s_spawnTracked.Remove(proj.GetInstanceID());
            Player player = sp.OwnerPlayer != null
                ? sp.OwnerPlayer
                : GameManager.m_local_player;
            if (player == null || sp.Count <= 0)
                return;
            Vector3 pos = proj.c_transform != null
                ? proj.c_transform.position
                : proj.transform.position;
            for (int i = 0; i < sp.Count; i++)
            {
                Vector3 dir =
                    UnityEngine.Random.onUnitSphere;
                s_pendingSpawn = sp;
                try
                {
                    ProjectileManager.PlayerFire(player,
                        ProjPrefab.proj_flak_cannon, pos,
                        Quaternion.LookRotation(dir), 0f,
                        WeaponUnlock.LEVEL_0, true, 0);
                }
                finally
                {
                    s_pendingSpawn = null;
                }
            }
            if (!s_spawnLogged)
            {
                s_spawnLogged = true;
                Debug.Log(kTag + " spawn burst " + sp.Name +
                    " kind=" + sp.Kind + " count=" +
                    sp.Count + " dmg=" + sp.GenericDamage +
                    " speed=" + sp.SpeedMps + " life=" +
                    sp.LifeS);
            }
        }


        // ---- Black Shark gravity well (Dec 30) ----
        // D3 page: gravity_time 3 s, gravity_size 100
        // units = 20 m, damage 80. Well opens on explode
        // (impact or timeout), pulls robots + player
        // ship toward centre, damage spread over the
        // well life (not always one-hit: 80 total).
        // Visual: real D3 explode_image art refreshed at
        // centre (named earmark: no D3 black-hole model
        // in poc; art + pull + log are the delivered
        // animation until a poc slice).
        private static void StartGravityWell(Vector3 pos,
            ExplodeState ex)
        {
            var well = new GravityWell
            {
                Pos = pos,
                Until = Time.time + ex.GravityTimeS,
                RadiusM = ex.GravitySizeM,
                GenericDamage = ex.GravityGenericDamage *
                    ex.DamageFactor,
                PlayerDamage = ex.GravityPlayerDamage *
                    ex.DamageFactor,
                TimeS = ex.GravityTimeS,
                Name = ex.Name,
                Image = ex.Image,
                ExplodeSizeM = ex.SizeM,
                NextArtAt = 0f,
            };
            s_gravityWells.Add(well);
            Debug.Log(kTag + " gravity well open " +
                ex.Name + " pos=" + pos.ToString("F1") +
                " radius=" + well.RadiusM + "m time=" +
                well.TimeS + "s dmg=" +
                well.GenericDamage + " pull_max=" +
                kGravityPullMaxMps2 + "m/s2");
        }

        private static DamageInfo GravityDamageInfo(
            float damage, Vector3 center, Vector3 target)
        {
            Vector3 dir = center - target;
            if (dir.sqrMagnitude > 0.0001f)
                dir.Normalize();
            else
                dir = Vector3.up;
            Player player = GameManager.m_local_player;
            return new DamageInfo
            {
                owner = player != null &&
                    player.c_player_ship != null
                    ? player.c_player_ship.gameObject
                    : null,
                damage = damage,
                stun_multiplier = 0f,
                push_force = 0f,
                push_torque = 0f,
                pos = center,
                push_dir = dir,
                type = DamageType.EXPLOSIVE,
                weapon = ProjPrefab.none,
            };
        }

        internal static void TickGravityWells(float dt)
        {
            if (s_gravityWells.Count == 0 || dt <= 0f)
                return;
            float now = Time.time;
            for (int i = s_gravityWells.Count - 1;
                 i >= 0; i--)
            {
                GravityWell well = s_gravityWells[i];
                if (now >= well.Until)
                {
                    Debug.Log(kTag + " gravity well " +
                        "closed " + well.Name +
                        " pulled_robots=" +
                        well.PulledRobots +
                        " pulled_player=" +
                        well.PulledPlayer);
                    s_gravityWells.RemoveAt(i);
                    continue;
                }
                if (now >= well.NextArtAt &&
                    !string.IsNullOrEmpty(well.Image))
                {
                    well.NextArtAt = now + 0.4f;
                    D3WeaponExplosion.Spawn(well.Pos,
                        well.Image, well.ExplodeSizeM,
                        0.45f, well.Name + " well");
                }
                float dps = GravityDps(
                    well.GenericDamage, well.TimeS);
                foreach (Robot robot in
                         RobotAi.AllRobotsCached())
                {
                    if (robot == null || robot.m_dying ||
                        robot.m_is_guide_bot ||
                        robot.c_transform == null)
                        continue;
                    Vector3 rp =
                        robot.c_transform.position;
                    float dist = Vector3.Distance(
                        well.Pos, rp);
                    float accel = GravityPullAccel(
                        dist, well.RadiusM);
                    if (accel <= 0f)
                        continue;
                    well.PulledRobots++;
                    Vector3 dir = dist > 0.01f
                        ? (well.Pos - rp) / dist
                        : Vector3.up;
                    if (robot.c_rigidbody != null)
                        robot.c_rigidbody.velocity +=
                            dir * accel * dt;
                    else
                        robot.c_transform.position +=
                            dir * accel * dt * dt;
                    if (dps > 0f)
                        robot.ApplyDamage(
                            GravityDamageInfo(
                                dps * dt, well.Pos, rp));
                }
                Player player = GameManager.m_local_player;
                PlayerShip ship = player == null ? null
                    : player.c_player_ship;
                if (ship != null && !ship.m_dying &&
                    ship.c_rigidbody != null &&
                    ship.c_transform != null)
                {
                    Vector3 sp =
                        ship.c_transform.position;
                    float dist = Vector3.Distance(
                        well.Pos, sp);
                    float accel = GravityPullAccel(
                        dist, well.RadiusM);
                    if (accel > 0f)
                    {
                        well.PulledPlayer = true;
                        Vector3 dir = dist > 0.01f
                            ? (well.Pos - sp) / dist
                            : Vector3.up;
                        ship.c_rigidbody.velocity +=
                            dir * accel * dt;
                        float pdps = GravityDps(
                            well.PlayerDamage,
                            well.TimeS);
                        if (pdps > 0f)
                            ship.ApplyDamage(
                                GravityDamageInfo(
                                    pdps * dt,
                                    well.Pos, sp));
                    }
                }
            }
        }

        private static void ApplyWeaponLight(Projectile proj,
            Color color, float rangeM)
        {
            if (proj.c_light == null)
                return;
            int instId = proj.GetInstanceID();
            if (!s_origLights.ContainsKey(instId))
                s_origLights[instId] = new OrigLight
                {
                    Color = proj.c_light.color,
                    Range = proj.c_light.range,
                    Intensity = proj.c_light.intensity,
                };
            proj.c_light.color = color;
            if (rangeM > 0f)
                proj.c_light.range = rangeM;
            proj.c_light.intensity = 0.5f;
        }

        private static void RestoreOrigLight(Projectile proj)
        {
            OrigLight orig;
            if (proj.c_light != null &&
                s_origLights.TryGetValue(
                    proj.GetInstanceID(), out orig))
            {
                proj.c_light.color = orig.Color;
                proj.c_light.range = orig.Range;
                proj.c_light.intensity = orig.Intensity;
                s_origLights.Remove(proj.GetInstanceID());
            }
        }

        private static void HideVisual(Projectile proj)
        {
            Transform child = proj.transform.Find(kVisualName);
            if (child == null || !child.gameObject.activeSelf)
                return;
            child.gameObject.SetActive(false);
            foreach (Renderer mr in
                     proj.GetComponentsInChildren<Renderer>(true))
                if (mr.transform != child &&
                    !D3MissileTrail.IsTrailChild(proj, mr))
                    mr.enabled = true;
        }

        private static bool ApplyMeshVisual(Projectile proj,
            string key)
        {
            return ApplyMeshVisual(proj, key, 1f);
        }

        private static bool ApplyMeshVisual(Projectile proj,
            string key, float scale)
        {
            Mesh mesh;
            Material[] mats;
            if (!s_meshes.TryGetValue(key, out mesh) ||
                !s_meshMats.TryGetValue(key, out mats))
            {
                if (s_missLogged.Add("shot:" + key))
                    Debug.Log(kTag + " shot mesh " + key +
                        " missing; stock carrier stands " +
                        "(earmark).");
                HideVisual(proj);
                return false;
            }
            Transform child = proj.transform.Find(kVisualName);
            GameObject go;
            if (child == null)
            {
                go = new GameObject(kVisualName);
                go.transform.SetParent(proj.transform, false);
                go.AddComponent<MeshFilter>();
                go.AddComponent<MeshRenderer>();
            }
            else
                go = child.gameObject;
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            go.GetComponent<MeshRenderer>().sharedMaterials =
                mats;
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale =
                Vector3.one * (scale > 0f ? scale : 1f);
            go.SetActive(true);
            foreach (Renderer mr in
                     proj.GetComponentsInChildren<Renderer>(true))
                if (D3TrailSyncCore.HideRenderer(
                        mr.gameObject == go,
                        D3MissileTrail.IsTrailChild(
                            proj, mr)))
                    mr.enabled = false;
            return true;
        }

        private static readonly Dictionary<string, FieldInfo>
            s_fieldCache = new Dictionary<string, FieldInfo>();

        private static void SetPrivateFloat(object obj,
            string name, float value)
        {
            try
            {
                FieldInfo f;
                if (!s_fieldCache.TryGetValue(name, out f))
                {
                    f = obj.GetType().GetField(name,
                        BindingFlags.NonPublic |
                        BindingFlags.Public |
                        BindingFlags.Instance);
                    s_fieldCache[name] = f;
                }
                if (f != null)
                    f.SetValue(obj, value);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SetPrivateFloat " + name +
                    " failed (fail open): " + ex.Message);
            }
        }
    }

    public class PlayerSecondariesDriver : MonoBehaviour
    {
        private void Update()
        {
            PlayerSecondaries.Tick();
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    public class PlayerSecondaries_PostLoadCleanup
    {
        [HarmonyPriority(460)]
        static void Prefix()
        {
            try { PlayerSecondaries.PreloadAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] PostLoadCleanup " +
                    "prefix failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    public class GameplayManager_StartLevel_PlayerSecondaries
    {
        [HarmonyPriority(460)]
        static void Postfix()
        {
            try { PlayerSecondaries.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] StartLevel postfix " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    public class PlayerSecondaries_Item_OnTriggerEnter
    {
        [HarmonyPriority(440)]
        static bool Prefix(Item __instance, Collider other)
        {
            try
            {
                return !PlayerSecondaries.TryGrantPickup(
                    __instance, other);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] pickup prefix failed " +
                    "(fail open): " + ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Player), "SwitchToNextMissileWithAmmo")]
    public class PlayerSecondaries_SwitchToNextMissile
    {
        static bool Prefix(bool prev)
        {
            try { return !PlayerSecondaries.Cycle(prev); }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] cycle prefix failed " +
                    "(fail open): " + ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Player), "UpdateCurrentMissileName")]
    public class PlayerSecondaries_UpdateCurrentMissileName
    {
        static void Postfix(Player __instance)
        {
            try
            {
                string hud = PlayerSecondaries.HudName();
                if (hud != null && __instance != null &&
                    __instance == GameManager.m_local_player)
                    __instance.CurrentMissileName = hud;
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] HUD postfix failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    // Dec 29 2026: relabel the stock select banner with
    // the D3 identity name (all 10 secondaries). Cyclone
    // guard: the Cyclone secondary (carrier MISSILE_POD)
    // must read CYCLONE SELECTED; Plasma primary must
    // never borrow that name (PlayerWeapons patch).
    [HarmonyPatch(typeof(PlayerShip), "MissileSelectFX")]
    public class PlayerSecondaries_MissileSelectFX
    {
        static void Postfix(PlayerShip __instance)
        {
            try
            {
                if (__instance == null ||
                    !__instance.isLocalPlayer)
                    return;
                string banner =
                    PlayerSecondaries.BannerName();
                if (banner != null)
                    UIElement.WEAPON_SELECT_NAME = banner;
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] banner postfix " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(PlayerShip), "MaybeFireMissile")]
    public class PlayerSecondaries_MaybeFireMissile
    {
        [HarmonyPriority(510)]
        static void Prefix(PlayerShip __instance)
        {
            try
            {
                PlayerSecondaries.BeforeFireMissile(__instance);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] MaybeFireMissile " +
                    "prefix failed (fail open): " + ex.Message);
            }
        }

        [HarmonyPriority(510)]
        static void Postfix(PlayerShip __instance)
        {
            try
            {
                PlayerSecondaries.AfterFireMissile(__instance);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] MaybeFireMissile " +
                    "postfix failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Projectile), "Fire")]
    public class PlayerSecondaries_ProjectileFire
    {
        // Prefix installs the D3 fire clip into the carrier
        // cue (it plays inside Fire); Postfix restores the
        // stock clips/volumes -- restoring after cannot
        // affect the already-started source.
        [HarmonyPriority(500)]
        static void Prefix(Projectile __instance,
            GameObject owner, ProjTeam team)
        {
            try
            {
                PlayerSecondaries.BeforeFireShot(__instance,
                    owner, team);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] Projectile.Fire " +
                    "prefix failed (fail open): " +
                    ex.Message);
            }
        }

        [HarmonyPriority(500)]
        static void Postfix(Projectile __instance,
            GameObject owner, ProjTeam team)
        {
            try
            {
                PlayerSecondaries.AfterFireShot();
                PlayerSecondaries.ApplyShot(__instance, owner,
                    team);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] Projectile.Fire " +
                    "postfix failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Projectile), "ProcessCollision")]
    public class PlayerSecondaries_ProcessCollision
    {
        [HarmonyPriority(500)]
        static bool Prefix(Projectile __instance,
            GameObject collider, Vector3 collision_normal)
        {
            try
            {
                return PlayerSecondaries.BeforeCollision(
                    __instance, collider);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] ProcessCollision " +
                    "prefix failed (fail open): " +
                    ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Projectile), "Explode")]
    public class PlayerSecondaries_Explode
    {
        [HarmonyPriority(600)]
        static void Prefix(Projectile __instance)
        {
            try
            {
                PlayerSecondaries.BeforeExplode(__instance);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] Explode prefix " +
                    "failed (fail open): " + ex.Message);
            }
        }

        [HarmonyPriority(500)]
        static void Postfix(Projectile __instance)
        {
            try
            {
                PlayerSecondaries.AfterExplode(__instance);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Missiles] Explode postfix " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }
}
