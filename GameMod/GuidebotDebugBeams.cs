using HarmonyLib;
using Overload;
using System;
using UnityEngine;

namespace GameMod
{
    // GuideBot steering debug beams (room-13 chain fix, Dec 5):
    // visible in-world drawing of where the outside-waypoint rule
    // is steering the bot, so a flight can be read visually instead
    // of from the log. Follows the Robot Anarchy DebuggingRobot /
    // RayBeam pattern (mod review 2026-12-05 §3, decompiled from
    // robot-anarchy/GameMod.dll): one shared LineRenderer material
    // (Sprites/Default, alpha blend, no cull, no Z-write), beams
    // parented under one root GameObject, destination beams cleared
    // as a set when the chain ends or the flag goes off.
    //
    // Drawn while the B-node chain is active and the flag is on:
    //   - destination beam (green, 0.06 m): bot -> current aim
    //     (the lifted waypoint it is steering to this tick);
    //   - route beam (magenta, 0.035 m): the current aim -> the
    //     remaining route waypoints, so the whole planned path is
    //     visible (colours/thicknesses are the Robot Anarchy ones).
    // Segment numbers come from the existing Debugging.cs
    // DrawSegmentNums, gated by Debugging.Enabled (console command
    // `toggle_debugging`) -- unchanged by this job.
    //
    // Gate: GuidebotDebugBeams.Enabled, default OFF -- no clutter
    // and no cost when off (Update returns before touching any
    // Unity object; the per-tick call from GuidebotSteering is a
    // single bool check). Toggle with the `guidebot_beams` console
    // command (Console.cs) or the F6 key (unbound in Overload;
    // F7/F8/F9 are taken by SkyFarClip/LiveLightProbe). Turning it
    // off destroys the beams immediately; the chain clearing
    // (re-entry handoff, level change) clears them too.
    internal static class GuidebotDebugBeams
    {
        public static bool Enabled = false;

        // Robot Anarchy colours/thicknesses (decompiled
        // DebuggingRobot/RayBeam): green destination 0.06 m, magenta
        // segment 0.035 m, both 0.5 alpha.
        private static readonly Color kDestColor = new Color(0f, 1f, 0f, 0.5f);
        private const float kDestThickness = 0.06f;
        private static readonly Color kRouteColor = new Color(1f, 0f, 1f, 0.5f);
        private const float kRouteThickness = 0.035f;

        private static Material s_beamMaterial;
        private static GameObject s_beamRoot;
        private static LineRenderer s_destBeam;
        private static LineRenderer s_routeBeam;
        private static GameObject s_tickerGo;

        public static void Toggle()
        {
            Enabled = !Enabled;
            if (!Enabled)
                Clear();
            Debug.Log("[GuidebotBeams] guidebot debug beams " +
                (Enabled ? "ON (F6 or guidebot_beams to turn off)" : "OFF"));
            try
            {
                uConsole.Log("GuideBot debug beams " + (Enabled ? "on." : "off."));
            }
            catch (Exception) { }
        }

