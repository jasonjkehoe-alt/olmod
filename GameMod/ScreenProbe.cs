// DEBUG BUILD ONLY (Phase 3, Jason Dec 10 decision): diagnostic
// probe -- compiled only in the Debug configuration, absent
// from the shipped Release DLL. See LevelLifecycle.cs.
#if DEBUG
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
//
// PIXEL PROBE (Nov 28, 2026 -- extension, same file, same hook):
// the [SCREEN PROBE] above reads material NAMES at load and reports
// all 78 verdicts OK -- but a texture with the right name and wrong
// pixels reads OK and still renders purple, and the conversion was
// exonerated on disk (conversion-collision.md: the .sp Cmd 33 pixels
// are the correct shield, the baked PNG matches, the editor gives
// dataplogo its own material/GUID/pool slot, the .sp census is a
// clean 1:1). So the purple is introduced at runtime, after load.
// This extension reads the actual PIXELS of each screen material's
// mainTexture at level start (same scan, same objects) and logs one
// "[PIXEL PROBE] PIXELS" line per object with mean RGBA, the MD5 of
// the raw pixel bytes, sample pixels, and a PURPLE-TINT / PIXEL-OK /
// PIXEL-UNKNOWN verdict, plus a per-material agree summary, plus a
// delayed re-read ~30 s after level start ("[PIXEL PROBE]
// RESAMPLE") that reports whether the pixels changed after load.
//
// Pixel-byte order (READ THIS before comparing MD5s): the canonical
// MD5 is over the raw RGBA bytes in the order Unity's GetPixels32
// returns them (row-major, bottom row first). The .sp Cmd 33 blob
// is stored in exactly that order -- byte-proven Nov 28: the blob
// equals the baked PNG flipped vertically (blob == PNG-flippedud,
// blob != PNG-topdown, for both dataplogo and datascroll). So the
// load-time MD5 logged here must equal the MD5 of the .sp blob
// bytes directly (dataplogo blob MD5 29ffcdea001d0e8c79f92c7a957e56a8
// -- the verifier computes it from the live .sp at verify time,
// never hardcodes it). The blit fallback (ReadPixels) produces the
// same bottom-up order, so the MD5 is comparable across paths.
// The earlier "viewed the PNG" claim in the collision note was the
// blob displayed unflipped, i.e. upside down; the byte comparison
// is the authority.
//
// Verdict heuristic (PIXEL-OK vs PURPLE-TINT): purple/magenta is
// red AND blue both elevated over green. PURPLE-TINT if
// meanB > meanG + 30 AND meanR > meanG + 20. This is a deliberate
// correction to the prompt's literal formula (meanB > meanR + 20):
// that formula FAILS both of the prompt's own required cases --
// matcen mean (128.6,76.4,146.0): 146 > 128.6+20=148.6 is FALSE;
// pure magenta (255,0,255): 255 > 255+20=275 is FALSE -- and it
// nearly false-flags healthy datapani (B-R=+20.0, margin 0.1). The
// shipped rule flags matcen (B-G=69.6, R-G=52.2) and magenta
// (B-G=255, R-G=255) and clears all 7 healthy screen means from
// the live .sp (dataplogo B-G=0, datascroll 0, datalogon 0,
// datapani 23.4, lwpiltop -51.4, energycenter1 -83.3).
//
// READ-ONLY, like the probe above: sharedMaterials only, never
// assigns a material or texture, never calls SetTexture / SetColor
// / EnableKeyword. The only GameObject created is the resampler
// timer host (mirroring TextureMotionManager's manager object:
// new GameObject + AddComponent, destroyed and recreated per
// level load); the only Destroy calls are the resampler host's
// own teardown and the blit path's temporary Texture2D (both
// objects this probe created itself, never level objects).
// Fail-open throughout: any failure logs PIXEL-UNKNOWN and the
// level loads unchanged.
//
// SIGN SHADER PROBE (Nov 30, 2026 -- extension, same file, same
// hook): the rename path is EXHAUSTED -- two material-name
// overrides for dataplogo were both ignored by the editor (a
// non-stock name "dataplogo" in attempt 1, a valid stock-pool name
// "om_signs_01d" in attempt 2, while the pillar control
// "om_pillar_01a" was honoured in the same converts), so the
// rejection is dataplogo-specific, not value-specific, and the
// question is now WHAT the runtime material actually is, not what
// it is named in the .sp. The probes so far never logged the
// material's shader name, shader keywords, renderQueue, _Mode /
// _ZWrite, or texture scale/offset -- a template-derived
// difference there would be invisible to every probe run so far
// -- and they read the LOAD-TIME material objects, not the
// renderers' current materials, so a material swap on a renderer
// after load would NOT be seen. This extension logs, for each
// screen material (dataplogo vs datascroll vs datalogon above all),
// at level load AND at 30 s, one "[SignShader] SHADER" line per
// renderer object plus one "[SignShader] MAT" line per distinct
// material, with: shader name, shader keywords, renderQueue,
// _Mode, _ZWrite, mainTexture scale/offset, _Color and
// _EmissionColor -- read from the renderers' CURRENT
// sharedMaterials via Object.FindObjectsOfType<Renderer>(), so a
// post-load swap is visible as a load-vs-30s difference. The 30 s
// re-read reuses the pixel resampler's timer and host (same
// GameObject, same 30 s arm -- no second timer is created).
//
// READ-ONLY, like the probes above: sharedMaterials only, never
// r.materials (which would instantiate), never SetTexture /
// SetColor / EnableKeyword, never assigns a material, texture,
// shader or renderQueue, never creates or destroys anything. It
// logs only. Fail-open throughout: any failure is logged and the
// level loads unchanged.

