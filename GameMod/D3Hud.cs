using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 HUD final state (Dec 20 2026, Jason go, screenshot
    // reference): two chunky side panels bottom-left/right
    // (primary name+icon, secondary name+count), centre
    // circular gauge bottom-centre (green ship, yellow/orange
    // side arcs, red top arc), small numbers above the gauge
    // (energy left yellow, shield right, afterburner centre
    // red), green D3 reticle centre. Arms/panels are in the
    // retracted final state: no extended 3D cockpit arms or
    // glass wings covering the screen (the Dec 16 3D cockpit
    // Jason flew and disliked). Intro: panels/gauge settle
    // up into the final state over the D3 2.0 s cockpit
    // sequence time with the real CockpitSequenceTest sound;
    // F3 toggles in/out like D3, mid-animation reversal
    // flips direction, state persists across levels,
    // respawn/later level entry QuickOpens to final state.
    //
    // Real D3 art only, from the hog via the embedded
    // Resources/d3hud_data.bin (tools/gen_d3hud_data.py):
    // monitorhousing panel frames, all 10 primary + 10
    // secondary HUD icons, Hudship/hudenergy/hudburn gauge
    // art, Ret_pr1b/ret_pr5b reticle art. Gauge/reticle
    // textures are composited at runtime from that art so
    // shield/energy/afterburner fractions stay live.
    //
    // Dec 20 evening flight (Jason): HUD much better, but
    // transparent areas read as opaque squares and the
    // centre gauge must show energy/power properly; add a
    // key/pass inventory strip on the right. Root cause of
    // the squares, proven on the embedded bin: the
    // monitorhousing + every prim/sec icon PNG is 100%
    // opaque (housing corners/window (33,41,49), icons
    // black) -- in D3 those bitmaps sit on 3D monitor
    // meshes / black HUD quads, so the backdrop was never
    // alpha. Fix: flood-key the backdrop out at load
    // (border-connected only, largest component kept, so
    // the housing window and dark weapon bodies survive).
    // Gauge rebuilt to D3 truth (Descent3-src
    // huddisplay.cpp + hud.inf/pyrocockpit.inf): BOTH side
    // arcs are ENERGY (hudenergy, right mirrored, bottom
    // fill, spent top at alpha/4), shield is the
    // ShieldRing01-05 frame around the ship, burn is the
    // hudburn top arc left-fill spent at alpha/4. The old
    // composite made the right arc a tinted shield copy
    // and resampled the arc art into a procedural disc.
    // Key strip: level key set derived from sidecar
    // pickups[role=security_key] (L1 Level0key, L2 G/R/Y/X
    // passes, L3 Bivouackey, L4/L5 none), real D3 key
    // bitmaps, grey before pickup, bright when held,
    // grey+USED once every pass gate accepting it has
    // dropped (no longer valid); set re-derives per level
    // so a previous level's keys disappear.
    // Layout fractions match the offline render proof
    // (dec20-hud-render.png, D3 target vs ours, 16:9).
    //
    // Dec 21 flight (Jason): HUD/transparency great, left
    // panel says LASERS, right CONCUSSN, but no weapon
    // image either side. Root cause proven offline on the
    // embedded bin (keyed counts match the flight log
    // exactly, prim0 2977/4096, sec0 2700/4096): the icons
    // keyed fine, but DrawPanelGui drew the whole square
    // icon texture into a 0.42-aspect strip centred at
    // 84% of panel height. The weapon art occupies only
    // the lower-middle band of its square (prim0 opaque
    // rows 31..52 of 64), so the gun/missile landed as a
    // ~30 px squashed sliver on the housing bottom sill,
    // below the window -- reads as no image. Fix, general
    // for all 10+10 icons: crop each keyed prim/sec icon
    // to its opaque bounding box at load (keyed
    // transparency preserved, no art change), then fit it
    // aspect-preserved inside the housing window below
    // the label lines (WeaponIconRect). Selection changes
    // log icon name + cropped size once.
    //
    // Dec 22 flight (Jason): primary/secondary squares
    // opaque; D3 semi-transparent gray, see the weapon
    // and through it. Root cause: Dec 20 flood-key only
    // cleared housing corners; the enclosed window
    // (33,41,49) stayed opaque and DrawPanelGui drew
    // housing+icon+label at GUI alpha 1. D3 truth:
    // hud.h HUD_ALPHA 192, hud.cpp defaults every item
    // alpha to it, hud.inf/pyrocockpit.inf override
    // none, saturation_count 0 => RenderHUDQuad
    // AT_CONSTANT_TEXTURE (SrcAlpha/OneMinusSrcAlpha)
    // at alpha 192/255 = 0.753. Fix: whole panel,
    // gauge and numbers draw at ease*kHudAlpha, so the
    // gray window shows the world through it (24.7%
    // background) while icon/label stay readable.
    // Ship/gauges (Jason Dec 22 question): D3 ship
    // bitmap does NOT recolor when hurt --
    // RenderHUDShipStatus/RenderShipMonitor draw
    // ship_bmp at item alpha (cloak fades it, invuln
    // adds a pulse ring overlay). Damage shows on the
    // ShieldRing01-05 frame around the ship + shield
    // number (ring gone below 10%), energy on both
    // hudenergy arcs (spent alpha/4) + number, burn
    // on the hudburn arc + number. That wiring was
    // already live here (m_hitpoints/m_energy/boost
    // heat, GaugeTexture rebuild on change, values
    // logged every 5 s); no ship recolor added.
    //
    // Dec 30 flight (Jason): F3 HUD up, Overload HUD
    // clutter duplicates it; FPS readout sits centre-
    // screen where he looks; HUD transparency scraped.
    // Proven on Assembly-CSharp DrawHUD IL: the five
    // gated calls were not the whole duplicate set.
    // Still drawing over the D3 HUD were DrawHUDIndicators
    // (boost bar = burn arc duplicate, overdrive timer
    // unique), the inline +/-200 mini-bars (ammo/energy/
    // missile digits + icons = panel/gauge duplicates),
    // the weapon-select banner (panel label duplicate),
    // and centre "Hits: <shield>" (gauge duplicate).
    // FPS: stock draws "FPS: n" at x=0 centre column
    // (pos.x never set off 0); gate repositions it to
    // top-right (UI_RIGHT-20, UI_TOP+38, right-aligned,
    // above stock XP/score) in every HUD state -- it is
    // a debug readout, not D3 art. Duplicates hide only
    // while SuppressStock (F3 open/animating, bound D3
    // level); F3 closed/off restores stock whole.
    // Unique stock info stays: messages, countdown,
    // speedrun timers, !LOCK!, missile-lock reticle,
    // damage indicators, guidebot/countermeasure wheels,
    // reactor HP, cores, hologuide status, XP/score.
    // Overdrive timer (unique) moves into the D3 HUD as
    // a RAPIDFIRE bar above the gauge while F3 is open,
    // so gating Indicators loses no information.
    // Transparency root cause, proven on the embedded
    // bin: hard flood-key (backdrop +-20 / black <=24)
    // cut the housing shadow and weapon-icon glow at a
    // binary edge, then keep-largest-component scraped
    // disconnected art (housing: 100 px in 10 pieces,
    // incl. a 77 px hose piece; Jason's "scraped arms").
    // Transparent texels also kept backdrop RGB, so
    // bilinear upscale fringed dark. Fix: minimax
    // (watershed) soft matte -- a pixel keys only when
    // its path to the border never crosses brighter art
    // (enclosed housing window and dark weapon bodies
    // survive), alpha ramps with backdrop distance,
    // RGB un-matted, components >=4 px kept (speckle
    // only dropped), transparent RGB bled from solid
    // neighbours (gauge/reticle canvases too). The
    // procedural gauge well disc is removed: D3 draws
    // ship/ring/arcs at HUD alpha with no well.
    // Boss health bar (Jason Dec 30, general boss
    // class): top-centre bar + cur/max shields while a
    // boss-class entity is in intro/combat/revive
    // phase, independent of F3 (like stock reactor HP);
    // revive phase max resets to the revived shields
    // (20), never the stale initial pool. State truth
    // is D3Reactors.BossBarSnapshot; hides idle/dead/
    // unbound. See D3Reactors.cs.
    //
    // Dec 30 flight 2 (Jason, photos): HUD arms/mounting
    // ghosted, window grey, FPS clipped top-right and its
    // label shook as digit count changed. Root cause,
    // proven on the embedded art + photos: the soft matte
    // left ZERO fully-opaque housing pixels (13,083 of
    // 16,384 partial) and the whole panel then drew at
    // D3 HUD_ALPHA 192/255, so mounting/cables/frame were
    // see-through while the enclosed window stayed grey
    // at 0.753. Jason: images solid, ONLY the inner
    // screen windows transparent. Fix: binary mask --
    // housing frame/arms/cables alpha 1, transparent only
    // border backdrop + the enclosed window component;
    // weapon/key icons solid, transparent only border
    // black (dark bodies enclosed by glow stay solid);
    // panel/gauge/numbers/boss bar draw at alpha 1 when
    // settled (ease only animates the intro). FPS back
    // near its stock spot: stock pos.y raised one line
    // (28 UI units, above the red afterburner/burn charge
    // number, in line with energy/shield), label
    // left-anchored at fixed x=-52 so digit count never
    // moves the FPS word; stock font/scale/colour kept.
    //
    // Dec 30 flight 3 (Jason, photo 6825, live 788E0C5F):
    // "absolutely terrible" -- the arms mask made the
    // inner window COMPLETELY CLEAR (he liked the prior
    // grey translucent window, flight 2) and ate ragged
    // holes/black speckle into the frame edges. Cause,
    // proven on the real housing art: the palette is
    // quantized in ~8/255 steps, so "within 8/255 of
    // backdrop (33,41,49)" also matches frame shadow
    // colours (33,33,41), (41,49,57) etc -- 1,848 near
    // pixels; border/window components leaked through
    // them and keyed 9,377 px, fragmenting the frame
    // into disconnected islands (6865+30+28+17...).
    // EXACT backdrop colour is clean: window component
    // 5,743 px (x28-100/y24-105, no holes in its row
    // spans), border exterior 1,951 px, frame one solid
    // 8,688 px component (+2 exterior singletons),
    // 123 enclosed exact-colour shadow dots stay solid.
    // Fix: housing candidate = EXACT backdrop colour
    // only; exterior transparent; enclosed window keeps
    // its grey RGB at alpha 192/255 (the prior effective
    // look: opaque window x HUD_ALPHA 192/255, world
    // dimly through, label/icon solid on top); every
    // framing pixel alpha 1, no holes/speckle/partial.
    // Icons/keys (mode 1) keep the <=8 black surround
    // test -- glow-enclosed bodies were flight-fine.
    //
    // Dec 30 flight 4 (Jason, photos 6826/6827/6828 +
    // video, live 92E5225E): HUD better, still jagged
    // edges, arms supposed to be there, why not pull the
    // images, no partial transparency. Answer proven on
    // the D3 data: there is NO 2D arm image to pull --
    // the arms/housings/base boxes/gauge octagon are the
    // 3D cockpit.OOF mesh (submodels left/right arm
    // bottom+top, left/right monitor housing, cockpitbar,
    // center gauge) wearing armtube/Cockpitbar/BlueMetal
    // tiling textures; monitorhousing.ogf is only the
    // flat monitor face art. That mesh + textures were
    // already embedded in d3hud_data.bin but skipped at
    // load since Dec 20 (retracted-arms decision). Jason
    // reversed that: full solid framing + arms extending.
    // Fix: rasterize the real mesh at keyframe 9
    // (frame_max), vfov 62, into a supersampled assembly
    // texture at load (solid alpha 1, edge AA only from
    // supersampling, glare/bubble glass submodels
    // excluded -- no partial transparency anywhere);
    // grey translucent (192/255) only in the two monitor
    // windows, label/icon solid inside; gauge art inside
    // the mesh octagon; numbers/FPS moved up with the
    // gauge (FPS raise 28 -> 84 UI units, label still
    // fixed). Jagged: 128px housing sprite was drawn
    // ~460px wide with binary alpha; mesh raster is
    // 3840 wide, icons smooth-upscaled 3x (interior
    // alpha 1, 1-source-px edge ramp), gauge/reticle
    // sampling bilinear. Flat sprite remains only as a
    // fail-soft fallback if the mesh raster fails.
    //
    // Dec 30 flight 5 (Jason, live 39E4732F): arms fully
    // extended mid-screen like the F3 animation start
    // frozen; in D3 they extend then contract, screens
    // end closer bottom left/right; remove the grey
    // curved line bottom centre. Animation census on
    // cockpit.OOF: glare/bar PANI frames 0-3, arm-bottom
    // PANI 4-7, monitor RANI 7-9, gauge PANI/RANI 7-9,
    // COCKPIT_COMPLETE_FRAME = frame_max = 9 (D3
    // cockpit.cpp) -- frame 9 IS the settled pose. The
    // live error was placement: one full-width fraction
    // rect stretched the assembly across the screen
    // (worse on ultrawide), housings mid-screen, long
    // arm boxes crossing, and the cockpitbar submodel
    // drew the grey arc. Fix: rasterize frame 9 as
    // three parts (left arm+housing, right arm+housing,
    // gauge octagon; cockpitbar excluded), place the
    // housings height-based at the bottom left/right
    // (housing x 0.20..0.54H from each edge, y
    // 0.68..0.97H, render proof
    // dec30-hud-contracted-render.png vs D3 photos
    // 6826/6828: base box in the corner, short tube
    // stub, monitor bottom-inset), gauge/numbers/FPS
    // exactly as flown. No animation needed: settle
    // ease only, end state is the contracted pose.
    //
    // DEFAULT OFF (preserved, Jason Dec 16: flew the HUD,
    // did not like it, stock HUD default; Dec 20 go was to
    // rebuild the final state, not evidence to flip the
    // default). Stock Overload HUD every launch, no panels
    // and no stock suppression until explicit opt-in:
    // F3 in a bound D3 level enables + opens (Dec 20 fix:
    // F3 alone was dead because the tick gated on enabled
    // and the driver only spawned after "d3hud on"), F3
    // again closes to stock, F3 reopens; uConsole
    // "d3hud on" also enables, "d3hud off" restores stock
    // whole immediately (F3 may re-enable after off).
    // The driver spawns from DrawPanels in bound levels
    // even while disabled so it can hear that first F3;
    // while disabled/closed the gates call the stock
    // originals and no panels draw.
    //
    // Only in bound D3 levels (D3Sidecar.Get() != null).
    // Fail-open: any exception disables the D3 HUD whole
    // (stock stands) and logs. Stock messages, guidebot
    // wheel, damage indicators, missile lock reticle and
    // score stay; stock weapon panels, armor, energy/ammo
    // and weapon reticle are gated off only while the D3
    // HUD is open/animating.
    //
    // Full-tick DrawHUD patch stack trace (precedents):
    // Debugging Prefix (seg text, no state), FrameTime
    // Transpiler (average_fps calc only), HUDVelocity
    // Postfix (velocity text), RearView Postfix (rear-view
    // tile, url[1] single-texture layer). Our Transpiler
    // only retargets five stock HUD callvirts to gates
    // that call the originals when not suppressing; our
    // Postfix snapshots HUD state and the driver draws
    // it in OnGUI, bypassing url[1] entirely so RearView
    // and the D3 HUD never fight over one texture.
    internal static class D3Hud
    {
        private const string kTag = "[D3Hud]";
        private const float kAnimSeconds = 2.0f;   // COCKPIT_ANIM_TIME
        // Dec 30 arms: no HUD_ALPHA wash (was 192/255
        // over the whole panel; Jason: images solid).

        // Pure: panel/gauge draw alpha at settle ease.
        // Dec 30 arms: SOLID when settled (Jason: images
        // solid, only screen window grey). Ease
        // animates the intro only; no HUD_ALPHA wash.
        internal static float PanelAlpha(float ease)
        {
            float e = ease;
            if (e < 0f) e = 0f;
            if (e > 1f) e = 1f;
            return e;
        }

        // Pure (Dec 30 arms): FPS readout anchor in stock
        // UI coords, from the stock pos DrawHUD passes in
        // (x=0 centre column, y just below the D3 gauge
        // numbers). Jason: basically the stock spot, moved
        // up just above the red zero (afterburner/burn
        // charge, BurnCharge: 0 when boost is locked), in
        // line with the energy/shield numbers; the earlier
        // top-right spot clipped off the top edge (photo).
        // One stock line up was y-28 (XP->score line is
        // 26); Dec 30 arms2 the gauge/numbers moved up
        // ~0.053H (~56 UI units) with the mesh octagon,
        // so raise is 84 to stay above the red zero.
        // Label LEFT-anchored at fixed x=-52: the FPS word
        // never moves when digit count changes 1->2->3,
        // digits extend right. Returns {x, y}.
        internal const float kFpsLabelX = -52f;
        internal const float kFpsRaiseY = 84f; // 28 + gauge move
        internal static float[] FpsPos(float stockX,
            float stockY)
        {
            return new float[] { kFpsLabelX,
                stockY - kFpsRaiseY };
        }

        // Pure (Dec 30 solid frame): backdrop test.
        // Housing (mode 0): EXACT backdrop colour only
        // (dist 0) -- the quantized palette puts frame
        // shadow one 8/255 step from backdrop, and the
        // arms <=8 test ate the frame (flight 3 photo).
        // Icons/keys (mode 1): within 8/255 of black.
        // Everything else is solid art alpha 1; the
        // enclosed housing window is handled in
        // FloodKeyBackdrop at kWindowAlpha, not here.
        internal const float kWindowAlpha = 192f / 255f;
        internal static float MatteAlpha(int dist255,
            int mode)
        {
            if (mode == 0)
                return dist255 == 0 ? 0f : 1f;
            return dist255 <= 8 ? 0f : 1f;
        }

        // Pure (Dec 30): rapidfire/overdrive fraction
        // for the D3-HUD RAPIDFIRE bar (stock Indicators
        // overdrive timer, preserved while F3 open).
        internal static float RapidFrac(float timer,
            float total)
        {
            return GaugeFraction(timer, total);
        }

        // Pure (Dec 30): boss bar rect in screen px,
        // {x, y, w, h}. Top-centre (below the stock
        // timer/messages zone), never centre-screen,
        // clear of the XP/score stack and gauge FPS.
        internal static float[] BossBarRect(float w,
            float h)
        {
            float bw = 0.36f * w;
            return new float[] { 0.5f * w - bw * 0.5f,
                0.085f * h, bw, Math.Max(10f, 0.020f * h) };
        }
        // Pure (Dec 30 contracted): cockpit submodels in
        // the solid assembly. Arms/housings/gauge only;
        // cockpitbar (the grey bottom arc Jason flagged),
        // glare/bubble glass, monitor quads (grey window
        // drawn separately), dummy/viewer excluded -- no
        // partial transparency in the framing.
        internal static bool IsAssemblySubmodel(string name)
        {
            return AssemblyPart(name) >= 0;
        }

        // Pure: assembly part 0=left arm+housing,
        // 1=right arm+housing, 2=gauge octagon, -1=none.
        internal static int AssemblyPart(string name)
        {
            if (name == "left arm bottom" ||
                name == "left arm top" ||
                name == "left monitor housing") return 0;
            if (name == "right arm bottom" ||
                name == "right arm top" ||
                name == "right monitor housing") return 1;
            if (name == "center gauge") return 2;
            return -1;
        }

        // Contracted end-pose layout, height units (H):
        // housing outer edge kHousMarginH from the screen
        // edge, housing top kHousTopH, mesh scale kAsmK
        // over the logical 1920x1080 frame-9 projection
        // (housing logical fx .267-.417/.583-.732,
        // fy .614-.841; window fx .311-.387/.612-.688,
        // fy .655-.790). Height-based: no ultrawide
        // horizontal stretch.
        internal const float kHousMarginH = 0.20f;
        internal const float kHousTopH = 0.68f;
        internal const float kAsmK = 1.275f;
        private const float kLogAspect = 1920f / 1080f;

        // Pure: side assembly texture rect px {x,y,w,h}.
        // Texture covers logical fx 0..0.45 (left) /
        // 0.55..1.0 (right), fy 0.58..1.02; the long arm
        // runs off the screen edge, base box + short tube
        // stub stay in the bottom corner.
        internal static float[] SideAssemblyRect(
            bool primary, float w, float h, float ease)
        {
            float dy = (1f - ease) * 0.34f * h;
            float tw = 0.45f * kLogAspect * kAsmK * h;
            float th = 0.44f * kAsmK * h;
            float y = kHousTopH * h +
                (0.58f - 0.614f) * kAsmK * h + dy;
            float x = primary
                ? kHousMarginH * h -
                    0.267f * kLogAspect * kAsmK * h
                : w - kHousMarginH * h -
                    (0.732f - 0.55f) * kLogAspect * kAsmK * h;
            return new float[] { x, y, tw, th };
        }

        // Pure: gauge octagon texture rect px. Texture
        // covers logical fx 0.44..0.56, fy 0.67..0.89 at
        // scale 1 (gauge centre/size exactly as flown:
        // cy kGaugeCy, art diameter kGaugeD).
        internal static float[] GaugeAssemblyRect(
            float w, float h, float ease)
        {
            float dy = (1f - ease) * 0.34f * h;
            float tw = 0.12f * kLogAspect * h;
            float th = 0.22f * h;
            return new float[] { 0.5f * w - tw * 0.5f,
                kGaugeCy * h - th * 0.5f + dy, tw, th };
        }

        // Pure (Dec 30 contracted): monitor window rect
        // px, height-based inside the bottom housing.
        internal static float[] WindowRect(bool primary,
            float w, float h, float ease)
        {
            float dy = (1f - ease) * 0.34f * h;
            float ww = 0.076f * kLogAspect * kAsmK * h;
            float wh = 0.135f * kAsmK * h;
            float y = kHousTopH * h +
                (0.655f - 0.614f) * kAsmK * h + dy;
            float x = primary
                ? kHousMarginH * h +
                    (0.311f - 0.267f) * kLogAspect * kAsmK * h
                : w - kHousMarginH * h -
                    (0.732f - 0.612f) * kLogAspect * kAsmK * h;
            return new float[] { x, y, ww, wh };
        }

        // Pure (Dec 30 arms2): weapon icon fit inside the
        // monitor window below the label lines, aspect
        // preserved. Returns {x,y,w,h} px.
        internal static float[] IconRectInWindow(
            float[] win, float aspect, int labelLines)
        {
            if (aspect <= 0f) aspect = 1f;
            int extra = Math.Max(0, labelLines - 1);
            float boxW = win[2] * 0.86f;
            float top = win[1] + win[3] *
                (0.30f + 0.16f * extra);
            float bottom = win[1] + win[3] * 0.92f;
            float boxH = Math.Max(1f, bottom - top);
            float iw = boxW, ih = iw / aspect;
            if (ih > boxH) { ih = boxH; iw = ih * aspect; }
            float cx = win[0] + win[2] * 0.5f;
            float cy = (top + bottom) * 0.5f;
            return new float[] { cx - iw * 0.5f,
                cy - ih * 0.5f, iw, ih };
        }

        private const float kFrameMax = 9.0f;      // frame_max

        // Final-state layout, screen fractions (render proof
        // dec20-hud-render.png; same constants both places).
        internal const float kPanelW = 0.240f;     // of screen W
        internal const float kPanelH = 0.320f;     // of screen H
        internal const float kPanelTop = 0.680f;   // fy of panel top
        internal const float kPanelMargin = 0.035f;
        internal const float kGaugeD = 0.200f;     // diameter, of H
        internal const float kGaugeCy = 0.779f;    // mesh octagon centre
        internal const float kNumEnergyX = 0.440f;
        internal const float kNumShieldX = 0.560f;
        internal const float kNumSideY = 0.632f;
        internal const float kNumBurnY = 0.665f;
        // Dec 30 contracted mesh layout: see
        // SideAssemblyRect/WindowRect above (frame 9,
        // vfov 62 logical projection, height-based
        // bottom-corner placement, no cockpitbar arc).

        private static bool s_enabled;             // default OFF
        private static bool s_open;                // closed until on
        private static float s_frame;              // 0 out .. 9 final
        private static bool s_failed;              // fail-open latch
        private static bool s_seenBound;
        private static string s_boundKey;
        private static bool s_wasDying;

        private static GameObject s_driver;
        private static AudioSource s_audio;
        private static AudioClip s_clip;
        private static byte[] s_wav;
        private static Dictionary<string, Texture2D> s_textures;
        private static Texture2D s_gaugeTex;
        private static Texture2D s_asmLeftTex;  // arm+housing
        private static Texture2D s_asmRightTex; // arm+housing
        private static Texture2D s_asmGaugeTex; // octagon
        private static Texture2D s_reticleTex;
        private static int s_gaugeShield = -999;
        private static int s_gaugeEnergy = -999;
        private static int s_gaugeBurn = -999;

        // ---- pure decisions (offline-verifier driven) ----

        internal static float FrameAdvance(float frame, bool open,
            float dt)
        {
            float step = kFrameMax * Math.Max(0f, dt) / kAnimSeconds;
            frame = open ? frame + step : frame - step;
            if (frame < 0f) return 0f;
            if (frame > kFrameMax) return kFrameMax;
            return frame;
        }

        internal static bool SuppressStock(bool enabled, bool bound,
            bool open, float frame, bool failed)
        {
            return enabled && bound && !failed &&
                (open || frame > 0.01f);
        }

        internal static bool PanelsVisible(bool enabled, bool bound,
            bool open, float frame, bool failed)
        {
            return SuppressStock(enabled, bound, open, frame,
                failed) && frame > 0.01f;
        }

        // F3 decision (Dec 20 fix, verifier-driven):
        // 0 = nothing (failed, unbound/non-D3, HUD states
        // not ok), 1 = enable + open from disabled,
        // 2 = toggle open/closed while enabled.
        internal static int F3Action(bool enabled, bool bound,
            bool hudOk, bool failed)
        {
            if (failed || !bound || !hudOk)
                return 0;
            return enabled ? 2 : 1;
        }

        internal static float GaugeFraction(float value, float max)
        {
            if (max <= 0f) return 0f;
            float f = value / max;
            if (f < 0f) return 0f;
            if (f > 1f) return 1f;
            return f;
        }

        // D3 shield-ring frame (huddisplay.cpp
        // RenderHUDShieldValue): img = ceil((1-sf-0.1)*5);
        // img>=5 draws nothing (shield <10%), img<0 clamps
        // to frame 0 (full ring). Returns -1 = no ring.
        internal static int ShieldRingFrame(float shieldFrac)
        {
            float sf = GaugeFraction(shieldFrac, 1f);
            int img = (int)Math.Ceiling((1f - sf - 0.1f) * 5f);
            if (img >= 5) return -1;
            return img < 0 ? 0 : img;
        }

        // Key inventory state (pure, verifier-driven):
        // 0 = not yet picked up (grey), 1 = held (bright),
        // 2 = used / no longer valid (grey, every pass gate
        // accepting it already dropped). A held key with
        // no pass gates (L1/L3) stays held until level end.
        internal static int KeyState(bool held, int gatesTotal,
            int gatesDone)
        {
            if (!held) return 0;
            if (gatesTotal > 0 && gatesDone >= gatesTotal)
                return 2;
            return 1;
        }

        // Settle easing: 0 = panels below screen, 1 = exact
        // final state. Smoothstep over the D3 keyframe range.
        internal static float SettleEase(float frame)
        {
            float t = GaugeFraction(frame, kFrameMax);
            return t * t * (3f - 2f * t);
        }

        // Afterburner charge percent for the red centre
        // number/arc. Not unlocked = 0. Overheat cooldown
        // recovers 0->100; boost heat drains 100->0 over
        // the stock 5 s overheat budget.
        internal static int BurnCharge(bool unlocked, float heat,
            float overheatTimer)
        {
            if (!unlocked) return 0;
            float f;
            if (overheatTimer > 0f)
                f = 1f - GaugeFraction(overheatTimer, 5f);
            else
                f = 1f - GaugeFraction(heat, 5f);
            return Mathf.RoundToInt(100f * f);
        }

        // Panel text lines: wrap words to <=9 chars (D3
        // truncates CONCUSSION to CONCUSSN), max 3 lines.
        internal static List<string> PanelLines(string label)
        {
            List<string> lines = new List<string>();
            if (string.IsNullOrEmpty(label))
                return lines;
            foreach (string word in label.Split(' '))
            {
                if (word.Length == 0) continue;
                string w = word;
                if (w == "CONCUSSION") w = "CONCUSSN"; // D3 name
                else if (w.Length > 8 && !IsNumber(w))
                    w = w.Substring(0, 8);
                if (lines.Count > 0 &&
                    lines[lines.Count - 1].Length + 1 + w.Length <= 9
                    && !IsNumber(w))
                    lines[lines.Count - 1] += " " + w;
                else
                    lines.Add(w);
                if (lines.Count >= 3) break;
            }
            return lines;
        }

        private static bool IsNumber(string s)
        {
            for (int i = 0; i < s.Length; i++)
                if (s[i] < '0' || s[i] > '9') return false;
            return s.Length > 0;
        }

        // ---- state queries ----

        internal static bool Bound()
        {
            try { return D3Sidecar.Get() != null; }
            catch (Exception) { return false; }
        }

        private static bool SuppressNow()
        {
            return SuppressStock(s_enabled, Bound(), s_open,
                s_frame, s_failed);
        }

        private static bool HudStatesOk()
        {
            try
            {
                if (GameplayManager.m_gameplay_state ==
                    GameplayState.EXIT)
                    return false;
                if (!GameplayManager.ShowHud)
                    return false;
                Player player = GameManager.m_local_player;
                PlayerShip ship = GameManager.m_player_ship;
                if (player == null || ship == null)
                    return false;
                if (ship.m_dying || player.m_spectator ||
                    player.m_pregame)
                    return false;
                return true;
            }
            catch (Exception) { return false; }
        }

        // ---- transpiler gates (called from patched DrawHUD) ----

        public static void DrawPrimaryGate(UIElement ui, Vector2 pos)
        {
            if (!SuppressNow())
                ui.DrawHUDPrimaryWeapon(pos);
        }

        public static void DrawSecondaryGate(UIElement ui,
            Vector2 pos)
        {
            if (!SuppressNow())
                ui.DrawHUDSecondaryWeapon(pos);
        }

        public static void DrawArmorGate(UIElement ui, Vector2 pos)
        {
            if (!SuppressNow())
                ui.DrawHUDArmor(pos);
        }

        public static void DrawEnergyGate(UIElement ui, Vector2 pos)
        {
            if (!SuppressNow())
                ui.DrawHUDEnergyAmmo(pos);
        }

        public static void DrawReticleGate(UIElement ui,
            Vector2 pos, WeaponType weapon)
        {
            if (!SuppressNow())
                ui.DrawHUDWeaponReticle(pos, weapon);
        }

        // Dec 30 duplicate gates (transpiler-retargeted
        // DrawHUD call sites; signatures match stock
        // exactly, this-pointer first for instance
        // calls). Every gate calls the stock original
        // unless SuppressNow, so F3 closed/off is stock
        // whole. FPS is the one exception: it always
        // draws near its stock spot, raised one line
        // above the burn number, label fixed (Jason
        // Dec 30 arms, general).
        public static void DrawIndicatorsGate(UIElement ui,
            Vector2 pos)
        {
            // Boost bar duplicates the burn arc; the
            // overdrive timer rides the D3 RAPIDFIRE bar.
            if (!SuppressNow())
                ui.DrawHUDIndicators(pos);
        }

        public static void DrawFpsGate(UIElement ui,
            string s, Vector2 pos, float scale,
            StringOffset so, Color c1, float alphaMod,
            float maxWidth)
        {
            float[] p = FpsPos(pos.x, pos.y);
            ui.DrawStringSmall(s, new Vector2(p[0], p[1]),
                scale, StringOffset.LEFT, c1, alphaMod,
                maxWidth);
        }

        public static void DrawHitsGate(UIElement ui,
            string s, Vector2 pos, float scale,
            StringOffset so, Color c1, float alphaMod,
            float maxWidth)
        {
            // Centre "Hits: <shield>" duplicates the
            // gauge shield number/ring.
            if (!SuppressNow())
                ui.DrawStringSmall(s, pos, scale, so, c1,
                    alphaMod, maxWidth);
        }

        public static void DrawMiniBackdropGate(
            UIElement ui, Vector2 pos, float h,
            float middle, Color c, int lineThick)
        {
            if (!SuppressNow())
                ui.DrawOutlineBackdrop(pos, h, middle, c,
                    lineThick);
        }

        public static void DrawMiniDigitsGate(
            UIElement ui, Vector2 pos, int value,
            float scl, StringOffset offset, Color c,
            float a)
        {
            if (!SuppressNow())
                ui.DrawDigitsThree(pos, value, scl, offset,
                    c, a);
        }

        public static void DrawMiniSpriteGate(Vector2 pos,
            float w, float h, Color c, float a,
            int texIndex)
        {
            if (!SuppressNow())
                UIManager.DrawSpriteUI(pos, w, h, c, a,
                    texIndex);
        }

        // Wave E (Jason Dec 30 backlog): weapon banner
        // ungated from F3 -- the stock weapon-select
        // banner (bar + text) always draws, F3 open or
        // closed, so a weapon switch is never silent.
        // Pure decision for the harness.
        internal static bool BannerDrawn(bool f3Open)
        {
            return true;
        }

        public static void DrawBannerBarGate(Vector2 pos,
            float w, float h, float middle, Color c,
            int texIndex)
        {
            UIManager.DrawQuadBarHorizontal(pos, w, h,
                middle, c, texIndex);
        }

        public static void DrawBannerTextGate(
            UIElement ui, string s, Vector2 pos,
            float scale, StringOffset so, Color c1,
            float maxWidth)
        {
            ui.DrawStringSmallOverrideAlpha(s, pos,
                scale, so, c1, maxWidth);
        }

        // Wave E key plaques full-bleed: plaque art
        // (key_level0/builders/collectors/priests) is a
        // full-bleed card, drawn at native aspect wider
        // than the square icon slot instead of being
        // squashed into it. Pure: returns
        // {width, height} for icon slot + tex aspect.
        internal static float[] KeyPlaqueSize(
            float icon, float texAspect, bool isPlaque)
        {
            if (!isPlaque || texAspect <= 0f)
                return new float[] { icon, icon };
            // Plaque art is native square full-bleed
            // card (128x128): draw it larger than the
            // icon slot, edge-to-edge, aspect preserved
            // -- not a small icon floating in the slot.
            float h = icon * 1.35f;
            float w = h * Math.Max(0.5f,
                Math.Min(1.8f, texAspect));
            return new float[] { w, h };
        }

        internal static bool IsKeyPlaque(string texName)
        {
            return texName == "key_level0" ||
                   texName == "key_builders" ||
                   texName == "key_collectors" ||
                   texName == "key_priests";
        }

        // ---- driver tick ----

        internal static void EnsureDriver()
        {
            if (s_driver != null)
                return;
            s_driver = new GameObject("D3HudDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<D3HudDriver>();
            s_audio = s_driver.AddComponent<AudioSource>();
            s_audio.playOnAwake = false;
            s_audio.spatialBlend = 0f;
        }

        internal static void Tick()
        {
            try { TickInner(); }
            catch (Exception ex)
            {
                if (!s_failed)
                    Debug.Log(kTag + " tick failed, stock HUD " +
                        "stands (fail open): " + ex.Message);
                s_failed = true;
            }
        }

        private static void TickInner()
        {
            if (s_failed)
                return;
            // NOTE: no !s_enabled early return (Dec 20 fix).
            // The tick must hear F3 while disabled so F3 can
            // enable + open; bound/HUD-state guards below
            // keep non-D3 levels and menus untouched, and
            // SuppressStock keeps stock whole while
            // disabled/closed.
            if (!Bound())
            {
                s_boundKey = null;
                s_bossVisible = false;
                return;
            }
            UpdateBossSnapshot();
            string key = LevelKey();
            if (key != s_boundKey)
            {
                if (s_seenBound && s_open)
                    s_frame = kFrameMax; // QuickOpen, final state
                s_seenBound = true;
                s_boundKey = key;
                s_wasDying = false;
                Debug.Log(kTag + " bound level " + key +
                    " open=" + s_open + " frame=" + s_frame);
            }
            PlayerShip ship = GameManager.m_player_ship;
            bool dying = ship != null && ship.m_dying;
            if (s_wasDying && !dying && s_open)
            {
                s_frame = kFrameMax; // QuickOpen on respawn
                Debug.Log(kTag + " respawn QuickOpen final state");
            }
            s_wasDying = dying;
            if (Input.GetKeyDown(KeyCode.F3))
            {
                int act = F3Action(s_enabled, true,
                    HudStatesOk(), s_failed);
                if (act == 1)
                {
                    s_enabled = true;
                    Debug.Log(kTag + " F3 enable: D3 HUD " +
                        "opted in from default-off, settling " +
                        "to final state; F3 again closes to " +
                        "stock HUD.");
                    if (!s_open)
                        Toggle();
                }
                else if (act == 2)
                    Toggle();
            }
            s_frame = FrameAdvance(s_frame, s_open,
                Time.unscaledDeltaTime);
        }

        private static string LevelKey()
        {
            try
            {
                if (GameplayManager.Level != null)
                    return GameplayManager.Level.FileName + "|" +
                        GameplayManager.Level.FilePath;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " level key failed: " + ex.Message);
            }
            return "?";
        }

        private static void Toggle()
        {
            s_open = !s_open;
            Debug.Log(kTag + " F3 toggle open=" + s_open +
                " frame=" + s_frame);
            PlayCockpitSound();
        }

        // Explicit opt-in only (default off preserved):
        // F3 in a bound D3 level, or uConsole
        // "d3hud on|off"; no arg reports state.
        internal static void DevCommand()
        {
            try
            {
                string arg = uConsole.GetNumParameters() > 0
                    ? uConsole.GetString() : "";
                if (string.Equals(arg, "on",
                        StringComparison.OrdinalIgnoreCase))
                {
                    s_enabled = true;
                    s_failed = false;
                    EnsureDriver();
                    if (!s_open)
                        Toggle();
                    Debug.Log(kTag + " d3hud on: final-state HUD " +
                        "settling in; F3 toggles open/closed.");
                }
                else if (string.Equals(arg, "off",
                        StringComparison.OrdinalIgnoreCase))
                {
                    s_enabled = false;
                    s_open = false;
                    s_frame = 0f;
                    Debug.Log(kTag + " d3hud off; stock HUD " +
                        "stands (F3 or d3hud on re-enables).");
                }
                else
                {
                    Debug.Log(kTag + " d3hud enabled=" + s_enabled +
                        " open=" + s_open +
                        " (default off; F3 in D3 level or " +
                        "d3hud on|off)");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " d3hud command failed: " +
                    ex.Message);
            }
        }

        // ---- embedded data (real D3 art + cockpit sound) ----

        private static bool LoadData()
        {
            if (s_textures != null)
                return true;
            string resName = "GameMod.Resources.d3hud_data.bin";
            using (Stream stream = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream(resName))
            {
                if (stream == null)
                    throw new Exception("embedded resource missing: " +
                        resName);
                BinaryReader r = new BinaryReader(stream);
                string magic = new string(r.ReadChars(6));
                if (magic != "D3HUD1")
                    throw new Exception("bad d3hud magic " + magic);
                s_textures = new Dictionary<string, Texture2D>();
                List<string> texOrder = new List<string>();
                int texCount = r.ReadInt32();
                for (int i = 0; i < texCount; i++)
                {
                    string name = ReadName(r);
                    int len = r.ReadInt32();
                    byte[] png = r.ReadBytes(len);
                    Texture2D tex = new Texture2D(2, 2,
                        TextureFormat.ARGB32, false);
                    if (!ImageConversion.LoadImage(tex, png))
                    {
                        UnityEngine.Object.Destroy(tex);
                        tex = null;
                    }
                    else
                    {
                        tex.name = name;
                        tex.wrapMode = TextureWrapMode.Clamp;
                        tex.filterMode = FilterMode.Bilinear;
                    }
                    s_textures[name] = tex;
                    texOrder.Add(name);
                }
                // Cockpit submodels (Dec 30 arms2): parse
                // the real mesh, rasterize arms/framing
                // below. Format: tools/gen_d3hud_data.py.
                List<CockpitSub> subs = new List<CockpitSub>();
                int subCount = r.ReadInt32();
                for (int i = 0; i < subCount; i++)
                {
                    CockpitSub sm = new CockpitSub();
                    sm.Name = ReadName(r);
                    sm.Parent = r.ReadInt32();
                    sm.Offset = new Vector3(r.ReadSingle(),
                        r.ReadSingle(), r.ReadSingle());
                    int vc = r.ReadInt32();
                    sm.Verts = new float[vc * 3];
                    for (int j = 0; j < vc * 3; j++)
                        sm.Verts[j] = r.ReadSingle();
                    sm.Uvs = new float[vc * 2];
                    for (int j = 0; j < vc * 2; j++)
                        sm.Uvs[j] = r.ReadSingle();
                    sm.Cols = r.ReadBytes(vc * 3);
                    int tc = r.ReadInt32();
                    sm.TriTex = new int[tc];
                    for (int j = 0; j < tc; j++)
                        sm.TriTex[j] = r.ReadInt32();
                    int pc = r.ReadInt32();
                    sm.Pani = new List<float[]>();
                    for (int j = 0; j < pc; j++)
                        sm.Pani.Add(new float[] { r.ReadSingle(),
                            r.ReadSingle(), r.ReadSingle(),
                            r.ReadSingle() });
                    int rc = r.ReadInt32();
                    sm.Rani = new List<float[]>();
                    for (int j = 0; j < rc; j++)
                        sm.Rani.Add(new float[] { r.ReadSingle(),
                            r.ReadSingle(), r.ReadSingle(),
                            r.ReadSingle(), r.ReadSingle() });
                    subs.Add(sm);
                }
                int wavLen = r.ReadInt32();
                s_wav = r.ReadBytes(wavLen);
                // Rasterize BEFORE keying modifies housing
                // RGB/alpha (mesh wears pristine art).
                RasterizeAssembly(subs, texOrder);
            }
            KeyOutBackgrounds();
            Debug.Log(kTag + " data loaded: " + s_textures.Count +
                " textures, wav " + s_wav.Length + " B");
            return true;
        }

        // ---- cockpit mesh assembly (Dec 30 arms2) ----
        // Real D3 cockpit.OOF submodels from the embedded
        // bin (triangle soup, baked diffuse colours, PANI
        // positions, cumulative RANI quaternions; format
        // in tools/gen_d3hud_data.py), rasterized once at
        // load at keyframe 9 / vfov 62 into a supersampled
        // solid texture. No 2D arm sprite exists in D3:
        // arms are mesh + armtube/Cockpitbar textures.
        private class CockpitSub
        {
            public string Name;
            public int Parent;
            public Vector3 Offset;
            public float[] Verts;   // xyz triangle soup
            public float[] Uvs;     // uv per vert (bin v=1+face v)
            public byte[] Cols;     // rgb baked diffuse per vert
            public int[] TriTex;    // texture index per tri, -1 none
            public List<float[]> Pani; // t,x,y,z
            public List<float[]> Rani; // t,x,y,z,w cumulative
        }

        private static Vector3 PaniAt(CockpitSub sm, float t)
        {
            Vector3 pos = Vector3.zero;
            if (sm.Pani != null)
                foreach (float[] k in sm.Pani)
                    if (k[0] <= t)
                        pos = new Vector3(k[1], k[2], k[3]);
            return pos;
        }

        private static Quaternion RaniAt(CockpitSub sm, float t)
        {
            Quaternion q = Quaternion.identity;
            if (sm.Rani != null)
                foreach (float[] k in sm.Rani)
                    if (k[0] <= t)
                        q = new Quaternion(k[1], k[2], k[3], k[4]);
            return q;
        }

        // Bilinear sample, bin uv (v = 1 + face v), px in
        // GetPixels bottom-up order. Pure (harness-driven).
        internal static Color SampleBinUv(Color[] px, int w,
            int h, float u, float v)
        {
            if (px == null || w <= 0 || h <= 0)
                return new Color(0, 0, 0, 0);
            float fx = (u - (float)Math.Floor(u)) * (w - 1);
            float fyTop = ((1f - v) -
                (float)Math.Floor(1f - v)) * (h - 1);
            float fy = (h - 1) - fyTop; // bottom-up row
            int x0 = Mathf.Clamp((int)fx, 0, w - 1);
            int y0 = Mathf.Clamp((int)fy, 0, h - 1);
            int x1 = Math.Min(x0 + 1, w - 1);
            int y1 = Math.Min(y0 + 1, h - 1);
            float ax = fx - x0, ay = fy - y0;
            Color c00 = px[y0 * w + x0], c10 = px[y0 * w + x1];
            Color c01 = px[y1 * w + x0], c11 = px[y1 * w + x1];
            return new Color(
                (c00.r * (1 - ax) + c10.r * ax) * (1 - ay) +
                (c01.r * (1 - ax) + c11.r * ax) * ay,
                (c00.g * (1 - ax) + c10.g * ax) * (1 - ay) +
                (c01.g * (1 - ax) + c11.g * ax) * ay,
                (c00.b * (1 - ax) + c10.b * ax) * (1 - ay) +
                (c01.b * (1 - ax) + c11.b * ax) * ay,
                1f);
        }

        private static void RasterizeAssembly(
            List<CockpitSub> subs, List<string> texOrder)
        {
            try
            {
                Vector3 viewer = new Vector3(0f, 0f, 3.54f);
                foreach (CockpitSub sm in subs)
                    if (sm.Name == "viewer") viewer = sm.Offset;
                // World matrices at keyframe 9
                // (COCKPIT_COMPLETE_FRAME = frame_max, the
                // settled/contracted end pose).
                Matrix4x4[] world = new Matrix4x4[subs.Count];
                for (int i = 0; i < subs.Count; i++)
                {
                    CockpitSub sm = subs[i];
                    Matrix4x4 local = Matrix4x4.TRS(
                        sm.Offset + PaniAt(sm, kFrameMax),
                        RaniAt(sm, kFrameMax), Vector3.one);
                    world[i] = sm.Parent >= 0 &&
                        sm.Parent < i
                        ? world[sm.Parent] * local : local;
                }
                int tris = 0, drawn = 0, opaque = 0;
                s_asmLeftTex = RasterizePart(subs, texOrder,
                    world, viewer, 0, 0f, 0.45f, 0.58f, 1.02f,
                    ref tris, ref drawn, ref opaque);
                s_asmRightTex = RasterizePart(subs, texOrder,
                    world, viewer, 1, 0.55f, 1f, 0.58f, 1.02f,
                    ref tris, ref drawn, ref opaque);
                s_asmGaugeTex = RasterizePart(subs, texOrder,
                    world, viewer, 2, 0.44f, 0.56f, 0.67f,
                    0.89f, ref tris, ref drawn, ref opaque);
                if (s_asmLeftTex == null ||
                    s_asmRightTex == null ||
                    s_asmGaugeTex == null)
                    throw new Exception("part raster null");
                Debug.Log(kTag + " cockpit assembly rasterized: " +
                    drawn + " submodels, " + tris + " tris, " +
                    opaque + " opaque px, 3 parts " +
                    "(contracted bottom-corner pose, " +
                    "cockpitbar arc excluded, glass excluded)");
            }
            catch (Exception ex)
            {
                s_asmLeftTex = null;
                s_asmRightTex = null;
                s_asmGaugeTex = null;
                Debug.Log(kTag + " cockpit assembly raster failed" +
                    " (flat housing fallback): " + ex.Message);
            }
        }

        // Rasterize one assembly part into a supersampled
        // solid texture covering logical fx0..fx1,
        // fy0..fy1 of the 1920x1080 frame-9 projection.
        private static Texture2D RasterizePart(
            List<CockpitSub> subs, List<string> texOrder,
            Matrix4x4[] world, Vector3 viewer, int part,
            float fx0, float fx1, float fy0, float fy1,
            ref int tris, ref int drawn, ref int opaque)
        {
            const int LW = 1920, LH = 1080, SS = 2;
            int TW = (int)((fx1 - fx0) * LW) * SS;
            int TH = (int)((fy1 - fy0) * LH) * SS;
            int cropX = (int)(fx0 * LW) * SS;
            int cropY = (int)(fy0 * LH) * SS;
            Color[] img = new Color[TW * TH];
            float[] zbuf = new float[TW * TH];
            for (int i = 0; i < zbuf.Length; i++)
                zbuf[i] = 1e9f;
            float fy = (LH * 0.5f) /
                (float)Math.Tan(62f * 0.5f *
                    Math.PI / 180.0);
            float fx = fy;
            Dictionary<int, Color[]> texPx =
                new Dictionary<int, Color[]>();
            Dictionary<int, int[]> texDim =
                new Dictionary<int, int[]>();
            for (int si = 0; si < subs.Count; si++)
            {
                CockpitSub sm = subs[si];
                if (AssemblyPart(sm.Name) != part) continue;
                drawn++;
                Matrix4x4 m = world[si];
                int vc = sm.Verts.Length / 3;
                Vector3[] cam = new Vector3[vc];
                for (int vi = 0; vi < vc; vi++)
                {
                    Vector3 p = m.MultiplyPoint3x4(
                        new Vector3(sm.Verts[vi * 3],
                            sm.Verts[vi * 3 + 1],
                            sm.Verts[vi * 3 + 2]));
                    // Model x is left-positive.
                    cam[vi] = new Vector3(
                        -(p.x - viewer.x), p.y - viewer.y,
                        viewer.z - p.z);
                }
                for (int ti = 0; ti < sm.TriTex.Length; ti++)
                {
                    tris++;
                    int a = ti * 3, b = a + 1, c = a + 2;
                    if (cam[a].z < 0.05f || cam[b].z < 0.05f ||
                        cam[c].z < 0.05f) continue;
                    float[] sx = new float[3];
                    float[] sy = new float[3];
                    int[] idx = { a, b, c };
                    for (int j = 0; j < 3; j++)
                    {
                        sx[j] = (LW * 0.5f + fx *
                            cam[idx[j]].x / cam[idx[j]].z) * SS
                            - cropX;
                        sy[j] = (LH * 0.5f - fy *
                            cam[idx[j]].y / cam[idx[j]].z) * SS
                            - cropY;
                    }
                    float den = (sy[1] - sy[2]) *
                        (sx[0] - sx[2]) + (sx[2] - sx[1]) *
                        (sy[0] - sy[2]);
                    if (Math.Abs(den) < 1e-9f) continue;
                    int x0 = Math.Max(0, (int)Math.Floor(
                        Math.Min(sx[0], Math.Min(sx[1], sx[2]))));
                    int x1 = Math.Min(TW - 1, (int)Math.Ceiling(
                        Math.Max(sx[0], Math.Max(sx[1], sx[2]))));
                    int y0 = Math.Max(0, (int)Math.Floor(
                        Math.Min(sy[0], Math.Min(sy[1], sy[2]))));
                    int y1 = Math.Min(TH - 1, (int)Math.Ceiling(
                        Math.Max(sy[0], Math.Max(sy[1], sy[2]))));
                    int texIdx = sm.TriTex[ti];
                    Color[] tpx = null;
                    int tw = 0, th = 0;
                    if (texIdx >= 0 && texIdx < texOrder.Count)
                    {
                        if (!texPx.TryGetValue(texIdx, out tpx))
                        {
                            Texture2D tt = Tex(texOrder[texIdx]);
                            tpx = tt != null ? tt.GetPixels()
                                : null;
                            texPx[texIdx] = tpx;
                            texDim[texIdx] = tt != null
                                ? new int[] { tt.width, tt.height }
                                : new int[] { 0, 0 };
                        }
                        tw = texDim[texIdx][0];
                        th = texDim[texIdx][1];
                    }
                    for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float w0 = ((sy[1] - sy[2]) *
                            (x - sx[2]) + (sx[2] - sx[1]) *
                            (y - sy[2])) / den;
                        float w1 = ((sy[2] - sy[0]) *
                            (x - sx[2]) + (sx[0] - sx[2]) *
                            (y - sy[2])) / den;
                        float w2 = 1f - w0 - w1;
                        if (w0 < -0.001f || w1 < -0.001f ||
                            w2 < -0.001f) continue;
                        float iz = w0 / cam[a].z +
                            w1 / cam[b].z + w2 / cam[c].z;
                        if (iz <= 0f) continue;
                        float z = 1f / iz;
                        int pi = y * TW + x;
                        if (z >= zbuf[pi]) continue;
                        Color col;
                        if (tpx != null && tw > 0)
                        {
                            float u = (w0 * sm.Uvs[a * 2] /
                                cam[a].z + w1 * sm.Uvs[b * 2] /
                                cam[b].z + w2 * sm.Uvs[c * 2] /
                                cam[c].z) * z;
                            float v = (w0 * sm.Uvs[a * 2 + 1] /
                                cam[a].z + w1 *
                                sm.Uvs[b * 2 + 1] / cam[b].z +
                                w2 * sm.Uvs[c * 2 + 1] /
                                cam[c].z) * z;
                            col = SampleBinUv(tpx, tw, th, u, v);
                            float diff = sm.Cols[a * 3] / 255f;
                            col.r *= diff; col.g *= diff;
                            col.b *= diff;
                        }
                        else
                        {
                            col = new Color(
                                sm.Cols[a * 3] / 255f,
                                sm.Cols[a * 3 + 1] / 255f,
                                sm.Cols[a * 3 + 2] / 255f, 1f);
                        }
                        col.a = 1f; // solid framing/arms
                        zbuf[pi] = z;
                        // Store bottom-up for SetPixels.
                        img[(TH - 1 - y) * TW + x] = col;
                    }
                }
            }
            foreach (Color c in img)
                if (c.a > 0.99f) opaque++;
            BleedTransparentRgb(img, TW, TH);
            Texture2D tex = new Texture2D(TW, TH,
                TextureFormat.ARGB32, false);
            tex.name = "d3hud_assembly_part" + part;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels(img);
            tex.Apply(false);
            return tex;
        }

        private static string ReadName(BinaryReader r)
        {
            int len = r.ReadByte();
            return new string(r.ReadChars(len));
        }

        internal static Texture2D Tex(string name)
        {
            Texture2D tex;
            if (s_textures != null &&
                s_textures.TryGetValue(name, out tex))
                return tex;
            return null;
        }

        internal static Color[] Pixels(string name)
        {
            Texture2D tex = Tex(name);
            if (tex == null) return null;
            try { return tex.GetPixels(); }
            catch (Exception) { return null; }
        }

        private static Color Sample(Color[] px, int w, int h,
            float u, float vTop)
        {
            // vTop: 0 at image top. GetPixels row 0 is
            // bottom. Bilinear (Dec 30 arms2: nearest
            // sampling stair-stepped gauge/reticle edges).
            if (px == null || w <= 0 || h <= 0)
                return new Color(0, 0, 0, 0);
            float fx = Mathf.Clamp(u * w - 0.5f, 0f, w - 1);
            float fy = Mathf.Clamp((1f - vTop) * h - 0.5f,
                0f, h - 1);
            int x0 = (int)fx, y0 = (int)fy;
            int x1 = Math.Min(x0 + 1, w - 1);
            int y1 = Math.Min(y0 + 1, h - 1);
            float ax = fx - x0, ay = fy - y0;
            Color c00 = px[y0 * w + x0], c10 = px[y0 * w + x1];
            Color c01 = px[y1 * w + x0], c11 = px[y1 * w + x1];
            return new Color(
                (c00.r * (1 - ax) + c10.r * ax) * (1 - ay) +
                (c01.r * (1 - ax) + c11.r * ax) * ay,
                (c00.g * (1 - ax) + c10.g * ax) * (1 - ay) +
                (c01.g * (1 - ax) + c11.g * ax) * ay,
                (c00.b * (1 - ax) + c10.b * ax) * (1 - ay) +
                (c01.b * (1 - ax) + c11.b * ax) * ay,
                (c00.a * (1 - ax) + c10.a * ax) * (1 - ay) +
                (c01.a * (1 - ax) + c11.a * ax) * ay);
        }

        // ---- backdrop keying (Dec 20 opaque-square fix;
        // Dec 30 solid frame: SOLID framing, grey window)
        // The D3 bitmaps sit on 3D monitor meshes / black
        // HUD quads in D3, so the backdrop was never
        // alpha. Jason Dec 30 (photos): mounting/arms
        // ghosted, window grey -- the soft matte + whole-
        // panel HUD_ALPHA left zero opaque housing pixels.
        // Fix is a component mask, no ramp, no
        // un-matting, RGB untouched:
        //  - candidate backdrop = EXACT backdrop colour
        //    (mode 0 housing (33,41,49); the <=8 test ate
        //    quantized frame shadow, flight 3) or within
        //    8/255 of black (mode 1 icon/key);
        //  - border-connected candidate components are
        //    transparent (exterior corners / icon
        //    surround) -- outside the silhouette only;
        //  - mode 0 only: the largest enclosed candidate
        //    component, when it is at least 2% of the
        //    texture, is the screen window: grey RGB kept
        //    at alpha kWindowAlpha 192/255 (prior grey
        //    translucent look Jason liked, NOT clear;
        //    weapon label/icon draw solid inside it);
        //  - everything else is solid alpha 1: housing
        //    frame, copper arm, cables, hose, vents,
        //    enclosed shadow dots, weapon body enclosed
        //    by its glow, glow itself. No partial alpha
        //    anywhere in the framing. Opaque speckle
        //    components <4 px drop (2 exterior housing
        //    singletons); disconnected art >=4 px
        //    (hose pieces) survives.
        // Pure on Color[] (verifier-driven); returns
        // pixels made fully transparent (exterior +
        // speckle; the grey window is not counted).
        internal static int FloodKeyBackdrop(Color[] px,
            int w, int h, int mode)
        {
            if (px == null || w <= 0 || h <= 0 ||
                px.Length < w * h)
                return 0;
            float br = mode == 0 ? 33f / 255f : 0f;
            float bg = mode == 0 ? 41f / 255f : 0f;
            float bb = mode == 0 ? 49f / 255f : 0f;
            int n = w * h;
            bool[] cand = new bool[n];
            for (int i = 0; i < n; i++)
            {
                float d = Math.Max(Math.Abs(px[i].r - br),
                    Math.Max(Math.Abs(px[i].g - bg),
                        Math.Abs(px[i].b - bb)));
                cand[i] = (int)Math.Round(d * 255f) <=
                    (mode == 0 ? 0 : 8);
            }
            bool[] transp = new bool[n];
            bool[] visited = new bool[n];
            List<int> window = null;
            for (int start = 0; start < n; start++)
            {
                if (visited[start] || !cand[start]) continue;
                var comp = new List<int>();
                var q = new Queue<int>();
                bool border = false;
                visited[start] = true;
                q.Enqueue(start);
                while (q.Count > 0)
                {
                    int i = q.Dequeue();
                    comp.Add(i);
                    int x = i % w, y = i / w;
                    if (x == 0 || y == 0 || x == w - 1 ||
                        y == h - 1)
                        border = true;
                    int[] nb = { x + 1 < w ? i + 1 : -1,
                        x > 0 ? i - 1 : -1,
                        y + 1 < h ? i + w : -1,
                        y > 0 ? i - w : -1 };
                    foreach (int j in nb)
                    {
                        if (j >= 0 && !visited[j] && cand[j])
                        {
                            visited[j] = true;
                            q.Enqueue(j);
                        }
                    }
                }
                if (border)
                {
                    foreach (int i in comp) transp[i] = true;
                }
                else if (mode == 0 &&
                    (window == null ||
                     comp.Count > window.Count))
                {
                    window = comp;
                }
            }
            // Screen window: largest enclosed backdrop
            // component, big enough to be a window (the
            // real housing window is 5,743 px, ~35% of
            // the texture; shadow pockets are far under
            // 2%). Grey translucent, NOT clear: alpha
            // kWindowAlpha, RGB untouched.
            bool[] win = new bool[n];
            if (window != null && window.Count >= n / 50)
                foreach (int i in window) win[i] = true;
            // Drop opaque speckle only (<4 px components
            // of solid art; window/exterior are barriers).
            visited = new bool[n];
            for (int start = 0; start < n; start++)
            {
                if (visited[start] || transp[start] ||
                    win[start]) continue;
                var comp = new List<int>();
                var q = new Queue<int>();
                visited[start] = true;
                q.Enqueue(start);
                while (q.Count > 0)
                {
                    int i = q.Dequeue();
                    comp.Add(i);
                    int x = i % w, y = i / w;
                    int[] nb = { x + 1 < w ? i + 1 : -1,
                        x > 0 ? i - 1 : -1,
                        y + 1 < h ? i + w : -1,
                        y > 0 ? i - w : -1 };
                    foreach (int j in nb)
                    {
                        if (j >= 0 && !visited[j] &&
                            !transp[j] && !win[j])
                        {
                            visited[j] = true;
                            q.Enqueue(j);
                        }
                    }
                }
                if (comp.Count < 4)
                    foreach (int i in comp) transp[i] = true;
            }
            int keyed = 0;
            for (int i = 0; i < n; i++)
            {
                px[i].a = transp[i] ? 0f
                    : win[i] ? kWindowAlpha : 1f;
                if (transp[i]) keyed++;
            }
            return keyed;
        }

        private static float Clamp01(float v)
        {
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }

        // Dec 30: bleed solid-neighbour RGB into fully
        // transparent texels (alpha unchanged) so
        // bilinear filtering at art edges blends art
        // colour, not the backdrop/black RGB the D3
        // bitmaps carry under transparency. Multi-source
        // BFS from alpha >= 0.99. Pure (verifier-driven);
        // returns texels filled.
        internal static int BleedTransparentRgb(Color[] px,
            int w, int h)
        {
            if (px == null || w <= 0 || h <= 0 ||
                px.Length < w * h)
                return 0;
            int n = w * h;
            bool[] done = new bool[n];
            var q = new Queue<int>();
            for (int i = 0; i < n; i++)
                if (px[i].a >= 0.99f)
                {
                    done[i] = true;
                    q.Enqueue(i);
                }
            int filled = 0;
            while (q.Count > 0)
            {
                int i = q.Dequeue();
                int x = i % w, y = i / w;
                int[] nb = { x + 1 < w ? i + 1 : -1,
                    x > 0 ? i - 1 : -1,
                    y + 1 < h ? i + w : -1,
                    y > 0 ? i - w : -1 };
                foreach (int j in nb)
                {
                    if (j < 0 || done[j]) continue;
                    done[j] = true;
                    if (px[j].a <= 0.02f)
                    {
                        px[j].r = px[i].r;
                        px[j].g = px[i].g;
                        px[j].b = px[i].b;
                        filled++;
                    }
                    q.Enqueue(j);
                }
            }
            return filled;
        }

        // Opaque bounding box of an alpha plane (row 0 =
        // bottom, GetPixels order). Returns
        // {minX, minY, maxX, maxY} inclusive, or null when
        // nothing is opaque. Pure (verifier-driven).
        internal static int[] OpaqueBBox(float[] alpha, int w,
            int h)
        {
            if (alpha == null || w <= 0 || h <= 0 ||
                alpha.Length < w * h)
                return null;
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (alpha[y * w + x] > 0.01f)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
            if (maxX < 0)
                return null;
            return new int[] { minX, minY, maxX, maxY };
        }

        // Crop a keyed weapon icon to its opaque box (+1 px
        // pad) so the panel fit measures the weapon, not
        // the transparent square around it. Returns the
        // original texture when there is nothing to crop.
        private static Texture2D CropToOpaque(Texture2D tex,
            Color[] px)
        {
            int w = tex.width, h = tex.height;
            float[] alpha = new float[w * h];
            for (int i = 0; i < w * h; i++)
                alpha[i] = px[i].a;
            int[] bb = OpaqueBBox(alpha, w, h);
            if (bb == null)
                return tex;
            int x0 = Math.Max(0, bb[0] - 1);
            int y0 = Math.Max(0, bb[1] - 1);
            int x1 = Math.Min(w - 1, bb[2] + 1);
            int y1 = Math.Min(h - 1, bb[3] + 1);
            int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
            if (cw >= w && ch >= h)
                return tex;
            Color[] crop = new Color[cw * ch];
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                    crop[y * cw + x] = px[(y0 + y) * w + x0 + x];
            Texture2D cropped = new Texture2D(cw, ch,
                TextureFormat.ARGB32, false);
            cropped.name = tex.name;
            cropped.wrapMode = TextureWrapMode.Clamp;
            cropped.filterMode = FilterMode.Bilinear;
            cropped.SetPixels(crop);
            cropped.Apply(false);
            return cropped;
        }

        // Pure (Dec 30 arms2): bilinear upscale of keyed
        // art. Interior alpha stays 1 (solid), exterior 0,
        // partial alpha only within ~1 source px of the
        // silhouette -- smooth edge, no ghosting, no
        // ragged binary stair at panel size. RGB was
        // bled into transparent texels before this, so
        // edge colour is art colour, not backdrop.
        internal static Color[] SmoothUpscalePixels(
            Color[] px, int w, int h, int scale)
        {
            if (px == null || w <= 0 || h <= 0 || scale <= 1)
                return px;
            int nw = w * scale, nh = h * scale;
            Color[] outPx = new Color[nw * nh];
            for (int y = 0; y < nh; y++)
            {
                float fy = Mathf.Clamp(
                    (y + 0.5f) / scale - 0.5f, 0f, h - 1);
                int y0 = (int)fy;
                int y1 = Math.Min(y0 + 1, h - 1);
                float ay = fy - y0;
                for (int x = 0; x < nw; x++)
                {
                    float fx = Mathf.Clamp(
                        (x + 0.5f) / scale - 0.5f, 0f, w - 1);
                    int x0 = (int)fx;
                    int x1 = Math.Min(x0 + 1, w - 1);
                    float ax = fx - x0;
                    Color c00 = px[y0 * w + x0];
                    Color c10 = px[y0 * w + x1];
                    Color c01 = px[y1 * w + x0];
                    Color c11 = px[y1 * w + x1];
                    outPx[y * nw + x] = new Color(
                        (c00.r * (1 - ax) + c10.r * ax) *
                            (1 - ay) +
                        (c01.r * (1 - ax) + c11.r * ax) * ay,
                        (c00.g * (1 - ax) + c10.g * ax) *
                            (1 - ay) +
                        (c01.g * (1 - ax) + c11.g * ax) * ay,
                        (c00.b * (1 - ax) + c10.b * ax) *
                            (1 - ay) +
                        (c01.b * (1 - ax) + c11.b * ax) * ay,
                        (c00.a * (1 - ax) + c10.a * ax) *
                            (1 - ay) +
                        (c01.a * (1 - ax) + c11.a * ax) * ay);
                }
            }
            return outPx;
        }

        private static Texture2D SmoothUpscale(Texture2D tex,
            Color[] px, int scale)
        {
            Color[] up = SmoothUpscalePixels(px, tex.width,
                tex.height, scale);
            if (up == px) return tex;
            Texture2D t = new Texture2D(tex.width * scale,
                tex.height * scale, TextureFormat.ARGB32, false);
            t.name = tex.name;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            t.SetPixels(up);
            t.Apply(false);
            return t;
        }

        private static void KeyOutBackgrounds()
        {
            try
            {
                var croppedIcons =
                    new Dictionary<string, Texture2D>();
                foreach (var kv in s_textures)
                {
                    Texture2D tex = kv.Value;
                    if (tex == null) continue;
                    int mode;
                    if (kv.Key == "monitorhousing") mode = 0;
                    else if (kv.Key.StartsWith("prim") ||
                             kv.Key.StartsWith("sec") ||
                             kv.Key.StartsWith("key_")) mode = 1;
                    else mode = -1;
                    // Level0key / icon plaques are full-bleed
                    // card art, not a shape on black: keep
                    // the card (named earmark, Dec 30).
                    if (kv.Key == "key_level0" ||
                        kv.Key == "key_builders" ||
                        kv.Key == "key_collectors" ||
                        kv.Key == "key_priests")
                        mode = -1;
                    Color[] px = tex.GetPixels();
                    int keyed = mode >= 0
                        ? FloodKeyBackdrop(px, tex.width,
                            tex.height, mode)
                        : 0;
                    // Dec 30: every HUD texture (gauge/
                    // reticle binary-alpha art included)
                    // gets transparent-RGB bleed so
                    // bilinear edges do not fringe black.
                    int bled = BleedTransparentRgb(px,
                        tex.width, tex.height);
                    if (keyed > 0 || bled > 0)
                    {
                        tex.SetPixels(px);
                        tex.Apply(false);
                    }
                    if (mode >= 0)
                        Debug.Log(kTag + " backdrop keyed " +
                            kv.Key + ": " + keyed + "/" +
                            px.Length + " px transparent, " +
                            "bled " + bled);
                    // Weapon icons: crop the transparent
                    // square away (Dec 21 no-image fix).
                    // Housing/key art keep their full frame.
                    // Dec 30 arms2: smooth-upscale keyed art
                    // 3x so binary-alpha silhouettes do not
                    // stair-step at panel size (interior
                    // stays solid alpha 1).
                    if (kv.Key.StartsWith("prim") ||
                        kv.Key.StartsWith("sec"))
                    {
                        Texture2D cropped = CropToOpaque(tex, px);
                        Texture2D smooth = SmoothUpscale(cropped,
                            cropped.GetPixels(), 3);
                        croppedIcons[kv.Key] = smooth;
                        Debug.Log(kTag + " weapon icon " +
                            kv.Key + " cropped " + tex.width +
                            "x" + tex.height + " -> " +
                            smooth.width + "x" + smooth.height +
                            " smooth");
                    }
                    else if (mode >= 0)
                    {
                        croppedIcons[kv.Key] =
                            SmoothUpscale(tex, px, 3);
                    }
                }
                foreach (var kv in croppedIcons)
                    s_textures[kv.Key] = kv.Value;
            }
            catch (Exception ex)
            {
                // Fail soft: opaque art stands, HUD still draws.
                Debug.Log(kTag + " backdrop keying failed " +
                    "(opaque art stands): " + ex.Message);
            }
        }

        // ---- key/pass inventory (right strip) ----
        // D3 name -> embedded icon texture + short label.
        // Icons are the real D3 key bitmaps (keycard*.ogf
        // face art, bivouacmain.ogf, level0key.ogf PASSKEY
        // card, damkeymain/builders/collectors/priests/
        // badkey). Unmapped identities draw label-only
        // (no procedural substitute) and log once.
        private class KeyArt { public string Tex; public string Label; }
        private static readonly Dictionary<string, KeyArt>
            kKeyArt = new Dictionary<string, KeyArt>
        {
            { "Level0key", new KeyArt { Tex = "key_level0", Label = "PASSKEY" } },
            { "G-1 Security Pass", new KeyArt { Tex = "key_g1", Label = "G-1" } },
            { "Equipment Room Key", new KeyArt { Tex = "key_g1", Label = "G-1" } },
            { "R-1 Security Pass", new KeyArt { Tex = "key_r1", Label = "R-1" } },
            { "Y-1 Security Pass", new KeyArt { Tex = "key_y1", Label = "Y-1" } },
            { "X-1 Security Pass", new KeyArt { Tex = "key_x1", Label = "X-1" } },
            { "Bivouackey", new KeyArt { Tex = "key_bivouac", Label = "MAIN KEY" } },
            { "Damkey", new KeyArt { Tex = "key_dam", Label = "DAM KEY" } },
            { "Damkey-2", new KeyArt { Tex = "key_dam", Label = "DAM KEY" } },
            { "Damkey-3", new KeyArt { Tex = "key_dam", Label = "DAM KEY" } },
            { "Damkey-4", new KeyArt { Tex = "key_dam", Label = "DAM KEY" } },
            { "Builders' Icon", new KeyArt { Tex = "key_builders", Label = "BUILDERS" } },
            { "Collectors' Icon", new KeyArt { Tex = "key_collectors", Label = "COLLECTORS" } },
            { "Priest's Icon", new KeyArt { Tex = "key_priests", Label = "PRIEST'S" } },
            { "Lev1badkey", new KeyArt { Tex = "key_bad", Label = "BAD KEY" } },
        };

        internal class KeyEntry
        {
            public string Name;
            public string Label;
            public Texture2D Icon;
            public string TexName;
            public int State; // KeyState: 0 grey, 1 held, 2 used
        }

        private static List<KeyEntry> s_keyEntries =
            new List<KeyEntry>();
        private static float s_keyScanAt = -10f;
        private static string s_keyLevelKey;
        private static readonly HashSet<string> s_keyWarned =
            new HashSet<string>();

        // Level key set + held state, refreshed at most
        // twice a second. Held = placed security-key item
        // absent from the world (the afterburner/quad/pass
        // placed-vs-present rule; covers save/checkpoint
        // after pickup and thief re-drop). Used = held and
        // every ForcefieldGates pass gate accepting its
        // code has dropped.
        private static List<KeyEntry> RefreshKeys()
        {
            float now = Time.realtimeSinceStartup;
            string levelKey = LevelKey();
            if (now - s_keyScanAt < 0.5f &&
                levelKey == s_keyLevelKey)
                return s_keyEntries;
            s_keyScanAt = now;
            s_keyLevelKey = levelKey;
            var entries = new List<KeyEntry>();
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data != null)
                {
                    var present = new List<Vector3>();
                    foreach (Item item in UnityEngine.Object
                                 .FindObjectsOfType<Item>())
                    {
                        if (item != null &&
                            item.m_type == ItemType.KEY_SECURITY &&
                            item.transform != null)
                            present.Add(item.transform.position);
                    }
                    var seenNames = new HashSet<string>();
                    foreach (var rec in data.Pickups)
                    {
                        if (rec.Role != "security_key" ||
                            string.IsNullOrEmpty(rec.D3Name) ||
                            !seenNames.Add(rec.D3Name))
                            continue;
                        bool isPresent = false;
                        foreach (Vector3 pos in present)
                            if (Vector3.Distance(pos, rec.Pos) <= 2f)
                                isPresent = true;
                        int gatesTotal, gatesDone;
                        ForcefieldGates.PassGateCounts(
                            ForcefieldGates.PassCode(rec.D3Name),
                            out gatesTotal, out gatesDone);
                        KeyArt art;
                        Texture2D icon = null;
                        string label = rec.D3Name.ToUpperInvariant();
                        if (kKeyArt.TryGetValue(rec.D3Name, out art))
                        {
                            icon = Tex(art.Tex);
                            label = art.Label;
                        }
                        if (icon == null &&
                            s_keyWarned.Add(rec.D3Name))
                            Debug.Log(kTag + " key icon missing " +
                                "for '" + rec.D3Name +
                                "' (label-only strip entry; " +
                                "stage its real D3 bitmap)");
                        entries.Add(new KeyEntry
                        {
                            Name = rec.D3Name,
                            Label = label,
                            Icon = icon,
                            TexName = art != null
                                ? art.Tex : null,
                            State = KeyState(!isPresent,
                                gatesTotal, gatesDone),
                        });
                    }
                    entries.Sort((a, b) =>
                        string.Compare(a.Label, b.Label,
                            StringComparison.Ordinal));
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " key refresh failed " +
                    "(strip stands): " + ex.Message);
                return s_keyEntries;
            }
            bool changed = entries.Count != s_keyEntries.Count;
            if (!changed)
                for (int i = 0; i < entries.Count; i++)
                    if (entries[i].Name != s_keyEntries[i].Name ||
                        entries[i].State != s_keyEntries[i].State)
                        changed = true;
            if (changed)
            {
                var parts = new List<string>();
                foreach (KeyEntry e in entries)
                    parts.Add(e.Label + "=" +
                        (e.State == 1 ? "held" :
                         e.State == 2 ? "used" : "not-yet"));
                Debug.Log(kTag + " keys [" +
                    string.Join(", ", parts.ToArray()) + "]");
            }
            s_keyEntries = entries;
            return entries;
        }

        // ---- gauge texture (real arcs + ship, live fractions) ----

        // D3 gauge composite (huddisplay.cpp + hud.inf
        // layout, 640x480 coords scaled to the canvas):
        // energy arcs 64px at x265 / mirrored ending x381,
        // y394; shield ring 80px at (283,377); ship 42px
        // at (303,396); burn arc 64px at (290,365). Canvas
        // span = energy arc to arc = 116 D3 px, centre
            // x323 y417. Spent portions draw at alpha/4, D3
            // exactly. No disc/well (Dec 30): everything
            // outside the art is transparent.
        private static Texture2D GaugeTexture(int shield,
            int energy, int burn)
        {
            const int S = 256;
            if (s_gaugeTex == null)
            {
                s_gaugeTex = new Texture2D(S, S,
                    TextureFormat.ARGB32, false);
                s_gaugeTex.name = "d3hud_gauge";
                s_gaugeTex.wrapMode = TextureWrapMode.Clamp;
                s_gaugeTex.filterMode = FilterMode.Bilinear;
            }
            float sf = GaugeFraction(shield, 100f);
            float ef = GaugeFraction(energy, 100f);
            float bf = GaugeFraction(burn, 100f);
            Color[] px = new Color[S * S];
            float u = S / 116f;          // D3 px -> canvas px
            float cx = S * 0.5f, cy = S * 0.5f + 6f * u;
            // Dec 30: no procedural well disc. D3 draws
            // ship/ring/arcs at HUD alpha over the world;
            // the old 0.67-alpha disc read as an opaque
            // circle behind the ship (Jason transparency
            // complaint). Canvas starts transparent.
            // Energy: both arcs, bottom fill, spent alpha/4.
            BlitArc(px, S, "hudenergy", cx - 58f * u,
                cy - 23f * u, 64f * u, false, ef, true);
            BlitArc(px, S, "hudenergy", cx - 6f * u,
                cy - 23f * u, 64f * u, true, ef, true);
            // Burn: top arc, left fill, spent alpha/4.
            BlitArc(px, S, "hudburn", cx - 33f * u,
                cy - 52f * u, 64f * u, false, bf, false);
            // Shield ring frame around the ship.
            int frame = ShieldRingFrame(sf);
            if (frame >= 0)
                Blit(px, S, "shieldring" + frame, cx - 40f * u,
                    cy - 40f * u, 80f * u, 80f * u, false, 1f);
            // Ship centre.
            Blit(px, S, "hudship", cx - 23f * u, cy - 23f * u,
                46f * u, 46f * u, false, 1f);
            BleedTransparentRgb(px, S, S);
            s_gaugeTex.SetPixels(px);
            s_gaugeTex.Apply(false);
            return s_gaugeTex;
        }

        // Blit one gauge arc with D3 spent/fill split:
        // vertical=true fills from the bottom (energy),
        // else from the left (burn). Spent alpha/4.
        private static void BlitArc(Color[] px, int S, string name,
            float x0, float y0, float size, bool mirror,
            float frac, bool vertical)
        {
            Texture2D tex = Tex(name);
            Color[] src = Pixels(name);
            if (tex == null || src == null) return;
            int n = Mathf.RoundToInt(size);
            for (int iy = 0; iy < n; iy++)
            {
                for (int ix = 0; ix < n; ix++)
                {
                    float u = mirror ? 1f - ix / (float)n
                                     : ix / (float)n;
                    float v = iy / (float)n;
                    Color c = Sample(src, tex.width, tex.height,
                        u, v);
                    if (c.a <= 0.01f) continue;
                    bool filled = vertical
                        ? v >= 1f - frac
                        : u <= frac;
                    // Mirror arc: fill split is on v too
                    // (D3 mirrors the whole quad, split row
                    // is the same), u only flips the art.
                    if (!filled) c.a *= 0.25f;
                    Blend(px, S, Mathf.RoundToInt(x0) + ix,
                        Mathf.RoundToInt(y0) + iy, c);
                }
            }
        }

        private static void Blit(Color[] px, int S, string name,
            float x0, float y0, float w, float h, bool mirror,
            float alpha)
        {
            Texture2D tex = Tex(name);
            Color[] src = Pixels(name);
            if (tex == null || src == null) return;
            int nw = Mathf.RoundToInt(w), nh = Mathf.RoundToInt(h);
            for (int iy = 0; iy < nh; iy++)
            {
                for (int ix = 0; ix < nw; ix++)
                {
                    float u = mirror ? 1f - ix / (float)nw
                                     : ix / (float)nw;
                    Color c = Sample(src, tex.width, tex.height,
                        u, iy / (float)nh);
                    if (c.a <= 0.01f) continue;
                    c.a *= alpha;
                    Blend(px, S, Mathf.RoundToInt(x0) + ix,
                        Mathf.RoundToInt(y0) + iy, c);
                }
            }
        }

        // Alpha-over into the gauge canvas. iy is image row
        // (top = 0); canvas rows are bottom-up (GetPixels).
        private static void Blend(Color[] px, int S, int x, int iy,
            Color c)
        {
            if (x < 0 || x >= S || iy < 0 || iy >= S) return;
            int i = (S - 1 - iy) * S + x;
            Color dst = px[i];
            float a = c.a + dst.a * (1f - c.a);
            if (a <= 0.001f) { px[i] = new Color(0, 0, 0, 0); return; }
            px[i] = new Color(
                (c.r * c.a + dst.r * dst.a * (1f - c.a)) / a,
                (c.g * c.a + dst.g * dst.a * (1f - c.a)) / a,
                (c.b * c.a + dst.b * dst.a * (1f - c.a)) / a,
                a);
        }

        // ---- reticle texture (real Ret_pr1b quadrants) ----

        private static Texture2D ReticleTexture()
        {
            if (s_reticleTex != null)
                return s_reticleTex;
            const int S = 128;
            s_reticleTex = new Texture2D(S, S,
                TextureFormat.ARGB32, false);
            s_reticleTex.name = "d3hud_reticle";
            s_reticleTex.wrapMode = TextureWrapMode.Clamp;
            s_reticleTex.filterMode = FilterMode.Bilinear;
            Color[] quadPx = Pixels("retquad");
            Color[] centrePx = Pixels("retcenter");
            Texture2D qTex = Tex("retquad");
            Texture2D cTex = Tex("retcenter");
            Color[] px = new Color[S * S];
            float c = S * 0.5f;
            float qw = S * 0.34f, qh = S * 0.20f;
            for (int yb = 0; yb < S; yb++)
            {
                int iy = S - 1 - yb;
                for (int x = 0; x < S; x++)
                {
                    Color col = new Color(0, 0, 0, 0);
                    float ax = Mathf.Abs(x - c);
                    float ay = Mathf.Abs(iy - c);
                    if (ax >= 4f && ax <= 4f + qw &&
                        ay >= 2f && ay <= 2f + qh)
                    {
                        float u = (ax - 4f) / qw;   // 0 centre side
                        float v = (ay - 2f) / qh;
                        // quadrant art: blob toward centre-top;
                        // mirror by sampling u from outer edge
                        col = Sample(quadPx,
                            qTex != null ? qTex.width : 0,
                            qTex != null ? qTex.height : 0,
                            1f - u, v);
                    }
                    float cs = S * 0.30f;
                    float cu = (x - (c - cs * 0.5f)) / cs;
                    float cv = (iy - (c - cs * 0.5f)) / cs;
                    if (cu >= 0f && cu <= 1f && cv >= 0f && cv <= 1f)
                    {
                        Color centre = Sample(centrePx,
                            cTex != null ? cTex.width : 0,
                            cTex != null ? cTex.height : 0, cu, cv);
                        if (centre.a > col.a)
                            col = centre;
                    }
                    px[yb * S + x] = col;
                }
            }
            BleedTransparentRgb(px, S, S);
            s_reticleTex.SetPixels(px);
            s_reticleTex.Apply(false);
            return s_reticleTex;
        }

        // ---- cockpit sound (real CockpitSequenceTest.wav) ----

        private static void PlayCockpitSound()
        {
            try
            {
                LoadData();
                if (s_clip == null)
                    s_clip = DecodeWav(s_wav);
                if (s_clip != null && s_audio != null)
                    s_audio.PlayOneShot(s_clip);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " cockpit sound failed (named " +
                    "gap, toggle stands): " + ex.Message);
            }
        }

        private static AudioClip DecodeWav(byte[] wav)
        {
            if (wav == null || wav.Length < 44)
                return null;
            int channels = 1, rate = 22050, bits = 16;
            int dataOff = -1, dataLen = 0;
            int pos = 12;
            while (pos + 8 <= wav.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(
                    wav, pos, 4);
                int len = BitConverter.ToInt32(wav, pos + 4);
                if (id == "fmt ")
                {
                    channels = BitConverter.ToInt16(wav, pos + 10);
                    rate = BitConverter.ToInt32(wav, pos + 12);
                    bits = BitConverter.ToInt16(wav, pos + 22);
                }
                else if (id == "data")
                {
                    dataOff = pos + 8;
                    dataLen = Math.Min(len, wav.Length - dataOff);
                    break;
                }
                pos += 8 + len + (len & 1);
            }
            if (dataOff < 0 || bits != 16 || channels < 1)
                return null;
            int frames = dataLen / (2 * channels);
            float[] samples = new float[frames * channels];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = BitConverter.ToInt16(wav,
                    dataOff + i * 2) / 32768f;
            AudioClip clip = AudioClip.Create("CockpitSequenceTest",
                frames, channels, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        // ---- final-state drawing ----
        //
        // Dec 20 flight bug (Jason screenshot 14:37 CT): HUD
        // boxes were world-view tiles. Root cause, proven
        // from Assembly-CSharp IL: UIManager.url[1] is a
        // single-texture render layer. SetTexture binds
        // that layer's one material mainTexture; DrawTile
        // only writes quads/UVs into the layer mesh. Every
        // tile in the layer samples whichever texture was
        // bound LAST that frame. Our six DrawTileTex calls
        // bound six different textures (last: reticle),
        // then the RearView DrawHUD postfix -- enabled in
        // Jason's Soup profile (O_PM_REARVIEW:T) -- bound
        // its rear-camera RenderTexture, so every HUD tile
        // sampled the rear view. Stock DrawCryotubeImage
        // uses the same sequence for ONE tile/one texture;
        // a multi-texture HUD cannot live on url[1].
        //
        // Fix: bypass url[1]/DrawTile entirely. The
        // DrawHUD postfix captures a snapshot (art, labels,
        // live values, settle ease); the driver draws it
        // in OnGUI with GUI.DrawTexture, each texture
        // bound per-draw. RearView keeps url[1] to itself.
        // Snapshot goes stale after 0.25 s, so menus/pause
        // (no DrawHUD) never show a frozen HUD.

        private class HudSnapshot
        {
            public float stamp;
            public float ease;
            public Texture2D housing;
            public Texture2D asmLeft;
            public Texture2D asmRight;
            public Texture2D asmGauge;
            public Texture2D primIcon;
            public Texture2D secIcon;
            public Texture2D gauge;
            public Texture2D reticle;
            public string primLabel;
            public string secLabel;
            public int shield;
            public int energy;
            public int burn;
            public float rapidFrac;
            public List<KeyEntry> keys;
        }

        private static HudSnapshot s_snapshot;
        private static GUIStyle s_panelStyle;
        private static GUIStyle s_numberStyle;

        // Pure layout (screen fractions, verifier-driven):
        // panel rect x/y/w/h for primary (left) / secondary.
        internal static float PanelX(bool primary)
        {
            return primary ? kPanelMargin
                : 1f - kPanelMargin - kPanelW;
        }

        internal static float PanelY(float ease)
        {
            return kPanelTop + (1f - ease) * 0.34f;
        }

        internal static float GaugeCy(float ease)
        {
            return kGaugeCy + (1f - ease) * 0.34f;
        }

        internal static bool SnapshotFresh(float stamp, float now)
        {
            return now - stamp <= 0.25f;
        }

        internal static void DrawPanels(UIElement ui)
        {
            try
            {
                // Spawn the F3 listener in bound D3 levels
                // even while disabled (Dec 20 fix; cheap
                // null check once spawned). Without this
                // the first F3 could never be heard.
                if (s_driver == null && !s_failed && Bound())
                    EnsureDriver();
                if (!s_enabled || s_failed || !HudStatesOk() ||
                    !PanelsVisible(s_enabled, Bound(), s_open,
                        s_frame, s_failed))
                {
                    s_snapshot = null;
                    return;
                }
                EnsureDriver();
                LoadData();
                Player player = GameManager.m_local_player;
                PlayerShip ship = GameManager.m_player_ship;

                int shield = player != null
                    ? Mathf.RoundToInt((float)player.m_hitpoints) : 0;
                int energy = player != null
                    ? Mathf.RoundToInt((float)player.m_energy) : 0;
                int burn = BurnCharge(
                    player != null && player.m_unlock_boost,
                    ship != null ? ship.m_boost_heat : 0f,
                    ship != null ? ship.m_boost_overheat_timer : 0f);
                if (shield != s_gaugeShield ||
                    energy != s_gaugeEnergy || burn != s_gaugeBurn)
                {
                    s_gaugeShield = shield;
                    s_gaugeEnergy = energy;
                    s_gaugeBurn = burn;
                    GaugeTexture(shield, energy, burn);
                }

                Texture2D primIcon;
                string primLabel;
                PanelArt(true, player, out primIcon, out primLabel);
                Texture2D secIcon;
                string secLabel;
                PanelArt(false, player, out secIcon, out secLabel);

                s_snapshot = new HudSnapshot
                {
                    stamp = Time.realtimeSinceStartup,
                    ease = SettleEase(s_frame),
                    housing = Tex("monitorhousing"),
                    asmLeft = s_asmLeftTex,
                    asmRight = s_asmRightTex,
                    asmGauge = s_asmGaugeTex,
                    primIcon = primIcon,
                    secIcon = secIcon,
                    gauge = s_gaugeTex,
                    reticle = D3Reticle.Texture(),
                    primLabel = primLabel,
                    secLabel = secLabel,
                    shield = shield,
                    energy = energy,
                    burn = burn,
                    rapidFrac = RapidFrac(
                        player != null
                            ? (float)player.m_timer_rapid
                            : 0f,
                        Player.TEMP_POWER_TIMER),
                    keys = RefreshKeys(),
                };
                LogValues(shield, energy, burn);
            }
            catch (Exception ex)
            {
                s_failed = true;
                s_snapshot = null;
                Debug.Log(kTag + " panel snapshot failed, stock " +
                    "HUD stands (fail open): " + ex);
            }
        }

        private static float s_valueLogAt = -10f;
        private static void LogValues(int shield, int energy,
            int burn)
        {
            float now = Time.realtimeSinceStartup;
            if (now - s_valueLogAt < 5f) return;
            s_valueLogAt = now;
            Debug.Log(kTag + " values shield=" + shield +
                " energy=" + energy + " burn=" + burn +
                " ringFrame=" +
                ShieldRingFrame(GaugeFraction(shield, 100f)));
        }

        private static string s_lastPrimIconLog;
        private static string s_lastSecIconLog;

        private static void LogIconChoice(bool primary,
            Texture2D icon, string label)
        {
            string msg = (icon != null
                ? icon.name + " " + icon.width + "x" + icon.height
                : "none") + " label=" + (label ?? "");
            if (primary)
            {
                if (msg == s_lastPrimIconLog) return;
                s_lastPrimIconLog = msg;
            }
            else
            {
                if (msg == s_lastSecIconLog) return;
                s_lastSecIconLog = msg;
            }
            Debug.Log(kTag + " weapon icon " +
                (primary ? "primary " : "secondary ") + msg);
        }

        private static void PanelArt(bool primary, Player player,
            out Texture2D icon, out string label)
        {
            if (primary)
            {
                int sel = PlayerWeapons.IsActive
                    ? PlayerWeapons.Selected : 0;
                label = PlayerWeapons.HudName();
                if (label == null && player != null)
                    label = player.CurrentWeaponName;
                // Super Laser wears the yellow D3 icon (prim5)
                if (sel == 0 && label != null &&
                    label.StartsWith("SUPER LASER"))
                    sel = 5;
                icon = Tex("prim" + sel);
                LogIconChoice(true, icon, label);
            }
            else
            {
                int sel = PlayerSecondaries.IsActive
                    ? PlayerSecondaries.Selected : -1;
                icon = sel >= 0 ? Tex("sec" + sel) : null;
                if (icon == null && sel >= 0)
                    icon = PlayerSecondaries.HudArt(sel);
                label = PlayerSecondaries.HudName();
                if (label == null && player != null)
                    label = player.CurrentMissileName;
                LogIconChoice(false, icon, label);
            }
        }

        // Driver OnGUI: per-draw texture binding, no url[1].
        // Dec 30: boss bar draws independent of the F3
        // panel snapshot (visible in stock HUD too, like
        // stock reactor HP); panels need a fresh snapshot.
        internal static void DrawGui()
        {
            if (s_failed)
                return;
            if (Event.current == null ||
                Event.current.type != EventType.Repaint)
                return;
            float W = Screen.width;
            float H = Screen.height;
            if (W <= 0f || H <= 0f)
                return;
            EnsureStyles(H);
            Color prev = GUI.color;
            try
            {
                HudSnapshot s = s_snapshot;
                if (s != null && SnapshotFresh(s.stamp,
                        Time.realtimeSinceStartup))
                    DrawPanelsGui(s, W, H);
                DrawBossBar(W, H);
            }
            catch (Exception ex)
            {
                s_failed = true;
                s_snapshot = null;
                Debug.Log(kTag + " OnGUI draw failed, stock " +
                    "HUD stands (fail open): " + ex);
            }
            finally
            {
                GUI.color = prev;
            }
        }

        private static void DrawPanelsGui(HudSnapshot s,
            float W, float H)
        {
            Color prev = GUI.color;
            try
            {
                float hudA0 = PanelAlpha(s.ease);
                if (s.asmLeft != null && s.asmRight != null &&
                    s.asmGauge != null)
                {
                    // Dec 30 contracted mesh HUD: grey
                    // windows first (only translucent
                    // part), solid assembly parts over
                    // them, labels/icons solid inside.
                    foreach (bool primary in
                        new bool[] { true, false })
                    {
                        float[] win = WindowRect(primary,
                            W, H, s.ease);
                        GUI.color = new Color(33f / 255f,
                            41f / 255f, 49f / 255f,
                            kWindowAlpha * hudA0);
                        GUI.DrawTexture(new Rect(win[0],
                            win[1], win[2], win[3]),
                            Texture2D.whiteTexture);
                    }
                    GUI.color = new Color(1f, 1f, 1f, hudA0);
                    float[] al = SideAssemblyRect(true, W, H,
                        s.ease);
                    GUI.DrawTexture(new Rect(al[0], al[1],
                        al[2], al[3]), s.asmLeft);
                    float[] ar = SideAssemblyRect(false, W, H,
                        s.ease);
                    GUI.DrawTexture(new Rect(ar[0], ar[1],
                        ar[2], ar[3]), s.asmRight);
                    float[] ag = GaugeAssemblyRect(W, H,
                        s.ease);
                    GUI.DrawTexture(new Rect(ag[0], ag[1],
                        ag[2], ag[3]), s.asmGauge);
                    GUI.color = prev;
                    DrawPanelGuiMesh(s, true, W, H);
                    DrawPanelGuiMesh(s, false, W, H);
                }
                else
                {
                    // Fail-soft flat sprite fallback.
                    DrawPanelGui(s, true, W, H);
                    DrawPanelGui(s, false, W, H);
                }

                float gd = kGaugeD * H;
                float gcy = GaugeCy(s.ease) * H;
                float hudA = PanelAlpha(s.ease);
                if (s.gauge != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, hudA);
                    GUI.DrawTexture(new Rect(0.5f * W - gd * 0.5f,
                        gcy - gd * 0.5f, gd, gd), s.gauge);
                    GUI.color = prev;
                }

                float dy = (1f - s.ease) * 0.34f;
                DrawNumber(s.energy.ToString(), kNumEnergyX,
                    kNumSideY + dy, W, H,
                    new Color(1f, 0.75f, 0.15f, hudA));
                DrawNumber(s.shield.ToString(), kNumShieldX,
                    kNumSideY + dy, W, H,
                    new Color(0.8f, 0.85f, 0.95f, hudA));
                DrawNumber(s.burn.ToString(), 0.5f,
                    kNumBurnY + dy, W, H,
                    new Color(1f, 0.25f, 0.2f, hudA));
                DrawRapidBar(s, W, H, hudA);

                // D3 reticle geometry (hud.cpp:1868): 64x32
                // elements in 640x480 HUD space, centre
                // +6px down. Dec 21 2026 element reticle
                // replaces the Dec 20 static approximation.
                if (s.reticle != null)
                {
                    float rw = 0.10f * W;
                    float rh = 32f / 480f * H;
                    GUI.color = new Color(1f, 1f, 1f, s.ease);
                    GUI.DrawTexture(new Rect(
                        0.5f * W - rw * 0.5f,
                        0.5f * H + 6f / 480f * H - rh * 0.5f,
                        rw, rh), s.reticle);
                    GUI.color = prev;
                }
                DrawKeyStrip(s, W, H);
            }
            finally
            {
                GUI.color = prev;
            }
        }

        // Dec 30: overdrive/rapidfire timer preserved in
        // the D3 HUD (stock Indicators gated while F3
        // open). Thin bar + label above the gauge
        // numbers, only while the timer runs.
        private static void DrawRapidBar(HudSnapshot s,
            float W, float H, float hudA)
        {
            if (s.rapidFrac <= 0.01f)
                return;
            float bw = 0.18f * W;
            float bx = 0.5f * W - bw * 0.5f;
            float by = (0.590f + (1f - s.ease) * 0.34f) * H;
            float bh = Math.Max(6f, 0.012f * H);
            Color prev = GUI.color;
            GUI.color = new Color(0.05f, 0.08f, 0.10f,
                0.65f * hudA);
            GUI.DrawTexture(new Rect(bx, by, bw, bh),
                Texture2D.whiteTexture);
            GUI.color = new Color(1f, 0.55f, 0.10f, hudA);
            GUI.DrawTexture(new Rect(bx, by,
                bw * s.rapidFrac, bh),
                Texture2D.whiteTexture);
            s_panelStyle.normal.textColor =
                new Color(1f, 0.65f, 0.20f, hudA);
            GUI.Label(new Rect(bx, by - 0.034f * H, bw,
                0.032f * H), "RAPIDFIRE", s_panelStyle);
            GUI.color = prev;
        }

        // ---- boss health bar (Dec 30, Jason) ----
        // State truth: D3Reactors.BossBarSnapshot (boss-
        // class anim-guard entity, store shields). Bar
        // shows in intro/combat/revive phases regardless
        // of F3; revive max is the revived pool (20),
        // not stale initial. Hides idle/dead/unbound/
        // stale. Top-centre, clear of centre reticle
        // and the XP/score stack.
        private static bool s_bossVisible;
        private static string s_bossLabel;
        private static float s_bossCur;
        private static float s_bossMax;
        private static float s_bossFrac;
        private static float s_bossStamp;
        private static bool s_bossFailed;

        private static void UpdateBossSnapshot()
        {
            if (s_bossFailed)
                return;
            try
            {
                string label;
                float cur, max, frac;
                bool vis = D3Reactors.BossBarSnapshot(
                    out label, out cur, out max, out frac);
                s_bossVisible = vis;
                if (vis)
                {
                    s_bossLabel = label;
                    s_bossCur = cur;
                    s_bossMax = max;
                    s_bossFrac = frac;
                    s_bossStamp = Time.realtimeSinceStartup;
                }
            }
            catch (Exception ex)
            {
                s_bossFailed = true;
                s_bossVisible = false;
                Debug.Log(kTag + " boss bar failed (hidden, " +
                    "fail open): " + ex.Message);
            }
        }

        private static void DrawBossBar(float W, float H)
        {
            if (!s_bossVisible ||
                !SnapshotFresh(s_bossStamp,
                    Time.realtimeSinceStartup))
                return;
            float[] r = BossBarRect(W, H);
            float hudA = 1f; // solid (Dec 30 arms)
            Color prev = GUI.color;
            // Housing-dark frame, dark well, red fill,
            // solid like the rest of the HUD (Dec 30).
            GUI.color = new Color(0.13f, 0.16f, 0.19f,
                hudA);
            GUI.DrawTexture(new Rect(r[0] - 3f, r[1] - 3f,
                r[2] + 6f, r[3] + 6f),
                Texture2D.whiteTexture);
            GUI.color = new Color(0.04f, 0.04f, 0.07f,
                0.80f * hudA);
            GUI.DrawTexture(new Rect(r[0], r[1], r[2],
                r[3]), Texture2D.whiteTexture);
            Color fill = Color.Lerp(
                new Color(0.90f, 0.12f, 0.08f),
                new Color(0.95f, 0.50f, 0.10f),
                s_bossFrac);
            fill.a = hudA;
            GUI.color = fill;
            GUI.DrawTexture(new Rect(r[0], r[1],
                r[2] * s_bossFrac, r[3]),
                Texture2D.whiteTexture);
            s_panelStyle.normal.textColor =
                new Color(0.15f, 1f, 0.35f, hudA);
            string text = (s_bossLabel ?? "BOSS") + "  " +
                Mathf.CeilToInt(Math.Max(0f, s_bossCur)) +
                " / " +
                Mathf.CeilToInt(Math.Max(0f, s_bossMax));
            GUI.Label(new Rect(r[0], r[1] - 0.038f * H,
                r[2], 0.034f * H), text, s_panelStyle);
            GUI.color = prev;
        }

        // Right-side key/pass inventory: small real D3 key
        // icons, grey before pickup, bright held, grey +
        // USED when no longer valid. Fades with settle ease.
        private static void DrawKeyStrip(HudSnapshot s, float W,
            float H)
        {
            if (s.keys == null || s.keys.Count == 0) return;
            float icon = 0.075f * H;
            float x = W - icon - 0.018f * W;
            float y = 0.16f * H;
            float step = icon + 0.038f * H;
            Color prev = GUI.color;
            foreach (KeyEntry e in s.keys)
            {
                if (e.Icon != null)
                {
                    GUI.color = e.State == 1
                        ? new Color(1f, 1f, 1f, s.ease)
                        : e.State == 2
                            ? new Color(0.55f, 0.55f, 0.55f,
                                0.85f * s.ease)
                            : new Color(0.42f, 0.42f, 0.42f,
                                0.55f * s.ease);
                    float aspect = e.Icon.height > 0
                        ? (float)e.Icon.width /
                          e.Icon.height : 1f;
                    float[] sz = KeyPlaqueSize(icon,
                        aspect, IsKeyPlaque(e.TexName));
                    GUI.DrawTexture(new Rect(
                        x + icon - sz[0], y, sz[0], sz[1]),
                        e.Icon);
                }
                s_panelStyle.normal.textColor = e.State == 1
                    ? new Color(0.15f, 1f, 0.35f, s.ease)
                    : new Color(0.65f, 0.65f, 0.65f,
                        0.8f * s.ease);
                string label = e.State == 2
                    ? e.Label + " USED" : e.Label;
                GUI.Label(new Rect(x - icon * 0.5f, y + icon,
                    icon * 2f, 0.032f * H), label, s_panelStyle);
                y += step;
            }
            GUI.color = prev;
        }

        private static void EnsureStyles(float H)
        {
            int panelSize = Mathf.Max(10,
                Mathf.RoundToInt(H * 0.030f));
            int numberSize = Mathf.Max(10,
                Mathf.RoundToInt(H * 0.026f));
            if (s_panelStyle == null)
            {
                s_panelStyle = new GUIStyle(GUI.skin.label);
                s_panelStyle.alignment = TextAnchor.MiddleCenter;
                s_panelStyle.fontStyle = FontStyle.Bold;
            }
            if (s_numberStyle == null)
            {
                s_numberStyle = new GUIStyle(GUI.skin.label);
                s_numberStyle.alignment = TextAnchor.MiddleCenter;
                s_numberStyle.fontStyle = FontStyle.Bold;
            }
            s_panelStyle.fontSize = panelSize;
            s_numberStyle.fontSize = numberSize;
        }

        private static void DrawNumber(string text, float fx,
            float fy, float W, float H, Color col)
        {
            float w = 0.10f * W;
            float h = 0.045f * H;
            s_numberStyle.normal.textColor = col;
            GUI.Label(new Rect(fx * W - w * 0.5f,
                fy * H - h * 0.5f, w, h), text, s_numberStyle);
        }

        // Weapon icon fit inside the housing window, below
        // the label lines, aspect preserved, centred in
        // the remaining window box. Pure layout
        // (verifier-driven); returns {x, y, w, h} px.
        // Window: centre 0.565 of panel width (measured
        // from the flipped housing art), box width 0.49 of
        // panel width, top below the label block (first
        // line centred at 0.20 of panel height, each extra
        // line 0.11 lower), bottom at 0.84 of panel height
        // (above the bottom sill the old strip sat on).
        internal static float[] WeaponIconRect(float px,
            float py, float pw, float ph, float aspect,
            int labelLines)
        {
            if (aspect <= 0f)
                aspect = 1f;
            int extra = Math.Max(0, labelLines - 1);
            float boxW = pw * 0.49f;
            float top = py + ph * (0.30f + 0.11f * extra);
            float bottom = py + ph * 0.84f;
            float boxH = Math.Max(1f, bottom - top);
            float w = boxW;
            float h = w / aspect;
            if (h > boxH)
            {
                h = boxH;
                w = h * aspect;
            }
            float cx = px + pw * 0.565f;
            float cy = (top + bottom) * 0.5f;
            return new float[] { cx - w * 0.5f, cy - h * 0.5f,
                w, h };
        }

        // Dec 30 arms2: label + weapon icon solid inside
        // the mesh monitor window (grey window and solid
        // framing drawn in DrawPanelsGui).
        private static void DrawPanelGuiMesh(HudSnapshot s,
            bool primary, float W, float H)
        {
            float[] win = WindowRect(primary, W, H, s.ease);
            Texture2D icon = primary ? s.primIcon : s.secIcon;
            string label = primary ? s.primLabel : s.secLabel;
            Color prev = GUI.color;
            float hudA = PanelAlpha(s.ease);
            List<string> lines = PanelLines(
                label != null ? label.ToUpperInvariant() : "");
            int oldSize = s_panelStyle.fontSize;
            s_panelStyle.fontSize = Math.Max(10,
                Mathf.RoundToInt(Math.Min(H * 0.030f,
                    win[2] * 0.17f)));
            s_panelStyle.normal.textColor =
                new Color(0.15f, 1f, 0.35f, hudA);
            for (int i = 0; i < lines.Count; i++)
            {
                float lh = win[3] * 0.16f;
                GUI.Label(new Rect(win[0],
                    win[1] + win[3] * 0.06f + i * lh,
                    win[2], lh), lines[i], s_panelStyle);
            }
            s_panelStyle.fontSize = oldSize;
            if (icon != null && icon.width > 0 &&
                icon.height > 0)
            {
                float[] r = IconRectInWindow(win,
                    (float)icon.width / icon.height,
                    lines.Count);
                GUI.color = new Color(1f, 1f, 1f, hudA);
                GUI.DrawTexture(new Rect(r[0], r[1], r[2],
                    r[3]), icon);
            }
            GUI.color = prev;
        }

        private static void DrawPanelGui(HudSnapshot s,
            bool primary, float W, float H)
        {
            float pw = kPanelW * W;
            float ph = kPanelH * H;
            float px = PanelX(primary) * W;
            float py = PanelY(s.ease) * H;
            // Housing art is mirrored vs the D3 final state
            // (hose must sit on the right, window
            // centre-left, both panels; Dec 20 flip).
            // Icons/gauge/reticle are not flipped.
            // Dec 30 solid frame: framing/icon/label SOLID at
            // settle; only the screen window is grey
            // translucent (kWindowAlpha in FloodKeyBackdrop),
            // so the world dims through the window around
            // the weapon readout, never through the mounting.
            Color prev = GUI.color;
            float hudA = PanelAlpha(s.ease);
            GUI.color = new Color(1f, 1f, 1f, hudA);
            if (s.housing != null)
                GUI.DrawTextureWithTexCoords(
                    new Rect(px, py, pw, ph), s.housing,
                    new Rect(1f, 0f, -1f, 1f), true);

            Texture2D icon = primary ? s.primIcon : s.secIcon;
            string label = primary ? s.primLabel : s.secLabel;
            // Screen window inside the flipped housing:
            // measured from the art (render proof Dec 20):
            // window spans ~0.30..0.83 of panel width,
            // centre 0.565. Hose sits on the right.
            float sw = pw * 0.50f;
            float screenCx = px + pw * 0.565f;
            float topY = py + ph * 0.20f;
            List<string> lines = PanelLines(
                label != null ? label.ToUpperInvariant() : "");
            s_panelStyle.normal.textColor =
                new Color(0.15f, 1f, 0.35f, hudA);
            for (int i = 0; i < lines.Count; i++)
            {
                float lh = ph * 0.11f;
                GUI.Label(new Rect(screenCx - sw * 0.5f,
                    topY + i * lh - lh * 0.5f, sw, lh),
                    lines[i], s_panelStyle);
            }
            if (icon != null && icon.width > 0 &&
                icon.height > 0)
            {
                // Cropped weapon art, aspect-preserved in
                // the window below the label (Dec 21 fix;
                // the old 0.42-aspect strip at 84% panel
                // height squashed the gun onto the sill).
                float[] r = WeaponIconRect(px, py, pw, ph,
                    (float)icon.width / icon.height,
                    lines.Count);
                GUI.DrawTexture(new Rect(r[0], r[1], r[2],
                    r[3]), icon);
            }
            GUI.color = prev;
        }
    }

    public class D3HudDriver : MonoBehaviour
    {
        private void Update()
        {
            D3Hud.Tick();
        }

        private void OnGUI()
        {
            D3Hud.DrawGui();
        }
    }

    [HarmonyPatch(typeof(UIElement), "DrawHUD")]
    class D3Hud_UIElement_DrawHUD
    {
        // Retarget stock HUD callvirts to gates. Stack
        // trace: Debugging Prefix / FrameTime Transpiler /
        // HUDVelocity Postfix / RearView Postfix (url[1]
        // rear tile); our snapshot+OnGUI draw shares no
        // render layer with RearView. FrameTime only
        // rewrites FPS calc.
        // Dec 30: 18 retargets proven on DrawHUD IL --
        // 5 panel/armor/energy/reticle gates, Indicators
        // (boost duplicate; overdrive -> RAPIDFIRE bar),
        // FPS string (stock spot raised, label fixed),
        // (shield duplicate), 8 inline mini-bar draws
        // (2 backdrop + 3 digits + 3 sprite; every such
        // call in DrawHUD is the +/-200 mini-bar block),
        // 2 weapon-select banner draws (bar identified
        // by WEAPON_SELECT_NAME load within 32 instrs).
        // Unique stock draws (messages, lock, missile
        // reticle, damage indicators, wheels, reactor,
        // cores, hologuide, XP/score) are untouched.
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> codes)
        {
            var list = new List<CodeInstruction>(codes);
            int gated = 0;
            string pending = null;
            for (int i = 0; i < list.Count; i++)
            {
                CodeInstruction code = list[i];
                if (code.opcode == OpCodes.Ldstr)
                {
                    string str = code.operand as string;
                    if (str == "FPS: " || str == "Hits: ")
                        pending = str;
                    continue;
                }
                MethodInfo mi = code.operand as MethodInfo;
                if (mi == null ||
                    (code.opcode != OpCodes.Callvirt &&
                     code.opcode != OpCodes.Call))
                    continue;
                string gate = null;
                if (mi.DeclaringType == typeof(UIElement))
                {
                    if (mi.Name == "DrawHUDPrimaryWeapon")
                        gate = "DrawPrimaryGate";
                    else if (mi.Name ==
                        "DrawHUDSecondaryWeapon")
                        gate = "DrawSecondaryGate";
                    else if (mi.Name == "DrawHUDArmor")
                        gate = "DrawArmorGate";
                    else if (mi.Name == "DrawHUDEnergyAmmo")
                        gate = "DrawEnergyGate";
                    else if (mi.Name ==
                        "DrawHUDWeaponReticle")
                        gate = "DrawReticleGate";
                    else if (mi.Name == "DrawHUDIndicators")
                        gate = "DrawIndicatorsGate";
                    else if (mi.Name == "DrawOutlineBackdrop")
                        gate = "DrawMiniBackdropGate";
                    else if (mi.Name == "DrawDigitsThree")
                        gate = "DrawMiniDigitsGate";
                    else if (mi.Name ==
                        "DrawStringSmallOverrideAlpha")
                        gate = "DrawBannerTextGate";
                    else if (mi.Name == "DrawStringSmall" &&
                        pending == "FPS: ")
                        gate = "DrawFpsGate";
                    else if (mi.Name == "DrawStringSmall" &&
                        pending == "Hits: ")
                        gate = "DrawHitsGate";
                }
                else if (mi.DeclaringType ==
                    typeof(UIManager))
                {
                    if (mi.Name == "DrawSpriteUI")
                        gate = "DrawMiniSpriteGate";
                    else if (mi.Name ==
                        "DrawQuadBarHorizontal" &&
                        BannerBarAhead(list, i))
                        gate = "DrawBannerBarGate";
                }
                if (gate != null)
                {
                    gated++;
                    if (gate == "DrawFpsGate" ||
                        gate == "DrawHitsGate")
                        pending = null;
                    list[i] = new CodeInstruction(
                        OpCodes.Call, AccessTools.Method(
                            typeof(D3Hud), gate))
                    {
                        labels = code.labels,
                        blocks = code.blocks,
                    };
                }
            }
            if (gated != 18)
                Debug.Log("[D3Hud] transpiler gated " +
                    gated + " stock HUD calls (expected " +
                    "18); missed duplicates may stand, " +
                    "FPS may stay centre.");
            else
                Debug.Log("[D3Hud] transpiler gated 18 " +
                    "stock HUD calls (5 panels, indicators, " +
                    "FPS raised/fixed, Hits, 8 mini-bar, " +
                    "2 banner).");
            return list;
        }

        // Banner bar = the DrawQuadBarHorizontal whose
        // following instructions load WEAPON_SELECT_NAME
        // (lock/reactor/cores/guidebot bars do not).
        private static bool BannerBarAhead(
            List<CodeInstruction> list, int i)
        {
            for (int j = i + 1;
                 j < list.Count && j <= i + 32; j++)
            {
                FieldInfo fi =
                    list[j].operand as FieldInfo;
                if (fi != null &&
                    fi.Name == "WEAPON_SELECT_NAME")
                    return true;
            }
            return false;
        }

        static void Postfix(UIElement __instance)
        {
            D3Hud.DrawPanels(__instance);
        }
    }
}
