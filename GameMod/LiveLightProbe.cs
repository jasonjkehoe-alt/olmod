// LiveLightProbe.cs -- live light audit probe for the exit bloom (Dec 5).
//
// Jason's ask: the purple has had multiple sources and static analysis
// keeps giving candidates instead of a measurement. This probe settles
// it by measurement, in the game: press F9 at the exit tube and the
// audit block in output_log.txt says exactly which lights (and
// emissive materials / fog) are throwing purple at the player's
// position. F8 teleports the player to the exit tube centre for the
// measurement flight (diagnostic only).
//
// Additive patch only: one new file, one Harmony postfix on
// GameplayManager.StartLevel (same pattern as SkyProbe.cs /
// SkyFarClip.cs), plus a ticker MonoBehaviour polling F9/F8. No
// existing patch is modified, no gameplay behaviour is changed -- the
// probe only reads state and logs. Fail-open throughout.

using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    public static class LiveLightProbePatch
    {
        private const string kTag = "[LIVE LIGHT AUDIT]";
        private const float kEmissiveScanRadius = 40.0f;
        private const int kMaxLights = 25;
        private const int kMaxEmissive = 30;

        // Exit tube centre (from the static exit-bloom investigation:
        // the six-light chain runs x 660.7-702.3 on z ~451.2).
        private static readonly Vector3 kExitTubeCentre = new Vector3(690.0f, 62.0f, 451.0f);

        private static GameObject s_tickerGo = null;

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try
                {
                    LiveLightProbePatch.OnLevelLoaded();
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " level-load hook failed (fail open): " + ex.ToString());
                }
            }
        }

        internal static string FmtVec(Vector3 v)
        {
            return "(" + v.x.ToString("F1") + "," + v.y.ToString("F1") + "," + v.z.ToString("F1") + ")";
        }

        internal static string FmtColor(Color c)
        {
            return "(" + c.r.ToString("F2") + "," + c.g.ToString("F2") + "," + c.b.ToString("F2") + "," + c.a.ToString("F2") + ")";
        }

        private static void OnLevelLoaded()
        {
            Debug.Log(kTag + " probe loaded -- F9 dumps the live light audit, F8 teleports to the exit tube centre " + FmtVec(kExitTubeCentre));
            EnsureTicker();
        }

        private static void EnsureTicker()
        {
            if (s_tickerGo != null)
                return;
            try
            {
                s_tickerGo = new GameObject("LiveLightProbeTicker");
                s_tickerGo.AddComponent<LiveLightProbeTicker>();
                UnityEngine.Object.DontDestroyOnLoad(s_tickerGo);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ticker create failed: " + ex.ToString());
            }
        }

        // True when the segment is an outdoor-terrain cube: a 16 x 8 x
        // 16 m axis-aligned box. Same AABB test as SkyProbe.cs (copied
        // here so this probe does not depend on the SkyProbe).
        internal static bool IsTerrainCube(int seg)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return false;
                if (seg < 0 || seg >= ld.Segments.Length)
                    return false;
                Vector3 size = ld.Segments[seg].MaxCornerPos - ld.Segments[seg].MinCornerPos;
                return size.x >= 15f && size.x <= 17f &&
                       size.y >= 7f && size.y <= 9f &&
                       size.z >= 15f && size.z <= 17f;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static int PlayerSegment(Vector3 pos)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null)
                    return -1;
                return ld.FindSegmentContainingWorldPosition(pos, -1, true);
            }
            catch (Exception)
            {
                return -1;
            }
        }

        // One ranked light entry for the audit block.
        private struct LightEntry
        {
            public string name;
            public string type;
            public Vector3 pos;
            public Color color;
            public float intensity;
            public float range;
            public float dist;
            public float contrib;
        }

        private static int CompareLightEntry(LightEntry a, LightEntry b)
        {
            if (a.contrib > b.contrib) return -1;
            if (a.contrib < b.contrib) return 1;
            return 0;
        }

        // One emissive-material entry for the audit block.
        private struct EmissiveEntry
        {
            public string goName;
            public string matName;
            public Color emission;
            public bool hasMap;
            public float dist;
            public float brightness;
        }

        private static int CompareEmissiveEntry(EmissiveEntry a, EmissiveEntry b)
        {
            if (a.brightness > b.brightness) return -1;
            if (a.brightness < b.brightness) return 1;
            return 0;
        }

        // The audit itself. Every section is independently try/caught
        // so one bad light/material cannot kill the whole block.
        internal static void DumpAudit()
        {
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null)
                {
                    Debug.Log(kTag + " F9 audit: no player ship (not in a level?)");
                    return;
                }
                Vector3 pos = ship.transform.position;
                int seg = PlayerSegment(pos);
                Debug.Log("=== LIVE LIGHT AUDIT ===");
                Debug.Log(kTag + " player pos=" + FmtVec(pos) + " seg=" + seg + " terrainCube=" + IsTerrainCube(seg) + " t=" + Time.time.ToString("F1"));
                DumpLights(pos);
                DumpEmissive(pos);
                DumpFogAndAmbient();
                DumpForcefields();
                Debug.Log("=== END LIVE LIGHT AUDIT ===");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " F9 audit failed: " + ex.ToString());
            }
        }

        private static void DumpLights(Vector3 pos)
        {
            try
            {
                Light[] all = null;
                try { all = Resources.FindObjectsOfTypeAll<Light>(); }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " LIGHTS scan failed: " + ex.ToString());
                    return;
                }
                if (all == null)
                {
                    Debug.Log(kTag + " LIGHTS none found");
                    return;
                }
                List<LightEntry> ranked = new List<LightEntry>();
                List<string> disabledInRange = new List<string>();
                int disabledTotal = 0;
                foreach (Light l in all)
                {
                    if (l == null)
                        continue;
                    try
                    {
                        GameObject go = l.gameObject;
                        if (go == null || !go.scene.IsValid())
                            continue;
                        Vector3 lpos = l.transform.position;
                        float d = Vector3.Distance(pos, lpos);
                        if (!l.enabled)
                        {
                            // A disabled light contributes nothing, but
                            // count it: the ALIEN2 door lights should
                            // show up here (disabled by the purple fix).
                            if (l.type != LightType.Directional && d < l.range)
                            {
                                disabledTotal++;
                                if (disabledInRange.Count < 10)
                                    disabledInRange.Add(go.name);
                            }
                            continue;
                        }
                        float contrib = 0f;
                        bool reaches = false;
                        if (l.type == LightType.Directional)
                        {
                            // Directional lights have no range; they
                            // reach everywhere.
                            reaches = true;
                            contrib = l.intensity;
                        }
                        else if (d < l.range)
                        {
                            reaches = true;
                            // Linear falloff to zero at range: a simple,
                            // stated estimate, not a renderer model.
                            contrib = l.intensity * (1.0f - d / l.range);
                        }
                        if (!reaches)
                            continue;
                        LightEntry e = new LightEntry();
                        e.name = go.name;
                        e.type = l.type.ToString();
                        e.pos = lpos;
                        e.color = l.color;
                        e.intensity = l.intensity;
                        e.range = l.range;
                        e.dist = d;
                        e.contrib = contrib;
                        ranked.Add(e);
                    }
                    catch (Exception) { }
                }
                ranked.Sort(CompareLightEntry);
                float sumR = 0f, sumG = 0f, sumB = 0f;
                int n = 0;
                foreach (LightEntry e in ranked)
                {
                    if (n >= kMaxLights)
                        break;
                    sumR += e.color.r * e.contrib;
                    sumG += e.color.g * e.contrib;
                    sumB += e.color.b * e.contrib;
                    n++;
                    Debug.Log(kTag + " LIGHT #" + n + " " + e.name
                        + " type=" + e.type
                        + " pos=" + FmtVec(e.pos)
                        + " color=" + FmtColor(e.color)
                        + " intensity=" + e.intensity.ToString("F3")
                        + " range=" + e.range.ToString("F1")
                        + " dist=" + e.dist.ToString("F1")
                        + " contrib=" + e.contrib.ToString("F3"));
                }
                float purpleShare = (sumR > 0.001f) ? (sumB / sumR) : 0f;
                Debug.Log(kTag + " LIGHTS ranked=" + n + " of " + ranked.Count
                    + " summedRGB=(" + sumR.ToString("F3") + "," + sumG.ToString("F3") + "," + sumB.ToString("F3") + ")"
                    + " purpleShare B/R=" + purpleShare.ToString("F2")
                    + " disabledInRange=" + disabledTotal
                    + ((disabledInRange.Count > 0) ? (" [" + string.Join(",", disabledInRange.ToArray()) + "]") : ""));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LIGHTS dump failed: " + ex.ToString());
            }
        }

        private static void DumpEmissive(Vector3 pos)
        {
            try
            {
                MeshRenderer[] all = null;
                try { all = Resources.FindObjectsOfTypeAll<MeshRenderer>(); }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " EMISSIVE scan failed: " + ex.ToString());
                    return;
                }
                if (all == null)
                {
                    Debug.Log(kTag + " EMISSIVE none found");
                    return;
                }
                List<EmissiveEntry> found = new List<EmissiveEntry>();
                foreach (MeshRenderer mr in all)
                {
                    if (mr == null)
                        continue;
                    try
                    {
                        GameObject go = mr.gameObject;
                        if (go == null || !go.scene.IsValid())
                            continue;
                        float d = Vector3.Distance(pos, mr.bounds.center);
                        if (d > kEmissiveScanRadius)
                            continue;
                        Material mat = mr.sharedMaterial;
                        if (mat == null)
                            continue;
                        bool emissionOn = false;
                        try { emissionOn = mat.IsKeywordEnabled("_EMISSION"); }
                        catch (Exception) { }
                        if (!emissionOn)
                            continue;
                        Color ec = Color.black;
                        try
                        {
                            if (mat.HasProperty("_EmissionColor"))
                                ec = mat.GetColor("_EmissionColor");
                        }
                        catch (Exception) { }
                        bool hasMap = false;
                        try
                        {
                            if (mat.HasProperty("_EmissionMap"))
                                hasMap = mat.GetTexture("_EmissionMap") != null;
                        }
                        catch (Exception) { }
                        EmissiveEntry e = new EmissiveEntry();
                        e.goName = go.name;
                        e.matName = mat.name;
                        e.emission = ec;
                        e.hasMap = hasMap;
                        e.dist = d;
                        e.brightness = ec.r + ec.g + ec.b;
                        found.Add(e);
                    }
                    catch (Exception) { }
                }
                found.Sort(CompareEmissiveEntry);
                int n = 0;
                foreach (EmissiveEntry e in found)
                {
                    if (n >= kMaxEmissive)
                        break;
                    n++;
                    Debug.Log(kTag + " EMISSIVE #" + n + " " + e.goName
                        + " mat=" + e.matName
                        + " emission=" + FmtColor(e.emission)
                        + " emissionMap=" + e.hasMap
                        + " dist=" + e.dist.ToString("F1"));
                }
                Debug.Log(kTag + " EMISSIVE count=" + n + " of " + found.Count + " within " + kEmissiveScanRadius.ToString("F0") + " m");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " EMISSIVE dump failed: " + ex.ToString());
            }
        }

        private static void DumpFogAndAmbient()
        {
            try
            {
                string ambient = "n/a";
                try { ambient = FmtColor(RenderSettings.ambientLight); }
                catch (Exception) { }
                string ambientMode = "n/a";
                try { ambientMode = RenderSettings.ambientMode.ToString(); }
                catch (Exception) { }
                string skyboxName = "none";
                try
                {
                    Material sb = RenderSettings.skybox;
                    if (sb != null)
                        skyboxName = sb.name;
                }
                catch (Exception) { }
                string globalFog = "n/a";
                try
                {
                    Camera cam = Camera.main;
                    if (cam != null)
                    {
                        Behaviour gf = cam.GetComponent("GlobalFog") as Behaviour;
                        globalFog = (gf != null) ? ("found enabled=" + gf.enabled) : "not found";
                    }
                }
                catch (Exception) { }
                Debug.Log(kTag + " FOG fog=" + RenderSettings.fog
                    + " mode=" + RenderSettings.fogMode.ToString()
                    + " color=" + FmtColor(RenderSettings.fogColor)
                    + " density=" + RenderSettings.fogDensity.ToString("F4")
                    + " start=" + RenderSettings.fogStartDistance.ToString("F1")
                    + " end=" + RenderSettings.fogEndDistance.ToString("F1")
                    + " | AMBIENT color=" + ambient
                    + " mode=" + ambientMode
                    + " skybox=" + skyboxName
                    + " | GlobalFog=" + globalFog);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " FOG dump failed: " + ex.ToString());
            }
        }

        private static void DumpForcefields()
        {
            try
            {
                Forcefield[] fields = null;
                try { fields = UnityEngine.Object.FindObjectsOfType<Forcefield>(); }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " FORCEFIELD scan failed: " + ex.ToString());
                    return;
                }
                if (fields == null || fields.Length == 0)
                {
                    Debug.Log(kTag + " FORCEFIELD none found");
                    return;
                }
                foreach (Forcefield ff in fields)
                {
                    if (ff == null)
                        continue;
                    try
                    {
                        GameObject go = ff.gameObject;
                        Debug.Log(kTag + " FORCEFIELD " + ((go != null) ? go.name : "null")
                            + " pos=" + FmtVec(ff.transform.position)
                            + " active=" + ((go != null) ? go.activeInHierarchy.ToString() : "n/a"));
                    }
                    catch (Exception) { }
                }
                Debug.Log(kTag + " FORCEFIELD count=" + fields.Length);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " FORCEFIELD dump failed: " + ex.ToString());
            }
        }

        // Diagnostic-only teleport to the exit tube centre. Sets the
        // ship position and zeroes any Rigidbody velocity so the ship
        // stays where it is put. Fail-open: a failed teleport leaves
        // the player where they were.
        internal static void TeleportToExitTube()
        {
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null)
                {
                    Debug.Log(kTag + " F8 teleport: no player ship (not in a level?)");
                    return;
                }
                Vector3 before = ship.transform.position;
                try
                {
                    Rigidbody rb = ship.GetComponent<Rigidbody>();
                    if (rb != null)
                        rb.velocity = Vector3.zero;
                }
                catch (Exception) { }
                ship.transform.position = kExitTubeCentre;
                int seg = PlayerSegment(kExitTubeCentre);
                Debug.Log(kTag + " F8 teleported " + FmtVec(before) + " -> " + FmtVec(kExitTubeCentre) + " seg=" + seg + " terrainCube=" + IsTerrainCube(seg));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " F8 teleport failed: " + ex.ToString());
            }
        }
    }

    // Polls F9 (dump audit) and F8 (teleport to exit tube) every
    // frame while a level is loaded. Created on level load by the
    // StartLevel postfix; DontDestroyOnLoad so it survives reloads.
    // Diagnostic only -- no gameplay behaviour is changed.
    public class LiveLightProbeTicker : MonoBehaviour
    {
        void Update()
        {
            try
            {
                if (GameManager.m_player_ship == null)
                    return;
                if (Input.GetKeyDown(KeyCode.F9))
                    LiveLightProbePatch.DumpAudit();
                if (Input.GetKeyDown(KeyCode.F8))
                    LiveLightProbePatch.TeleportToExitTube();
            }
            catch (Exception ex)
            {
                Debug.Log("[LIVE LIGHT AUDIT] ticker failed: " + ex.ToString());
            }
        }
    }
}
