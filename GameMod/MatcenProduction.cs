using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // Matcen production completion (Dec 22 2026, grind class 9:
    // vehicles/actors + powerup matcens). Two consumers for the
    // full MTCN carry that landed Dec 21 (prods[] with
    // name/time/max/priority/kind on every matcen record):
    //
    //   Powerup spawner: powerup-kind prod slots produce real
    //   pickups -- both in matcens_unemitted[] (powerup-only and
    //   mixed vehicle/powerup records such as L13 Artillator1/2,
    //   whose emit_reason says vehicle_only but whose slots are
    //   mostly powerups) and dropped powerup slots inside
    //   emitting enemy matcens (L12 Smart/Mega, L14 West Dock /
    //   Parts Room). Census Dec 22: 44 powerup slots in 15 SP
    //   levels (27 unemitted + 17 in emitting matcens); 43 have
    //   a pickup identity below, Mystery (L10 MemPlasmaMatcen,
    //   mysteryorb.OOF) has no consumer and is skipped loud --
    //   named earmark, never a wrong-identity energy orb.
    //   Timing is D3-true from the carry: first production at
    //   preprod_time + slot time, then postprod_time + next
    //   slot time; per-slot max bounds alive of that type,
    //   max_alive_children bounds alive from the matcen,
    //   max_prod bounds total-ever (powerup spawns plus, for
    //   emitting matcens, the stock enemy total). Slot choice:
    //   status bit 64 (spawn_random) = priority-weighted,
    //   otherwise sequential in D3 slot order. Production is
    //   gated like the stock engine: player within 50 m, and
    //   for emitting matcens the stock RobotMatcen activated.
    //   Unemitted matcens have no stock device and no script
    //   activation consumer yet, so they produce on the 50 m
    //   gate alone -- named approximation, bounded by the D3
    //   caps above. Spawned items bind a PickupIdentity record
    //   (role/carrier/indices/ammo_count from the converter
    //   tables, verifier-checked against them) so every grant
    //   consumer sees the D3 identity, and wear the real D3
    //   visual via the existing graft paths where one exists.
    //   No dummy stock RobotMatcen is ever emitted for these.
    //
    //   >2-slot enemy rotation: the converter truncates enemy
    //   prods to the stock 2 slots (d3_logic.py), so 6 matcens
    //   (L2 LowerInnerTowerMatC 4 slots, L3 DatlinkMatcen,
    //   L13 Cargo Acc, L14 Emitter Room, L15 MatCen3/4) never
    //   spawned their 3rd/4th D3 types. For bound matcens with
    //   >2 enemy slots this consumer chooses the next prod
    //   (same priority/sequential rule, per-slot alive max)
    //   in the SpawnRobot prefix, points both stock spawn
    //   slots at its EnemyType, and publishes the chosen prod
    //   in a registry the identity consumers (BotWeapons,
    //   RobotHp, RobotAi, DoorBotSounds, MatcenSkinFix,
    //   MatcenD3BotFix) consult before their prod_1/prod_2
    //   choice -- identity follows the rotation, never the
    //   truncated pair. Skin clone materials are registered
    //   in the .sp only for prod_1/prod_2, so a rotation spawn
    //   beyond them skips the v1 skin (logged) and relies on
    //   the D3 body graft; converter all-prod skin
    //   registration is the named follow-up.
    //
    // Fail-open per record/slot: one bad record never kills
    // the sidecar or the other producers. Multiplayer and
    // non-addon levels untouched (MatcenD3Consumer gates).
    internal static class MatcenProduction
    {
        internal const string kTag = "[MatcenProd]";
        internal const float kGateM = 50f;

        // ---- pickup identity table (pure, verifier driven) ----
        // One row per D3 powerup generic that appears as a
        // matcen prod in the 15 SP levels (Dec 22 census).
        // Role/carrier/indices/ammo_count mirror the converter
        // (resolve_overload_item_ex, player_pickup_identity,
        // player_secondary_pickup_identity, table.gam
        // ammo_count); tools/verify_vehicles_actors_dec22.py
        // re-derives every row from the converter and fails on
        // drift. Carrier is the sidecar item_type form, except
        // Shield/Smart where the record form is the stock
        // suffix (SHIELD/SMART) so PickupIdentity carrier
        // matching (suffix rule) binds the spawned item --
        // the converter forms SHIELDS/NOVA never suffix-match
        // POWERUP_SHIELD/MISSILE_SMART.
        internal class Identity
        {
            public string Name;
            public string Role;
            public string Carrier;
            public ItemType StockType;
            public ItemPrefab Prefab;
            public int WeaponIndex;
            public int SecondaryIndex;
            public int AmmoCount;
        }

        private static Identity Id(string name, string role,
            string carrier, ItemType stock, ItemPrefab prefab,
            int weaponIndex, int secondaryIndex, int ammoCount)
        {
            return new Identity
            {
                Name = name, Role = role, Carrier = carrier,
                StockType = stock, Prefab = prefab,
                WeaponIndex = weaponIndex,
                SecondaryIndex = secondaryIndex,
                AmmoCount = ammoCount,
            };
        }

        internal static readonly Identity[] kIdentities =
        {
            Id("buddyassist", "pickup", "AMMO",
                ItemType.POWERUP_AMMO,
                ItemPrefab.entity_item_ammo, -1, -1, 0),
            Id("buddyspeed", "pickup", "AMMO",
                ItemType.POWERUP_AMMO,
                ItemPrefab.entity_item_ammo, -1, -1, 0),
            Id("Energy", "pickup", "ENERGY",
                ItemType.POWERUP_ENERGY,
                ItemPrefab.entity_item_energy, -1, -1, 0),
            Id("Shield", "pickup", "SHIELD",
                ItemType.POWERUP_SHIELD,
                ItemPrefab.entity_item_shields, -1, -1, 0),
            Id("Smart", "player_secondary", "SMART",
                ItemType.MISSILE_SMART,
                ItemPrefab.entity_item_nova, -1, 3, 1),
            Id("Mega", "player_secondary", "DEVASTATOR",
                ItemType.MISSILE_DEVASTATOR,
                ItemPrefab.entity_item_devastator, -1, 4, 1),
            Id("Frag", "player_secondary", "CREEPER",
                ItemType.MISSILE_CREEPER,
                ItemPrefab.entity_item_creeper, -1, 5, 1),
            Id("4packFrag", "player_secondary", "CREEPER",
                ItemType.MISSILE_CREEPER,
                ItemPrefab.entity_item_creeper, -1, 5, 4),
            Id("4packGuided", "player_secondary", "HUNTER",
                ItemType.MISSILE_HUNTER,
                ItemPrefab.entity_item_hunter4pack, -1, 6, 4),
            Id("Guided", "player_secondary", "HUNTER",
                ItemType.MISSILE_HUNTER,
                ItemPrefab.entity_item_hunter4pack, -1, 6, 1),
            Id("Homing", "player_secondary", "HUNTER",
                ItemType.MISSILE_HUNTER,
                ItemPrefab.entity_item_hunter4pack, -1, 1, 1),
            Id("4packConc", "player_secondary", "FALCON",
                ItemType.MISSILE_FALCON,
                ItemPrefab.entity_item_falcon4pack, -1, 0, 4),
            Id("ImpactMortar", "player_secondary", "TIMEBOMB",
                ItemType.MISSILE_TIMEBOMB,
                ItemPrefab.entity_item_timebomb, -1, 2, 1),
            Id("NapalmRocket", "player_secondary", "TIMEBOMB",
                ItemType.MISSILE_TIMEBOMB,
                ItemPrefab.entity_item_timebomb, -1, 7, 1),
            Id("Blackshark", "player_secondary", "VORTEX",
                ItemType.MISSILE_VORTEX,
                ItemPrefab.entity_item_vortex, -1, 9, 1),
            Id("MassDriverAmmo", "player_ammo", "AMMO",
                ItemType.POWERUP_AMMO,
                ItemPrefab.entity_item_ammo, 6, -1, 5),
            Id("Vauss clip", "player_ammo", "AMMO",
                ItemType.POWERUP_AMMO,
                ItemPrefab.entity_item_ammo, 1, -1, 1250),
            Id("NapalmTank", "player_ammo", "AMMO",
                ItemType.POWERUP_AMMO,
                ItemPrefab.entity_item_ammo, 7, -1, 100),
            Id("Microwave", "player_gun", "DRILLER",
                ItemType.WEAPON_DRILLER,
                ItemPrefab.entity_item_driller, 2, -1, 0),
            Id("Omegacannon", "player_gun", "LANCER",
                ItemType.WEAPON_LANCER,
                ItemPrefab.entity_item_lancer, 9, -1, 0),
            Id("GunboyPowerup", "gunboy", "UPGRADE_L1",
                ItemType.UPGRADE_L1,
                ItemPrefab.entity_item_upgrade_L1, -1, -1, 0),
                    // Dec 30 Wave B: Artillator vehicle-kind slots
            // Gunboy/ProxMine are pickup generics the kind
            // classifier calls vehicle (robot-map omit);
            // identity rows mirror deployed pickups[]
            // records (ProxMinePowerup TIMEBOMB carrier).
            Id("ProxMinePowerup", "pickup", "TIMEBOMB",
                ItemType.MISSILE_TIMEBOMB,
                ItemPrefab.entity_item_timebomb, -1, -1, 0),
};

        // Pure: slot produces a pickup when powerup-kind
        // with identity, or any kind with a known pickup
        // identity (vehicle-kind Gunboy/ProxMine).
        internal static bool SlotProducesPickup(
            string kind, string name)
        {
            return IdentityFor(name) != null &&
                (kind == "powerup" || kind == "vehicle");
        }

        internal static Identity IdentityFor(string d3Name)
        {
            if (d3Name == null)
                return null;
            // Matcen prod names are the placed generic, not
            // the pickup generic (converter alias table:
            // Gunboy->gunboy, ProxMine->proxminepowerup).
            if (string.Equals(d3Name, "Gunboy",
                    StringComparison.OrdinalIgnoreCase))
                d3Name = "GunboyPowerup";
            else if (string.Equals(d3Name, "ProxMine",
                    StringComparison.OrdinalIgnoreCase))
                d3Name = "ProxMinePowerup";
            foreach (Identity id in kIdentities)
                if (string.Equals(id.Name, d3Name,
                        StringComparison.OrdinalIgnoreCase))
                    return id;
            return null;
        }

        // ---- pure production decisions (verifier driven) ----

        // Choose the next slot index, or -1 when none is
        // eligible (every slot at its alive max). Sequential
        // scans from cursor in D3 order; random weights by
        // priority (<=0 priority = weight 0; all-zero weights
        // fall back to the first eligible slot).
        internal static int ChooseSlotIndex(int[] priorities,
            int[] alive, int[] maxes, bool spawnRandom,
            int cursor, float random01)
        {
            int n = priorities.Length;
            if (n == 0)
                return -1;
            if (!spawnRandom)
            {
                for (int k = 0; k < n; k++)
                {
                    int i = ((cursor + k) % n + n) % n;
                    if (maxes[i] <= 0 || alive[i] < maxes[i])
                        return i;
                }
                return -1;
            }
            float total = 0f;
            for (int i = 0; i < n; i++)
                if (maxes[i] <= 0 || alive[i] < maxes[i])
                    total += Math.Max(0, priorities[i]);
            if (total <= 0f)
            {
                for (int i = 0; i < n; i++)
                    if (maxes[i] <= 0 || alive[i] < maxes[i])
                        return i;
                return -1;
            }
            float roll = random01 * total;
            for (int i = 0; i < n; i++)
            {
                if (maxes[i] > 0 && alive[i] >= maxes[i])
                    continue;
                roll -= Math.Max(0, priorities[i]);
                if (roll < 0f)
                    return i;
            }
            for (int i = n - 1; i >= 0; i--)
                if (maxes[i] <= 0 || alive[i] < maxes[i])
                    return i;
            return -1;
        }

        // Seconds until the next production completes:
        // delay (preprod first cycle, postprod after) plus
        // the slot's D3 production time, floored so a zero
        // time in data can never flood.
        internal static float CycleSeconds(float delay,
            float prodTime)
        {
            float s = Math.Max(0f, delay) +
                      Math.Max(0f, prodTime);
            return s < 1f ? 1f : s;
        }

        internal static bool TotalCapReached(int produced,
            int stockSpawns, int maxProd)
        {
            return maxProd > 0 &&
                   produced + stockSpawns >= maxProd;
        }

        internal static bool AliveCapReached(int alive,
            int maxAliveChildren)
        {
            return maxAliveChildren > 0 &&
                   alive >= maxAliveChildren;
        }

        // ---- runtime state ----

        private class Spawned
        {
            public Item Item;
            public string Name;
        }

        private class Producer
        {
            public D3Sidecar.MatcenRecord Record;
            public RobotMatcen Matcen; // null = unemitted
            public List<D3Sidecar.ProdSlot> Slots =
                new List<D3Sidecar.ProdSlot>();
            public List<Spawned> Alive = new List<Spawned>();
            public int Cursor;
            public int Produced;
            public int PendingSlot = -1;
            public float NextAt;
            public bool Done;
            public bool CapLogged;
        }

        private class Rotation
        {
            public D3Sidecar.MatcenRecord Record;
            public RobotMatcen Matcen;
            public List<D3Sidecar.ProdSlot> Slots =
                new List<D3Sidecar.ProdSlot>();
            public List<int> EnemyTypes = new List<int>();
            public Dictionary<string, List<Robot>> AliveByProd =
                new Dictionary<string, List<Robot>>();
            public int Cursor;
        }

        private static readonly List<Producer> s_producers =
            new List<Producer>();
        private static readonly List<Rotation> s_rotations =
            new List<Rotation>();
        private static D3Sidecar.SidecarData s_data;
        private static RobotMatcen s_currentMatcen;
        private static string s_currentProd;

        internal static bool HasWork
        {
            get
            {
                return s_producers.Count > 0 ||
                       s_rotations.Count > 0;
            }
        }

        // Identity registry for the identity consumers: the
        // prod chosen for the spawn currently inside
        // Robot.SpawnRobotFromMatcen, or null when this spawn
        // is not a rotation spawn (stock prod_1/prod_2 rules).
        internal static void ClearRotation()
        {
            s_currentMatcen = null;
            s_currentProd = null;
        }

        // Pure (verifier): a 2-slot enemy matcen needs
        // rotation identity when the spawned stock type
        // cannot disambiguate the prod -- different
        // gnames sharing one EnemyType (L5 squid(CED)/
        // Squidnew both RECOILB), or either sidecar
        // enemy_type missing (matcen-only prods carry
        // null; 22 matcens campaign-wide). Mixed-type
        // pairs keep the stock probability + ChooseProd
        // path untouched (L2 control).
        internal static bool ShouldRotateAmbiguous(
            string gname1, string gname2,
            string type1, string type2)
        {
            if (string.IsNullOrEmpty(gname1) ||
                string.IsNullOrEmpty(gname2) ||
                gname1 == gname2)
                return false;
            return string.IsNullOrEmpty(type1) ||
                   string.IsNullOrEmpty(type2) ||
                   type1 == type2;
        }

        // Pure (verifier): slot carrier type -- sidecar
        // enemy_type when carried, else the stock
        // matcen spawnable slot the converter emitted
        // for that prod (never a guessed type).
        internal static int SlotEnemyTypeInt(
            string sidecarType, int stockType)
        {
            int v;
            if (!string.IsNullOrEmpty(sidecarType) &&
                TryParseEnemyType(sidecarType, out v))
                return v;
            return stockType;
        }

        internal static string RotationProdFor(RobotMatcen m)
        {
            if (m != null && m == s_currentMatcen)
                return s_currentProd;
            return null;
        }

        internal static void StartLevel(
            D3Sidecar.SidecarData data,
            List<KeyValuePair<D3Sidecar.MatcenRecord,
                RobotMatcen>> bound)
        {
            s_producers.Clear();
            s_rotations.Clear();
            s_currentMatcen = null;
            s_currentProd = null;
            s_data = data;
            if (data == null)
                return;
            var boundByRecord =
                new Dictionary<D3Sidecar.MatcenRecord,
                    RobotMatcen>();
            if (bound != null)
                foreach (var kv in bound)
                    boundByRecord[kv.Key] = kv.Value;
            if (data.Matcens != null)
                foreach (D3Sidecar.MatcenRecord rec in
                         data.Matcens)
                {
                    RobotMatcen m;
                    boundByRecord.TryGetValue(rec, out m);
                    RegisterProducer(rec, m);
                    RegisterRotation(data, rec, m);
                }
            if (data.MatcensUnemitted != null)
                foreach (D3Sidecar.MatcenRecord rec in
                         data.MatcensUnemitted)
                    RegisterProducer(rec, null);
            if (HasWork)
                Debug.Log(kTag + " powerup producers=" +
                    s_producers.Count + " rotations=" +
                    s_rotations.Count + " level=" +
                    (data.LevelTag ?? "?"));
        }


        // ---- Dec 28 unit2 S3: production counters ----
        // Cursor/Produced/PendingSlot/Done + relative
        // NextAt per producer, rotation cursor per
        // enemy rotation. Identity = name|pos (stable
        // across reconverts that keep the matcen).
        private static string ProdKey(
            D3Sidecar.MatcenRecord rec)
        {
            return D3SaveSectionsCore.Key(rec.Name,
                rec.Pos.x, rec.Pos.y, rec.Pos.z);
        }
        internal static JObject SnapshotJson()
        {
            try
            {
                if (s_producers.Count == 0 &&
                    s_rotations.Count == 0)
                    return null;
                var o = new JObject();
                o["v"] = 1;
                var arr = new JArray();
                foreach (Producer p in s_producers)
                {
                    var e = new JObject();
                    e["key"] = ProdKey(p.Record);
                    e["name"] = p.Record.Name;
                    e["cursor"] = p.Cursor;
                    e["produced"] = p.Produced;
                    e["pending_slot"] = p.PendingSlot;
                    e["next_rem_s"] =
                        D3SaveSectionsCore.RelRemain(
                            p.NextAt, Time.time);
                    e["done"] = p.Done;
                    e["cap_logged"] = p.CapLogged;
                    arr.Add(e);
                }
                o["producers"] = arr;
                var rarr = new JArray();
                foreach (Rotation r in s_rotations)
                {
                    var e = new JObject();
                    e["key"] = ProdKey(r.Record);
                    e["name"] = r.Record.Name;
                    e["cursor"] = r.Cursor;
                    rarr.Add(e);
                }
                o["rotations"] = rarr;
                return o;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " snapshot failed " +
                    "(fail open): " + ex.Message);
                return null;
            }
        }
        internal static void RestoreJson(JObject o,
            out int restored, out int degraded)
        {
            restored = 0; degraded = 0;
            if (o == null) { degraded = 1; return; }
            try
            {
                var parr = o["producers"] as JArray;
                if (parr != null)
                    foreach (JToken tok in parr)
                    {
                        JObject e = tok as JObject;
                        if (e == null) { degraded++; continue; }
                        string key = (string)e["key"];
                        Producer p = null;
                        foreach (Producer cand in s_producers)
                            if (ProdKey(cand.Record) == key)
                                p = cand;
                        if (p == null) { degraded++; continue; }
                        p.Cursor = e["cursor"] == null ? 0
                            : e["cursor"].Value<int>();
                        p.Produced = e["produced"] == null
                            ? 0 : e["produced"].Value<int>();
                        p.PendingSlot =
                            e["pending_slot"] == null ? -1
                            : e["pending_slot"].Value<int>();
                        float rem = e["next_rem_s"] == null
                            ? 0f
                            : e["next_rem_s"].Value<float>();
                        p.NextAt = Time.time +
                            Math.Max(0f, rem);
                        p.Done = e["done"] != null &&
                            e["done"].Value<bool>();
                        p.CapLogged =
                            e["cap_logged"] != null &&
                            e["cap_logged"].Value<bool>();
                        if (D3SaveSectionsCore.CapDone(
                                p.Produced, 0,
                                p.Record.MaxProd))
                            p.Done = true;
                        RebindAlive(p);
                        restored++;
                        Debug.Log(kTag + " [D3Reconcile] " +
                            "producer " + key +
                            " produced=" + p.Produced +
                            " cursor=" + p.Cursor +
                            " pending=" + p.PendingSlot +
                            " done=" + p.Done +
                            " alive=" + p.Alive.Count);
                    }
                var rarr = o["rotations"] as JArray;
                if (rarr != null)
                    foreach (JToken tok in rarr)
                    {
                        JObject e = tok as JObject;
                        if (e == null) { degraded++; continue; }
                        string key = (string)e["key"];
                        Rotation r = null;
                        foreach (Rotation cand in s_rotations)
                            if (ProdKey(cand.Record) == key)
                                r = cand;
                        if (r == null) { degraded++; continue; }
                        r.Cursor = e["cursor"] == null ? 0
                            : e["cursor"].Value<int>();
                        restored++;
                    }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " restore failed " +
                    "(fail open): " + ex.Message);
                degraded++;
            }
        }
        // Alive powerups ride the stock item save;
        // rebind them so per-slot alive caps hold.
        private static void RebindAlive(Producer p)
        {
            p.Alive.Clear();
            try
            {
                Item[] items =
                    Resources.FindObjectsOfTypeAll<Item>();
                if (items == null) return;
                foreach (Item item in items)
                {
                    if (item == null ||
                        item.gameObject == null ||
                        item.gameObject.scene.name == null ||
                        !item.gameObject.activeInHierarchy)
                        continue;
                    if (Vector3.Distance(
                            item.transform.position,
                            p.Record.Pos) > 5f)
                        continue;
                    string slotName = null;
                    PickupIdentity.Bound bound =
                        PickupIdentity.ForItem(item);
                    if (bound != null &&
                        bound.Record != null)
                        slotName = bound.Record.D3Name;
                    bool known = false;
                    foreach (D3Sidecar.ProdSlot s in p.Slots)
                        if (s.Name == slotName)
                            known = true;
                    if (!known &&
                        item.gameObject.name !=
                            "D3MatcenPowerup")
                        continue;
                    if (!known && p.Slots.Count > 0)
                        slotName = p.Slots[0].Name;
                    p.Alive.Add(new Spawned
                    {
                        Item = item, Name = slotName,
                    });
                }
            }
            catch (Exception) { }
        }

        private static void RegisterProducer(
            D3Sidecar.MatcenRecord rec, RobotMatcen matcen)
        {
            try
            {
                if (rec == null || rec.ProdSlots == null)
                    return;
                var p = new Producer
                {
                    Record = rec,
                    Matcen = matcen,
                };
                foreach (D3Sidecar.ProdSlot slot in
                         rec.ProdSlots)
                {
                    // Pickup generics classified vehicle
                    // (Gunboy/ProxMine in Artillator) still
                    // produce: identity table is the gate,
                    // kind alone never drops a known pickup.
                    if (slot.Kind != "powerup" &&
                        IdentityFor(slot.Name) == null)
                        continue;
                    if (IdentityFor(slot.Name) == null)
                    {
                        Debug.Log(kTag + " " +
                            (rec.Name ?? "?") + " powerup slot " +
                            slot.Name + " has no pickup " +
                            "identity consumer; skipped " +
                            "(named earmark)");
                        continue;
                    }
                    p.Slots.Add(slot);
                }
                if (p.Slots.Count == 0)
                    return;
                Schedule(p, Time.time, true);
                s_producers.Add(p);
                var names = new List<string>();
                foreach (D3Sidecar.ProdSlot s in p.Slots)
                    names.Add(s.Name);
                Debug.Log(kTag + " producer " +
                    (rec.Name ?? "?") +
                    (matcen != null ? " (emitting)" :
                        " (unemitted)") +
                    " powerup slots=[" +
                    string.Join(",", names.ToArray()) +
                    "] max_prod=" + rec.MaxProd +
                    " max_alive=" + rec.MaxAliveChildren +
                    " preprod=" + rec.PreprodTime +
                    " postprod=" + rec.PostprodTime +
                    " first in " +
                    (p.NextAt - Time.time).ToString("F1") +
                    "s at " + rec.Pos);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " register producer failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static string EnemyTypeFor(
            D3Sidecar.SidecarData data, string gname)
        {
            if (data.BotWeapons != null)
                foreach (D3Sidecar.BotWeaponsRecord r in
                         data.BotWeapons)
                    if (r.Gname == gname &&
                        !string.IsNullOrEmpty(r.EnemyType))
                        return r.EnemyType;
            if (data.Robots != null)
                foreach (D3Sidecar.RobotRecord r in data.Robots)
                    if (r.Gname == gname &&
                        !string.IsNullOrEmpty(r.EnemyType))
                        return r.EnemyType;
            return null;
        }

        private static void RegisterRotation(
            D3Sidecar.SidecarData data,
            D3Sidecar.MatcenRecord rec, RobotMatcen matcen)
        {
            try
            {
                if (rec == null || matcen == null ||
                    rec.ProdSlots == null)
                    return;
                var enemy = new List<D3Sidecar.ProdSlot>();
                foreach (D3Sidecar.ProdSlot slot in
                         rec.ProdSlots)
                    if (slot.Kind == "enemy")
                        enemy.Add(slot);
                // Dec 24 L5: 2-slot ambiguous pairs rotate
                // too (identity follows the chosen prod;
                // BotWeapons/RobotHp/RobotAi/skin/graft
                // all consult RotationProdFor first).
                bool ambiguousPair = enemy.Count == 2 &&
                    ShouldRotateAmbiguous(
                        enemy[0].Name, enemy[1].Name,
                        EnemyTypeFor(data, enemy[0].Name),
                        EnemyTypeFor(data, enemy[1].Name));
                if (enemy.Count <= 2 && !ambiguousPair)
                    return;
                var rot = new Rotation
                {
                    Record = rec,
                    Matcen = matcen,
                };
                for (int si = 0; si < enemy.Count; si++)
                {
                    D3Sidecar.ProdSlot slot = enemy[si];
                    string etype = EnemyTypeFor(data, slot.Name);
                    int stockType = si == 0
                        ? matcen.m_spawnable_robot_1
                        : si == 1
                            ? matcen.m_spawnable_robot_2
                            : -1;
                    int etypeInt = SlotEnemyTypeInt(
                        etype, stockType);
                    if (etypeInt < 0)
                    {
                        Debug.Log(kTag + " rotation " +
                            (rec.Name ?? "?") + " slot " +
                            slot.Name + " has no EnemyType " +
                            "record; slot excluded (fail open)");
                        continue;
                    }
                    rot.Slots.Add(slot);
                    rot.EnemyTypes.Add(etypeInt);
                }
                if (rot.Slots.Count <= 2 && !ambiguousPair)
                    return;
                if (ambiguousPair && rot.Slots.Count != 2)
                    return;
                // Alive cap: D3 max_alive_children when the
                // data carries one, else the sum of per-slot
                // maxima (the consumer's prod1+prod2 sum
                // undercounts a rotated matcen).
                if (rec.MaxAliveChildren > 0)
                    matcen.m_matcen_max_robots_alive =
                        rec.MaxAliveChildren;
                else
                {
                    int sum = 0;
                    bool allCapped = true;
                    foreach (D3Sidecar.ProdSlot s in rot.Slots)
                    {
                        if (s.Max <= 0) { allCapped = false; break; }
                        sum += s.Max;
                    }
                    if (allCapped && sum > 0)
                        matcen.m_matcen_max_robots_alive = sum;
                }
                s_rotations.Add(rot);
                var names = new List<string>();
                foreach (D3Sidecar.ProdSlot s in rot.Slots)
                    names.Add(s.Name);
                Debug.Log(kTag + " rotation " +
                    (rec.Name ?? "?") + " enemy slots=[" +
                    string.Join(",", names.ToArray()) +
                    "] aliveCap=" +
                    matcen.m_matcen_max_robots_alive);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " register rotation failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static bool TryParseEnemyType(string name,
            out int value)
        {
            value = 0;
            try
            {
                value = (int)Enum.Parse(typeof(EnemyType), name);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static int[] Priorities(
            List<D3Sidecar.ProdSlot> slots)
        {
            var a = new int[slots.Count];
            for (int i = 0; i < slots.Count; i++)
                a[i] = slots[i].Priority;
            return a;
        }

        private static int[] Maxes(
            List<D3Sidecar.ProdSlot> slots)
        {
            var a = new int[slots.Count];
            for (int i = 0; i < slots.Count; i++)
                a[i] = slots[i].Max;
            return a;
        }

        private static void PruneAlive(Producer p)
        {
            for (int i = p.Alive.Count - 1; i >= 0; i--)
            {
                Item item = p.Alive[i].Item;
                if (item == null || item.gameObject == null ||
                    !item.gameObject.activeInHierarchy)
                    p.Alive.RemoveAt(i);
            }
        }

        private static int[] AliveCounts(Producer p)
        {
            var a = new int[p.Slots.Count];
            foreach (Spawned s in p.Alive)
                for (int i = 0; i < p.Slots.Count; i++)
                    if (p.Slots[i].Name == s.Name)
                        a[i]++;
            return a;
        }

        private static void Schedule(Producer p, float now,
            bool first)
        {
            PruneAlive(p);
            int idx = ChooseSlotIndex(Priorities(p.Slots),
                AliveCounts(p), Maxes(p.Slots),
                p.Record.SpawnRandom, p.Cursor,
                UnityEngine.Random.value);
            p.PendingSlot = idx;
            float prodTime = idx >= 0 ? p.Slots[idx].Time : 5f;
            float delay = first ? p.Record.PreprodTime
                                : p.Record.PostprodTime;
            p.NextAt = now + CycleSeconds(delay, prodTime);
            if (idx >= 0)
                p.Cursor = idx + 1;
        }

        internal static void Tick(Vector3 playerPos)
        {
            foreach (Producer p in s_producers)
            {
                try { TickProducer(p, playerPos); }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " producer " +
                        (p.Record.Name ?? "?") +
                        " tick failed (fail open): " +
                        ex.Message);
                    p.NextAt = Time.time + 5f;
                }
            }
        }

        // Dec 30 Wave B aMatcenSetValues: Dallas caps
        // override producer record caps by name.
        internal static bool SetMatcenValues(string name,
            float maxProduced, float maxAlive)
        {
            bool any = false;
            foreach (Producer p in s_producers)
                if (p.Record.Name == name)
                {
                    if (maxProduced >= 0f)
                        p.Record.MaxProd =
                            (int)maxProduced;
                    if (maxAlive >= 0f)
                        p.Record.MaxAliveChildren =
                            (int)maxAlive;
                    p.Done = false;
                    any = true;
                }
            return any;
        }

        private static void TickProducer(Producer p,
            Vector3 playerPos)
        {
            if (p.Done || Time.time < p.NextAt)
                return;
            if (Vector3.Distance(playerPos, p.Record.Pos) >
                kGateM)
                return; // stock 50 m gate; defer, keep cycle
            if (p.Matcen != null &&
                !p.Matcen.m_matcen_activated)
                return;
            // Dec 30 Wave B: Dallas matcen enable/group
            // gate (powerup rooms + Artillator).
            if (!ScriptState.IsMatcenEnabled(p.Record.Name))
                return;
            int stockSpawns = p.Matcen != null
                ? MatcenD3Consumer.TotalSpawns(p.Matcen) : 0;
            if (TotalCapReached(p.Produced, stockSpawns,
                    p.Record.MaxProd))
            {
                if (!p.CapLogged)
                {
                    p.CapLogged = true;
                    Debug.Log(kTag + " " +
                        (p.Record.Name ?? "?") +
                        " max_prod cap reached (" +
                        p.Produced + " powerup + " +
                        stockSpawns + " stock / " +
                        p.Record.MaxProd +
                        ") -- production done (D3)");
                }
                p.Done = true;
                return;
            }
            PruneAlive(p);
            if (AliveCapReached(p.Alive.Count,
                    p.Record.MaxAliveChildren))
            {
                p.NextAt = Time.time + 1f;
                return;
            }
            int idx = p.PendingSlot;
            int[] alive = AliveCounts(p);
            if (idx < 0 || idx >= p.Slots.Count ||
                (p.Slots[idx].Max > 0 &&
                 alive[idx] >= p.Slots[idx].Max))
            {
                idx = ChooseSlotIndex(Priorities(p.Slots),
                    alive, Maxes(p.Slots),
                    p.Record.SpawnRandom, p.Cursor,
                    UnityEngine.Random.value);
                if (idx < 0)
                {
                    p.NextAt = Time.time + 1f;
                    return;
                }
                p.Cursor = idx + 1;
            }
            D3Sidecar.ProdSlot slot = p.Slots[idx];
            if (SpawnPowerup(p, slot))
                p.Produced++;
            Schedule(p, Time.time, false);
        }

        private static bool SpawnPowerup(Producer p,
            D3Sidecar.ProdSlot slot)
        {
            Identity identity = IdentityFor(slot.Name);
            if (identity == null)
                return false;
            if (PrefabManager.item_prefabs == null ||
                (int)identity.Prefab >=
                    PrefabManager.item_prefabs.Length)
                return false;
            GameObject prefab = PrefabManager.item_prefabs[
                (int)identity.Prefab];
            if (prefab == null)
            {
                Debug.Log(kTag + " " + (p.Record.Name ?? "?") +
                    " prefab " + identity.Prefab +
                    " missing; spawn skipped (fail open)");
                return false;
            }
            GameObject go = UnityEngine.Object.Instantiate(
                prefab, p.Record.Pos, Quaternion.identity);
            go.name = "D3MatcenPowerup";
            Item item = go.GetComponentInChildren<Item>(true);
            if (item == null)
            {
                Debug.Log(kTag + " " + (p.Record.Name ?? "?") +
                    " spawned " + slot.Name +
                    " has no Item; destroyed (fail open)");
                UnityEngine.Object.Destroy(go);
                return false;
            }
            var rec = new D3Sidecar.PickupRecord
            {
                Role = identity.Role,
                Pos = p.Record.Pos,
                Segnum = p.Record.Segnum,
                ItemType = identity.Carrier,
                D3Name = identity.Name,
                D3AmmoCount = identity.AmmoCount,
                PlayerWeaponIndex = identity.WeaponIndex,
                PlayerSecondaryIndex =
                    identity.SecondaryIndex,
            };
            PickupIdentity.Bind(item, rec);
            bool grafted = false;
            try
            {
                grafted = D3PickupCoverage.GraftDropVisual(
                    item, identity.Name);
                if (!grafted)
                    grafted = D3GlobePickups.GraftGlobeVisual(
                        item, identity.Name);
                if (!grafted &&
                    identity.Role == "player_secondary")
                    grafted = PlayerSecondaries
                        .GraftPickupVisual(item, rec, s_data);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " visual graft failed " +
                    "(fail open, stock carrier stands): " +
                    ex.Message);
            }
            p.Alive.Add(new Spawned
            {
                Item = item,
                Name = slot.Name,
            });
            Debug.Log(kTag + " " + (p.Record.Name ?? "?") +
                " produced " + slot.Name + " role=" +
                identity.Role + " carrier=" +
                identity.StockType + " grafted=" + grafted +
                " produced=" + (p.Produced + 1) +
                " alive=" + p.Alive.Count + " at " +
                p.Record.Pos);
            return true;
        }

        // ---- >2-slot enemy rotation ----

        private static Rotation RotationFor(RobotMatcen m)
        {
            foreach (Rotation r in s_rotations)
                if (r.Matcen == m)
                    return r;
            return null;
        }

        // Called from MatcenD3Consumer's SpawnRobot prefix,
        // before the stock spawn reads the spawnable types.
        internal static void BeforeEnemySpawn(RobotMatcen m)
        {
            s_currentMatcen = null;
            s_currentProd = null;
            Rotation rot = RotationFor(m);
            if (rot == null)
                return;
            var alive = new int[rot.Slots.Count];
            for (int i = 0; i < rot.Slots.Count; i++)
            {
                List<Robot> list;
                if (!rot.AliveByProd.TryGetValue(
                        rot.Slots[i].Name, out list))
                    continue;
                for (int j = list.Count - 1; j >= 0; j--)
                    if (list[j] == null ||
                        list[j].gameObject == null ||
                        !list[j].gameObject.activeInHierarchy)
                        list.RemoveAt(j);
                alive[i] = list.Count;
            }
            int idx = ChooseSlotIndex(Priorities(rot.Slots),
                alive, Maxes(rot.Slots),
                rot.Record.SpawnRandom, rot.Cursor,
                UnityEngine.Random.value);
            if (idx < 0)
            {
                Debug.Log(kTag + " rotation " +
                    (rot.Record.Name ?? "?") +
                    " every slot at alive max; stock pair " +
                    "stands this spawn");
                return;
            }
            rot.Cursor = idx + 1;
            m.m_spawnable_robot_1 = rot.EnemyTypes[idx];
            m.m_spawnable_robot_2 = rot.EnemyTypes[idx];
            m.m_spawnable_probability_1 = 1f;
            m.m_spawnable_probability_2 = 0f;
            float wait = CycleSeconds(rot.Record.PostprodTime,
                rot.Slots[idx].Time);
            m.m_matcen_spawn_wait =
                Math.Max(0.5f, Math.Min(10f, wait));
            s_currentMatcen = m;
            s_currentProd = rot.Slots[idx].Name;
            Debug.Log(kTag + " rotation " +
                (rot.Record.Name ?? "?") + " spawns " +
                s_currentProd + " type=" +
                (EnemyType)rot.EnemyTypes[idx] +
                " slot " + (idx + 1) + "/" +
                rot.Slots.Count);
        }

        // Called from MatcenD3Consumer's SpawnRobot postfix:
        // track the spawned robot under its rotation prod for
        // per-slot alive caps, then clear the registry.
        internal static void AfterEnemySpawn(RobotMatcen m)
        {
            try
            {
                if (m != null && m == s_currentMatcen &&
                    s_currentProd != null)
                {
                    Rotation rot = RotationFor(m);
                    Robot spawned =
                        MatcenSkinFix.FindSpawnedRobot(m);
                    if (rot != null && spawned != null)
                    {
                        List<Robot> list;
                        if (!rot.AliveByProd.TryGetValue(
                                s_currentProd, out list))
                        {
                            list = new List<Robot>();
                            rot.AliveByProd[s_currentProd] = list;
                        }
                        list.Add(spawned);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " rotation track failed " +
                    "(fail open): " + ex.Message);
            }
            s_currentMatcen = null;
            s_currentProd = null;
        }
    }

    // Claw animation null guard (Dec 22 2026, Jason's Dec 21
    // flight: Robot.DoModeClaw NRE spam ~1.2 MB/10 s, 504,739
    // DoModeClaw lines in the archived session log; stack is
    // Robot.MaybePlayQueuedAnimation -> DoModeClaw ->
    // DoAIModes -> FixedUpdate every tick).
    //
    // Root cause from the decompile: MaybePlayQueuedAnimation
    // dereferences c_anim unguarded when a queued animation
    // state is set, and ClawSetAnimationState /
    // CurrentAnimationState / ClawNormalizedTime /
    // ClawStartAnimation do the same. Placed D3 poc bots have
    // no Animator (MatcenD3BotFix header: poc prefab root has
    // NO Animator), so a CLAW-mode carrier (CLAWBOTA
    // Sickle/Shark/Sparky/old scratch, CLAWBOTB Thiefbot)
    // with c_anim null throws before the AI submode switch
    // runs -- and because the throw happens before the queue
    // clears, it repeats every FixedUpdate and the bot's
    // claw AI never advances. Stock clawbots always have an
    // Animator, so stock levels never hit this.
    //
    // Guard: when c_anim is null, animation calls are no-ops
    // (the AI submode state is set by the caller before
    // ClawSetAnimationState, so behaviour proceeds; the D3
    // keyframe driver owns the visible motion). A finalizer
    // on MaybePlayQueuedAnimation swallows any residual NRE
    // and clears the queue so one bad state can never spam
    // again. Log once per robot.
    internal static class ClawAnimGuard
    {
        internal const string kTag = "[ClawAnimGuard]";

        private static readonly FieldInfo s_animField =
            AccessTools.Field(typeof(Robot), "c_anim");
        private static readonly FieldInfo s_queuedField =
            AccessTools.Field(typeof(Robot),
                "m_queued_animation_state");
        private static readonly HashSet<int> s_logged =
            new HashSet<int>();

        // Pure decision (verifier driven): skip the stock
        // animation call when there is no Animator.
        internal static bool ShouldSkip(bool hasAnimator)
        {
            return !hasAnimator;
        }

        private static bool HasAnimator(Robot robot)
        {
            try
            {
                if (robot == null || s_animField == null)
                    return true; // unknown: stock stands
                return s_animField.GetValue(robot) != null;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static bool Guard(Robot robot, string where)
        {
            if (!ShouldSkip(HasAnimator(robot)))
                return true;
            if (robot != null &&
                s_logged.Add(robot.GetInstanceID()))
                Debug.Log(kTag + " " + robot.robot_type +
                    " has no Animator; " + where +
                    " skipped (claw AI proceeds, D3 " +
                    "keyframe driver owns motion)");
            return false;
        }

        private static void ClearQueue(Robot robot)
        {
            try
            {
                if (robot != null && s_queuedField != null)
                    // RobotAnimState.NONE = 10 (decompile).
                    s_queuedField.SetValue(robot,
                        Enum.ToObject(
                            s_queuedField.FieldType, 10));
            }
            catch (Exception)
            {
            }
        }

        [HarmonyPatch(typeof(Robot),
            "MaybePlayQueuedAnimation")]
        internal static class MaybePlayQueuedAnimationPatch
        {
            private static bool Prefix(Robot __instance)
            {
                if (Guard(__instance,
                        "MaybePlayQueuedAnimation"))
                    return true;
                ClearQueue(__instance);
                return false;
            }

            private static Exception Finalizer(
                Robot __instance, Exception __exception)
            {
                if (__exception is NullReferenceException)
                {
                    ClearQueue(__instance);
                    if (__instance != null &&
                        s_logged.Add(
                            __instance.GetInstanceID()))
                        Debug.Log(kTag +
                            " swallowed DoModeClaw NRE for " +
                            __instance.robot_type +
                            " (queue cleared)");
                    return null;
                }
                return __exception;
            }
        }

        // DoModeCoward NRE guard (Dec 22 molasses audit:
        // 9,440 NREs in Jason's L3 log, c_anim.speed unguarded
        // on D3 grafts without Animator). Swallow NRE, log
        // once per robot; AI proceeds next tick.
        [HarmonyPatch(typeof(Robot), "DoModeCoward")]
        internal static class DoModeCowardPatch
        {
            private static Exception Finalizer(
                Robot __instance, Exception __exception)
            {
                if (__exception is NullReferenceException)
                {
                    if (__instance != null &&
                        s_logged.Add(
                            __instance.GetInstanceID()))
                        Debug.Log(kTag +
                            " swallowed DoModeCoward NRE for " +
                            __instance.robot_type);
                    return null;
                }
                return __exception;
            }
        }

        [HarmonyPatch(typeof(Robot), "ClawSetAnimationState")]
        internal static class ClawSetAnimationStatePatch
        {
            private static bool Prefix(Robot __instance)
            {
                return Guard(__instance,
                    "ClawSetAnimationState");
            }
        }

        [HarmonyPatch(typeof(Robot), "ClawStartAnimation")]
        internal static class ClawStartAnimationPatch
        {
            private static bool Prefix(Robot __instance)
            {
                return Guard(__instance, "ClawStartAnimation");
            }
        }

        [HarmonyPatch(typeof(Robot), "CurrentAnimationState")]
        internal static class CurrentAnimationStatePatch
        {
            private static bool Prefix(Robot __instance,
                ref Robot.RobotAnimState __result)
            {
                if (Guard(__instance,
                        "CurrentAnimationState"))
                    return true;
                __result = Robot.RobotAnimState.NONE;
                return false;
            }
        }

        [HarmonyPatch(typeof(Robot), "ClawNormalizedTime")]
        internal static class ClawNormalizedTimePatch
        {
            private static bool Prefix(Robot __instance,
                ref float __result)
            {
                if (Guard(__instance, "ClawNormalizedTime"))
                    return true;
                __result = 1f; // animation done; AI proceeds
                return false;
            }
        }

        // Dec 29 2026 triage exception guards. Live logs:
        // ChargerPrepareToChargeAnimation NRE 56x +
        // ChargerDoneChargingAnimation 11x on grafted
        // CLAWBOT carriers (no Animator; same root as
        // the claw guards above, different stock entry
        // points the Dec 22 guard missed), and
        // Robot.PrepareForDamageRH ArgumentOutOfRange
        // 21-62x/flight inside Robot.Start (stock
        // damage-material list indexing past the grafted
        // renderer's material count; the throw aborts
        // Start, half-initializing the robot).
        // Charger: skip stock anim call with no Animator
        // (charge AI state is caller-owned), finalizer
        // swallows residual NRE. PrepareForDamageRH:
        // finalizer swallows the material-index throw
        // so Start completes; damage visuals degrade,
        // robot does not. Log once per robot each.
        internal static bool ShouldSwallowDamagePrep(
            Exception ex)
        {
            return ex is ArgumentOutOfRangeException ||
                ex is NullReferenceException;
        }

        [HarmonyPatch(typeof(Robot),
            "ChargerPrepareToChargeAnimation")]
        internal static class ChargerPreparePatch
        {
            private static bool Prefix(Robot __instance)
            {
                return Guard(__instance,
                    "ChargerPrepareToChargeAnimation");
            }
            private static Exception Finalizer(
                Robot __instance, Exception __exception)
            {
                if (__exception is NullReferenceException)
                {
                    if (__instance != null &&
                        s_logged.Add(
                            __instance.GetInstanceID()))
                        Debug.Log(kTag +
                            " swallowed ChargerPrepare" +
                            " NRE for " +
                            __instance.robot_type);
                    return null;
                }
                return __exception;
            }
        }

        [HarmonyPatch(typeof(Robot),
            "ChargerDoneChargingAnimation")]
        internal static class ChargerDonePatch
        {
            private static bool Prefix(Robot __instance)
            {
                return Guard(__instance,
                    "ChargerDoneChargingAnimation");
            }
            private static Exception Finalizer(
                Robot __instance, Exception __exception)
            {
                if (__exception is NullReferenceException)
                {
                    if (__instance != null &&
                        s_logged.Add(
                            __instance.GetInstanceID()))
                        Debug.Log(kTag +
                            " swallowed ChargerDone" +
                            " NRE for " +
                            __instance.robot_type);
                    return null;
                }
                return __exception;
            }
        }

        [HarmonyPatch(typeof(Robot),
            "PrepareForDamageRH")]
        internal static class PrepareForDamageRHPatch
        {
            private static Exception Finalizer(
                Robot __instance, Exception __exception)
            {
                if (ShouldSwallowDamagePrep(__exception))
                {
                    if (__instance != null &&
                        s_logged.Add(
                            __instance.GetInstanceID()))
                        Debug.Log(kTag +
                            " swallowed PrepareFor" +
                            "DamageRH " +
                            __exception.GetType().Name +
                            " for " +
                            __instance.robot_type +
                            " (grafted materials;" +
                            " Start completes)");
                    return null;
                }
                return __exception;
            }
        }
    }
}
