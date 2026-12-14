using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 player guns identity core (Wave 3 slice 0 + Vauss
    // slice 1, Dec 14 2026). Census:
    // wave3-player-guns-census-2026-12-14.md sections 5/8.
    //
    // The sidecar player_weapons[] table (extra.hog SHIP page,
    // Pyro-GL) carries 10 D3 primaries; Laser+Super Laser merge
    // on IMPULSE tiers (flight-proven LaserLookSound), leaving
    // 9 identities for 8 Overload slots. Carrier map:
    // Vauss DRILLER, Plasma CYCLONE, Microwave REFLEX, Fusion
    // THUNDERBOLT, MassDriver LANCER, Napalm FLAK, EMD+Omega
    // CRUSHER shared -- the identity layer below distinguishes
    // the shared pair; cycling walks D3 identities, not
    // carriers, so re-selecting CRUSHER toggles EMD<->Omega.
    //
    // This build owns: pickup grant (D3 already-owned
    // semantics), per-gun ammo pools (Vauss/MassDriver/Napalm),
    // quad flag, HUD name, identity cycling, carrier level
    // pinning (LEVEL_0, IMPULSE tier untouched -- stock
    // LEVEL_2A/2B primary patterns never fight D3 identity in
    // a D3 level), save/death/restart re-derivation from item
    // presence (afterburner precedent), a dev grant console
    // command (d3gun) for flight proof on gunless L1, and the
    // Vauss fire consumer. Identities whose fire_built is
    // false keep their carrier's stock fire pattern until
    // their slice -- identity/ammo/HUD/cycle are live, the
    // stock pattern is the named placeholder, never silent.
    //
    // Gate: SP addon level with a bound sidecar carrying
    // player_weapons[]. No/refused/older sidecar = stock
    // weapons whole (converter .sp item types are the old map,
    // which is the stock fallback). MP untouched.
    //
    // Poc load timing (Dec 14 lesson): Vauss poc assets are
    // PRELOADED in the PostLoadCleanup Prefix while the bundle
    // is still loaded; first-shot lazy loading fails open to
    // stock visuals silently, so it is never the only path.
    // No Vauss poc clip/mesh is staged yet (slice 1 staging
    // debt, named): preload attempts the sidecar-named clip
    // and logs the miss once; fire uses the stock DRILLER
    // projectile/cue with D3 damage/speed/life/cadence/ammo.
    internal static class PlayerWeapons
    {
        private const string kTag = "[D3PlayerWeapons]";
        internal const float kGateRadius = 2.0f;
        private const float kEnforceSeconds = 10f;
        // D3 already-owned energy-gun pickup grant. D3 source
        // gives energy when ammo_count is 0 (multisafe.cpp);
        // 20 is the stock owned-energy-weapon amount the Super
        // Laser path already uses. Named tuning, flight-tunable.
        internal const float kOwnedEnergyGrant = 20f;

        private static bool s_active;
        private static D3Sidecar.SidecarData s_data;
        private static readonly bool[] s_owned = new bool[10];
        private static readonly int[] s_ammo = new int[10];
        private static int s_selected; // D3 primary index
        private static bool s_quad;
        private static bool s_superLaser;
        private static int s_vaussStep;
        private static bool s_pendingVauss;
        private static float s_enforceUntil;
        private static GameObject s_driver;
        private static AudioClip s_vaussClip;
        private static bool s_vaussClipMissLogged;

        // ---- pure decisions (offline-verifier driven) ----

        // D3 pickup grant: returns the ammo pool after the
        // grant; energyGrant is set when an already-owned
        // energy gun (ammo_count 0) converts to energy.
        // accepted=false = full pool, item stays (stock refusal
        // shape). New gun with ammo_count>0 grants that ammo;
        // new energy gun grants no pool.
        internal static int GrantDecision(bool owned, int pool,
            int maxAmmo, int ammoCount, out bool accepted,
            out float energyGrant)
        {
            energyGrant = 0f;
            if (ammoCount > 0)
            {
                int capped = maxAmmo > 0
                    ? Math.Min(maxAmmo, pool + ammoCount)
                    : pool + ammoCount;
                accepted = !owned || capped > pool;
                return capped;
            }
            accepted = true;
            if (owned)
                energyGrant = kOwnedEnergyGrant;
            return pool;
        }

        // Ammo pickup: pool after, accepted=false when full.
        internal static int AmmoDecision(int pool, int maxAmmo,
            int ammoCount, out bool accepted)
        {
            int capped = maxAmmo > 0
                ? Math.Min(maxAmmo, pool + Math.Max(0, ammoCount))
                : pool + Math.Max(0, ammoCount);
            accepted = capped > pool;
            return capped;
        }

        // Identity cycle: next owned identity that can fire,
        // walking D3 index order (shared carrier toggles
        // naturally). Returns current when nothing else can
        // fire. Laser (0) is always owned by the caller.
        internal static int CycleNext(bool[] owned, bool[] canFire,
            int current, bool prev)
        {
            for (int step = 1; step <= 10; step++)
            {
                int idx = ((current + (prev ? -step : step)) % 10
                    + 10) % 10;
                if (owned[idx] && canFire[idx])
                    return idx;
            }
            return current;
        }

        // D3 auto-select (weapon.cpp AutoSelectWeapon): a new
        // gun is selected only if it outranks the current
        // identity AND the current cannot fire. (Whose rule
        // wins vs Overload autoswitch is Jason's open call,
        // census section 10; D3 rule is the default.)
        internal static bool AutoSelect(int newIndex,
            int currentIndex, bool currentCanFire)
        {
            return newIndex > currentIndex && !currentCanFire;
        }

        // HUD ammo text: tenths guns (SFF_TENTHS, Napalm)
        // display pool/10 with one decimal; plain pools show
        // rounds; energy guns show nothing here (stock energy
        // readout stands).
        internal static string HudAmmoText(int pool, int fireFlags,
            float ammoUsage)
        {
            if (ammoUsage <= 0f)
                return null;
            if ((fireFlags & 8) != 0)
                return (pool / 10f).ToString("0.0");
            return pool.ToString();
        }

        // Save/death re-derivation: a gun is owned when at
        // least one of its placed pickups is absent from the
        // world (collected), or when no pickup is placed but
        // the carrier was unlocked in the save. All pickups
        // present = not collected yet. Ammo re-grants the
        // collected pickups' full amounts capped at max --
        // spent ammo is not recoverable from item presence, so
        // reload is generous, never fail-open to zero/stock.
        internal static bool DeriveOwned(int placed, int present,
            bool carrierUnlockedInSave)
        {
            if (placed > 0)
                return present < placed;
            return carrierUnlockedInSave;
        }


        internal static bool TryCarrier(string name,
            out WeaponType carrier)
        {
            switch (name)
            {
                case "IMPULSE": carrier = WeaponType.IMPULSE; return true;
                case "CYCLONE": carrier = WeaponType.CYCLONE; return true;
                case "REFLEX": carrier = WeaponType.REFLEX; return true;
                case "CRUSHER": carrier = WeaponType.CRUSHER; return true;
                case "DRILLER": carrier = WeaponType.DRILLER; return true;
                case "FLAK": carrier = WeaponType.FLAK; return true;
                case "THUNDERBOLT":
                    carrier = WeaponType.THUNDERBOLT; return true;
                case "LANCER": carrier = WeaponType.LANCER; return true;
                default: carrier = WeaponType.IMPULSE; return false;
            }
        }

        internal static D3Sidecar.PlayerWeaponRecord Record(
            D3Sidecar.SidecarData data, int index)
        {
            if (data == null)
                return null;
            foreach (D3Sidecar.PlayerWeaponRecord rec
                     in data.PlayerWeapons)
                if (rec.Index == index)
                    return rec;
            return null;
        }

        internal static bool CanFireIndex(int index, float energy)
        {
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, index);
            if (rec == null)
                return index == 0;
            if (rec.AmmoUsage > 0f)
                return s_ammo[index] >= (int)Math.Ceiling(
                    rec.AmmoUsage);
            return energy > 0f;
        }

        // ---- lifecycle ----

        internal static void PreloadAssets()
        {
            // PostLoadCleanup Prefix: bundle still loaded.
            s_vaussClipMissLogged = false;
            if (s_vaussClip != null)
                return;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    if (bundle == null)
                        continue;
                    AudioClip clip = bundle.LoadAsset<AudioClip>(
                        "WpnPyroGLVaussSteadyFire");
                    if (clip != null)
                    {
                        s_vaussClip = clip;
                        Debug.Log(kTag + " preloaded Vauss clip " +
                            clip.name);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " preload failed (fail open): " +
                    ex.Message);
            }
        }

        internal static void StartLevel()
        {
            s_active = false;
            s_data = null;
            s_selected = 0;
            s_quad = false;
            s_superLaser = false;
            s_vaussStep = 0;
            s_pendingVauss = false;
            for (int i = 0; i < 10; i++)
            {
                s_owned[i] = false;
                s_ammo[i] = 0;
            }
            s_owned[0] = true; // Laser always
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
            if (data == null || data.PlayerWeapons.Count == 0)
            {
                Debug.Log(kTag + " no player_weapons section; " +
                    "stock weapons stand.");
                return;
            }
            s_data = data;
            s_active = true;
            DeriveFromWorld(data);
            ApplyCarrierState("StartLevel");
            s_enforceUntil = Time.time + kEnforceSeconds;
            s_driver = new GameObject("PlayerWeaponsDriver");
            s_driver.AddComponent<PlayerWeaponsDriver>();
            Debug.Log(kTag + " active: owned=[" +
                OwnedList() + "] selected=" + s_selected +
                " quad=" + s_quad + " super=" + s_superLaser);
        }

        private static string OwnedList()
        {
            var names = new List<string>();
            for (int i = 0; i < 10; i++)
                if (s_owned[i])
                    names.Add(i.ToString());
            return string.Join(",", names.ToArray());
        }

        private static void DeriveFromWorld(
            D3Sidecar.SidecarData data)
        {
            Player player = GameManager.m_local_player;
            // Count placed vs present per identity/quad/super.
            int[] placed = new int[10];
            int[] present = new int[10];
            int[] collectedAmmo = new int[10];
            int quadPlaced = 0, quadPresent = 0;
            foreach (D3Sidecar.PickupRecord rec in data.Pickups)
            {
                if (rec.Role == "quad")
                    quadPlaced++;
                else if (rec.PlayerWeaponIndex >= 0 &&
                         (rec.Role == "player_gun" ||
                          rec.Role == "super_laser"))
                    placed[rec.PlayerWeaponIndex]++;
            }
            foreach (Item item in
                     UnityEngine.Object.FindObjectsOfType<Item>())
            {
                if (item == null || item.transform == null)
                    continue;
                D3Sidecar.PickupRecord rec = MatchPickup(data,
                    item.transform.position);
                if (rec == null)
                    continue;
                if (rec.Role == "quad")
                    quadPresent++;
                else if (rec.PlayerWeaponIndex >= 0 &&
                         (rec.Role == "player_gun" ||
                          rec.Role == "super_laser"))
                    present[rec.PlayerWeaponIndex]++;
            }
            for (int i = 1; i < 10; i++)
            {
                D3Sidecar.PlayerWeaponRecord rec = Record(data, i);
                bool carrierUnlocked = false;
                if (player != null && rec != null)
                {
                    WeaponType carrier;
                    if (TryCarrier(rec.Carrier, out carrier))
                        carrierUnlocked =
                            player.m_weapon_level[(int)carrier] !=
                            WeaponUnlock.LOCKED &&
                            carrier != WeaponType.IMPULSE;
                }
                s_owned[i] = DeriveOwned(placed[i], present[i],
                    carrierUnlocked);
                if (s_owned[i] && rec != null &&
                    rec.PickupAmmoCount > 0)
                {
                    int collected = Math.Max(0,
                        placed[i] - present[i]);
                    collectedAmmo[i] = collected *
                        rec.PickupAmmoCount;
                    // Ammo pickups collected add their amounts.
                    foreach (D3Sidecar.PickupRecord p in
                             data.Pickups)
                        if (p.Role == "player_ammo" &&
                            p.PlayerWeaponIndex == i &&
                            p.D3AmmoCount > 0 &&
                            !ItemPresentAt(data, p.Pos))
                            collectedAmmo[i] += p.D3AmmoCount;
                    s_ammo[i] = rec.MaxAmmo > 0
                        ? Math.Min(rec.MaxAmmo, collectedAmmo[i])
                        : collectedAmmo[i];
                }
            }
            s_superLaser = s_owned[5];
            s_quad = DeriveOwned(quadPlaced, quadPresent, false);
            // Selected identity from the saved carrier; shared
            // CRUSHER defaults to EMD (named: identity is not
            // in the stock save).
            s_selected = 0;
            if (player != null)
            {
                for (int i = 9; i >= 1; i--)
                {
                    D3Sidecar.PlayerWeaponRecord rec =
                        Record(data, i);
                    WeaponType carrier;
                    if (rec != null && s_owned[i] &&
                        TryCarrier(rec.Carrier, out carrier) &&
                        carrier == player.m_weapon_type &&
                        carrier != WeaponType.CRUSHER)
                    {
                        s_selected = i;
                        break;
                    }
                }
                if (player.m_weapon_type == WeaponType.CRUSHER)
                    s_selected = s_owned[8] ? 8
                        : (s_owned[9] ? 9 : 0);
            }
            if (!s_owned[s_selected])
                s_selected = 0;
        }

        private static bool ItemPresentAt(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            foreach (Item item in
                     UnityEngine.Object.FindObjectsOfType<Item>())
            {
                if (item == null || item.transform == null)
                    continue;
                if (Vector3.Distance(item.transform.position, pos)
                        <= kGateRadius)
                    return true;
            }
            return false;
        }

        internal static D3Sidecar.PickupRecord MatchPickup(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            D3Sidecar.PickupRecord best = null;
            float bestDist = float.MaxValue;
            foreach (D3Sidecar.PickupRecord rec in data.Pickups)
            {
                if (rec.Role != "player_gun" &&
                    rec.Role != "player_ammo" &&
                    rec.Role != "quad" &&
                    rec.Role != "super_laser")
                    continue;
                float d = Vector3.Distance(pos, rec.Pos);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = rec;
                }
            }
            return bestDist <= kGateRadius ? best : null;
        }

        // Pin carrier unlocks to identity ownership: owned
        // carriers LEVEL_0 (IMPULSE keeps its laser tier),
        // unowned carriers LOCKED so stock cycling/upgrade
        // patterns cannot surface a gun D3 has not granted.
        private static void ApplyCarrierState(string why)
        {
            Player player = GameManager.m_local_player;
            if (player == null || s_data == null)
                return;
            var carrierOwned = new Dictionary<WeaponType, bool>();
            for (int i = 1; i < 10; i++)
            {
                D3Sidecar.PlayerWeaponRecord rec =
                    Record(s_data, i);
                WeaponType carrier;
                if (rec == null ||
                    !TryCarrier(rec.Carrier, out carrier) ||
                    carrier == WeaponType.IMPULSE)
                    continue;
                bool cur;
                carrierOwned.TryGetValue(carrier, out cur);
                carrierOwned[carrier] = cur || s_owned[i];
            }
            foreach (KeyValuePair<WeaponType, bool> kv
                     in carrierOwned)
            {
                player.m_weapon_level[(int)kv.Key] = kv.Value
                    ? WeaponUnlock.LEVEL_0
                    : WeaponUnlock.LOCKED;
            }
            D3Sidecar.PlayerWeaponRecord sel =
                Record(s_data, s_selected);
            WeaponType selCarrier;
            if (sel != null &&
                TryCarrier(sel.Carrier, out selCarrier))
                player.Networkm_weapon_type = selCarrier;
            player.UpdateCurrentWeaponName();
            SyncStockAmmo(player);
        }

        // Stock m_ammo is the HUD pool for ammo carriers; mirror
        // the selected identity's pool scaled into the stock
        // 0-500 range so the readout moves with D3 ammo. The
        // exact D3 count rides the HUD name (UpdateCurrent-
        // WeaponName postfix). Named approximation.
        private static void SyncStockAmmo(Player player)
        {
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, s_selected);
            if (rec == null || rec.AmmoUsage <= 0f ||
                rec.MaxAmmo <= 0)
                return;
            player.m_ammo = Math.Min(500,
                (int)Math.Round(500f * s_ammo[s_selected] /
                    rec.MaxAmmo));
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
            // Re-assert against late Deserialize/Initialize
            // order (afterburner pattern): a save load that
            // restores stock unlocks cannot fail open.
            ApplyCarrierState("ticker");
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
                player.c_player_ship.WeaponSelectFX();
            Debug.Log(kTag + " selected " + index + " (" + why +
                ") ammo=" + s_ammo[index]);
        }

        // Dev grant for flight proof (L1 has no non-laser gun,
        // L2 parked): uConsole "d3gun <index|name|all|quad>".
        // Gated to an active D3 identity level; never MP.
        internal static void DevGrantCommand()
        {
            try
            {
                if (!s_active)
                {
                    Debug.Log(kTag + " d3gun: identity core not " +
                        "active on this level.");
                    return;
                }
                string arg = uConsole.GetNumParameters() > 0
                    ? uConsole.GetString() : "all";
                if (arg == "quad")
                {
                    s_quad = true;
                    Debug.Log(kTag + " dev grant quad");
                    return;
                }
                for (int i = 1; i < 10; i++)
                {
                    D3Sidecar.PlayerWeaponRecord rec =
                        Record(s_data, i);
                    if (rec == null)
                        continue;
                    if (arg != "all" && arg != i.ToString() &&
                        !string.Equals(arg, rec.Name,
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    s_owned[i] = true;
                    if (rec.MaxAmmo > 0)
                        s_ammo[i] = rec.MaxAmmo;
                    if (i == 5)
                        s_superLaser = true;
                    Debug.Log(kTag + " dev grant " + i + " " +
                        rec.Name + " ammo=" + s_ammo[i]);
                    if (arg != "all")
                        SelectIdentity(i, "dev grant");
                }
                ApplyCarrierState("dev grant");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " d3gun failed: " + ex.Message);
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
            // Returns true when we own the pickup (original
            // skipped), false to let stock run.
            if (!s_active || item == null)
                return false;
            D3Sidecar.PickupRecord rec = MatchPickup(s_data,
                item.transform.position);
            if (rec == null || rec.Role == "super_laser")
                return false; // LaserPickupUpgrade owns super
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
            Player player = ship.c_player;
            bool accepted;
            string hud = null;
            if (rec.Role == "quad")
            {
                accepted = !s_quad;
                if (accepted)
                {
                    s_quad = true;
                    hud = "QUAD LASER";
                }
                else
                    accepted = player.AddEnergy(kOwnedEnergyGrant);
            }
            else if (rec.Role == "player_ammo")
            {
                int idx = rec.PlayerWeaponIndex;
                D3Sidecar.PlayerWeaponRecord gun =
                    Record(s_data, idx);
                int pool = AmmoDecision(s_ammo[idx],
                    gun != null ? gun.MaxAmmo : 0,
                    Math.Max(0, rec.D3AmmoCount), out accepted);
                if (accepted)
                {
                    s_ammo[idx] = pool;
                    hud = (gun != null ? gun.Name : "AMMO") +
                        " AMMO " + pool;
                }
            }
            else // player_gun
            {
                int idx = rec.PlayerWeaponIndex;
                D3Sidecar.PlayerWeaponRecord gun =
                    Record(s_data, idx);
                if (gun == null)
                    return false;
                bool wasOwned = s_owned[idx];
                float energyGrant;
                int pool = GrantDecision(wasOwned, s_ammo[idx],
                    gun.MaxAmmo, Math.Max(0, rec.D3AmmoCount),
                    out accepted, out energyGrant);
                if (!accepted)
                    return true; // full: leave item, skip stock
                s_ammo[idx] = pool;
                s_owned[idx] = true;
                if (energyGrant > 0f)
                    player.AddEnergy(energyGrant);
                hud = gun.Name.ToUpperInvariant() +
                    (wasOwned ? " AMMO " + pool : " ACQUIRED");
                float energy = (float)player.m_energy;
                if (!wasOwned && AutoSelect(idx, s_selected,
                        CanFireIndex(s_selected, energy)))
                    SelectIdentity(idx, "auto-select");
            }
            if (!accepted)
                return true;
            // Stock pickup tail (LaserPickupUpgrade template).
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
            if (hud != null)
                player.CallTargetAddHUDMessage(
                    player.connectionToClient, hud, -1,
                    priority: false);
            Debug.Log(kTag + " pickup " + rec.Role + " idx=" +
                rec.PlayerWeaponIndex + " owned=[" + OwnedList() +
                "] selected=" + s_selected);
            return true;
        }

        // ---- Vauss fire (slice 1) ----

        internal static bool TryFireVauss(PlayerShip ship)
        {
            if (!s_active || s_selected != 1 || ship == null ||
                ship.c_player == null)
                return false;
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, 1);
            if (rec == null)
                return false;
            if (ship.m_refire_time > 0f || ship.c_player.m_spectator)
                return true; // own the cadence, skip stock
            int cost = (int)Math.Ceiling(rec.AmmoUsage);
            if (s_ammo[1] < cost)
            {
                ship.m_refire_time = 0.5f;
                Debug.Log(kTag + " Vauss dry (ammo " + s_ammo[1] +
                    "); selecting Laser");
                SelectIdentity(0, "vauss dry");
                return true;
            }
            s_ammo[1] -= cost;
            // Masks [4,2] alternate gunpoints; right/left muzzle
            // mapping is the named assumption until poc gunpoint
            // geometry is staged.
            Transform muzzle = (s_vaussStep % 2 == 0)
                ? ship.m_muzzle_right : ship.m_muzzle_left;
            s_vaussStep++;
            s_pendingVauss = true;
            try
            {
                ProjectileManager.PlayerFire(ship.c_player,
                    ProjPrefab.proj_driller, muzzle.position,
                    ship.c_transform.localRotation, 0f,
                    WeaponUnlock.LEVEL_0, false, s_vaussStep % 2);
            }
            finally
            {
                s_pendingVauss = false;
            }
            float wait = rec.Waits.Length > 0 ? rec.Waits[0] : 0.1f;
            ship.m_refire_time += wait;
            ship.c_player.PlayCameraShake(
                CameraShakeType.FIRE_DRILLER, 0.7f, 0.7f);
            if (s_vaussClip == null && !s_vaussClipMissLogged)
            {
                s_vaussClipMissLogged = true;
                Debug.Log(kTag + " Vauss poc clip not staged; " +
                    "stock DRILLER cue stands (named debt).");
            }
            SyncStockAmmo(ship.c_player);
            return true;
        }

        internal static void ApplyVaussShot(Projectile proj,
            GameObject owner, ProjTeam team)
        {
            if (!s_pendingVauss || proj == null ||
                team != ProjTeam.PLAYER)
                return;
            D3Sidecar.PlayerWeaponRecord rec = Record(s_data, 1);
            if (rec == null)
                return;
            SetPrivateFloat(proj, "m_damage",
                rec.GenericDamage * rec.DamageFactor);
            if (rec.AppliedLifeS > 0f)
                SetPrivateFloat(proj, "m_lifetime",
                    rec.AppliedLifeS);
            if (rec.AppliedSpeedMps > 0f &&
                proj.c_rigidbody != null)
            {
                Vector3 vel = proj.c_rigidbody.velocity;
                if (vel.sqrMagnitude > 0.0001f)
                    proj.c_rigidbody.velocity =
                        vel.normalized * rec.AppliedSpeedMps;
            }
        }

        private static readonly Dictionary<string, FieldInfo>
            s_fieldCache = new Dictionary<string, FieldInfo>();

        private static void SetPrivateFloat(object obj, string name,
            float value)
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

        internal static string HudName()
        {
            if (!s_active)
                return null;
            D3Sidecar.PlayerWeaponRecord rec =
                Record(s_data, s_selected);
            if (rec == null)
                return null;
            string name = rec.Name.ToUpperInvariant();
            if (s_selected == 0 && s_superLaser)
                name = "SUPER LASER";
            if ((s_selected == 0 || s_selected == 5) && s_quad)
                name += " QUAD";
            string ammo = HudAmmoText(s_ammo[s_selected],
                rec.FireFlags, rec.AmmoUsage);
            return ammo == null ? name : name + " " + ammo;
        }

        internal static bool IsActive
        {
            get { return s_active; }
        }

        internal static int Selected
        {
            get { return s_selected; }
        }

        internal static bool Cycle(bool prev)
        {
            if (!s_active)
                return false;
            Player player = GameManager.m_local_player;
            float energy = player != null
                ? (float)player.m_energy : 100f;
            bool[] canFire = new bool[10];
            for (int i = 0; i < 10; i++)
                canFire[i] = CanFireIndex(i, energy);
            int next = CycleNext(s_owned, canFire, s_selected,
                prev);
            if (next != s_selected)
                SelectIdentity(next, prev ? "cycle prev"
                    : "cycle next");
            return true; // identity layer owns cycling here
        }
    }

    public class PlayerWeaponsDriver : MonoBehaviour
    {
        private void Update()
        {
            PlayerWeapons.Tick();
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixPlayerWeapons)]
    public class PlayerWeapons_PostLoadCleanup
    {
        static void Prefix()
        {
            try { PlayerWeapons.PreloadAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] PostLoadCleanup " +
                    "prefix failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelPlayerWeapons)]
    public class GameplayManager_StartLevel_PlayerWeapons
    {
        static void Postfix()
        {
            try { PlayerWeapons.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] StartLevel postfix " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    [HarmonyPriority(450)]
    public class PlayerWeapons_Item_OnTriggerEnter
    {
        static bool Prefix(Item __instance, Collider other)
        {
            try
            {
                return !PlayerWeapons.TryGrantPickup(__instance,
                    other);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] pickup prefix " +
                    "failed (fail open): " + ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Player), "NextWeapon")]
    public class PlayerWeapons_NextWeapon
    {
        static bool Prefix(bool prev)
        {
            try { return !PlayerWeapons.Cycle(prev); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] NextWeapon prefix " +
                    "failed (fail open): " + ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Player), "UpdateCurrentWeaponName")]
    public class PlayerWeapons_UpdateCurrentWeaponName
    {
        static void Postfix(Player __instance)
        {
            try
            {
                string hud = PlayerWeapons.HudName();
                if (hud != null && __instance != null &&
                    __instance == GameManager.m_local_player)
                    __instance.CurrentWeaponName = hud;
            }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] HUD postfix failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(PlayerShip), "MaybeFireWeapon")]
    public class PlayerWeapons_MaybeFireWeapon
    {
        static bool Prefix(PlayerShip __instance)
        {
            try { return !PlayerWeapons.TryFireVauss(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] MaybeFire prefix " +
                    "failed (fail open): " + ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Projectile), "Fire")]
    public class PlayerWeapons_ProjectileFire
    {
        [HarmonyPriority(510)]
        static void Postfix(Projectile __instance,
            GameObject owner, ProjTeam team)
        {
            try
            {
                PlayerWeapons.ApplyVaussShot(__instance, owner,
                    team);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3PlayerWeapons] Projectile.Fire " +
                    "postfix failed (fail open): " + ex.Message);
            }
        }
    }
}
