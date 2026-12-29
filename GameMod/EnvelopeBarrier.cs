using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Envelope barrier solid (Dec 29 2026, Jason L4 city
    // flight: flew straight up far above the skyscrapers,
    // whole map in one view).
    //
    // D3 truth: placeholder-texture PF_BLOCK portal faces
    // (Rainbow Texture / InvisibleTrainBarrier / Sample
    // Texture) are invisible solid barriers. L4's city
    // ceiling is 195 such faces at y=156.4-156.6, with
    // flat cap-room stubs behind them. The converter
    // portal skip dropped 166/195 of them (cap rooms have
    // 7-15 portals, so the dead-end-cap closure rule
    // never fired), leaving open sky. Wave1 made the
    // faces invisible but never emitted most of them.
    //
    // Fix, two halves, one derived polygon set:
    //  - converter emits the faces as transparent1
    //    barrier closures in future .sp reconverts
    //    (d3_rooms) and carries the exact polygons in
    //    sidecar envelope_barriers[] (d3_sidecar);
    //  - this consumer builds the same invisible solid
    //    from the sidecar on deployed pairs whose .sp
    //    predates the emission fix (L4/L6 graft), so
    //    segment indices and saves stay untouched.
    // On a reconverted pair both halves exist and agree
    // (same polygons); the duplicate collider is harmless.
    //
    // Layer 14 (Level, stock wall layer): ship, GuideBot
    // (steering probes + body), bots (Enemy_Level) and
    // projectiles all meet the barrier exactly as D3
    // PF_BLOCK presents it, and stock LOS raycasts
    // (masks include 14) cannot see through it. This is
    // deliberately NOT the cage layer 31: the cage is a
    // containment substitute D3 never had (projectiles
    // and LOS pass), the barrier is D3 geometry (they
    // do not). No renderer: invisible, no placeholder
    // texture can return.
    //
    // Full-tick trace vs stacked envelope hooks:
    //  - CageCollision (PostLoad 535 / StartLevel 790)
    //    re-layers the one cage chunk by bounds
    //    fingerprint; barrier colliders build after it
    //    (534 / 789) and are single polygons whose bounds
    //    cannot match the level-wide cage bounds, so the
    //    unique-match invariant is preserved.
    //  - D3OutsideWorldGuard bot return stays as the
    //    backstop for escapes by any other route; with
    //    the barrier solid, bots no longer exit through
    //    the ceiling in the first place.
    //  - GuideBot nav/steering: probes see layer 14, so
    //    routes treat the ceiling as a wall; nav nodes
    //    above the barrier (8 in L4) become unreachable
    //    by flight, matching D3.
    // Rebuilt every level load, idempotent by name;
    // never serialized into saves. Absent section (older
    // sidecar) = no barriers, fail open loud.
    internal static class EnvelopeBarrier
    {
        private const string kTag = "[D3Envelope]";
        internal const int kBarrierLayer = 14;
        internal const string kNamePrefix =
            "D3EnvelopeBarrier_";

        // Pure decisions (offline harness).
        public static bool ShouldBuild(int recordCount,
            int vertCount)
        {
            return recordCount > 0 && vertCount >= 3;
        }

        // Fan triangulation, both windings: a polygon of
        // n verts yields 2*(n-2) triangles / 6*(n-2)
        // indices, solid from both sides (mirrored D3
        // portal pair in one collider).
        public static int TriangleCount(int vertCount)
        {
            return vertCount < 3 ? 0 : 2 * (vertCount - 2);
        }

        public static int[] BuildIndices(int vertCount)
        {
            if (vertCount < 3)
                return new int[0];
            int[] idx = new int[6 * (vertCount - 2)];
            int t = 0;
            for (int i = 1; i + 1 < vertCount; i++)
            {
                idx[t++] = 0; idx[t++] = i; idx[t++] = i + 1;
                idx[t++] = 0; idx[t++] = i + 1; idx[t++] = i;
            }
            return idx;
        }

        // Signed area of the XZ projection of one fan
        // triangle; opposite windings cancel (harness
        // proves both faces exist, not a doubled front).
        public static float FanSignedAreaXZ(
            float ax, float az, float bx, float bz,
            float cx, float cz)
        {
            return 0.5f * ((bx - ax) * (cz - az)
                - (bz - az) * (cx - ax));
        }

        private static readonly List<GameObject> s_built =
            new List<GameObject>();

        internal static void Apply(string when)
        {
            try
            {
                // Idempotent: drop any previous build (level
                // reload / StartLevel re-assert).
                for (int i = s_built.Count - 1; i >= 0; i--)
                {
                    if (s_built[i] != null)
                        UnityEngine.Object.Destroy(s_built[i]);
                }
                s_built.Clear();

                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null
                    || data.EnvelopeBarriers == null
                    || data.EnvelopeBarriers.Count == 0)
                {
                    Debug.Log(kTag + " " + when
                        + ": no envelope_barriers records"
                        + " -- no barrier solid (fail open)");
                    return;
                }
                int built = 0;
                int tris = 0;
                float minY = float.MaxValue;
                float maxY = float.MinValue;
                foreach (D3Sidecar.EnvelopeBarrierRecord rec
                    in data.EnvelopeBarriers)
                {
                    if (!ShouldBuild(
                            data.EnvelopeBarriers.Count,
                            rec.Verts != null
                                ? rec.Verts.Length : 0))
                        continue;
                    Mesh mesh = new Mesh();
                    mesh.name = kNamePrefix + built;
                    mesh.vertices = rec.Verts;
                    mesh.triangles =
                        BuildIndices(rec.Verts.Length);
                    mesh.RecalculateBounds();
                    GameObject go = new GameObject(
                        kNamePrefix + built);
                    go.layer = kBarrierLayer;
                    MeshCollider mc =
                        go.AddComponent<MeshCollider>();
                    mc.sharedMesh = mesh;
                    mc.convex = false;
                    s_built.Add(go);
                    built++;
                    tris += TriangleCount(rec.Verts.Length);
                    foreach (Vector3 v in rec.Verts)
                    {
                        if (v.y < minY) minY = v.y;
                        if (v.y > maxY) maxY = v.y;
                    }
                }
                Debug.Log(kTag + " " + when + ": built "
                    + built + " invisible barrier collider(s), "
                    + tris + " tris both windings, layer "
                    + kBarrierLayer + ", y " + minY.ToString("F1")
                    + ".." + maxY.ToString("F1"));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " " + when
                    + " failed (fail open): " + ex.ToString());
            }
        }

        [HarmonyPatch(typeof(UserLevelLoader),
            "PostLoadCleanup")]
        [HarmonyPriority(
            LevelLifecycle.PrioPostLoadPostfixEnvelopeBarrier)]
        internal static class PostLoadPatch
        {
            private static void Postfix()
            {
                Apply("postload");
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(
            LevelLifecycle.PrioStartLevelEnvelopeBarrier)]
        internal static class StartLevelPatch
        {
            private static void Postfix()
            {
                Apply("startlevel");
            }
        }
    }
}
