using System;
using UnityEngine;

namespace GameMod
{
    // D3 reticle (Dec 21 2026, Jason ask: real D3 reticle
    // art/behaviour, crosshair changes with lock etc).
    //
    // D3 truth (PiccuEngine Descent3/hud.cpp:1486-1900
    // RenderReticle/draw_reticle_sub/reticle_mask):
    // the reticle is NOT one crosshair image. It is one
    // 32x32 element per occupied gunpoint, primary and
    // secondary batteries drawn over each other, plus the
    // fixed left/right gunsight elements, all at alpha
    // 192, centred at (screen/2, screen/2 + 6) in
    // 640x480 HUD space. Each element has an off bitmap
    // and a brighter on bitmap; on = that gunpoint is in
    // the battery's current firing mask AND the battery
    // is ready AND ammo/energy suffices. Alternating
    // batteries (Vauss, EMD, most secondaries) therefore
    // blink side to side as they fire; a dry or refiring
    // battery shows all its elements off. Quad adds the
    // outer gunpoint elements. Mass Driver's centre
    // gunpoint uses the pr5 centre element.
    //
    // Proven gap in the shipped data: ret_pr0a/ret_pr0b
    // (centre primary element for non-Mass-Driver guns)
    // exist in NO shipped hog and not in Table.gam
    // (checked d3.hog/extra.hog Dec 21 2026), so D3 itself
    // loads them as -1 and draws nothing there. We match
    // D3: no centre primary element except Mass Driver.
    // The Dec 20 static reticle (mirrored Ret_pr1b
    // quadrants + ret_pr5b centre) was an approximation;
    // this replaces it with the real element set.
    //
    // Missile lock: D3 has no target-lock reticle change.
    // hudlockl/hudlockr are the incoming-missile-lock
    // WARNING brackets (huddisplay.cpp:636-665), and the
    // guided/zoom views draw a plain green/red cross
    // (hud.cpp:1904-1946). Stock Overload lock warning
    // stays stock; guided-view cross is a named earmark
    // (no guided-camera state in the HUD snapshot).
    //
    // Named approximations: battery-ready is approximated
    // by the stock ship refire timer for primaries
    // (m_refire_time <= 0) and not modelled for
    // secondaries (no missile refire field read yet);
    // element on/off otherwise follows D3 masks exactly.
    // Reticle shows with the D3 HUD (F3); HUD closed =
    // stock reticle whole, as before.
    internal static class D3Reticle
    {
        private const string kTag = "[D3Reticle]";

        // Element table, hud.cpp Reticle_image_names
        // (off, on, align) indexed by gunpoint bit.
        // Primary bit 8 = Mass Driver centre (pr5);
        // primary bit 0 = ret_pr0, absent in shipped
        // data, draws nothing (D3-identical).
        private static readonly string[,] kPrim =
        {
            { null, null, "c" },              // gp0 pr0 absent
            { "ret_pr13a", "ret_pr1b", "l" }, // gp1
            { "ret_pr24a", "ret_pr2b", "r" }, // gp2
            { "ret_pr13a", "ret_pr3b", "l" }, // gp3
            { "ret_pr24a", "ret_pr4b", "r" }, // gp4
            { null, null, "l" },
            { null, null, "l" },
            { null, null, "l" },
            { "ret_pr5a", "ret_pr5b", "c" },  // massdriver
        };
        private static readonly string[,] kSec =
        {
            { "ret_se0a", "ret_se0b", "c" },  // gp0
            { "ret_se1a", "ret_se1b", "l" },  // gp1
            { "ret_se2a", "ret_se2b", "r" },  // gp2
            { "ret_se3a", "ret_se3b", "l" },  // gp3
            { "ret_se4a", "ret_se4b", "r" },  // gp4
        };

        // Pure element lookup (offline-verifier driven):
        // bin texture name for this gunpoint/state, or
        // null when D3 draws nothing there.
        internal static string ElementName(bool primary,
            int bit, bool on)
        {
            string[,] table = primary ? kPrim : kSec;
            if (bit < 0 || bit >= table.GetLength(0))
                return null;
            return table[bit, on ? 1 : 0];
        }

