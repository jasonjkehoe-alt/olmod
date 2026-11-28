// ScreenProbe.cs -- runtime diagnostic for the dead-twin screens
// (Nov 28, 2026).
//
// Background (proven -- see
// ~/workspace/flight-video/dead-twin-diagnosis.md, which this file does
// NOT re-diagnose): the dead-twin screens (dataplogo in video spots 1,
// 2, 4, 5, 6) render a purple veiny default in-game while their
// identical twins render properly. The live .sp (fcd7da23) is CORRECT
// for every dead face: right texture, right pixels (white shield + red
// PTMC), right material, right GUIDs, right colors (_Color gray-white,
// _EmissionColor gray 0.42), right UVs, right winding, counts match D3
// -- no difference from the working twins. The purple is NOT in the .sp
// (the only purple texture in the level is matcen, and the dead pattern
// matches the shield's structure, not matcen's mottling). The flight
// log is silent on the dead twins (zero mentions of dataplogo /
// datalogon / lwpiltop / matcen). A datalogon face renders CORRECTLY in
// the same big circular room where a dataplogo face is purple -- so the
// failure is not per-texture and not the TextureMotionManager split.
// Root cause is not determinable from disk: the purple is introduced
// at runtime.
//
// This patch logs what the game actually has loaded for the screen
// materials, in the style of the existing [SKY PROBE] (SkyProbe.cs,
// which proved the game can report runtime material state), with a
// "[SCREEN PROBE]" prefix, to the game output log:
//
//   - At level load: one line per screen sm_ object (and one MAT
//     summary line per distinct screen material) with mat, shader,
//     mainTexture.name, _EmissionMap, _Color, _EmissionColor and
//     renderQueue, plus active/enabled/visible, the _EMISSION
//     keyword, the texture size, the expected texture for the
//     material, and a verdict field (see below).
//   - One NOT-FOUND line per expected screen texture / material
//     that no sm_ object in the loaded level uses.
//
// Decisive reading (for the report, not the code -- the verdict field
// makes the flight log self-interpreting on sight):
//   - verdict=OK (tex=<expected>, e.g. tex=dataplogo): texture
//     resolution is fine and the purple is a shader / lighting /
//     tint effect -- look at the shader path and the light/fog on
//     those faces.
//   - verdict=TEX-FAIL:substituted (tex=matcen, or any tex != the
//     expected one): a texture-resolution failure -- the fix is to
//     force-assign the correct texture at level load (DLL, same
//     pattern as TextureMotionManager.Scan) or to rebuild the
//     material so its reference resolves.
//   - verdict=TEX-FAIL:null (tex=null): a texture-resolution
//     failure of the same kind (no texture resolved at all).
//
// Coverage: every sm_ renderer whose material's mainTexture is one
// of the 7 screen textures (dataplogo, datalogon, lwpiltop,
// datascroll, datapani, energycenter1, matcen) OR whose material
// name is one of the 5 known screen materials (matcen_wall_01a,
// cc_floor_01b, alien_walls_02c, cc_wall_04a, alien_walls_02a). The
// material-name match matters: if the runtime substituted a texture,
// the texture-name match alone would miss the face entirely.
//
// Hook: postfix on GameplayManager.StartLevel -- the same point
// TextureMotionManager.Scan runs, by which time the level is fully
// loaded and the renderers/materials exist.
//
// READ-ONLY, by construction: the scan reads renderer.sharedMaterials
// only (never r.materials, which would instantiate a copy of every
// material -- see the Nov 21 TextureMotionManager fix comment) and
// never calls SetTexture / SetColor / EnableKeyword, never assigns
// mainTexture, never creates or destroys anything. It logs only.
// ORDER CAVEAT: this postfix and TextureMotionManager's postfix both
// run on StartLevel and Harmony does not guarantee their order, so
// the 4 TextureMotion-touched textures (datascroll, energycenter1,
// pillar, datapani) may show instance / glow-modified values
// depending on which postfix ran first. The dead-twin textures
// (dataplogo, datalogon, lwpiltop) are never touched by
// TextureMotionManager, so their lines are order-independent.
//
// Fail-open throughout: any failure is logged and the level loads
// unchanged. Diagnostic only -- no gameplay behaviour is changed.
// Log once per level load, not per frame.

