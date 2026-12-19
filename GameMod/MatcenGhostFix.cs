using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace GameMod
{
    // Matcen ghost fix (Dec 16, 2026 -- Track F matcen redesign audit;
    // report ~/workspace/flight-video/l2-flight-2026-12-16/track-f.md).
    //
    // D3 truth (matcen.cpp / matcen_external.h, MTCN census L1+L2):
    // a D3 matcen is NOT an object. It is an invisible spawner record
    // (create_pnt in a room, prod types/times/caps, control type,
    // creation lightning effect). The visible "square in the doorway"
    // is room-face geometry wearing the procedural MatCen texture --
    // already converted, already shimmer-cycled. Nothing to shoot,
    // nothing blocking the doorway; the only player interaction is
    // 20 HP/s + push within 10 D3 units while producing, and the
    // bots that appear.
    //
    // Ours today: the stock Overload entity_special_matcen device --
    // a visible 2.4x2.4 m ring/box, BoxCollider, Destroyable
    // (converter hp 500), purple lights (disabled by MatcenSkinFix),
    // shield sphere. L1's one matcen is hand-hidden in rock behind
    // its disc (flight-proven Nov 29); L2's 11 emitted matcens sit
    // at their D3 create points, visible, collidable, destructible
    // -- destroying one stops its spawns, which D3 never allows.
    //
    // Chosen universal (Track F audit, vs a proper DLL spawner):
    // keep the stock RobotMatcen as the spawn engine -- every
    // downstream hook keys on it (SpawnRobotFromMatcen postfixes:
    // skin, D3-bot graft, BotWeapons identity, sounds, AI, HP;
    // m_spawned_by_matcen alive counting; ACTIVATE_MATCEN scripts;
    // save/load Serialize) -- and ghost the device itself:
    //   1. m_invulnerable = true + SetInvulnerabilityEffect()
    //      (stock path: Destroyable.m_invulnerable = true,
    //      c_collider.enabled = false; decompile L105245-105266).
    //      The shield it turns on is turned back off below.
    //   2. Every Renderer under the matcen root disabled
    //      (device ring, shield sphere, effects, active light).
    //   3. Every Collider under the root disabled (destroyable
    //      box + shield sphere): nothing blocks the doorway,
    //      nothing can be hit.
    //   4. Every Light disabled (MatcenSkinFix already does this
    //      for sidecar-matched matcens; repeated here so the ghost
    //      does not depend on the matcenskin sidecar existing).
    //   5. ProFlare (m_flare) disabled.
    // The GameObject stays active and RobotMatcen.UpdateStatic /
    // MatcenFrame keep spawning at m_spawn_pos = pos + 2.5*forward,
    // exactly as today. ActivateMatcen() re-activates m_effects and
    // m_active_light GameObjects, but their renderers/lights stay
    // disabled (component state, not GO state) -- and the
    // ActivateMatcen postfix below re-asserts the ghost anyway.
    //
    // Matching: sidecar matcens[] (D3Sidecar) by position, 1.0 m
    // (the sidecar carries the final .sp position, hide included).
    // No sidecar / no match -> untouched stock device (fail-open;
    // stock and community levels never carry our sidecar).
    // Idempotent: re-running on a ghosted matcen changes nothing.
    //
    // Known limits (named, not hidden): stock spawn semantics stay
    // stock -- 50 m player gate, spawn_wait enum floor 3 s vs D3
    // prod times 1.0-3.0 s, 2 prod slots (LowerInnerTowerMatC
    // drops Tubbs/Squidnew), no max_prod / per-type caps, no
    // pre/post production, no D3 creation lightning, no 20 HP/s
    // push. The converter now carries those MTCN fields in the
    // sidecar (Track F) so a later proper spawner -- or targeted
    // patches for caps/timing -- needs no new data plumbing.
    public static class MatcenGhostFix
    {
        public const string kTag = "[MatcenGhost]";
        internal const float kMatchToleranceM = 1.0f;

        // Pure decision (harness-testable): ghost iff a sidecar
        // matcen record sits within tolerance of the device.
        internal static bool ShouldGhost(float nearestRecordDistM)
        {
            return nearestRecordDistM >= 0f &&
                   nearestRecordDistM <= kMatchToleranceM;
        }

        internal static float NearestRecordDist(
            Vector3 pos, List<D3Sidecar.MatcenRecord> records)
        {
            float best = -1f;
            if (records == null)
                return best;
            for (int i = 0; i < records.Count; i++)
            {
                if (records[i] == null)
                    continue;
                float d = Vector3.Distance(pos, records[i].Pos);
                if (best < 0f || d < best)
                    best = d;
            }
            return best;
        }

        // Ghost one matcen. Returns counts for the log line.
        // Fail-open per component group: an exception leaves the
        // matcen as it was found as far as possible and propagates
        // to the caller's per-matcen catch.
        internal static string Ghost(RobotMatcen matcen)
        {
            GameObject root = matcen.gameObject;

            // Hide FIRST (Dec 16 2026 evening): GhostAll runs
            // at PostLoadCleanup, before RobotMatcen.Start
            // wires m_destroyable. The old order called
            // SetInvulnerabilityEffect() first, which turned
            // the shield ON and then NRE'd on the null
            // m_destroyable -- hiding never ran, 0/11 ghosted,
            // glowing indestructible globe in flight. Every
            // step below is null-guarded and independent, so
            // a pre-Start matcen ghosts exactly like a
            // started one.
            int renderers = 0, colliders = 0, lights = 0;
            Renderer[] rs = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rs.Length; i++)
                if (rs[i] != null && rs[i].enabled)
                { rs[i].enabled = false; renderers++; }
            Collider[] cs = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cs.Length; i++)
                if (cs[i] != null && cs[i].enabled)
                { cs[i].enabled = false; colliders++; }
            Light[] ls = root.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < ls.Length; i++)
                if (ls[i] != null && ls[i].enabled)
                { ls[i].enabled = false; lights++; }
            if (matcen.m_shield != null)
                matcen.m_shield.SetActive(false);
            if (matcen.m_active_light != null)
                matcen.m_active_light.SetActive(false);
            if (matcen.m_flare != null)
                matcen.m_flare.enabled = false;

            // Invulnerability last, without
            // SetInvulnerabilityEffect (it switches the
            // shield on and dereferences m_destroyable).
            // The colliders are already disabled above, so
            // nothing can hit it; the flags cover any stock
            // path that re-enables a collider.
            matcen.m_invulnerable = true;
            Destroyable destroyable = matcen.m_destroyable;
            if (destroyable == null)
                destroyable =
                    root.GetComponentInChildren<Destroyable>(true);
            if (destroyable != null)
                destroyable.m_invulnerable = true;

            Vector3 p = matcen.transform.position;
            return "ghosted matcen at (" +
                p.x.ToString("F2", CultureInfo.InvariantCulture) + "," +
                p.y.ToString("F2", CultureInfo.InvariantCulture) + "," +
                p.z.ToString("F2", CultureInfo.InvariantCulture) +
                ") renderers_off=" + renderers +
                " colliders_off=" + colliders +
                " lights_off=" + lights + " invulnerable=true";
        }

        internal static int GhostAll(string when)
        {
            int ghosted = 0;
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.Matcens == null ||
                    data.Matcens.Count == 0)
                {
                    Debug.Log(kTag + " " + when +
                        ": no sidecar matcens -- devices stay stock");
                    return 0;
                }
                RobotMatcen[] matcens =
                    UnityEngine.Object.FindObjectsOfType<RobotMatcen>();
                if (matcens == null)
                    return 0;
                for (int i = 0; i < matcens.Length; i++)
                {
                    try
                    {
                        RobotMatcen m = matcens[i];
                        if (m == null || m.transform == null)
                            continue;
                        float d = NearestRecordDist(
                            m.transform.position, data.Matcens);
                        if (!ShouldGhost(d))
                            continue;
                        Debug.Log(kTag + " " + when + ": " + Ghost(m));
                        ghosted++;
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " matcen " + i +
                            " ghost skipped (fail open): " + ex.ToString());
                    }
                }
                Debug.Log(kTag + " " + when + ": ghosted " + ghosted +
                    " of " + matcens.Length + " matcen(s), sidecar records=" +
                    data.Matcens.Count);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ghost scan failed (fail open): " +
                    ex.ToString());
            }
            return ghosted;
        }

        // Level load: after PostLoadCleanup activates the scene
        // (same phase as MatcenSkinFix's light disable, one step
        // later so skin/light state settles first).
        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        [HarmonyPriority(LevelLifecycle.PrioPostLoadPostfixMatcenGhost)]
        public static class GhostOnLoadPatch
        {
            private static void Postfix(UserLevelLoader __instance)
            {
                if (__instance == null)
                    return;
                GhostAll("postload");
            }
        }

        // Activation re-assert: ActivateMatcen() turns m_effects and
        // m_active_light GameObjects back on. Their renderers/lights
        // are component-disabled and stay off, but re-ghosting is
        // cheap, idempotent, and covers any stock path that
        // re-enables a component (e.g. SetInvulnerabilityEffect
        // toggling c_collider / shield from elsewhere).
        // Start re-ghost (Dec 16 2026 evening): Start wires
        // m_destroyable / shield / effects after the
        // PostLoadCleanup ghost; re-assert idempotently so
        // nothing Start switches on stays visible.
        [HarmonyPatch(typeof(RobotMatcen), "Start")]
        public static class GhostOnStartPatch
        {
            private static void Postfix(RobotMatcen __instance)
            {
                try
                {
                    if (__instance == null ||
                        __instance.transform == null)
                        return;
                    D3Sidecar.SidecarData data = D3Sidecar.Get();
                    if (data == null || data.Matcens == null)
                        return;
                    float d = NearestRecordDist(
                        __instance.transform.position,
                        data.Matcens);
                    if (!ShouldGhost(d))
                        return;
                    Debug.Log(kTag + " start: " +
                        Ghost(__instance));
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " start ghost failed " +
                        "(fail open): " + ex.ToString());
                }
            }
        }

        // Glow-init guard (Dec 18 2026, L5 flight): stock
        // RobotMatcen.InitializeGlowMaterials computes
        // num = FindSegmentContainingWorldPosition(m_spawn_pos)
        // (pos + 2.5*forward) and indexes Segments[num]
        // unchecked. A matcen whose spawn point sits outside
        // every segment (L5 Matcen34 pos itself outside,
        // Matcen5 spawn point outside seg 30) throws
        // IndexOutOfRange inside PostChunkInit EVERY frame:
        // 16,953 exceptions in Jason's Dec 18 16:33 L5 session,
        // aborting UpdateStaticObjects each frame. Universal
        // guard: skip glow init when the spawn segment is -1
        // (ghosted D3 matcens are invisible; glow is moot),
        // log once per matcen, fail open on any probe error.
        // Finalizer belt: swallow only IndexOutOfRange from
        // the stock body so PostChunkInit can complete.
        internal static bool ShouldSkipGlowInit(int spawnSegment)
        {
            return spawnSegment < 0;
        }

        private static readonly HashSet<int> s_glowLogged =
            new HashSet<int>();

        [HarmonyPatch(typeof(RobotMatcen),
            "InitializeGlowMaterials")]
        public static class MatcenGlowGuardPatch
        {
            private static bool Prefix(RobotMatcen __instance)
            {
                try
                {
                    if (__instance == null ||
                        __instance.transform == null)
                        return true;
                    LevelData ld = GameManager.m_level_data;
                    if (ld == null)
                        return true;
                    Vector3 spawn = __instance.transform.position +
                        2.5f * __instance.transform.forward;
                    int seg =
                        ld.FindSegmentContainingWorldPosition(spawn);
                    if (!ShouldSkipGlowInit(seg))
                        return true;
                    int id = __instance.GetInstanceID();
                    if (s_glowLogged.Add(id))
                        Debug.Log(kTag + " glow init skipped: " +
                            "matcen at " +
                            __instance.transform.position +
                            " spawn " + spawn +
                            " outside every segment (stock " +
                            "Segments[-1] exception flood guard)");
                    return false;
                }
                catch (Exception)
                {
                    return true; // fail open: stock behaviour
                }
            }

            private static Exception Finalizer(
                RobotMatcen __instance, Exception __exception)
            {
                if (__exception is IndexOutOfRangeException)
                {
                    try
                    {
                        int id = __instance != null
                            ? __instance.GetInstanceID() : 0;
                        if (s_glowLogged.Add(id))
                            Debug.Log(kTag + " glow init " +
                                "IndexOutOfRange swallowed " +
                                "(spawn outside segments)");
                    }
                    catch (Exception) { }
                    return null;
                }
                return __exception;
            }
        }

        [HarmonyPatch(typeof(RobotMatcen), "ActivateMatcen")]
        public static class GhostOnActivatePatch
        {
            private static void Postfix(RobotMatcen __instance)
            {
                try
                {
                    if (__instance == null || __instance.transform == null)
                        return;
                    D3Sidecar.SidecarData data = D3Sidecar.Get();
                    if (data == null || data.Matcens == null)
                        return;
                    float d = NearestRecordDist(
                        __instance.transform.position, data.Matcens);
                    if (!ShouldGhost(d))
                        return;
                    Debug.Log(kTag + " activate: " + Ghost(__instance));
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " activate ghost failed (fail open): " +
                        ex.ToString());
                }
            }
        }
    }
}
