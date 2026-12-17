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
    [HarmonyPatch(typeof(ChunkManager), "ActivateChunks")]
    class MPFixGhostProjectiles_ChunkManager_ActivateChunks
    {
        // Renderer cache keyed by the master chunk array, so
        // the per-call loops do not GetComponent every chunk.
        private static GameObject[] s_cachedMaster;
        private static Renderer[] s_cachedRenderers;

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

        private static Renderer[] RenderersFor(
            GameObject[] master, int numChunks)
        {
            if (!object.ReferenceEquals(s_cachedMaster, master) ||
                s_cachedRenderers == null ||
                s_cachedRenderers.Length != numChunks)
            {
                s_cachedMaster = master;
                s_cachedRenderers = new Renderer[numChunks];
                for (int i = 0; i < numChunks; i++)
                {
                    if (master[i] != null)
                        s_cachedRenderers[i] =
                            master[i].GetComponent<Renderer>();
                }
            }
            return s_cachedRenderers;
        }

        private static void SetChunkVisible(
            GameObject[] master, Renderer[] renderers,
            int chunk, bool visible)
        {
            if (chunk < 0 || chunk >= master.Length ||
                master[chunk] == null)
                return;
            if (visible && !master[chunk].activeSelf)
                master[chunk].SetActive(true);
            Renderer mr = chunk < renderers.Length
                ? renderers[chunk] : null;
            if (mr != null && mr.enabled != visible)
                mr.enabled = visible;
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
            Renderer[] renderers = RenderersFor(
                ___m_master_chunk_array, numChunks);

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
            for (int l = 0; l < numChunks; l++)
            {
                SetChunkVisible(___m_master_chunk_array,
                    renderers, l, array[l] || waferChunks[l]);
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
            var mr = go.GetComponent<Renderer>();
            if (mr != null)
                mr.enabled = true;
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
