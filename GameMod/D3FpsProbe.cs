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
        private float m_windowStart;
        private int m_frames;
        private float m_totalMs;
        private float m_worstMs;

        private void Update()
        {
            float dtMs = Time.unscaledDeltaTime * 1000f;
            if (m_frames == 0)
                m_windowStart = Time.unscaledTime;
            m_frames++;
            m_totalMs += dtMs;
            if (dtMs > m_worstMs)
                m_worstMs = dtMs;
            if (Time.unscaledTime - m_windowStart < kWindowS)
                return;
            try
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
                Debug.Log("[D3Fps] frames=" + m_frames +
                    " avgMs=" + (m_totalMs / m_frames).ToString("F1") +
                    " worstMs=" + m_worstMs.ToString("F1") +
                    " frameCount=" + Time.frameCount +
                    " player=" + pos);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Fps] summary failed: " + ex.Message);
                enabled = false;
            }
            m_frames = 0;
            m_totalMs = 0f;
            m_worstMs = 0f;
        }
    }
}
