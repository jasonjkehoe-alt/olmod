using System;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3Rebind.cs -- fail-open stock-leakage fix (Jason, Dec 20 2026:
    // "save/quit/reload/level-jump -> stock Overload stuff appears").
    //
    // ROOT CAUSES (code + Assembly-CSharp IL + Dec 17/18 logs):
    //  1. D3Sidecar.Get() is lazy and caches ONE result (data OR
    //     refusal) per level key forever. A refusal, or a transient
    //     geometry-not-ready / stale-geometry defer (level jump:
    //     identity already new, m_level_data still the old level),
    //     at the moment consumers run leaves every one-shot
    //     StartLevel consumer stock for the whole level: they do
    //     "s_data = D3Sidecar.Get(); if (s_data == null) return;"
    //     and never create their retry driver (globes, keys,
    //     pickup coverage, rapidfire, afterburner, player
    //     weapons/secondaries, ...). Nothing re-asserted the bind.
    //  2. Save-load deserialize (SaveLoad.CompleteGameLoad, called
    //     from inside GameplayManager.StartLevel) runs AFTER the
    //     PostLoadCleanup binders (bot latch, door/matcen skins,
    //     matcen ghost) and replaces transient entities (items)
    //     and overwrites persistent state (robot variant/super/
    //     HP, player loadout). No consumer re-asserted after it;
    //     nobody checked GameplayManager.IsLoadingSave.
    //  3. Same-level restart/reload/quickload reuses the level
    //     key, so a cached refusal (or stale data after a
    //     redeploy) survived into the new instance.
    //
    // FIX (universal, no level literals): one coordinator owns
    // the bind at EVERY entry point --
    //   PostLoadCleanup prefix (prime before all consumers),
    //   StartLevel prefix (prime) + postfix (verify, after all
    //     consumers; StartLevel fires on fresh start, save load,
    //     restart and level jump alike: OnSceneLoaded ->
    //     StartLevel is its only caller in the shipped IL),
    //   SaveLoad.CompleteGameLoad postfix (save deserialize
    //     done: schedule world-derived re-assert),
    //   GameplayManager.ReloadLevel / PlayerHasDied postfixes
    //     (restart/death: arm the watcher for the next entry).
    // Each entry ForceRebinds the sidecar (cache cleared, file
    // re-read, loud [D3Bind] line with level + sp_sha256 prefix
    // + counts). A watcher ticker then re-asserts for up to
    // kWatchSeconds: if the sidecar binds late (geometry
    // settled after consumers ran stock), the idempotent
    // world-derived consumers re-run once; if it never binds on
    // an add-on SP level, fail CLOSED and visible: HUD warning
    // + error log, never silent stock. Script/goal state
    // consumers are deliberately NOT re-run (re-init would
    // reset progress); they bind at StartLevel after the prime.
    // Loadout/quad/death rules are untouched: re-assert calls
    // the same world-derived StartLevel derivations the fresh
    // load uses (quad carries across levels, death loses it --
    // PlayerWeapons.QuadCarryDecision decides, not us).
    internal static class D3Rebind
    {
        private const string kTag = "[D3Bind]";
        private const float kWatchSeconds = 15f;
        private const float kTickSeconds = 0.5f;
        // Deferred (geometry settling) extends the watch
        // in kWatchSeconds steps up to this cap, then
        // fails closed once. Briefing deferral is normal
        // and must never fail-close or flood.
        private const float kMaxDeferredWatchSeconds = 120f;

        private static GameObject s_driver;
        private static float s_watchUntil;
        private static float s_nextTick;
        private static string s_entry;
        private static bool s_consumersMissedBind;
        private static bool s_reasserted;
        private static bool s_failClosedShown;
        private static bool s_saveDeserializeSeen;
        // Watcher lifecycle (Dec 23 2026 briefing flood):
        // armed only by an entry hook for the level now
        // loading/started, disarmed on bound / not-a-
        // candidate / fail-closed-shown / session reset.
        // Before this, the watcher armed at one level's
        // StartLevel ticked forever; during the next
        // level's briefing (bind deferred, watch long
        // expired) it fail-closed every 0.5 s because
        // the expired-reset cleared the shown latch in
        // the same tick that set it.
        private static bool s_armed;
        private static float s_armedAt;

        // Pure entry decision (offline-verifier driven):
        //   2 = bound, re-assert consumers (late bind / save)
        //   1 = bound, nothing to do
        //   0 = not a D3 candidate (stock/MP): stay silent
        //  -1 = candidate but unbound: keep watching
        //  -2 = candidate, unbound, watch expired: fail closed
        internal static int Decide(bool isCandidate, bool bound,
            bool consumersMissedBind, bool saveDeserializeSeen,
            bool reasserted, bool watchExpired)
        {
            if (!isCandidate)
                return 0;
            if (bound)
            {
                if (reasserted)
                    return 1;
                return (consumersMissedBind ||
                        saveDeserializeSeen) ? 2 : 1;
            }
            return watchExpired ? -2 : -1;
        }

        // Pure watcher lifecycle (offline-verifier
        // driven): given a Decide() result, what Tick
        // does with the watcher.
        //   0 = keep watching
        //   1 = disarm (bound / not candidate / re-assert
        //       done / fail-closed shown once)
        //   2 = extend watch (deferred geometry still
        //       settling, under the cap)
        //   3 = fail closed once, then disarm (deferred
        //       past the cap: geometry never settled in
        //       a started level)
        // A deferred bind with an expired watch is NOT
        // a failure while under the cap: during a
        // briefing the loaded geometry is still the
        // previous level's by design.
        internal static int TickAction(int decision,
            bool watchExpired, bool deferred,
            float armedSeconds)
        {
            if (decision == 2 || decision == 1 ||
                decision == 0 || decision == -2)
                return 1;
            // decision == -1: candidate, unbound.
            if (watchExpired && deferred)
                return armedSeconds >
                    kMaxDeferredWatchSeconds ? 3 : 2;
            return 0;
        }

        private static bool IsCandidate()
        {
            try
            {
                if (GameplayManager.IsMultiplayer)
                    return false;
                return GameplayManager.Level != null &&
                    GameplayManager.Level.IsAddOn;
            }
            catch (Exception) { return false; }
        }

        private static string LevelName()
        {
            try
            {
                return GameplayManager.Level != null
                    ? GameplayManager.Level.FileName : "<none>";
            }
            catch (Exception) { return "<error>"; }
        }

        // Prime: clear any cached refusal/stale data and bind
        // NOW, before consumers read Get(). Returns bound data.
        internal static D3Sidecar.SidecarData Prime(string entry)
        {
            s_entry = entry;
            if (!IsCandidate())
                return null;
            D3Sidecar.SidecarData data =
                D3Sidecar.ForceRebind(entry);
            LogBind(entry, data);
            return data;
        }

        private static void LogBind(string entry,
            D3Sidecar.SidecarData data)
        {
            if (data != null)
            {
                string hash = data.SpSha256 ?? "";
                if (hash.Length > 12)
                    hash = hash.Substring(0, 12);
                Debug.Log(kTag + " entry=" + entry + " level=" +
                    data.LevelTag + " sp_sha256=" + hash +
                    (data.SpHashVerified ? "" : " (unverified)") +
                    " segments=" + data.SegmentCount +
                    " robots=" + data.Robots.Count +
                    " doors=" + data.Doors.Count +
                    " pickups=" + data.Pickups.Count +
                    " glass=" + data.Glass.Count +
                    " matcens=" + data.Matcens.Count +
                    " BOUND");
            }
            else
            {
                Debug.Log(kTag + " entry=" + entry + " level=" +
                    LevelName() + " UNBOUND (" +
                    (D3Sidecar.LastRefusal ?? "deferred") +
                    "); watcher armed, stock must not stand " +
                    "silently.");
            }
        }

        // Arm/refresh the watcher. consumersMissedBind=true when
        // StartLevel consumers already ran against a null bind.
        internal static void ArmWatcher(string entry,
            bool consumersMissedBind)
        {
            s_entry = entry;
            if (consumersMissedBind)
                s_consumersMissedBind = true;
            s_armed = true;
            s_armedAt = Time.time;
            s_reasserted = false;
            s_failClosedShown = false;
            s_watchUntil = Time.time + kWatchSeconds;
            s_nextTick = Time.time + kTickSeconds;
            if (s_driver == null)
            {
                s_driver = new GameObject("D3RebindDriver");
                UnityEngine.Object.DontDestroyOnLoad(s_driver);
                s_driver.AddComponent<D3RebindDriver>();
            }
        }

        // Session-leak cleanup (Dec 22): watcher state does
        // not carry into the menu/next level. The driver
        // object itself is reused (single, guarded).
        internal static void SessionReset()
        {
            s_consumersMissedBind = false;
            s_reasserted = false;
            s_failClosedShown = false;
            s_saveDeserializeSeen = false;
            s_watchUntil = 0f;
            s_armed = false;
        }

        private static void Disarm()
        {
            s_armed = false;
            s_consumersMissedBind = false;
            s_saveDeserializeSeen = false;
        }

        internal static void OnSaveDeserialize()
        {
            s_saveDeserializeSeen = true;
            Debug.Log(kTag + " save deserialize complete " +
                "(CompleteGameLoad) level=" + LevelName() +
                "; world-derived re-assert scheduled.");
            ArmWatcher("CompleteGameLoad", false);
        }

        internal static void Tick()
        {
            // Disarmed watcher does zero work: no Get(),
            // no fail-closed against a pending level
            // during its briefing, no flood. Entry hooks
            // (StartLevel / CompleteGameLoad) re-arm.
            if (!s_armed || Time.time < s_nextTick)
                return;
            s_nextTick = Time.time + kTickSeconds;
            bool candidate = IsCandidate();
            D3Sidecar.SidecarData data = candidate
                ? D3Sidecar.Get() : null;
            bool expired = Time.time >= s_watchUntil;
            bool deferred = data == null &&
                D3Sidecar.IsDeferred;
            // Deferred geometry is transient, not a bind
            // failure: it does not count as watch expiry
            // for the fail-closed decision (TickAction
            // extends the watch, capped).
            int decision = Decide(candidate, data != null,
                s_consumersMissedBind, s_saveDeserializeSeen,
                s_reasserted, expired && !deferred);
            int action = TickAction(decision, expired,
                deferred, Time.time - s_armedAt);
            if (decision == 2)
            {
                s_reasserted = true;
                LogBind(s_entry + "+reassert", data);
                ReassertConsumers();
            }
            else if ((decision == -2 || action == 3) &&
                     !s_failClosedShown)
            {
                // Fail closed ONCE per entry, then disarm
                // below. This warns; it never exits or
                // advances the level.
                s_failClosedShown = true;
                string msg = "D3 SIDECAR NOT BOUND (" +
                    LevelName() + "): stock content is NOT " +
                    "expected here. See output_log [D3Bind].";
                Debug.LogError(kTag + " FAIL-CLOSED: " + msg +
                    " refusal=" +
                    (D3Sidecar.LastRefusal ?? "deferred"));
                try
                {
                    GameplayManager.AddHUDMessage(msg, -1, true);
                }
                catch (Exception) { }
            }
            if (action == 2)
            {
                // Geometry still settling (briefing /
                // load): extend, stay armed, stay quiet.
                s_watchUntil = Time.time + kWatchSeconds;
            }
            else if (action == 1 || action == 3)
            {
                Disarm();
            }
        }

        // Idempotent, world-derived consumers only. Each is the
        // exact StartLevel entry the fresh load runs; grafts
        // skip existing visuals, derivations read the world
        // (placed vs present), so a second run converges
        // instead of stacking. ScriptState/LevelGoals/GuideBot
        // are excluded: re-init would reset progress.
        private static void ReassertConsumers()
        {
            Run("D3GlobePickups", D3GlobePickups.StartLevel);
            Run("D3KeyPickups", D3KeyPickups.StartLevel);
            Run("D3PickupCoverage",
                D3PickupCoverage.StartLevel);
            Run("D3Rapidfire", D3Rapidfire.StartLevel);
            Run("AfterburnerPickup",
                AfterburnerPickup.StartLevel);
            Run("PlayerWeapons", PlayerWeapons.StartLevel);
            Run("PlayerSecondaries",
                PlayerSecondaries.StartLevel);
            Run("ClutterAnimation",
                ClutterAnimation.StartLevel);
            // Dec 28: save-load identity reconciler sweep
            // (undressed tagged robots get the poc carrier
            // graft + consumer latch; dressed skip).
            Run("D3LoadReconciler", delegate {
                D3LoadReconciler.SweepUndressed("rebind");
            });
            Run("PickupVisualScale",
                delegate { PickupVisualScale.ApplyAll(
                    "rebind"); });
            Debug.Log(kTag + " re-assert complete level=" +
                LevelName());
        }

        private static void Run(string name, Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Debug.Log(kTag + " re-assert " + name +
                    " failed (fail open): " + ex.Message);
            }
        }

        // ---- Entry hooks ----

        [HarmonyPatch(typeof(UserLevelLoader),
            "PostLoadCleanup")]
        internal static class PostLoadCleanupPrefix
        {
            // Method-level priority (Dec 29 2026): class-level
            // [HarmonyPriority] is ignored by the shipped
            // Harmony (museum log: this prime bound AFTER the
            // preload prefixes). 990 = first PostLoadCleanup
            // prefix, ahead of PocEnsure 985.
            [HarmonyPriority(
                LevelLifecycle.PrioPostLoadPrefixRebind)]
            private static void Prefix()
            {
                try
                {
                    // New scene instance: per-entry state resets
                    // here, before any consumer binds.
                    s_consumersMissedBind = false;
                    s_reasserted = false;
                    s_failClosedShown = false;
                    s_saveDeserializeSeen = false;
                    Prime("PostLoadCleanup");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " PostLoadCleanup prime " +
                        "failed: " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelRebindPrime)]
        internal static class StartLevelPrefix
        {
            private static void Prefix()
            {
                try
                {
                    // Prime again: identity/geometry may have
                    // settled since PostLoadCleanup, and stock
                    // loads (no PostLoadCleanup) still get a
                    // candidate check. A bound prime here means
                    // every StartLevel consumer sees data.
                    if (IsCandidate() &&
                        D3Sidecar.Get() == null)
                        Prime("StartLevelPrefix");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " StartLevel prime " +
                        "failed: " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(
            LevelLifecycle.PrioStartLevelRebindVerify)]
        internal static class StartLevelPostfix
        {
            private static void Postfix()
            {
                try
                {
                    if (!IsCandidate())
                        return;
                    D3Sidecar.SidecarData data =
                        D3Sidecar.Get();
                    bool loadingSave = false;
                    try
                    {
                        loadingSave =
                            GameplayManager.IsLoadingSave;
                    }
                    catch (Exception) { }
                    LogBind("StartLevel" +
                        (loadingSave ? "(save-load)" : ""),
                        data);
                    // Consumers just ran. If unbound they ran
                    // stock; if this was a save load the
                    // deserialize already replaced entities
                    // under the PostLoad binders. Either way
                    // the watcher re-asserts / fails closed.
                    ArmWatcher("StartLevel", data == null);
                    if (loadingSave)
                        s_saveDeserializeSeen = true;
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " StartLevel verify " +
                        "failed: " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(SaveLoad), "CompleteGameLoad")]
        internal static class CompleteGameLoadPostfix
        {
            private static void Postfix()
            {
                try { OnSaveDeserialize(); }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " CompleteGameLoad " +
                        "failed: " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "ReloadLevel")]
        internal static class ReloadLevelPostfix
        {
            private static void Postfix()
            {
                try
                {
                    Debug.Log(kTag + " entry=ReloadLevel " +
                        "level=" + LevelName() +
                        "; next StartLevel must re-bind.");
                    s_reasserted = false;
                    s_failClosedShown = false;
                }
                catch (Exception) { }
            }
        }

        [HarmonyPatch(typeof(GameplayManager),
            "PlayerHasDied")]
        internal static class PlayerHasDiedPostfix
        {
            private static void Postfix()
            {
                try
                {
                    Debug.Log(kTag + " entry=PlayerHasDied " +
                        "level=" + LevelName() +
                        "; death reload must re-bind " +
                        "(quad loss is PlayerWeapons' rule).");
                    s_reasserted = false;
                    s_failClosedShown = false;
                }
                catch (Exception) { }
            }
        }
    }

    public class D3RebindDriver : MonoBehaviour
    {
        private void Update()
        {
            try { D3Rebind.Tick(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Bind] driver failed: " +
                    ex.Message);
            }
        }
    }
}
