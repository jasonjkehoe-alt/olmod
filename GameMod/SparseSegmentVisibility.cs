using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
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
    // Consumers covered (IL census of the real
    // Assembly-CSharp v1.1.1886.0, Dec 17 2026 -- every
    // method referencing SegmentToSegmentVisibility,
    // m_segment_visibility or IndexAs2D.get_Item):
    //  - Indexer consumers (11): RobotManager Trigger/
    //    Robot/Item/Door/PropInRelevantSegment,
    //    ChunkManager ActivateChunks/DisableReflection
    //    Probes/DisableLights, Automap.MarkChunksAsVisible,
    //    ChallengeManager.ChooseSpawnSegmentFromList,
    //    Robot.FindRandomNearbySegment. Each gets a
    //    Harmony TRANSPILER rewriting its get_Item call to
    //    VisibleOrStock below. A prefix on get_Item alone
    //    does NOT work: Mono inlines the tiny indexer into
    //    its callers, so the prefix never ran (proven
    //    Dec 17: 0 [SparseVis] log lines and 34,773
    //    IndexOutOfRange in ItemInRelevantSegment, which
    //    reads the empty sparse table directly inlined).
    //    The get_Item prefix is kept as a belt for any
    //    non-inlined caller.
    //  - Direct dense-array readers (2): Automap.
    //    MarkTotalChunksVisible (sparse replacement
    //    below) and Automap.GenerateDoorBlockers
    //    (replaced by AutomapBlockerFix.Generate, routed
    //    through VisibleOrDense).
    //  - GameMod's own readers: MPFixGhostProjectiles
    //    ActivateChunks prefix (replaces stock, so the
    //    stock transpiler never runs there) and SkyProbe
    //    (DEBUG only) call VisibleOrStock directly.
    //  - Non-consumers: LevelData.Awake (setup; sparse
    //    marker is non-null so no raycast recompute),
    //    Segment2SegmentVis.ComputeSegmentVisibility
    //    (only when table is null), the .sp serializer.
    //  - RobotManager.UpdateActiveStatusAll prefix calls
    //    EnsureBuilt so rows (and the [SparseVis] log
    //    line) happen on the first relevance frame.
    //
    // Fail-open: if the sparse build fails on a sparse-marker
    // level, every pair reports visible (1) -- playable with
    // an FPS cost, never an exception storm or a black level.
    // Dense/stock levels (table length == N^2) never activate
    // this path.
    //
    // SPLIT ORACLE (Dec 19 2026, Jason: L2 terrain Swatters
    // disappear leaving only their forcefield; L5 distant
    // pink through a doorway resolves closer; "make sure
    // everything renders as far as you can see"): the 45 m
    // oracle above is a RELEVANCE/AUTOMAP oracle, not a
    // render oracle. Terrain sightlines run 274-420 m (L2
    // Swatter anchors; 45 m covers 4-5% of terrain centres,
    // 300 m covers 85-100%) and L5 spawn sees terrain to
    // 359 m, so render/entity consumers culling at 45 m
    // delete exactly what the player is looking at, while
    // forcefields (never in any relevance list) render
    // alone. Raising the shared oracle is NOT the fix:
    // automap reveal and the door-blocker explosion
    // (>120 m visible pairs become blockers) depend on
    // 45 m. So render/entity consumers get a second
    // oracle, RenderVisibleOrStock: ALL-VISIBLE on
    // sidecar-bound D3 levels (dense L1/L4 and sparse
    // L2/L3/L5 alike), exact stock/45 m semantics on
    // stock Overload levels. Total geometry is trivial
    // (L2 123k tris / 2,157 renderers, L3 190k tris) and
    // pre-Dec-17 all-renderers-on L1/L2 was flown
    // playable; Unity frustum + depth still hide what is
    // behind walls. Automap (MarkChunksAsVisible,
    // MarkTotalChunksVisible, AutomapBlockerFix),
    // DisableLights, DisableReflectionProbes, Challenge
    // spawn, FindRandomNearbySegment and the get_Item
    // belt stay on the 45 m oracle, unchanged.
    public static class SparseSegmentVisibility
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

        // Transpiler target replacing IndexAs2D.get_Item
        // calls inside stock consumers. Public because the
        // rewritten call site lives in Assembly-CSharp.
        // Sparse level: 45 m oracle (fail-open 1). Dense/
        // stock level: the exact stock table read, so L1
        // behaviour is byte-for-byte the stock semantics.
        public static int VisibleOrStock(
            LevelData.IndexAs2D src, int i, int j)
        {
            int v = Visible(i, j);
            if (v >= 0)
                return v;
            return src[i, j];
        }

        // ---- Render/entity oracle (split, Dec 19 2026) ----
        // All-visible on sidecar-bound D3 levels; otherwise
        // the exact 45 m/stock semantics above. The gate is
        // cached per frame + geometry: D3Sidecar.Get()
        // builds a level-key string per call, and render
        // consumers ask per segment pair (ActivateChunks
        // alone is O(N) per call), so an uncached gate
        // would allocate thousands of strings a frame.
        // Rechecking once a frame also means a sidecar that
        // binds a frame late still turns render-all on.
        private static object s_renderGeom;
        private static int s_renderFrame = -1;
        private static bool s_renderAll;

        internal static bool RenderAllActive()
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                object geom = ld != null ? ld.m_geometry : null;
                int frame = Time.frameCount;
                if (object.ReferenceEquals(s_renderGeom, geom) &&
                    s_renderFrame == frame)
                    return s_renderAll;
                s_renderGeom = geom;
                s_renderFrame = frame;
                s_renderAll = geom != null &&
                    D3Sidecar.Get() != null;
                return s_renderAll;
            }
            catch
            {
                // Fail to stock/45 m culling, never to a
                // crash in a relevance check.
                return false;
            }
        }

        // Transpiler target for render/entity consumers
        // (Robot/Prop/Door/Trigger relevance, chunk
        // activation). Public: rewritten call sites live
        // in Assembly-CSharp. Out-of-range indices keep
        // the 45 m oracle's answer (0 on sparse levels)
        // instead of force-activating a bogus segment.
        public static int RenderVisibleOrStock(
            LevelData.IndexAs2D src, int i, int j)
        {
            if (i >= 0 && j >= 0 && RenderAllActive())
                return 1;
            return VisibleOrStock(src, i, j);
        }

        private static readonly MethodInfo s_getItem =
            typeof(LevelData.IndexAs2D).GetMethod("get_Item");
        private static readonly MethodInfo s_oracle =
            typeof(SparseSegmentVisibility).GetMethod(
                "VisibleOrStock",
                BindingFlags.Public | BindingFlags.Static);
        private static readonly MethodInfo s_renderOracle =
            typeof(SparseSegmentVisibility).GetMethod(
                "RenderVisibleOrStock",
                BindingFlags.Public | BindingFlags.Static);

        // Rewrite every IndexAs2D.get_Item call in the
        // target method to VisibleOrStock(src, i, j):
        // identical stack shape (instance + 2 ints -> int).
        internal static IEnumerable<CodeInstruction>
            RewriteIndexerCalls(
                IEnumerable<CodeInstruction> instructions,
                MethodInfo anchor)
        {
            return RewriteIndexerCalls(
                instructions, anchor, s_oracle);
        }

        // Render/entity consumers rewrite to the
        // all-visible-on-D3 oracle instead (split oracle,
        // Dec 19 2026; see header).
        internal static IEnumerable<CodeInstruction>
            RewriteIndexerCallsRender(
                IEnumerable<CodeInstruction> instructions,
                MethodInfo anchor)
        {
            return RewriteIndexerCalls(
                instructions, anchor, s_renderOracle);
        }

        private static IEnumerable<CodeInstruction>
            RewriteIndexerCalls(
                IEnumerable<CodeInstruction> instructions,
                MethodInfo anchor, MethodInfo oracle)
        {
            foreach (CodeInstruction ins in instructions)
            {
                if ((ins.opcode == OpCodes.Call ||
                     ins.opcode == OpCodes.Callvirt) &&
                    ins.operand is MethodInfo &&
                    (MethodInfo)ins.operand == anchor)
                {
                    yield return new CodeInstruction(
                        OpCodes.Call, oracle);
                }
                else
                {
                    yield return ins;
                }
            }
        }

        internal static int[][] Rows { get { return s_rows; } }
        internal static bool Failed { get { return s_failed; } }

        // Dec 27 2026 FPS slice A: ActivateChunks diet.
        // The 45 m oracle-visible set for segment i is
        // exactly row i on sparse levels, so the chunk
        // pass can iterate the row (~hundreds) instead of
        // binary-searching every segment in the level
        // (thousands) on each full run. Returns false on
        // dense/stock levels (caller keeps the exact
        // stock table scan) and on the fail-open path
        // (every pair visible: caller must not treat an
        // empty row as "nothing visible").
        internal static bool TryGetNeighbourRow(
            int i, out int[] row)
        {
            row = null;
            if (!EnsureBuilt() || s_failed ||
                s_rows == null)
                return false;
            if (i < 0 || i >= s_n)
                return false;
            row = s_rows[i];
            return row != null;
        }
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

    // One transpiler class per stock indexer consumer
    // (IL census above). Stacked-patch trace: Item/Door/
    // Trigger relevance also carry PickupPopin/MPDoors/
    // MPTriggers postfixes (still run after the rewritten
    // original); ActivateChunks also carries the MPFix
    // prefix replacement (stock body skipped, MPFix reads
    // the oracle itself); MarkChunksAsVisible also carries
    // the AutomapBlockerFix guard prefix. Transpilers do
    // not interact with prefix/postfix ordering.
    [HarmonyPatch(typeof(RobotManager),
        "TriggerInRelevantSegment")]
    public class SparseVis_TriggerRelevant
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCallsRender(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    [HarmonyPatch(typeof(RobotManager),
        "RobotInRelevantSegment")]
    public class SparseVis_RobotRelevant
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCallsRender(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    [HarmonyPatch(typeof(RobotManager),
        "ItemInRelevantSegment")]
    public class SparseVis_ItemRelevant
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCalls(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    [HarmonyPatch(typeof(RobotManager),
        "DoorInRelevantSegment")]
    public class SparseVis_DoorRelevant
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCallsRender(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    [HarmonyPatch(typeof(RobotManager),
        "PropInRelevantSegment")]
    public class SparseVis_PropRelevant
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCallsRender(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    [HarmonyPatch(typeof(ChunkManager), "ActivateChunks")]
    public class SparseVis_ActivateChunks
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCallsRender(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    [HarmonyPatch(typeof(ChunkManager),
        "DisableReflectionProbes")]
    public class SparseVis_DisableReflectionProbes
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCalls(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    [HarmonyPatch(typeof(ChunkManager), "DisableLights")]
    public class SparseVis_DisableLights
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCalls(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    [HarmonyPatch(typeof(Automap), "MarkChunksAsVisible")]
    public class SparseVis_MarkChunksAsVisible
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCalls(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    [HarmonyPatch(typeof(ChallengeManager),
        "ChooseSpawnSegmentFromList")]
    public class SparseVis_ChooseSpawnSegment
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCalls(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    [HarmonyPatch(typeof(Robot), "FindRandomNearbySegment")]
    public class SparseVis_FindRandomNearbySegment
    {
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> i)
        { return SparseSegmentVisibility
              .RewriteIndexerCalls(i,
                  AccessTools.Method(
                      typeof(LevelData.IndexAs2D),
                      "get_Item")); }
    }

    // Build sparse rows (and log [SparseVis]) on the
    // first relevance frame, before any consumer reads.
    [HarmonyPatch(typeof(RobotManager),
        "UpdateActiveStatusAll")]
    public class SparseVis_UpdateActiveStatusAll
    {
        private static bool s_loggedEnsureFailure;
        static void Prefix()
        {
            try { SparseSegmentVisibility.EnsureBuilt(); }
            catch (Exception ex)
            {
                // Fail open to stock visibility; EnsureBuilt logs its
                // own build failure, this guards anything outside it.
                if (!s_loggedEnsureFailure)
                {
                    s_loggedEnsureFailure = true;
                    Debug.Log("[SparseVis] EnsureBuilt threw, " +
                        "stock visibility kept (fail-open): " + ex);
                }
            }
        }
    }
}
