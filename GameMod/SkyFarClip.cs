// SkyFarClip.cs -- runtime fix for the flat-gray sky (D3 L1/L2).
//
// Measured live (Nov 23 flight, 37 probe ticks): the camera far clip
// plane is 200.0 in every tick, and the sky dome (511.3 m radius,
// centre (556.9, 54.4, 518.4)) + Sun sit 468-540 m from the camera --
// beyond the far plane, so the whole sky is clipped and the level
// renders flat gray. RenderSettings.fog is False in every tick, so
// fog is exonerated; the far plane is the measured blocker.
//
// This patch (Harmony postfix on GameplayManager.StartLevel, in the
// style of SkyProbe.cs) sets Camera.main.farClipPlane to 800.0 at
// level load. 800 covers the worst case: the farthest in-level
// camera is ~174 m from the dome centre, so the far side of the dome
// is ~174 + 511.3 = ~685 m away, and the satellites were measured
// 465-629 m out. A small ticker re-asserts the value every 5 s if
// anything ever pulls it back below 800 (the probe showed it stable,
// so the ticker should stay silent; it only logs when it acts).
//
// Fog Mode Off: the .sp material stream has no per-material shader
// override, so a fog-immune sky shader is not expressible from the
// level data -- the sky materials are instead made unlit by
// full-strength emission (converter/editor side). As a runtime guard,
// when a D3 sky is present in the level (sm_* renderers with
// huge bounds; B7 bounds-only detection) this patch also forces
// RenderSettings.fog off at level load if it is on (it is off in
// every measured tick, so this is a no-op in practice). D3 room fog
// (orange/pink fire-room fog) is a separate effect, not
// RenderSettings.fog, and is unaffected.
//
// Fail-open throughout: any failure is logged and the level loads
// unchanged. No gameplay behaviour is changed -- a wider far plane
// only ever shows more, never less.
//
// Nov 25 -- the sky circle is UnityStandardAssets.ImageEffects.GlobalFog,
// an image effect permanently enabled on the Main Camera (serialized
// m_Enabled=1 in the player ship prefab; lives in
// Assembly-CSharp-firstpass.dll, NOT Assembly-CSharp.dll -- 0 references
// in the Assembly-CSharp decompile, which is why it was missed). It
// ignores RenderSettings.fog (off) and blits Hidden/GlobalFog Pass 1
// every frame. That shader has a hardcoded fogFactor < 0.05 cutoff that
// snaps to zero fog at 346.2 m planar view-space depth (density 0.0050):
// the 511 m dome is clear straight ahead and gray-fogged off-axis -- the
// view-centred circle. Terrain (20-60 m) never reaches the cliff, and
// the post-processing toggle never touches GlobalFog (PP on/off changed
// nothing). The big-model simulation fed the real L1 dome mesh through
// the disassembled shader and reproduced the flight video
// shape-for-shape. Fix (Option B, this file): disable the GlobalFog
// Behaviour on the Main Camera when a D3 sky is present (string lookup,
// no new assembly reference). D3 room fog (orange/pink fog-carrier
// entities in the level) is a separate mechanism and is unaffected.

//
// Dec 11 2026 (universal B7): the hand texture list is GONE.
// Detection is bounds-only (sm_* renderer, bounds magnitude
// > 400 m): the converter dome radius is enclosing+25 m at
// minimum (d3_terrain.py), so a real D3 sky dome always trips
// it, and a dome small enough to miss it (< ~230 m radius) sits
// inside the 800 m far floor and the 346 m GlobalFog cliff
// anyway. The far clip is no longer a fixed 800: it is
// max(800, camera-to-bounds-centre + bounds extents + 25 m)
// measured from the actual sky bounds every ticker scan, so a
// larger level's dome (radius formula can exceed 800 m of
// camera distance) un-clips itself instead of silently
// clipping at the L1/L2-tuned constant. 800 stays as the floor
// (flight-proven on L1: worst case ~685 m); the extents-diagonal
// derivation overestimates the dome radius, so on L1 itself the
// derived value lands above 800 -- the far plane only ever gets
// wider, visible behaviour unchanged. Semantics deliberately NOT changed here:
// EnsureFarClip and the ticker GlobalFog disable still run on
// every level (universal, flight-proven Dec 11); only the
// level-load fog-off guard is sky-gated, as before. SkyboxFix.cs
// still carries the old texture list but is a parked magenta
// diagnostic (sphere not built) -- named, not touched.

using HarmonyLib;
using Overload;
using System;
using UnityEngine;

namespace GameMod
{
    public static class SkyFarClipPatch
    {
        private const string kTag = "[SKY FIX]";
        // Flight-proven floor (L1 worst case ~685 m). The actual
        // far clip is derived from measured sky bounds and can
        // only ever raise above this floor (B7, Dec 11 2026).
        private const float kFarClipFloor = 800.0f;
        private const float kBigBoundsMagnitude = 400.0f;
        private const float kFarMargin = 25.0f;

        private static GameObject s_tickerGo = null;

