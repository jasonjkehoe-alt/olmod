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
}
