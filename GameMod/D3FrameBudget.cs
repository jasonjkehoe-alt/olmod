using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Dec 29 2026 Bundle A (Jason go: console-ports ideas,
    // clean-room from our own spec; no external code).
    // Per-class frame budgets against thundering herd:
    // expensive reconsiderations that all come due after
    // one slow frame are capped per frame per class; the
    // rest are DEFERRED (queued, re-invoked), never
    // dropped, and complete within bounded frames.
    // Classes: bot visibility, bot target, bot memory/
    // alert scan, matcen production reconsider, script
    // interval/see polls, GuideBot plan (already 0.4 s
    // rate-limited; integrated into counting/summary).
    // Priority bypass: inside the bot's own D3 awaken
    // range (sight tier 80-120 m, floor 50 m) or aware
    // (target_visible>0) bots are never deferred, so
    // detection in the room the player just entered is
    // untouched; only beyond-sight+unaware
    // reconsiderations queue, age-bounded below.
    // Dec 29 Jason L6: the old <50 m bypass + target
    // cap 3/f left far chamber spiders queued behind
    // every far bot in the level (log target maxDefF
    // 446 frames, vis 56) on top of stock 60 m awaken.
    // F10 A/B state
    // "budgets-off" is the live bad control (unbounded).
    public static class D3FrameBudget
    {
        public const int kVis = 0, kTarget = 1, kMemory = 2,
            kMatcen = 3, kScript = 4, kGuide = 5,
            kClassCount = 6;
        public static readonly string[] ClassNames = {
            "vis", "target", "memory", "matcen", "script",
            "guide" };
        // Caps: vis/target/guide per frame; memory per
        // 4 Hz alert scan; matcen per 0.25 s tick;
        // script per poll. All far above steady-state
        // demand; only herd spikes queue, bounded.
        // Dec 29 detection tune: vis 8->16, target
        // 3->8, memory 8->32/scan (alert scan now all
        // bots; 32 per 0.25 s scan cycles ~128 bots/s).
        // botaiMs measured 0.005 ms in the Dec 29 log;
        // herd bound stands, latency does not.
        internal static readonly int[] s_budget = {
            16, 8, 32, 2, 4, 1 };
        public const float kPriorityDistM = 50f;
        // Hard latency bound: a queued reconsideration
        // older than this many frames drains regardless
        // of allowance (~0.25 s at 60 fps), so detection
        // delay is bounded even in a full-level herd.
        public const int kMaxDeferFrames = 15;

        private static int s_frame = -1;
        private static readonly int[] s_used =
            new int[kClassCount];
        internal static readonly long[] s_deferred =
            new long[kClassCount];
        internal static readonly long[] s_completed =
            new long[kClassCount];
        internal static readonly int[] s_maxDeferFrames =
            new int[kClassCount];
        internal static readonly int[] s_maxPerFrame =
            new int[kClassCount];
        internal static bool s_bypass; // re-invoke guard

        // ---- Pure decisions (harness) ----
        public static int BudgetFor(int cls)
        {
            return cls >= 0 && cls < kClassCount
                ? s_budget[cls] : 0;
        }
        // Simulate n items all due frame 0. Returns
        // frames to drain (1 = all same frame).
        public static int HerdDrainFrames(int n, int cls,
            bool enabled)
        {
            if (n <= 0) return 0;
            if (!enabled) return 1;
            int b = BudgetFor(cls);
            if (b <= 0) return int.MaxValue;
            return (n + b - 1) / b;
        }
        public static int HerdMaxPerFrame(int n, int cls,
            bool enabled)
        {
            if (n <= 0) return 0;
            if (!enabled) return n;
            return Math.Min(n, BudgetFor(cls));
        }
        // Max deferral (frames) for the last item.
        public static int HerdMaxDeferral(int n, int cls,
            bool enabled)
        {
            int d = HerdDrainFrames(n, cls, enabled);
            return d <= 0 ? 0 : d - 1;
        }
        public static bool PriorityBypass(float distM,
            int targetVisible)
        {
            return PriorityBypass(distM, targetVisible,
                0f);
        }
        // Bypass inside the bot's D3 awaken range: a bot
        // that should see the player this frame is never
        // queued behind beyond-sight bots.
        public static bool PriorityBypass(float distM,
            int targetVisible, float awakenDistM)
        {
            return PriorityBypass(distM, targetVisible,
                awakenDistM, 0f);
        }
        // Dec 29 2026 turret firing consumer: bypass
        // radius is max(awaken, fire) -- a turret whose
        // D3 weapon range exceeds its sight tier
        // (Repeater Trainee awaken 80, fire 128; Pest
        // awaken 80, fire 121) was visibility-queued
        // inside its own fire range, target_visible
        // stale 0, MaybeFire declining on the stock
        // last-seen refire trap (L7 log: 32 declined
        // probes, dist med 54 max 115, LOS clear).
        // A bot that may legally fire this frame is
        // never queued behind beyond-range bots.
        public static bool PriorityBypass(float distM,
            int targetVisible, float awakenDistM,
            float fireDistM)
        {
            float r = kPriorityDistM;
            if (awakenDistM > r) r = awakenDistM;
            if (fireDistM > r) r = fireDistM;
            return targetVisible > 0 || distM <= r;
        }
        public static bool DeferAgeExpired(int ageFrames)
        {
            return ageFrames >= kMaxDeferFrames;
        }
        // Dec 29 2026 triage drain fix: Robot.FixedUpdate
        // runs before the driver Update, so fresh far
        // bots consumed the whole per-frame budget and
        // DrainQueue (same frameCount, s_used full)
        // drained ~0.64/frame against a budget of 3
        // (target maxDefF 49 frames; audit's 1444/2097
        // was a cumulative-counter misread). The drain
        // now owns a reserved per-class allowance equal
        // to the class budget, independent of fresh
        // acquisitions: queue drains at budget/frame
        // guaranteed, total per frame <= 2x budget.
        public static int DrainAllowance(int cls)
        {
            return BudgetFor(cls);
        }
        public static int DrainFramesReserved(int q,
            int cls, int freshUsedThisFrame)
        {
            // Reserved allowance ignores fresh usage.
            if (q <= 0) return 0;
            int a = DrainAllowance(cls);
            if (a <= 0) return int.MaxValue;
            return (q + a - 1) / a;
        }
        // Bounded completion: queue of q drains within
        // ceil(q/budget) frames, always finite.
        public static bool BoundedDrain(int q, int cls)
        {
            return BudgetFor(cls) > 0 &&
                HerdDrainFrames(q, cls, true) < 100000;
        }

        internal static bool Enabled
        {
            get { return !D3FpsAttr.BudgetsOff(
                D3FpsAttr.s_toggle); }
        }

        private static void RollFrame()
        {
            int f = Time.frameCount;
            if (f == s_frame) return;
            s_frame = f;
            for (int i = 0; i < kClassCount; i++)
                s_used[i] = 0;
        }

        // Acquire a slot this frame. false = defer.
        internal static bool TryAcquire(int cls)
        {
            if (!Enabled || s_bypass) return true;
            RollFrame();
            if (s_used[cls] >= s_budget[cls])
            {
                s_deferred[cls]++;
                return false;
            }
            s_used[cls]++;
            if (s_used[cls] > s_maxPerFrame[cls])
                s_maxPerFrame[cls] = s_used[cls];
            return true;
        }
        internal static void NoteDeferredDone(int cls,
            int deferFrames)
        {
            s_completed[cls]++;
            if (deferFrames > s_maxDeferFrames[cls])
                s_maxDeferFrames[cls] = deferFrames;
        }
        internal static void NoteGuidePlan()
        {
            // GuideBot plan already rate-limited to one
            // per 0.4 s (PlanDue); count it in-class so
            // the summary shows the integrated budget.
            RollFrame();
            s_used[kGuide]++;
            if (s_used[kGuide] > s_maxPerFrame[kGuide])
                s_maxPerFrame[kGuide] = s_used[kGuide];
            s_completed[kGuide]++;
        }

        internal static string SummaryString()
        {
            string s = " budgets=" +
                (Enabled ? "on" : "OFF") + "[";
            for (int i = 0; i < kClassCount; i++)
            {
                if (i > 0) s += " ";
                s += ClassNames[i] + ":" + s_budget[i] +
                    "/f def=" + s_deferred[i] +
                    " done=" + s_completed[i] +
                    " maxDefF=" + s_maxDeferFrames[i] +
                    " maxPerF=" + s_maxPerFrame[i];
            }
            return s + "]";
        }

        // ---- Deferred re-invoke queue (vis/target) ----
        private class Deferred
        {
            public Robot Bot; public int Cls;
            public int FirstFrame;
        }
        private static readonly Queue<Deferred> s_queue =
            new Queue<Deferred>();
        private static readonly HashSet<long> s_queued =
            new HashSet<long>();
        private static int s_drainFrame = -1;
        private static readonly int[] s_drainUsed =
            new int[kClassCount];
        private static MethodInfo s_visMethod;
        private static MethodInfo s_targetMethod;

        internal static void ResetForLevel()
        {
            s_queue.Clear();
            s_queued.Clear();
            s_frame = -1;
            s_drainFrame = -1;
            for (int i = 0; i < kClassCount; i++)
            {
                s_used[i] = 0;
                s_drainUsed[i] = 0;
                s_deferred[i] = 0;
                s_completed[i] = 0;
                s_maxDeferFrames[i] = 0;
                s_maxPerFrame[i] = 0;
            }
        }

        internal static void Enqueue(Robot bot, int cls)
        {
            long key = ((long)bot.GetInstanceID() << 3) |
                (uint)cls;
            if (s_queued.Contains(key)) return;
            s_queued.Add(key);
            s_queue.Enqueue(new Deferred {
                Bot = bot, Cls = cls,
                FirstFrame = Time.frameCount });
        }
        internal static int QueueCount
        { get { return s_queue.Count; } }

        // Drain the reserved per-class allowance each
        // frame (see DrainAllowance); FIFO round-robin
        // rotation with no per-frame allocation, cached
        // MethodInfos, re-invoke with bypass so the
        // deferred reconsideration actually completes.
        internal static void DrainQueue()
        {
            if (s_queue.Count == 0) return;
            int f = Time.frameCount;
            if (f != s_drainFrame)
            {
                s_drainFrame = f;
                for (int i = 0; i < kClassCount; i++)
                    s_drainUsed[i] = 0;
            }
            if (s_visMethod == null)
            {
                s_visMethod = typeof(Robot).GetMethod(
                    "UpdateVisibility",
                    BindingFlags.Instance |
                    BindingFlags.Public |
                    BindingFlags.NonPublic);
                s_targetMethod = typeof(Robot).GetMethod(
                    "UpdateTargetInfo",
                    BindingFlags.Instance |
                    BindingFlags.Public |
                    BindingFlags.NonPublic);
            }
            int skips = 0;
            while (s_queue.Count > 0 &&
                   skips < s_queue.Count)
            {
                Deferred d = s_queue.Dequeue();
                long key = ((long)d.Bot.GetInstanceID()
                    << 3) | (uint)d.Cls;
                if (d.Bot == null ||
                    d.Bot.AI_mode == AIModeType.DYING)
                {
                    s_queued.Remove(key);
                    skips = 0;
                    continue;
                }
                if (s_drainUsed[d.Cls] >=
                        DrainAllowance(d.Cls) &&
                    !DeferAgeExpired(
                        Time.frameCount -
                        d.FirstFrame))
                {
                    s_queue.Enqueue(d);
                    skips++;
                    continue;
                }
                skips = 0;
                s_drainUsed[d.Cls]++;
                s_queued.Remove(key);
                try
                {
                    s_bypass = true;
                    MethodInfo mi = d.Cls == kVis
                        ? s_visMethod : s_targetMethod;
                    if (mi != null) mi.Invoke(d.Bot, null);
                }
                catch (Exception ex)
                {
                    Debug.Log("[D3FrameBudget] deferred " +
                        ClassNames[d.Cls] + " re-invoke " +
                        "failed: " + ex.Message);
                }
                finally { s_bypass = false; }
                NoteDeferredDone(d.Cls,
                    Time.frameCount - d.FirstFrame);
            }
        }

        internal static bool ShouldDefer(Robot bot, int cls)
        {
            if (bot == null || !Enabled || s_bypass)
                return false;
            try
            {
                if (bot.target_visible > 0) return false;
                PlayerShip ship = GameManager.m_player_ship;
                if (ship != null)
                {
                    float dist = Vector3.Distance(
                        bot.transform.position,
                        ship.transform.position);
                    if (PriorityBypass(dist,
                            bot.target_visible,
                            bot.AI_awaken_dist,
                            bot.AI_fire_dist))
                        return false;
                }
            }
            catch { return false; }
            if (TryAcquire(cls)) return false;
            Enqueue(bot, cls);
            return true;
        }
    }

    [HarmonyPatch(typeof(Robot), "UpdateVisibility")]
    public static class D3BudgetVisPatch
    {
        [HarmonyPriority(50)]
        static bool Prefix(Robot __instance,
            ref int __result)
        {
            try
            {
                if (D3FrameBudget.ShouldDefer(__instance,
                        D3FrameBudget.kVis))
                {
                    __result = __instance.target_visible;
                    return false;
                }
            }
            catch { }
            return true;
        }
    }

    [HarmonyPatch(typeof(Robot), "UpdateTargetInfo")]
    public static class D3BudgetTargetPatch
    {
        [HarmonyPriority(50)]
        static bool Prefix(Robot __instance)
        {
            try
            {
                return !D3FrameBudget.ShouldDefer(
                    __instance, D3FrameBudget.kTarget);
            }
            catch { return true; }
        }
    }

    // Driver: drains deferral queue once per frame,
    // early. Spawned from StartLevel postfix below.
    [DefaultExecutionOrder(-9000)]
    public class D3FrameBudgetDriver : MonoBehaviour
    {
        private void Update()
        {
            try { D3FrameBudget.DrainQueue(); }
            catch { }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    public static class D3FrameBudgetStartLevel
    {
        static void Postfix()
        {
            try
            {
                D3FrameBudget.ResetForLevel();
                if (UnityEngine.Object.FindObjectOfType<
                        D3FrameBudgetDriver>() == null)
                {
                    var go = new GameObject(
                        "D3FrameBudgetDriver");
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    go.AddComponent<D3FrameBudgetDriver>();
                    Debug.Log("[D3FrameBudget] installed " +
                        D3FrameBudget.SummaryString() +
                        " priority<=awaken/aware bypass " +
                        "maxDefF<=" + D3FrameBudget.kMaxDeferFrames + "; " +
                        "F10 budgets-off = bad control");
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[D3FrameBudget] install failed: "
                    + ex.Message);
            }
        }
    }
}

