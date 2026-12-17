using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Sparse segment visibility (Dec 17 2026, D3 campaign
    // breadth -- segment cap / N^2 visibility class):
    //
    // The dense SegmentToSegmentVisibility table is int[N^2]:
    // 209 MB of L2's 237 MB .sp at 7,227 segments, and
    // 3.3 GB at L12's 28,694 segments. Above the converter's
    // SPARSE_VIS_THRESHOLD (4096 segments) the editor now
    // writes an EMPTY (non-null) table as a sparse marker.
    //
    // Shipped D3 visibility semantics are exactly "segment
    // centres within 45 m": the editor writes an all-visible
    // table and the converter's _patch_sp_visibility zeroes
    // pairs beyond 45 m (measured pair-for-pair identical on
    // live L1: 287,596 kept pairs, L2: 2,690,005 kept pairs,
    // zero extra / zero missing vs the distance rule). So
    // this rebuilds the identical table sparsely from segment
    // centres at load: sorted neighbour rows via a 45 m
    // spatial grid, double-precision distance test matching
    // the converter patch exactly.
    //
    // Consumers covered:
    //  - LevelData.IndexAs2D indexer (chunk activation,
    //    lights, entity culling, spawn distance, MP fix,
    //    SkyProbe): Harmony prefix, dense levels untouched.
    //  - Automap.MarkTotalChunksVisible (direct dense-array
    //    read, O(N^2 * chunks)): sparse replacement.
    //  - AutomapBlockerFix.Generate (direct dense-array
    //    read): routed through VisibleOrDense below.
    //
    // Fail-open: if the sparse build fails on a sparse-marker
    // level, every pair reports visible (1) -- playable with
    // an FPS cost, never an exception storm or a black level.
    // Dense/stock levels (table length == N^2) never activate
    // this path.
    internal static class SparseSegmentVisibility
    {
        private const string kTag = "[SparseVis]";
        private const double kMaxDistSq = 45.0 * 45.0;
        private const float kCell = 45f;

        private static object s_geom;
        private static int s_n;
        private static int[][] s_rows;
        private static bool s_active;
        private static bool s_failed;

        // True when the current level carries the sparse
        // marker and rows are ready (or failed open).
        internal static bool EnsureBuilt()
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.m_geometry == null ||
                    ld.Segments == null)
                    return false;
                if (object.ReferenceEquals(s_geom, ld.m_geometry))
                    return s_active;
                s_geom = ld.m_geometry;
                s_rows = null;
                s_active = false;
                s_failed = false;
                s_n = ld.Segments.Length;
                int[] dense = ld.m_geometry
                    .SegmentToSegmentVisibility;
                if (dense == null || dense.Length == s_n * s_n)
                    return false; // stock/dense: untouched
                if (dense.Length != 0)
                {
                    Debug.Log(kTag + " unexpected visibility " +
                        "table length " + dense.Length +
                        " for " + s_n + " segments; " +
                        "reporting all visible");
                    s_active = true;
                    s_failed = true;
                    return true;
                }
                BuildRows(ld.Segments);
                s_active = true;
                long kept = 0;
                for (int i = 0; i < s_n; i++)
                    kept += s_rows[i].Length;
                Debug.Log(kTag + " sparse visibility built: " +
                    "segments=" + s_n + " kept pairs=" + kept +
                    " (dense table would be " +
                    (4L * s_n * s_n / 1048576L) + " MiB)");
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " build failed, reporting " +
                    "all visible (fail-open): " + ex);
                s_active = true;
                s_failed = true;
                s_rows = null;
                return true;
            }
        }

        private static void BuildRows(SegmentData[] segments)
        {
            int n = segments.Length;
            var grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < n; i++)
            {
                long key = CellKey(segments[i].Center);
                List<int> list;
                if (!grid.TryGetValue(key, out list))
                {
                    list = new List<int>();
                    grid[key] = list;
                }
                list.Add(i);
            }
            s_rows = new int[n][];
            var row = new List<int>();
            for (int i = 0; i < n; i++)
            {
                row.Clear();
                Vector3 c = segments[i].Center;
                int cx = (int)Math.Floor(c.x / kCell);
                int cy = (int)Math.Floor(c.y / kCell);
                int cz = (int)Math.Floor(c.z / kCell);
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    List<int> list;
                    if (!grid.TryGetValue(
                            Pack(cx + dx, cy + dy, cz + dz),
                            out list))
                        continue;
                    for (int t = 0; t < list.Count; t++)
                    {
                        int j = list[t];
                        Vector3 o = segments[j].Center;
                        double ddx = (double)c.x - o.x;
                        double ddy = (double)c.y - o.y;
                        double ddz = (double)c.z - o.z;
                        if (ddx * ddx + ddy * ddy +
                                ddz * ddz <= kMaxDistSq)
                            row.Add(j);
                    }
                }
                row.Sort();
                s_rows[i] = row.ToArray();
            }
        }

        private static long CellKey(Vector3 c)
        {
            return Pack((int)Math.Floor(c.x / kCell),
                        (int)Math.Floor(c.y / kCell),
                        (int)Math.Floor(c.z / kCell));
        }

        // Cell coords fit in 21 bits each for any level
        // extent under ~47 km; offset into unsigned range.
        private static long Pack(int x, int y, int z)
        {
            return ((long)(x + 1048576) << 42) |
                   ((long)(y + 1048576) << 21) |
                   (long)(z + 1048576);
        }

        // 1/0 for sparse levels; -1 when not sparse (caller
        // uses the stock dense path).
        internal static int Visible(int i, int j)
        {
            if (!EnsureBuilt())
                return -1;
            if (s_failed || s_rows == null)
                return 1;
            if (i < 0 || i >= s_n || j < 0 || j >= s_n)
                return 0;
            return Array.BinarySearch(s_rows[i], j) >= 0
                ? 1 : 0;
        }

        // For direct dense-array readers: sparse value when
        // active, else the dense table entry.
        internal static int VisibleOrDense(
            int i, int j, int[] dense, int n)
        {
            int v = Visible(i, j);
            if (v >= 0)
                return v;
            return dense[i * n + j];
        }

        internal static int[][] Rows { get { return s_rows; } }
        internal static bool Failed { get { return s_failed; } }
    }

    [HarmonyPatch(typeof(LevelData.IndexAs2D), "get_Item")]
    public class IndexAs2D_SparseVis
    {
        static bool Prefix(int i, int j, ref int __result)
        {
            try
            {
                int v = SparseSegmentVisibility.Visible(i, j);
                if (v < 0)
                    return true; // dense/stock: stock getter
                __result = v;
                return false;
            }
            catch
            {
                return true;
            }
        }
    }

    // Stock MarkTotalChunksVisible reads the dense table
    // directly in an O(N^2 * chunks) triple loop. Sparse
    // replacement: same m_chunks_visible_per_segment result
    // (chunk visible from segment i iff some segment in it
    // is within 45 m of i) from the neighbour rows.
    [HarmonyPatch(typeof(Automap), "MarkTotalChunksVisible")]
    public class Automap_MarkTotalChunksVisible_Sparse
    {
        private static FieldInfo s_fComputed;
        private static FieldInfo s_fPerSegment;
        private static FieldInfo s_fFullyExploited;

        static bool Prefix()
        {
            try
            {
                if (!SparseSegmentVisibility.EnsureBuilt())
                    return true; // dense/stock
                BindingFlags bf = BindingFlags.Static |
                    BindingFlags.NonPublic | BindingFlags.Public;
                if (s_fComputed == null)
                {
                    s_fComputed = typeof(Automap).GetField(
                        "m_segment_chunk_visibility_computed",
                        bf);
                    s_fPerSegment = typeof(Automap).GetField(
                        "m_chunks_visible_per_segment", bf);
                    s_fFullyExploited = typeof(Automap)
                        .GetField("m_segment_fully_exploited",
                                  bf);
                }
                if (s_fComputed == null ||
                    s_fPerSegment == null ||
                    s_fFullyExploited == null)
                {
                    Debug.Log("[SparseVis] Automap fields " +
                        "not found; stock path stands " +
                        "(will fail on sparse table)");
                    return true;
                }
                if ((bool)s_fComputed.GetValue(null))
                    return false;
                SegmentData[] segments =
                    GameManager.m_level_data.Segments;
                int n = segments.Length;
                int nChunks =
                    GameManager.m_level_data.Chunks.Length;
                var perSegment = new int[n, nChunks];
                int[][] rows = SparseSegmentVisibility.Rows;
                if (rows != null)
                {
                    for (int i = 0; i < n; i++)
                    {
                        int[] row = rows[i];
                        for (int t = 0; t < row.Length; t++)
                        {
                            int chunk =
                                segments[row[t]].ChunkNum;
                            if (chunk >= 0 && chunk < nChunks)
                                perSegment[i, chunk] = 1;
                        }
                    }
                }
                else
                {
                    // Fail-open: every chunk visible.
                    for (int i = 0; i < n; i++)
                        for (int k = 0; k < nChunks; k++)
                            perSegment[i, k] = 1;
                }
                s_fPerSegment.SetValue(null, perSegment);
                s_fFullyExploited.SetValue(
                    null, new bool[n]);
                s_fComputed.SetValue(null, true);
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log("[SparseVis] MarkTotalChunks" +
                    "Visible sparse path failed: " + ex);
                return true;
            }
        }
    }
}