using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    public static class ScreenProbePatch
    {
        private const string kTag = "[SCREEN PROBE]";

        // The 7 screen textures in the level (from the dead-twin
        // diagnosis, section 1b inventory of the live .sp).
        // Matched case-insensitively, exact name, on
        // material.mainTexture.name.
        private static readonly string[] kScreenTextures = new string[]
        {
            "dataplogo", "datalogon", "lwpiltop", "datascroll",
            "datapani", "energycenter1", "matcen"
        };

        // The 5 known screen materials (stock template names from the
        // .sp; the material name is NOT the texture name -- see the
        // diagnosis section 2). Matched case-insensitively, exact
        // name, on material.name. This catches a face whose texture
        // was substituted at runtime (its texture name would no
        // longer match kScreenTextures).
        private static readonly string[] kScreenMaterials = new string[]
        {
            "matcen_wall_01a", "cc_floor_01b", "alien_walls_02c",
            "cc_wall_04a", "alien_walls_02a"
        };

        // Expected texture per known screen material (from the live
        // .sp inventory): matcen_wall_01a samples dataplogo,
        // cc_floor_01b samples datalogon, alien_walls_02c samples
        // lwpiltop, cc_wall_04a samples datascroll, alien_walls_02a
        // samples datapani. Materials not in this map (the
        // energycenter1 / matcen materials, whose stock names are not
        // in the diagnosis) expect their own texture.
        private static readonly Dictionary<string, string> kExpectedTexByMaterial =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "matcen_wall_01a", "dataplogo" },
                { "cc_floor_01b", "datalogon" },
                { "alien_walls_02c", "lwpiltop" },
                { "cc_wall_04a", "datascroll" },
                { "alien_walls_02a", "datapani" }
            };

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try
                {
                    ScreenProbePatch.OnLevelLoaded();
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " level-load scan failed (fail open): " + ex.ToString());
                }
            }
        }

        internal static string FmtColor(Color c)
        {
            return "(" + c.r.ToString("F2") + "," + c.g.ToString("F2") + "," + c.b.ToString("F2") + "," + c.a.ToString("F2") + ")";
        }

        // Pure match logic (no Unity types) -- the verifier's harness
        // drives these from the real DLL, so the enumeration is
        // proven to fire on the diagnosis's real material/texture
        // pairs, not just asserted from the source.
        internal static bool IsScreenTexture(string texName)
        {
            if (string.IsNullOrEmpty(texName))
                return false;
            for (int i = 0; i < kScreenTextures.Length; i++)
            {
                if (string.Equals(texName, kScreenTextures[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        internal static bool IsScreenMaterialName(string matName)
        {
            if (string.IsNullOrEmpty(matName))
                return false;
            for (int i = 0; i < kScreenMaterials.Length; i++)
            {
                if (string.Equals(matName, kScreenMaterials[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        internal static bool IsScreenMaterial(string matName, string texName)
        {
            return IsScreenTexture(texName) || IsScreenMaterialName(matName);
        }

        internal static string ExpectedTexture(string matName, string texName)
        {
            if (!string.IsNullOrEmpty(matName))
            {
                string expected;
                if (kExpectedTexByMaterial.TryGetValue(matName, out expected))
                    return expected;
            }
            if (!string.IsNullOrEmpty(texName))
                return texName;
            return "?";
        }

        // The decisive reading, as a short verdict field for the log
        // line. OK = the runtime texture IS the expected one (texture
        // resolution fine -- the purple is a shader / lighting / tint
        // effect). TEX-FAIL:null / TEX-FAIL:substituted = a
        // texture-resolution failure.
        internal static string DecisiveReading(string texName, string expectedTex)
        {
            if (string.IsNullOrEmpty(texName))
                return "TEX-FAIL:null";
            if (string.IsNullOrEmpty(expectedTex) || expectedTex == "?")
                return "OK";
            if (string.Equals(texName, expectedTex, StringComparison.OrdinalIgnoreCase))
                return "OK";
            return "TEX-FAIL:substituted";
        }

        // Pure line formatter (all values pre-extracted as strings) --
        // the harness calls this from the real DLL and the verifier
        // asserts the exact logged text, prefix and fields included.
        internal static string FormatScreenLine(string objName, int slot, string matName,
            string shaderName, string texName, string emissionMapName,
            string color, string emissionColor, string renderQueue,
            bool active, bool enabled, bool visible, bool emission,
            string texSize, string parentChain, string expectedTex,
            string verdict)
        {
            return kTag + " SCREEN " + objName
                + " slot=" + slot
                + " mat=" + matName
                + " shader=" + shaderName
                + " tex=" + texName
                + " emissionMap=" + emissionMapName
                + " _Color=" + color
                + " _EmissionColor=" + emissionColor
                + " renderQueue=" + renderQueue
                + " active=" + active
                + " enabled=" + enabled
                + " visible=" + visible
                + " emission=" + emission
                + " texSize=" + texSize
                + " expectedTex=" + expectedTex
                + " verdict=" + verdict
                + " parentChain=" + parentChain;
        }

        internal static string FormatMatLine(string matName, string texName,
            string expectedTex, string verdict, string shaderName,
            string color, string emissionColor, string renderQueue,
            bool emission, int objects)
        {
            return kTag + " MAT mat=" + matName
                + " tex=" + texName
                + " expectedTex=" + expectedTex
                + " verdict=" + verdict
                + " shader=" + shaderName
                + " _Color=" + color
                + " _EmissionColor=" + emissionColor
                + " renderQueue=" + renderQueue
                + " emission=" + emission
                + " objects=" + objects;
        }

        // One MAT summary line per distinct (material, texture)
        // pair: the first-seen field values plus the object count,
        // formatted only once the scan is complete.
        private class MatSummary
        {
            public string matName;
            public string texName;
            public string expectedTex;
            public string verdict;
            public string shaderName;
            public string color;
            public string emissionColor;
            public string renderQueue;
            public bool emission;
            public int objects;
        }

        // Full transform path to the scene root, e.g.
        // Chunk0013/sm_0013_001. Same helper as SkyProbe's
        // ParentChain (copied here so this probe does not depend on
        // SkyProbe code).
        internal static string ParentChain(Transform t)
        {
            try
            {
                string chain = "";
                Transform cur = t;
                int depth = 0;
                while (cur != null && depth < 8)
                {
                    chain = cur.name + ((chain.Length > 0) ? "/" + chain : "");
                    cur = cur.parent;
                    depth++;
                }
                return (chain.Length > 0) ? chain : "n/a";
            }
            catch (Exception)
            {
                return "n/a";
            }
        }

        private static void OnLevelLoaded()
        {
            Debug.Log(kTag + " LEVEL-LOAD scan start (read-only: sharedMaterials only -- no material, texture or shader is changed)");
            MeshRenderer[] all = null;
            try { all = Resources.FindObjectsOfTypeAll<MeshRenderer>(); }
            catch (Exception ex)
            {
                Debug.Log(kTag + " renderer scan failed: " + ex.ToString());
                return;
            }
            if (all == null)
                return;
            int scanned = 0;
            int found = 0;
            Dictionary<string, string> seenTex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> seenMat = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, MatSummary> matSummaries = new Dictionary<string, MatSummary>(StringComparer.OrdinalIgnoreCase);
            foreach (MeshRenderer mr in all)
            {
                if (mr == null)
                    continue;
                try
                {
                    GameObject go = mr.gameObject;
                    if (go == null)
                        continue;
                    // Skip prefab assets: only objects in a live scene.
                    if (!go.scene.IsValid())
                        continue;
                    if (!go.name.StartsWith("sm_"))
                        continue;
                    scanned++;
                    // READ-ONLY: sharedMaterials does NOT instantiate
                    // (unlike r.materials) -- non-matching renderers
                    // are untouched, and matching ones are only read.
                    Material[] shared = mr.sharedMaterials;
                    if (shared == null)
                        continue;
                    for (int slot = 0; slot < shared.Length; slot++)
                    {
                        Material mat = shared[slot];
                        if (mat == null)
                            continue;
                        string matName = (mat.name != null) ? mat.name : "null";
                        string shaderName = (mat.shader != null) ? mat.shader.name : "null";
                        string texName = (mat.mainTexture != null) ? mat.mainTexture.name : "null";
                        if (!IsScreenMaterial(matName, (mat.mainTexture != null) ? mat.mainTexture.name : null))
                            continue;
                        found++;
                        string texKey = (mat.mainTexture != null) ? mat.mainTexture.name : "";
                        if (texKey.Length > 0 && !seenTex.ContainsKey(texKey))
                            seenTex[texKey] = texKey;
                        if (!seenMat.ContainsKey(matName))
                            seenMat[matName] = matName;
                        string emissionMapName = "null";
                        try
                        {
                            if (mat.HasProperty("_EmissionMap"))
                            {
                                Texture em = mat.GetTexture("_EmissionMap");
                                emissionMapName = (em != null) ? em.name : "null";
                            }
                            else
                            {
                                emissionMapName = "n/a";
                            }
                        }
                        catch (Exception) { emissionMapName = "n/a"; }
                        string color = "n/a";
                        try
                        {
                            if (mat.HasProperty("_Color"))
                                color = FmtColor(mat.GetColor("_Color"));
                        }
                        catch (Exception) { color = "n/a"; }
                        string emissionColor = "n/a";
                        try
                        {
                            if (mat.HasProperty("_EmissionColor"))
                                emissionColor = FmtColor(mat.GetColor("_EmissionColor"));
                        }
                        catch (Exception) { emissionColor = "n/a"; }
                        string renderQueue = "n/a";
                        try { renderQueue = mat.renderQueue.ToString(); }
                        catch (Exception) { }
                        bool emission = false;
                        try { emission = mat.IsKeywordEnabled("_EMISSION"); }
                        catch (Exception) { }
                        string texSize = "n/a";
                        try
                        {
                            Texture2D t2 = mat.mainTexture as Texture2D;
                            if (t2 != null)
                                texSize = t2.width + "x" + t2.height;
                        }
                        catch (Exception) { texSize = "n/a"; }
                        string expectedTex = ExpectedTexture(matName, (mat.mainTexture != null) ? mat.mainTexture.name : null);
                        string verdict = DecisiveReading((mat.mainTexture != null) ? mat.mainTexture.name : null, expectedTex);
                        string matKey = matName + "|" + texName;
                        MatSummary summary;
                        if (!matSummaries.TryGetValue(matKey, out summary))
                        {
                            summary = new MatSummary();
                            summary.matName = matName;
                            summary.texName = texName;
                            summary.expectedTex = expectedTex;
                            summary.verdict = verdict;
                            summary.shaderName = shaderName;
                            summary.color = color;
                            summary.emissionColor = emissionColor;
                            summary.renderQueue = renderQueue;
                            summary.emission = emission;
                            summary.objects = 0;
                            matSummaries[matKey] = summary;
                        }
                        summary.objects++;
                        Debug.Log(FormatScreenLine(go.name, slot, matName, shaderName, texName,
                            emissionMapName, color, emissionColor, renderQueue,
                            go.activeInHierarchy, mr.enabled, mr.isVisible, emission,
                            texSize, ParentChain(mr.transform), expectedTex, verdict));
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " scan entry failed: " + ex.ToString());
                }
            }
            foreach (KeyValuePair<string, MatSummary> kv in matSummaries)
            {
                try
                {
                    MatSummary s = kv.Value;
                    Debug.Log(FormatMatLine(s.matName, s.texName, s.expectedTex, s.verdict,
                        s.shaderName, s.color, s.emissionColor, s.renderQueue, s.emission, s.objects));
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " mat summary failed: " + ex.ToString());
                }
            }
            Debug.Log(kTag + " LEVEL-LOAD screen objects found: " + found
                + " (materials: " + matSummaries.Count + ", sm_ renderers scanned: " + scanned + ")");
            foreach (string tex in kScreenTextures)
            {
                if (!seenTex.ContainsKey(tex))
                    Debug.Log(kTag + " NOT-FOUND tex=" + tex + " (no sm_ object in the loaded level uses this texture)");
            }
            foreach (string mat in kScreenMaterials)
            {
                if (!seenMat.ContainsKey(mat))
                    Debug.Log(kTag + " NOT-FOUND mat=" + mat + " (no sm_ object in the loaded level uses this material)");
            }
        }
    }
}