        // Per-tick refresh from GuidebotSteering, while the chain is
        // active. When the flag is off this only clears (a no-op
        // once nothing exists) and returns. Beam objects are created
        // once and repositioned in place -- no per-tick
        // create/destroy churn (unlike DebuggingRobot, which rebuilds
        // its destination beams every update).
        internal static void Update(Vector3 botPos, Vector3 dest, Vector3[] route, int routeIndex)
        {
            try
            {
                if (!Enabled)
                {
                    Clear();
                    return;
                }
                EnsureBeams();
                if (s_destBeam != null)
                {
                    s_destBeam.enabled = true;
                    s_destBeam.positionCount = 2;
                    s_destBeam.SetPosition(0, botPos);
                    s_destBeam.SetPosition(1, dest);
                }
                if (s_routeBeam != null)
                {
                    int remaining = (route == null) ? 0 : route.Length - (routeIndex + 1);
                    if (remaining <= 0)
                    {
                        s_routeBeam.enabled = false;
                    }
                    else
                    {
                        s_routeBeam.enabled = true;
                        s_routeBeam.positionCount = remaining + 1;
                        s_routeBeam.SetPosition(0, dest);
                        for (int i = 0; i < remaining; i++)
                            s_routeBeam.SetPosition(i + 1, route[routeIndex + 1 + i]);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotBeams] update failed: " + ex.ToString());
            }
        }

        // Destroy the beam objects (root + children). Safe to call
        // when nothing exists, when the flag is off, and from the
        // chain-clear path.
        internal static void Clear()
        {
            try
            {
                if (s_beamRoot != null)
                {
                    UnityEngine.Object.Destroy(s_beamRoot);
                    s_beamRoot = null;
                }
            }
            catch (Exception) { }
            s_destBeam = null;
            s_routeBeam = null;
        }

        private static void EnsureBeams()
        {
            if (s_beamRoot != null && s_destBeam != null && s_routeBeam != null)
                return;
            Clear();
            EnsureMaterial();
            s_beamRoot = new GameObject("Guidebot Debug Beams");
            s_destBeam = MakeBeam("Guidebot Destination Beam", kDestColor, kDestThickness);
            s_destBeam.transform.parent = s_beamRoot.transform;
            s_routeBeam = MakeBeam("Guidebot Route Beam", kRouteColor, kRouteThickness);
            s_routeBeam.transform.parent = s_beamRoot.transform;
        }

        // One beam: a 2-point world-space LineRenderer with the
        // shared material (the RayBeam.Draw shape, without the
        // per-update GameObject churn -- the positions are set in
        // place by Update).
        private static LineRenderer MakeBeam(string name, Color color, float thickness)
        {
            GameObject go = new GameObject(name);
            LineRenderer lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = 2;
            lr.startColor = color;
            lr.endColor = color;
            lr.startWidth = thickness;
            lr.endWidth = thickness;
            ((Renderer)lr).material = s_beamMaterial;
            return lr;
        }

        // Shared beam material (the RayBeam.EnsureMaterial shape):
        // Sprites/Default, falling back to Hidden/Internal-Colored,
        // src-alpha blend, no culling, no depth write.
        private static void EnsureMaterial()
        {
            if (s_beamMaterial != null)
                return;
            Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Hidden/Internal-Colored");
            s_beamMaterial = new Material(shader);
            s_beamMaterial.name = "GuidebotBeamMaterial";
            s_beamMaterial.SetInt("_SrcBlend", 5);
            s_beamMaterial.SetInt("_DstBlend", 10);
            s_beamMaterial.SetInt("_Cull", 0);
            s_beamMaterial.SetInt("_ZWrite", 0);
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelGuidebotBeams)]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try
                {
                    EnsureTicker();
                }
                catch (Exception ex)
                {
                    Debug.Log("[GuidebotBeams] level-load hook failed (fail open): " + ex.ToString());
                }
            }
        }

        private static void EnsureTicker()
        {
            if (s_tickerGo != null)
                return;
            s_tickerGo = new GameObject("GuidebotDebugBeamsTicker");
            s_tickerGo.AddComponent<GuidebotDebugBeamsTicker>();
            UnityEngine.Object.DontDestroyOnLoad(s_tickerGo);
            Debug.Log("[GuidebotBeams] loaded -- F6 toggles the GuideBot steering debug beams (or console: guidebot_beams)");
        }

        // Polls F6 (toggle the beams) every frame while a level is
        // loaded. Created on level load by the StartLevel postfix;
        // DontDestroyOnLoad so it survives reloads. Diagnostic only
        // -- no gameplay behaviour is changed. (Same ticker shape as
        // LiveLightProbe / SkyFarClip; F6 is unbound in Overload.)
        public class GuidebotDebugBeamsTicker : MonoBehaviour
        {
            void Update()
            {
                try
                {
                    if (Input.GetKeyDown(KeyCode.F6))
                        Toggle();
                }
                catch (Exception ex)
                {
                    Debug.Log("[GuidebotBeams] ticker failed: " + ex.ToString());
                }
            }
        }
    }
}
