using HarmonyLib;
using Overload;
using System.Collections.Generic;
using System.Reflection.Emit;
using UnityEngine;

namespace GameMod
{
    // Chunk activation (upstream MPFix ghost-projectile fix,
    // 23267c4, indexing corrected Dec 17 2026):
    //
    // Stock ChunkManager.ActivateChunks SetActive(false)s every
    // chunk with no segment visible from the player's segment
    // (plus chunks holding active robots). That also kills the
    // chunk's colliders, so projectiles ghost through geometry
    // in inactive chunks. This replacement keeps every chunk
    // GameObject active and culls only its Renderer, preserving
    // stock visibility semantics without the ghosting.
    //
    // The upstream replacement had two indexing bugs that
    // together disabled culling entirely (Jason, Dec 17 2026
    // L2 flight: through the Swatter-room energy-center hole
    // the whole map rendered through walls; log chunks=322/322
    // for the entire flight):
    //  1. The per-chunk loop toggled
    //     m_master_chunk_array[Segments[l].ChunkNum] instead of
    //     m_master_chunk_array[l]. On L2 the first 322 segments
    //     are all in chunk 8, so only chunk 8's renderer was
    //     ever toggled and 321 of 322 chunks were never culled.
    //  2. The robot loop dropped stock's
    //     m_active_robot_segments[m] check. That array is
    //     bool[NumSegments] (RobotManager.InitActiveRobotSegments),
    //     so the loop re-enabled the renderer of every chunk
    //     that owns a segment -- all of them -- on every call,
    //     undoing even chunk 8's culling.
    // Net effect pre-fix: every chunk renderer on, always, on
    // every level (dense L1 included: 139 of 145 chunks never
    // culled, the rest re-enabled by bug 2). Sparse visibility
    // did not introduce this; L2's scale made it visible.
    //
    // Third layer (Jason Dec 17 14:15 flight, post b4fe7a1 +
    // wafer exemption 77a2b3f): toggling only the chunk
    // GameObject's OWN Renderer culls nothing on converted
    // levels. Measured live L2 .sp 0dfc7c5c: real chunks 0-22
    // have NO own MeshRenderer; all 34 own-renderer chunks are
    // wafer chunks (exempt), hence chunkRenderers=34/322
    // constant all flight, while 2123 of 2157 chunk renderers
    // are sm_* CHILDREN of wafer chunk GOs and stayed on --
    // whole map through the energy-center hole, unchanged.
    // L1 control identical (real 0-10 none, 26 own all wafer,
    // 691 chunk renderers). Fix below: toggle every sm_*
    // child renderer (+ own), and judge wafer chunks by their
    // render bounds, not their parked segment: terrain/sky
    // sized bounds (>=90 m horizontal, L2 42 chunks incl.
    // 102.4 m terrain sectors) always on; other wafer chunks
    // on iff bounds closest point <=60 m from the player
    // (stock rule is 45 m segment centres; 60 m bounds is the
    // measured sweet spot, verifier
    // tools/verify_chunk_child_culling_2026_12_17.py).
    // Real chunks keep stock array semantics. Name filter
    // sm_*/own only, so runtime-hidden non-level renderers
    // under a chunk are never force-enabled by culling.
    //
    // SPLIT ORACLE (Dec 19 2026): real chunks now read the
    // render oracle (all-visible on sidecar-bound D3
    // levels, dense and sparse alike) and the wafer bounds
    // radius is effectively all-on there too -- terrain
    // sightlines run to 420 m, so 45/60 m culling deleted
    // Swatters and terrain the player was looking at
    // (forcefields, never culled, rendered alone). Stock
    // levels keep the exact 45 m oracle + 60 m wafer
    // radius. Automap/lights/probes stay 45 m (see
    // SparseSegmentVisibility header). Perf fallback is
    // one constant: kWaferRenderRadiusD3 below (and the
    // render oracle gate) -- L2 totals 123k tris / 2,157
    // renderers, all-on was flown playable pre-Dec-17.
    // DEC 27 2026 L2 END FPS (Jason: L2 worked pretty
    // good, framerates terrible towards the end; live
    // EDA36151): all-on render is the sink class on big
    // levels. Measured: L2 2,157 chunk renderers / 322
    // chunks / 6,977 segments vs L1 691 renderers and
    // L5 669/669 on in the Dec 27 log at 7-14 ms avg.
    // L2 tower end also concentrates 272/476 placed
    // objects (54 enemies) within 120 m of the docking
    // door vs 20 objects within 120 m of spawn, so the
    // end pays all-on draw submission PLUS the densest
    // entity/light load. Fix: chunk GEOMETRY culls by
    // render-bounds distance (140 m, terrain/sky exempt
    // as before, no-bounds fail-open, 45 m stock oracle
    // still force-ons), while ENTITY relevance stays
    // all-on (Dec 19 Swatter lesson untouched: bots,
    // forcefields, props never cull). 140 m is >3x the
    // stock 45 m rule and >2x the old 60 m wafer radius
    // that deleted looked-at terrain -- terrain chunks
    // are exempt here regardless of distance. Indoor
    // sightlines beyond 140 m would show missing room
    // geometry: named flight check, one-constant tune
    // (kChunkRenderRadiusD3). ActivateChunks also
    // early-outs when player segment + 8 m position cell
    // are unchanged, skipping the O(segments+renderers)
    // toggle loop on repeat calls.
    //
    // DEC 27 2026 FPS SLICE A (ranked 5, general): full
    // runs were O(segments) binary searches + a fresh
    // bool[] + a renderer walk of EVERY chunk even when
    // nothing flipped, plus a repeat walk per active
    // robot segment. Now: sparse levels iterate the
    // 45 m neighbour row only, scratch/state arrays are
    // cached, renderers are walked only on a state
    // flip, robot force-on is deduped through the
    // desired set and bounded to 180 m bounds distance
    // (was unbounded: a distant active robot re-enabled
    // its chunk at any range), and the D3 bounds cull
    // gets hysteresis (on <=140 m, off >=155 m) so a
    // chunk at the boundary stops flickering as the
    // player crosses 8 m cells. Stock levels keep the
    // exact 60 m rule and dense-table scan. Visible set
    // is unchanged outside the 140-155 m hysteresis
    // band and the >180 m robot-force-on bound (both
    // intended; verifier checks the pure decision
    // functions + set equality outside those bands).
    // Full-run count/ms/flips are exposed for [D3Fps].
    [HarmonyPatch(typeof(ChunkManager), "ActivateChunks")]
    class MPFixGhostProjectiles_ChunkManager_ActivateChunks
    {
        // Wafer bounds radius: stock levels keep the
        // measured 60 m; D3 levels render as far as the
        // player can see (far clip is 1023 m, longest
        // measured terrain sightline 420 m), so 2000 m is
        // all-on with margin. Dec 27 2026: all-on DID
        // cost FPS at L2 end; 140 m bounds culling now
        // (see header). One-constant tune.
        private const float kWaferRenderRadiusStock = 60f;
        private const float kWaferRenderRadiusD3 = 140f;
        // Hysteresis off-radius (D3 only): a chunk that
        // is on stays on until its bounds are 155 m
        // away; a chunk that is off turns on at 140 m.
        private const float kChunkOffRadiusD3 = 155f;
        // Robot force-on bound: an active robot keeps
        // its chunk on only within 180 m (bounds
        // closest point). Beyond chunk cull + margin,
        // so a visible robot never loses its room.
        private const float kRobotForceOnRadius = 180f;