using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using UnityEngine;

namespace GameMod
{
    public static class ScreenProbePatch
    {
        private const string kTag = "[SCREEN PROBE]";
        private const string kPixelTag = "[PIXEL PROBE]";
        private const string kSignTag = "[SignShader]";

        // Delayed re-read delay (seconds after level start). The
        // resampler fires once, then disarms.
        private const float kResampleDelaySec = 30f;

        // Host GameObject for the resampler timer (mirrors
        // TextureMotionManager's s_manager pattern: destroyed and
        // recreated per level load).
        private static GameObject s_resamplerHost;

        // Load-time pixel record per material, for the 30 s
        // re-read: the material to re-sample and the MD5 it had
        // at load. Keyed by material name (the .sp census is a
        // clean 1:1 material<->texture, so one record per material
        // is the unit that can change).
        private class PixelLoadRecord
        {
            public string matName;
            public string texName;
            public Material mat;
            public string md5;
        }

        private static Dictionary<string, PixelLoadRecord> s_pixelLoadRecords =
            new Dictionary<string, PixelLoadRecord>(StringComparer.OrdinalIgnoreCase);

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
        [HarmonyPriority(LevelLifecycle.PrioStartLevelProbeScreen)]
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

        // ------------------------------------------------ PIXEL PROBE
        // Pure pixel analysis (no Unity types except the byte array
        // itself) -- the verifier's harness drives these from the
        // real DLL, so the MD5 / mean / verdict math is proven on
        // the live .sp's own bytes, not just asserted from source.
        //
        // Byte order: `rgba` is the raw RGBA bytes in the order
        // Unity's GetPixels32 returns them (row-major, bottom row
        // first) -- the same order the .sp Cmd 33 blob is stored
        // in (byte-proven: blob == baked PNG flipped vertically).
        // The MD5 is over these bytes exactly as given, so the
        // runtime MD5 is directly comparable to the MD5 of the
        // .sp blob. Do NOT flip, sort, or re-order the bytes.
        internal class PixelAnalysis
        {
            public bool ok;
            public bool readable;
            public string path; // "direct" | "blit" | "none"
            public int width;
            public int height;
            public string md5; // hex, or "none" when not ok
            public string mean; // "(R,G,B,A)" F1, or "(0.0,0.0,0.0,0.0)"
            public string samples; // center|TL|TR|BL|BR, or "none"
            public string verdict; // PIXEL-OK | PURPLE-TINT | PIXEL-UNKNOWN
        }

        // The decisive pixel verdict. Purple/magenta is red AND
        // blue both elevated over green (see the header comment
        // for why the prompt's literal meanB > meanR + 20 formula
        // is NOT used: it fails matcen and magenta themselves).
        internal static string PixelVerdict(double meanR, double meanG, double meanB)
        {
            if (meanB > meanG + 30.0 && meanR > meanG + 20.0)
                return "PURPLE-TINT";
            return "PIXEL-OK";
        }

        internal static string FmtMean(double r, double g, double b, double a)
        {
            return "(" + r.ToString("F1") + "," + g.ToString("F1") + ","
                + b.ToString("F1") + "," + a.ToString("F1") + ")";
        }

