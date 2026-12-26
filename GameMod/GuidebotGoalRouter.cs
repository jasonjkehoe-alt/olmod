using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // Universal D3 GuideBot Objective Router & D3 Wait/Return/Arrive
    // State Machine (Dec 21 2026, L2-L15 universal; preserves L1
    // canonical spawn->key path identically with zero level-filename
    // gating).
    //
    // Rides LevelGoals (sidecar goals[]) directly -- never a parallel
    // goal guess. Resolves the highest-priority enabled, incomplete
    // D3 goal, handles LGF_NOT_LOC_BASED (0x40) and
    // LGF_GB_DOESNT_KNOW_LOC (0x20), filters multi-item targets to
    // the nearest live/incomplete item, tracks moving targets, routes
    // indoor & outdoor topologies (staging at the nearest open handoff
    // mouth when crossing indoor<->outdoor), re-resolves automatically
    // on dynamic state revisions (goals, forcefields, circular doors,
    // scripted doors) and level load / save-load, and drives D3-style
    // wait -> chirp -> double-back -> resume -> arrive behaviour.
    //
    // Execution order in one GuideBot tick:
    //   1. DoModeGuidebot Prefix prio 500: GuideBotCommands (F4 UI)
    //   2. DoModeGuidebot Prefix prio 450: GuidebotAutoExit (L1 key advance)
    //   3. DoModeGuidebot Prefix prio 400: GuidebotGoalRouter (this file)
    //   4. DoModeGuidebot body -> GuideBotLeadPlayer -> CreatePathToSegment
    //      -> DoPathfindMovement (GuidebotSteering Prefix)
    //      -> DoPathFollow (GuidebotStuckReturn Prefix, GuidebotSteering Postfix)
    internal static class GuidebotGoalRouter
    {
        private const string kTag = "[GuidebotGoalRouter]";
        internal const int kFlagGbDoesntKnowLoc = 0x0020;
        internal const int kFlagNotLocBased = 0x0040;

        // D3 Wait / Chirp / Double-Back / Arrive tuning (mirrors
        // D3 scripts/AIGame.cpp:6498-6971).
        internal const float kWaitPlayerDistM = 30.0f;
        internal const float kWaitLosSeconds = 2.5f;
        internal const float kWaitHoldBeforeReturnSeconds = 3.0f;
        internal const float kReturnTriggerDistM = 25.0f;
        internal const float kReturnResumeDistM = 14.0f;
        internal const float kWaitResumeDistM = 22.0f;
        internal const float kArriveDistM = 4.5f;
        internal const float kArriveFetchDistM = 20.0f;
        private const float kMovingTargetRefreshSeconds = 0.75f;
        private const float kDynamicTargetMatchRadiusM = 6.0f;

        internal enum FollowPhase
        {
            Idle = 0,
            Leading = 1,
            Waiting = 2,
            Returning = 3,
            Arrived = 4,
        }

        internal enum TargetResolveStatus
        {
            None = 0,
            Found = 1,
            NotLocationBased = 2,
            NoNavData = 3,
        }

        internal class GoalTargetResolution
        {
            public TargetResolveStatus Status;
            public int GoalIndex = -1;
            public string Title;
            public Vector3 TargetPos;
            public int TargetSeg = -1;
            public bool IsOutdoor;
            public int ItemIndex = -1;
            public string HudMessage;
        }

        // Pure: destroy-event multi-item goal (Dec 24 L2
        // turrets): every item has a completion event
        // naming it via object_damage. L3 cartridge
        // (thief+cartridge) is false, unchanged.
        internal static bool IsDestroyEventMultiItemGoal(
            D3Sidecar.GoalRecord goal)
        {
            if (goal == null || goal.Items == null ||
                goal.Items.Count <= 1 ||
                goal.CompletionEvents == null)
                return false;
            foreach (D3Sidecar.GoalItemRecord item in
                     goal.Items)
            {
                bool found = false;
                foreach (D3Sidecar.GoalEventRecord ev in
                         goal.CompletionEvents)
                    if (ev.Name != null &&
                        ev.Name == item.Name &&
                        ev.Routes.Contains("object_damage"))
                    { found = true; break; }
                if (!found)
                    return false;
            }
            return true;
        }

        // Pure (verifier): may GuideBot fetch-route to a
        // candidate goal when the top active goal is
        // NOT_LOC_BASED? Dec 24 L5 flight: top goal
        // Keep-3-Reactors (prio 2, defend/timer) was
        // skipped and GuideBot led Jason to Escape
        // (prio 3) for the whole defend phase, to an
        // exit Dallas unlocks only at 720 s. A worse-
        // priority location goal must not pre-empt a
        // defend current goal; equal/ahead priority
        // sub-goals still route (umbrella shape).
        // Second cases: L10 NotLoc prio 2 sits behind
        // prio 0/1 location goals (top is location,
        // unaffected); L14 NotLoc prio 12 last.
        internal static bool MayRoutePastNotLoc(
            int topPriority, bool topNotLoc,
            int candidatePriority)
        {
            if (!topNotLoc)
                return true;
            return candidatePriority <= topPriority;
        }

        // Pure target-resolution core (reflection-driven by offline
        // verifier without Unity scene objects).
        internal static GoalTargetResolution ResolveGoalTargetCore(
            List<D3Sidecar.GoalRecord> activeGoals,
            Func<int, GoalTracker.GoalState> getState,
            Vector3 referencePos,
            Func<Vector3, bool> isPositionDoneOrDead)
        {
            var res = new GoalTargetResolution
            {
                Status = TargetResolveStatus.None,
            };
            if (activeGoals == null || activeGoals.Count == 0)
                return res;

            bool sawNotLoc = false;
            bool sawNoNav = false;
            int topPriority = activeGoals[0].Priority;
            bool topSecondary = activeGoals[0].Secondary;

            bool topNotLoc =
                (activeGoals[0].Flags & kFlagNotLocBased) != 0;
            foreach (D3Sidecar.GoalRecord goal in activeGoals)
            {
                if ((goal.Flags & kFlagNotLocBased) != 0)
                {
                    sawNotLoc = true;
                    continue;
                }
                if (!MayRoutePastNotLoc(topPriority,
                        topNotLoc, goal.Priority))
                    continue;
                if ((goal.Flags & kFlagGbDoesntKnowLoc) != 0)
                {
                    sawNoNav = true;
                    continue;
                }
                GoalTracker.GoalState st = getState != null ? getState(goal.Index) : null;
                bool foundCandidate = false;
                Vector3 bestPos = Vector3.zero;
                int bestSeg = -1;
                bool bestOutdoor = false;
                int bestItemIdx = -1;
                float bestDist = float.MaxValue;

                // 1. Live incomplete goal items first.
                if (goal.Items != null)
                {
                    for (int i = 0; i < goal.Items.Count; i++)
                    {
                        if (st != null && st.ItemsDone.Contains(i))
                            continue;
                        D3Sidecar.GoalItemRecord item = goal.Items[i];
                        if (!item.HasPos)
                            continue;
                        if (isPositionDoneOrDead != null &&
                            goal.Items.Count > 1 &&
                            isPositionDoneOrDead(item.Pos))
                            continue;
                        float d = Vector3.Distance(referencePos, item.Pos);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            bestPos = item.Pos;
                            bestSeg = item.Segnum;
                            bestOutdoor = item.Outdoor;
                            bestItemIdx = i;
                            foundCandidate = true;
                        }
                    }
                    // If multi-item dead-filter filtered
                    // everything: destroy-event goals must
                    // NOT fall back to a corpse (Dec 24 L2:
                    // GuideBot routed to dead turret).
                    // Other goals keep nearest fallback.
                    if (!foundCandidate &&
                        IsDestroyEventMultiItemGoal(goal))
                    {
                        sawNoNav = true;
                        continue;
                    }
                    if (!foundCandidate)
                    {
                        for (int i = 0; i < goal.Items.Count; i++)
                        {
                            if (st != null && st.ItemsDone.Contains(i))
                                continue;
                            D3Sidecar.GoalItemRecord item = goal.Items[i];
                            if (!item.HasPos)
                                continue;
                            float d = Vector3.Distance(referencePos, item.Pos);
                            if (d < bestDist)
                            {
                                bestDist = d;
                                bestPos = item.Pos;
                                bestSeg = item.Segnum;
                                bestOutdoor = item.Outdoor;
                                bestItemIdx = i;
                                foundCandidate = true;
                            }
                        }
                    }
                }

                // 2. Fallback to positioned Dallas completion
                // events (never a destroyed item's event).
                if (!foundCandidate &&
                    !IsDestroyEventMultiItemGoal(goal) &&
                    goal.CompletionEvents != null)
                {
                    foreach (D3Sidecar.GoalEventRecord ev in goal.CompletionEvents)
                    {
                        if (!ev.HasPos)
                            continue;
                        float d = Vector3.Distance(referencePos, ev.Pos);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            bestPos = ev.Pos;
                            bestSeg = -1;
                            bestOutdoor = false;
                            bestItemIdx = -1;
                            foundCandidate = true;
                        }
                    }
                }

                if (foundCandidate)
                {
                    res.Status = TargetResolveStatus.Found;
                    res.GoalIndex = goal.Index;
                    res.Title = goal.Title;
                    res.TargetPos = bestPos;
                    res.TargetSeg = bestSeg;
                    res.IsOutdoor = bestOutdoor;
                    res.ItemIndex = bestItemIdx;
                    return res;
                }

                // Only treat missing pos on a top-priority goal as NoNav if
                // nothing else at any priority resolves.
                if (goal.Priority == topPriority && goal.Secondary == topSecondary)
                    sawNoNav = true;
            }

            if (sawNotLoc && !sawNoNav)
            {
                res.Status = TargetResolveStatus.NotLocationBased;
                res.HudMessage = "This goal is not location based.";
                return res;
            }
            if (sawNoNav || sawNotLoc)
            {
                res.Status = sawNoNav
                    ? TargetResolveStatus.NoNavData
                    : TargetResolveStatus.NotLocationBased;
                res.HudMessage = sawNoNav
                    ? "I do not have nav. data on this goal."
                    : "This goal is not location based.";
            }
            return res;
        }

        // Pure D3 Wait / Chirp / Double-Back / Arrive state machine
        // (reflection-tested by offline verifier).
        internal static FollowPhase StepFollowStateCore(
            FollowPhase current,
            float distToTarget,
            float distToPlayer,
            bool playerVisible,
            float timeSincePlayerSeen,
            float timeInPhase,
            ref bool fetchedAfterArrive,
            out string transitionEvent)
        {
            transitionEvent = null;
            switch (current)
            {
                case FollowPhase.Leading:
                    if (distToTarget <= kArriveDistM)
                    {
                        transitionEvent = "arrived";
                        return FollowPhase.Arrived;
                    }
                    if (distToPlayer > kWaitPlayerDistM ||
                        (!playerVisible && timeSincePlayerSeen >= kWaitLosSeconds))
                    {
                        transitionEvent = "wait_for_player";
                        return FollowPhase.Waiting;
                    }
                    return FollowPhase.Leading;

                case FollowPhase.Waiting:
                    if (distToTarget <= kArriveDistM)
                    {
                        transitionEvent = "arrived";
                        return FollowPhase.Arrived;
                    }
                    if (distToPlayer <= kWaitResumeDistM && playerVisible)
                    {
                        transitionEvent = "resume_leading";
                        return FollowPhase.Leading;
                    }
                    if (timeInPhase >= kWaitHoldBeforeReturnSeconds &&
                        (distToPlayer > kReturnTriggerDistM || !playerVisible))
                    {
                        transitionEvent = "returning_to_player";
                        return FollowPhase.Returning;
                    }
                    return FollowPhase.Waiting;

                case FollowPhase.Returning:
                    if (distToPlayer <= kReturnResumeDistM && playerVisible)
                    {
                        transitionEvent = "player_rejoined";
                        return FollowPhase.Leading;
                    }
                    return FollowPhase.Returning;

                case FollowPhase.Arrived:
                    if (!fetchedAfterArrive && distToPlayer > kArriveFetchDistM)
                    {
                        fetchedAfterArrive = true;
                        transitionEvent = "arrived_fetch_player";
                        return FollowPhase.Returning;
                    }
                    return FollowPhase.Arrived;

                default:
                    return current;
            }
        }

        // ---- Live runtime state ----
        private static bool s_active;
        private static FollowPhase s_phase = FollowPhase.Idle;
        private static float s_phaseEnteredTime;
        private static float s_lastPlayerVisibleTime;
        private static bool s_fetchedAfterArrive;
        private static int s_activeGoalIndex = -1;
        private static string s_activeGoalTitle;
        private static Vector3 s_activeTargetPos;
        private static int s_activeTargetSeg = -1;
        private static bool s_activeTargetOutdoor;
        private static int s_activeItemIndex = -1;
        private static int s_appliedRouteSeg = -1;
        // Dec 22: what the router is leading to (D3 goal vs F4
        // command target vs the player) and how the current leg
        // routes (indoor BFS / staging exit commit / outdoor
        // Autopilot entry / outdoor point). Commands 4-7 ride the
        // same ActivateTarget path as Find Objective.
        internal enum TargetKind { Goal = 0, Command = 1, Player = 2 }
        internal enum RouteMode
        {
            None = 0, Indoor = 1, StagingExit = 2,
            OutdoorEntry = 3, OutdoorPoint = 4,
            // Dec 22 BNode nav: unified indoor+outdoor graph owns
            // travel (GuidebotBnodeNav); no cube BFS / funnel.
            BnodeNav = 5,
        }
        private static TargetKind s_targetKind = TargetKind.Goal;
        private static RouteMode s_routeMode = RouteMode.None;
        internal static TargetKind ActiveTargetKind
        { get { return s_targetKind; } }
        internal static RouteMode ActiveRouteMode
        { get { return s_routeMode; } }
        private static bool s_forceReplan;
        private static Vector3 s_holdAimTarget;
        private static int s_lastGoalRev = -1;
        private static int s_lastFfRev = -1;
        private static int s_lastCircRev = -1;
        private static int s_lastDoorRev = -1;
        private static float s_nextTargetRefreshTime;
        private static FieldInfo s_deactivateTimerField;
        private static bool s_deactivateTimerLookedUp;
        internal static int AppliedRouteCount;

        internal static bool IsActive { get { return s_active; } }
        internal static FollowPhase Phase { get { return s_phase; } }
        // Dec 26 S1 GuideBot phase restore: snapshot
        // phase was write-only. Pending phase applies
        // at the next goal activation when the goal
        // matches (legacy snapshots have no goal_index:
        // savedGoal=-1 applies to first activation,
        // logged degraded).
        private static FollowPhase s_pendingPhase =
            FollowPhase.Idle;
        private static int s_pendingPhaseGoal = -1;
        internal static bool GuidebotRestorePhaseApplies(
            string phase, int savedGoal,
            int activatingGoal)
        {
            if (phase != "Waiting" &&
                phase != "Returning" &&
                phase != "Arrived")
                return false;
            return savedGoal < 0 ||
                   savedGoal == activatingGoal;
        }
        internal static void RestorePhaseSnapshot(
            string phase, int goalIndex)
        {
            FollowPhase parsed = FollowPhase.Idle;
            if (phase == "Waiting")
                parsed = FollowPhase.Waiting;
            else if (phase == "Returning")
                parsed = FollowPhase.Returning;
            else if (phase == "Arrived")
                parsed = FollowPhase.Arrived;
            if (parsed == FollowPhase.Idle)
            {
                s_pendingPhase = FollowPhase.Idle;
                s_pendingPhaseGoal = -1;
                return;
            }
            s_pendingPhase = parsed;
            s_pendingPhaseGoal = goalIndex;
            Debug.Log(kTag + " guidebot phase restore " +
                "pending: " + parsed + " goal=" +
                goalIndex + (goalIndex < 0
                    ? " (legacy snapshot, no goal_index)"
                    : "") + ".");
        }
        internal static bool IsHoldingForPlayer
        {
            get { return s_active && s_phase == FollowPhase.Waiting; }
        }
        internal static bool IsArrived
        {
            get { return s_active && s_phase == FollowPhase.Arrived; }
        }
        internal static bool IsReturningToPlayer
        {
            get { return s_active && s_phase == FollowPhase.Returning; }
        }
        internal static Vector3 HoldAimTarget { get { return s_holdAimTarget; } }
        internal static Vector3 ActiveTargetPos { get { return s_activeTargetPos; } }
        internal static int ActiveTargetSeg { get { return s_activeTargetSeg; } }
        internal static bool ActiveTargetIsOutdoor { get { return s_activeTargetOutdoor; } }
        internal static int ActiveGoalIndex { get { return s_activeGoalIndex; } }

        internal static bool ConsumeForceReplan()
        {
            if (!s_forceReplan)
                return false;
            s_forceReplan = false;
            return true;
        }

        internal static void ResetForLevel()
        {
            s_active = false;
            s_phase = FollowPhase.Idle;
            s_phaseEnteredTime = 0f;
            s_lastPlayerVisibleTime = 0f;
            s_fetchedAfterArrive = false;
            s_activeGoalIndex = -1;
            s_activeGoalTitle = null;
            s_activeTargetPos = Vector3.zero;
            s_activeTargetSeg = -1;
            s_activeTargetOutdoor = false;
            s_activeItemIndex = -1;
            s_appliedRouteSeg = -1;
            s_targetKind = TargetKind.Goal;
            s_routeMode = RouteMode.None;
            s_forceReplan = false;
            s_holdAimTarget = Vector3.zero;
            s_lastGoalRev = LevelGoals.StateRevision;
            s_lastFfRev = ForcefieldGates.StateRevision;
            s_lastCircRev = CircularDoorPatch.StateRevision;
            s_lastDoorRev = ScriptState.DoorRevision;
            s_nextTargetRefreshTime = 0f;
            AppliedRouteCount = 0;
            s_pendingPhase = FollowPhase.Idle;
            s_pendingPhaseGoal = -1;
            GuidebotBnodeNav.Clear("level reset");
            GuidebotBnodes.ClearCache();
        }

        internal static void Deactivate(string reason)
        {
            if (!s_active)
                return;
            Debug.Log(kTag + " deactivated (" + (reason ?? "unspecified") +
                ", was goal " + s_activeGoalIndex + " " +
                (s_activeGoalTitle ?? "?") + ")");
            s_active = false;
            s_phase = FollowPhase.Idle;
            s_activeGoalIndex = -1;
            s_activeTargetSeg = -1;
            s_appliedRouteSeg = -1;
            s_routeMode = RouteMode.None;
            s_forceReplan = false;
            GuidebotBnodeNav.Clear("router deactivate");
        }

        // True when GuidebotGoalRouter owns Find Objective on this level.
        // Preserves L1's canonical spawn->key flight path identically
        // without level-filename gating: a level carrying canonical_txt
        // crossings keeps stock GO_TO_KEY while an uncollected
        // ItemType.KEY_SECURITY item remains in the world. Once collected
        // (or on any derived L2-L15 sidecar with LevelGoals), the universal
        // D3 goal router takes ownership.
        internal static bool ShouldHandleFindObjective()
        {
            try
            {
                if (GameplayManager.IsMultiplayer)
                    return false;
                D3Sidecar.SidecarData sc = D3Sidecar.Get();
                if (sc == null || !LevelGoals.HasGoals())
                    return false;
                bool isCanonicalCrossings =
                    sc.GuidebotCrossings != null &&
                    sc.GuidebotCrossings.Source == "canonical_txt";
                if (isCanonicalCrossings && HasLiveSecurityKeyItem())
                    return false;
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ShouldHandleFindObjective failed: " + ex.Message);
                return false;
            }
        }

        private static bool HasLiveSecurityKeyItem()
        {
            if (RobotManager.m_master_item_list == null)
                return false;
            for (int i = 0; i < RobotManager.m_master_item_list.Count; i++)
            {
                Item it = RobotManager.m_master_item_list[i];
                if (it != null && it.gameObject != null &&
                    it.gameObject.activeInHierarchy &&
                    it.m_type == ItemType.KEY_SECURITY)
                    return true;
            }
            return false;
        }

        private static bool IsLiveTargetDeadAt(Vector3 pos)
        {
            // For multi-item destroy goals (e.g. L2's 5 Perimeter Turrets),
            // check whether any active enemy or destroyable still exists
            // near pos. Fail-open (return false) if scene lists are absent.
            try
            {
                // Dec 26 2026: placed+matcen (dynamic
                // destroy-target check was blind to
                // placed bots).
                {
                    Robot[] allRobots =
                        RobotAi.AllRobotsCached();
                    for (int i = 0; i < allRobots.Length; i++)
                    {
                        Robot r = allRobots[i];
                        if (r != null && !r.m_is_guide_bot &&
                            r.c_go != null && r.c_go.activeInHierarchy &&
                            r.m_hp > 0f &&
                            Vector3.Distance(r.transform.position, pos) <= kDynamicTargetMatchRadiusM)
                            return false;
                    }
                }
                Destroyable[] dests = UnityEngine.Object.FindObjectsOfType<Destroyable>();
                if (dests != null)
                {
                    foreach (Destroyable d in dests)
                    {
                        if (d != null && d.gameObject != null &&
                            d.gameObject.activeInHierarchy && d.m_alive &&
                            Vector3.Distance(d.transform.position, pos) <= kDynamicTargetMatchRadiusM)
                            return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " IsLiveTargetDeadAt failed (fail-open): " + ex.Message);
                return false;
            }
        }

        private static Vector3 ResolveLiveTargetPos(Vector3 staticPos, string goalCompMode)
        {
            if (goalCompMode != "destroy" && goalCompMode != "player_weapon")
                return staticPos;
            try
            {
                // Dec 26 2026: placed+matcen (live
                // destroy-target position was blind to
                // placed bots).
                {
                    Robot best = null;
                    float bestD = kDynamicTargetMatchRadiusM;
                    Robot[] allRobots =
                        RobotAi.AllRobotsCached();
                    for (int i = 0; i < allRobots.Length; i++)
                    {
                        Robot r = allRobots[i];
                        if (r == null || r.m_is_guide_bot || r.c_go == null ||
                            !r.c_go.activeInHierarchy || r.m_hp <= 0f)
                            continue;
                        float d = Vector3.Distance(r.transform.position, staticPos);
                        if (d < bestD)
                        {
                            bestD = d;
                            best = r;
                        }
                    }
                    if (best != null)
                        return best.transform.position;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ResolveLiveTargetPos failed: " + ex.Message);
            }
            return staticPos;
        }

        private static int ResolveSegmentForWorldPos(Vector3 pos, int hintSeg, bool outdoor)
        {
            LevelData ld = GameManager.m_level_data;
            if (ld == null || ld.Segments == null || ld.Segments.Length == 0)
                return hintSeg;
            if (hintSeg >= 0 && hintSeg < ld.Segments.Length)
            {
                int foundHint = ld.FindSegmentContainingWorldPosition(pos, hintSeg);
                if (foundHint >= 0)
                    return foundHint;
            }
            int found = ld.FindSegmentContainingWorldPosition(pos);
            if (found >= 0)
                return found;
            // Nearest segment centre fallback (for outdoor objects slightly above terrain cubes)
            int best = -1;
            float bestD2 = float.MaxValue;
            for (int i = 0; i < ld.Segments.Length; i++)
            {
                if (ld.Segments[i].Pathfinding == PathfindingType.NONE)
                    continue;
                float d2 = (ld.Segments[i].Center - pos).sqrMagnitude;
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    best = i;
                }
            }
            return best;
        }

        // Universal route planning (Dec 22, L3 terrain wedge).
        // Decides HOW the bot gets to a target without ever routing
        // segment BFS through terrain cubes:
        //   Indoor       bot anchors indoors and indoor BFS
        //                (terrain+forcefield blocked, or marginal
        //                forcefield-allowed tier) reaches target.
        //   StagingExit  bot indoors, target not indoor-reachable
        //                (other building / outdoors): route to the
        //                exit handoff commit reachable from the
        //                bot; on reaching it/outdoors the router
        //                replans and the Autopilot takes the
        //                outdoor leg to the entry funnel/target.
        //   OutdoorEntry bot in terrain/outdoors, indoor target:
        //                Autopilot funnel whose commit indoor-
        //                reaches the target (forcefield-marginal
        //                tier included). No CreatePath from terrain.
        //   OutdoorPoint bot outdoors, outdoor target: Autopilot
        //                outdoor point route.
        // Returns false only when no tier routes (honest NO_ROUTE).
        // Pure decision over sidecar handoffs + IndoorBfsDistance;
        // no level/segment hardcoding.
        internal static bool PlanRoute(Robot bot, Vector3 targetPos,
            int targetSeg, bool targetIsOutdoor,
            out int routeSeg, out RouteMode mode, out int botAnchorSeg)
        {
            routeSeg = -1;
            mode = RouteMode.None;
            botAnchorSeg = -1;
            try
            {
                if (bot == null || bot.transform == null)
                    return false;
                Vector3 botPos = bot.transform.position;
                int tracked = bot.SegmentIndex;
                botAnchorSeg = Robot_DoPathfindMovement_GuidebotSteering
                    .ResolveAnchorSegment(botPos, tracked);
                bool botIndoor = botAnchorSeg >= 0 &&
                    !Robot_DoPathfindMovement_GuidebotSteering
                        .IsTerrainCube(botAnchorSeg);
                int targetAnchor = targetIsOutdoor
                    ? targetSeg
                    : Robot_DoPathfindMovement_GuidebotSteering
                        .ResolveAnchorSegment(targetPos, targetSeg);

                D3Sidecar.SidecarData sc = D3Sidecar.Get();
                List<D3Sidecar.NavHandoffRecord> handoffs =
                    sc != null && sc.Nav != null ? sc.Nav.Handoffs : null;

                if (targetIsOutdoor)
                {
                    if (!botIndoor)
                    {
                        routeSeg = targetSeg;
                        mode = RouteMode.OutdoorPoint;
                        return true;
                    }
                    // Indoor -> outdoor: exit commit reachable from
                    // the bot, nearest to the outdoor target.
                    int bestCommit = -1;
                    float bestScore = float.MaxValue;
                    if (handoffs != null)
                        foreach (D3Sidecar.NavHandoffRecord h in handoffs)
                        {
                            if (h.CommitSeg < 0)
                                continue;
                            if (h.DynamicGating && h.BlockerRef != null &&
                                IsBlockerCurrentlyClosed(h.BlockerRef))
                                continue;
                            // Route to the outdoor mouth segment
                            // (connector anchor at OutdoorPos), not
                            // just the indoor commit, so the bot
                            // actually exits (Dec 22).
                            int mouthSeg = Robot_DoPathfindMovement_GuidebotSteering
                                .ResolveAnchorSegment(h.OutdoorPos, -1);
                            if (mouthSeg < 0)
                                continue;
                            float inDist = Robot_DoPathfindMovement_GuidebotSteering
                                .IndoorBfsDistance(botAnchorSeg, mouthSeg, false);
                            if (inDist < 0f)
                                continue;
                            float score = inDist +
                                Vector3.Distance(h.OutdoorPos, targetPos);
                            if (score < bestScore)
                            {
                                bestScore = score;
                                bestCommit = mouthSeg;
                            }
                        }
                    if (bestCommit < 0)
                        return false;
                    routeSeg = bestCommit;
                    mode = RouteMode.StagingExit;
                    return true;
                }

                // Indoor target.
                if (targetAnchor < 0)
                    return false;
                if (botIndoor)
                {
                    float d = Robot_DoPathfindMovement_GuidebotSteering
                        .IndoorBfsDistance(botAnchorSeg, targetAnchor, true);
                    if (d < 0f)
                        d = Robot_DoPathfindMovement_GuidebotSteering
                            .IndoorBfsDistance(botAnchorSeg, targetAnchor, false);
                    if (d >= 0f)
                    {
                        routeSeg = targetAnchor;
                        mode = RouteMode.Indoor;
                        return true;
                    }
                    // Other building: exit staging, provided some
                    // entry funnel commit reaches the target.
                    bool entryExists = false;
                    int bestExit = -1;
                    float bestExitScore = float.MaxValue;
                    if (handoffs != null)
                        foreach (D3Sidecar.NavHandoffRecord h in handoffs)
                        {
                            if (h.CommitSeg < 0)
                                continue;
                            if (Robot_DoPathfindMovement_GuidebotSteering
                                    .IndoorBfsDistance(h.CommitSeg, targetAnchor, false) >= 0f)
                                entryExists = true;
                            if (h.DynamicGating && h.BlockerRef != null &&
                                IsBlockerCurrentlyClosed(h.BlockerRef))
                                continue;
                            int mouthSeg = Robot_DoPathfindMovement_GuidebotSteering
                                .ResolveAnchorSegment(h.OutdoorPos, -1);
                            if (mouthSeg < 0)
                                continue;
                            float inDist = Robot_DoPathfindMovement_GuidebotSteering
                                .IndoorBfsDistance(botAnchorSeg, mouthSeg, false);
                            if (inDist < 0f)
                                continue;
                            if (inDist < bestExitScore)
                            {
                                bestExitScore = inDist;
                                bestExit = mouthSeg;
                            }
                        }
                    if (!entryExists || bestExit < 0)
                        return false;
                    routeSeg = bestExit;
                    mode = RouteMode.StagingExit;
                    return true;
                }

                // Bot in terrain/outdoors, indoor target: entry
                // funnel must exist (Autopilot selects the actual
                // funnel; here we only prove one routes).
                if (handoffs != null)
                    foreach (D3Sidecar.NavHandoffRecord h in handoffs)
                    {
                        if (h.CommitSeg < 0)
                            continue;
                        if (Robot_DoPathfindMovement_GuidebotSteering
                                .IndoorBfsDistance(h.CommitSeg, targetAnchor, false) >= 0f)
                        {
                            routeSeg = targetAnchor;
                            mode = RouteMode.OutdoorEntry;
                            return true;
                        }
                    }
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " PlanRoute failed: " + ex.Message);
                return false;
            }
        }

        internal static bool IsBlockerCurrentlyClosed(D3Sidecar.NavBlockerRefRecord bref)
        {
            if (bref == null)
                return false;
            try
            {
                if (bref.Kind == "forcefield" || bref.Kind == "forcefield_marker")
                {
                    if (ForcefieldGates.IsPassOwnedForcefieldAt(bref.Pos, 4.0f))
                        return false;
                    Forcefield[] ffs = UnityEngine.Object.FindObjectsOfType<Forcefield>();
                    if (ffs != null)
                    {
                        foreach (Forcefield ff in ffs)
                            if (ff != null && ff.gameObject != null &&
                                ff.gameObject.activeSelf &&
                                Vector3.Distance(ff.transform.position, bref.Pos) <= 4.0f)
                                return true;
                    }
                    return false;
                }
                if (bref.Kind == "circular_door")
                    return CircularDoorPatch.IsLockedForGuidebotNear(bref.Pos, 4.0f);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " IsBlockerCurrentlyClosed failed: " + ex.Message);
            }
            return false;
        }

        private static void Hud(string msg)
        {
            try
            {
                GameplayManager.AddHUDMessage(msg, -1, true);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " HUD message failed: " + ex.Message);
            }
        }

        private static void PlayCue(SFXCue cue)
        {
            try { SFXCueManager.PlayCue2D(cue); }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SFX cue failed: " + ex.Message);
            }
        }

        private static void RefreshDeactivateTimer()
        {
            try
            {
                if (!s_deactivateTimerLookedUp)
                {
                    s_deactivateTimerLookedUp = true;
                    s_deactivateTimerField = AccessTools.Field(
                        typeof(Robot), "m_guidebot_deactivate_timer");
                }
                if (s_deactivateTimerField != null)
                    s_deactivateTimerField.SetValue(null,
                        (float)GameplayManager.m_game_time + 30f);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " RefreshDeactivateTimer failed: " + ex.Message);
            }
        }

        internal static bool ActivateCurrentGoal(Robot bot,
            bool forceUserCommand = false)
        {
            try
            {
                if (bot == null)
                    bot = Robot.m_guidebot;
                if (bot == null)
                {
                    Debug.Log(kTag + " ActivateCurrentGoal: no active GuideBot instance");
                    return false;
                }
                List<D3Sidecar.GoalRecord> activeGoals = LevelGoals.ActiveGoalRecords();
                Vector3 refPos = bot.transform != null ? bot.transform.position : Vector3.zero;
                GoalTargetResolution res = ResolveGoalTargetCore(
                    activeGoals, LevelGoals.GetGoalState, refPos, IsLiveTargetDeadAt);

                s_lastGoalRev = LevelGoals.StateRevision;
                s_lastFfRev = ForcefieldGates.StateRevision;
                s_lastCircRev = CircularDoorPatch.StateRevision;
                s_lastDoorRev = ScriptState.DoorRevision;

                if (res.Status == TargetResolveStatus.NotLocationBased ||
                    res.Status == TargetResolveStatus.NoNavData)
                {
                    Deactivate(res.Status.ToString());
                    Hud(res.HudMessage);
                    PlayCue(SFXCue.guidebot_response_negative);
                    Robot.GuidebotStatusString = res.HudMessage.ToUpperInvariant();
                    Robot.AI_guidebot_submode = AIGuidebotSubmodeType.WANDER_NEAR_PLAYER;
                    Robot.m_guidebot_goal = AIGuidebotSubmodeType.NONE;
                    Debug.Log(kTag + " non-navigable objective (" + res.Status +
                        "): " + res.HudMessage + " -> fallback WANDER_NEAR_PLAYER");
                    return false;
                }
                if (res.Status != TargetResolveStatus.Found)
                {
                    Deactivate("no active goals");
                    Hud("No active objectives remaining.");
                    PlayCue(SFXCue.guidebot_response_negative);
                    Robot.AI_guidebot_submode = AIGuidebotSubmodeType.WANDER_NEAR_PLAYER;
                    Robot.m_guidebot_goal = AIGuidebotSubmodeType.NONE;
                    Debug.Log(kTag + " NO_ACTIVE_GOALS -> fallback WANDER_NEAR_PLAYER");
                    return false;
                }

                D3Sidecar.GoalRecord goalRec = LevelGoals.GetRecordByIndex(res.GoalIndex);
                Vector3 livePos = ResolveLiveTargetPos(
                    res.TargetPos, goalRec != null ? goalRec.CompMode : null);
                int targetSeg = ResolveSegmentForWorldPos(livePos, res.TargetSeg, res.IsOutdoor);
                return ActivateTarget(bot, livePos, targetSeg,
                    res.IsOutdoor, res.Title, res.GoalIndex,
                    res.ItemIndex, TargetKind.Goal, forceUserCommand);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ActivateCurrentGoal failed: " + ex.ToString());
                return false;
            }
        }

        // Shared activation for Find Objective and F4 find-*
        // commands (Dec 22). Plans the route tier first; only an
        // indoor/staging leg builds a segment path, and it builds
        // it from the re-anchored indoor segment -- never BFS from
        // a terrain cube (the L3 4804 wedge). Outdoor tiers set the
        // goal segment and let the Autopilot engage next steering
        // tick. NO_ROUTE is honest: HUD + wander fallback.
        internal static bool ActivateTarget(Robot bot, Vector3 targetPos,
            int targetSeg, bool targetOutdoor, string title,
            int goalIndex, int itemIndex, TargetKind kind,
            bool forceUserCommand = false)
        {
            try
            {
                if (bot == null)
                    bot = Robot.m_guidebot;
                if (bot == null)
                {
                    Debug.Log(kTag + " ActivateTarget: no GuideBot");
                    return false;
                }
                Robot_DoPathfindMovement_GuidebotSteering
                    .ReanchorBotSegment(bot);
                // Same-target re-activation is a no-op (Dec 22 log:
                // 716 ACTIVE replans for one goal -- stock
                // FindNextGuidebotObjective calls + F4 presses each
                // rebuilt the path and reset phase/index, so the
                // bot never got going). Refresh timers only.
                // Explicit player commands (wheel sector 0, F4,
                // Shift+1..8) bypass the dedup and force a fresh
                // BNode plan -- Dec 22 log L26211: wheel Find
                // Objective on the wedged bot was swallowed here.
                // Only automatic stock polls hit the dedup.
                if (!forceUserCommand && s_active &&
                    s_targetKind == kind &&
                    s_activeGoalIndex == goalIndex &&
                    s_phase != FollowPhase.Arrived &&
                    Vector3.Distance(s_activeTargetPos, targetPos) < 1.0f)
                {
                    RefreshDeactivateTimer();
                    return true;
                }
                if (forceUserCommand)
                    GuidebotBnodeNav.ForceReplan("user command");
                int routeSeg;
                RouteMode mode;
                int botAnchor;
                // Unified BNode nav eligibility: router-owned D3
                // level with a nav graph, not F6 hand mode. When
                // eligible it plans multi-hop (terrain -> tunnel
                // -> terrain -> mine) in one Dijkstra; the legacy
                // PlanRoute tiers below remain only for levels
                // without nav data / L1 canonical / hand mode.
                bool bnodeEligible = false;
                try
                {
                    D3Sidecar.SidecarData scNav = D3Sidecar.Get();
                    bnodeEligible = ShouldHandleFindObjective() &&
                        GuidebotBnodes.GetGraph() != null &&
                        !(scNav != null &&
                          scNav.GuidebotLegsAbAvailable &&
                          scNav.GuidebotLegsMode == "hand");
                }
                catch (Exception) { }
                bool routeOk;
                if (bnodeEligible)
                {
                    mode = RouteMode.BnodeNav;
                    botAnchor = bot.SegmentIndex;
                    routeSeg = Robot_DoPathfindMovement_GuidebotSteering
                        .ResolveAnchorSegment(targetPos, targetSeg);
                    if (routeSeg < 0)
                        routeSeg = targetSeg >= 0 ? targetSeg
                            : (botAnchor >= 0 ? botAnchor : 0);
                    routeOk = true;
                }
                else
                {
                    routeOk = PlanRoute(bot, targetPos, targetSeg,
                        targetOutdoor, out routeSeg, out mode,
                        out botAnchor);
                }
                if (routeOk && (mode == RouteMode.Indoor ||
                        mode == RouteMode.StagingExit))
                {
                    s_forceReplan = true;
                    float distOut;
                    routeOk = bot.CreatePathToSegment(
                        routeSeg, 9999f, out distOut);
                    s_forceReplan = false;
                }
                if (!routeOk)
                {
                    Deactivate("NO_ROUTE");
                    Hud("The goal isn't currently reachable.");
                    PlayCue(SFXCue.guidebot_response_negative);
                    Robot.GuidebotStatusString = "GOAL UNREACHABLE";
                    Robot.AI_guidebot_submode =
                        AIGuidebotSubmodeType.WANDER_NEAR_PLAYER;
                    Robot.m_guidebot_goal = AIGuidebotSubmodeType.NONE;
                    Debug.Log(kTag + " NO_ROUTE to " + kind + " (" +
                        title + ") targetSeg=" + targetSeg +
                        " outdoor=" + targetOutdoor + " botAnchor=" +
                        botAnchor + " -> fallback WANDER_NEAR_PLAYER");
                    return false;
                }
                float now = (float)GameplayManager.m_game_time;
                bool goalChanged = s_activeGoalIndex != goalIndex ||
                    s_targetKind != kind || !s_active;
                s_active = true;
                s_targetKind = kind;
                s_routeMode = mode;
                s_activeGoalIndex = goalIndex;
                s_activeGoalTitle = title;
                s_activeTargetPos = targetPos;
                s_activeTargetSeg = targetOutdoor
                    ? targetSeg
                    : Robot_DoPathfindMovement_GuidebotSteering
                        .ResolveAnchorSegment(targetPos, targetSeg);
                s_activeTargetOutdoor = targetOutdoor;
                s_activeItemIndex = itemIndex;
                s_appliedRouteSeg = routeSeg;
                s_phase = FollowPhase.Leading;
                s_phaseEnteredTime = now;
                if (s_pendingPhase != FollowPhase.Idle)
                {
                    if (GuidebotRestorePhaseApplies(
                            s_pendingPhase.ToString(),
                            s_pendingPhaseGoal, goalIndex))
                    {
                        s_phase = s_pendingPhase;
                        Debug.Log(kTag + " [D3Reconcile] " +
                            "guidebot phase restored=" +
                            s_phase + " goal=" +
                            goalIndex + " degraded=" +
                            (s_pendingPhaseGoal < 0
                                ? 1 : 0) + ".");
                    }
                    else
                        Debug.Log(kTag + " guidebot phase" +
                            " restore dropped: saved " +
                            s_pendingPhase + " goal=" +
                            s_pendingPhaseGoal +
                            " != activating goal " +
                            goalIndex + " (Idle/Leading).");
                    s_pendingPhase = FollowPhase.Idle;
                    s_pendingPhaseGoal = -1;
                }
                s_lastPlayerVisibleTime = now;
                s_fetchedAfterArrive = false;
                AppliedRouteCount++;
                Robot.AI_guidebot_submode =
                    AIGuidebotSubmodeType.GO_TO_EXIT;
                Robot.m_guidebot_goal = AIGuidebotSubmodeType.NONE;
                Robot.m_guidebot_special_goal_segment = routeSeg;
                Robot.m_guidebot_goal_segment = routeSeg;
                Robot.m_guidebot_lead_mode =
                    Robot.GuidebotLeadModes.TO_GOAL;
                Robot.GuidebotStatusString =
                    "OBJECTIVE: " + (title ?? "").ToUpperInvariant();
                bot.sub_move_timer = 3f;
                RefreshDeactivateTimer();
                if (goalChanged)
                {
                    PlayCue(SFXCue.guidebot_command_follow);
                    Hud("FOLLOW ME: " + (title ?? "").ToUpperInvariant());
                }
                Debug.Log(kTag + " ACTIVE " + kind + " goal " +
                    goalIndex + " (" + title + ") item=" + itemIndex +
                    " pos=" + targetPos + " targetSeg=" +
                    s_activeTargetSeg + " routeSeg=" + routeSeg +
                    " mode=" + mode + " botAnchor=" + botAnchor +
                    " outdoor=" + targetOutdoor +
                    " appliedCount=" + AppliedRouteCount);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ActivateTarget failed: " + ex);
                return false;
            }
        }

        internal static void Tick(Robot bot)
        {
            if (bot == null || !bot.m_is_guide_bot)
                return;
            // Re-anchor even when the router is idle so return/
            // escort/wander start from the indoor segment the bot
            // is physically in, not an overlap terrain cube.
            Robot_DoPathfindMovement_GuidebotSteering
                .ReanchorBotSegment(bot);
            if (!s_active)
                return;
            try
            {
                // Yield immediately if player dismissed or manually redirected bot.
                if (Robot.AI_guidebot_submode == AIGuidebotSubmodeType.GO_AWAY ||
                    Robot.AI_guidebot_submode == AIGuidebotSubmodeType.GO_TO_PLAYER ||
                    Robot.AI_guidebot_submode == AIGuidebotSubmodeType.WANDER_NEAR_PLAYER ||
                    Robot.AI_guidebot_submode == AIGuidebotSubmodeType.NAPPING)
                {
                    Deactivate("submode changed to " + Robot.AI_guidebot_submode);
                    return;
                }

                float now = (float)GameplayManager.m_game_time;
                // Honest timer: do not refresh indefinitely on a
                // wedged bot (stock GO_TO_EXIT also refreshes;
                // the 12 s teleport backstop is the real rescue).
                if (GuidebotBnodeNav.IsProgressingOrHolding())
                    RefreshDeactivateTimer();

                // 1. Dynamic state-revision replanning (goal completed/enabled,
                //    forcefield dropped/pass picked up, iris/door unlocked).
                bool revChanged = s_targetKind == TargetKind.Goal &&
                    (s_lastGoalRev != LevelGoals.StateRevision ||
                    s_lastFfRev != ForcefieldGates.StateRevision ||
                    s_lastCircRev != CircularDoorPatch.StateRevision ||
                    s_lastDoorRev != ScriptState.DoorRevision);
                if (revChanged)
                {
                    int prevGoal = s_activeGoalIndex;
                    Debug.Log(kTag + " state revision changed (goal=" +
                        LevelGoals.StateRevision + " ff=" + ForcefieldGates.StateRevision +
                        " circ=" + CircularDoorPatch.StateRevision + " door=" +
                        ScriptState.DoorRevision + ") -- re-resolving objective");
                    bool ok = ActivateCurrentGoal(bot, true);
                    if (ok && prevGoal != s_activeGoalIndex)
                        PlayCue(SFXCue.guidebot_objective_found);
                    return;
                }

                // 1b. Staging-exit transition: bot reached the exit
                // commit / is outdoors -- replan the same target so
                // the outdoor Autopilot leg engages (Dec 22).
                if (s_routeMode == RouteMode.StagingExit &&
                    s_phase == FollowPhase.Leading)
                {
                    int tracked = bot.SegmentIndex;
                    bool outdoors = tracked >= 0 &&
                        Robot_DoPathfindMovement_GuidebotSteering
                            .IsTerrainCube(tracked) &&
                        Robot_DoPathfindMovement_GuidebotSteering
                            .ResolveAnchorSegment(bot.transform.position,
                                tracked) == tracked;
                    bool atMouth = tracked == s_appliedRouteSeg;
                    if (outdoors || atMouth)
                    {
                        // Flip to the outdoor leg directly (no
                        // ActivateTarget replan loop): Autopilot
                        // engages on OutdoorEntry/OutdoorPoint.
                        s_routeMode = s_activeTargetOutdoor
                            ? RouteMode.OutdoorPoint
                            : RouteMode.OutdoorEntry;
                        s_appliedRouteSeg = s_activeTargetSeg;
                        Robot.m_guidebot_special_goal_segment =
                            s_activeTargetSeg;
                        Robot.m_guidebot_goal_segment =
                            s_activeTargetSeg;
                        s_forceReplan = true;
                        Debug.Log(kTag + " staging exit reached (seg " +
                            tracked + ", outdoors=" + outdoors +
                            ") -- outdoor leg to " + s_activeGoalTitle +
                            " mode=" + s_routeMode);
                        return;
                    }
                }

                // 1c. Player target (Return to Ship) tracks the ship.
                if (s_targetKind == TargetKind.Player &&
                    GameManager.m_player_ship != null)
                {
                    s_activeTargetPos =
                        GameManager.m_player_ship.transform.position;
                    s_activeTargetSeg = GameManager.m_player_ship.SegmentIndex;
                }

                // 2. Periodic multi-item / moving-target refresh (e.g. L2 turrets).
                if (now >= s_nextTargetRefreshTime)
                {
                    s_nextTargetRefreshTime = now + kMovingTargetRefreshSeconds;
                    D3Sidecar.GoalRecord rec = LevelGoals.GetRecordByIndex(s_activeGoalIndex);
                    // Dec 22 L3 flight 2: the destroyed-item switch
                    // is only meaningful for destroy goals (the same
                    // gate ResolveLiveTargetPos uses). A multi-item
                    // dallas goal (L3 Acquire the Data Cartridge:
                    // thief + cartridge) has no robot/destroyable
                    // at the target pos, so IsLiveTargetDeadAt read
                    // "destroyed" every refresh -- 54 re-activations
                    // + scene scans in one flight tail.
                    if (rec != null && rec.Items != null && rec.Items.Count > 1 &&
                        (rec.CompMode == "destroy" ||
                         rec.CompMode == "player_weapon" ||
                         IsDestroyEventMultiItemGoal(rec)) &&
                        IsLiveTargetDeadAt(s_activeTargetPos))
                    {
                        Debug.Log(kTag + " current target item destroyed; switching to next live item");
                        ActivateCurrentGoal(bot, true);
                        return;
                    }
                    if (rec != null && s_activeItemIndex >= 0 &&
                        s_activeItemIndex < rec.Items.Count)
                    {
                        Vector3 updated = ResolveLiveTargetPos(
                            rec.Items[s_activeItemIndex].Pos, rec.CompMode);
                        if (Vector3.Distance(updated, s_activeTargetPos) > 1.5f)
                        {
                            s_activeTargetPos = updated;
                            int ns = ResolveSegmentForWorldPos(updated, s_activeTargetSeg,
                                s_activeTargetOutdoor);
                            if (ns >= 0 && ns != s_activeTargetSeg)
                            {
                                s_activeTargetSeg = ns;
                                int rs; RouteMode rm; int ba;
                                PlanRoute(bot, updated, ns,
                                    s_activeTargetOutdoor,
                                    out rs, out rm, out ba);
                                if (rs >= 0 && rs != s_appliedRouteSeg)
                                {
                                    s_appliedRouteSeg = rs;
                                    Robot.m_guidebot_special_goal_segment = rs;
                                    Robot.m_guidebot_goal_segment = rs;
                                    s_forceReplan = true;
                                }
                            }
                        }
                    }
                }

                // 3. D3 Wait / Chirp / Double-Back / Arrive state machine.
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null)
                    return;
                Vector3 botPos = bot.transform.position;
                Vector3 playerPos = ship.transform.position;
                float distToTarget = Vector3.Distance(botPos, s_activeTargetPos);
                float distToPlayer = Vector3.Distance(botPos, playerPos);
                bool playerVisible = bot.target_visible > 0;
                if (playerVisible)
                    s_lastPlayerVisibleTime = now;
                float timeSinceSeen = Mathf.Max(0f, now - s_lastPlayerVisibleTime);
                float timeInPhase = Mathf.Max(0f, now - s_phaseEnteredTime);

                string evt;
                FollowPhase nextPhase = StepFollowStateCore(
                    s_phase, distToTarget, distToPlayer, playerVisible,
                    timeSinceSeen, timeInPhase, ref s_fetchedAfterArrive, out evt);

                if (nextPhase != s_phase)
                {
                    s_phase = nextPhase;
                    s_phaseEnteredTime = now;
                    ApplyPhaseTransition(bot, botPos, playerPos, nextPhase, evt);
                }

                // Maintain hover aim for Waiting / Arrived phases.
                if (s_phase == FollowPhase.Waiting)
                {
                    Vector3 toPlayer = playerPos - botPos;
                    Vector3 dir = toPlayer.sqrMagnitude > 0.01f
                        ? toPlayer.normalized : bot.transform.forward;
                    s_holdAimTarget = botPos + dir * 0.25f;
                }
                else if (s_phase == FollowPhase.Arrived)
                {
                    s_holdAimTarget = s_activeTargetPos;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Tick failed: " + ex.Message);
            }
        }

        private static void ApplyPhaseTransition(Robot bot, Vector3 botPos,
            Vector3 playerPos, FollowPhase phase, string evt)
        {
            Debug.Log(kTag + " phase -> " + phase + " (" + (evt ?? "?") +
                ") goal=" + s_activeGoalIndex + " distTarget=" +
                Vector3.Distance(botPos, s_activeTargetPos).ToString("F1") +
                " distPlayer=" + Vector3.Distance(botPos, playerPos).ToString("F1"));
            switch (phase)
            {
                case FollowPhase.Waiting:
                    PlayCue(SFXCue.guidebot_response_appear);
                    Robot.GuidebotStatusString = "WAITING FOR YOU";
                    break;
                case FollowPhase.Returning:
                    Robot.m_guidebot_lead_mode = Robot.GuidebotLeadModes.TO_PLAYER;
                    Robot.GuidebotStatusString = "COMING BACK TO YOU";
                    if (GuideBotCommands.ChatterEnabled)
                        Hud("I AM COMING BACK TO GET YOU.");
                    if (s_routeMode == RouteMode.BnodeNav)
                    {
                        // Navigator replans to the player on the
                        // unified graph; no cube BFS to fail and
                        // zero Global_path_length.
                        GuidebotBnodeNav.ForceReplan("returning");
                    }
                    else
                    {
                        float retDist;
                        try { bot.CreatePathToPlayer(9999f, out retDist, true); }
                        catch (Exception ex)
                        {
                            Debug.Log(kTag + " CreatePathToPlayer failed: " + ex.Message);
                        }
                    }
                    break;
                case FollowPhase.Leading:
                    Robot.m_guidebot_lead_mode = Robot.GuidebotLeadModes.TO_GOAL;
                    Robot.GuidebotStatusString = "OBJECTIVE: " +
                        (s_activeGoalTitle ?? "").ToUpperInvariant();
                    if (evt == "player_rejoined")
                    {
                        PlayCue(SFXCue.guidebot_command_follow);
                        if (GuideBotCommands.ChatterEnabled)
                            Hud("COME ON!");
                    }
                    if (s_routeMode == RouteMode.BnodeNav)
                    {
                        GuidebotBnodeNav.ForceReplan("resume leading");
                        break;
                    }
                    int rs; RouteMode rm; int ba;
                    PlanRoute(bot, s_activeTargetPos,
                        s_activeTargetSeg, s_activeTargetOutdoor,
                        out rs, out rm, out ba);
                    s_routeMode = rm;
                    if (rs >= 0)
                    {
                        s_appliedRouteSeg = rs;
                        Robot.m_guidebot_special_goal_segment = rs;
                        Robot.m_guidebot_goal_segment = rs;
                        s_forceReplan = true;
                        float dOut;
                        try { bot.CreatePathToSegment(rs, 9999f, out dOut); }
                        catch (Exception ex)
                        {
                            Debug.Log(kTag + " resume CreatePathToSegment failed: " + ex.Message);
                        }
                    }
                    break;
                case FollowPhase.Arrived:
                    PlayCue(SFXCue.guidebot_objective_found);
                    Robot.GuidebotStatusString = "AT OBJECTIVE: " +
                        (s_activeGoalTitle ?? "").ToUpperInvariant();
                    Hud("AT OBJECTIVE: " + (s_activeGoalTitle ?? "").ToUpperInvariant());
                    break;
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelGuidebotGoalRouter)]
    public class GameplayManager_StartLevel_GuidebotGoalRouter
    {
        static void Postfix()
        {
            try { GuidebotGoalRouter.ResetForLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotGoalRouter] StartLevel reset failed: " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Robot), "DoModeGuidebot")]
    [HarmonyPriority(400)]
    public class Robot_DoModeGuidebot_GuidebotGoalRouter
    {
        static void Prefix(Robot __instance)
        {
            try { GuidebotGoalRouter.Tick(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotGoalRouter] DoModeGuidebot prefix failed: " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Robot), "FindNextGuidebotObjective")]
    public class Robot_FindNextGuidebotObjective_GuidebotGoalRouter
    {
        static bool Prefix(bool force_find, ref int __result)
        {
            if (!force_find)
                return true;
            try
            {
                if (!GuidebotGoalRouter.ShouldHandleFindObjective())
                    return true;
                GuidebotGoalRouter.ActivateCurrentGoal(Robot.m_guidebot);
                // Return NONE (0) so stock callers (SpawnGuideBot / wheel)
                // do not invoke GuidebotSetGoal() and stomp the goal router's
                // already-configured segment and submode.
                __result = (int)AIGuidebotSubmodeType.NONE;
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotGoalRouter] FindNextGuidebotObjective prefix failed (fail-open): " +
                    ex.Message);
                return true;
            }
        }
    }
}