        // True once the GlobalFog check has run with a live camera (so
        // the ticker does not re-scan every 5 s). False while Camera.main
        // is still null, so a later tick retries. Reset to false on
        // every level load (OnLevelLoaded): a reload builds a FRESH
        // Main Camera whose GlobalFog comes back enabled from the ship
        // prefab, so the disable must re-run per load (Nov 28 reload
        // bug -- the circle returned on 2nd/3rd loads because the guard
        // stayed set from load 1).
        private static bool s_globalFogHandled = false;

        // Disable the Main Camera GlobalFog image effect when a D3 sky is
        // present (Option B). String lookup on purpose: no compile-time
        // dependency on Assembly-CSharp-firstpass.dll (GlobalFog lives
        // there, not in Assembly-CSharp.dll). Only flips the camera
        // Behaviour's enabled flag -- RenderSettings, materials and level
        // objects are untouched, so D3 room fog (in-level fog-carrier
        // entities) is unaffected. Fail-open: any failure is logged.
        internal static void DisableGlobalFogIfSky()
        {
            // Dec 20 2026 (L3 cataract): do NOT once-guard.
            // On a large level the sky chunk may not be
            // loaded at StartLevel, so skyPresent was false
            // at load, the handled flag stayed set from the
            // previous level, and GlobalFog was never
            // disabled in L3 -- the inverted-cataract
            // circle. Re-asserting is cheap (one
            // GetComponent) and idempotent: disable
            // whenever it is found enabled. The ticker
            // calls this every 5 s, so a late sky/camera
            // is covered within one tick, every level,
            // no level literal.
            if (s_globalFogHandled)
            {
                try
                {
                    Camera c0 = Camera.main;
                    Behaviour g0 = c0 == null ? null
                        : c0.GetComponent("GlobalFog")
                            as Behaviour;
                    if (g0 == null || !g0.enabled)
                        return;
                    // Re-enabled (fresh camera / late load):
                    // fall through and disable again.
                    s_globalFogHandled = false;
                }
                catch (Exception) { return; }
            }
            try
            {
                Camera cam = null;
                try { cam = Camera.main; }
                catch (Exception) { return; }
                if (cam == null)
                    return;
                Behaviour gf = null;
                try { gf = cam.GetComponent("GlobalFog") as Behaviour; }
                catch (Exception) { }
                Debug.Log(kTag + " GlobalFog found=" + (gf != null) + " enabled=" + (gf != null && gf.enabled));
                if (gf != null && gf.enabled)
                {
                    gf.enabled = false;
                    Debug.Log(kTag + " disabled Main Camera GlobalFog (D3 sky present)");
                }
                s_globalFogHandled = true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " GlobalFog disable failed (fail open): " + ex.ToString());
                s_globalFogHandled = true;
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelSkyFarClip)]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try
                {
                    SkyFarClipPatch.OnLevelLoaded();
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " level-load fix failed (fail open): " + ex.ToString());
                }
            }
        }

        // Pure far-clip derivation (harness-tested mirror):
        // the far plane must reach the far side of the sky
        // bounds from the camera, plus margin, and never drop
        // below the flight-proven floor.
        internal static float RequiredFarClip(float cameraToCentre,
                                              float extentsMagnitude)
        {
            float need = cameraToCentre + extentsMagnitude + kFarMargin;
            return need > kFarClipFloor ? need : kFarClipFloor;
        }

        // Bounds-only sky scan (B7): a live-scene MeshRenderer
        // named sm_* whose bounds are huge is a D3 sky object
        // (dome/discs/stars share the dome sector). No texture
        // names, no level names. Returns true when sky bounds
        // were found; requiredFar is the derived far clip
        // (floor when no sky / no camera yet -- the ticker
        // re-scans every 5 s, so a null camera at load only
        // delays the derivation, never loses it).
        // Track D (Dec 16 2026): cache the sky bounds found at
        // level load. The 5 s ticker used to re-run
        // Resources.FindObjectsOfTypeAll<MeshRenderer>() over
        // the whole 63k-object level just to recompute camera
        // distance to the same dome. Ticker now measures
        // distance to cached bounds; a full scan runs only
        // when the cache is empty (sky in a late chunk).
        private static readonly System.Collections.Generic.List<Bounds>
            s_skyBounds = new System.Collections.Generic.List<Bounds>();

        internal static void ClearSkyBoundsCache()
        {
            s_skyBounds.Clear();
        }

        private static bool ScanSkyBounds(Camera cam, out float requiredFar)
        {
            requiredFar = kFarClipFloor;
            if (s_skyBounds.Count > 0)
            {
                foreach (Bounds b in s_skyBounds)
                {
                    float dist = (cam != null)
                        ? Vector3.Distance(cam.transform.position, b.center)
                        : b.size.magnitude;
                    float need = RequiredFarClip(dist, b.extents.magnitude);
                    if (need > requiredFar)
                        requiredFar = need;
                }
                return true;
            }
            MeshRenderer[] all = null;
            try { all = Resources.FindObjectsOfTypeAll<MeshRenderer>(); }
            catch (Exception ex)
            {
                Debug.Log(kTag + " renderer scan failed: " + ex.ToString());
                return false;
            }
            if (all == null)
                return false;
            bool found = false;
            foreach (MeshRenderer mr in all)
            {
                if (mr == null)
                    continue;
                try
                {
                    GameObject go = mr.gameObject;
                    if (go == null || !go.scene.IsValid())
                        continue;
                    if (!go.name.StartsWith("sm_"))
                        continue;
                    Bounds b = mr.bounds;
                    if (b.size.magnitude <= kBigBoundsMagnitude)
                        continue;
                    found = true;
                    s_skyBounds.Add(b);
                    float dist = (cam != null)
                        ? Vector3.Distance(cam.transform.position, b.center)
                        : b.size.magnitude;
                    float need = RequiredFarClip(dist, b.extents.magnitude);
                    if (need > requiredFar)
                        requiredFar = need;
                }
                catch (Exception) { }
            }
            return found;
        }

        // Set farClip to the derived requirement (>= floor).
        // Returns true when sky bounds are present (the
        // level-load fog guard keys off this). Logs only when
        // it actually changes the far plane.
        internal static bool EnsureFarClip()
        {
            Camera cam = null;
            try { cam = Camera.main; }
            catch (Exception) { }
            float requiredFar;
            bool skyPresent = ScanSkyBounds(cam, out requiredFar);
            if (cam == null)
                return skyPresent;
            if (cam.farClipPlane >= requiredFar)
                return skyPresent;
            float old = cam.farClipPlane;
            try
            {
                cam.farClipPlane = requiredFar;
                Debug.Log(kTag + " farClipPlane " + old.ToString("F1") + " -> " + requiredFar.ToString("F1") + " (sky dome/satellites un-clipped)");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " farClip set failed: " + ex.ToString());
            }
            return skyPresent;
        }

        private static void OnLevelLoaded()
        {
            ClearSkyBoundsCache();
            bool skyPresentAtLoad = EnsureFarClip();
            // Fog Mode Off (runtime guard): only when a D3 sky is
            // present, and only if fog is actually on. Measured off
            // in every L1 tick, so this is a no-op in practice.
            try
            {
                bool skyPresent = skyPresentAtLoad;
                // Always reset per load (Dec 20 L3): a
                // missed sky scan at load must not inherit
                // the previous level's handled state.
                s_globalFogHandled = false;
                if (skyPresent && RenderSettings.fog)
                {
                    RenderSettings.fog = false;
                    Debug.Log(kTag + " RenderSettings.fog was ON with a D3 sky present -> set OFF (Fog Mode Off for the sky; D3 room fog is a separate effect and is unaffected)");
                }
                if (true)
                {
                    // Nov 28 reload bug: each level load builds a FRESH
                    // Main Camera whose GlobalFog comes back enabled
                    // from the ship prefab (serialized m_Enabled=1),
                    // but the once-guard stayed set from load 1, so the
                    // disable never re-ran and the sky circle returned
                    // on reload (flight log: load 1 disables it, loads
                    // 2-3 have no GlobalFog lines at all). Reset the
                    // guard every load so the disable runs against the
                    // fresh camera. Safe: the disable only flips the
                    // flag when gf.enabled is true, and it still no-ops
                    // within a load once it has run.
                    s_globalFogHandled = false;
                    DisableGlobalFogIfSky();
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " fog guard failed (fail open): " + ex.ToString());
            }
            EnsureTicker();
        }

        private static void EnsureTicker()
        {
            if (s_tickerGo != null)
                return;
            try
            {
                s_tickerGo = new GameObject("SkyFarClipTicker");
                s_tickerGo.AddComponent<SkyFarClipTicker>();
                UnityEngine.Object.DontDestroyOnLoad(s_tickerGo);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ticker create failed: " + ex.ToString());
            }
        }
    }

    // Re-asserts farClip every 5 s while a level is loaded. The probe
    // showed farClip stable, so this should stay silent; it only logs
    // when it actually changes something. (RenderSettings fog is a
    // level-load guard only -- it is not re-asserted here, since nothing
    // in the game changes it per-frame and re-asserting it could fight a
    // level that wants fog. The GlobalFog disable IS re-asserted here
    // until it has run once with a live camera, to cover a null
    // Camera.main at level load; after that it is a no-op.)
    public class SkyFarClipTicker : MonoBehaviour
    {
        private const float kTickInterval = 5.0f;
        private float m_nextCheck = 0f;

        void Update()
        {
            try
            {
                // F7 GlobalFog debug toggle REMOVED Dec 11, 2026: it
                // re-enabled GlobalFog mid-flight (Jason's F5/F6/F7/F8
                // sequence), bringing back the sky circle after the
                // level-load fix had disabled it. Debug-build territory;
                // the load-time disable below is the only fog path now.
                if (GameManager.m_player_ship == null)
                    return;
                if (Time.time < m_nextCheck)
                    return;
                m_nextCheck = Time.time + kTickInterval;
                SkyFarClipPatch.EnsureFarClip();
                SkyFarClipPatch.DisableGlobalFogIfSky();
            }
            catch (Exception ex)
            {
                Debug.Log("[SKY FIX] tick failed: " + ex.ToString());
            }
        }
    }
}