        // Renderer cache keyed by the master chunk array, so
        // the per-call loops do not GetComponent every chunk.
        private static GameObject[] s_cachedMaster;
        private static Renderer[][] s_cachedRenderers;
        private static Bounds[] s_cachedBounds;
        private static bool[] s_cachedHasBounds;
        private static bool[] s_cachedExempt;

        // Parked decal-anchor ("wafer") chunks (Dec 17 2026
        // terrain-seams checker): the D3 converter hangs every
        // room/terrain/sky decal mesh on a segment parked
        // ~300 m below the level (WAFER_Y_OFFSET), and the
        // editor puts each wafer in its own chunk. No real
        // segment is within the 45 m visibility rule of a
        // wafer centre (measured live L1/L2: min 213 m), so
        // stock/fixed activation culls 100% of terrain + room
        // decals from everywhere -- the indexing bugs above
        // were the only thing masking that. Chunks whose
        // segments are ALL parked wafers are exempt: always
        // visible. Stock levels have no such chunks (no
        // segment centre below y=-200), so this is inert
        // there. NEVER deploy the chunk fix without this.
        private static bool[] s_cachedWaferChunks;
        private static object s_cachedSegments;
        // ActivateChunks repeat-call early-out state.
        private static GameObject[] s_lastMaster;
        private static int s_lastSegment = -1;
        private static Vector3 s_lastCell;
        private static bool s_lastValid;
        private static float s_lastTime;
        // Cached scratch + per-chunk applied state
        // (FPS slice A): no per-run allocation, and
        // renderer walks only where state flips.
        private static bool[] s_oracleVisible;
        private static bool[] s_desired;
        private static bool[] s_chunkState;
        private static bool s_stateValid;
        // [D3Fps] instrumentation (cumulative).
        private static long s_statRuns;
        private static long s_statEarlyOuts;
        private static long s_statFlips;
        private static double s_statMsTotal;
        private static double s_statMsMax;

