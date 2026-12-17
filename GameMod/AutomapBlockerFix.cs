using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Automap door-blocker overflow (Dec 15 2026, L2
    // flight-2 -- PROVEN from output_log.txt + game-exact
    // simulation on the live .sp files):
    //
    // Stock Automap.GenerateDoorBlockers writes into a
    // fixed Blocker[100000] and checks the bound AFTER the
    // write, so blocker 100001 throws IndexOutOfRange.
    // m_door_blockers_generated was already set true and
    // m_blockers stays null, so MarkChunksAsVisible then
    // NREs every frame (35,507 in Jason's flight, 61 MB
    // log, fps storm from level start).
    //
    // Counts (doors only -- glass/clutter are not DoorBase
    // and never counted): L1 control 10 doors / 1,754 segs
    // = 10,953 blockers; L2 16 doors / 7,227 segs =
    // 105,707 > 100,000. The converter's 45 m visibility
    // cap (tuned on L1) is not the bug; the stock array
    // size is.
    //
    // Fix: replace GenerateDoorBlockers with the identical
    // algorithm over a growable List (universal, any
    // level, automap behaviour unchanged), plus a null
    // guard on MarkChunksAsVisible so a future failure
    // degrades to no door occlusion instead of an
    // exception storm. Fail-open: any exception in the
    // replacement installs empty blocker arrays and logs.
    internal static class AutomapBlockerFix
    {
        private const string kTag = "[AutomapBlockerFix]";
        private const float kBlockerRange = 14400f; // 120 m^2
        private const float kDoorRadius = 8f;

        private static FieldInfo s_fBlockers;
        private static FieldInfo s_fBlockerInfo;
        private static FieldInfo s_fGenerated;
        private static MethodInfo s_intersectDisk;
        private static bool s_guardLogged;

        private static void Resolve()
        {
            if (s_fBlockers != null)
                return;
            BindingFlags bf = BindingFlags.Static |
                BindingFlags.NonPublic | BindingFlags.Public;
            s_fBlockers = typeof(Automap).GetField(
                "m_blockers", bf);
            s_fBlockerInfo = typeof(Automap).GetField(
                "m_blocker_info", bf);
            s_fGenerated = typeof(Automap).GetField(
                "m_door_blockers_generated", bf);
            s_intersectDisk = typeof(Automap).GetMethod(
                "IntersectDisk", bf);
        }

        internal static bool Generated()
        {
            Resolve();
            return s_fGenerated != null &&
                (bool)s_fGenerated.GetValue(null);
        }

        // Returns true when stock should be skipped (we
        // generated, or generation already done/failed
        // safe). Stock algorithm, dynamic list.
        internal static bool Generate()
        {
            Resolve();
            if (s_fBlockers == null || s_fBlockerInfo == null ||
                s_fGenerated == null)
            {
                Debug.Log(kTag + " WARNING: Automap fields" +
                    " not found; stock path stands.");
                return false;
            }
            if ((bool)s_fGenerated.GetValue(null) &&
                s_fBlockers.GetValue(null) != null)
                return true; // already generated fine
            try
            {
                var blockers = new List<Automap.Blocker>();
                int count =
                    ChunkManager.m_master_door_list.Count;
                var info = new Automap.BlockerData[count];
                SegmentData[] segments =
                    GameManager.m_level_data.Segments;
                int num2 = segments.Length;
                for (int i = 0; i < count; i++)
                {
                    info[i].first_index = blockers.Count;
                    DoorBase door =
                        ChunkManager.m_master_door_list[i];
                    PortalData portal =
                        GameManager.m_level_data.Portals[
                            door.Portal];
                    Vector3 zero = Vector3.zero;
                    Vector3 normal =
                        portal.Polygons[0].Normal;
                    int[] vertIdx =
                        portal.Polygons[0].VertIndices;
                    for (int j = 0; j < vertIdx.Length; j++)
                        zero += GameManager.m_level_data
                            .SegmentVerts[vertIdx[j]];
                    zero /= vertIdx.Length;
                    info[i].center = zero;
                    for (int k = 0; k < num2; k++)
                    {
                        Vector3 center = segments[k].Center;
                        Vector3 vector = center - zero;
                        float num3 = vector.sqrMagnitude;
                        if (num3 > kBlockerRange)
                            continue;
                        float num4 = Vector3.Dot(vector, normal);
                        for (int l = 0; l < k; l++)
                        {
                            if (SparseSegmentVisibility
                                    .VisibleOrDense(k, l,
                                        GameManager.m_level_data
                                            .m_geometry
                                            .SegmentToSegmentVisibility,
                                        num2) != 1)
                                continue;
                            Vector3 center2 =
                                segments[l].Center;
                            Vector3 vector2 = center2 - center;
                            float num5 =
                                vector2.sqrMagnitude;
                            if (num5 > kBlockerRange)
                            {
                                blockers.Add(
                                    new Automap.Blocker
                                    { seg1 = k, seg2 = l });
                                continue;
                            }
                            float num6 = Mathf.Sqrt(num5);
                            if (num6 <= 0.001f)
                                num6 = 0.001f;
                            Vector3 dir = vector2 / num6;
                            Vector3 rel = center2 - zero;
                            if (num4 * Vector3.Dot(rel, normal)
                                    > 0f)
                                continue; // same side
                            if (l == portal.MasterSegmentIndex ||
                                l == portal.SlaveSegmentIndex)
                            {
                                blockers.Add(
                                    new Automap.Blocker
                                    { seg1 = k, seg2 = l });
                            }
                            else if (IntersectDisk(normal, zero,
                                         kDoorRadius, center,
                                         dir))
                            {
                                blockers.Add(
                                    new Automap.Blocker
                                    { seg1 = k, seg2 = l });
                            }
                        }
                    }
                    info[i].count =
                        blockers.Count - info[i].first_index;
                }
                s_fBlockerInfo.SetValue(null, info);
                s_fBlockers.SetValue(null, blockers.ToArray());
                s_fGenerated.SetValue(null, true);
                Debug.Log(kTag + " door blockers generated:" +
                    " doors=" + count + " segments=" + num2 +
                    " blockers=" + blockers.Count +
                    (blockers.Count >= 100000
                        ? " (stock array would have overflowed)"
                        : ""));
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " generation failed, " +
                    "installing empty blockers (automap " +
                    "door occlusion off, no storm): " + ex);
                try
                {
                    int count =
                        ChunkManager.m_master_door_list.Count;
                    s_fBlockerInfo.SetValue(null,
                        new Automap.BlockerData[count]);
                    s_fBlockers.SetValue(null,
                        new Automap.Blocker[0]);
                    s_fGenerated.SetValue(null, true);
                }
                catch { }
                return true;
            }
        }

        private static bool IntersectDisk(Vector3 normal,
            Vector3 pointOnPlane, float radius,
            Vector3 pointInSpace, Vector3 rayDir)
        {
            if (s_intersectDisk == null)
                return true; // fail toward blocking
            return (bool)s_intersectDisk.Invoke(null,
                new object[] { normal, pointOnPlane, radius,
                               pointInSpace, rayDir });
        }

        // MarkChunksAsVisible guard: never let a null
        // blocker array storm. Try generating once; if
        // still null, skip stock this call.
        internal static bool MarkGuard()
        {
            Resolve();
            if (s_fBlockers == null)
                return true; // unknown layout: stock stands
            if (s_fBlockers.GetValue(null) != null &&
                s_fBlockerInfo.GetValue(null) != null)
                return true;
            Generate();
            if (s_fBlockers.GetValue(null) != null)
                return true;
            if (!s_guardLogged)
            {
                s_guardLogged = true;
                Debug.Log(kTag + " MarkChunksAsVisible " +
                    "skipped: blocker arrays unavailable.");
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(Automap), "GenerateDoorBlockers")]
    public class Automap_GenerateDoorBlockers_Fix
    {
        static bool Prefix()
        {
            try { return !AutomapBlockerFix.Generate(); }
            catch (Exception ex)
            {
                Debug.Log("[AutomapBlockerFix] prefix " +
                    "failed, stock stands: " + ex.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Automap), "MarkChunksAsVisible")]
    public class Automap_MarkChunksAsVisible_Guard
    {
        static bool Prefix()
        {
            try { return AutomapBlockerFix.MarkGuard(); }
            catch { return true; }
        }
    }
}
