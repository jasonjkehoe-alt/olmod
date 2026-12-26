using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // LVLG level goals consumer (Wave 2A, Dec 13, 2026): the
    // sidecar goals[] section carries every D3 goal (title, item,
    // description, completion message, priority, LGF flags,
    // resolved target items, Dallas aGoalCompleted /
    // aGoalEnableDisable events bound by title). This consumer
    // displays and tracks them as far as Overload honestly
    // allows; no level, goal, trigger or position is hardcoded.
    //
    // Display: Overload has no custom-text objective list (the
    // .sp objective is one stock special_index line), so the
    // current goal is shown with GameplayManager.AddHUDMessage
    // at level start and whenever it changes, and completions
    // announce the goal's completion message (or title). The
    // full list with descriptions is in the log at StartLevel.
    // Current = enabled, incomplete, non-secondary goal with the
    // lowest priority value > 0 (D3 priority order; priority 0
    // goals are unordered and shown only when nothing ordered
    // remains), else the first enabled incomplete secondary.
    //
    // Completion routes (converter-resolved, per goal; an
    // event may carry several, Wave 3 Dec 14 after the Dec 14
    // flight left goals 0/2/3/4 uncompleted):
    //   Dallas events -- trigger volume touch (TriggerBase
    //     prefix, position match), trigger-face proximity
    //     (player within the authored face radius of its
    //     centre; D3 triggers are not emitted as TRIGGER:BOX
    //     entities in general, so the face crossing is the
    //     observable event), object damage
    //     (Destroyable.ApplyDamage prefix; EVT_DESTROY and
    //     switch/console EVT_COLLIDE scripts -- a shot switch
    //     never sees the ship centre within proximity range),
    //     object proximity (player within 3.5 m; the only
    //     route when the Dallas guard requires the player
    //     object, e.g. a passkey), level start. Counter
    //     guards (qUserVarValue > N) require that many
    //     distinct event positions before completing.
    //   Item modes -- enter (player inside the room AABB;
    //     approximation, AABBs overlap), destroy/player_weapon
    //     (damage at the item position), player (proximity),
    //     activate (trigger touch at the item position). All
    //     items must complete (designer intent; D3's Inform
    //     all-items check has an index bug that completes on the
    //     first item -- deliberately not replicated).
    // Enable events are observed on the same routes and flip the
    // goal's enabled state (L2 enables most goals as you go).
    //
    // Honest limits: no stock objective-list UI; damage routes
    // complete on the first damaging hit at the position, not
    // proven destruction; proximity/AABB are approximations of
    // D3 collide/room membership; interval/timer Dallas events
    // with no position stay census (consumer_active=false in the
    // sidecar, displayed but never marked complete); save/load
    // restores only what trigger/switch state proves (the
    // RoomFog restore pattern), not proximity completions.
    //
    // Fail-open: no bound sidecar / no goals leaves the level
    // exactly as today and logs why.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelLevelGoals)]
    public class GameplayManager_StartLevel_LevelGoals
    {
        static void Postfix()
        {
            try { LevelGoals.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[LevelGoals] StartLevel postfix failed: " +
                    ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(TriggerBase), "OnTrigger")]
    public class TriggerBase_OnTrigger_LevelGoals
    {
        static void Prefix(TriggerBase __instance, Collider other,
            bool ___m_has_triggered)
        {
            try
            {
                LevelGoals.OnTriggerPrefix(__instance, other,
                    ___m_has_triggered);
            }
            catch (Exception ex)
            {
                Debug.Log("[LevelGoals] trigger prefix failed: " +
                    ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    [HarmonyPriority(790)]
    public class Destroyable_ApplyDamage_LevelGoals
    {
        static void Prefix(Destroyable __instance)
        {
            try { LevelGoals.OnDestroyableDamage(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[LevelGoals] damage prefix failed: " +
                    ex.ToString());
            }
        }
    }

    // Pure goal tracking (no Unity types): the verifier harness
    // drives this exact shipped code via reflection.
    public static class GoalTracker
    {
        public class GoalState
        {
            public int Index;
            public string Title;
            public int Priority;
            public bool Secondary;
            public bool Enabled;
            public bool ConsumerActive;
            public bool Completed;
            // Dallas aGoalFailed (Dec 24 2026 L5 reactors):
            // keep-alive goal failed; never completes after.
            public bool Failed;
            public bool FailOnly;
            public int ItemCount;
            public readonly HashSet<int> ItemsDone =
                new HashSet<int>();
            public int RequiredEventCount = 1;
            public readonly HashSet<string> EventPositionsFired =
                new HashSet<string>();
        }

        public class Tracker
        {
            public readonly List<GoalState> Goals =
                new List<GoalState>();
            public readonly List<int> CompletionOrder =
                new List<int>();

            public GoalState ByIndex(int index)
            {
                foreach (GoalState g in Goals)
                    if (g.Index == index)
                        return g;
                return null;
            }

            // Current goal: enabled + incomplete primaries with
            // priority > 0, lowest priority first; then priority
            // 0 primaries in file order; then secondaries.
            public GoalState Current()
            {
                // Fail-only defend goals (Dec 24 L5 reactors)
                // never pin HUD current while a completable
                // goal exists; they are the fallback only.
                GoalState best = null;
                foreach (GoalState g in Goals)
                {
                    if (!g.Enabled || g.Completed || g.Failed ||
                        g.Secondary || g.Priority <= 0 ||
                        g.FailOnly)
                        continue;
                    if (best == null || g.Priority < best.Priority)
                        best = g;
                }
                if (best != null)
                    return best;
                foreach (GoalState g in Goals)
                    if (g.Enabled && !g.Completed && !g.Failed &&
                        !g.Secondary && !g.FailOnly)
                        return g;
                foreach (GoalState g in Goals)
                    if (g.Enabled && !g.Completed && !g.Failed &&
                        !g.FailOnly)
                        return g;
                foreach (GoalState g in Goals)
                    if (g.Enabled && !g.Completed && !g.Failed)
                        return g;
                return null;
            }

            // Keep-alive counter (Dec 24 2026 reactor slice):
            // fail_only defend goals alive/total, derived
            // generally from tracker state, no title literals.
            public int FailOnlyTotal()
            {
                int n = 0;
                foreach (GoalState g in Goals)
                    if (g.FailOnly) n++;
                return n;
            }
            public int FailOnlyAlive()
            {
                int n = 0;
                foreach (GoalState g in Goals)
                    if (g.FailOnly && !g.Failed) n++;
                return n;
            }
            public string AnnounceText(GoalState current)
            {
                if (current == null) return null;
                string text = "OBJECTIVE: " +
                    current.Title.ToUpperInvariant();
                int total = FailOnlyTotal();
                if (total > 0 && !current.FailOnly)
                    text += " (" + FailOnlyAlive() + " OF " +
                        total + " ALIVE)";
                return text;
            }

            // Dallas completion event fired at a position key.
            // Returns true only on the call that completes the
            // goal (counter guards need RequiredEventCount
            // distinct positions).
            public bool FireEvent(int index, string positionKey)
            {
                GoalState g = ByIndex(index);
                // Save-state v2: a disabled goal never
                // completes by observation (Dec 22 L3 G8
                // completed disabled on proximity). Dallas
                // aGoalCompleted uses ForceComplete.
                if (g == null || g.Completed || g.Failed ||
                    !g.ConsumerActive || !g.Enabled)
                    return false;
                g.EventPositionsFired.Add(positionKey);
                if (g.EventPositionsFired.Count <
                        g.RequiredEventCount)
                    return false;
                g.Completed = true;
                if (!CompletionOrder.Contains(g.Index))
                    CompletionOrder.Add(g.Index);
                return true;
            }

            // One target item completed (item modes). All items
            // must complete.
            public bool FireItem(int index, int item)
            {
                GoalState g = ByIndex(index);
                if (g == null || g.Completed || g.Failed ||
                    !g.ConsumerActive || !g.Enabled)
                    return false;
                g.ItemsDone.Add(item);
                if (g.ItemCount <= 0 ||
                    g.ItemsDone.Count < g.ItemCount)
                    return false;
                g.Completed = true;
                if (!CompletionOrder.Contains(g.Index))
                    CompletionOrder.Add(g.Index);
                return true;
            }

            // Dallas aGoalCompleted force (Dec 21 2026):
            // script-state guard already decided. A failed
            // goal never completes after (Dec 26 2026
            // fail-state: the tracker comment promised
            // this, ForceComplete did not enforce it, so a
            // later aGoalCompleted presented OBJECTIVE
            // COMPLETE for a failed keep-alive goal).
            public bool ForceComplete(int index)
            {
                GoalState g = ByIndex(index);
                if (g == null || g.Completed || g.Failed)
                    return false;
                g.Completed = true;
                g.Enabled = true;
                if (!CompletionOrder.Contains(g.Index))
                    CompletionOrder.Add(g.Index);
                return true;
            }

            // Dallas aGoalFailed force (Dec 24 2026).
            public bool ForceFail(int index)
            {
                GoalState g = ByIndex(index);
                if (g == null || g.Failed || g.Completed)
                    return false;
                g.Failed = true;
                g.Enabled = true;
                return true;
            }

            public bool SetEnabled(int index, bool enabled)
            {
                GoalState g = ByIndex(index);
                if (g == null || g.Enabled == enabled)
                    return false;
                g.Enabled = enabled;
                return true;
            }

            public int CompletedCount
            {
                get
                {
                    int n = 0;
                    foreach (GoalState g in Goals)
                        if (g.Completed)
                            n++;
                    return n;
                }
            }
        }
    }

    public static class LevelGoals
    {
        private const float kTriggerRadius = 3.0f;
        private const float kObjectRadius = 2.5f;
        private const float kProximityRadius = 3.5f;

        private static GoalTracker.Tracker s_tracker;
        private static List<D3Sidecar.GoalRecord> s_goals =
            new List<D3Sidecar.GoalRecord>();
        private static GameObject s_driver;
        private static int s_announcedIndex = -2;
        private static int s_announcedAlive = -1;
        // Dallas aFailLevel fired (Dec 26 2026): the
        // level is ending as a failure. No objective
        // announce/complete presentation after this --
        // the next-current objective and any late
        // completion in the fail window read as
        // progress. Reset per level instance in
        // StartLevel.
        private static bool s_levelFailed;
        internal static int StateRevision;

        internal static bool LevelFailedPresentation
        { get { return s_levelFailed; } }

        internal static void MarkLevelFailed()
        {
            s_levelFailed = true;
            StateRevision++;
        }

        internal static bool HasGoals()
        {
            return s_tracker != null && s_goals != null && s_goals.Count > 0;
        }

        internal static GoalTracker.GoalState GetGoalState(int index)
        {
            return s_tracker == null ? null : s_tracker.ByIndex(index);
        }

        internal static D3Sidecar.GoalRecord GetRecordByIndex(int index)
        {
            return RecordOf(index);
        }

        // Ordered active (enabled + incomplete) goals for GuideBot routing:
        // D3 authentic priority order (levelgoal.cpp:1070: lower priority
        // number = higher priority, 0 highest -> 1 -> 2 -> ...), primaries
        // before secondaries, breaking ties by goal index.
        internal static List<D3Sidecar.GoalRecord> ActiveGoalRecords()
        {
            var result = new List<D3Sidecar.GoalRecord>();
            if (s_tracker == null || s_goals == null)
                return result;
            var primaries = new List<D3Sidecar.GoalRecord>();
            var secondaries = new List<D3Sidecar.GoalRecord>();
            foreach (D3Sidecar.GoalRecord rec in s_goals)
            {
                GoalTracker.GoalState st = s_tracker.ByIndex(rec.Index);
                if (st == null || !st.Enabled || st.Completed ||
                    st.Failed || rec.FailOnly)
                    // Fail-only defend goal: GuideBot does
                    // not fetch-route to it (Dec 24 L5).
                    continue;
                if (rec.Secondary)
                    secondaries.Add(rec);
                else
                    primaries.Add(rec);
            }
            Comparison<D3Sidecar.GoalRecord> byPrio = delegate (D3Sidecar.GoalRecord a, D3Sidecar.GoalRecord b)
            {
                int cmp = a.Priority.CompareTo(b.Priority);
                return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
            };
            primaries.Sort(byPrio);
            secondaries.Sort(byPrio);
            result.AddRange(primaries);
            result.AddRange(secondaries);
            return result;
        }

        internal static string NormalizeGoalKey(string s)
        {
            if (string.IsNullOrEmpty(s))
                return "";
            var sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        internal static bool MatchesTitleOrAlias(D3Sidecar.GoalRecord goal, string query)
        {
            if (goal == null || string.IsNullOrEmpty(query))
                return false;
            if (string.Equals(goal.Title, query, StringComparison.OrdinalIgnoreCase))
                return true;
            if (goal.Aliases != null)
            {
                foreach (string al in goal.Aliases)
                    if (string.Equals(al, query, StringComparison.OrdinalIgnoreCase))
                        return true;
            }
            string qn = NormalizeGoalKey(query);
            if (qn.Length == 0)
                return false;
            if (NormalizeGoalKey(goal.Title) == qn)
                return true;
            if (goal.Aliases != null)
            {
                foreach (string al in goal.Aliases)
                    if (NormalizeGoalKey(al) == qn)
                        return true;
            }
            return false;
        }

        // Pure (verifier): does this completion event
        // complete at level start?
        internal static bool LevelStartCompletes(
            D3Sidecar.GoalEventRecord ev)
        {
            if (ev == null ||
                !ev.Routes.Contains("level_start"))
                return false;
            if (ev.AtS > 0f)
                return false;
            if (!string.IsNullOrEmpty(ev.GuardText) &&
                ev.GuardText.Contains("event_data"))
                return false;
            return true;
        }

        internal static void StartLevel()
        {
            StateRevision++;
            s_levelFailed = false;
            s_tracker = null;
            s_goals = new List<D3Sidecar.GoalRecord>();
            s_announcedIndex = -2;
            s_announcedAlive = -1;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Goals.Count == 0)
            {
                Debug.Log("[LevelGoals] no bound sidecar goals; " +
                    "goal display/tracking OFF.");
                return;
            }
            s_goals = data.Goals;
            s_tracker = new GoalTracker.Tracker();
            foreach (D3Sidecar.GoalRecord goal in s_goals)
            {
                int required = 1;
                foreach (D3Sidecar.GoalEventRecord ev in
                        goal.CompletionEvents)
                    if (ev.RequiredCount > required)
                        required = ev.RequiredCount;
                s_tracker.Goals.Add(new GoalTracker.GoalState
                {
                    Index = goal.Index,
                    Title = goal.Title,
                    Priority = goal.Priority,
                    Secondary = goal.Secondary,
                    Enabled = goal.Enabled,
                    ConsumerActive = goal.ConsumerActive,
                    FailOnly = goal.FailOnly,
                    ItemCount = goal.Items.Count,
                    RequiredEventCount = required,
                });
                Debug.Log("[LevelGoals] goal " + goal.Index +
                    " prio " + goal.Priority +
                    (goal.Secondary ? " secondary" : "") +
                    (goal.Enabled ? " enabled" : " disabled") +
                    " mode " + (goal.CompMode ?? "none") +
                    (goal.ConsumerActive
                        ? (goal.FailOnly
                            ? " active fail-only" : " active")
                        : " census") +
                    ": " + goal.Title +
                    (goal.Description != null
                        ? " -- " + goal.Description : ""));
            }
            bool v2Restore =
                D3SaveState.HasPendingRestore(data.LevelTag);
            if (v2Restore)
            {
                // Exact tracker restore; no level-start
                // replay, no fired-event re-derivation.
                RestoreJson(D3SaveState
                    .PendingSection("goals"));
                Debug.Log("[LevelGoals] D3State v2 " +
                    "restore: exact goal state, " +
                    s_tracker.CompletedCount + "/" +
                    s_tracker.Goals.Count + " completed.");
            }
            else
            {
                // Level-start Dallas events complete
                // immediately ONLY when truly level-start:
                // at_s>0 or an event_data timer guard means
                // a timer handler (Dec 24 L5 goal 6 at
                // 720 s completed at t=0; L13/L14 second).
                foreach (D3Sidecar.GoalRecord goal in s_goals)
                    foreach (D3Sidecar.GoalEventRecord ev in
                            goal.CompletionEvents)
                        if (LevelStartCompletes(ev))
                            CompleteByEvent(goal, ev,
                                "level_start");
                        else if (ev.Routes.Contains(
                                     "level_start"))
                            Debug.Log("[LevelGoals] goal " +
                                goal.Index + " level_start " +
                                "route gated (at_s=" + ev.AtS +
                                " guard=" + ev.GuardText +
                                "); timer handler owns it: " +
                                goal.Title);
                RestoreFiredEvents();
            }
            s_driver = new GameObject("LevelGoalsDriver");
            s_driver.AddComponent<LevelGoalsDriver>();
            AnnounceCurrent(true);
        }

        private static D3Sidecar.GoalRecord RecordOf(int index)
        {
            foreach (D3Sidecar.GoalRecord goal in s_goals)
                if (goal.Index == index)
                    return goal;
            return null;
        }

        private static string PosKey(Vector3 pos)
        {
            return pos.x.ToString("F1") + "," +
                   pos.y.ToString("F1") + "," +
                   pos.z.ToString("F1");
        }

        private static void AnnounceCurrent(bool force)
        {
            if (s_tracker == null || s_levelFailed)
                return;
            GoalTracker.GoalState current = s_tracker.Current();
            int index = current != null ? current.Index : -1;
            int alive = s_tracker.FailOnlyAlive();
            if (!force && index == s_announcedIndex &&
                alive == s_announcedAlive)
                return;
            s_announcedIndex = index;
            s_announcedAlive = alive;
            if (current == null)
            {
                Debug.Log("[LevelGoals] no current goal (" +
                    s_tracker.CompletedCount + "/" +
                    s_tracker.Goals.Count + " completed).");
                return;
            }
            Debug.Log("[LevelGoals] current goal " + current.Index +
                ": " + current.Title);
            try
            {
                GameplayManager.AddHUDMessage(
                    s_tracker.AnnounceText(current), -1, true);
            }
            catch (Exception ex)
            {
                Debug.Log("[LevelGoals] HUD announce failed: " +
                    ex.Message);
            }
        }

        private static void OnGoalCompleted(
            D3Sidecar.GoalRecord goal)
        {
            if (s_levelFailed)
            {
                // Recorded in the tracker/store; never
                // presented as progress after aFailLevel.
                Debug.Log("[LevelGoals] goal " + goal.Index +
                    " completed after level fail; " +
                    "OBJECTIVE COMPLETE suppressed: " +
                    goal.Title);
                return;
            }
            StateRevision++;
            string message = goal.CompletionMessage ?? goal.Title;
            Debug.Log("[LevelGoals] goal " + goal.Index +
                " COMPLETED: " + goal.Title);
            try
            {
                GameplayManager.AddHUDMessage(
                    "OBJECTIVE COMPLETE: " +
                    message.ToUpperInvariant(), -1, true);
            }
            catch (Exception ex)
            {
                Debug.Log("[LevelGoals] HUD complete failed: " +
                    ex.Message);
            }
            AnnounceCurrent(false);
            // EVT_LEVEL_GOAL_COMPLETE (Dec 26 2026):
            // Dallas scripts keyed on the completed
            // goal index; queued in ScriptState so a
            // script-driven completion never nests.
            ScriptState.OnLevelGoalComplete(goal.Index,
                goal.Title);
        }

        private static void CompleteByEvent(
            D3Sidecar.GoalRecord goal,
            D3Sidecar.GoalEventRecord ev, string key)
        {
            if (s_tracker == null)
                return;
            if (s_tracker.FireEvent(goal.Index, key))
                OnGoalCompleted(goal);
            else
            {
                GoalTracker.GoalState state =
                    s_tracker.ByIndex(goal.Index);
                if (state != null && !state.Completed)
                    Debug.Log("[LevelGoals] goal " + goal.Index +
                        " event " + (ev.Name ?? ev.Kind) + " fired (" +
                        state.EventPositionsFired.Count + "/" +
                        state.RequiredEventCount + ").");
            }
        }

        private static void CompleteByItem(
            D3Sidecar.GoalRecord goal, int item)
        {
            if (s_tracker != null &&
                s_tracker.FireItem(goal.Index, item))
                OnGoalCompleted(goal);
        }

        private static void ApplyEnableEvent(
            D3Sidecar.GoalRecord goal,
            D3Sidecar.GoalEventRecord ev)
        {
            if (s_tracker != null &&
                s_tracker.SetEnabled(goal.Index, ev.Enable))
            {
                StateRevision++;
                Debug.Log("[LevelGoals] goal " + goal.Index +
                    (ev.Enable ? " ENABLED: " : " DISABLED: ") +
                    goal.Title);
                AnnounceCurrent(false);
            }
        }

        // One observed position (trigger touch / damage /
        // proximity) against every event + item route that
        // matches its kind.
        private static void Observe(Vector3 pos, string routeKind,
            float radius)
        {
            if (s_tracker == null)
                return;
            foreach (D3Sidecar.GoalRecord goal in s_goals)
            {
                foreach (D3Sidecar.GoalEventRecord ev in
                        goal.CompletionEvents)
                {
                    if (!ev.HasPos ||
                        !ev.Routes.Contains(routeKind))
                        continue;
                    // Disabled / Dallas guard-flag gate
                    // (save-state v2): proximity never
                    // completes a disabled goal, and a
                    // guard-flag event defers to
                    // ScriptState until flags pass.
                    // Dallas script completes this goal
                    // itself (aGoalCompleted): proximity
                    // observation must not pre-empt the
                    // script's guard/flag (Dec 23 2026 L3
                    // Place goal completed at the
                    // cartridge spawn, flag never set,
                    // upload switch held forever).
                    if (ScriptState.ScriptCompletesGoal(
                            ev.Script, goal.Title))
                        continue;
                    GoalTracker.GoalState gst =
                        s_tracker.ByIndex(goal.Index);
                    if (gst == null ||
                        !D3SaveStateCore.GoalObserveAllowed(
                            gst.Enabled, gst.Completed,
                            ev.GuardFlags == null
                                ? null
                                : ev.GuardFlags.ToArray(),
                            GuardFlagValues(ev)))
                        continue;
                    float reach = routeKind ==
                        "trigger_proximity" && ev.RadiusM > 0f
                        ? ev.RadiusM : radius;
                    if (Vector3.Distance(pos, ev.Pos) <= reach)
                        CompleteByEvent(goal, ev, PosKey(ev.Pos));
                }
                foreach (D3Sidecar.GoalEventRecord ev in
                        goal.EnableEvents)
                {
                    if (!ev.HasPos ||
                        !ev.Routes.Contains(routeKind))
                        continue;
                    // Dallas script enables this goal itself
                    // (aGoalEnableDisable): proximity must
                    // not pre-empt its guard (Dec 23 2026
                    // L4 goal 5 enabled crossing ExitUpload
                    // before the upload movie ended; the
                    // script guard ctr_032 held, the goal
                    // route had no deferral). Same rule as
                    // completion above.
                    if (ScriptState.ScriptEnablesGoal(
                            ev.Script, goal.Title))
                        continue;
                    float reach = routeKind ==
                        "trigger_proximity" && ev.RadiusM > 0f
                        ? ev.RadiusM : radius;
                    if (Vector3.Distance(pos, ev.Pos) <= reach)
                        ApplyEnableEvent(goal, ev);
                }
                if (goal.CompMode == "activate" &&
                    routeKind == "trigger")
                    for (int i = 0; i < goal.Items.Count; i++)
                        if (goal.Items[i].HasPos &&
                            Vector3.Distance(pos,
                                goal.Items[i].Pos) <= radius)
                            CompleteByItem(goal, i);
                if ((goal.CompMode == "destroy" ||
                     goal.CompMode == "player_weapon") &&
                    routeKind == "object_damage")
                    for (int i = 0; i < goal.Items.Count; i++)
                        if (goal.Items[i].HasPos &&
                            Vector3.Distance(pos,
                                goal.Items[i].Pos) <= radius)
                            CompleteByItem(goal, i);
            }
        }

        // External actor completion/enable by goal title
        // (Dec 17 2026 L2 rescue chain): the scripted actor
        // is the Dallas event source (found-prisoner interval
        // check, loading timer), which no proximity route can
        // observe. Converter marks these goals
        // consumer_active with rescue_chain_route.
        internal static bool CompleteExternal(string title)
        {
            if (s_tracker == null || title == null)
                return false;
            foreach (D3Sidecar.GoalRecord goal in s_goals)
                if (MatchesTitleOrAlias(goal, title))
                {
                    if (s_tracker.FireEvent(goal.Index,
                            "external"))
                    {
                        OnGoalCompleted(goal);
                        return true;
                    }
                    return false;
                }
            Debug.Log("[LevelGoals] external complete: no " +
                "goal titled " + title);
            return false;
        }

        // Dallas aGoalCompleted / aGoalEnableDisable via
        // script-state (Dec 21 2026 L3 completion + GuideBot
        // alias/revision hook).
        internal static bool CompleteScriptState(string title)
        {
            if (s_tracker == null || title == null)
                return false;
            foreach (D3Sidecar.GoalRecord goal in s_goals)
                if (MatchesTitleOrAlias(goal, title))
                {
                    if (s_tracker.ForceComplete(goal.Index))
                    {
                        OnGoalCompleted(goal);
                        return true;
                    }
                    return false;
                }
            Debug.Log("[LevelGoals] script-state complete: " +
                "no goal titled " + title);
            return false;
        }

        // Dallas aGoalFailed via script-state (Dec 24 2026
        // L5 reactor chain): mark failed + HUD announce.
        internal static bool FailScriptState(string title)
        {
            if (s_tracker == null || title == null)
                return false;
            foreach (D3Sidecar.GoalRecord goal in s_goals)
                if (MatchesTitleOrAlias(goal, title))
                {
                    if (s_tracker.ForceFail(goal.Index))
                    {
                        StateRevision++;
                        Debug.Log("[LevelGoals] goal " +
                            goal.Index + " FAILED " +
                            "(script-state): " + goal.Title);
                        try
                        {
                            GameplayManager.AddHUDMessage(
                                "OBJECTIVE FAILED: " +
                                goal.Title.ToUpperInvariant(),
                                -1, true);
                        }
                        catch (Exception) { }
                        AnnounceCurrent(false);
                        return true;
                    }
                    return false;
                }
            Debug.Log("[LevelGoals] script-state fail: " +
                "no goal titled " + title);
            return false;
        }

        internal static bool IsFailedExternal(string title)
        {
            if (s_tracker == null || title == null)
                return false;
            foreach (D3Sidecar.GoalRecord goal in s_goals)
                if (MatchesTitleOrAlias(goal, title))
                {
                    GoalTracker.GoalState st =
                        s_tracker.ByIndex(goal.Index);
                    return st != null && st.Failed;
                }
            return false;
        }

        internal static bool SetEnabledExternal(string title,
            bool enabled)
        {
            if (s_tracker == null || title == null)
                return false;
            foreach (D3Sidecar.GoalRecord goal in s_goals)
                if (MatchesTitleOrAlias(goal, title))
                {
                    if (s_tracker.SetEnabled(goal.Index,
                            enabled))
                    {
                        StateRevision++;
                        Debug.Log("[LevelGoals] goal " +
                            goal.Index + (enabled
                                ? " ENABLED" : " DISABLED") +
                            " (script-state): " + goal.Title);
                        AnnounceCurrent(false);
                        return true;
                    }
                    return false;
                }
            return false;
        }

        internal static bool EnableExternal(string title)
        {
            if (s_tracker == null || title == null)
                return false;
            foreach (D3Sidecar.GoalRecord goal in s_goals)
                if (MatchesTitleOrAlias(goal, title))
                {
                    if (s_tracker.SetEnabled(goal.Index, true))
                    {
                        StateRevision++;
                        Debug.Log("[LevelGoals] goal " +
                            goal.Index + " ENABLED (external): " +
                            goal.Title);
                        AnnounceCurrent(false);
                        return true;
                    }
                    return false;
                }
            return false;
        }

        internal static bool IsEnabledExternal(string title)
        {
            if (s_tracker == null || title == null)
                return false;
            foreach (D3Sidecar.GoalRecord goal in s_goals)
                if (MatchesTitleOrAlias(goal, title))
                {
                    GoalTracker.GoalState st =
                        s_tracker.ByIndex(goal.Index);
                    return st != null && st.Enabled;
                }
            return false;
        }

        internal static bool IsCompletedExternal(string title)
        {
            if (s_tracker == null || title == null)
                return false;
            foreach (D3Sidecar.GoalRecord goal in s_goals)
                if (MatchesTitleOrAlias(goal, title))
                {
                    GoalTracker.GoalState st = s_tracker.ByIndex(goal.Index);
                    return st != null && st.Completed;
                }
            return false;
        }

        // External actor observation (Dec 17 2026 Child C).
        internal static void ObserveExternal(Vector3 pos)
        {
            if (s_tracker == null)
                return;
            Observe(pos, "trigger_proximity", kProximityRadius);
            Observe(pos, "trigger", kTriggerRadius);
        }

        internal static void OnTriggerPrefix(TriggerBase instance,
            Collider other, bool hasTriggered)
        {
            if (instance == null || other == null ||
                s_tracker == null)
                return;
            if ((instance.m_one_time && hasTriggered) ||
                (other.gameObject.layer == 12 &&
                 !instance.m_player_weapons))
                return;
            Observe(instance.transform.position, "trigger",
                kTriggerRadius);
        }

        internal static void OnDestroyableDamage(
            Destroyable instance)
        {
            if (instance == null || s_tracker == null)
                return;
            Observe(instance.transform.position, "object_damage",
                kObjectRadius);
        }

        // Proximity routes, ticked by the driver: Dallas
        // collide/use events, player item mode, enter item mode
        // (room AABB).
        internal static void TickProximity()
        {
            if (s_tracker == null)
                return;
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null)
                return;
            Vector3 pos = ship.transform.position;
            Observe(pos, "object_proximity", kProximityRadius);
            Observe(pos, "trigger_proximity", kProximityRadius);
            foreach (D3Sidecar.GoalRecord goal in s_goals)
            {
                if (goal.CompMode == "player")
                    for (int i = 0; i < goal.Items.Count; i++)
                        if (goal.Items[i].HasPos &&
                            Vector3.Distance(pos,
                                goal.Items[i].Pos) <=
                                kProximityRadius)
                            CompleteByItem(goal, i);
                if (goal.CompMode == "enter")
                    for (int i = 0; i < goal.Items.Count; i++)
                    {
                        D3Sidecar.GoalItemRecord item =
                            goal.Items[i];
                        if (!item.HasBounds)
                            continue;
                        Vector3 d = pos - item.Centre;
                        if (Math.Abs(d.x) <= item.Extents.x &&
                            Math.Abs(d.y) <= item.Extents.y &&
                            Math.Abs(d.z) <= item.Extents.z)
                            CompleteByItem(goal, i);
                    }
            }
        }

        // Save/load restore: completion/enable events whose
        // trigger already fired or whose switch already
        // activated apply immediately (RoomFog pattern).

        private static bool[] GuardFlagValues(
            D3Sidecar.GoalEventRecord ev)
        {
            if (ev.GuardFlags == null ||
                ev.GuardFlags.Count == 0)
                return new bool[0];
            bool[] values = new bool[ev.GuardFlags.Count];
            for (int i = 0; i < ev.GuardFlags.Count; i++)
                values[i] = ScriptState.GetFlagExternal(
                    ev.GuardFlags[i]);
            return values;
        }

        // Save-state v2 exact tracker snapshot/restore.
        internal static JObject SnapshotJson()
        {
            var o = new JObject();
            try
            {
                var items = new JArray();
                if (s_tracker != null)
                    foreach (GoalTracker.GoalState g in
                             s_tracker.Goals)
                    {
                        var e = new JObject();
                        e["index"] = g.Index;
                        e["enabled"] = g.Enabled;
                        e["completed"] = g.Completed;
                        e["failed"] = g.Failed;
                        e["fail_only"] = g.FailOnly;
                        var done = new JArray();
                        foreach (int i in g.ItemsDone)
                            done.Add(i);
                        e["items_done"] = done;
                        var fired = new JArray();
                        foreach (string s in
                                 g.EventPositionsFired)
                            fired.Add(s);
                        e["events_fired"] = fired;
                        items.Add(e);
                    }
                o["items"] = items;
                var order = new JArray();
                if (s_tracker != null)
                    foreach (int i in
                             s_tracker.CompletionOrder)
                        order.Add(i);
                o["completion_order"] = order;
            }
            catch (Exception ex)
            {
                Debug.Log("[LevelGoals] snapshot failed: " +
                    ex.Message);
            }
            return o;
        }

        internal static void RestoreJson(JObject o)
        {
            try
            {
                if (o == null || s_tracker == null)
                    return;
                JArray items = o["items"] as JArray;
                if (items != null)
                    foreach (JToken t in items)
                    {
                        JObject e = t as JObject;
                        if (e == null) continue;
                        GoalTracker.GoalState g =
                            s_tracker.ByIndex(
                                e["index"].Value<int>());
                        if (g == null) continue;
                        g.Enabled =
                            e["enabled"].Value<bool>();
                        g.Completed =
                            e["completed"].Value<bool>();
                        if (e["failed"] != null)
                            g.Failed = e["failed"].Value<bool>();
                        g.ItemsDone.Clear();
                        JArray done =
                            e["items_done"] as JArray;
                        if (done != null)
                            foreach (JToken d in done)
                                g.ItemsDone.Add(
                                    d.Value<int>());
                        g.EventPositionsFired.Clear();
                        JArray fired =
                            e["events_fired"] as JArray;
                        if (fired != null)
                            foreach (JToken f in fired)
                                g.EventPositionsFired.Add(
                                    f.ToString());
                    }
                s_tracker.CompletionOrder.Clear();
                JArray order =
                    o["completion_order"] as JArray;
                if (order != null)
                    foreach (JToken t in order)
                        s_tracker.CompletionOrder.Add(
                            t.Value<int>());
                StateRevision++;
                s_announcedIndex = -2;
            s_announcedAlive = -1;
                AnnounceCurrent(true);
            }
            catch (Exception ex)
            {
                Debug.Log("[LevelGoals] D3State restore " +
                    "failed (fail open): " + ex.Message);
            }
        }

        private static void RestoreFiredEvents()
        {
            try
            {
                TriggerBase[] triggers =
                    UnityEngine.Object.FindObjectsOfType<TriggerBase>();
                ScriptBase[] scripts =
                    UnityEngine.Object.FindObjectsOfType<ScriptBase>();
                FieldInfo trigField = typeof(TriggerBase).GetField(
                    "m_has_triggered",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                FieldInfo didField = null;
                for (Type t = typeof(ScriptBase);
                     t != null && didField == null; t = t.BaseType)
                    didField = t.GetField("did_activate",
                        BindingFlags.NonPublic |
                        BindingFlags.Public | BindingFlags.Instance);
                foreach (D3Sidecar.GoalRecord goal in s_goals)
                {
                    foreach (D3Sidecar.GoalEventRecord ev in
                            goal.CompletionEvents)
                        if (EventAlreadyFired(ev, triggers, scripts,
                                trigField, didField))
                            CompleteByEvent(goal, ev, PosKey(ev.Pos));
                    foreach (D3Sidecar.GoalEventRecord ev in
                            goal.EnableEvents)
                        if (EventAlreadyFired(ev, triggers, scripts,
                                trigField, didField))
                            ApplyEnableEvent(goal, ev);
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[LevelGoals] restore failed: " +
                    ex.Message);
            }
        }

        private static bool EventAlreadyFired(
            D3Sidecar.GoalEventRecord ev, TriggerBase[] triggers,
            ScriptBase[] scripts, FieldInfo trigField,
            FieldInfo didField)
        {
            if (!ev.HasPos)
                return false;
            if (ev.Routes.Contains("trigger") &&
                trigField != null)
            {
                foreach (TriggerBase tb in triggers)
                    if (tb != null && tb.m_one_time &&
                        Vector3.Distance(tb.transform.position,
                            ev.Pos) <= kTriggerRadius &&
                        (bool)trigField.GetValue(tb))
                        return true;
                return false;
            }
            if ((ev.Routes.Contains("object_damage") ||
                 ev.Routes.Contains("object_proximity")) &&
                didField != null)
            {
                foreach (ScriptBase sb in scripts)
                    if (sb != null &&
                        Vector3.Distance(sb.transform.position,
                            ev.Pos) <= kObjectRadius &&
                        (bool)didField.GetValue(sb))
                        return true;
            }
            return false;
        }
    }

    public class LevelGoalsDriver : MonoBehaviour
    {
        private float m_timer;

        private void Update()
        {
            try
            {
                m_timer += Time.deltaTime;
                if (m_timer < 0.25f)
                    return;
                m_timer = 0f;
                LevelGoals.TickProximity();
            }
            catch (Exception ex)
            {
                Debug.Log("[LevelGoals] driver failed: " +
                    ex.ToString());
                enabled = false;
            }
        }
    }
}