        internal static void ActivateStats(
            out long runs, out long earlyOuts,
            out long flips, out double msTotal,
            out double msMax)
        {
            runs = s_statRuns;
            earlyOuts = s_statEarlyOuts;
            flips = s_statFlips;
            msTotal = s_statMsTotal;
            msMax = s_statMsMax;
        }

        // Chunk renderer counts from the cached
        // registry (no scene scan) for [D3Fps].
        internal static void ChunkRendererCounts(
            out int renderersOn, out int renderersTotal,
            out int chunksOn, out int chunksTotal)
        {
            renderersOn = 0;
            renderersTotal = 0;
            chunksOn = 0;
            chunksTotal = 0;
            if (s_cachedRenderers == null)
                return;
            chunksTotal = s_cachedRenderers.Length;
            for (int i = 0; i < s_cachedRenderers.Length;
                 i++)
            {
                Renderer[] rs = s_cachedRenderers[i];
                if (rs == null) continue;
                bool anyOn = false;
                for (int j = 0; j < rs.Length; j++)
                {
                    if (rs[j] == null) continue;
                    renderersTotal++;
                    if (rs[j].enabled)
                    {
                        renderersOn++;
                        anyOn = true;
                    }
                }
                if (s_stateValid &&
                    s_chunkState != null &&
                    i < s_chunkState.Length)
                {
                    if (s_chunkState[i]) chunksOn++;
                }
                else if (anyOn)
                    chunksOn++;
            }
        }

        // Pure decision (offline-verifier driven).
        // oracle/exempt/no-bounds always on; otherwise
        // bounds distance with D3 hysteresis, stock
        // exact 60 m.
        internal static bool DecideChunkVisible(
            bool oracleVisible, bool exempt,
            bool hasBounds, float distSq, bool wasOn,
            bool d3Level)
        {
            if (oracleVisible || exempt || !hasBounds)
                return true;
            float radius = d3Level
                ? (wasOn ? kChunkOffRadiusD3
                         : kWaferRenderRadiusD3)
                : kWaferRenderRadiusStock;
            return distSq <= radius * radius;
        }

        // Pure decision (offline-verifier driven):
        // robot force-on bound.
        internal static bool DecideRobotForceOn(
            bool hasBounds, float distSq)
        {
            if (!hasBounds)
                return true;
            return distSq <=
                kRobotForceOnRadius * kRobotForceOnRadius;
        }

        // External renderer toggles (ForceActivateAll)
        // make the applied-state cache stale; the next
        // full run re-walks every chunk once.
        internal static void InvalidateChunkState()
        {
            s_stateValid = false;
        }

        private static bool[] WaferChunksFor(int numChunks)
        {
            SegmentData[] segments = ChunkManager.Segments;
            if (object.ReferenceEquals(s_cachedSegments, segments) &&
                s_cachedWaferChunks != null &&
                s_cachedWaferChunks.Length == numChunks)
                return s_cachedWaferChunks;
            s_cachedSegments = segments;
            bool[] wafer = new bool[numChunks];
            bool[] hasReal = new bool[numChunks];
            bool[] hasAny = new bool[numChunks];
            if (segments != null)
            {
                for (int i = 0; i < segments.Length; i++)
                {
                    int chunk = segments[i].ChunkNum;
                    if (chunk < 0 || chunk >= numChunks)
                        continue;
                    hasAny[chunk] = true;
                    if (segments[i].Center.y >= -200f)
                        hasReal[chunk] = true;
                }
            }
            for (int c = 0; c < numChunks; c++)
                wafer[c] = hasAny[c] && !hasReal[c];
            s_cachedWaferChunks = wafer;
            return wafer;
        }

