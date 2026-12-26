using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // LevelSession.cs -- session-leak cleanup (Dec 22 2026).
    //
    // Jason: play a level, quit to menu, play another -> game
    // molasses slow, button presses lag every time, must quit
    // the app. Live log 2026-12-22 08:51-09:18 (one L3 level,
    // 28,132,480 bytes, 1,094,180 lines) shows why the second
    // session inherits a swamp:
    //   * NO level-exit/menu cleanup existed anywhere. The
    //     lifecycle contract (LevelLifecycle.cs) ordered only
    //     PostLoadCleanup + StartLevel. 31 files create
    //     DontDestroyOnLoad drivers; their 1 s rescans kept
    //     running in the menu against the dead level's data
    //     (s_data never cleared), and static caches keyed by
    //     instance ID / level tag survived into the next level.
    //   * GlassGuard.Tick re-scanned EVERY renderer every 1 s
    //     and touched material.mainTexture unguarded: 221,679
    //     "Material doesn't have a texture property '_MainTex'"
    //     warnings (~145/s, ~2.4/frame, 4 log lines each --
    //     most of the 28 MB log), each with stack capture +
    //     file I/O on the main thread.
    //   * D3PickupCoverage.LoadVisualAssets re-probed every
    //     loaded bundle for its 8 permanently-missing specs
    //     and re-logged the summary on every 1 s rescan:
    //     1,539 summary lines in one level.
    //   * ScriptState logged every guard-skip: script 63
    //     alone 3,600 lines (aObjSaveHandle 2,280).
    //   * GuidebotSteering logged every destination change:
    //     6,250 lines.
    // In the menu those drivers keep scanning/logging; on the
    // next level they stack on top of the new level's work
    // until the frame budget collapses (log tail: the L1
    // attempt after L3 ran 35 frames at avgMs=301.6).
    //
    // FIX (universal, no level literals):
    //   1. One session gate: generation + active flag. Begin
    //      on PostLoadCleanup/StartLevel, End on
    //      SwitchToMenu / LoadLevel (previous level) /
    //      scene unload. End runs the registered consumers'
    //      SessionReset (clear s_data, destroy rescan driver,
    //      clear instance-keyed caches) fail-open, once.
    //   2. Rescan/tick paths check LevelSession.InGameplay()
    //      (session active AND GameManager state GAMEPLAY),
    //      so menu/briefing/loading frames do no level work.
    //      StartLevel binds themselves are NOT gated.
    //   3. Idempotent bind registry per generation:
    //      TryBind(key) is true once per generation; End
    //      clears it, so bind/unbind/bind counts stay exact
    //      across sessions instead of accumulating.
    //   4. Log throttle core (ShouldLog) for per-timer /
    //      per-frame diagnostics: first line, then at most
    //      one per interval per key, with a suppressed count.
    //
    // The pure core has no Unity types so the offline
    // verifier drives the shipped rule via reflection,
    // same pattern as TextureMotion FrameCycle.

    public static class LevelSessionCore
    {
        private static int s_generation;
        private static bool s_active;
        private static readonly HashSet<string> s_bound =
            new HashSet<string>();
        private static readonly Dictionary<string, float>
            s_lastLog = new Dictionary<string, float>();
        private static readonly Dictionary<string, int>
            s_suppressed = new Dictionary<string, int>();
        private static int s_bindTotal;
        private static int s_endTotal;
        // Campaign-transition latches (Dec 23 2026 level
        // skip): one stock exit sequence and one
        // AdvanceLevel per level instance. A Dallas
        // end-level subroutine inlined into two destroy
        // roots scheduled two copies; the second copy
        // applied during the next level's briefing
        // (script driver ungated, session still active)
        // and re-entered the stock exit, advancing the
        // campaign a second time past an unplayed level.
        // First exit / first advance wins; repeats are
        // refused loudly by the callers. Reset at the
        // next level instance (Begin fresh generation /
        // StartLevel / new game), never by End alone:
        // LoadLevel ends the old session while the
        // transition is still in flight.
        private static bool s_exitStarted;
        private static bool s_advanceStarted;
        // Dallas aFailLevel latch (Dec 26 2026 L5
        // fail-state): the level is ending as a
        // FAILURE. Claiming the fail also claims the
        // exit latch, so a late end_level / stock exit
        // door cannot re-enter ExitSequenceStart, and
        // the AdvanceLevel gate refuses campaign
        // advance while it stands. Reset per level
        // instance (fresh Begin / StartLevel / new
        // game), never by SwitchToMenu: the pause menu
        // calls it with the failed level still loaded.
        private static bool s_levelFailed;
        // Set by every TryAdvance call: Harmony still
        // runs the other AdvanceLevel prefixes when the
        // gate refuses the stock original, so the carry
        // snapshot prefix reads this to avoid
        // overwriting its snapshot tag with the pending
        // level (restore requires tag != current level;
        // an overwritten tag would lose the carry).
        private static bool s_lastAdvanceRefused;

        public static int Generation { get { return s_generation; } }
        public static bool Active { get { return s_active; } }
        public static int BoundCount { get { return s_bound.Count; } }
        public static int BindTotal { get { return s_bindTotal; } }
        public static int EndTotal { get { return s_endTotal; } }
        public static bool ExitStarted
        { get { return s_exitStarted; } }
        public static bool AdvanceStarted
        { get { return s_advanceStarted; } }
        public static bool LevelFailed
        { get { return s_levelFailed; } }
        public static bool LastAdvanceRefused
        { get { return s_lastAdvanceRefused; } }

        // True exactly once per level instance: the caller
        // may start the stock exit sequence. A repeat
        // end-level action (duplicated subroutine copy,
        // second exit path, rescue fallback racing a
        // script exit) gets false and must not re-enter.
        public static bool TryBeginExit()
        {
            if (s_exitStarted)
                return false;
            s_exitStarted = true;
            return true;
        }

        public static void ResetExit()
        {
            s_exitStarted = false;
        }

        // True exactly once per level instance: the
        // caller may present the mission failure and
        // restart the level. Refused when a success
        // exit already started (first ending wins,
        // either kind) or the fail already claimed.
        // On success the exit latch is claimed too:
        // no success presentation after a fail.
        public static bool TryBeginFail()
        {
            if (s_levelFailed || s_exitStarted)
                return false;
            s_levelFailed = true;
            s_exitStarted = true;
            return true;
        }

        public static void ResetFail()
        {
            s_levelFailed = false;
        }

        // Pure fail-ending decision (harness-driven):
        // a Dallas fail restarts the same level; it
        // never advances the campaign. "reload" is
        // GameplayManager.ReloadLevel (KillLevel-
        // Entities + CreateRestartGame), the stock
        // same-level restart -- D3's aFailLevel sits
        // in a script named RestartLevel. The Dec 24
        // consumer routed fail through the success
        // ExitSequenceStart, which presents level
        // complete and advances: that was the bug.
        public static string FailEndAction()
        {
            return "reload";
        }

        // True exactly once per transition: the caller may
        // run stock AdvanceLevel (pending next level set
        // once). A second call before the next level
        // starts would overwrite the pending level and
        // skip it; the hook refuses it.
        public static bool TryAdvance()
        {
            if (s_advanceStarted)
            {
                s_lastAdvanceRefused = true;
                return false;
            }
            s_advanceStarted = true;
            s_lastAdvanceRefused = false;
            return true;
        }

        public static void ResetAdvance()
        {
            s_advanceStarted = false;
            s_lastAdvanceRefused = false;
        }

        // Begin a level session. Idempotent while active:
        // PostLoadCleanup then StartLevel for the SAME load
        // must not bump the generation or clear binds made
        // between them. Returns true on a fresh generation.
        public static bool Begin()
        {
            if (s_active)
                return false;
            s_active = true;
            s_generation++;
            s_bound.Clear();
            s_lastLog.Clear();
            s_suppressed.Clear();
            // Fresh generation = a new level instance is
            // loading; its exit/advance latches start
            // clear. Idempotent Begin (same load) above
            // returns before this, so a latch set between
            // PostLoadCleanup and StartLevel stands.
            s_exitStarted = false;
            s_advanceStarted = false;
            s_levelFailed = false;
            s_lastAdvanceRefused = false;
            return true;
        }

        // End the session (menu / next load / unload).
        // Idempotent: a second End is a no-op, so overlapping
        // exit hooks cannot double-clean or double-count.
        public static bool End()
        {
            if (!s_active)
                return false;
            s_active = false;
            s_endTotal++;
            s_bound.Clear();
            s_lastLog.Clear();
            s_suppressed.Clear();
            return true;
        }

        // Restart/death within the same scene: force a fresh
        // generation so per-generation binds re-run exactly
        // once instead of being blocked by the old registry.
        public static bool Restart()
        {
            bool wasActive = s_active;
            if (wasActive)
                End();
            Begin();
            return wasActive;
        }

        // Idempotent bind: true exactly once per key per
        // generation, and never while inactive (menu binds
        // are the leak this file exists to stop).
        public static bool TryBind(string key)
        {
            if (!s_active || string.IsNullOrEmpty(key))
                return false;
            if (!s_bound.Add(key))
                return false;
            s_bindTotal++;
            return true;
        }

        public static bool IsBound(string key)
        {
            return s_active && key != null &&
                s_bound.Contains(key);
        }

        // Tick gate decision (pure): level work runs only in
        // an active session during GAMEPLAY. Menu, briefing
        // and loading states do zero rescan work.
        public static bool ShouldTick(bool inGameplayState)
        {
            return s_active && inGameplayState;
        }

        // Self-heal decision (pure, Dec 23 2026 L2 crash):
        // GAMEPLAY state with no active session means an
        // exit hook fired without a matching Begin -- the
        // pause menu's SwitchToMenu ended gen=2 mid-L2
        // (log line 91725) and resume never re-began, so
        // every InGameplay ticker (incl. the NaN guard)
        // stayed dead for the rest of the level while
        // poisoned colliders accumulated to a native AV.
        // Gameplay state is the ground truth: re-begin.
        public static bool ShouldSelfHeal(
            bool active, bool inGameplayState)
        {
            return !active && inGameplayState;
        }

        // Log throttle: first call for a key logs; repeats
        // inside the interval are counted, not printed; the
        // next allowed line carries the suppressed count via
        // TakeSuppressed. Interval <= 0 always logs.
        public static bool ShouldLog(string key, float now,
            float intervalSeconds)
        {
            if (string.IsNullOrEmpty(key) ||
                intervalSeconds <= 0f)
                return true;
            float last;
            if (!s_lastLog.TryGetValue(key, out last) ||
                now - last >= intervalSeconds)
            {
                s_lastLog[key] = now;
                return true;
            }
            int n;
            s_suppressed.TryGetValue(key, out n);
            s_suppressed[key] = n + 1;
            return false;
        }

        public static int TakeSuppressed(string key)
        {
            int n;
            if (key == null ||
                !s_suppressed.TryGetValue(key, out n))
                return 0;
            s_suppressed.Remove(key);
            return n;
        }

        // Verifier-only reset to a known state.
        public static void ResetForTest()
        {
            s_generation = 0;
            s_active = false;
            s_bound.Clear();
            s_lastLog.Clear();
            s_suppressed.Clear();
            s_bindTotal = 0;
            s_endTotal = 0;
            s_exitStarted = false;
            s_advanceStarted = false;
            s_levelFailed = false;
            s_lastAdvanceRefused = false;
        }
    }

    internal static class LevelSession
    {
        private const string kTag = "[D3Session]";

        internal static bool InGameplay()
        {
            try
            {
                bool gameplay = GameManager.m_game_state ==
                    GameManager.GameState.GAMEPLAY;
                if (gameplay &&
                    LevelSessionCore.ShouldSelfHeal(
                        LevelSessionCore.Active, gameplay) &&
                    GameManager.m_player_ship != null)
                {
                    // Loud, once per generation (Begin makes
                    // Active true, so this cannot repeat
                    // until the next End).
                    Begin("gameplay-self-heal");
                    Debug.Log(kTag + " SELF-HEAL: GAMEPLAY" +
                        " with inactive session; re-began" +
                        " gen=" +
                        LevelSessionCore.Generation +
                        " (an exit hook fired without a" +
                        " matching Begin; tickers revived)");
                }
                return LevelSessionCore.ShouldTick(gameplay);
            }
            catch (Exception)
            {
                // Fail open: if the state read ever breaks,
                // tickers keep their pre-fix behaviour rather
                // than freezing level consumers.
                return true;
            }
        }

        internal static void Begin(string entry)
        {
            try
            {
                if (LevelSessionCore.Begin())
                    Debug.Log(kTag + " begin gen=" +
                        LevelSessionCore.Generation +
                        " entry=" + entry);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " begin failed (fail " +
                    "open): " + ex.Message);
            }
        }

        // End + consumer cleanup, exactly once per session
        // (core End is idempotent). Each reset is fail-open
        // so one broken consumer cannot strand the rest.
        internal static void End(string reason)
        {
            try
            {
                if (!LevelSessionCore.End())
                    return;
                Debug.Log(kTag + " end gen=" +
                    LevelSessionCore.Generation +
                    " reason=" + reason +
                    " binds=" + LevelSessionCore.BindTotal +
                    "; cleaning rescan consumers.");
                Run("GlassGuard", GlassGuard.SessionReset);
                Run("D3PickupCoverage",
                    D3PickupCoverage.SessionReset);
                Run("D3GlobePickups",
                    D3GlobePickups.SessionReset);
                Run("D3KeyPickups",
                    D3KeyPickups.SessionReset);
                Run("PickupVisualScale",
                    PickupVisualScale.SessionReset);
                Run("D3Rebind", D3Rebind.SessionReset);
                Run("D3Countermeasures",
                    D3Countermeasures.SessionReset);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " end failed (fail " +
                    "open): " + ex.Message);
            }
        }

        private static void Run(string name, Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Debug.Log(kTag + " reset " + name +
                    " failed (fail open): " + ex.Message);
            }
        }

        // ---- Entry hooks ----
        // Begin before consumers bind: PostLoadCleanup prefix
        // (add-on loads) and StartLevel prefix (stock loads,
        // save-load, restart). Core Begin is idempotent, so
        // both firing for one load is one generation.

        [HarmonyPatch(typeof(UserLevelLoader),
            "PostLoadCleanup")]
        [HarmonyPriority(
            LevelLifecycle.PrioPostLoadPrefixRebind + 5)]
        internal static class PostLoadCleanupPrefix
        {
            private static void Prefix()
            {
                Begin("PostLoadCleanup");
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(
            LevelLifecycle.PrioStartLevelRebindPrime + 5)]
        internal static class StartLevelPrefix
        {
            private static void Prefix()
            {
                Begin("StartLevel");
                // A level instance is starting (fresh,
                // save-load, restart, jump): the next
                // AdvanceLevel out of it is legitimate
                // even if the session never ended between
                // instances. Exit latch resets in
                // ScriptState.StartLevel, before any root
                // fires.
                LevelSessionCore.ResetAdvance();
            }
        }

        // ---- Exit hooks ----
        // Loading the next level / reloading ends the
        // session; the next PostLoadCleanup/StartLevel
        // begins a fresh generation. Menu idle work is
        // already zero via the GAMEPLAY state gate, and
        // consumer cleanup runs at the next load's End.
        //
        // SwitchToMenu deliberately does NOT end the
        // session (Dec 23 2026 L2 crash): the PAUSE menu
        // calls it with the level still loaded, resume
        // fires no StartLevel, and ending there killed
        // every InGameplay ticker -- NaN guard included --
        // plus SessionReset-destroyed drivers for the rest
        // of the level (log: end gen=2 line 91725, first
        // Infinity/NaN collider line 94085 after resume,
        // player NaN line 388515, Camera.RaycastTry AV).
        // InGameplay self-heal above is the belt to this
        // brace if any other path ends a live session.

        [HarmonyPatch(typeof(GameplayManager), "LoadLevel")]
        internal static class LoadLevelPrefix
        {
            private static void Prefix()
            {
                End("LoadLevel");
            }
        }

        [HarmonyPatch(typeof(GameplayManager),
            "ReloadLevel")]
        internal static class ReloadLevelPrefix
        {
            private static void Prefix()
            {
                End("ReloadLevel");
            }
        }

        // Campaign advance gate (Dec 23 2026 level skip):
        // stock AdvanceLevel sets the pending next level;
        // a second call before that level starts
        // overwrites it and the pending level is never
        // played. First call wins, repeats are refused
        // (stock original skipped) and logged loudly --
        // a sidecar bind failure or a duplicated
        // end-level script must never exit/advance the
        // level a second time. Priority above the carry
        // snapshot / points-zero prefixes so a refused
        // repeat does no transition work at all.
        // Latch resets: next StartLevel / fresh Begin /
        // SwitchToMenu (briefing abandoned to menu, then
        // campaign continued) / CreateNewGame.
        [HarmonyPatch(typeof(GameplayManager),
            "AdvanceLevel")]
        [HarmonyPriority(900)]
        internal static class AdvanceLevelGate
        {
            private static bool Prefix()
            {
                try
                {
                    if (LevelSessionCore.LevelFailed)
                    {
                        // aFailLevel claimed this level
                        // instance: a stock exit door /
                        // late end-level reaching
                        // AdvanceLevel must not present
                        // level complete or advance the
                        // campaign past a failed level.
                        Debug.Log(kTag +
                            " AdvanceLevel REFUSED:" +
                            " level failed (aFailLevel);" +
                            " campaign does not advance" +
                            " on a failure.");
                        return false;
                    }
                    if (!LevelSessionCore.TryAdvance())
                    {
                        Debug.Log(kTag +
                            " AdvanceLevel REFUSED:" +
                            " a campaign advance is" +
                            " already in flight and the" +
                            " next level has not started;" +
                            " refusing to skip it" +
                            " (double-advance guard).");
                        return false;
                    }
                    // Transition in flight: the old
                    // level's sidecar watcher must not
                    // fail-closed against the pending
                    // level during its briefing (geometry
                    // still the old level's, bind
                    // deferred by design). StartLevel
                    // re-arms it for the new level.
                    D3Rebind.SessionReset();
                }
                catch (Exception ex)
                {
                    // Fail open: a broken gate must never
                    // strand the campaign.
                    Debug.Log(kTag +
                        " AdvanceLevel gate failed" +
                        " (fail open): " + ex.Message);
                }
                return true;
            }
        }

        // Briefing/results abandoned to the menu: a later
        // campaign continue may legitimately call
        // AdvanceLevel again. Pause-menu SwitchToMenu
        // before any advance resets an already-clear
        // latch (no-op); the session itself is NOT ended
        // here (Dec 23 L2 crash lesson above).
        [HarmonyPatch(typeof(GameplayManager),
            "SwitchToMenu")]
        internal static class SwitchToMenuAdvanceReset
        {
            private static void Prefix()
            {
                try
                {
                    LevelSessionCore.ResetAdvance();
                }
                catch (Exception) { }
            }
        }

        [HarmonyPatch(typeof(GameplayManager),
            "CreateNewGame")]
        internal static class CreateNewGameLatchReset
        {
            private static void Prefix()
            {
                try
                {
                    LevelSessionCore.ResetAdvance();
                    LevelSessionCore.ResetExit();
                    LevelSessionCore.ResetFail();
                }
                catch (Exception) { }
            }
        }
    }
}