        // Center + 4 corners, in IMAGE terms (top = last row of
        // the bottom-up array). Order: center, TL, TR, BL, BR.
        // Each pixel is "(R,G,B,A)"; pixels are joined with "|".
        internal static string SamplesString(byte[] rgba, int width, int height)
        {
            if (rgba == null || width <= 0 || height <= 0
                || rgba.Length < width * height * 4)
                return "none";
            int cx = width / 2;
            int cy = height / 2;
            string center = PixelAt(rgba, width, height, cx, cy);
            string tl = PixelAt(rgba, width, height, 0, height - 1);
            string tr = PixelAt(rgba, width, height, width - 1, height - 1);
            string bl = PixelAt(rgba, width, height, 0, 0);
            string br = PixelAt(rgba, width, height, width - 1, 0);
            return center + "|" + tl + "|" + tr + "|" + bl + "|" + br;
        }

        // Pixel at image coords (x: 0=left, y: 0=BOTTOM row of the
        // image). The array is bottom-up, so image row y IS array
        // row y: the bottom row of the image is the first row in
        // the array, the top row is the last.
        private static string PixelAt(byte[] rgba, int width, int height, int x, int y)
        {
            if (x < 0) x = 0;
            if (x >= width) x = width - 1;
            if (y < 0) y = 0;
            if (y >= height) y = height - 1;
            int idx = (y * width + x) * 4;
            return "(" + rgba[idx] + "," + rgba[idx + 1] + ","
                + rgba[idx + 2] + "," + rgba[idx + 3] + ")";
        }

        internal static string Md5Hex(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return "none";
            using (MD5CryptoServiceProvider md5 = new MD5CryptoServiceProvider())
            {
                byte[] hash = md5.ComputeHash(bytes);
                char[] hex = new char[hash.Length * 2];
                const string digits = "0123456789abcdef";
                for (int i = 0; i < hash.Length; i++)
                {
                    hex[i * 2] = digits[(hash[i] >> 4) & 0xF];
                    hex[i * 2 + 1] = digits[hash[i] & 0xF];
                }
                return new string(hex);
            }
        }

        // Pure analysis over a bottom-up RGBA byte array. The
        // harness drives this with the live .sp's own Cmd 33
        // bytes (the reported MD5 must equal the MD5 of those
        // bytes), with purple/magenta arrays (must report
        // PURPLE-TINT), and with null/empty arrays (must report
        // PIXEL-UNKNOWN, never throw).
        internal static PixelAnalysis AnalyzePixels(byte[] rgba, int width, int height,
            bool readable, string path)
        {
            PixelAnalysis result = new PixelAnalysis();
            result.readable = readable;
            result.path = path;
            result.width = width;
            result.height = height;
            result.md5 = "none";
            result.mean = "(0.0,0.0,0.0,0.0)";
            result.samples = "none";
            result.verdict = "PIXEL-UNKNOWN";
            result.ok = false;
            if (rgba == null || width <= 0 || height <= 0
                || rgba.Length < width * height * 4)
                return result;
            double sumR = 0.0, sumG = 0.0, sumB = 0.0, sumA = 0.0;
            int count = width * height;
            for (int i = 0; i < count; i++)
            {
                sumR += rgba[i * 4];
                sumG += rgba[i * 4 + 1];
                sumB += rgba[i * 4 + 2];
                sumA += rgba[i * 4 + 3];
            }
            double meanR = sumR / count;
            double meanG = sumG / count;
            double meanB = sumB / count;
            double meanA = sumA / count;
            result.mean = FmtMean(meanR, meanG, meanB, meanA);
            result.samples = SamplesString(rgba, width, height);
            result.md5 = Md5Hex(rgba);
            result.verdict = PixelVerdict(meanR, meanG, meanB);
            result.ok = true;
            return result;
        }

        // Pure line formatters (all values pre-extracted as
        // strings) -- the harness calls these from the real DLL
        // and the verifier asserts the exact logged text.
        internal static string FormatPixelLine(string objName, string matName,
            string texName, string size, bool readable, string path,
            string mean, string md5, string samples, string verdict)
        {
            return kPixelTag + " PIXELS obj=" + objName
                + " mat=" + matName
                + " tex=" + texName
                + " size=" + size
                + " readable=" + readable
                + " path=" + path
                + " mean=" + mean
                + " md5=" + md5
                + " samples=" + samples
                + " verdict=" + verdict;
        }

        internal static string FormatPixelMatLine(string matName, string texName,
            int objects, bool agree, string md5)
        {
            return kPixelTag + " MAT mat=" + matName
                + " tex=" + texName
                + " objects=" + objects
                + " agree=" + agree
                + " md5=" + md5;
        }

        internal static string FormatResampleLine(string matName, string texName,
            string size, bool readable, string path, string mean,
            string md5, string samples, string verdict, bool changed)
        {
            return kPixelTag + " RESAMPLE t=30s mat=" + matName
                + " tex=" + texName
                + " size=" + size
                + " readable=" + readable
                + " path=" + path
                + " mean=" + mean
                + " md5=" + md5
                + " samples=" + samples
                + " verdict=" + verdict
                + " changed=" + changed;
        }

