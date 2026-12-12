using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // SkyLightGate.cs -- FIX-02 Phase 1 (Dec 3, 2026): gate the converter's
    // outdoor sky-rig lights to outdoor segments so they stop shining
    // indoors. This is the Phase 1 interim from the lighting-replication
    // job (job 2, FIX-02): tag the 7 sky-rig lights by their known name
    // and toggle `enabled` in OLMod. NOT the full TSKY sun (no new
    // directional light, no sun direction -- that is a design choice,
    // not proven replication).
    //
    // DISABLED Dec 4, 2026 (bake-lights job): the 4 Hz toggle caused the
    // outdoor lights to pop in/out -- 29 transitions in the Dec 4 flight
    // log, e.g. ON seg=-1 -> OFF seg=264 -> ON seg=-1 within ~1 m
    // outside the building -- and the rig is the sole outdoor light, so
    // gating it can never be invisible. The rig now stays enabled exactly
    // as in every pre-Dec-4 build (live DLL ab75a29f had no gate at all).
    // Do NOT re-enable this gate without a fade and Jason's go; the
    // matcher, pure functions and ticker below are kept intact so a
    // future fade-based gate can reuse them. The arming Postfix below is
    // a log-only no-op; nothing else in this file is changed.
    //
    // Identification (proven against live .sp 1c47b247, 169 lights):
    //   exactly 7 GOs named "entity_light_no_shadow", range 150.0,
    //   LightShadows.None, color (1.00, 0.96, 0.90), intensity 1.2 (x6
    //   grid lights at y=80) + 0.5 (x1 bounce fill). No other light in
    //   the live .sp shares the name, and no other light has range 150.
    //   The matcher requires name + range + shadows + color, so a
    //   future Decal light can never be caught by accident. Intensity
    //   is deliberately NOT matched: 1.2 is shared by 8 other live
    //   lights, so it adds no discrimination (it is logged per light
    //   for audit instead).
    //   The 2 fire-room lights (room 45, entity_light_point, orange
    //   range 15 / int 2.0 and red range 25 / int 3.5) are UNRESOLVED
    //   (D3 data or converter artifact) and are NOT touched by this
    //   job: their name and range both miss the matcher, and the
    //   level-load log counts them as skipped.
    //
    // Gate: at level load the 7 lights are collected; a ticker then
    // checks the player ship's segment (LevelData.FindSegment-
    // ContainingWorldPosition, the same call SkyProbeTicker uses) every
    // 0.25 s. The rig is enabled iff the player is in an outdoor
    // segment -- an outdoor terrain cube, 16 x 8 x 16 m AABB, the same
    // test as GuidebotSteering.IsTerrainCube / SkyProbePatch.
    // IsTerrainCube (there is no RF_EXTERNAL flag at runtime in
    // Overload: Assembly-CSharp.dll contains zero "EXTERNAL"
    // occurrences, so the terrain-cube AABB test is the only runtime
    // outdoor-segment test). seg < 0 (outside all segments, or the
    // lookup failed) and "no player ship yet" both fail OPEN with the
    // rig ON, so the level can never start dark and a lookup failure
    // can never black out the outdoors.
    //
    // Why a toggle and not a cullingMask: a cullingMask can only split
    // on GameObject layers, and on disk (live .sp 1c47b247) ALL 668
    // sm_ mesh GOs -- indoor and outdoor alike -- sit on layer 14.
    // There is no existing outdoor/indoor layer split to mask on, and
    // re-layering meshes at load would touch render/cull paths with no
    // flight to de-risk it. The toggle is the Phase 1 interim the job
    // itself prescribes, and it is fail-open throughout: any exception
    // logs and leaves the rig exactly as found (enabled).
    //
    // Logging: one LEVEL-LOAD line (scanned / skyRig / fireRoomSkipped
    // / other) + one line per found rig light, one first-tick line,
    // and one line per ON/OFF transition only -- never per-frame spam.
    // No other light is ever enabled/disabled by this file.
    public static class SkyLightGate
    {
        private const string kTag = "[SkyGate]";

        internal const string kSkyRigLightName = "entity_light_no_shadow";
        internal const float kSkyRigRange = 150.0f;
        internal static readonly Color kSkyRigColor = new Color(1.0f, 0.96f, 0.90f);
        internal const string kFireRoomLightName = "entity_light_point";
        internal const float kTickInterval = 0.25f;

        private static List<Light> s_skyLights = new List<Light>();
        private static GameObject s_tickerGo = null;
        private static bool s_lightsOn = true; // fail-open: the rig starts enabled
        private static bool s_firstTickLogged = false;

        internal static string FmtVec(Vector3 v)
        {
            return "(" + v.x.ToString("F1") + "," + v.y.ToString("F1") + "," + v.z.ToString("F1") + ")";
        }

        internal static string FmtColor(Color c)
        {
            return "(" + c.r.ToString("F2") + "," + c.g.ToString("F2") + "," + c.b.ToString("F2") + "," + c.a.ToString("F2") + ")";
        }

        // Pure matcher: name + range + shadows + color. Intensity is
        // passed in for the harness truth table but is not matched (see
        // header: 1.2 is shared by 8 other live lights).
        internal static bool IsSkyRigLight(string name, float range, float intensity, LightShadows shadows, Color color)
        {
            if (name != kSkyRigLightName)
                return false;
            if (Math.Abs(range - kSkyRigRange) > 0.01f)
                return false;
            if (shadows != LightShadows.None)
                return false;
            if (Math.Abs(color.r - kSkyRigColor.r) > 0.02f)
                return false;
            if (Math.Abs(color.g - kSkyRigColor.g) > 0.02f)
                return false;
            if (Math.Abs(color.b - kSkyRigColor.b) > 0.02f)
                return false;
            return true;
        }

        // Pure terrain-cube test on a segment's AABB size: 16 x 8 x 16 m
        // (same bounds as GuidebotSteering.IsTerrainCube and
        // SkyProbePatch.IsTerrainCube). Kept separate from
        // IsOutdoorSegment so the harness can execute it without a
        // running game.
        internal static bool IsTerrainCubeSize(Vector3 size)
        {
            return size.x >= 15f && size.x <= 17f &&
                   size.y >= 7f && size.y <= 9f &&
                   size.z >= 15f && size.z <= 17f;
        }

        // Runtime outdoor test for one segment index. False on any bad
        // input (null level data, out-of-range segment, exception).
        internal static bool IsOutdoorSegment(int seg)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return false;
                if (seg < 0 || seg >= ld.Segments.Length)
                    return false;
                Vector3 size = ld.Segments[seg].MaxCornerPos - ld.Segments[seg].MinCornerPos;
                return IsTerrainCubeSize(size);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Pure gate decision. seg < 0 (outside all segments / lookup
        // failed) fails OPEN with the rig ON -- the outdoors must never
        // go dark because a lookup missed.
        internal static bool ShouldEnableSkyLights(int seg, bool isOutdoorSegment)
        {
            if (seg < 0)
                return true;
            return isOutdoorSegment;
        }

        internal static void OnLevelLoaded()
        {
            s_skyLights.Clear();
            s_firstTickLogged = false;
            int scanned = 0;
            int fireSkipped = 0;
            int other = 0;
            try
            {
                Light[] all = Resources.FindObjectsOfTypeAll<Light>();
                if (all != null)
                {
                    foreach (Light l in all)
                    {
                        if (l == null || l.gameObject == null)
                            continue;
                        // Skip prefab assets: only lights in a live scene.
                        if (!l.gameObject.scene.IsValid())
                            continue;
                        scanned++;
                        if (IsSkyRigLight(l.gameObject.name, l.range, l.intensity, l.shadows, l.color))
                        {
                            s_skyLights.Add(l);
                            Debug.Log(kTag + " FOUND sky-rig " + l.gameObject.name
                                + " pos=" + FmtVec(l.transform.position)
                                + " range=" + l.range.ToString("F1")
                                + " int=" + l.intensity.ToString("F2")
                                + " color=" + FmtColor(l.color)
                                + " shadows=" + l.shadows.ToString());
                        }
                        else if (l.gameObject.name == kFireRoomLightName)
                        {
                            // Fire-room lights (room 45): counted, never touched.
                            fireSkipped++;
                        }
                        else
                        {
                            other++;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " scan failed (fail open): " + ex.ToString());
            }
            Debug.Log(kTag + " LEVEL-LOAD scanned=" + scanned
                + " skyRig=" + s_skyLights.Count
                + " fireRoomSkipped=" + fireSkipped
                + " other=" + other
                + " (rig starts ON; ticker gates per player segment)");
            // Fail-open: leave the rig enabled until the ticker sees an
            // indoor player segment. Nothing is disabled here.
            EnsureTicker();
        }

        internal static void Tick()
        {
            if (s_skyLights.Count == 0)
                return;
            PlayerShip ship = null;
            try { ship = GameManager.m_player_ship; }
            catch (Exception) { }
            if (ship == null)
                return; // no player yet: fail-open, leave the rig as-is
            Vector3 pos = ship.transform.position;
            int seg = -1;
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld != null)
                    seg = ld.FindSegmentContainingWorldPosition(pos, -1, true);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " segment lookup failed (fail open ON): " + ex.ToString());
                seg = -1;
            }
            bool outdoor = (seg >= 0) && IsOutdoorSegment(seg);
            bool want = ShouldEnableSkyLights(seg, outdoor);
            if (!s_firstTickLogged)
            {
                s_firstTickLogged = true;
                Debug.Log(kTag + " FIRST-TICK seg=" + seg
                    + " outdoorSeg=" + outdoor
                    + " pos=" + FmtVec(pos)
                    + " lights=" + (want ? "ON" : "OFF"));
            }
            if (want != s_lightsOn)
            {
                foreach (Light l in s_skyLights)
                {
                    if (l == null)
                        continue;
                    try { l.enabled = want; }
                    catch (Exception) { }
                }
                s_lightsOn = want;
                Debug.Log(kTag + " " + (want ? "ON (outdoor)" : "OFF (indoors)")
                    + " seg=" + seg
                    + " outdoorSeg=" + outdoor
                    + " pos=" + FmtVec(pos)
                    + " lights=" + s_skyLights.Count);
            }
        }

        private static void EnsureTicker()
        {
            if (s_tickerGo != null)
                return;
            try
            {
                s_tickerGo = new GameObject("SkyGateTicker");
                s_tickerGo.AddComponent<SkyGateTicker>();
                UnityEngine.Object.DontDestroyOnLoad(s_tickerGo);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ticker create failed: " + ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelSkyLightGate)]
    public class GameplayManager_StartLevel_SkyLightGate
    {
        // BAKE-LIGHTS Dec 4, 2026: gate DISABLED (see header). The rig is
        // left exactly as loaded (enabled); no scan runs, no ticker is
        // created, no light is ever toggled. Log once per level load so a
        // flight log proves the disabled state.
        static void Postfix()
        {
            try { Debug.Log("[SkyGate] DISABLED (bake-lights Dec 4): rig left ON, ticker not started"); }
            catch (Exception ex)
            {
                Debug.Log("[SkyGate] disabled-log failed: " + ex.ToString());
            }
        }
    }

    // Ticks the gate at 4 Hz while a level is loaded. The first tick
    // logs once (proves the gate is live); later ticks log only on an
    // ON/OFF transition.
    public class SkyGateTicker : MonoBehaviour
    {
        private float m_nextTick = 0f;

        void Update()
        {
            try
            {
                if (Time.time < m_nextTick)
                    return;
                m_nextTick = Time.time + SkyLightGate.kTickInterval;
                SkyLightGate.Tick();
            }
            catch (Exception ex)
            {
                Debug.Log("[SkyGate] tick failed: " + ex.ToString());
            }
        }
    }
}
