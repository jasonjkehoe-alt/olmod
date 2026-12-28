using System;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Track D (Dec 16 2026): Jason reports L2 fps ~20 from
    // opening the first door / first room right, never
    // recovering. The flight log carries no frametime series,
    // so the flip point cannot be pinned from the log alone.
    // This is a named diagnostic earmark: one summary line
    // every 10 s (frames, avg/worst frame ms, player pos) so
    // the next flight log pins when frame time steps up and
    // whether it recovers. Per-frame cost is a few float ops;
    // no scans, no allocations in Update. Remove once the
    // fps cause is proven and fixed (open until then).
    //
    // DEC 27 2026 FPS SLICE A (ranked 1): the 10 s line
    // could not attribute frame time (L4 24 ms median
    // window, chunk renderers FEWER than fast L5).
    // Extended line: p50/p95 frame ms, renderers on by
    // class (chunk from the MPFix cached registry;
    // bot/prop/other/transparent from a cached scene
    // registry), enabled + shadow-casting lights,
    // active ParticleSystems + alive particles, and
    // ActivateChunks full-runs/early-outs/flips/ms.
    // Registry is built once per level and refreshed
    // every 6th window; counting iterates cached
    // arrays only. The summary/refresh frame itself is
    // excluded from the next window's stats, so the
    // probe no longer contaminates worstMs/p95 (the
    // old GetComponentsInChildren census landed in
    // the window it measured). Class split is by
    // ancestor Robot (bot), chunk registry (chunk),
    // material renderQueue >= 3000 (transparent,
    // counted in its own column as well as its class),
    // everything else prop/other. Spawned entities
    // join at the next registry refresh (<=60 s);
    // destroyed entries read null and are skipped.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    public static class D3FpsProbeStartLevel
    {
        static void Postfix()
        {
            try { D3FpsProbe.EnsureDriver(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Fps] driver create failed: " +
                    ex.Message);
            }
        }
    }

    public static class D3FpsProbe
    {
        private static GameObject s_driver;

        internal static void EnsureDriver()
        {
            if (s_driver != null)
                return;
            s_driver = new GameObject("D3FpsProbeDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<D3FpsProbeDriver>();
        }
    }

    public class D3FpsProbeDriver : MonoBehaviour
    {
        private const float kWindowS = 10f;
        private const int kMaxSamples = 8192;
        private float m_windowStart;
        private int m_frames;
        private float m_totalMs;
        private float m_worstMs;
        private readonly float[] m_samples =
            new float[kMaxSamples];
        private readonly float[] m_sorted =
            new float[kMaxSamples];
        private int m_sampleCount;
        private bool m_skipNextFrame;
        private int m_windowIndex;

        // Cached scene registry (see header).
        private object m_registryGeom;
        private int m_registryWindow = -100;
        private Renderer[] m_regRenderers;
        private byte[] m_regClass; // 0 prop/other, 1 bot
        private bool[] m_regTransparent;
        private Light[] m_regLights;
        private ParticleSystem[] m_regParticles;
        // ActivateChunks cumulative stats at last window.
        private long m_lastRuns, m_lastEarly, m_lastFlips;
        private double m_lastChunkMs;

        private void Update()
        {
            float dtMs = Time.unscaledDeltaTime * 1000f;
            if (m_skipNextFrame)
            {
                // Summary/registry frame: exclude so the
                // probe does not contaminate its window.
                m_skipNextFrame = false;
                m_windowStart = Time.unscaledTime;
                return;
            }
            if (m_frames == 0)
                m_windowStart = Time.unscaledTime;
            m_frames++;
            m_totalMs += dtMs;
            if (dtMs > m_worstMs)
                m_worstMs = dtMs;
            if (m_sampleCount < kMaxSamples)
                m_samples[m_sampleCount++] = dtMs;
            if (Time.unscaledTime - m_windowStart < kWindowS)
                return;
            try { Summary(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Fps] summary failed: " +
                    ex.Message);
                enabled = false;
            }
            m_frames = 0;
            m_totalMs = 0f;
            m_worstMs = 0f;
            m_sampleCount = 0;
            m_windowIndex++;
            m_skipNextFrame = true;
        }

        private float Percentile(float q)
        {
            if (m_sampleCount == 0)
                return 0f;
            System.Array.Copy(m_samples, m_sorted,
                m_sampleCount);
            System.Array.Sort(m_sorted, 0, m_sampleCount);
            int idx = (int)(q * (m_sampleCount - 1) + 0.5f);
            if (idx < 0) idx = 0;
            if (idx >= m_sampleCount)
                idx = m_sampleCount - 1;
            return m_sorted[idx];
        }

        private void EnsureRegistry()
        {
            LevelData ld = GameManager.m_level_data;
            object geom = ld != null ? ld.m_geometry : null;
            bool stale = !object.ReferenceEquals(
                    m_registryGeom, geom) ||
                m_regRenderers == null ||
                m_windowIndex - m_registryWindow >= 6;
            if (!stale)
                return;
            m_registryGeom = geom;
            m_registryWindow = m_windowIndex;
            m_regRenderers =
                UnityEngine.Object
                    .FindObjectsOfType<Renderer>();
            m_regClass = new byte[m_regRenderers.Length];
            m_regTransparent =
                new bool[m_regRenderers.Length];
            for (int i = 0; i < m_regRenderers.Length; i++)
            {
                Renderer r = m_regRenderers[i];
                if (r == null) continue;
                m_regClass[i] =
                    r.GetComponentInParent<Robot>() != null
                        ? (byte)1 : (byte)0;
                try
                {
                    Material m = r.sharedMaterial;
                    m_regTransparent[i] = m != null &&
                        m.renderQueue >= 3000;
                }
                catch { m_regTransparent[i] = false; }
            }
            m_regLights =
                UnityEngine.Object.FindObjectsOfType<Light>();
            m_regParticles = UnityEngine.Object
                .FindObjectsOfType<ParticleSystem>();
        }

        private void Summary()
        {
            string pos = "no-ship";
            if (GameManager.m_player_ship != null)
            {
                Vector3 p =
                    GameManager.m_player_ship.transform.position;
                pos = "(" + p.x.ToString("F0") + "," +
                    p.y.ToString("F0") + "," +
                    p.z.ToString("F0") + ")";
            }
            EnsureRegistry();

            int chunkOn, chunkTotal, chunksOn, chunksTotal;
            MPFixGhostProjectiles_ChunkManager_ActivateChunks
                .ChunkRendererCounts(out chunkOn,
                    out chunkTotal, out chunksOn,
                    out chunksTotal);
            int botOn = 0, botTotal = 0;
            int propOn = 0, propTotal = 0;
            int transpOn = 0, transpTotal = 0;
            if (m_regRenderers != null)
            {
                for (int i = 0;
                     i < m_regRenderers.Length; i++)
                {
                    Renderer r = m_regRenderers[i];
                    if (r == null) continue;
                    // Chunk renderers are counted from
                    // the MPFix registry; exclude sm_*
                    // here so classes do not double
                    // count geometry.
                    if (r.gameObject.name
                            .StartsWith("sm_"))
                        continue;
                    bool on = r.enabled &&
                        r.gameObject.activeInHierarchy;
                    if (m_regClass[i] == 1)
                    {
                        botTotal++;
                        if (on) botOn++;
                    }
                    else
                    {
                        propTotal++;
                        if (on) propOn++;
                    }
                    if (m_regTransparent[i])
                    {
                        transpTotal++;
                        if (on) transpOn++;
                    }
                }
            }
            int lightsOn = 0, lightsShadow = 0,
                lightsTotal = 0;
            if (m_regLights != null)
            {
                for (int i = 0; i < m_regLights.Length; i++)
                {
                    Light l = m_regLights[i];
                    if (l == null) continue;
                    lightsTotal++;
                    if (l.enabled &&
                        l.gameObject.activeInHierarchy)
                    {
                        lightsOn++;
                        if (l.shadows != LightShadows.None)
                            lightsShadow++;
                    }
                }
            }
            int psActive = 0, psTotal = 0, particles = 0;
            if (m_regParticles != null)
            {
                for (int i = 0;
                     i < m_regParticles.Length; i++)
                {
                    ParticleSystem ps = m_regParticles[i];
                    if (ps == null) continue;
                    psTotal++;
                    if (ps.gameObject.activeInHierarchy &&
                        ps.isPlaying)
                    {
                        psActive++;
                        particles += ps.particleCount;
                    }
                }
            }
            long runs, early, flips;
            double chunkMs, chunkMsMax;
            MPFixGhostProjectiles_ChunkManager_ActivateChunks
                .ActivateStats(out runs, out early,
                    out flips, out chunkMs, out chunkMsMax);
            long dRuns = runs - m_lastRuns;
            long dEarly = early - m_lastEarly;
            long dFlips = flips - m_lastFlips;
            double dChunkMs = chunkMs - m_lastChunkMs;
            m_lastRuns = runs;
            m_lastEarly = early;
            m_lastFlips = flips;
            m_lastChunkMs = chunkMs;

            Debug.Log("[D3Fps] frames=" + m_frames +
                " avgMs=" +
                (m_totalMs / m_frames).ToString("F1") +
                " p50Ms=" + Percentile(0.50f)
                    .ToString("F1") +
                " p95Ms=" + Percentile(0.95f)
                    .ToString("F1") +
                " worstMs=" + m_worstMs.ToString("F1") +
                " frameCount=" + Time.frameCount +
                " player=" + pos +
                " nanItems=" + ItemNanGuard.s_nanItems +
                " nanMoving=" + ItemNanGuard.s_nanMoving +
                " neutralized=" +
                ItemNanGuard.s_neutralized +
                " chunks=" + chunksOn + "/" + chunksTotal +
                " chunkRenderers=" + chunkOn + "/" +
                chunkTotal +
                " botRenderers=" + botOn + "/" + botTotal +
                " propRenderers=" + propOn + "/" +
                propTotal +
                " transparent=" + transpOn + "/" +
                transpTotal +
                " lights=" + lightsOn + "/" + lightsTotal +
                " shadowLights=" + lightsShadow +
                " lightGated=" +
                LightBudget.GatedOffCount +
                " particleSystems=" + psActive + "/" +
                psTotal +
                " particles=" + particles +
                " chunkRuns=" + dRuns +
                " chunkEarlyOuts=" + dEarly +
                " chunkFlips=" + dFlips +
                " chunkMs=" + dChunkMs.ToString("F2") +
                " chunkMsMax=" +
                chunkMsMax.ToString("F2"));
        }
    }
}
