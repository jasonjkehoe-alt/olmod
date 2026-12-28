using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // Texture Motion Step 1 (Nov 20, 2026): EnergyCenter1 scrolling alone.
    // The D3 energy-center panel is a scrolling texture (table.gam:
    // slide_u=0, slide_v=1.0, speed=1.0) but the converter emits it as a
    // static image, so in Overload the panel sits frozen as a yellow
    // barcode. This manager scrolls it per frame, the way D3 does.
    //
    // Step 2 (Nov 21, 2026): general scrolling - EVERY scrolling texture
    // in the level, not just EnergyCenter1. The data file lists one entry
    // per texture (name;slide_u;slide_v;speed) and Scan() matches each
    // entry against the materials in the scene, so each texture scrolls
    // at its own table.gam rate. L1: datascroll (0,1), energycenter1
    // (0,1), pillar (0,-0.2). The per-texture mask decision is in
    // BuildEmissionMask (below): EnergyCenter1 keeps its mask; the
    // others scroll + glow unmasked unless their pixels support a mask.
    //
    // Data: <level>-texturemotion.txt, built by the converter from
    // table.gam (one entry per texture: name;slide_u;slide_v;speed).
    // Loaded by DataReader.GetTextureMotionData (PresetData.cs) — same
    // pattern as GetRobotData, but ALSO tries the BARE filename, because
    // the zip lookup (Mission.LoadAddonData -> ZipFile[filepath]) does an
    // exact name match and a full Windows path NEVER matches a bare zip
    // entry (proven Nov 20 by indexing the real deployed mission zip with
    // the game's own DotNetZip.dll: full-path -> NULL, bare -> FOUND).
    // The full-path tries cover the loose case (ZipPath == null ->
    // FindAddonFile reads the loose file next to the .sp); the bare tries
    // cover the zip case. GetRobotData/GetProjData have the same zip-case
    // bug — fixing them is a separate decision (it would change the
    // robotdata loading the Goblin diagnosis is still investigating);
    // this job fixes the loader ONLY for texturemotion.txt.
    //
    // Hook: postfix on GameplayManager.StartLevel. By then the level is
    // fully loaded and the renderers/materials exist. The postfix loads
    // the data, scans the scene for materials whose mainTexture.name
    // matches an entry (case-insensitive), and creates a manager
    // GameObject whose Update() advances mainTextureOffset by
    // (slide_u, slide_v) * time. The manager is NOT DontDestroyOnLoad —
    // it dies with the scene, and a fresh one is created on the next
    // StartLevel. If a manager already exists (StartLevel called twice
    // in one scene), the old one is destroyed first, so the scan is
    // idempotent.
    //
    // Materials: per-renderer instances, NOT the shared material — the
    // level materials are stock poc materials shared across levels, and
    // scrolling a sharedMaterial would leave a shifted offset behind for
    // the next level. Per-renderer instances die with the scene. The list
    // is captured ONCE at scan time; Update() only touches the stored
    // Material references (never re-queries materials, which would
    // instantiate a new copy per frame).
    //
    // Scan scope (FIX Nov 21 — see Scan): the scan READS
    // renderer.sharedMaterials only (no instantiation). It instantiates
    // ONLY a material whose texture matches an entry, by hand
    // (new Material), installed via sharedMaterials with the stock name
    // preserved — every other renderer in the scene is left exactly as
    // loaded. The old code read renderer.materials on EVERY renderer,
    // which instantiated a copy of every material in the level and
    // renamed each "X (Instance)" — that silently broke Overload's own
    // exact-name glow-material swaps (PropEmLight, TimedSwitch, etc.),
    // which is what broke the Falcon and the key room (bisect Nov 21).
    //
    // Emission: only _MainTex is scrolled, unless the material's
    // _EmissionMap is the SAME texture object as _MainTex (datapani /
    // bright antennas in Step 3) — then its offset is scrolled too.
    // EnergyCenter1's _EmissionMap is black (__d3_black_clear), so Step 1
    // scrolled _MainTex only — and the panel rendered dull (lit only by
    // the room), not glowing.
    //
    // Glow (Step 1b, Nov 20): the panel is an energy center — it must
    // GLOW bright yellow. Standard-shader emission is _EmissionColor x
    // _EmissionMap, so setting the color alone would emit black x color
    // = black. Scan() therefore ALSO repoints _EmissionMap at _MainTex
    // (the barcode itself): the yellow bars emit, the dark bars stay
    // dark, and because _EmissionMap is now _MainTex, scrollEmission
    // goes true and the glow scrolls in sync with the albedo. The color
    // is (1.0, 0.75, 0.125) — warm yellow, at room-light level.
    // Set ONCE in Scan() at level start, never per frame. Scoping is the
    // same as the scroll: per-renderer material instances matched by
    // texture name, so other om_signs_01a signs are untouched.
    //
    // Emission mask (glow mask, Nov 21; INVERTED Nov 21 fix): at 1.5
    // the glow washes out the scrolling animation - the bright bar
    // cores clip to white under the HDR glow color and bloom into the
    // gaps, so the bars read as one uniform glowing slab. The mask is
    // derived at level start from the albedo's own pixels
    // (BuildEmissionMask): white only on the BRIGHT bar cores
    // (brightness >= threshold), black on the dim troughs and the
    // black field. _EmissionMap then points at the mask instead of
    // the albedo, so only the cores emit and the scrolling stays
    // readable. (The first mask version used a band-pass [100,450)
    // that made the DIM troughs glow and the bright cores not glow -
    // that INVERTED the contrast and the panel still read as a solid
    // yellow strip. Flight Nov 21 ~20:27.) The mask is the same size
    // as the albedo (pixel-for-pixel), its _MainTex scale/offset are
    // copied onto the _EmissionMap slot, and scrollEmission is set
    // true for masked materials, so the mask scrolls in sync.
    // Fail-open: if the texture is unreadable or the mask build
    // fails, ApplyGlow falls back to _MainTex (today's behavior).
    //
    // Rate: the texturemotion file carries UV/s RATES. D3
    // table.gam slide_u/slide_v are PERIODS (render.cpp offset =
    // frac(Gametime / slide)); the converter emits 1/slide
    // (Dec 15 2026: phobosacid slide 75 = 0.0133 UV/s, not 75;
    // pillar slide -0.2 = -5 UV/s; slide=1 textures unchanged).
    // EnergyCenter1: slide_u=0, slide_v=1.0, speed=1.0 — the panel
    // scrolls one full texture height per second. The offset is absolute
    // (rate * time-since-level-start, wrapped to [0,1)), so a restart or
    // re-scan always starts from 0. Time.deltaTime respects pause.
    //
    // Frame cycling (Nov 28, 2026): D3 TF_ANIMATED screens. datapani
    // (4 frames) and pillar (8 frames) animate in D3 at 0.07 s/frame
    // (their .oaf frame_time) but the converter emits frame 0 only, so
    // in Overload they sat frozen. The DLL carries frames 1..N-1 as
    // embedded PNG resources (GameMod.Resources.<name>_frame<i>.png --
    // the same embedded-resource pattern MPShips uses for meshes) and
    // swaps material.mainTexture in Update(); frame 0 stays the bundle
    // texture, so today's rendering is byte-identical when cycling is
    // off. Pillar keeps its scroll (rate_v -5, period -0.2) AND cycles; datapani
    // has no scroll entry (slide 0,0 in table.gam) and is handled by
    // the animated-only pass in Scan(). The _EmissionMap follows the
    // frame (per-frame mask when frame 0 was masked, else the frame
    // texture itself), so the glow never freezes on frame 0. No
    // converter change, no .sp change, no new data file.
    //
    // Ping-pong (Nov 29, 2026 -- matcen shimmer Phase 2): the matcen
    // disc is D3 TF_PROCEDURAL, not TF_ANIMATED -- its 24 frames are
    // baked offline by the converter from D3's own water algorithm
    // (Phase 1: frame 0 bit-exact vs D3). The water field never returns
    // to flat, so the 23->0 wrap has a visible seam (74.5% of pixels
    // change by >8) and no loop length fixes it -- so matcen plays
    // 0..23 then 23..0 (ping-pong) instead of wrapping. The motion
    // briefly reverses at the turnarounds, which reads as water
    // sloshing. The mode is a per-texture flag on AnimatedDef
    // (FrameCycle.ComputeFrameIndex), general -- any future texture can
    // opt in. Frame 23 (and frame 0) is held one extra frame at the
    // turn (0.07 s); that is the design, not a bug.
    //
    // Failure: if the data file is missing/empty, or no material
    // matches, the manager simply does not start — the level renders
    // exactly as before (frozen texture). A patch exception fails open
    // the same way. No data -> no manager -> no change; the level never
    // depends on this patch to load.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelTextureMotion)]
    public class GameplayManager_StartLevel_TextureMotion
    {
        static void Postfix()
        {
            try { TextureMotionManager.Start(); }
            catch (Exception ex)
            {
                Debug.Log("[TextureMotion] StartLevel postfix failed: " + ex.ToString());
            }
        }
    }

    public static class TextureMotionManager
    {
        private const string kManagerObjectName = "TextureMotionManager";

        // Glow (Step 1b): warm yellow — base yellow
        // (1.0, 0.75, 0.125) x intensity 1.0. Reads as live energy,
        // at room-light level. Only applied to matched materials.
        // (Nov 29 wash-out fix: the unmasked branch no longer uses
        // this colour directly — see GlowColorMath.HueMatchedGlowColor;
        // it is the fallback when the texture mean cannot be read,
        // and its peak (1.5) is the peak the hue-matched colour
        // normalises to, via GlowColorMath.kGlowPeak.)
        private static readonly Color kGlowColor = new Color(1.5f, 1.125f, 0.1875f);


        // Emission mask (glow mask, Nov 21; INVERTED Nov 21 fix): the
        // mask selects the BRIGHT bar cores to glow (brightness >=
        // kMaskBrightnessThreshold) and the dim troughs stay dark.
        // The original band-pass [100,450) INVERTED the contrast: it
        // made the dim trough rows glow brighter than the bright core
        // rows (measured on the real 64x64 texture: trough rows render
        // at R~1.5, core rows at R~0.6), so the panel read as a solid
        // yellow strip with no visible scrolling (flight Nov 21 ~20:27).
        // The cores ARE the bars and the troughs ARE the gaps - only the
        // cores glow, so the bars stay bright, the gaps stay dark, and
        // the scrolling reads. Threshold 450: 71% of bright-row pixels
        // glow, only 7% of dim-row pixels leak (measured). Tuning
        // parameter - the flight test decides the final value.
        private const int kMaskBrightnessThreshold = 450;

        // Step 2 per-texture mask decision (Nov 21): the mask is only
        // built when the texture's pixels support it:
        //   (a) coverage (fraction of pixels >= threshold) in
        //       [kMaskMinCoverage, kMaskMaxCoverage] - the mask must
        //       select a meaningful subset, not nearly-all (then it is
        //       ~unmasked) and not nearly-none (then it kills the glow);
        //   (b) dark fraction (fraction of pixels < kMaskDarkBrightness)
        //       >= kMaskMinDarkFraction - the texture must HAVE a dark
        //       field for the mask to preserve. A texture with no dark
        //       pixels gains nothing from a mask; masking it would
        //       manufacture darkness that is not in the texture.
        // Measured Nov 21 (LevelTextures PNGs):
        //   energycenter1: 21.6% >= 450, 43.8% < 100 -> MASK (unchanged).
        //   datascroll:     0.0% >= 450, 83.7% < 100 -> no mask (no bright cores).
        //   pillar:        19.1% >= 450,  0.0% < 100 -> no mask (no dark field).
        // When the mask is not built, ApplyGlow falls back to the
        // unmasked glow (_EmissionMap = _MainTex, hue-matched colour
        // from the texture mean, kGlowColor as fallback) - scroll
        // + glow, the safe default for the general case. The decision
        // is logged so the flight log shows it per texture.
        private const float kMaskMinCoverage = 0.05f;
        private const float kMaskMaxCoverage = 0.80f;
        private const int kMaskDarkBrightness = 100;
        private const float kMaskMinDarkFraction = 0.10f;

        // Emission color for MASKED materials only. Lower and more
        // saturated than kGlowColor (1.5): the cores are already bright
        // yellow from the albedo, so a full 1.5 on top clips them toward
        // white. 1.0 amber keeps them yellow. Unmasked materials use
        // the hue-matched colour (Nov 29) - see ApplyGlow.
        private static readonly Color kMaskGlowColor = new Color(1.0f, 0.65f, 0.0f);

        // One entry from <level>-texturemotion.txt.
        public class Entry
        {
            public string name;   // texture name, lowercase (e.g. "energycenter1")
            public float slideU;  // UV/s in U
            public float slideV;  // UV/s in V
            public float speed;   // table.gam speed (informational; the rate is slide)
        }

        // Frame cycling (Nov 28, 2026): D3 TF_ANIMATED screens whose
        // frames the DLL carries as embedded PNG resources (see
        // AttachFrames). frameCount includes frame 0 (the bundle
        // texture); frames 1..N-1 are the embedded resources.
        // frameInterval is the D3 .oaf frame_time (0.07 s for both).
        private const float kFrameInterval = 0.07f;

        public class AnimatedDef
        {
            public string name;
            public int frameCount;
            // Ping-pong playback (Nov 29): when true the frames play
            // 0..N-1 then N-1..0 instead of wrapping (see FrameCycle).
            public bool pingPong;
            // Wave 2D (Dec 13 2026): general .oaf consumer. When the
            // converter's ANIMATED_DATA section carries this texture,
            // framePngs holds base64 PNGs for frames 1..N-1 and
            // frameInterval is the .oaf frame_time -- no hand list,
            // no hardcoded 0.07. Null/0 for the embedded fallback
            // (matcen procedural ping-pong, and datapani/pillar on
            // levels converted before Wave 2D).
            public string[] framePngs;
            public float frameInterval;
            // animpp records (Dec 17 2026, acid job): ping-pong
            // playback and framePngs carries ALL frames including
            // frame 0 (procedural pre-renders whose developed-field
            // frame 0 is not the bundle texture).
            public bool carriesFrame0;
            public AnimatedDef(string name, int frameCount) { this.name = name; this.frameCount = frameCount; this.pingPong = false; }
            public AnimatedDef(string name, int frameCount, bool pingPong) { this.name = name; this.frameCount = frameCount; this.pingPong = pingPong; }
        }

        // Wave 2D: animated defs parsed from the level's
        // ANIMATED_DATA section (converter-generated from table.gam
        // .oaf bitmaps). Preferred over kAnimated; cleared per Start.
        private static List<AnimatedDef> s_dataAnimated = new List<AnimatedDef>();

        // GLOW_DATA (Dec 17 2026, acid job): D3 texture light colour
        // per texture name from the texturemotion file. Consulted by
        // ShouldGlowFor before ApplyGlow; empty for old files
        // (legacy always-glow). Cleared per Start.
        private static Dictionary<string, float[]> s_glowData =
            new Dictionary<string, float[]>();

        // Decoded frame textures shared across every material
        // instance of the same texture (Dec 17 2026): AttachFrames
        // used to decode the full frame set per renderer instance --
        // 12+ acid materials x 40 procedural PNGs would be ~500
        // decodes. Keyed by lowercase texture name; the textures
        // themselves live in s_frameTextures for destruction.
        private static Dictionary<string, Texture2D[]> s_frameCache =
            new Dictionary<string, Texture2D[]>();

        private static readonly AnimatedDef[] kAnimated = new AnimatedDef[]
        {
            new AnimatedDef("datapani", 4),
            new AnimatedDef("pillar", 8),
            new AnimatedDef("matcen", 24, true),
        };

        // A material to scroll, with its entry's rates.
        public class ScrollingMaterial
        {
            public Material material;
            public float slideU;
            public float slideV;
            public bool scrollEmission; // _EmissionMap scrolls in sync: it IS _MainTex (plain glow) or a mask derived from it
            // Frame cycling (Nov 28): null unless the texture is animated.
            public Texture2D[] frames;      // [0] = bundle frame 0, [1..] = embedded PNGs
            public Texture2D[] frameMasks;  // per-frame emission mask (null entry = unmasked, use the frame)
            public float frameInterval;     // 0.07f when cycling, 0 otherwise
            public bool pingPong;           // play 0..N-1 then N-1..0 (matcen), else wrap
            public int currentFrame;        // last applied frame index
            public bool cycleLogged;        // the once-per-material cycling log line has printed
            public bool offsetWritten;      // FPS slice A: zero-slide entries write offset once, then skip
        }

        private static GameObject s_manager;

        // One mask per source texture - the mask is per-texture, not
        // per-renderer, so every renderer sharing a texture reuses the
        // same mask object. Cleared (and the old masks destroyed) when
        // a new manager starts, so a level reload never reuses a
        // stale mask.
        private static Dictionary<Texture2D, Texture2D> s_maskCache = new Dictionary<Texture2D, Texture2D>();

        // Frame-cycling textures created at level start (embedded PNGs
        // decoded by ImageConversion.LoadImage). Destroyed on the next Start() so a
        // level reload never leaks them; frame 0 is NOT in here (it is
        // the bundle texture, owned by the level).
        private static List<Texture2D> s_frameTextures = new List<Texture2D>();

        public static void Start()
        {
            // Destroy a stale manager from an earlier StartLevel in this
            // scene (e.g. StartLevel called twice without a scene reload).
            if (s_manager != null)
                GameObject.Destroy(s_manager);
            s_manager = null;

            string text = DataReader.GetTextureMotionData();
            if (string.IsNullOrEmpty(text))
            {
                Debug.Log("[TextureMotion] no texturemotion data (stock level or missing file); manager not started.");
                return;
            }

            List<Entry> entries = Parse(text);
            s_dataAnimated = ParseAnimated(text);
            s_glowData = ParseGlow(text);
            s_frameCache.Clear();
            if (entries.Count == 0 && s_dataAnimated.Count == 0)
            {
                Debug.Log("[TextureMotion] texturemotion data parsed to 0 entries; manager not started.");
                return;
            }

            // Clear the mask cache from any earlier level (the masks are
            // per-level; the manager dies with the scene but statics
            // persist). Destroy the old masks so they do not leak.
            foreach (Texture2D old in s_maskCache.Values)
            {
                if (old != null)
                    UnityEngine.Object.Destroy(old);
            }
            s_maskCache.Clear();
            // Destroy the embedded frame textures from any earlier level.
            foreach (Texture2D oldFrame in s_frameTextures)
            {
                if (oldFrame != null)
                    UnityEngine.Object.Destroy(oldFrame);
            }
            s_frameTextures.Clear();

            List<ScrollingMaterial> scrolling = Scan(entries);
            if (scrolling.Count == 0)
            {
                Debug.Log("[TextureMotion] " + entries.Count + " entr(ies) but no matching material in the scene; manager not started.");
                return;
            }

            GameObject go = new GameObject(kManagerObjectName);
            TextureMotionBehaviour behaviour = go.AddComponent<TextureMotionBehaviour>();
            behaviour.Init(scrolling);
            s_manager = go;
            Debug.Log("[TextureMotion] started: " + entries.Count + " entr(ies), " + s_dataAnimated.Count + " animated def(s), " + scrolling.Count + " material(s) scrolling.");
        }

        private static List<Entry> Parse(string text)
        {
            List<Entry> entries = new List<Entry>();
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2 || lines[0].Trim() != "TEXTUREMOTION_DATA")
            {
                Debug.Log("[TextureMotion] bad texturemotion header (expected TEXTUREMOTION_DATA).");
                return entries;
            }
            int count;
            if (!int.TryParse(lines[1].Trim(), out count))
            {
                Debug.Log("[TextureMotion] bad texturemotion count line: '" + lines[1] + "'.");
                return entries;
            }
            for (int i = 2; i < lines.Length && entries.Count < count; i++)
            {
                string[] parts = lines[i].Split(';');
                if (parts.Length != 4)
                {
                    Debug.Log("[TextureMotion] skipping malformed line: '" + lines[i] + "'.");
                    continue;
                }
                float su, sv, sp;
                if (!float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out su) ||
                    !float.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out sv) ||
                    !float.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out sp))
                {
                    Debug.Log("[TextureMotion] skipping line with bad numbers: '" + lines[i] + "'.");
                    continue;
                }
                Entry e = new Entry();
                e.name = parts[0].Trim().ToLowerInvariant();
                e.slideU = su;
                e.slideV = sv;
                e.speed = sp;
                entries.Add(e);
            }
            return entries;
        }

        // Wave 2D animated section: after the scroll entries,
        //   ANIMATED_DATA
        //   <count>
        //   anim;<name>;<frame_time>;<frame_count>;<b64 frame1>;...
        // Frame 0 is the bundle texture (not carried). Old files
        // have no section -> empty list, embedded fallback only.
        // Malformed lines are skipped loud, never fatal.
        private static List<AnimatedDef> ParseAnimated(string text)
        {
            List<AnimatedDef> defs = new List<AnimatedDef>();
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int idx = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "ANIMATED_DATA") { idx = i; break; }
            }
            if (idx < 0 || idx + 1 >= lines.Length)
                return defs;
            int count;
            if (!int.TryParse(lines[idx + 1].Trim(), out count))
            {
                Debug.Log("[TextureMotion] bad ANIMATED_DATA count line: '" + lines[idx + 1] + "'.");
                return defs;
            }
            for (int i = idx + 2; i < lines.Length && defs.Count < count; i++)
            {
                string[] parts = lines[i].Split(';');
                string kind = parts.Length > 0 ? parts[0].Trim() : "";
                if (parts.Length < 5 || (kind != "anim" && kind != "animpp"))
                {
                    Debug.Log("[TextureMotion] skipping malformed anim line (parts=" + parts.Length + ").");
                    continue;
                }
                float frameTime;
                int frameCount;
                // anim: frame 0 is the bundle texture, frameCount-1
                // PNGs carried. animpp (Dec 17 2026): ping-pong,
                // frame 0 carried too, frameCount PNGs.
                bool carriesFrame0 = kind == "animpp";
                if (!float.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out frameTime) ||
                    !int.TryParse(parts[3].Trim(), out frameCount) ||
                    frameCount < 2 || frameTime <= 0f || frameTime > 2f ||
                    parts.Length != 4 + (carriesFrame0 ? frameCount : frameCount - 1))
                {
                    Debug.Log("[TextureMotion] skipping anim line with bad header: '" + parts[1] + "' frame_time=" + parts[2] + " frames=" + parts[3] + " parts=" + parts.Length + ".");
                    continue;
                }
                AnimatedDef def = new AnimatedDef(parts[1].Trim().ToLowerInvariant(), frameCount, carriesFrame0);
                def.frameInterval = frameTime;
                def.carriesFrame0 = carriesFrame0;
                def.framePngs = new string[carriesFrame0 ? frameCount : frameCount - 1];
                for (int f = 0; f < def.framePngs.Length; f++)
                    def.framePngs[f] = parts[4 + f].Trim();
                defs.Add(def);
            }
            if (defs.Count > 0)
                Debug.Log("[TextureMotion] animated defs from data: " + defs.Count + " (" + string.Join(", ", defs.ConvertAll(d => d.name + " " + d.frameCount + "f@" + d.frameInterval + "s").ToArray()) + ")");
            return defs;
        }

        // GLOW_DATA section (Dec 17 2026, acid job), after the
        // scroll entries:
        //   GLOW_DATA
        //   <count>
        //   glow;<name>;<light_r>;<light_g>;<light_b>
        // D3 texture light colour from table.gam. Old files have no
        // section -> empty dict -> legacy always-glow. Malformed
        // lines are skipped loud, never fatal.
        private static Dictionary<string, float[]> ParseGlow(string text)
        {
            Dictionary<string, float[]> glow =
                new Dictionary<string, float[]>();
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int idx = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "GLOW_DATA") { idx = i; break; }
            }
            if (idx < 0 || idx + 1 >= lines.Length)
                return glow;
            int count;
            if (!int.TryParse(lines[idx + 1].Trim(), out count))
            {
                Debug.Log("[TextureMotion] bad GLOW_DATA count line: '" + lines[idx + 1] + "'.");
                return glow;
            }
            for (int i = idx + 2; i < lines.Length && glow.Count < count; i++)
            {
                string[] parts = lines[i].Split(';');
                float r, g, b;
                if (parts.Length != 5 || parts[0].Trim() != "glow" ||
                    !float.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out r) ||
                    !float.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out g) ||
                    !float.TryParse(parts[4].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out b))
                {
                    Debug.Log("[TextureMotion] skipping malformed glow line: '" + lines[i] + "'.");
                    continue;
                }
                glow[parts[1].Trim().ToLowerInvariant()] =
                    new float[] { r, g, b };
            }
            if (glow.Count > 0)
                Debug.Log("[TextureMotion] glow defs from data: " + glow.Count);
            return glow;
        }

        // Glow gate (Dec 17 2026): D3 light colour decides. See
        // GlowColorMath.ShouldGlow for the rule and the acid root
        // cause. Logs the D3 light values when glow is withheld so
        // the flight log proves the gate fired.
        private static bool ShouldGlowFor(string texName)
        {
            float[] light;
            bool has = s_glowData.TryGetValue(
                texName.ToLowerInvariant(), out light);
            bool should = GlowColorMath.ShouldGlow(
                has, has ? light[0] : 0f, has ? light[1] : 0f,
                has ? light[2] : 0f);
            if (!should)
                Debug.Log("[TextureMotion] no glow for '" + texName +
                    "': D3 light (" + light[0] + "," + light[1] + "," +
                    light[2] + ") -- lightmapped only");
            return should;
        }

        // Mean colour of a texture (0-1 per channel), or false when
        // the texture is null / not a Texture2D / its pixels cannot
        // be read. Fail-open: the caller falls back to kGlowColor.
        // The same GetPixels32() call BuildEmissionMask already
        // makes on the source texture — if the pixels are readable
        // for the mask decision, they are readable here.
        private static bool TryGetMeanColor(Texture tex, out float meanR, out float meanG, out float meanB)
        {
            meanR = meanG = meanB = 0f;
            Texture2D tex2d = tex as Texture2D;
            if (tex2d == null) return false;
            try
            {
                Color32[] px = tex2d.GetPixels32();
                if (px == null || px.Length == 0) return false;
                long r = 0, g = 0, b = 0;
                for (int i = 0; i < px.Length; i++) { r += px[i].r; g += px[i].g; b += px[i].b; }
                float n = 255f * px.Length;
                meanR = r / n; meanG = g / n; meanB = b / n;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        // Make a matched material glow. If a mask is supplied, _EmissionMap
        // points at the mask (only the bright bar cores emit - the dim
        // troughs and the black field stay dark) and the color is
        // kMaskGlowColor (1.0 amber, so the cores stay yellow, not white);
        // otherwise it points at _MainTex as before (the barcode itself -
        // the stock map is black, and black x any _EmissionColor emits
        // nothing) and the color is the hue-matched glow colour derived
        // from the texture's own mean (Nov 29 wash-out fix; kGlowColor
        // is the fallback when the mean cannot be read). When a mask is
        // installed, the _MainTex scale/offset are copied onto the
        // _EmissionMap slot so the mask stays pixel-aligned with the
        // albedo. Called ONCE per material at scan time, never per frame.
        // Returns true if the glow was applied. Fail-open: any missing
        // property or exception leaves the material still scrolling,
        // just not glowing.
        }

        private static bool ApplyGlow(Material m, Texture2D mask)
        {
            try
            {
                if (!m.HasProperty("_EmissionMap") || !m.HasProperty("_EmissionColor"))
                    return false;
                if (mask != null)
                {
                    m.SetTexture("_EmissionMap", mask);
                    m.SetTextureScale("_EmissionMap", m.GetTextureScale("_MainTex"));
                    m.SetTextureOffset("_EmissionMap", m.GetTextureOffset("_MainTex"));
                    m.SetColor("_EmissionColor", kMaskGlowColor);
                }
                else
                {
                    m.SetTexture("_EmissionMap", m.mainTexture);
                    // Hue-matched glow (Nov 29 wash-out fix): derive
                    // the emission colour from the texture's own mean
                    // so a cool texture stays cool — the fixed warm
                    // kGlowColor inverted matcen's purple hue (emission
                    // (0.757, 0.337, 0.107) orange-amber, bright texels
                    // clipping to yellow-white). Falls back to
                    // kGlowColor when the mean cannot be read.
                    float meanR, meanG, meanB;
                    if (TryGetMeanColor(m.mainTexture, out meanR, out meanG, out meanB))
                    {
                        float[] glow = GlowColorMath.HueMatchedGlowColor(meanR, meanG, meanB);
                        m.SetColor("_EmissionColor", new Color(glow[0], glow[1], glow[2]));
                    }
                    else
                    {
                        m.SetColor("_EmissionColor", kGlowColor);
                    }
                }
                m.EnableKeyword("_EMISSION");
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log("[TextureMotion] glow failed for '" + m.name + "': " + ex.Message);
                return false;
            }
        }

        // Build an emission mask from a source texture: white where the
        // pixel brightness (R+G+B) is >= kMaskBrightnessThreshold (the
        // bright bar cores), black otherwise (the dim troughs and the
        // black field). Same size as the source, so the mask is
        // pixel-for-pixel aligned with the albedo. The mask is named
        // "<source>_mask" and inherits the source's wrap/filter mode, so
        // it tiles the same way. Returns null on any failure - the caller
        // fails open to the unmasked glow. Logs the coverage so the
        // flight log settles whether the mask was built.
        private static Texture2D BuildEmissionMask(Texture2D src)
        {
            try
            {
                Color32[] px = src.GetPixels32();
                // Step 2: measure the pixel distribution FIRST, then
                // decide whether a mask is meaningful for this texture
                // (see the constants above). A mask is only built when
                // the bright-core coverage is in band AND the texture
                // has a dark field to preserve; otherwise return null
                // and the caller falls back to the unmasked glow.
                int glowing = 0;
                int dark = 0;
                for (int i = 0; i < px.Length; i++)
                {
                    int brightness = px[i].r + px[i].g + px[i].b;
                    if (brightness >= kMaskBrightnessThreshold)
                        glowing++;
                    if (brightness < kMaskDarkBrightness)
                        dark++;
                }
                float coverage = (float)glowing / px.Length;
                float darkFrac = (float)dark / px.Length;
                if (coverage < kMaskMinCoverage || coverage > kMaskMaxCoverage || darkFrac < kMaskMinDarkFraction)
                {
                    Debug.Log("[TextureMotion] mask skipped for '" + src.name + "': coverage " + (100.0f * coverage).ToString("F1", CultureInfo.InvariantCulture) + "% >= " + kMaskBrightnessThreshold + ", dark " + (100.0f * darkFrac).ToString("F1", CultureInfo.InvariantCulture) + "% < " + kMaskDarkBrightness + " - unmasked glow fallback");
                    return null;
                }
                Color32[] maskPx = new Color32[px.Length];
                for (int i = 0; i < px.Length; i++)
                {
                    int brightness = px[i].r + px[i].g + px[i].b;
                    byte v = (brightness >= kMaskBrightnessThreshold) ? (byte)255 : (byte)0;
                    maskPx[i] = new Color32(v, v, v, 255);
                }
                Texture2D mask = new Texture2D(src.width, src.height, TextureFormat.ARGB32, false);
                mask.name = src.name + "_mask";
                mask.wrapMode = src.wrapMode;
                mask.filterMode = src.filterMode;
                mask.SetPixels32(maskPx);
                mask.Apply();
                Debug.Log("[TextureMotion] mask built for '" + src.name + "': " + glowing + "/" + px.Length + " px glowing (" + (100.0f * glowing / px.Length).ToString("F1", CultureInfo.InvariantCulture) + "%, threshold >=" + kMaskBrightnessThreshold + ")");
                return mask;
            }
            catch (Exception ex)
            {
                Debug.Log("[TextureMotion] mask build failed for '" + (src != null ? src.name : "?") + "': " + ex.Message);
                return null;
            }
        }

        // Return the cached emission mask for a texture, building it on
        // first use. Null if the texture is null/not a Texture2D or the
        // build fails - the caller fails open to the unmasked glow.
        private static Texture2D GetOrBuildMask(Texture2D src)
        {
            if (src == null)
                return null;
            Texture2D mask;
            if (s_maskCache.TryGetValue(src, out mask))
                return mask;
            mask = BuildEmissionMask(src);
            if (mask != null)
                s_maskCache[src] = mask;
            return mask;
        }

        // FIX (Nov 21, 2026 — bisect: Step 1 clean, Step 2 broken):
        // Scan() used to read r.materials on EVERY renderer in the scene.
        // In Unity, Renderer.materials INSTANTIATES a copy of every
        // material on the renderer and renames each copy "X (Instance)" —
        // so one scan silently renamed every material in the level, and
        // the live Step 2 log proves it: the matched material printed as
        // 'om_signs_01a (Instance)'. Overload's own code then breaks two
        // ways (decompile: Assembly-CSharp, Unity 2017.4.10f1):
        // (1) the glow-dupe pattern — AlienPower, AlienSecretDoor,
        // AlienWarp, PropEmLight, PropMonitor, PropReactorTurret,
        // TimedSwitch, RobotMatcen — matches materials by EXACT name in
        // Start() (which runs AFTER this StartLevel postfix):
        // sharedMaterials[k].name == m_glow_materials[j].name.
        // "X (Instance)" never equals "X", so the animated glow
        // materials are never installed and the game's per-frame emission
        // writes go to orphaned dupes no renderer uses — the level's
        // light fixtures, switches, monitors, forcefields and matcens
        // lose their bright emission and the level renders dark/flat
        // (the key room reads as "nothingness"); (2) dupes installed in
        // Awake(), before this postfix (Forcefield, SimpleShield — the
        // shield pickup in the secret pit), are orphaned the other way:
        // Scan copies the dupe, the game keeps writing hit-flash to the
        // original dupe, the renderer shows the frozen copy. The missile
        // spawns after StartLevel, so Scan never touches it directly —
        // it breaks through this shared-material side effect. The fix
        // scans r.sharedMaterials (read-only: no instantiation, no
        // renaming — the same pattern Console.cs already uses) and
        // instantiates ONLY the matched material, by hand (new Material),
        // installed via sharedMaterials so the stock name is preserved
        // (set explicitly — no " (Instance)" suffix) and any later
        // name-based game code still matches. Every other renderer is
        // left exactly as loaded. NOTE for later steps: if an entry ever
        // matches a material a glow script manages, the instance wraps
        // that script's dupe — the scroll still works, but if the script
        // later replaces the instance with its own dupe, scrolling stops
        // for that renderer (not the case for energycenter1: the panel
        // renderer has no glow script).
        private static bool TryGetAnimatedDef(string texName, out AnimatedDef def)
        {
            // Wave 2D: converter ANIMATED_DATA wins over the hand
            // list (per-texture frame_time, any .oaf texture).
            foreach (AnimatedDef d in s_dataAnimated)
            {
                if (string.Equals(texName, d.name, StringComparison.OrdinalIgnoreCase))
                {
                    def = d;
                    return true;
                }
            }
            foreach (AnimatedDef d in kAnimated)
            {
                if (string.Equals(texName, d.name, StringComparison.OrdinalIgnoreCase))
                {
                    def = d;
                    return true;
                }
            }
            def = null;
            return false;
        }

        // Wave 2D: decode one base64 PNG frame from ANIMATED_DATA.
        // Same fail-open contract as LoadFrameTexture.
        private static Texture2D LoadDataFrameTexture(string texName, int frameIndex, string b64, Texture2D frame0)
        {
            try
            {
                byte[] bytes = Convert.FromBase64String(b64);
                Texture2D tex = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                if (!ImageConversion.LoadImage(tex, bytes))
                {
                    Debug.Log("[TextureMotion] LoadImage failed for data frame '" + texName + "' frame " + frameIndex);
                    UnityEngine.Object.Destroy(tex);
                    return null;
                }
                tex.name = texName + "_frame" + frameIndex;
                tex.wrapMode = frame0.wrapMode;
                tex.filterMode = frame0.filterMode;
                return tex;
            }
            catch (Exception ex)
            {
                Debug.Log("[TextureMotion] data frame load failed for '" + texName + "' frame " + frameIndex + ": " + ex.Message);
                return null;
            }
        }

        // Load one embedded animation frame as a Texture2D. The PNG
        // bytes come from the DLL manifest (same pattern as
        // MPShips.LoadResources); ImageConversion.LoadImage decodes
        // them (Unity 2017.4: the decoder lives in
        // UnityEngine.ImageConversionModule, not CoreModule --
        // Texture2D.LoadImage does not exist here). Wrap/filter
        // are copied from frame 0 so the frame tiles exactly like the
        // bundle texture. Returns null on any failure (fail-open: the
        // caller leaves the material scroll-only).
        private static Texture2D LoadFrameTexture(string texName, int frameIndex, Texture2D frame0)
        {
            try
            {
                string resName = "GameMod.Resources." + texName.ToLowerInvariant() + "_frame" + frameIndex + ".png";
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName))
                {
                    if (stream == null)
                    {
                        Debug.Log("[TextureMotion] frame resource missing: '" + resName + "'");
                        return null;
                    }
                    byte[] bytes = new byte[stream.Length];
                    int read = 0;
                    // Fix Nov 28: the old loop never did 'read += n',
                    // so read stayed 0 and every frame failed with a
                    // spurious short read (0/N) -- see flight log
                    // output_log_2026-11-28_flight-mismatch.txt (28x).
                    // The Position guard is defensive: a fresh manifest
                    // stream starts at 0, but if one ever did not, the
                    // first Read would return 0 and look identical.
                    // BEGIN RUNTIME-READ LOOP (mirrored verbatim in tools/verify_screens_resource_read_harness.cs -- keep in sync; the verifier checks)
                    if (stream.CanSeek && stream.Position != 0)
                        stream.Position = 0;
                    while (read < bytes.Length)
                    {
                        int n = stream.Read(bytes, read, bytes.Length - read);
                        if (n <= 0)
                            break;
                        read += n;
                    }
                    // END RUNTIME-READ LOOP
                    if (read != bytes.Length)
                    {
                        Debug.Log("[TextureMotion] frame resource short read: '" + resName + "' (" + read + "/" + bytes.Length + ")");
                        return null;
                    }
                    Texture2D tex = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                    if (!ImageConversion.LoadImage(tex, bytes))
                    {
                        Debug.Log("[TextureMotion] LoadImage failed: '" + resName + "'");
                        UnityEngine.Object.Destroy(tex);
                        return null;
                    }
                    tex.name = texName + "_frame" + frameIndex;
                    tex.wrapMode = frame0.wrapMode;
                    tex.filterMode = frame0.filterMode;
                    return tex;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[TextureMotion] frame load failed for '" + texName + "' frame " + frameIndex + ": " + ex.Message);
                return null;
            }
        }

        // Attach the embedded animation frames to a matched material.
        // frames[0] is the bundle texture (the material's own
        // mainTexture -- today's rendering, byte-identical); frames[1..]
        // are the D3 .oaf frames decoded to PNG at build time and
        // embedded in the DLL. frameMasks[i] is the emission mask for
        // frames[i] when frame 0 got a mask (datapani: all 4 frames
        // mask; pillar: no frame masks -- no dark field, so
        // _EmissionMap follows the frame texture itself). The mask
        // decision is per TEXTURE (measured Nov 28: datapani cov ~0.11
        // dark ~0.79 on all 4 frames, pillar dark 0.00 on all 8), so a
        // frame-0 mask means every frame gets one. Fail-open: if ANY
        // frame fails to load, frames stays null and the material keeps
        // today's scroll-only behaviour.
        private static void AttachFrames(ScrollingMaterial sm, string texName, Texture2D frame0, Texture2D frame0Mask)
        {
            AnimatedDef def;
            if (!TryGetAnimatedDef(texName, out def))
                return;
            Texture2D[] frames;
            string cacheKey = texName.ToLowerInvariant();
            if (!s_frameCache.TryGetValue(cacheKey, out frames))
            {
                frames = new Texture2D[def.frameCount];
                int first = def.carriesFrame0 ? 0 : 1;
                if (!def.carriesFrame0)
                    frames[0] = frame0;
                for (int i = first; i < def.frameCount; i++)
                {
                    int pngIndex = def.carriesFrame0 ? i : i - 1;
                    Texture2D f = (def.framePngs != null && pngIndex < def.framePngs.Length)
                        ? LoadDataFrameTexture(texName, i, def.framePngs[pngIndex], frame0)
                        : LoadFrameTexture(texName, i, frame0);
                    if (f == null)
                    {
                        Debug.Log("[TextureMotion] frame cycling '" + texName + "': frame " + i + " failed to load - scroll-only fallback");
                        return;
                    }
                    frames[i] = f;
                    s_frameTextures.Add(f);
                }
                s_frameCache[cacheKey] = frames;
            }
            Texture2D[] masks = new Texture2D[def.frameCount];
            masks[0] = frame0Mask;
            for (int i = 1; i < def.frameCount; i++)
            {
                // Mask per frame, but only when frame 0 was masked (see
                // above). A null mask here is safe: the swap falls back
                // to the frame texture itself.
                if (frame0Mask != null)
                {
                    Texture2D fm = GetOrBuildMask(frames[i]);
                    masks[i] = fm;
                }
            }
            sm.frames = frames;
            sm.frameMasks = masks;
            sm.frameInterval = def.frameInterval > 0f ? def.frameInterval : kFrameInterval;
            sm.pingPong = def.pingPong;
            sm.currentFrame = 0;
            Debug.Log("[TextureMotion] frame cycling '" + texName + "': " + def.frameCount + " frames @ " + sm.frameInterval + "s (" + (frame0Mask != null ? "masked" : "unmasked") + ")" + (def.pingPong ? " (ping-pong)" : "") + (def.framePngs != null ? " (data)" : " (embedded)"));
        }

        private static List<ScrollingMaterial> Scan(List<Entry> entries)
        {
            List<ScrollingMaterial> outList = new List<ScrollingMaterial>();
            // Marker string (checked by the verifier): this build scans
            // sharedMaterials only and never touches r.materials.
            Debug.Log("[TextureMotion] scan mode: sharedMaterials-only (fix Nov 21: no r.materials instantiation)");
            Renderer[] renderers = UnityEngine.Object.FindObjectsOfType<Renderer>();
            foreach (Renderer r in renderers)
            {
                if (r == null)
                    continue;
                // Read-only: sharedMaterials does NOT instantiate (unlike
                // r.materials) — non-matching renderers are untouched.
                Material[] shared = r.sharedMaterials;
                for (int i = 0; i < shared.Length; i++)
                {
                    Material sharedMat = shared[i];
                    if (sharedMat == null || !sharedMat.HasProperty("_MainTex") || sharedMat.mainTexture == null) // HasProperty guard: unguarded mainTexture warns per access (Dec 22)
                        continue;
                    string texName = sharedMat.mainTexture.name;
                    if (string.IsNullOrEmpty(texName))
                        continue;
                    foreach (Entry e in entries)
                    {
                        if (string.Equals(texName, e.name, StringComparison.OrdinalIgnoreCase))
                        {
                            // Instantiate ONLY this one matched material.
                            // new Material() copies the properties; the
                            // name is set explicitly so it stays the stock
                            // name (no " (Instance)" suffix). Installing
                            // via sharedMaterials is the game's own idiom
                            // (see DuplicateGlowMaterials) — later
                            // name-based game code still matches.
                            // (A shared material on several renderers gets
                            // one instance per renderer, each scrolling —
                            // that is the correct behaviour.)
                            Material m = new Material(sharedMat);
                            m.name = sharedMat.name;
                            Material[] arr = r.sharedMaterials;
                            arr[i] = m;
                            r.sharedMaterials = arr;
                            // Emission mask (glow mask, Nov 21; inverted
                            // Nov 21 fix): derive a mask from the albedo
                            // pixels - white only on the BRIGHT cores,
                            // black on the dim troughs and the black field -
                            // so only the bars glow and the gaps stay dark.
                            // Built once per texture and cached. Fail-open:
                            // if the texture is not a readable Texture2D,
                            // or the mask build fails, mask is null and
                            // ApplyGlow falls back to repointing
                            // _EmissionMap at _MainTex (today's behavior -
                            // the panel still glows, just unmasked).
                            // Glow gate (Dec 17 2026, acid job): a
                            // texture whose D3 light colour is zero
                            // (phobosacid) gets NO emission -- it
                            // stays lightmapped like D3. Mask build
                            // is skipped too (it only feeds glow).
                            bool wantGlow = ShouldGlowFor(texName);
                            Texture2D mask = wantGlow
                                ? GetOrBuildMask(sharedMat.mainTexture as Texture2D)
                                : null;
                            // Glow (Step 1b): make the panel emit. MUST run
                            // BEFORE scrollEmission is computed below.
                            // Fail-open: if the material has no emission
                            // properties, the panel still scrolls, it just
                            // does not glow.
                            bool glowing = wantGlow && ApplyGlow(m, mask);
                            // Diagnostic: log whether the mask was installed
                            // or fell back to unmasked, so the flight log
                            // settles it without another build.
                            if (mask != null)
                                Debug.Log("[TextureMotion] mask applied to '" + texName + "' (material '" + m.name + "')");
                            else
                                Debug.Log("[TextureMotion] mask NULL for '" + texName + "' - unmasked glow fallback");
                            ScrollingMaterial sm = new ScrollingMaterial();
                            sm.material = m;
                            sm.slideU = e.slideU;
                            sm.slideV = e.slideV;
                            // scrollEmission: the _EmissionMap offset scrolls
                            // in sync with the albedo when the map IS the
                            // albedo (plain glow, as before) OR when a mask
                            // was installed (the mask is pixel-for-pixel
                            // derived from the albedo, same size/UVs, so the
                            // same offset keeps it aligned). THIS FLAG IS THE
                            // CRITICAL DETAIL: if it is false for a masked
                            // material, the mask stays static while the
                            // albedo scrolls and the emission lands on the
                            // wrong parts of the bars.
                            sm.scrollEmission = glowing && m.HasProperty("_EmissionMap") &&
                                (mask != null || m.GetTexture("_EmissionMap") == m.mainTexture);
                            outList.Add(sm);
                            AttachFrames(sm, texName, sharedMat.mainTexture as Texture2D, mask);
                            Debug.Log("[TextureMotion] scrolling '" + texName + "' (material '" + m.name + "'): slide_u=" + e.slideU + ", slide_v=" + e.slideV + ", speed=" + e.speed + (sm.scrollEmission ? " (+_EmissionMap)" : "") + (glowing ? " (+glow)" : " (no glow)"));
                            break;
                        }
                    }
                }
            }
            // Frame cycling, animated-only textures (Nov 28): textures
            // with frames but NO scroll entry (datapani: slide 0,0 in
            // table.gam, so the converter emits no texturemotion entry)
            // are handled here with slide 0,0. Textures WITH a scroll
            // entry (pillar) already got their frames in the loop above
            // (AttachFrames) and are skipped by name.
            foreach (Renderer r2 in renderers)
            {
                if (r2 == null)
                    continue;
                Material[] shared2 = r2.sharedMaterials;
                for (int j = 0; j < shared2.Length; j++)
                {
                    Material sharedMat2 = shared2[j];
                    if (sharedMat2 == null || !sharedMat2.HasProperty("_MainTex") || sharedMat2.mainTexture == null)
                        continue;
                    string texName2 = sharedMat2.mainTexture.name;
                    if (string.IsNullOrEmpty(texName2))
                        continue;
                    AnimatedDef def2;
                    if (!TryGetAnimatedDef(texName2, out def2))
                        continue;
                    bool hasScrollEntry = false;
                    foreach (Entry e2 in entries)
                    {
                        if (string.Equals(texName2, e2.name, StringComparison.OrdinalIgnoreCase))
                        {
                            hasScrollEntry = true;
                            break;
                        }
                    }
                    if (hasScrollEntry)
                        continue; // pillar: already handled above
                    // Instantiate ONLY this matched material (same
                    // sharedMaterials-only pattern as the scroll loop).
                    Material m2 = new Material(sharedMat2);
                    m2.name = sharedMat2.name;
                    Material[] arr2 = r2.sharedMaterials;
                    arr2[j] = m2;
                    r2.sharedMaterials = arr2;
                    bool wantGlow2 = ShouldGlowFor(texName2);
                    Texture2D mask2 = wantGlow2
                        ? GetOrBuildMask(sharedMat2.mainTexture as Texture2D)
                        : null;
                    bool glowing2 = wantGlow2 && ApplyGlow(m2, mask2);
                    if (mask2 != null)
                        Debug.Log("[TextureMotion] mask applied to '" + texName2 + "' (material '" + m2.name + "')");
                    else
                        Debug.Log("[TextureMotion] mask NULL for '" + texName2 + "' - unmasked glow fallback");
                    ScrollingMaterial sm2 = new ScrollingMaterial();
                    sm2.material = m2;
                    sm2.slideU = 0f;
                    sm2.slideV = 0f;
                    sm2.scrollEmission = glowing2 && m2.HasProperty("_EmissionMap") &&
                        (mask2 != null || m2.GetTexture("_EmissionMap") == m2.mainTexture);
                    AttachFrames(sm2, texName2, sharedMat2.mainTexture as Texture2D, mask2);
                    outList.Add(sm2);
                    Debug.Log("[TextureMotion] animated-only '" + texName2 + "' (material '" + m2.name + "'): no scroll, frames cycle" + (sm2.scrollEmission ? " (+_EmissionMap)" : "") + (glowing2 ? " (+glow)" : " (no glow)"));
                }
            }
            return outList;
        }
    }

    // Pure frame-index math for the cycler (Nov 29, 2026 -- matcen
    // ping-pong). Deliberately a separate class with no Unity types
    // and no static fields, so the verifier's harness can call it on
    // the real DLL via reflection without loading any Unity assembly:
    // the rule the harness proves is the shipped rule, not a copy.
    //   wrap:      fi = step % N                    (0..N-1 repeating)
    //   ping-pong: period 2N, fi = step for step < N else 2N-1-step
    //              (0..N-1, N-1..0 -- the endpoints are held one extra
    //              frame at each turn, 0.07 s; that is the design, not
    //              a bug). No seam at either end: consecutive indices
    //              always differ by at most 1.
    public static class FrameCycle
    {
        public static int ComputeFrameIndex(float time, float frameInterval, int frameCount, bool pingPong)
        {
            if (frameCount <= 1 || frameInterval <= 0f)
                return 0;
            int step = (int)(time / frameInterval);
            if (!pingPong)
                return step % frameCount;
            int period = 2 * frameCount;
            int p = step % period;
            return (p < frameCount) ? p : (2 * frameCount - 1 - p);
        }
    }

    // The per-frame driver. Created by TextureMotionManager.Start();
    // dies with the scene (not DontDestroyOnLoad).
    public class TextureMotionBehaviour : MonoBehaviour
    {
        private List<TextureMotionManager.ScrollingMaterial> m_scrolling;
        private float m_time;

        public void Init(List<TextureMotionManager.ScrollingMaterial> scrolling)
        {
            m_scrolling = scrolling;
            m_time = 0f;
        }

        void Update()
        {
            if (m_scrolling == null)
                return;
            m_time += Time.deltaTime;
            foreach (TextureMotionManager.ScrollingMaterial sm in m_scrolling)
            {
                if (sm.material == null)
                    continue;
                // Frame cycling (Nov 28): swap mainTexture (and the
                // _EmissionMap, mask or frame) when the frame index
                // changes. The index comes from
                // FrameCycle.ComputeFrameIndex: absolute in time, so
                // a restart always starts on frame 0 and every frame
                // is held exactly 0.07 s; wrap by default, ping-pong
                // when the texture opts in (matcen). Swapping first
                // keeps the offset writes below in sync with the new
                // texture. Fail-open: a null frame list means
                // scroll-only (today's behaviour).
                if (sm.frames != null && sm.frames.Length > 1 && sm.frameInterval > 0f)
                {
                    int fi = FrameCycle.ComputeFrameIndex(m_time, sm.frameInterval, sm.frames.Length, sm.pingPong);
                    if (fi != sm.currentFrame && sm.frames[fi] != null)
                    {
                        sm.currentFrame = fi;
                        sm.material.mainTexture = sm.frames[fi];
                        // scrollEmission already implies
                        // HasProperty("_EmissionMap") at
                        // scan time (shader never changes);
                        // no per-frame-change string lookup.
                        if (sm.scrollEmission)
                        {
                            Texture2D em = sm.frames[fi];
                            if (sm.frameMasks != null && fi < sm.frameMasks.Length && sm.frameMasks[fi] != null)
                                em = sm.frameMasks[fi];
                            sm.material.SetTexture("_EmissionMap", em);
                        }
                        if (!sm.cycleLogged)
                        {
                            sm.cycleLogged = true;
                            Debug.Log("[TextureMotion] frame cycling '" + sm.frames[0].name + "': " + sm.frames.Length + " frames @ " + sm.frameInterval + "s");
                        }
                    }
                }
                // FPS slice A: frame-cycle-only entries
                // (slide 0,0) wrote a constant (0,0)
                // offset every frame, dirtying the
                // material. Write once, then skip.
                if (sm.slideU != 0f || sm.slideV != 0f ||
                    !sm.offsetWritten)
                {
                    sm.offsetWritten = true;
                    Vector2 offset = new Vector2(Wrap01(sm.slideU * m_time), Wrap01(sm.slideV * m_time));
                    sm.material.mainTextureOffset = offset;
                    if (sm.scrollEmission)
                        sm.material.SetTextureOffset("_EmissionMap", offset);
                }
            }
        }

        private static float Wrap01(float x)
        {
            float r = x % 1f;
            if (r < 0f)
                r += 1f;
            return r;
        }
    }
}