        // Serialize a Color32 array to RGBA bytes in array order
        // (bottom-up, as GetPixels32 returns it -- the canonical
        // order for the MD5). Pure byte math, no Unity calls
        // beyond the Color32 fields.
        internal static byte[] SerializePixels(Color32[] pixels)
        {
            if (pixels == null)
                return null;
            byte[] bytes = new byte[pixels.Length * 4];
            for (int i = 0; i < pixels.Length; i++)
            {
                bytes[i * 4] = pixels[i].r;
                bytes[i * 4 + 1] = pixels[i].g;
                bytes[i * 4 + 2] = pixels[i].b;
                bytes[i * 4 + 3] = pixels[i].a;
            }
            return bytes;
        }

        // The Unity-dependent read: direct GetPixels32 first (in
        // Unity 2017.4 there is no Texture.isReadable to consult,
        // so a non-readable texture throws and we fall through),
        // else a temporary RenderTexture blit + ReadPixels. Never
        // throws: any failure returns a PIXEL-UNKNOWN analysis.
        // Read-only: the source texture is never written; the only
        // texture created is the blit-readback scratch Texture2D,
        // destroyed here.
        internal static PixelAnalysis ReadTexturePixels(Texture2D tex)
        {
            PixelAnalysis unknown = new PixelAnalysis();
            unknown.readable = false;
            unknown.path = "none";
            unknown.width = 0;
            unknown.height = 0;
            unknown.md5 = "none";
            unknown.mean = "(0.0,0.0,0.0,0.0)";
            unknown.samples = "none";
            unknown.verdict = "PIXEL-UNKNOWN";
            unknown.ok = false;
            if (tex == null)
                return unknown;
            int w = 0, h = 0;
            try
            {
                w = tex.width;
                h = tex.height;
            }
            catch (Exception)
            {
                return unknown;
            }
            unknown.width = w;
            unknown.height = h;
            if (w <= 0 || h <= 0)
                return unknown;
            // Direct path first. NOTE: Unity 2017.4 has NO
            // Texture.isReadable property (it was added in a later
            // Unity), so readability is determined by attempting
            // the read: a non-readable texture throws here and we
            // fall through to the blit path. "readable" in the
            // result therefore means "the direct GetPixels32
            // succeeded", and "blit" means it did not.
            try
            {
                Color32[] pixels = tex.GetPixels32();
                byte[] bytes = SerializePixels(pixels);
                if (bytes != null && bytes.Length == w * h * 4)
                    return AnalyzePixels(bytes, w, h, true, "direct");
            }
            catch (Exception)
            {
                // Fall through to the blit path.
            }
            // Blit fallback: render the (possibly non-readable)
            // texture into a temporary RenderTexture and read the
            // pixels back. The temporary RenderTexture and the
            // scratch Texture2D are created and released here;
            // the source texture is never touched.
            RenderTexture tempRT = null;
            Texture2D scratch = null;
            try
            {
                tempRT = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(tex, tempRT);
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = tempRT;
                try
                {
                    scratch = new Texture2D(w, h, TextureFormat.RGBA32, false);
                    scratch.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    scratch.Apply();
                    Color32[] pixels = scratch.GetPixels32();
                    byte[] bytes = SerializePixels(pixels);
                    if (bytes != null && bytes.Length == w * h * 4)
                        return AnalyzePixels(bytes, w, h, false, "blit");
                }
                finally
                {
                    RenderTexture.active = prev;
                }
            }
            catch (Exception)
            {
                // Fall through to PIXEL-UNKNOWN.
            }
            finally
            {
                try
                {
                    if (tempRT != null)
                        RenderTexture.ReleaseTemporary(tempRT);
                }
                catch (Exception) { }
                try
                {
                    if (scratch != null)
                        UnityEngine.Object.Destroy(scratch);
                }
                catch (Exception) { }
            }
            return unknown;
        }

        // One MAT agree record: the MD5s seen for one material.
        private class PixelMatAgree
        {
            public string matName;
            public string texName;
            public int objects;
            public string firstMd5;
            public bool agree = true;
        }