        private static Renderer[][] RenderersFor(
            GameObject[] master, int numChunks)
        {
            if (!object.ReferenceEquals(s_cachedMaster, master) ||
                s_cachedRenderers == null ||
                s_cachedRenderers.Length != numChunks)
            {
                s_cachedMaster = master;
                s_stateValid = false;
                s_chunkState = new bool[numChunks];
                s_oracleVisible = new bool[numChunks];
                s_desired = new bool[numChunks];
                s_cachedRenderers = new Renderer[numChunks][];
                s_cachedBounds = new Bounds[numChunks];
                s_cachedHasBounds = new bool[numChunks];
                s_cachedExempt = new bool[numChunks];
                bool[] wafer = WaferChunksFor(numChunks);
                int totalRenderers = 0, waferChunks = 0,
                    exemptChunks = 0;
                for (int i = 0; i < numChunks; i++)
                {
                    if (wafer[i]) waferChunks++;
                    if (master[i] == null)
                    {
                        s_cachedRenderers[i] = new Renderer[0];
                        continue;
                    }
                    Renderer[] all =
                        master[i].GetComponentsInChildren<Renderer>(true);
                    System.Collections.Generic.List<Renderer> keep =
                        new System.Collections.Generic.List<Renderer>();
                    bool hasBounds = false;
                    Bounds bounds = new Bounds();
                    foreach (Renderer rend in all)
                    {
                        if (rend == null) continue;
                        bool own = rend.gameObject == master[i];
                        if (!own && !rend.gameObject.name
                                .StartsWith("sm_"))
                            continue;
                        keep.Add(rend);
                        Bounds b = rend.bounds;
                        if (b.size.sqrMagnitude > 0f)
                        {
                            if (hasBounds) bounds.Encapsulate(b);
                            else { bounds = b; hasBounds = true; }
                        }
                    }
                    s_cachedRenderers[i] = keep.ToArray();
                    totalRenderers += keep.Count;
                    s_cachedBounds[i] = bounds;
                    s_cachedHasBounds[i] = hasBounds;
                    // Terrain/sky wafer chunks: bounds span a
                    // whole terrain sector (102.4 m) or the sky
                    // dome; distance culling them deletes the
                    // outdoors. Room wafer chunks measure
                    // median ~15 m, so >=90 m is a clean split
                    // (verifier census L1/L2). No-bounds wafer
                    // chunks fail open (exempt).
                    s_cachedExempt[i] = wafer[i] &&
                        (!hasBounds ||
                         Mathf.Max(bounds.size.x, bounds.size.z)
                             >= 90f);
                    if (s_cachedExempt[i]) exemptChunks++;
                }
                Debug.Log("[ChunkCull] chunks=" + numChunks +
                    " renderers=" + totalRenderers +
                    " waferChunks=" + waferChunks +
                    " terrainSkyExempt=" + exemptChunks);
                if (SparseSegmentVisibility.RenderAllActive())
                    Debug.Log("[RenderAll] D3 level: render/" +
                        "entity visibility all-on, chunks=" +
                        numChunks + " renderers=" +
                        totalRenderers + " waferChunks=" +
                        waferChunks + " (automap/lights/" +
                        "probes stay 45m)");
            }
            return s_cachedRenderers;
        }

        private static void SetChunkVisible(
            GameObject[] master, Renderer[][] renderers,
            int chunk, bool visible)
        {
            if (chunk < 0 || chunk >= master.Length ||
                master[chunk] == null)
                return;
            if (visible && !master[chunk].activeSelf)
                master[chunk].SetActive(true);
            if (chunk >= renderers.Length) return;
            foreach (Renderer mr in renderers[chunk])
            {
                if (mr != null && mr.enabled != visible)
                    mr.enabled = visible;
            }
        }

