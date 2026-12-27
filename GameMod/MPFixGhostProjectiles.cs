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
            if (s_lastValid &&
                object.ReferenceEquals(s_lastMaster,
                    ___m_master_chunk_array) &&
                s_lastSegment == segmentIndex &&
                s_lastCell == cell)
                return false;
            s_lastMaster = ___m_master_chunk_array;
            s_lastSegment = segmentIndex;
            s_lastCell = cell;
            s_lastValid = true;
            s_lastTime = Time.time;

            if (!GameplayManager.m_use_segment_visibility)
            {
                // Stock: every chunk active. Renderer form:
                // every chunk visible.
                for (int l = 0; l < numChunks; l++)
                    SetChunkVisible(___m_master_chunk_array,
                        renderers, l, true);
                return false;
            }

            bool[] array = new bool[numChunks];
            for (int k = 0; k < numSegments; k++)
            {
                if (SparseSegmentVisibility.VisibleOrStock(GameManager.m_level_data.m_segment_visibility, segmentIndex, k) > 0)
                {
                    int chunk = ChunkManager.Segments[k].ChunkNum;
                    if (chunk >= 0 && chunk < numChunks)
                        array[chunk] = true;
                }
            }

            bool[] waferChunks = WaferChunksFor(numChunks);
            float waferRadius =
                SparseSegmentVisibility.RenderAllActive()
                    ? kWaferRenderRadiusD3
                    : kWaferRenderRadiusStock;
            Vector3 playerPos =
                GameManager.m_player_ship.transform.position;
            for (int l = 0; l < numChunks; l++)
            {
                bool visible = array[l];
                if (!visible)
                {
                    // Parked segment is ~300 m below the level;
                    // judge by render bounds instead (see
                    // header). Exempt = terrain/sky/no-bounds.
                    visible = s_cachedExempt[l] ||
                        !s_cachedHasBounds[l] ||
                        s_cachedBounds[l].SqrDistance(playerPos)
                             <= waferRadius * waferRadius;
                }
                SetChunkVisible(___m_master_chunk_array,
                    renderers, l, visible);
            }

            // Stock robot force-on: only segments flagged in
            // m_active_robot_segments (bool[NumSegments]).
            bool[] activeRobotSegments =
                RobotManager.m_active_robot_segments;
            if (activeRobotSegments != null)
            {
                int num2 = activeRobotSegments.Length;
                if (num2 > numSegments)
                    num2 = numSegments;
                for (int m = 0; m < num2; m++)
                {
                    if (activeRobotSegments[m])
                    {
                        SetChunkVisible(
                            ___m_master_chunk_array, renderers,
                            ChunkManager.Segments[m].ChunkNum,
                            true);
                    }
                }
            }

            return false;
        }
    }

    [HarmonyPatch(typeof(ChunkManager), "ForceActivateAll")]
    class MPFixGhostProjectiles_ChunkManager_ForceActivateAll
    {
        static void SetEnabledTrue(GameObject go)
        {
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
