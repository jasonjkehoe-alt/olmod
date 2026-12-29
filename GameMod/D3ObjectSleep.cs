using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Dec 29 2026 Bundle C (clean-room spec): object
    // sleep ONLY far/idle/unaware, default OFF (F10
    // state "sleep-on"), flight-feel gate named.
    // Scope honesty: sleep gates GameMod per-bot
    // drivers (keyframe anim eval) only; stock AI,
    // damage, physics, doors, forcefields, matcens,
    // script timers are NEVER slept, so wake-on-damage
    // cannot be missed -- the bot still takes damage
    // and stock AI still reacts; sleep only stops our
    // cosmetic driver work. Stock-AI tick sleep is a
    // named earmark, not shipped: wake semantics for
    // stock AI are not provable headless.
    // Wake radius 220 m > entity gate 185 m > chunk
    // cull 140 m > D3 sight cap 120 m (Insane sight
    // tier, Dec 29 all-bot awaken) and > any bot
    // weapon engagement range in our consumers;
    // persistant bots (awaken 999) are excluded.
    public static class D3ObjectSleep
    {
        public const float kWakeRadiusM = 220f;
        public const float kSightCapM = 120f;
        public const float kChunkCullM = 140f;
        public const float kEntityGateM = 185f;

        internal static int s_sleeping;
        internal static int s_awareSleeping; // must stay 0
        internal static long s_wakes;

        // Pure decisions (harness).
        public static bool ShouldSleep(float distM,
            bool aware, bool idle, bool excluded)
        {
            return distM > kWakeRadiusM && !aware &&
                idle && !excluded;
        }
        public static bool WakeRadiusSafe()
        {
            return kWakeRadiusM > kEntityGateM &&
                kEntityGateM > kChunkCullM &&
                kChunkCullM > kSightCapM;
        }
        public static bool ExcludedPure(float awakenDist,
            float hp, float hpStart, bool dying)
        {
            return dying || awakenDist > 200f ||
                hp < hpStart - 0.01f;
        }

        internal static bool Enabled
        {
            get { return D3FpsAttr.SleepOn(
                D3FpsAttr.s_toggle); }
        }

        private static readonly HashSet<int> s_asleep =
            new HashSet<int>();
        internal static bool IsSleeping(Robot bot)
        {
            return Enabled && bot != null &&
                s_asleep.Contains(bot.GetInstanceID());
        }
        internal static string SummaryString()
        {
            return " sleep=" + (Enabled ? "ON" : "off") +
                "[sleeping=" + s_sleeping +
                " awareSleeping=" + s_awareSleeping +
                " wakes=" + s_wakes + " wakeR=" +
                kWakeRadiusM + "m]";
        }

        // Staggered scan: one chunk of robots per call
        // (driver 2 Hz), wake immediately on proximity/
        // awareness/damage; catch-up is driver eval
        // resuming next frame (bounded, no backlog).
        private static Robot[] s_robots;
        private static int s_cursor;
        internal static void ScanChunk()
        {
            if (!Enabled)
            {
                if (s_asleep.Count > 0)
                {
                    s_wakes += s_asleep.Count;
                    s_asleep.Clear();
                    s_sleeping = 0;
                }
                return;
            }
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null) return;
            if (s_robots == null || s_cursor == 0)
                s_robots = UnityEngine.Object
                    .FindObjectsOfType<Robot>();
            if (s_robots.Length == 0) return;
            int scan = Math.Min(16, s_robots.Length);
            for (int n = 0; n < scan; n++)
            {
                Robot bot = s_robots[
                    (s_cursor + n) % s_robots.Length];
                if (bot == null) continue;
                int id = bot.GetInstanceID();
                float dist = Vector3.Distance(
                    bot.transform.position,
                    ship.transform.position);
                bool aware = bot.target_visible > 0;
                bool idle = bot.AI_mode ==
                        AIModeType.ASLEEP ||
                    bot.AI_mode == AIModeType.STILL;
                bool excluded = ExcludedPure(
                    bot.AI_awaken_dist, bot.m_hp,
                    bot.m_hp_starting, bot.m_dying);
                bool sleep = ShouldSleep(dist, aware,
                    idle, excluded);
                if (sleep && aware) s_awareSleeping++;
                if (sleep) s_asleep.Add(id);
                else if (s_asleep.Remove(id)) s_wakes++;
            }
            s_cursor = (s_cursor + scan) %
                s_robots.Length;
            s_sleeping = s_asleep.Count;
        }
    }

    [DefaultExecutionOrder(-8000)]
    public class D3ObjectSleepDriver : MonoBehaviour
    {
        private float m_next;
        private void Update()
        {
            if (Time.time < m_next) return;
            m_next = Time.time + 0.5f;
            try { D3ObjectSleep.ScanChunk(); }
            catch { }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    public static class D3ObjectSleepStartLevel
    {
        static void Postfix()
        {
            try
            {
                if (UnityEngine.Object.FindObjectOfType<
                        D3ObjectSleepDriver>() == null)
                {
                    var go = new GameObject(
                        "D3ObjectSleepDriver");
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    go.AddComponent<D3ObjectSleepDriver>();
                    Debug.Log("[D3ObjectSleep] installed " +
                        "default OFF; F10 sleep-on; " +
                        "wakeR=220m>sight120/chunk140/" +
                        "gate185; stock AI/damage never " +
                        "slept; awareSleeping must stay 0");
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[D3ObjectSleep] install " +
                    "failed: " + ex.Message);
            }
        }
    }

    // Bundle D: mine view distance knob, default OFF.
    // Census geometry (chunkMs) ~0.000 and renderWait
    // is vsync-bound, so no portal cull is wired into
    // rendering; knob + fade-before-pop rule exist so
    // a future cull cannot pop. Automap/light ranges
    // untouched by construction (no consumer).
    public static class D3MineView
    {
        public const float kCullM = 220f;
        public const float kFadeStartM = 180f;
        public static bool EnabledDefault()
        { return false; }
        public static bool FadeBeforePop(float fadeStartM,
            float cullM)
        { return fadeStartM < cullM; }
        public static float FadeAlpha(float distM)
        {
            if (distM <= kFadeStartM) return 1f;
            if (distM >= kCullM) return 0f;
            return 1f - (distM - kFadeStartM) /
                (kCullM - kFadeStartM);
        }
        internal static string SummaryString()
        {
            return " mineview=off[cull=" + kCullM +
                " fadeFrom=" + kFadeStartM +
                " geometry census ~0]";
        }
    }
}