        // Flip-only apply: walk a chunk's renderers
        // only when its applied state changes (or the
        // state cache was invalidated externally).
        private static void ApplyChunkState(
            GameObject[] master, Renderer[][] renderers,
            int chunk, bool visible)
        {
            if (s_stateValid && s_chunkState != null &&
                chunk >= 0 &&
                chunk < s_chunkState.Length &&
                s_chunkState[chunk] == visible)
                return;
            SetChunkVisible(master, renderers, chunk,
                visible);
            if (s_chunkState != null && chunk >= 0 &&
                chunk < s_chunkState.Length)
                s_chunkState[chunk] = visible;
            s_statFlips++;
        }

        static bool Prefix(GameObject[] ___m_master_chunk_array, int ___m_num_chunks_in_level)
        {
            int numSegments = GameManager.m_level_data.NumSegments;
            int segmentIndex = GameManager.m_player_ship.SegmentIndex;
            if (segmentIndex < 0 || segmentIndex >= numSegments)
            {
                return false;
            }

            if (GameplayManager.IsMultiplayer && Server.IsActive())
            {
                return false;
            }

            int numChunks = ___m_num_chunks_in_level;
            if (numChunks > ___m_master_chunk_array.Length)
                numChunks = ___m_master_chunk_array.Length;
            Renderer[][] renderers = RenderersFor(
                ___m_master_chunk_array, numChunks);

            // Repeat call, same segment and same 8 m
            // position cell: visible set cannot change
            // (bounds culling moves in 140 m steps), so
            // skip the O(segments + renderers) loop.
            // Robot-active force-on is covered by the
            // 140 m bounds radius for any robot the
            // player can see; distant robot chunks
            // culling is the point.
            Vector3 cellPos =
                GameManager.m_player_ship.transform.position;
            Vector3 cell = new Vector3(
                Mathf.Floor(cellPos.x / 8f),
                Mathf.Floor(cellPos.y / 8f),
                Mathf.Floor(cellPos.z / 8f));
            if (s_lastValid && s_stateValid &&
                object.ReferenceEquals(s_lastMaster,
                    ___m_master_chunk_array) &&
                s_lastSegment == segmentIndex &&
                s_lastCell == cell)
            {
                s_statEarlyOuts++;
                return false;
            }
            s_lastMaster = ___m_master_chunk_array;
            s_lastSegment = segmentIndex;
            s_lastCell = cell;
            s_lastValid = true;
            s_lastTime = Time.time;

            long t0 = System.Diagnostics.Stopwatch
                .GetTimestamp();
            s_statRuns++;

            if (s_oracleVisible == null ||
                s_oracleVisible.Length < numChunks)
            {
                s_oracleVisible = new bool[numChunks];
                s_desired = new bool[numChunks];
                s_chunkState = new bool[numChunks];
                s_stateValid = false;
            }
            System.Array.Clear(s_oracleVisible, 0,
                numChunks);
            System.Array.Clear(s_desired, 0, numChunks);

            if (!GameplayManager.m_use_segment_visibility)
            {
                // Stock: every chunk active. Renderer form:
                // every chunk visible.
                for (int l = 0; l < numChunks; l++)
                    ApplyChunkState(
                        ___m_master_chunk_array,
                        renderers, l, true);
                s_stateValid = true;
                RecordRunMs(t0);
                return false;
            }

            // 45 m oracle-visible chunks. Sparse levels:
            // iterate the neighbour row only. Dense/
            // stock (and sparse fail-open): exact stock
            // scan, unchanged semantics.
            int[] row;
            if (SparseSegmentVisibility
                    .TryGetNeighbourRow(segmentIndex,
                        out row))
            {
                for (int t = 0; t < row.Length; t++)
                {
                    int k = row[t];
                    if (k < 0 || k >= numSegments)
                        continue;
                    int chunk =
                        ChunkManager.Segments[k].ChunkNum;
                    if (chunk >= 0 && chunk < numChunks)
                        s_oracleVisible[chunk] = true;
                }
            }
            else
            {
                for (int k = 0; k < numSegments; k++)
                {
                    if (SparseSegmentVisibility.VisibleOrStock(GameManager.m_level_data.m_segment_visibility, segmentIndex, k) > 0)
                    {
                        int chunk = ChunkManager.Segments[k].ChunkNum;
                        if (chunk >= 0 && chunk < numChunks)
                            s_oracleVisible[chunk] = true;
                    }
                }
            }

            bool d3Level =
                SparseSegmentVisibility.RenderAllActive();
            Vector3 playerPos = cellPos;
            for (int l = 0; l < numChunks; l++)
            {
                bool wasOn = s_stateValid &&
                    s_chunkState != null &&
                    l < s_chunkState.Length &&
                    s_chunkState[l];
                float distSq = s_cachedHasBounds[l]
                    ? s_cachedBounds[l]
                        .SqrDistance(playerPos)
                    : 0f;
                s_desired[l] = DecideChunkVisible(
                    s_oracleVisible[l],
                    s_cachedExempt[l],
                    s_cachedHasBounds[l], distSq, wasOn,
                    d3Level);
            }

            // Stock robot force-on: only segments flagged
            // in m_active_robot_segments
            // (bool[NumSegments]), deduped through the
            // desired set and bounded to 180 m.
            bool[] activeRobotSegments =
                RobotManager.m_active_robot_segments;
            if (activeRobotSegments != null)
            {
                int num2 = activeRobotSegments.Length;
                if (num2 > numSegments)
                    num2 = numSegments;
                for (int m = 0; m < num2; m++)
                {
                    if (!activeRobotSegments[m])
                        continue;
                    int chunk =
                        ChunkManager.Segments[m].ChunkNum;
                    if (chunk < 0 || chunk >= numChunks ||
                        s_desired[chunk])
                        continue;
                    float distSq =
                        s_cachedHasBounds[chunk]
                            ? s_cachedBounds[chunk]
                                .SqrDistance(playerPos)
                            : 0f;
                    if (DecideRobotForceOn(
                            s_cachedHasBounds[chunk],
                            distSq))
                        s_desired[chunk] = true;
                }
            }

            for (int l = 0; l < numChunks; l++)
                ApplyChunkState(___m_master_chunk_array,
                    renderers, l, s_desired[l]);
            s_stateValid = true;
            RecordRunMs(t0);
            return false;
        }

