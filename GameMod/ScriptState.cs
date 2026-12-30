using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace GameMod
{
    // Wave 3 script-state consumer core (Dec 14, 2026).
    //
    // The sidecar script_state section (converters/
    // d3_script_state.py) carries every Dallas action in the
    // object-state / user-vars / timers / AI-goals /
    // inventory-pass / door families as data. This consumer
    // executes them generally -- no level, script, object or
    // position is hardcoded:
    //
    //   ScriptStateCore (pure, no Unity state): the state store
    //   (user vars/flags, mission flags, per-object state, door
    //   lock state, inventory list, AI goal records, saved-handle
    //   slots, script fire counters, armed timers), guard
    //   evaluation (qUserFlag / qUserVarValue conjunctions,
    //   qObjIsPlayer, ScriptActionCtr), root scheduling with
    //   timer-chain at_s delays, Tick() for due actions, and
    //   Serialize/Restore for save/load. The verifier harness
    //   drives this exact shipped code.
    //
    //   ScriptState (Unity): observes root scripts the way
    //   LevelGoals does -- level_start immediately, trigger
    //   volumes and object scripts by their fired-state
    //   transitions (TriggerBase.m_has_triggered /
    //   ScriptBase.did_activate polled by the driver, so a
    //   switch script fires when the .sp switch actually
    //   activates, never on mere proximity), destroy scripts on
    //   Destroyable damage. Physical application is the narrow,
    //   proven subset (ghost/hide/cloak on ENEMY/ITEM targets,
    //   door LockType, AI power/speed/FOV, inventory/key HUD +
    //   item hide, shields); every other op executes in the
    //   store and logs with its named physical gap from the
    //   sidecar. Targets not yet present (m_init_hidden robots
    //   before reveal) retry for 15 s, then fail open.
    //
    // Save/load: state re-derives at StartLevel from what the
    // loaded level proves -- level_start roots plus roots whose
    // trigger/switch already fired (the LevelGoals/RoomFog
    // restore pattern; timer stages catch up immediately, a
    // named approximation). No PlayerPrefs: persisting flags
    // across death-restart would contaminate a fresh run. The
    // core Serialize/Restore round-trip is harness-proven for a
    // future real save hook.
    //
    // Fail-open: no bound sidecar / no script_state leaves the
    // level exactly as today and logs why; one malformed
    // script_state record is skipped alone (slice 2). Census
    // actions never execute.
    //
    // Slice 2 (Dec 21 2026): recursive AND/OR guards as DNF
    // terms, new guard atoms (distance/exists/shields/random/
    // var-vs-var/constants), dynamic timer handlers scheduled
    // when an arming call applies (delay expression evaluated
    // against the store), EVT_MATCEN_CREATE roots fired by the
    // matcen spawn hook with the spawned bot as event object.
    //
    // L3 completion class (Dec 21 2026): Dallas goal/end ops
    // (aGoalCompleted/aGoalEnableDisable/end-level sequence)
    // execute generally; EVT_INTERVAL roots poll with guard
    // pre-check (D3 fires every frame, 0.25 s poll is the
    // approximation); trigger/item/enemy/door collide roots
    // and EVT_USE inventory roots observe by player proximity
    // with guard pre-check so a failed guard never consumes
    // the root; ENEMY destroy roots bind the placed Robot and
    // feed qObjExists==false on death (player robot kills now
    // feed the store). qObjOnTerrain = terrain-bounds +
    // indoor-AABB outside test (TerrainReverb.IsOutside).
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelScriptState)]
    public class GameplayManager_StartLevel_ScriptState
    {
        static void Postfix()
        {
            try { ScriptState.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3ScriptState] StartLevel postfix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    [HarmonyPriority(789)]
    public class Destroyable_ApplyDamage_ScriptState
    {
        // Postfix, not Prefix (Dec 27 L6 comb): EVT_DESTROY
        // roots (platform clutches) must observe hp AFTER
        // the killing blow; a Prefix fires them on the
        // first hit (guard is only a script counter).
        static void Postfix(Destroyable __instance)
        {
            try { ScriptState.OnDestroyableDamage(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[D3ScriptState] damage prefix failed: " +
                    ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(Robot), "SpawnRobotFromMatcen")]
    public class Robot_SpawnRobotFromMatcen_ScriptState
    {
        // SpawnRobotFromMatcen is STATIC void (decompile
        // L97150): Harmony __instance is always null, so
        // the Dec 24 spawned-bot objective driver never
        // received identity ("no identity; recorded
        // only" x48 in Jason's L5 flight). Exact spawned
        // robot = last master-list robot whose
        // m_spawned_by_matcen is this matcen (the
        // MatcenSkinFix.FindSpawnedRobot pattern every
        // other identity consumer uses).
        static void Postfix(Vector3 spawn_position,
            RobotMatcen matcen)
        {
            try
            {
                Robot spawned = matcen != null
                    ? MatcenSkinFix.FindSpawnedRobot(matcen)
                    : null;
                ScriptState.OnMatcenSpawn(
                    matcen != null && matcen.transform != null
                        ? matcen.transform.position
                        : spawn_position,
                    spawn_position, null, spawned);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3ScriptState] matcen spawn postfix " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    // Dallas-ghosted robot inert gates (Dec 23 2026
    // L4 plaza flight): ghosting only turned renderers
    // + colliders off, so stock awaken-by-distance put
    // script-ghosted mercenaries into APPROACH and they
    // shot the player invisibly before their scripted
    // intro. set_AI_mode is the awaken funnel: a
    // ghosted robot may only be ASLEEP (or DYING).
    // UpdateTargetInfo is target acquisition: blocked
    // so it never acquires/sees the player while
    // ghosted. Cloaked robots pass both (in-world).
    // MaybeFire (BotWeapons) and evader steering carry
    // the same IsGhostedRobot read. Unghost clears the
    // tag first, then RevealRobot wakes it normally.
    // Dec 25 2026: prior_target_visible /
    // m_collided_with_player are private on Robot
    // (reflection-verified); clear wake flags generally.
    internal static class RobotWakeFlags
    {
        private static readonly FieldInfo s_prior =
            AccessTools.Field(typeof(Robot),
                "prior_target_visible");
        private static readonly FieldInfo s_collided =
            AccessTools.Field(typeof(Robot),
                "m_collided_with_player");

        internal static void Clear(Robot r)
        {
            if (r == null)
                return;
            r.target_visible = 0;
            r.m_recently_hit = false;
            try
            {
                if (s_prior != null)
                    s_prior.SetValue(r, 0);
                if (s_collided != null)
                    s_collided.SetValue(r, false);
            }
            catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Robot), "set_AI_mode")]
    public class Robot_set_AI_mode_GhostGate
    {
        // Dec 25 2026 companion hazard (verified):
        // rewriting mode=ASLEEP and letting stock run
        // recurses MaybeExitAsleep -> set_AI_mode(wake)
        // -> GhostGate(ASLEEP) -> stock tail
        // MaybeExitAsleep forever on a still-ghosted
        // robot with target visible / always-pathfind,
        // any type, even submode NULL. Short-circuit:
        // park directly, never run stock set_AI_mode.
        static bool Prefix(Robot __instance,
            ref AIModeType mode, ref bool __result)
        {
            try
            {
                if (mode != AIModeType.DYING &&
                    ScriptState.IsGhostedRobot(__instance))
                {
                    __instance.AI_mode = AIModeType.ASLEEP;
                    if (__instance.AI_submode ==
                            AISubmodeType.LURKING)
                        __instance.AI_submode =
                            AISubmodeType.WANDER;
                    RobotWakeFlags.Clear(__instance);
                    __result = false;
                    return false;
                }
            }
            catch (Exception) { }
            return true;
        }
    }

    // Dec 25 2026: UpdateVisibility was not ghost-gated
    // (UpdateTargetInfo was), so a ghosted robot could
    // acquire target_visible and feed MaybeExitAsleep.
    [HarmonyPatch(typeof(Robot), "UpdateVisibility")]
    public class Robot_UpdateVisibility_GhostGate
    {
        static bool Prefix(Robot __instance,
            ref int __result)
        {
            try
            {
                if (ScriptState.IsGhostedRobot(__instance))
                {
                    RobotWakeFlags.Clear(__instance);
                    __result = 0;
                    return false;
                }
            }
            catch (Exception) { }
            return true;
        }
    }

    // Dec 25 2026 L3 SuperThief hard crash: stock
    // set_AI_mode never clears AI_submode LURKING for
    // non-lurking modes, and its tail calls
    // MaybeExitAsleep when ASLEEP or submode LURKING;
    // MaybeExitAsleep (target visible) calls
    // set_AI_mode(APPROACH/SEARCHING), whose tail
    // recurses forever on the stale LURKING submode
    // (stack overflow; stock counter only logs).
    // Entry class is general: CLAW/AMBUSH/etc carrier
    // parked ASLEEP by ghosting (submode untouched),
    // then unghosted and seen; also AMBUSH re-entry
    // while visible. Census: L1 EndSquids, L3
    // SuperThief, L4 mercs, L10 ambush ghosts.
    // Guard, two layers, all robots:
    // 1) clear stale LURKING -> WANDER before stock
    //    runs for a non-lurking requested mode
    //    (lurking entries still get LURKING from the
    //    stock switch). Low priority so GhostGate /
    //    Evader / Relentless redirects are seen final.
    // 2) per-robot re-entrancy depth cap: depth 0 and
    //    the legitimate MaybeExit nested call (1) run;
    //    depth >=2 is blocked (skip original), final
    //    mode stays the depth-1 wake mode.
    // Stock signatures reflection-verified Dec 25:
    // Robot.set_AI_mode(AIModeType, Single) -> Boolean,
    // AI_submode AISubmodeType {LURKING, WANDER}.
    [HarmonyPatch(typeof(Robot), "set_AI_mode")]
    [HarmonyPriority(100)]
    public class Robot_set_AI_mode_LurkingGuard
    {
        private static readonly
            Dictionary<Robot, int> s_depth =
                new Dictionary<Robot, int>();
        private static bool s_loggedBlock;

        internal static bool IsLurkingMode(AIModeType mode)
        {
            return mode == AIModeType.AMBUSH ||
                mode == AIModeType.SNIPER ||
                mode == AIModeType.CLAW ||
                mode == AIModeType.COWARD ||
                mode == AIModeType.BOSS1 ||
                mode == AIModeType.BOSS2 ||
                mode == AIModeType.DETONATOR;
        }

        static bool Prefix(Robot __instance,
            AIModeType mode, ref bool __state)
        {
            __state = false;
            try
            {
                if (__instance == null)
                    return true;
                int depth;
                s_depth.TryGetValue(__instance, out depth);
                if (depth >= 2)
                {
                    if (!s_loggedBlock)
                    {
                        s_loggedBlock = true;
                        Debug.Log("[D3LurkingGuard] blocked " +
                            "set_AI_mode re-entrancy depth " +
                            depth + " mode=" + mode +
                            " (stale LURKING recursion cap)");
                    }
                    return false;
                }
                if (!IsLurkingMode(mode) &&
                    __instance.AI_submode ==
                        AISubmodeType.LURKING)
                    __instance.AI_submode =
                        AISubmodeType.WANDER;
                s_depth[__instance] = depth + 1;
                __state = true;
                return true;
            }
            catch (Exception) { return true; }
        }

        static void Finalizer(Robot __instance,
            bool __state)
        {
            try
            {
                if (!__state || __instance == null)
                    return;
                int depth;
                if (s_depth.TryGetValue(__instance,
                        out depth))
                {
                    if (depth <= 1)
                        s_depth.Remove(__instance);
                    else
                        s_depth[__instance] = depth - 1;
                }
            }
            catch (Exception) { }
        }
    }

    // Dec 25 2026 round 2: an objective bot is
    // persistent (Dallas ai_flags 64) -- stock relevance
    // deactivation must never park it. Matcen34 spawn
    // outside every segment made RobotInRelevantSegment
    // permanently false, so one asleep window deactivated
    // the GO forever while the driver ticked it. Exempt
    // objective robots from relevance and force
    // ActivateRobot active; the driver also revives.
    [HarmonyPatch(typeof(RobotManager),
        "RobotInRelevantSegment")]
    public class RobotManager_Relevant_ObjectiveExempt
    {
        static bool Prefix(Robot robot, ref bool __result)
        {
            try
            {
                if (ScriptState.IsRelevanceExempt(robot))
                {
                    ScriptState.HealPendingOutside(robot);
                    __result = true;
                    return false;
                }
            }
            catch (Exception) { }
            return true;
        }
    }

    [HarmonyPatch(typeof(RobotManager), "ActivateRobot")]
    public class RobotManager_Activate_ObjectiveForce
    {
        static void Prefix(Robot cur_robot,
            ref bool force_active)
        {
            try
            {
                if (ScriptState.IsRelevanceExempt(
                        cur_robot))
                    force_active = true;
            }
            catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Robot), "UpdateTargetInfo")]
    public class Robot_UpdateTargetInfo_GhostGate
    {
        static bool Prefix(Robot __instance)
        {
            try
            {
                return !ScriptState.IsGhostedRobot(
                    __instance);
            }
            catch (Exception) { return true; }
        }
    }

    // Pure script-state core: store + guards + scheduling +
    // apply + serialize. No Unity types beyond the sidecar
    // record shapes.
    internal static class ScriptStateCore
    {
        public class Pending
        {
            public D3Sidecar.ScriptStateActionRecord Action;
            public float Due;
            public int Seq;
            public int Batch;
            // Event object position (matcen spawn) captured at
            // schedule time for event_object targets.
            public Vector3 EventPos;
            public bool HasEventPos;
            // Dec 24 2026 flight fixes: exact event identity
            // (spawned vehicle / robot), never nearest-by-pos
            // when the event instance is known.
            public D3Vehicles.Vehicle EventVehicle;
            public Robot EventRobot;
            // Dec 26 2026 guard atoms: event-object context
            // captured at schedule time (delayed actions
            // evaluate their guard against the firing
            // event, not whatever fired since).
            public int EventObjType = -1;
            public int EventParentType = -1;
            public string EventIdentity;
            public int GoalUid = -1;
            public int LevelGoalIndex = -1;
            public string LevelGoalTitle;
            // Dec 27 2026 L5 exit: EVT_PLAYER_MOVIE_END
            // pendings evaluate ScriptActionCtr RAW
            // (completed executions). Scheduling does not
            // pre-count (unlike ScheduleRoot), so the
            // own-counter -1 adjustment would let an intro
            // ctr<1 script re-fire at the exit movie.
            public bool PlayerMovieEnd;
        }

        public class Store
        {
            public Dictionary<int, float> Vars =
                new Dictionary<int, float>();
            public Dictionary<int, bool> Flags =
                new Dictionary<int, bool>();
            public Dictionary<int, bool> MissionFlags =
                new Dictionary<int, bool>();
            public Dictionary<int, bool> MissionLevelFlags =
                new Dictionary<int, bool>();
            public bool MissionSecretFlag;
            // target key (name or handle) -> last object-state op
            public Dictionary<string, string> ObjectStates =
                new Dictionary<string, string>();
            public Dictionary<string, bool> DoorLocked =
                new Dictionary<string, bool>();
            // Dallas anim frame by object position key
            // (Dec 18 2026 Octa): aObjPlayAnim end frame,
            // read back by qObjAnimFrame(me_handle) guards.
            public Dictionary<string, float> AnimFrames =
                new Dictionary<string, float>();
            public List<string> Inventory = new List<string>();
            public List<string> AiGoals = new List<string>();
            public Dictionary<int, string> SavedHandles =
                new Dictionary<int, string>();
            public Dictionary<int, int> ScriptFires =
                new Dictionary<int, int>();
            public Dictionary<int, float> ArmedTimers =
                new Dictionary<int, float>();
            public List<Pending> PendingList = new List<Pending>();
            public int NextSeq;
            public int NextBatch;
            // batch|guard_group -> result (Dallas block guard
            // evaluates once at block entry).
            public Dictionary<string, bool> GuardCache =
                new Dictionary<string, bool>();
            // Dec 29 2026 L5 exit-timer class: batch|guard_group
            // blocks already counted into ScriptFires for
            // flattened timer-handler scripts (script != root).
            // Serialized ctrblock lines (additive; old DLLs
            // ignore unknown lines).
            public HashSet<string> CountedBlocks =
                new HashSet<string>();
            // Dec 29 2026: chain_id -> skipped arming due
            // time; downstream stages due after it never
            // apply, even if Tick already extracted them in
            // the same frame (interval poll / frame hitch).
            public Dictionary<string, float> ChainCancelAfter =
                new Dictionary<string, float>();
            public int Applied;
            public int SkippedGuard;
            // Player position (Overload coords) for event_in_room
            // guard evaluation; set by the Unity consumer before
            // every guard evaluation. Absent = fail closed.
            public float[] PlayerPos;
            public bool HasPlayerPos;
            // Dec 28 2026 unit4 L13: live robot counts by
            // lowercased D3 gname (qObjCountTypeID feed,
            // BotWeapons.CountLiveByGname). Fed=false fails
            // the guard closed (never end a level on an
            // unfed zero).
            public Dictionary<string, int> ObjCounts =
                new Dictionary<string, int>();
            public bool ObjCountsFed;
            // Dec 28 2026 unit4 room damage: active
            // aRoomSetDamage zones, key room name, value
            // "minx,miny,minz,maxx,maxy,maxz,rate".
            // Serialized roomdmg lines (save/load).
            public Dictionary<string, string> RoomDamage =
                new Dictionary<string, string>();
            // Slice 2: per-object shields state, destroyed
            // prop positions fed by the Destroyable damage
            // hook, event object position for the root
            // currently firing, guard/delay random source
            // (seeded for harness determinism).
            public Dictionary<string, float> Shields =
                new Dictionary<string, float>();
            public HashSet<string> DestroyedPos =
                new HashSet<string>();
            public Vector3 CurrentEventPos;
            public bool HasCurrentEventPos;
            public D3Vehicles.Vehicle CurrentEventVehicle;
            public Robot CurrentEventRobot;
            public System.Random Rng = new System.Random(12345);
            // Sounds class (Dec 21 2026): current D3 music
            // region (-1 = none set) + last sound per target.
            public int MusicRegion = -1;
            // Dec 26 2026 room/misc class state.
            public Dictionary<string, string> RoomFaceTex =
                new Dictionary<string, string>();
            public Dictionary<int, string> RoomFogState =
                new Dictionary<int, string>();
            public Dictionary<int, string> RoomWindState =
                new Dictionary<int, string>();
            public int WaypointIndex = -1;
            public Vector3 WaypointPos;
            public bool HasWaypointPos;
            public List<string> SpareRobotKeys =
                new List<string>();
            public List<string> SpareRobotTypes =
                new List<string>();
            // Two-track music (Dec 26 2026): combat state
            // rides the same store serialize line as region.
            public bool MusicCombat;
            public Dictionary<string, string> ObjectSounds =
                new Dictionary<string, string>();
            // L3 completion class: player outside test,
            // raw-counter guard pre-check mode, goal/end
            // execution record.
            public bool PlayerOnTerrain;
            public bool RawCounters;
            // Event actor kind (Dec 22 2026 bump dispatch):
            // default weapon (every pre-existing observation
            // route is player-weapon driven); bump sets
            // EventIsWeapon=false, EventIsBump=true around
            // the root firing so qObjIsPlayerWeapon guards
            // hold and qObjIsPlayerOrPlayerWeapon guards pass.
            public bool EventIsWeapon = true;
            public bool EventIsBump;
            public HashSet<string> GoalsCompleted =
                new HashSet<string>();
            // Dec 27 2026 L7-beyond: aGoalItemCompleted
            // (goal|item) set, serialized goalitem lines.
            public HashSet<string> GoalItemsDone =
                new HashSet<string>();
            public bool EndLevelFired;
            // Cinematic/movie-end chain (Dec 23 2026 L4):
            // movie_end roots already scheduled by a
            // cinematic (once per root per level) and the
            // pending due times, serialized so a save
            // during the Dallas cinematic duration does
            // not kill the chain (L4 upload -> script 32
            // -> mercenary intro gate).
            public HashSet<int> MovieEndsScheduled =
                new HashSet<int>();
            public Dictionary<int, float> MovieEndPending =
                new Dictionary<int, float>();
            // EVT_PLAYER_MOVIE_END (Dec 27 2026 L5 exit):
            // Dallas fires it after EVERY player-target
            // cinematic (aCinematicIntro; gamecinematics.cpp
            // target==OBJ_PLAYER), not once at level start.
            // The converter routes these roots level_start,
            // so intro scripts fire at t0 (preserved); the
            // count below lets the DLL re-fire the roots
            // after each SUBSEQUENT player cinematic, when
            // guards select (L5 script 31 exit end_level
            // guard ctr_011>0, L15 pre-boss flag19).
            public int PlayerMoviesSeen;
            public Dictionary<int, float>
                PlayerMovieEndPending =
                    new Dictionary<int, float>();
            public List<string> HudMessages =
                new List<string>();
            // Effects state (Dec 23 2026 L4 upload):
            // spark emitters by target key -> rate/duration
            // record, lightning bolts spawned (src->dst
            // params), goals Dallas-enabled. Independent
            // consumer state the verifier reads back; the
            // Unity layer mirrors spark/lightning physicals.
            public Dictionary<string, string> SparkEmitters =
                new Dictionary<string, string>();
            public List<string> LightningBolts =
                new List<string>();
            public HashSet<string> GoalsEnabled =
                new HashSet<string>();
            // Dec 24 2026 L4 trains: Dallas difficulty
            // (0 Trainee..4 Insane; default 1 Rookie, Unity
            // layer probes Overload difficulty by
            // reflection), current AI goal_uid for
            // EVT_AIN_GOALCOMPLETE guards, matcen enable
            // state, clipboard position.
            public int Difficulty = 1;
            public int GoalUid = -1;
            public Dictionary<string, bool> MatcenEnabled =
                new Dictionary<string, bool>();
            // Dec 24 2026 L5 reactor / L6 entry chain:
            // Dallas-failed goals, level-fail latch, script
            // matcen/spew toggle state by Dallas name.
            // (Integrated: matcen toggles write BOTH
            // MatcenEnabled and MatcenStates; the L4 vehicle
            // spawner and L5 robot-matcen consumers each
            // read their own store/serialize lines.)
            public HashSet<string> GoalsFailed =
                new HashSet<string>();
            public bool LevelFailed;
            public Dictionary<string, bool> MatcenStates =
                new Dictionary<string, bool>();
            public Dictionary<string, bool> SpewStates =
                new Dictionary<string, bool>();
            // Dec 26 save heals: forcefield gate state
            // key -> "up,done" (additive store line;
            // old DLLs ignore unknown lines).
            public Dictionary<string, string>
                ForcefieldStates =
                    new Dictionary<string, string>();
            // Dec 24 2026 reactor/timer slice.
            public int ShownTimerId = -1;
            public bool ReactorDisplayInit;
            public string ReactorDisplayLabel;
            public Dictionary<string, float> InvulnerableUntil =
                new Dictionary<string, float>();
            public float PlayerShields = 100f;
            public List<string> GameMessages =
                new List<string>();
            // Dec 26 2026 guard atoms. EventObjType is the
            // D3 otype of event_data->it_handle for the
            // firing context (player 4, weapon 5 parent 4,
            // robot/vehicle 2, clutter 11; -1 = no event
            // object, type guards fail closed).
            // EventIdentity is the save-handle key space
            // ("player", robot/vehicle/external identity).
            // LevelGoalIndex/Title: EVT_LEVEL_GOAL_COMPLETE
            // event data. CanSeeKeys: Unity LOS feed keys
            // (CanSeeKey) currently true. ObjectLivePos:
            // guard-object live positions by Dallas name
            // (Unity binding feed; placed pos otherwise).
            public int EventObjType = -1;
            public int EventParentType = -1;
            public string EventIdentity;
            public int LevelGoalIndex = -1;
            public string LevelGoalTitle;
            public HashSet<string> CanSeeKeys =
                new HashSet<string>();
            public Dictionary<string, float[]> ObjectLivePos =
                new Dictionary<string, float[]>();
            // Dec 27 2026 L6 icon placement (held-
            // placement class, census 7 objects: L3
            // cartridges, L4 DataCartridge, L6
            // Builders/Collectors/Priest keys, L14
            // lens). HeldNames/PlaceGroups are data-
            // derived at InitHeldPlacement from the
            // sidecar actions (inv_add + clipboard_move
            // same Dallas name; EVT_USE place branch =
            // marker group with no inv_add). PlacedObjects
            // / ObjectPos carry the recorded clipboard
            // destination so object_in_room reads the
            // pedestal, never the player, for held
            // objects. ClipboardPos is the last
            // clipboard_store destination.
            public HashSet<string> HeldNames =
                new HashSet<string>();
            public HashSet<string> PlaceGroups =
                new HashSet<string>();
            public Dictionary<string, float[]> PlacedObjects =
                new Dictionary<string, float[]>();
            public Dictionary<string, float[]> ObjectPos =
                new Dictionary<string, float[]>();
            public float[] ClipboardPos;
        }

        // LOS feed key for a can_see condition: observer
        // pos + fov + dist (+ placed target pos when
        // bounds[5]==1). Unity layer and core must agree.
        public static string CanSeeKey(
            D3Sidecar.GuardConditionRecord c)
        {
            float fov = c.Bounds != null && c.Bounds.Length > 0
                ? c.Bounds[0] : 360f;
            float dist = c.Bounds != null && c.Bounds.Length > 1
                ? c.Bounds[1] : 0f;
            string key = PosKey(c.Pos) + "|" +
                fov.ToString("0") + "|" +
                dist.ToString("0.0");
            if (c.Kind == "can_see_obj" && c.Bounds != null &&
                c.Bounds.Length > 5 && c.Bounds[5] != 0f)
                key += "|t" + c.Bounds[2].ToString("0.0") +
                    "," + c.Bounds[3].ToString("0.0") + "," +
                    c.Bounds[4].ToString("0.0");
            return key;
        }

        public static string TargetKey(
            D3Sidecar.ScriptStateActionRecord a)
        {
            if (a.TargetName != null)
                return a.TargetName;
            if (a.TargetKind == "saved_handle")
                return "saved:" + a.TargetSlot;
            if (a.TargetKind == "event_object")
                return "event_object";
            return "none";
        }

        public static string PosKey(Vector3 p)
        {
            return p.x.ToString("0.0") + "," +
                   p.y.ToString("0.0") + "," +
                   p.z.ToString("0.0");
        }

        private static bool Compare(float lhs, string op, float rhs)
        {
            switch (op)
            {
                case "<": return lhs < rhs;
                case "<=": return lhs <= rhs;
                case ">": return lhs > rhs;
                case ">=": return lhs >= rhs;
                case "==": return lhs == rhs;
                case "!=": return lhs != rhs;
                default: return false;
            }
        }

        public static bool GuardPasses(Store store,
            D3Sidecar.ScriptStateActionRecord a)
        {
            if (!a.GuardSupported)
                // Door belt: unsupported guard on a door op
                // does not drop the door action; root firing
                // is the observation (see ScheduleRoot).
                // Supported guards still evaluate below.
                return IsDoorOp(a);
            // DNF-lite any_group (slice 1): members of a group
            // pass collectively when ANY member passes; plain
            // conjuncts must each pass. DNF terms (slice 2):
            // the guard passes when every cond of ONE term
            // passes (recursive AND/OR tree from the converter).
            var anyGroups = new Dictionary<int, bool>();
            var dnfTerms = new Dictionary<int, bool>();
            foreach (D3Sidecar.GuardConditionRecord c in
                     a.GuardConditions)
            {
                bool condPass = ConditionPasses(store, a, c);
                if (c.DnfTerm > 0)
                {
                    bool prev;
                    dnfTerms[c.DnfTerm] =
                        (!dnfTerms.TryGetValue(c.DnfTerm,
                             out prev) || prev) && condPass;
                }
                else if (c.AnyGroup > 0)
                {
                    bool prev;
                    anyGroups[c.AnyGroup] =
                        (anyGroups.TryGetValue(c.AnyGroup,
                             out prev) && prev) || condPass;
                }
                else if (!condPass)
                {
                    return false;
                }
            }
            foreach (KeyValuePair<int, bool> kv in anyGroups)
                if (!kv.Value)
                    return false;
            if (dnfTerms.Count > 0)
            {
                foreach (KeyValuePair<int, bool> kv in dnfTerms)
                    if (kv.Value)
                        return true;
                return false;
            }
            return true;
        }

        private static bool ConditionPasses(Store store,
            D3Sidecar.ScriptStateActionRecord a,
            D3Sidecar.GuardConditionRecord c)
        {
            {
                float lhs;
                if (c.Kind == "flag")
                {
                    bool v;
                    lhs = store.Flags.TryGetValue(c.Index, out v)
                        && v ? 1f : 0f;
                }
                else if (c.Kind == "var")
                {
                    float v;
                    lhs = store.Vars.TryGetValue(c.Index, out v)
                        ? v : 0f;
                }
                else if (c.Kind == "script_counter")
                {
                    int v;
                    lhs = store.ScriptFires.TryGetValue(c.Index,
                        out v) ? v : 0;
                    // ScheduleRoot counts the current firing;
                    // Dallas ScriptActionCtr counts completed
                    // executions, so the firing script's own
                    // counter reads one less while it runs.
                    if (!store.RawCounters &&
                        (c.Index == a.RootScript ||
                         c.Index == a.Script) && lhs > 0)
                        lhs -= 1;
                }
                else if (c.Kind == "object_anim_frame")
                {
                    // Root object's Dallas anim frame, keyed
                    // by root position (the switch the script
                    // is attached to). Unset = frame 0.
                    float v;
                    // Object_handles[N] guards carry the named
                    // object's position (Dec 21 2026); me_handle
                    // guards fall back to the root position.
                    lhs = (c.HasPos || a.HasRootPos) &&
                        store.AnimFrames.TryGetValue(
                            PosKey(c.HasPos ? c.Pos : a.RootPos),
                            out v) ? v : 0f;
                }
                else if (c.Kind == "player_on_terrain")
                {
                    lhs = store.PlayerOnTerrain ? 1f : 0f;
                }
                else if (c.Kind == "door_locked")
                {
                    bool locked;
                    string doorName = c.Name ?? a.RootName;
                    lhs = doorName != null &&
                        store.DoorLocked.TryGetValue(doorName,
                            out locked) && locked ? 1f : 0f;
                }
                else if (c.Kind == "event_is_player")
                {
                    lhs = EventPlayerPasses(store.EventIsWeapon,
                        store.EventIsBump, a.GuardText)
                        ? 1f : 0f;
                }
                else if (c.Kind == "event_in_room")
                {
                    // qObjRoom(it_handle)==Room_indexes[N]: the
                    // player is inside the Dallas room AABB the
                    // converter attached (security-pass checkpoint
                    // dispatch). No bounds / no player pos fails
                    // closed -- never true-by-construction, which
                    // would fire every checkpoint branch at once.
                    lhs = 0f;
                    if (store.HasPlayerPos &&
                        store.PlayerPos != null &&
                        store.PlayerPos.Length == 3 &&
                        c.Bounds != null && c.Bounds.Length == 6 &&
                        store.PlayerPos[0] >= c.Bounds[0] &&
                        store.PlayerPos[1] >= c.Bounds[1] &&
                        store.PlayerPos[2] >= c.Bounds[2] &&
                        store.PlayerPos[0] <= c.Bounds[3] &&
                        store.PlayerPos[1] <= c.Bounds[4] &&
                        store.PlayerPos[2] <= c.Bounds[5])
                        lhs = 1f;
                }
                else if (c.Kind == "const")
                {
                    lhs = 1f;
                }
                else if (c.Kind == "var_sum" ||
                         c.Kind == "var_diff")
                {
                    // qMathAdd/SubInt(var, var) cmp const
                    // (L14 bypass connector goal).
                    float va, vb;
                    va = store.Vars.TryGetValue(c.Index,
                        out va) ? va : 0f;
                    vb = store.Vars.TryGetValue(c.Index2,
                        out vb) ? vb : 0f;
                    lhs = c.Kind == "var_sum" ? va + vb
                        : va - vb;
                }
                else if (c.Kind == "obj_count_type")
                {
                    // qObjCountTypeID sum (L13 stormtrooper
                    // end chain): c.Name is comma-joined
                    // lowercased gnames. Unfed feed fails
                    // closed.
                    if (!store.ObjCountsFed || c.Name == null)
                        return false;
                    lhs = 0f;
                    foreach (string g in c.Name.Split(','))
                    {
                        int n;
                        if (store.ObjCounts.TryGetValue(
                                g, out n))
                            lhs += n;
                    }
                }
                else if (c.Kind == "event_object_identity")
                {
                    // it_handle == Object_handles[N] (L8 fan
                    // controller, L11 GoLeft): EventIdentity
                    // is the placed-object name key space.
                    // Unknown identity fails closed.
                    if (store.EventIdentity == null ||
                        c.Name == null)
                        return false;
                    lhs = store.EventIdentity == c.Name
                        ? 1f : 0f;
                }
                else if (c.Kind == "door_openable")
                {
                    // qDoorOpenable(door, it_handle) (L15
                    // Inner Stronghold goal-enable): locked
                    // in the script-state store refuses;
                    // key possession is the named earmark.
                    bool locked2;
                    string dn = c.Name ?? a.RootName;
                    lhs = dn != null &&
                        store.DoorLocked.TryGetValue(dn,
                            out locked2) && locked2
                        ? 0f : 1f;
                }
                else if (c.Kind == "var_var")
                {
                    float v, rhs;
                    lhs = store.Vars.TryGetValue(c.Index, out v)
                        ? v : 0f;
                    rhs = store.Vars.TryGetValue(c.Index2, out v)
                        ? v : 0f;
                    return Compare(lhs, c.Op, rhs);
                }
                else if (c.Kind == "event_distance")
                {
                    if (!store.HasPlayerPos ||
                        store.PlayerPos == null ||
                        store.PlayerPos.Length != 3 || !c.HasPos)
                        return false;
                    float dx = store.PlayerPos[0] - c.Pos.x;
                    float dy = store.PlayerPos[1] - c.Pos.y;
                    float dz = store.PlayerPos[2] - c.Pos.z;
                    lhs = (float)Math.Sqrt(
                        dx * dx + dy * dy + dz * dz);
                }
                else if (c.Kind == "object_exists")
                {
                    lhs = ObjectExists(store, c.Name,
                        c.HasPos ? (Vector3?)c.Pos : null)
                        ? 1f : 0f;
                }
                else if (c.Kind == "saved_exists")
                {
                    string key;
                    lhs = store.SavedHandles.TryGetValue(
                            c.Index, out key) &&
                        !IsDestroyedState(store, key) ? 1f : 0f;
                }
                else if (c.Kind == "object_shields")
                {
                    lhs = ObjectShields(store, c.Name,
                        c.HasPos ? (Vector3?)c.Pos : null,
                        c.InitialShields);
                }
                else if (c.Kind == "object_shields_var")
                {
                    float rhs;
                    lhs = ObjectShields(store, c.Name,
                        c.HasPos ? (Vector3?)c.Pos : null,
                        c.InitialShields);
                    rhs = store.Vars.TryGetValue(c.Index2,
                        out rhs) ? rhs : 0f;
                    return Compare(lhs, c.Op, rhs);
                }
                else if (c.Kind == "player_shields")
                {
                    lhs = store.PlayerShields;
                    if (c.Index2 >= 0)
                    {
                        float rhs;
                        rhs = store.Vars.TryGetValue(c.Index2,
                            out rhs) ? rhs : 0f;
                        return Compare(lhs, c.Op, rhs);
                    }
                }
                else if (c.Kind == "saved_shields")
                {
                    string key;
                    lhs = store.SavedHandles.TryGetValue(
                            c.Index, out key)
                        ? ObjectShields(store, key, null) : 0f;
                }
                else if (c.Kind == "player_type")
                {
                    // qObjType(qPlayerClosest(...)): the
                    // closest player object is OBJ_PLAYER
                    // (4, object.h) by construction; no
                    // player ship yet fails closed so an
                    // interval auto-add retries next poll.
                    if (!store.HasPlayerPos)
                        return false;
                    lhs = 4f;
                }
                else if (c.Kind == "goal_completed")
                {
                    // qGoalCompleted(Goal_indexes[N]): Dallas
                    // goal title carried by the converter;
                    // script-completed set + LevelGoals
                    // tracker (proximity completions).
                    lhs = c.Name != null &&
                        (store.GoalsCompleted.Contains(c.Name) ||
                         LevelGoals.IsCompletedExternal(c.Name))
                        ? 1f : 0f;
                }
                else if (c.Kind == "difficulty")
                {
                    lhs = store.Difficulty;
                }
                else if (c.Kind == "goal_uid")
                {
                    lhs = store.GoalUid;
                }
                else if (c.Kind == "goal_failed")
                {
                    // qGoalFailed(Goal_indexes[N]): mirror of
                    // goal_completed (Dec 24 2026 L5).
                    lhs = c.Name != null &&
                        (store.GoalsFailed.Contains(c.Name) ||
                         LevelGoals.IsFailedExternal(c.Name))
                        ? 1f : 0f;
                }
                else if (c.Kind == "event_obj_type" ||
                         c.Kind == "event_parent_type")
                {
                    // Dec 26 2026: qObjType/qObjIsType on
                    // it_handle / its parent. Unknown event
                    // type fails closed (never guess).
                    int t = c.Kind == "event_obj_type"
                        ? store.EventObjType
                        : store.EventParentType;
                    if (t < 0)
                        return false;
                    lhs = t;
                }
                else if (c.Kind == "level_goal_index")
                {
                    if (store.LevelGoalIndex < 0 &&
                        store.LevelGoalTitle == null)
                        return false;
                    lhs = store.LevelGoalIndex >= 0
                        ? store.LevelGoalIndex
                        : (c.Name != null &&
                           store.LevelGoalTitle == c.Name
                           ? c.Index : -1);
                }
                else if (c.Kind == "can_see_player" ||
                         c.Kind == "can_see_obj")
                {
                    // Unity LOS feed (UpdateGuardFeeds):
                    // distance + linecast, facing earmark.
                    lhs = store.CanSeeKeys.Contains(
                        CanSeeKey(c)) ? 1f : 0f;
                }
                else if (c.Kind == "object_in_room")
                {
                    // Carried object reads the player pos;
                    // bound live entity reads its live pos;
                    // otherwise the placed pos stands.
                    float[] p = null;
                    // Held-placement objects (Dec 27
                    // 2026): live bound pos, else the
                    // recorded placed/clipboard pos --
                    // never the player pos (the L6 door
                    // script needs both keys in their
                    // pedestals while the player stands
                    // elsewhere; a carried icon staged at
                    // ObjectMoveCamera is in no pedestal).
                    if (c.Name != null &&
                        store.HeldNames.Contains(c.Name))
                    {
                        if (!store.ObjectLivePos.TryGetValue(
                                c.Name, out p) &&
                            !store.PlacedObjects.TryGetValue(
                                c.Name, out p) &&
                            !store.ObjectPos.TryGetValue(
                                c.Name, out p))
                            p = c.HasPos
                                ? new float[] { c.Pos.x,
                                                c.Pos.y,
                                                c.Pos.z }
                                : null;
                    }
                    else if (c.Name != null &&
                        store.Inventory.Contains(c.Name) &&
                        store.HasPlayerPos)
                        p = store.PlayerPos;
                    else if (c.Name == null ||
                             !store.ObjectLivePos.TryGetValue(
                                 c.Name, out p))
                        p = c.HasPos
                            ? new float[] { c.Pos.x, c.Pos.y,
                                            c.Pos.z }
                            : null;
                    lhs = 0f;
                    if (p != null && p.Length == 3 &&
                        c.Bounds != null &&
                        c.Bounds.Length == 6 &&
                        p[0] >= c.Bounds[0] &&
                        p[1] >= c.Bounds[1] &&
                        p[2] >= c.Bounds[2] &&
                        p[0] <= c.Bounds[3] &&
                        p[1] <= c.Bounds[4] &&
                        p[2] <= c.Bounds[5])
                        lhs = 1f;
                }
                else if (c.Kind == "object_position")
                {
                    // Dec 28 unit4 qObjectPosition axis1:
                    // live bound pos, else placed pos.
                    // Value already metres (converter).
                    float[] p = null;
                    if (c.Name == null ||
                        !store.ObjectLivePos.TryGetValue(
                            c.Name, out p))
                        p = c.HasPos
                            ? new float[] { c.Pos.x,
                                            c.Pos.y,
                                            c.Pos.z }
                            : null;
                    if (p == null || p.Length != 3)
                        return false;
                    lhs = p[Math.Max(0,
                        Math.Min(2, c.Index))];
                }
                else if (c.Kind == "inventory_has")
                {
                    lhs = c.Name != null &&
                        store.Inventory.Contains(c.Name)
                        ? 1f : 0f;
                }
                else if (c.Kind == "goal_enabled")
                {
                    lhs = c.Name != null &&
                        (store.GoalsEnabled.Contains(c.Name) ||
                         LevelGoals.IsEnabledExternal(c.Name))
                        ? 1f : 0f;
                }
                else if (c.Kind == "event_saved_identity")
                {
                    string saved;
                    if (store.EventIdentity == null ||
                        !store.SavedHandles.TryGetValue(
                            c.Index, out saved))
                        return false;
                    lhs = saved == store.EventIdentity
                        ? 1f : 0f;
                }
                else if (c.Kind == "random_chance")
                {
                    lhs = (float)store.Rng.NextDouble();
                }
                else if (c.Kind == "random_value")
                {
                    if (c.Bounds == null || c.Bounds.Length < 2)
                        return false;
                    lhs = c.Bounds[0] + (float)store.Rng
                        .NextDouble() * (c.Bounds[1] - c.Bounds[0]);
                }
                else
                {
                    return false;
                }
                return Compare(lhs, c.Op, c.Value);
            }
        }


        // Robot EVT_DESTROY decision (Dec 23 2026 L3
        // flight: root 87 fired on a live ghosted
        // SuperThief hp326 because the binding found NO
        // ROBOT NEAR its placed pos -- save-load had
        // restored him 9 m away -- and PollRoots read
        // Bot==null as dead; root 49 then completed
        // Reacquire + Final inventory before upload, so
        // the kill gated nothing). D3 EVT_DESTROY fires
        // only on actual death (level3.cpp script 87,
        // is_dying gate): an unbound robot is UNKNOWN,
        // never dead. A bound robot fires on dying /
        // hp<=0, or on vanishing after being observed
        // alive. Pure, verifier driven.
        public static bool RobotDestroyFires(bool bound,
            bool observedAlive, bool botGone, bool dying,
            float hp)
        {
            if (!bound)
                return false;
            if (botGone)
                return observedAlive;
            return dying || hp <= 0f;
        }

        private static bool IsDestroyedState(Store store,
            string key)
        {
            string state;
            return key != null &&
                store.ObjectStates.TryGetValue(key, out state) &&
                (state.StartsWith("destroy") ||
                 state.StartsWith("delete") ||
                 state.StartsWith("kill"));
        }

        // Existence/shields against the state store (slice 2):
        // an object exists (shields alive-sentinel 1 vs the
        // zero threshold the converter emits) until a script
        // destroy/delete/kill, a set_shields/apply_damage
        // record, or the Destroyable-death position feed says
        // otherwise. Player kills of Robots are not fed (named
        // limitation; Destroyable props are).
        private static bool ObjectExists(Store store, string name,
            Vector3? pos)
        {
            if (IsDestroyedState(store, name))
                return false;
            float shields;
            if (name != null && store.Shields.TryGetValue(
                    name, out shields) && shields <= 0f)
                return false;
            if (pos.HasValue &&
                store.DestroyedPos.Contains(PosKey(pos.Value)))
                return false;
            return true;
        }

        private static float ObjectShields(Store store,
            string name, Vector3? pos)
        {
            return ObjectShields(store, name, pos, 0f);
        }

        private static float ObjectShields(Store store,
            string name, Vector3? pos, float initialShields)
        {
            float shields;
            if (name != null && store.Shields.TryGetValue(
                    name, out shields))
                return shields;
            if (IsDestroyedState(store, name))
                return 0f;
            if (pos.HasValue &&
                store.DestroyedPos.Contains(PosKey(pos.Value)))
                return 0f;
            // Threshold guards carry table.gam hp; never
            // evaluate <22500 against alive sentinel 1.
            if (initialShields > 0f)
                return initialShields;
            return ObjectExists(store, name, pos) ? 1f : 0f;
        }

        // Pure reactor/timer math (verifier-driven).
        public static int ReactorPercent(float shields,
            float initialShields)
        {
            if (initialShields <= 0f)
                return 0;
            float pct = (float)Math.Ceiling(
                Math.Max(0f, shields) / initialShields * 100f);
            return (int)Math.Min(100f, pct);
        }

        public static string FormatTimer(float remainingS)
        {
            int total = (int)Math.Ceiling(
                Math.Max(0f, remainingS));
            return (total / 60) + ":" +
                (total % 60).ToString("00");
        }

        public static bool DamageBlocked(Store store,
            string key, float now)
        {
            float until;
            return key != null &&
                store.InvulnerableUntil.TryGetValue(key,
                    out until) && until > now;
        }

        // Dallas numeric expression at apply/arm time (slice 2
        // timers; Dec 27 2026 generalised to value_expr -- L6
        // Builders forcefield sequence aUserVarSet(15,
        // 60-qGetDifficulty()*10) was stored as 0, so its timer
        // expired instantly and the Builders' Icon was
        // unreachable). key names the action target/root object
        // for qObjShields.
        public static float EvalExpr(Store store,
            D3Sidecar.DelayExprRecord expr, string key)
        {
            if (expr == null)
                return 0f;
            switch (expr.Kind)
            {
                case "const": return expr.Value;
                case "var":
                {
                    float v;
                    return store.Vars.TryGetValue(expr.Index,
                        out v) ? v : 0f;
                }
                case "ctr":
                {
                    int n;
                    return store.ScriptFires.TryGetValue(
                        expr.Index, out n) ? n : 0f;
                }
                case "difficulty":
                    return store.Difficulty;
                case "shields":
                    return ObjectShields(store, key, null);
                case "random":
                {
                    float a = EvalExpr(store, expr.A, key);
                    float b = EvalExpr(store, expr.B, key);
                    return a + (float)store.Rng.NextDouble() *
                        (b - a);
                }
                case "add":
                    return EvalExpr(store, expr.A, key) +
                        EvalExpr(store, expr.B, key);
                case "sub":
                    return EvalExpr(store, expr.A, key) -
                        EvalExpr(store, expr.B, key);
                case "mul":
                    return EvalExpr(store, expr.A, key) *
                        EvalExpr(store, expr.B, key);
                case "div":
                {
                    float b = EvalExpr(store, expr.B, key);
                    return b != 0f
                        ? EvalExpr(store, expr.A, key) / b
                        : 0f;
                }
                default:
                    return 0f;
            }
        }

        public static float EvalDelay(Store store,
            D3Sidecar.DelayExprRecord expr)
        {
            return EvalExpr(store, expr, null);
        }

        // Literal value, or the evaluated value_expr tree.
        public static float EffectiveValue(Store store,
            D3Sidecar.ScriptStateActionRecord a, string key)
        {
            return a.ValueExpr != null
                ? EvalExpr(store, a.ValueExpr, key)
                : a.Value;
        }

        // Schedule dynamic timer-handler actions when an
        // arming call applies (slice 2). Handler identity:
        // route "timer" + handler_timer_id + handler_kind;
        // object timers also match the handler root object
        // (name, or position within target radius). Guards
        // evaluate at due time (handler block entry).
        public static int ScheduleTimerHandlers(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            D3Sidecar.ScriptStateActionRecord arming,
            Pending armingPending, float now)
        {
            string kind = arming.Op == "level_timer"
                ? "level" : "object";
            float delay = arming.DelayExpr != null
                ? EvalDelay(store, arming.DelayExpr)
                : arming.DelayS;
            if (delay < 0f)
                delay = 0f;
            int batch = store.NextBatch++;
            int scheduled = 0;
            var roots = new HashSet<int>();
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
            {
                if (a.Route != "timer" || !a.ConsumerActive ||
                    a.HandlerKind != kind ||
                    a.HandlerTimerId != arming.TimerId)
                    continue;
                if (kind == "object")
                {
                    bool nameMatch = a.RootName != null &&
                        a.RootName == arming.TargetName;
                    bool posMatch = a.HasRootPos &&
                        arming.HasTargetPos &&
                        Vector3.Distance(a.RootPos,
                            arming.TargetPos) <= 3.5f;
                    if (!nameMatch && !posMatch)
                        continue;
                }
                store.PendingList.Add(new Pending
                {
                    Action = a,
                    Due = now + delay,
                    Seq = store.NextSeq++,
                    Batch = batch,
                    EventPos = armingPending != null
                        ? armingPending.EventPos : Vector3.zero,
                    HasEventPos = armingPending != null &&
                        armingPending.HasEventPos,
                    EventVehicle = armingPending != null
                        ? armingPending.EventVehicle : null,
                    EventRobot = armingPending != null
                        ? armingPending.EventRobot : null,
                });
                roots.Add(a.RootScript);
                scheduled++;
            }
            foreach (int root in roots)
            {
                int fires;
                store.ScriptFires.TryGetValue(root, out fires);
                store.ScriptFires[root] = fires + 1;
            }
            return scheduled;
        }

        // Cinematic -> EVT_AIN_MOVIE_END chain (Dec 23
        // 2026 L4 upload soft-lock): Dallas aCinematicSimple
        // /aCinematicIntro plays a movie on a target object;
        // when it ends, the EVT_AIN_MOVIE_END script attached
        // to that same object fires (converter route
        // "movie_end", root_name == cinematic target name:
        // L4 UploadMiddle -> script 32, L2 shuttle chain,
        // L13 objectives chain). Overload plays no
        // cinematic, so the duration is the timer: schedule
        // the matching movie_end roots at now+duration.
        // Dec 29 boss-end: recurring, not once per level
        // -- Dallas raises EVT_AIN_MOVIE_END at every
        // cinematic end, and ctr-gated second branches
        // (L6 script68 end_level at ctr==1, L10 script40)
        // need the second firing; dedupe only while a
        // firing is still pending. ScriptFires counts at
        // schedule
        // time so ScriptActionCtr guards in later scripts
        // (L4 mercenary intro ctr_032) read the completed
        // execution when they run after the due time.
        public static List<int> ScheduleMovieEnds(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            string targetName, float now, float duration)
        {
            var roots = new List<int>();
            if (store == null || actions == null ||
                string.IsNullOrEmpty(targetName))
                return roots;
            if (duration < 0f)
                duration = 0f;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
            {
                if (a.Route != "movie_end" ||
                    (!a.ConsumerActive && !IsDoorOp(a)) ||
                    a.RootName != targetName ||
                    store.MovieEndPending.ContainsKey(
                        a.RootScript) ||
                    roots.Contains(a.RootScript))
                    continue;
                roots.Add(a.RootScript);
            }
            foreach (int root in roots)
                // ScriptFires counts at DUE time (ApplyDue),
                // not schedule: ctr guards on the movie-end
                // script (mercenary intro on ctr_032) must
                // hold while the cinematic still runs, or
                // crossing the exit trigger early leaks the
                // goal enable (Dec 23 2026 L4 flight).
                ScheduleMovieEndRoot(store, actions, root,
                    now + duration, false);
            return roots;
        }

        public static int ScheduleMovieEndRoot(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            int rootScript, float due, bool countFire)
        {
            int batch = store.NextBatch++;
            int scheduled = 0;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
            {
                if (a.RootScript != rootScript ||
                    a.Route != "movie_end" ||
                    (!a.ConsumerActive && !IsDoorOp(a)))
                    continue;
                store.PendingList.Add(new Pending
                {
                    Action = a,
                    Due = due,
                    Seq = store.NextSeq++,
                    Batch = batch,
                    EventPos = store.CurrentEventPos,
                    HasEventPos = store.HasCurrentEventPos,
                });
                scheduled++;
            }
            if (scheduled > 0)
            {
                store.MovieEndsScheduled.Add(rootScript);
                store.MovieEndPending[rootScript] = due;
                if (countFire)
                {
                    int fires;
                    store.ScriptFires.TryGetValue(rootScript,
                        out fires);
                    store.ScriptFires[rootScript] = fires + 1;
                }
            }
            return scheduled;
        }

        // EVT_PLAYER_MOVIE_END roots (Dec 27 2026 L5
        // exit soft-lock, Jason flight): converter route
        // is level_start (Dec 18 L3 intro assumption), so
        // every such root fires once at t0. Intro scripts
        // (ctr<1) execute there; a later guard-gated root
        // (L5 script 31 aStartEndlevelSequencePath, guard
        // ScriptActionCtr_011>0) guard-skips at t0 and
        // nothing ever re-fires it -- defend won, exit
        // trigger + goals completed, level never ended.
        // D3 truth: EVT_PLAYER_MOVIE_END is a recurring
        // level event after each player-target cinematic
        // (aCinematicIntro target is the player object,
        // DallasFuncs.cpp; aCinematicSimple targets an
        // object and raises EVT_AIN_MOVIE_END instead).
        // Fix: count player cinematics; the first is the
        // intro already represented by the level_start
        // firing (intro timing/behaviour unchanged in
        // every level), each subsequent one schedules all
        // EVT_PLAYER_MOVIE_END roots at now+duration and
        // their Dallas guards select, exactly as D3.
        public static List<int> PlayerMovieEndRoots(
            List<D3Sidecar.ScriptStateActionRecord> actions)
        {
            var roots = new List<int>();
            if (actions == null)
                return roots;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
            {
                if (a.RootEvent != "EVT_PLAYER_MOVIE_END" ||
                    a.Script != a.RootScript ||
                    (!a.ConsumerActive && !IsDoorOp(a)) ||
                    roots.Contains(a.RootScript))
                    continue;
                roots.Add(a.RootScript);
            }
            return roots;
        }

        public static int SchedulePlayerMovieEndRoot(
            Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            int rootScript, float due)
        {
            int batch = store.NextBatch++;
            int scheduled = 0;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
            {
                if (a.RootScript != rootScript ||
                    a.Script != rootScript ||
                    a.RootEvent != "EVT_PLAYER_MOVIE_END" ||
                    (!a.ConsumerActive && !IsDoorOp(a)))
                    continue;
                store.PendingList.Add(new Pending
                {
                    Action = a,
                    Due = due,
                    Seq = store.NextSeq++,
                    Batch = batch,
                    EventPos = store.CurrentEventPos,
                    HasEventPos = store.HasCurrentEventPos,
                    PlayerMovieEnd = true,
                });
                scheduled++;
            }
            if (scheduled > 0)
                store.PlayerMovieEndPending[rootScript] = due;
            return scheduled;
        }

        // Returns roots scheduled (empty for the intro
        // cinematic, which the level_start firing covers).
        public static List<int> SchedulePlayerMovieEnds(
            Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            float now, float duration)
        {
            var roots = new List<int>();
            if (store == null || actions == null)
                return roots;
            store.PlayerMoviesSeen++;
            if (store.PlayerMoviesSeen < 2)
                return roots;
            if (duration < 0f)
                duration = 0f;
            foreach (int root in PlayerMovieEndRoots(actions))
            {
                if (store.PlayerMovieEndPending
                        .ContainsKey(root))
                    continue;
                if (SchedulePlayerMovieEndRoot(store, actions,
                        root, now + duration) > 0)
                    roots.Add(root);
            }
            return roots;
        }

        // Save-load heal (Dec 27 2026): a save taken after
        // the exit cinematic already ran on the broken
        // build (Jason L5 slot 3, outside, goals complete)
        // owes the movie-end end_level. Only end_level
        // roots heal, only when their Dallas guard passes
        // in the restored store and no end_level has
        // fired: the guard passing means the script that
        // started the exit movie already executed.
        public static List<int>
            MissedPlayerMovieEndEndLevelRoots(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions)
        {
            var roots = new List<int>();
            if (store == null || actions == null ||
                store.EndLevelFired)
                return roots;
            foreach (int root in PlayerMovieEndRoots(actions))
            {
                if (store.PlayerMovieEndPending
                        .ContainsKey(root))
                    continue;
                bool hasEndLevel = false;
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in actions)
                    if (a.RootScript == root &&
                        a.Script == root &&
                        a.Op == "end_level" &&
                        a.ConsumerActive)
                        hasEndLevel = true;
                if (hasEndLevel &&
                    RootGuardPasses(store, actions, root))
                    roots.Add(root);
            }
            return roots;
        }

        // Dallas HUD format vararg (Dec 23 2026): %d/%i/%f/%s
        // filled from the carried var/ctr/const; an
        // unevaluable expr leaves the placeholder and the
        // caller logs it -- never a guessed number.
        public static string FormatHudMessage(Store store,
            D3Sidecar.ScriptStateActionRecord a)
        {
            string text = a.MessageText ?? a.MessageName ?? "";
            if (a.FormatArgKind == null &&
                a.FormatArgValueExpr == null)
                return text;
            float v;
            bool have = false;
            if (a.FormatArgValueExpr != null)
            {
                v = EvalExpr(store, a.FormatArgValueExpr,
                    a.RootName);
                have = true;
            }
            else
            if (a.FormatArgKind == "var")
            {
                have = store.Vars.TryGetValue(
                    a.FormatArgIndex, out v);
                if (!have) v = 0f;
                have = true;
            }
            else if (a.FormatArgKind == "ctr")
            {
                int n;
                store.ScriptFires.TryGetValue(
                    a.FormatArgIndex, out n);
                v = n;
                have = true;
            }
            else if (a.FormatArgKind == "const" &&
                     a.HasFormatArgValue)
            {
                v = a.FormatArgValue;
                have = true;
            }
            else
            {
                v = 0f;
            }
            if (!have)
                return text;
            string num = ((int)Math.Round(v)).ToString(
                System.Globalization.CultureInfo
                    .InvariantCulture);
            string flt = v.ToString("0.0",
                System.Globalization.CultureInfo
                    .InvariantCulture);
            // %.0f is the Dallas clock form ("%.0f seconds on
            // the clock!", L6 Builders) -- replace it before %f.
            return text.Replace("%.0f", num)
                .Replace("%d", num).Replace("%i", num)
                .Replace("%f", flt).Replace("%s", num);
        }

        // Guard conditions alone (Dec 15 2026 universal
        // animation): face-swap stages carry Dallas guards
        // evaluated against the same store (records var5/6>7).
        public static bool ConditionsPass(Store store,
            List<D3Sidecar.GuardConditionRecord> conditions)
        {
            if (conditions == null || conditions.Count == 0)
                return true;
            var probe = new D3Sidecar.ScriptStateActionRecord
            {
                GuardSupported = true,
                GuardConditions = conditions,
                RootScript = -1,
                Script = -1,
            };
            return GuardPasses(store, probe);
        }

        internal static bool IsDoorOp(
            D3Sidecar.ScriptStateActionRecord a)
        {
            return a != null && (a.Op == "door_lock" ||
                a.Op == "door_activate");
        }

        // Bump-vs-shoot guard truth (Dec 22 2026): Dallas
        // qObjIsPlayerOrPlayerWeapon allows bump or shoot;
        // qObjIsPlayerWeapon is shoot-only. The converter
        // collapsed both to event_is_player, so the guard
        // source text is the distinguishing evidence. Pure,
        // offline-verifier driven.
        public static bool GuardAllowsBump(string guardText)
        {
            return guardText != null &&
                guardText.Contains(
                    "qObjIsPlayerOrPlayerWeapon");
        }

        public static bool EventPlayerPasses(bool isWeapon,
            bool isBump, string guardText)
        {
            if (isWeapon)
                return true;
            return isBump && GuardAllowsBump(guardText);
        }

        // Guard pre-check before firing a polled root (Dec 21
        // 2026): true when at least one consumer-active action
        // of the root has a passing guard, counters RAW (the
        // root has not fired yet, so ScriptActionCtr reads its
        // completed-execution value). A failed pre-check must
        // never consume the root.
        public static bool RootGuardPasses(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            int rootScript)
        {
            bool any = false;
            store.RawCounters = true;
            try
            {
                foreach (D3Sidecar.ScriptStateActionRecord a in
                         actions)
                {
                    // Only the root script's OWN actions gate
                    // the firing: timer-chain handler actions
                    // flattened under this root (L3 script 5
                    // under interval root 95) carry handler
                    // guards that pass trivially and must not
                    // trigger the root.
                    if (a.RootScript != rootScript ||
                        a.Script != rootScript ||
                        a.Route == "timer" ||
                        (!a.ConsumerActive && !IsDoorOp(a)))
                        continue;
                    any = true;
                    if (GuardPasses(store, a))
                        return true;
                }
            }
            finally
            {
                store.RawCounters = false;
            }
            return !any;
        }

        public static bool IsTrivialGuard(string guardText)
        {
            if (string.IsNullOrEmpty(guardText))
                return true;
            string g = guardText.Trim();
            return g == "1" || g == "(1)" || g == "true";
        }

        // EVT_USE auto-use pre-check (Dec 23 2026 L3
        // cartridge soft-lock, Jason flight): Dallas
        // place/use scripts are if/else -- a guarded
        // place branch (near holder / in room / flag
        // clear) plus an UNCONDITIONAL else branch that
        // re-adds the item to inventory (keep it). The
        // any-action RootGuardPasses always passed on
        // the else branch, so the auto-use poll fired
        // and consumed the root the moment the item was
        // acquired, far from the holder: place actions
        // guard-skipped, flag never set, root never
        // re-fired at the holder, upload switch guard
        // held forever. Census: same mixed shape in
        // L3/L4/L6/L9/L14 EVT_USE roots. Rule: when a
        // use root has guarded actions, one GUARDED
        // action must pass; unconditional else actions
        // never trigger the firing. All-unconditional
        // use roots (keep-item scripts) still fire.
        // Held-placement derivation (Dec 27 2026 L6
        // icon flight + census addendum). Held object =
        // same Dallas name targeted by inv_add AND
        // clipboard_move anywhere in the level (7
        // objects census-wide). Place group = EVT_USE
        // guard group carrying a marker op
        // (goal_complete / flag_set / var_set /
        // clipboard_store / clipboard_move / door_lock)
        // and NO inv_add -- the keep-item else branch
        // always re-adds inventory, the place branch
        // never does. This replaces guard-text
        // heuristics: the L6 keep branch guard text is
        // "1" with negated event_in_room conditions, so
        // its clipboard ops read as guarded markers and
        // consumed roots 4/5 at pickup (slot5 soft-lock).
        public static void InitHeldPlacement(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions)
        {
            if (store == null || actions == null ||
                store.HeldNames.Count > 0)
                return;
            var invNames = new HashSet<string>();
            var moveNames = new HashSet<string>();
            foreach (D3Sidecar.ScriptStateActionRecord a
                     in actions)
            {
                if (a.TargetName == null)
                    continue;
                if (a.Op == "inv_add" ||
                    a.Op == "inv_add_named")
                    invNames.Add(a.TargetName);
                else if (a.Op == "clipboard_move")
                    moveNames.Add(a.TargetName);
            }
            foreach (string n in invNames)
                if (moveNames.Contains(n))
                    store.HeldNames.Add(n);
            var groupHasInv = new HashSet<string>();
            var groupHasMarker = new HashSet<string>();
            foreach (D3Sidecar.ScriptStateActionRecord a
                     in actions)
            {
                if (a.RootEvent != "EVT_USE" ||
                    a.Script != a.RootScript ||
                    a.Route == "timer")
                    continue;
                string gk = a.RootScript + "|" +
                    (a.GuardGroup ?? "");
                if (a.Op == "inv_add" ||
                    a.Op == "inv_add_named")
                    groupHasInv.Add(gk);
                else if (IsPlaceMarkerOp(a.Op))
                    groupHasMarker.Add(gk);
            }
            foreach (string gk in groupHasMarker)
                if (!groupHasInv.Contains(gk))
                    store.PlaceGroups.Add(gk);
        }

        private static bool IsPlaceMarkerOp(string op)
        {
            return op == "goal_complete" ||
                   op == "flag_set" || op == "var_set" ||
                   op == "clipboard_store" ||
                   op == "clipboard_move" ||
                   op == "door_lock";
        }

        private static bool IsPlaceGroupAction(Store store,
            D3Sidecar.ScriptStateActionRecord a)
        {
            return store.PlaceGroups.Contains(
                a.RootScript + "|" + (a.GuardGroup ?? ""));
        }

        public static bool RootGuardPassesUse(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            int rootScript)
        {
            bool anyGuarded = false;
            // Marker-branch rule (Dec 23 2026 L4): with
            // else-branch negation carried, the keep-item
            // else guard (distance >= holder radius)
            // passes far from the holder -- firing on it
            // would consume the root exactly like the
            // pre-negation bug. Dallas EVT_USE is a
            // deliberate player action; the auto-use poll
            // approximation must fire only when the
            // place/use branch itself passes. That branch
            // is identified by its marker ops
            // (goal_complete / flag_set / clipboard):
            // when a use root has guarded marker actions,
            // one marker guard must pass.
            bool anyMarker = false;
            // Dec 27 2026: place markers are marker ops
            // in a PLACE group only (no inv_add in the
            // group). Keep-branch clipboard ops -- guard
            // text "1", negated event_in_room conditions
            // (L6 roots 4/5/19) -- are not markers; they
            // passed at pickup and consumed the root.
            // Roots with no place group (L9 Transmitter
            // inv_add-only) keep the old guarded-marker
            // rule as fallback.
            InitHeldPlacement(store, actions);
            bool hasPlaceGroup = false;
            foreach (string gk in store.PlaceGroups)
                if (gk.StartsWith(rootScript + "|"))
                    hasPlaceGroup = true;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
            {
                if (a.RootScript != rootScript ||
                    a.Script != rootScript ||
                    a.Route == "timer")
                    continue;
                if (hasPlaceGroup)
                {
                    if (IsPlaceMarkerOp(a.Op) &&
                        IsPlaceGroupAction(store, a))
                        anyMarker = true;
                }
                else if ((a.Op == "goal_complete" ||
                     a.Op == "flag_set" ||
                     a.Op == "clipboard_store" ||
                     a.Op == "clipboard_move") &&
                    ((a.GuardConditions != null &&
                      a.GuardConditions.Count > 0) ||
                     !IsTrivialGuard(a.GuardText)))
                    anyMarker = true;
            }
            // A marker branch that is inactive/unevaluable
            // still holds the root: never fall through to
            // the else branch.
            if (anyMarker)
                anyGuarded = true;
            store.RawCounters = true;
            try
            {
                foreach (D3Sidecar.ScriptStateActionRecord a in
                         actions)
                {
                    if (a.RootScript != rootScript ||
                        a.Script != rootScript ||
                        a.Route == "timer" ||
                        (!a.ConsumerActive && !IsDoorOp(a)))
                        continue;
                    if (anyMarker &&
                        !IsPlaceMarkerOp(a.Op))
                        continue;
                    if (anyMarker && hasPlaceGroup &&
                        !IsPlaceGroupAction(store, a))
                        continue;
                    bool hasConds = a.GuardConditions != null &&
                        a.GuardConditions.Count > 0;
                    // Defense in depth (Dec 23 2026 L4): a
                    // non-trivial guard the converter could
                    // not evaluate (empty conditions, e.g.
                    // distance to a marker object it had not
                    // resolved) is still a GUARDED branch.
                    // Treating it as unconditional let the
                    // keep-item else consume the L4 upload
                    // root at acquire, exactly the L3
                    // soft-lock shape one layer down.
                    bool unsupportedGuarded = !hasConds &&
                        !IsTrivialGuard(a.GuardText);
                    if (!hasConds && !unsupportedGuarded)
                        continue;
                    anyGuarded = true;
                    if (hasConds && GuardPasses(store, a))
                        return true;
                }
            }
            finally
            {
                store.RawCounters = false;
            }
            return !anyGuarded;
        }

        // Heal-on-load decision (Dec 23 2026): a use
        // root already consumed (fired) while its item
        // is still in Dallas inventory and a guarded
        // place marker never landed -- flag_set still
        // false, or goal_complete never recorded by
        // script Apply (proximity completion in
        // LevelGoals does not record here) -- is the
        // soft-locked state Jason saved in. Un-firing
        // it lets the auto-use poll place for real at
        // the holder. A legitimately placed item has
        // its markers set, so this never re-arms it.
        public static bool UseRootHealNeeded(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            int rootScript)
        {
            string rootName = null;
            bool markerMissing = false;
            InitHeldPlacement(store, actions);
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
            {
                if (a.RootScript != rootScript ||
                    a.Script != rootScript ||
                    a.RootEvent != "EVT_USE" ||
                    a.Route == "timer")
                    continue;
                if (rootName == null)
                    rootName = a.RootName;
                // Markers count even when the sidecar
                // classified them inactive (Dec 23 2026
                // L4: goal_complete guard unevaluable in
                // the live sidecar, so the consumed root
                // could never heal). A marker is guarded
                // by conditions OR non-trivial guard text.
                bool guarded = (a.GuardConditions != null &&
                    a.GuardConditions.Count > 0) ||
                    !IsTrivialGuard(a.GuardText);
                if (!guarded)
                    continue;
                if (a.Op == "flag_set" && a.Value != 0f)
                {
                    bool v;
                    if (!store.Flags.TryGetValue(a.Index,
                            out v) || !v)
                        markerMissing = true;
                }
                else if (a.Op == "goal_complete" &&
                         a.Value != 0f && a.GoalName != null &&
                         !store.GoalsCompleted.Contains(
                             a.GoalName))
                    markerMissing = true;
            }
            if (rootName == null ||
                !store.Inventory.Contains(rootName))
                return false;
            if (markerMissing)
                return true;
            // Dec 27 2026 widen: L6 place markers are
            // var_set 0 + timer (no flag/goal), so the
            // flag/goal heal never un-fired roots 4/5
            // and slot5 stayed soft-locked with both
            // icons held. Held + not placed + a place
            // group exists = the place branch never
            // landed; re-arm. A placed icon left Dallas
            // inventory on placement, so it never
            // reaches here; legacy placed-but-in-
            // inventory re-places idempotently.
            if (store.HeldNames.Contains(rootName) &&
                !store.PlacedObjects.ContainsKey(rootName))
                foreach (string gk in store.PlaceGroups)
                    if (gk.StartsWith(rootScript + "|"))
                        return true;
            return false;
        }

        // Dec 27 2026 L6 flight2 icon serialization.
        // Witness room bounds per held object, data-
        // derived: EVT_INTERVAL object_in_room ==1
        // conditions (L6 script 9 Collectors/Builders
        // pedestals, script 14 Priest pedestal). No
        // witness (L3/L4/L14) = no preference/heal.
        public static Dictionary<string, float[]>
            WitnessBounds(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions)
        {
            var outDict = new Dictionary<string, float[]>();
            if (store == null || actions == null)
                return outDict;
            InitHeldPlacement(store, actions);
            foreach (D3Sidecar.ScriptStateActionRecord a
                     in actions)
            {
                if (a.RootEvent != "EVT_INTERVAL" ||
                    a.GuardConditions == null)
                    continue;
                foreach (D3Sidecar.GuardConditionRecord c
                         in a.GuardConditions)
                    if (c.Kind == "object_in_room" &&
                        c.Name != null &&
                        store.HeldNames.Contains(c.Name) &&
                        c.Op == "==" && c.Value == 1f &&
                        c.Bounds != null &&
                        c.Bounds.Length == 6 &&
                        !outDict.ContainsKey(c.Name))
                        outDict[c.Name] = c.Bounds;
            }
            return outDict;
        }

        private static bool BoundsEqual(float[] a,
            float[] b)
        {
            if (a == null || b == null ||
                a.Length != 6 || b.Length != 6)
                return false;
            for (int i = 0; i < 6; i++)
                if (Math.Abs(a[i] - b[i]) > 0.01f)
                    return false;
            return true;
        }

        private static bool PosInBounds(float[] pos,
            float[] b)
        {
            return pos != null && pos.Length == 3 &&
                b != null && b.Length == 6 &&
                pos[0] >= b[0] && pos[1] >= b[1] &&
                pos[2] >= b[2] && pos[0] <= b[3] &&
                pos[1] <= b[4] && pos[2] <= b[5];
        }

        // True when this use root's passing place group
        // is the witness-room destination for its held
        // object (CollectorsKey in CollectorsPedestal),
        // not a swapped destination (BuildersKey also
        // passes in CollectorsPedestal by D3 design).
        public static bool UseRootWitnessMatch(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            int rootScript)
        {
            string rootName = null;
            foreach (D3Sidecar.ScriptStateActionRecord a
                     in actions)
                if (a.RootScript == rootScript &&
                    a.RootName != null)
                { rootName = a.RootName; break; }
            if (rootName == null)
                return false;
            float[] witness;
            if (!WitnessBounds(store, actions)
                    .TryGetValue(rootName, out witness))
                return false;
            if (!PosInBounds(store.PlayerPos, witness))
                return false;
            store.RawCounters = true;
            try
            {
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in actions)
                {
                    if (a.RootScript != rootScript ||
                        a.Script != rootScript ||
                        !IsPlaceGroupAction(store, a) ||
                        a.GuardConditions == null)
                        continue;
                    bool roomMatch = false;
                    foreach (D3Sidecar.GuardConditionRecord c
                             in a.GuardConditions)
                        if (c.Kind == "event_in_room" &&
                            BoundsEqual(c.Bounds, witness))
                            roomMatch = true;
                    if (roomMatch && GuardPasses(store, a))
                        return true;
                }
            }
            finally { store.RawCounters = false; }
            return false;
        }

        // One use root per poll: witness-destination
        // candidate wins; else lowest root (deterministic,
        // never HashSet order). Losers are latched by
        // the caller until their guard goes false, so
        // the second held icon cannot place in the same
        // room on the next poll while the player stands
        // there; guard re-evaluation is serialized
        // across polls after the winner's placement
        // has applied.
        public static int ChooseUseRoot(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            List<int> candidates)
        {
            if (candidates == null || candidates.Count == 0)
                return -1;
            var sorted = new List<int>(candidates);
            sorted.Sort();
            foreach (int root in sorted)
                if (UseRootWitnessMatch(store, actions, root))
                    return root;
            return sorted[0];
        }

        // Save heal: co-located placed held objects
        // (both icons at one clipboard destination)
        // where a placed pos is outside its witness
        // room = the same-tick double-place soft-lock.
        // Un-place only the mismatched (Builders back
        // held, Collectors stays). A lone swapped
        // placement is D3-authored and never healed.
        public static List<string> PlacedHealNames(
            Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions)
        {
            var heal = new List<string>();
            if (store == null || actions == null)
                return heal;
            Dictionary<string, float[]> witness =
                WitnessBounds(store, actions);
            var names = new List<string>(
                store.PlacedObjects.Keys);
            foreach (string name in names)
            {
                float[] bounds;
                if (!witness.TryGetValue(name, out bounds))
                    continue;
                float[] pos = store.PlacedObjects[name];
                if (PosInBounds(pos, bounds))
                    continue;
                foreach (string other in names)
                {
                    if (other == name) continue;
                    float[] opos =
                        store.PlacedObjects[other];
                    if (pos == null || opos == null ||
                        pos.Length != 3 || opos.Length != 3)
                        continue;
                    float dx = pos[0] - opos[0];
                    float dy = pos[1] - opos[1];
                    float dz = pos[2] - opos[2];
                    if (dx * dx + dy * dy + dz * dz
                            <= 4.0f)
                    { heal.Add(name); break; }
                }
            }
            return heal;
        }

        // Eaten goal ops (Dec 24 L2 perimeter): roots
        // fired under the old guard pre-eval, var reached
        // threshold, goal_complete/enable skipped and
        // never recorded. Pure finder: fired root +
        // guard reads var/flag unconditionally mutated
        // earlier same root + guard passes now + goal
        // not recorded. Idempotent via recorded check.
        public static List<
            D3Sidecar.ScriptStateActionRecord> EatenGoalOps(
            Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            HashSet<int> firedRoots)
        {
            var eaten = new List<
                D3Sidecar.ScriptStateActionRecord>();
            if (store == null || actions == null ||
                firedRoots == null)
                return eaten;
            var byRoot = new Dictionary<int, List<
                D3Sidecar.ScriptStateActionRecord>>();
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
            {
                if (!firedRoots.Contains(a.RootScript))
                    continue;
                List<D3Sidecar.ScriptStateActionRecord> list;
                if (!byRoot.TryGetValue(a.RootScript,
                        out list))
                {
                    list = new List<D3Sidecar
                        .ScriptStateActionRecord>();
                    byRoot[a.RootScript] = list;
                }
                list.Add(a);
            }
            foreach (KeyValuePair<int, List<D3Sidecar
                         .ScriptStateActionRecord>> kv in
                     byRoot)
            {
                // actions list order is Dallas seq order
                // (stable; Pending.Seq is schedule-time).
                var mutated = new HashSet<string>();
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in kv.Value)
                {
                    if (IsUnconditionalMutator(a))
                    {
                        mutated.Add(MutatorKey(a));
                        continue;
                    }
                    if ((a.Op != "goal_complete" &&
                         a.Op != "goal_enable") ||
                        a.Value == 0f || a.GoalName == null)
                        continue;
                    bool readsMutated = false;
                    if (a.GuardConditions != null)
                        foreach (D3Sidecar
                                     .GuardConditionRecord c
                                 in a.GuardConditions)
                            if (mutated.Contains(
                                    c.Kind + ":" + c.Index))
                                readsMutated = true;
                    if (!readsMutated)
                        continue;
                    if (a.Op == "goal_complete" &&
                        store.GoalsCompleted.Contains(
                            a.GoalName))
                        continue;
                    if (a.Op == "goal_enable" &&
                        store.GoalsEnabled.Contains(
                            a.GoalName))
                        continue;
                    if (GuardPasses(store, a))
                        eaten.Add(a);
                }
            }
            return eaten;
        }

        // EVT_CREATED roots (Dec 23 2026 L4 upload): Dallas
        // fires a created-object script when the object is
        // created -- placed objects at level load. INIT
        // scripts ghost spark-emitter globes (L4 root 30),
        // save child handles (L3 collectors), set vars /
        // ai_power / invulnerable (L7/L9/L12/L13 census).
        // No poll path observed them, so none ever fired.
        // Pure root selection; StartLevel fires these at
        // fresh level start (never on v2 save restore,
        // where the store already carries their state).
        public static List<int> CreatedRoots(
            List<D3Sidecar.ScriptStateActionRecord> actions)
        {
            var roots = new List<int>();
            if (actions == null)
                return roots;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
                if (a.RootEvent == "EVT_CREATED" &&
                    (a.ConsumerActive || IsDoorOp(a)) &&
                    !roots.Contains(a.RootScript))
                    roots.Add(a.RootScript);
            return roots;
        }

        // Goal op deferral (Dec 23 2026 L4 goal 5): a Dallas
        // script that itself completes/enables a goal owns
        // that transition -- its guard (ScriptActionCtr
        // chain) decides. LevelGoals proximity observation
        // of the same trigger must not pre-empt it: goal 5
        // enabled on crossing ExitUpload before the upload
        // movie ended because the enable-event route had
        // no guard/deferral check (completion already did).
        public static bool GoalOpDeferred(
            List<D3Sidecar.ScriptStateActionRecord> actions,
            int script, string goalTitle, string op)
        {
            if (actions == null || goalTitle == null)
                return false;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
                if (a.Script == script && a.Op == op &&
                    a.GoalName != null &&
                    string.Equals(a.GoalName, goalTitle,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        // Mission-flag grant fallback (Dec 23 2026 L4 dead
        // centre): when no Dallas inv_add target matches a
        // granted mission item, the EVT_USE root whose root
        // object name matches the spec is the inventory
        // truth -- feeding that name arms the use poll
        // instead of leaving a dead flag-only state the
        // player can never use. Pure; null when no match.
        public static string MissionUseRootName(
            List<D3Sidecar.ScriptStateActionRecord> actions,
            string specId, string[] keys)
        {
            if (actions == null)
                return null;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     actions)
                if (a.RootEvent == "EVT_USE" &&
                    a.RootName != null &&
                    CartridgeThiefCore.MissionNameMatches(
                        specId, keys, a.RootName))
                    return a.RootName;
            return null;
        }

        // Switch-hit root selection (Dec 22 2026, L3 RadioDoor
        // flight): a Dallas EVT_COLLIDE root on a SWITCH object
        // is observed by the switch carrier hit itself. Stock
        // carrier switches with no converter-wired ON_DESTROY
        // link (RadioDoorSwitch1/2, RadioToggle1-4,
        // DataTransferSwitch in L3; 33 such roots across live
        // L1-L10) produced no ScriptBase.did_activate for
        // ObserveFired to see, so their scripts never fired
        // while the guard swallowed every hit. Selection is
        // by root name when the carrier record names the
        // switch (exact, no cross-fire between co-located
        // switches), else nearest root position within radius.
        public static List<int> SelectSwitchRoots(
            List<D3Sidecar.ScriptStateActionRecord> actions,
            string switchName, Vector3 pos, float radius)
        {
            var roots = new List<int>();
            if (actions == null)
                return roots;
            foreach (D3Sidecar.ScriptStateActionRecord a in actions)
            {
                if (a.Route != "object_activation" ||
                    a.RootEvent != "EVT_COLLIDE" ||
                    a.RootType != "SWITCH" ||
                    (!a.ConsumerActive && !IsDoorOp(a)) ||
                    roots.Contains(a.RootScript))
                    continue;
                bool nameMatch = !string.IsNullOrEmpty(switchName) &&
                    !string.IsNullOrEmpty(a.RootName) &&
                    string.Equals(a.RootName, switchName,
                        StringComparison.Ordinal);
                if (!string.IsNullOrEmpty(switchName) &&
                    !string.IsNullOrEmpty(a.RootName) && !nameMatch)
                    continue;
                if (!nameMatch && (!a.HasRootPos ||
                    Vector3.Distance(pos, a.RootPos) > radius))
                    continue;
                roots.Add(a.RootScript);
            }
            return roots;
        }

        // A switch root is repeatable when none of its own
        // actions carries a self script-counter one-shot guard
        // (ScriptActionCtr_NNN < 1): Dallas toggles
        // (RadioToggle RadioAll roots) re-fire per hit and
        // toggle their var, while RadioDoorLock/DataTransfer
        // roots are one-shot by their ctr guard. Timer-chain
        // handler actions flattened under the root do not
        // decide this (same rule as RootGuardPasses).
        public static bool IsRepeatableSwitchRoot(
            List<D3Sidecar.ScriptStateActionRecord> actions,
            int rootScript)
        {
            bool any = false;
            if (actions == null)
                return false;
            foreach (D3Sidecar.ScriptStateActionRecord a in actions)
            {
                if (a.RootScript != rootScript ||
                    a.Script != rootScript || a.Route == "timer")
                    continue;
                any = true;
                if (a.GuardConditions == null)
                    continue;
                foreach (D3Sidecar.GuardConditionRecord c in
                         a.GuardConditions)
                {
                    if (c.Kind == "script_counter" &&
                        c.Index == rootScript &&
                        ((c.Op == "<" && c.Value <= 1f) ||
                         (c.Op == "<=" && c.Value < 1f)))
                        return false;
                }
            }
            return any;
        }

        // ---- Guard entry semantics (Dec 24 2026) ----
        // Unconditional mutator: var_inc/var_dec/var_set/
        // flag_set with a trivial guard. A later guard group
        // reading that var/flag is sequential Dallas
        // (mutate-then-test) and must not entry-pre-evaluate.
        public static bool IsUnconditionalMutator(
            D3Sidecar.ScriptStateActionRecord a)
        {
            if (a.Op != "var_inc" && a.Op != "var_dec" &&
                a.Op != "var_set" && a.Op != "var_add" &&
                a.Op != "var_sub" && a.Op != "flag_set")
                return false;
            return (a.GuardConditions == null ||
                    a.GuardConditions.Count == 0) &&
                   IsTrivialGuard(a.GuardText);
        }
        private static string MutatorKey(
            D3Sidecar.ScriptStateActionRecord a)
        {
            return (a.Op == "flag_set" ? "flag:" : "var:") +
                   a.Index;
        }
        // Guard groups (batch|group keys) deferred because an
        // earlier unconditional mutator writes a var/flag
        // they read. Pure; verifier driven.
        // Dec 27 2026 L6 slab subset rule: a GUARDED
        // mutator also defers a later reader group when
        // every mutator guard condition appears in the
        // reader guard (kind+index+op+value+name) and
        // the reader reads the written var/flag. The
        // clutch var_inc guard ctr<1 is a subset of the
        // fall reader guard ctr<1 && var4==2, so the
        // reader must evaluate after the increment
        // (entry var4=1 cached false, both clutches
        // died, slab never fell). Else/negated readers
        // are not supersets and keep entry semantics
        // (L2 script39, L4 trains, L1 script4 controls).
        // Unconditional mutators are the empty subset.
        private static bool IsMutatorOp(
            D3Sidecar.ScriptStateActionRecord a)
        {
            return a.Op == "var_inc" || a.Op == "var_dec" ||
                   a.Op == "var_set" || a.Op == "var_add" ||
                   a.Op == "var_sub" || a.Op == "flag_set";
        }
        private static bool GuardSubsetOf(
            D3Sidecar.ScriptStateActionRecord mutator,
            D3Sidecar.ScriptStateActionRecord reader)
        {
            if (mutator.GuardConditions == null ||
                mutator.GuardConditions.Count == 0)
                return IsTrivialGuard(mutator.GuardText);
            if (reader.GuardConditions == null)
                return false;
            foreach (D3Sidecar.GuardConditionRecord mc
                     in mutator.GuardConditions)
            {
                bool found = false;
                foreach (D3Sidecar.GuardConditionRecord rc
                         in reader.GuardConditions)
                    if (rc.Kind == mc.Kind &&
                        rc.Index == mc.Index &&
                        rc.Op == mc.Op &&
                        rc.Value == mc.Value &&
                        rc.Name == mc.Name)
                        found = true;
                if (!found)
                    return false;
            }
            return true;
        }
        public static HashSet<string> DeferredGuardGroups(
            List<Pending> pendings)
        {
            var deferred = new HashSet<string>();
            var mutators = new List<
                D3Sidecar.ScriptStateActionRecord>();
            var sorted = new List<Pending>(pendings);
            sorted.Sort((x, y) => x.Seq.CompareTo(y.Seq));
            foreach (Pending p in sorted)
            {
                D3Sidecar.ScriptStateActionRecord a = p.Action;
                if (a.GuardConditions != null)
                    foreach (D3Sidecar.GuardConditionRecord c
                             in a.GuardConditions)
                    {
                        string key = (c.Kind == "flag"
                            ? "flag:" : c.Kind == "var"
                            ? "var:" : null);
                        if (key == null)
                            continue;
                        foreach (D3Sidecar
                                     .ScriptStateActionRecord m
                                 in mutators)
                            if (MutatorKey(m) ==
                                    key + c.Index &&
                                GuardSubsetOf(m, a))
                                deferred.Add(p.Batch + "|" +
                                    (a.GuardGroup ?? ""));
                    }
                if (IsMutatorOp(a))
                    mutators.Add(a);
            }
            return deferred;
        }
        // Entry pre-evaluation for one root firing (immediate
        // ScheduleRoot pendings, or a timer-handler root at
        // due time -- Dec 24 L4 trains: timer else-if chains
        // collapsed because each branch guard evaluated
        // lazily against the previous branch's mutation;
        // entry snapshot gives Dallas block semantics).
        // Pure (verifier): a root firing counts as a
        // Dallas ScriptActionCtr execution only when a
        // guard group actually passed, or when some
        // group is still unevaluated (delayed at_s stage
        // or deferred mutator group: conservative, the
        // old schedule-time count stands for those).
        // Dec 30 boss-revive3: goal-complete dispatch
        // broadcasts every root for every gid, and the
        // old unconditional schedule-time increment
        // poisoned one-shot ctr<1 guards whose matching
        // gid was not first (L6 script85 pickup gid5 /
        // script86 escape2 gid3 guard-skipped forever,
        // while script67 fired on the poisoned ctr085:
        // tug escaped without the Phoenix). Dallas
        // increments the counter inside the if block;
        // a guard-skipped firing never executed.
        internal static bool RootFiringCounts(
            bool anyGroupPassed, bool hasUnevaluated)
        {
            return anyGroupPassed || hasUnevaluated;
        }
        public static void PreEvaluateGuards(Store store,
            List<Pending> pendings)
        {
            PreEvaluateGuards(store, pendings, false);
        }
        public static void PreEvaluateGuards(Store store,
            List<Pending> pendings, bool rawCounters)
        {
            HashSet<string> deferred =
                DeferredGuardGroups(pendings);
            foreach (Pending p in pendings)
            {
                string cacheKey = p.Batch + "|" +
                    (p.Action.GuardGroup ?? "");
                if (deferred.Contains(cacheKey))
                    continue;
                if (!store.GuardCache.ContainsKey(cacheKey))
                {
                    int pt = store.EventObjType;
                    int pp = store.EventParentType;
                    string pi = store.EventIdentity;
                    int pg = store.GoalUid;
                    int pl = store.LevelGoalIndex;
                    string plt = store.LevelGoalTitle;
                    bool praw = store.RawCounters;
                    if (rawCounters)
                        store.RawCounters = true;
                    store.EventObjType = p.EventObjType;
                    store.EventParentType =
                        p.EventParentType;
                    store.EventIdentity = p.EventIdentity;
                    store.GoalUid = p.GoalUid;
                    store.LevelGoalIndex =
                        p.LevelGoalIndex;
                    store.LevelGoalTitle =
                        p.LevelGoalTitle;
                    try
                    {
                        store.GuardCache[cacheKey] =
                            GuardPasses(store, p.Action);
                    }
                    finally
                    {
                        store.RawCounters = praw;
                        store.EventObjType = pt;
                        store.EventParentType = pp;
                        store.EventIdentity = pi;
                        store.GoalUid = pg;
                        store.LevelGoalIndex = pl;
                        store.LevelGoalTitle = plt;
                    }
                }
            }
        }

        // Schedule every consumer_active action of one root
        // script at now + at_s (timer-chain stages included).
        // Returns how many were scheduled. ScriptFires is the
        // Dallas ScriptActionCtr: it counts EXECUTED blocks,
        // not firings. Immediate guard groups pre-evaluate at
        // entry with raw counters (completed executions); the
        // root counter increments once per firing only when
        // a group passed or a group is still unevaluated
        // (RootFiringCounts). Delayed/deferred groups then
        // evaluate at apply with the own-counter -1 reading
        // the pre-fire value, as before. A firing whose
        // groups all guard-skip (broadcast goal-complete to
        // a non-matching gid, interval poll before its
        // condition) leaves the counter untouched, so the
        // one-shot block can still execute when its event
        // actually arrives.
        public static int ScheduleRoot(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            int rootScript, float now, bool catchUp)
        {
            return ScheduleRoot(store, actions, rootScript, now,
                catchUp, false);
        }

        public static int ScheduleRoot(Store store,
            List<D3Sidecar.ScriptStateActionRecord> actions,
            int rootScript, float now, bool catchUp,
            bool allowMatcen)
        {
            int scheduled = 0;
            int batch = store.NextBatch++;
            foreach (D3Sidecar.ScriptStateActionRecord a in actions)
            {
                // Door belt (Dec 20 2026 L2 vat back-door):
                // a door_lock/door_activate must never be
                // silently dropped by classification. Root
                // firing is itself the observation (trigger,
                // switch, timer chain, or a bespoke actor
                // firing externally, e.g. VatChain capsule
                // contamination root 28 unlocking
                // MinimumLevelServic); unsupported Dallas
                // guards on door ops are bypassed in Apply
                // with a loud log, never silently.
                if (a.RootScript != rootScript)
                    continue;
                if (!a.ConsumerActive && !IsDoorOp(a))
                    continue;
                // Timer handlers schedule from their arming
                // call, never from a root firing; matcen roots
                // schedule only from the spawn hook.
                if (a.Route == "timer")
                    continue;
                // Movie-end handlers schedule only when a
                // cinematic finishes (ScheduleMovieEnds),
                // never from a root observation.
                if (a.Route == "movie_end")
                    continue;
                if (a.Route == "matcen_create" && !allowMatcen)
                    continue;
                store.PendingList.Add(new Pending
                {
                    Action = a,
                    Due = catchUp ? now : now + Math.Max(0f, a.AtS),
                    Seq = store.NextSeq++,
                    Batch = batch,
                    EventPos = store.CurrentEventPos,
                    HasEventPos = store.HasCurrentEventPos,
                    EventVehicle =
                        store.CurrentEventVehicle,
                    EventRobot = store.CurrentEventRobot,
                    EventObjType = store.EventObjType,
                    EventParentType =
                        store.EventParentType,
                    EventIdentity = store.EventIdentity,
                    GoalUid = store.GoalUid,
                    LevelGoalIndex =
                        store.LevelGoalIndex,
                    LevelGoalTitle =
                        store.LevelGoalTitle,
                });
                scheduled++;
            }
            // Dallas block guards evaluate at block ENTRY
            // (Dec 17 tower script 39 control), EXCEPT groups
            // reading a var/flag unconditionally mutated
            // earlier in the same root (Dec 24 L2 perimeter:
            // var_inc then var>4 goal ops -- entry pre-eval
            // ate the completion at var=5). Deferred groups
            // evaluate at first apply, after the mutator, via
            // the batch|group cache. Guarded mutators
            // (if/else, script 39 flag8) defer nothing.
            var immediate = new List<Pending>();
            bool hasUnevaluated = false;
            foreach (Pending p in store.PendingList)
                if (p.Batch == batch)
                {
                    if (p.Action.AtS <= 0f)
                        immediate.Add(p);
                    else
                        hasUnevaluated = true;
                }
            PreEvaluateGuards(store, immediate, true);
            bool anyPassed = false;
            foreach (Pending p in immediate)
            {
                bool g;
                if (store.GuardCache.TryGetValue(
                        batch + "|" +
                        (p.Action.GuardGroup ?? ""), out g))
                {
                    if (g) anyPassed = true;
                }
                else
                    hasUnevaluated = true;
            }
            if (scheduled > 0 && RootFiringCounts(
                    anyPassed, hasUnevaluated))
            {
                int fires;
                store.ScriptFires.TryGetValue(
                    rootScript, out fires);
                store.ScriptFires[rootScript] = fires + 1;
            }
            return scheduled;
        }

        // Due pendings in schedule order; removes them.
        public static List<Pending> Tick(Store store, float now)
        {
            var due = new List<Pending>();
            for (int i = store.PendingList.Count - 1; i >= 0; i--)
            {
                if (store.PendingList[i].Due <= now)
                {
                    due.Add(store.PendingList[i]);
                    store.PendingList.RemoveAt(i);
                }
            }
            due.Sort((x, y) => x.Seq.CompareTo(y.Seq));
            return due;
        }

        // Dec 29 2026 L5 exit-timer class: a guard-skipped
        // arming action in a flattened timer chain means D3
        // never set that timer, so downstream stages must not
        // fire at their absolute at_s (L5: failed defend still
        // armed the 30 s exit clock + fade-white end at
        // 780/810 s). Cancels same-chain pendings due later
        // than the skipped arming action; returns count.
        // Timer-route handlers are already exact (scheduled
        // only when an arming call applies).
        internal static string ChainCancelKey(int batch,
            string chainId)
        {
            return batch + "|" + chainId;
        }

        public static int CancelChainDownstream(Store store,
            Pending skipped)
        {
            if (store == null || skipped == null ||
                skipped.Action == null)
                return 0;
            D3Sidecar.ScriptStateActionRecord a = skipped.Action;
            if ((a.Op != "level_timer" &&
                 a.Op != "object_timer") || a.ChainId == null)
                return 0;
            // Dec 30 Wave D duplicate-arming: cancel is
            // scoped to this arming batch -- a guard-skip
            // on one arming must not cancel a second
            // arming of the same chain (same timer id
            // re-armed, L5 defend re-entry class).
            string cancelKey = ChainCancelKey(
                skipped.Batch, a.ChainId);
            float prev;
            if (!store.ChainCancelAfter.TryGetValue(
                    cancelKey, out prev) || skipped.Due < prev)
                store.ChainCancelAfter[cancelKey] = skipped.Due;
            return store.PendingList.RemoveAll(q =>
                q.Action != null &&
                q.Batch == skipped.Batch &&
                q.Action.ChainId == a.ChainId &&
                q.Due > skipped.Due + 0.001f);
        }

        // Execute one action in the store. Returns an effect
        // description, or null when the guard blocks it.
        public static string Apply(Store store, Pending pending,
            float now)
        {
            D3Sidecar.ScriptStateActionRecord a = pending.Action;
            float cancelAfter;
            if (a.ChainId != null &&
                store.ChainCancelAfter.TryGetValue(
                    ChainCancelKey(pending.Batch,
                        a.ChainId),
                    out cancelAfter) &&
                pending.Due > cancelAfter + 0.001f)
            {
                store.SkippedGuard++;
                return null;
            }
            string cacheKey = pending.Batch + "|" +
                (a.GuardGroup ?? "");
            bool guardResult;
            if (!store.GuardCache.TryGetValue(cacheKey,
                    out guardResult))
            {
                // Delayed guard reads the firing event
                // context captured at schedule time.
                int pt = store.EventObjType;
                int pp = store.EventParentType;
                string pi = store.EventIdentity;
                int pg = store.GoalUid;
                int pl = store.LevelGoalIndex;
                string plt = store.LevelGoalTitle;
                store.EventObjType = pending.EventObjType;
                store.EventParentType =
                    pending.EventParentType;
                store.EventIdentity = pending.EventIdentity;
                store.GoalUid = pending.GoalUid;
                store.LevelGoalIndex =
                    pending.LevelGoalIndex;
                store.LevelGoalTitle =
                    pending.LevelGoalTitle;
                bool praw = store.RawCounters;
                if (pending.PlayerMovieEnd)
                    store.RawCounters = true;
                try
                {
                    guardResult = GuardPasses(store, a);
                }
                finally
                {
                    store.RawCounters = praw;
                    store.EventObjType = pt;
                    store.EventParentType = pp;
                    store.EventIdentity = pi;
                    store.GoalUid = pg;
                    store.LevelGoalIndex = pl;
                    store.LevelGoalTitle = plt;
                }
                store.GuardCache[cacheKey] = guardResult;
            }
            if (!guardResult)
            {
                store.SkippedGuard++;
                return null;
            }
            store.Applied++;
            // Dec 29 2026 L5 exit-timer class: a flattened
            // timer-handler script (script != root, at_s stage
            // of a chain rooted elsewhere) never incremented
            // ScriptFires[script], so every ScriptActionCtr
            // guard referencing it read 0 forever (801 guard
            // refs across L5/L6/L8/L10/L12/L14 sidecars; L5
            // fail check ctr_069>0 never true after
            // ReactorsLive, exit-clock ctr_039<1 always true).
            // Dallas increments the counter when the block
            // executes: count once per batch|guard_group on
            // first applied action (guard-skipped blocks do
            // not count, matching the in-if increment).
            // Root scripts count in ScheduleRoot only when
            // a guard group passed (or is unevaluated);
            // timer / movie-end keep their own counting.
            if (a.Script != a.RootScript &&
                store.CountedBlocks.Add(cacheKey))
            {
                int cf;
                store.ScriptFires.TryGetValue(a.Script, out cf);
                store.ScriptFires[a.Script] = cf + 1;
            }
            string key = TargetKey(a);
            if (a.TargetKind == "event_object" &&
                pending.EventIdentity != null)
                key = pending.EventIdentity;
            else if (a.TargetKind == "event_object" &&
                pending.HasEventPos)
                key = "event@" + PosKey(pending.EventPos);
            // Dec 27 2026 value_expr: expression-valued Dallas
            // arg evaluated now (var/shields/shake), never 0.
            float effValue = EffectiveValue(store, a, key);
            switch (a.Op)
            {
                case "var_set":
                    store.Vars[a.Index] = effValue;
                    return "var[" + a.Index + "]=" + effValue;
                case "var_inc":
                {
                    float v;
                    store.Vars.TryGetValue(a.Index, out v);
                    store.Vars[a.Index] = v + 1f;
                    return "var[" + a.Index + "]=" + (v + 1f);
                }
                case "var_dec":
                {
                    float v;
                    store.Vars.TryGetValue(a.Index, out v);
                    store.Vars[a.Index] = v - 1f;
                    return "var[" + a.Index + "]=" + (v - 1f);
                }
                case "var_add":
                case "var_sub":
                {
                    // DallasFuncs aUserVarAdd/Sub(value,
                    // varnum): L9 Covert escort var2.
                    float v;
                    store.Vars.TryGetValue(a.Index, out v);
                    float nv = a.Op == "var_add"
                        ? v + a.Value : v - a.Value;
                    store.Vars[a.Index] = nv;
                    return "var[" + a.Index + "]=" + nv;
                }
                case "flag_set":
                    store.Flags[a.Index] = effValue != 0f;
                    return "flag[" + a.Index + "]=" +
                        (effValue != 0f);
                case "mission_flag_set":
                    store.MissionFlags[a.Index] = effValue != 0f;
                    return "mission_flag[" + a.Index + "]=" +
                        (effValue != 0f);
                case "mission_level_flag_set":
                    store.MissionLevelFlags[a.Index] = effValue != 0f;
                    return "mission_level_flag[" + a.Index + "]=" +
                        (effValue != 0f);
                case "mission_secret_flag_set":
                    store.MissionSecretFlag = effValue != 0f;
                    return "mission_secret_flag=" +
                        store.MissionSecretFlag;
                case "level_timer":
                case "object_timer":
                {
                    float delay = a.DelayExpr != null
                        ? EvalExpr(store, a.DelayExpr, key)
                        : a.DelayS;
                    if (delay < 0f) delay = 0f;
                    store.ArmedTimers[a.TimerId] = now + delay;
                    return "timer " + a.TimerId + " armed +" +
                        delay + "s";
                }
                case "cancel_timer":
                    store.ArmedTimers.Remove(a.TimerId);
                    if (store.ShownTimerId == a.TimerId)
                        store.ShownTimerId = -1;
                    store.PendingList.RemoveAll(p =>
                        p.Action.Route == "timer" &&
                        p.Action.HandlerTimerId == a.TimerId);
                    return "timer " + a.TimerId + " cancelled";
                case "timer_show":
                    store.ShownTimerId = a.TimerId;
                    return "timer " + a.TimerId + " shown";
                case "reactor_display_init":
                    store.ReactorDisplayInit = true;
                    store.ReactorDisplayLabel =
                        a.MessageText ?? "Reactors:";
                    return "reactor display init " +
                        store.ReactorDisplayLabel;
                case "reactor_display_update":
                    return "reactor display update";
                case "game_message":
                {
                    string gm = a.GameMessageText ?? "";
                    string hm = a.MessageText ?? "";
                    if (gm.Length > 0)
                        store.GameMessages.Add(gm);
                    if (hm.Length > 0)
                        store.HudMessages.Add(hm);
                    return "game_message \"" + gm +
                        "\" hud \"" + hm + "\"";
                }
                case "play_anim":
                    if (a.HasTargetPos)
                        store.AnimFrames[PosKey(a.TargetPos)] =
                            a.Value;
                    return "anim frame " + key + " -> " + a.Value;
                case "door_lock":
                    store.DoorLocked[key] = a.Value != 0f;
                    return "door " + key + " locked=" +
                        (a.Value != 0f);
                case "door_activate":
                    return "door " + key + " activate";
                case "portal_break_glass":
                    return "portal glass break room " + a.RoomNum +
                        " portal " + a.Portal;
                case "portal_render_set":
                    return "portal render " +
                        (a.Value != 0f ? "UP" : "DOWN") +
                        " room " + a.RoomNum + " portal " +
                        a.Portal;
                case "portal_render_toggle":
                    return "portal render toggle room " +
                        a.RoomNum + " portal " + a.Portal;
                case "room_fuelcen":
                    store.ObjectStates[
                        "fuelcen:" + (a.RoomName ?? "?")] =
                        a.Value != 0f ? "on" : "off";
                    store.ObjectStates[
                        "fuelcen#" + a.RoomNum] =
                        a.Value != 0f ? "on" : "off";
                    return "room fuelcen " + a.RoomName +
                        " -> " + (a.Value != 0f ? "ON" : "OFF");
                case "obj_on_fire":
                    store.ObjectStates[key] =
                        "on_fire:" + a.Value;
                    return "object on fire " + key +
                        " dur=" + a.Value;
                case "monitor_texture":
                    store.ObjectStates["monitor_texture"] =
                        a.TextureName ?? ("" + a.Index);
                    return "monitor texture " +
                        (a.TextureName ?? ("" + a.Index)) +
                        " faces=" + (a.MonitorFaces != null
                            ? a.MonitorFaces.Length : 0);
                case "door_set_pos":
                    return "door " + key + " set_pos " + a.Value +
                        " (recorded)";
                case "door_stop":
                    return "door " + key + " stop (recorded)";
                case "inv_add":
                case "inv_add_named":
                    if (!store.Inventory.Contains(key))
                        store.Inventory.Add(key);
                    // Held-placement (Dec 27 2026):
                    // ghost+inv_add = held again.
                    if (store.HeldNames.Contains(key))
                        store.PlacedObjects.Remove(key);
                    return "inventory += " + key;
                case "inv_remove":
                    store.Inventory.Remove(key);
                    return "inventory -= " + key;
                case "give_key":
                    if (!store.Inventory.Contains(key))
                        store.Inventory.Add(key);
                    return "key " + key + " given";
                case "give_invisible_key":
                {
                    string k = "invisible_key:" + (int)a.Value;
                    if (!store.Inventory.Contains(k))
                        store.Inventory.Add(k);
                    return k + " given";
                }
                case "clipboard_store":
                    store.SavedHandles[-1] = key;
                    if (a.HasTargetPos)
                        store.ClipboardPos = new float[] {
                            a.TargetPos.x, a.TargetPos.y,
                            a.TargetPos.z };
                    return "clipboard = " + key;
                case "fade_move_player":
                    // Dec 29 L6 Builders trap: D3 ejects a
                    // player still inside the hoop sequence
                    // to the clipboard respawn on timer
                    // expire. Physical step below.
                    return "fade_move_player -> clipboard " +
                        (store.ClipboardPos != null &&
                         store.ClipboardPos.Length == 3
                            ? store.ClipboardPos[0] + "," +
                              store.ClipboardPos[1] + "," +
                              store.ClipboardPos[2]
                            : "empty");
                case "matcen_group_enable":
                    if (a.MatcenNames != null)
                        foreach (string mn in a.MatcenNames)
                        {
                            store.MatcenEnabled[mn] =
                                a.Value != 0f;
                            store.MatcenStates[mn] =
                                a.Value != 0f;
                        }
                    return "matcen_group_enable " + a.Fn +
                        "=" + (a.Value != 0f) + " names=[" +
                        (a.MatcenNames != null
                            ? string.Join(",", a.MatcenNames)
                            : "") + "]";
                case "matcen_enable":
                case "matcen_state":
                    // Integrated Dec 24: L4 vehicle spawners
                    // and L5 robot matcens share these ops;
                    // write both stores so serialize/restore
                    // and each consumer see the toggle.
                    if (a.MatcenName != null)
                    {
                        store.MatcenEnabled[a.MatcenName] =
                            a.Value != 0f;
                        store.MatcenStates[a.MatcenName] =
                            a.Value != 0f;
                    }
                    return a.Op + " " + a.MatcenName + "=" +
                        (a.Value != 0f);
                case "save_handle":
                    store.SavedHandles[a.Index] = key;
                    return "saved_handle[" + a.Index + "]=" + key;
                case "ai_power":
                case "ai_team":
                case "ai_max_speed":
                case "ai_fov":
                case "ai_flags":
                case "ai_follow_path":
                case "ai_follow_path_simple":
                case "ai_goto_room":
                case "ai_goto_object":
                case "ai_pick_up_object":
                case "ai_land_on_object":
                case "ai_circle_distance":
                case "ai_clear_goal":
                {
                    string goal = a.Op + " " + key +
                        (a.PathName != null
                            ? " path=" + a.PathName : "") +
                        (a.RoomName != null
                            ? " room=" + a.RoomName : "");
                    store.AiGoals.Add(goal);
                    return "ai_goal " + goal;
                }
                case "gravity_enable":
                    store.ObjectStates[key] =
                        "gravity:" + (a.Value != 0f);
                    return "gravity " + key + "=" +
                        (a.Value != 0f);
                case "set_movement_type":
                    store.ObjectStates[key] =
                        "movement_type:" + a.Value;
                    return "movement_type " + key + "=" +
                        a.Value;
                case "priest_init":
                case "priest_enter":
                case "priest_exit":
                case "priest_room_change":
                    return "custom_puzzle " + a.Op;
                case "play_object_sound":
                case "play_2d_sound":
                case "play_2d_obj_sound":
                case "play_streaming_sound":
                case "play_streaming_obj_sound":
                    store.ObjectSounds[key] = a.SoundName;
                    return "sound " + a.Op + " " + a.SoundName +
                        " vol=" + a.Value;
                case "stop_object_sound":
                    store.ObjectSounds.Remove(key);
                    return "sound stop " + key;
                case "volume_object_sound":
                    return "sound volume " + key + "=" + a.Value;
                case "goal_complete":
                    if (a.Value != 0f && a.GoalName != null)
                        store.GoalsCompleted.Add(a.GoalName);
                    return "goal " + a.GoalName + " completed=" +
                        a.Value;
                case "goal_item_complete":
                {
                    string gk = a.GoalName + "|" + a.Index;
                    if (a.Value != 0f)
                        store.GoalItemsDone.Add(gk);
                    else
                        store.GoalItemsDone.Remove(gk);
                    return "goal item " + gk + " done=" +
                        (a.Value != 0f);
                }
                case "goal_enable":
                    if (a.GoalName != null)
                    {
                        if (a.Value != 0f)
                            store.GoalsEnabled.Add(a.GoalName);
                        else
                            store.GoalsEnabled.Remove(
                                a.GoalName);
                    }
                    return "goal " + a.GoalName + " enabled=" +
                        (a.Value != 0f);
                case "goal_fail":
                    if (a.Value != 0f && a.GoalName != null)
                        store.GoalsFailed.Add(a.GoalName);
                    return "goal " + a.GoalName + " failed=" +
                        a.Value;
                case "fail_level":
                {
                    bool first = !store.LevelFailed;
                    store.LevelFailed = true;
                    return "fail_level" +
                        (first ? "" : " (already fired)");
                }
                case "spew_on":
                case "spew_off":
                    store.SpewStates[key] = a.Op == "spew_on";
                    return "spew " + key + " " + a.Op +
                        " effect=" + a.SpewEffect;
                case "ai_set_target":
                    store.AiGoals.Add(a.Op + " " + key);
                    return "ai_goal " + a.Op + " " + key +
                        " (recorded)";
                case "spark":
                {
                    string rec = "rate=" + a.SparkRate +
                        "/s dur=" + a.SparkDurationS + "s";
                    store.SparkEmitters[key] = rec;
                    return "spark " + key + " " + rec;
                }
                case "lightning":
                case "lightning_gunpoints":
                {
                    string src = a.FxSourceName ??
                        (a.FxSourceKind == "saved_handle"
                            ? "saved:" + a.FxSourceSlot
                            : a.FxSourceKind ?? "none");
                    string rec = src + " -> " + key +
                        " life=" + a.FxLifetimeS +
                        "s thick=" + a.FxThickness +
                        " tiles=" + a.FxNumTiles +
                        " tex=" + (a.FxTextureName ?? "?");
                    store.LightningBolts.Add(rec);
                    return "lightning " + rec;
                }
                case "end_level":
                {
                    bool first = !store.EndLevelFired;
                    store.EndLevelFired = true;
                    return "end_level " + (a.MessageName ?? "") +
                        " delay=" + a.Value +
                        (first ? "" : " (already fired)");
                }
                case "hud_message":
                case "hud_message_i":
                case "hud_message_obj":
                case "hud_message_obj_f":
                case "hud_message_f":
                case "hud_message_colored":
                case "hud_message_colored_obj":
                {
                    string msg = FormatHudMessage(store, a);
                    store.HudMessages.Add(msg);
                    return "hud \"" + msg + "\"";
                }
                case "cinematic":
                    // Duration rides Value; the Unity layer
                    // schedules matching movie_end roots.
                    // No cinematic plays (named gap); the
                    // Dallas chain timing is preserved.
                    return "cinematic " + key + " " +
                        (a.HasValue ? a.Value : 5f) +
                        "s (no movie plays; movie_end chain " +
                        "scheduled)";
                case "face_texture":
                    store.RoomFaceTex[a.RoomNum + "|" +
                        a.Face] = a.TextureName;
                    return "face room " + a.RoomNum +
                        " face " + a.Face + " -> " +
                        a.TextureName;
                case "room_fog_set":
                case "room_fog_change":
                    store.RoomFogState[a.RoomNum] =
                        "depth=" + a.FogDepth + " time=" +
                        a.FogTimeS;
                    return "room fog " + a.RoomNum + " " +
                        store.RoomFogState[a.RoomNum];
                case "room_fog_state":
                case "room_fog_toggle":
                    store.RoomFogState[a.RoomNum] =
                        a.Op == "room_fog_toggle"
                            ? "toggle"
                            : "state=" + a.Value;
                    return "room fog " + a.RoomNum + " " +
                        store.RoomFogState[a.RoomNum];
                case "room_lighting_pulse":
                    return "room lighting pulse " +
                        a.RoomNum + " period=" +
                        a.PulseTimeS + "s";
                case "obj_lighting_dist":
                    store.ObjectStates[key] =
                        "lighting_dist:" + a.Value;
                    return "lighting dist " + key + "=" +
                        a.Value;
                case "obj_lighting_color":
                    store.ObjectStates[key] =
                        "lighting_color";
                    return "lighting color " + key;
                case "room_wind":
                    store.RoomWindState[a.RoomNum] =
                        "vec=" + a.WindVec + " speed=" +
                        a.WindSpeed;
                    return "room wind " + a.RoomNum + " " +
                        store.RoomWindState[a.RoomNum];
                case "room_damage":
                {
                    // aRoomSetDamage(room, rate/s, sound):
                    // rate 0 clears the zone (Dallas steam/
                    // heat rooms toggle this way).
                    string rn = a.RoomName ??
                        ("room" + a.RoomNum);
                    if (a.DamageRate > 0f && a.HasRoomBounds)
                    {
                        var inv = System.Globalization.
                            CultureInfo.InvariantCulture;
                        store.RoomDamage[rn] = string.Join(",",
                            new string[] {
                                a.RoomBoundsMin.x.ToString("R", inv),
                                a.RoomBoundsMin.y.ToString("R", inv),
                                a.RoomBoundsMin.z.ToString("R", inv),
                                a.RoomBoundsMax.x.ToString("R", inv),
                                a.RoomBoundsMax.y.ToString("R", inv),
                                a.RoomBoundsMax.z.ToString("R", inv),
                                a.DamageRate.ToString("R", inv) });
                    }
                    else
                        store.RoomDamage.Remove(rn);
                    return "room damage " + rn + " rate=" +
                        a.DamageRate + "/s";
                }
                case "portal_blockage_set":
                    return "portal blockage room " +
                        (a.RoomName ?? "?") + " portal " +
                        a.Portal + " -> " +
                        (a.Value != 0f ? "BLOCKED" : "CLEAR");
                case "obj_fire_weapon":
                    return "fire weapon " +
                        (a.FireWeaponName ?? "?") + " from " +
                        key + " gun " + (int)a.Value;
                case "set_waypoint":
                    store.WaypointIndex = a.Index;
                    store.WaypointPos = a.WaypointPos;
                    store.HasWaypointPos = a.HasWaypointPos;
                    return "waypoint " + a.Index + " pos=" +
                        a.WaypointPos;
                case "viewer_shake":
                    return "viewer shake amount=" + effValue;
                case "shake_area":
                    return "shake area " + key + " amount=" +
                        effValue + " dist=" + a.ShakeDist;
                case "destroy_robots_init":
                    store.SpareRobotKeys.Clear();
                    store.SpareRobotTypes.Clear();
                    return "destroy-robots spare list cleared";
                case "destroy_robots_spare":
                    if (!store.SpareRobotKeys.Contains(key))
                        store.SpareRobotKeys.Add(key);
                    return "destroy-robots spare " + key;
                case "destroy_robots_spare_type":
                    if (a.SpareType != null &&
                        !store.SpareRobotTypes.Contains(
                            a.SpareType))
                        store.SpareRobotTypes.Add(a.SpareType);
                    return "destroy-robots spare type " +
                        a.SpareType;
                case "destroy_robots_end":
                    return "destroy all robots except " +
                        store.SpareRobotKeys.Count +
                        " spared + " +
                        store.SpareRobotTypes.Count +
                        " spared type(s)";
                case "music_region":
                case "music_region_all":
                    store.MusicRegion = a.Index;
                    return "music region " + a.Index +
                        " (two-track ambient/combat consumer)";
                default:
                    // object_state family + attach/detach/
                    // clipboard_move: last-op state per target.
                    store.ObjectStates[key] = a.Op +
                        (a.HasValue ? ":" + a.Value : "");
                    if (a.Op == "clipboard_move" &&
                        store.HeldNames.Contains(key) &&
                        store.ClipboardPos != null)
                    {
                        // Held-placement transition (Dec
                        // 27 2026): record the clipboard
                        // destination; a place-group move
                        // (ghost+move, no inv_add) places
                        // the icon and removes it from
                        // Dallas inventory so
                        // object_in_room reads the
                        // pedestal. Keep/pickup moves only
                        // stage the held position.
                        store.ObjectPos[key] =
                            (float[])store.ClipboardPos.Clone();
                        if (IsPlaceGroupAction(store, a))
                        {
                            store.PlacedObjects[key] =
                                (float[])store.ClipboardPos
                                    .Clone();
                            store.Inventory.Remove(key);
                        }
                    }
                    if (a.Op == "set_shields")
                        store.Shields[key] = effValue;
                    else if (a.Op == "invulnerable")
                        store.InvulnerableUntil[key] =
                            now + (effValue > 0f
                                ? effValue : 99999f);
                    else if (a.Op == "vulnerable")
                        store.InvulnerableUntil.Remove(key);
                    else if (a.Op == "apply_damage")
                    {
                        if (!DamageBlocked(store, key, now))
                        {
                            float cur;
                            if (!store.Shields.TryGetValue(key,
                                    out cur))
                                cur = 1f;
                            store.Shields[key] =
                                Math.Max(0f, cur - effValue);
                        }
                    }
                    else if (a.Op == "destroy" ||
                             a.Op == "delete" || a.Op == "kill")
                        store.Shields[key] = 0f;
                    return "object " + key + " " + a.Op +
                        (a.HasValue ? " " + a.Value : "");
            }
        }

        // Save/load round-trip: line format, invariant floats.
        // Dallas names contain spaces ("Final Cartridge");
        // store-text keys encode them (save-state v2).
        private static string Enc(string s)
        {
            return (s ?? "").Replace("%", "%25")
                .Replace(" ", "%20");
        }

        private static string Dec(string s)
        {
            return (s ?? "").Replace("%20", " ")
                .Replace("%25", "%");
        }

        public static string Serialize(Store store,
            float now = 0f)
        {
            var sb = new StringBuilder();
            foreach (KeyValuePair<int, float> kv in store.Vars)
                sb.Append("var ").Append(kv.Key).Append(' ')
                  .Append(kv.Value.ToString("R",
                      System.Globalization.CultureInfo
                          .InvariantCulture)).Append('\n');
            AppendFlags(sb, "flag", store.Flags);
            AppendFlags(sb, "mflag", store.MissionFlags);
            AppendFlags(sb, "mlflag", store.MissionLevelFlags);
            if (store.MissionSecretFlag)
                sb.Append("secret 1\n");
            foreach (KeyValuePair<string, string> kv in
                     store.ObjectStates)
                sb.Append("obj ").Append(Enc(kv.Key))
                  .Append(' ').Append(kv.Value).Append('\n');
            foreach (KeyValuePair<string, bool> kv in
                     store.DoorLocked)
                sb.Append("door ").Append(Enc(kv.Key))
                  .Append(' ')
                  .Append(kv.Value ? '1' : '0').Append('\n');
            foreach (string item in store.Inventory)
                sb.Append("inv ").Append(item).Append('\n');
            foreach (KeyValuePair<int, string> kv in
                     store.SavedHandles)
                sb.Append("saved ").Append(kv.Key).Append(' ')
                  .Append(Enc(kv.Value)).Append('\n');
            foreach (KeyValuePair<int, int> kv in store.ScriptFires)
                sb.Append("fires ").Append(kv.Key).Append(' ')
                  .Append(kv.Value).Append('\n');
            foreach (string cb in store.CountedBlocks)
                sb.Append("ctrblock ").Append(Enc(cb))
                  .Append('\n');
            foreach (KeyValuePair<string, float> kv in
                     store.ChainCancelAfter)
                sb.Append("chaincancel ").Append(Enc(kv.Key))
                  .Append(' ')
                  .Append(Math.Max(0f, kv.Value - now)
                      .ToString("R",
                      System.Globalization.CultureInfo
                          .InvariantCulture)).Append('\n');
            foreach (KeyValuePair<string, float> kv in
                     store.Shields)
                sb.Append("shield ").Append(Enc(kv.Key))
                  .Append(' ')
                  .Append(kv.Value.ToString("R",
                      System.Globalization.CultureInfo
                          .InvariantCulture)).Append('\n');
            foreach (string pos in store.DestroyedPos)
                sb.Append("destroyedpos ").Append(pos)
                  .Append('\n');
            // Save-state v2 (Dec 22 2026): full store.
            foreach (KeyValuePair<string, float> kv in
                     store.AnimFrames)
                sb.Append("anim ").Append(kv.Key).Append(' ')
                  .Append(kv.Value.ToString("R",
                      System.Globalization.CultureInfo
                          .InvariantCulture)).Append('\n');
            foreach (string g in store.AiGoals)
                sb.Append("aigoal ").Append(g).Append('\n');
            foreach (KeyValuePair<int, float> kv in
                     store.ArmedTimers)
                sb.Append("timer ").Append(kv.Key).Append(' ')
                  .Append(kv.Value.ToString("R",
                      System.Globalization.CultureInfo
                          .InvariantCulture)).Append('\n');
            foreach (string g in store.GoalsCompleted)
                sb.Append("goalcompleted ").Append(g)
                  .Append('\n');
            foreach (string g in store.GoalsFailed)
                sb.Append("goalfailed ").Append(g)
                  .Append('\n');
            if (store.LevelFailed)
                sb.Append("levelfailed 1\n");
            foreach (KeyValuePair<string, bool> kv in
                     store.MatcenStates)
                sb.Append("matcenstate ").Append(Enc(kv.Key))
                  .Append(' ')
                  .Append(kv.Value ? '1' : '0').Append('\n');
            foreach (KeyValuePair<string, bool> kv in
                     store.SpewStates)
                sb.Append("spewstate ").Append(Enc(kv.Key))
                  .Append(' ')
                  .Append(kv.Value ? '1' : '0').Append('\n');
            foreach (KeyValuePair<string, string> kv in
                     store.ForcefieldStates)
                sb.Append("ffgate ").Append(Enc(kv.Key))
                  .Append(' ').Append(kv.Value)
                  .Append('\n');
            // Dec 24 L5 save identity: vehicle matcen
            // enable + Dallas-enabled goals were read on
            // restore but never serialized.
            foreach (KeyValuePair<string, bool> kv in
                     store.MatcenEnabled)
                sb.Append("matcenenabled ").Append(Enc(kv.Key))
                  .Append(' ')
                  .Append(kv.Value ? '1' : '0').Append('\n');
            foreach (string g in store.GoalsEnabled)
                sb.Append("goalenabled ").Append(Enc(g))
                  .Append('\n');
            foreach (KeyValuePair<string, string> kv in
                     store.RoomDamage)
                sb.Append("roomdmg ").Append(Enc(kv.Key))
                  .Append(' ').Append(kv.Value).Append('\n');
            foreach (string g in store.GoalItemsDone)
                sb.Append("goalitem ").Append(Enc(g))
                  .Append('\n');
            if (store.EndLevelFired)
                sb.Append("endlevel 1\n");
            sb.Append("music ").Append(store.MusicRegion)
              .Append(' ')
              .Append(store.MusicCombat ? '1' : '0')
              .Append('\n');
            foreach (int root in store.MovieEndsScheduled)
                sb.Append("movieenddone ").Append(root)
                  .Append('\n');
            if (store.PlayerMoviesSeen > 0)
                sb.Append("playermovies ")
                  .Append(store.PlayerMoviesSeen)
                  .Append('\n');
            foreach (KeyValuePair<int, float> kv in
                     store.PlayerMovieEndPending)
                sb.Append("pmovieendrel ").Append(kv.Key)
                  .Append(' ')
                  .Append(Math.Max(0f, kv.Value - now)
                      .ToString("R",
                      System.Globalization.CultureInfo
                          .InvariantCulture)).Append('\n');
            foreach (KeyValuePair<int, float> kv in
                     store.MovieEndPending)
                // Dec 25 epoch fix: remaining seconds,
                // never raw Now() (load resets epoch).
                sb.Append("movieendrel ").Append(kv.Key)
                  .Append(' ')
                  .Append(Math.Max(0f, kv.Value - now)
                      .ToString("R",
                      System.Globalization.CultureInfo
                          .InvariantCulture)).Append('\n');
            if (store.ShownTimerId >= 0)
                sb.Append("showntimer ")
                  .Append(store.ShownTimerId).Append('\n');
            if (store.ReactorDisplayInit)
                sb.Append("reactordisplay ")
                  .Append(Enc(store.ReactorDisplayLabel ?? ""))
                  .Append('\n');
            foreach (KeyValuePair<string, float> kv in
                     store.InvulnerableUntil)
                sb.Append("invulnrel ").Append(Enc(kv.Key))
                  .Append(' ')
                  .Append(Math.Max(0f, kv.Value - now)
                      .ToString("R",
                      System.Globalization.CultureInfo
                          .InvariantCulture)).Append('\n');
            sb.Append("playershields ")
              .Append(store.PlayerShields.ToString("R",
                  System.Globalization.CultureInfo
                      .InvariantCulture)).Append('\n');
            foreach (KeyValuePair<string, string> kv in
                     store.ObjectSounds)
                sb.Append("objsound ").Append(Enc(kv.Key))
                  .Append(' ').Append(Enc(kv.Value))
                  .Append('\n');
            // Dec 27 2026 held-placement persistence:
            // placed icon destination + last clipboard
            // destination, reapplied on load (additive
            // lines; old DLLs ignore unknown lines).
            foreach (KeyValuePair<string, float[]> kv in
                     store.PlacedObjects)
                AppendPosLine(sb, "placed", kv.Key, kv.Value);
            foreach (KeyValuePair<string, float[]> kv in
                     store.ObjectPos)
                AppendPosLine(sb, "objpos", kv.Key, kv.Value);
            return sb.ToString();
        }

        private static void AppendPosLine(StringBuilder sb,
            string tag, string name, float[] pos)
        {
            if (pos == null || pos.Length != 3)
                return;
            sb.Append(tag).Append(' ').Append(Enc(name));
            for (int i = 0; i < 3; i++)
                sb.Append(' ').Append(pos[i].ToString("R",
                    System.Globalization.CultureInfo
                        .InvariantCulture));
            sb.Append('\n');
        }

        private static void AppendFlags(StringBuilder sb, string tag,
            Dictionary<int, bool> flags)
        {
            foreach (KeyValuePair<int, bool> kv in flags)
                sb.Append(tag).Append(' ').Append(kv.Key).Append(' ')
                  .Append(kv.Value ? '1' : '0').Append('\n');
        }

        public static Store Restore(string text)
        {
            var store = new Store();
            if (string.IsNullOrEmpty(text))
                return store;
            foreach (string line in text.Split('\n'))
            {
                string[] parts = line.Trim().Split(
                    new[] { ' ' }, 3);
                if (parts.Length < 2)
                    continue;
                int idx;
                switch (parts[0])
                {
                    case "var":
                        float v;
                        if (parts.Length == 3 &&
                            int.TryParse(parts[1], out idx) &&
                            float.TryParse(parts[2],
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo
                                    .InvariantCulture, out v))
                            store.Vars[idx] = v;
                        break;
                    case "flag":
                    case "mflag":
                    case "mlflag":
                        if (parts.Length == 3 &&
                            int.TryParse(parts[1], out idx))
                        {
                            Dictionary<int, bool> d =
                                parts[0] == "flag" ? store.Flags
                                : parts[0] == "mflag"
                                    ? store.MissionFlags
                                    : store.MissionLevelFlags;
                            d[idx] = parts[2] == "1";
                        }
                        break;
                    case "secret":
                        store.MissionSecretFlag = parts[1] == "1";
                        break;
                    case "obj":
                        if (parts.Length == 3)
                            store.ObjectStates[Dec(parts[1])] = parts[2];
                        break;
                    case "door":
                        if (parts.Length == 3)
                            store.DoorLocked[Dec(parts[1])] =
                                parts[2] == "1";
                        break;
                    case "inv":
                        store.Inventory.Add(
                            line.Trim().Substring(4));
                        break;
                    case "saved":
                        if (parts.Length == 3 &&
                            int.TryParse(parts[1], out idx))
                            store.SavedHandles[idx] = Dec(parts[2]);
                        break;
                    case "fires":
                        int n;
                        if (parts.Length == 3 &&
                            int.TryParse(parts[1], out idx) &&
                            int.TryParse(parts[2], out n))
                            store.ScriptFires[idx] = n;
                        break;
                    case "ctrblock":
                        if (parts.Length == 2)
                            store.CountedBlocks.Add(
                                Dec(parts[1]));
                        break;
                    case "chaincancel":
                        float cc;
                        if (parts.Length == 3 &&
                            float.TryParse(parts[2],
                                System.Globalization
                                    .NumberStyles.Float,
                                System.Globalization
                                    .CultureInfo
                                    .InvariantCulture, out cc))
                            // Remaining-seconds form; the
                            // Unity restore rebases pendings
                            // to Now()+remaining, and a
                            // cancelled stage's remaining is
                            // greater than the arming
                            // remaining, so ordering holds.
                            store.ChainCancelAfter[
                                Dec(parts[1])] = cc;
                        break;
                    case "shield":
                        float sv;
                        if (parts.Length == 3 &&
                            float.TryParse(parts[2],
                                System.Globalization.NumberStyles
                                    .Float,
                                System.Globalization.CultureInfo
                                    .InvariantCulture, out sv))
                            store.Shields[Dec(parts[1])] = sv;
                        break;
                    case "destroyedpos":
                        if (parts.Length == 2)
                            store.DestroyedPos.Add(parts[1]);
                        break;
                    case "anim":
                        float av;
                        if (parts.Length == 3 &&
                            float.TryParse(parts[2],
                                System.Globalization
                                    .NumberStyles.Float,
                                System.Globalization
                                    .CultureInfo
                                    .InvariantCulture, out av))
                            store.AnimFrames[parts[1]] = av;
                        break;
                    case "aigoal":
                        store.AiGoals.Add(
                            line.Trim().Substring(7));
                        break;
                    case "timer":
                        float tv;
                        if (parts.Length == 3 &&
                            int.TryParse(parts[1], out idx) &&
                            float.TryParse(parts[2],
                                System.Globalization
                                    .NumberStyles.Float,
                                System.Globalization
                                    .CultureInfo
                                    .InvariantCulture, out tv))
                            store.ArmedTimers[idx] = tv;
                        break;
                    case "goalcompleted":
                        store.GoalsCompleted.Add(
                            line.Trim().Substring(14));
                        break;
                    case "goalfailed":
                        store.GoalsFailed.Add(
                            line.Trim().Substring(11));
                        break;
                    case "levelfailed":
                        store.LevelFailed = parts[1] == "1";
                        break;
                    case "matcenstate":
                        if (parts.Length == 3)
                            store.MatcenStates[Dec(parts[1])] =
                                parts[2] == "1";
                        break;
                    case "spewstate":
                        if (parts.Length == 3)
                            store.SpewStates[Dec(parts[1])] =
                                parts[2] == "1";
                        break;
                    case "ffgate":
                        if (parts.Length == 3)
                            store.ForcefieldStates[
                                Dec(parts[1])] = parts[2];
                        break;
                    case "matcenenabled":
                        if (parts.Length == 3)
                            store.MatcenEnabled[Dec(parts[1])] =
                                parts[2] == "1";
                        break;
                    case "goalenabled":
                        store.GoalsEnabled.Add(Dec(parts[1]));
                        break;
                    case "roomdmg":
                        if (parts.Length == 3)
                            store.RoomDamage[Dec(parts[1])] =
                                parts[2];
                        break;
                    case "goalitem":
                        if (parts.Length == 2)
                            store.GoalItemsDone.Add(
                                Dec(parts[1]));
                        break;
                    case "endlevel":
                        store.EndLevelFired = parts[1] == "1";
                        break;
                    case "music":
                        int mv;
                        if (int.TryParse(parts[1], out mv))
                            store.MusicRegion = mv;
                        // Older saves: region only, combat
                        // defaults ambient (soft-compat).
                        store.MusicCombat = parts.Length >= 3 &&
                            parts[2] == "1";
                        break;
                    case "playermovies":
                        if (int.TryParse(parts[1], out idx))
                            store.PlayerMoviesSeen = idx;
                        break;
                    case "pmovieendrel":
                        float pd;
                        if (parts.Length == 3 &&
                            int.TryParse(parts[1], out idx) &&
                            float.TryParse(parts[2],
                                System.Globalization
                                    .NumberStyles.Float,
                                System.Globalization
                                    .CultureInfo
                                    .InvariantCulture, out pd))
                            store.PlayerMovieEndPending[idx] =
                                pd;
                        break;
                    case "movieenddone":
                        if (int.TryParse(parts[1], out idx))
                            store.MovieEndsScheduled.Add(idx);
                        break;
                    case "movieendrel":
                    case "movieend":
                        float md;
                        if (parts.Length == 3 &&
                            int.TryParse(parts[1], out idx) &&
                            float.TryParse(parts[2],
                                System.Globalization
                                    .NumberStyles.Float,
                                System.Globalization
                                    .CultureInfo
                                    .InvariantCulture, out md))
                            // Legacy raw epoch: a movie
                            // chain due >900 s out is the
                            // epoch leak; clamp loud-heal.
                            store.MovieEndPending[idx] =
                                parts[0] == "movieend" &&
                                md > 900f ? 900f : md;
                        break;
                    case "showntimer":
                        if (int.TryParse(parts[1], out idx))
                            store.ShownTimerId = idx;
                        break;
                    case "reactordisplay":
                        store.ReactorDisplayInit = true;
                        store.ReactorDisplayLabel =
                            parts.Length > 1 ? Dec(parts[1]) : "";
                        break;
                    case "invulnrel":
                    case "invuln":
                        float iu;
                        if (parts.Length == 3 &&
                            float.TryParse(parts[2],
                                System.Globalization
                                    .NumberStyles.Float,
                                System.Globalization
                                    .CultureInfo
                                    .InvariantCulture, out iu))
                            // Legacy raw epoch finite
                            // durations clamp to 1 h;
                            // >=90000 is Dallas indefinite
                            // (99999) and stays.
                            store.InvulnerableUntil[
                                Dec(parts[1])] =
                                parts[0] == "invuln" &&
                                iu > 3600f && iu < 90000f
                                ? 3600f : iu;
                        break;
                    case "playershields":
                        float ps;
                        if (float.TryParse(parts[1],
                                System.Globalization
                                    .NumberStyles.Float,
                                System.Globalization
                                    .CultureInfo
                                    .InvariantCulture, out ps))
                            store.PlayerShields = ps;
                        break;
                    case "objsound":
                        if (parts.Length == 3)
                            store.ObjectSounds[Dec(parts[1])] =
                                Dec(parts[2]);
                        break;
                    case "placed":
                    case "objpos":
                        if (parts.Length == 3)
                        {
                            string[] xyz = parts[2].Split(' ');
                            float px, py, pz;
                            if (xyz.Length == 3 &&
                                float.TryParse(xyz[0],
                                    System.Globalization
                                        .NumberStyles.Float,
                                    System.Globalization
                                        .CultureInfo
                                        .InvariantCulture,
                                    out px) &&
                                float.TryParse(xyz[1],
                                    System.Globalization
                                        .NumberStyles.Float,
                                    System.Globalization
                                        .CultureInfo
                                        .InvariantCulture,
                                    out py) &&
                                float.TryParse(xyz[2],
                                    System.Globalization
                                        .NumberStyles.Float,
                                    System.Globalization
                                        .CultureInfo
                                        .InvariantCulture,
                                    out pz))
                            {
                                float[] pos = new float[] {
                                    px, py, pz };
                                if (parts[0] == "placed")
                                    store.PlacedObjects[
                                        Dec(parts[1])] = pos;
                                else
                                    store.ObjectPos[
                                        Dec(parts[1])] = pos;
                            }
                        }
                        break;
                }
            }
            return store;
        }

        // Dallas ghost = not in the world (Dec 23 2026
        // L4 flight: script-ghosted mercenaries at the
        // plaza kept stock AI + evader steering + Vauss
        // fire while renderers/colliders were off --
        // gunfire from empty air, player killed before
        // the scripted intro unghosted them). A ghosted
        // robot is inert: no awaken, no move, no fire.
        // Cloak is different: a cloaked robot is in the
        // world and fights (endlevel cloak flight);
        // cloak alone never blocks combat. Pure.
        public static bool GhostBlocksCombat(bool ghosted,
            bool cloaked)
        {
            return ghosted;
        }

        // Recorded Dallas object-state -> ghost/cloak
        // (Dec 23 2026 re-diagnosis): the store is the
        // authority when the entity tag was created
        // after the ghost op ran (fresh level start:
        // script ghost fires before TagSceneEntities,
        // so a tag-only read saw Ghosted=false and
        // every inert gate passed the mercenaries).
        public static bool ObjectStateGhosted(string state)
        {
            return state != null &&
                (state.StartsWith("ghost:1") ||
                 state.StartsWith("hide"));
        }

        public static bool ObjectStateCloaked(string state)
        {
            return state != null &&
                state.StartsWith("cloak");
        }

        // Tag state for a visibility op. Ghost/hide and
        // cloak are distinct states; conflating cloak
        // into Ghosted (the old SetVisible) would make
        // a cloaked-but-live robot inert under the gate
        // above and corrupt save state. Pure.
        public static void VisibilityTagState(string op,
            float value, out bool ghosted, out bool cloaked)
        {
            ghosted = op == "hide" ||
                (op == "ghost" && value != 0f);
            cloaked = op == "cloak";
        }

        // Security-key grant decision (Dec 24 2026 L1
        // key flight): a Dallas give_key / inv_add on a
        // stock KEY_SECURITY item is a pickup grant, not
        // a hide. The collide root is observed by 3.5 m
        // proximity, so it can fire before the player
        // touches the item (stock pickup radius ~1 m);
        // the old consumer then ghost-hid the item
        // (renderers + trigger colliders off) without
        // granting the stock key, so the goal completed
        // but the HUD key stayed not-yet and the locked
        // door refused. The grant must therefore do
        // what the stock pickup would have done, at
        // Dallas authority: give_key sets the unlock
        // level to its key number (1-4; stock AddKey
        // only increments and caps at LEVEL3, so a
        // key_num 4 grant can never come from stock),
        // inv_add on a pass/icon item increments like
        // stock AddKey (cap LEVEL3). alreadyGranted is
        // the save-restore heal: the unlock level in
        // the save already counted an inv_add pass, so
        // only the give_key floor is re-asserted.
        // Pure; unlock levels are DoorLock ordinals.
        public static int KeyGrantUnlockLevel(string op,
            float keyNum, int currentUnlock,
            bool alreadyGranted)
        {
            if (op == "give_key")
            {
                int target = (int)(keyNum + 0.5f);
                if (target < 1)
                    target = 1;
                if (target > 4)
                    target = 4;
                return currentUnlock > target
                    ? currentUnlock : target;
            }
            if ((op == "inv_add" ||
                 op == "inv_add_named") &&
                !alreadyGranted && currentUnlock < 3)
                return currentUnlock + 1;
            return currentUnlock;
        }

        // A grant op on a security-key item removes the
        // item from the world (stock pickup destroys
        // it; the HUD/GuideBot/pass consumers read item
        // absence as held). It must never ghost-hide
        // it: a hidden-but-present key reads not-yet
        // on the HUD and can never be grabbed. Pure.
        public static bool KeyGrantRemovesItem(string op,
            bool itemIsSecurityKey)
        {
            return itemIsSecurityKey &&
                (op == "give_key" || op == "inv_add" ||
                 op == "inv_add_named");
        }

    }

    // Pure decision core for the Dec 22 2026 cartridge/
    // thief chain slice. No Unity state: the verifier
    // harness drives these exact shipped decisions through
    // the full acquire -> place -> switch -> steal -> kill
    // -> reacquire chain, including the out-of-order
    // refusals Jason's flight hit (ghosted Final Cartridge
    // grabbed early at the upload nodes, Place completing
    // before Acquire, flag 9 poisoning script 28, and the
    // SuperThief intro physical applies giving up).
    public static class CartridgeThiefCore
    {
        // Dallas generic-name normalisation: "Data
        // Cartridge" / "Builders' Icon" / "X-1 Security
        // Pass" -> datacartridge / buildersicon /
        // x1securitypass. Mission spec ids/keys are already
        // in this form.
        public static string NormalizeName(string name)
        {
            if (name == null)
                return null;
            return name.Replace(" ", "").Replace("-", "")
                .Replace("'", "").ToLowerInvariant();
        }

        // A mission-item grant matches a Dallas inv_add
        // target when the target generic name normalises
        // to the spec id or one of its identity keys.
        public static bool MissionNameMatches(string specId,
            string[] keys, string targetGname)
        {
            string g = NormalizeName(targetGname);
            if (g == null || g.Length == 0)
                return false;
            if (g == NormalizeName(specId))
                return true;
            if (keys != null)
                foreach (string k in keys)
                    if (g == NormalizeName(k))
                        return true;
            return false;
        }

        // Nearest candidate index, -1 when none. The grant
        // record position picks Original vs Final
        // Cartridge (same generic, different placed pos)
        // and DisruptorPowerup1-4 likewise.
        public static int ChooseNearestIndex(float[] dists)
        {
            if (dists == null || dists.Length == 0)
                return -1;
            int best = 0;
            for (int i = 1; i < dists.Length; i++)
                if (dists[i] < dists[best])
                    best = i;
            return best;
        }

        // Script-critical physical ops never give up: a
        // ghost/cloak/uncloak/clipboard target that is not
        // bindable yet (roamed, save-load respawn, item
        // not yet present) must land eventually, or the
        // chain silently dies invisible (Dec 22 flight:
        // "physical apply gave up" x5, thief 0/37
        // renderers, 0/11 colliders). Other ops keep the
        // 15 s fail-open retry.
        public static bool PhysicalRetryKeepsTrying(
            string op)
        {
            return op == "ghost" || op == "hide" ||
                op == "cloak" || op == "uncloak" ||
                op == "clipboard_move" ||
                op == "clipboard_store" ||
                op == "fade_move_player";
        }

        // A Dallas-ghosted/hidden item is not in the world:
        // its pickup grant is refused even if a trigger
        // somehow fires (trigger colliders are also
        // disabled by SetVisible; this is the second gate).
        public static bool GhostGrantRefused(bool ghosted)
        {
            return ghosted;
        }

        // Chain decisions (Dallas guards, L3 instance;
        // the shapes are general): place/use fires only
        // with the item in Dallas inventory inside the
        // guard distance; the upload switch fires only
        // after place set its flag; a ghosted/cloaked
        // thief cannot steal; reacquire fires only after
        // the thief is dead and place happened.
        public static bool PlaceFires(bool inInventory,
            float distM, float guardDistM)
        {
            return inInventory && distM < guardDistM;
        }

        public static bool SwitchFires(bool placedFlag)
        {
            return placedFlag;
        }

        public static bool ThiefCanSteal(bool visible,
            bool collidersOn)
        {
            return visible && collidersOn;
        }

        public static bool ReacquireFires(bool thiefDead,
            bool placedFlag)
        {
            return thiefDead && placedFlag;
        }

        // Final-cartridge drop is physical only when the
        // item exists, is unghosted (renderers on) and
        // its pickup trigger is live again.
        public static bool DropIsPhysical(bool itemPresent,
            int renderersOn, int triggersOn)
        {
            return itemPresent && renderersOn > 0 &&
                triggersOn > 0;
        }
    }

    internal static class ScriptState
    {
        private const string kTag = "[D3ScriptState]";
        private const float kRootRadius = 3.0f;
        private const float kTargetRadius = 3.5f;
        private const float kRetrySeconds = 15f;

        private static ScriptStateCore.Store s_store;
        // Dec 26 save heals: this level instance came
        // from a v2 save restore (forcefield initial_down
        // must not stomp; consumers built after
        // ScriptState read this).
        internal static bool V2RestoreThisLevel;
        private static bool s_hasObjectiveData;
        private static float s_orphanOutsideCheckAt;
        private static List<D3Sidecar.ScriptStateActionRecord>
            s_actions = new List<D3Sidecar.ScriptStateActionRecord>();
        private static GameObject s_driver;
        private static float s_startTime;
        // root script -> fired already (transition observed)
        private static HashSet<int> s_firedRoots =
            new HashSet<int>();
        // Dec 27 L6 flight2: use roots that lost the
        // one-per-poll race, suppressed until their
        // guard goes false (player leaves the room).
        private static readonly HashSet<int>
            s_suppressedUseRoots = new HashSet<int>();
        private class Retry
        {
            public D3Sidecar.ScriptStateActionRecord Action;
            public float Deadline;
            public Vector3 EventPos;
            public bool HasEventPos;
            public float NextLog;
            public ScriptStateCore.Pending Pending;
        }
        // Dallas-ghosted/hidden pickup items (Dec 22 2026
        // cartridge/thief slice): instance IDs whose
        // grant must be refused. SetVisible also disables
        // their trigger colliders; this registry is the
        // grant-intercept gate if a trigger still fires.
        // The ghosted Final Cartridge at the upload nodes
        // was grabbed invisibly before Acquire, completing
        // Place/Reacquire out of order and setting flag 9,
        // which then guard-blocked script 28 forever.
        private static readonly HashSet<int> s_ghostedItems =
            new HashSet<int>();
        // Dec 27 2026 held-placement registry: Dallas
        // name -> bound GameObject (tagged item or
        // recreated key graft clone). Identity bind
        // for clipboard_move/store/guard feeds; the
        // stock KEY_SECURITY item is destroyed on
        // grant, so nearest-at-placed-pos could never
        // find the L6 icons again (retry x148/x106).
        private static readonly Dictionary<string, GameObject>
            s_heldObjects =
                new Dictionary<string, GameObject>();

        private static bool IsHeldTarget(
            D3Sidecar.ScriptStateActionRecord a)
        {
            return s_store != null && a.TargetName != null &&
                s_store.HeldNames.Contains(a.TargetName);
        }

        private static GameObject BindHeldObject(string name)
        {
            GameObject go;
            if (s_heldObjects.TryGetValue(name, out go) &&
                go != null)
                return go;
            foreach (Item tagged in Resources
                     .FindObjectsOfTypeAll<Item>())
            {
                if (tagged == null ||
                    tagged.gameObject == null ||
                    tagged.gameObject.scene.name == null)
                    continue;
                D3EntityTag tag = tagged.gameObject
                    .GetComponent<D3EntityTag>();
                if (tag != null && tag.CustomName == name)
                {
                    s_heldObjects[name] =
                        tagged.gameObject;
                    return tagged.gameObject;
                }
            }
            return null;
        }

        // Bind or recreate the held icon (legacy stuck
        // saves: stock grant destroyed the item, no
        // tagged GO exists). Clone is the real D3 key
        // model graft, no Item/colliders, ghost state
        // set by caller. Null = no graft spec for this
        // Dallas name (cartridges/lens bind tagged).
        private static GameObject EnsureHeldObject(
            string name, Vector3 pos, bool visible,
            bool inertPlaced = false)
        {
            GameObject go = BindHeldObject(name);
            if (go == null)
            {
                go = D3KeyPickups.CreateKeyGraftClone(
                    name, pos);
                if (go != null)
                {
                    s_heldObjects[name] = go;
                    Debug.Log(kTag + " held-placement " +
                        name + " recreated key graft " +
                        "clone at " + pos + " (legacy " +
                        "destroyed-on-grant heal).");
                }
            }
            if (go == null)
                return null;
            go.transform.position = pos;
            // Placed held icon: visible but inert --
            // colliders OFF and grant refused, else the
            // stock KEY_SECURITY trigger re-fires
            // KeyAcquired when the player touches the
            // pedestal icon (Dec 27 L6 flight2).
            SetVisible(go, visible, true, false,
                visible && !inertPlaced);
            Item item = go.GetComponent<Item>();
            if (item != null)
            {
                if (visible && !inertPlaced)
                    s_ghostedItems.Remove(
                        item.GetInstanceID());
                else
                    s_ghostedItems.Add(
                        item.GetInstanceID());
            }
            if (s_store != null)
                s_store.ObjectLivePos[name] = new float[] {
                    pos.x, pos.y, pos.z };
            return go;
        }

        internal static bool IsGhostedItem(Item item)
        {
            return item != null &&
                s_ghostedItems.Contains(
                    item.GetInstanceID());
        }

        // Dallas-ghosted robot gate (Dec 23 2026): the
        // single read every combat consumer uses --
        // stock awaken/mode, target info, MaybeFire,
        // evader steering. Tag-keyed so save-load
        // restore (tag.Ghosted re-applied) keeps the
        // gate without re-running the Dallas script.
        internal static bool IsGhostedRobot(Robot robot)
        {
            if (robot == null || robot.gameObject == null)
                return false;
            D3EntityTag tag = robot.gameObject
                .GetComponent<D3EntityTag>();
            if (tag == null)
                return false;
            if (tag.Ghosted)
                return true;
            // Store fallback: ghost op ran before this
            // tag existed (fresh start) or the tag was
            // recreated on load with Ghosted=false.
            // The recorded Dallas object state wins.
            if (s_store != null && tag.CustomName != null)
            {
                string state;
                if (s_store.ObjectStates.TryGetValue(
                        tag.CustomName, out state) &&
                    ScriptStateCore.ObjectStateGhosted(state))
                    return true;
            }
            return false;
        }

        // Heal one robot: if Dallas state says ghosted,
        // re-assert inert (tag + park + renderers/
        // colliders off) regardless of awakened/save
        // state. Idempotent; cloaked robots untouched.
        // Dec 25 2026 save/load heal (Jason priority:
        // flight tests must not require level-start):
        // existing saves can carry illegal AI combos --
        // Slot 6 SuperThief deserializes (CLAW, LURKING)
        // then ghost-park made (ASLEEP, LURKING), the
        // crash state; a save taken mid-burst could
        // carry (APPROACH, LURKING) directly. Heal on
        // every load/tag/start scan, invariant-logged,
        // never rewriting the save file itself.
        internal static bool HealIllegalAiState(
            Robot robot, string why)
        {
            try
            {
                if (robot == null || robot.m_is_guide_bot)
                    return false;
                bool healed = false;
                if (!Enum.IsDefined(typeof(AIModeType),
                        robot.AI_mode))
                {
                    Debug.Log("[D3LurkingGuard] load-heal " +
                        "invariant (" + why + ") " +
                        robot.gameObject.name +
                        " illegal AI_mode=" +
                        (int)robot.AI_mode + " -> ASLEEP");
                    robot.AI_mode = AIModeType.ASLEEP;
                    healed = true;
                }
                if (!Enum.IsDefined(typeof(AISubmodeType),
                        robot.AI_submode))
                {
                    Debug.Log("[D3LurkingGuard] load-heal " +
                        "invariant (" + why + ") " +
                        robot.gameObject.name +
                        " illegal AI_submode=" +
                        (int)robot.AI_submode + " -> WANDER");
                    robot.AI_submode = AISubmodeType.WANDER;
                    healed = true;
                }
                if (robot.AI_submode ==
                        AISubmodeType.LURKING &&
                    !Robot_set_AI_mode_LurkingGuard
                        .IsLurkingMode(robot.AI_mode))
                {
                    Debug.Log("[D3LurkingGuard] load-heal " +
                        "invariant (" + why + ") " +
                        robot.gameObject.name + " mode=" +
                        robot.AI_mode +
                        " submode=LURKING -> WANDER");
                    robot.AI_submode = AISubmodeType.WANDER;
                    RobotWakeFlags.Clear(robot);
                    healed = true;
                }
                return healed;
            }
            catch (Exception) { return false; }
        }

        internal static bool HealGhostedRobot(Robot robot,
            string why)
        {
            try
            {
                HealIllegalAiState(robot, why);
                if (robot == null || robot.m_is_guide_bot ||
                    !IsGhostedRobot(robot))
                    return false;
                SetVisible(robot.gameObject, false,
                    true, false);
                return true;
            }
            catch (Exception) { return false; }
        }

        internal static int HealGhostedRobots(string why)
        {
            int healed = 0;
            try
            {
                foreach (Robot robot in Resources
                             .FindObjectsOfTypeAll<Robot>())
                {
                    if (robot == null ||
                        robot.gameObject == null ||
                        robot.gameObject.scene.name == null)
                        continue;
                    if (HealIllegalAiState(robot, why))
                        healed++;
                    if (HealGhostedRobot(robot, why))
                        healed++;
                }
                if (healed > 0)
                    Debug.Log(kTag + " ghost heal (" + why +
                        "): " + healed +
                        " ghosted robot(s) re-inerted.");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ghost heal failed (" +
                    why + ", fail open): " + ex.Message);
            }
            return healed;
        }
        private static List<Retry> s_retries = new List<Retry>();
        internal static int DoorRevision;
        // L3 completion class poll state.
        private static float s_pollTimer;
        // Dec 29 2026 swept proximity: previous poll
        // player pos, so a fast transit (wind chute
        // 27 m/s x 0.3 s poll = 8.1 m step) cannot
        // jump clean over a 3.5 m trigger sphere
        // (L6 BossMovieCollider script23 never fired
        // on Jason's ABD9FADE flight; at the old
        // 6 m/s terminal the point sample caught it).
        private static Vector3 s_prevPollPos;
        private static bool s_hasPrevPollPos;
        // aFailLevel presentation window (Dec 26 2026):
        // Now() time at which the same-level restart
        // fires, -1 = none pending. The MISSION FAILED
        // HUD gets read time before ReloadLevel; the
        // fail latch already blocks every success
        // presentation in the window.
        private static float s_failReloadAt = -1f;
        private const float kFailPresentSeconds = 3f;
        private static HashSet<int> s_intervalLogged =
            new HashSet<int>();
        private class RobotBinding
        {
            public int Root;
            public string Name;
            public Vector3 Pos;
            public Robot Bot;
            public string Gname;
            public bool ObservedAlive;
            public bool Dead;
        }
        // Dallas position clipboard (Dec 22 2026 superthief
        // intro): aStoreObjectInPositionClipboard records the
        // target's placed pos; aMoveObjectToPositionClipboard
        // teleports its target there. Was recorded-only, so
        // the intro thief never arrived at the upload nodes.
        private static Vector3 s_clipboardPos;
        private static bool s_hasClipboardPos;
        // Per-batch clipboard (Dec 24 trains): concurrent
        // timer roots must not share one global clipboard.
        private class ClipboardVal
        {
            public Vector3 Pos;
            public Quaternion Rot;
            public bool HasRot;
        }
        private static readonly Dictionary<int, ClipboardVal>
            s_clipboardByBatch =
                new Dictionary<int, ClipboardVal>();
        private static void StoreClipboard(
            ScriptStateCore.Pending pending, Vector3 pos,
            Quaternion rot, bool hasRot)
        {
            s_clipboardPos = pos;
            s_hasClipboardPos = true;
            if (pending != null)
                s_clipboardByBatch[pending.Batch] =
                    new ClipboardVal
                    { Pos = pos, Rot = rot, HasRot = hasRot };
        }
        private static bool LoadClipboard(
            ScriptStateCore.Pending pending, out Vector3 pos,
            out Quaternion rot, out bool hasRot)
        {
            ClipboardVal v;
            if (pending != null &&
                s_clipboardByBatch.TryGetValue(
                    pending.Batch, out v))
            {
                pos = v.Pos; rot = v.Rot;
                hasRot = v.HasRot;
                return true;
            }
            pos = s_clipboardPos;
            rot = Quaternion.identity;
            hasRot = false;
            return s_hasClipboardPos;
        }
        // Spark emitters (Dec 23 2026 effects consumer):
        // key target name|pos -> live ParticleSystem +
        // expiry (Time.time; 99999 s Dallas duration is
        // effectively forever). Re-sparking a target
        // replaces rate/duration on the same emitter.
        private class SparkEmitter
        {
            public GameObject Go;
            public ParticleSystem Ps;
            public float Until;
        }
        private static readonly Dictionary<string,
            SparkEmitter> s_sparks =
            new Dictionary<string, SparkEmitter>();
        private static List<RobotBinding> s_robotBindings =
            new List<RobotBinding>();
        // Dec 26 2026 guard atoms: live-entity bindings
        // for guard objects (name -> GO), queued level-
        // goal dispatches (EVT_LEVEL_GOAL_COMPLETE), and
        // the LOS layer mask (stock robot LOS precedent).
        private static readonly Dictionary<string, GameObject>
            s_guardBindings =
                new Dictionary<string, GameObject>();
        // Dec 29 2026 triage (82 ms/tick): object_in_room
        // guards had no dedup and no negative cache --
        // L6 carries 96 such guards over 4 names at 1 pos
        // each, and every unbound guard ran 3 scene scans
        // (Destroyable/Robot/Item Nearest) on every
        // ApplyDue tick (10 Hz) plus PollRoots. Dedup by
        // name+placed-pos per feed and negative-cache a
        // miss for 1 s: worst case 4 names x 3 scans x
        // 1/s instead of 96 x 3 x 10/s. A bound object
        // still feeds its live pos every tick.
        internal const float kGuardNegativeSeconds = 1f;
        private static readonly Dictionary<string, float>
            s_guardNegativeUntil =
                new Dictionary<string, float>();
        internal static string GuardDedupKey(string name,
            Vector3 pos)
        {
            return name + "|" +
                pos.x.ToString("0.0") + "," +
                pos.y.ToString("0.0") + "," +
                pos.z.ToString("0.0");
        }
        internal static bool GuardRetryDue(float until,
            float now)
        {
            return now >= until;
        }
        private static readonly List<KeyValuePair<int, string>>
            s_pendingLevelGoals =
                new List<KeyValuePair<int, string>>();
        private const int kLosMask = 67256320;
        // Original hp captured before invulnerable so
        // vulnerable restores the real value (Dec 26
        // 2026 object-state all target kinds).
        private static readonly Dictionary<int, float>
            s_origHp = new Dictionary<int, float>();

        private static void SetEventContext(int objType,
            int parentType, string identity)
        {
            if (s_store == null) return;
            s_store.EventObjType = objType;
            s_store.EventParentType = parentType;
            s_store.EventIdentity = identity;
        }
        private static void ClearEventContext()
        {
            SetEventContext(-1, -1, null);
        }
        private static bool LosClear(Vector3 from, Vector3 to)
        {
            try
            {
                return !Physics.Linecast(from, to, kLosMask,
                    QueryTriggerInteraction.Ignore);
            }
            catch (Exception)
            {
                return false;
            }
        }
        // Unity guard feed (Dec 26 2026): can_see LOS keys
        // + guard-object live positions, refreshed before
        // guard evaluation. FOV facing is NOT modelled
        // (observer orientation is not carried in the
        // sidecar; LOS + Dallas distance only) -- named
        // earmark, flight verdict owed.
        private static void UpdateGuardFeeds()
        {
            if (s_store == null || s_actions == null)
                return;
            UpdatePlayerPos();
            if (!s_store.HasPlayerPos)
                return;
            Vector3 player = new Vector3(
                s_store.PlayerPos[0], s_store.PlayerPos[1],
                s_store.PlayerPos[2]);
            s_store.CanSeeKeys.Clear();
            var seen = new HashSet<string>();
            var seenRoom = new HashSet<string>();
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     s_actions)
            {
                if (a.GuardConditions == null)
                    continue;
                foreach (D3Sidecar.GuardConditionRecord c in
                         a.GuardConditions)
                {
                    if (c.Kind == "can_see_player" ||
                        c.Kind == "can_see_obj")
                    {
                        string key =
                            ScriptStateCore.CanSeeKey(c);
                        if (!seen.Add(key) || !c.HasPos)
                            continue;
                        Vector3 obs = c.Pos;
                        GameObject bound;
                        if (c.Name != null &&
                            s_guardBindings.TryGetValue(
                                c.Name, out bound) &&
                            bound != null)
                            obs = bound.transform.position;
                        Vector3 target = player;
                        if (c.Kind == "can_see_obj" &&
                            c.Bounds != null &&
                            c.Bounds.Length > 5 &&
                            c.Bounds[5] != 0f)
                            target = new Vector3(
                                c.Bounds[2], c.Bounds[3],
                                c.Bounds[4]);
                        float dist = c.Bounds != null &&
                            c.Bounds.Length > 1
                            ? c.Bounds[1] : 0f;
                        if ((dist <= 0f ||
                             Vector3.Distance(obs, target) <=
                                 dist) &&
                            LosClear(obs, target))
                            s_store.CanSeeKeys.Add(key);
                    }
                    else if (c.Kind == "object_in_room" &&
                             c.Name != null && c.HasPos &&
                             (s_store.HeldNames.Contains(
                                  c.Name) ||
                              !s_store.Inventory.Contains(
                                  c.Name)) &&
                             seenRoom.Add(GuardDedupKey(
                                 c.Name, c.Pos)))
                    {
                        // Held-placement (Dec 27 2026):
                        // identity bind only, live pos
                        // even while held (staged at
                        // ObjectMoveCamera, in no
                        // pedestal). Nearest-at-placed-pos
                        // bound the wrong entity / nothing
                        // after stock destroy-on-grant.
                        string roomKey = GuardDedupKey(
                            c.Name, c.Pos);
                        GameObject go = null;
                        // Held names keep the held-object
                        // identity path (clone swaps);
                        // BindHeldObject is a dict hit
                        // once bound, scan only on miss.
                        bool bound = !s_store.HeldNames
                                .Contains(c.Name) &&
                            s_guardBindings.TryGetValue(
                                c.Name, out go) &&
                            go != null;
                        if (!bound)
                        {
                            float negUntil;
                            bool negCached =
                                s_guardNegativeUntil
                                    .TryGetValue(roomKey,
                                        out negUntil) &&
                                !GuardRetryDue(negUntil,
                                    Now());
                            if (!negCached)
                            {
                                go = s_store.HeldNames
                                        .Contains(c.Name)
                                    ? BindHeldObject(c.Name)
                                    : BindGuardObject(c.Pos);
                                if (go != null)
                                {
                                    s_guardBindings[c.Name] =
                                        go;
                                    s_guardNegativeUntil
                                        .Remove(roomKey);
                                }
                                else
                                    s_guardNegativeUntil[
                                        roomKey] = Now() +
                                        kGuardNegativeSeconds;
                            }
                        }
                        if (go != null)
                        {
                            Vector3 gp =
                                go.transform.position;
                            s_store.ObjectLivePos[c.Name] =
                                new float[] { gp.x, gp.y,
                                              gp.z };
                        }
                    }
                }
            }
        }
        private static GameObject BindGuardObject(Vector3 pos)
        {
            Destroyable d = Nearest<Destroyable>(pos, 4f);
            if (d != null) return d.gameObject;
            Robot r = Nearest<Robot>(pos, 4f);
            if (r != null) return r.gameObject;
            Item it = Nearest<Item>(pos, 4f);
            if (it != null) return it.gameObject;
            return null;
        }
        // EVT_LEVEL_GOAL_COMPLETE dispatch queue: goal
        // completion can happen inside ApplyDue (script
        // goal_complete op), so dispatch drains in the
        // driver tick, never nested in the apply loop.
        internal static void OnLevelGoalComplete(int index,
            string title)
        {
            if (s_store == null)
                return;
            s_pendingLevelGoals.Add(
                new KeyValuePair<int, string>(index, title));
        }
        private static void DrainLevelGoals()
        {
            if (s_store == null ||
                s_pendingLevelGoals.Count == 0)
                return;
            var pending = new List<KeyValuePair<int, string>>(
                s_pendingLevelGoals);
            s_pendingLevelGoals.Clear();
            foreach (KeyValuePair<int, string> kv in pending)
            {
                s_store.LevelGoalIndex = kv.Key;
                s_store.LevelGoalTitle = kv.Value;
                SetEventContext(-1, -1, null);
                var roots = new HashSet<int>();
                foreach (D3Sidecar.ScriptStateActionRecord a in
                         s_actions)
                    if (a.ConsumerActive &&
                        a.Route == "level_goal_complete")
                        roots.Add(a.RootScript);
                try
                {
                    foreach (int root in roots)
                    {
                        UpdatePlayerPos();
                        int n = ScriptStateCore.ScheduleRoot(
                            s_store, s_actions, root, Now(),
                            false, true);
                        if (n > 0)
                            Debug.Log(kTag +
                                " level-goal-complete root " +
                                root + " goal " + kv.Key +
                                " fired; " + n +
                                " action(s) scheduled.");
                    }
                }
                finally
                {
                    s_store.LevelGoalIndex = -1;
                    s_store.LevelGoalTitle = null;
                }
                ApplyDue();
            }
        }
        // Goal-complete dispatch for bespoke/objective
        // actors (VatChain, RescueChain, objective-driver
        // robots): same roots/guards as vehicle dispatch.
        internal static void OnGoalCompleteExternal(int gid,
            string identity, int objType)
        {
            if (s_store == null) return;
            s_store.GoalUid = gid;
            SetEventContext(objType, -1, identity);
            var roots = new HashSet<int>();
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     s_actions)
                if (a.ConsumerActive &&
                    a.Route == "goal_complete")
                    roots.Add(a.RootScript);
            try
            {
                foreach (int root in roots)
                {
                    UpdatePlayerPos();
                    int n = ScriptStateCore.ScheduleRoot(
                        s_store, s_actions, root, Now(), false,
                        true);
                    if (n > 0)
                        Debug.Log(kTag +
                            " goal-complete root " + root +
                            " gid " + gid + " (" + identity +
                            ") fired; " + n +
                            " action(s) scheduled.");
                }
                ApplyDue();
            }
            finally
            {
                s_store.GoalUid = -1;
                ClearEventContext();
            }
        }

        private static float Now()
        {
            return Time.time - s_startTime;
        }

        internal static float NowExternal() { return Now(); }

        // Two-track music store access (Dec 26 2026): D3Music
        // driver syncs region/combat from the store (save/load
        // restore truth) and writes combat transitions back so
        // the next save carries them.
        internal static bool MusicState(out int region,
            out bool combat)
        {
            region = -1;
            combat = false;
            if (s_store == null)
                return false;
            region = s_store.MusicRegion;
            combat = s_store.MusicCombat;
            return true;
        }

        internal static void SetMusicCombat(bool combat)
        {
            if (s_store != null)
                s_store.MusicCombat = combat;
        }
        internal static ScriptStateCore.Store StoreExternal()
        {
            return s_store;
        }

        // Face-swap stage guard evaluation against the live
        // store (Dec 15 2026). No store (no script_state
        // section) reads every var/flag as 0, matching D3
        // level-start state.
        internal static bool GuardConditionsPass(
            List<D3Sidecar.GuardConditionRecord> conditions)
        {
            UpdatePlayerPos();
            return ScriptStateCore.ConditionsPass(
                s_store ?? new ScriptStateCore.Store(), conditions);
        }

        // Feed the core the live player position for
        // event_in_room guards. Fail-open: no ship yet leaves
        // HasPlayerPos false and those guards fail closed.
        private static void UpdatePlayerPos()
        {
            if (s_store == null)
                return;
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null)
                    return;
                Vector3 pos = ship.transform.position;
                s_store.PlayerPos =
                    new float[] { pos.x, pos.y, pos.z };
                s_store.HasPlayerPos = true;
                s_store.PlayerOnTerrain =
                    TerrainReverb.IsOutside(pos);
                // Dec 28 unit4 L13 count feed.
                s_store.ObjCounts =
                    BotWeapons.CountLiveByGname();
                s_store.ObjCountsFed = true;
                // Player shields for qObjShields(it_handle)
                // guards (L12 repair ship): reflect the
                // stock armor field, fail-open to last.
                try
                {
                    FieldInfo af = ship.GetType().GetField(
                        "m_armor");
                    if (af != null)
                        s_store.PlayerShields =
                            (float)af.GetValue(ship);
                }
                catch (Exception) { }
            }
            catch (Exception)
            {
                // Player pos unavailable this tick; keep last.
            }
        }

        internal static void StartLevel()
        {
            // New level instance: its first end-level
            // action may start the stock exit sequence
            // (Dec 23 2026 level-skip latch; reset before
            // any root fires below).
            LevelSessionCore.ResetExit();
            LevelSessionCore.ResetFail();
            s_failReloadAt = -1f;
            V2RestoreThisLevel = false;
            s_hasObjectiveData = false;
            // Dec 26 recorded-state clears: stale
            // matcen ON/OFF from a previous level
            // instance must never leak into a fresh
            // start or an earlier save. Clear BEFORE
            // level-start roots fire / restore reapplies
            // (both re-record from Dallas/store truth).
            try { D3Vehicles.ClearRecordedStates(); }
            catch (Exception) { }
            try { MatcenD3Consumer.ClearRecordedStates(); }
            catch (Exception) { }
            try { ForcefieldGates.ClearPendingRecorded(); }
            catch (Exception) { }
            try
            {
                ForcefieldGates
                    .ClearPendingPortalRenders();
            }
            catch (Exception) { }
            DoorRevision++;
            ScriptSounds.Reset();
            s_store = null;
            s_actions =
                new List<D3Sidecar.ScriptStateActionRecord>();
            s_firedRoots = new HashSet<int>();
            s_retries = new List<Retry>();
            s_pollTimer = 0f;
            s_hasPrevPollPos = false;
            // Wind state/visuals are per-level; s_winds
            // was never cleared (bounds check masked
            // the force leak, visuals would show in
            // the wrong level).
            foreach (RoomWind w in s_winds)
                if (w.Visual != null)
                    UnityEngine.Object.Destroy(w.Visual);
            s_winds.Clear();
            s_ghostedItems.Clear();
            s_heldObjects.Clear();
            s_suppressedUseRoots.Clear();
            ClearRobotObjectives();
            s_guardBindings.Clear();
            s_guardNegativeUntil.Clear();
            s_observedFiredIds.Clear();
            s_observeTriggers = null;
            s_observeScripts = null;
            s_pendingLevelGoals.Clear();
            foreach (SparkEmitter em in s_sparks.Values)
                if (em.Go != null)
                    UnityEngine.Object.Destroy(em.Go);
            s_sparks.Clear();
            s_hasClipboardPos = false;
            s_intervalLogged = new HashSet<int>();
            s_robotBindings = new List<RobotBinding>();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.ScriptStateActions.Count == 0)
            {
                Debug.Log(kTag + " no bound sidecar script_state; " +
                    "script-state consumer OFF.");
                return;
            }
            s_actions = data.ScriptStateActions;
            SwitchGraft.MarkPlayAnimPhysical(data);
            s_store = new ScriptStateCore.Store();
            // Dec 27 2026: qGetDifficulty() guards/expressions
            // read store.Difficulty, which nothing ever set
            // (stuck at the Rookie default). D3 ladder 0..4;
            // Overload Insane+ (5) clamps to Insane.
            s_store.Difficulty = D3Difficulty.MapLevel(
                D3Difficulty.CurrentDifficulty());
            ScriptStateCore.InitHeldPlacement(s_store,
                s_actions);
            s_startTime = Time.time;
            // Save-state v2: a pending D3State restore owns
            // script state exactly -- no DF_LOCKED re-lock,
            // no EVT_LEVELSTART re-fire, no fired-root
            // re-derivation (Dec 22 Antigravity report:
            // script 0/3 re-fired on every save load).
            D3SaveState.ClearStalePending(data.LevelTag);
            bool v2Restore =
                D3SaveState.HasPendingRestore(data.LevelTag);
            V2RestoreThisLevel = v2Restore;
            s_hasObjectiveData = ComputeHasObjectiveData();
            int active = 0;
            var roots = new HashSet<int>();
            foreach (D3Sidecar.ScriptStateActionRecord a in s_actions)
                if (a.ConsumerActive ||
                    ScriptStateCore.IsDoorOp(a))
                {
                    active++;
                    roots.Add(a.RootScript);
                }
            Debug.Log(kTag + " " + active + "/" + s_actions.Count +
                " action(s) consumer_active across " + roots.Count +
                " root script(s).");
            // DF_LOCKED initial door state (Dec 18 2026 L3
            // RadioDoor): native doors the D3 doorway marks
            // locked start LOCKED; script door_lock actions
            // unlock them. Key-locked doors (LEVELn) keep
            // stock key behaviour. Save/load re-derives the
            // same way; a door unlocked before a save
            // re-locks on load until its switch root
            // restore-fires (named limitation).
            foreach (D3Sidecar.DoorRecord door in data.Doors)
            {
                if (v2Restore)
                    break;
                if (!door.InitialLocked ||
                    !(door.Lock == null || door.Lock == "NONE"))
                    continue;
                DoorBase sceneDoor = Nearest<DoorBase>(
                    door.Pos, kTargetRadius);
                if (sceneDoor == null)
                {
                    Debug.Log(kTag + " initial-locked door at " +
                        door.Pos + " has no scene DoorBase; " +
                        "left stock.");
                    continue;
                }
                PropertyInfo prop = sceneDoor.GetType()
                    .GetProperty("LockType");
                FieldInfo field = prop == null
                    ? sceneDoor.GetType().GetField("LockType")
                    : null;
                Type lockType = prop != null
                    ? prop.PropertyType
                    : field != null ? field.FieldType : null;
                if (lockType == null || !lockType.IsEnum)
                    continue;
                object value = Enum.Parse(lockType, "LOCKED");
                if (prop != null)
                    prop.SetValue(sceneDoor, value, null);
                else
                    field.SetValue(sceneDoor, value);
                Debug.Log(kTag + " door at " + door.Pos +
                    " initial LOCKED (DF_LOCKED).");
            }
            // Reactor/building entities + shields seed
            // BEFORE any root fires (Dec 24 2026 slice):
            // display init reads initial shields, threshold
            // guards must never see the alive sentinel.
            try { D3Reactors.StartLevel(s_store, v2Restore); }
            catch (Exception ex)
            {
                Debug.Log(kTag + " reactor start failed " +
                    "(fail open): " + ex.Message);
            }
            // Scripted vehicle actors (Dec 29 boss-end):
            // untyped Dallas locomotion/cinematic targets
            // (omit-as-vehicle gnames) get a real graft
            // entity at their placed pos so follow-path
            // goal_uid chains can fire. Typed ENEMY/
            // BUILDING targets keep their consumers.
            try
            {
                var ensured = new HashSet<string>();
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in s_actions)
                {
                    if ((a.Op != "ai_follow_path_simple" &&
                         a.Op != "ai_follow_path" &&
                         a.Op != "cinematic") ||
                        a.TargetKind != "object" ||
                        a.TargetType != null ||
                        a.TargetName == null ||
                        !a.HasTargetPos ||
                        !ensured.Add(a.TargetName))
                        continue;
                    D3Reactors.EnsureScriptedActor(
                        a.TargetName, a.TargetGname,
                        a.TargetPos);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " scripted actor ensure " +
                    "failed (fail open): " + ex.Message);
            }
            // EVT_CREATED roots fire now (Dec 23 2026 L4
            // upload): placed objects are created at level
            // load, so their INIT scripts run before
            // level-start -- ghosting spark-emitter globes,
            // saving child handles, arming vars. Never on
            // a v2 save-load restore (store carries it);
            // spark emitters re-arm below instead.
            if (!v2Restore)
                foreach (int root in ScriptStateCore
                             .CreatedRoots(s_actions))
                {
                    Debug.Log(kTag + " EVT_CREATED root " +
                        root + " firing at level start.");
                    FireRoot(root, false);
                }
            // Level-start roots fire now (never on a v2
            // save-load restore).
            foreach (int root in roots)
            {
                if (v2Restore)
                    break;
                bool levelStart = false;
                foreach (D3Sidecar.ScriptStateActionRecord a in
                         s_actions)
                    if (a.RootScript == root &&
                        a.Route == "level_start")
                        levelStart = true;
                if (levelStart)
                    FireRoot(root, false);
            }
            if (v2Restore)
            {
                RestoreStateJson(D3SaveState
                    .PendingSection("script_state"));
                // Save during a Dallas cinematic: re-arm
                // its movie_end chain at the saved due
                // time (past due fires immediately).
                if (s_store != null)
                    foreach (KeyValuePair<int, float> kv in
                             new Dictionary<int, float>(
                                 s_store.MovieEndPending))
                    {
                        int mn = ScriptStateCore
                            .ScheduleMovieEndRoot(s_store,
                                s_actions, kv.Key,
                                Math.Max(Now(), kv.Value),
                                false);
                        if (mn > 0)
                            Debug.Log(kTag +
                                " movie_end root " + kv.Key +
                                " re-armed from save (" + mn +
                                " action(s)).");
                    }
                if (s_store != null)
                {
                    // Any v2 save is past the intro movie:
                    // the next player cinematic is a
                    // subsequent one (old saves carry no
                    // playermovies line).
                    if (s_store.PlayerMoviesSeen < 1)
                        s_store.PlayerMoviesSeen = 1;
                    foreach (KeyValuePair<int, float> kv in
                             new Dictionary<int, float>(
                                 s_store
                                     .PlayerMovieEndPending))
                    {
                        int pn = ScriptStateCore
                            .SchedulePlayerMovieEndRoot(
                                s_store, s_actions, kv.Key,
                                Math.Max(Now(), kv.Value));
                        if (pn > 0)
                            Debug.Log(kTag +
                                " EVT_PLAYER_MOVIE_END root " +
                                kv.Key +
                                " re-armed from save (" + pn +
                                " action(s)).");
                    }
                    // Missed movie-end heal (Dec 27 2026
                    // L5 slot-3 save): exit movie already
                    // ran on the broken build; end_level
                    // root guard passes in restored store.
                    UpdatePlayerPos();
                    foreach (int root in ScriptStateCore
                        .MissedPlayerMovieEndEndLevelRoots(
                            s_store, s_actions))
                    {
                        int hn = ScriptStateCore
                            .SchedulePlayerMovieEndRoot(
                                s_store, s_actions, root,
                                Now());
                        if (hn > 0)
                            Debug.Log(kTag +
                                " EVT_PLAYER_MOVIE_END root " +
                                root + " end_level guard" +
                                " passes on restore; missed" +
                                " movie-end healed (" + hn +
                                " action(s) due now).");
                    }
                }
                Debug.Log(kTag + " D3State v2 restore: " +
                    "EVT_LEVELSTART suppressed, exact " +
                    "Dallas store restored.");
                // Spark emitters are physical-only state:
                // re-arm EVT_CREATED spark ops at full
                // Dallas duration (corner emitters run
                // 99999 s; a mid-upload save loses the
                // timed sparks, named limitation like
                // spewer toggles). Ghost state itself
                // re-applies from the restored store.
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in s_actions)
                    if (a.RootEvent == "EVT_CREATED" &&
                        a.Op == "spark" && a.ConsumerActive &&
                        a.PhysicalActive)
                        ApplyPhysical(a, Vector3.zero, false);
            }
            else
            {
                // Save/load restore: roots whose
                // trigger/switch the loaded level already
                // shows fired catch up now.
                RestoreFiredRoots();
            }
            BindRobotDestroyRoots();
            if (v2Restore)
            {
                ApplyDeadRobotRoots();
                try
                {
                    D3Reactors.SyncFromStore(s_store, Now());
                }
                catch (Exception) { }
            }
            ApplyDue();
            s_driver = new GameObject("ScriptStateDriver");
            s_driver.AddComponent<ScriptStateDriver>();
        }

        // External root firing (Dec 17 2026 Child C): a
        // scripted actor (VatChain capsule) is the Dallas
        // trigger actor, not the player, so no proximity route
        // can observe it. Fires the root's consumer-active
        // actions incl. delayed evacuation stages.
        internal static void FireRootExternal(int root)
        {
            if (s_store == null)
            {
                Debug.Log(kTag + " external root " + root +
                    " skipped: no store.");
                return;
            }
            s_firedRoots.Remove(root);
            FireRoot(root, false);
            ApplyDue();
        }

        // External root with a known event object (Dec 26
        // 2026: VatChain capsule is a type-11 clutter
        // object; script 28's qObjType guard reads it).
        internal static void FireRootExternal(int root,
            int objType, string identity)
        {
            if (s_store == null)
            {
                Debug.Log(kTag + " external root " + root +
                    " skipped: no store.");
                return;
            }
            SetEventContext(objType, -1, identity);
            try
            {
                s_firedRoots.Remove(root);
                FireRoot(root, false);
                ApplyDue();
            }
            finally
            {
                ClearEventContext();
            }
        }

        internal static bool GetFlagExternal(int index)
        {
            bool v;
            return s_store != null &&
                s_store.Flags.TryGetValue(index, out v) && v;
        }

        internal static void SetFlagExternal(int index, float value)
        {
            if (s_store == null)
                return;
            s_store.Flags[index] = value != 0f;
            Debug.Log(kTag + " external flag " + index + " = " +
                value + ".");
        }

        // Inventory feed from pickup grants (Dec 22 2026 L3:
        // the data cartridge is granted by D3PickupCoverage,
        // bypassing Dallas script 28's inv_add, so EVT_USE
        // root 48 never saw it in inventory, flag 9 never
        // set, DataTransferSwitch root 60 guard-held, and
        // the SuperThief intro never fired). Feeding the
        // Dallas object name lets the auto-use guard run.
        // Dec 30 Wave B: matcen enable consult for the
        // powerup producer (group/enable ops write the
        // store; absent = enabled, D3 default).
        internal static bool IsMatcenEnabled(string name)
        {
            if (s_store == null || name == null)
                return true;
            bool on;
            return !s_store.MatcenEnabled.TryGetValue(
                name, out on) || on;
        }

        // Dec 30 Wave B: room fuelcen consult (GuideBot
        // Find Energy / refill gating). Absent = on.
        internal static bool IsRoomFuelcenOn(
            string roomName, int roomNum)
        {
            if (s_store == null)
                return true;
            string state;
            if (roomNum >= 0 &&
                s_store.ObjectStates.TryGetValue(
                    "fuelcen#" + roomNum, out state))
                return state != "off";
            if (roomName == null)
                return true;
            return !s_store.ObjectStates.TryGetValue(
                "fuelcen:" + roomName, out state) ||
                state != "off";
        }

        internal static void AddInventoryExternal(string name)
        {
            if (s_store == null || name == null)
                return;
            if (!s_store.Inventory.Contains(name))
            {
                s_store.Inventory.Add(name);
                Debug.Log(kTag + " external inventory += " +
                    name + ".");
            }
        }

        // Dallas inventory snapshot for save identity
        // (Dec 22 2026 cartridge/thief slice): restored
        // inventory must re-arm EVT_USE roots after a
        // save/load, exactly as an in-session grant does.
        internal static string[] InventorySnapshot()
        {
            if (s_store == null)
                return new string[0];
            return s_store.Inventory.ToArray();
        }

        // Mission-item grant -> Dallas inventory-add /
        // EVT_USE arming, general (Dec 22 2026): every
        // mission spec, every level. The Dallas inv_add
        // target whose generic name matches the spec
        // (CartridgeThiefCore.MissionNameMatches), nearest
        // to the granted pickup record position, is the
        // object the player now holds: Original vs Final
        // Cartridge and DisruptorPowerup1-4 share a
        // generic and differ only by placed position, so
        // the old hardcoded "Original Cartridge" feed
        // armed the wrong chain when the ghosted Final
        // was grabbed early. Feeding the name arms
        // EVT_USE; firing the matching EVT_COLLIDE
        // inv_add root (guard-checked, never consuming a
        // guard-blocked root) runs its goal_enable /
        // goal_complete / inv_add actions at acquire
        // time -- Place enables on Acquire, not on a
        // proximity-poll race after the item is consumed.
        // Specs with no Dallas inv_add in this level
        // (virussample, rgcartridge, landpoint,
        // bypassconnector census) keep the mission flag
        // only and log so.
        internal static void OnMissionItemGranted(
            string specId, string[] keys, Vector3 grantPos,
            bool hasGrantPos, string why)
        {
            try
            {
                if (s_store == null || specId == null)
                    return;
                var cands =
                    new List<D3Sidecar
                        .ScriptStateActionRecord>();
                var dists = new List<float>();
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in s_actions)
                {
                    if (!a.ConsumerActive ||
                        (a.Op != "inv_add" &&
                         a.Op != "inv_add_named") ||
                        a.TargetName == null ||
                        !CartridgeThiefCore
                            .MissionNameMatches(specId, keys,
                                a.TargetGname))
                        continue;
                    // One candidate per Dallas object name:
                    // prefer its EVT_COLLIDE root (the
                    // acquire script) over EVT_USE repeats.
                    int existing = -1;
                    for (int i = 0; i < cands.Count; i++)
                        if (cands[i].TargetName ==
                            a.TargetName)
                            existing = i;
                    float d = hasGrantPos && a.HasTargetPos
                        ? Vector3.Distance(grantPos,
                            a.TargetPos)
                        : 0f;
                    if (existing >= 0)
                    {
                        if (cands[existing].RootEvent !=
                                "EVT_COLLIDE" &&
                            a.RootEvent == "EVT_COLLIDE")
                        {
                            cands[existing] = a;
                            dists[existing] = d;
                        }
                        continue;
                    }
                    cands.Add(a);
                    dists.Add(d);
                }
                if (cands.Count == 0)
                {
                    // No inv_add target: an EVT_USE root on
                    // the matching object is the inventory
                    // truth (Dec 23 2026 L4 dead centre --
                    // flag-only grant could never fire USE).
                    string useName = ScriptStateCore
                        .MissionUseRootName(s_actions, specId,
                            keys);
                    if (useName != null)
                    {
                        AddInventoryExternal(useName);
                        Debug.Log(kTag + " mission grant " +
                            specId + " (" + why + "): no " +
                            "Dallas inv_add target; EVT_USE " +
                            "root object '" + useName +
                            "' fed to Dallas inventory, " +
                            "use armed.");
                        return;
                    }
                    Debug.Log(kTag + " mission grant " +
                        specId + " (" + why + "): no Dallas " +
                        "inv_add target in this level; " +
                        "mission flag only.");
                    return;
                }
                int pick = CartridgeThiefCore
                    .ChooseNearestIndex(dists.ToArray());
                D3Sidecar.ScriptStateActionRecord chosen =
                    cands[pick];
                AddInventoryExternal(chosen.TargetName);
                Debug.Log(kTag + " mission grant " + specId +
                    " (" + why + ") -> Dallas inventory '" +
                    chosen.TargetName + "' (gname " +
                    chosen.TargetGname + ", root " +
                    chosen.RootScript + " " +
                    chosen.RootEvent + ", dist " +
                    dists[pick].ToString("0.0") +
                    "m); EVT_USE armed.");
                if (chosen.RootEvent == "EVT_COLLIDE" &&
                    !s_firedRoots.Contains(
                        chosen.RootScript) &&
                    ScriptStateCore.RootGuardPasses(s_store,
                        s_actions, chosen.RootScript))
                {
                    FireRoot(chosen.RootScript, false);
                    ApplyDue();
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " mission grant feed " +
                    "failed (fail open): " + ex.Message);
            }
        }

        // Save-load restore: re-feed persisted Dallas
        // inventory names and run their acquire roots
        // (guard-checked) so goal enables + EVT_USE
        // arming match the in-session grant path.
        internal static void RestoreDallasInventory(
            string[] names)
        {
            if (names == null)
                return;
            foreach (string name in names)
            {
                if (string.IsNullOrEmpty(name))
                    continue;
                AddInventoryExternal(name);
                // Security-key heal (Dec 24 2026 L1
                // key): restored Dallas inventory says
                // the key/pass was granted, but a fresh
                // level load puts the item back in the
                // world (and a pre-fix save may have it
                // ghost-hidden with no stock grant at
                // all). Re-assert the grant and remove
                // the item so HUD/door/pass consumers
                // agree; alreadyGranted keeps an
                // inv_add pass from double-counting the
                // unlock level the save already holds.
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in s_actions)
                {
                    if (!a.ConsumerActive ||
                        (a.Op != "inv_add" &&
                         a.Op != "give_key") ||
                        a.TargetName != name ||
                        !a.HasTargetPos)
                        continue;
                    Item keyItem = NearestSecurityKey(
                        a.TargetPos, kTargetRadius);
                    if (keyItem != null)
                        GrantSecurityKeyItem(a, keyItem,
                            true, "restore heal");
                    break;
                }
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in s_actions)
                {
                    if (!a.ConsumerActive ||
                        a.Op != "inv_add" ||
                        a.TargetName != name ||
                        a.RootEvent != "EVT_COLLIDE" ||
                        s_firedRoots.Contains(a.RootScript))
                        continue;
                    if (ScriptStateCore.RootGuardPasses(
                            s_store, s_actions,
                            a.RootScript))
                    {
                        Debug.Log(kTag +
                            " restored inventory '" + name +
                            "' firing acquire root " +
                            a.RootScript + ".");
                        FireRoot(a.RootScript, false);
                        ApplyDue();
                    }
                    break;
                }
            }
        }

        // Dallas state persistence (Dec 22 2026
        // cartridge/thief slice): flags + inventory +
        // fired roots ride D3Identity in the save. Without
        // it, save-after-Place + load reset flag 9, so
        // the DataTransferSwitch guard failed forever;
        // save-after-Acquire + load lost the cartridge
        // from Dallas inventory, so EVT_USE never armed.
        internal static void PersistSnapshot(
            out string[] inventory, out int[] trueFlags,
            out int[] firedRoots)
        {
            inventory = InventorySnapshot();
            var flags = new List<int>();
            if (s_store != null)
                foreach (KeyValuePair<int, bool> kv
                         in s_store.Flags)
                    if (kv.Value)
                        flags.Add(kv.Key);
            trueFlags = flags.ToArray();
            firedRoots = new List<int>(s_firedRoots)
                .ToArray();
        }

        internal static void RestorePersisted(
            string[] inventory, int[] trueFlags,
            int[] firedRoots)
        {
            try
            {
                if (s_store == null)
                    return;
                if (firedRoots != null)
                    foreach (int root in firedRoots)
                        s_firedRoots.Add(root);
                if (trueFlags != null)
                    foreach (int idx in trueFlags)
                        s_store.Flags[idx] = true;
                string flagList = "";
                if (trueFlags != null)
                    foreach (int idx in trueFlags)
                        flagList += idx + " ";
                Debug.Log(kTag + " restored Dallas state: " +
                    "flags=[" + flagList.Trim() +
                    "] firedRoots=" +
                    (firedRoots == null ? 0
                        : firedRoots.Length) +
                    " inventory=" +
                    (inventory == null ? 0
                        : inventory.Length) + ".");
                RestoreDallasInventory(inventory);
                HealSoftLockedUseRoots();
                HealEatenGoalOps();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Dallas restore failed " +
                    "(fail open): " + ex.Message);
            }
        }


        // ---- Save-state v2 (Dec 22 2026) ----

        internal static void MarkGhostedItem(Item item)
        {
            if (item != null)
                s_ghostedItems.Add(item.GetInstanceID());
        }

        internal static void SetVisibleExternal(
            GameObject go, bool visible,
            bool cloakedOnly = false)
        {
            if (go != null)
                SetVisible(go, visible, !visible &&
                    !cloakedOnly, cloakedOnly);
        }

        // Dallas custom name whose target sits at pos
        // (placed match for D3EntityTag tagging).
        internal static string CustomNameAt(Vector3 pos,
            string targetType)
        {
            string best = null;
            float bestDist = 1.5f;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     s_actions)
            {
                if (a.TargetName == null || !a.HasTargetPos)
                    continue;
                if (targetType != null &&
                    a.TargetType != null &&
                    a.TargetType != targetType)
                    continue;
                float d = Vector3.Distance(pos, a.TargetPos);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = a.TargetName;
                }
            }
            return best;
        }

        private static List<int> s_deadRobotRoots =
            new List<int>();

        private static void ApplyDeadRobotRoots()
        {
            foreach (RobotBinding bind in s_robotBindings)
                if (s_deadRobotRoots.Contains(bind.Root))
                {
                    bind.Dead = true;
                    s_firedRoots.Add(bind.Root);
                }
        }

        internal static JObject SnapshotStateJson()
        {
            var o = new JObject();
            try
            {
                if (s_store == null)
                    return o;
                // Dec 26: forcefield gate truth rides
                // store_text (additive ffgate lines).
                try
                {
                    foreach (KeyValuePair<string, string>
                                 kv in ForcefieldGates
                                     .ExportRecorded())
                        s_store.ForcefieldStates[kv.Key] =
                            kv.Value;
                }
                catch (Exception) { }
                o["store_text"] =
                    ScriptStateCore.Serialize(s_store, Now());
                // Timers/pendings as remaining seconds so
                // the absolute Now() epoch never leaks.
                var timers = new JArray();
                foreach (KeyValuePair<int, float> kv in
                         s_store.ArmedTimers)
                {
                    var e = new JObject();
                    e["id"] = kv.Key;
                    e["remaining_s"] =
                        Math.Max(0f, kv.Value - Now());
                    timers.Add(e);
                }
                o["armed_timers"] = timers;
                var pend = new JArray();
                foreach (ScriptStateCore.Pending p in
                         s_store.PendingList)
                {
                    if (p.Action == null) continue;
                    var e = new JObject();
                    // Dec 24 L5 mid-timer save identity:
                    // root+script+op+target cannot tell
                    // duplicate actions apart (720 s
                    // goal_enable x5 target=null all
                    // restored as the first one). Carry
                    // the exact action index, batch
                    // grouping (guard else-if chains)
                    // and event position.
                    e["action_index"] =
                        s_actions.IndexOf(p.Action);
                    e["batch"] = p.Batch;
                    if (p.HasEventPos)
                        e["event_pos"] = new JArray(
                            p.EventPos.x, p.EventPos.y,
                            p.EventPos.z);
                    e["root"] = p.Action.RootScript;
                    e["script"] = p.Action.Script;
                    e["op"] = p.Action.Op;
                    e["target"] = p.Action.TargetName;
                    e["at_s"] = p.Action.AtS;
                    e["remaining_s"] =
                        Math.Max(0f, p.Due - Now());
                    pend.Add(e);
                }
                o["pending_actions"] = pend;
                o["fired_roots"] = new JArray(
                    new List<int>(s_firedRoots).ToArray());
                var dead = new JArray();
                foreach (RobotBinding bind in s_robotBindings)
                    if (bind.Dead)
                        dead.Add(bind.Root);
                o["dead_robot_roots"] = dead;
                if (s_hasClipboardPos)
                    o["clipboard_pos"] = new JArray(
                        s_clipboardPos.x, s_clipboardPos.y,
                        s_clipboardPos.z);
                o["robot_objectives"] =
                    SnapshotRobotObjectives();
                // Human-readable mirrors (report schema).
                var inv = new JArray();
                foreach (string s in s_store.Inventory)
                    inv.Add(s);
                o["inventory"] = inv;
                var flags = new JObject();
                foreach (KeyValuePair<int, bool> kv in
                         s_store.Flags)
                    flags[kv.Key.ToString()] = kv.Value;
                o["flags"] = flags;
                var objStates = new JObject();
                foreach (KeyValuePair<string, string> kv in
                         s_store.ObjectStates)
                    objStates[kv.Key] = kv.Value;
                o["obj_states"] = objStates;
                var doorLocked = new JObject();
                foreach (KeyValuePair<string, bool> kv in
                         s_store.DoorLocked)
                    doorLocked[kv.Key] = kv.Value;
                o["door_locked"] = doorLocked;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " snapshot state failed: " +
                    ex.Message);
            }
            return o;
        }

        internal static void RestoreStateJson(JObject o)
        {
            try
            {
                if (o == null || s_store == null)
                    return;
                string text = o["store_text"] == null
                    ? null : o["store_text"].ToString();
                if (!string.IsNullOrEmpty(text))
                {
                    ScriptStateCore.Store restored =
                        ScriptStateCore.Restore(text);
                    // Preserve live player-pos wiring.
                    restored.PlayerPos = s_store.PlayerPos;
                    restored.HasPlayerPos =
                        s_store.HasPlayerPos;
                    restored.PlayerOnTerrain =
                        s_store.PlayerOnTerrain;
                    s_store = restored;
                    // Dec 29 2026: chaincancel lines carry
                    // remaining seconds; rebase to Now() epoch
                    // like restored pendings.
                    foreach (string ck in new List<string>(
                                 s_store.ChainCancelAfter.Keys))
                        s_store.ChainCancelAfter[ck] += Now();
                    ScriptStateCore.InitHeldPlacement(
                        s_store, s_actions);
                }
                s_store.ArmedTimers.Clear();
                JArray timers = o["armed_timers"] as JArray;
                if (timers != null)
                    foreach (JToken t in timers)
                    {
                        JObject e = t as JObject;
                        if (e == null) continue;
                        int id = e["id"].Value<int>();
                        float rem =
                            e["remaining_s"].Value<float>();
                        s_store.ArmedTimers[id] =
                            Now() + Math.Max(0f, rem);
                    }
                s_store.PendingList.Clear();
                s_store.GuardCache.Clear();
                JArray pend =
                    o["pending_actions"] as JArray;
                int pendRestored = 0;
                var batchMap = new Dictionary<int, int>();
                var legacyUsed =
                    new HashSet<D3Sidecar
                        .ScriptStateActionRecord>();
                if (pend != null)
                    foreach (JToken t in pend)
                    {
                        JObject e = t as JObject;
                        if (e == null) continue;
                        float rem =
                            e["remaining_s"].Value<float>();
                        int batch = s_store.NextBatch++;
                        if (e["batch"] != null)
                        {
                            int oldBatch =
                                e["batch"].Value<int>();
                            if (!batchMap.TryGetValue(
                                    oldBatch, out batch))
                            {
                                batch = s_store.NextBatch++;
                                batchMap[oldBatch] = batch;
                            }
                        }
                        Vector3 evPos = Vector3.zero;
                        bool hasEvPos = false;
                        JArray evArr = e["event_pos"] as JArray;
                        if (evArr != null && evArr.Count >= 3)
                        {
                            evPos = new Vector3(
                                evArr[0].Value<float>(),
                                evArr[1].Value<float>(),
                                evArr[2].Value<float>());
                            hasEvPos = true;
                        }
                        D3Sidecar.ScriptStateActionRecord
                            chosen = null;
                        if (e["action_index"] != null)
                        {
                            int ai =
                                e["action_index"].Value<int>();
                            if (ai >= 0 && ai < s_actions.Count)
                                chosen = s_actions[ai];
                        }
                        if (chosen == null)
                        {
                            // Legacy save (no index): match
                            // root+script+op+target+at_s,
                            // consuming duplicates in
                            // sidecar order so goal_enable
                            // x5 restores five distinct
                            // actions, not the first five
                            // times.
                            int root = e["root"].Value<int>();
                            int script =
                                e["script"].Value<int>();
                            string op = e["op"] == null
                                ? null : e["op"].ToString();
                            string target =
                                e["target"] == null
                                ? null
                                : e["target"].ToString();
                            float atS = e["at_s"] == null
                                ? -1f
                                : e["at_s"].Value<float>();
                            foreach (D3Sidecar
                                     .ScriptStateActionRecord a
                                     in s_actions)
                            {
                                if (a.RootScript != root ||
                                    a.Script != script ||
                                    a.Op != op ||
                                    a.TargetName != target ||
                                    legacyUsed.Contains(a))
                                    continue;
                                if (atS >= 0f &&
                                    Math.Abs(a.AtS - atS) >
                                        0.01f)
                                    continue;
                                chosen = a;
                                legacyUsed.Add(a);
                                break;
                            }
                        }
                        if (chosen == null)
                            continue;
                        s_store.PendingList.Add(
                            new ScriptStateCore.Pending
                            {
                                Action = chosen,
                                Due = Now() +
                                    Math.Max(0f, rem),
                                Seq = s_store.NextSeq++,
                                Batch = batch,
                                EventPos = evPos,
                                HasEventPos = hasEvPos,
                            });
                        pendRestored++;
                    }
                // Dec 29 2026: counted-block keys carry the
                // pre-save batch id; remap through the pending
                // batch map so a partially-applied flattened
                // block is not counted twice after load.
                if (batchMap.Count > 0 &&
                    s_store.CountedBlocks.Count > 0)
                {
                    var remapped = new HashSet<string>();
                    foreach (string cb in
                             s_store.CountedBlocks)
                    {
                        int bar = cb.IndexOf('|');
                        int oldB;
                        if (bar > 0 && int.TryParse(
                                cb.Substring(0, bar),
                                out oldB) &&
                            batchMap.ContainsKey(oldB))
                            remapped.Add(batchMap[oldB] +
                                cb.Substring(bar));
                        else
                            remapped.Add(cb);
                    }
                    s_store.CountedBlocks = remapped;
                }
                JArray fired = o["fired_roots"] as JArray;
                if (fired != null)
                    foreach (JToken t in fired)
                        s_firedRoots.Add(t.Value<int>());
                s_deadRobotRoots = new List<int>();
                JArray dead =
                    o["dead_robot_roots"] as JArray;
                if (dead != null)
                    foreach (JToken t in dead)
                        s_deadRobotRoots.Add(t.Value<int>());
                ApplyDeadRobotRoots();
                JArray clip = o["clipboard_pos"] as JArray;
                if (clip != null && clip.Count >= 3)
                {
                    s_clipboardPos = new Vector3(
                        clip[0].Value<float>(),
                        clip[1].Value<float>(),
                        clip[2].Value<float>());
                    s_hasClipboardPos = true;
                }
                // Physical re-apply: ghost/cloak object
                // states + door locks land idempotently.
                ReapplyPhysicalStates();
                ReapplyHeldPlacement();
                RestoreRobotObjectives(
                    o["robot_objectives"] as JArray);
                HealGhostedRobots("save-restore");
                HealSoftLockedUseRoots();
                HealEatenGoalOps();
                Debug.Log(kTag + " D3State script restore: " +
                    "inventory=" + s_store.Inventory.Count +
                    " flags=" + s_store.Flags.Count +
                    " firedRoots=" + s_firedRoots.Count +
                    " timers=" +
                    s_store.ArmedTimers.Count +
                    " pending=" + pendRestored +
                    " deadRoots=" +
                    s_deadRobotRoots.Count + ".");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " D3State script restore " +
                    "failed (fail open): " + ex.Message);
            }
        }

        // Pure (verifier): a restored pending op that
        // targets a saved-handle vehicle slot with no
        // bound vehicle and no template is an orphan --
        // left queued it hijacks the next vehicle that
        // binds the slot (Dec 25 save census I7).
        internal static bool OrphanVehiclePending(
            bool savedHandle, bool slotBound,
            bool slotTemplate, string op)
        {
            if (!savedHandle || slotBound || slotTemplate)
                return false;
            return op == "ai_follow_path_simple" ||
                   op == "ai_follow_path" ||
                   op == "clipboard_move" ||
                   op == "ghost" ||
                   op == "delete" ||
                   op == "ai_goto_object";
        }

        // Dec 27 2026 held-placement load reapply:
        // placed icons show at their recorded pedestal
        // destination; held icons hide at their staged
        // clipboard destination (legacy stuck saves:
        // recreate the key graft clone, bind, hide --
        // slot5 both icons held, roots re-armed by
        // HealSoftLockedUseRoots below).
        private static void ReapplyHeldPlacement()
        {
            if (s_store == null)
                return;
            foreach (string name in s_store.HeldNames)
            {
                float[] pos;
                if (s_store.PlacedObjects.TryGetValue(
                        name, out pos) && pos.Length == 3)
                {
                    GameObject go = EnsureHeldObject(name,
                        new Vector3(pos[0], pos[1], pos[2]),
                        true, true);
                    Debug.Log(kTag + " held-placement " +
                        name + " placed reapplied at " +
                        pos[0] + "," + pos[1] + "," +
                        pos[2] + " bound=" + (go != null) +
                        ".");
                }
                else if (s_store.Inventory.Contains(name))
                {
                    Vector3 stage = s_hasClipboardPos
                        ? s_clipboardPos : Vector3.zero;
                    float[] opos;
                    if (s_store.ObjectPos.TryGetValue(
                            name, out opos) &&
                        opos.Length == 3)
                        stage = new Vector3(opos[0],
                            opos[1], opos[2]);
                    GameObject go = EnsureHeldObject(name,
                        stage, false);
                    Debug.Log(kTag + " held-placement " +
                        name + " held reapplied hidden " +
                        "at " + stage + " bound=" +
                        (go != null) + ".");
                }
            }
        }

        // Floats out of a recorded store string like
        // "vec=(0.6, 0.3, 0.7) speed=30".
        private static float[] ParseFloats(string text)
        {
            var outList = new List<float>();
            if (text == null) return outList.ToArray();
            foreach (System.Text.RegularExpressions.Match m
                     in System.Text.RegularExpressions.Regex
                         .Matches(text,
                             "-?[0-9]+(\\.[0-9]+)?([eE][-+]?[0-9]+)?"))
            {
                float v;
                if (float.TryParse(m.Value,
                        System.Globalization.NumberStyles
                            .Float,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out v))
                    outList.Add(v);
            }
            return outList.ToArray();
        }

        private static void ReapplyPhysicalStates()
        {
            // Dec 26 S2: vehicles/spawners exact restore
            // FIRST (additive D3State vehicles section,
            // schema stays 2; absent = legacy heal paths
            // below). Idempotent inside D3Vehicles.
            bool vehiclesRestored = false;
            try
            {
                vehiclesRestored = D3Vehicles.RestoreJson(
                    D3SaveState.PendingSection("vehicles"));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " vehicles restore " +
                    "failed (fail open): " + ex.Message);
            }
            // Orphan saved-handle pendings purge (I7):
            // with exact restore their slot is bound and
            // they survive; legacy saves drop them loud
            // instead of hijacking the next spawn.
            try
            {
                int purged = 0;
                for (int i = s_store.PendingList.Count - 1;
                     i >= 0; i--)
                {
                    var p = s_store.PendingList[i];
                    if (p.Action == null) continue;
                    int slot = p.Action.TargetSlot;
                    bool bound = slot >= 0 &&
                        D3Vehicles.BySlot(slot) != null;
                    bool tmpl = slot >= 0 &&
                        D3Vehicles.SlotIsTemplate(slot);
                    if (OrphanVehiclePending(
                            p.Action.TargetKind ==
                                "saved_handle",
                            bound, tmpl, p.Action.Op))
                    {
                        Debug.Log(kTag + " orphan vehicle " +
                            "pending purged: " +
                            p.Action.Op + " slot " + slot +
                            " (no bound vehicle; would " +
                            "hijack next spawn).");
                        s_store.PendingList.RemoveAt(i);
                        purged++;
                    }
                }
                if (purged > 0)
                    Debug.Log(kTag + " [D3Reconcile] " +
                        "vehicles orphan pendings purged=" +
                        purged + " restored=" +
                        vehiclesRestored + ".");
            }
            catch (Exception) { }
            // Dec 26 S1 spewers: SpewStates were recorded
            // + serialized but never reapplied (initial
            // state stomped script toggles on load).
            try
            {
                int spewApplied = 0;
                foreach (KeyValuePair<string, bool> kv in
                         s_store.SpewStates)
                {
                    bool done = false;
                    foreach (D3Sidecar
                                 .ScriptStateActionRecord a
                             in s_actions)
                    {
                        if ((a.Op != "spew_on" &&
                             a.Op != "spew_off") ||
                            ScriptStateCore.TargetKey(a) !=
                                kv.Key)
                            continue;
                        SpewerState.SetScriptState(
                            a.TargetName, a.TargetPos,
                            a.HasTargetPos, kv.Value,
                            a.SpewHandle);
                        done = true;
                        break;
                    }
                    if (!done)
                        SpewerState.SetScriptState(kv.Key,
                            Vector3.zero, false, kv.Value);
                    spewApplied++;
                }
                if (spewApplied > 0)
                    Debug.Log(kTag + " [D3Reconcile] " +
                        "spewers restored=" + spewApplied +
                        " degraded=0.");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " spew reapply failed " +
                    "(fail open): " + ex.Message);
            }
            // Dec 26 S1 forcefields: recorded gate state
            // (ffgate store lines); gates build after
            // ScriptState, so ForcefieldGates holds it
            // pending and applies at its StartLevel.
            try
            {
                ForcefieldGates.RestoreRecorded(
                    s_store.ForcefieldStates);
            }
            catch (Exception) { }
            // Dec 24 L5: matcen toggles reapply on
            // save-load (robot + vehicle consumers).
            foreach (KeyValuePair<string, bool> kv in
                     s_store.MatcenStates)
            {
                D3Vehicles.SetMatcenActive(kv.Key, kv.Value);
                MatcenD3Consumer.SetScriptState(kv.Key,
                    Vector3.zero, false, kv.Value);
            }
            foreach (KeyValuePair<string, bool> kv in
                     s_store.MatcenEnabled)
                D3Vehicles.SetMatcenEnabled(kv.Key,
                    kv.Value);
            // Dec 25 L4 spawner heal: pre-matcenstate
            // saves (Slots 2/7/8 class) fired Script 0
            // but recorded no matcenstate; v2 restore
            // skips EVT_LEVELSTART, leaving trains/cars
            // Active=false forever. Backfill from the
            // fired level-start matcen_state ops.
            if (s_store.MatcenStates.Count == 0 &&
                !vehiclesRestored)
            {
                int backfilled = 0;
                foreach (D3Sidecar
                             .ScriptStateActionRecord a
                         in s_actions)
                {
                    if (a.Op != "matcen_state" ||
                        a.Route != "level_start" ||
                        a.MatcenName == null ||
                        !s_firedRoots.Contains(
                            a.RootScript))
                        continue;
                    bool on = a.Value != 0f;
                    s_store.MatcenStates[a.MatcenName] = on;
                    D3Vehicles.SetMatcenActive(
                        a.MatcenName, on);
                    MatcenD3Consumer.SetScriptState(
                        a.MatcenName, Vector3.zero, false,
                        on);
                    backfilled++;
                }
                if (backfilled > 0)
                    Debug.Log(kTag + " matcen backfill " +
                        "heal: " + backfilled +
                        " level-start matcen_state op(s) " +
                        "re-applied (pre-matcenstate save).");
            }
            MatcenD3Consumer.ReapplyRecordedStates();
            foreach (KeyValuePair<string, string> kv in
                     s_store.ObjectStates)
            {
                bool hide = kv.Value != null &&
                    (kv.Value.StartsWith("ghost:1") ||
                     kv.Value.StartsWith("cloak") ||
                     kv.Value.StartsWith("hide"));
                if (!hide) continue;
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in s_actions)
                {
                    if (a.TargetName != kv.Key ||
                        (a.Op != "ghost" && a.Op != "cloak" &&
                         a.Op != "hide"))
                        continue;
                    // Re-apply the recorded state kind:
                    // cloak stays cloak (live, fights),
                    // ghost/hide stay ghost (inert).
                    // Forcing cloak to ghost made a
                    // cloaked robot inert after load.
                    bool cloakState = kv.Value != null &&
                        kv.Value.StartsWith("cloak");
                    var probe = new D3Sidecar
                        .ScriptStateActionRecord
                    {
                        Op = cloakState ? "cloak" : "ghost",
                        Value = 1f,
                        TargetName = a.TargetName,
                        TargetType = a.TargetType,
                        TargetGname = a.TargetGname,
                        TargetPos = a.TargetPos,
                        HasTargetPos = a.HasTargetPos,
                        Script = a.Script,
                    };
                    if (!ApplyPhysical(probe,
                            Vector3.zero, false))
                        s_retries.Add(new Retry
                        {
                            Action = probe,
                            Deadline = Now() + kRetrySeconds,
                        });
                    break;
                }
            }
            // Dec 29 2026 wind reapply: RoomWindState
            // was recorded but never reapplied, so a
            // v2 load (level-start suppressed) had no
            // wind force and no visual. Final recorded
            // vec/speed per room wins (chronology in
            // the store, not sidecar order).
            try
            {
                int windApplied = 0;
                foreach (KeyValuePair<int, string> kv in
                         s_store.RoomWindState)
                {
                    D3Sidecar.ScriptStateActionRecord src =
                        null;
                    foreach (D3Sidecar
                                 .ScriptStateActionRecord a
                             in s_actions)
                        if (a.Op == "room_wind" &&
                            a.RoomNum == kv.Key &&
                            a.HasRoomBounds)
                        { src = a; break; }
                    if (src == null) continue;
                    float[] nums = ParseFloats(kv.Value);
                    if (nums.Length < 4) continue;
                    var probe = new D3Sidecar
                        .ScriptStateActionRecord
                    {
                        Op = "room_wind",
                        RoomNum = kv.Key,
                        RoomName = src.RoomName,
                        HasRoomBounds = true,
                        RoomBoundsMin = src.RoomBoundsMin,
                        RoomBoundsMax = src.RoomBoundsMax,
                        WindVec = new Vector3(nums[0],
                            nums[1], nums[2]),
                        WindSpeed = nums[3],
                        Script = src.Script,
                    };
                    StartRoomWind(probe);
                    windApplied++;
                }
                if (windApplied > 0)
                    Debug.Log(kTag + " [D3Reconcile] " +
                        "room wind restored=" +
                        windApplied + " degraded=0.");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " wind reapply failed" +
                    " (fail open): " + ex.Message);
            }
            foreach (KeyValuePair<string, bool> kv in
                     s_store.DoorLocked)
            {
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in s_actions)
                {
                    if (a.Op != "door_lock" ||
                        a.TargetName != kv.Key)
                        continue;
                    var probe = new D3Sidecar
                        .ScriptStateActionRecord
                    {
                        Op = "door_lock",
                        Value = kv.Value ? 1f : 0f,
                        TargetName = a.TargetName,
                        TargetType = a.TargetType,
                        TargetPos = a.TargetPos,
                        HasTargetPos = a.HasTargetPos,
                        Script = a.Script,
                    };
                    if (!ApplyPhysical(probe,
                            Vector3.zero, false))
                        s_retries.Add(new Retry
                        {
                            Action = probe,
                            Deadline = Now() + kRetrySeconds,
                        });
                    break;
                }
            }
        }

        // EVT_MATCEN_CREATE roots (slice 2): fire on the
        // matching matcen spawn (nearest root_pos within 6 m,
        // the MatcenD3Consumer match tolerance; roots with no
        // matcen identity fire on any spawn). Repeatable --
        // every spawn is a Dallas event, no fired-root dedupe.
        // The spawned bot position rides as the event object.
        internal static void OnMatcenSpawn(Vector3 matcenPos,
            Vector3 spawnPos,
            D3Vehicles.Vehicle vehicle = null,
            Robot robot = null)
        {
            if (s_store == null)
                return;
            float nearest = float.MaxValue;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     s_actions)
            {
                if (!a.ConsumerActive ||
                    a.Route != "matcen_create" || !a.HasRootPos)
                    continue;
                float d = Vector3.Distance(matcenPos, a.RootPos);
                if (d <= 6f && d < nearest)
                    nearest = d;
            }
            var roots = new HashSet<int>();
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     s_actions)
            {
                if (!a.ConsumerActive ||
                    a.Route != "matcen_create")
                    continue;
                if (!a.HasRootPos ||
                    (nearest != float.MaxValue &&
                     Vector3.Distance(matcenPos, a.RootPos) <=
                         nearest + 0.25f))
                    roots.Add(a.RootScript);
            }
            if (roots.Count == 0)
                return;
            s_store.CurrentEventPos = spawnPos;
            s_store.HasCurrentEventPos = true;
            s_store.CurrentEventVehicle = vehicle;
            s_store.CurrentEventRobot = robot;
            SetEventContext(2, -1,
                robot != null
                    ? "robot:" + robot.GetInstanceID()
                    : vehicle != null
                        ? "vehicle:" + vehicle.ProdName
                        : null);
            try
            {
                foreach (int root in roots)
                {
                    ScriptedFaceSwaps.OnScriptRootFired(root);
                    UpdatePlayerPos();
                    int n = ScriptStateCore.ScheduleRoot(
                        s_store, s_actions, root, Now(), false,
                        true);
                    if (n > 0)
                        Debug.Log(kTag + " matcen-create root " +
                            root + " fired; " + n +
                            " action(s) scheduled.");
                }
            }
            finally
            {
                s_store.HasCurrentEventPos = false;
                s_store.CurrentEventVehicle = null;
                s_store.CurrentEventRobot = null;
                ClearEventContext();
            }
            ApplyDue();
        }

        // EVT_AIN_GOALCOMPLETE (Dec 24 2026 L4 trains/cars):
        // vehicle goal reached; fire goal_complete roots
        // with goal_uid set for guards (delete train/car).
        internal static void OnGoalComplete(int gid,
            D3Vehicles.Vehicle vehicle)
        {
            if (s_store == null) return;
            s_store.GoalUid = gid;
            s_store.CurrentEventVehicle = vehicle;
            SetEventContext(2, -1,
                vehicle != null
                    ? "vehicle:" + vehicle.ProdName : null);
            if (vehicle != null && vehicle.Root != null)
            {
                s_store.CurrentEventPos =
                    vehicle.Root.transform.position;
                s_store.HasCurrentEventPos = true;
            }
            var roots = new HashSet<int>();
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     s_actions)
                if (a.ConsumerActive &&
                    a.Route == "goal_complete")
                    roots.Add(a.RootScript);
            try
            {
                foreach (int root in roots)
                {
                    ScriptedFaceSwaps.OnScriptRootFired(root);
                    UpdatePlayerPos();
                    int n = ScriptStateCore.ScheduleRoot(
                        s_store, s_actions, root, Now(), false,
                        true);
                    if (n > 0)
                        Debug.Log(kTag + " goal-complete root " +
                            root + " gid " + gid + " fired; " +
                            n + " action(s) scheduled.");
                }
                ApplyDue();
                // Delete op target is event_object: if no
                // delete action consumed it, vehicle stands
                // (Dallas delete is the consumer).
                if (vehicle != null && !vehicle.Deleted)
                    Debug.Log(kTag + " goal-complete vehicle " +
                        vehicle.ProdName +
                        " not deleted by script (stands).");
            }
            finally
            {
                s_store.GoalUid = -1;
                s_store.HasCurrentEventPos = false;
                s_store.CurrentEventVehicle = null;
                ClearEventContext();
            }
        }

        private static void FireRoot(int root, bool catchUp)
        {
            if (s_store == null || s_firedRoots.Contains(root))
                return;
            s_firedRoots.Add(root);
            ScriptedFaceSwaps.OnScriptRootFired(root);
            // Immediate guards pre-evaluate in ScheduleRoot;
            // event_in_room needs the current player position.
            UpdatePlayerPos();
            int n = ScriptStateCore.ScheduleRoot(s_store, s_actions,
                root, Now(), catchUp);
            if (n > 0)
                Debug.Log(kTag + " root script " + root + " fired; " +
                    n + " action(s) scheduled" +
                    (catchUp ? " (restore catch-up)" : "") + ".");
        }

        private static void ApplyDue()
        {
            if (s_store == null)
                return;
            UpdateGuardFeeds();
            List<ScriptStateCore.Pending> due =
                ScriptStateCore.Tick(s_store, Now());
            var timerRootsSeen = new HashSet<string>();
            foreach (ScriptStateCore.Pending pending in due)
            {
                D3Sidecar.ScriptStateActionRecord a =
                    pending.Action;
                // Timer-handler entry snapshot (Dec 24
                // trains): first due pending of a
                // (batch, root) pre-evaluates that root's
                // guard groups before any of its actions
                // apply. Per-root, so sequential scripts in
                // one EVT_TIMER still see each other's
                // mutations. Unconditional-mutator groups
                // defer inside PreEvaluateGuards.
                if (a.Route == "timer" &&
                    timerRootsSeen.Add(pending.Batch + "|" +
                        a.RootScript))
                {
                    var rootDue = new List<
                        ScriptStateCore.Pending>();
                    foreach (ScriptStateCore.Pending q in due)
                        if (q.Batch == pending.Batch &&
                            q.Action.RootScript ==
                                a.RootScript)
                            rootDue.Add(q);
                    ScriptStateCore.PreEvaluateGuards(
                        s_store, rootDue);
                }
                string effect = ScriptStateCore.Apply(s_store,
                    pending, Now());
                if (effect == null)
                {
                    // Throttled (Dec 22 session leak):
                    // script 63 alone logged 3,600 guard
                    // skips in one level. First line, then
                    // at most one per 30 s per script+fn.
                    string skipKey = "scriptskip:" +
                        a.Script + ":" + a.Fn;
                    if (LevelSessionCore.ShouldLog(
                            skipKey, Now(), 30f))
                    {
                        int suppressed =
                            LevelSessionCore.TakeSuppressed(
                                skipKey);
                        Debug.Log(kTag + " script " +
                            a.Script + " " + a.Fn +
                            " skipped (guard)" +
                            (suppressed > 0
                                ? " (+" + suppressed +
                                  " suppressed)"
                                : "") + ".");
                    }
                    // Player-movie-end root guard-skipped:
                    // clear its pending latch so the next
                    // player cinematic can schedule it
                    // again; no ScriptFires increment (the
                    // Dallas block did not execute).
                    s_store.PlayerMovieEndPending
                        .Remove(a.RootScript);
                    // Dec 29 2026 L5 exit-timer class: a
                    // guard-skipped arming action in a flattened
                    // timer chain means D3 never set that
                    // timer, so downstream stages must not
                    // fire at their absolute at_s (L5: failed
                    // defend still armed the 30 s exit clock
                    // and fade-white end at 780/810 s). Cancel
                    // same-chain pendings due later than this
                    // arming action. Timer-route handlers are
                    // already exact (scheduled only on apply).
                    {
                        int cancelled = ScriptStateCore
                            .CancelChainDownstream(s_store,
                                pending);
                        if (cancelled > 0)
                            Debug.Log(kTag + " script " +
                                a.Script + " timer " +
                                a.TimerId + " guard-skipped; " +
                                "chain " + a.ChainId +
                                " downstream " + cancelled +
                                " pending(s) cancelled.");
                    }
                    continue;
                }
                // Log budget (Dec 27 L6 flight2, Jason
                // framerate drop at first key placement):
                // interval-repeatable consumers logged
                // every poll -- priest_room_change
                // 2,940x and reactor_display_update
                // 3,173x in the icon/L5 sessions
                // (~3.3 lines/s steady, plus consumer
                // work). First line, then 60 s heartbeat
                // with suppressed count; state-changing
                // ops still log every time.
                if (a.Op == "priest_room_change" ||
                    a.Op == "reactor_display_update" ||
                    a.Op == "reactor_display_init")
                {
                    string repKey = "repeat:" + a.Script +
                        ":" + a.Op;
                    if (LevelSessionCore.ShouldLog(
                            repKey, Now(), 60f))
                    {
                        int suppressed =
                            LevelSessionCore.TakeSuppressed(
                                repKey);
                        Debug.Log(kTag + " script " +
                            a.Script + " " + effect +
                            (suppressed > 0
                                ? " (+" + suppressed +
                                  " suppressed)"
                                : "") + ".");
                    }
                }
                else
                    Debug.Log(kTag + " script " +
                        a.Script + " " + effect + ".");
                if (a.Route == "movie_end" &&
                    s_store.MovieEndPending.Remove(a.RootScript))
                {
                    // Count the movie-end execution NOW (due
                    // time), not at cinematic schedule: ctr
                    // guards on this script hold during the
                    // cinematic (Dec 23 2026 L4 goal 5 leak).
                    int mf;
                    s_store.ScriptFires.TryGetValue(
                        a.RootScript, out mf);
                    s_store.ScriptFires[a.RootScript] = mf + 1;
                }
                if (s_store.PlayerMovieEndPending
                        .Remove(a.RootScript))
                {
                    int pf;
                    s_store.ScriptFires.TryGetValue(
                        a.RootScript, out pf);
                    s_store.ScriptFires[a.RootScript] = pf + 1;
                }
                if (a.Op == "cinematic")
                {
                    float dur = a.HasValue && a.Value > 0f
                        ? a.Value : 5f;
                    // Dec 29 2026 boss activation: D3
                    // object scripts wake on AIN_MOVIE_
                    // START (AIGame Humonculous HM_IDLE
                    // -> HM_INTRO_CUTSCENE). A cinematic
                    // targeting an anim-guard building
                    // is its wake event; no Dallas
                    // play_anim exists for it (L6
                    // play_anim_active_count = 0).
                    D3Reactors.OnCinematicStart(
                        a.TargetName, dur);
                    // Wave E: cinematic camera path
                    // (general derivation, logged).
                    D3BossWaveE.StartCinematic(a.Fn,
                        a.Args, a.TargetName, dur);
                    List<int> movieRoots = ScriptStateCore
                        .ScheduleMovieEnds(s_store, s_actions,
                            a.TargetName, Now(), dur);
                    // Dec 27 2026 L5 exit: aCinematicIntro
                    // targets the player, so its end raises
                    // EVT_PLAYER_MOVIE_END (recurring).
                    // aCinematicSimple targets an object
                    // (EVT_AIN_MOVIE_END, handled above).
                    if (a.Fn == "aCinematicIntro")
                    {
                        List<int> pmRoots = ScriptStateCore
                            .SchedulePlayerMovieEnds(s_store,
                                s_actions, Now(), dur);
                        Debug.Log(kTag + " player cinematic" +
                            " #" + s_store.PlayerMoviesSeen +
                            " ends in " + dur +
                            "s; EVT_PLAYER_MOVIE_END root(s) " +
                            (pmRoots.Count > 0
                                ? string.Join(",",
                                    pmRoots.ConvertAll(
                                        delegate(int r)
                                        {
                                            return r.ToString();
                                        }).ToArray())
                                : "(intro: level_start firing" +
                                  " already covered it)") +
                            " scheduled.");
                    }
                    if (movieRoots.Count > 0)
                        Debug.Log(kTag + " cinematic " +
                            a.TargetName + " ends in " + dur +
                            "s; movie_end root(s) " +
                            string.Join(",", movieRoots.ConvertAll(
                                delegate(int r) { return r.ToString(); }).ToArray()) +
                            " scheduled.");
                }
                if (a.Op == "level_timer" ||
                    a.Op == "object_timer")
                {
                    int hn = ScriptStateCore
                        .ScheduleTimerHandlers(s_store, s_actions,
                            a, pending, Now());
                    if (hn > 0)
                        Debug.Log(kTag + " timer " + a.TimerId +
                            " handler: " + hn +
                            " action(s) scheduled.");
                }
                if ((a.PhysicalActive ||
                     ScriptStateCore.IsDoorOp(a) ||
                     a.Op == "clipboard_store" ||
                     a.Op == "clipboard_move" ||
                     a.Op == "ghost" ||
                     a.Op == "save_handle" ||
                     a.Op == "ai_follow_path_simple" ||
                     a.Op == "ai_follow_path" ||
                     a.Op == "ai_pick_up_object" ||
                     a.Op == "attach" ||
                     a.Op == "detach" ||
                     a.Op == "ai_land_on_object" ||
                     a.Op == "ai_circle_distance" ||
                     a.Op == "ai_clear_goal" ||
                     a.Op == "ai_set_target" ||
                     a.Op == "ai_goto_object" ||
                     a.Op == "delete" ||
                     a.Op == "matcen_enable" ||
                     a.Op == "matcen_state" ||
                     a.Op == "door_set_pos") &&
                    !ApplyPhysical(a, pending.EventPos,
                        pending.HasEventPos, pending))
                {
                    s_retries.Add(new Retry
                    {
                        Action = a,
                        Deadline = Now() + kRetrySeconds,
                        EventPos = pending.EventPos,
                        HasEventPos = pending.HasEventPos,
                        Pending = pending,
                    });
                }
            }
        }

        // Poll fired-state transitions for trigger/object roots.
        // Spawned-bot objective driver (Dec 24 L5 Layer 3
        // cheap general): Dallas matcen_create handlers
        // assign ai_follow_path_simple (event_object) and
        // ai_set_target to the just-spawned bot. We move
        // it along the path to the target position and
        // hold there. On arrival the bot attacks the
        // target entity through the Destroyable
        // interface (reactor slice owns the entity/
        // shields/thresholds; this driver only deals
        // the spawned bot's damage to whatever
        // Destroyable stands at the Dallas target --
        // named target preferred, nearest within 10 m
        // otherwise, never a robot/matcen). No entity
        // = hold + one loud log, never fake damage
        // into the store.
        // Dec 25 2026 round 2 (Jason fresh L5 flight
        // 18:53-18:52 CT, live D7E171C4): 24 spawns, 23
        // assignments, 0 arrivals, 0 damage, 228 stuck,
        // 2,852 continuation-unresolved, 93,899 outside-
        // world. Round 1 mechanisms, re-derived:
        // (1) Matcen34 spawn outside every segment +
        // field-written AI_mode=PATHFIND bypassing
        // set_AI_mode (no move_timer) -> stock sleeps ->
        // ActivateRobot SetActive(false) in irrelevant
        // segment -1 permanently; driver ticked an
        // inactive GO forever. Fix: driver owns
        // activation (SetActive + ActivateRobot force +
        // RobotInRelevantSegment exemption while an
        // objective is active), proper set_AI_mode with
        // move_timer refresh, nearest-segment fallback
        // assignment for outside spawns, validated
        // nudge into the nearest segment if wedged
        // outside geometry.
        // (2) R1/R2/R5 straight-line rigidbody steering
        // to sparse D3 nodes wedged on walls/doors;
        // stuck-skip aimed through the same wall; BFS
        // only after path exhausted. Fix: mid-path
        // segment-portal A* steering continuously (route
        // via portal centres toward the next D3 node /
        // Dallas target), door opening on proximity,
        // locked-door portal penalty, stuck = block
        // next portal + replan (never skip through the
        // wall; D3 node advance only after repeated
        // replan failure on that anchor).
        // (3) Placed room bots are NOT objective
        // attackers in D3 (matcen Squids only; placed
        // stingers wake on player). They are never
        // assigned here. Their COWARD sit/hum is healed
        // generally by TickPlacedWakeHeal below.
        // (4) Frozen bots filled alive caps; save/load
        // cleared objectives with no re-derivation;
        // continuation failure logged every tick. Fix:
        // revive-first + frozen-excluded cap accounting
        // (MatcenD3Consumer), objective snapshot/restore
        // + orphan re-derivation scan, backoff +
        // rate-limited logs everywhere.
        // Second case honesty: ai_set_target objective
        // attack exists only in L5 campaign-wide; the
        // nearest second case is matcen follow-path
        // route-in (L6/L13), which shares this driver
        // and now completes + releases the bot, plus a
        // synthetic two-reactor/two-matcen harness.
        private class RobotObjective
        {
            public Robot Robot;
            public List<Vector3> Nodes;
            public int Index;
            public string PathName;
            public string MatcenName;
            // Dec 26 2026: Dallas goal_uid of the
            // follow-path assignment; completion fires
            // EVT_AIN_GOALCOMPLETE roots with it.
            public int GoalUid = -1;
            public Vector3 TargetPos;
            public bool HasTarget;
            public string TargetName;
            public float ObjectiveDps;
            public bool ArrivedLogged;
            public bool NoEntityLogged;
            public float NextDamageAt;
            public Destroyable TargetEntity;
            public bool DamageLogged;
            public List<Vector3> Route;
            public List<int> RoutePortals;
            public int RouteIndex;
            public Vector3 RouteAnchor;
            public bool RouteAnchorIsTarget;
            public bool HasRoute;
            public float NextPlanAt;
            public int PlanFailures;
            public float NextPlanLogAt;
            public float StuckSince;
            public Vector3 StuckPos;
            public int AnchorStuckCount;
            public float AssignedAt;
            public float NextProbeAt;
            public float NextDoorAt;
            public float NextOutsideLogAt;
            public int Revives;
            public int Replans;
            public Dictionary<int, float> BlockedPortals =
                new Dictionary<int, float>();
            // Dec 25 2026 L5 fix: D3 nav-graph route keys
            // parallel to Route, learned blocked nav edges
            // (infinite cost until expiry), previous
            // waypoint for the retreat escape, and the
            // last real-progress position (AnchorStuckCount
            // resets only on progress, never on node
            // advance, so every escape rung is reachable).
            public List<string> RouteKeys;
            public bool RouteIsNav;
            public Dictionary<string, float>
                BlockedNavEdges =
                    new Dictionary<string, float>();
            public Vector3 PrevWaypoint;
            public bool HasPrevWaypoint;
            public Vector3 ProgressPos;
            public bool HasProgressPos;
            public float QueuedUntil;
            public float QueuedSince;
            public float NextOutsideHealAt;
            public bool OutsideHealDone;
            public bool OutsideLogged;
            // Dec 25 2026 L5 probe (instrumentation
            // only): last probe position for 5 s
            // displacement, last steering destination,
            // damage-skip log rate limit.
            public Vector3 ProbeLastPos;
            public bool HasProbePos;
            public Vector3 ProbeDest;
            public bool HasProbeDest;
            public float NextDamageSkipLogAt;
        }
        internal const float kObjectiveDamage = 10f;
        internal const float kObjectiveDamageSeconds = 1.2f;
        internal const float kObjectiveSpeed = 8f;
        // Weapon-range attack surface (D3 objective bots
        // shoot the target; contact-only 4 m made later
        // bots queue-wedge behind the arrived pile --
        // fixed-proof run1 stuck=84, arrived=24).
        internal const float kObjectiveAttackSurfaceM = 8f;
        internal const float kObjectiveNodeRadiusM = 4f;
        internal const float kObjectiveStuckSeconds = 4f;
        internal const float kObjectiveStuckMoveM = 1.5f;
        internal const float kObjectiveProbeSeconds = 5f;
        // Pure (verifier): objective damage due?
        internal static bool ObjectiveDamageDue(
            bool arrived, bool hasEntity, float now,
            float nextAt)
        {
            return arrived && hasEntity && now >= nextAt;
        }
        // Pure (verifier): integrated objective hit size.
        internal static float ObjectiveDamageAmount(
            float objectiveDps)
        {
            return objectiveDps > 0f
                ? objectiveDps *
                    kObjectiveDamageSeconds
                : kObjectiveDamage;
        }
        // Pure (verifier): surface-range attack gate.
        internal static bool ObjectiveInAttackRange(
            float surfaceDistM)
        {
            return surfaceDistM <=
                kObjectiveAttackSurfaceM;
        }
        // Pure (verifier): objective speed for a bot whose
        // difficulty-netted D3 path speed is netPathSpeedMps
        // (<=0 / absent sidecar record = legacy fixed
        // speed, fail-open for unmatched bots).
        internal static float ObjectiveSpeedMps(
            float netPathSpeedMps)
        {
            return netPathSpeedMps > 0f
                ? netPathSpeedMps : kObjectiveSpeed;
        }
        // Objective speed for this bot: reads the latched
        // sidecar AI record RobotAi applied (matcen prods
        // latch at spawn) and nets its path_speed by
        // Diff_ai_speed -- general, any objective bot type
        // or level, no per-level constants.
        private static float ObjectiveSpeedMps(Robot robot)
        {
            D3Sidecar.RobotAiRecord ai;
            float? pathTruth = null;
            if (robot != null &&
                RobotAi.TryGetAi(robot, out ai))
                pathTruth = D3BotSpeed.PathMps(ai);
            if (pathTruth.HasValue)
                return ObjectiveSpeedMps(
                    D3Difficulty.ObjectivePathSpeed(
                        pathTruth.Value,
                        D3Difficulty.CurrentDifficulty()));
            return kObjectiveSpeed;
        }
        // Pure (verifier): driver must revive an inactive
        // objective bot; a dead/ghosted bot is not revived.
        internal static bool ObjectiveShouldRevive(
            bool activeSelf, bool alive, bool ghosted)
        {
            return !activeSelf && alive && !ghosted;
        }
        // Pure (verifier): move_timer refresh so stock
        // DoModePathfind never sleeps an objective bot.
        internal static float ObjectiveMoveTimer(
            float current)
        {
            return current < 2f ? 5f : current;
        }
        // Pure (verifier): stuck = displacement-based.
        // Barely moved for the full window, regardless of
        // dest distance (the old destDist>4 gate was blind
        // to bots wedged 3.9 m from a portal centre --
        // Dec 25 bad control stuck=246 at t=181.7).
        // destDist<=1 is arrival, not stuck.
        internal static bool ObjectiveIsStuck(
            float movedM, float elapsedS, float destDistM)
        {
            return elapsedS >= kObjectiveStuckSeconds &&
                movedM < kObjectiveStuckMoveM &&
                destDistM > 1f;
        }
        // Pure (verifier): passability. A blocked edge
        // (learned wedge, locked door, active forcefield,
        // unbroken glass) is IMPASSABLE -- infinite cost,
        // never a finite penalty Dijkstra can re-choose
        // (old +1000/+500 re-chose portal 34 183 times).
        internal static bool ObjectiveEdgePassable(
            bool learnedBlocked, bool lockedDoor,
            bool forcefield, bool glass)
        {
            return !learnedBlocked && !lockedDoor &&
                !forcefield && !glass;
        }
        internal static float ObjectiveEdgeCost(
            float baseCost, bool learnedBlocked,
            bool lockedDoor, bool forcefield, bool glass,
            bool closedUnlockedDoor)
        {
            if (!ObjectiveEdgePassable(learnedBlocked,
                    lockedDoor, forcefield, glass))
                return float.PositiveInfinity;
            return baseCost +
                (closedUnlockedDoor ? 5f : 0f);
        }
        // Pure (verifier): waypoint reached by radius or
        // by passing its plane toward the next waypoint
        // (portal/nav centres can sit inside geometry a
        // bot radius away; radius-only advance wedged).
        internal static bool ObjectiveWaypointReached(
            float distM, bool passedPlane)
        {
            return distM <= 4f || passedPlane;
        }
        // Pure (verifier): escape ladder rung for the
        // Nth stuck on one anchor. 1=block edge+replan,
        // 2=retreat to previous waypoint+replan,
        // 3=advance anchor / replan to target,
        // >=4=validated nudge to next route waypoint.
        // Every rung reachable: the counter resets only
        // on real progress (>12 m travelled).
        internal static int ObjectiveEscapeLevel(
            int anchorStuckCount)
        {
            if (anchorStuckCount < 1) return 1;
            return anchorStuckCount > 4
                ? 4 : anchorStuckCount;
        }
        // Pure (verifier): plan-failure backoff seconds.
        internal static float ObjectivePlanBackoff(
            int failures)
        {
            if (failures <= 0) return 0f;
            float b = 1f;
            for (int i = 0; i < failures && b < 30f; i++)
                b *= 2f;
            return b > 30f ? 30f : b;
        }
        // Pure (verifier): rate-limit gate.
        internal static bool ObjectiveLogDue(
            float now, float nextAt)
        {
            return now >= nextAt;
        }
        // Pure (verifier): nearest segment index by
        // squared centre distance; -1 when empty.
        internal static int ObjectiveNearestSegment(
            float[] distSq)
        {
            if (distSq == null || distSq.Length == 0)
                return -1;
            int best = 0;
            for (int i = 1; i < distSq.Length; i++)
                if (distSq[i] < distSq[best]) best = i;
            return best;
        }
        // Pure (verifier): Dijkstra over a segment graph.
        // adjacency[i] = neighbour segment ids,
        // costs[i][k] = edge cost to adjacency[i][k]
        // (locked/blocked portals carry INFINITE cost
        // and are never traversed; no passable route
        // returns null and the caller holds/escapes
        // instead of driving into the blocker).
        // Returns segment chain
        // from->to inclusive, or null when unreachable.
        internal static int[] ObjectiveSegmentRoute(
            int[][] adjacency, float[][] costs,
            int from, int to)
        {
            if (adjacency == null || from < 0 || to < 0 ||
                from >= adjacency.Length ||
                to >= adjacency.Length)
                return null;
            if (from == to) return new int[] { from };
            int n = adjacency.Length;
            var dist = new float[n];
            var prev = new int[n];
            var done = new bool[n];
            for (int i = 0; i < n; i++)
            {
                dist[i] = float.MaxValue;
                prev[i] = -1;
            }
            dist[from] = 0f;
            for (int iter = 0; iter < n; iter++)
            {
                int cur = -1;
                float best = float.MaxValue;
                for (int i = 0; i < n; i++)
                    if (!done[i] && dist[i] < best)
                    {
                        best = dist[i];
                        cur = i;
                    }
                if (cur < 0) break;
                if (cur == to) break;
                done[cur] = true;
                int[] nb = adjacency[cur];
                if (nb == null) continue;
                for (int k = 0; k < nb.Length; k++)
                {
                    int nxt = nb[k];
                    if (nxt < 0 || nxt >= n || done[nxt])
                        continue;
                    float c = costs != null &&
                        costs[cur] != null &&
                        k < costs[cur].Length
                        ? costs[cur][k] : 1f;
                    // Blocked = infinite = impassable:
                    // never relax through it.
                    if (float.IsInfinity(c) ||
                        float.IsNaN(c))
                        continue;
                    if (c < 0f) c = 0f;
                    float nd = dist[cur] + c;
                    if (nd < dist[nxt])
                    {
                        dist[nxt] = nd;
                        prev[nxt] = cur;
                    }
                }
            }
            if (prev[to] < 0) return null;
            var chain = new List<int>();
            for (int cur = to; cur >= 0; cur = prev[cur])
            {
                chain.Add(cur);
                if (cur == from) break;
            }
            chain.Reverse();
            return chain.ToArray();
        }
        // Pure (verifier): placed-bot wake heal decision.
        // D3 placed bots wake on the player; a bot in
        // ASLEEP/COWARD, sitting still, with the player
        // inside its awaken distance and in LOS, is the
        // sit/hum defect. Ghosted / powered-off
        // (awaken<=0) / objective / guide bots never wake
        // here; moving COWARD bots keep stock flee.
        internal static bool PlacedWakeShouldHeal(
            bool asleepOrCoward, bool activeSelf,
            bool alive, bool ghosted, bool isObjective,
            bool isGuideBot, float distM, float awakenM,
            bool losClear, float velMps)
        {
            return PlacedWakeShouldHeal(
                asleepOrCoward, activeSelf, alive, ghosted,
                isObjective, isGuideBot, distM, awakenM,
                losClear, velMps, false);
        }
        // Dec 26 2026: noMove bots (turret class locked
        // by RobotAi data / .sp prefab) never wake into
        // APPROACH -- with placed enumeration fixed, a
        // COWARD Lance would otherwise be healed into
        // flight. Turrets track/fire from their mode.
        internal static bool PlacedWakeShouldHeal(
            bool asleepOrCoward, bool activeSelf,
            bool alive, bool ghosted, bool isObjective,
            bool isGuideBot, float distM, float awakenM,
            bool losClear, float velMps, bool noMove)
        {
            // activeSelf deliberately NOT required: a
            // stock-deactivated placed bot (irrelevant
            // segment) with the player inside awaken
            // range + LOS is exactly the bot that must
            // wake; the caller SetActive(true)s it.
            // (Dec 25: wake fired 0x; stingers sat
            // COWARD at 6.2 m LOS-clear.)
            return asleepOrCoward && alive && !noMove &&
                !ghosted && !isObjective && !isGuideBot &&
                awakenM > 0f && distM <= awakenM &&
                losClear && velMps < 0.5f;
        }
        // Pure (verifier): queue-blocked = another
        // objective bot directly ahead within 6 m.
        // A queued bot is waiting, not stuck; firing
        // displacement-stuck into a friendly queue
        // churned replans/escapes (run1 stuck=84).
        internal static bool ObjectiveQueueBlocked(
            float otherDistM, float aheadDot)
        {
            return otherDistM > 0.01f &&
                otherDistM < 6f && aheadDot > 0.7f;
        }
        // Pure (verifier): queue exemption is capped.
        // Iter2 idle proof: Matcen34 trio wedged at
        // segment 76 mutually queue-blocked, StuckSince
        // reset forever, escape never fired, Reactor4
        // stayed 100% (arrived 22, R4 0). After 8 s
        // queued, displacement-stuck must fire.
        internal const float kObjectiveQueueCapSeconds = 8f;
        internal static bool ObjectiveQueueExempts(
            float queuedSeconds)
        {
            return queuedSeconds >= 0f &&
                queuedSeconds <
                    kObjectiveQueueCapSeconds;
        }
        private static readonly List<RobotObjective>
            s_robotObjectives = new List<RobotObjective>();
        private static readonly HashSet<int>
            s_objectiveRobotIds = new HashSet<int>();
        private static readonly HashSet<int>
            s_objectiveDoneIds = new HashSet<int>();
        private static float s_objectiveSummaryAt;
        private static float s_orphanScanAt;
        // Dec 25 2026 L5 instrumented proof (Phase A,
        // Jason approved): arg-gated -d3probe (env
        // D3PROBE=1 fallback; args DO reach GameMod --
        // Core.GameMod.FindArg reads
        // Environment.GetCommandLineArgs, same path as
        // -modded). Instrumentation ONLY: no steering,
        // door, damage or activation behaviour change;
        // counters are plain increments and every new
        // log line is probe-gated except the loud
        // invulnerable damage-skip (rate-limited).
        private static bool? s_d3Probe;
        private static float s_d3ProbeAt;
        private static int s_probeArrived;
        private static int s_probeDamage;
        private static int s_probeStuck;
        private static int s_probeDoorAttempt;
        private static int s_probeDoorRefused;
        private static int s_probeDamageSkip;
        private static int s_probePlayerDeaths;
        private static bool s_probePlayerWasAlive;
        private static readonly Dictionary<int, float>
            s_probeDoorLogAt =
                new Dictionary<int, float>();
        // Pure (verifier): probe enable decision.
        internal static bool ProbeEnabledDecision(
            bool argPresent, string envValue)
        {
            if (argPresent) return true;
            if (envValue == null) return false;
            string v = envValue.Trim();
            return v == "1" ||
                string.Equals(v, "true",
                    StringComparison.OrdinalIgnoreCase);
        }
        internal static bool D3ProbeEnabled()
        {
            if (!s_d3Probe.HasValue)
            {
                bool arg = false;
                string env = null;
                try
                {
                    arg = Core.GameMod.FindArg(
                        "-d3probe");
                }
                catch (Exception) { }
                try
                {
                    env = Environment
                        .GetEnvironmentVariable(
                            "D3PROBE");
                }
                catch (Exception) { }
                s_d3Probe = ProbeEnabledDecision(
                    arg, env);
                if (s_d3Probe.Value)
                    Debug.Log(kTag + " [D3PROBE] " +
                        "enabled (arg=" + arg +
                        " env=" + (env ?? "null") +
                        "); 5s objective probe, " +
                        "instrumentation only.");
            }
            return s_d3Probe.Value;
        }
        private static void ResetD3ProbeCounters()
        {
            s_d3ProbeAt = 0f;
            s_probeArrived = 0;
            s_probeDamage = 0;
            s_probeStuck = 0;
            s_probeDoorAttempt = 0;
            s_probeDoorRefused = 0;
            s_probeDamageSkip = 0;
            s_probePlayerDeaths = 0;
            s_probePlayerWasAlive = false;
            s_probeDoorLogAt.Clear();
        }
        private static string ProbePlayerState(
            out Vector3 pos, out float armor)
        {
            pos = Vector3.zero;
            armor = -1f;
            try
            {
                PlayerShip ship =
                    GameManager.m_player_ship;
                if (ship == null) return "null";
                pos = ship.transform.position;
                // Armor is Player.m_hitpoints (there is
                // no PlayerShip.m_armor; run1 probe read
                // -1/dead at spawn with HUD 100).
                // Death state is PlayerShip.m_dead /
                // m_dying. Direct access, proven pattern
                // (D3Hud/CampaignCarry).
                bool deadFlag = false;
                bool dyingFlag = false;
                try
                {
                    if (ship.c_player != null)
                        armor = (float)ship.c_player
                            .m_hitpoints;
                    deadFlag = ship.m_dead;
                    dyingFlag = ship.m_dying;
                }
                catch (Exception) { }
                int seg = -1;
                try { seg = ship.SegmentIndex; }
                catch (Exception) { }
                bool alive = armor > 0f &&
                    !deadFlag && !dyingFlag;
                if (s_probePlayerWasAlive && !alive &&
                    armor >= 0f)
                {
                    s_probePlayerDeaths++;
                    Debug.Log(kTag + " [D3PROBE] " +
                        "PLAYER DEATH observed deaths=" +
                        s_probePlayerDeaths +
                        " armor=" + armor +
                        " pos=" + pos);
                }
                if (armor >= 0f)
                    s_probePlayerWasAlive = alive;
                return (alive ? "alive" : "dead") +
                    " seg=" + seg +
                    " m_dead=" + deadFlag +
                    " m_dying=" + dyingFlag;
            }
            catch (Exception ex)
            {
                return "error:" + ex.Message;
            }
        }
        private static void TickD3Probe()
        {
            if (!D3ProbeEnabled()) return;
            if (Time.time < s_d3ProbeAt) return;
            s_d3ProbeAt = Time.time + 5f;
            try
            {
                Vector3 playerPos;
                float playerArmor;
                string playerState = ProbePlayerState(
                    out playerPos, out playerArmor);
                int active = 0;
                var targets =
                    new Dictionary<string,
                        RobotObjective>();
                foreach (RobotObjective o in
                         s_robotObjectives)
                {
                    if (o.Robot != null &&
                        o.Robot.gameObject != null &&
                        o.Robot.gameObject.activeSelf)
                        active++;
                    if (o.TargetName != null &&
                        !targets.ContainsKey(
                            o.TargetName))
                        targets[o.TargetName] = o;
                }
                if (s_store != null)
                    foreach (string key in
                             s_store.Shields.Keys)
                        if (key != null &&
                            key.IndexOf("Reactor",
                                StringComparison
                                    .OrdinalIgnoreCase) >= 0 &&
                            !targets.ContainsKey(key))
                            targets[key] = null;
                var rb = new StringBuilder();
                var names =
                    new List<string>(targets.Keys);
                names.Sort();
                foreach (string name in names)
                {
                    float shields = -1f;
                    bool hasShields = s_store != null &&
                        s_store.Shields.TryGetValue(
                            name, out shields);
                    if (!hasShields) shields = -1f;
                    float hp = -1f;
                    RobotObjective rep = targets[name];
                    if (rep != null)
                    {
                        Destroyable ent =
                            FindObjectiveEntity(rep);
                        if (ent != null) hp = ent.m_hp;
                    }
                    rb.Append(name).Append(" hp=")
                        .Append(hp.ToString("F0"))
                        .Append(" shields=")
                        .Append(shields.ToString("F0"))
                        .Append("; ");
                }
                Debug.Log(kTag + " [D3PROBE] t=" +
                    Now().ToString("F1") +
                    " bots=" + s_robotObjectives.Count +
                    " active=" + active +
                    " arrived=" + s_probeArrived +
                    " damage=" + s_probeDamage +
                    " stuck=" + s_probeStuck +
                    " door_attempt=" +
                        s_probeDoorAttempt +
                    " door_refused=" +
                        s_probeDoorRefused +
                    " damage_skip_invuln=" +
                        s_probeDamageSkip +
                    " player_pos=" + playerPos +
                    " player_armor=" +
                        playerArmor.ToString("F0") +
                    " player_state=" + playerState +
                    " deaths=" + s_probePlayerDeaths +
                    " reactors: " +
                    (rb.Length == 0
                        ? "none-yet" : rb.ToString()));
                foreach (RobotObjective o in
                         s_robotObjectives)
                {
                    if (o.Robot == null ||
                        o.Robot.transform == null)
                        continue;
                    Vector3 pos =
                        o.Robot.transform.position;
                    float disp = o.HasProbePos
                        ? Vector3.Distance(pos,
                            o.ProbeLastPos)
                        : 0f;
                    o.ProbeLastPos = pos;
                    o.HasProbePos = true;
                    float distTarget = o.HasTarget
                        ? Vector3.Distance(pos,
                            o.TargetPos)
                        : -1f;
                    float distSurface = o.HasTarget
                        ? ObjectiveSurfaceDist(o, pos)
                        : -1f;
                    Rigidbody body =
                        o.Robot.c_rigidbody;
                    Debug.Log(kTag + " [D3PROBE] bot" +
                        " id=" +
                            o.Robot.GetInstanceID() +
                        " name=" +
                            o.Robot.gameObject.name +
                        " matcen=" +
                            (o.MatcenName ?? "?") +
                        " path=" +
                            (o.PathName ?? "?") +
                        " target=" +
                            (o.TargetName ?? "?") +
                        " dist_target=" +
                            distTarget.ToString("F1") +
                        " dist_surface=" +
                            distSurface.ToString("F1") +
                        " disp5s=" +
                            disp.ToString("F2") +
                        " mode=" + o.Robot.AI_mode +
                        " segment=" +
                            o.Robot.m_current_segment +
                        " pos=" + pos +
                        " dest=" + (o.HasProbeDest
                            ? o.ProbeDest.ToString()
                            : "none") +
                        " node=" + o.Index + "/" +
                            (o.Nodes == null
                                ? 0 : o.Nodes.Count) +
                        " route=" + o.RouteIndex +
                            "/" + (o.Route == null
                                ? 0 : o.Route.Count) +
                        " arrived=" + o.ArrivedLogged +
                        " stuck_age=" +
                            (Time.time - o.StuckSince)
                                .ToString("F1") +
                        " vel=" + (body != null
                            ? body.velocity.magnitude
                                .ToString("F1")
                            : "norb") +
                        " hp=" +
                            o.Robot.m_hp.ToString("F0") +
                        " activeSelf=" +
                            o.Robot.gameObject
                                .activeSelf);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " [D3PROBE] probe " +
                    "failed (fail open): " +
                    ex.Message);
            }
        }
        private static float s_wakeScanAt;
        private static readonly Dictionary<int, float>
            s_wakeLogAt = new Dictionary<int, float>();
        internal static bool IsObjectiveRobot(Robot r)
        {
            return r != null &&
                s_objectiveRobotIds.Contains(
                    r.GetInstanceID());
        }
        // Dec 26 OOW A (iter4 log re-derived): all 156
        // outside-world warnings were pre-assignment
        // spawn bursts -- guard-skipped matcen bots
        // outside every segment, not yet objective, so
        // the assigned-only exemption never covered
        // them and stock warned per relevance call
        // until orphan adoption. Pure (verifier):
        // pending-objective exemption is narrow --
        // matcen-spawned, objective-data level, not
        // done/ghosted, young (<15 s). Placed bots,
        // old lost bots and non-objective levels still
        // warn/deactivate normally.
        internal const float kPendingObjectiveAgeS = 15f;
        internal static bool PendingObjectiveExempt(
            bool assigned, bool matcenSpawned,
            bool objectiveData, bool done, bool ghosted,
            float ageS)
        {
            if (assigned) return true;
            return matcenSpawned && objectiveData &&
                   !done && !ghosted && ageS >= 0f &&
                   ageS < kPendingObjectiveAgeS;
        }
        private static bool ComputeHasObjectiveData()
        {
            foreach (D3Sidecar.ScriptStateActionRecord a
                     in s_actions)
                if (a.ConsumerActive &&
                    a.Route == "matcen_create" &&
                    (a.Op == "ai_set_target" ||
                     a.Op == "ai_follow_path_simple" ||
                     a.Op == "ai_follow_path"))
                    return true;
            return false;
        }
        // First relevance-seen time per robot: stock
        // m_spawn_time is not on the Time.time clock
        // (engine run2: pending exemption never fired,
        // OOW burst 75 pre-adoption), so pending age is
        // min(spawn age, first-seen age).
        private static readonly Dictionary<int, float>
            s_pendingFirstSeen =
                new Dictionary<int, float>();
        private static readonly HashSet<int>
            s_pendingDiagIds = new HashSet<int>();
        internal static bool IsRelevanceExempt(Robot r)
        {
            if (r == null) return false;
            if (IsObjectiveRobot(r)) return true;
            try
            {
                int id = r.GetInstanceID();
                float firstSeen;
                if (!s_pendingFirstSeen.TryGetValue(id,
                        out firstSeen))
                {
                    firstSeen = Time.time;
                    s_pendingFirstSeen[id] = firstSeen;
                }
                float spawnAge = Time.time -
                    r.m_spawn_time;
                float seenAge = Time.time - firstSeen;
                float age = spawnAge >= 0f
                    ? Math.Min(spawnAge, seenAge)
                    : seenAge;
                bool exempt = PendingObjectiveExempt(
                    false,
                    r.m_spawned_by_matcen != null,
                    s_hasObjectiveData,
                    s_objectiveDoneIds.Contains(id),
                    IsGhostedRobot(r), age);
                if (!exempt &&
                    r.m_spawned_by_matcen != null &&
                    s_pendingDiagIds.Add(id))
                    Debug.Log(kTag + " pending-objective" +
                        " NOT exempt bot=" + id +
                        " spawnAge=" +
                        spawnAge.ToString("F1") +
                        " seenAge=" +
                        seenAge.ToString("F1") +
                        " objectiveData=" +
                        s_hasObjectiveData +
                        " ghosted=" +
                        IsGhostedRobot(r) + ".");
                return exempt;
            }
            catch (Exception) { return false; }
        }
        // Dec 26 OOW A+B: relevance prefix heal for
        // pending (unassigned) matcen bots. Engine run1
        // showed the stock outside-world warning fires
        // per frame between guard-skipped spawn and
        // orphan adoption, outside the relevance result
        // itself; healing inside at the first relevance
        // call stops the burst at the source. Once per
        // bot per level.
        private static readonly HashSet<int>
            s_pendingHealIds = new HashSet<int>();
        internal static void HealPendingOutside(Robot r)
        {
            try
            {
                if (r == null || IsObjectiveRobot(r))
                    return;
                if (!s_pendingHealIds.Add(
                        r.GetInstanceID()))
                    return;
                bool healed = HealOutsideSpawn(r, null,
                    "pending-relevance");
                Debug.Log(kTag + " pending-objective" +
                    " relevance exemption bot=" +
                    r.GetInstanceID() + " healed=" +
                    healed + ".");
            }
            catch (Exception) { }
        }
        // Pure (verifier) OOW D: outside-segment orphans
        // adopt immediately (no 2 s age gate, no scan
        // interval); inside orphans keep both gates.
        internal static bool OrphanAdoptDue(bool outside,
            float ageS, float scanDue)
        {
            if (outside) return true;
            return scanDue > 0f && ageS >= 2f;
        }
        // Pure (verifier) OOW B: validated heal target
        // kind -- 1 = inside nav node, 2 = nearest
        // segment centre, 0 = no heal (already inside).
        internal static int OutsideHealKind(bool outside,
            bool insideNodeFound)
        {
            if (!outside) return 0;
            return insideNodeFound ? 1 : 2;
        }
        private static RobotObjective ObjectiveFor(Robot r)
        {
            foreach (RobotObjective o in s_robotObjectives)
                if (o.Robot == r)
                    return o;
            var created = new RobotObjective
            {
                Robot = r,
                AssignedAt = Time.time,
                StuckSince = Time.time,
                StuckPos = r.transform.position,
                NextProbeAt = Time.time + 2f,
            };
            s_robotObjectives.Add(created);
            s_objectiveRobotIds.Add(r.GetInstanceID());
            s_objectiveDoneIds.Remove(r.GetInstanceID());
            // Dec 26 OOW B: validated spawn heal at
            // assignment for young matcen bots (before
            // the first relevance tick can warn).
            try
            {
                if (r.m_spawned_by_matcen != null &&
                    Time.time - r.m_spawn_time <
                        kPendingObjectiveAgeS)
                    HealOutsideSpawn(r, created,
                        "assignment");
            }
            catch (Exception) { }
            return created;
        }
        private static void RemoveObjectiveAt(int i,
            bool completed)
        {
            RobotObjective o = s_robotObjectives[i];
            try
            {
                if (o.Robot != null)
                {
                    EvaderMotion ev = o.Robot
                        .GetComponent<EvaderMotion>();
                    if (ev != null)
                        ev.SuppressGoal(false);
                    s_objectiveRobotIds.Remove(
                        o.Robot.GetInstanceID());
                    if (completed)
                        s_objectiveDoneIds.Add(
                            o.Robot.GetInstanceID());
                }
            }
            catch (Exception) { }
            s_robotObjectives.RemoveAt(i);
        }
        internal static void ClearRobotObjectives()
        {
            for (int i = s_robotObjectives.Count - 1;
                 i >= 0; i--)
                RemoveObjectiveAt(i, false);
            s_objectiveDoneIds.Clear();
            s_wakeLogAt.Clear();
            ResetD3ProbeCounters();
            s_segGraphLevel = null;
            s_navNodeInside.Clear();
            s_pendingHealIds.Clear();
            s_pendingFirstSeen.Clear();
            s_pendingDiagIds.Clear();
            s_doorCache = null;
            s_circDoorCache = null;
        }
        // Frozen objective children of a matcen, for cap
        // accounting: objective, alive, not arrived, and
        // (inactive OR no movement for 20 s). Revive is
        // primary; exclusion is the backstop so a frozen
        // bot can never permanently fill the alive cap.
        internal static int FrozenObjectiveCountFor(
            RobotMatcen matcen)
        {
            int n = 0;
            foreach (RobotObjective o in s_robotObjectives)
            {
                if (o.Robot == null || o.ArrivedLogged)
                    continue;
                if (matcen != null &&
                    o.Robot.m_spawned_by_matcen != matcen)
                    continue;
                bool inactive = o.Robot.gameObject == null ||
                    !o.Robot.gameObject.activeSelf;
                bool still = Time.time - o.StuckSince > 20f;
                if (inactive || still) n++;
            }
            return n;
        }
        private static Destroyable FindObjectiveEntity(
            RobotObjective o)
        {
            if (o.TargetEntity != null &&
                o.TargetEntity.m_alive)
                return o.TargetEntity;
            o.TargetEntity = null;
            Destroyable best = null;
            float bestDist = 10f;
            foreach (Destroyable d in
                     UnityEngine.Object
                         .FindObjectsOfType<Destroyable>())
            {
                if (d == null || !d.m_alive ||
                    d.transform == null)
                    continue;
                if (d.GetComponentInParent<Robot>() != null ||
                    d.GetComponentInParent<RobotMatcen>() !=
                        null)
                    continue;
                float dist = Vector3.Distance(
                    d.transform.position, o.TargetPos);
                bool named = o.TargetName != null &&
                    d.gameObject.name != null &&
                    d.gameObject.name.IndexOf(
                        o.TargetName,
                        StringComparison.OrdinalIgnoreCase)
                        >= 0;
                if (named && dist <= 15f)
                {
                    o.TargetEntity = d;
                    return d;
                }
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = d;
                }
            }
            o.TargetEntity = best;
            return best;
        }
        private static float ObjectiveSurfaceDist(
            RobotObjective o, Vector3 pos)
        {
            Destroyable ent = FindObjectiveEntity(o);
            if (ent != null)
            {
                Collider col =
                    ent.GetComponent<Collider>();
                if (col != null)
                    return Vector3.Distance(pos,
                        col.ClosestPoint(pos));
                return Math.Max(0f, Vector3.Distance(
                    pos, ent.transform.position) - 6f);
            }
            return Vector3.Distance(pos, o.TargetPos);
        }
        // ---- segment graph cache ----
        private static LevelData s_segGraphLevel;
        private static Vector3[] s_segCenters;
        private static int[][] s_segAdjacency;
        private static int[][] s_segAdjPortals;
        private static Dictionary<int, Vector3>
            s_portalCenters;
        private static DoorBase[] s_doorCache;
        private static CircularDoorController[]
            s_circDoorCache;
        private static float s_doorCacheAt;
        private static Dictionary<int, DoorBase>
            s_portalDoor;
        // Dec 25 2026 L5 fix passability caches,
        // refreshed with the door cache: active
        // forcefield positions/segments and unbroken
        // glass pane positions (sidecar records).
        private static List<Vector3> s_forcefieldPos =
            new List<Vector3>();
        private static HashSet<int> s_forcefieldSegs =
            new HashSet<int>();
        private static List<Vector3> s_glassPos =
            new List<Vector3>();
        private static string s_doorBindSignature;
        private static float[][] s_segBaseCosts;
        private static bool PortalCentre(LevelData ld,
            int seg, int portalId, out Vector3 centre)
        {
            centre = Vector3.zero;
            try
            {
                int[] ports = ld.Segments[seg].Portals;
                int[] verts =
                    ld.Segments[seg].VertIndices;
                if (ports == null || verts == null ||
                    ld.SegmentVerts == null)
                    return false;
                int n = Math.Min(ports.Length, 6);
                for (int i = 0; i < n; i++)
                {
                    if (ports[i] != portalId) continue;
                    Vector3 sum = Vector3.zero;
                    for (int k = 0; k < 4; k++)
                    {
                        int vi = verts[SegmentData
                            .SideVertexOrder[i][k]];
                        sum += ld.SegmentVerts[vi];
                    }
                    centre = sum * 0.25f;
                    return true;
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }
        private static void EnsureSegmentGraph(LevelData ld)
        {
            if (ld == null || ld.Segments == null)
                return;
            if (s_segGraphLevel == ld &&
                s_segCenters != null &&
                s_segCenters.Length == ld.Segments.Length)
            {
                if (Time.time >= s_doorCacheAt)
                    RefreshDoorCache();
                return;
            }
            int n = ld.Segments.Length;
            s_segCenters = new Vector3[n];
            var byPortal =
                new Dictionary<int, List<int>>();
            for (int i = 0; i < n; i++)
            {
                s_segCenters[i] = ld.Segments[i].Center;
                int[] ports = ld.Segments[i].Portals;
                if (ports == null) continue;
                foreach (int pid in ports)
                {
                    if (pid < 0) continue;
                    List<int> lst;
                    if (!byPortal.TryGetValue(pid, out lst))
                        byPortal[pid] = lst =
                            new List<int>();
                    if (!lst.Contains(i)) lst.Add(i);
                }
            }
            s_segAdjacency = new int[n][];
            s_segAdjPortals = new int[n][];
            s_portalCenters =
                new Dictionary<int, Vector3>();
            for (int i = 0; i < n; i++)
            {
                var adj = new List<int>();
                var adjP = new List<int>();
                int[] ports = ld.Segments[i].Portals;
                if (ports != null)
                    foreach (int pid in ports)
                    {
                        if (pid < 0) continue;
                        if (!s_portalCenters
                                .ContainsKey(pid))
                        {
                            Vector3 c;
                            if (PortalCentre(ld, i, pid,
                                    out c))
                                s_portalCenters[pid] = c;
                        }
                        List<int> segs;
                        if (!byPortal.TryGetValue(pid,
                                out segs))
                            continue;
                        foreach (int nb in segs)
                        {
                            if (nb == i) continue;
                            bool dup = false;
                            for (int k = 0;
                                 k < adj.Count; k++)
                                if (adj[k] == nb &&
                                    adjP[k] == pid)
                                    dup = true;
                            if (!dup)
                            {
                                adj.Add(nb);
                                adjP.Add(pid);
                            }
                        }
                    }
                s_segAdjacency[i] = adj.ToArray();
                s_segAdjPortals[i] = adjP.ToArray();
            }
            s_segBaseCosts = new float[n][];
            for (int i = 0; i < n; i++)
            {
                int[] adj = s_segAdjacency[i];
                s_segBaseCosts[i] = new float[adj.Length];
                for (int k = 0; k < adj.Length; k++)
                {
                    Vector3 pc;
                    int pid = s_segAdjPortals[i][k];
                    s_segBaseCosts[i][k] =
                        s_portalCenters.TryGetValue(pid,
                            out pc)
                        ? Vector3.Distance(
                              s_segCenters[i], pc) +
                          Vector3.Distance(pc,
                              s_segCenters[adj[k]])
                        : Vector3.Distance(
                              s_segCenters[i],
                              s_segCenters[adj[k]]);
                }
            }
            s_segGraphLevel = ld;
            RefreshDoorCache();
            Debug.Log(kTag + " objective segment graph: " +
                n + " segments, " +
                s_portalCenters.Count + " portals.");
        }
        private static void RefreshDoorCache()
        {
            s_doorCacheAt = Time.time + 5f;
            try
            {
                var doors = new List<DoorBase>();
                foreach (DoorBase d in Resources
                             .FindObjectsOfTypeAll<DoorBase>())
                    if (d != null && d.gameObject != null &&
                        d.gameObject.scene.name != null)
                        doors.Add(d);
                s_doorCache = doors.ToArray();
                var circs =
                    new List<CircularDoorController>();
                foreach (CircularDoorController c in
                         Resources.FindObjectsOfTypeAll
                             <CircularDoorController>())
                    if (c != null && c.gameObject != null &&
                        c.gameObject.scene.name != null)
                        circs.Add(c);
                s_circDoorCache = circs.ToArray();
                // Door binding (Dec 25: attempts=45
                // refused=0 yet wedged -- binding was
                // unlogged). Bind by Portal first, then
                // by position: a door whose Portal is
                // unbound/duplicate binds to the nearest
                // portal centre within 6 m. Log the
                // census whenever it changes.
                s_portalDoor =
                    new Dictionary<int, DoorBase>();
                int portalBound = 0, posBound = 0,
                    unbound = 0, locked = 0;
                if (s_doorCache != null)
                {
                    foreach (DoorBase d in s_doorCache)
                        if (d != null && d.Portal >= 0 &&
                            !s_portalDoor.ContainsKey(
                                d.Portal))
                        {
                            s_portalDoor[d.Portal] = d;
                            portalBound++;
                        }
                    foreach (DoorBase d in s_doorCache)
                    {
                        if (d == null) continue;
                        if (d.LockType != DoorLock.NONE)
                            locked++;
                        bool bound = d.Portal >= 0 &&
                            s_portalDoor.ContainsKey(
                                d.Portal) &&
                            s_portalDoor[d.Portal] == d;
                        if (bound) continue;
                        int bestPid = -1;
                        float bestDist = 6f;
                        if (s_portalCenters != null &&
                            d.transform != null)
                            foreach (KeyValuePair<int,
                                         Vector3> kv in
                                     s_portalCenters)
                            {
                                if (s_portalDoor
                                        .ContainsKey(kv.Key))
                                    continue;
                                float dist = Vector3
                                    .Distance(
                                        d.transform
                                            .position,
                                        kv.Value);
                                if (dist < bestDist)
                                {
                                    bestDist = dist;
                                    bestPid = kv.Key;
                                }
                            }
                        if (bestPid >= 0)
                        {
                            s_portalDoor[bestPid] = d;
                            posBound++;
                        }
                        else unbound++;
                    }
                }
                // Active forcefields (live scene).
                s_forcefieldPos = new List<Vector3>();
                s_forcefieldSegs = new HashSet<int>();
                try
                {
                    foreach (Forcefield ff in
                             UnityEngine.Object
                                 .FindObjectsOfType
                                     <Forcefield>())
                    {
                        if (ff == null ||
                            ff.gameObject == null ||
                            !ff.gameObject.activeSelf)
                            continue;
                        s_forcefieldPos.Add(
                            ff.transform.position);
                        if (ff.SegmentIndex >= 0)
                            s_forcefieldSegs.Add(
                                ff.SegmentIndex);
                    }
                }
                catch (Exception) { }
                // Unbroken glass panes (sidecar).
                s_glassPos = new List<Vector3>();
                try
                {
                    D3Sidecar.SidecarData sc =
                        D3Sidecar.Get();
                    if (sc != null && sc.Glass != null)
                        foreach (D3Sidecar.GlassRecord g
                                 in sc.Glass)
                            if (g != null &&
                                !GlassGuard
                                    .IsBrokenPaneNear(
                                        g.Pos, 3f))
                                s_glassPos.Add(g.Pos);
                }
                catch (Exception) { }
                string sig = "doors=" +
                    (s_doorCache == null
                        ? 0 : s_doorCache.Length) +
                    " portalBound=" + portalBound +
                    " posBound=" + posBound +
                    " unbound=" + unbound +
                    " locked=" + locked +
                    " circ=" +
                    (s_circDoorCache == null
                        ? 0 : s_circDoorCache.Length) +
                    " forcefields=" +
                    s_forcefieldPos.Count +
                    " glass=" + s_glassPos.Count;
                if (sig != s_doorBindSignature)
                {
                    s_doorBindSignature = sig;
                    Debug.Log(kTag + " objective door " +
                        "binding census: " + sig +
                        " portalDoor=" +
                        s_portalDoor.Count + ".");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " objective door cache " +
                    "refresh failed (fail open): " +
                    ex.Message);
                s_doorCache = null;
                s_circDoorCache = null;
                s_portalDoor = null;
            }
        }
        // Passability of a straight edge a->b against
        // locked doors / active forcefields / unbroken
        // glass. A blocker within 3 m of the edge line
        // (D3 nav edges pass <=0.31 m from their door
        // on L5) makes the edge impassable. Closed
        // UNLOCKED doors are passable (opened on
        // approach) and reported via closedDoor.
        private static bool EdgeBlocker(Vector3 a,
            Vector3 b, out string kind,
            out bool closedDoor)
        {
            kind = null;
            closedDoor = false;
            try
            {
                if (s_doorCache != null)
                    foreach (DoorBase door in s_doorCache)
                    {
                        if (door == null ||
                            door.transform == null)
                            continue;
                        if (PointSegmentDist(
                                door.transform.position,
                                a, b) > 3f)
                            continue;
                        if (door.LockType !=
                                DoorLock.NONE &&
                            !door.RobotCanUse)
                        {
                            kind = "locked-door";
                            return true;
                        }
                        if (!DoorIsOpen(door))
                            closedDoor = true;
                    }
                if (s_circDoorCache != null)
                    foreach (CircularDoorController circ
                             in s_circDoorCache)
                    {
                        if (circ == null)
                            continue;
                        if (PointSegmentDist(
                                circ.ClosedPosition,
                                a, b) > 3f)
                            continue;
                        if (circ.Locked)
                        {
                            kind = "locked-prop-door";
                            return true;
                        }
                        closedDoor = true;
                    }
                foreach (Vector3 fp in s_forcefieldPos)
                    if (PointSegmentDist(fp, a, b) <= 3f)
                    {
                        kind = "forcefield";
                        return true;
                    }
                foreach (Vector3 gp in s_glassPos)
                    if (PointSegmentDist(gp, a, b) <= 3f)
                    {
                        kind = "glass";
                        return true;
                    }
            }
            catch (Exception) { }
            return false;
        }
        // Containing segment, else nearest-centre
        // fallback (outside-spawn assignment). Returns
        // -1 only with no level data. outside=true when
        // the fallback was used.
        private static int ResolveSegment(LevelData ld,
            Vector3 pos, int hint, out bool outside)
        {
            outside = false;
            if (ld == null || ld.Segments == null ||
                ld.Segments.Length == 0)
                return -1;
            int seg = -1;
            try
            {
                seg = ld
                    .FindSegmentContainingWorldPosition(
                        pos, hint);
            }
            catch (Exception) { }
            if (seg >= 0) return seg;
            outside = true;
            EnsureSegmentGraph(ld);
            if (s_segCenters == null) return -1;
            var distSq = new float[s_segCenters.Length];
            for (int i = 0; i < s_segCenters.Length; i++)
                distSq[i] = (s_segCenters[i] - pos)
                    .sqrMagnitude;
            return ObjectiveNearestSegment(distSq);
        }
        private static readonly FieldInfo
            s_robotMovingObjectField = AccessTools.Field(
                typeof(Robot), "c_moving_object");
        private static readonly FieldInfo
            s_robotNextModeField = AccessTools.Field(
                typeof(Robot), "AI_next_mode");
        private static readonly FieldInfo s_movingSegField =
            AccessTools.Field(typeof(MovingObject),
                "m_curr_segment_index");
        private static readonly FieldInfo
            s_movingLastSegField = AccessTools.Field(
                typeof(MovingObject),
                "m_last_known_valid_segment_index");
        private static void AssignSegment(Robot robot,
            int seg)
        {
            if (robot == null || seg < 0) return;
            robot.m_current_segment = seg;
            try
            {
                MovingObject mo =
                    s_robotMovingObjectField == null
                    ? null
                    : s_robotMovingObjectField.GetValue(
                        robot) as MovingObject;
                if (mo != null)
                {
                    if (s_movingSegField != null)
                        s_movingSegField.SetValue(mo, seg);
                    if (s_movingLastSegField != null)
                        s_movingLastSegField.SetValue(
                            mo, seg);
                }
            }
            catch (Exception) { }
        }
        // Dec 26 OOW B validated spawn heal: an
        // objective bot outside every segment teleports
        // to the nearest VALIDATED-INSIDE nav node
        // within 15 m (the old heal used the nearest
        // node unchecked -- Matcen34 node 16:5 is itself
        // outside), else the nearest segment centre.
        // AssignSegment always lands. Returns true when
        // teleported. Node inside-ness cached per level.
        private static readonly Dictionary<string, bool>
            s_navNodeInside = new Dictionary<string, bool>();
        private static bool HealOutsideSpawn(Robot robot,
            RobotObjective o, string why)
        {
            try
            {
                if (robot == null ||
                    robot.transform == null)
                    return false;
                LevelData ld = GameManager.m_level_data;
                if (ld == null) return false;
                Vector3 pos = robot.transform.position;
                bool outside;
                int seg = ResolveSegment(ld, pos,
                    robot.m_current_segment, out outside);
                if (seg >= 0) AssignSegment(robot, seg);
                if (!outside) return false;
                string bestKey = null;
                Vector3 bestPos = Vector3.zero;
                float bestDist = 15f;
                GuidebotBnodes.BNodeGraph g =
                    GuidebotBnodes.GetGraph();
                if (g != null && g.Nodes != null)
                    foreach (KeyValuePair<string, Vector3>
                                 kv in g.Nodes)
                    {
                        float d = Vector3.Distance(pos,
                            kv.Value);
                        if (d > bestDist) continue;
                        bool inside;
                        if (!s_navNodeInside.TryGetValue(
                                kv.Key, out inside))
                        {
                            bool nodeOutside;
                            int nodeSeg = ResolveSegment(
                                ld, kv.Value, -1,
                                out nodeOutside);
                            inside = !nodeOutside &&
                                     nodeSeg >= 0;
                            s_navNodeInside[kv.Key] =
                                inside;
                        }
                        if (!inside) continue;
                        bestDist = d;
                        bestKey = kv.Key;
                        bestPos = kv.Value;
                    }
                int kind = OutsideHealKind(true,
                    bestKey != null);
                Vector3 dest;
                string destDesc;
                if (kind == 1)
                {
                    dest = bestPos;
                    destDesc = "validated nav node " +
                        bestKey;
                }
                else
                {
                    EnsureSegmentGraph(ld);
                    if (seg < 0 || s_segCenters == null ||
                        seg >= s_segCenters.Length)
                        return false;
                    dest = s_segCenters[seg];
                    destDesc = "segment " + seg +
                        " centre (no inside nav node " +
                        "within 15 m)";
                }
                robot.transform.position = dest;
                if (robot.c_rigidbody != null)
                    robot.c_rigidbody.velocity =
                        Vector3.zero;
                bool destOutside;
                int destSeg = ResolveSegment(ld, dest,
                    seg, out destOutside);
                if (destSeg >= 0)
                    AssignSegment(robot, destSeg);
                if (o != null)
                {
                    o.HasRoute = false;
                    o.NextPlanAt = 0f;
                    o.OutsideHealDone = true;
                    o.StuckSince = Time.time;
                    o.StuckPos = dest;
                }
                Debug.Log(kTag + " objective bot " +
                    "outside-spawn heal (" + why + ") to " +
                    destDesc + " at " + dest +
                    " validatedInside=" + !destOutside +
                    " seg=" + destSeg + ".");
                return true;
            }
            catch (Exception) { return false; }
        }
        private static readonly MethodInfo s_setAiMode =
            AccessTools.Method(typeof(Robot),
                "set_AI_mode");
        private static readonly MethodInfo
            s_activateRobot = AccessTools.Method(
                typeof(RobotManager), "ActivateRobot");
        private static void EnsureObjectiveActivation(
            RobotObjective o)
        {
            Robot robot = o.Robot;
            bool ghosted = IsGhostedRobot(robot);
            bool wasInactive =
                !robot.gameObject.activeSelf;
            if (ObjectiveShouldRevive(
                    robot.gameObject.activeSelf,
                    robot.m_hp > 0f, ghosted))
            {
                robot.gameObject.SetActive(true);
                o.Revives++;
                Debug.Log(kTag + " objective bot REVIVED " +
                    "(was inactive) target " +
                    o.TargetName + " pos " +
                    robot.transform.position +
                    " revives=" + o.Revives);
            }
            try
            {
                if (s_activateRobot != null &&
                    (wasInactive ||
                     robot.AI_mode == AIModeType.ASLEEP))
                    s_activateRobot.Invoke(null,
                        new object[] { robot, true });
            }
            catch (Exception) { }
            // Proper mode entry: set_AI_mode, never a
            // field write. Refresh move_timer + queue
            // PATHFIND as next mode so stock
            // DoModePathfind can never sleep the bot.
            try
            {
                if (robot.AI_mode != AIModeType.PATHFIND &&
                    robot.AI_mode != AIModeType.DYING)
                {
                    if (s_setAiMode != null)
                        s_setAiMode.Invoke(robot,
                            new object[] {
                                AIModeType.PATHFIND, 5f });
                    else
                        robot.AI_mode =
                            AIModeType.PATHFIND;
                }
            }
            catch (Exception)
            {
                robot.AI_mode = AIModeType.PATHFIND;
            }
            try
            {
                if (s_robotNextModeField != null)
                    s_robotNextModeField.SetValue(robot,
                        AIModeType.PATHFIND);
            }
            catch (Exception) { }
            robot.move_timer =
                ObjectiveMoveTimer(robot.move_timer);
        }
        private static float PortalEdgeCost(
            RobotObjective o, int fromSeg, int toSeg,
            int portalId)
        {
            Vector3 pc;
            float cost;
            if (s_portalCenters != null &&
                s_portalCenters.TryGetValue(portalId,
                    out pc))
                cost = Vector3.Distance(
                        s_segCenters[fromSeg], pc) +
                    Vector3.Distance(pc,
                        s_segCenters[toSeg]);
            else
                cost = Vector3.Distance(
                    s_segCenters[fromSeg],
                    s_segCenters[toSeg]);
            float expiry;
            bool learned = o.BlockedPortals
                .TryGetValue(portalId, out expiry) &&
                Time.time < expiry;
            bool lockedDoor = false;
            bool closedDoor = false;
            DoorBase door;
            if (s_portalDoor != null &&
                s_portalDoor.TryGetValue(portalId,
                    out door) && door != null)
            {
                if (door.LockType != DoorLock.NONE &&
                    !door.RobotCanUse)
                    lockedDoor = true;
                else if (!DoorIsOpen(door))
                    closedDoor = true;
            }
            // Forcefield segment / glass at the portal
            // centre blocks the portal outright.
            bool forcefield =
                s_forcefieldSegs.Contains(fromSeg) ||
                s_forcefieldSegs.Contains(toSeg);
            bool glass = false;
            Vector3 pc2;
            if (s_portalCenters != null &&
                s_portalCenters.TryGetValue(portalId,
                    out pc2))
            {
                string kind;
                bool cd;
                // Edge through the portal centre: any
                // blocker on either half blocks it.
                if (EdgeBlocker(s_segCenters[fromSeg],
                        pc2, out kind, out cd) ||
                    EdgeBlocker(pc2,
                        s_segCenters[toSeg],
                        out kind, out cd))
                {
                    if (kind == "glass") glass = true;
                    else if (kind == "forcefield")
                        forcefield = true;
                    else lockedDoor = true;
                }
                if (cd) closedDoor = true;
            }
            return ObjectiveEdgeCost(cost, learned,
                lockedDoor, forcefield, glass,
                closedDoor);
        }
        private static readonly MethodInfo s_doorIsOpen =
            AccessTools.Method(typeof(DoorBase), "IsOpen");
        private static bool DoorIsOpen(DoorBase door)
        {
            try
            {
                if (door.m_door_open) return true;
                if (s_doorIsOpen != null)
                {
                    object v = s_doorIsOpen.Invoke(
                        door, null);
                    return v is bool && (bool)v;
                }
            }
            catch (Exception) { }
            return false;
        }
        private static void ProbeDoorLog(
            DoorBase door, RobotObjective o,
            string what)
        {
            if (!D3ProbeEnabled() || door == null)
                return;
            int id = door.GetInstanceID();
            // Separate rate-limit key per outcome: the
            // old per-door key let open-attempt suppress
            // open-invoked/REFUSED for 5 s, so attempts=45
            // refused=0 could not bind why bots wedged.
            int key = id * 31 +
                (what == null ? 0 : what.GetHashCode());
            float next;
            if (s_probeDoorLogAt.TryGetValue(key,
                    out next) && Time.time < next)
                return;
            s_probeDoorLogAt[key] = Time.time + 5f;
            Debug.Log(kTag + " [D3PROBE] door " + what +
                " door=" + door.gameObject.name +
                " id=" + id +
                " portal=" + door.Portal +
                " bound=" + (s_portalDoor != null &&
                    door.Portal >= 0 &&
                    s_portalDoor.ContainsKey(
                        door.Portal)) +
                " lock=" + door.LockType +
                " robotCanUse=" + door.RobotCanUse +
                " activeSelf=" +
                    door.gameObject.activeSelf +
                " pos=" + door.transform.position +
                " bot=" + (o != null && o.Robot != null
                    ? o.Robot.GetInstanceID().ToString()
                    : "?") +
                " target=" + (o != null
                    ? (o.TargetName ?? "?") : "?") +
                " (rate-limited per door 5s)");
        }
        private static void TryOpenDoor(DoorBase door,
            RobotObjective o = null)
        {
            try
            {
                if (door == null || DoorIsOpen(door))
                    return;
                s_probeDoorAttempt++;
                ProbeDoorLog(door, o, "open-attempt");
                if (door.LockType != DoorLock.NONE &&
                    !door.RobotCanUse)
                {
                    s_probeDoorRefused++;
                    ProbeDoorLog(door, o,
                        "open-REFUSED locked+" +
                        "!RobotCanUse");
                    return;
                }
                if (!door.gameObject.activeSelf)
                    door.gameObject.SetActive(true);
                MethodInfo open = door.GetType().GetMethod(
                    "OpenDoor",
                    new Type[] { typeof(bool),
                        typeof(bool), typeof(bool),
                        typeof(float) });
                if (open != null)
                {
                    open.Invoke(door, new object[] {
                        false, false, false, 1f });
                    ProbeDoorLog(door, o,
                        "open-invoked result_open=" +
                        DoorIsOpen(door));
                }
                else
                {
                    s_probeDoorRefused++;
                    ProbeDoorLog(door, o,
                        "open-REFUSED no OpenDoor " +
                        "method on " +
                        door.GetType().Name);
                }
            }
            catch (Exception ex)
            {
                s_probeDoorRefused++;
                ProbeDoorLog(door, o,
                    "open-REFUSED exception " +
                    ex.Message);
            }
        }
        // Door proximity handling: open unlocked doors
        // near the bot or on its steering line, and
        // activate circular doors in reach.
        private static void TickObjectiveDoors(
            RobotObjective o, Vector3 pos, Vector3 dest)
        {
            if (Time.time < o.NextDoorAt) return;
            o.NextDoorAt = Time.time + 0.5f;
            if (s_doorCache != null)
                foreach (DoorBase door in s_doorCache)
                {
                    if (door == null ||
                        door.transform == null)
                        continue;
                    Vector3 dp = door.transform.position;
                    // Open early (14 m / on steering
                    // line): a bot at 8 m/s reaches a
                    // 7 m door in <1 s, before it opens.
                    if (Vector3.Distance(pos, dp) <= 14f ||
                        PointSegmentDist(dp, pos, dest) <=
                            4f)
                        TryOpenDoor(door, o);
                }
            if (s_circDoorCache != null)
                foreach (CircularDoorController circ in
                         s_circDoorCache)
                {
                    if (circ == null)
                        continue;
                    // Activate() bypasses the lock
                    // (script authority); objective bots
                    // must never open a locked prop door.
                    if (circ.Locked) continue;
                    if (Vector3.Distance(pos,
                            circ.ClosedPosition) <= 14f ||
                        PointSegmentDist(
                            circ.ClosedPosition,
                            pos, dest) <= 4f)
                    {
                        try { circ.Activate(); }
                        catch (Exception) { }
                    }
                }
        }
        private static float PointSegmentDist(Vector3 p,
            Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 0.0001f)
                return Vector3.Distance(p, a);
            float t = Vector3.Dot(p - a, ab) / lenSq;
            t = Math.Max(0f, Math.Min(1f, t));
            return Vector3.Distance(p, a + ab * t);
        }
        // Mid-path portal route to the current anchor
        // (next D3 node, else Dallas target). Waypoints
        // are portal centres + anchor; segment centres
        // are never steering targets (they can be
        // buried in geometry).
        // D3 nav-graph route (primary): the authored
        // B-node graph GuideBot already flies, with
        // passability-infinite edges. The segment-portal
        // graph is fallback only: its portal centres sit
        // behind covered openings the physics body
        // cannot traverse (Dec 25 bad control: portal
        // 34 blocked 183x, arrived=0 at t=181.7).
        private static string NavEdgeKey(string a,
            string b)
        {
            return a + ">" + b;
        }
        private static bool NavEdgeLearnedBlocked(
            RobotObjective o, string a, string b)
        {
            float expiry;
            return (o.BlockedNavEdges.TryGetValue(
                        NavEdgeKey(a, b), out expiry) &&
                    Time.time < expiry) ||
                   (o.BlockedNavEdges.TryGetValue(
                        NavEdgeKey(b, a), out expiry) &&
                    Time.time < expiry);
        }
        private static string NearestNavNode(
            GuidebotBnodes.BNodeGraph graph, Vector3 pos,
            RobotObjective o)
        {
            string best = null;
            float bestScore = float.MaxValue;
            foreach (KeyValuePair<string, Vector3> kv in
                     graph.Nodes)
            {
                float d = Vector3.Distance(pos, kv.Value);
                if (d > 60f) continue;
                string kind;
                bool closedDoor;
                // Isolated singleton nodes (L6 Nomad
                // matcen rooms: 11:0 etc. have no edges)
                // can never route; penalize them out.
                List<GuidebotBnodes.BNodeEdge> nodeEdges;
                bool isolated =
                    !graph.Edges.TryGetValue(kv.Key,
                        out nodeEdges) ||
                    nodeEdges == null ||
                    nodeEdges.Count == 0;
                float score = d + (EdgeBlocker(pos,
                    kv.Value, out kind, out closedDoor)
                    ? 1000f : 0f) +
                    (isolated ? 10000f : 0f);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = kv.Key;
                }
            }
            return best;
        }
        private static bool PlanObjectiveNavRoute(
            RobotObjective o, Vector3 pos, Vector3 anchor,
            bool anchorIsTarget)
        {
            try
            {
                GuidebotBnodes.BNodeGraph graph =
                    GuidebotBnodes.GetGraph();
                if (graph == null || graph.Nodes == null ||
                    graph.Nodes.Count == 0)
                    return false;
                string from = NearestNavNode(graph, pos, o);
                string to = NearestNavNode(graph, anchor, o);
                if (from == null || to == null)
                    return false;
                // Entry/exit leg gate: nav graph sparse
                // or absent here (L6 NomadMainRoom
                // nearest connected node 34 m) -- the
                // passability segment graph is the
                // better route, not a 34 m blind leg.
                if (Vector3.Distance(pos,
                        graph.Nodes[from]) > 25f ||
                    Vector3.Distance(anchor,
                        graph.Nodes[to]) > 25f)
                    return false;
                // Dijkstra over nav edges, blocked =
                // infinite (never relaxed through).
                var dist = new Dictionary<string, float>();
                var prev = new Dictionary<string, string>();
                var done = new HashSet<string>();
                dist[from] = 0f;
                while (true)
                {
                    string cur = null;
                    float best = float.MaxValue;
                    foreach (KeyValuePair<string, float> kv
                             in dist)
                        if (!done.Contains(kv.Key) &&
                            kv.Value < best)
                        {
                            best = kv.Value;
                            cur = kv.Key;
                        }
                    if (cur == null || cur == to) break;
                    done.Add(cur);
                    List<GuidebotBnodes.BNodeEdge> edges;
                    if (!graph.Edges.TryGetValue(cur,
                            out edges) || edges == null)
                        continue;
                    Vector3 curPos = graph.Nodes[cur];
                    foreach (GuidebotBnodes.BNodeEdge e in
                             edges)
                    {
                        if (e == null || e.To == null ||
                            done.Contains(e.To) ||
                            !graph.Nodes.ContainsKey(e.To))
                            continue;
                        Vector3 toPos = graph.Nodes[e.To];
                        string kind;
                        bool closedDoor;
                        bool blocked = EdgeBlocker(curPos,
                            toPos, out kind, out closedDoor);
                        float c = ObjectiveEdgeCost(
                            Math.Max(1f, e.Cost * 0.2f),
                            NavEdgeLearnedBlocked(o, cur,
                                e.To),
                            blocked && kind != null &&
                                kind.IndexOf("locked") >= 0,
                            blocked && kind == "forcefield",
                            blocked && kind == "glass",
                            closedDoor);
                        if (float.IsInfinity(c) ||
                            float.IsNaN(c))
                            continue;
                        float nd = best + c;
                        float oldDist;
                        if (!dist.TryGetValue(e.To,
                                out oldDist) ||
                            nd < oldDist)
                        {
                            dist[e.To] = nd;
                            prev[e.To] = cur;
                        }
                    }
                }
                if (!dist.ContainsKey(to)) return false;
                var keys = new List<string>();
                for (string cur = to; cur != null;
                     cur = prev.ContainsKey(cur)
                         ? prev[cur] : null)
                {
                    keys.Add(cur);
                    if (cur == from) break;
                }
                keys.Reverse();
                if (keys.Count == 0 || keys[0] != from)
                    return false;
                var route = new List<Vector3>();
                var routeKeys = new List<string>();
                for (int i = 0; i < keys.Count; i++)
                {
                    Vector3 wp = graph.Nodes[keys[i]];
                    if (i == 0 &&
                        Vector3.Distance(pos, wp) <= 4f &&
                        keys.Count > 1)
                        continue;
                    route.Add(wp);
                    routeKeys.Add(keys[i]);
                }
                route.Add(anchor);
                routeKeys.Add(null);
                o.Route = route;
                o.RouteKeys = routeKeys;
                o.RoutePortals = new List<int>();
                o.RouteIsNav = true;
                o.RouteIndex = 0;
                o.RouteAnchor = anchor;
                o.RouteAnchorIsTarget = anchorIsTarget;
                o.HasRoute = true;
                o.PlanFailures = 0;
                o.Replans++;
                return true;
            }
            catch (Exception ex)
            {
                if (ObjectiveLogDue(Time.time,
                        o.NextPlanLogAt))
                {
                    o.NextPlanLogAt = Time.time + 30f;
                    Debug.Log(kTag + " objective nav " +
                        "route plan failed (segment " +
                        "fallback): " + ex.Message);
                }
                return false;
            }
        }
        private static bool PlanObjectiveRoute(
            RobotObjective o, Vector3 pos, Vector3 anchor,
            bool anchorIsTarget)
        {
            if (PlanObjectiveNavRoute(o, pos, anchor,
                    anchorIsTarget))
                return true;
            return PlanObjectiveSegmentRoute(o, pos,
                anchor, anchorIsTarget);
        }
        private static bool PlanObjectiveSegmentRoute(
            RobotObjective o, Vector3 pos, Vector3 anchor,
            bool anchorIsTarget)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return false;
                EnsureSegmentGraph(ld);
                bool outFrom, outTo;
                int from = ResolveSegment(ld, pos,
                    o.Robot.m_current_segment, out outFrom);
                int to = ResolveSegment(ld, anchor, -1,
                    out outTo);
                if (from < 0 || to < 0)
                    return PlanFailed(o, from, to);
                AssignSegment(o.Robot, from);
                var route = new List<Vector3>();
                var portals = new List<int>();
                if (from == to)
                {
                    route.Add(anchor);
                }
                else
                {
                    int n = s_segAdjacency.Length;
                    var costs = new float[n][];
                    for (int i = 0; i < n; i++)
                    {
                        int[] adj = s_segAdjacency[i];
                        bool dirty = false;
                        for (int k = 0; k < adj.Length; k++)
                        {
                            int pid =
                                s_segAdjPortals[i][k];
                            float expiry;
                            DoorBase door;
                            if ((o.BlockedPortals
                                     .TryGetValue(pid,
                                         out expiry) &&
                                 Time.time < expiry) ||
                                (s_portalDoor != null &&
                                 s_portalDoor.TryGetValue(
                                     pid, out door) &&
                                 door != null &&
                                 (door.LockType !=
                                      DoorLock.NONE ||
                                  !DoorIsOpen(door))) ||
                                s_forcefieldSegs
                                    .Contains(i) ||
                                s_glassPos.Count > 0)
                                dirty = true;
                        }
                        if (!dirty)
                        {
                            costs[i] = s_segBaseCosts[i];
                            continue;
                        }
                        costs[i] = new float[adj.Length];
                        for (int k = 0; k < adj.Length; k++)
                            costs[i][k] = PortalEdgeCost(o,
                                i, adj[k],
                                s_segAdjPortals[i][k]);
                    }
                    int[] chain = ObjectiveSegmentRoute(
                        s_segAdjacency, costs, from, to);
                    if (chain == null)
                        return PlanFailed(o, from, to);
                    for (int i = 0; i + 1 < chain.Length;
                         i++)
                    {
                        int a = chain[i];
                        int b = chain[i + 1];
                        int pid = -1;
                        for (int k = 0;
                             k < s_segAdjacency[a].Length;
                             k++)
                            if (s_segAdjacency[a][k] == b)
                            {
                                pid =
                                    s_segAdjPortals[a][k];
                                break;
                            }
                        Vector3 pc;
                        if (pid >= 0 &&
                            s_portalCenters.TryGetValue(
                                pid, out pc))
                        {
                            if (Vector3.Distance(pos, pc) >
                                2f)
                            {
                                route.Add(pc);
                                portals.Add(pid);
                            }
                        }
                    }
                    route.Add(anchor);
                }
                o.Route = route;
                o.RouteKeys = null;
                o.RouteIsNav = false;
                o.RoutePortals = portals;
                o.RouteIndex = 0;
                o.RouteAnchor = anchor;
                o.RouteAnchorIsTarget = anchorIsTarget;
                o.HasRoute = true;
                o.PlanFailures = 0;
                o.Replans++;
                return true;
            }
            catch (Exception ex)
            {
                if (ObjectiveLogDue(Time.time,
                        o.NextPlanLogAt))
                {
                    o.NextPlanLogAt = Time.time + 30f;
                    Debug.Log(kTag + " objective route " +
                        "plan failed (fail open): " +
                        ex.Message);
                }
                return PlanFailed(o, -1, -1);
            }
        }
        private static bool PlanFailed(RobotObjective o,
            int from, int to)
        {
            o.PlanFailures++;
            o.NextPlanAt = Time.time +
                ObjectivePlanBackoff(o.PlanFailures);
            o.HasRoute = false;
            if (ObjectiveLogDue(Time.time,
                    o.NextPlanLogAt))
            {
                o.NextPlanLogAt = Time.time + 30f;
                Debug.Log(kTag + " objective " +
                    o.TargetName + " route unresolved " +
                    "from=" + from + " to=" + to +
                    " failures=" + o.PlanFailures +
                    " backoff=" +
                    ObjectivePlanBackoff(o.PlanFailures) +
                    "s (rate-limited).");
            }
            return false;
        }
        private static string ObjectiveProbe(
            RobotObjective o, Vector3 pos, Vector3 dest)
        {
            Robot r = o.Robot;
            Rigidbody rb = r.c_rigidbody;
            return "activeSelf=" +
                r.gameObject.activeSelf +
                " mode=" + r.AI_mode +
                " move_timer=" +
                r.move_timer.ToString("F1") +
                " segment=" + r.m_current_segment +
                " vel=" + (rb != null
                    ? rb.velocity.magnitude
                        .ToString("F1") : "norb") +
                " pos=" + pos + " dest=" + dest +
                " target=" + o.TargetName +
                " node=" + o.Index + "/" +
                (o.Nodes == null ? 0 : o.Nodes.Count) +
                " route=" + o.RouteIndex + "/" +
                (o.Route == null ? 0 : o.Route.Count) +
                " replans=" + o.Replans +
                " revives=" + o.Revives;
        }
        private static void TickRobotObjectives(float dt)
        {
            for (int i = s_robotObjectives.Count - 1;
                 i >= 0; i--)
            {
                RobotObjective o = s_robotObjectives[i];
                if (o.Robot == null || o.Robot.m_hp <= 0f)
                {
                    RemoveObjectiveAt(i, false);
                    continue;
                }
                try
                {
                    TickOneObjective(o, i, dt);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " objective tick " +
                        "failed (removing): " + ex.Message);
                    RemoveObjectiveAt(i, false);
                }
            }
            TickObjectiveSummary();
            TickD3Probe();
            TickOrphanObjectiveScan();
            TickPlacedWakeHeal();
        }
        private static void TickOneObjective(
            RobotObjective o, int index, float dt)
        {
            Robot robot = o.Robot;
            if (ItemNanGuard.IsQuarantined(
                    robot.GetInstanceID()))
                return;
            EnsureObjectiveActivation(o);
            EvaderMotion ev =
                robot.GetComponent<EvaderMotion>();
            if (ev != null)
                ev.SuppressGoal(true);
            Vector3 pos = robot.transform.position;
            LevelData ld = GameManager.m_level_data;
            bool outside = false;
            int seg = -1;
            if (ld != null)
            {
                seg = ResolveSegment(ld, pos,
                    robot.m_current_segment, out outside);
                if (seg >= 0)
                    AssignSegment(robot, seg);
                if (outside)
                {
                    // Dec 26 OOW B: validated heal
                    // (inside nav node else segment
                    // centre), repeat-gated 10 s as
                    // iter4 (heal-once was OOW 529).
                    bool healed = false;
                    if (Time.time >= o.NextOutsideHealAt)
                    {
                        o.NextOutsideHealAt =
                            Time.time + 10f;
                        healed = HealOutsideSpawn(robot,
                            o, "objective-tick");
                        if (healed)
                            pos = robot.transform.position;
                    }
                    if (!healed && !o.OutsideLogged)
                    {
                        o.OutsideLogged = true;
                        Debug.Log(kTag + " objective bot " +
                            "outside every segment at " +
                            pos + " target " +
                            o.TargetName +
                            " assigned nearest segment " +
                            seg + " (once per bot).");
                    }
                }
            }
            // Target dead: release to stock AI.
            if (o.HasTarget && o.TargetName != null &&
                s_store != null)
            {
                float shields;
                if (s_store.Shields.TryGetValue(
                        o.TargetName, out shields) &&
                    shields <= 0f)
                {
                    Debug.Log(kTag + " objective " +
                        o.TargetName + " destroyed; bot " +
                        "released to stock AI.");
                    ReleaseObjective(o, index);
                    return;
                }
            }
            // Attack gate: surface range, even with path
            // nodes remaining (cross-wired path ends at
            // the opposite reactor never trigger this:
            // the Dallas target is the attack object).
            if (o.HasTarget &&
                ObjectiveInAttackRange(
                    ObjectiveSurfaceDist(o, pos)))
            {
                TickObjectiveAttack(o, pos);
                return;
            }
            // Advance D3 nodes already reached/passed.
            while (o.Nodes != null &&
                   o.Index < o.Nodes.Count &&
                   Vector3.Distance(pos,
                       o.Nodes[o.Index]) <=
                       kObjectiveNodeRadiusM)
            {
                o.Index++;
                o.HasRoute = false;
                // AnchorStuckCount NOT reset here: node
                // advance resetting it made the escape
                // ladder unreachable (Dec 25). Only
                // real progress resets it (below).
                o.StuckSince = Time.time;
                o.StuckPos = pos;
            }
            // Real-progress reset for the escape ladder.
            if (!o.HasProgressPos ||
                Vector3.Distance(pos, o.ProgressPos) >
                    12f)
            {
                o.ProgressPos = pos;
                o.HasProgressPos = true;
                o.AnchorStuckCount = 0;
            }
            bool hasAnchor;
            bool anchorIsTarget;
            Vector3 anchor;
            // With a Dallas target, route nav-direct to
            // the target: D3 path nodes are route
            // guidance, not mandatory anchors (sequential
            // node anchors re-aimed through the same
            // blocked crossing 52x in flight 3). Follow-
            // path-only objectives (L6 Nomad route-in)
            // keep sequential node anchors.
            if (o.HasTarget)
            {
                anchor = o.TargetPos;
                anchorIsTarget = true;
                hasAnchor = true;
            }
            else if (o.Nodes != null &&
                     o.Index < o.Nodes.Count)
            {
                anchor = o.Nodes[o.Index];
                anchorIsTarget = false;
                hasAnchor = true;
            }
            else if (o.HasTarget)
            {
                anchor = o.TargetPos;
                anchorIsTarget = true;
                hasAnchor = true;
            }
            else
            {
                // Follow-path route-in complete (L6/L13
                // second case): release to stock AI
                // instead of holding PATHFIND forever.
                Debug.Log(kTag + " follow-path objective " +
                    "complete path " + o.PathName +
                    "; bot released to stock AI.");
                int doneGid = o.GoalUid;
                Robot doneBot = o.Robot;
                ReleaseObjective(o, index);
                if (doneGid >= 0)
                    OnGoalCompleteExternal(doneGid,
                        doneBot != null
                            ? "robot:" +
                              doneBot.GetInstanceID()
                            : null, 2);
                return;
            }
            if (!hasAnchor) return;
            // (Re)plan when route missing/exhausted or
            // anchor changed, respecting failure backoff.
            bool routeDone = !o.HasRoute || o.Route == null ||
                o.RouteIndex >= o.Route.Count;
            bool anchorChanged = o.HasRoute &&
                (Vector3.Distance(o.RouteAnchor, anchor) >
                    0.5f ||
                 o.RouteAnchorIsTarget != anchorIsTarget);
            if ((routeDone || anchorChanged) &&
                Time.time >= o.NextPlanAt)
                PlanObjectiveRoute(o, pos, anchor,
                    anchorIsTarget);
            Vector3 dest;
            if (o.HasRoute && o.Route != null &&
                o.RouteIndex < o.Route.Count)
                dest = o.Route[o.RouteIndex];
            else
                dest = anchor;
            // Advance route waypoints reached: radius
            // 4 m OR passed the waypoint plane toward
            // the next waypoint (centres inside geometry
            // a bot-radius away wedged radius-only
            // advance at 2.5 m).
            while (o.HasRoute && o.Route != null &&
                   o.RouteIndex < o.Route.Count - 1)
            {
                Vector3 wp = o.Route[o.RouteIndex];
                Vector3 next =
                    o.Route[o.RouteIndex + 1];
                bool passedPlane =
                    Vector3.Distance(pos, wp) <= 8f &&
                    Vector3.Dot(pos - wp,
                        next - wp) > 0f;
                if (!ObjectiveWaypointReached(
                        Vector3.Distance(pos, wp),
                        passedPlane))
                    break;
                o.PrevWaypoint = wp;
                o.HasPrevWaypoint = true;
                o.RouteIndex++;
                dest = o.Route[o.RouteIndex];
                o.StuckSince = Time.time;
                o.StuckPos = pos;
            }
            float destDist = Vector3.Distance(pos, dest);
            // Queue-aware: friendly objective bot ahead
            // = waiting in queue, not stuck.
            bool queueBlockedNow = false;
            if (destDist > 1f)
            {
                Vector3 toDest = (dest - pos) / destDist;
                foreach (RobotObjective other in
                         s_robotObjectives)
                {
                    if (other == o ||
                        other.Robot == null)
                        continue;
                    Vector3 op = other.Robot
                        .transform.position;
                    float od = Vector3.Distance(pos, op);
                    float ahead = od > 0.01f
                        ? Vector3.Dot((op - pos) / od,
                              toDest) : 0f;
                    if (ObjectiveQueueBlocked(od, ahead))
                    {
                        queueBlockedNow = true;
                        if (o.QueuedSince <= 0f)
                            o.QueuedSince = Time.time;
                        if (ObjectiveQueueExempts(
                                Time.time - o.QueuedSince))
                        {
                            o.QueuedUntil =
                                Time.time + 2f;
                            o.StuckSince = Time.time;
                            o.StuckPos = pos;
                        }
                        break;
                    }
                }
            }
            if (!queueBlockedNow)
                o.QueuedSince = 0f;
            float moved = Vector3.Distance(pos,
                o.StuckPos);
            if (moved > 4f)
            {
                o.StuckSince = Time.time;
                o.StuckPos = pos;
                o.QueuedSince = 0f;
            }
            else if (ObjectiveIsStuck(moved,
                         Time.time - o.StuckSince,
                         destDist))
            {
                HandleObjectiveStuck(o, pos, dest, outside,
                    seg, anchor, anchorIsTarget);
                return;
            }
            o.ProbeDest = dest;
            o.HasProbeDest = true;
            TickObjectiveDoors(o, pos, dest);
            if (ObjectiveLogDue(Time.time, o.NextProbeAt))
            {
                o.NextProbeAt = Time.time +
                    kObjectiveProbeSeconds * 6f;
                Debug.Log(kTag + " objective probe " +
                    ObjectiveProbe(o, pos, dest));
            }
            if (destDist < 0.01f) return;
            Vector3 dir = (dest - pos) / destDist;
            // Separation: objective bots funnel through
            // the same nav nodes/doors; without it they
            // pile into a static queue (bad control
            // pos cluster span ~5 m, vel>=3, no motion).
            Vector3 separation = Vector3.zero;
            foreach (RobotObjective other in
                     s_robotObjectives)
            {
                if (other == o || other.Robot == null)
                    continue;
                Vector3 op =
                    other.Robot.transform.position;
                float od = Vector3.Distance(pos, op);
                if (od > 0.01f && od < 4f)
                    separation += (pos - op) / od *
                        (4f - od) * 0.35f;
            }
            if (separation.sqrMagnitude > 0.0001f)
            {
                dir = (dir + separation).normalized;
            }
            float cruise = ObjectiveSpeedMps(robot);
            float speed = destDist < 3f
                ? Math.Min(cruise,
                      Math.Max(3f, destDist * 2f))
                : cruise;
            Rigidbody rb = robot.c_rigidbody;
            if (rb != null)
            {
                if (rb.isKinematic)
                    rb.isKinematic = false;
                rb.velocity = dir * speed;
            }
            else
                robot.transform.position = pos +
                    dir * Math.Min(destDist,
                        speed * dt);
            robot.transform.rotation =
                Quaternion.LookRotation(dir);
        }
        private static void ReleaseObjective(
            RobotObjective o, int index)
        {
            try
            {
                if (s_setAiMode != null &&
                    o.Robot.AI_mode != AIModeType.DYING)
                    s_setAiMode.Invoke(o.Robot,
                        new object[] {
                            AIModeType.SEARCHING, 3f });
            }
            catch (Exception) { }
            RemoveObjectiveAt(index, true);
        }
        private static void HandleObjectiveStuck(
            RobotObjective o, Vector3 pos, Vector3 dest,
            bool outside, int seg, Vector3 anchor,
            bool anchorIsTarget)
        {
            o.AnchorStuckCount++;
            s_probeStuck++;
            int escape = ObjectiveEscapeLevel(
                o.AnchorStuckCount);
            // Stuck raycast discriminator: name the
            // first collider toward dest (wall / door /
            // glass / forcefield / another bot).
            string blocker = "none";
            try
            {
                Vector3 toDest = dest - pos;
                float d = toDest.magnitude;
                RaycastHit hit;
                if (d > 0.01f && Physics.Raycast(pos,
                        toDest / d, out hit, d,
                        67256320) && hit.collider != null)
                    blocker = hit.collider.gameObject.name +
                        " layer=" +
                        hit.collider.gameObject.layer +
                        " dist=" +
                        hit.distance.ToString("F1");
            }
            catch (Exception) { }
            Debug.Log(kTag + " objective bot stuck " +
                ObjectiveProbe(o, pos, dest) +
                " anchorStuck=" + o.AnchorStuckCount +
                " escape=" + escape +
                " blocker=" + blocker +
                " routeIsNav=" + o.RouteIsNav + ".");
            o.StuckSince = Time.time;
            o.StuckPos = pos;
            // Outside geometry and wedged: validated
            // nudge into the nearest segment / anchor.
            if (outside && seg >= 0 &&
                s_segCenters != null &&
                seg < s_segCenters.Length)
            {
                LevelData ld = GameManager.m_level_data;
                Vector3[] candidates = new Vector3[] {
                    s_segCenters[seg], anchor };
                foreach (Vector3 cand in candidates)
                {
                    bool candOutside;
                    int candSeg = ResolveSegment(ld, cand,
                        -1, out candOutside);
                    if (!candOutside && candSeg >= 0)
                    {
                        o.Robot.transform.position = cand;
                        AssignSegment(o.Robot, candSeg);
                        if (o.Robot.c_rigidbody != null)
                            o.Robot.c_rigidbody.velocity =
                                Vector3.zero;
                        Debug.Log(kTag + " objective bot " +
                            "nudged into segment " +
                            candSeg + " at " + cand +
                            " (outside-spawn heal).");
                        o.HasRoute = false;
                        o.NextPlanAt = 0f;
                        return;
                    }
                }
            }
            // Rung 1+: block the current edge/portal at
            // INFINITE cost and replan around it. The
            // learned block is per-bot, 60 s.
            if (o.RouteIsNav && o.RouteKeys != null &&
                o.RouteIndex < o.RouteKeys.Count &&
                o.RouteKeys[o.RouteIndex] != null)
            {
                string toKey =
                    o.RouteKeys[o.RouteIndex];
                string fromKey = o.RouteIndex > 0
                    ? o.RouteKeys[o.RouteIndex - 1]
                    : null;
                if (fromKey != null)
                {
                    o.BlockedNavEdges[NavEdgeKey(
                        fromKey, toKey)] =
                        Time.time + 60f;
                    Debug.Log(kTag + " objective nav " +
                        "edge " + fromKey + ">" + toKey +
                        " blocked-infinite 60s; " +
                        "replanning around it.");
                }
            }
            if (o.RoutePortals != null &&
                o.RouteIndex < o.RoutePortals.Count)
            {
                int pid = o.RoutePortals[o.RouteIndex];
                o.BlockedPortals[pid] = Time.time + 60f;
                Debug.Log(kTag + " objective portal " +
                    pid + " blocked-infinite 60s; " +
                    "replanning around it.");
            }
            o.HasRoute = false;
            o.NextPlanAt = 0f;
            if (escape == 2 && o.HasPrevWaypoint &&
                Vector3.Distance(pos, o.PrevWaypoint) >
                    2f)
            {
                // Rung 2: retreat to the previous
                // waypoint (validated route point the
                // bot already traversed), then replan
                // with the wedged edge blocked.
                o.Robot.transform.position =
                    o.PrevWaypoint;
                if (o.Robot.c_rigidbody != null)
                    o.Robot.c_rigidbody.velocity =
                        Vector3.zero;
                Debug.Log(kTag + " objective bot " +
                    "escape-retreat to previous " +
                    "waypoint " + o.PrevWaypoint + ".");
                return;
            }
            if (escape == 3 && !anchorIsTarget &&
                o.Nodes != null &&
                o.Index < o.Nodes.Count)
            {
                // Rung 3: anchor node unreachable;
                // advance it. Counter NOT reset, so
                // rung 4 stays reachable.
                Debug.Log(kTag + " objective D3 node " +
                    o.Index + " unreachable after " +
                    o.AnchorStuckCount +
                    " replans; advancing anchor.");
                o.Index++;
                return;
            }
            if (escape >= 4)
            {
                // Rung 4 (reachable: counter resets
                // only on >12 m progress): validated
                // nudge to the next route waypoint /
                // anchor segment centre. Loud log; a
                // wedged objective bot must never sit
                // forever. Destination is a route
                // point, never through a locked door /
                // forcefield / glass edge (those edges
                // are infinite-cost and unrouted).
                LevelData ld = GameManager.m_level_data;
                Vector3 cand = dest;
                bool candOutside;
                int candSeg = ResolveSegment(ld, cand,
                    -1, out candOutside);
                if (candOutside || candSeg < 0)
                {
                    int anchorSeg = ResolveSegment(ld,
                        anchor, -1, out candOutside);
                    if (anchorSeg >= 0 &&
                        s_segCenters != null &&
                        anchorSeg < s_segCenters.Length)
                    {
                        cand = s_segCenters[anchorSeg];
                        candSeg = ResolveSegment(ld, cand,
                            -1, out candOutside);
                    }
                }
                if (!candOutside && candSeg >= 0)
                {
                    o.Robot.transform.position = cand;
                    AssignSegment(o.Robot, candSeg);
                    if (o.Robot.c_rigidbody != null)
                        o.Robot.c_rigidbody.velocity =
                            Vector3.zero;
                    Debug.Log(kTag + " objective bot " +
                        "last-resort unstick to route " +
                        "waypoint segment " + candSeg +
                        " at " + cand + ".");
                    o.AnchorStuckCount = 0;
                    o.HasProgressPos = false;
                    o.HasRoute = false;
                    o.NextPlanAt = 0f;
                }
            }
        }
        private static void TickObjectiveAttack(
            RobotObjective o, Vector3 pos)
        {
            o.StuckSince = Time.time;
            o.StuckPos = pos;
            o.ProbeDest = o.TargetPos;
            o.HasProbeDest = true;
            if (!o.ArrivedLogged)
            {
                o.ArrivedLogged = true;
                s_probeArrived++;
                Debug.Log(kTag + " spawned bot arrived at " +
                    "objective " + o.TargetName +
                    " surface_dist=" +
                    ObjectiveSurfaceDist(o, pos) +
                    " dps=" + o.ObjectiveDps + " " +
                    ObjectiveProbe(o, pos, o.TargetPos));
            }
            Destroyable ent = FindObjectiveEntity(o);
            if (ent == null && !o.NoEntityLogged)
            {
                o.NoEntityLogged = true;
                Debug.Log(kTag + " spawned bot at " +
                    o.TargetName + ": no Destroyable " +
                    "entity; holding (damage not faked).");
            }
            bool blocked = o.TargetName != null &&
                s_store != null &&
                ScriptStateCore.DamageBlocked(
                    s_store, o.TargetName, Now());
            if (blocked && ent != null &&
                Time.time >= o.NextDamageAt)
            {
                // Loud, rate-limited per bot: arrival
                // with damage silently skipped by the
                // Dallas invulnerable state must never
                // read as "damage path works".
                s_probeDamageSkip++;
                if (Time.time >=
                    o.NextDamageSkipLogAt)
                {
                    o.NextDamageSkipLogAt =
                        Time.time + 5f;
                    Debug.Log(kTag +
                        " objective DAMAGE-SKIP " +
                        "invulnerable target=" +
                        o.TargetName + " bot=" +
                        o.Robot.GetInstanceID() +
                        " hp=" + ent.m_hp +
                        " skip_count=" +
                        s_probeDamageSkip +
                        " (rate-limited per bot 5s)");
                }
            }
            Rigidbody rb0 = o.Robot.c_rigidbody;
            if (rb0 != null)
                rb0.velocity = Vector3.zero;
            if (ObjectiveDamageDue(true,
                    ent != null && !blocked,
                    Time.time, o.NextDamageAt))
            {
                o.NextDamageAt = Time.time +
                    kObjectiveDamageSeconds;
                Vector3 toEnt =
                    ent.transform.position - pos;
                if (toEnt.sqrMagnitude > 0.0001f)
                    o.Robot.transform.rotation =
                        Quaternion.LookRotation(
                            toEnt.normalized);
                float amt = ObjectiveDamageAmount(
                    o.ObjectiveDps);
                s_probeDamage++;
                ent.ApplyDamage(new DamageInfo
                {
                    damage = amt,
                    owner = o.Robot.gameObject,
                    pos = ent.transform.position,
                    type = DamageType.GENERIC,
                    weapon = ProjPrefab.none
                });
                if (!o.DamageLogged)
                {
                    o.DamageLogged = true;
                    Debug.Log(kTag + " objective damage " +
                        o.TargetName + " hit=" + amt +
                        " hp=" + ent.m_hp);
                }
            }
        }
        private static void TickObjectiveSummary()
        {
            if (s_robotObjectives.Count == 0 ||
                Time.time < s_objectiveSummaryAt)
                return;
            s_objectiveSummaryAt = Time.time + 10f;
            int active = 0, arrived = 0, stuck = 0;
            var perTarget =
                new Dictionary<string, int>();
            foreach (RobotObjective o in s_robotObjectives)
            {
                if (o.Robot == null) continue;
                if (o.Robot.gameObject.activeSelf)
                    active++;
                if (o.ArrivedLogged) arrived++;
                // Arrived/queued bots are not stuck
                // (old summary counted arrived pile:
                // run1 summary stuck=19, arrived=24).
                if (!o.ArrivedLogged &&
                    Time.time >= o.QueuedUntil &&
                    Time.time - o.StuckSince >
                    kObjectiveStuckSeconds)
                    stuck++;
                string key = o.TargetName ?? o.PathName ??
                    "?";
                int c;
                perTarget.TryGetValue(key, out c);
                perTarget[key] = c + 1;
            }
            var sb = new StringBuilder();
            foreach (KeyValuePair<string, int> kv in
                     perTarget)
                sb.Append(kv.Key).Append("=")
                    .Append(kv.Value).Append(" ");
            Debug.Log(kTag + " objective summary bots=" +
                s_robotObjectives.Count + " active=" +
                active + " arrived=" + arrived +
                " stuck=" + stuck + " targets: " + sb);
        }
        // Orphan re-derivation: a matcen-spawned bot with
        // no objective in a level whose Dallas data
        // assigns objectives on matcen_create is a
        // save-load orphan (objectives cleared on load)
        // or a missed assignment (1 of 24 in the Dec 25
        // flight). Re-assign generally: branch paired by
        // guard_group, chosen by matcen root proximity +
        // robot proximity to the branch path. Placed
        // bots (no matcen) are never assigned.
        private static void TickOrphanObjectiveScan()
        {
            // Dec 26 OOW D: outside-segment orphans adopt
            // immediately (checked every 0.25 s, no age
            // gate); inside orphans keep the 2 s scan +
            // 2 s age gates (normal assignment window).
            bool fullScan = Time.time >= s_orphanScanAt;
            if (fullScan)
                s_orphanScanAt = Time.time + 2f;
            else if (Time.time < s_orphanOutsideCheckAt)
                return;
            else
                s_orphanOutsideCheckAt = Time.time + 0.25f;
            try
            {
                if (!s_hasObjectiveData) return;
                // Dec 26 2026: placed+matcen enumeration
                // (master list is matcen-only in SP; a
                // save-load respawned orphan may not be
                // on it). Matcen filter below stands.
                foreach (Robot robot in RobotAi
                             .AllRobotsIncludingInactive())
                {
                    if (robot == null || robot.m_hp <= 0f ||
                        robot.m_is_guide_bot ||
                        robot.m_spawned_by_matcen == null ||
                        IsObjectiveRobot(robot) ||
                        s_objectiveDoneIds.Contains(
                            robot.GetInstanceID()) ||
                        IsGhostedRobot(robot))
                        continue;
                    float ageS = Time.time -
                        robot.m_spawn_time;
                    bool outside = false;
                    if (!fullScan || ageS < 2f)
                    {
                        LevelData ld =
                            GameManager.m_level_data;
                        if (ld != null)
                        {
                            bool outFlag;
                            ResolveSegment(ld,
                                robot.transform.position,
                                robot.m_current_segment,
                                out outFlag);
                            outside = outFlag;
                        }
                    }
                    if (!OrphanAdoptDue(outside, ageS,
                            fullScan ? 1f : 0f))
                        continue;
                    ReassignOrphanObjective(robot);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " orphan objective scan " +
                    "failed (fail open): " + ex.Message);
            }
        }
        private static void ReassignOrphanObjective(
            Robot robot)
        {
            Vector3 matcenPos = robot.m_spawned_by_matcen
                .transform.position;
            Vector3 pos = robot.transform.position;
            // Pair set-target + follow-path by guard group.
            var branches = new Dictionary<string,
                D3Sidecar.ScriptStateActionRecord[]>();
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     s_actions)
            {
                if (!a.ConsumerActive ||
                    a.Route != "matcen_create" ||
                    !a.HasRootPos ||
                    Vector3.Distance(matcenPos, a.RootPos) >
                        6f)
                    continue;
                if (a.Op != "ai_set_target" &&
                    a.Op != "ai_follow_path_simple" &&
                    a.Op != "ai_follow_path")
                    continue;
                string key = a.RootScript + "|" +
                    (a.GuardGroup ?? "");
                D3Sidecar.ScriptStateActionRecord[] pair;
                if (!branches.TryGetValue(key, out pair))
                    branches[key] = pair =
                        new D3Sidecar
                            .ScriptStateActionRecord[2];
                if (a.Op == "ai_set_target") pair[0] = a;
                else pair[1] = a;
            }
            D3Sidecar.ScriptStateActionRecord[] best = null;
            float bestScore = float.MaxValue;
            List<Vector3> bestNodes = null;
            foreach (KeyValuePair<string,
                         D3Sidecar
                             .ScriptStateActionRecord[]>
                     kv in branches)
            {
                var pair = kv.Value;
                float score;
                List<Vector3> nodes = null;
                if (pair[1] != null &&
                    pair[1].PathName != null)
                {
                    Vector3[] arr = D3Vehicles.PathNodes(
                        pair[1].PathName);
                    if (arr != null && arr.Length > 0)
                    {
                        nodes = new List<Vector3>(arr);
                        score = float.MaxValue;
                        foreach (Vector3 nd in nodes)
                            score = Math.Min(score,
                                Vector3.Distance(pos, nd));
                    }
                    else
                        score = Vector3.Distance(pos,
                            matcenPos);
                }
                else if (pair[0] != null &&
                         pair[0].HasTargetPos)
                    score = Vector3.Distance(pos,
                        pair[0].TargetPos);
                else
                    continue;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = pair;
                    bestNodes = nodes;
                }
            }
            if (best == null) return;
            if (bestScore > 25f &&
                Vector3.Distance(pos, matcenPos) > 15f)
                return;
            RobotObjective obj = ObjectiveFor(robot);
            if (best[1] != null)
            {
                obj.Nodes = bestNodes;
                obj.Index = 0;
                obj.PathName = best[1].PathName;
                obj.MatcenName = best[1].MatcenName;
                // Start at the nearest node ahead: skip
                // nodes already passed on this path.
                if (bestNodes != null)
                {
                    int nearest = 0;
                    float nd = float.MaxValue;
                    for (int i = 0; i < bestNodes.Count;
                         i++)
                    {
                        float d = Vector3.Distance(pos,
                            bestNodes[i]);
                        if (d < nd)
                        {
                            nd = d;
                            nearest = i;
                        }
                    }
                    obj.Index = nearest;
                }
            }
            if (best[0] != null && best[0].HasTargetPos)
            {
                obj.TargetPos = best[0].TargetPos;
                obj.HasTarget = true;
                obj.TargetName = best[0].TargetName;
                obj.ObjectiveDps = best[0].ObjectiveDps;
                if (obj.MatcenName == null)
                    obj.MatcenName = best[0].MatcenName;
            }
            obj.HasRoute = false;
            obj.NextPlanAt = 0f;
            obj.StuckSince = Time.time;
            obj.StuckPos = pos;
            Debug.Log(kTag + " objective re-derived " +
                "(save-load/missed assignment) bot at " +
                pos + " -> target " + obj.TargetName +
                " path " + obj.PathName + " node " +
                obj.Index + " score=" +
                bestScore.ToString("F1"));
        }
        // Placed-bot wake heal (general): D3 placed bots
        // wake on the player and engage; they are not
        // objective attackers. A sitting ASLEEP/COWARD
        // bot with the player in awaken range + LOS is
        // healed into APPROACH via set_AI_mode.
        private static void TickPlacedWakeHeal()
        {
            if (Time.time < s_wakeScanAt) return;
            s_wakeScanAt = Time.time + 0.5f;
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null)
                    return;
                Vector3 playerPos =
                    ship.transform.position;
                // Dec 26 2026: THE placed-wake bug. This
                // iterated m_master_robot_list, which in
                // SP holds only the matcen/objective
                // population (L5: masterList=25 vs 37
                // active; L1 masterList=0 in 59/98
                // censuses) -- placed bots were invisible
                // and the heal fired 0x in every Dec 26
                // log, COWARD stinger at 3.8 m included.
                // Enumerate placed+matcen incl. inactive
                // (D3BotProbe FindObjectsOfType pattern,
                // scene-filtered All variant so the
                // wasInactive wake branch can fire).
                foreach (Robot robot in RobotAi
                             .AllRobotsIncludingInactive())
                {
                    if (robot == null || robot.m_hp <= 0f)
                        continue;
                    // Dec 29 2026 (Jason L6: Old Scratch
                    // sitting, not attacking): sitting
                    // STILL/STATION bots are the same
                    // defect class as ASLEEP/COWARD --
                    // stock never wakes them and the
                    // Evader melee driver requires
                    // m_has_seen_player, so a melee bot
                    // the stock AI has not registered
                    // sits forever inside awaken range.
                    // Wake-heal covers every sitting
                    // mode; moving/engaged modes and
                    // noMove turrets stay excluded by
                    // PlacedWakeShouldHeal.
                    bool asleepOrCoward =
                        robot.AI_mode == AIModeType.ASLEEP ||
                        robot.AI_mode == AIModeType.COWARD ||
                        robot.AI_mode == AIModeType.STILL ||
                        robot.AI_mode == AIModeType.STATION;
                    if (!asleepOrCoward) continue;
                    Vector3 pos =
                        robot.transform.position;
                    float dist = Vector3.Distance(pos,
                        playerPos);
                    float vel = robot.c_rigidbody != null
                        ? robot.c_rigidbody.velocity
                            .magnitude : 0f;
                    bool los = dist <=
                            robot.AI_awaken_dist &&
                        (dist < 0.01f ||
                         !Physics.Raycast(pos,
                            (playerPos - pos).normalized,
                            dist, 67256320));
                    if (!PlacedWakeShouldHeal(
                            asleepOrCoward,
                            robot.gameObject.activeSelf,
                            robot.m_hp > 0f,
                            IsGhostedRobot(robot),
                            IsObjectiveRobot(robot),
                            robot.m_is_guide_bot,
                            dist, robot.AI_awaken_dist,
                            los, vel,
                            robot.AI_robot_no_move))
                        continue;
                    // Wake on player range+LOS even when
                    // stock-deactivated: relevance cannot
                    // be the gate when the player is
                    // inside awaken distance.
                    bool wasInactive =
                        !robot.gameObject.activeSelf;
                    if (wasInactive)
                    {
                        robot.gameObject.SetActive(true);
                        try
                        {
                            if (s_activateRobot != null)
                                s_activateRobot.Invoke(
                                    null, new object[] {
                                        robot, true });
                        }
                        catch (Exception) { }
                    }
                    if (robot.AI_submode ==
                            AISubmodeType.LURKING)
                        robot.AI_submode =
                            AISubmodeType.WANDER;
                    bool woke = false;
                    try
                    {
                        if (s_setAiMode != null)
                        {
                            object v = s_setAiMode.Invoke(
                                robot, new object[] {
                                    AIModeType.APPROACH,
                                    3f });
                            woke = !(v is bool) ||
                                (bool)v;
                        }
                    }
                    catch (Exception) { }
                    if (!woke)
                        robot.AI_mode =
                            AIModeType.APPROACH;
                    robot.move_timer =
                        ObjectiveMoveTimer(
                            robot.move_timer);
                    int id = robot.GetInstanceID();
                    float lastLog;
                    if (!s_wakeLogAt.TryGetValue(id,
                            out lastLog) ||
                        Time.time - lastLog >= 10f)
                    {
                        s_wakeLogAt[id] = Time.time;
                        Debug.Log(kTag + " placed bot " +
                            "wake heal " +
                            robot.gameObject.name +
                            " mode was " +
                            (asleepOrCoward
                                ? "ASLEEP/COWARD" : "?") +
                            " dist=" +
                            dist.ToString("F1") +
                            " awaken=" +
                            robot.AI_awaken_dist +
                            " pos=" + pos +
                            " wasInactive=" +
                            wasInactive +
                            " -> APPROACH");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " placed wake heal " +
                    "failed (fail open): " + ex.Message);
            }
        }
        // Objective snapshot for save/load: identity by
        // robot position/type/matcen position (instance
        // ids do not survive a load), target + path +
        // node index exact.
        internal static JArray SnapshotRobotObjectives()
        {
            var arr = new JArray();
            foreach (RobotObjective o in s_robotObjectives)
            {
                if (o.Robot == null) continue;
                var e = new JObject();
                Vector3 p = o.Robot.transform.position;
                e["robot_pos"] = new JArray(p.x, p.y, p.z);
                e["robot_type"] =
                    o.Robot.robot_type.ToString();
                if (o.Robot.m_spawned_by_matcen != null)
                {
                    Vector3 mp = o.Robot
                        .m_spawned_by_matcen.transform
                        .position;
                    e["matcen_pos"] =
                        new JArray(mp.x, mp.y, mp.z);
                }
                e["target_name"] = o.TargetName;
                e["target_pos"] = new JArray(
                    o.TargetPos.x, o.TargetPos.y,
                    o.TargetPos.z);
                e["has_target"] = o.HasTarget;
                e["objective_dps"] = o.ObjectiveDps;
                e["path_name"] = o.PathName;
                e["matcen_name"] = o.MatcenName;
                e["node_index"] = o.Index;
                e["arrived"] = o.ArrivedLogged;
                arr.Add(e);
            }
            return arr;
        }
        internal static void RestoreRobotObjectives(
            JArray arr)
        {
            if (arr == null || arr.Count == 0) return;
            try
            {
                int restored = 0;
                foreach (JToken t in arr)
                {
                    JObject e = t as JObject;
                    if (e == null) continue;
                    JArray rp = e["robot_pos"] as JArray;
                    if (rp == null || rp.Count < 3)
                        continue;
                    Vector3 wantPos = new Vector3(
                        rp[0].Value<float>(),
                        rp[1].Value<float>(),
                        rp[2].Value<float>());
                    string wantType = e["robot_type"] == null
                        ? null : e["robot_type"].ToString();
                    Robot best = null;
                    float bestDist = 6f;
                    // Dec 26 2026: placed+matcen (master
                    // list is matcen-only in SP; restored
                    // objective bots must be findable).
                    foreach (Robot robot in RobotAi
                                 .AllRobotsIncludingInactive())
                    {
                        if (robot == null ||
                            robot.m_hp <= 0f ||
                            IsObjectiveRobot(robot))
                            continue;
                        if (wantType != null &&
                            robot.robot_type.ToString() !=
                                wantType)
                            continue;
                        float d = Vector3.Distance(
                            robot.transform.position,
                            wantPos);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = robot;
                        }
                    }
                    if (best == null) continue;
                    RobotObjective obj = ObjectiveFor(best);
                    obj.TargetName = e["target_name"] == null
                        ? null
                        : e["target_name"].ToString();
                    JArray tp = e["target_pos"] as JArray;
                    if (tp != null && tp.Count >= 3)
                        obj.TargetPos = new Vector3(
                            tp[0].Value<float>(),
                            tp[1].Value<float>(),
                            tp[2].Value<float>());
                    obj.HasTarget = e["has_target"] != null &&
                        e["has_target"].Value<bool>();
                    obj.ObjectiveDps =
                        e["objective_dps"] == null ? 0f
                        : e["objective_dps"].Value<float>();
                    obj.PathName = e["path_name"] == null
                        ? null : e["path_name"].ToString();
                    obj.MatcenName =
                        e["matcen_name"] == null ? null
                        : e["matcen_name"].ToString();
                    if (obj.PathName != null)
                    {
                        Vector3[] nodes =
                            D3Vehicles.PathNodes(
                                obj.PathName);
                        if (nodes != null)
                            obj.Nodes =
                                new List<Vector3>(nodes);
                    }
                    obj.Index = e["node_index"] == null
                        ? 0 : e["node_index"].Value<int>();
                    if (obj.Nodes != null &&
                        obj.Index > obj.Nodes.Count)
                        obj.Index = obj.Nodes.Count;
                    obj.ArrivedLogged =
                        e["arrived"] != null &&
                        e["arrived"].Value<bool>();
                    obj.HasRoute = false;
                    obj.NextPlanAt = 0f;
                    obj.StuckSince = Time.time;
                    obj.StuckPos =
                        best.transform.position;
                    restored++;
                }
                if (restored > 0)
                    Debug.Log(kTag + " robot objectives " +
                        "restored from save: " + restored +
                        "/" + arr.Count + ".");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " objective restore " +
                    "failed (fail open, orphan scan " +
                    "re-derives): " + ex.Message);
            }
        }

        // Reactor damage feed + threshold roots (Dec 24
        // 2026): Destroyable hp drops (player/splash) fold
        // into store shields; then every unfired
        // object_activation EVT_COLLIDE root whose guard
        // reads object_shields for a building entity fires
        // when its guard passes (75/50/25/destroyed, once
        // via s_firedRoots + ScriptActionCtr guard). No
        // player-pos dependence: world state, not proximity.
        private static void TickReactors()
        {
            try
            {
                if (s_store == null ||
                    D3Reactors.Entities.Count == 0)
                    return;
                foreach (D3Reactors.Entity e in
                         D3Reactors.Entities)
                {
                    if (e.Destroyable == null) continue;
                    float hp = e.Destroyable.m_hp;
                    float shields;
                    if (!s_store.Shields.TryGetValue(e.Name,
                            out shields))
                        shields = e.InitialShields;
                    // Dec 30: fold only the hp drop
                    // since last sync. Absolute
                    // hp < shields misread a script
                    // shields raise (boss revive
                    // 20 over hp floor 1) as damage
                    // and collapsed it 20 -> 1 in
                    // the revive tick (E3D99DB1).
                    float readback = D3Reactors
                        .ReadbackShields(shields,
                            e.LastHp, hp);
                    if (readback < shields - 0.01f &&
                        !ScriptStateCore.DamageBlocked(
                            s_store, e.Name, Now()))
                    {
                        s_store.Shields[e.Name] =
                            readback;
                        // Log budget: stock-damage sync
                        // logged ~3,800x in L5 session.
                        string shKey = "shields:" + e.Name;
                        if (LevelSessionCore.ShouldLog(
                                shKey, Now(), 5f))
                        {
                            int sup = LevelSessionCore
                                .TakeSuppressed(shKey);
                            Debug.Log(kTag + " building " +
                                e.Name + " shields " +
                                shields + " -> " +
                                readback +
                                " (stock damage)" +
                                (sup > 0 ? " (+" + sup +
                                    " suppressed)" : "") +
                                ".");
                        }
                    }
                }
                var roots = new HashSet<int>();
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in s_actions)
                {
                    if (!a.ConsumerActive ||
                        a.Route != "object_activation" ||
                        a.RootEvent != "EVT_COLLIDE" ||
                        a.RootName == null ||
                        D3Reactors.ByName(a.RootName) == null ||
                        s_firedRoots.Contains(a.RootScript))
                        continue;
                    bool shieldsGuard = false;
                    foreach (D3Sidecar.GuardConditionRecord c
                             in a.GuardConditions)
                        if (c.Kind == "object_shields" ||
                            c.Kind == "object_shields_var")
                            shieldsGuard = true;
                    if (shieldsGuard)
                        roots.Add(a.RootScript);
                }
                foreach (int root in roots)
                    if (ScriptStateCore.RootGuardPasses(
                            s_store, s_actions, root))
                    {
                        Debug.Log(kTag + " building shields " +
                            "root " + root + " firing.");
                        FireRoot(root, false);
                    }
                D3Reactors.SyncFromStore(s_store, Now());
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " reactor tick failed " +
                    "(fail open): " + ex.Message);
            }
        }

        // Dec 28 2026 unit4 room-damage tick: player inside
        // an active aRoomSetDamage AABB takes rate*dt shield
        // damage (DallasFuncs: shield units per second).
        // Accumulated to 0.5 s hits like FireDamage so the
        // damage feedback cadence matches D3's per-second
        // rate without per-frame spam.
        private static float s_roomDmgAccum;
        private static void TickRoomDamage(float dt)
        {
            if (s_store == null ||
                s_store.RoomDamage.Count == 0)
                return;
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null)
                return;
            Vector3 pos = ship.transform.position;
            float rate = 0f;
            string room = null;
            foreach (KeyValuePair<string, string> kv in
                     s_store.RoomDamage)
            {
                string[] p = kv.Value.Split(',');
                if (p.Length != 7)
                    continue;
                float[] v = new float[7];
                bool ok = true;
                for (int i = 0; i < 7; i++)
                    ok &= float.TryParse(p[i],
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.
                            InvariantCulture, out v[i]);
                if (!ok)
                    continue;
                if (pos.x >= v[0] && pos.y >= v[1] &&
                    pos.z >= v[2] && pos.x <= v[3] &&
                    pos.y <= v[4] && pos.z <= v[5] &&
                    v[6] > rate)
                {
                    rate = v[6];
                    room = kv.Key;
                }
            }
            if (rate <= 0f)
            {
                s_roomDmgAccum = 0f;
                return;
            }
            s_roomDmgAccum += dt;
            if (s_roomDmgAccum < 0.5f)
                return;
            float dmg = rate * s_roomDmgAccum;
            s_roomDmgAccum = 0f;
            try
            {
                ship.ApplyDamage(new DamageInfo
                {
                    damage = dmg,
                    owner = null,
                    pos = pos,
                    type = DamageType.GENERIC,
                    weapon = ProjPrefab.none
                });
                Debug.Log(kTag + " room_damage " + room +
                    " hit " + dmg.ToString("0.0") +
                    " (rate " + rate + "/s).");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " room_damage failed: " +
                    ex.Message);
            }
        }

        private static double s_tickMsTotal;
        private static double s_tickMsMax;
        private static int s_tickCount;
        private static float s_tickLogAt;
        // Dec 29 2026 triage subcall timing: which part
        // of the tick owns the ms (observe/poll/apply).
        private static double s_subObserveMs;
        private static double s_subPollMs;
        private static double s_subApplyMs;
        private static double MsSince(long t0)
        {
            return (System.Diagnostics.Stopwatch
                .GetTimestamp() - t0) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
        }

        internal static void TickDriver(float dt = 0.1f)
        {
            long tickT0 = System.Diagnostics.Stopwatch
                .GetTimestamp();
            try { TickDriverInner(dt); }
            finally
            {
                double ms = (System.Diagnostics.Stopwatch
                    .GetTimestamp() - tickT0) * 1000.0 /
                    System.Diagnostics.Stopwatch.Frequency;
                s_tickMsTotal += ms;
                if (ms > s_tickMsMax) s_tickMsMax = ms;
                s_tickCount++;
                if (Now() >= s_tickLogAt && s_tickCount > 0)
                {
                    s_tickLogAt = Now() + 10f;
                    Debug.Log(kTag + " tickMs avg=" +
                        (s_tickMsTotal / s_tickCount)
                            .ToString("0.00") +
                        " max=" + s_tickMsMax.ToString("0.00") +
                        " ticks=" + s_tickCount +
                        " retries=" + s_retries.Count +
                        " subMs observe=" +
                        (s_subObserveMs / s_tickCount)
                            .ToString("0.00") +
                        " poll=" +
                        (s_subPollMs / s_tickCount)
                            .ToString("0.00") +
                        " apply=" +
                        (s_subApplyMs / s_tickCount)
                            .ToString("0.00"));
                    s_tickMsTotal = 0; s_tickMsMax = 0;
                    s_tickCount = 0;
                    s_subObserveMs = 0; s_subPollMs = 0;
                    s_subApplyMs = 0;
                }
            }
        }

        private static void TickDriverInner(float dt)
        {
            if (s_store == null)
                return;
            // Session gate (Dec 23 2026 level skip): the
            // old level's pendings/retries/polls must not
            // apply during debrief, briefing, menu or
            // loading -- the session stays active until
            // LoadLevel, so an ungated driver applied a
            // duplicated end-level copy against the next
            // level's identity during its briefing and
            // advanced past it. Dallas scripts are
            // gameplay state; pause/briefing freeze them
            // (Time.time already freezes at timeScale 0).
            // StartLevel's own ApplyDue and external root
            // firing are direct calls, not gated here.
            if (!LevelSession.InGameplay())
                return;
            if (s_failReloadAt >= 0f && Now() >= s_failReloadAt)
            {
                s_failReloadAt = -1f;
                try
                {
                    Debug.Log(kTag + " fail_level -- " +
                        "restarting level (ReloadLevel, " +
                        "no campaign advance).");
                    GameplayManager.ReloadLevel();
                }
                catch (Exception ex)
                {
                    // Never fall back to the success
                    // exit: that presents level
                    // complete for a failure. The
                    // fail latch stands; manual
                    // restart still works.
                    Debug.Log(kTag + " fail restart " +
                        "failed (fail latch stands, " +
                        "manual restart): " + ex.Message);
                }
                return;
            }
            long subT0 = System.Diagnostics.Stopwatch
                .GetTimestamp();
            ObserveFired(false);
            s_subObserveMs += MsSince(subT0);
            D3Reactors.TickLocomotion(s_store, dt);
            PriestPuzzle.Tick(s_store);
            TickSparks();
            TickRoomMisc(dt);
            TickRoomDamage(dt);
            TickRobotObjectives(dt);
            TickAttachJobs();
            D3Reactors.TickVisuals();
            TickReactors();
            LightningChain.TickGeneralBolts();
            s_pollTimer += 0.1f;
            if (s_pollTimer >= 0.25f)
            {
                s_pollTimer = 0f;
                subT0 = System.Diagnostics.Stopwatch
                    .GetTimestamp();
                PollRoots();
                s_subPollMs += MsSince(subT0);
            }
            subT0 = System.Diagnostics.Stopwatch
                .GetTimestamp();
            ApplyDue();
            s_subApplyMs += MsSince(subT0);
            DrainLevelGoals();
            for (int i = s_retries.Count - 1; i >= 0; i--)
            {
                if (ApplyPhysical(s_retries[i].Action,
                        s_retries[i].EventPos,
                        s_retries[i].HasEventPos,
                        s_retries[i].Pending))
                {
                    Debug.Log(kTag + " physical retry landed: " +
                        s_retries[i].Action.Fn + " " +
                        s_retries[i].Action.TargetName + ".");
                    s_retries.RemoveAt(i);
                }
                else if (Now() > s_retries[i].Deadline)
                {
                    // Script-critical ops never give up
                    // (CartridgeThiefCore): re-arm and keep
                    // trying, logging at most every 15 s.
                    // Giving up is how the SuperThief intro
                    // died invisible on Dec 22.
                    if (CartridgeThiefCore
                            .PhysicalRetryKeepsTrying(
                                s_retries[i].Action.Op))
                    {
                        if (Now() >= s_retries[i].NextLog)
                        {
                            Debug.Log(kTag +
                                " physical apply still " +
                                "retrying (script-critical, " +
                                "never gives up): " +
                                s_retries[i].Action.Fn + " " +
                                s_retries[i].Action
                                    .TargetName + ".");
                            s_retries[i].NextLog =
                                Now() + kRetrySeconds;
                        }
                        s_retries[i].Deadline =
                            Now() + kRetrySeconds;
                    }
                    else
                    {
                        Debug.Log(kTag +
                            " physical apply gave up " +
                            "(fail-open, state recorded): " +
                            s_retries[i].Action.Fn + " " +
                            s_retries[i].Action.TargetName +
                            ".");
                        s_retries.RemoveAt(i);
                    }
                }
            }
        }

        // ENEMY destroy roots bind the placed Robot (Dec 21
        // 2026 L3 completion): robot death is not a
        // Destroyable damage event, so ThiefCarrier /
        // SuperThief EVT_DESTROY never fired and qObjExists
        // guards never saw the kill. Bind nearest Robot at
        // level start (ghosted bots still exist as objects);
        // PollRoots feeds the store on death.
        private static void BindRobotDestroyRoots()
        {
            var seen = new HashSet<int>();
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     s_actions)
            {
                if (!a.ConsumerActive ||
                    a.Route != "object_damage" ||
                    a.RootEvent != "EVT_DESTROY" ||
                    a.RootType != "ENEMY" || !a.HasRootPos ||
                    !seen.Add(a.RootScript))
                    continue;
                Robot bot = Nearest<Robot>(a.RootPos,
                    kTargetRadius);
                s_robotBindings.Add(new RobotBinding
                {
                    Root = a.RootScript,
                    Name = a.RootName,
                    Pos = a.RootPos,
                    Bot = bot,
                    Gname = a.TargetName == a.RootName
                        ? a.TargetGname : null,
                });
                Debug.Log(kTag + " robot-destroy root " +
                    a.RootScript + " " + a.RootName +
                    (bot != null ? " bound" :
                     " NO ROBOT NEAR (death unobservable)"));
            }
        }

        private static void FireRootRepeatable(int root)
        {
            // Priest room-change consumer loop guard:
            // interval root 46 scheduled + logged every
            // poll even outside the puzzle (RoomChange
            // no-ops on in_puzzle==0). Skip scheduling
            // entirely until priest_enter sets the var;
            // completed puzzle likewise.
            bool priestOnly = true;
            foreach (D3Sidecar.ScriptStateActionRecord a
                     in s_actions)
                if (a.RootScript == root &&
                    a.Op != "priest_room_change")
                { priestOnly = false; break; }
            if (priestOnly && s_store != null &&
                !PriestPuzzle.InPuzzleActive(s_store))
                return;
            ScriptedFaceSwaps.OnScriptRootFired(root);
            UpdatePlayerPos();
            int n = ScriptStateCore.ScheduleRoot(s_store,
                s_actions, root, Now(), false);
            if (n > 0 && s_intervalLogged.Add(root))
                Debug.Log(kTag + " interval root " + root +
                    " fired; " + n + " action(s) scheduled.");
        }

        // Heal-on-load / in-session (Dec 23 2026 L3
        // cartridge soft-lock): un-fire a consumed
        // EVT_USE root whose guarded place markers
        // never landed and whose item is still in
        // inventory, so flying to the holder places
        // for real. Runs on save restore and every
        // poll; a correctly placed item never matches
        // (markers set), so this is idempotent.
        private static void HealSoftLockedUseRoots()
        {
            if (s_store == null)
                return;
            // Co-located mismatched placed icons (both
            // placed at one pedestal same tick): un-place
            // the mismatched back to held + re-arm its
            // use root; the correctly placed icon stays.
            try
            {
                foreach (string name in ScriptStateCore
                             .PlacedHealNames(s_store,
                                 s_actions))
                {
                    float[] pos;
                    s_store.PlacedObjects.TryGetValue(
                        name, out pos);
                    s_store.PlacedObjects.Remove(name);
                    if (!s_store.Inventory.Contains(name))
                        s_store.Inventory.Add(name);
                    foreach (D3Sidecar
                                 .ScriptStateActionRecord a
                             in s_actions)
                        if (a.RootEvent == "EVT_USE" &&
                            a.RootName == name &&
                            s_firedRoots.Remove(
                                a.RootScript))
                        {
                            int f;
                            if (s_store.ScriptFires
                                    .TryGetValue(
                                        a.RootScript, out f)
                                && f > 0)
                                s_store.ScriptFires[
                                    a.RootScript] = f - 1;
                        }
                    Vector3 stage = pos != null &&
                        pos.Length == 3
                        ? new Vector3(pos[0], pos[1], pos[2])
                        : Vector3.zero;
                    EnsureHeldObject(name, stage, false);
                    Debug.Log(kTag + " HEAL co-located "
                        + "mismatched placed " + name
                        + " un-placed back to held; fly "
                        + "to its own pedestal to place.");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " placed heal failed: "
                    + ex.Message);
            }
            if (s_firedRoots.Count == 0)
                return;
            var heal = new List<int>();
            foreach (int root in s_firedRoots)
                if (ScriptStateCore.UseRootHealNeeded(
                        s_store, s_actions, root))
                    heal.Add(root);
            foreach (int root in heal)
            {
                s_firedRoots.Remove(root);
                int fires;
                if (s_store.ScriptFires.TryGetValue(root,
                        out fires) && fires > 0)
                    s_store.ScriptFires[root] = fires - 1;
                Debug.Log(kTag + " HEAL soft-locked use " +
                    "root " + root + " un-fired (place " +
                    "markers missing, item still in " +
                    "inventory); fly to the holder to " +
                    "place.");
            }
        }

        private static void HealEatenGoalOps()
        {
            if (s_store == null || s_firedRoots.Count == 0)
                return;
            List<D3Sidecar.ScriptStateActionRecord> eaten =
                ScriptStateCore.EatenGoalOps(s_store,
                    s_actions, s_firedRoots);
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     eaten)
            {
                if (a.Op == "goal_complete")
                {
                    s_store.GoalsCompleted.Add(a.GoalName);
                    LevelGoals.CompleteScriptState(
                        a.GoalName);
                }
                else
                {
                    s_store.GoalsEnabled.Add(a.GoalName);
                    LevelGoals.SetEnabledExternal(
                        a.GoalName, true);
                }
                Debug.Log(kTag + " HEAL eaten goal op " +
                    a.Op + " " + a.GoalName + " (root " +
                    a.RootScript + " fired, guard now " +
                    "passes; pre-fix guard pre-eval ate it).");
            }
        }

        // Does this Dallas script complete the named
        // goal itself (aGoalCompleted)? LevelGoals
        // proximity must not pre-empt it (Dec 23 2026:
        // Place goal completed by proximity at the
        // cartridge spawn while the place script's
        // flag never set).
        internal static bool ScriptCompletesGoal(
            int script, string goalTitle)
        {
            return ScriptStateCore.GoalOpDeferred(s_actions,
                script, goalTitle, "goal_complete");
        }

        // Same deferral for goal_enable (Dec 23 2026 L4
        // goal 5 premature enable on ExitUpload crossing).
        internal static bool ScriptEnablesGoal(
            int script, string goalTitle)
        {
            return ScriptStateCore.GoalOpDeferred(s_actions,
                script, goalTitle, "goal_enable");
        }

        // Polled root observation (Dec 21 2026 L3 completion):
        // EVT_INTERVAL, trigger proximity, ITEM/ENEMY/DOOR
        // collide proximity, EVT_USE inventory, robot death.
        // Guard pre-check first in every case: a failed guard
        // never consumes the root (the cartridge use guard
        // fails far from the upload nodes by design).
        // Dec 29 2026 consumed-cinematic heal: a save
        // made after a boss cinematic (or a load where
        // level-start replay re-locked its door and
        // turned its matcens off while the cinematic
        // root sits in firedRoots) must not leave the
        // anim-guard boss asleep forever -- wake is
        // otherwise only OnCinematicStart, which never
        // re-fires. General: cinematic root already
        // fired + target boss still idle + player
        // within 90 m -> short wake intro, re-apply
        // that root's door ops and any fired
        // movie_end root's matcen enables for the
        // same boss. Normal in-session cinematic sets
        // BossMode=1 immediately, so this is a no-op
        // there; forcefield drop chain (fake-death
        // anim guard) is untouched.
        private static void HealConsumedCinematic(
            Vector3 playerPos)
        {
            try
            {
                foreach (D3Sidecar.ScriptStateActionRecord a
                         in s_actions)
                {
                    if (a.Op != "cinematic" ||
                        a.TargetName == null ||
                        !s_firedRoots.Contains(a.RootScript))
                        continue;
                    D3Reactors.Entity e =
                        D3Reactors.ByName(a.TargetName);
                    if (e == null ||
                        e.AnimGuards == null ||
                        e.AnimGuards.Length == 0)
                        continue;
                    float bossShields;
                    if (s_store == null ||
                        !s_store.Shields.TryGetValue(
                            e.Name, out bossShields))
                        bossShields = e.InitialShields;
                    // Dec 29 boss-end: death anim is not
                    // idle. This heal re-woke the boss
                    // 0.2 s into fake death (frame
                    // 168.263) after stock Destroyable
                    // death had destroyed its GameObject.
                    if (!D3Reactors.BossHealAllowed(
                            e.BossMode, e.DeathStage,
                            e.AnimTarget, bossShields))
                        continue;
                    Vector3 bossPos = e.Go != null
                        ? e.Go.transform.position : e.Pos;
                    if (Vector3.Distance(playerPos, bossPos)
                        > 90f)
                        continue;
                    Debug.Log(kTag + " consumed cinematic" +
                        " heal: root " + a.RootScript +
                        " target " + a.TargetName +
                        " idle on load; waking (player " +
                        Vector3.Distance(playerPos, bossPos)
                            .ToString("F0") + " m).");
                    foreach (D3Sidecar
                                 .ScriptStateActionRecord b
                             in s_actions)
                    {
                        bool doorOp = b.RootScript ==
                                a.RootScript &&
                            (b.Op == "door_lock" ||
                             b.Op == "door_set_pos");
                        bool matcenOp = b.Route ==
                                "movie_end" &&
                            b.RootName == a.TargetName &&
                            s_firedRoots.Contains(
                                b.RootScript) &&
                            (b.Op == "matcen_enable" ||
                             b.Op == "matcen_state");
                        if (doorOp || matcenOp)
                            ApplyPhysical(b, Vector3.zero,
                                false);
                    }
                    // Dec 30: wake on the cinematic's
                    // own Dallas duration (14 s boss
                    // reveal), not compressed 4 s --
                    // door snap + rise at 8 s door
                    // wait + combat at movie end is
                    // the D3 reveal timing Jason
                    // flagged as off.
                    D3Reactors.OnCinematicStart(
                        a.TargetName,
                        D3Reactors.HealWakeDur(
                            a.HasValue ? a.Value : 0f));
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " cinematic heal failed" +
                    " (fail open): " + ex.Message);
            }
        }

        private static void PollRoots()
        {
            try
            {
                UpdateGuardFeeds();
                if (!s_store.HasPlayerPos)
                    return;
                Vector3 pos = new Vector3(s_store.PlayerPos[0],
                    s_store.PlayerPos[1], s_store.PlayerPos[2]);
                HealConsumedCinematic(pos);
                // Robot deaths first: exists-guards below read
                // the fed store in the same poll.
                foreach (RobotBinding bind in s_robotBindings)
                {
                    if (bind.Dead)
                        continue;
                    // Unbound is unknown, never dead
                    // (Dec 23 false SuperThief destroy).
                    // Rebind by D3 identity first (thief
                    // tracking), then nearest unclaimed
                    // robot within 12 m of the placed
                    // pos (save-load displacement).
                    if (bind.Bot == null
                        && !bind.ObservedAlive)
                    {
                        Robot re = bind.Gname != null
                            ? ThiefSteal.RobotForGname(
                                bind.Gname)
                            : null;
                        if (re == null)
                        {
                            re = Nearest<Robot>(bind.Pos,
                                12f);
                            foreach (RobotBinding other
                                     in s_robotBindings)
                                if (other != bind
                                    && other.Bot == re)
                                    re = null;
                        }
                        if (re != null)
                        {
                            bind.Bot = re;
                            Debug.Log(kTag
                                + " robot-destroy root "
                                + bind.Root + " " + bind.Name
                                + " rebound (identity/"
                                + "nearest) hp=" + re.m_hp);
                        }
                    }
                    bool botGone = bind.Bot == null;
                    bool dying = false;
                    float hp = 1f;
                    if (!botGone)
                    {
                        try
                        {
                            dying = bind.Bot.m_dying;
                            hp = bind.Bot.m_hp;
                            if (!dying && hp > 0f)
                                bind.ObservedAlive = true;
                        }
                        catch (Exception)
                        {
                            botGone = true;
                        }
                    }
                    bool dead = ScriptStateCore
                        .RobotDestroyFires(
                            bind.Bot != null
                                || bind.ObservedAlive,
                            bind.ObservedAlive, botGone,
                            dying, hp);
                    if (!dead)
                        continue;
                    bind.Dead = true;
                    if (bind.Name != null)
                        s_store.ObjectStates[bind.Name] =
                            "destroy";
                    s_store.DestroyedPos.Add(
                        ScriptStateCore.PosKey(bind.Pos));
                    Debug.Log(kTag + " robot " + bind.Name +
                        " destroyed; firing root " + bind.Root +
                        ".");
                    SetEventContext(2, -1, bind.Name);
                    FireRoot(bind.Root, false);
                    ClearEventContext();
                }
                HealSoftLockedUseRoots();
                HealEatenGoalOps();
                var roots = new HashSet<int>();
                var useRoots = new HashSet<int>();
                var intervalRoots = new HashSet<int>();
                var seeRoots = new Dictionary<int, Vector3>();
                foreach (D3Sidecar.ScriptStateActionRecord a in
                         s_actions)
                {
                    if (!a.ConsumerActive &&
                        !ScriptStateCore.IsDoorOp(a))
                        continue;
                    if (a.Route == "interval")
                    {
                        intervalRoots.Add(a.RootScript);
                        continue;
                    }
                    if (a.Route == "see_player" &&
                        a.HasRootPos &&
                        !s_firedRoots.Contains(a.RootScript))
                    {
                        // EVT_AIN_SEEPLAYER (Dec 26 2026):
                        // LOS + range poll from the placed
                        // actor pos; guard (aware/ctr)
                        // decides. 60 m cap: D3 sight range
                        // is room/portal based, no distance
                        // arg in the event -- named earmark.
                        if (Vector3.Distance(pos, a.RootPos) <=
                                60f &&
                            LosClear(a.RootPos, pos))
                            seeRoots[a.RootScript] =
                                a.RootPos;
                        continue;
                    }
                    if (s_firedRoots.Contains(a.RootScript))
                        continue;
                    if (a.RootEvent == "EVT_USE" &&
                        a.RootName != null &&
                        s_store.Inventory.Contains(a.RootName))
                    {
                        // Auto-use approximation: Overload has
                        // no D3 inventory-use action; the Dallas
                        // guard (near the upload nodes) is the
                        // trigger. Guarded-branch pre-check
                        // only (Dec 23 2026): the unconditional
                        // keep-item else branch must not fire
                        // and consume the root at acquire time.
                        useRoots.Add(a.RootScript);
                        continue;
                    }
                    if (!a.HasRootPos)
                        continue;
                    float radius = -1f;
                    if (a.Route == "trigger")
                        radius = Math.Max(3f, a.RootRadius);
                    else if (a.Route == "object_activation" &&
                             a.RootEvent == "EVT_COLLIDE" &&
                             (a.RootType == "ITEM" ||
                              a.RootType == "ENEMY" ||
                              a.RootType == "DOOR"))
                        radius = kTargetRadius;
                    if (radius > 0f)
                    {
                        // Swept segment prev->pos, not a
                        // point sample (wind-chute skip).
                        Vector3 from = s_hasPrevPollPos
                            ? s_prevPollPos : pos;
                        float dSq = D3WindCore.SegmentPointDistSq(
                            a.RootPos.x, a.RootPos.y,
                            a.RootPos.z,
                            from.x, from.y, from.z,
                            pos.x, pos.y, pos.z);
                        if (dSq <= radius * radius)
                            roots.Add(a.RootScript);
                    }
                }
                // Player-collide/use/see contexts: the
                // event object is the player (otype 4).
                // Interval roots have no event object.
                SetEventContext(4, -1, "player");
                foreach (int root in roots)
                    if (ScriptStateCore.RootGuardPasses(s_store,
                            s_actions, root))
                        FireRoot(root, false);
                // One use root per poll (Dec 27 L6
                // flight2): both icons held entering one
                // pedestal room fired roots 4+5 same tick
                // and both placed at the same clipboard
                // destination. Witness-destination root
                // wins; losers latch suppressed until
                // their guard goes false, and the next
                // poll re-evaluates guards serialized
                // after the winner's placement applied.
                var useCandidates = new List<int>();
                foreach (int root in useRoots)
                {
                    bool passes = ScriptStateCore
                        .RootGuardPassesUse(s_store,
                            s_actions, root);
                    if (!passes)
                    {
                        s_suppressedUseRoots.Remove(root);
                        continue;
                    }
                    if (s_suppressedUseRoots.Contains(root))
                        continue;
                    useCandidates.Add(root);
                }
                if (useCandidates.Count > 0)
                {
                    int chosen = ScriptStateCore
                        .ChooseUseRoot(s_store, s_actions,
                            useCandidates);
                    foreach (int root in useCandidates)
                        if (root != chosen)
                        {
                            s_suppressedUseRoots.Add(root);
                            Debug.Log(kTag + " use root "
                                + root + " suppressed "
                                + "(one-per-poll, winner "
                                + chosen + "); latched "
                                + "until guard false.");
                        }
                    if (chosen >= 0)
                        FireRoot(chosen, false);
                }
                // Bundle A script budget: cap interval/see
                // poll firings per poll; deferred roots are
                // re-derived next poll (guard rechecked,
                // not consumed), bounded by poll rate.
                // Trigger/use roots near player uncapped.
                int scriptBudget = D3FrameBudget.Enabled
                    ? D3FrameBudget.BudgetFor(
                        D3FrameBudget.kScript)
                    : int.MaxValue;
                int scriptUsed = 0;
                foreach (int root in seeRoots.Keys)
                    if (ScriptStateCore.RootGuardPasses(s_store,
                            s_actions, root))
                    {
                        if (scriptUsed >= scriptBudget)
                        {
                            D3FrameBudget.TryAcquire(
                                D3FrameBudget.kScript);
                            continue;
                        }
                        scriptUsed++;
                        D3FrameBudget.TryAcquire(
                            D3FrameBudget.kScript);
                        Debug.Log(kTag + " see-player root " +
                            root + " firing (LOS).");
                        FireRoot(root, false);
                    }
                ClearEventContext();
                foreach (int root in intervalRoots)
                    if (ScriptStateCore.RootGuardPasses(s_store,
                            s_actions, root))
                    {
                        if (scriptUsed >= scriptBudget)
                        {
                            D3FrameBudget.TryAcquire(
                                D3FrameBudget.kScript);
                            continue;
                        }
                        scriptUsed++;
                        D3FrameBudget.TryAcquire(
                            D3FrameBudget.kScript);
                        FireRootRepeatable(root);
                    }
                s_prevPollPos = pos;
                s_hasPrevPollPos = true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " poll-roots failed: " +
                    ex.Message);
            }
        }

        private static void RestoreFiredRoots()
        {
            ObserveFired(true);
        }

        // Dec 29 2026 triage: ObserveFired ran two
        // FindObjectsOfType scene scans + two GetField
        // lookups every 10 Hz tick, then re-matched every
        // already-fired position against all actions.
        // Cache the arrays (refresh on null/stale entry
        // or every 5 s for late spawns) and FieldInfos,
        // and process only newly-fired instance IDs
        // (restore catch-up still processes all).
        private static TriggerBase[] s_observeTriggers;
        private static ScriptBase[] s_observeScripts;
        private static float s_observeRefreshAt;
        private static FieldInfo s_trigField;
        private static FieldInfo s_didField;
        private static bool s_observeFieldsResolved;
        private static readonly HashSet<int>
            s_observedFiredIds = new HashSet<int>();
        internal static bool ObserveIsNew(int id,
            bool restore, HashSet<int> seen)
        {
            if (restore) { seen.Add(id); return true; }
            return seen.Add(id);
        }

        // Match fired triggers/switches to root positions.
        // restore=true: catch-up scheduling (save/load).
        private static void ObserveFired(bool restore)
        {
            try
            {
                var firedPositions = new List<Vector3>();
                if (!s_observeFieldsResolved)
                {
                    s_observeFieldsResolved = true;
                    s_trigField = typeof(TriggerBase)
                        .GetField("m_has_triggered",
                            BindingFlags.NonPublic |
                            BindingFlags.Instance);
                    for (Type t = typeof(ScriptBase);
                         t != null && s_didField == null;
                         t = t.BaseType)
                        s_didField = t.GetField(
                            "did_activate",
                            BindingFlags.NonPublic |
                            BindingFlags.Public |
                            BindingFlags.Instance);
                }
                bool stale = s_observeTriggers == null ||
                    s_observeScripts == null ||
                    Now() >= s_observeRefreshAt;
                if (!stale)
                {
                    foreach (TriggerBase tb in
                             s_observeTriggers)
                        if (tb == null) { stale = true; break; }
                }
                if (!stale)
                {
                    foreach (ScriptBase sb in
                             s_observeScripts)
                        if (sb == null) { stale = true; break; }
                }
                if (stale)
                {
                    s_observeRefreshAt = Now() + 5f;
                    s_observeTriggers = UnityEngine.Object
                        .FindObjectsOfType<TriggerBase>();
                    s_observeScripts = UnityEngine.Object
                        .FindObjectsOfType<ScriptBase>();
                }
                if (s_trigField != null)
                    foreach (TriggerBase tb in
                             s_observeTriggers)
                        if (tb != null && tb.m_one_time &&
                            (bool)s_trigField.GetValue(tb) &&
                            ObserveIsNew(tb.GetInstanceID(),
                                restore, s_observedFiredIds))
                            firedPositions.Add(tb.transform.position);
                if (s_didField != null)
                    foreach (ScriptBase sb in
                             s_observeScripts)
                        if (sb != null &&
                            (bool)s_didField.GetValue(sb) &&
                            ObserveIsNew(sb.GetInstanceID(),
                                restore, s_observedFiredIds))
                            firedPositions.Add(sb.transform.position);
                if (firedPositions.Count == 0)
                    return;
                // Nearest-root matching (Dec 17 2026 Child C):
                // the old all-roots-within-3 m match cross-fired
                // the Chemical START/KILL switches 2.58 m apart.
                // Per fired position only the nearest root(s)
                // within 0.25 m of the nearest distance fire;
                // co-located roots still share.
                var roots = new HashSet<int>();
                foreach (Vector3 pos in firedPositions)
                {
                    float nearest = float.MaxValue;
                    foreach (D3Sidecar.ScriptStateActionRecord a in
                             s_actions)
                    {
                        if ((!a.ConsumerActive &&
                             !ScriptStateCore.IsDoorOp(a)) ||
                            !a.HasRootPos ||
                            (a.Route != "trigger" &&
                             a.Route != "object_activation"))
                            continue;
                        float d = Vector3.Distance(pos, a.RootPos);
                        if (d <= kRootRadius && d < nearest)
                            nearest = d;
                    }
                    if (nearest == float.MaxValue)
                        continue;
                    foreach (D3Sidecar.ScriptStateActionRecord a in
                             s_actions)
                    {
                        if ((!a.ConsumerActive &&
                             !ScriptStateCore.IsDoorOp(a)) ||
                            !a.HasRootPos ||
                            (a.Route != "trigger" &&
                             a.Route != "object_activation"))
                            continue;
                        if (Vector3.Distance(pos, a.RootPos) <=
                            nearest + 0.25f)
                            roots.Add(a.RootScript);
                    }
                }
                SetEventContext(4, -1, "player");
                foreach (int root in roots)
                    FireRoot(root, restore);
                ClearEventContext();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " fired-observe failed: " +
                    ex.Message);
            }
        }

        internal static void OnDestroyableDamage(
            Destroyable instance)
        {
            if (s_store == null || instance == null)
                return;
            Vector3 pos = instance.transform.position;
            // Slice 2 exists/shields feed: a destroyed prop
            // reads qObjExists==false / shields<=0 by position.
            try
            {
                if (instance.m_hp <= 0f)
                    s_store.DestroyedPos.Add(
                        ScriptStateCore.PosKey(pos));
            }
            catch (Exception) { }
            // EVT_DESTROY roots fire only on death, never
            // on a non-lethal hit (Dec 27 L6 comb: first
            // shot on each clutch would have counted as
            // destroyed). Other object_damage events keep
            // any-damage semantics.
            bool dead = instance.m_hp <= 0f;
            // Nearest-root only (Child C, see ObserveFired).
            float nearest = float.MaxValue;
            foreach (D3Sidecar.ScriptStateActionRecord a in s_actions)
                if ((a.ConsumerActive ||
                     ScriptStateCore.IsDoorOp(a)) &&
                    a.Route == "object_damage" &&
                    (dead || a.RootEvent != "EVT_DESTROY") &&
                    a.HasRootPos)
                {
                    float d = Vector3.Distance(pos, a.RootPos);
                    if (d <= kRootRadius && d < nearest)
                        nearest = d;
                }
            var roots = new HashSet<int>();
            if (nearest != float.MaxValue)
                foreach (D3Sidecar.ScriptStateActionRecord a in
                         s_actions)
                    if ((a.ConsumerActive ||
                         ScriptStateCore.IsDoorOp(a)) &&
                        a.Route == "object_damage" &&
                        (dead || a.RootEvent != "EVT_DESTROY") &&
                        a.HasRootPos &&
                        Vector3.Distance(pos, a.RootPos) <=
                            nearest + 0.25f)
                        roots.Add(a.RootScript);
            foreach (int root in roots)
                FireRoot(root, false);
            if (roots.Count > 0)
                ApplyDue();
        }

        // Switch carrier hit observation (Dec 22 2026): called
        // by D3SwitchCarrierGuard ONLY when the stock switch
        // has zero triggered_on_death links -- with links, the
        // converter-wired script's did_activate already feeds
        // ObserveFired and a second notification would
        // double-fire repeatable roots. Guard pre-check first:
        // a held guard never consumes the root, the switch is
        // repeatable and can be shot again (RadioDoorLock
        // door actions wait for the other switch's counter;
        // their anim/sound actions pass on the first hit).
        // Returns roots fired.
        internal static int OnSwitchHit(Vector3 pos,
            string switchName)
        {
            return OnSwitchHit(pos, switchName, true);
        }

        // isWeapon=false is a player bump/touch (Dec 22
        // 2026): weapon-only Dallas roots guard-hold and are
        // not consumed; player-or-weapon roots fire.
        internal static int OnSwitchHit(Vector3 pos,
            string switchName, bool isWeapon)
        {
            bool prevWeapon = true, prevBump = false;
            try
            {
                if (s_store == null)
                    return 0;
                prevWeapon = s_store.EventIsWeapon;
                prevBump = s_store.EventIsBump;
                s_store.EventIsWeapon = isWeapon;
                s_store.EventIsBump = !isWeapon;
                SetEventContext(isWeapon ? 5 : 4,
                    isWeapon ? 4 : -1,
                    isWeapon ? "player_weapon" : "player");
                // Dec 26 fixall slice B: face-swap collide
                // screens evaluate guards pre-toggle, before
                // the root actions mutate user vars.
                ScriptedFaceSwaps.OnObjectActivated(
                    switchName, pos);
                List<int> roots = ScriptStateCore.SelectSwitchRoots(
                    s_actions, switchName, pos, kRootRadius);
                int fired = 0;
                foreach (int root in roots)
                {
                    bool repeatable =
                        ScriptStateCore.IsRepeatableSwitchRoot(
                            s_actions, root);
                    if (!repeatable && s_firedRoots.Contains(root))
                        continue;
                    if (!ScriptStateCore.RootGuardPasses(
                            s_store, s_actions, root))
                    {
                        Debug.Log(kTag + " switch root " + root +
                            " (" + (switchName ?? "?") +
                            ") guard held; not consumed.");
                        continue;
                    }
                    UpdatePlayerPos();
                    int n = ScriptStateCore.ScheduleRoot(
                        s_store, s_actions, root, Now(), false);
                    if (!repeatable)
                        s_firedRoots.Add(root);
                    if (n > 0)
                    {
                        fired++;
                        Debug.Log(kTag + " switch root " + root +
                            " fired by switch " +
                            (isWeapon ? "hit" : "bump") + " (" +
                            (switchName ?? "?") + "); " + n +
                            " action(s) scheduled" +
                            (repeatable ? " (repeatable)" : "") +
                            ".");
                    }
                }
                if (fired > 0)
                    ApplyDue();
                return fired;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " switch-hit failed: " +
                    ex.Message);
                return 0;
            }
            finally
            {
                if (s_store != null)
                {
                    s_store.EventIsWeapon = prevWeapon;
                    s_store.EventIsBump = prevBump;
                    ClearEventContext();
                }
            }
        }

        // Does any Dallas EVT_COLLIDE root on this switch
        // allow a player bump (qObjIsPlayerOrPlayerWeapon)?
        internal static bool BumpAllowed(string switchName)
        {
            if (s_actions == null ||
                string.IsNullOrEmpty(switchName))
                return false;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     s_actions)
                if (a.RootName == switchName &&
                    a.RootEvent == "EVT_COLLIDE" &&
                    ScriptStateCore.GuardAllowsBump(a.GuardText))
                    return true;
            return false;
        }

        private static T Nearest<T>(Vector3 pos, float radius)
            where T : Component
        {
            T best = null;
            float bestDist = radius;
            foreach (T candidate in
                     UnityEngine.Object.FindObjectsOfType<T>())
            {
                if (candidate == null)
                    continue;
                float d = Vector3.Distance(pos,
                    candidate.transform.position);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = candidate;
                }
            }
            return best;
        }


        // Nearest stock security-key item to a grant
        // target (Dec 24 2026 L1 key): type-filtered,
        // so a grant can never bind (and hide) a
        // neighbouring pickup instead of the key.
        private static Item NearestSecurityKey(
            Vector3 pos, float radius)
        {
            Item best = null;
            float bestDist = radius;
            foreach (Item candidate in UnityEngine.Object
                         .FindObjectsOfType<Item>())
            {
                if (candidate == null ||
                    candidate.m_type !=
                        ItemType.KEY_SECURITY ||
                    candidate.transform == null)
                    continue;
                float d = Vector3.Distance(pos,
                    candidate.transform.position);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = candidate;
                }
            }
            return best;
        }

        // Does this grant target sit on a sidecar
        // security_key pickup record? Then it is a
        // key-class grant even when the item is already
        // gone (stock pickup won the race, or a repeat
        // inv_add at use time): the physical step must
        // not fall through to hiding the nearest other
        // item. Record pos is the placed key pos;
        // grant targets match it exactly except one
        // census offset of 1.437 m, inside 2.5 m.
        private static bool IsSecurityKeyGrantTarget(
            D3Sidecar.ScriptStateActionRecord a)
        {
            if (a.Op == "give_key")
                return true;
            if (!a.HasTargetPos)
                return false;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Pickups == null)
                return false;
            foreach (D3Sidecar.PickupRecord rec in
                     data.Pickups)
                if (rec.Role == "security_key" &&
                    Vector3.Distance(a.TargetPos,
                        rec.Pos) <= 2.5f)
                    return true;
            return false;
        }

        // Physical security-key grant (Dec 24 2026 L1
        // key): everything the stock KEY_SECURITY
        // pickup would have done, because the Dallas
        // proximity root may fire before touch and the
        // item is then removed. Unlock level per
        // KeyGrantUnlockLevel (stock AddKey for the
        // single-increment case, so popup/analytics/
        // sound match a touch pickup; direct set for
        // key_num jumps stock cannot express), pass
        // noted for the forcefield/HUD consumers,
        // GuideBot pickup flag set, item removed from
        // the master list and destroyed so absence
        // reads held everywhere. Returns false when
        // there is no local player yet (retry).
        private static bool GrantSecurityKeyItem(
            D3Sidecar.ScriptStateActionRecord a, Item item,
            bool alreadyGranted, string why)
        {
            Player player = GameManager.m_local_player;
            if (player == null || item == null)
                return false;
            int current = (int)player.m_unlock_level;
            int target = ScriptStateCore
                .KeyGrantUnlockLevel(a.Op, a.KeyNum,
                    current, alreadyGranted);
            if (target > current)
            {
                bool stocked = false;
                if (target == current + 1 && current < 3)
                {
                    try
                    {
                        stocked = player.AddKey() &&
                            (int)player.m_unlock_level >=
                                target;
                    }
                    catch (Exception) { }
                }
                if (!stocked)
                {
                    player.m_unlock_level =
                        (DoorLock)target;
                    try
                    {
                        GameplayManager.m_gm
                            .m_security_manager
                            .UpdateSecurityLevel();
                    }
                    catch (Exception) { }
                    try
                    {
                        GameplayManager.InfoPopup(
                            "SECURITY ACCESS GRANTED!",
                            "SECURITY KEY ACQUIRED!", 8f);
                    }
                    catch (Exception) { }
                }
            }
            try
            {
                ForcefieldGates.NotePassPickup(
                    item.transform.position);
            }
            catch (Exception) { }
            Robot.m_player_picked_up_security_key = true;
            s_ghostedItems.Remove(item.GetInstanceID());
            try
            {
                RobotManager.RemoveItemFromList(item);
            }
            catch (Exception) { }
            Debug.Log(kTag + " key grant " + a.TargetName +
                " (" + a.Op + " key_num=" + a.KeyNum +
                ") unlock " + current + "->" +
                (int)player.m_unlock_level +
                " item removed at " +
                item.transform.position + " (" + why +
                ", script " + a.Script + ").");
            UnityEngine.Object.Destroy(item.gameObject);
            return true;
        }

        private static Item TaggedItem(
            D3Sidecar.ScriptStateActionRecord a)
        {
            if (a.TargetName == null)
                return null;
            foreach (Item tagged in Resources
                     .FindObjectsOfTypeAll<Item>())
            {
                if (tagged == null ||
                    tagged.gameObject == null ||
                    tagged.gameObject.scene.name == null)
                    continue;
                D3EntityTag tag = tagged.gameObject
                    .GetComponent<D3EntityTag>();
                if (tag != null &&
                    tag.CustomName == a.TargetName)
                    return tagged;
            }
            return null;
        }

        private static void SetVisible(GameObject go,
            bool visible, bool ghosted = true,
            bool cloaked = false,
            bool collidersOn = true)
        {
            D3EntityTag entityTag = go == null
                ? null
                : go.GetComponent<D3EntityTag>();
            // Create the tag if missing (Dec 23 2026
            // re-diagnosis): at fresh level start the
            // script ghost op runs BEFORE
            // TagSceneEntities, so writing Ghosted only
            // to a pre-existing tag silently dropped
            // it; the later-created tag defaulted
            // Ghosted=false and every inert gate read
            // false in flight.
            if (entityTag == null && go != null)
                entityTag = go.AddComponent<D3EntityTag>();
            if (entityTag != null)
            {
                // Ghost and cloak are distinct (Dec 23
                // 2026): ghosted = not in the world,
                // inert; cloaked = in the world, fights.
                entityTag.Ghosted = !visible && ghosted;
                entityTag.Cloaked = !visible && cloaked;
            }
            // Park a ghosted robot inert on the spot:
            // asleep + no velocity. The persistent gates
            // (set_AI_mode / UpdateTargetInfo /
            // MaybeFire / evader) keep it there until a
            // Dallas unghost; without them stock awaken
            // re-enters APPROACH by distance alone --
            // the invisible plaza mercenaries.
            if (!visible && ghosted && go != null)
            {
                Robot parked = go.GetComponent<Robot>();
                if (parked != null &&
                    !parked.m_is_guide_bot)
                {
                    try
                    {
                        parked.AI_mode =
                            AIModeType.ASLEEP;
                        // Dec 25 2026 crash class: a
                        // lurking carrier (CLAW SuperThief)
                        // parked ASLEEP kept submode
                        // LURKING; on unghost+seen stock
                        // MaybeExitAsleep recursed to stack
                        // overflow. Park clean.
                        if (parked.AI_submode ==
                                AISubmodeType.LURKING)
                            parked.AI_submode =
                                AISubmodeType.WANDER;
                        RobotWakeFlags.Clear(parked);
                        if (parked.c_rigidbody != null)
                            parked.c_rigidbody.velocity =
                                Vector3.zero;
                    }
                    catch (Exception) { }
                }
            }
            // Dec 25 2026 L3: unghost enabled EVERY
            // renderer, resurrecting the stock carrier
            // globe under a D3 pickup graft (yellow globe
            // beside the cartridge/holder). Graft
            // renderers follow ghost state; stock carrier
            // renderers under a graft stay hidden.
            // D3StockHidden_* (superthief skin) likewise.
            bool hasGraft =
                D3PickupCoverage.HasAnyGraft(go.transform);
            foreach (Renderer r in
                     go.GetComponentsInChildren<Renderer>(true))
                if (r != null && !r.gameObject.name.StartsWith(
                        ThiefSteal.kStockHiddenPrefix))
                {
                    bool baseVisible =
                        D3PickupCoverage.DecideRendererVisible(
                            D3PickupCoverage.IsUnderGraft(
                                r.transform, go.transform),
                            hasGraft, visible);
                    r.enabled = baseVisible;
                    // FPS slice C compose: record base so
                    // the entity distance gate can never
                    // resurrect a ghosted/cloaked entity on
                    // approach, and unghost while far is
                    // gated back off in the same call.
                    EntityDistanceGate.NotifyRendererBase(
                        r, baseVisible);
                }
            // ALL colliders, triggers included (Dec 22
            // 2026 cartridge/thief slice): ghost = not in
            // the world. Leaving trigger colliders live
            // made the ghosted Final Cartridge + hidden
            // DataHolder cloak grabbable invisibly at the
            // upload nodes; uncloak/unghost must likewise
            // restore hittability (renderers + colliders
            // ON), which the counts log now proves.
            foreach (Collider c in
                     go.GetComponentsInChildren<Collider>(true))
                if (c != null)
                    c.enabled = visible && collidersOn;
        }

        private static string VisibilityCounts(GameObject go)
        {
            int rOn = 0, rTot = 0, cOn = 0, cTot = 0, tOn = 0;
            foreach (Renderer r in
                     go.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r.gameObject.name.StartsWith(
                        ThiefSteal.kStockHiddenPrefix))
                    continue;
                rTot++;
                if (r.enabled) rOn++;
            }
            foreach (Collider c in
                     go.GetComponentsInChildren<Collider>(true))
            {
                if (c == null) continue;
                cTot++;
                if (c.enabled) cOn++;
                if (c.isTrigger && c.enabled) tOn++;
            }
            return "renderers=" + rOn + "/" + rTot +
                " colliders=" + cOn + "/" + cTot +
                " triggersOn=" + tOn;
        }

        // Identity-first robot bind for physical ops: the
        // tracked thief instance (wherever it roamed),
        // then the destroy-root binding by Dallas name,
        // then nearest at the placed position. A roamed
        // ghosted bot is never at its placed position, so
        // nearest-only silently gave up (Dec 22 flight).

        // ---- Dec 30 Wave C attach family ----
        // aAttachObject(gname, gp, parent, gp) spawn-attach,
        // aUnAttachObject detach, aAIGoalPickUpObject with
        // locomotion (fly to object, then parent -- was
        // instant teleport-parent), aAIGoalLandOnObject,
        // aAIGoalCircleDistance, aAIClearGoal. Deployed
        // records: L9 attach x4 (seismicdisruptor onto
        // stabilizers) + pickup x5 (Covert components),
        // L2 detach/land (RescueShuttle, bespoke chain
        // also runs) + pickup x2 (chemical droid/ball,
        // saved-handle), L6 tug pickup, L8 attach_existing.
        // Gunpoint indices ride Numbers/args; exact D3
        // gunpoint offsets are not in the sidecar, so the
        // child parents world-preserving at its placed /
        // spawn pose (named earmark, same as bundle6).
        private class AttachJob
        {
            public Transform Actor;
            public Transform Child;
            public string Label;
            public float ReachM;
            public float Deadline;
            public bool Land;
            public bool Logged;
            public bool Redriven;
        }
        private static readonly List<AttachJob> s_attachJobs =
            new List<AttachJob>();
        internal static int AttachJobCount
        {
            get { return s_attachJobs.Count; }
        }
        // Pure (verifier): quoted first Dallas arg.
        internal static string QuotedArg(string args)
        {
            if (string.IsNullOrEmpty(args)) return null;
            int a = args.IndexOf('"');
            if (a < 0) return null;
            int b = args.IndexOf('"', a + 1);
            if (b <= a + 1) return null;
            return args.Substring(a + 1, b - a - 1);
        }
        // Pure (verifier): pickup reach -- parent only
        // when the actor has actually arrived.
        internal static bool AttachArrived(float distM,
            float reachM)
        {
            return distM <= reachM;
        }
        // Pure (verifier) Dec 30 boss-orient: pickup
        // drive destination hovers inside reach above
        // the child (ship grabs from above; child then
        // hangs below the actor on the escape rail).
        // Land jobs drive to the child itself.
        internal static Vector3 AttachDriveDest(
            Vector3 childPos, float reachM, bool land)
        {
            if (land) return childPos;
            return childPos + Vector3.up *
                (reachM * 0.8f);
        }
        // Re-drive a stalled rail actor only while it is
        // still in the pickup area; once a Dallas escape
        // path has carried it away, do not fight the
        // script chain by flying it back.
        internal static bool AttachRedriveAllowed(
            float distM, float reachM)
        {
            return distM > reachM && distM <= 30f;
        }
        internal const float kPickupReachM = 6f;
        internal const float kLandReachM = 4f;
        private static Transform NamedTransform(string name,
            Vector3 pos, bool hasPos)
        {
            GameObject go = D3Reactors.GoForName(name) ??
                DoorActorProps.FindByName(name);
            if (go != null) return go.transform;
            return AttachTransform(name, pos, hasPos);
        }
        private static Transform ActorTransform(
            D3Sidecar.ScriptStateActionRecord a,
            ScriptStateCore.Pending pending)
        {
            if (pending != null &&
                pending.EventRobot != null)
                return pending.EventRobot.transform;
            if (pending != null &&
                pending.EventVehicle != null &&
                pending.EventVehicle.Root != null)
                return pending.EventVehicle.Root.transform;
            if (pending != null &&
                pending.EventIdentity != null)
            {
                Transform t = NamedTransform(
                    pending.EventIdentity,
                    Vector3.zero, false);
                if (t != null) return t;
            }
            if (a.RootName != null)
                return NamedTransform(a.RootName,
                    a.RootPos, a.HasRootPos);
            return null;
        }
        private static void DriveActorTo(Transform actor,
            Vector3 dest, string label)
        {
            Robot bot = actor.GetComponent<Robot>();
            if (bot != null)
            {
                RobotObjective obj = ObjectiveFor(bot);
                obj.TargetPos = dest;
                obj.HasTarget = true;
                obj.TargetName = label;
                obj.Nodes = null;
                obj.HasRoute = false;
                obj.NextPlanAt = 0f;
                obj.ArrivedLogged = false;
                return;
            }
            D3Vehicles.Vehicle veh =
                D3Vehicles.NearestVehicle(
                    actor.position, 8f);
            if (veh != null && veh.Root != null &&
                veh.Root.transform == actor)
                D3Vehicles.GotoObject(veh, dest, -1);
            // Scripted-actor rail (Covert/tug/rescue):
            // Dec 30 boss-orient -- actually drive the
            // rail entity to the destination. Before,
            // this did nothing and assumed a Dallas path
            // was still moving the actor; the L6 tug had
            // already completed its path 13.6 m above the
            // Phoenix, so the pickup job waited forever
            // and the escape path left without the ship.
            D3Reactors.DriveToTransform(actor, dest,
                label);
        }
        private static void TickAttachJobs()
        {
            for (int i = s_attachJobs.Count - 1; i >= 0; i--)
            {
                AttachJob j = s_attachJobs[i];
                if (j.Actor == null || j.Child == null)
                {
                    Debug.Log(kTag + " attach job " +
                        j.Label + " actor/child gone; " +
                        "dropped loud.");
                    s_attachJobs.RemoveAt(i);
                    continue;
                }
                float dist = Vector3.Distance(
                    j.Actor.position, j.Child.position);
                if (AttachArrived(dist, j.ReachM))
                {
                    if (j.Land)
                        j.Actor.SetParent(j.Child, true);
                    else
                        j.Child.SetParent(j.Actor, true);
                    Debug.Log(kTag + " attach job " +
                        j.Label + " arrived dist=" +
                        dist.ToString("F2") +
                        "m; parented.");
                    s_attachJobs.RemoveAt(i);
                }
                else if (Now() > j.Deadline)
                {
                    Debug.Log(kTag + " attach job " +
                        j.Label + " TIMEOUT dist=" +
                        dist.ToString("F2") +
                        "m reach=" + j.ReachM +
                        "; NOT parented (fail loud, " +
                        "no teleport).");
                    s_attachJobs.RemoveAt(i);
                }
                else
                {
                    // Rail actor stalled short of reach
                    // (path completed early / superseded):
                    // re-drive while still in the area.
                    if (D3Reactors.IsRailActor(j.Actor) &&
                        D3Reactors.RailIdle(j.Actor) &&
                        AttachRedriveAllowed(dist,
                            j.ReachM))
                    {
                        DriveActorTo(j.Actor,
                            AttachDriveDest(
                                j.Child.position,
                                j.ReachM, j.Land),
                            j.Label);
                        if (!j.Redriven)
                        {
                            j.Redriven = true;
                            Debug.Log(kTag +
                                " attach job " + j.Label +
                                " rail idle dist=" +
                                dist.ToString("F2") +
                                "m; re-drive to child.");
                        }
                    }
                    if (!j.Logged)
                    {
                        j.Logged = true;
                        Debug.Log(kTag + " attach job " +
                            j.Label + " locomoting dist=" +
                            dist.ToString("F2") + "m.");
                    }
                }
            }
        }
        private static bool QueueAttachJob(Transform actor,
            Transform child, string label, float reachM,
            bool land)
        {
            float dist = Vector3.Distance(
                actor.position, child.position);
            if (AttachArrived(dist, reachM))
            {
                if (land) actor.SetParent(child, true);
                else child.SetParent(actor, true);
                Debug.Log(kTag + " " + label +
                    " arrived dist=" +
                    dist.ToString("F2") + "m; parented.");
                return true;
            }
            DriveActorTo(actor,
                AttachDriveDest(child.position, reachM,
                    land),
                label);
            s_attachJobs.Add(new AttachJob
            {
                Actor = actor, Child = child,
                Label = label, ReachM = reachM,
                Deadline = Now() + 120f, Land = land,
            });
            Debug.Log(kTag + " " + label +
                " locomotion queued dist=" +
                dist.ToString("F2") + "m reach=" +
                reachM + ".");
            return true;
        }

        // Attach binding (Dec 28 bundle6): entity tag by
        // Dallas custom name first, else nearest
        // Destroyable/Item at placed pos. Never a robot
        // or the player ship.
        private static Transform AttachTransform(
            string name, Vector3 pos, bool hasPos)
        {
            if (name != null)
                foreach (D3EntityTag tag in Resources
                         .FindObjectsOfTypeAll<D3EntityTag>())
                {
                    if (tag == null ||
                        tag.gameObject == null ||
                        tag.gameObject.scene.name == null)
                        continue;
                    if (tag.CustomName == name)
                        return tag.transform;
                }
            if (!hasPos)
                return null;
            Destroyable prop = Nearest<Destroyable>(pos,
                kTargetRadius);
            if (prop != null)
                return prop.transform;
            Item item = Nearest<Item>(pos, kTargetRadius);
            return item != null ? item.transform : null;
        }

        private static Robot BoundRobot(
            D3Sidecar.ScriptStateActionRecord a,
            Vector3 effPos, bool hasEffPos)
        {
            // D3EntityTag identity first (save-state v2):
            // exact Dallas custom name, any distance,
            // active or chunked-out.
            if (a.TargetName != null)
                foreach (Robot tagged in Resources
                         .FindObjectsOfTypeAll<Robot>())
                {
                    if (tagged == null ||
                        tagged.gameObject == null ||
                        tagged.gameObject.scene.name == null)
                        continue;
                    D3EntityTag tag = tagged.gameObject
                        .GetComponent<D3EntityTag>();
                    if (tag != null &&
                        tag.CustomName == a.TargetName)
                        return tagged;
                }
            Robot robot = a.TargetGname != null
                ? ThiefSteal.RobotForGname(a.TargetGname)
                : null;
            if (robot != null)
                return robot;
            if (a.TargetName != null)
                foreach (RobotBinding bind in s_robotBindings)
                    if (bind.Name == a.TargetName &&
                        bind.Bot != null && !bind.Dead)
                        return bind.Bot;
            return hasEffPos
                ? Nearest<Robot>(effPos, kTargetRadius)
                : null;
        }

        // Placed position for a Dallas object name, from
        // any script-state target/root record (saved-handle
        // endpoints resolve through the store name).
        private static bool NamePos(string name, out Vector3 pos)
        {
            pos = Vector3.zero;
            if (name == null)
                return false;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     s_actions)
            {
                if (a.TargetName == name && a.HasTargetPos)
                {
                    pos = a.TargetPos;
                    return true;
                }
                if (a.RootName == name && a.HasRootPos)
                {
                    pos = a.RootPos;
                    return true;
                }
            }
            return false;
        }

        private static bool EndpointPos(
            D3Sidecar.ScriptStateActionRecord a, bool source,
            Vector3 eventPos, bool hasEventPos, out Vector3 pos)
        {
            pos = Vector3.zero;
            string kind = source ? a.FxSourceKind
                : a.TargetKind;
            string name = source ? a.FxSourceName
                : a.TargetName;
            int slot = source ? a.FxSourceSlot : a.TargetSlot;
            if (source && a.HasFxSourcePos)
            {
                pos = a.FxSourcePos;
                return true;
            }
            if (!source && a.HasTargetPos)
            {
                // Live item position wins (cartridge moved
                // to the holder before the bolts fire).
                Item item = Nearest<Item>(a.TargetPos,
                    kTargetRadius);
                pos = item != null
                    ? item.transform.position : a.TargetPos;
                return true;
            }
            if (kind == "saved_handle" && s_store != null)
            {
                string saved;
                if (s_store.SavedHandles.TryGetValue(slot,
                        out saved))
                    return NamePos(saved, out pos);
                return false;
            }
            if (kind == "event_object" && hasEventPos)
            {
                pos = eventPos;
                return true;
            }
            return NamePos(name, out pos);
        }

        private static void TickSparks()
        {
            if (s_sparks.Count == 0)
                return;
            var done = new List<string>();
            foreach (KeyValuePair<string, SparkEmitter> kv
                     in s_sparks)
                if (Time.time >= kv.Value.Until)
                    done.Add(kv.Key);
            foreach (string key in done)
            {
                SparkEmitter em = s_sparks[key];
                if (em.Go != null)
                    UnityEngine.Object.Destroy(em.Go);
                s_sparks.Remove(key);
                Debug.Log(kTag + " spark " + key +
                    " expired (Dallas duration).");
            }
        }

        // Physical subset. Returns false when the target entity
        // is not present yet (retry), true when applied or when
        // the op has no physical step to retry.

        // ---- Dec 26 2026 room/misc consumers ----
        private class RoomWind
        {
            public Vector3 Min, Max, Vec;
            public float Speed;
            public bool Logged;
            public string Name;
            // Dec 29 2026 wind visual (Jason: tunnels
            // need the Overload wind-tunnel effect so
            // the player can SEE the carry, incl.
            // vertical sections between level parts).
            public GameObject Visual;
            public ParticleSystem[] VisualPs;
        }
        private class RoomPulse
        {
            public Vector3 Min, Max;
            public float PeriodS;
            public float StartAt;
            public Dictionary<Light, float> Base =
                new Dictionary<Light, float>();
        }
        private static readonly List<RoomWind> s_winds =
            new List<RoomWind>();
        private static readonly List<RoomPulse> s_pulses =
            new List<RoomPulse>();
        private static readonly List<Vector3> s_sparePos =
            new List<Vector3>();
        private static readonly HashSet<string> s_spareNames =
            new HashSet<string>();
        private static readonly HashSet<string> s_spareTypes =
            new HashSet<string>();
        private static int s_waypointIndex = -1;
        private static Vector3 s_waypointPos;
        private static bool s_hasWaypoint;
        private static float s_shakeAmp;
        private static float s_shakeUntil;
        private static float s_lastArmor = -1f;
        private static bool s_playerWasDead;

        private static bool StartRoomWind(
            D3Sidecar.ScriptStateActionRecord a)
        {
            if (!a.HasRoomBounds)
            {
                Debug.Log(kTag + " room_wind " + a.RoomName +
                    " no bounds; recorded.");
                return true;
            }
            s_winds.RemoveAll(w =>
            {
                bool same = w.Min == a.RoomBoundsMin &&
                    w.Max == a.RoomBoundsMax;
                if (same && w.Visual != null)
                    UnityEngine.Object.Destroy(w.Visual);
                return same;
            });
            if (a.WindSpeed > 0f &&
                a.WindVec.sqrMagnitude > 0.0001f)
            {
                var wind = new RoomWind
                {
                    Min = a.RoomBoundsMin,
                    Max = a.RoomBoundsMax,
                    Vec = a.WindVec,
                    Speed = a.WindSpeed,
                    Name = a.RoomName,
                };
                SpawnWindVisual(wind);
                s_winds.Add(wind);
            }
            Debug.Log(kTag + " room wind " + a.RoomName +
                " vec=" + a.WindVec + " speed=" +
                a.WindSpeed + " (script " + a.Script + ").");
            return true;
        }

        // Stock Overload wind-tunnel visual: prefab
        // entity_trigger_box_windtunnel carries the
        // particle streaks (TriggerWindTunnel.Start
        // scales child particle shape to m_size and
        // sets emission = volume x 0.25). Clone it,
        // strip trigger/collider (our Dallas wind
        // force stays the only force -- no double
        // push), orient forward = wind dir, shape =
        // room bounds in the wind frame, emission
        // capped (D3 rooms can be 90 m chambers;
        // stock tunnels are tube-sized). Fallback:
        // built stretched streaks on the stock
        // windtunnel_scroll material. Translucent,
        // never opaque-blocking.
        private static void SpawnWindVisual(RoomWind wind)
        {
            try
            {
                Vector3 dir = wind.Vec.normalized;
                Vector3 centre = (wind.Min + wind.Max)
                    * 0.5f;
                Vector3 ext = wind.Max - wind.Min;
                Vector3 upHint = Mathf.Abs(dir.y) > 0.99f
                    ? Vector3.forward : Vector3.up;
                Quaternion rot = Quaternion.LookRotation(
                    dir, upHint);
                Vector3 right = rot * Vector3.right;
                Vector3 up = rot * Vector3.up;
                Vector3 size = new Vector3(
                    Mathf.Abs(right.x) * ext.x +
                    Mathf.Abs(right.y) * ext.y +
                    Mathf.Abs(right.z) * ext.z,
                    Mathf.Abs(up.x) * ext.x +
                    Mathf.Abs(up.y) * ext.y +
                    Mathf.Abs(up.z) * ext.z,
                    Mathf.Abs(dir.x) * ext.x +
                    Mathf.Abs(dir.y) * ext.y +
                    Mathf.Abs(dir.z) * ext.z);
                float terminal = D3WindCore.TerminalMs(
                    wind.Speed);
                float visSpeed = D3WindCore
                    .WindVisualSpeed(terminal, size.z);
                float rate = D3WindCore.WindVisualRate(
                    ext.x * ext.y * ext.z, terminal);
                GameObject go = null;
                string source = "built-streaks";
                GameObject prefab = Resources.Load(
                    "entity_trigger_box_windtunnel",
                    typeof(GameObject)) as GameObject;
                if (prefab != null)
                {
                    go = UnityEngine.Object.Instantiate(
                        prefab);
                    source = "stock-prefab";
                    foreach (TriggerWindTunnel tw in
                        go.GetComponentsInChildren
                            <TriggerWindTunnel>(true))
                        UnityEngine.Object.Destroy(tw);
                    foreach (Collider col in
                        go.GetComponentsInChildren
                            <Collider>(true))
                        UnityEngine.Object.Destroy(col);
                    foreach (Rigidbody rb in
                        go.GetComponentsInChildren
                            <Rigidbody>(true))
                        UnityEngine.Object.Destroy(rb);
                }
                if (go == null)
                {
                    go = new GameObject("D3WindVisual");
                    ParticleSystem ps = go.AddComponent
                        <ParticleSystem>();
                    ParticleSystemRenderer rend = ps
                        .GetComponent
                            <ParticleSystemRenderer>();
                    Material mat = Resources.Load(
                        "windtunnel_scroll",
                        typeof(Material)) as Material;
                    if (mat == null)
                    {
                        Shader sh = Shader.Find(
                            "Particles/Alpha Blended");
                        if (sh != null)
                        {
                            mat = new Material(sh);
                            mat.color = new Color(
                                0.75f, 0.9f, 1f, 0.35f);
                        }
                    }
                    if (rend != null && mat != null)
                        rend.material = mat;
                    if (rend != null)
                    {
                        rend.renderMode =
                            ParticleSystemRenderMode
                                .Stretch;
                        rend.lengthScale = 2.5f;
                        rend.velocityScale = 0.35f;
                        rend.shadowCastingMode =
                            UnityEngine.Rendering
                                .ShadowCastingMode.Off;
                        rend.receiveShadows = false;
                    }
                }
                go.name = "D3WindVisual_" +
                    (wind.Name ?? "room");
                go.transform.position = centre;
                go.transform.rotation = rot;
                ParticleSystem[] systems = go
                    .GetComponentsInChildren
                        <ParticleSystem>(true);
                foreach (ParticleSystem ps in systems)
                {
                    var main = ps.main;
                    main.loop = true;
                    main.simulationSpace =
                        ParticleSystemSimulationSpace
                            .World;
                    main.startSpeed =
                        new ParticleSystem.MinMaxCurve(
                            visSpeed * 0.8f,
                            visSpeed * 1.25f);
                    float life = Mathf.Clamp(
                        size.z / Mathf.Max(visSpeed, 1f),
                        0.6f, 6f);
                    main.startLifetime =
                        new ParticleSystem.MinMaxCurve(
                            life * 0.7f, life);
                    main.maxParticles = 700;
                    main.gravityModifier = 0f;
                    var shape = ps.shape;
                    shape.shapeType =
                        ParticleSystemShapeType.Box;
                    shape.scale = size;
                    var emission = ps.emission;
                    emission.rateOverTime = rate;
                    ps.Play();
                }
                wind.Visual = go;
                wind.VisualPs = systems;
                Debug.Log(kTag + " wind visual " +
                    wind.Name + " source=" + source +
                    " dir=" + dir + " size=" + size +
                    " rate=" + rate.ToString("F0") +
                    "/s visSpeed=" +
                    visSpeed.ToString("F1") +
                    " m/s terminal=" +
                    terminal.ToString("F1") + " m/s.");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " wind visual failed" +
                    " (fail open, force stands): " +
                    ex.Message);
            }
        }

        private static bool StartRoomPulse(
            D3Sidecar.ScriptStateActionRecord a)
        {
            if (!a.HasRoomBounds || a.PulseTimeS <= 0f)
            {
                Debug.Log(kTag + " room pulse " +
                    a.RoomName + " no bounds/period; " +
                    "recorded.");
                return true;
            }
            var pulse = new RoomPulse
            {
                Min = a.RoomBoundsMin,
                Max = a.RoomBoundsMax,
                PeriodS = a.PulseTimeS,
                StartAt = Time.time,
            };
            foreach (Light light in
                     UnityEngine.Object
                         .FindObjectsOfType<Light>())
            {
                if (light == null)
                    continue;
                Vector3 pos = light.transform.position;
                if (pos.x >= pulse.Min.x &&
                    pos.x <= pulse.Max.x &&
                    pos.y >= pulse.Min.y &&
                    pos.y <= pulse.Max.y &&
                    pos.z >= pulse.Min.z &&
                    pos.z <= pulse.Max.z)
                    pulse.Base[light] = light.intensity;
            }
            s_pulses.RemoveAll(x =>
                x.Min == pulse.Min && x.Max == pulse.Max);
            s_pulses.Add(pulse);
            Debug.Log(kTag + " room lighting pulse " +
                a.RoomName + " period=" + a.PulseTimeS +
                "s lights=" + pulse.Base.Count +
                " (script " + a.Script + ").");
            return true;
        }

        private static void StartShake(float amount)
        {
            // D3 amount 0-100 (aMiscViewerShake).
            s_shakeAmp = Math.Max(s_shakeAmp,
                Math.Min(100f, Math.Max(0f, amount)));
            s_shakeUntil = Time.time + 1.5f;
            Debug.Log(kTag + " viewer shake amount=" +
                amount + ".");
        }

        private static bool DestroyAllRobots(
            D3Sidecar.ScriptStateActionRecord a)
        {
            int killed = 0, spared = 0;
            if (RobotManager.m_master_robot_list != null)
            {
                var bots = new List<Robot>(
                    RobotManager.m_master_robot_list);
                foreach (Robot robot in bots)
                {
                    if (robot == null || robot.m_hp <= 0f)
                        continue;
                    if (robot.m_is_guide_bot)
                    {
                        spared++;
                        continue;
                    }
                    D3EntityTag tag = robot.gameObject
                        .GetComponent<D3EntityTag>();
                    bool spare = tag != null &&
                        ((tag.CustomName != null &&
                          s_spareNames.Contains(
                              tag.CustomName)) ||
                         (tag.Gname != null &&
                          s_spareTypes.Contains(tag.Gname)));
                    if (!spare)
                        foreach (Vector3 pos in s_sparePos)
                            if (Vector3.Distance(
                                    robot.transform.position,
                                    pos) <= kTargetRadius)
                            {
                                spare = true;
                                break;
                            }
                    if (spare)
                    {
                        spared++;
                        continue;
                    }
                    robot.ApplyDamage(new DamageInfo
                    {
                        damage = 99999f,
                        owner = robot.gameObject,
                        pos = robot.transform.position,
                        type = DamageType.GENERIC,
                        weapon = ProjPrefab.none
                    });
                    killed++;
                }
            }
            Debug.Log(kTag + " destroy all robots: killed=" +
                killed + " spared=" + spared +
                " (script " + a.Script + ").");
            return true;
        }

        // Dec 28 2026 wave1 wind force (L6 WindTunnel1,
        // Jason flight): D3 physics.cpp wind is a drag
        // force (wind*drag*16), terminal drift = script
        // speed in D3 units/s (DallasFuncs: speed 10 is
        // faster than the player ship; L6 speed 30 is a
        // one-way chute toward the boss). The old consumer
        // teleported the ship transform at speed*0.20 m/s,
        // pinning it against the (sealed) exit pane with
        // no collision response and no GuideBot push.
        // Now: accelerate the rigidbody velocity component
        // along the wind toward the D3 terminal drift
        // (speed*0.20 m/s at converter SCALE) with a
        // first-order approach; thrust/trichord still fight
        // it through physics, walls still collide.
        // Pure decision (harness): velocity delta along dir.
        internal static float WindVelocityDelta(
            float velAlongDir, float windSpeedD3, float dt)
        {
            return D3WindCore.WindVelocityDelta(
                velAlongDir, windSpeedD3, dt);
        }
        private static void ApplyWindToBody(
            Rigidbody rb, Vector3 pos, float dt)
        {
            if (rb == null) return;
            foreach (RoomWind wind in s_winds)
            {
                if (pos.x < wind.Min.x || pos.x > wind.Max.x ||
                    pos.y < wind.Min.y || pos.y > wind.Max.y ||
                    pos.z < wind.Min.z || pos.z > wind.Max.z)
                    continue;
                Vector3 dir = wind.Vec;
                if (dir.sqrMagnitude <= 0.0001f) continue;
                dir = dir.normalized;
                float along = Vector3.Dot(rb.velocity, dir);
                rb.velocity += dir * WindVelocityDelta(
                    along, wind.Speed, dt);
                if (!wind.Logged)
                {
                    wind.Logged = true;
                    Debug.Log(kTag + " room wind force " +
                        "active speed=" + wind.Speed +
                        " terminal=" +
                        D3WindCore.TerminalMs(wind.Speed)
                            .ToString("F1") +
                        " m/s dir=" + dir + ".");
                }
            }
        }

        // Wind drift / pulse / shake / waypoint respawn.
        private static void TickRoomMisc(float dt)
        {
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship != null)
                {
                    Vector3 pos = ship.transform.position;
                    if (s_winds.Count > 0)
                    {
                        // Visual emission distance gate:
                        // streaks only near the room.
                        foreach (RoomWind w in s_winds)
                        {
                            if (w.VisualPs == null)
                                continue;
                            Vector3 c = (w.Min + w.Max)
                                * 0.5f;
                            Vector3 e = (w.Max - w.Min)
                                * 0.5f;
                            bool near = Mathf.Abs(
                                    pos.x - c.x) < e.x + 90f &&
                                Mathf.Abs(pos.y - c.y) <
                                    e.y + 90f &&
                                Mathf.Abs(pos.z - c.z) <
                                    e.z + 90f;
                            foreach (ParticleSystem ps in
                                     w.VisualPs)
                            {
                                if (ps == null) continue;
                                var em = ps.emission;
                                if (em.enabled != near)
                                    em.enabled = near;
                            }
                        }
                        ApplyWindToBody(
                            ship.GetComponent<Rigidbody>(),
                            pos, dt);
                        Robot gb = Robot.m_guidebot;
                        if (gb != null && Robot.GuidebotAlive)
                            ApplyWindToBody(
                                gb.GetComponent<Rigidbody>(),
                                gb.transform.position, dt);
                    }
                    // Waypoint respawn: armor 0 -> >0 edge
                    // is death->respawn; D3 respawns at the
                    // current waypoint start pos.
                    try
                    {
                        System.Reflection.FieldInfo af =
                            ship.GetType().GetField(
                                "m_armor");
                        if (af != null)
                        {
                            float armor =
                                (float)af.GetValue(ship);
                            if (armor <= 0f)
                                s_playerWasDead = true;
                            else if (s_playerWasDead &&
                                     s_hasWaypoint)
                            {
                                s_playerWasDead = false;
                                if (Vector3.Distance(
                                        ship.transform
                                            .position,
                                        s_waypointPos) > 5f)
                                {
                                    ship.transform.position =
                                        s_waypointPos;
                                    Debug.Log(kTag +
                                        " respawn at " +
                                        "waypoint " +
                                        s_waypointIndex +
                                        " pos " +
                                        s_waypointPos + ".");
                                }
                            }
                            else if (armor > 0f)
                                s_playerWasDead = false;
                            s_lastArmor = armor;
                        }
                    }
                    catch (Exception) { }
                }
                foreach (RoomPulse pulse in s_pulses)
                {
                    float phase = (Time.time -
                        pulse.StartAt) / pulse.PeriodS;
                    float scalar = 0.5f + 0.5f *
                        (float)Math.Sin(phase *
                            2.0 * Math.PI);
                    foreach (KeyValuePair<Light, float> kv
                             in pulse.Base)
                        if (kv.Key != null)
                            kv.Key.intensity =
                                kv.Value * scalar;
                }
                if (Time.time < s_shakeUntil &&
                    s_shakeAmp > 0f)
                {
                    Camera cam = Camera.main;
                    if (cam != null)
                    {
                        float deg = s_shakeAmp * 0.02f;
                        cam.transform.Rotate(
                            UnityEngine.Random.Range(
                                -deg, deg),
                            UnityEngine.Random.Range(
                                -deg, deg),
                            UnityEngine.Random.Range(
                                -deg, deg));
                    }
                }
                else
                    s_shakeAmp = 0f;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " TickRoomMisc failed: " +
                    ex.Message);
            }
        }

        private static bool ApplyPhysical(
            D3Sidecar.ScriptStateActionRecord a,
            Vector3 eventPos, bool hasEventPos,
            ScriptStateCore.Pending pending = null)
        {
            // Event-object targets (matcen spawn) bind at the
            // spawn position captured at schedule time.
            Vector3 effPos = a.HasTargetPos ? a.TargetPos
                : eventPos;
            bool hasEffPos = a.HasTargetPos || hasEventPos;
            try
            {
                switch (a.Op)
                {
                    case "ghost":
                    case "hide":
                    case "cloak":
                    case "uncloak":
                    {
                        bool visible = a.Op == "uncloak" ||
                            (a.Op == "ghost" && a.Value == 0f);
                        if (a.TargetName != null &&
                            D3Reactors.SetHidden(
                                a.TargetName, !visible))
                            return true;
                        bool tagGhosted, tagCloaked;
                        ScriptStateCore.VisibilityTagState(
                            a.Op, a.Value, out tagGhosted,
                            out tagCloaked);
                        // Dec 24 2026 vehicles/templates:
                        // exact event identity first; named
                        // template is record-only and a retry
                        // never binds a spawned vehicle.
                        if (D3Vehicles.SetGhost(a.TargetName,
                                a.TargetKind == "saved_handle"
                                    ? a.TargetSlot : -1,
                                effPos, hasEffPos,
                                a.Op == "ghost" &&
                                    a.Value != 0f,
                                a.TargetKind == "event_object" &&
                                pending != null
                                    ? pending.EventVehicle
                                    : null))
                            return true;
                        if (a.TargetName != null &&
                            D3Vehicles.IsTemplate(
                                a.TargetName))
                            return true;
                        if (IsHeldTarget(a))
                        {
                            // Held icon ghost (Dec 27
                            // 2026): identity bind or
                            // recreate clone; place-branch
                            // ghost 0 shows it, clipboard_
                            // move next lands it on the
                            // pedestal. Never retry-forever.
                            GameObject heldGo =
                                BindHeldObject(a.TargetName);
                            Vector3 heldPos = heldGo != null
                                ? heldGo.transform.position
                                : effPos;
                            heldGo = EnsureHeldObject(
                                a.TargetName, heldPos,
                                visible,
                                visible && s_store
                                    .PlaceGroups.Contains(
                                        a.RootScript + "|"
                                        + (a.GuardGroup
                                           ?? "")));
                            Debug.Log(kTag + " " + a.Op +
                                " held " + a.TargetName +
                                " visible=" + visible +
                                " bound=" +
                                (heldGo != null) +
                                " (script " + a.Script +
                                ").");
                            return true;
                        }
                        if (!hasEffPos)
                            return true;
                        // Identity bind first (BoundRobot): a
                        // ghosted thief roams, so nearest-at-
                        // placed-pos misses and the intro
                        // unghost silently gave up -- Jason's
                        // invisible superthief. TargetGname
                        // is parsed from target.gname now
                        // (it was always null before).
                        Robot robot = BoundRobot(a, effPos,
                            hasEffPos);
                        if (robot != null &&
                            a.TargetType == "ENEMY")
                        {
                            SetVisible(robot.gameObject, visible,
                                tagGhosted, tagCloaked);
                            if (visible)
                                robot.RevealRobot();
                            Debug.Log(kTag + " " + a.Op + " " +
                                a.TargetName + " visible=" +
                                visible + " ghosted=" +
                                tagGhosted + " cloaked=" +
                                tagCloaked + " at " +
                                robot.transform.position + " " +
                                VisibilityCounts(
                                    robot.gameObject) +
                                " (script " + a.Script + ").");
                            if (a.Op == "uncloak" &&
                                a.TargetGname == "superthief")
                                ThiefSteal.AnnounceIntro(robot);
                            return true;
                        }
                        Item item = a.TargetType == "ITEM" ||
                                a.TargetType == null
                            ? TaggedItem(a) ??
                              Nearest<Item>(effPos,
                                kTargetRadius)
                            : null;
                        if (item != null)
                        {
                            SetVisible(item.gameObject, visible,
                                tagGhosted, tagCloaked);
                            if (visible || !tagGhosted)
                                s_ghostedItems.Remove(
                                    item.GetInstanceID());
                            else
                                s_ghostedItems.Add(
                                    item.GetInstanceID());
                            Debug.Log(kTag + " " + a.Op + " " +
                                a.TargetName + " item visible=" +
                                visible + " at " +
                                item.transform.position + " " +
                                VisibilityCounts(
                                    item.gameObject) +
                                " (script " + a.Script + ").");
                            return true;
                        }
                        // Destroyable prop fallback (Dec 15 2026
                        // universal animation): D3 clutter people
                        // (MinMan/MaxMan prisoner guys) ghost
                        // in/out by script; they are placed
                        // destroyable props, not Robots/Items.
                        // Robot/Item above win first, so L1 ghost
                        // targets are unchanged.
                        Destroyable prop = Nearest<Destroyable>(
                            effPos, kTargetRadius);
                        if (prop != null)
                        {
                            SetVisible(prop.gameObject, visible,
                                tagGhosted, tagCloaked);
                            return true;
                        }
                        return false;
                    }
                    case "clipboard_store":
                    {
                        Vector3 vehPos;
                        Quaternion vehRot; bool vehHasRot;
                        if (D3Vehicles.ClipboardStore(
                                a.TargetName, a.TargetPos,
                                out vehPos, out vehRot,
                                out vehHasRot))
                        {
                            StoreClipboard(pending, vehPos,
                                vehRot, vehHasRot);
                            Debug.Log(kTag +
                                " clipboard_store template " +
                                a.TargetName + " pos=" +
                                vehPos + ".");
                            return true;
                        }
                        if (a.HasTargetPos)
                        {
                            // Live position, not placed
                            // (Dec 22 2026): script 87
                            // stores the SuperThief at
                            // death so the Final Cartridge
                            // drops where it died; the
                            // placed pos is 100+ m away
                            // after roaming. Placed pos is
                            // the fallback when unbound.
                            Vector3 livePos = a.TargetPos;
                            string liveSrc = "placed";
                            Robot storeBot = BoundRobot(a,
                                a.TargetPos, true);
                            if (storeBot != null &&
                                a.TargetType == "ENEMY")
                            {
                                livePos = storeBot.transform
                                    .position;
                                liveSrc = "live robot";
                            }
                            else if (IsHeldTarget(a))
                            {
                                GameObject heldGo =
                                    BindHeldObject(
                                        a.TargetName);
                                if (heldGo != null)
                                {
                                    livePos = heldGo
                                        .transform.position;
                                    liveSrc = "held identity";
                                }
                            }
                            else if (a.TargetType == "ITEM")
                            {
                                Item storeItem =
                                    TaggedItem(a) ??
                                    Nearest<Item>(a.TargetPos,
                                        kTargetRadius);
                                if (storeItem != null)
                                {
                                    livePos = storeItem
                                        .transform.position;
                                    liveSrc = "live item";
                                }
                            }
                            StoreClipboard(pending, livePos,
                                Quaternion.identity, false);
                            Debug.Log(kTag +
                                " clipboard_store " +
                                a.TargetName + " pos=" +
                                s_clipboardPos + " (" +
                                liveSrc + ", script " +
                                a.Script + ").");
                        }
                        return true;
                    }
                    case "clipboard_move":
                    {
                        Vector3 clipPos;
                        Quaternion clipRot; bool clipHasRot;
                        if (!LoadClipboard(pending,
                                out clipPos, out clipRot,
                                out clipHasRot))
                        {
                            Debug.Log(kTag +
                                " clipboard_move " +
                                a.TargetName +
                                " skipped: clipboard empty " +
                                "(script " + a.Script + ").");
                            return true;
                        }
                        if (a.TargetKind == "saved_handle" &&
                            D3Vehicles.ClipboardMove(
                                a.TargetSlot, clipPos,
                                clipRot, clipHasRot))
                            return true;
                        Robot robot = a.TargetType == "ENEMY"
                            ? BoundRobot(a, effPos, hasEffPos)
                            : null;
                        if (robot != null)
                        {
                            robot.transform.position =
                                clipPos;
                            Debug.Log(kTag +
                                " clipboard_move " +
                                a.TargetName + " -> " +
                                clipPos + " (script " +
                                a.Script + ").");
                            return true;
                        }
                        if (IsHeldTarget(a))
                        {
                            // Place-group move shows the
                            // icon on the pedestal; keep/
                            // pickup move hides it held at
                            // the staging camera (Dec 27
                            // 2026). Identity bind or
                            // recreate clone -- the stock
                            // item was destroyed on grant,
                            // nearest-at-placed-pos retry
                            // x148/x106 never landed.
                            bool placed = s_store.PlaceGroups
                                .Contains(a.RootScript +
                                    "|" +
                                    (a.GuardGroup ?? ""));
                            GameObject heldGo =
                                EnsureHeldObject(
                                    a.TargetName, clipPos,
                                    placed, placed);
                            Debug.Log(kTag +
                                " clipboard_move held " +
                                a.TargetName + " -> " +
                                clipPos + " placed=" +
                                placed + " bound=" +
                                (heldGo != null) +
                                " (script " + a.Script +
                                ").");
                            return true;
                        }
                        Item item = hasEffPos &&
                                a.TargetType != "ENEMY"
                            ? TaggedItem(a) ??
                              Nearest<Item>(effPos,
                                kTargetRadius)
                            : null;
                        if (item != null)
                        {
                            item.transform.position =
                                clipPos;
                            Debug.Log(kTag +
                                " clipboard_move item " +
                                a.TargetName + " -> " +
                                clipPos + " " +
                                VisibilityCounts(
                                    item.gameObject) +
                                " (script " + a.Script + ").");
                            return true;
                        }
                        return false;
                    }
                    case "fade_move_player":
                    {
                        // aFadeAndMovePlayer(player): move
                        // the player ship to the position
                        // clipboard (BPuzzRespawn stored by
                        // the preceding clipboard_store in
                        // the same batch). Fade is cosmetic
                        // in D3; the move is the mechanism
                        // that un-seals the hoop trap.
                        Vector3 clipPos;
                        Quaternion clipRot; bool clipHasRot;
                        if (!LoadClipboard(pending,
                                out clipPos, out clipRot,
                                out clipHasRot))
                        {
                            Debug.Log(kTag +
                                " fade_move_player skipped: " +
                                "clipboard empty (script " +
                                a.Script + ").");
                            return true;
                        }
                        Player player =
                            GameManager.m_local_player;
                        if (player == null ||
                            player.c_player_ship == null)
                            return false;
                        player.c_player_ship.transform
                            .position = clipPos;
                        try
                        {
                            if (player.c_player_ship
                                    .c_rigidbody != null)
                            {
                                player.c_player_ship
                                    .c_rigidbody.velocity =
                                    Vector3.zero;
                                player.c_player_ship
                                    .c_rigidbody
                                    .angularVelocity =
                                    Vector3.zero;
                            }
                        }
                        catch (Exception) { }
                        Debug.Log(kTag +
                            " fade_move_player -> " +
                            clipPos + " (script " +
                            a.Script + ").");
                        return true;
                    }
                    case "save_handle":
                    {
                        if (a.TargetKind == "event_object")
                        {
                            if (pending != null &&
                                pending.EventVehicle != null)
                                D3Vehicles.BindSavedSlot(
                                    a.Index,
                                    pending.EventVehicle);
                            else
                                D3Vehicles.BindSavedSlot(
                                    a.Index, eventPos,
                                    hasEventPos);
                        }
                        else if (a.TargetKind ==
                                 "saved_handle")
                            D3Vehicles.CopySavedSlot(
                                a.TargetSlot, a.Index);
                        else if (a.TargetName != null)
                            D3Vehicles.BindSavedSlotTemplate(
                                a.Index, a.TargetName);
                        return true;
                    }
                    case "ai_follow_path_simple":
                    case "ai_follow_path":
                    {
                        int gid = a.Numbers != null &&
                            a.Numbers.Length > 3
                            ? (int)a.Numbers[3] : -1;
                        // Movement building (slice C):
                        // elevator/shuttle rail on the graft
                        // entity; goal-complete on arrival.
                        if (a.TargetType == "BUILDING" &&
                            D3Reactors.FollowPath(
                                a.TargetName, a.PathName, gid))
                            return true;
                        // Scripted vehicle actor (Dec 29
                        // boss-end): untyped locomotion
                        // target rides the graft-entity
                        // rail; arrival fires goal_uid.
                        if (a.TargetKind == "object" &&
                            (a.TargetType == null ||
                             a.TargetType == "CLUTTER" ||
                             a.TargetType ==
                                 "PROP_CLUTTER") &&
                            a.TargetName != null &&
                            a.HasTargetPos &&
                            D3Reactors.EnsureScriptedActor(
                                a.TargetName,
                                a.TargetGname,
                                a.TargetPos) &&
                            D3Reactors.FollowPath(
                                a.TargetName, a.PathName, gid))
                            return true;
                        if (a.TargetKind == "saved_handle")
                            return D3Vehicles.FollowPath(
                                a.TargetSlot, a.PathName, gid);
                        Robot followBot = null;
                        if (a.TargetKind == "event_object" &&
                            pending != null)
                            followBot = pending.EventRobot;
                        else if (a.TargetKind == "object" &&
                                 a.HasTargetPos)
                            // Placed robot follow-path
                            // (Dec 26 2026): gname/pos
                            // identity bind, same objective
                            // driver as spawned bots.
                            followBot = BoundRobot(a,
                                a.TargetPos, true);
                        if (followBot != null)
                        {
                            Vector3[] nodeArr =
                                D3Vehicles.PathNodes(
                                    a.PathName);
                            List<Vector3> nodes =
                                nodeArr == null ? null
                                : new List<Vector3>(
                                    nodeArr);
                            if (nodes == null ||
                                nodes.Count == 0)
                            {
                                Debug.Log(kTag + " " + a.Op +
                                    " path " + a.PathName +
                                    " not emitted; recorded.");
                                return true;
                            }
                            RobotObjective obj =
                                ObjectiveFor(followBot);
                            obj.Nodes = nodes;
                            obj.Index = 0;
                            obj.PathName = a.PathName;
                            obj.GoalUid = gid;
                            obj.MatcenName = a.MatcenName;
                            obj.ArrivedLogged = false;
                            obj.HasRoute = false;
                            obj.NextPlanAt = 0f;
                            obj.AnchorStuckCount = 0;
                            obj.StuckSince = Time.time;
                            obj.StuckPos = followBot
                                .transform.position;
                            Debug.Log(kTag + " " + a.Op +
                                " spawned bot -> path " +
                                a.PathName + " (" +
                                nodes.Count + " nodes).");
                            return true;
                        }
                        Debug.Log(kTag + " " + a.Op + " " +
                            a.TargetName + " kind " +
                            a.TargetKind +
                            " no identity; recorded only.");
                        return true;
                    }
                    case "ai_pick_up_object":
                    {
                        // Dec 30 Wave C pickup locomotion:
                        // actor flies to the object, then
                        // parents it (was instant parent
                        // at any distance). Child identity:
                        // target name, else saved-handle
                        // slot name, else pickup extra.
                        string childName = a.TargetName ??
                            a.PickupObjectName;
                        if (childName == null &&
                            a.TargetKind == "saved_handle" &&
                            s_store != null)
                            s_store.SavedHandles.TryGetValue(
                                a.TargetSlot, out childName);
                        Transform childT = NamedTransform(
                            childName,
                            a.HasPickupObjectPos
                                ? a.PickupObjectPos
                                : a.TargetPos,
                            a.HasPickupObjectPos ||
                                a.HasTargetPos);
                        Transform actorT =
                            ActorTransform(a, pending);
                        if (childT == null ||
                            actorT == null ||
                            childT == actorT)
                        {
                            Debug.Log(kTag +
                                " ai_pick_up_object " +
                                childName + " unbound" +
                                " child=" +
                                (childT != null) +
                                " actor=" +
                                (actorT != null) +
                                "; recorded loud.");
                            return true;
                        }
                        return QueueAttachJob(actorT,
                            childT,
                            "ai_pick_up_object " +
                                childName,
                            kPickupReachM, false);
                    }
                    case "attach":
                    {
                        // aAttachObject(gname, gp, parent,
                        // gp): spawn the real D3 graft
                        // child at the parent and parent
                        // it. Gname from extra or quoted
                        // args (deployed L9 seismic).
                        string gname = a.AttachGname ??
                            QuotedArg(a.Args);
                        Transform parentT = NamedTransform(
                            a.TargetName, a.TargetPos,
                            a.HasTargetPos);
                        if (gname == null ||
                            parentT == null)
                        {
                            Debug.Log(kTag + " attach " +
                                gname + " -> " +
                                a.TargetName +
                                " unbound parent=" +
                                (parentT != null) +
                                "; recorded loud.");
                            return true;
                        }
                        // No-double-bodies: save/load or
                        // script refire must not spawn a
                        // second attach child.
                        foreach (Transform ch in parentT)
                        {
                            D3EntityTag et = ch
                                .GetComponent<D3EntityTag>();
                            if (et != null &&
                                et.Role == "attach_child" &&
                                et.Gname == gname)
                            {
                                Debug.Log(kTag +
                                    " attach " + gname +
                                    " already attached to " +
                                    a.TargetName +
                                    "; no double spawn.");
                                return true;
                            }
                        }
                        string model =
                            RobotBodyGraft.ModelForGname(
                                gname) ?? gname;
                        GameObject childGo = D3Graft.Build(
                            model, "D3Attach_" + gname);
                        if (childGo == null)
                        {
                            Debug.Log(kTag + " attach " +
                                gname + " model " + model +
                                " not in graft data; " +
                                "named earmark, nothing " +
                                "spawned (no substitute).");
                            return true;
                        }
                        childGo.transform.position =
                            parentT.position;
                        childGo.transform.rotation =
                            parentT.rotation;
                        D3EntityTag atag = childGo
                            .AddComponent<D3EntityTag>();
                        atag.CustomName = gname;
                        atag.Gname = gname;
                        atag.Role = "attach_child";
                        childGo.transform.SetParent(
                            parentT, true);
                        Debug.Log(kTag + " attach " +
                            gname + " (model " + model +
                            ") spawned+parented to " +
                            a.TargetName + ".");
                        return true;
                    }
                    case "detach":
                    {
                        Transform childT = NamedTransform(
                            a.TargetName, a.TargetPos,
                            a.HasTargetPos);
                        if (childT == null)
                        {
                            Debug.Log(kTag + " detach " +
                                a.TargetName +
                                " unbound; recorded loud.");
                            return true;
                        }
                        bool was = childT.parent != null;
                        if (was)
                            childT.SetParent(null, true);
                        Debug.Log(kTag + " detach " +
                            a.TargetName + " wasParented=" +
                            was + ".");
                        return true;
                    }
                    case "ai_land_on_object":
                    {
                        Transform padT = NamedTransform(
                            a.TargetName, a.TargetPos,
                            a.HasTargetPos);
                        Transform actorT =
                            ActorTransform(a, pending);
                        if (padT == null || actorT == null)
                        {
                            Debug.Log(kTag +
                                " ai_land_on_object " +
                                a.TargetName +
                                " unbound pad=" +
                                (padT != null) +
                                " actor=" +
                                (actorT != null) +
                                "; recorded loud.");
                            return true;
                        }
                        return QueueAttachJob(actorT, padT,
                            "ai_land_on_object " +
                                a.TargetName,
                            kLandReachM, true);
                    }
                    case "ai_circle_distance":
                    {
                        Robot cBot = pending != null
                            ? pending.EventRobot
                            : BoundRobot(a, effPos,
                                hasEffPos);
                        float circ = a.Numbers != null &&
                            a.Numbers.Length > 2 &&
                            !float.IsNaN(a.Numbers[2])
                            ? a.Numbers[2] * 0.2f
                            : a.Value * 0.2f;
                        if (cBot != null && circ > 0f)
                        {
                            RobotObjective cobj =
                                ObjectiveFor(cBot);
                            cobj.TargetPos = hasEffPos
                                ? effPos
                                : cBot.transform.position;
                            cobj.HasTarget = true;
                            cobj.TargetName =
                                "circle " + circ + "m";
                            Debug.Log(kTag +
                                " ai_circle_distance " +
                                circ + "m objective set.");
                        }
                        else
                            Debug.Log(kTag +
                                " ai_circle_distance " +
                                circ + "m no robot bound;" +
                                " recorded loud.");
                        return true;
                    }
                    case "ai_clear_goal":
                    {
                        Robot gBot = pending != null
                            ? pending.EventRobot
                            : BoundRobot(a, effPos,
                                hasEffPos);
                        if (gBot != null)
                            for (int oi =
                                     s_robotObjectives.Count
                                         - 1; oi >= 0; oi--)
                                if (s_robotObjectives[oi]
                                        .Robot == gBot)
                                    RemoveObjectiveAt(oi,
                                        false);
                        for (int ji = s_attachJobs.Count
                                 - 1; ji >= 0; ji--)
                            if (gBot != null &&
                                s_attachJobs[ji].Actor ==
                                    gBot.transform)
                                s_attachJobs.RemoveAt(ji);
                        Debug.Log(kTag + " ai_clear_goal " +
                            a.TargetName + " cleared=" +
                            (gBot != null) + ".");
                        return true;
                    }
                    case "ai_set_target":
                    {
                        if (pending != null &&
                            pending.EventRobot != null &&
                            a.HasTargetPos)
                        {
                            RobotObjective obj =
                                ObjectiveFor(
                                    pending.EventRobot);
                            obj.TargetPos = a.TargetPos;
                            obj.HasTarget = true;
                            obj.TargetName = a.TargetName;
                            obj.ObjectiveDps = a.ObjectiveDps;
                            obj.MatcenName = a.MatcenName;
                            obj.ArrivedLogged = false;
                            obj.HasRoute = false;
                            obj.NextPlanAt = 0f;
                            Debug.Log(kTag +
                                " ai_set_target spawned " +
                                "bot -> " + a.TargetName +
                                " " + a.TargetPos + ".");
                            return true;
                        }
                        Debug.Log(kTag +
                            " ai_set_target " + a.TargetName +
                            " no spawned-bot identity; " +
                            "recorded only.");
                        return true;
                    }
                    case "ai_goto_object":
                    {
                        int gid = a.Numbers != null &&
                            a.Numbers.Length > 4
                            ? (int)a.Numbers[4] : -1;
                        if (a.TargetKind == "object" &&
                            a.HasTargetPos && hasEventPos)
                            return pending != null &&
                                pending.EventVehicle != null
                                ? D3Vehicles.GotoObject(
                                    pending.EventVehicle,
                                    a.TargetPos, gid)
                                : D3Vehicles.GotoObject(
                                    eventPos, a.TargetPos,
                                    gid);
                        // Wave D: matcen-spawned robot
                        // goto object (actor is
                        // event_object, destination is
                        // the placed object pos).
                        if (pending != null
                            && pending.EventRobot != null
                            && a.HasTargetPos)
                        {
                            RobotObjective oobj =
                                ObjectiveFor(
                                    pending.EventRobot);
                            oobj.TargetPos = a.TargetPos;
                            oobj.HasTarget = true;
                            oobj.TargetName = a.TargetName;
                            oobj.Nodes = null;
                            oobj.HasRoute = false;
                            oobj.NextPlanAt = 0f;
                            oobj.ArrivedLogged = false;
                            Debug.Log(kTag
                                + " ai_goto_object spawned"
                                + " bot -> " + a.TargetName
                                + " " + a.TargetPos + ".");
                            return true;
                        }
                        return true;
                    }
                    case "delete":
                    {
                        if (a.TargetName != null &&
                            D3Reactors.DeleteEntity(
                                a.TargetName))
                            return true;
                        // Event-object delete (goal-complete
                        // train/car). Saved-handle delete too.
                        D3Vehicles.Vehicle veh = null;
                        if (pending != null &&
                            pending.EventVehicle != null)
                            veh = pending.EventVehicle;
                        else if (a.TargetKind ==
                                 "saved_handle")
                            veh = D3Vehicles.BySlot(
                                a.TargetSlot);
                        else if (hasEventPos &&
                                 a.TargetName == null)
                            veh = D3Vehicles.NearestVehicle(
                                eventPos, 10f);
                        if (veh != null)
                            return D3Vehicles.DeleteVehicle(veh);
                        Debug.Log(kTag + " delete " +
                            a.TargetName +
                            " no vehicle bound (recorded).");
                        return true;
                    }
                    case "gravity_enable":
                        return D3Reactors.SetGravity(
                            a.TargetName, a.Value != 0f);
                    case "set_movement_type":
                        return D3Reactors.SetMovementType(
                            a.TargetName, a.Value);
                    case "priest_init":
                    case "priest_enter":
                    case "priest_exit":
                    case "priest_room_change":
                        return PriestPuzzle.Apply(
                            a.Op, s_store);
                    case "room_lighting_flicker":
                    case "room_lighting_strobe":
                    {
                        // (state, room): flicker/strobe =
                        // room light pulse at Dallas-ish
                        // rates (flicker 0.12s, strobe
                        // 0.5s; named approximation, D3
                        // rates are engine-internal).
                        // State off stops the pulse.
                        if (a.Value == 0f)
                        {
                            s_pulses.RemoveAll(x =>
                                x.Min == a.RoomBoundsMin &&
                                x.Max == a.RoomBoundsMax);
                            return true;
                        }
                        var pulseAction = a;
                        float savedPeriod = a.PulseTimeS;
                        a.PulseTimeS =
                            a.Op == "room_lighting_flicker"
                                ? 0.12f : 0.5f;
                        bool okPulse = StartRoomPulse(a);
                        a.PulseTimeS = savedPeriod;
                        return okPulse;
                    }
                    case "matcen_set_values":
                    {
                        bool any = MatcenProduction
                            .SetMatcenValues(a.MatcenName,
                                a.MatcenMaxProduced,
                                a.MatcenMaxAlive);
                        Debug.Log(kTag +
                            " matcen_set_values " +
                            a.MatcenName + " max=" +
                            a.MatcenMaxProduced + " alive=" +
                            a.MatcenMaxAlive + " mult=" +
                            a.MatcenMultiplier +
                            " producer=" + any + ".");
                        return true;
                    }
                    case "monitor_texture":
                    {
                        // Dec 30 Wave B: aSetTextureFor-
                        // Monitors helper expanded by the
                        // converter to resolved monitor
                        // faces; apply each via the same
                        // overlay consumer as face_texture.
                        // No faces (old sidecar) = fail loud
                        // in log, recorded only.
                        if (a.MonitorFaces == null ||
                            a.MonitorFaces.Length == 0 ||
                            string.IsNullOrEmpty(
                                a.TextureName))
                        {
                            Debug.Log(kTag +
                                " monitor_texture no faces/" +
                                "texture (old sidecar?); " +
                                "recorded only.");
                            return true;
                        }
                        int applied = 0;
                        foreach (string mf in a.MonitorFaces)
                        {
                            string[] parts = mf.Split('|');
                            int rn, fc;
                            if (parts.Length == 2 &&
                                int.TryParse(parts[0],
                                    out rn) &&
                                int.TryParse(parts[1],
                                    out fc) &&
                                ScriptedFaceSwaps.ApplyDallas(
                                    rn, fc, a.TextureName))
                                applied++;
                        }
                        Debug.Log(kTag + " monitor_texture " +
                            a.TextureName + " applied " +
                            applied + "/" +
                            a.MonitorFaces.Length +
                            " monitor faces.");
                        return applied > 0;
                    }
                    case "matcen_group_enable":
                    {
                        // Dec 30 Wave B: group helper names
                        // resolved by converter; enable bit
                        // per matcen, both consumers. Powerup
                        // producers (MatcenProduction) have no
                        // enable gate yet -- store records it,
                        // named follow-up in report.
                        if (a.MatcenNames == null ||
                            a.MatcenNames.Length == 0)
                        {
                            Debug.Log(kTag +
                                " matcen_group_enable no " +
                                "names (old sidecar?); " +
                                "recorded only.");
                            return true;
                        }
                        foreach (string mn in a.MatcenNames)
                        {
                            D3Vehicles.SetMatcenEnabled(mn,
                                a.Value != 0f);
                            MatcenD3Consumer.SetScriptState(
                                mn, Vector3.zero, false,
                                a.Value != 0f);
                        }
                        Debug.Log(kTag +
                            " matcen_group_enable " + a.Fn +
                            "=" + (a.Value != 0f) + " x" +
                            a.MatcenNames.Length + ".");
                        return true;
                    }
                    case "matcen_enable":
                    case "matcen_state":
                    {
                        // Vehicle spawner (L4) AND robot
                        // matcen (L5/L6) consumers both run.
                        // Dec 24 flight fix: matcen_state =
                        // ACTIVE bit, matcen_enable =
                        // DISABLED bit (separate D3 bits);
                        // robot consumer maps both to
                        // activated and returns false for an
                        // emitted-but-unbound matcen so the
                        // retry queue reapplies after bind.
                        if (a.MatcenName != null)
                        {
                            if (a.Op == "matcen_state")
                                D3Vehicles.SetMatcenActive(
                                    a.MatcenName,
                                    a.Value != 0f);
                            else
                                D3Vehicles.SetMatcenEnabled(
                                    a.MatcenName,
                                    a.Value != 0f);
                        }
                        return MatcenD3Consumer.SetScriptState(
                            a.MatcenName, a.MatcenPos,
                            a.HasMatcenPos, a.Value != 0f);
                    }
                    case "door_set_pos":
                    {
                        if (!a.HasTargetPos) return true;
                        CircularDoorController circ =
                            Nearest<CircularDoorController>(
                                a.TargetPos, kTargetRadius);
                        if (circ != null)
                        {
                            circ.SetPositionF(a.Value);
                            return true;
                        }
                        DoorBase door = Nearest<DoorBase>(
                            a.TargetPos, kTargetRadius);
                        if (door == null)
                        {
                            Debug.Log(kTag + " door_set_pos " +
                                a.TargetName + " at " +
                                a.TargetPos +
                                ": NO scene door bound.");
                            return false;
                        }
                        return true;
                    }
                    case "set_shields":
                    case "invulnerable":
                    case "vulnerable":
                    case "apply_damage":
                    {
                        // Building entity first (Dec 24 2026
                        // reactor slice): store shields are
                        // authoritative, Destroyable mirrors.
                        D3Reactors.Entity bent =
                            D3Reactors.ByName(a.TargetName);
                        float effVal = s_store != null
                            ? ScriptStateCore.EffectiveValue(
                                s_store, a, a.TargetName)
                            : a.Value;
                        if (bent != null && s_store != null)
                        {
                            if (a.Op == "set_shields")
                                s_store.Shields[bent.Name] =
                                    effVal;
                            else if (a.Op == "apply_damage" &&
                                !ScriptStateCore.DamageBlocked(
                                    s_store, bent.Name, Now()))
                            {
                                float cur;
                                if (!s_store.Shields
                                        .TryGetValue(bent.Name,
                                            out cur))
                                    cur = bent.InitialShields;
                                s_store.Shields[bent.Name] =
                                    Math.Max(0f, cur - effVal);
                            }
                            // invulnerable/vulnerable: store
                            // InvulnerableUntil already set by
                            // core Apply; mirror now.
                            D3Reactors.SyncFromStore(s_store,
                                Now());
                            Debug.Log(kTag + " " + a.Op +
                                " building " + bent.Name +
                                " shields=" +
                                s_store.Shields[bent.Name] +
                                ".");
                            return true;
                        }
                        if (!hasEffPos)
                            return true;
                        Robot robot = pending != null &&
                                pending.EventRobot != null
                            ? pending.EventRobot
                            : Nearest<Robot>(effPos,
                                kTargetRadius);
                        if (robot != null &&
                            (a.TargetType == "ENEMY" ||
                             a.TargetKind == "event_object" ||
                             a.TargetType == null))
                        {
                            int rid = robot.GetInstanceID();
                            if (a.Op == "set_shields")
                                robot.m_hp = Math.Min(effVal,
                                    100000f);
                            else if (a.Op == "invulnerable")
                            {
                                if (!s_origHp.ContainsKey(rid))
                                    s_origHp[rid] = robot.m_hp;
                                robot.m_hp = Math.Max(
                                    robot.m_hp, 100000f);
                            }
                            else if (a.Op == "vulnerable")
                            {
                                float orig;
                                if (s_origHp.TryGetValue(rid,
                                        out orig))
                                {
                                    robot.m_hp = Math.Min(
                                        robot.m_hp, orig);
                                    s_origHp.Remove(rid);
                                }
                            }
                            else if (a.Op == "apply_damage")
                                robot.m_hp = Math.Max(0f,
                                    robot.m_hp - effVal);
                            return true;
                        }
                        // Destroyable prop consumer (Dec 26
                        // 2026): PROP_CLUTTER/CLUTTER/SWITCH/
                        // DOOR pipes and clutter read
                        // invulnerable/vulnerable/set_shields
                        // on the placed prop, not a robot.
                        Destroyable prop =
                            Nearest<Destroyable>(effPos,
                                kTargetRadius);
                        if (prop == null)
                            return a.Op == "apply_damage";
                        int pid = prop.GetInstanceID();
                        if (a.Op == "set_shields")
                            prop.m_hp = Math.Min(a.Value,
                                100000f);
                        else if (a.Op == "invulnerable")
                        {
                            if (!s_origHp.ContainsKey(pid))
                                s_origHp[pid] = prop.m_hp;
                            prop.m_hp = Math.Max(prop.m_hp,
                                100000f);
                        }
                        else if (a.Op == "vulnerable")
                        {
                            float orig;
                            if (s_origHp.TryGetValue(pid,
                                    out orig))
                            {
                                prop.m_hp = Math.Min(
                                    prop.m_hp, orig);
                                s_origHp.Remove(pid);
                            }
                        }
                        else if (a.Op == "apply_damage")
                            prop.m_hp = Math.Max(0f,
                                prop.m_hp - effVal);
                        Debug.Log(kTag + " " + a.Op + " prop " +
                            a.TargetName + " hp=" + prop.m_hp +
                            " (script " + a.Script + ").");
                        return true;
                    }
                    case "timer_show":
                    case "reactor_display_init":
                    case "reactor_display_update":
                        // HUD driver in D3Reactors reads the
                        // store; physical = widget exists.
                        return true;
                    case "game_message":
                    {
                        string hm = a.MessageText;
                        if (!string.IsNullOrEmpty(hm))
                        {
                            try
                            {
                                GameplayManager.AddHUDMessage(
                                    hm, -1, true);
                            }
                            catch (Exception) { }
                        }
                        Debug.Log(kTag + " game_message \"" +
                            (a.GameMessageText ?? "") +
                            "\" hud \"" + (hm ?? "") + "\".");
                        return true;
                    }
                    case "door_lock":
                    {
                        Debug.Log(kTag + " door_lock physical " +
                            a.TargetName + " at " +
                            a.TargetPos + " locked=" +
                            (a.Value != 0f) + " (script " +
                            a.Script + ").");
                        if (!a.HasTargetPos)
                            return true;
                        // Circular slab/iris has no DoorBase:
                        // drive its controller directly (Dec 17
                        // 2026 tower: Upper switch script 39
                        // unlocks DockingDoor; Nearest<DoorBase>
                        // found nothing and the unlock vanished).
                        CircularDoorController circLock =
                            Nearest<CircularDoorController>(
                                a.TargetPos, kTargetRadius);
                        if (circLock != null)
                        {
                            circLock.SetLocked(a.Value != 0f);
                            if (a.Value != 0f)
                                circLock.ForceClose();
                            return true;
                        }
                        DoorBase door = Nearest<DoorBase>(
                            a.TargetPos, kTargetRadius);
                        if (door == null)
                        {
                            // Missing converted door (Dec 23
                            // 2026 L4 PlazaEntrance: doors
                            // 6->1 in conversion): degrade
                            // LOUD, never fail the script --
                            // store DoorLocked already
                            // recorded, upload continues.
                            // Retry window still applies in
                            // case the door binds late.
                            Debug.Log(kTag + " door_lock " +
                                a.TargetName + " at " +
                                a.TargetPos + ": NO scene " +
                                "door bound (missing in " +
                                "conversion?); state " +
                                "recorded, script continues " +
                                "(script " + a.Script + ").");
                            return false;
                        }
                        // LockType values LOCKED/NONE are the
                        // stock ScriptDoorLock semantics
                        // (CircularDoor bridge notes); set via
                        // reflection so an enum rename fails
                        // open instead of breaking the build.
                        PropertyInfo prop = door.GetType()
                            .GetProperty("LockType");
                        FieldInfo field = prop == null
                            ? door.GetType().GetField("LockType")
                            : null;
                        Type lockType = prop != null
                            ? prop.PropertyType
                            : field != null ? field.FieldType : null;
                        if (lockType == null || !lockType.IsEnum)
                            return true;
                        object value = Enum.Parse(lockType,
                            a.Value != 0f ? "LOCKED" : "NONE");
                        if (prop != null)
                            prop.SetValue(door, value, null);
                        else
                            field.SetValue(door, value);
                        DoorRevision++;
                        return true;
                    }
                    case "door_activate":
                    {
                        Debug.Log(kTag + " door_activate " +
                            "physical " + a.TargetName +
                            " at " + a.TargetPos +
                            " (script " + a.Script + ").");
                        if (!a.HasTargetPos)
                            return true;
                        CircularDoorController circAct =
                            Nearest<CircularDoorController>(
                                a.TargetPos, kTargetRadius);
                        if (circAct != null)
                        {
                            circAct.Activate();
                            DoorRevision++;
                            return true;
                        }
                        DoorBase door = Nearest<DoorBase>(
                            a.TargetPos, kTargetRadius);
                        if (door == null)
                            return false;
                        foreach (string name in new[]
                                 { "OpenDoor", "ActivateDoor",
                                   "ForceOpen" })
                        {
                            MethodInfo m = door.GetType().GetMethod(
                                name, Type.EmptyTypes);
                            if (m != null)
                            {
                                m.Invoke(door, null);
                                return true;
                            }
                        }
                        Debug.Log(kTag + " door_activate " +
                            a.TargetName + ": no stock open " +
                            "method found; .sp wiring stands.");
                        return true;
                    }
                    case "goal_complete":
                        if (a.Value != 0f)
                            LevelGoals.CompleteScriptState(
                                a.GoalName);
                        else
                            Debug.Log(kTag + " goal_complete " +
                                a.GoalName + " value 0 " +
                                "(un-complete unbuilt, recorded)");
                        return true;
                    case "goal_item_complete":
                        Debug.Log(kTag + " goal_item_complete " +
                            a.GoalName + " item " + a.Index +
                            " done=" + (a.Value != 0f));
                        return true;
                    case "goal_enable":
                        LevelGoals.SetEnabledExternal(a.GoalName,
                            a.Value != 0f);
                        return true;
                    case "goal_fail":
                        if (a.Value != 0f)
                            LevelGoals.FailScriptState(
                                a.GoalName);
                        else
                            Debug.Log(kTag + " goal_fail " +
                                a.GoalName + " value 0 " +
                                "(un-fail unbuilt, recorded)");
                        return true;
                    case "fail_level":
                    {
                        // aFailLevel (Dec 24 2026 L5;
                        // fail-state fix Dec 26 2026):
                        // mission failed. D3 truth
                        // (level5.cpp script 074
                        // "RestartLevel"): OOPS message,
                        // aGoalFailed, 3 s timer, then
                        // aFailLevel -- no ship explode,
                        // no success exit. The Dec 24
                        // consumer called the stock
                        // ExitSequenceStart, which
                        // presents level complete and
                        // advances the campaign: a fail
                        // read as a win. Now: claim the
                        // fail latch (blocks end_level,
                        // AdvanceLevel and objective
                        // presentation), show MISSION
                        // FAILED, restart the SAME level
                        // after the presentation window.
                        if (!LevelSessionCore.TryBeginFail())
                        {
                            Debug.Log(kTag + " fail_level " +
                                "already ended this level; " +
                                "not re-entered.");
                            return true;
                        }
                        LevelGoals.MarkLevelFailed();
                        try
                        {
                            GameplayManager.AddHUDMessage(
                                "MISSION FAILED", -1, true);
                        }
                        catch (Exception) { }
                        s_failReloadAt = Now() +
                            kFailPresentSeconds;
                        Debug.Log(kTag + " fail_level -- " +
                            "MISSION FAILED; same-level " +
                            "restart in " +
                            kFailPresentSeconds + " s " +
                            "(no exit sequence, no " +
                            "campaign advance).");
                        return true;
                    }
                    case "spew_on":
                    case "spew_off":
                        return SpewerState.SetScriptState(
                            a.TargetName, effPos, hasEffPos,
                            a.Op == "spew_on", a.SpewHandle);
                    case "end_level":
                    {
                        // Stock exit sequence once; the D3
                        // cinematic ship path/delay is the
                        // named gap. First end wins (L1 stock
                        // grate exit coexists) -- enforced
                        // here, not just recorded in the
                        // store (Dec 23 2026: an end-level
                        // subroutine inlined into two
                        // destroy roots applied twice; the
                        // store said "(already fired)" and
                        // this layer re-entered the stock
                        // exit anyway, skipping a level).
                        if (!LevelSessionCore.TryBeginExit())
                        {
                            Debug.Log(kTag + " end_level " +
                                (a.MessageName ?? "") +
                                " already fired this level;" +
                                " stock exit sequence NOT" +
                                " re-entered" +
                                " (double-advance guard).");
                            return true;
                        }
                        Debug.Log(kTag + " end_level " +
                            (a.MessageName ?? "") +
                            " -- stock exit sequence.");
                        try
                        {
                            GameplayManager.ExitSequenceStart();
                        }
                        catch (Exception ex)
                        {
                            Debug.Log(kTag + " exit sequence " +
                                "failed (fail open): " +
                                ex.Message);
                        }
                        return true;
                    }
                    case "portal_break_glass":
                        // GlassGuard owns panes; false = no pane
                        // bound yet (retry queue), already-broken
                        // counts as done inside.
                        return GlassGuard.BreakPaneByRoomPortal(
                            a.RoomNum, a.Portal);
                    case "portal_blockage_set":
                        return ForcefieldGates.SetPortalBlockage(
                            a.RoomName, a.Portal, a.Value != 0f);
                    case "portal_render_toggle":
                        return ForcefieldGates
                            .TogglePortalRender(a.RoomName,
                                a.Portal);
                    case "room_fuelcen":
                        // Energy-center enable state per
                        // room (store); GuideBot Find
                        // Energy / refill gating consult
                        // is the named follow-up.
                        Debug.Log(kTag + " room_fuelcen " +
                            (a.RoomName ?? "?") + " -> " +
                            (a.Value != 0f ? "ON" : "OFF") +
                            " (script " + a.Script + ").");
                        return true;
                    case "obj_on_fire":
                    {
                        // aSetObjectOnFire(obj, 20, 4) L12
                        // x72: interpretation duration=20s
                        // size=4 (named earmark, flight
                        // verdict owed). Orange flame
                        // emitter at the object, reusing
                        // the spark emitter lifecycle.
                        Vector3 fpos;
                        if (!EndpointPos(a, false, eventPos,
                                hasEventPos, out fpos))
                            return false;
                        string fkey = "fire|" +
                            (a.TargetName ?? "?") + "|" +
                            ScriptStateCore.PosKey(fpos);
                        SparkEmitter fem;
                        if (!s_sparks.TryGetValue(fkey,
                                out fem) || fem.Go == null)
                        {
                            var fgo = new GameObject(
                                "D3ObjectFire");
                            fgo.transform.position = fpos;
                            ParticleSystem fps = fgo
                                .AddComponent<
                                    ParticleSystem>();
                            var fmain = fps.main;
                            fmain.startLifetime = 0.8f;
                            fmain.startSpeed = 1.2f;
                            fmain.startSize = 0.5f;
                            fmain.startColor = new Color(
                                1f, 0.45f, 0.1f, 0.9f);
                            fmain.gravityModifier = -0.2f;
                            fmain.maxParticles = 512;
                            fmain.simulationSpace =
                                ParticleSystemSimulationSpace
                                    .World;
                            var fshape = fps.shape;
                            fshape.shapeType =
                                ParticleSystemShapeType
                                    .Sphere;
                            fshape.radius = 0.6f;
                            ParticleSystemRenderer frend =
                                fps.GetComponent<
                                    ParticleSystemRenderer>();
                            Shader fsh = PocPreload
                                .ShaderFor(
                                    "Particles/Additive");
                            if (fsh != null)
                                frend.material =
                                    new Material(fsh);
                            fem = new SparkEmitter
                            {
                                Go = fgo, Ps = fps,
                            };
                            s_sparks[fkey] = fem;
                        }
                        fem.Go.transform.position = fpos;
                        var femission = fem.Ps.emission;
                        femission.rateOverTime = 60f;
                        fem.Until = Time.time +
                            Math.Max(0f, a.Value);
                        if (!fem.Ps.isPlaying)
                            fem.Ps.Play();
                        Debug.Log(kTag + " obj_on_fire " +
                            a.TargetName + " at " + fpos +
                            " dur=" + a.Value + "s (script " +
                            a.Script + ").");
                        return true;
                    }
                    case "room_damage":
                        // Store zone registered in core Apply;
                        // TickRoomDamage applies rate*dt.
                        Debug.Log(kTag + " room_damage " +
                            (a.RoomName ?? "?") + " rate=" +
                            a.DamageRate + "/s bounds=" +
                            a.HasRoomBounds);
                        return a.HasRoomBounds ||
                            a.DamageRate <= 0f;
                    case "obj_fire_weapon":
                    {
                        // aObjFireWeapon(weapon, gun, obj):
                        // L6 TubbsHitBlast boss rocks. Fire
                        // the named weapon's blast from the
                        // target object toward the player;
                        // unknown weapon names fail loud in
                        // log, never silent.
                        Vector3 from = hasEffPos ? effPos
                            : a.HasTargetPos ? a.TargetPos
                            : Vector3.zero;
                        PlayerShip ship2 =
                            GameManager.m_player_ship;
                        Vector3 dir = ship2 != null
                            ? ship2.transform.position - from
                            : Vector3.forward;
                        if (dir.sqrMagnitude < 0.0001f)
                            dir = Vector3.forward;
                        dir.Normalize();
                        try
                        {
                            ProjectileManager.FireProjectile(
                                ProjPrefab.proj_flak_cannon,
                                from,
                                Quaternion.LookRotation(dir),
                                null, 0f, ProjTeam.ENEMY,
                                WeaponUnlock.LEVEL_0, true,
                                -1, -1);
                        }
                        catch (Exception ex)
                        {
                            Debug.Log(kTag +
                                " obj_fire_weapon failed: " +
                                ex.Message);
                            return false;
                        }
                        Debug.Log(kTag + " obj_fire_weapon " +
                            (a.FireWeaponName ?? "?") +
                            " from " + a.TargetName + " at " +
                            from + " gun " + (int)a.Value +
                            " (flak carrier, enemy team).");
                        return true;
                    }
                    case "ai_goto_room":
                    {
                        // Dec 28 unit4 escort/arena locomotion:
                        // bound placed robot -> objective at
                        // room AABB centre (same driver as
                        // follow-path). Room bounds ride
                        // extra from the converter.
                        if (!a.HasRoomBounds)
                        {
                            Debug.Log(kTag +
                                " ai_goto_room " +
                                a.TargetName +
                                " no bounds; recorded.");
                            return true;
                        }
                        // Dec 30 Wave D matcen-spawn
                        // binding: event_object target is
                        // the spawned robot (L10 x6 +
                        // kin); placed target binds by
                        // pos as before.
                        Robot gotoBot = pending != null
                            && pending.EventRobot != null
                            ? pending.EventRobot
                            : a.HasTargetPos
                                ? BoundRobot(a,
                                    a.TargetPos, true)
                                : hasEventPos
                                    ? Nearest<Robot>(
                                        eventPos, 10f)
                                    : null;
                        if (gotoBot == null)
                        {
                            Debug.Log(kTag +
                                " ai_goto_room " +
                                a.TargetName +
                                " no robot bound; recorded.");
                            return true;
                        }
                        RobotObjective gobj =
                            ObjectiveFor(gotoBot);
                        gobj.TargetPos = (a.RoomBoundsMin +
                            a.RoomBoundsMax) * 0.5f;
                        gobj.HasTarget = true;
                        gobj.TargetName = a.RoomName;
                        gobj.Nodes = null;
                        gobj.HasRoute = false;
                        gobj.NextPlanAt = 0f;
                        gobj.ArrivedLogged = false;
                        Debug.Log(kTag + " ai_goto_room " +
                            a.TargetName + " -> room " +
                            (a.RoomName ?? "?") + " centre " +
                            gobj.TargetPos + ".");
                        return true;
                    }
                    case "portal_render_set":
                        // aPortalRenderSet consumer (Dec 17 2026
                        // tower hangar): timer-kind fields have no
                        // stock wiring; ForcefieldGates drops /
                        // raises the matched gate. Switch/pass/
                        // trigger fields are stock/gate wired and
                        // report done inside.
                        return ForcefieldGates.SetPortalRender(
                            a.RoomName, a.Portal, a.Value != 0f);
                    case "attach_existing":
                    {
                        // Dec 28 bundle6 parenting consumer:
                        // aAttachExistingObject(child, gp,
                        // parent, gp) L8 FlamePurge/Cooling.
                        // World-preserving SetParent: child
                        // follows parent motion exactly as
                        // D3 attach; gunpoint offsets are
                        // identity here because placed
                        // positions already encode them.
                        Transform parentT = AttachTransform(
                            a.TargetName, a.TargetPos,
                            a.HasTargetPos);
                        Transform childT = AttachTransform(
                            a.AttachChildName,
                            a.AttachChildPos,
                            a.HasAttachChildPos);
                        if (parentT == null || childT == null ||
                            parentT == childT)
                        {
                            Debug.Log(kTag +
                                " attach_existing " +
                                a.AttachChildName + " -> " +
                                a.TargetName +
                                " unbound parent=" +
                                (parentT != null) +
                                " child=" +
                                (childT != null) +
                                "; recorded.");
                            return true;
                        }
                        childT.SetParent(parentT, true);
                        Debug.Log(kTag + " attach_existing " +
                            a.AttachChildName + " (" +
                            a.AttachChildGname + ") parented" +
                            " to " + a.TargetName + ".");
                        return true;
                    }
                    case "ai_team":
                    case "ai_flags":
                    {
                        // Dec 28 bundle5 D3AiFlags consumer.
                        // Identity: event robot, entity tag,
                        // nearest at placed pos -- never
                        // first-of-gname (Hood x10 class).
                        Robot aiBot = null;
                        if (a.TargetKind == "event_object" &&
                            pending != null)
                            aiBot = pending.EventRobot;
                        if (aiBot == null &&
                            a.TargetName != null)
                            foreach (Robot tagged in Resources
                                     .FindObjectsOfTypeAll<Robot>())
                            {
                                if (tagged == null ||
                                    tagged.gameObject == null ||
                                    tagged.gameObject.scene
                                        .name == null)
                                    continue;
                                D3EntityTag tag = tagged
                                    .gameObject
                                    .GetComponent<D3EntityTag>();
                                if (tag != null &&
                                    tag.CustomName ==
                                        a.TargetName)
                                {
                                    aiBot = tagged;
                                    break;
                                }
                            }
                        if (aiBot == null &&
                            a.TargetType == "ENEMY" &&
                            a.HasTargetPos)
                            aiBot = Nearest<Robot>(
                                a.TargetPos, kTargetRadius);
                        if (a.Op == "ai_team")
                        {
                            int team = (int)a.Value;
                            if (aiBot != null)
                                D3AiFlags.SetTeam(aiBot,
                                    a.TargetName, team);
                            else
                                D3AiFlags.SetNamed(
                                    a.TargetName, team, true,
                                    false, 0);
                        }
                        else
                        {
                            bool on = a.Numbers != null &&
                                a.Numbers.Length > 0 &&
                                a.Numbers[0] != 0f;
                            int mask = a.Numbers != null &&
                                a.Numbers.Length > 1
                                ? (int)a.Numbers[1] : 0;
                            if (aiBot != null)
                                D3AiFlags.SetFlags(aiBot,
                                    a.TargetName, on, mask);
                            else
                                D3AiFlags.SetNamed(
                                    a.TargetName, 0, false,
                                    on, mask);
                        }
                        return true;
                    }
                    case "ai_power":
                    case "ai_max_speed":
                    case "ai_fov":
                    {
                        if (a.Op == "ai_max_speed" &&
                            a.TargetName != null &&
                            D3Reactors.SetPathSpeed(
                                a.TargetName,
                                a.Value * 0.2f))
                            return true;
                        if (!hasEffPos)
                            return true;
                        Robot robot = Nearest<Robot>(effPos,
                            kTargetRadius);
                        if (robot == null)
                            return false;
                        if (a.Op == "ai_power")
                        {
                            // AI_PowerSwitch approximation: a
                            // powered-off bot does not awaken;
                            // power-on restores a normal wake
                            // distance. Named approximation.
                            robot.AI_awaken_dist =
                                a.Value != 0f ? 60f : 0f;
                        }
                        else if (a.Op == "ai_max_speed")
                        {
                            // D3 units -> Overload metres.
                            float speed = a.Value * 0.2f;
                            robot.AI_max_combat_speed = speed;
                            robot.AI_approach_max_speed = speed;
                            robot.AI_path_move_speed = speed;
                        }
                        else
                        {
                            robot.AI_fov = a.Value;
                        }
                        return true;
                    }
                    case "inv_add":
                    case "inv_add_named":
                    case "inv_remove":
                    case "give_key":
                    case "give_invisible_key":
                    {
                        string label = a.TargetName ??
                            ("key " + (int)a.Value);
                        try
                        {
                            GameplayManager.AddHUDMessage(
                                (a.Op == "inv_remove"
                                    ? "REMOVED: " : "ACQUIRED: ") +
                                label.ToUpperInvariant(), -1, true);
                        }
                        catch (Exception) { }
                        if (a.Op != "inv_remove" &&
                            IsHeldTarget(a))
                        {
                            // Held-placement grant (Dec 27
                            // 2026 census): preserve the
                            // GO hidden, NO stock unlock
                            // increment, NO destroy -- the
                            // icon must survive to its
                            // pedestal. Legacy destroyed
                            // item: recreate clone hidden.
                            Vector3 stage = a.HasTargetPos
                                ? a.TargetPos : Vector3.zero;
                            float[] opos;
                            if (s_store.ObjectPos
                                    .TryGetValue(
                                        a.TargetName,
                                        out opos) &&
                                opos.Length == 3)
                                stage = new Vector3(
                                    opos[0], opos[1],
                                    opos[2]);
                            GameObject heldGo =
                                BindHeldObject(
                                    a.TargetName);
                            if (heldGo != null)
                                stage = heldGo.transform
                                    .position;
                            heldGo = EnsureHeldObject(
                                a.TargetName, stage, false);
                            Debug.Log(kTag +
                                " inv_add held " +
                                a.TargetName +
                                " hidden bound=" +
                                (heldGo != null) +
                                " no stock unlock " +
                                "(script " + a.Script +
                                ").");
                        }
                        else if (a.Op != "inv_remove" && a.HasTargetPos)
                        {
                            // Security-key grant (Dec 24
                            // 2026 L1 key): grant + remove,
                            // never ghost-hide. The Dallas
                            // collide root fires by 3.5 m
                            // proximity, before stock touch
                            // (~1 m); hiding the key here
                            // left goal complete, HUD
                            // not-yet, door locked, item
                            // invisible and ungrabbable.
                            Item keyItem = a.Op ==
                                    "give_invisible_key"
                                ? null
                                : NearestSecurityKey(
                                    a.TargetPos,
                                    kTargetRadius);
                            if (keyItem != null &&
                                ScriptStateCore
                                    .KeyGrantRemovesItem(a.Op,
                                        true))
                            {
                                if (!GrantSecurityKeyItem(a,
                                        keyItem, false,
                                        "dallas grant"))
                                    return false;
                            }
                            else if (a.Op !=
                                    "give_invisible_key" &&
                                IsSecurityKeyGrantTarget(a))
                            {
                                // Key already collected
                                // (stock touch won, or a
                                // repeat inv_add): nothing
                                // physical, and never hide
                                // a neighbouring item.
                                Debug.Log(kTag + " key grant " +
                                    a.TargetName + " (" + a.Op +
                                    ") item already collected;" +
                                    " stock grant stands" +
                                    " (script " + a.Script +
                                    ").");
                            }
                            else
                            {
                                Item item = Nearest<Item>(
                                    a.TargetPos, kTargetRadius);
                                if (item != null)
                                {
                                    SetVisible(item.gameObject,
                                        false);
                                    s_ghostedItems.Add(
                                        item.GetInstanceID());
                                }
                            }
                        }
                        return true;
                    }
                    case "play_anim":
                    {
                        // aObjPlayAnim physical consumer (Dec 21
                        // 2026 burn-down slice 1): was store-only
                        // (frame state for guards, lever never
                        // moved). general = moving_sm hierarchy
                        // via KeyframePlayer.PlayAt; moving_child
                        // = switch prefab single "moving" lever
                        // driven by the model's D3 track,
                        // superseding the press/twist approximation
                        // animators on that carrier. No carrier
                        // claimed in the sidecar = never reaches
                        // here (physical_active false, gap named).
                        if (!a.HasTargetPos ||
                            a.TargetGname == null)
                            return true;
                        D3Sidecar.SidecarData data =
                            D3Sidecar.Get();
                        bool loop = ((int)a.AnimFlags & 1) != 0;
                        bool played;
                        if (a.AnimCarrier == "switch_graft" ||
                            a.AnimCarrier == "no_carrier")
                            // Dec 22 2026 switch graft: the
                            // exact D3 model grafted onto the
                            // stock carrier is the carrier.
                            played = SwitchGraft.PlayAnim(
                                a.TargetName, a.TargetPos,
                                a.TargetGname, a.AnimStart,
                                a.AnimEnd, a.AnimTimeS, loop);
                        else if (a.AnimCarrier ==
                                 "prop_transform")
                            played = KeyframePlayer
                                .PlayPropTransform(data,
                                    a.TargetGname, a.TargetPos,
                                    a.AnimStart, a.AnimEnd,
                                    a.AnimTimeS, loop);
                        else if (a.AnimCarrier == "moving_child")
                            played = KeyframePlayer
                                .PlayMovingChild(data,
                                    a.TargetGname, a.TargetPos,
                                    a.AnimMovingSm, a.AnimStart,
                                    a.AnimEnd, a.AnimTimeS, loop);
                        else
                            played = KeyframePlayer.PlayAt(data,
                                a.TargetGname, a.TargetPos,
                                a.AnimStart, a.AnimEnd,
                                a.AnimTimeS, loop);
                        if (a.AnimCarrier == "building_graft")
                            D3Reactors.SetAnimState(
                                a.TargetName,
                                played && loop);
                        Debug.Log(kTag + " play_anim physical " +
                            a.TargetName + " (" + a.TargetGname +
                            ") frames " + a.AnimStart + "->" +
                            a.AnimEnd + " over " + a.AnimTimeS +
                            "s carrier " + a.AnimCarrier +
                            (played ? " PLAYING"
                                    : " NO CARRIER BOUND (stock " +
                                      "stands, frame state kept)"));
                        return true;
                    }
                    case "hud_message":
                    case "hud_message_i":
                    case "hud_message_obj":
                    case "hud_message_obj_f":
                    case "hud_message_f":
                    case "hud_message_colored":
                    case "hud_message_colored_obj":
                    {
                        string msg = ScriptStateCore
                            .FormatHudMessage(
                                s_store ??
                                new ScriptStateCore.Store(), a);
                        try
                        {
                            GameplayManager.AddHUDMessage(
                                msg, -1, true);
                        }
                        catch (Exception) { }
                        Debug.Log(kTag + " hud script " +
                            a.Script + " \"" + msg + "\".");
                        return true;
                    }
                    case "cinematic":
                        // No movie plays in Overload (named
                        // gap); ApplyDue already scheduled
                        // the movie_end chain on the Dallas
                        // duration.
                        return true;
                    case "play_object_sound":
                    case "play_2d_sound":
                    case "play_2d_obj_sound":
                    case "play_streaming_sound":
                    case "play_streaming_obj_sound":
                        ScriptSounds.Play(a, effPos, hasEffPos);
                        return true;
                    case "music_region":
                    case "music_region_all":
                        return D3Music.SetRegion(a.Index);
                    case "stop_object_sound":
                        ScriptSounds.StopForTarget(a);
                        return true;
                    case "volume_object_sound":
                        ScriptSounds.VolumeForTarget(a);
                        return true;
                    case "spark":
                    {
                        // aObjSpark(obj, rate/s, seconds):
                        // D3 electrical bolts on the model
                        // verts (CreateElectricalBolts, 1 s
                        // life). Consumer: additive blue
                        // particle emitter at the target,
                        // Dallas rate/duration exact, poc
                        // bluespark material when cached.
                        // The ghosted emitter object itself
                        // stays invisible/unpickable; sparks
                        // are the visible machinery.
                        Vector3 spos;
                        if (!EndpointPos(a, false, eventPos,
                                hasEventPos, out spos))
                            return false;
                        string skey = (a.TargetName ?? "spark") +
                            "|" + ScriptStateCore.PosKey(spos);
                        SparkEmitter em;
                        if (!s_sparks.TryGetValue(skey, out em)
                            || em.Go == null)
                        {
                            var go = new GameObject(
                                "D3SparkEmitter");
                            go.transform.position = spos;
                            ParticleSystem ps =
                                go.AddComponent<ParticleSystem>();
                            var main = ps.main;
                            main.startLifetime = 0.6f;
                            main.startSpeed = 1.6f;
                            main.startSize = 0.14f;
                            main.startColor = new Color(
                                0.45f, 0.65f, 1f, 0.95f);
                            main.gravityModifier = 0f;
                            main.maxParticles = 256;
                            main.simulationSpace =
                                ParticleSystemSimulationSpace
                                    .World;
                            var shape = ps.shape;
                            shape.shapeType =
                                ParticleSystemShapeType.Sphere;
                            shape.radius = 0.35f;
                            ParticleSystemRenderer rend = ps
                                .GetComponent<
                                    ParticleSystemRenderer>();
                            Material mat = PocPreload
                                .MaterialFor(
                                    "mat_weaponfx_bluespark_0");
                            if (mat != null)
                                rend.material = mat;
                            else
                            {
                                Shader sh = PocPreload.ShaderFor(
                                    "Particles/Additive");
                                if (sh != null)
                                    rend.material =
                                        new Material(sh);
                            }
                            em = new SparkEmitter
                            {
                                Go = go, Ps = ps,
                            };
                            s_sparks[skey] = em;
                        }
                        em.Go.transform.position = spos;
                        var emission = em.Ps.emission;
                        emission.rateOverTime = Math.Max(0f,
                            a.SparkRate);
                        em.Until = Time.time + Math.Max(0f,
                            a.SparkDurationS);
                        if (!em.Ps.isPlaying)
                            em.Ps.Play();
                        Debug.Log(kTag + " spark physical " +
                            a.TargetName + " at " + spos +
                            " rate=" + a.SparkRate +
                            "/s dur=" + a.SparkDurationS +
                            "s (script " + a.Script + ").");
                        return true;
                    }
                    case "lightning":
                    {
                        // aLightningCreate(src, dst, ...):
                        // reuse the flight-proven L3 bolt
                        // renderer with Dallas params from
                        // the sidecar. Texture name rides
                        // the record; the poc carries
                        // FunkyEffect5 only, so any other
                        // Dallas texture stands in with it
                        // and logs loud (named earmark:
                        // real texture needs the poc
                        // exporter, Jason approval).
                        Vector3 from, to;
                        if (!EndpointPos(a, true, eventPos,
                                hasEventPos, out from) ||
                            !EndpointPos(a, false, eventPos,
                                hasEventPos, out to))
                        {
                            Debug.Log(kTag + " lightning " +
                                a.FxSourceName + " -> " +
                                a.TargetName +
                                " endpoint unresolved; " +
                                "retrying (script " +
                                a.Script + ").");
                            return false;
                        }
                        if (a.FxTextureName != null &&
                            !string.Equals(a.FxTextureName,
                                "FunkyEffect5",
                                StringComparison
                                    .OrdinalIgnoreCase))
                            Debug.Log(kTag + " lightning " +
                                "texture " + a.FxTextureName +
                                " not in poc; FunkyEffect5 " +
                                "stand-in (earmark, script " +
                                a.Script + ").");
                        Color col = a.ColorRgb != null &&
                                a.ColorRgb.Length == 3
                            ? new Color(a.ColorRgb[0] / 255f,
                                a.ColorRgb[1] / 255f,
                                a.ColorRgb[2] / 255f)
                            : Color.white;
                        LightningChain.SpawnGeneralBolt(from,
                            to, a.FxLifetimeS, a.FxThickness,
                            (int)a.FxNumTiles, a.FxSlideS,
                            (int)a.FxTimesDrawn, col,
                            "script " + a.Script + " " +
                            a.FxSourceName + "->" +
                            a.TargetName);
                        return true;
                    }
                    case "face_texture":
                        return ScriptedFaceSwaps.ApplyDallas(
                            a.RoomNum, a.Face,
                            a.TextureName);
                    case "room_fog_set":
                    case "room_fog_change":
                        return RoomFog.ApplyDallas(a.RoomNum,
                            a.FogRgb, a.FogDepth,
                            a.FogTimeS, -1);
                    case "room_fog_state":
                        return RoomFog.ApplyDallas(a.RoomNum,
                            null, 0f, 0f,
                            a.Value != 0f ? 1 : 0);
                    case "room_fog_toggle":
                        return RoomFog.ApplyDallas(a.RoomNum,
                            null, 0f, 0f, -1);
                    case "room_lighting_pulse":
                        return StartRoomPulse(a);
                    case "obj_lighting_dist":
                    {
                        if (!hasEffPos)
                            return true;
                        if (RotatingLight.ApplyLightingDist(
                                effPos, a.Value))
                            return true;
                        // Generic placed light: nearest
                        // Light within bind radius.
                        Light light = Nearest<Light>(effPos,
                            kTargetRadius);
                        if (light != null)
                        {
                            light.range = a.Value > 0f
                                ? a.Value * 0.2f : 0.01f;
                            if (a.Value <= 0f)
                            {
                                light.intensity = 0f;
                                // FPS slice C light budget:
                                // idle intensity-0 light must
                                // not stay enabled.
                                light.enabled = false;
                            }
                            else if (light.intensity > 0.001f)
                                light.enabled = true;
                            Debug.Log(kTag +
                                " lighting_dist " +
                                a.TargetName + "=" + a.Value +
                                " range=" + light.range +
                                "m (script " + a.Script +
                                ").");
                            return true;
                        }
                        Debug.Log(kTag + " lighting_dist " +
                            a.TargetName + "=" + a.Value +
                            " no light bound near " +
                            effPos + " (script " +
                            a.Script + "); recorded.");
                        return true;
                    }
                    case "obj_lighting_color":
                    {
                        if (hasEffPos && a.LightRgb != null &&
                            a.LightRgb.Length == 3)
                        {
                            Light light = Nearest<Light>(
                                effPos, kTargetRadius);
                            if (light != null)
                                light.color = new Color(
                                    a.LightRgb[0],
                                    a.LightRgb[1],
                                    a.LightRgb[2]);
                        }
                        return true;
                    }
                    case "room_wind":
                        return StartRoomWind(a);
                    case "set_waypoint":
                        s_waypointIndex = a.Index;
                        s_waypointPos = a.WaypointPos;
                        s_hasWaypoint = a.HasWaypointPos;
                        Debug.Log(kTag + " waypoint " +
                            a.Index + " respawn pos " +
                            a.WaypointPos + " (script " +
                            a.Script + ").");
                        return true;
                    case "viewer_shake":
                        StartShake(s_store != null
                            ? ScriptStateCore.EffectiveValue(
                                s_store, a, a.TargetName)
                            : a.Value);
                        return true;
                    case "shake_area":
                    {
                        PlayerShip ship =
                            GameManager.m_player_ship;
                        if (ship != null && hasEffPos &&
                            Vector3.Distance(
                                ship.transform.position,
                                effPos) <=
                                Math.Max(0f, a.ShakeDist) *
                                    0.2f)
                            StartShake(s_store != null
                                ? ScriptStateCore
                                    .EffectiveValue(s_store, a,
                                        a.TargetName)
                                : a.Value);
                        return true;
                    }
                    case "destroy_robots_init":
                        s_sparePos.Clear();
                        s_spareTypes.Clear();
                        return true;
                    case "destroy_robots_spare":
                        if (hasEffPos)
                            s_sparePos.Add(effPos);
                        if (a.TargetName != null)
                            s_spareNames.Add(a.TargetName);
                        return true;
                    case "destroy_robots_spare_type":
                        if (a.SpareType != null)
                            s_spareTypes.Add(a.SpareType);
                        return true;
                    case "destroy_robots_end":
                        return DestroyAllRobots(a);
                    case "destroy":
                    {
                        if (!hasEffPos)
                            return true;
                        // Dec 29 2026: never let a
                        // script destroy of a prop
                        // (SlagHeap) land on the anim-
                        // guard boss standing at the
                        // same spot when the prop
                        // carrier is missing.
                        Destroyable prop =
                            Nearest<Destroyable>(effPos,
                                kTargetRadius);
                        if (prop != null &&
                            D3Reactors.IsAnimGuardDestroyable(
                                prop) &&
                            a.TargetName !=
                                D3Reactors.NameForDestroyable(
                                    prop))
                        {
                            Debug.Log(kTag + " destroy " +
                                a.TargetName +
                                " nearest is anim-guard " +
                                "boss; recorded, boss " +
                                "not destroyed (script " +
                                a.Script + ").");
                            return true;
                        }
                        if (prop != null)
                        {
                            prop.ApplyDamage(new DamageInfo
                            {
                                damage = 99999f,
                                owner = prop.gameObject,
                                pos = prop.transform.position,
                                type = DamageType.GENERIC,
                                weapon = ProjPrefab.none
                            });
                            Debug.Log(kTag + " destroy " +
                                a.TargetName + " (" +
                                a.TargetGname + ") prop at " +
                                effPos + " (script " +
                                a.Script + ").");
                            return true;
                        }
                        Debug.Log(kTag + " destroy " +
                            a.TargetName +
                            " no Destroyable bound near " +
                            effPos + " (script " +
                            a.Script + "); recorded.");
                        return true;
                    }
                    default:
                        return true;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " physical apply failed (" +
                    a.Fn + " " + a.TargetName + "): " + ex.Message);
                return true; // fail open, do not retry a throw
            }
        }
    }

    // Plain pure core (harness-loadable, no Unity fields).
    internal static class D3WindCore
    {
        // Dec 29 2026 (Jason L6 wind tunnel felt
        // nothing at terminal 6.0 m/s): D3 truth
        // physics.cpp:668 wind force = wind*drag*16,
        // terminal = force/drag = speed*16 D3 u/s;
        // DallasFuncs aRoomSetWind: "speed 10 is
        // faster than the player ship". Delivered
        // result, not the raw scaled number: speed 30
        // is a one-way chute at ~3x ship speed, speed
        // 10 already outruns the ship. Compensate the
        // engine-mismatch class generally: terminal
        // 0.9 m/s per Dallas speed unit (10 -> 9 m/s
        // drift on top of thrust, 30 -> 27 m/s chute,
        // 45 -> 40.5, 1 -> 0.9 gentle), approach
        // 2.5/s so a tunnel transit actually carries.
        public static float TerminalMs(float windSpeedD3)
        {
            return windSpeedD3 * 0.9f;
        }
        public static float WindVelocityDelta(
            float velAlongDir, float windSpeedD3, float dt)
        {
            float terminal = TerminalMs(windSpeedD3);
            float k = 1f - (float)Math.Exp(-2.5f * dt);
            return (terminal - velAlongDir) * k;
        }
        // Pure (verifier): squared distance from point
        // P to segment A-B (swept trigger test).
        public static float SegmentPointDistSq(
            float px, float py, float pz,
            float ax, float ay, float az,
            float bx, float by, float bz)
        {
            float abx = bx - ax, aby = by - ay,
                abz = bz - az;
            float lenSq = abx * abx + aby * aby +
                abz * abz;
            float t = lenSq > 0f
                ? ((px - ax) * abx + (py - ay) * aby +
                   (pz - az) * abz) / lenSq
                : 0f;
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            float dx = px - (ax + abx * t);
            float dy = py - (ay + aby * t);
            float dz = pz - (az + abz * t);
            return dx * dx + dy * dy + dz * dz;
        }
        // Wind visual tuning (pure, verifier): stock
        // TriggerWindTunnel emission = volume x 0.25,
        // capped so a 90 m D3 chamber does not emit
        // 100k/s; floor so a gentle tube still reads.
        public static float WindVisualRate(
            float volumeM3, float terminalMs)
        {
            float rate = volumeM3 * 0.25f;
            if (rate < 25f) rate = 25f;
            if (rate > 350f) rate = 350f;
            return rate;
        }
        // Streak speed: delivered terminal, floored
        // so slow lifts still read as moving air and
        // capped so a 40 m/s steam tube is streaks,
        // not a white wall. Long rooms get enough
        // speed to traverse inside the life cap.
        public static float WindVisualSpeed(
            float terminalMs, float lengthM)
        {
            float v = terminalMs;
            float traverse = lengthM / 6f;
            if (v < traverse) v = traverse;
            if (v < 3f) v = 3f;
            if (v > 30f) v = 30f;
            return v;
        }
    }

    public class ScriptStateDriver : MonoBehaviour
    {
        private float m_timer;

        private void Update()
        {
            try
            {
                m_timer += Time.deltaTime;
                if (m_timer < 0.1f)
                    return;
                float elapsed = m_timer;
                m_timer = 0f;
                ScriptState.TickDriver(elapsed);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3ScriptState] driver failed: " +
                    ex.ToString());
                enabled = false;
            }
        }
    }
}
