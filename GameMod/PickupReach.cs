using System;
using System.Collections.Generic;
using System.Reflection;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Shared pickup-grant reachability gate (Dec 18 2026,
    // Jason: quad pickup does not give quad). Every D3
    // identity pickup consumer (PlayerWeapons gun/ammo/
    // quad/gunboy, LaserPickupUpgrade super, D3Rapidfire,
    // D3PickupCoverage, AfterburnerPickup) replicated the
    // stock guard "if (!ItemIsReachable || dying) let stock
    // run" -- and stock then consumed the carrier item as
    // its stock identity (IMPULSE energy orb etc.) with no
    // log line anywhere. ItemIsReachable is a segment
    // test (same segment, else SegmentsAreConnected within
    // 3 m of path), so a quad placed in an overlapping /
    // forcefield-class room can veto a physical touch the
    // player plainly made, and the pickup vanishes as
    // stock energy. Silent matched rejection is the bug
    // class; this helper ends it for every consumer:
    //
    //   matched identity + physical trigger + player-item
    //   distance <= kBypassRadius (3 m): grant, the segment
    //   veto is bypassed (the player is touching it).
    //   matched + unreachable beyond 3 m, or dying: own
    //   the pickup (stock skipped, item left in place)
    //   and log role/type/pos/dist/reachable/dying and
    //   player+item segments. Re-touch after respawn /
    //   closer approach can still grant.
    //   unmatched: stock stands, untouched.
    //
    // Decide is pure (offline-verifier driven against the
    // built DLL); the rest is logging/segment plumbing.
    internal static class PickupReach
    {
        internal const float kBypassRadius = 3.0f;
        internal const int kGrant = 0;
        internal const int kRefuseLog = 1;
        internal const int kStock = 2;

        internal static int Decide(bool matched,
            bool reachable, bool dying, float distM)
        {
            if (!matched)
                return kStock;
            if (dying)
                return kRefuseLog;
            if (reachable || distM <= kBypassRadius)
                return kGrant;
            return kRefuseLog;
        }

        private static readonly MethodInfo s_itemIsReachable =
            typeof(Item).GetMethod("ItemIsReachable",
                BindingFlags.NonPublic |
                BindingFlags.Instance);

        internal static bool IsReachable(Item item,
            Collider other)
        {
            try
            {
                return (bool)s_itemIsReachable.Invoke(item,
                    new object[] { other });
            }
            catch (Exception ex)
            {
                Debug.Log("[PickupReach] ItemIsReachable " +
                    "failed (treated unreachable): " +
                    ex.Message);
                return false;
            }
        }

        internal static int SegmentOf(Vector3 pos)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null)
                    return -1;
                return ld.FindSegmentContainingWorldPosition(
                    pos, -1);
            }
            catch (Exception)
            {
                return -1;
            }
        }

        // Throttle reject/miss logs per item instance so a
        // ship resting in a trigger cannot flood the log;
        // first touch always logs.
        private static readonly Dictionary<int, float>
            s_lastLog = new Dictionary<int, float>();

        internal static bool ShouldLog(Item item)
        {
            if (item == null)
                return true;
            int id = item.GetInstanceID();
            float last;
            if (s_lastLog.TryGetValue(id, out last) &&
                Time.time - last < 2f)
                return false;
            s_lastLog[id] = Time.time;
            return true;
        }

        internal static string Fmt(Vector3 v)
        {
            return "(" + v.x.ToString("F1") + "," +
                v.y.ToString("F1") + "," +
                v.z.ToString("F1") + ")";
        }

        // The one loud line for a matched pickup we refuse:
        // identity, carrier type, positions, distance, the
        // veto inputs, and both segments (the segment pair
        // is what ItemIsReachable judged).
        internal static void LogRefuse(string tag, string role,
            Item item, Vector3 playerPos, bool reachable,
            bool dying, string why)
        {
            if (!ShouldLog(item))
                return;
            Vector3 itemPos = item != null &&
                item.transform != null
                ? item.transform.position : Vector3.zero;
            float dist = Vector3.Distance(playerPos, itemPos);
            Debug.Log(tag + " pickup REFUSED role=" + role +
                " type=" + (item != null
                    ? item.m_type.ToString() : "null") +
                " why=" + why +
                " dist=" + dist.ToString("F2") +
                " reachable=" + reachable +
                " dying=" + dying +
                " itemPos=" + Fmt(itemPos) +
                " playerPos=" + Fmt(playerPos) +
                " itemSeg=" + SegmentOf(itemPos) +
                " playerSeg=" + SegmentOf(playerPos) +
                " (item left in place, stock skipped)");
        }

        internal static void LogBypass(string tag, string role,
            Item item, Vector3 playerPos)
        {
            Vector3 itemPos = item.transform.position;
            Debug.Log(tag + " pickup grant bypasses " +
                "ItemIsReachable veto role=" + role +
                " type=" + item.m_type +
                " dist=" + Vector3.Distance(playerPos,
                    itemPos).ToString("F2") +
                " itemSeg=" + SegmentOf(itemPos) +
                " playerSeg=" + SegmentOf(playerPos));
        }
    }
    // Pickup identity bound to the item INSTANCE (Dec 21
    // 2026, Jason L2 flight). Identity used to be re-derived
    // by proximity (<=2 m) to the sidecar placed position on
    // every touch. Placed carriers are physics items: the
    // vat-room QuadLaser was touched 7.23 m from its record
    // (knocked/displaced in the vat fight), matched NO quad
    // record, and stock consumed it with no quad grant; the
    // L2 afterburner carrier and the cavern quad carrier
    // went NaN and ItemNanGuard deactivated them outright.
    // Identity is a property of the placed item, not of the
    // spot it was placed on: at StartLevel each placed item
    // is bound once to its sidecar record (greedy nearest
    // carrier-typed pairs within the 2 m gate, one item one
    // record), and every consumer thereafter asks the
    // registry first -- a displaced bound item still grants
    // its D3 identity, and ItemNanGuard repairs a bound
    // item back to its placed position instead of
    // neutralizing it. Proximity matching stays as the
    // fallback for items spawned after StartLevel (stock
    // spew, respawn), which bind on first match. Thief
    // death drops register as protected loot so the NaN
    // guard repairs rather than deactivates them.
    internal static class PickupIdentity
    {
        private const string kTag = "[PickupIdentity]";

        internal class Bound
        {
            public D3Sidecar.PickupRecord Record; // may be null (loot)
            public string Role;
            public Vector3 PlacedPos;
            public string ItemTypeName;
            public Item Item; // fake-null once collected
        }

        private static readonly Dictionary<int, Bound>
            s_bound = new Dictionary<int, Bound>();
        private static string s_levelTag;
        private static int s_repairs;

        internal static int BoundCount
        {
            get { return s_bound.Count; }
        }

        internal static int RepairCount
        {
            get { return s_repairs; }
        }

        // Pure grant-identity decision (verifier driven):
        // a bound instance identity wins over proximity at
        // ANY displacement, provided the carrier type still
        // matches the record; otherwise proximity decides.
        // Returns 0=bound, 1=proximity, 2=none/stock.
        internal static int DecideIdentity(bool hasBound,
            bool carrierMatches, bool hasProximity)
        {
            if (hasBound && carrierMatches)
                return 0;
            if (hasProximity)
                return 1;
            return 2;
        }

        // Pure NaN-guard decision for items (verifier
        // driven): a bound/protected identity item is
        // repaired to its placed position, never
        // neutralized; an unbound NaN item keeps the old
        // neutralize verdict. Returns 0=ok, 1=repair,
        // 2=neutralize.
        internal static int DecideNanItem(bool badPos,
            bool isBound)
        {
            if (!badPos)
                return 0;
            return isBound ? 1 : 2;
        }

        internal static void Clear(string levelTag)
        {
            s_bound.Clear();
            s_levelTag = levelTag;
            s_repairs = 0;
        }

        // Bind every placed item to its sidecar record.
        // Idempotent per level tag: a second consumer
        // StartLevel in the same level reuses the binding
        // (items already collected stay bound-but-gone,
        // which present-counts read correctly).
        internal static int BindAll(
            D3Sidecar.SidecarData data, string levelTag)
        {
            try
            {
                if (data == null || data.Pickups == null)
                    return 0;
                if (levelTag != null &&
                    levelTag == s_levelTag &&
                    s_bound.Count > 0)
                    return s_bound.Count;
                Clear(levelTag);
                var pairs =
                    new List<KeyValuePair<float, int[]>>();
                Item[] items = UnityEngine.Object
                    .FindObjectsOfType<Item>();
                for (int ii = 0; ii < items.Length; ii++)
                {
                    Item item = items[ii];
                    if (item == null ||
                        item.transform == null)
                        continue;
                    Vector3 pos = item.transform.position;
                    if (float.IsNaN(pos.x) ||
                        float.IsNaN(pos.y) ||
                        float.IsNaN(pos.z))
                        continue;
                    for (int ri = 0;
                         ri < data.Pickups.Count; ri++)
                    {
                        D3Sidecar.PickupRecord rec =
                            data.Pickups[ri];
                        if (!PlayerWeapons.CarrierMatches(
                                rec, item.m_type))
                            continue;
                        float d = Vector3.Distance(
                            pos, rec.Pos);
                        if (d <= PlayerWeapons.kGateRadius)
                            pairs.Add(
                                new KeyValuePair<float,
                                    int[]>(d,
                                    new[] { ii, ri }));
                    }
                }
                pairs.Sort((a, b) =>
                    a.Key.CompareTo(b.Key));
                var usedItem = new HashSet<int>();
                var usedRec = new HashSet<int>();
                var byRole = new Dictionary<string, int>();
                foreach (KeyValuePair<float, int[]> p
                         in pairs)
                {
                    int ii = p.Value[0], ri = p.Value[1];
                    if (usedItem.Contains(ii) ||
                        usedRec.Contains(ri))
                        continue;
                    usedItem.Add(ii);
                    usedRec.Add(ri);
                    Item item = items[ii];
                    D3Sidecar.PickupRecord rec =
                        data.Pickups[ri];
                    s_bound[item.GetInstanceID()] =
                        new Bound
                        {
                            Record = rec,
                            Role = rec.Role,
                            PlacedPos = rec.Pos,
                            ItemTypeName =
                                item.m_type.ToString(),
                            Item = item,
                        };
                    int n;
                    byRole.TryGetValue(rec.Role, out n);
                    byRole[rec.Role] = n + 1;
                }
                var parts = new List<string>();
                foreach (KeyValuePair<string, int> kv
                         in byRole)
                    parts.Add(kv.Key + "=" + kv.Value);
                parts.Sort();
                Debug.Log(kTag + " bound " + s_bound.Count +
                    "/" + data.Pickups.Count +
                    " placed pickup(s) to item instances" +
                    " level=" + (levelTag ?? "?") + " [" +
                    string.Join(" ", parts.ToArray()) + "]");
                return s_bound.Count;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " BindAll failed (fail " +
                    "open, proximity stands): " + ex.Message);
                return s_bound.Count;
            }
        }

        internal static Bound ForItem(Item item)
        {
            if (item == null)
                return null;
            Bound b;
            return s_bound.TryGetValue(
                item.GetInstanceID(), out b) ? b : null;
        }

        internal static bool IsBound(Item item)
        {
            return ForItem(item) != null;
        }

        // Record for a touched item: bound identity first
        // (any displacement), proximity fallback second
        // (spawned/respawned item; binds on match so its
        // identity then travels with it). Role filter is
        // the caller's consumer class; a bound record
        // outside the filter is not this consumer's.
        internal static D3Sidecar.PickupRecord MatchItem(
            D3Sidecar.SidecarData data, Item item,
            Func<D3Sidecar.PickupRecord, bool> roleFilter)
        {
            if (item == null || item.transform == null)
                return null;
            Bound b = ForItem(item);
            bool boundOk = b != null && b.Record != null &&
                PlayerWeapons.CarrierMatches(
                    b.Record, item.m_type) &&
                (roleFilter == null ||
                 roleFilter(b.Record));
            D3Sidecar.PickupRecord prox = null;
            if (!boundOk && data != null)
            {
                float best = float.MaxValue;
                foreach (D3Sidecar.PickupRecord rec
                         in data.Pickups)
                {
                    if (roleFilter != null &&
                        !roleFilter(rec))
                        continue;
                    if (!PlayerWeapons.CarrierMatches(
                            rec, item.m_type))
                        continue;
                    float d = Vector3.Distance(
                        item.transform.position, rec.Pos);
                    if (d < best)
                    {
                        best = d;
                        prox = rec;
                    }
                }
                if (best > PlayerWeapons.kGateRadius)
                    prox = null;
            }
            int verdict = DecideIdentity(boundOk, boundOk,
                prox != null);
            if (verdict == 0)
                return b.Record;
            if (verdict == 1)
            {
                Bind(item, prox);
                return prox;
            }
            return null;
        }

        internal static void Bind(Item item,
            D3Sidecar.PickupRecord rec)
        {
            if (item == null || rec == null)
                return;
            s_bound[item.GetInstanceID()] = new Bound
            {
                Record = rec,
                Role = rec.Role,
                PlacedPos = rec.Pos,
                ItemTypeName = item.m_type.ToString(),
                Item = item,
            };
        }

        // Thief death drop protection: the drop GameObject
        // (and its Item, if any) repairs to the drop spot
        // instead of being neutralized by the NaN guard.
        internal static void ProtectLoot(GameObject go,
            Vector3 pos, string what)
        {
            if (go == null)
                return;
            var bound = new Bound
            {
                Record = null,
                Role = "thief_loot:" + what,
                PlacedPos = pos,
                ItemTypeName = go.name,
            };
            s_bound[go.GetInstanceID()] = bound;
            foreach (Item item in
                     go.GetComponentsInChildren<Item>(true))
                if (item != null)
                    s_bound[item.GetInstanceID()] = bound;
        }

        internal static Bound ForObject(GameObject go)
        {
            if (go == null)
                return null;
            Bound b;
            if (s_bound.TryGetValue(
                    go.GetInstanceID(), out b))
                return b;
            Item item = go.GetComponent<Item>();
            return item != null ? ForItem(item) : null;
        }

        // A bound record is present while its item
        // instance lives (collected items are destroyed;
        // displaced/NaN-repaired items still count).
        internal static bool RecordPresent(
            D3Sidecar.PickupRecord rec)
        {
            if (rec == null)
                return false;
            foreach (Bound b in s_bound.Values)
                if (b.Record == rec && b.Item != null &&
                    b.Item.gameObject != null &&
                    b.Item.gameObject.activeInHierarchy)
                    return true;
            return false;
        }

        internal static void NoteRepair()
        {
            s_repairs++;
        }
    }

}