        private static void RecordRunMs(long t0)
        {
            double ms = (System.Diagnostics.Stopwatch
                    .GetTimestamp() - t0) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
            s_statMsTotal += ms;
            if (ms > s_statMsMax)
                s_statMsMax = ms;
        }
    }

    [HarmonyPatch(typeof(ChunkManager), "ForceActivateAll")]
    class MPFixGhostProjectiles_ChunkManager_ForceActivateAll
    {
        static void SetEnabledTrue(GameObject go)
        {
            // Applied-state cache no longer matches the
            // renderers; next ActivateChunks re-walks.
            MPFixGhostProjectiles_ChunkManager_ActivateChunks
                .InvalidateChunkState();
            // Own + sm_* child renderers, matching the
            // ActivateChunks toggle set above; own-only left
            // converted level meshes culled after a force
            // activate (automap etc.).
            foreach (Renderer mr in
                     go.GetComponentsInChildren<Renderer>(true))
            {
                if (mr == null) continue;
                if (mr.gameObject != go &&
                    !mr.gameObject.name.StartsWith("sm_"))
                    continue;
                mr.enabled = true;
            }
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> codes)
        {
            int state = 0;
            foreach (var code in codes)
            {
                if (code.opcode == OpCodes.Ldsfld && code.operand == AccessTools.Field(typeof(ChunkManager), "m_master_chunk_array"))
                    state++;

                if (state == 2 && code.opcode == OpCodes.Callvirt && code.operand == AccessTools.Method(typeof(GameObject), "SetActive"))
                {
                    state = 3;
                    yield return code;
                    yield return new CodeInstruction(OpCodes.Ldsfld, AccessTools.Field(typeof(ChunkManager), "m_master_chunk_array"));
                    yield return new CodeInstruction(OpCodes.Ldloc_2);
                    yield return new CodeInstruction(OpCodes.Ldelem_Ref);
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MPFixGhostProjectiles_ChunkManager_ForceActivateAll), "SetEnabledTrue"));
                    continue;
                }
                yield return code;
            }
        }
    }
}
