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
    // Layout fractions match the offline render proof
    // (dec20-hud-render.png, D3 target vs ours, 16:9).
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
        private const float kFrameMax = 9.0f;      // frame_max

        // Final-state layout, screen fractions (render proof
        // dec20-hud-render.png; same constants both places).
        internal const float kPanelW = 0.240f;     // of screen W
        internal const float kPanelH = 0.320f;     // of screen H
        internal const float kPanelTop = 0.680f;   // fy of panel top
        internal const float kPanelMargin = 0.035f;
        internal const float kGaugeD = 0.270f;     // diameter, of H
        internal const float kGaugeCy = 0.885f;    // centre fy
        internal const float kNumEnergyX = 0.425f;
        internal const float kNumShieldX = 0.575f;
        internal const float kNumSideY = 0.685f;
        internal const float kNumBurnY = 0.720f;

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
                return;
            }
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
                }
                // Cockpit submodel records stay in the bin
                // (generator contract); final-state HUD draws
                // no 3D arms, so skip mesh/keyframe bytes.
                int subCount = r.ReadInt32();
                for (int i = 0; i < subCount; i++)
                {
                    ReadName(r);
                    r.ReadInt32();                 // parent
                    r.ReadBytes(12);               // offset
                    int vc = r.ReadInt32();
                    r.ReadBytes(vc * (12 + 8 + 3));
                    int tc = r.ReadInt32();
                    r.ReadBytes(tc * 4);
                    int pc = r.ReadInt32();
                    r.ReadBytes(pc * 16);
                    int rc = r.ReadInt32();
                    r.ReadBytes(rc * 20);
                }
                int wavLen = r.ReadInt32();
                s_wav = r.ReadBytes(wavLen);
            }
            Debug.Log(kTag + " data loaded: " + s_textures.Count +
                " textures, wav " + s_wav.Length + " B");
            return true;
        }

        private static string ReadName(BinaryReader r)
        {
            int len = r.ReadByte();
            return new string(r.ReadChars(len));
        }

        private static Texture2D Tex(string name)
        {
            Texture2D tex;
            if (s_textures != null &&
                s_textures.TryGetValue(name, out tex))
                return tex;
            return null;
        }

        private static Color[] Pixels(string name)
        {
            Texture2D tex = Tex(name);
            if (tex == null) return null;
            try { return tex.GetPixels(); }
            catch (Exception) { return null; }
        }

        private static Color Sample(Color[] px, int w, int h,
            float u, float vTop)
        {
            // vTop: 0 at image top. GetPixels row 0 is bottom.
            if (px == null || w <= 0 || h <= 0)
                return new Color(0, 0, 0, 0);
            int x = Mathf.Clamp((int)(u * w), 0, w - 1);
            int y = Mathf.Clamp((int)((1f - vTop) * h), 0, h - 1);
            return px[y * w + x];
        }

        // ---- gauge texture (real arcs + ship, live fractions) ----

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
            Color[] energyPx = Pixels("hudenergy");
            Color[] burnPx = Pixels("hudburn");
            Color[] shipPx = Pixels("hudship");
            Texture2D eTex = Tex("hudenergy");
            Texture2D bTex = Tex("hudburn");
            Texture2D sTex = Tex("hudship");
            float sf = GaugeFraction(shield, 100f);
            float ef = GaugeFraction(energy, 100f);
            float bf = GaugeFraction(burn, 100f);
            Color[] px = new Color[S * S];
            float c = S * 0.5f;
            for (int yb = 0; yb < S; yb++)
            {
                int iy = S - 1 - yb;       // image row, top = 0
                for (int x = 0; x < S; x++)
                {
                    float dx = x - c, dy = iy - c; // dy down +
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    Color col = new Color(0, 0, 0, 0);
                    if (r <= S * 0.49f)
                    {
                        col = new Color(0.09f, 0.10f, 0.13f, 1f);
                        if (r > S * 0.29f)
                        {
                            bool top = dy < 0 &&
                                Mathf.Abs(dx) < -dy * 0.85f;
                            bool bottom = dy > 0 &&
                                Mathf.Abs(dx) < dy * 0.62f;
                            if (top)
                            {
                                if (Mathf.Abs(dx) <=
                                    -dy * 0.85f * bf && bf > 0f)
                                    col = Sample(burnPx,
                                        bTex != null ? bTex.width : 0,
                                        bTex != null ? bTex.height : 0,
                                        x / (float)S,
                                        iy / (S * 0.55f));
                            }
                            else if (!bottom && dx < 0)
                            {
                                if (iy >= S * (1f - ef) && ef > 0f)
                                    col = Sample(energyPx,
                                        eTex != null ? eTex.width : 0,
                                        eTex != null ? eTex.height : 0,
                                        x / (S * 1.5f), iy / (float)S);
                            }
                            else if (!bottom && dx >= 0)
                            {
                                if (iy >= S * (1f - sf) && sf > 0f)
                                {
                                    col = Sample(energyPx,
                                        eTex != null ? eTex.width : 0,
                                        eTex != null ? eTex.height : 0,
                                        (S - x) / (S * 1.5f),
                                        iy / (float)S);
                                    col.r = Mathf.Min(1f, col.r * 1.08f);
                                    col.g *= 0.92f;
                                    col.b *= 0.45f;
                                }
                            }
                            if (col.a < 0.05f)
                                col = new Color(0.09f, 0.10f,
                                    0.13f, 1f);
                            else
                                col.a = 1f;
                        }
                        else
                        {
                            col = new Color(0.23f, 0.24f, 0.31f, 1f);
                            // green ship art, centre box
                            float sw = S * 0.42f;
                            float u = (x - (c - sw * 0.5f)) / sw;
                            float v = (iy - (c - sw * 0.5f)) / sw;
                            if (u >= 0f && u <= 1f &&
                                v >= 0f && v <= 1f)
                            {
                                Color ship = Sample(shipPx,
                                    sTex != null ? sTex.width : 0,
                                    sTex != null ? sTex.height : 0,
                                    u, v);
                                if (ship.a > 0.05f)
                                    col = Color.Lerp(col, ship,
                                        ship.a);
                            }
                        }
                        if (r > S * 0.475f ||
                            (r > S * 0.285f && r < S * 0.30f))
                            col = new Color(0.42f, 0.45f, 0.52f, 1f);
                    }
                    px[yb * S + x] = col;
                }
            }
            s_gaugeTex.SetPixels(px);
            s_gaugeTex.Apply(false);
            return s_gaugeTex;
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
            public Texture2D primIcon;
            public Texture2D secIcon;
            public Texture2D gauge;
            public Texture2D reticle;
            public string primLabel;
            public string secLabel;
            public int shield;
            public int energy;
            public int burn;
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
            return kGaugeCy + (1f - ease) * 0.20f;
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
                    primIcon = primIcon,
                    secIcon = secIcon,
                    gauge = s_gaugeTex,
                    reticle = ReticleTexture(),
                    primLabel = primLabel,
                    secLabel = secLabel,
                    shield = shield,
                    energy = energy,
                    burn = burn,
                };
            }
            catch (Exception ex)
            {
                s_failed = true;
                s_snapshot = null;
                Debug.Log(kTag + " panel snapshot failed, stock " +
                    "HUD stands (fail open): " + ex);
            }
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
            }
        }

        // Driver OnGUI: per-draw texture binding, no url[1].
        internal static void DrawGui()
        {
            HudSnapshot s = s_snapshot;
            if (s == null || s_failed ||
                !SnapshotFresh(s.stamp, Time.realtimeSinceStartup))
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
                DrawPanelGui(s, true, W, H);
                DrawPanelGui(s, false, W, H);

                float gd = kGaugeD * H;
                float gcy = GaugeCy(s.ease) * H;
                if (s.gauge != null)
                    GUI.DrawTexture(new Rect(0.5f * W - gd * 0.5f,
                        gcy - gd * 0.5f, gd, gd), s.gauge);

                float dy = (1f - s.ease) * 0.20f;
                DrawNumber(s.energy.ToString(), kNumEnergyX,
                    kNumSideY + dy, W, H,
                    new Color(1f, 0.75f, 0.15f, 1f));
                DrawNumber(s.shield.ToString(), kNumShieldX,
                    kNumSideY + dy, W, H,
                    new Color(0.8f, 0.85f, 0.95f, 1f));
                DrawNumber(s.burn.ToString(), 0.5f,
                    kNumBurnY + dy, W, H,
                    new Color(1f, 0.25f, 0.2f, 1f));

                float rd = 0.155f * H;
                if (s.reticle != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, s.ease);
                    GUI.DrawTexture(new Rect(0.5f * W - rd * 0.5f,
                        0.5f * H - rd * 0.5f, rd, rd), s.reticle);
                    GUI.color = prev;
                }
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
                new Color(0.15f, 1f, 0.35f, 1f);
            for (int i = 0; i < lines.Count; i++)
            {
                float lh = ph * 0.11f;
                GUI.Label(new Rect(screenCx - sw * 0.5f,
                    topY + i * lh - lh * 0.5f, sw, lh),
                    lines[i], s_panelStyle);
            }
            if (icon != null)
            {
                float iw = sw * 0.96f;
                float ih = iw * 0.42f;
                float icy = py + ph - ph * 0.16f;
                GUI.DrawTexture(new Rect(screenCx - iw * 0.5f,
                    icy - ih * 0.5f, iw, ih), icon);
            }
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
        // Retarget five stock HUD callvirts to gates. Stack
        // trace: Debugging Prefix / FrameTime Transpiler /
        // HUDVelocity Postfix / RearView Postfix (url[1]
        // rear tile); our snapshot+OnGUI draw shares no
        // render layer with RearView. FrameTime only
        // rewrites FPS calc.
        static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> codes)
        {
            int gated = 0;
            foreach (CodeInstruction code in codes)
            {
                MethodInfo mi = code.operand as MethodInfo;
                if (mi != null && mi.DeclaringType ==
                        typeof(UIElement) &&
                    (code.opcode == OpCodes.Callvirt ||
                     code.opcode == OpCodes.Call))
                {
                    if (mi.Name == "DrawHUDPrimaryWeapon")
                    {
                        gated++;
                        yield return new CodeInstruction(
                            OpCodes.Call, AccessTools.Method(
                                typeof(D3Hud), "DrawPrimaryGate"));
                        continue;
                    }
                    if (mi.Name == "DrawHUDSecondaryWeapon")
                    {
                        gated++;
                        yield return new CodeInstruction(
                            OpCodes.Call, AccessTools.Method(
                                typeof(D3Hud), "DrawSecondaryGate"));
                        continue;
                    }
                    if (mi.Name == "DrawHUDArmor")
                    {
                        gated++;
                        yield return new CodeInstruction(
                            OpCodes.Call, AccessTools.Method(
                                typeof(D3Hud), "DrawArmorGate"));
                        continue;
                    }
                    if (mi.Name == "DrawHUDEnergyAmmo")
                    {
                        gated++;
                        yield return new CodeInstruction(
                            OpCodes.Call, AccessTools.Method(
                                typeof(D3Hud), "DrawEnergyGate"));
                        continue;
                    }
                    if (mi.Name == "DrawHUDWeaponReticle")
                    {
                        gated++;
                        yield return new CodeInstruction(
                            OpCodes.Call, AccessTools.Method(
                                typeof(D3Hud), "DrawReticleGate"));
                        continue;
                    }
                }
                yield return code;
            }
            if (gated != 5)
                Debug.Log("[D3Hud] transpiler gated " + gated +
                    " stock HUD calls (expected 5); stock " +
                    "elements may stand.");
        }

        static void Postfix(UIElement __instance)
        {
            D3Hud.DrawPanels(__instance);
        }
    }
}
