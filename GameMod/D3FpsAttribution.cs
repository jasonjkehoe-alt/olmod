using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Dec 28 2026 FPS probe (Jason 18:08: detailed
    // per-cause attribution, squeeze max). Extends the
    // D3Fps census line with measured CPU time per class:
    //   chunk   ActivateChunks (existing stats, read here)
    //   guide   GuidebotBnodeNavCore.Plan + GuideBotCommands
    //   botai   stock Robot.Update (all bots)
    //   consum  every GameMod driver Update/LateUpdate,
    //           aggregated + top-5 named in summary
    //   automap Automap.MarkChunksAsVisible + explored
    //   log     Debug.Log* count/chars (spam volume)
    //   gc      collection counts + managed heap delta
    //   phys    FixedUpdate steps per frame (driver count)
    //   render  frame dt minus measured update phase
    //           (render + physics + present/vsync wait;
    //           UnityStats draw calls are editor-only in
    //           2017.4, renderer/light/particle counts on
    //           the [D3Fps] line are the draw proxy)
    //   probe   this probe's own measured overhead
    // Summary every 10 s: [D3FpsAttr] level/pos p50/p95/
    // p99/worst frame ms, per-class avg ms/frame, worst
    // frame class breakdown + position, GC/log/phys/probe.
    // A/B toggles: F10 cycles probe states (all on ->
    // log-suppress -> consumers-measured-only-off ->
    // automap-marking-off -> all on); state logged loud.
    // Toggles only gate probe-adjacent behaviour named in
    // ToggleName; gameplay consumers are never disabled
    // by default. Overhead is measured, not asserted.
    public static class D3FpsAttr
    {
        public const int kChunk = 0, kGuide = 1, kBotAi = 2,
            kConsum = 3, kAutomap = 4, kLog = 5, kProbe = 6,
            kClassCount = 7;
        public static readonly string[] ClassNames = {
            "chunk", "guide", "botai", "consum", "automap",
            "log", "probe" };

        // Window accumulators (Stopwatch ticks).
        internal static readonly long[] s_ticks =
            new long[kClassCount];
        internal static readonly long[] s_calls =
            new long[kClassCount];
        internal static readonly Dictionary<string, long>
            s_byName = new Dictionary<string, long>();
        internal static long s_logLines, s_logChars;
        internal static int s_toggle;
        internal static bool s_installed;

        // Pure decisions (harness).
        public static string ToggleName(int toggle)
        {
            switch (((toggle % 6) + 6) % 6)
            {
                case 1: return "log-suppress";
                case 2: return "consumer-timing-off";
                case 3: return "automap-marking-off";
                case 4: return "budgets-off";
                case 5: return "sleep-on";
                default: return "all-on";
            }
        }
        public static bool LogSuppressed(int toggle)
        { return ((toggle % 6) + 6) % 6 == 1; }
        public static bool ConsumerTimingOff(int toggle)
        { return ((toggle % 6) + 6) % 6 == 2; }
        public static bool AutomapMarkingOff(int toggle)
        { return ((toggle % 6) + 6) % 6 == 3; }
        // Dec 29: F10 A/B states 4/5 -- budgets-off is
        // the Bundle A live bad control (unbounded
        // herd); sleep-on enables Bundle C object sleep
        // (default OFF, flight-feel gate).
        public static bool BudgetsOff(int toggle)
        { return ((toggle % 6) + 6) % 6 == 4; }
        public static bool SleepOn(int toggle)
        { return ((toggle % 6) + 6) % 6 == 5; }
        public static float Percentile(float[] sorted,
            int count, float q)
        {
            if (count <= 0) return 0f;
            int idx = (int)(q * (count - 1) + 0.5f);
            if (idx < 0) idx = 0;
            if (idx >= count) idx = count - 1;
            return sorted[idx];
        }
        public static double TicksToMs(long ticks)
        {
            return ticks * 1000.0 / Stopwatch.Frequency;
        }
        public static double SharePct(double partMs,
            double frameMs)
        {
            return frameMs > 0 ? 100.0 * partMs / frameMs : 0;
        }

        internal static void Add(int cls, long ticks,
            string name)
        {
            if (ticks < 0) return;
            s_ticks[cls] += ticks;
            s_calls[cls]++;
            if (name != null)
            {
                long cur;
                s_byName.TryGetValue(name, out cur);
                s_byName[name] = cur + ticks;
            }
        }

        // Timing stack for nested patched calls.
        [ThreadStatic] private static long[] s_stack;
        [ThreadStatic] private static int s_depth;
        internal static void Push()
        {
            if (s_stack == null) s_stack = new long[64];
            if (s_depth < s_stack.Length)
                s_stack[s_depth] = Stopwatch.GetTimestamp();
            s_depth++;
        }
        internal static long Pop()
        {
            s_depth--;
            if (s_depth < 0) { s_depth = 0; return 0; }
            if (s_depth >= s_stack.Length) return 0;
            return Stopwatch.GetTimestamp() - s_stack[s_depth];
        }

        internal static void Install()
        {
            if (s_installed) return;
            s_installed = true;
            try
            {
                Harmony h = new Harmony("gamemod.d3fpsattr");
                // Stock bot AI.
                Patch(h, typeof(Robot), "Update",
                    nameof(BotAiPre), nameof(BotAiPost));
                // GuideBot BFS plan (core, static).
                Type core = Type.GetType(
                    "GameMod.GuidebotBnodeNavCore");
                if (core != null)
                    Patch(h, core, "Plan",
                        nameof(GuidePre), nameof(GuidePost));
                // Automap stock marking.
                Patch(h, typeof(Automap), "MarkChunksAsVisible",
                    nameof(AutomapPre), nameof(AutomapPost));
                // Log spam volume (count only; suppress
                // toggle drops non-probe lines).
                foreach (string m in new[] {
                    "Log", "LogWarning", "LogError" })
                {
                    MethodInfo mi = typeof(UnityEngine.Debug).GetMethod(m,
                        new[] { typeof(object) });
                    if (mi != null)
                        h.Patch(mi, prefix: new HarmonyMethod(
                            typeof(D3FpsAttr), nameof(LogPre)));
                }
                // Every GameMod driver Update/LateUpdate:
                // sidecar consumer attribution by type.
                int patched = 0;
                foreach (Type t in Assembly.GetExecutingAssembly()
                             .GetTypes())
                {
                    if (t == typeof(D3FpsAttr) ||
                        t == typeof(D3FpsAttrDriver) ||
                        t == typeof(D3FpsProbeDriver))
                        continue;
                    foreach (string mn in new[] {
                        "Update", "LateUpdate" })
                    {
                        MethodInfo mi = t.GetMethod(mn,
                            BindingFlags.Instance |
                            BindingFlags.Public |
                            BindingFlags.NonPublic |
                            BindingFlags.DeclaredOnly,
                            null, Type.EmptyTypes, null);
                        if (mi == null || mi.IsAbstract)
                            continue;
                        try
                        {
                            h.Patch(mi,
                                prefix: new HarmonyMethod(
                                    typeof(D3FpsAttr),
                                    nameof(ConsumPre)),
                                postfix: new HarmonyMethod(
                                    typeof(D3FpsAttr),
                                    nameof(ConsumPost)));
                            patched++;
                        }
                        catch { }
                    }
                }
                UnityEngine.Debug.Log("[D3FpsAttr] installed: " +
                    "botai/guide/automap/log + " + patched +
                    " consumer driver methods timed; F10 " +
                    "cycles A/B toggles");
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.Log("[D3FpsAttr] install " +
                    "failed: " + ex.Message);
            }
        }

        private static void Patch(Harmony h, Type t,
            string method, string pre, string post)
        {
            try
            {
                MethodInfo mi = t.GetMethod(method,
                    BindingFlags.Instance |
                    BindingFlags.Static |
                    BindingFlags.Public |
                    BindingFlags.NonPublic);
                if (mi == null)
                {
                    UnityEngine.Debug.Log("[D3FpsAttr] no " +
                        t.Name + "." + method + " to time");
                    return;
                }
                h.Patch(mi,
                    prefix: new HarmonyMethod(
                        typeof(D3FpsAttr), pre),
                    postfix: new HarmonyMethod(
                        typeof(D3FpsAttr), post));
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.Log("[D3FpsAttr] patch " +
                    t.Name + "." + method + " failed: " +
                    ex.Message);
            }
        }

        internal static void BotAiPre() { Push(); }
        internal static void BotAiPost()
        { Add(kBotAi, Pop(), null); }
        internal static void GuidePre() { Push(); }
        internal static void GuidePost()
        { Add(kGuide, Pop(), "GuidebotPlan"); }
        internal static void AutomapPre() { Push(); }
        internal static void AutomapPost()
        { Add(kAutomap, Pop(), null); }

        internal static bool LogPre(object message)
        {
            long t0 = Stopwatch.GetTimestamp();
            s_logLines++;
            string s = message as string;
            if (s != null) s_logChars += s.Length;
            Add(kLog, Stopwatch.GetTimestamp() - t0, null);
            if (LogSuppressed(s_toggle) && s != null &&
                !s.StartsWith("[D3Fps"))
                return false; // A/B: drop spam, keep probe
            return true;
        }

        internal static void ConsumPre(object __instance)
        {
            if (ConsumerTimingOff(s_toggle)) return;
            Push();
        }
        internal static void ConsumPost(object __instance)
        {
            if (ConsumerTimingOff(s_toggle)) return;
            string name = __instance != null
                ? __instance.GetType().Name : "?";
            int cls = name.IndexOf("GuideBot") >= 0 ||
                      name.IndexOf("Guidebot") >= 0
                ? kGuide : kConsum;
            Add(cls, Pop(), name);
        }
    }

    [DefaultExecutionOrder(-10000)]
    public class D3FpsAttrDriver : MonoBehaviour
    {
        private const float kWindowS = 10f;
        private const int kMaxSamples = 8192;
        private float m_windowStart;
        private int m_frames;
        private float m_totalMs, m_worstMs;
        private readonly float[] m_samples =
            new float[kMaxSamples];
        private readonly float[] m_sorted =
            new float[kMaxSamples];
        private int m_sampleCount;
        private bool m_skipNext;
        private long m_frameStartTs, m_updateEndTs;
        private double m_updatePhaseMs, m_renderMs;
        private int m_fixedSteps, m_fixedStepsWindow;
        private int[] m_gcStart = new int[3];
        private long m_heapStart;
        private string m_worstDesc = "none";
        private long[] m_lastTicks = new long[D3FpsAttr.kClassCount];
        private long m_lastLogLines, m_lastLogChars;
        private double m_lastChunkMs;
        private bool m_started;

        private void Start()
        {
            D3FpsAttr.Install();
            ResetWindow();
        }

        private void ResetWindow()
        {
            m_windowStart = Time.unscaledTime;
            m_frames = 0; m_totalMs = 0f; m_worstMs = 0f;
            m_sampleCount = 0;
            m_updatePhaseMs = 0; m_renderMs = 0;
            m_fixedStepsWindow = 0;
            for (int g = 0; g < 3; g++)
                m_gcStart[g] = GC.CollectionCount(g);
            m_heapStart = GC.GetTotalMemory(false);
            m_worstDesc = "none";
            for (int i = 0; i < D3FpsAttr.kClassCount; i++)
                m_lastTicks[i] = D3FpsAttr.s_ticks[i];
            m_lastLogLines = D3FpsAttr.s_logLines;
            m_lastLogChars = D3FpsAttr.s_logChars;
            D3FpsAttr.s_byName.Clear();
            double cm; long r, e, f; double mx;
            try
            {
                MPFixGhostProjectiles_ChunkManager_ActivateChunks
                    .ActivateStats(out r, out e, out f,
                        out cm, out mx);
                m_lastChunkMs = cm;
            }
            catch { m_lastChunkMs = 0; }
            m_started = true;
        }

        private void FixedUpdate() { m_fixedSteps++; }

        private void Update()
        {
            long t0 = Stopwatch.GetTimestamp();
            m_frameStartTs = t0;
            if (Input.GetKeyDown(KeyCode.F10))
            {
                D3FpsAttr.s_toggle++;
                UnityEngine.Debug.Log("[D3FpsAttr] A/B toggle" +
                    " -> " + D3FpsAttr.ToggleName(
                        D3FpsAttr.s_toggle) +
                    " (F10 cycles)");
            }
            float dtMs = Time.unscaledDeltaTime * 1000f;
            if (m_skipNext || !m_started)
            {
                m_skipNext = false;
                ResetWindow();
                return;
            }
            m_frames++;
            m_totalMs += dtMs;
            m_fixedStepsWindow += m_fixedSteps;
            m_fixedSteps = 0;
            if (m_sampleCount < kMaxSamples)
                m_samples[m_sampleCount++] = dtMs;
            if (dtMs > m_worstMs && m_frames > 5)
            {
                m_worstMs = dtMs;
                m_worstDesc = DescribeWorst(dtMs);
            }
            D3FpsAttr.Add(D3FpsAttr.kProbe,
                Stopwatch.GetTimestamp() - t0, null);
            if (Time.unscaledTime - m_windowStart >= kWindowS)
            {
                try { Summary(); }
                catch (Exception ex)
                {
                    UnityEngine.Debug.Log(
                        "[D3FpsAttr] summary failed: " +
                        ex.Message);
                }
                m_skipNext = true;
            }
        }

        private void LateUpdate()
        {
            // Update phase = frame start to LateUpdate;
            // remainder of frame dt is render/physics/
            // present, attributed at next Update via dt.
            m_updateEndTs = Stopwatch.GetTimestamp();
            if (m_frameStartTs > 0)
                m_updatePhaseMs += D3FpsAttr.TicksToMs(
                    m_updateEndTs - m_frameStartTs);
        }

        private string DescribeWorst(float dtMs)
        {
            string pos = "no-ship";
            try
            {
                if (GameManager.m_player_ship != null)
                {
                    Vector3 p = GameManager.m_player_ship
                        .transform.position;
                    pos = "(" + p.x.ToString("F0") + "," +
                        p.y.ToString("F0") + "," +
                        p.z.ToString("F0") + ")";
                }
            }
            catch { }
            return "worstMs=" + dtMs.ToString("F1") +
                " at " + pos + " frame=" + Time.frameCount;
        }

        private void Summary()
        {
            long t0 = Stopwatch.GetTimestamp();
            System.Array.Copy(m_samples, m_sorted,
                m_sampleCount);
            System.Array.Sort(m_sorted, 0, m_sampleCount);
            float p50 = D3FpsAttr.Percentile(m_sorted,
                m_sampleCount, 0.50f);
            float p95 = D3FpsAttr.Percentile(m_sorted,
                m_sampleCount, 0.95f);
            float p99 = D3FpsAttr.Percentile(m_sorted,
                m_sampleCount, 0.99f);
            double avg = m_frames > 0
                ? m_totalMs / m_frames : 0;
            double updateAvg = m_frames > 0
                ? m_updatePhaseMs / m_frames : 0;
            double renderAvg = Math.Max(0, avg - updateAvg);

            // Chunk class from existing ActivateChunks stats.
            double chunkMs = 0;
            try
            {
                long r, e, f; double cm, mx;
                MPFixGhostProjectiles_ChunkManager_ActivateChunks
                    .ActivateStats(out r, out e, out f,
                        out cm, out mx);
                chunkMs = cm - m_lastChunkMs;
            }
            catch { }

            string cls = "";
            for (int i = 0; i < D3FpsAttr.kClassCount; i++)
            {
                double ms = i == D3FpsAttr.kChunk
                    ? chunkMs
                    : D3FpsAttr.TicksToMs(
                        D3FpsAttr.s_ticks[i] - m_lastTicks[i]);
                double per = m_frames > 0 ? ms / m_frames : 0;
                cls += " " + D3FpsAttr.ClassNames[i] + "Ms=" +
                    per.ToString("F3") + "(" +
                    D3FpsAttr.SharePct(per, avg)
                        .ToString("F0") + "%)";
            }
            // Top-5 consumer drivers by name.
            var top = new List<KeyValuePair<string, long>>(
                D3FpsAttr.s_byName);
            top.Sort((a, b) => b.Value.CompareTo(a.Value));
            string topStr = "";
            for (int i = 0; i < Math.Min(5, top.Count); i++)
            {
                double per = m_frames > 0
                    ? D3FpsAttr.TicksToMs(top[i].Value) /
                        m_frames : 0;
                topStr += " " + top[i].Key + "=" +
                    per.ToString("F3");
            }
            int gc0 = GC.CollectionCount(0) - m_gcStart[0];
            int gc1 = GC.CollectionCount(1) - m_gcStart[1];
            int gc2 = GC.CollectionCount(2) - m_gcStart[2];
            double heapMB = (GC.GetTotalMemory(false) -
                m_heapStart) / 1048576.0;
            long logLines = D3FpsAttr.s_logLines -
                m_lastLogLines;
            long logKB = (D3FpsAttr.s_logChars -
                m_lastLogChars) / 1024;
            string level = "?";
            try
            {
                var sc = D3Sidecar.Get();
                if (sc != null) level = sc.LevelTag;
            }
            catch { }
            double probeUs = m_frames > 0
                ? D3FpsAttr.TicksToMs(
                    D3FpsAttr.s_ticks[D3FpsAttr.kProbe] -
                    m_lastTicks[D3FpsAttr.kProbe]) * 1000.0 /
                    m_frames : 0;

            UnityEngine.Debug.Log("[D3FpsAttr] level=" + level +
                " frames=" + m_frames +
                " avgMs=" + avg.ToString("F1") +
                " p50Ms=" + p50.ToString("F1") +
                " p95Ms=" + p95.ToString("F1") +
                " p99Ms=" + p99.ToString("F1") +
                " " + m_worstDesc +
                " updateMs=" + updateAvg.ToString("F2") +
                " renderWaitMs=" + renderAvg.ToString("F2") +
                cls +
                " physStepsPerFrame=" + (m_frames > 0
                    ? ((double)m_fixedStepsWindow / m_frames)
                        .ToString("F2") : "0") +
                " gc=" + gc0 + "/" + gc1 + "/" + gc2 +
                " heapDeltaMB=" + heapMB.ToString("F1") +
                " logLines=" + logLines +
                " logKB=" + logKB +
                " probeUsPerFrame=" + probeUs.ToString("F0") +
                " toggle=" + D3FpsAttr.ToggleName(
                    D3FpsAttr.s_toggle) +
                D3FrameBudget.SummaryString() +
                D3HotCold.SummaryString() +
                D3ObjectSleep.SummaryString() +
                D3MineView.SummaryString() +
                " topConsumersMs:" + topStr);
            D3FpsAttr.Add(D3FpsAttr.kProbe,
                Stopwatch.GetTimestamp() - t0, null);
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    public static class D3FpsAttrStartLevel
    {
        static void Postfix()
        {
            try
            {
                if (UnityEngine.Object.FindObjectOfType<
                        D3FpsAttrDriver>() == null)
                {
                    var go = new GameObject("D3FpsAttrDriver");
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    go.AddComponent<D3FpsAttrDriver>();
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.Log("[D3FpsAttr] driver " +
                    "create failed: " + ex.Message);
            }
        }
    }

    // Dec 28 headless FPS census (Jason add): arg-gated
    // ONLY, never active in a normal flight (no arg = no
    // driver, loud log when active). Usage:
    //   olmod.exe -modded -d3fpscensus=<levelNum>,<dwellSec>
    // Loads d3_campaign level via stock CreateNewGame,
    // teleports ship through spawn / energy centers /
    // guidebot-leg waypoints / robot instances, dwelling
    // dwellSec at each (probe summary window is 10 s),
    // logs [D3FpsCensus] markers, then quits. Saves are
    // never written by the census (no save call; backup
    // + manifest around the run regardless).
    public class D3FpsCensusDriver : MonoBehaviour
    {
        private int m_levelNum = 1;
        private float m_dwell = 12f;
        private int m_maxPts = 99;
        private float m_t0;
        private int m_phase; // 0 wait menu, 1 loading, 2 route
        private readonly List<Vector3> m_points =
            new List<Vector3>();
        private readonly List<string> m_names =
            new List<string>();
        private int m_idx = -1;
        private float m_nextAt;

        public static bool TryParseArg(out int level,
            out float dwell, out int maxPts)
        {
            level = 1; dwell = 12f; maxPts = 99;
            foreach (string a in
                Environment.GetCommandLineArgs())
            {
                if (!a.StartsWith("-d3fpscensus="))
                    continue;
                string[] parts = a.Substring(13).Split(',');
                int lv; float dw;
                if (parts.Length >= 1 &&
                    int.TryParse(parts[0], out lv))
                    level = lv;
                if (parts.Length >= 2 &&
                    float.TryParse(parts[1],
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out dw))
                    dwell = dw;
                int mp;
                if (parts.Length >= 3 &&
                    int.TryParse(parts[2], out mp))
                    maxPts = mp;
                return true;
            }
            return false;
        }

        private void Start()
        {
            int lv; float dw; int mp;
            if (!TryParseArg(out lv, out dw, out mp))
            {
                Destroy(gameObject);
                return;
            }
            m_levelNum = lv; m_dwell = dw; m_maxPts = mp;
            m_t0 = Time.unscaledTime;
            UnityEngine.Debug.Log("[D3FpsCensus] ACTIVE " +
                "level=" + lv + " dwell=" + dw +
                " batch=" + (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null));
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            if (now - m_t0 > 600f)
            {
                UnityEngine.Debug.Log("[D3FpsCensus] " +
                    "timeout quit");
                Application.Quit();
                return;
            }
            try
            {
                if (m_phase == 0)
                {
                    if (now - m_t0 < 8f) return;
                    Mission mission =
                        GameManager.FindMission("d3_campaign");
                    if (mission == null)
                    {
                        UnityEngine.Debug.Log("[D3FpsCensus] " +
                            "d3_campaign mission not found");
                        Application.Quit();
                        return;
                    }
                    string err = null;
                    mission = GameManager.OpenMission(mission,
                        ref err);
                    UnityEngine.Debug.Log("[D3FpsCensus] " +
                        "mission opened levels=" +
                        (mission != null
                            ? mission.NumLevels.ToString()
                            : "null") + " err=" + err);
                    if (mission == null)
                    {
                        Application.Quit();
                        return;
                    }
                    UnityEngine.Debug.Log("[D3FpsCensus] " +
                        "CreateNewGame level " + m_levelNum);
                    GameplayManager.CreateNewGame(mission,
                        m_levelNum - 1);
                    GameplayManager.LoadLevel(GameplayManager.m_level_info); GameplayManager.AllowSceneActivation(); MenuManager.ChangeMenuState(MenuState.PLAY_GAME);
                    m_phase = 1;
                    m_nextAt = now + 20f;
                }
                else if (m_phase == 1)
                {
                    if (!GameplayManager.LevelIsLoaded ||
                        GameManager.m_player_ship == null ||
                        D3Sidecar.Get() == null)
                    {
                        if (now > m_nextAt + 120f)
                        {
                            UnityEngine.Debug.Log(
                                "[D3FpsCensus] level load " +
                                "timeout quit");
                            Application.Quit();
                        }
                        return;
                    }
                    if (now < m_nextAt) return;
                    // Dec 28 squeeze2: census LoadLevel path
                    // bypasses the StartLevel postfix that
                    // spawns the attr driver, so the all15
                    // sweep measured nothing (attrWin=0 on
                    // 11/15). Spawn it here, census-only.
                    if (UnityEngine.Object.FindObjectOfType<
                            D3FpsAttrDriver>() == null)
                    {
                        var ago = new GameObject(
                            "D3FpsAttrDriver");
                        UnityEngine.Object
                            .DontDestroyOnLoad(ago);
                        ago.AddComponent<D3FpsAttrDriver>();
                        UnityEngine.Debug.Log(
                            "[D3FpsCensus] attr driver " +
                            "spawned by census");
                    }
                    // Dec 28 census validity: direct
                    // LoadLevel sometimes leaves game_state
                    // non-GAMEPLAY and StartLevel postfixes
                    // unfired (ScriptState/EntityGate/
                    // LightBudget absent -> consum under-
                    // measured, invalid A/B). Census-only:
                    // force GAMEPLAY and init any missing
                    // StartLevel consumer, loud in log.
                    try
                    {
                        UnityEngine.Debug.Log(
                            "[D3FpsCensus] validity game_state=" +
                            GameManager.m_game_state +
                            " inGameplay=" +
                            LevelSession.InGameplay());
                        GameManager.m_game_state =
                            GameManager.GameState.GAMEPLAY;
                        if (UnityEngine.Object
                                .FindObjectOfType<
                                    EntityGateDriver>() == null)
                        {
                            EntityDistanceGate.StartLevel();
                            LightBudget.StartLevel();
                            UnityEngine.Debug.Log(
                                "[D3FpsCensus] EntityGate+" +
                                "LightBudget init by census");
                        }
                        if (UnityEngine.Object
                                .FindObjectOfType<
                                    ScriptStateDriver>() == null)
                        {
                            ScriptState.StartLevel();
                            UnityEngine.Debug.Log(
                                "[D3FpsCensus] ScriptState " +
                                "init by census");
                        }
                    }
                    catch (Exception vex)
                    {
                        UnityEngine.Debug.Log(
                            "[D3FpsCensus] validity init " +
                            "failed: " + vex.Message);
                    }
                    BuildRoute();
                    m_phase = 2;
                    m_idx = -1;
                    m_nextAt = now;
                }
                else
                {
                    if (now < m_nextAt) return;
                    m_idx++;
                    if (m_idx >= m_points.Count)
                    {
                        UnityEngine.Debug.Log("[D3FpsCensus] " +
                            "route done, quit");
                        Application.Quit();
                        return;
                    }
                    Teleport(m_points[m_idx], m_names[m_idx]);
                    m_nextAt = now + m_dwell;
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.Log("[D3FpsCensus] error: " +
                    ex);
                Application.Quit();
            }
        }

        private void BuildRoute()
        {
            var ship = GameManager.m_player_ship;
            m_points.Add(ship.transform.position);
            m_names.Add("spawn");
            try
            {
                var root = D3Sidecar.Get().Root;
                var centers = root["energy_centers"] as
                    Newtonsoft.Json.Linq.JArray;
                if (centers != null)
                    foreach (var c in centers)
                    {
                        m_points.Add(ReadPos(c["pos"]));
                        m_names.Add("energy_center_room" +
                            (string)c["room"]);
                    }
                var legs = root["guidebot_legs"] as
                    Newtonsoft.Json.Linq.JArray;
                if (legs != null)
                {
                    var wps = new List<Vector3>();
                    foreach (var leg in legs)
                    {
                        var arr = leg["waypoints"] as
                            Newtonsoft.Json.Linq.JArray;
                        if (arr == null) continue;
                        foreach (var w in arr)
                            wps.Add(ReadPos(w));
                    }
                    int step = Math.Max(1, wps.Count / 6);
                    for (int i = 0; i < wps.Count; i += step)
                    {
                        m_points.Add(wps[i]);
                        m_names.Add("guidebot_wp" + i);
                    }
                }
                var robots = root["robots"] as
                    Newtonsoft.Json.Linq.JArray;
                if (robots != null)
                {
                    int added = 0;
                    foreach (var r in robots)
                    {
                        var inst = r["instances"] as
                            Newtonsoft.Json.Linq.JArray;
                        if (inst == null || inst.Count == 0)
                            continue;
                        m_points.Add(ReadPos(inst[0]["pos"]));
                        m_names.Add("robot_" +
                            (string)r["gname"]);
                        if (++added >= 4) break;
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.Log("[D3FpsCensus] route " +
                    "build partial: " + ex.Message);
            }
            while (m_points.Count > m_maxPts)
            {
                m_points.RemoveAt(m_points.Count - 1);
                m_names.RemoveAt(m_names.Count - 1);
            }
            UnityEngine.Debug.Log("[D3FpsCensus] route " +
                m_points.Count + " points: " +
                string.Join(",", m_names.ToArray()));
            try { ship.m_cannot_die = true; } catch { }
        }

        private static Vector3 ReadPos(
            Newtonsoft.Json.Linq.JToken tok)
        {
            var a = tok as Newtonsoft.Json.Linq.JArray;
            if (a == null || a.Count < 3) return Vector3.zero;
            return new Vector3((float)a[0], (float)a[1],
                (float)a[2]);
        }

        private void Teleport(Vector3 pos, string name)
        {
            var ship = GameManager.m_player_ship;
            ship.transform.position = pos;
            try
            {
                var rb = ship.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.velocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
            }
            catch { }
            UnityEngine.Debug.Log("[D3FpsCensus] at=" + name +
                " pos=(" + pos.x.ToString("F0") + "," +
                pos.y.ToString("F0") + "," +
                pos.z.ToString("F0") + ") dwell=" + m_dwell);
        }
    }

    [HarmonyPatch(typeof(GameManager), "Awake")]
    public static class D3FpsCensusBootstrap
    {
        static void Postfix()
        {
            try
            {
                int lv; float dw; int mp;
                if (!D3FpsCensusDriver.TryParseArg(out lv,
                        out dw, out mp))
                    return;
                var go = new GameObject("D3FpsCensusDriver");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<D3FpsCensusDriver>();
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.Log("[D3FpsCensus] " +
                    "bootstrap failed: " + ex.Message);
            }
        }
    }

}