        // Level-load pixel scan: same objects as the [SCREEN
        // PROBE] scan (sm_ renderers whose material is a screen
        // material), one [PIXEL PROBE] PIXELS line per object,
        // one MAT agree line per material. Reads the pixels PER
        // OBJECT (no per-texture cache) so the agree check is a
        // real check: two same-named materials with different
        // textures would produce different MD5s and agree=False.
        // Stores the load-time record per material for the 30 s
        // re-read. Fail-open per object.
        private static void PixelProbeScan()
        {
            Debug.Log(kPixelTag + " PIXEL scan start (read-only: mainTexture pixels only -- no material, texture or shader is changed)");
            s_pixelLoadRecords.Clear();
            MeshRenderer[] all = null;
            try { all = Resources.FindObjectsOfTypeAll<MeshRenderer>(); }
            catch (Exception ex)
            {
                Debug.Log(kPixelTag + " pixel scan failed: " + ex.ToString());
                return;
            }
            if (all == null)
                return;
            Dictionary<string, PixelMatAgree> agreeByMat =
                new Dictionary<string, PixelMatAgree>(StringComparer.OrdinalIgnoreCase);
            int found = 0;
            foreach (MeshRenderer mr in all)
            {
                if (mr == null)
                    continue;
                try
                {
                    GameObject go = mr.gameObject;
                    if (go == null)
                        continue;
                    if (!go.scene.IsValid())
                        continue;
                    if (!go.name.StartsWith("sm_"))
                        continue;
                    Material[] shared = mr.sharedMaterials;
                    if (shared == null)
                        continue;
                    for (int slot = 0; slot < shared.Length; slot++)
                    {
                        Material mat = shared[slot];
                        if (mat == null)
                            continue;
                        string matName = (mat.name != null) ? mat.name : "null";
                        string texName = (mat.mainTexture != null) ? mat.mainTexture.name : "null";
                        if (!IsScreenMaterial(matName, (mat.mainTexture != null) ? mat.mainTexture.name : null))
                            continue;
                        found++;
                        Texture2D t2 = mat.mainTexture as Texture2D;
                        PixelAnalysis px = ReadTexturePixels(t2);
                        string size = (t2 != null) ? (t2.width + "x" + t2.height) : "n/a";
                        Debug.Log(FormatPixelLine(go.name, matName, texName, size,
                            px.readable, px.path, px.mean, px.md5, px.samples, px.verdict));
                        PixelMatAgree agree;
                        if (!agreeByMat.TryGetValue(matName, out agree))
                        {
                            agree = new PixelMatAgree();
                            agree.matName = matName;
                            agree.texName = texName;
                            agree.objects = 0;
                            agree.firstMd5 = px.md5;
                            agree.agree = true;
                            agreeByMat[matName] = agree;
                        }
                        if (agree.firstMd5 != px.md5)
                            agree.agree = false;
                        agree.objects++;
                        if (!s_pixelLoadRecords.ContainsKey(matName))
                        {
                            PixelLoadRecord rec = new PixelLoadRecord();
                            rec.matName = matName;
                            rec.texName = texName;
                            rec.mat = mat;
                            rec.md5 = px.md5;
                            s_pixelLoadRecords[matName] = rec;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kPixelTag + " pixel scan entry failed: " + ex.ToString());
                }
            }
            foreach (KeyValuePair<string, PixelMatAgree> kv in agreeByMat)
            {
                try
                {
                    PixelMatAgree a = kv.Value;
                    Debug.Log(FormatPixelMatLine(a.matName, a.texName, a.objects,
                        a.agree, a.agree ? a.firstMd5 : "mixed"));
                }
                catch (Exception ex)
                {
                    Debug.Log(kPixelTag + " pixel mat summary failed: " + ex.ToString());
                }
            }
            Debug.Log(kPixelTag + " PIXEL scan done: " + found
                + " screen objects, " + agreeByMat.Count + " materials");
        }

        // 30 s re-read: re-sample the same materials and report
        // whether each material's pixels changed since load. A
        // change here means something rewrites the texture (or
        // swaps it) after load -- the finding this probe exists
        // to catch. Fail-open per material.
        internal static void ResamplePixels()
        {
            Debug.Log(kPixelTag + " RESAMPLE t=30s start");
            if (s_pixelLoadRecords == null || s_pixelLoadRecords.Count == 0)
            {
                Debug.Log(kPixelTag + " RESAMPLE t=30s: no load-time records (nothing to re-sample)");
                return;
            }
            foreach (KeyValuePair<string, PixelLoadRecord> kv in s_pixelLoadRecords)
            {
                PixelLoadRecord rec = kv.Value;
                try
                {
                    Material mat = rec.mat;
                    if (mat == null)
                    {
                        Debug.Log(FormatResampleLine(rec.matName, rec.texName, "n/a",
                            false, "none", "(0.0,0.0,0.0,0.0)", "none", "none",
                            "PIXEL-UNKNOWN", true));
                        continue;
                    }
                    string texName = (mat.mainTexture != null) ? mat.mainTexture.name : "null";
                    Texture2D t2 = mat.mainTexture as Texture2D;
                    PixelAnalysis px = ReadTexturePixels(t2);
                    string size = (t2 != null) ? (t2.width + "x" + t2.height) : "n/a";
                    bool changed = !string.Equals(px.md5, rec.md5, StringComparison.Ordinal);
                    // A texture that was unreadable at load and is
                    // still unreadable did not change; an md5 of
                    // "none" on both sides is agreement, not a
                    // change.
                    if (px.md5 == "none" && rec.md5 == "none")
                        changed = false;
                    Debug.Log(FormatResampleLine(rec.matName, texName, size,
                        px.readable, px.path, px.mean, px.md5, px.samples,
                        px.verdict, changed));
                }
                catch (Exception ex)
                {
                    Debug.Log(kPixelTag + " resample entry failed: " + ex.ToString());
                }
            }
            Debug.Log(kPixelTag + " RESAMPLE t=30s done");
        }

        // Arm (or re-arm) the 30 s resampler timer host. Mirrors
        // TextureMotionManager's manager-object pattern: the old
        // host is destroyed and a fresh one created per level
        // load, so a reloaded level gets exactly one timer.
        private static void ArmPixelResampler()
        {
            try
            {
                if (s_resamplerHost != null)
                {
                    try { GameObject.Destroy(s_resamplerHost); }
                    catch (Exception) { }
                    s_resamplerHost = null;
                }
                s_resamplerHost = new GameObject("PixelProbeResampler");
                PixelProbeResampler resampler =
                    s_resamplerHost.AddComponent<PixelProbeResampler>();
                if (resampler != null)
                    resampler.Arm();
            }
            catch (Exception ex)
            {
                Debug.Log(kPixelTag + " resampler arm failed (fail open): " + ex.ToString());
            }
        }

        // ------------------------------------------------ SIGN SHADER PROBE
        // One material's shader/render state, extracted read-only
        // from a Material. All fields are strings so the formatters
        // are pure (the verifier's harness drives them from the
        // real DLL with no Unity engine).
        internal class SignShaderState
        {
            public string matName;
            public string texName;
            public string shaderName;
            public string keywords;      // comma-joined, or "none"
            public string renderQueue;
            public string mode;          // _Mode float, or "n/a"
            public string zWrite;        // _ZWrite float, or "n/a"
            public string scale;         // mainTextureScale "(u,v)"
            public string offset;        // mainTextureOffset "(u,v)"
            public string color;         // _Color, or "n/a"
            public string emissionColor; // _EmissionColor, or "n/a"
        }

        // One MAT aggregate: the first-seen state per distinct
        // (material, texture) pair plus the object count.
        private class SignShaderMatAgg
        {
            public SignShaderState state;
            public int objects;
        }

        // Shader keywords as one comma-joined string, or "none"
        // when the shader declares none. Pure (no Unity types).
        internal static string ShaderKeywordsString(string[] keywords)
        {
            if (keywords == null || keywords.Length == 0)
                return "none";
            return string.Join(",", keywords);
        }

        // A Vector2 as "(x,y)" with 3 decimals. Takes floats (not
        // a Vector2) so the harness can call it with no Unity
        // engine. Pure.
        internal static string FmtVec2(float x, float y)
        {
            return "(" + x.ToString("F3") + "," + y.ToString("F3") + ")";
        }

        // A float shader property as "F2", or "n/a" when the
        // material has no such property (or the read fails).
        // _Mode / _ZWrite exist on the Standard shader but not on
        // every shader -- absence is data, not an error.
        private static string FmtPropFloat(Material mat, string name)
        {
            try
            {
                if (mat.HasProperty(name))
                    return mat.GetFloat(name).ToString("F2");
            }
            catch (Exception) { }
            return "n/a";
        }

        // The Unity-dependent read: every field of a material's
        // shader/render state, read-only (property gets only --
        // never a setter, never SetTexture / SetColor /
        // EnableKeyword). Fail-open per field: a failed read is
        // "n/a", never an exception out of the scan.
        internal static SignShaderState ReadSignShaderState(Material mat)
        {
            SignShaderState s = new SignShaderState();
            s.matName = "null";
            s.texName = "null";
            s.shaderName = "null";
            s.keywords = "n/a";
            s.renderQueue = "n/a";
            s.mode = "n/a";
            s.zWrite = "n/a";
            s.scale = "n/a";
            s.offset = "n/a";
            s.color = "n/a";
            s.emissionColor = "n/a";
            if (mat == null)
                return s;
            try { s.matName = (mat.name != null) ? mat.name : "null"; }
            catch (Exception) { }
            try { s.texName = (mat.mainTexture != null) ? mat.mainTexture.name : "null"; }
            catch (Exception) { }
            try { s.shaderName = (mat.shader != null) ? mat.shader.name : "null"; }
            catch (Exception) { }
            try { s.keywords = ShaderKeywordsString(mat.shaderKeywords); }
            catch (Exception) { s.keywords = "n/a"; }
            try { s.renderQueue = mat.renderQueue.ToString(); }
            catch (Exception) { }
            s.mode = FmtPropFloat(mat, "_Mode");
            s.zWrite = FmtPropFloat(mat, "_ZWrite");
            try
            {
                Vector2 sc = mat.mainTextureScale;
                s.scale = FmtVec2(sc.x, sc.y);
            }
            catch (Exception) { }
            try
            {
                Vector2 off = mat.mainTextureOffset;
                s.offset = FmtVec2(off.x, off.y);
            }
            catch (Exception) { }
            try
            {
                if (mat.HasProperty("_Color"))
                    s.color = FmtColor(mat.GetColor("_Color"));
            }
            catch (Exception) { }
            try
            {
                if (mat.HasProperty("_EmissionColor"))
                    s.emissionColor = FmtColor(mat.GetColor("_EmissionColor"));
            }
            catch (Exception) { }
            return s;
        }

        // Pure line formatters (all values pre-extracted as
        // strings) -- the harness calls these from the real DLL
        // and the verifier asserts the exact logged text.
        internal static string FormatSignShaderLine(string when, string objName, int slot,
            string matName, string texName, string shaderName, string keywords,
            string renderQueue, string mode, string zWrite, string scale, string offset,
            string color, string emissionColor)
        {
            return kSignTag + " SHADER when=" + when
                + " obj=" + objName
                + " slot=" + slot
                + " mat=" + matName
                + " tex=" + texName
                + " shader=" + shaderName
                + " keywords=" + keywords
                + " renderQueue=" + renderQueue
                + " _Mode=" + mode
                + " _ZWrite=" + zWrite
                + " scale=" + scale
                + " offset=" + offset
                + " _Color=" + color
                + " _EmissionColor=" + emissionColor;
        }

        internal static string FormatSignShaderMatLine(string when, string matName, string texName,
            string shaderName, string keywords, string renderQueue, string mode, string zWrite,
            string scale, string offset, string color, string emissionColor, int objects)
        {
            return kSignTag + " MAT when=" + when
                + " mat=" + matName
                + " tex=" + texName
                + " shader=" + shaderName
                + " keywords=" + keywords
                + " renderQueue=" + renderQueue
                + " _Mode=" + mode
                + " _ZWrite=" + zWrite
                + " scale=" + scale
                + " offset=" + offset
                + " _Color=" + color
                + " _EmissionColor=" + emissionColor
                + " objects=" + objects;
        }

        // SIGN SHADER PROBE scan: reads the renderers' CURRENT
        // sharedMaterials (Object.FindObjectsOfType<Renderer>()),
        // NOT the load-time material objects -- a material swap on
        // a renderer after load is visible here as a load-vs-30s
        // difference. One [SignShader] SHADER line per screen
        // renderer object (full shader state) plus one
        // [SignShader] MAT line per distinct material. `when` is
        // "load" or "30s". Fail-open per object.
        private static void SignShaderScan(string when)
        {
            Debug.Log(kSignTag + " SHADER scan start when=" + when
                + " (read-only: renderers' current sharedMaterials only -- no material, texture or shader is changed)");
            Renderer[] all = null;
            try { all = UnityEngine.Object.FindObjectsOfType<Renderer>(); }
            catch (Exception ex)
            {
                Debug.Log(kSignTag + " shader scan failed: " + ex.ToString());
                return;
            }
            if (all == null)
                return;
            int scanned = 0;
            int found = 0;
            Dictionary<string, SignShaderMatAgg> aggByMat =
                new Dictionary<string, SignShaderMatAgg>(StringComparer.OrdinalIgnoreCase);
            foreach (Renderer r in all)
            {
                if (r == null)
                    continue;
                try
                {
                    GameObject go = r.gameObject;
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
                    Material[] shared = r.sharedMaterials;
                    if (shared == null)
                        continue;
                    for (int slot = 0; slot < shared.Length; slot++)
                    {
                        Material mat = shared[slot];
                        if (mat == null)
                            continue;
                        SignShaderState s = ReadSignShaderState(mat);
                        if (!IsScreenMaterial(s.matName, (mat.mainTexture != null) ? mat.mainTexture.name : null))
                            continue;
                        found++;
                        Debug.Log(FormatSignShaderLine(when, go.name, slot,
                            s.matName, s.texName, s.shaderName, s.keywords,
                            s.renderQueue, s.mode, s.zWrite, s.scale, s.offset,
                            s.color, s.emissionColor));
                        string key = s.matName + "|" + s.texName;
                        SignShaderMatAgg agg;
                        if (!aggByMat.TryGetValue(key, out agg))
                        {
                            agg = new SignShaderMatAgg();
                            agg.state = s;
                            agg.objects = 0;
                            aggByMat[key] = agg;
                        }
                        agg.objects++;
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kSignTag + " shader scan entry failed: " + ex.ToString());
                }
            }
            foreach (KeyValuePair<string, SignShaderMatAgg> kv in aggByMat)
            {
                try
                {
                    SignShaderState s = kv.Value.state;
                    Debug.Log(FormatSignShaderMatLine(when, s.matName, s.texName,
                        s.shaderName, s.keywords, s.renderQueue, s.mode, s.zWrite,
                        s.scale, s.offset, s.color, s.emissionColor, kv.Value.objects));
                }
                catch (Exception ex)
                {
                    Debug.Log(kSignTag + " shader mat summary failed: " + ex.ToString());
                }
            }
            Debug.Log(kSignTag + " SHADER scan done when=" + when + ": " + found
                + " screen objects, " + aggByMat.Count + " materials (sm_ renderers scanned: " + scanned + ")");
        }

        // 30 s re-read of the CURRENT materials: the same scan,
        // the same objects -- a post-load material swap (or a
        // shader/state change) shows as a difference between the
        // load and 30s lines. Fail-open.
        internal static void ResampleSignShader()
        {
            Debug.Log(kSignTag + " RESAMPLE t=30s start");
            try { SignShaderScan("30s"); }
            catch (Exception ex)
            {
                Debug.Log(kSignTag + " resample failed (fail open): " + ex.ToString());
            }
            Debug.Log(kSignTag + " RESAMPLE t=30s done");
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
            // PIXEL PROBE: same level-load point, same objects --
            // read the actual texture pixels, then arm the 30 s
            // re-read. Fail-open: any failure inside is logged
            // there and the level loads unchanged.
            try { PixelProbeScan(); }
            catch (Exception ex)
            {
                Debug.Log(kPixelTag + " pixel scan failed (fail open): " + ex.ToString());
            }
            // SIGN SHADER PROBE: same level-load point -- the
            // renderers' CURRENT shader/render state (a post-load
            // swap is visible at the 30 s re-read, armed with the
            // pixel resampler below). Fail-open: any failure
            // inside is logged there and the level loads unchanged.
            try { SignShaderScan("load"); }
            catch (Exception ex)
            {
                Debug.Log(kSignTag + " shader scan failed (fail open): " + ex.ToString());
            }
            ArmPixelResampler();
        }
    }

