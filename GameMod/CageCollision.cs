using System;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Cage collision layer (Dec 16 2026 evening, L2 tower
    // pocket): the ceiling-boundary cage is a containment
    // substitute, not D3 geometry -- D3 has no surface
    // there. As a stock Level-layer (14) chunk it blocked
    // shots and bot LOS between the tower pocket and the
    // turrets below (raycast-proven on the live .sp: cage
    // step wall / low slab sole blocker for turrets B/E).
    //
    // Fix: move the cage chunk's MeshCollider to layer 31
    // (Monsterball). Layer matrix + decompile masks,
    // measured Dec 16:
    //   - Ship root is layer 9 (Player_Level); matrix 9<->31
    //     collides, so containment (canopy crossing, pocket
    //     fly-around, perimeter seal) is preserved.
    //   - Player/enemy projectile roots are 12/13 with a
    //     _level_collide child on 20 (Proj_Level); none of
    //     12/13/20/22 collides with 31, so bolts and
    //     missiles pass through.
    //   - Every stock LOS raycast mask is a subset of
    //     {0 Default, 9 Player_Level, 14 Level, 17 Door,
    //     26 Lava} (Robot.VisibilityRaycast 67256832,
    //     RUtility.CanSeePoint 67256321, Explosion
    //     DamagePathObstructed 67256320, Projectile
    //     CanSeeTarget) -- 31 is in none of them, so bots
    //     see and shoot through the cage both ways.
    //   - GuideBot runtime wall probes use ~(1<<11)
    //     (GuidebotSteering kApDefaultMask + wall probe),
    //     which includes 31: the GuideBot still sees the
    //     cage. Its level-load autopilot derivation also
    //     uses a Level-only static mask (kApStaticMask
    //     1<<14) for outdoor-edge/mouth clearance; that
    //     derivation no longer sees the cage -- named, not
    //     hidden; runtime probes + physical steering are
    //     the flight-proven path and are untouched.
    //   - Enemy_Level (15) does not collide with 31: bots
    //     can cross the cage. Containment was always a
    //     player rule (D3 forcefields keep the player out
    //     of buildings; turrets are stationary), named.
    //   - Only stock code keying on layer 31 is
    //     MonsterBallGoal's trigger check; no monsterball
    //     goal exists in a D3 SP level, and the cage is a
    //     static mesh, never a trigger entrant.
    //
    // Identity: sidecar cage bounds fingerprint (converter
    // _cage_section: the level's only collision-only chunk).
    // Match must be unique within tolerance; no match or
    // ambiguous = fail open loud, cage stays Level-layered
    // exactly as before. Geometry untouched.
    internal static class CageCollision
    {
        private const string kTag = "[D3Cage]";
        internal const int kCageLayer = 31;
        private const float kBoundsToleranceM = 1.0f;

        // Pure decision (offline-verifier driven): bounds
        // match when centre and size agree within tolerance.
        internal static bool BoundsMatch(Vector3 minA,
            Vector3 maxA, Vector3 minB, Vector3 maxB,
            float tolerance)
        {
            return Math.Abs(minA.x - minB.x) <= tolerance &&
                   Math.Abs(minA.y - minB.y) <= tolerance &&
                   Math.Abs(minA.z - minB.z) <= tolerance &&
                   Math.Abs(maxA.x - maxB.x) <= tolerance &&
                   Math.Abs(maxA.y - maxB.y) <= tolerance &&
                   Math.Abs(maxA.z - maxB.z) <= tolerance;
        }

        internal static void Apply(string when)
        {
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.Cage == null)
                {
                    Debug.Log(kTag + " " + when +
                        ": no sidecar cage record -- cage " +
                        "stays stock-layered (fail open)");
                    return;
                }
                MeshCollider[] colliders =
                    UnityEngine.Object
                        .FindObjectsOfType<MeshCollider>();
                MeshCollider match = null;
                int matches = 0;
                foreach (MeshCollider mc in colliders)
                {
                    if (mc == null)
                        continue;
                    Bounds b = mc.bounds;
                    if (BoundsMatch(b.min, b.max,
                            data.Cage.BoundsMin,
                            data.Cage.BoundsMax,
                            kBoundsToleranceM))
                    {
                        match = mc;
                        matches++;
                    }
                }
                if (matches != 1)
                {
                    Debug.Log(kTag + " " + when + ": cage " +
                        "bounds fingerprint matched " +
                        matches + " MeshCollider(s), " +
                        "expected 1 -- cage stays " +
                        "stock-layered (fail open)");
                    return;
                }
                int was = match.gameObject.layer;
                match.gameObject.layer = kCageLayer;
                Debug.Log(kTag + " " + when + ": cage chunk " +
                    data.Cage.ChunkNum + " collider " +
                    match.gameObject.name + " layer " + was +
                    " -> " + kCageLayer +
                    " (ship-solid, projectile/LOS-" +
                    "transparent) bounds=" + match.bounds);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " " + when +
                    " failed (fail open): " + ex.ToString());
            }
        }

        [HarmonyPatch(typeof(UserLevelLoader),
            "PostLoadCleanup")]
        [HarmonyPriority(
            LevelLifecycle.PrioPostLoadPostfixMatcenGhost)]
        internal static class PostLoadPatch
        {
            private static void Postfix()
            {
                Apply("postload");
            }
        }

        // Re-assert at StartLevel: chunk activation must
        // never silently restore the Level layer.
        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelSkyboxFix)]
        internal static class StartLevelPatch
        {
            private static void Postfix()
            {
                Apply("startlevel");
            }
        }
    }
}