        // Pure alignment: element quad x offset in a
        // 2-quad-wide canvas (l=0, c=half quad, r=quad),
        // hud.cpp draw_reticle_sub cx-rw / cx-rw/2 / cx.
        internal static int ElementX(bool primary, int bit,
            int quadPx)
        {
            string[,] table = primary ? kPrim : kSec;
            if (bit < 0 || bit >= table.GetLength(0))
                return 0;
            string align = table[bit, 2];
            return align == "l" ? 0
                : align == "c" ? quadPx / 2 : quadPx;
        }

        private static Texture2D s_tex;
        private static string s_key;
        private static bool s_logged;

        // Composite texture for the current battery state.
        // Canvas is 2 quads wide x 1 quad tall (D3 64x32),
        // elements alpha-scaled to D3's 192. Cached by
        // mask state; rebuilt only when the state changes.
        internal static Texture2D Texture()
        {
            int primGp, primOn, secGp, secOn;
            PlayerWeapons.ReticleMasks(out primGp, out primOn);
            PlayerSecondaries.ReticleMasks(out secGp,
                out secOn);
            string key = primGp + "/" + primOn + "/" +
                secGp + "/" + secOn;
            if (s_tex != null && key == s_key)
                return s_tex;
            const int Q = 128; // one 32px element, x4
            const int W = Q * 2, H = Q;
            if (s_tex == null)
            {
                s_tex = new Texture2D(W, H,
                    TextureFormat.ARGB32, false);
                s_tex.name = "d3_reticle_elements";
                s_tex.wrapMode = TextureWrapMode.Clamp;
                s_tex.filterMode = FilterMode.Bilinear;
            }
            Color[] px = new Color[W * H];
            DrawBattery(px, W, H, Q, true, primGp, primOn);
            DrawBattery(px, W, H, Q, false, secGp, secOn);
            Blit(px, W, H, Q, "ret_lguna", 0);
            Blit(px, W, H, Q, "ret_rguna", Q);
            // Dec 30: transparent-RGB bleed so bilinear
            // reticle edges do not fringe black.
            D3Hud.BleedTransparentRgb(px, W, H);
            s_tex.SetPixels(px);
            s_tex.Apply(false);
            s_key = key;
            if (!s_logged)
            {
                s_logged = true;
                Debug.Log(kTag + " element reticle live " +
                    "prim gp/on=" + primGp + "/" + primOn +
                    " sec gp/on=" + secGp + "/" + secOn);
            }
            return s_tex;
        }

        private static void DrawBattery(Color[] px, int W,
            int H, int Q, bool primary, int gpMask,
            int onMask)
        {
            for (int bit = 0; bit < 9; bit++)
            {
                if ((gpMask & (1 << bit)) == 0)
                    continue;
                string name = ElementName(primary, bit,
                    (onMask & (1 << bit)) != 0);
                if (name == null)
                    continue;
                Blit(px, W, H, Q, name,
                    ElementX(primary, bit, Q));
            }
        }

        // Alpha-over one element texture scaled to QxQ at
        // x offset, alpha x192/255 (hud.cpp RenderHUDQuad
        // alpha 192). Element pixels and canvas pixels are
        // both Unity bottom-up, so rows copy directly.
        private static void Blit(Color[] px, int W, int H,
            int Q, string name, int xOff)
        {
            Texture2D src = D3Hud.Tex(name);
            Color[] srcPx = D3Hud.Pixels(name);
            if (src == null || srcPx == null)
                return;
            int sw = src.width, sh = src.height;
            for (int y = 0; y < Q; y++)
            {
                int sy = y * sh / Q;
                for (int x = 0; x < Q; x++)
                {
                    int sx = x * sw / Q;
                    Color c = srcPx[sy * sw + sx];
                    float a = c.a * (192f / 255f);
                    if (a <= 0.001f)
                        continue;
                    int i = y * W + xOff + x;
                    Color dst = px[i];
                    float outA = a + dst.a * (1f - a);
                    if (outA <= 0.001f)
                        continue;
                    px[i] = new Color(
                        (c.r * a + dst.r * dst.a * (1f - a)) /
                            outA,
                        (c.g * a + dst.g * dst.a * (1f - a)) /
                            outA,
                        (c.b * a + dst.b * dst.a * (1f - a)) /
                            outA,
                        outA);
                }
            }
        }
    }
}