    // PixelProbeResampler -- the 30 s re-read timer (PIXEL PROBE
    // + SIGN SHADER PROBE). A plain MonoBehaviour on a host
    // GameObject created per level load (mirrors
    // TextureMotionBehaviour's manager object). It fires exactly
    // once, ~30 s after level start, calls
    // ScreenProbePatch.ResamplePixels() and then
    // ScreenProbePatch.ResampleSignShader() (same timer, same host
    // -- no second timer is created), then disarms. If the level
    // unloads before 30 s the host goes with the scene and nothing
    // fires. Never throws out of Update: any failure disarms it.
    public class PixelProbeResampler : MonoBehaviour
    {
        private bool m_armed;
        private float m_startTime;

        public void Arm()
        {
            m_startTime = Time.time;
            m_armed = true;
        }

        private void Update()
        {
            if (!m_armed)
                return;
            try
            {
                if (Time.time - m_startTime >= 30f)
                {
                    m_armed = false;
                    ScreenProbePatch.ResamplePixels();
                    // SIGN SHADER PROBE: same 30 s point -- re-read the
                    // renderers' CURRENT materials (same timer, same
                    // host; no second timer is created). Fail-open
                    // inside; a failure here must not break the pixel
                    // re-read above, which already ran.
                    ScreenProbePatch.ResampleSignShader();
                }
            }
            catch (Exception ex)
            {
                m_armed = false;
                Debug.Log("[PIXEL PROBE] resampler failed (fail open): " + ex.ToString());
            }
        }
    }
}
#endif // DEBUG
