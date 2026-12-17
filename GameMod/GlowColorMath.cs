// GlowColorMath — pure hue-matched glow-colour math (Nov 29 wash-out fix).
//
// Unity-free by design: only floats, no UnityEngine types, no Unity
// static fields. That is what lets the verifier harness call
// HueMatchedGlowColor against the real built GameMod.dll without
// loading the Unity engine (TextureMotionManager's type initializer
// constructs UnityEngine.Color fields, so a call on that class would
// pull UnityEngine in). The DLL's TextureMotionManager.ApplyGlow
// calls this method for its unmasked glow branch.
//
// Root cause it fixes: the DLL's fixed warm yellow kGlowColor
// (1.5, 1.125, 0.1875) applied unmasked inverted matcen's purple
// hue — emission alone (0.757, 0.337, 0.107) orange-amber, bright
// texels clipping to (1.0, 1.0, 0.47) yellow-white. Deriving the
// glow from the texture's own mean keeps a cool texture cool.
using System;

namespace GameMod
{
    public static class GlowColorMath
    {
        // Peak brightness of the unmasked glow: must equal
        // TextureMotionManager.kGlowColor's brightest channel (1.5).
        // The hue-matched glow normalises to this peak. Kept as a
        // plain float (not derived from kGlowColor) so this class
        // stays Unity-free. If kGlowColor ever changes, update this
        // to match its max channel, and the degenerate fallback
        // literals in HueMatchedGlowColor. The verifier checks both.
        public const float kGlowPeak = 1.5f;

        // Hue-matched glow colour for a texture whose mean colour
        // (0-1 per channel) is (meanR, meanG, meanB): the mean,
        // scaled so its brightest channel equals kGlowPeak (1.5,
        // kGlowColor's brightest channel). A warm texture keeps
        // (nearly) its old glow; a cool texture keeps its hue
        // instead of being inverted by the fixed warm kGlowColor.
        // Pure function — no Unity types, no shared state — so the
        // verifier harness can call it against the built DLL.
        // Degenerate (black) mean: returns kGlowColor's components
        // as literals (kept literal so this class stays Unity-free;
        // the verifier checks they match kGlowColor). The value is
        // irrelevant for a black texture — black x any colour emits
        // nothing — so this only preserves the old behaviour.
        // Glow gate (Dec 17 2026, acid job): should this texture
        // get TextureMotionManager's emission glow at all? D3
        // texture pages carry a light colour (table.gam r/g/b):
        // energycenter1 (6,4.5,1.5), matcen (30,15,45) and secmon
        // (2,10,5) emit; PhobosAcid is (0,0,0) with no TF_LIGHT --
        // D3 renders the acid floor dark and lightmapped, but the
        // manager applied its peak-1.5 unmasked glow to every
        // scrolling texture, so the floor self-lit neon green
        // (+51% mean green, lighting variation erased). The
        // converter now ships the light colour in the texturemotion
        // GLOW_DATA section; a record with max(r,g,b) <= 0 means no
        // glow. No record (old texturemotion file) keeps the legacy
        // always-glow behaviour. Pure function, harness-testable.
        public static bool ShouldGlow(bool hasLightRecord,
                                      float lightR, float lightG, float lightB)
        {
            if (!hasLightRecord)
                return true;
            float peak = lightR;
            if (lightG > peak) peak = lightG;
            if (lightB > peak) peak = lightB;
            return peak > 0f;
        }

        public static float[] HueMatchedGlowColor(float meanR, float meanG, float meanB)
        {
            float meanPeak = meanR;
            if (meanG > meanPeak) meanPeak = meanG;
            if (meanB > meanPeak) meanPeak = meanB;
            if (meanPeak <= 0f)
                return new float[] { 1.5f, 1.125f, 0.1875f };
            // Normalising to kGlowPeak keeps a warm texture's old
            // brightness while a cool texture keeps its hue.
            float scale = kGlowPeak / meanPeak;
            return new float[] { meanR * scale, meanG * scale, meanB * scale };
        }
    }
}
