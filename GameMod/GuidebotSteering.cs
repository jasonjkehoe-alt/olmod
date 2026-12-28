using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace GameMod
{
    // GuideBot steering Step 1 (Nov 22): minimal steering patch for the
    // outdoor-slot stall (design doc ~/workspace/guidebot-pathing-design.md
    // section 5). The GuideBot's body FITS the slot (0.60 m collider,
    // doorway TIGHT +0.02, ridge clears at y>=50) -- the stall is two
    // steering failures, not a body-doesn't-fit failure:
    //   (1) the stock code aims the bot at the portal CENTRE
    //       (GetTargetPointFromPortal returns the average of the 4 portal
    //       vertices); for 42<->807 that is (582.96, 48.23, 443.98), in the
    //       blocked region (the clear opening is at z 434-442, low in the
    //       doorway). The bot never gets within 1 m of it, so
    //       m_target_is_portal stays true and the destination never
    //       advances. This patch overrides that aim with the validated
    //       crossing point (582.96, 46.36, 442.20).
    //   (2) the bot follows the low path (y~46) into the terrain ridge
    //       instead of climbing. This patch routes it through a climb
    //       waypoint at y=50 over the ridge band (z 454-461).
    //
    // The patch is a Harmony PREFIX on Robot.DoPathfindMovement -- the
    // single choke point covering all destination-setting paths. That
    // method reads m_next_destination_position for aiming and movement
    // (AddForce toward it) but does NOT set the field; callers set it.
    // A prefix rewrites the field after the caller's assignment and
    // before the body, so it steers the bot every frame. FixedUpdate
    // calls DoAIModes (which calls DoPathfindMovement) BEFORE DoPathFollow
    // (which sets the next frame's destination), so the prefix steers on
    // the destination set last frame -- no frame of lag that matters.
    //
    // The leg is the leg the bot is TRAVERSING -- its own route
    // position to the next route segment -- not (index-1 -> index):
    // ResyncPathIndex pins the index to the bot's position (Nov 22
    // pull-back fix), so the index-based leg would be the leg INTO
    // the bot's segment, one leg too late for the doorway/ridge
    // rules, which must fire while the bot is still in the FROM
    // segment. The climb to y=50 takes the bot out of the route
    // segments (808/43/804 top at y=48.9) and into segment 1470's
    // volume, which is not on the route and not portal-connected
    // to it, so the bot's physical segment may be off-route while
    // it climbs; when it is not on the route at all, the leg falls
    // back to the index-based read. The ridge rule is additionally
    // position-based (bot inside the band AND near the ridge -- see
    // the proximity guard), so it applies even if the path index
    // is stuck.
    //
    // The ridge is a waypoint SEQUENCE, not a single fixed point: the
    // direct line from the doorway crossing to the lifted 808 centre is
    // BLOCKED (-0.594), but the line to the climb waypoint is CLEAR, and
    // the lines climb-wp -> lifted 43 -> lifted 804 are CLEAR. A literal
    // fixed waypoint alone would stall/oscillate (the stock segment-
    // advance logic has no waypoint-consumption step), so the patch aims
    // at the next unpassed waypoint in the sequence, and once past all
    // of them it stops overriding and normal pathing resumes. A forward
    // guard keeps the bot from turning back.
    //
    // Table (baked by the converter from the D3 source, shipped as a
    // mission data file "<level>-guidebot-crossings.txt", loose + in the
    // mission zip, following the texturemotion.txt pattern):
    //   GUIDEBOT_CROSSINGS
    //   1
    //   DOORWAY <from> <to> <cx> <cy> <cz> <near> <far>
    //       [<n_appr> <ax> <ay> <az> ...]   (optional approach
    //       waypoints, staging points on the FROM side in from->to
    //       order, played before the crossing; no suffix = the
    //       original single-point doorway)
    //   RIDGE <z_min> <z_max> <climb_y> <n_wp> <n_legs> <leg_from> <leg_to> ...
    //   <wp_x> <wp_y> <wp_z>        (n_wp lines, in route order)
    //
    // Spawn-exit fix (Nov 22) -- the e3e42ff9 flight shows the bot
    // stalls IN the spawn room even with a stable goal (166 kept-path
    // events in seg 217, index 0->1, never past 1; 87 in seg 216,
    // index never leaves 0). Three parts, all in this file:
    //   (A) Doorway waypoint SEQUENCE: the 217->213 portal-centre aim
    //       is blocked from ~60% of seg 217 by a slanted D3 wall face
    //       (centre line only +0.108 m clear at the 0.60 m collider);
    //       the validated crossing is 2.67 m north of the portal
    //       centre (392.63, 54.81, 444.42, +0.784), reached via the
    //       approach waypoint 217 centre (399.62, 54.81, 441.75,
    //       +1.745). The table carries the approach on the DOORWAY
    //       line (see above); TryDoorwayDestination plays the
    //       sequence (approach, then crossing; reversed for the return
    //       leg) reusing the TryRidgeDestination / IsPassed /
    //       forward-guard pattern.
    //   (B) Stale m_target_is_portal reset: InitPath sets the
    //       destination to the bot's own segment centre but never
    //       resets the flag, so after a goal flip the stock advance
    //       can never fire (the 216 stall). A postfix on
    //       Robot.CreatePathToSegment resets it -- but ONLY when the
    //       original actually ran (see the guard note on the postfix
    //       class: Harmony postfixes run even when the original was
    //       skipped, and clearing the flag mid-path would defeat the
    //       stock portal-advance gate).
    //   (C) Off-route resync target best+1 -> best (defense-in-depth):
    //       the stock match fires as soon as the bot enters
    //       Global_path[best] and sets the destination.
    //
    // TO_GOAL HOLD -- TEST-FLIGHT SETTING, NOT A HARD RULE (Jason,
    // Nov 22, for the next test flight ONLY): he agreed the bot
    // should hold TO_GOAL en route for the next test flight -- go for
    // the goal, don't worry about him -- so Fixes A-C can be judged
    // on a clean run. He explicitly said this is NOT a hard rule --
    // he is just talking it through, not making permanent rules, and
    // the follow behavior is to be revisited later. So the hold is a
    // clearly-marked, reversible test configuration (the
    // kHoldGuidebotToGoal_TestFlight flag on the GuideBotLeadPlayer
    // patch class, default ON for this test flight): it only
    // neutralises the TO_GOAL -> TO_PLAYER flip condition for one
    // call and restores the inputs afterwards. The TO_PLAYER path is
    // NOT deleted -- flip the flag to false (and rebuild) and the
    // stock following runs unchanged.
    //
    // Step 2 (Nov 22) -- route-position resync: the Step 1 flight log
    // proves Global_path_index NEVER advances (stuck at 0/1 the whole
    // flight, 9 StuckReturn teleports, ridge waypoints oscillating
    // 604.7 -> 605.9 -> 622.3 -> ...): DoPathFollowPreDefined advances
    // the index only when m_current_segment == Global_path[index], and
    // the bot's segment never matches -- it climbs out of the route
    // segments into 1470, and the stock portal-centre aim never gets it
    // within 1 m of the next segment. The Step 1 patch overrides the
    // destination but never the index, so the bot is pulled two ways and
    // circles. ResyncPathIndex (below) re-syncs the index to the bot's
    // actual route position every frame, before the leg is read: if the
    // bot's segment is on the route ahead of the index, jump the index
    // to the next segment after it; if the bot is off-route (1470), fall
    // back to the nearest route segment by centre distance (from
    // GameManager.m_level_data.Segments[].Center, the same source the
    // stock follower uses) and aim at the next one after it. In the
    // ridge band that lands on seg 804 (the route segment after the
    // ridge). On-route the index now also moves BACKWARD to the bot's
    // position (Nov 22 pull-back fix -- see the ridge-guard + index
    // pull-back section below), so a visibility-based advance past
    // the bot cannot stick; the off-route branch stays forward-only.
    // The crossings table and the crossing points are UNCHANGED --
    // they were correct; the index was the missing piece.
    //
    // Fix (Nov 22, route-resync fix) -- the resync alone was NOT enough:
    // the route-resync flight log shows the index keeps resetting to 0
    // (143 of 189 resyncs went to index 1; max 55 only after StuckReturn
    // teleports). The reset source, from the decompile (Assembly-CSharp,
    // game 1.1.1886.0): GuideBotLeadPlayer re-creates the path to the
    // goal every 3 s (sub_move_timer = 3f, L92942 TO_GOAL /
    // CreatePathToPlayer L92912) via CreatePathToSegment (L101898),
    // which calls InitPath (L101919), which sets Global_path_index = 0
    // (L101676) and m_next_destination_position to
    // Segments[Global_path[0]].Center (the bot's OWN segment centre).
    // Every 3 s the route is rebuilt from the bot's current segment, so
    // the index can never accumulate along a fixed route -- the resync
    // just sets it to 1 again. Two-part fix, both in this file:
    //   (1) Robot_CreatePathToSegment_GuidebotSteering (prefix): skip
    //       the re-creation when the GuideBot already has a valid path
    //       to the SAME goal and is ON that path. The caller sees
    //       success (__result = true), so GuideBotLeadPlayer keeps its
    //       goal and FindSegmentContainingKey still returns 1; the
    //       destination reset to Global_path[0].Center is overwritten
    //       the same frame by the DoPathfindMovement prefix. When the
    //       goal differs, the bot is off the path, or there is no path,
    //       the original runs and the path is (re)built -- the reset is
    //       legitimate then, and the resync re-syncs onto the fresh path.
    //       Logs the skip / re-create decision, naming InitPath as the
    //       reset source, so the next flight log proves the reset is gone.
    //   (2) Robot_DoPathFollow_GuidebotSteering (postfix on
    //       Robot.DoPathFollow): re-run ResyncPathIndex AFTER the stock
    //       follower, so a reset anywhere in the stock code
    //       (CreatePathToSegment/InitPath,
    //       CreatePathToBelievedPlayerPosition, GuidebotChooseWander-
    //       Segment) cannot stick past the frame it happened in.
    //       ResyncPathIndex pulls the index back to the bot's
    //       position on-route (Nov 22 pull-back fix), so a stock
    //       advance past the bot cannot stick past the frame it
    //       happened in either; the off-route branch stays
    //       forward-only. (Portal-aware since Nov 22, e5a796ff
    //       flight: while a portal destination is active the target
    //       is pos+1 -- see the portal-aware pull-back section
    //       below.)
    //
    // Ridge-guard + index pull-back (Nov 22) -- the d4491740 flight:
    // the spawn exit WORKED (doorway-approach + doorway-crossing fired,
    // bot in 213) and the TO_GOAL hold WORKED (goal 752, zero flips),
    // but the bot then went east off-route to 227/231 and stalled at a
    // wall in 231, 22 m from the spawn -- never leaving Jason's sight.
    // One mechanism, two instances: the destination is set to a far
    // point whose straight line is blocked, and nothing pulls it back.
    //   (1) Ridge hijack: the ridge rule fired on the z-band [450, 462]
    //       only, with NO x-proximity check, so it fired at the spawn
    //       room ~214 m west of the actual ridge -- and the route north
    //       from 213 runs through 850/849, both inside the band, so the
    //       route itself walks into it. The ridge destination (604.7,
    //       50.0, 456.0) is unreachable in a straight line from 213
    //       (-0.595 m). Fix: the ridge rule now fires only when the bot
    //       is within kRidgeProximity (30 m) of a ridge waypoint.
    //   (2) Index runaway: the stock MaybeAdvanceSegment advances the
    //       index every 0.2 s whenever the NEXT segment is merely
    //       visible -- visibility is not flyability -- so the index ran
    //       to 7 in 213 (destination seg 110, line blocked -0.346 m)
    //       and to 6 in 231 (destination seg 161, blocked -0.521 m),
    //       while the next route segments 850/858 sat clear (+0.108 /
    //       +0.147 m), never aimed at. Fix: ResyncPathIndex now pulls
    //       the index BACK to the bot's route position on-route, so
    //       the stock match (m_current_segment == Global_path[index])
    //       fires every frame and re-derives the destination to the
    //       NEXT route segment. The leg read in PrefixInner now uses
    //       the bot's route position (pos -> pos+1) for the same
    //       reason -- with the index pinned to the bot's position,
    //       the old (index-1 -> index) leg would be the leg INTO the
    //       bot's segment, and the doorway rule would only fire after
    //       the bot had already crossed. The doorway waypoints, the
    //       table, and TryDoorwayDestination are UNTOUCHED.
    //   The off-route branch of ResyncPathIndex stays forward-only
    //   (best). A routine 1-step pull-back (undoing the stock advance)
    //   is silent; a pull-back of 2+ is logged, so the flight log
    //   shows the runaway being corrected without spamming.
    //
    // Portal-aware pull-back (Nov 22) -- the e5a796ff flight: the bot
    // got to path pos 40/109 (seg 8, the tubes) -- the farthest any
    // steering build has got it -- then looped 8 -> 789 -> 790 -> 16 ->
    // 14/16 -> 790 -> 789 -> 8, entering seg 8 nine times and reversing
    // out every time, never entering 791. Ridge guard worked (0
    // overrides), the index pull-back worked (max gap 2, pinned to
    // pos), goal held 752 with zero flips. The stall is a NEW
    // mechanism, a steering-logic interaction introduced by the
    // pull-back itself: the pull-back pins Global_path_index to the
    // bot's own segment (pos), but the stock portal branch
    // (DoPathFollowPreDefined, decompile L101683-101753) and the
    // stock stuck-recovery (m_collided_stay_count > 50) both resolve
    // the destination via Global_path[Global_path_index] ASSUMING the
    // index points at the NEXT segment. When the bot reaches a portal
    // point, the destination becomes the bot's OWN segment centre --
    // 32.77 m BEHIND the 8->791 portal (seg 8's centre is (487.35,
    // 48.98, 553.61); the portal is at x=520.12) -- instead of 791's
    // centre, so the bot turns around. Fix: when m_target_is_portal
    // is true, the pull-back target is pos+1, not pos, preserving
    // the stock invariant while a portal destination is active. This
    // is safe against reintroducing the resync-deadlock: in the
    // portal case the destination is already set (to the portal
    // centre) before the resync runs, so setting the index to pos+1
    // does not leave the destination stale -- the bot keeps flying
    // to the portal centre, and on arrival the portal branch sets
    // the destination to Global_path[pos+1] centre (forward). When
    // the flag is false, the target stays pos (the deadlock lesson
    // still holds: with no portal destination active, pos+1 skips
    // the match and leaves the destination stale). The flag is
    // private on Robot (decompile L90080), so it is read via
    // reflection with a cached FieldInfo, the same pattern as the
    // Fix B postfix; any reflection failure fails open to the old
    // behaviour (target pos). Destination logging: the destination
    // was NOT in the e5a796ff log, so the mechanism had to be
    // inferred from the decompile + the segment trace + the
    // geometry. The DoPathFollow postfix now logs the destination
    // (bot position, m_next_destination_position, m_target_is_portal,
    // index) whenever it changes, so the next flight's log shows the
    // destination directly.
    //
    // Fixes A-D (Nov 23) -- the c0472d38 flight diagnosis
    // (docs/reports/guidebot-c0472d38-flight-diagnosis.md). Four
    // code-proven bugs, each fixed where it lives:
    //   (A) HoldPortalLine exits on every m_target_is_portal==true
    //       frame because ResyncPathIndex pins the index to pos+1
    //       first, so the hold reads the NEXT leg (cur != fromSeg)
    //       and returns early. Fix: ResyncPathIndex clears a STALE
    //       portal flag -- one whose active portal destination does
    //       not belong to the leg the bot is actually traversing --
    //       so the pin lands on pos and the hold can fire.
    //   (B) HoldPortalLine reads the leg from Global_path_index.
    //       Fix: it scans Global_path for the bot's segment (the
    //       same duplicate-aware scan ResyncPathIndex uses, shared
    //       as FindRoutePosition), and Case B pushes along the
    //       PORTAL NORMAL, not (toCentre - pc) -- the old direction
    //       pushed sideways into the jamb at 28->1706 (mostly up,
    //       barely past the plane). Crossings are hand-out geometry
    //       only: no waypoint is ever seeded at a crossing point in
    //       the route network. Single-point doorways parked the bot
    //       ON the plane and multi-waypoint doorways aborted 2.0 m
    //       early (kWaypointReach): the crossing now has its own
    //       tighter reach (kCrossingReach, 0.75 m) and, once the bot
    //       is within 1.5 m of it, the aim becomes crossing +
    //       portal-normal * 1.5 (push-through), in both the movement
    //       prefix and the Case A hold.
    //   (C) Outdoor aims under the terrain: the 1437 z=512 stall is
    //       a portal centre 3.78 m under the hill with no baked
    //       crossing. Fix: a general terrain-clearance lift -- when
    //       the destination sits in a terrain cube, a downward
    //       raycast lifts it to ground + 2.5 m (never down, capped
    //       at +20 m) -- plus off-route scoring by XZ distance when
    //       the bot is in a terrain cube, so a high cube is not
    //       skipped for a lower nearer-centre cube. The lift runs in
    //       the DoPathFollow postfix (after HoldPortalLine, before
    //       LogDestination), so it covers stock destinations too.
    //       New crossings are baked with a TERH-aware validator
    //       (the unsigned sweep alone cannot see "under the hill").
    //   (D) GuideBotLeadPlayer stomps the destination to the
    //       route-origin centre on kept-path skips (decompile
    //       GuideBotLeadPlayer TO_GOAL case: after CreatePathToSegment
    //       returns true it sets dest = Segments[Global_path[0]].
    //       Center -- including when our prefix skipped the
    //       re-create). Fix: the LeadPlayer patch saves the
    //       destination on entry and restores it in the postfix when
    //       the path was kept and the dest was stomped. Two recovery
    //       defects from the same diagnosis ride along:
    //       RepairStaleDestination now repairs at pos 0 too (the old
    //       pos > 0 guard stranded the bot aiming at its own centre),
    //       and GuidebotStuckReturn defers when the bot is actually
    //       moving (|v| > 1.0 m/s) instead of teleporting a bot that
    //       already freed itself.
    //   Matcen (Nov 23) press diagnostic: the stuck-watch line now
    //   names the goal source, the live steer target, and the
    //   nearest doorway / portal state, so a press names its cause.
    //   The Matcen rung numbers (6.7 / 6.42 / 5.36, depths 24/16/8/4,
    //   tight penalty 40) are D3 ship-scale references only -- our
    //   bot is a 0.60 m sphere, so no constant was copied; the
    //   crossings are validated at r=0.60 by sweep (+ TERH outdoors).
    //
    // Seg-8 chute (Nov 28) -- the GuideBot stall in Room 2's tube
    // (pin-down v2): the tube's ceiling sags diagonally across seg 8
    // as a blade (room_10 tri 182 + room_2 tris 100/101, ceiling
    // y ~47.1-47.4 down to y ~43.2 at x ~492, z ~555), and the stock
    // centre aim (488.85, 48.98, 553.11) slides the bot down the blade
    // until it pins under it at (488.68, 46.5, 553.47). The blade does
    // NOT block the whole tube: a 0.60 m sphere can thread the tube
    // by following the diagonal chute the blade's own faces form --
    // down from the entry (458, 52, 540) along the chute floor to
    // (490, 45, 554.5), then back up the north side to the 8->791
    // portal at (514, 52, 566.5). A single low aim (y ~44 at the seg-8
    // centre) does NOT work: the bot reaches it and parks (no
    // waypoint consumption), and aiming east from there runs it into
    // the blade's low edge; a single z-offset aim does NOT work
    // either: the blade's west faces funnel the bot north into the
    // pocket whatever its z. Only the 8-point sequence, played in
    // order with the ridge IsPassed / forward-guard pattern, clears
    // it -- proven in the steering sim (steer_sim_spawn_key: baseline
    // STUCK seg 8 t=31.1 s; with the sequence the bot clears seg 8,
    // 791, 792, 22-28, 1706, 1707, 1257, 1250 and stalls next at seg
    // 1249 t=44.0 s, a separate downstream item, NOT this job).
    // The waypoints are HARD-CODED here, not baked into the
    // crossings table: this job is DLL-only (Jason, Nov 28: "Steer
    // the bot.... Don't change the shape of the level we are supposed
    // to see"), the converter is owned by the video-fix coder right
    // now, and baking a new table entry would need a converter
    // change. A future converter job may move them into the table
    // like the ridge waypoints. TARGETED waypoint sequence, not a
    // general rule: it fires only on the three forward legs into /
    // through seg 8 (790->789 staging, 789->8, 8->791), forward
    // direction only; the return leg keeps stock behaviour.
    //
    // Seg-8 own-centre stall fix (Dec 6) -- the Dec 6 flight log
    // (5.3M lines) proves the bot stalls at seg 8, 13.4 m from the
    // 8->791 portal, for 57+ s: the destination flips every tick
    // between the portal centre (520.1, 49.0, 553.1) and the bot's
    // OWN segment centre (514.0, 52.0, 566.5), the constant-magnitude
    // AddForce cancels, and the bot coasts to a stop in open space
    // and drifts back to its own centre. None of HoldPortalLine
    // cases A/B/C fires for it (A: not a doorway-table leg; B: bot
    // 13.4 m from the portal, not within 1.0 m; C: destination is
    // the own centre at pos, not a pos+2 far centre). Fix: Case D
    // in HoldPortalLine -- when the destination IS the bot's own
    // segment centre while traversing a leg (pos+1 exists), hold
    // the leg's push-through point (portal centre, or its baked
    // crossing on a doorway leg, pushed 1.5 m beyond the plane
    // along the portal normal) until the segment changes. General
    // rule, no seg-8 values. Plus a postfix no-progress recovery
    // (defense in depth): when the bot has not moved > 0.5 m in
    // ~5 s with a destination > 1 m away, re-aim at the traversing
    // leg's push-through point. Positional movement ONLY counts as
    // progress -- the Dec 2 prefix recovery counts route-index
    // changes as progress, and the index flips 46<->47<->48 every
    // frame during the seg-8 stall, so that recovery never fired
    // in the Dec 6 flight (0 "stuck-recovery" lines in 5.3M).
    //
    // Fail-open: no table, unreadable table, or no matching entry -> the
    // stock destination is used unchanged. Only the GuideBot is affected
    // (m_is_guide_bot gate); every other robot is untouched, as are the
    // aim rules, force, teleport fallback, return, auto-exit, and all
    // existing patches.
    //
    // Decompile references (Assembly-CSharp, game 1.1.1886.0):
    //   Robot.DoPathfindMovement (L91810): aims at
    //     m_next_destination_position, moves the rigidbody with AddForce.
    //   Robot.DoPathFollowPreDefined (L101683): GuideBot destination
    //     logic; GetTargetPointFromPortal (L101753) returns the portal
    //     centre; ValidateDestinationPos (L101646) is skipped for the
    //     GuideBot. MaybeAdvanceSegment (L101781) advances the index
    //     every 0.2 s if the NEXT segment is visible.
    //   Robot.FixedUpdate (L92016): DoAIModes before DoPathFollow.
    //   Fields (all public on Robot): m_next_destination_position
    //     (Vector3, L89398), m_is_guide_bot (bool, L89600),
    //     m_current_segment (int, L90056), Global_path (int[1000],
    //     L90086), Global_path_length (int, L90088),
    //     Global_path_index (int, L90090).
    [HarmonyPatch(typeof(Robot), "DoPathfindMovement")]
    public class Robot_DoPathfindMovement_GuidebotSteering
    {
        private class DoorwayEntry
        {
            public int From;
            public int To;
            public Vector3 Crossing;
            // Optional approach waypoints: staging points on the FROM
            // side, in from->to order, played before the crossing
            // (spawn-exit fix, Nov 22). Empty = the original
            // single-point doorway (42<->807).
            public List<Vector3> Approach = new List<Vector3>();
        }

        private class RidgeLeg
        {
            public int From;
            public int To;
        }

        // Glass-route fix (Fix list #5, Nov 22): a BLOCKED leg is a
        // route leg the GuideBot cannot fly -- solid glass -- with a
        // baked detour around it. The converter bakes one detour per
        // glass leg (15-40 segments, no glass legs inside it) and
        // emits one BLOCKED line per leg; the splice (below) swaps
        // the detour in for the leg at path-build time. Via holds
        // the detour's INTERIOR segments in A->B traversal order;
        // the full detour path is [A, Via..., B].
        private class BlockedLeg
        {
            public int A;
            public int B;
            public List<int> Via = new List<int>();
        }

        private class RidgeEntry
        {
            public float ZMin;
            public float ZMax;
            public float ClimbY;
            public List<Vector3> Waypoints = new List<Vector3>();
            public List<RidgeLeg> Legs = new List<RidgeLeg>();
        }

        private class DirectedBlock
        {
            public int From;
            public int To;
            public List<int> Via = new List<int>();
        }

        private class CrossingsTable
        {
            public List<DoorwayEntry> Doorways = new List<DoorwayEntry>();
            public List<RidgeEntry> Ridges = new List<RidgeEntry>();
            public List<BlockedLeg> BlockedLegs = new List<BlockedLeg>();
            public List<DirectedBlock> DirectedBlocks = new List<DirectedBlock>();
            public string Source = "empty";
        }

        // Cached table (per level). A failed load is remembered so the
        // prefix does not retry -- and log-spam -- every frame; the cache
        // is reset when the level changes.
        private static CrossingsTable s_table;
        private static string s_tableLevel;
        private static bool s_tableFailed;
        private static string s_lastDest;

        private const float kWaypointReach = 2.0f;

        // Fixes A-D (Nov 23), bug (2): a waypoint is "passed" at
        // kWaypointReach, so a multi-waypoint doorway aborted 2.0 m
        // early -- the crossing was "passed" before the bot crossed
        // the plane, the sequence ended, and the stock flip resumed.
        // The crossing itself needs a tighter reach (just past the
        // bot's 0.60 m radius): 0.75 m. Approach waypoints keep 2.0 m.
        private const float kCrossingReach = 0.75f;

        // Fixes A-D (Nov 23), bug (2): once the bot is this close to a
        // crossing, the aim becomes crossing + portal-normal * 1.5 --
        // a sustained push THROUGH the plane instead of parking on it
        // (single-point doorways) or handing back to stock early.
        private const float kPushThroughRange = 1.5f;
        private const float kPushThroughDistance = 1.5f;

        // Case E (Dec 6, seg-8 stall): a portal centre is a
        // good aim only when it lines up with the onward
        // exit. When the exit (toSeg->nextSeg portal centre)
        // projected onto this portal's plane is further than
        // this from the portal centre, the portal centre
        // points the bot away from the exit (8->791: 16.8 m).
        // 2.0 m sits well above aligned-portal noise (~1 m)
        // and well below the misaligned cases (~16 m).
        private const float kExitAlignThreshold = 2.0f;

        // Override arbitration (Dec 11, doorway 42->807 flight):
        // destination-override systems must not fight frame to
        // frame. The movement prefix stages doorway/ridge/chute/
        // recovery aims; the DoPathFollow postfix (HoldPortalLine
        // Cases A-E, terrain lift, no-progress recovery) rewrites
        // the destination after it. Autopilot / B-node chain /
        // tower-maze chute already win frame-final via postfix
        // re-assert + early return, and Case E defers to an
        // active chute -- but Case E did NOT defer to the
        // crossings-table doorway rule, and the doorway rule did
        // not defer to Case E: on a misaligned doorway leg both
        // fired every tick, alternating the destination between
        // the baked crossing and the exit-aligned aim (761 vs
        // 763 override lines, bot wedged, recoveries 2-4).
        // Arbitration: when Case E fires (misaligned exit), its
        // aim is LATCHED for that leg and wins until the leg
        // changes (crossing complete): the prefix re-asserts the
        // latched aim instead of staging doorway/ridge/recovery
        // aims for the same leg, and HoldPortalLine re-asserts
        // it before Cases A-D. Chutes keep higher priority
        // (Case E never fires while a chute applies, and a
        // chute leg never matches the latch leg). On an aligned
        // leg Case E never fires, no latch is set, and the
        // doorway rule owns the crossing as before. General:
        // keyed only on the traversing leg, no segment literals.
        private static bool s_exitAlignLatchValid = false;
        private static int s_exitAlignLatchFrom = -1;
        private static int s_exitAlignLatchTo = -1;
        private static Vector3 s_exitAlignLatchDest = Vector3.zero;

        // Case E (Dec 6): the exit-aligned aim is inset this
        // far from the portal quad's edges, so the bot's
        // 0.60 m radius clears the jamb when it crosses.
        // (Dec 7, 919/322 portal loop): 0.75 m leaves only
        // 0.15 m of clearance for the 0.60 m-radius bot, and
        // the bot's actual path deviates from the aim by more
        // than that (flight 10: centre 0.30 m left of the aim,
        // body overlapping the frame by 0.19 m), so it clips
        // the jamb and wedges. The inset must cover the bot
        // radius PLUS a steering margin; kPortalAimInset is
        // that radius-aware value and is what Case E clamps
        // with now. kExitAlignInset is kept as the floor.
        private const float kExitAlignInset = 0.75f;
        private const float kBotRadius = 0.60f;
        private const float kAimEdgeMargin = 0.50f;
        private const float kPortalAimInset = kBotRadius + kAimEdgeMargin;

        // Indoor beeline lookahead (Dec 11, napalm-room loop):
        // scan this many route segments ahead for the furthest
        // centre with a clear sphere-cast, within this range.
        // The cast radius is the bot radius -- a glass pane or
        // frame the body cannot pass blocks the beeline, so the
        // aim never shortcuts through a window.
        private const int kBeelineLookaheadSegs = 18;
        private const float kBeelineMaxDist = 18.0f;
        private const float kBeelineDestGate = 7.0f;

        // Beeline latch (Dec 12, napalm glass stick): a Case F
        // beeline aim was not latched, so a Case B portal-crossing
        // override replaced it mid-grid at speed; the bot overshot
        // off-route into a segment whose onward portal aim was
        // glass-blocked and pinned. Once Case F selects a clear
        // far aim in a small-segment grid, latch it and re-assert
        // it each frame ahead of Cases A-E, re-casting at bot
        // radius every frame. Release on arrival, cast blocked,
        // terrain / doorway / chute leg, goal change, target no
        // longer ahead on the route, or exit from the small grid
        // (both adjoining leg spacings >= 4 m). General: keyed
        // only on the selected aim and route, no segment literal.
        private static bool s_beelineLatchValid = false;
        private static Vector3 s_beelineLatchDest = Vector3.zero;
        private static int s_beelineLatchTargetSeg = -1;
        private static int s_beelineLatchGoalSeg = -1;
        private const float kBeelineLatchReach = 1.0f;
        private const float kSmallGridSpacing = 4.0f;

        // Ridge ownership (Dec 13, doorway overshoot): a crossings-
        // table RIDGE leg carries a validated climb waypoint
        // sequence; the exit-aligned portal aim (Case E) must not
        // steal it. In the Dec 13 flight Case E latched the first
        // ridge leg at speed, the latch blocked the prefix ridge
        // staging, and the bot crossed low into the terrain slope
        // and pinned under a downward portal aim (two teleports,
        // player ahead). The ridge aim staged by the movement
        // prefix is remembered here and re-asserted frame-final by
        // the DoPathFollow postfix (same last-writer pattern as the
        // tower-maze chute), and Case E defers to a ridge leg the
        // way it defers to an active chute. The doorway leg before
        // the ridge keeps the Dec 11 arbitration (a latched
        // exit-aligned aim still wins there -- the baked crossing
        // alone wedged). General: keyed only on the table's ridge
        // legs, no segment literal. Cleared at the top of every
        // movement prefix and in ClearRunState, so a stale climb
        // aim can never re-assert on a later leg.
        private static Vector3 s_ridgeLastDest = Vector3.zero;
        private static bool s_ridgeLastDestValid = false;

        // Clearance-checked wedge back-off (Dec 12): the back-off
        // target was the bot's own segment centre, chosen with no
        // clearance check -- it can sit behind/inside the same
        // glass, and in the glass stick it was 0.96 m away, inside
        // the 1.0 m back-off reach, so the back-off completed
        // before the bot moved. A back-off candidate must now be
        // sphere-cast clear at bot radius, have bot-radius
        // endpoint clearance, and be a real retreat
        // (>= kBackoffMinRetreat). Candidates: own centre, then
        // nearest clear route centre behind, then last clear
        // positions (recent traversed positions, sampled every
        // 1 m of travel; a pinned bot adds no samples, so the
        // pre-pin positions survive the wedge).
        private const float kBackoffMinRetreat = 1.5f;
        private const float kBackoffMaxRetreat = 12.0f;
        private static readonly Vector3[] s_recentPos = new Vector3[16];
        private static int s_recentNext = 0;
        private static int s_recentFilled = 0;

        // Ridge proximity guard (Nov 22, d4491740 flight): the ridge
        // rule used to fire on the z-band alone, anywhere in the level
        // at that z -- including the spawn room, ~214 m west of the
        // actual ridge. The ridge waypoints span x 604.69-622.32; the
        // spawn complex is x 387-434. A 30 m 3D distance to the nearest
        // ridge waypoint keeps the rule live for the real climb
        // (approach segments 42/807/808/43/804 are 27.1/19.6/15.9/4.3/
        // 3.8 m from a waypoint, measured from segment centres) and
        // dead everywhere else (nearest spawn segment is 171 m away).
        private const float kRidgeProximity = 30f;

        // Cached reflection handle for the private portal flag
        // (decompile L90080: private bool m_target_is_portal). No
        // public accessor exists, so reflection with a cached
        // FieldInfo, resolved once -- the same pattern as the Fix B
        // postfix (Robot_CreatePathToSegment_GuidebotSteering_Postfix).
        private static System.Reflection.FieldInfo s_portalFlag;
        private static bool s_portalFlagLookedUp;

        // Last destination-log key (change-only throttle for
        // LogDestination, below).
        private static string s_lastDestLog;
        private static int s_lastDestLogFrame = -1000000;

        // Portal-crossing fix (Nov 22), part 4 -- the 803->41 velocity
        // question. m_collided_robot_stay_count (decompile L89394)
        // counts frames in contact with another robot (layer 11);
        // m_collided_stay_count (L89396) counts frames in contact with
        // level geometry (layer 0/14). Both are private ints, incremented
        // by OnCollisionStay and reset after 5 contact-free frames
        // (L97847-97870). Cached FieldInfo, fail-open to -1 (unknown, so
        // it is distinguishable from 0), same pattern as the portal flag.
        private static System.Reflection.FieldInfo s_robotStayCount;
        private static System.Reflection.FieldInfo s_stayCount;
        private static bool s_stayCountsLookedUp;

        // Stuck-watch throttle (part 4): LogDestination logs on
        // destination change only, so a bot that is NOT moving but whose
        // destination is NOT changing (the hold re-asserts the same
        // point every frame) would go silent. When the bot is nearly
        // still (< 0.05 m/s) with a destination > 1 m away, log a watch
        // line at most once per 50 frames (~1 s) with velocity + stay
        // counts, so a silent stall still leaves evidence.
        private static int s_lastStuckWatchFrame = -1000000;

        // P0 (Nov 29, seg-87 job): throttle frame for the seg-87 Case B
        // gate log in HoldPortalLine (once per 50 frames, ~1 s).

        // Stuck recovery (Dec 2, overnight job): state for
        // TryStuckRecoveryDestination. The recovery owns the
        // destination while active (held up to kRecoveryHoldSeconds);
        // the attempt index persists across activations on the SAME
        // leg so a re-stall tries the NEXT alternative, and resets
        // when the leg changes. All fail-open: any exception in the
        // recovery path leaves the stock destination alone.
        private static bool s_recoveryActive;
        private static int s_recoveryLegFrom = -1;
        private static int s_recoveryLegTo = -1;
        private static int s_recoveryAttempt;
        private static Vector3 s_recoveryAim;
        private static float s_recoverySetTime;
        private static Vector3 s_recoveryStartPos;
        private static float s_recoveryCooldownUntil;
        private static Vector3 s_recoveryLastProgressPos;
        private static float s_recoveryLastProgressTime;
        private static int s_recoveryLastIndex = -1;
        private const float kRecoveryNoProgressSeconds = 3.0f;
        private const float kRecoveryHoldSeconds = 5.0f;
        private const float kRecoveryCooldownSeconds = 10.0f;
        private const float kRecoverySpeedMax = 0.5f;
        private const float kRecoveryProgressDistance = 0.5f;
        private const float kRecoveryAimReach = 1.0f;
        private const float kRecoveryGiveUpDistance = 2.0f;

        // No-progress recovery (Dec 6, seg-8 stall, defense in
        // depth): postfix-level state. Fires when the bot has not
        // moved > 0.5 m in ~5 s while a destination > 1 m away is
        // set, and re-aims at the traversing leg's push-through
        // point. Positional movement ONLY counts as progress -- the
        // Dec 2 prefix recovery counts route-index changes as
        // progress, and the index flips 46<->47<->48 every frame
        // during the seg-8 stall, so that recovery never fired in
        // the Dec 6 flight. A stale anchor (> 60 s, e.g. level load
        // / bot deactivated and re-released) resets without firing.
        private const float kNoProgressMoveDistance = 0.5f;
        private const float kNoProgressWindowSeconds = 5.0f;
        private const float kNoProgressStaleSeconds = 60.0f;
        private static Vector3 s_noProgressAnchorPos;
        private static float s_noProgressAnchorTime;
        private static bool s_noProgressArmed;
        // (Dec 7, teleport-count job, T7): the destination the anchor
        // was set against, and the bot's distance to it then. Progress
        // is measured as getting closer to the destination, not as
        // gross movement from the anchor (an oscillating bot moves
        // grossly but never progresses toward its dest).
        private static Vector3 s_noProgressAnchorDest;
        private static float s_noProgressAnchorDestDist;

        // No-progress recovery hold (Dec 7, 1252 stall): the
        // recovery's re-aim, re-asserted every frame while the bot
        // is still in the same segment and the goal/path hasn't
        // changed. The stock follower's ClearStalePortalFlag discards
        // a one-frame re-aim -- the push-through point is 1.5 m from
        // the portal centre, outside its 0.5 m tolerance -- so a
        // single-frame re-aim never steers (flight 4: the recovery
        // fired once and the aim lasted ~1 frame). Cleared when the
        // bot changes segment, the goal/path changes, or the bot
        // reaches the hold target. Only ever set by
        // NoProgressRecovery. Never re-asserted on chain-active
        // frames (the DoPathFollow postfix returns early on those
        // before reaching NoProgressRecovery), so the hold can never
        // fight the chain.
        private static Vector3 s_recoveryHoldTarget;
        private static int s_recoveryHoldSeg = -1;
        private static int s_recoveryHoldGoalSeg = -1;
        private static bool s_recoveryHoldValid;
        // Recovery-hold escalation + back-off (Dec 7, teleport-count
        // job, T3/T4/T5/T6): the hold re-asserts the push-through aim,
        // but a bot wedged against a wall/portal frame cannot move
        // toward it at all -- the hold then re-asserts the same
        // unreachable aim forever while the stall sensor counts down
        // to a teleport. When the bot has not approached the hold
        // target for 5 s, escalate: back off to the current segment's
        // centre (open space, away from the wall/frame), hold there
        // briefly, then let stock re-derive the dest so the bot
        // re-approaches the portal from a clean centred position.
        // The hold-start position/time/distance are recorded when the
        // hold is set, so the escalation can tell a failing hold
        // (no approach in 5 s) from a working one.
        private static Vector3 s_recoveryHoldStartPos;
        private static float s_recoveryHoldStartTime;
        private static float s_recoveryHoldStartDist;
        private static bool s_recoveryBackoffValid;
        private static Vector3 s_recoveryBackoffTarget;
        private static int s_recoveryBackoffSeg = -1;
        private static int s_recoveryBackoffGoalSeg = -1;
        private static float s_recoveryBackoffStartTime;
        private const float kRecoveryHoldEscalateSeconds = 5.0f;
        private const float kRecoveryBackoffSeconds = 3.0f;
        private const float kRecoveryBackoffReach = 1.0f;
        // (Dec 7, teleport-count job): a wedged bot -- in wall contact
        // AND nearly still -- fires the recovery on a shorter window.
        // The stock wall-contact trigger (3 stuck-resets) fires ~5-6 s
        // after wedging, faster than the 12 s free-space sensor, so a
        // 5 s recovery window + 5 s hold escalation (10 s) is too slow
        // for a hard wedge (flight 11 T4/T5 teleported via wall-contact
        // before the back-off ever fired). A wedged bot is clearly
        // stuck, not just pausing, so 3 s is safe.
        private const float kRecoveryWedgedWindowSeconds = 3.0f;

        // (Dec 7, seg-41 wedge job): wedge-cycle escalation. A wedged
        // bot backs off to its segment centre, but the back-off only
        // retreats it -- it does not lift it. When the portal ahead
        // is a step-up (the next segment's floor rises and the
        // following portal's bottom edge sits above the bot's flight
        // height), the bot re-approaches at the same too-low height
        // and re-pins at the same spot, forever: wedge -> back-off
        // -> re-approach -> re-wedge. Flight 12 proved the cycle:
        // the bot pinned at (631.3, 46.9, 483.0) in seg 41, backed
        // off to (631.3, 46.6, 474.2) -- 1.6 m below the back-off
        // target's height (48.2) -- and re-pinned at the same spot,
        // because the back-off timed out (3.0 s) before the bot
        // climbed and the re-approach was at the same low height.
        // Track consecutive wedges at the same leg. On the 2nd wedge
        // at the same leg, lift the bot (a positional nudge) to the
        // crossing height so it clears the step. On the 3rd, stop
        // recovering and let the 12 s stall -> teleport backstop fire
        // (the teleport Jason kept). General rule: no hardcoded
        // segments or coordinates; the leg, the crossing height and
        // the ceiling clamp all come from the level data.
        private static int s_wedgeLegFrom = -1;
        private static int s_wedgeLegTo = -1;
        private static int s_wedgeCount;
        private static float s_wedgeLastTime;
        private static int s_wedgeGiveUpLegFrom = -1;
        private static int s_wedgeGiveUpLegTo = -1;
        private static float s_wedgeGiveUpUntil;
        private const float kWedgeCycleWindowSeconds = 60.0f;
        private const int kWedgeNudgeCount = 2;
        private const int kWedgeGiveUpCount = 3;
        private const float kWedgeGiveUpSeconds = 15.0f;

        // B-node chain stall request (Dec 7, 1252 stall): set by
        // NoProgressRecovery when the bot stalls in an outdoor
        // terrain segment. TryBNodeOutsideDestination honours it by
        // engaging the chain from inside terrain. The stock BFS
        // routes through a portal the bot cannot physically cross --
        // the 1252->1247 portal is blocked across its full width by
        // a ramp rising into the chunk-11 slab (y 67.5-68.0) -- so
        // the bot needs the chain's valley route around the
        // blockage, not another aim at the blocked portal. Cleared
        // when the engagement is attempted (the recovery re-requests
        // after its next window if the bot is still stuck) and in
        // ClearBNodeChain. Fail-open: no sidecar / no chain / no
        // join -> stock destination untouched.
        private static bool s_bnodeChainStallRequest;

        // ===== Outdoor Autopilot (Dec 9, replaces the Dec 5 chain +
        // Dec 9 beeline + Dec 8 hand-back) =====
        //
        // Hard binary OUTDOOR vs INDOOR mode switch. When the bot is
        // outdoors (its position segment is a proven outdoor terrain
        // cube) the Autopilot owns the destination outright:
        // it silences the RIDGE / DOORWAY / HoldPortalLine / stock-BFS
        // rules by returning from the prefix before any of them run,
        // and the DoPathFollow postfix re-asserts its aim last.
        // Release is ONLY deep inside a non-terrain indoor segment
        // (the funnel's commit segment), where it restores the saved
        // goal and runs a fresh CreatePathToSegment(goalSeg).
        // (Dec 10, Flight 20: "or -1 / outside all segments" was
        // removed from the gate above -- a bot in a gap between
        // indoor segments is also outside all segments, and that
        // false-engaged the Autopilot indoors. The gate now
        // requires a proven outdoor terrain cube; see
        // IsOutdoorTerrainCube.)
        //
        // The route is data-driven from the bnodes sidecar: the
        // clearance-validated live outdoor graph (every outdoor edge
        // SphereCast r=0.75 at level load; blocked edges pruned) plus
        // a mandatory 3-point Door-Mouth Funnel per handoff
        // (P_approach -> P_mouth -> P_commit). P_approach is the
        // outdoor neighbour of the mouth with the smallest D3 edge
        // cost whose leg to the mouth is SphereCast-clear; P_commit
        // is the indoor neighbour of the handoff's indoor node.
        // Arrival is pure radial (no global-chord IsPassed anywhere
        // in the outdoor path); steering is velocity-damped with
        // anti-overshoot (the verifier's exact formula).
        //
        // TeleportForward (GuidebotStuckReturn) is NOT touched by
        // this code and stays the safety net, exactly as Jason
        // decided Dec 7.
        private const float kApEdgeRadius = 0.75f;
        // Default SphereCast mask: all layers except 11
        // (ENEMY_MESH -- robot meshes, so the cast never hits
        // the bot's own collider).
        private const int kApDefaultMask = ~(1 << 11);
        // Static-geometry mask: LEVEL only (layer 14) -- the .sp
        // chunk MeshColliders the verifier swept. Used ONLY by
        // EnsureAutopilotData (edge validation + approach check)
        // so level-load funnel validation tests static geometry,
        // not prefab colliders (forcefields at the mouths, the
        // Swatter robot) that are temporary barriers, not walls.
        private const int kApStaticMask = 1 << 14;
        private const float kApDirectRadius = 0.90f;
        private const float kApLookaheadRadius = 0.95f;
        private const float kApJoinRadius = 0.75f;
        private const float kApLiftRadius = 0.55f;
        private const float kApLiftJoinRadius = 0.70f;
        private const float kApTightRadius = 0.45f;
        private const float kApAimDist = 10.0f;
        private const float kApReachEnRoute = 2.5f;
        private const float kApReachApproach = 1.8f;
        private const float kApReachMouth = 1.5f;
        private const float kApReachCommit = 1.0f;
        private const float kApWallRadius = 1.3f;
        private const float kApWallProbe = 1.6f;
        private const float kApReplanSeconds = 2.5f;
        private const int kApMaxReplans = 3;
        private const float kApLiftHeight = 5.0f;
        private const float kApLiftCeiling = 65.0f;

        // One derived funnel per sidecar handoff.
        private class AutopilotFunnel
        {
            public string Name;
            public string ApproachKey;
            public Vector3 ApproachPos;
            public Vector3 MouthPos;
            public Vector3 CommitPos;
            public int CommitSeg = -1;
            public int TerrainSlot = -1;
            public bool DynamicGating;
            public string BlockerKind;
            public Vector3 BlockerPos;
        }

        private class AutopilotEdge
        {
            public string To;
            public float Dist;
        }

        private static bool s_apEngaged;
        // Dec 22 L2 hang guard: bounded Autopilot engage retries.
        private static float s_apNextEngageAttempt;
        private static int s_apEngageFailCount;
        private static bool s_apOutdoorTargetActive;
        private static Vector3 s_apOutdoorTargetPos;
        private static bool s_apReturningToPlayer;
        private static string s_apLevel;
        private static List<AutopilotFunnel> s_apFunnels;
        private static Dictionary<string, List<AutopilotEdge>> s_apClearAdj;
        // Precomputed outdoor-terrain segment set (Dec 10, Flight 20):
        // IsOutdoorTerrainCube is a HashSet lookup at gate time, not a
        // per-frame scan. Built once per level by
        // ComputeOutdoorTerrainSegs; null until built. The level key
        // is the sidecar graph's Level (the same key
        // EnsureAutopilotData uses for s_apLevel).
        private static HashSet<int> s_apOutdoorTerrainSegs;
        private static string s_apOutdoorTerrainLevel;
        private static Vector3[] s_apRoute;
        private static int s_apRouteIndex;
        private static int s_apFunnelIndex;
        private static int s_apCommitSeg = -1;
        private static string s_apFunnelName;
        private static AIGuidebotSubmodeType s_apSavedSubmode = AIGuidebotSubmodeType.NONE;
        private static int s_apSavedGoalSeg = -1;
        private static int s_apSavedSpecialGoalSeg = -1;
        private static bool s_apSavedValid;
        private static Vector3 s_apLastProgressPos;
        private static float s_apLastProgressTime;
        private static int s_apReplanCount;
        private static Vector3 s_apLastDest;
        private static bool s_apHaveLastDest;

        // SphereCast clearance test along a straight leg. Mirrors
        // the verifier's sphere_sweep_clear: a continuous PhysX
        // SphereCast (which ignores colliders the sphere starts
        // inside, matching the verifier's skip_start). The 3-arg
        // form uses kApDefaultMask (all layers except 11, the
        // robot layer, so the cast never hits the bot's own
        // collider) and is what every in-flight steering call
        // uses. The 4-arg form takes an explicit mask; only
        // EnsureAutopilotData passes kApStaticMask (LEVEL only)
        // so level-load funnel validation tests static geometry.
        static bool IsSphereCastClear(Vector3 from, Vector3 to, float radius)
        {
            return IsSphereCastClear(from, to, radius, kApDefaultMask);
        }

        static bool IsSphereCastClear(Vector3 from, Vector3 to, float radius, int layerMask)
        {
            try
            {
                Vector3 delta = to - from;
                float dist = delta.magnitude;
                if (dist < 1e-4f)
                    return true;
                RaycastHit hit;
                return !Physics.SphereCast(from, radius, delta / dist,
                    out hit, dist, layerMask);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Forcefield-aware indoor BFS distance (mirrors
        // Pathfinding_FindShortestPath_ForcefieldAware.IsIndoorReachable
        // but returns the path distance, -1 when unreachable).
        // Used ONLY for door selection: pick the funnel whose commit
        // segment has the shortest OPEN indoor path to the goal.
        internal static float IndoorBfsDistance(int fromSeg, int toSeg)
        {
            return IndoorBfsDistance(fromSeg, toSeg, true);
        }

        // Terrain cubes are ALWAYS blocked here (outdoor travel is
        // the Autopilot/nav graph, never segment BFS through terrain
        // cubes -- Dec 22 L3: BFS 4804->3552 routed up through
        // terrain cubes 4805/4806 and wedged on the ceiling).
        // blockForcefields=false is the marginal tier: route exists
        // but crosses an active forcefield, so the bot leads to the
        // forcefield mouth instead of staying put.
        internal static float IndoorBfsDistance(int fromSeg, int toSeg,
            bool blockForcefields)
        {
            if (fromSeg < 0 || toSeg < 0)
                return -1f;
            if (fromSeg == toSeg)
                return 0f;
            // Dec 22 L2 hang guard: indoor BFS to/from a terrain
            // cube is never a valid indoor route (outdoor travel is
            // the Autopilot). Fail fast instead of searching the
            // whole indoor graph for an outdoor goal segment.
            if (IsTerrainCube(fromSeg) || IsTerrainCube(toSeg))
            {
                if (LevelSessionCore.ShouldLog(
                        "guidebot-indoor-bfs-terrain", Time.time, 5f))
                    Debug.Log("[GuidebotSteering] HANG GUARD: " +
                        "terrain endpoint -- indoor BFS skipped (" +
                        fromSeg + " -> " + toSeg + ")");
                return -1f;
            }
            List<int> flipped = null;
            List<PathfindingType> orig = null;
            try
            {
                LevelData ld = GameManager.m_level_data;
                List<int> blocked = blockForcefields
                    ? new List<int>(
                        Pathfinding_FindShortestPath_ForcefieldAware.ActiveForcefieldSegments())
                    : new List<int>();
                if (ld != null && ld.Segments != null)
                {
                    for (int i = 0; i < ld.Segments.Length; i++)
                    {
                        if (IsTerrainCube(i))
                            blocked.Add(i);
                    }
                }
                Pathfinding_FindShortestPath_ForcefieldAware.BlockForcefieldSegments(
                    blocked, fromSeg, toSeg, out flipped, out orig);
                Pathfinding_FindShortestPath_ForcefieldAware.s_ffPass2Guard = true;
                try
                {
                    int len;
                    float dist;
                    bool ok = Pathfinding.FindShortestPath(fromSeg, toSeg, -1, 9999f, null,
                        out len, out dist, true);
                    return ok ? dist : -1f;
                }
                finally { Pathfinding_FindShortestPath_ForcefieldAware.s_ffPass2Guard = false; }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] IndoorBfsDistance failed: " + ex.ToString());
                return -1f;
            }
            finally
            {
                Pathfinding_FindShortestPath_ForcefieldAware.RestoreForcefieldSegments(flipped, orig);
            }
        }

        // (Re)build the per-level Autopilot data: validate every
        // outdoor edge with a SphereCast (r=0.75) and derive one
        // funnel per sidecar handoff. A handoff whose approach leg
        // is blocked is dropped (its doorway is not offered) --
        // the exit handoff drops this way on this level because its
        // only outdoor neighbour (103:22) sits in the Chunk-11 slab.
        static bool EnsureAutopilotData(GuidebotBnodes.BNodeGraph graph, LevelData ld)
        {
            try
            {
                string level = (graph == null) ? null : graph.Level;
                if (level == null || graph == null || ld == null)
                    return false;
                if (level == s_apLevel && s_apFunnels != null && s_apClearAdj != null)
                    return true;
                s_apLevel = level;
                s_apFunnels = new List<AutopilotFunnel>();
                s_apClearAdj = new Dictionary<string, List<AutopilotEdge>>();

                // Validate every outdoor edge (both ends in an
                // outdoor room). Blocked edges are pruned; the
                // Dijkstra below only ever sees clear edges.
                int pruned = 0;
                int kept = 0;
                if (graph.OutsideNodes == null)
                    GuidebotBnodes.EnsureOutsideNodes(graph);
                if (graph.OutsideNodes == null)
                {
                    Debug.Log("[GuidebotAutopilot] outside-node set unavailable -- cannot validate edges");
                    return false;
                }
                foreach (KeyValuePair<string, Vector3> kv in graph.Nodes)
                {
                    string u = kv.Key;
                    if (graph.OutsideNodes != null && !graph.OutsideNodes.Contains(u))
                        continue;
                    List<GuidebotBnodes.BNodeEdge> edges;
                    if (!graph.Edges.TryGetValue(u, out edges) || edges == null)
                        continue;
                    foreach (GuidebotBnodes.BNodeEdge e in edges)
                    {
                        string v = e.To;
                        if (graph.OutsideNodes != null && !graph.OutsideNodes.Contains(v))
                            continue;
                        Vector3 pv;
                        if (!graph.Nodes.TryGetValue(v, out pv))
                            continue;
                        float d = Vector3.Distance(kv.Value, pv);
                        if (IsSphereCastClear(kv.Value, pv, kApEdgeRadius, kApStaticMask))
                        {
                            List<AutopilotEdge> adj;
                            if (!s_apClearAdj.TryGetValue(u, out adj))
                            {
                                adj = new List<AutopilotEdge>();
                                s_apClearAdj[u] = adj;
                            }
                            adj.Add(new AutopilotEdge { To = v, Dist = d });
                            kept++;
                        }
                        else
                        {
                            pruned++;
                        }
                    }
                }

                // Derive one funnel per handoff.
                foreach (GuidebotBnodes.BNodeHandoff h in graph.Handoffs)
                {
                    Vector3 mouthPos, indoorPos;
                    if (!graph.Nodes.TryGetValue(h.OutdoorKey, out mouthPos) ||
                        !graph.Nodes.TryGetValue(h.IndoorKey, out indoorPos))
                        continue;
                    // P_commit: prefer precomputed sidecar nav commit_seg/commit_pos
                    // when available (universal L1-L15 sidecar.nav); fall back
                    // to indoor neighbour search for legacy bnodes.json.
                    string commitKey = h.IndoorKey;
                    Vector3 commitPos = indoorPos;
                    int commitSeg = h.CommitSeg;
                    if (h.HasCommitPos && commitSeg >= 0 && !IsTerrainCube(commitSeg))
                    {
                        commitPos = h.CommitPos;
                    }
                    else
                    {
                        commitKey = null;
                        List<GuidebotBnodes.BNodeEdge> inEdges;
                        if (graph.Edges.TryGetValue(h.IndoorKey, out inEdges) && inEdges != null)
                        {
                            foreach (GuidebotBnodes.BNodeEdge e in inEdges)
                            {
                                if (e.To == h.OutdoorKey)
                                    continue;
                                int room;
                                if (graph.NodeRooms.TryGetValue(e.To, out room) &&
                                    graph.OutdoorRooms != null && graph.OutdoorRooms.Contains(room))
                                    continue;
                                commitKey = e.To;
                                break;
                            }
                        }
                        if (commitKey == null)
                        {
                            Debug.Log("[GuidebotAutopilot] handoff " + h.Name +
                                ": no indoor commit neighbour for " + h.IndoorKey + " -- dropped");
                            continue;
                        }
                        if (!graph.Nodes.TryGetValue(commitKey, out commitPos))
                            continue;
                        commitSeg = -1;
                        try { commitSeg = ld.FindSegmentContainingWorldPosition(commitPos); }
                        catch (Exception ex) { Debug.Log("[GuidebotAutopilot] commitSeg lookup failed: " + ex.Message); }
                        if (commitSeg < 0 || IsTerrainCube(commitSeg))
                        {
                            Debug.Log("[GuidebotAutopilot] handoff " + h.Name +
                                ": commit " + commitKey + " is not in an indoor segment -- dropped");
                            continue;
                        }
                    }
                    // P_approach: the outdoor neighbour of the mouth
                    // with the smallest D3 edge cost whose leg to the
                    // mouth is SphereCast-clear (fall back to lowest-cost
                    // outdoor neighbour on dynamically gated mouths so
                    // temporary barriers never permanently prune a doorway).
                    string approachKey = null;
                    Vector3 approachPos = Vector3.zero;
                    int bestCost = int.MaxValue;
                    List<GuidebotBnodes.BNodeEdge> outEdges;
                    if (graph.Edges.TryGetValue(h.OutdoorKey, out outEdges) && outEdges != null)
                    {
                        // Smallest cost first: sort a copy by cost.
                        List<GuidebotBnodes.BNodeEdge> sorted =
                            new List<GuidebotBnodes.BNodeEdge>(outEdges);
                        sorted.Sort(delegate (GuidebotBnodes.BNodeEdge a, GuidebotBnodes.BNodeEdge b)
                        {
                            return a.Cost.CompareTo(b.Cost);
                        });
                        foreach (GuidebotBnodes.BNodeEdge e in sorted)
                        {
                            int room;
                            if (!graph.NodeRooms.TryGetValue(e.To, out room) ||
                                graph.OutdoorRooms == null || !graph.OutdoorRooms.Contains(room))
                                continue;
                            Vector3 cand;
                            if (!graph.Nodes.TryGetValue(e.To, out cand))
                                continue;
                            if (!IsSphereCastClear(cand, mouthPos, kApEdgeRadius, kApStaticMask))
                                continue;
                            approachKey = e.To;
                            approachPos = cand;
                            bestCost = e.Cost;
                            break;
                        }
                        if (approachKey == null && h.DynamicGating)
                        {
                            foreach (GuidebotBnodes.BNodeEdge e in sorted)
                            {
                                int room;
                                if (!graph.NodeRooms.TryGetValue(e.To, out room) ||
                                    graph.OutdoorRooms == null || !graph.OutdoorRooms.Contains(room))
                                    continue;
                                Vector3 cand;
                                if (!graph.Nodes.TryGetValue(e.To, out cand))
                                    continue;
                                approachKey = e.To;
                                approachPos = cand;
                                bestCost = e.Cost;
                                break;
                            }
                        }
                    }
                    if (approachKey == null)
                    {
                        Debug.Log("[GuidebotAutopilot] handoff " + h.Name +
                            ": no clear approach neighbour for mouth " + h.OutdoorKey + " -- dropped");
                        continue;
                    }
                    s_apFunnels.Add(new AutopilotFunnel
                    {
                        Name = h.Name,
                        ApproachKey = approachKey,
                        ApproachPos = approachPos,
                        MouthPos = mouthPos,
                        CommitPos = commitPos,
                        CommitSeg = commitSeg,
                        TerrainSlot = h.TerrainSlot,
                        DynamicGating = h.DynamicGating,
                        BlockerKind = h.BlockerKind,
                        BlockerPos = h.BlockerPos,
                    });
                    Debug.Log("[GuidebotAutopilot] funnel " + h.Name + ": approach " + approachKey +
                        " (cost " + bestCost + ") mouth " + h.OutdoorKey + " commit " + commitKey +
                        " seg " + commitSeg + (h.DynamicGating ? " [dynamic:" + (h.BlockerKind ?? "?") + "]" : ""));
                }
                Debug.Log("[GuidebotAutopilot] level " + level + ": outdoor edges kept " + kept +
                    " pruned " + pruned + ", funnels " + s_apFunnels.Count);
                return s_apFunnels.Count > 0 || (graph.OutsideNodes != null && graph.OutsideNodes.Count > 0);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] EnsureAutopilotData failed: " + ex.ToString());
                return false;
            }
        }

        // Reverse Dijkstra: distance from every outdoor node TO
        // goalKey, computed ONCE (Dec 22 L2 hang guard: the old
        // PickJoinChain ran a full Dijkstra per candidate entry
        // node and retried every frame on failure). Bounded by
        // node count; NaN/negative edges skipped; guard trips log
        // loud and return what was computed (fail-open park).
        static Dictionary<string, float> DijkstraOutdoorDistancesTo(
            string goalKey)
        {
            var dist = new Dictionary<string, float>();
            try
            {
                if (s_apClearAdj == null || goalKey == null)
                    return dist;
                // Reverse adjacency (edges are directed).
                var rev = new Dictionary<string, List<AutopilotEdge>>();
                foreach (KeyValuePair<string, List<AutopilotEdge>> kv
                         in s_apClearAdj)
                {
                    if (kv.Value == null) continue;
                    foreach (AutopilotEdge e in kv.Value)
                    {
                        if (e == null || e.To == null ||
                            float.IsNaN(e.Dist) || e.Dist < 0f)
                            continue;
                        List<AutopilotEdge> lst;
                        if (!rev.TryGetValue(e.To, out lst))
                        {
                            lst = new List<AutopilotEdge>();
                            rev[e.To] = lst;
                        }
                        lst.Add(new AutopilotEdge
                            { To = kv.Key, Dist = e.Dist });
                    }
                }
                var visited = new HashSet<string>();
                dist[goalKey] = 0f;
                int kDijkstraGuard = rev.Count + s_apClearAdj.Count + 16;
                int iter = 0;
                while (true)
                {
                    if (++iter > kDijkstraGuard)
                    {
                        Debug.Log("[GuidebotAutopilot] HANG GUARD: " +
                            "reverse Dijkstra iteration cap " +
                            kDijkstraGuard + " tripped for goal " +
                            goalKey);
                        break;
                    }
                    string u = null;
                    float best = float.MaxValue;
                    foreach (KeyValuePair<string, float> kv in dist)
                    {
                        if (!visited.Contains(kv.Key) && kv.Value < best)
                        {
                            best = kv.Value;
                            u = kv.Key;
                        }
                    }
                    if (u == null)
                        break;
                    visited.Add(u);
                    List<AutopilotEdge> edges;
                    if (!rev.TryGetValue(u, out edges) || edges == null)
                        continue;
                    foreach (AutopilotEdge e in edges)
                    {
                        if (e == null || e.To == null ||
                            float.IsNaN(e.Dist) || e.Dist < 0f)
                            continue;
                        float nd = dist[u] + e.Dist;
                        float cur;
                        if (!dist.TryGetValue(e.To, out cur) || nd < cur)
                            dist[e.To] = nd;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] DijkstraOutdoorDistancesTo failed: " +
                    ex.Message);
            }
            return dist;
        }

        // Dijkstra over the clearance-validated outdoor graph.
        // Returns the node-key path start -> goal inclusive, or null.
        static List<string> DijkstraOutdoor(string startKey, string goalKey)
        {
            try
            {
                if (s_apClearAdj == null || startKey == null || goalKey == null)
                    return null;
                var dist = new Dictionary<string, float>();
                var prev = new Dictionary<string, string>();
                var visited = new HashSet<string>();
                dist[startKey] = 0f;
                int kDijkstraGuard = s_apClearAdj.Count + 16;
                int iter = 0;
                while (true)
                {
                    if (++iter > kDijkstraGuard)
                    {
                        Debug.Log("[GuidebotAutopilot] HANG GUARD: " +
                            "DijkstraOutdoor iteration cap " +
                            kDijkstraGuard + " tripped (" + startKey +
                            " -> " + goalKey + ")");
                        return null;
                    }
                    string u = null;
                    float best = float.MaxValue;
                    foreach (KeyValuePair<string, float> kv in dist)
                    {
                        if (!visited.Contains(kv.Key) && kv.Value < best)
                        {
                            best = kv.Value;
                            u = kv.Key;
                        }
                    }
                    if (u == null)
                        break;
                    if (u == goalKey)
                        break;
                    visited.Add(u);
                    List<AutopilotEdge> edges;
                    if (!s_apClearAdj.TryGetValue(u, out edges) || edges == null)
                        continue;
                    foreach (AutopilotEdge e in edges)
                    {
                        float nd = dist[u] + e.Dist;
                        float cur;
                        if (!dist.TryGetValue(e.To, out cur) || nd < cur)
                        {
                            dist[e.To] = nd;
                            prev[e.To] = u;
                        }
                    }
                }
                if (!dist.ContainsKey(goalKey))
                    return null;
                var path = new List<string>();
                string cur2 = goalKey;
                var prevSeen = new HashSet<string>();
                while (cur2 != null)
                {
                    if (!prevSeen.Add(cur2) ||
                        prevSeen.Count > s_apClearAdj.Count + 16)
                    {
                        Debug.Log("[GuidebotAutopilot] HANG GUARD: " +
                            "DijkstraOutdoor prev-chain cycle at " +
                            cur2 + " (" + startKey + " -> " +
                            goalKey + ") -- no route");
                        return null;
                    }
                    path.Add(cur2);
                    string p;
                    prev.TryGetValue(cur2, out p);
                    cur2 = p;
                }
                path.Reverse();
                return path;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] DijkstraOutdoor failed: " + ex.ToString());
                return null;
            }
        }

        // Pick the best entry node for a join: among outdoor nodes
        // (nearest first), the one minimising
        // dist(origin, node) + Dijkstra(node -> approach) whose leg
        // from origin is SphereCast-clear at the given radius.
        // Returns the Dijkstra chain (node keys, entry .. approach)
        // or null. Mirrors the verifier's pick_best exactly.
        static List<string> PickJoinChain(Vector3 origin, string approachKey,
            float radius, GuidebotBnodes.BNodeGraph graph)
        {
            try
            {
                if (graph == null || graph.OutsideNodes == null)
                    return null;
                var cands = new List<KeyValuePair<float, string>>();
                foreach (string k in graph.OutsideNodes)
                {
                    Vector3 p;
                    if (!graph.Nodes.TryGetValue(k, out p))
                        continue;
                    cands.Add(new KeyValuePair<float, string>(Vector3.Distance(origin, p), k));
                }
                cands.Sort(delegate (KeyValuePair<float, string> a, KeyValuePair<float, string> b)
                {
                    return a.Key.CompareTo(b.Key);
                });
                // Dec 22 L2 hang guard: ONE reverse Dijkstra from
                // the approach node prices every candidate entry;
                // the old code ran a full Dijkstra per candidate.
                Dictionary<string, float> distToGoal =
                    DijkstraOutdoorDistancesTo(approachKey);
                float bestCost = float.MaxValue;
                string bestEntry = null;
                foreach (KeyValuePair<float, string> cand in cands)
                {
                    if (cand.Key > bestCost)
                        break;
                    float graphDist;
                    if (!distToGoal.TryGetValue(cand.Value, out graphDist))
                        continue;
                    float total = cand.Key + graphDist;
                    if (total >= bestCost)
                        continue;
                    Vector3 nodePos;
                    if (!graph.Nodes.TryGetValue(cand.Value, out nodePos))
                        continue;
                    if (!IsSphereCastClear(origin, nodePos, radius))
                        continue;
                    bestCost = total;
                    bestEntry = cand.Value;
                }
                if (bestEntry == null)
                    return null;
                return DijkstraOutdoor(bestEntry, approachKey);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] PickJoinChain failed: " + ex.ToString());
                return null;
            }
        }

        // Build the route for a funnel from the bot's position:
        // direct SphereCast to P_approach, else a tiered join
        // (clear join -> +5 m lift -> tight join -> nearest
        // reachable fallback). Never returns NO_PATH while the
        // outdoor graph is connected. Sets s_apRoute /
        // s_apFunnelIndex (index of P_approach in the route).
        static bool PlanAutopilotRoute(Vector3 botPos, string funnelName,
            GuidebotBnodes.BNodeGraph graph)
        {
            try
            {
                AutopilotFunnel f = null;
                if (s_apFunnels != null)
                {
                    foreach (AutopilotFunnel x in s_apFunnels)
                    {
                        if (x.Name == funnelName) { f = x; break; }
                    }
                }
                if (f == null || graph == null)
                    return false;
                // Tier 1: direct to P_approach (r=0.90). Never skip
                // P_approach -- the direct leg ends AT it.
                if (IsSphereCastClear(botPos, f.ApproachPos, kApDirectRadius))
                {
                    s_apRoute = new Vector3[] { f.ApproachPos, f.MouthPos, f.CommitPos };
                    s_apFunnelIndex = 0;
                    s_apCommitSeg = f.CommitSeg;
                    s_apFunnelName = f.Name;
                    return true;
                }
                // Tier 2: clear join (r=0.75).
                List<string> chain = PickJoinChain(botPos, f.ApproachKey, kApJoinRadius, graph);
                var prefix = new List<Vector3>();
                if (chain == null)
                {
                    // Tier 2b: climb 5 m to crest a local parapet.
                    Vector3 liftPt = new Vector3(botPos.x,
                        Mathf.Min(kApLiftCeiling, botPos.y + kApLiftHeight), botPos.z);
                    if (IsSphereCastClear(botPos, liftPt, kApLiftRadius))
                    {
                        chain = PickJoinChain(liftPt, f.ApproachKey, kApLiftJoinRadius, graph);
                        if (chain != null)
                            prefix.Add(liftPt);
                    }
                }
                if (chain == null)
                {
                    // Tier 3: tight join (r=0.45).
                    chain = PickJoinChain(botPos, f.ApproachKey, kApTightRadius, graph);
                }
                if (chain == null && graph.OutsideNodes != null)
                {
                    // Fallback: nearest reachable outdoor node, no
                    // clearance requirement on the join leg.
                    var cands = new List<KeyValuePair<float, string>>();
                    foreach (string k in graph.OutsideNodes)
                    {
                        Vector3 p;
                        if (graph.Nodes.TryGetValue(k, out p))
                            cands.Add(new KeyValuePair<float, string>(Vector3.Distance(botPos, p), k));
                    }
                    cands.Sort(delegate (KeyValuePair<float, string> a, KeyValuePair<float, string> b)
                    {
                        return a.Key.CompareTo(b.Key);
                    });
                    Dictionary<string, float> distToGoal =
                        DijkstraOutdoorDistancesTo(f.ApproachKey);
                    foreach (KeyValuePair<float, string> cand in cands)
                    {
                        if (!distToGoal.ContainsKey(cand.Value))
                            continue;
                        chain = DijkstraOutdoor(cand.Value, f.ApproachKey);
                        if (chain != null)
                            break;
                    }
                }
                if (chain == null)
                    return false;
                var wps = new List<Vector3>(prefix);
                foreach (string k in chain)
                {
                    Vector3 p;
                    if (graph.Nodes.TryGetValue(k, out p))
                        wps.Add(p);
                }
                // The chain's last node IS P_approach (the Dijkstra
                // goal), so the funnel index is the last chain node.
                s_apFunnelIndex = wps.Count - 1;
                wps.Add(f.MouthPos);
                wps.Add(f.CommitPos);
                s_apRoute = wps.ToArray();
                s_apCommitSeg = f.CommitSeg;
                s_apFunnelName = f.Name;
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] PlanAutopilotRoute failed: " + ex.ToString());
                return false;
            }
        }

        static bool IsFunnelBlockerClosed(AutopilotFunnel f)
        {
            if (f == null || !f.DynamicGating || string.IsNullOrEmpty(f.BlockerKind))
                return false;
            var bref = new D3Sidecar.NavBlockerRefRecord
            {
                Kind = f.BlockerKind,
                Pos = f.BlockerPos,
            };
            return GuidebotGoalRouter.IsBlockerCurrentlyClosed(bref);
        }

        // Outdoor->Outdoor / Outdoor->Player route planner (Dec 21 2026):
        // routes from botPos over the clearance-validated outdoor BNodeGraph
        // to the outdoor node nearest targetPos, then finishes directly at
        // targetPos (enables L2 Perimeter Turrets, L2 Rescue Shuttle, L3 LT,
        // L9 Covert, L13 Aft Matcen, and outdoor player double-back).
        static bool PlanAutopilotOutdoorPointRoute(Vector3 botPos, Vector3 targetPos,
            GuidebotBnodes.BNodeGraph graph, string label)
        {
            try
            {
                if (graph == null)
                    return false;
                if (IsSphereCastClear(botPos, targetPos, kApDirectRadius))
                {
                    s_apRoute = new Vector3[] { targetPos };
                    s_apFunnelIndex = 0;
                    s_apCommitSeg = -1;
                    s_apFunnelName = label;
                    s_apOutdoorTargetActive = true;
                    s_apOutdoorTargetPos = targetPos;
                    return true;
                }
                if (graph.OutsideNodes == null || graph.OutsideNodes.Count == 0)
                    return false;
                string bestGoalKey = null;
                float bestGoalD = float.MaxValue;
                foreach (string k in graph.OutsideNodes)
                {
                    Vector3 p;
                    if (!graph.Nodes.TryGetValue(k, out p))
                        continue;
                    float d = Vector3.Distance(p, targetPos);
                    if (d < bestGoalD)
                    {
                        bestGoalD = d;
                        bestGoalKey = k;
                    }
                }
                if (bestGoalKey == null)
                    return false;
                List<string> chain = PickJoinChain(botPos, bestGoalKey, kApJoinRadius, graph);
                if (chain == null)
                    chain = PickJoinChain(botPos, bestGoalKey, kApTightRadius, graph);
                var wps = new List<Vector3>();
                if (chain != null)
                {
                    foreach (string k in chain)
                    {
                        Vector3 p;
                        if (graph.Nodes.TryGetValue(k, out p))
                            wps.Add(p);
                    }
                }
                wps.Add(targetPos);
                s_apRoute = wps.ToArray();
                s_apFunnelIndex = s_apRoute.Length - 1;
                s_apCommitSeg = -1;
                s_apFunnelName = label;
                s_apOutdoorTargetActive = true;
                s_apOutdoorTargetPos = targetPos;
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] PlanAutopilotOutdoorPointRoute failed: " + ex.Message);
                return false;
            }
        }

        // Door selection: the funnel whose commit segment has the
        // shortest OPEN forcefield-aware indoor BFS path to the goal,
        // skipping dynamically blocked handoffs (closed forcefield / locked
        // iris) unless no open funnel exists.
        static AutopilotFunnel SelectAutopilotFunnel(int goalSeg)
        {
            try
            {
                if (s_apFunnels == null || goalSeg < 0)
                    return null;
                AutopilotFunnel bestOpen = null;
                float bestOpenDist = float.MaxValue;
                AutopilotFunnel bestAny = null;
                float bestAnyDist = float.MaxValue;
                AutopilotFunnel bestMarginal = null;
                float bestMarginalDist = float.MaxValue;
                foreach (AutopilotFunnel f in s_apFunnels)
                {
                    float d = IndoorBfsDistance(f.CommitSeg, goalSeg);
                    if (d >= 0f)
                    {
                        if (d < bestAnyDist)
                        {
                            bestAnyDist = d;
                            bestAny = f;
                        }
                        if (!IsFunnelBlockerClosed(f) && d < bestOpenDist)
                        {
                            bestOpenDist = d;
                            bestOpen = f;
                        }
                        continue;
                    }
                    // Marginal tier (Dec 22): commit reaches the goal
                    // only through an active forcefield. Still offer
                    // the funnel -- the bot leads to the forcefield
                    // mouth (D3 behaviour) instead of no route at all.
                    float dm = IndoorBfsDistance(f.CommitSeg, goalSeg, false);
                    if (dm >= 0f && dm < bestMarginalDist)
                    {
                        bestMarginalDist = dm;
                        bestMarginal = f;
                    }
                }
                return bestOpen ?? bestAny ?? bestMarginal;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] SelectAutopilotFunnel failed: " + ex.ToString());
                return null;
            }
        }

        static void NoteEngageFailure(string why, float t0)
        {
            s_apEngageFailCount++;
            float nowT = 0f;
            try { nowT = (float)GameplayManager.m_game_time; }
            catch (Exception) { }
            // Back off 1 s, doubling to an 8 s cap: fail-open park /
            // stock steering owns the bot meanwhile, never a hang.
            float backoff = Mathf.Min(8f,
                1f * (1 << Mathf.Min(3, s_apEngageFailCount - 1)));
            s_apNextEngageAttempt = nowT + backoff;
            float ms = (Time.realtimeSinceStartup - t0) * 1000f;
            Debug.Log("[GuidebotAutopilot] HANG GUARD: engage failed (" +
                why + ") attempt " + s_apEngageFailCount +
                ", engage elapsed " + ms.ToString("F0") +
                " ms, next attempt in " + backoff + " s");
        }

        static void NoteEngageSuccess(float t0)
        {
            s_apEngageFailCount = 0;
            s_apNextEngageAttempt = 0f;
            float ms = (Time.realtimeSinceStartup - t0) * 1000f;
            if (ms > 100f)
                Debug.Log("[GuidebotAutopilot] engage elapsed " +
                    ms.ToString("F0") + " ms (slow engage)");
        }

        // Engage the Autopilot: supports (a) Outdoor -> Player double-back,
        // (b) Outdoor -> Outdoor D3 objectives (L2 turrets/shuttle, L3 LT,
        // L9 ship, L13 aft matcen), and (c) Outdoor -> Indoor funnel entry.
        static bool TryEngageAutopilot(Robot bot, int botSeg, Vector3 botPos)
        {
            float engageT0 = Time.realtimeSinceStartup;
            try
            {
                if (bot == null || s_apEngaged)
                    return false;
                // Dec 22 L2 hang guard: bounded replan. A failed
                // engage must not re-run graph load / edge
                // validation / route planning every FixedUpdate.
                float nowT = (float)GameplayManager.m_game_time;
                if (nowT < s_apNextEngageAttempt)
                    return false;
                GuidebotBnodes.BNodeGraph graph = GuidebotBnodes.GetGraph();
                LevelData ld = GameManager.m_level_data;
                if (graph == null || ld == null)
                    return false;
                if (!EnsureAutopilotData(graph, ld))
                {
                    NoteEngageFailure("EnsureAutopilotData", engageT0);
                    return false;
                }

                s_apOutdoorTargetActive = false;
                s_apReturningToPlayer = false;

                // Mode 1: Outdoor -> Player double-back
                if (GuidebotGoalRouter.IsReturningToPlayer && GameManager.m_player_ship != null)
                {
                    Vector3 pPos = GameManager.m_player_ship.transform.position;
                    int pSeg = GameManager.m_player_ship.SegmentIndex;
                    if (pSeg < 0 || IsOutdoorTerrainCube(pSeg))
                    {
                        if (PlanAutopilotOutdoorPointRoute(botPos, pPos, graph, "outdoor_to_player"))
                        {
                            s_apReturningToPlayer = true;
                            s_apSavedSubmode = Robot.AI_guidebot_submode;
                            s_apSavedGoalSeg = Robot.m_guidebot_goal_segment;
                            s_apSavedSpecialGoalSeg = Robot.m_guidebot_special_goal_segment;
                            s_apSavedValid = true;
                            s_apRouteIndex = 0;
                            s_apReplanCount = 0;
                            s_apLastProgressPos = botPos;
                            s_apLastProgressTime = (float)GameplayManager.m_game_time;
                            s_apEngaged = true;
                            RefreshDeactivateTimer();
                            NoteEngageSuccess(engageT0);
                            NoteEngageSuccess(engageT0);
                            NoteEngageSuccess(engageT0);
                Debug.Log("[GuidebotAutopilot] ENGAGED outdoor_to_player route " +
                                s_apRoute.Length + " wps from botSeg " + botSeg);
                            return true;
                        }
                    }
                }

                // Mode 2: Outdoor -> Outdoor D3 objective
                if (GuidebotGoalRouter.IsActive &&
                    GuidebotGoalRouter.ActiveTargetIsOutdoor &&
                    !GuidebotGoalRouter.IsReturningToPlayer)
                {
                    Vector3 tPos = GuidebotGoalRouter.ActiveTargetPos;
                    if (PlanAutopilotOutdoorPointRoute(botPos, tPos, graph, "outdoor_goal_" + GuidebotGoalRouter.ActiveGoalIndex))
                    {
                        s_apSavedSubmode = Robot.AI_guidebot_submode;
                        s_apSavedGoalSeg = Robot.m_guidebot_goal_segment;
                        s_apSavedSpecialGoalSeg = Robot.m_guidebot_special_goal_segment;
                        s_apSavedValid = true;
                        s_apRouteIndex = 0;
                        s_apReplanCount = 0;
                        s_apLastProgressPos = botPos;
                        s_apLastProgressTime = (float)GameplayManager.m_game_time;
                        s_apEngaged = true;
                        RefreshDeactivateTimer();
                        Debug.Log("[GuidebotAutopilot] ENGAGED outdoor_goal_" +
                            GuidebotGoalRouter.ActiveGoalIndex + " target " + tPos +
                            " route " + s_apRoute.Length + " wps from botSeg " + botSeg);
                        return true;
                    }
                }

                // Mode 3: Outdoor -> Indoor funnel entry (L1 + L2-L15).
                // When the goal router owns the target, its final
                // target segment is the goal -- m_guidebot_goal_segment
                // may hold a staging/exit commit segment (Dec 22).
                int goalSeg = GuidebotGoalRouter.IsActive &&
                        !GuidebotGoalRouter.ActiveTargetIsOutdoor
                    ? GuidebotGoalRouter.ActiveTargetSeg
                    : Robot.m_guidebot_goal_segment;
                if (goalSeg < 0)
                    goalSeg = Robot.m_guidebot_special_goal_segment;
                if (goalSeg < 0)
                {
                    NoteEngageFailure("no goal segment", engageT0);
                    return false;
                }
                AutopilotFunnel f = SelectAutopilotFunnel(goalSeg);
                if (f == null)
                {
                    NoteEngageFailure("no funnel for goal " + goalSeg, engageT0);
                    return false;
                }
                if (!PlanAutopilotRoute(botPos, f.Name, graph))
                {
                    NoteEngageFailure("PlanAutopilotRoute " + f.Name, engageT0);
                    return false;
                }
                s_apSavedSubmode = Robot.AI_guidebot_submode;
                s_apSavedGoalSeg = Robot.m_guidebot_goal_segment;
                s_apSavedSpecialGoalSeg = Robot.m_guidebot_special_goal_segment;
                s_apSavedValid = true;
                s_apRouteIndex = 0;
                s_apReplanCount = 0;
                s_apLastProgressPos = botPos;
                s_apLastProgressTime = (float)GameplayManager.m_game_time;
                s_apEngaged = true;
                RefreshDeactivateTimer();
                Debug.Log("[GuidebotAutopilot] ENGAGED funnel " + f.Name + " goal " + goalSeg +
                    " route " + s_apRoute.Length + " wps funnelIdx " + s_apFunnelIndex +
                    " commitSeg " + s_apCommitSeg + " from botSeg " + botSeg);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] TryEngageAutopilot failed: " + ex.ToString());
                NoteEngageFailure("exception", engageT0);
                return false;
            }
        }

        // Release: restore the saved objective and run a fresh
        // indoor path to the goal. Called ONLY once the bot is deep
        // inside the commit segment.
        static void ReleaseAutopilot(Robot bot)
        {
            try
            {
                string name = s_apFunnelName;
                int commitSeg = s_apCommitSeg;
                s_apEngaged = false;
                s_apOutdoorTargetActive = false;
                s_apReturningToPlayer = false;
                s_apRoute = null;
                s_apHaveLastDest = false;
                if (s_apSavedValid)
                {
                    Robot.AI_guidebot_submode = s_apSavedSubmode;
                    Robot.m_guidebot_goal_segment = s_apSavedGoalSeg;
                    Robot.m_guidebot_special_goal_segment = s_apSavedSpecialGoalSeg;
                    s_apSavedValid = false;
                }
                int goalSeg = Robot.m_guidebot_goal_segment;
                if (goalSeg < 0)
                    goalSeg = Robot.m_guidebot_special_goal_segment;
                bot.sub_move_timer = -1f;
                if (goalSeg >= 0)
                {
                    try
                    {
                        float actualDist;
                        bot.CreatePathToSegment(goalSeg, 9999f, out actualDist);
                    }
                    catch (Exception) { }
                }
                RefreshDeactivateTimer();
                Debug.Log("[GuidebotAutopilot] RELEASED funnel " + name + " at commitSeg " +
                    commitSeg + " -- goal restored to " + goalSeg);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] ReleaseAutopilot failed: " + ex.ToString());
                s_apEngaged = false;
                s_apRoute = null;
                s_apHaveLastDest = false;
            }
        }

        // Mild local wall repulsion (D3-style): the closest wall
        // within 1.3 m pushes the aim away from it. En-route only
        // (never inside the doorway throat). Raycasts in 6 axis
        // directions; the repulsion direction is away from the
        // closest hit, strength (1.3 - clearance) / 1.3 * 1.2.
        static bool TryWallRepulsion(Vector3 pos, out Vector3 repDir, out float clearance)
        {
            repDir = Vector3.zero;
            clearance = 99f;
            try
            {
                Vector3[] dirs = new Vector3[]
                {
                    Vector3.right, Vector3.left, Vector3.up,
                    Vector3.down, Vector3.forward, Vector3.back,
                };
                float best = kApWallProbe;
                Vector3 bestDir = Vector3.zero;
                foreach (Vector3 d in dirs)
                {
                    RaycastHit hit;
                    if (Physics.Raycast(pos, d, out hit, kApWallProbe, ~(1 << 11)))
                    {
                        if (hit.distance < best)
                        {
                            best = hit.distance;
                            bestDir = -d;
                        }
                    }
                }
                if (bestDir != Vector3.zero && best < kApWallRadius)
                {
                    repDir = bestDir;
                    clearance = best;
                    return true;
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // One Autopilot tick: owns the destination. Returns false
        // when the Autopilot is not active (or just released) so
        // the caller falls through to stock steering.
        static bool TryAutopilotDestination(Robot bot, out Vector3 dest)
        {
            dest = Vector3.zero;
            try
            {
                if (!s_apEngaged || s_apRoute == null || s_apRoute.Length == 0)
                    return false;
                Vector3 botPos = bot.transform.position;
                Vector3 vel = GetBotVelocity(bot);
                LevelData ld = GameManager.m_level_data;
                int botSeg = bot.m_current_segment;
                // Release check for Outdoor->Outdoor / Outdoor->Player modes.
                if (s_apOutdoorTargetActive)
                {
                    if (s_apReturningToPlayer)
                    {
                        if (!GuidebotGoalRouter.IsReturningToPlayer ||
                            GameManager.m_player_ship == null ||
                            Vector3.Distance(botPos, GameManager.m_player_ship.transform.position) <=
                                GuidebotGoalRouter.kReturnResumeDistM)
                        {
                            ReleaseAutopilot(bot);
                            return false;
                        }
                    }
                    else
                    {
                        if (!GuidebotGoalRouter.IsActive ||
                            !GuidebotGoalRouter.ActiveTargetIsOutdoor ||
                            GuidebotGoalRouter.IsReturningToPlayer ||
                            Vector3.Distance(botPos, s_apOutdoorTargetPos) <= GuidebotGoalRouter.kArriveDistM)
                        {
                            ReleaseAutopilot(bot);
                            return false;
                        }
                        if (Vector3.Distance(s_apOutdoorTargetPos, GuidebotGoalRouter.ActiveTargetPos) > 4.0f)
                        {
                            GuidebotBnodes.BNodeGraph g2 = GuidebotBnodes.GetGraph();
                            if (g2 != null && PlanAutopilotOutdoorPointRoute(botPos,
                                GuidebotGoalRouter.ActiveTargetPos, g2, s_apFunnelName))
                                s_apRouteIndex = 0;
                        }
                    }
                }
                // Release: deep inside the commit segment (indoor funnel mode).
                if (!s_apOutdoorTargetActive && ld != null)
                {
                    int posSeg = -1;
                    try { posSeg = ld.FindSegmentContainingWorldPosition(botPos, botSeg); }
                    catch (Exception ex) { Debug.Log("[GuidebotAutopilot] posSeg lookup failed: " + ex.Message); }
                    if ((posSeg == s_apCommitSeg || botSeg == s_apCommitSeg) &&
                        posSeg >= 0 && !IsTerrainCube(posSeg))
                    {
                        ReleaseAutopilot(bot);
                        return false;
                    }
                }
                float now = (float)GameplayManager.m_game_time;
                // Stall / replan: no 1 m progress in 2.5 s.
                if (Vector3.Distance(botPos, s_apLastProgressPos) > 1.0f)
                {
                    s_apLastProgressPos = botPos;
                    s_apLastProgressTime = now;
                }
                else if (now - s_apLastProgressTime > kApReplanSeconds && s_apReplanCount < kApMaxReplans)
                {
                    s_apReplanCount++;
                    GuidebotBnodes.BNodeGraph graph = GuidebotBnodes.GetGraph();
                    bool replanned = false;
                    if (graph != null)
                    {
                        if (s_apOutdoorTargetActive)
                        {
                            Vector3 t = s_apReturningToPlayer && GameManager.m_player_ship != null
                                ? GameManager.m_player_ship.transform.position
                                : GuidebotGoalRouter.ActiveTargetPos;
                            replanned = PlanAutopilotOutdoorPointRoute(botPos, t, graph, s_apFunnelName);
                        }
                        else
                        {
                            replanned = PlanAutopilotRoute(botPos, s_apFunnelName, graph);
                        }
                    }
                    if (replanned)
                    {
                        s_apRouteIndex = 0;
                        Debug.Log("[GuidebotAutopilot] replan #" + s_apReplanCount +
                            " route " + s_apRoute.Length + " wps");
                    }
                    s_apLastProgressPos = botPos;
                    s_apLastProgressTime = now;
                }
                // Safe lookahead ONLY among en-route waypoints --
                // NEVER skip P_approach.
                if (s_apRouteIndex < s_apFunnelIndex)
                {
                    for (int look = s_apFunnelIndex; look > s_apRouteIndex; look--)
                    {
                        if (IsSphereCastClear(botPos, s_apRoute[look], kApLookaheadRadius))
                        {
                            s_apRouteIndex = look;
                            break;
                        }
                    }
                }
                // Pure radial arrival (no global-chord IsPassed).
                Vector3 wp = s_apRoute[s_apRouteIndex];
                float dWp = Vector3.Distance(botPos, wp);
                float reach = (s_apRouteIndex < s_apFunnelIndex) ? kApReachEnRoute :
                    (s_apRouteIndex == s_apFunnelIndex) ? kApReachApproach :
                    (s_apRouteIndex == s_apFunnelIndex + 1) ? kApReachMouth : kApReachCommit;
                if (s_apRouteIndex < s_apRoute.Length - 1 && dWp < reach)
                {
                    s_apRouteIndex++;
                    wp = s_apRoute[s_apRouteIndex];
                    dWp = Vector3.Distance(botPos, wp);
                }
                // Velocity-damped anti-overshoot steering (the
                // verifier's exact formula). The stock accel the
                // destination will draw is AI_path_move_speed *
                // (1.5 - min(20, aimDist)/20) -- 20 at a 10 m aim --
                // so the desired-speed cap is accelMag / drag (1.5).
                Vector3 dirWp = wp - botPos;
                if (dirWp.sqrMagnitude < 1e-9f)
                    dirWp = Vector3.forward;
                dirWp.Normalize();
                float vAlong = Vector3.Dot(vel, dirWp);
                Vector3 vPerp = vel - dirWp * vAlong;
                float accelMag = bot.AI_path_move_speed *
                    (1.5f - Mathf.Min(20f, kApAimDist) / 20f);
                float maxSpd = accelMag / 1.5f;
                float vDesMag;
                if (s_apRouteIndex == s_apFunnelIndex)
                    vDesMag = Mathf.Min(maxSpd, Mathf.Max(3.5f, dWp * 1.15f));
                else if (s_apRouteIndex == s_apFunnelIndex + 1)
                    vDesMag = Mathf.Min(10f, Mathf.Max(5f, dWp * 1.4f));
                else
                    vDesMag = Mathf.Min(maxSpd, Mathf.Max(5f, dWp * 1.6f));
                Vector3 vDes = dirWp * vDesMag;
                Vector3 steer = vDes - (vel * 0.85f + vPerp * 1.35f);
                Vector3 aimDir = (steer.sqrMagnitude > 0.04f) ? steer.normalized : dirWp;
                // Wall repulsion, en-route only.
                if (s_apRouteIndex <= s_apFunnelIndex)
                {
                    Vector3 rep;
                    float clr;
                    if (TryWallRepulsion(botPos, out rep, out clr))
                    {
                        float wRep = (kApWallRadius - clr) / kApWallRadius * 1.2f;
                        aimDir = (aimDir + rep * wRep).normalized;
                    }
                }
                dest = botPos + aimDir * kApAimDist;
                s_apLastDest = dest;
                s_apHaveLastDest = true;
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] TryAutopilotDestination failed: " + ex.ToString());
                return false;
            }
        }

        // Postfix re-assert: while the Autopilot is active, the
        // frame-final destination is the Autopilot's aim -- the
        // stock follower (HoldPortalLine, terrain lift, stall
        // recovery) must not overwrite it after the prefix.
        internal static bool ReassertAutopilotDestination(Robot bot)
        {
            try
            {
                if (!s_apEngaged || !s_apHaveLastDest || bot == null)
                    return false;
                SetDestination(bot, s_apLastDest, "autopilot");
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] ReassertAutopilotDestination failed: " + ex.ToString());
                return false;
            }
        }

        // Clear Autopilot state on level change (same pattern as
        // ClearBNodeChain). Safe to call any time; the next outdoor
        // engagement rebuilds everything from the new sidecar.
        internal static void ClearAutopilot()
        {
            s_apEngaged = false;
            s_apOutdoorTargetActive = false;
            s_apReturningToPlayer = false;
            s_apRoute = null;
            s_apHaveLastDest = false;
            s_apSavedValid = false;
            s_apFunnels = null;
            s_apClearAdj = null;
            s_apLevel = null;
            s_apOutdoorTerrainSegs = null;
            s_apOutdoorTerrainLevel = null;
            // (Dec 9, Flight 18) Reset the remaining Autopilot fields
            // too -- they are benign once s_apEngaged=false, but a
            // stale commit segment / funnel name / saved goal must not
            // survive a level restart.
            s_apRouteIndex = 0;
            s_apFunnelIndex = 0;
            s_apCommitSeg = -1;
            s_apFunnelName = null;
            s_apSavedSubmode = AIGuidebotSubmodeType.NONE;
            s_apSavedGoalSeg = -1;
            s_apSavedSpecialGoalSeg = -1;
            s_apLastProgressPos = Vector3.zero;
            s_apLastProgressTime = 0f;
            s_apReplanCount = 0;
            s_apLastDest = Vector3.zero;
        }

        // Per-run steering state reset (Dec 9, Flight 18): the
        // recovery / wedge / no-progress statics are also per-run
        // state that must not survive a level restart. Called from
        // the StartLevel hook alongside ClearBNodeChain().
        static void ClearRunState()
        {
            s_recoveryActive = false;
            s_recoveryLegFrom = -1;
            s_recoveryLegTo = -1;
            s_recoveryAttempt = 0;
            s_recoveryAim = Vector3.zero;
            s_recoverySetTime = 0f;
            s_recoveryStartPos = Vector3.zero;
            s_recoveryCooldownUntil = 0f;
            s_recoveryLastProgressPos = Vector3.zero;
            s_recoveryLastProgressTime = 0f;
            s_recoveryLastIndex = -1;
            s_noProgressAnchorPos = Vector3.zero;
            s_noProgressAnchorTime = 0f;
            s_noProgressArmed = false;
            s_noProgressAnchorDest = Vector3.zero;
            s_noProgressAnchorDestDist = 0f;
            s_recoveryHoldTarget = Vector3.zero;
            s_recoveryHoldSeg = -1;
            s_recoveryHoldGoalSeg = -1;
            s_recoveryHoldValid = false;
            s_recoveryHoldStartPos = Vector3.zero;
            s_recoveryHoldStartTime = 0f;
            s_recoveryHoldStartDist = 0f;
            s_recoveryBackoffValid = false;
            s_recoveryBackoffTarget = Vector3.zero;
            s_recoveryBackoffSeg = -1;
            s_recoveryBackoffGoalSeg = -1;
            s_recoveryBackoffStartTime = 0f;
            s_wedgeLegFrom = -1;
            s_wedgeLegTo = -1;
            s_wedgeCount = 0;
            s_wedgeLastTime = 0f;
            s_wedgeGiveUpLegFrom = -1;
            s_wedgeGiveUpLegTo = -1;
            s_wedgeGiveUpUntil = 0f;
            s_bnodeChainStallRequest = false;
            // Sidecar leg runner state (universal L1-L15, Dec 21 2026):
            // reset waypoint index and re-assert aim on level change.
            s_activeLegName = null;
            s_activeLegNextIndex = -1;
            s_sidecarLegLastDestValid = false;
            s_sidecarLegLastName = null;
            s_table = null;
            s_tableLevel = null;
            s_tableFailed = false;
            // Override arbitration latch is run state too.
            s_exitAlignLatchValid = false;
            s_exitAlignLatchFrom = -1;
            s_exitAlignLatchTo = -1;
            // Ridge re-assert is run state too (Dec 13).
            s_ridgeLastDestValid = false;
            // Beeline latch + recent positions are run state too.
            s_beelineLatchValid = false;
            s_beelineLatchDest = Vector3.zero;
            s_beelineLatchTargetSeg = -1;
            s_beelineLatchGoalSeg = -1;
            s_recentNext = 0;
            s_recentFilled = 0;
        }

        // B-node terrain scaffolding (Dec 5): outside-waypoint chain
        // state. The chain is the sidecar's ordered node list in
        // travel order; s_bnodeIndex is the current waypoint (never
        // moves backward on the same chain); s_bnodeGoalSeg is the
        // far doorway's indoor segment, held in
        // Robot.m_guidebot_goal_segment while the chain is active.
        // Cleared on re-entry (the handoff) and on level change.
        private static string s_bnodeChain;
        private static Vector3[] s_bnodeNodes;
        private static Vector3 s_bnodeDir;
        private static int s_bnodeIndex;
        private static int s_bnodeGoalSeg = -1;
        private static bool s_bnodeReturning;

        // B-node goal restore (Dec 7, flight 8): the bot's objective
        // as it stood when the chain engaged -- submode, goal segment
        // and special goal segment -- saved at engagement, restored
        // at the grace-release handoff. Flight 8 proved the restore
        // is needed: the engagement overwrites the submode (GO_TO_KEY
        // -> GO_TO_SURFACE) and the goal segment (752 -> the chain's
        // goalSeg -> 0), and stock's GO_TO_SURFACE case clears
        // m_guidebot_special_goal_segment (752 -> 0); after release
        // nothing re-derives any of it (the GO_TO_KEY case only
        // handles the key-pickup advance), so the bot sat
        // GO_TO_SURFACE / goal 0 / special 0 for ~30 s and then
        // stock derived GO_TO_EXIT instead of the key. The save is
        // per-engagement (a later chain saves its own pre-chain
        // objective -- never a hardcoded goal); valid only while a
        // chain is active, cleared with the chain.
        private static AIGuidebotSubmodeType s_bnodeSavedSubmode = AIGuidebotSubmodeType.NONE;
        private static int s_bnodeSavedGoalSeg = -1;
        private static int s_bnodeSavedSpecialGoalSeg = -1;
        private static bool s_bnodeSavedValid;
        private static string s_bnodeLevel;

        // B-node terrain scaffolding (Dec 5): follower tuning choice.
        // TRUE = fly the sidecar's cost-shortest chains -- the long
        // open-air legs D3's own costs prefer (103:22->103:3, 94 m;
        // 103:22->103:5, 115 m); the bot is a flying robot, and the
        // cost-shortest routes are also the Euclidean-shortest
        // (investigation §5). FALSE = fly the ground-hugging
        // alternatives instead (exit->46 via 103:13->103:10->103:3,
        // ~115.6 m / cost 576 vs 112.6 m / cost 560; exit->13 via
        // 103:13->103:10->103:3->103:4->103:5, ~266.5 m / cost 1329
        // vs 239.5 m / cost 1195) -- selected by chain name
        // ("<chain>_ground"). Sidecar v1 carries ONLY the
        // cost-shortest chains, so flipping this to false with the
        // v1 sidecar finds no chain and the rule fails open to stock;
        // the ground variants need the converter to emit them.
        // Either way the choice is one const, not a code change.
        private const bool kBNodePreferOpenAir = true;

        // Room-13 chain fix (Dec 5): max straight leg on a built
        // B-node route, in metres. ANY leg longer than this -- a
        // chain leg, a join leg, or the first bot->node leg -- is
        // subdivided into equal sub-legs at route-build time, so the
        // bot never steers straight at a point more than ~35 m away
        // across uncrossed terrain. 35 m sits inside the ~30-40 m
        // band from the Dec 5 flight analysis (the room-13 stall was
        // a 115 m straight steer; the 58 m and 94 m legs are the
        // other proof cases) with margin under the 40 m bound the
        // verifier enforces. One const, general rule: it applies to
        // every chain and every join, not just room 13 -- no
        // hand-fed positions, no per-room values.
        private const float kBNodeMaxLeg = 35f;

        // One-line summary of how the active route was built (join
        // start -> join target, hop count, subdivided leg count), for
        // the chain-selection log line. Cleared with the chain.
        private static string s_bnodeJoinInfo;

        // Room-13 chain fix, round 2 (Dec 5): the destination the
        // chain owned on the last tick the outside rule ran (the
        // lifted current waypoint). The DoPathFollow postfix
        // re-asserts it after the stock follower runs each frame,
        // so the stock destination cannot overwrite the chain's aim
        // mid-chain (see ReassertBNodeDestination). Cleared with
        // the chain; invalid until the rule has owned a tick.
        private static Vector3 s_bnodeLastDest;
        private static bool s_bnodeLastDestValid;

        // B-node re-entry grace (Dec 6): the chain does NOT hand
        // back to stock the instant the bot is inside a segment
        // again. The bot re-enters the mouth moving fast (flight 3:
        // |v| = 13.3 m/s at seg 850, wp 0 still 33 m away, velocity
        // 57 deg off the waypoint) and stock takes over before the
        // chain can turn it -- the bot never follows the chain to
        // the ledge. The grace holds the chain while the bot is
        // inside until BOTH (1) it has been inside for
        // kBNodeReentryGraceTicks consecutive ticks AND (2) it is
        // deeper than the mouth segment (a different segment than
        // the one it re-entered in) OR has advanced on the chain
        // (waypoint index past its entry index, or velocity aligned
        // with the current waypoint at kBNodeReentryAlignDot).
        // Bouncing back outside resets the counter. A fail-open
        // max hold (kBNodeReentryGraceMaxTicks) releases even if
        // the motion conditions never fire, so a stuck bot is never
        // pinned on the chain forever. General rule: no segment,
        // coordinate, or chain names anywhere -- it is a property
        // of the handoff, and applies to every chain.
        //   N = 70: the steering tick runs once per rendered frame
        //   at ~100-120 Hz on the flight machine (measured two
        //   ways in flight 3: destination-change bursts of
        //   101-121/s while weaving, and ~0.01 s between per-tick
        //   bnode lines at |v| = 13 m/s), so 70 ticks is ~0.6 s.
        //   The bot's turn under chain steering is ~0.75-1.0
        //   deg/tick (flight 3, both episodes: heading -25 deg ->
        //   -17 deg and -26 deg -> -15 deg over the ~8-12-tick
        //   chain episodes, from 58 deg off the waypoint); the
        //   constant-speed turn model dphi/dt = -k sin phi (k from
        //   the slowest 0.75 deg/tick calibration) reaches dot 0.9
        //   in ~60 ticks and dot 0.925 by tick 70, so 70 covers
        //   the turn with margin (the faster calibration gives
        //   dot 0.965 by tick 70). At 60 Hz it is ~1.2 s -- still
        //   brief, and the bot travels only ~8 m inside in that
        //   time (mouth seg -> next seg).
        //   Align dot 0.7 (45.6 deg): the bug case enters at dot
        //   0.53 (flight 3, both episodes), so 0.7 requires real
        //   turning; the legitimate room-46 case enters at 0.93,
        //   already above it, so the grace does not block a good
        //   handoff.
        private const int kBNodeReentryGraceTicks = 70;
        private const float kBNodeReentryAlignDot = 0.7f;
        private const int kBNodeReentryGraceMaxTicks = 300;
        // Chain no-progress release (Dec 7, teleport-count job, T1):
        // the grace only releases the chain once the bot is INSIDE a
        // non-terrain segment, and the grace never even starts in
        // terrain -- so a bot wedged on a chain waypoint in terrain
        // (flight 11 T1: chain exit_to_room46 holding-final at the
        // Room 46 waypoint, aiming across a solid wall in seg 1345)
        // is pinned on the chain forever and the stall sensor fires.
        // Release the chain when the bot has made no net progress
        // (> 0.5 m from the anchor) for 8 s -- inside the 12 s stall
        // window, so stock BFS gets a chance to route the bot (the
        // forcefield-free BFS from the wedge routes via Room 46)
        // before the teleport fires. 8 s is well above any legitimate
        // chain pause (the bot flies ~5 m/s on a chain, so the anchor
        // resets constantly in normal flight).
        private const float kChainNoProgressSeconds = 8.0f;
        private const float kChainNoProgressDistance = 0.5f;
        private static Vector3 s_chainProgressAnchorPos;
        private static float s_chainProgressAnchorTime;
        private static bool s_chainProgressArmed;
        private static int s_bnodeGraceSeg = -1;
        private static int s_bnodeGraceTicks;
        private static Vector3 s_bnodeGraceEntryPos;
        private static Vector3 s_bnodeGraceEntryVel;
        private static float s_bnodeGraceEntryDot = -1f;
        private static int s_bnodeGraceEntryIndex;


        static void Prefix(Robot __instance)
        {
            try { PrefixInner(__instance); }
            catch (Exception ex) { Debug.Log("[GuidebotSteering] prefix failed: " + ex.ToString()); }
        }

        // Level-load reset (Dec 9, Flight 18): the GuideBot state is
        // static, so it survives a level restart in the same game
        // process. ClearAutopilot() existed but was never called (its
        // only caller chain is dead code), so a restart steered the
        // freshly spawned bot toward the previous run's stale
        // destination -- the one-shot-per-launch bug. Same pattern as
        // the SkyProbe / FireDamage StartLevel postfixes.
        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try
                {
                    // ClearBNodeChain calls ClearAutopilot() itself,
                    // so one call covers both the Autopilot and the
                    // (dead) chain state. ClearRunState covers the
                    // recovery / wedge / no-progress statics.
                    ClearBNodeChain();
                    ClearRunState();
                    GuidebotBnodeNav.Clear("start level");
                    // Eagerly bind crossings table & log emitted/accepted/applied
                    // summary for universal GuideBot telemetry (Dec 21 2026).
                    CrossingsTable tbl = GetTable();
                    D3Sidecar.SidecarData sc = D3Sidecar.Get();
                    int legCount = sc != null ? sc.GuidebotLegs.Count : 0;
                    int legRej = sc != null ? sc.GuidebotLegsRejected : 0;
                    int dwCount = tbl != null ? tbl.Doorways.Count : 0;
                    int rgCount = tbl != null ? tbl.Ridges.Count : 0;
                    int blCount = tbl != null ? tbl.BlockedLegs.Count : 0;
                    int dbCount = tbl != null ? tbl.DirectedBlocks.Count : 0;
                    int navH = (sc != null && sc.Nav != null) ? sc.Nav.Handoffs.Count : 0;
                    int navC = (sc != null && sc.Nav != null) ? sc.Nav.Chains.Count : 0;
                    Debug.Log("[GuidebotSteering] StartLevel ready: crossings(" +
                        (tbl != null ? tbl.Source : "none") + ")=" + dwCount + "dw/" +
                        rgCount + "rg/" + blCount + "bl/" + dbCount + "db, " +
                        "guidebot_legs=" + legCount + " (rejected=" + legRej + "), " +
                        "nav=" + navH + "h/" + navC + "c");
                }
                catch (Exception ex)
                {
                    Debug.Log("[GuidebotSteering] StartLevel reset failed: " + ex.ToString());
                }
            }
        }

        static void PrefixInner(Robot __instance)
        {
            // GuideBot only. DoPathfindMovement runs for every robot; the
            // gate keeps combat robots (and every other patch) untouched.
            if (!__instance.m_is_guide_bot)
                return;

            // D3 Wait / Arrive hold (Dec 21 2026): when GuidebotGoalRouter is
            // deliberately hovering for the player or holding at an arrived
            // objective, own the destination cleanly so steering/autopilot
            // does not drag the bot away.
            if (GuidebotGoalRouter.IsHoldingForPlayer || GuidebotGoalRouter.IsArrived)
            {
                s_ridgeLastDestValid = false;
                s_sidecarLegLastDestValid = false;
                SetDestination(__instance, GuidebotGoalRouter.HoldAimTarget,
                    GuidebotGoalRouter.IsArrived ? "goal-arrived-hold" : "wait-for-player-hold");
                return;
            }

            // Unified BNode nav single owner (Dec 22): while the
            // goal router owns travel on a D3 nav level, this is
            // the ONLY destination writer -- Autopilot, legs,
            // doorways, ridges and recoveries below never run.
            Vector3 bnodeNavDest;
            if (GuidebotBnodeNav.TryDestination(__instance,
                    out bnodeNavDest))
            {
                s_ridgeLastDestValid = false;
                s_sidecarLegLastDestValid = false;
                SetDestination(__instance, bnodeNavDest, "bnode-nav");
                return;
            }

            // Ridge ownership (Dec 13): the frame-final ridge
            // re-assert is valid only when THIS prefix staged a
            // ridge aim. Clear it before any early return
            // (autopilot, latch, doorway) so a climb aim from an
            // earlier leg can never overwrite a later leg.
            s_ridgeLastDestValid = false;

            // Release check (must run even indoors): if the Autopilot is
            // engaged in indoor-funnel mode and the bot is now in the commit
            // segment, release.
            if (s_apEngaged && !s_apOutdoorTargetActive)
            {
                LevelData ld = GameManager.m_level_data;
                int botSeg = __instance.m_current_segment;
                if (ld != null)
                {
                    int posSeg = -1;
                    try { posSeg = ld.FindSegmentContainingWorldPosition(__instance.transform.position, botSeg); } catch (Exception) { }
                    if ((posSeg == s_apCommitSeg || botSeg == s_apCommitSeg) &&
                        posSeg >= 0 && !IsTerrainCube(posSeg))
                    {
                        ReleaseAutopilot(__instance);
                    }
                }
            }

            // ---- Outdoor Autopilot (Dec 9): hard binary OUTDOOR vs
            // INDOOR switch. When the bot is outdoors (terrain
            // segment, or -1 / outside all segments) the Autopilot
            // owns the destination outright and every legacy rule
            // below is silenced for this tick. This REPLACES the
            // Dec 5 chain, the Dec 9 beeline and the Dec 8 hand-back
            // (TryBNodeOutsideDestination is now a stub).
            {
                int apSeg = __instance.m_current_segment;
                Vector3 apPos = __instance.transform.position;
                // Position-based outdoor test (Dec 9, Flight 18, as
                // fixed Dec 10, Flight 20): m_current_segment is
                // sticky -- the bot was physically in seg 81 while
                // tracked as 1041, an indoor 16x8x16 cube
                // IsTerrainCube misreads as terrain. Gate engagement
                // on the segment the bot's POSITION is in, not the
                // tracked segment.
                // Flight 20 root cause: the old gate ALSO opened
                // when apPosSeg < 0 ("no segment" = "outdoors").
                // At engagement the bot was in a gap between
                // segments (1.63 m from seg 213), so the lookup
                // returned -1 and the gate engaged indoors. "No
                // segment" is NOT "outdoors" -- an indoor bot in
                // a segment gap is also outside all segments.
                // Engage ONLY when the bot's position segment is a
                // PROVEN outdoor terrain cube (IsOutdoorTerrainCube:
                // size AND no indoor overlap OR an outdoor bnode
                // inside).
                int apPosSeg = -1;
                try
                {
                    LevelData ld = GameManager.m_level_data;
                    if (ld != null)
                        apPosSeg = ld.FindSegmentContainingWorldPosition(apPos, apSeg);
                }
                catch (Exception) { }
                bool inTerrainCube =
                    (apPosSeg >= 0 && IsTerrainCube(apPosSeg)) ||
                    (apSeg >= 0 && IsTerrainCube(apSeg)) ||
                    // Router outdoor leg (staging exit mouth is a
                    // connector segment, not a terrain cube).
                    (GuidebotGoalRouter.IsActive &&
                        (GuidebotGoalRouter.ActiveRouteMode ==
                            GuidebotGoalRouter.RouteMode.OutdoorEntry ||
                         GuidebotGoalRouter.ActiveRouteMode ==
                            GuidebotGoalRouter.RouteMode.OutdoorPoint));
                if (inTerrainCube && !s_apEngaged)
                {
                    // Overlap cube (Dec 22 L3 seg 4804/4805): tracked
                    // segment is a terrain cube but the bot's position
                    // is inside a real indoor segment (3108) that
                    // indoor-reaches the goal. Re-anchor and let
                    // indoor legs/BFS own it -- no Autopilot, no
                    // terrain-cube BFS. Only a terrain bot with NO
                    // indoor route engages the outdoor Autopilot.
                    int anchor = ResolveAnchorSegment(apPos, apSeg);
                    if (anchor >= 0 && !IsTerrainCube(anchor))
                    {
                        int goalSeg = GuidebotGoalRouter.IsActive &&
                                !GuidebotGoalRouter.ActiveTargetIsOutdoor
                            ? GuidebotGoalRouter.ActiveTargetSeg
                            : Robot.m_guidebot_goal_segment;
                        if (goalSeg < 0 ||
                            IndoorBfsDistance(anchor, goalSeg, false) >= 0f)
                        {
                            ReanchorBotSegment(__instance);
                            inTerrainCube = false;
                        }
                    }
                }
                if (inTerrainCube)
                {
                    if (!s_apEngaged)
                    {
                        if (TryEngageAutopilot(__instance, apSeg, apPos))
                        {
                            Vector3 apDest;
                            if (TryAutopilotDestination(__instance, out apDest))
                            {
                                SetDestination(__instance, apDest, "autopilot");
                                return;
                            }
                        }
                        // Engagement failed: fall through to stock
                        // (fail-open). Do NOT retry every frame --
                        // the next outdoor tick re-attempts.
                    }
                    else
                    {
                        Vector3 apDest;
                        if (TryAutopilotDestination(__instance, out apDest))
                        {
                            SetDestination(__instance, apDest, "autopilot");
                            return;
                        }
                        // Released this tick (or failed): fall
                        // through to stock steering.
                    }
                }
            }

            // ---- B-node terrain scaffolding (Dec 5): outside-waypoint
            // rule. FIRST, before the resync and the crossings table:
            // fromSeg/toSeg are meaningless outside (SegmentIndex is
            // sticky), and the rule does not depend on the table. When
            // the bot is outside all segments it walks the sidecar's
            // B-node chain toward the far doorway nearest the player
            // (or back to the exit when the player is inside); when
            // the bot is inside again the rule clears its state and
            // falls through to the normal rules (fail-open handoff).
            // True = the chain owns the destination this tick.
            // DELETED Dec 9 (Outdoor Autopilot): the chain, the
            // beeline and the Dec 8 hand-back are replaced by the
            // Autopilot above. TryBNodeOutsideDestination is a stub
            // returning false; this call is kept only so the removal
            // is visible at the call site. Remove entirely once the
            // chain helpers are deleted.
            Vector3 bnodeDest;
            if (TryBNodeOutsideDestination(__instance, out bnodeDest))
            {
                SetDestination(__instance, bnodeDest,
                    "bnode " + s_bnodeChain + " wp " + s_bnodeIndex + "/" +
                    (s_bnodeNodes == null ? 0 : s_bnodeNodes.Length));
                return;
            }

            // ---- route-position resync (Step 2, Nov 22): re-sync
            // Global_path_index to the bot's actual route position
            // BEFORE the leg is read below (the doorway/ridge rules key
            // off the leg). Runs even with no crossings table -- the
            // stall is in the stock path follower, not the table.
            ResyncPathIndex(__instance);

            CrossingsTable table = GetTable();

            Vector3 botPos = __instance.transform.position;

            // Current leg: the leg the bot is TRAVERSING -- its own
            // route position to the next route segment -- not
            // (index-1 -> index). ResyncPathIndex pins the index to
            // the bot's position, so the index-based leg would be the
            // leg INTO the bot's segment, one leg too late: the
            // doorway/ridge rules must fire while the bot is still in
            // the FROM segment. (Ridge-guard + index pull-back fix,
            // Nov 22.) The bot's physical segment may be off-route
            // while climbing (see the header comment on segment
            // 1470), so when it is not on the route at all, fall back
            // to the index-based leg.
            int fromSeg = -1, toSeg = -1;
            if (__instance.Global_path != null && __instance.Global_path_length > 0)
            {
                int len = __instance.Global_path_length;
                int pos = -1;
                int cur = __instance.m_current_segment;
                for (int i = 0; i < len; i++)
                {
                    if (__instance.Global_path[i] == cur) { pos = i; break; }
                }
                if (pos >= 0 && pos + 1 < len)
                {
                    fromSeg = __instance.Global_path[pos];
                    toSeg = __instance.Global_path[pos + 1];
                }
                else
                {
                    int idx = __instance.Global_path_index;
                    if (idx >= 0 && idx < len)
                    {
                        toSeg = __instance.Global_path[idx];
                        fromSeg = (idx > 0)
                            ? __instance.Global_path[idx - 1]
                            : cur;
                    }
                }
            }

            // ---- stuck-recovery state (Dec 2, overnight job): track
            // leg changes + progress every prefix frame, BEFORE any
            // destination rule runs, so the recovery trigger below
            // sees a fresh stuck signal even on legs where a chute
            // fired last frame. See StuckRecoveryUpdate. ----
            StuckRecoveryUpdate(__instance, fromSeg, toSeg, botPos);

            // ---- override arbitration latch (Dec 11): a latched
            // exit-aligned aim owns this leg until the leg changes.
            // The doorway/ridge/chute/recovery rules below must not
            // stage a competing destination for the same crossing.
            if (s_exitAlignLatchValid)
            {
                if (fromSeg == s_exitAlignLatchFrom &&
                    toSeg == s_exitAlignLatchTo &&
                    !IsRidgeLeg(table, fromSeg, toSeg))
                {
                    SetDestination(__instance, s_exitAlignLatchDest,
                        "portal-crossing exit-aligned aim " + fromSeg + "->" + toSeg);
                    return;
                }
                // Leg changed (or the latched leg is a ridge leg,
                // Dec 13 -- the climb sequence owns it): release
                // the latch and fall through.
                s_exitAlignLatchValid = false;
                s_exitAlignLatchFrom = -1;
                s_exitAlignLatchTo = -1;
            }

            // ---- doorway: leg match, either direction ----
            // Spawn-exit fix (Nov 22): a waypoint SEQUENCE, not a
            // single fixed point -- aim at the next unpassed waypoint
            // (approach, then crossing; reversed for the return leg),
            // reusing the TryRidgeDestination / IsPassed /
            // forward-guard pattern. A leg match with all waypoints
            // passed falls through to the ridge check, then to stock.
            foreach (var dw in table.Doorways)
            {
                bool fwd = (fromSeg == dw.From && toSeg == dw.To);
                bool rev = (fromSeg == dw.To && toSeg == dw.From);
                if (!fwd && !rev)
                    continue;
                Vector3 dest;
                string kind;
                if (TryDoorwayDestination(dw, fwd, botPos, out dest, out kind))
                {
                    // Fixes A-D (Nov 23), bug (2): a single-point
                    // doorway parked the bot ON the portal plane -- the
                    // aim was the crossing itself, and the stock
                    // advance needs the bot through the plane, not on
                    // it. Within push-through range of the crossing,
                    // aim 1.5 m beyond the plane along the portal
                    // normal (the same point HoldPortalLine Case A
                    // asserts), so the bot gets a sustained push
                    // through instead of sitting on the crossing.
                    // Fail-open: no portal normal -> keep the crossing.
                    if (kind == "doorway-crossing" &&
                        Vector3.Distance(botPos, dest) < kPushThroughRange)
                    {
                        Vector3 normal;
                        if (GetPortalNormal(fromSeg, toSeg, out normal))
                        {
                            dest = dest + normal * kPushThroughDistance;
                            kind = "doorway-push-through";
                        }
                    }
                    SetDestination(__instance, dest, kind + " " + fromSeg + "->" + toSeg);
                    return;
                }
                break; // leg matched, waypoints exhausted: stock resumes
            }

            // ---- ridge: position-based band (applies even if the path
            // index is stuck off-route) ----
            foreach (var rg in table.Ridges)
            {
                if (botPos.z < rg.ZMin || botPos.z > rg.ZMax)
                    continue;
                // Ridge-guard (Nov 22): the z-band alone is not a
                // location -- it fired at the spawn room, ~214 m west
                // of the ridge. The rule fires only when the bot is
                // actually near the climb.
                if (!IsNearRidge(rg, botPos))
                    continue;
                Vector3 dest;
                if (TryRidgeDestination(rg, fromSeg, toSeg, botPos, out dest))
                {
                    SetDestination(__instance, dest, "ridge");
                    // Ridge ownership (Dec 13): remember the climb
                    // aim so the DoPathFollow postfix can re-assert
                    // it frame-final (ReassertRidgeDestination).
                    s_ridgeLastDest = dest;
                    s_ridgeLastDestValid = true;
                    return;
                }
            }

            // ---- Universal sidecar guidebot_legs[] runner (Dec 21 2026):
            // replaces the 4 hardcoded L1 chute arrays/methods with one
            // general consumer reading D3Sidecar.Get().GuidebotLegs (L1's
            // 4 flight-proven chutes + L2-L15's derived NODE-guided legs).
            // Zero per-level segment IDs or coordinates live in C#. ----
            Vector3 sidecarLegDest;
            string sidecarLegName;
            bool sidecarLegReassert;
            if (TrySidecarLegDestination(fromSeg, toSeg, botPos,
                out sidecarLegDest, out sidecarLegName, out sidecarLegReassert))
            {
                SetDestination(__instance, sidecarLegDest,
                    "sidecar-leg " + sidecarLegName + " " + fromSeg + "->" + toSeg);
                // Dec 22 L3 routing fix: EVERY matched sidecar leg is
                // frame-final, not only reassert=true (non-monotonic)
                // legs. Monotonic legs (210 of 327 on L3) had
                // reassert=false, so the DoPathFollow postfix ran
                // HoldPortalLine after the prefix leg aim and its
                // far-centre clamp staged a competing low portal aim
                // (136.4,24.9,198.5) against the leg aim
                // (135.3,65.8,198.4) on leg 2530->4365 -- dest and
                // velocity flipped sign for hundreds of frames and
                // the bot never crossed. One owner per leg: the
                // matched leg aim is re-asserted frame-final (the
                // sidecar reassert flag is retained in the data but
                // no longer gates arbitration); NoProgressRecovery
                // still runs after the re-assert in the postfix.
                s_sidecarLegLastDest = sidecarLegDest;
                s_sidecarLegLastName = sidecarLegName;
                s_sidecarLegLastDestValid = true;
                return;
            }
            // Sidecar leg handed back (waypoints exhausted or off-leg):
            // the postfix must not re-assert a stale aim.
            s_sidecarLegLastDestValid = false;
            // ---- stuck recovery (Dec 2, overnight job): when the bot
            // has made no progress for 3 s at < 0.5 m/s with a
            // destination > 1 m away, try ALTERNATIVE aims instead of
            // re-aiming at the same blocked centre (the stock stuck
            // reset loops on the same destination -- seg 1249, seg 8).
            // Candidates are lateral offsets off the blocked chord,
            // each validated by a Physics.Raycast from the bot; the
            // first clear one wins and is held up to 5 s. Runs AFTER
            // the chutes: on a chute leg the chute owns the
            // destination, so the recovery only fires where no chute
            // applies (or where the chute has already handed back to
            // stock). Fail-open: no clear alternative -> stock
            // behaviour + a 10 s cooldown. See
            // TryStuckRecoveryDestination. ----
            Vector3 recoveryDest;
            if (TryStuckRecoveryDestination(__instance, fromSeg, toSeg, botPos, out recoveryDest))
            {
                SetDestination(__instance, recoveryDest, "stuck-recovery " + fromSeg + "->" + toSeg);
                return;
            }

            // No matching entry: stock destination (fail-open).
        }

        // Re-sync Global_path_index to the bot's actual route position.
        // On-route, the index moves BOTH ways: forward to the bot's
        // position (accelerating an advance the stock code would make
        // when the bot enters the segment, or skipping a segment the
        // bot is already physically beyond) AND back down to it -- the
        // pull-back (Nov 22, d4491740 flight): the stock
        // MaybeAdvanceSegment advances the index every 0.2 s whenever
        // the next segment is merely visible, so the index runs far
        // ahead of the bot and the destination sticks at a far
        // segment's blocked centre. Pulling it back to the bot's
        // position makes the stock match fire every frame and
        // re-derive the destination to the next route segment.
        // Portal-aware (Nov 22, e5a796ff flight): while the bot is
        // aiming at a portal centre (m_target_is_portal true) the
        // target is pos+1, not pos -- the stock portal branch and
        // stuck-recovery assume the index points at the NEXT segment,
        // and pinning it to pos made the destination the bot's own
        // segment centre (the tube loop at 8->791). The off-route
        // branch stays forward-only. One log line per actual
        // resync, so the next flight log shows whether the index
        // advances (a routine 1-step pull-back is silent; a pull-back
        // of 2+ is logged).
        // Read the stock portal flag (decompile L90080: private bool
        // m_target_is_portal). True = the bot is aiming at a portal
        // centre (the destination is a portal point, not a segment
        // centre). Any reflection failure fails open to false -- the
        // old pull-back behaviour (target pos) -- so a lookup problem
        // can never break pathing.
        internal static bool GetTargetIsPortal(Robot bot)
        {
            try
            {
                if (!s_portalFlagLookedUp)
                {
                    s_portalFlagLookedUp = true;
                    s_portalFlag = typeof(Robot).GetField("m_target_is_portal",
                        System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Instance);
                    if (s_portalFlag == null)
                    {
                        Debug.Log("[GuidebotSteering] m_target_is_portal field not found -- portal-aware pull-back disabled");
                    }
                }
                if (s_portalFlag == null)
                    return false;
                return (bool)s_portalFlag.GetValue(bot);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] m_target_is_portal read failed: " + ex.ToString());
                return false;
            }
        }

        // Write the stock portal flag (decompile L90080: private bool
        // m_target_is_portal). Mirrors GetTargetIsPortal: the same
        // cached FieldInfo, the same fail-open (a lookup problem
        // leaves the flag alone and logs, so a reflection failure can
        // never break pathing). Used by the stale-destination repair
        // (RepairStaleDestination, below), which sets a segment centre
        // -- not a portal point -- as the destination and must clear
        // the flag, or the portal branch would resolve the next
        // destination to the bot's own segment centre (the tube loop).
        internal static void SetTargetIsPortal(Robot bot, bool value)
        {
            try
            {
                if (!s_portalFlagLookedUp)
                {
                    s_portalFlagLookedUp = true;
                    s_portalFlag = typeof(Robot).GetField("m_target_is_portal",
                        System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Instance);
                    if (s_portalFlag == null)
                    {
                        Debug.Log("[GuidebotSteering] m_target_is_portal field not found -- portal-flag write disabled");
                    }
                }
                if (s_portalFlag == null)
                    return;
                s_portalFlag.SetValue(bot, value);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] m_target_is_portal write failed: " + ex.ToString());
            }
        }

        // Velocity + stay-count readers (portal-crossing fix, Nov 22,
        // part 4). c_rigidbody is public (decompile L89291); the two
        // stay counts are private (L89394/L89396) and read by
        // reflection, fail-open to -1 so "unknown" is distinguishable
        // from 0. The 803->41 flight stall showed velocity ~0 with no
        // layer 0/14 contact and no StuckReturn; these fields are what
        // the next flight's log needs to tell a robot-collision stall
        // (robot_stay climbing) from a force/damping stall (velocity
        // ~0, both counts 0).
        internal static Vector3 GetBotVelocity(Robot bot)
        {
            try
            {
                if (bot == null || bot.c_rigidbody == null)
                    return Vector3.zero;
                return bot.c_rigidbody.velocity;
            }
            catch (Exception) { return Vector3.zero; }
        }

        static void LookupStayCounts()
        {
            if (s_stayCountsLookedUp)
                return;
            s_stayCountsLookedUp = true;
            try
            {
                s_robotStayCount = typeof(Robot).GetField("m_collided_robot_stay_count",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance);
                s_stayCount = typeof(Robot).GetField("m_collided_stay_count",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance);
                if (s_robotStayCount == null || s_stayCount == null)
                {
                    Debug.Log("[GuidebotSteering] stay-count field(s) not found -- velocity logging degraded");
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] stay-count lookup failed: " + ex.ToString());
            }
        }

        static int ReadStayCount(Robot bot, System.Reflection.FieldInfo field)
        {
            try
            {
                if (field == null)
                    return -1;
                return (int)field.GetValue(bot);
            }
            catch (Exception) { return -1; }
        }

        internal static int GetCollidedRobotStayCount(Robot bot)
        {
            LookupStayCounts();
            return ReadStayCount(bot, s_robotStayCount);
        }

        internal static int GetCollidedStayCount(Robot bot)
        {
            LookupStayCounts();
            return ReadStayCount(bot, s_stayCount);
        }

        // True when the segment number is a real segment in the loaded
        // level. A failed level-data read fails closed (false): if the
        // level data is not there, the stock code cannot use the
        // segment either (FindGoodNearbySegment returns false on a null
        // level data), so treating it as invalid is consistent.
        internal static bool IsValidSegment(int seg)
        {
            try
            {
                LevelData ld = null;
                try { ld = GameManager.m_level_data; } catch (Exception) { }
                if (ld == null || ld.Segments == null)
                    return false;
                return seg >= 0 && seg < ld.Segments.Length;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // True when the segment is an outdoor-terrain cube: a 16 x 8 x
        // 16 m axis-aligned box. Verified on the L1 intermediate
        // (d3_sp_level01.overload): all 687 terrain_region segments
        // are exactly (16.0, 8.0, 16.0) and no other segment matches
        // -- the AABB test is exact for this level, with no
        // false positives. Uses the segment's AABB corners
        // (SegmentData.MinCornerPos / MaxCornerPos), the same data
        // the game uses; no crossings-table or intermediate data is
        // involved, and no segment number is hardcoded. The GuideBot's
        // segment lookup is unreliable in these big open cubes
        // (SegmentIndex can report -1 -- the 7481ae07 flight's
        // deactivation threw with the bot in the terrain), and the
        // wander BFS through them is meaningless, so the wander guard
        // fails open here. A failed level-data read fails open to
        // false (not a terrain cube): the guard then relies on the
        // invalid-segment check alone.
        internal static bool IsTerrainCube(int seg)
        {
            try
            {
                LevelData ld = null;
                try { ld = GameManager.m_level_data; } catch (Exception) { }
                if (ld == null || ld.Segments == null)
                    return false;
                if (seg < 0 || seg >= ld.Segments.Length)
                    return false;
                Vector3 size = ld.Segments[seg].MaxCornerPos - ld.Segments[seg].MinCornerPos;
                return size.x >= 15f && size.x <= 17f &&
                       size.y >= 7f && size.y <= 9f &&
                       size.z >= 15f && size.z <= 17f;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] terrain-cube check failed: " + ex.ToString());
                return false;
            }
        }

        // Anchor segment for a world position (Dec 22, L3 seg
        // 4804/4805): terrain cubes overlap building interiors, so
        // the tracked/position segment can be a terrain cube while
        // the bot is physically inside a real indoor segment
        // (L3: pos (137.7,32.2,216.7) is in indoor seg 3108 AND
        // terrain cube 4805; indoor BFS 3108->Datlink seg 3148 is
        // 13 segs/0 terrain, while BFS from 4804 routes up through
        // terrain cubes and wedges). Prefer the smallest-volume
        // non-terrain segment whose AABB contains the position AND
        // whose polyhedron the stock lookup confirms with that
        // segment as hint (guards L1-style indoor 16x8x16 cubes:
        // a position truly inside such a cube does not confirm a
        // merely-overlapping neighbour). Falls back to hintSeg.
        internal static int ResolveAnchorSegment(Vector3 pos, int hintSeg)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return hintSeg;
                if (hintSeg >= 0 && hintSeg < ld.Segments.Length &&
                    !IsTerrainCube(hintSeg))
                    return hintSeg;
                int best = -1;
                float bestVol = float.MaxValue;
                int confirmGuard = 0;
                for (int i = 0; i < ld.Segments.Length; i++)
                {
                    if (IsTerrainCube(i))
                        continue;
                    Vector3 mn = ld.Segments[i].MinCornerPos;
                    Vector3 mx = ld.Segments[i].MaxCornerPos;
                    if (pos.x < mn.x || pos.x > mx.x ||
                        pos.y < mn.y || pos.y > mx.y ||
                        pos.z < mn.z || pos.z > mx.z)
                        continue;
                    float vol = (mx.x - mn.x) * (mx.y - mn.y) *
                        (mx.z - mn.z);
                    if (vol >= bestVol)
                        continue;
                    if (++confirmGuard > 128)
                    {
                        Debug.Log("[GuidebotSteering] HANG GUARD: " +
                            "ResolveAnchorSegment confirmation cap " +
                            "tripped at hint " + hintSeg);
                        break;
                    }
                    int confirmed = -1;
                    try
                    {
                        confirmed = ld.FindSegmentContainingWorldPosition(
                            pos, i);
                    }
                    catch (Exception) { }
                    if (confirmed != i)
                        continue;
                    best = i;
                    bestVol = vol;
                }
                return best >= 0 ? best : hintSeg;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] ResolveAnchorSegment failed: " +
                    ex.Message);
                return hintSeg;
            }
        }

        // If the bot's tracked segment is a terrain cube but its
        // position anchors to a real indoor segment, move the
        // tracked segment there so stock CreatePathToSegment,
        // wander picks and steering legs all start indoors.
        // Returns the anchor (or the tracked segment unchanged).
        internal static int ReanchorBotSegment(Robot bot)
        {
            try
            {
                if (bot == null || bot.transform == null)
                    return -1;
                int tracked = bot.m_current_segment;
                if (tracked < 0 || !IsTerrainCube(tracked))
                    return tracked;
                int anchor = ResolveAnchorSegment(
                    bot.transform.position, tracked);
                if (anchor >= 0 && anchor != tracked &&
                    !IsTerrainCube(anchor))
                {
                    bot.m_current_segment = anchor;
                    // Stock recomputes the tracked segment from
                    // position every frame, so in an overlap cube
                    // this fires every frame (365 lines in the
                    // Dec 22 L3 log). Throttle the log, not the fix.
                    if (LevelSessionCore.ShouldLog(
                            "guidebot-reanchor", Time.time, 5f))
                        Debug.Log("[GuidebotSteering] re-anchored bot segment " +
                            tracked + " (terrain cube) -> " + anchor +
                            " (indoor segment containing bot position)");
                    return anchor;
                }
                return tracked;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] ReanchorBotSegment failed: " +
                    ex.Message);
                return bot != null ? bot.m_current_segment : -1;
            }
        }

        // True when the segment is a PROVEN outdoor terrain cube
        // (Dec 10, Flight 20): the size test AND (no >1 m^3 AABB
        // overlap with any indoor segment OR the cube contains an
        // outdoor-room bnode). The size test alone misclassifies
        // indoor 16x8x16 cubes that overlap building interiors
        // (seg 1041: 417 m^3 overlap with 5 Building A segments;
        // 102 of the 687 cubes overlap buildings). The overlap test
        // alone has 6/21 false negatives on the room-103 ground
        // truth (cubes at building edges); the bnode clause fixes
        // those. Combined: FP 0%, FN 0% on the 21-cube room-103
        // ground truth (proven on disk, live .sp + bnodes sidecar).
        // The outdoor set is precomputed once per level as a
        // HashSet; the gate is then a lookup, not a per-frame scan.
        // Fail-closed: any missing data (no graph, no level data,
        // uncomputed set) returns false -- the gate stays shut and
        // stock steering runs. Never returns true for seg < 0.
        internal static bool IsOutdoorTerrainCube(int seg)
        {
            try
            {
                if (seg < 0)
                    return false;
                if (!IsTerrainCube(seg))
                    return false;
                GuidebotBnodes.BNodeGraph graph = GuidebotBnodes.GetGraph();
                LevelData ld = null;
                try { ld = GameManager.m_level_data; } catch (Exception) { }
                if (graph == null || graph.Level == null || ld == null || ld.Segments == null)
                    return false;
                if (seg >= ld.Segments.Length)
                    return false;
                string level = graph.Level;
                if (s_apOutdoorTerrainSegs == null || s_apOutdoorTerrainLevel != level)
                {
                    s_apOutdoorTerrainSegs = ComputeOutdoorTerrainSegs(graph, ld);
                    s_apOutdoorTerrainLevel = level;
                }
                return s_apOutdoorTerrainSegs.Contains(seg);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] outdoor-terrain-cube check failed: " + ex.ToString());
                return false;
            }
        }

        // Build the outdoor-terrain segment set for one level
        // (Dec 10, Flight 20). Called once per level, lazily, from
        // IsOutdoorTerrainCube; the result is cached in
        // s_apOutdoorTerrainSegs. Rule (proven on disk): a
        // 16x8x16-sized cube is outdoor iff it contains an
        // outdoor-room bnode OR its AABB overlaps no indoor
        // (non-16x8x16-sized) segment by more than 1 m^3.
        // "Outdoor room" is data-driven: any room in
        // graph.OutdoorRooms (room 103 on L1) -- no room number is
        // hardcoded. The overlap threshold is 1 m^3: the
        // distribution over the 687 cubes is cleanly bimodal (585
        // at 0, 2 at 1-10, 21 at 10-100, 79 >100), so 0/1/10 m^3
        // give the same classification.
        static HashSet<int> ComputeOutdoorTerrainSegs(GuidebotBnodes.BNodeGraph graph, LevelData ld)
        {
            HashSet<int> outdoor = new HashSet<int>();
            try
            {
                if (graph == null || ld == null || ld.Segments == null)
                    return outdoor;
                // Outdoor-room bnode positions (data-driven).
                List<Vector3> outdoorBnodes = new List<Vector3>();
                if (graph.Nodes != null && graph.NodeRooms != null && graph.OutdoorRooms != null)
                {
                    foreach (KeyValuePair<string, Vector3> kv in graph.Nodes)
                    {
                        int room;
                        if (graph.NodeRooms.TryGetValue(kv.Key, out room) &&
                            graph.OutdoorRooms.Contains(room))
                            outdoorBnodes.Add(kv.Value);
                    }
                }
                int n = ld.Segments.Length;
                for (int i = 0; i < n; i++)
                {
                    Vector3 size = ld.Segments[i].MaxCornerPos - ld.Segments[i].MinCornerPos;
                    if (!(size.x >= 15f && size.x <= 17f &&
                          size.y >= 7f && size.y <= 9f &&
                          size.z >= 15f && size.z <= 17f))
                        continue;
                    Vector3 mn = ld.Segments[i].MinCornerPos;
                    Vector3 mx = ld.Segments[i].MaxCornerPos;
                    // Bnode clause: contains an outdoor-room bnode.
                    bool hasOutdoorBnode = false;
                    foreach (Vector3 p in outdoorBnodes)
                    {
                        if (p.x >= mn.x && p.x <= mx.x &&
                            p.y >= mn.y && p.y <= mx.y &&
                            p.z >= mn.z && p.z <= mx.z)
                        {
                            hasOutdoorBnode = true;
                            break;
                        }
                    }
                    if (hasOutdoorBnode)
                    {
                        outdoor.Add(i);
                        continue;
                    }
                    // Overlap clause: no >1 m^3 overlap with any
                    // indoor (non-terrain-sized) segment.
                    bool overlapped = false;
                    for (int j = 0; j < n; j++)
                    {
                        if (j == i)
                            continue;
                        Vector3 sj = ld.Segments[j].MaxCornerPos - ld.Segments[j].MinCornerPos;
                        if (sj.x >= 15f && sj.x <= 17f &&
                            sj.y >= 7f && sj.y <= 9f &&
                            sj.z >= 15f && sj.z <= 17f)
                            continue;
                        Vector3 jmn = ld.Segments[j].MinCornerPos;
                        Vector3 jmx = ld.Segments[j].MaxCornerPos;
                        float ox = Mathf.Min(mx.x, jmx.x) - Mathf.Max(mn.x, jmn.x);
                        if (ox <= 0f)
                            continue;
                        float oy = Mathf.Min(mx.y, jmx.y) - Mathf.Max(mn.y, jmn.y);
                        if (oy <= 0f)
                            continue;
                        float oz = Mathf.Min(mx.z, jmx.z) - Mathf.Max(mn.z, jmn.z);
                        if (oz <= 0f)
                            continue;
                        if (ox * oy * oz > 1f)
                        {
                            overlapped = true;
                            break;
                        }
                    }
                    if (!overlapped)
                        outdoor.Add(i);
                }
                Debug.Log("[GuidebotAutopilot] outdoor terrain segs: " + outdoor.Count +
                    " of " + n + " segments");
                return outdoor;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotAutopilot] ComputeOutdoorTerrainSegs failed: " + ex.ToString());
                return outdoor;
            }
        }

        // Terrain destination re-resolution (Nov 22, 7481ae07 flight).
        // The trigger: after a kept-path skip, the destination can be
        // the ROUTE-ORIGIN segment's centre (Global_path[0]).
        // GuideBotLeadPlayer's TO_GOAL case (decompile L92889) sets
        // m_next_destination_position =
        // Segments[Global_path[0]].Center after ANY successful
        // CreatePathToSegment -- including our kept-path skip, where
        // the prefix returns __result = true without rebuilding the
        // path, so InitPath never re-runs and the destination is never
        // re-derived. In the corridors the stock follower's portal
        // branch re-resolves it every frame (the bot is within 1 m of
        // a portal point); in the big open 16 m terrain cubes it is
        // never near a portal point, so the stale value persists and
        // the bot flies backward to the origin (7481ae07: seg 26's
        // centre, 55 m behind the bot at path pos 10, loop
        // 1437 -> 1442 -> 1381 -> 1387). The repair: if the
        // destination is the centre of any route segment BEHIND the
        // bot (Global_path[i], i < pos), re-resolve it forward to the
        // next route segment's centre (Global_path[pos+1]) and clear
        // the portal flag (a segment centre, not a portal point).
        // General: any route origin, any open area -- not hardcoded
        // to seg 26 or the terrain. The stock follower's next branch-6
        // match re-derives the destination forward from here, so the
        // repair only has to break the stale-origin lock for one
        // frame. Guarded to a 0.5 m match (the
        // destination is a point the stock code set, so an exact
        // centre match is expected; the tolerance covers float
        // rounding, not a different point). A portal centre that
        // merely coincides with an earlier segment centre is repaired
        // the same way -- the forward destination is what the stock
        // follower would set on the next match anyway. Fail-open: a
        // repair bug leaves the stock destination unchanged.
        // Recovery defect (a) (Nov 23, c0472d38 flight): the old
        // pos > 0 guard left the bot stranded at pos 0 aiming at its
        // own segment centre (the 28->1706 stall began with a stale
        // dest at pos 0). At the origin the destination IS
        // legitimately the origin centre -- but only while the bot is
        // near it. When the bot is more than 2.0 m from its own
        // centre, the destination is stale (a kept-path skip stomped
        // it there, or InitPath set it and the follower never
        // re-derived it): resolve forward to the next route segment's
        // centre. Within 2.0 m the stock follower owns it -- the
        // repair leaves it alone.
        // Internal (not private): ResyncPathIndex calls it from the
        // on-route branch, after the index pin.
        internal static void RepairStaleDestination(Robot bot, int pos, int len)
        {
            try
            {
                if (pos < 0)
                    return;
                LevelData ld = null;
                try { ld = GameManager.m_level_data; } catch (Exception) { }
                if (ld == null || ld.Segments == null)
                    return;
                Vector3 dest = bot.m_next_destination_position;
                Vector3 botPos = bot.transform.position;
                int behind = -1;
                for (int i = 0; i < pos; i++)
                {
                    int seg = bot.Global_path[i];
                    if (seg < 0 || seg >= ld.Segments.Length)
                        continue;
                    if ((dest - ld.Segments[seg].Center).sqrMagnitude <= 0.25f)
                    {
                        behind = i;
                        break;
                    }
                }
                if (behind < 0 && pos == 0 && len > 1)
                {
                    // Recovery defect (a): pos 0, destination is the
                    // bot's own segment centre, bot far from it.
                    int origin = bot.Global_path[0];
                    if (origin >= 0 && origin < ld.Segments.Length &&
                        (dest - ld.Segments[origin].Center).sqrMagnitude <= 0.25f &&
                        Vector3.Distance(botPos, dest) > 2.0f)
                    {
                        behind = 0;
                    }
                }
                // (Dec 7, teleport-count job, T2): off-route stale
                // destination. The scans above only repair a dest
                // matching a route segment BEHIND the bot. A dest can
                // also match the centre of a segment that is not on
                // the route at all -- e.g. the route-origin segment
                // of a path the bot left via a teleport (flight 11:
                // dest was seg 1345's centre after the bot teleported
                // onto a 1711->752 route that never contains 1345,
                // and the dest flipped between that stale centre and
                // the correct portal aim until the bot stalled).
                // Such a dest can never be a legitimate forward aim
                // (a forward aim is a route segment at-or-after pos,
                // or a portal point -- neither is a segment centre
                // off the route), so it is stale and is re-resolved
                // forward the same way. The full-segment scan only
                // runs when the route scans found nothing, and a
                // centre match is unique (segment centres are metres
                // apart), so the first match ends the scan.
                if (behind < 0)
                {
                    int offRouteSeg = -1;
                    for (int s = 0; s < ld.Segments.Length; s++)
                    {
                        if ((dest - ld.Segments[s].Center).sqrMagnitude > 0.25f)
                            continue;
                        bool onForwardRoute = false;
                        for (int i = pos; i < len; i++)
                        {
                            if (bot.Global_path[i] == s) { onForwardRoute = true; break; }
                        }
                        if (!onForwardRoute)
                            offRouteSeg = s;
                        break;
                    }
                    if (offRouteSeg >= 0)
                    {
                        int nextOff = pos + 1;
                        if (nextOff > len - 1)
                            nextOff = len - 1;
                        int nextOffSeg = bot.Global_path[nextOff];
                        if (nextOffSeg < 0 || nextOffSeg >= ld.Segments.Length)
                            return;
                        bot.m_next_destination_position = ld.Segments[nextOffSeg].Center;
                        SetTargetIsPortal(bot, false); // a segment centre, not a portal point
                        Debug.Log("[GuidebotSteering] stale off-route destination repaired: dest was seg " +
                            offRouteSeg + " centre (not on route), re-resolved to seg " + nextOffSeg +
                            " centre (path pos " + nextOff + ", bot at pos " + pos + ")");
                        return;
                    }
                }
                if (behind < 0)
                    return; // destination is forward (or a portal point): leave it alone
                int next = pos + 1;
                if (next > len - 1)
                    next = len - 1;
                int nextSeg = bot.Global_path[next];
                if (nextSeg < 0 || nextSeg >= ld.Segments.Length)
                    return;
                bot.m_next_destination_position = ld.Segments[nextSeg].Center;
                SetTargetIsPortal(bot, false); // a segment centre, not a portal point
                Debug.Log("[GuidebotSteering] stale-origin destination repaired: dest was route seg " +
                    bot.Global_path[behind] + " centre (path pos " + behind + ", behind bot at pos " + pos +
                    "), re-resolved to seg " + nextSeg + " centre (path pos " + next + ")");
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] stale-destination repair failed: " + ex.ToString());
            }
        }

        // Duplicate-aware route-position scan (glass-route fix, Nov 22):
        // a spliced detour can backtrack through a segment the bot
        // already passed, so the path can contain the bot's segment
        // TWICE. Search FORWARD from the current index first (the
        // bot's second pass through the segment), then BACKWARD (the
        // index ran ahead of the bot -- the pull-back case) if not
        // found forward. Shared by ResyncPathIndex and HoldPortalLine
        // (Fix B, Nov 23): both must read the leg the bot is actually
        // traversing, not the leg the index happens to point at.
        // Returns the path position of `cur`, or -1 when the bot's
        // segment is not on the route at all.
        internal static int FindRoutePosition(Robot bot, int cur, int startIdx)
        {
            int len = bot.Global_path_length;
            int fwd = startIdx < 0 ? 0 : startIdx;
            for (int i = fwd; i < len; i++)
            {
                if (bot.Global_path[i] == cur) { return i; }
            }
            // Clamp: startIdx can sit past the end (stock advance);
            // the backward scan must stay inside the path.
            int back = startIdx - 1;
            if (back > len - 1)
                back = len - 1;
            for (int i = back; i >= 0; i--)
            {
                if (bot.Global_path[i] == cur) { return i; }
            }
            return -1;
        }

        // Fix A (Nov 23) -- clear a stale m_target_is_portal. The
        // portal-aware pull-back pins the index to pos+1 while the
        // flag is true, on the assumption that the active portal
        // destination belongs to the leg the bot is traversing. When
        // the flag survives a goal flip / path rebuild / index
        // runaway, the destination is a portal (or next-centre) point
        // from some OTHER leg, and the pin puts the index one leg
        // ahead -- so HoldPortalLine reads the next leg, finds
        // cur != fromSeg, and exits on every portal-aim frame (the
        // 1442->1437 and 42->807 holds fired 0x in the c0472d38
        // flight). The flag belongs to the traversing leg only when
        // the destination IS that leg's portal centre or its next
        // segment's centre (within 0.5 m, the same tolerance the hold
        // uses); otherwise it is stale and is cleared, so the pin
        // lands on pos and the hold can fire. Fail-open: when the
        // portal centre cannot be computed, the flag is left alone.
        // Internal (not private): ResyncPathIndex calls it.
        internal static void ClearStalePortalFlag(Robot bot, int pos)
        {
            try
            {
                if (!GetTargetIsPortal(bot))
                    return;
                int len = bot.Global_path_length;
                Vector3 dest = bot.m_next_destination_position;
                // No next leg: there is no portal destination to hold.
                if (pos + 1 >= len)
                {
                    SetTargetIsPortal(bot, false);
                    Debug.Log("[GuidebotSteering] stale portal flag cleared: bot at path pos " + pos + " (last segment), no next leg");
                    return;
                }
                int fromSeg = bot.Global_path[pos];
                int toSeg = bot.Global_path[pos + 1];
                Vector3 pc;
                if (!GetPortalCentre(bot, fromSeg, toSeg, out pc))
                    return; // cannot verify -- fail-open, leave the flag
                bool atPortal = Vector3.Distance(dest, pc) < 0.5f;
                bool atNext = false;
                Vector3 toCentre;
                if (TryGetSegmentCentre(toSeg, out toCentre))
                    atNext = Vector3.Distance(dest, toCentre) < 0.5f;
                // (Dec 7, 919/322 portal loop): a portal-crossing aim
                // (Case C/D/E) is the portal centre -- or an exit-aligned
                // point inside the quad -- pushed 1.5 m beyond the plane,
                // so it is never within 0.5 m of the portal centre and
                // the flag was cleared on EVERY frame while a portal aim
                // was active, defeating the portal-aware pull-back and
                // churning the index. A destination belongs to this leg's
                // crossing when, projected back onto the portal plane, it
                // lies inside the quad and it sits within push-through
                // distance beyond the plane. Only evaluated when the
                // cheap tests above already failed (short-circuit), so
                // the steady-flight cost is nil. A destination from some
                // OTHER leg fails the inside/beyond test, so a genuinely
                // stale flag is still cleared (Nov 23 Fix A preserved).
                bool atPortalCrossing = false;
                if (!atPortal && !atNext)
                    atPortalCrossing = IsPortalCrossingAim(bot, fromSeg, toSeg, pc, dest);
                if (atPortal || atNext || atPortalCrossing)
                    return; // belongs to the traversing leg -- keep the flag
                SetTargetIsPortal(bot, false);
                Debug.Log("[GuidebotSteering] stale portal flag cleared: dest " + dest.ToString() +
                    " is not the " + fromSeg + "->" + toSeg + " portal/next centre (bot at path pos " + pos + ")");
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] stale portal flag check failed: " + ex.ToString());
            }
        }

        // (Dec 7, 919/322 portal loop): true when `dest` is a
        // portal-crossing aim for the leg fromSeg->toSeg -- i.e. the
        // portal centre, or an exit-aligned point inside the quad,
        // pushed through the plane toward toSeg (Case C/D/E). The
        // test projects the destination back onto the portal plane
        // and requires it to lie inside the quad, and requires the
        // destination to sit within push-through distance beyond the
        // plane. A destination for some OTHER leg fails the inside
        // test (its projection lands outside this quad) or the
        // beyond test, so a genuinely stale flag is still cleared.
        // Fail-open: any read failure returns false.
        internal static bool IsPortalCrossingAim(Robot bot, int fromSeg, int toSeg,
            Vector3 portalCentre, Vector3 dest)
        {
            try
            {
                Vector3 normal;
                if (!GetPortalNormal(fromSeg, toSeg, out normal))
                    return false;
                Vector3[] quad;
                if (!TryGetPortalQuad(bot, fromSeg, toSeg, out quad))
                    return false;
                Vector3 centroid = Vector3.zero;
                for (int k = 0; k < 4; k++)
                    centroid += quad[k];
                centroid *= 0.25f;
                // Distance of the destination beyond the portal plane,
                // toward toSeg (the normal is oriented that way).
                float beyond = Vector3.Dot(dest - portalCentre, normal);
                if (beyond < -0.5f || beyond > kPushThroughDistance + 0.5f)
                    return false;
                // Project the destination back onto the portal plane.
                Vector3 proj = dest - normal * beyond;
                return IsPointInsidePortalQuad(quad, normal, centroid, proj, 0.0f);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] IsPortalCrossingAim failed: " + ex.ToString());
                return false;
            }
        }

        // Internal (not private): the DoPathFollow postfix
        // (Robot_DoPathFollow_GuidebotSteering, route-resync fix) calls
        // it after the stock follower runs, to make the resync persistent.
        // FPS slice A (Dec 27 2026, ranked 3/7): resync
        // logs fired 3.46/s forever on L4 (bot pinned
        // seg 711<->712). Behavior unchanged; log is
        // first + 10 s heartbeat with suppressed count.
        private static float s_resyncLogNextAt = -100f;
        private static int s_resyncLogSuppressed;

        private static void LogResync(string message)
        {
            float now = Time.time;
            if (now < s_resyncLogNextAt)
            {
                s_resyncLogSuppressed++;
                return;
            }
            s_resyncLogNextAt = now + 10f;
            if (s_resyncLogSuppressed > 0)
            {
                message += " (+" +
                    s_resyncLogSuppressed +
                    " resync logs suppressed)";
                s_resyncLogSuppressed = 0;
            }
            Debug.Log(message);
        }

        internal static void ResyncPathIndex(Robot bot)
        {
            try
            {
                if (bot.Global_path == null || bot.Global_path_length <= 0)
                    return;
                int idx = bot.Global_path_index;
                int len = bot.Global_path_length;
                int cur = bot.m_current_segment;
                if (cur < 0)
                    return; // no containing segment (e.g. mid-teleport): fail-open
                Vector3 botPos = bot.transform.position;

                // (a) Bot's segment IS on the route: pin the index TO
                // the bot's position, not past it -- UNLESS the bot
                // is aiming at a portal centre (portal-aware
                // pull-back, Nov 22, e5a796ff flight: see the
                // target line below). The stock
                // DoPathFollowPreDefined advance fires only on
                // m_current_segment == Global_path[index], and that
                // advance is what sets the destination (next segment
                // centre, or portal centre). Setting pos+1 skips the
                // match and leaves the destination stale -- the bot
                // hovers at its own segment centre (resync-deadlock
                // fix, Nov 22: the old pos+1 target stalled the bot
                // in seg 217 with index 1 for a whole flight). And
                // letting the index sit AHEAD of the bot is worse:
                // MaybeAdvanceSegment runs it ahead on mere
                // visibility, and the destination sticks at a far
                // segment's blocked centre (pull-back fix, Nov 22:
                // index 7 in seg 213, 6 in seg 231, destinations
                // 110/161 blocked while the next route segments
                // 850/858 were clear). Pinning the index to pos makes
                // the match fire every frame and re-derive the
                // destination to the next route segment -- except
                // while a portal destination is active, when the
                // index must point at the NEXT segment (pos+1), or
                // the portal branch and the stuck-recovery resolve
                // the destination to the bot's own segment centre
                // (the tube loop: nine reversals at the 8->791
                // portal).
                int pos = -1;
                // Duplicate-aware scan (glass-route fix, Nov 22) --
                // shared as FindRoutePosition (Fix B uses it too).
                pos = FindRoutePosition(bot, cur, idx);
                if (pos >= 0)
                {
                    // Fix A (Nov 23): clear a stale portal flag BEFORE
                    // the pin below decides its target -- a stale flag
                    // would pin the index to pos+1 and HoldPortalLine
                    // would exit on every portal-aim frame.
                    ClearStalePortalFlag(bot, pos);
                    // Portal-aware pull-back (Nov 22, e5a796ff
                    // flight): when the bot is aiming at a portal
                    // centre (m_target_is_portal true), the target
                    // is pos+1, not pos. The stock portal branch
                    // and the stock stuck-recovery resolve the
                    // destination via Global_path[Global_path_index]
                    // assuming the index points at the NEXT segment;
                    // pinning it to pos while a portal destination
                    // is active makes the destination the bot's OWN
                    // segment centre -- the tube loop (the bot turned
                    // around at the 8->791 portal, 32.77 m short of
                    // the portal, nine times). With the flag true
                    // the destination is already set (to the portal
                    // centre) before the resync runs, so pos+1 does
                    // not leave the destination stale (no
                    // resync-deadlock): the bot keeps flying to the
                    // portal centre, and on arrival the portal
                    // branch sets the destination to
                    // Global_path[pos+1] centre (forward). When the
                    // flag is false the target stays pos -- the
                    // deadlock lesson still holds there.
                    int target = GetTargetIsPortal(bot) ? pos + 1 : pos;
                    if (target > len - 1)
                        target = len - 1;
                    if (target != idx)
                    {
                        bot.Global_path_index = target;
                        // Pull-back (Nov 22): a routine 1-step undo of
                        // the stock advance happens every frame and is
                        // silent; a pull-back of 2+ is the runaway
                        // being corrected and is logged.
                        if (target < idx && idx - target >= 2)
                        {
                            LogResync("[GuidebotSteering] resync path index " + idx + " -> " + target +
                                " (pull-back: bot segment " + cur + " at path pos " + pos + ")");
                        }
                        else if (target > idx)
                        {
                            LogResync("[GuidebotSteering] resync path index " + idx + " -> " + target +
                                " (bot segment " + cur + " at path pos " + pos + ")");
                        }
                    }
                    // Terrain destination re-resolution (Nov 22,
                    // 7481ae07 flight): after a kept-path skip the
                    // destination can be the route-origin segment's
                    // centre (Global_path[0]) and the stock follower
                    // never re-resolves it in open terrain, so the
                    // bot flies backward to the origin. Repair it
                    // forward to the next route segment's centre.
                    // Runs after the pin, so it sees the resynced
                    // index; the DoPathFollow postfix calls this
                    // after the stock follower, so LogDestination
                    // records the repaired destination.
                    RepairStaleDestination(bot, pos, len);
                    return;
                }

                // (b) Bot's segment is NOT on the route (off-route, e.g.
                // seg 1470 in the ridge climb -- not on the route, not
                // portal-connected): fall back to the NEAREST route
                // segment by centre distance, and aim AT it (spawn-exit
                // fix, Nov 22: the old best+1 target skipped the
                // nearest route segment the bot has not entered -- the
                // same structural flaw the on-route branch had before
                // e3e42ff9. With best, the stock match fires as soon
                // as the bot enters Global_path[best] and the
                // destination is set). In the ridge band this lands on
                // seg 804 (the route segment after the ridge): the bot
                // at the climb waypoint is nearest to 43's centre, so
                // the index jumps to 804. Segment centres come from the
                // level data (GameManager.m_level_data.Segments[].Center,
                // the same source DoPathFollowPreDefined uses via
                // m_levelData) -- no crossings-table data is involved.
                LevelData ld = null;
                try { ld = GameManager.m_level_data; } catch (Exception) { }
                if (ld == null || ld.Segments == null)
                    return;
                int best = -1;
                float bestD2 = float.MaxValue;
                // Fix C (Nov 23): when the bot is off-route in a
                // terrain cube, score route segments by HORIZONTAL
                // (XZ) distance, not 3D. Terrain-cube centres sit low
                // (y~36-40) while the bot flies high (y~50+); 3D
                // distance picks a lower nearer-centre cube over the
                // cube the bot is actually above, and the resync
                // pulls it down. XZ scoring asks "where am I on the
                // route", and the terrain lift (LiftDestinationFor-
                // Terrain) handles the height. Indoors the 3D score
                // stands (segment centres are the route there).
                bool botInTerrain = IsTerrainCube(cur);
                for (int i = 0; i < len; i++)
                {
                    int seg = bot.Global_path[i];
                    if (seg < 0 || seg >= ld.Segments.Length)
                        continue;
                    Vector3 c = ld.Segments[seg].Center;
                    float d2;
                    if (botInTerrain)
                    {
                        float dx = botPos.x - c.x;
                        float dz = botPos.z - c.z;
                        d2 = dx * dx + dz * dz;
                    }
                    else
                    {
                        d2 = (botPos - c).sqrMagnitude;
                    }
                    if (d2 < bestD2) { bestD2 = d2; best = i; }
                }
                if (best < 0)
                    return;
                // Spawn-exit fix (Nov 22): target best, NOT best+1.
                int target2 = best;
                if (target2 > len - 1)
                    target2 = len - 1;
                if (target2 > idx)
                {
                    bot.Global_path_index = target2;
                    LogResync("[GuidebotSteering] resync path index " + idx + " -> " + target2 +
                        " (off-route seg " + cur + ", nearest route seg " + bot.Global_path[best] +
                        " at path pos " + best + ")");
                }
            }
            catch (Exception ex)
            {
                // Fail-open: a resync bug must never break pathing --
                // the stock destination is used unchanged.
                Debug.Log("[GuidebotSteering] resync failed: " + ex.ToString());
            }
        }

        // Press diagnostic (Matcen, Nov 23): while a bot presses (>1 s
        // at near-zero speed under thrust), D3 logs the goal source,
        // the live steer target, and the nearest locked door in the
        // room -- so an observed press names its cause. The stuck-watch
        // IS our press detector (nearly still, destination > 1 m away,
        // throttled to ~1 s). This names the same three things with
        // the data we have: the goal source (AI_guidebot_submode +
        // the path goal), the live steer target (the dest + portal
        // flag + index, already on the line -- here the traversing leg
        // and its portal state), and the nearest doorway entry (we
        // have no lock concept in GameMod -- the ring-door lock is a
        // separate job -- so the nearest baked doorway crossing is
        // the closest equivalent: a press AT a doorway names the
        // doorway, a press far from any doorway names geometry).
        // Fail-open: any lookup failure yields "?" fields, never a
        // throw (this runs inside the logging path).
        static string PressDiagnostic(Robot bot, Vector3 dest)
        {
            try
            {
                string goal = "?";
                try { goal = Robot.AI_guidebot_submode.ToString(); } catch (Exception) { }
                int pathGoal = -1;
                try
                {
                    if (bot.Global_path != null && bot.Global_path_length > 0)
                        pathGoal = bot.Global_path[bot.Global_path_length - 1];
                }
                catch (Exception) { }
                int cur = bot.m_current_segment;
                int idx = bot.Global_path_index;
                string leg = "off-route";
                string portalState = "n/a";
                try
                {
                    int pos = FindRoutePosition(bot, cur, idx);
                    if (pos >= 0 && pos + 1 < bot.Global_path_length)
                    {
                        int fromSeg = bot.Global_path[pos];
                        int toSeg = bot.Global_path[pos + 1];
                        leg = fromSeg + "->" + toSeg;
                        Vector3 pc;
                        if (GetPortalCentre(bot, fromSeg, toSeg, out pc))
                        {
                            portalState = Vector3.Distance(bot.transform.position, pc).ToString("F1", CultureInfo.InvariantCulture) + "m from portal";
                        }
                    }
                }
                catch (Exception) { }
                string doorway = "none";
                try
                {
                    CrossingsTable table = GetTable();
                    if (table != null && table.Doorways.Count > 0)
                    {
                        float best = float.MaxValue;
                        DoorwayEntry bestDw = null;
                        foreach (DoorwayEntry e in table.Doorways)
                        {
                            float d = Vector3.Distance(bot.transform.position, e.Crossing);
                            if (d < best) { best = d; bestDw = e; }
                        }
                        if (bestDw != null)
                        {
                            doorway = bestDw.From + "->" + bestDw.To + " " +
                                best.ToString("F1", CultureInfo.InvariantCulture) + "m";
                        }
                    }
                }
                catch (Exception) { }
                return "press goal=" + goal + "/" + pathGoal + " leg=" + leg +
                    " nearest-doorway=" + doorway + " portal=" + portalState;
            }
            catch (Exception)
            {
                return "press goal=? leg=? nearest-doorway=? portal=?";
            }
        }

        // Log the destination the bot is actually flying toward
        // (Nov 22, e5a796ff flight): the destination was NOT in the
        // log, so the tube-loop mechanism had to be inferred from the
        // decompile + the segment trace + the geometry. This logs the
        // bot's position, its destination (m_next_destination_position),
        // m_target_is_portal, and the index -- whenever any of them
        // changes (change-only throttle, like SetDestination: a steady
        // flight toward a fixed destination is one line, a flip
        // between two destinations is a line per flip). Called from
        // the DoPathFollow postfix (Robot_DoPathFollow_GuidebotSteering),
        // after ResyncPathIndex, so it records the destination the
        // stock follower set for the next frame, with the resynced
        // index. The bot's position is printed for context but is NOT
        // part of the change key (it moves every frame).
        // Internal (not private): the DoPathFollow postfix calls it.
        internal static void LogDestination(Robot bot)
        {
            try
            {
                Vector3 dest = bot.m_next_destination_position;
                bool portal = GetTargetIsPortal(bot);
                int idx = bot.Global_path_index;
                int cur = bot.m_current_segment;
                string key = dest.x.ToString("F2", CultureInfo.InvariantCulture) + "," +
                    dest.y.ToString("F2", CultureInfo.InvariantCulture) + "," +
                    dest.z.ToString("F2", CultureInfo.InvariantCulture) + "|" +
                    (portal ? "portal" : "seg") + "|" + idx + "|" + cur;
                if (s_lastDestLog == key)
                {
                    // Stuck watch (portal-crossing fix, part 4): the
                    // destination did not change, so no dest line is
                    // due -- but if the bot is nearly still with a
                    // destination > 1 m away, it is stalled on a
                    // constant aim (the hold re-asserting the same
                    // point), and the log would otherwise go silent.
                    // Log at most once per 50 frames (~1 s).
                    Vector3 vel = GetBotVelocity(bot);
                    if (vel.sqrMagnitude < 0.05f * 0.05f &&
                        Vector3.Distance(dest, bot.transform.position) > 1.0f &&
                        Time.frameCount - s_lastStuckWatchFrame >= 50)
                    {
                        s_lastStuckWatchFrame = Time.frameCount;
                        int robotStay = GetCollidedRobotStayCount(bot);
                        int stay = GetCollidedStayCount(bot);
                        Debug.Log("[GuidebotSteering] stuck-watch dest " + dest.ToString() +
                            " (portal=" + portal + ", index=" + idx +
                            ", seg=" + cur + ") from " + bot.transform.position.ToString() +
                            " vel " + vel.ToString() + " |v|=" +
                            vel.magnitude.ToString("F2", CultureInfo.InvariantCulture) +
                            " robot_stay=" + robotStay + " stay=" + stay +
                            " " + PressDiagnostic(bot, dest));
                    }
                    return;
                }
                s_lastDestLog = key;
                // Dec 24 L5: dest flip-flop logged 41,780
                // GuidebotSteering lines in one session.
                // Rate-limit dest lines to 1 per 120
                // frames; stuck-watch keeps its own 50.
                if (Time.frameCount -
                        s_lastDestLogFrame < 120)
                    return;
                s_lastDestLogFrame = Time.frameCount;
                Vector3 vel2 = GetBotVelocity(bot);
                int robotStay2 = GetCollidedRobotStayCount(bot);
                int stay2 = GetCollidedStayCount(bot);
                Debug.Log("[GuidebotSteering] dest " + dest.ToString() +
                    " (portal=" + portal + ", index=" + idx +
                    ", seg=" + cur + ") from " + bot.transform.position.ToString() +
                    " vel " + vel2.ToString() + " |v|=" +
                    vel2.magnitude.ToString("F2", CultureInfo.InvariantCulture) +
                    " robot_stay=" + robotStay2 + " stay=" + stay2);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] dest log failed: " + ex.ToString());
            }
        }

        // Beeline latch release (Dec 12): clear + log the reason
        // once. Release conditions are evaluated in
        // TryReassertBeelineLatch; ClearRunState clears silently.
        static void ReleaseBeelineLatch(string reason)
        {
            if (!s_beelineLatchValid)
                return;
            Debug.Log("[GuidebotSteering] indoor-beeline latch released: " +
                reason + " (target seg " + s_beelineLatchTargetSeg + ")");
            s_beelineLatchValid = false;
            s_beelineLatchDest = Vector3.zero;
            s_beelineLatchTargetSeg = -1;
            s_beelineLatchGoalSeg = -1;
        }

        // Beeline latch re-assert (Dec 12, napalm glass stick).
        // Returns true when the latched aim was re-asserted as the
        // frame-final destination. Per-frame sphere-cast re-check
        // at bot radius: a pane the body cannot pass blocks the
        // cast and releases the latch, so the latch can never
        // press the bot into glass. dw is the current leg's
        // doorway entry (null off-route / non-doorway leg).
        static bool TryReassertBeelineLatch(Robot bot, Vector3 botPos,
            int cur, int pos, DoorwayEntry dw)
        {
            if (!s_beelineLatchValid)
                return false;
            int len = bot.Global_path_length;
            float dist = Vector3.Distance(botPos, s_beelineLatchDest);
            if (dist <= kBeelineLatchReach || cur == s_beelineLatchTargetSeg)
            {
                ReleaseBeelineLatch("arrival");
                return false;
            }
            if (IsTerrainCube(cur))
            {
                ReleaseBeelineLatch("bot exits grid (terrain)");
                return false;
            }
            if (dist > kBeelineMaxDist)
            {
                ReleaseBeelineLatch("bot exits grid (beyond beeline range)");
                return false;
            }
            if (len <= 0 || bot.Global_path[len - 1] != s_beelineLatchGoalSeg)
            {
                ReleaseBeelineLatch("goal changed");
                return false;
            }
            if (dw != null)
            {
                ReleaseBeelineLatch("doorway leg owns the crossing");
                return false;
            }
            if (pos >= 0 && pos + 1 < len)
            {
                int fromSeg = bot.Global_path[pos];
                int toSeg = bot.Global_path[pos + 1];
                bool chuteActive = IsSidecarLegActive(fromSeg, toSeg, botPos);
                if (chuteActive)
                {
                    ReleaseBeelineLatch("chute owns the leg");
                    return false;
                }
                // Target must still be ahead on the route (a path
                // re-create or an index jump past it releases).
                bool targetAhead = false;
                for (int i = pos; i < len; i++)
                {
                    if (bot.Global_path[i] == s_beelineLatchTargetSeg)
                    { targetAhead = true; break; }
                }
                if (!targetAhead)
                {
                    ReleaseBeelineLatch("target no longer ahead on route");
                    return false;
                }
                // Exit from the small-segment grid: both adjoining
                // leg spacings are corridor-sized, so stock /
                // portal-crossing following owns the bot again.
                if (pos + 2 < len)
                {
                    Vector3 c0, c1, c2;
                    if (TryGetSegmentCentre(fromSeg, out c0) &&
                        TryGetSegmentCentre(toSeg, out c1) &&
                        TryGetSegmentCentre(bot.Global_path[pos + 2], out c2) &&
                        Vector3.Distance(c0, c1) >= kSmallGridSpacing &&
                        Vector3.Distance(c1, c2) >= kSmallGridSpacing)
                    {
                        ReleaseBeelineLatch("bot exits small-segment grid");
                        return false;
                    }
                }
            }
            if (!IsSphereCastClear(botPos, s_beelineLatchDest, kBotRadius))
            {
                ReleaseBeelineLatch("cast blocked");
                return false;
            }
            SetDestination(bot, s_beelineLatchDest,
                "indoor-beeline latch hold ->" + s_beelineLatchTargetSeg);
            return true;
        }

        // Recent traversed positions (Dec 12): sampled every 1 m
        // of travel from NoProgressRecovery (every postfix frame
        // on indoor frames). A pinned bot adds no samples, so the
        // pre-pin positions survive for the back-off retreat.
        static void RecordRecentPosition(Vector3 botPos)
        {
            if (s_recentFilled > 0)
            {
                Vector3 last = s_recentPos[
                    (s_recentNext + s_recentPos.Length - 1) % s_recentPos.Length];
                if (Vector3.Distance(botPos, last) < 1.0f)
                    return;
            }
            s_recentPos[s_recentNext] = botPos;
            s_recentNext = (s_recentNext + 1) % s_recentPos.Length;
            if (s_recentFilled < s_recentPos.Length)
                s_recentFilled++;
        }

        // One back-off candidate test (Dec 12): a real retreat
        // (>= kBackoffMinRetreat, so the back-off cannot complete
        // inside its own reach radius before the bot moves),
        // sphere-cast clear at bot radius from the bot, and with
        // bot-radius endpoint clearance (CheckSphere: the cast
        // alone ignores colliders the sphere starts overlapped
        // with, which is exactly a bot pressed on glass).
        static bool IsClearBackoffCandidate(Vector3 botPos, Vector3 cand)
        {
            float dist = Vector3.Distance(botPos, cand);
            if (dist < kBackoffMinRetreat || dist > kBackoffMaxRetreat)
                return false;
            if (!IsSphereCastClear(botPos, cand, kBotRadius))
                return false;
            try
            {
                if (Physics.CheckSphere(cand, kBotRadius, kApDefaultMask))
                    return false;
            }
            catch (Exception) { return false; }
            return true;
        }

        // Clearance-checked wedge back-off target (Dec 12).
        // Order: own segment centre (the old target, now checked),
        // nearest clear route centre behind, last clear position
        // (recent traversed positions, newest first). Returns
        // false when nothing clear exists -- the caller logs and
        // leaves the bot to the stall -> return/teleport backstop
        // instead of aiming it at a blocked centre.
        static bool TryClearanceCheckedBackoff(Robot bot, Vector3 botPos,
            int cur, int pos, out Vector3 target, out string kind)
        {
            target = Vector3.zero;
            kind = null;
            Vector3 cand;
            if (TryGetSegmentCentre(cur, out cand) &&
                IsClearBackoffCandidate(botPos, cand))
            {
                target = cand;
                kind = "seg " + cur + " centre";
                return true;
            }
            if (pos > 0 && bot.Global_path != null)
            {
                int stop = pos - 8;
                if (stop < 0)
                    stop = 0;
                for (int i = pos - 1; i >= stop; i--)
                {
                    int seg = bot.Global_path[i];
                    if (TryGetSegmentCentre(seg, out cand) &&
                        IsClearBackoffCandidate(botPos, cand))
                    {
                        target = cand;
                        kind = "route centre behind (seg " + seg + ")";
                        return true;
                    }
                }
            }
            for (int k = 1; k <= s_recentFilled; k++)
            {
                cand = s_recentPos[
                    (s_recentNext - k + s_recentPos.Length) % s_recentPos.Length];
                if (IsClearBackoffCandidate(botPos, cand))
                {
                    target = cand;
                    kind = "last clear position";
                    return true;
                }
            }
            return false;
        }

        // PORTAL-CROSSING FIX (Nov 22): break the portal-centre <->
        // next-segment-centre limit cycle (E2D820BC flight diagnosis).
        //
        // The stock cycle, decoded from the decompile: DoPathFollowPreDefined
        // (L101683) branch 6 fires when the bot's segment == Global_path[index]
        // and aims at the portal centre (GetTargetPointFromPortal, L101753)
        // when the next centre is not visible, flag=true; when the bot comes
        // within 1.0 m of the portal centre it re-aims at Global_path[index]'s
        // centre and clears the flag; MaybeAdvanceSegment (L101781) advances
        // the index every 0.2 s when Global_path[index+1] is merely visible
        // and sets dest to that segment's centre. The resync (above) pins the
        // index back, so the destination flips portal centre <-> next centre
        // every frame and the bot never moves -- and because the two aim
        // points are ~59 degrees apart at 803->41, the constant-magnitude
        // AddForce (DoPathfindMovement, L91810) never builds velocity in
        // either direction. All four E2D820BC stalls share this signature;
        // the blocker differs per stall (buried centre, doorway jamb,
        // glass), the cycle is common.
        //
        // This runs in the DoPathFollow postfix, after ResyncPathIndex and
        // before LogDestination, so the log records the overridden
        // destination. DoPathfindMovement runs before DoPathFollow each
        // FixedUpdate, so the override set here is the destination the
        // NEXT movement frame flies toward -- the stock re-aim still fires
        // inside DoPathFollow, but its destination never survives to a
        // movement frame. Four cases, all fail-open (any missing data
        // leaves the stock destination alone):
        //   A. Doorway hold: the traversing leg is a crossings-table
        //      DOORWAY entry (1442->1437, 1706->1707, 42->807, 217->213)
        //      and the stock destination is that leg's portal centre or
        //      its next segment's centre -- hold the baked crossing
        //      point until the bot's segment changes. The portal centre
        //      is buried (1442->1437) or jamb-blocked (1706->1707); the
        //      next centre is the same buried point. Does NOT fight the
        //      movement prefix: while the prefix is staging an approach
        //      waypoint its destination is the approach/crossing, never
        //      the portal/next centre, so this case only fires once the
        //      prefix has handed control back.
        //   B. Cycle-break (non-doorway legs): the destination is the
        //      next segment's centre, the portal flag is false (the
        //      <1.0 m re-aim just cleared it), and the bot is within
        //      1.0 m of the portal centre -- replace the re-aim target
        //      with a point 1.5 m BEYOND the portal plane along the
        //      route (portal centre + normalised next-centre-minus-
        //      portal-centre * 1.5), re-asserted every frame until the
        //      segment changes. The bot gets a sustained push through
        //      the plane instead of oscillating. (803->41, and the
        //      glass-stall signature -- the glass itself is fix #5's
        //      scope; this only breaks the cycle, it does not make the
        //      bot pass the pane.)
        //   C. Far-centre cycle-break (any leg, any level): the
        //      destination is a route segment at pos+2 or beyond (a
        //      visibility advance the bot has not earned by crossing
        //      the current leg's portal) -- redirect it to the
        //      push-through point (the current leg's portal centre,
        //      or its baked crossing on a doorway leg, pushed 1.5 m
        //      beyond the plane along the portal normal), so the bot
        //      stays on the portal line until it is through instead
        //      of being pulled to a far segment's centre 14 m away
        //      (1707: 1322's centre). Generalised Nov 23: the old
        //      clamp only fired within 3.0 m of a
        //      baked doorway crossing, so a far-centre destination on
        //      a plain leg flipped against the portal-centre re-aim
        //      every steering cycle and the bot coasted to a stop in
        //      open space 13.4 m from the portal. The gate is now the
        //      destination itself, not the doorway table, and the
        //      target is the push-through point, not the portal
        //      centre -- the portal centre and the push-through point
        //      are ~1.5 m apart, so the force builds in one
        //      direction where the far centre and the portal centre
        //      were far apart and cancelled.
        //   D. Own-centre cycle-break (any leg, any level; Dec 6
        //      seg-8 stall): the destination is the bot's OWN
        //      segment centre (pos) while traversing a leg (pos+1
        //      exists). The stock follower resolves the destination
        //      via Global_path[Global_path_index], and ResyncPathIndex
        //      pins the index to pos while the portal flag is false
        //      -- so the pin makes the destination the bot's own
        //      centre, and the destination flips portal centre <->
        //      own centre every tick. The two aims are ~15 m apart
        //      on 8->791, so the force cancels and the bot coasts
        //      to a stop in open space 13.4 m from the portal, then
        //      drifts back to its own centre and stops there. The
        //      gate is the destination itself, like Case C: redirect
        //      it to the same push-through point Case C uses (the
        //      leg's portal centre, or its baked crossing on a
        //      doorway leg, pushed 1.5 m beyond the plane along the
        //      portal normal), re-asserted every frame until the
        //      segment changes. The own centre is never a useful aim
        //      while traversing a leg (it points back the way the
        //      bot came), so this fires on the first own-centre
        //      frame -- no flip detection is needed, and the
        //      portal-centre frames need no override (the portal
        //      centre and the push-through point are ~1.5 m apart,
        //      so the force builds in one direction on every
        //      frame). Does NOT fight the movement prefix: a staged
        //      chute/doorway/ridge waypoint is never the own
        //      centre, so this only corrects the stock follower's
        //      own-centre re-aim.
        internal static void HoldPortalLine(Robot bot)
        {
            try
            {
                if (bot.Global_path == null || bot.Global_path_length <= 0)
                    return;
                int len = bot.Global_path_length;
                int idx = bot.Global_path_index;
                int cur = bot.m_current_segment;
                if (cur < 0 || idx < 0 || idx >= len)
                    return;
                // Fix B (Nov 23): the leg is the leg the bot is
                // TRAVERSING -- its own route position to the next
                // route segment -- read by scanning Global_path for
                // the bot's segment (FindRoutePosition), NOT from
                // Global_path_index. The old index read plus the
                // cur != fromSeg early return meant the hold exited
                // on every frame where ResyncPathIndex had pinned the
                // index to pos+1 (every m_target_is_portal==true
                // frame): the 1442->1437 and 42->807 holds fired 0x
                // in the c0472d38 flight. The scan is duplicate-aware
                // (same as the resync), so a spliced detour's second
                // pass through a segment reads the right leg.
                int pos = FindRoutePosition(bot, cur, idx);
                if (pos < 0 || pos + 1 >= len)
                {
                    // Off-route (or at the route end): a latched
                    // beeline aim still re-asserts if its cast is
                    // clear -- it pulls the bot back through the
                    // opening it overshot instead of leaving the
                    // stock aim to pin it on glass. Release
                    // conditions inside clear the latch otherwise.
                    if (s_beelineLatchValid)
                        TryReassertBeelineLatch(bot, bot.transform.position,
                            cur, pos, null);
                    return;
                }
                int fromSeg = bot.Global_path[pos];
                int toSeg = bot.Global_path[pos + 1];
                // Override arbitration latch (Dec 11): re-assert the
                // latched exit-aligned aim frame-final, before
                // Cases A-D can stage a competing aim for the same
                // crossing. A different leg releases the latch.
                if (s_exitAlignLatchValid)
                {
                    if (fromSeg == s_exitAlignLatchFrom &&
                        toSeg == s_exitAlignLatchTo &&
                        !IsRidgeLeg(GetTable(), fromSeg, toSeg))
                    {
                        SetDestination(bot, s_exitAlignLatchDest,
                            "portal-crossing exit-aligned aim " + fromSeg + "->" + toSeg);
                        return;
                    }
                    // Leg changed, or a ridge leg owns the crossing
                    // (Dec 13): release and fall through.
                    s_exitAlignLatchValid = false;
                    s_exitAlignLatchFrom = -1;
                    s_exitAlignLatchTo = -1;
                }
                Vector3 botPos = bot.transform.position;
                Vector3 dest = bot.m_next_destination_position;
                CrossingsTable table = GetTable();
                DoorwayEntry dw = null;
                if (table != null)
                {
                    foreach (DoorwayEntry e in table.Doorways)
                    {
                        if ((e.From == fromSeg && e.To == toSeg) ||
                            (e.From == toSeg && e.To == fromSeg))
                        { dw = e; break; }
                    }
                }
                // Beeline latch (Dec 12): re-assert a latched
                // Case F aim frame-final, ahead of Cases A-E.
                // The exit-aligned latch above keeps priority
                // (the two never legitimately coexist: Case E
                // only fires when no beeline was selected).
                if (s_beelineLatchValid &&
                    TryReassertBeelineLatch(bot, botPos, cur, pos, dw))
                    return;
                Vector3 pc;
                if (!GetPortalCentre(bot, fromSeg, toSeg, out pc))
                    return;
                Vector3 toCentre;
                bool haveToCentre = TryGetSegmentCentre(toSeg, out toCentre);
                // Portal normal (Fix B): the direction through the
                // plane toward the next segment, from the shared
                // portal quad. Fail-open to "unknown" -- the cases
                // below fall back to their old behaviour without it.
                Vector3 portalNormal;
                bool haveNormal = GetPortalNormal(fromSeg, toSeg, out portalNormal);
                // Case F -- indoor beeline lookahead (Dec 11,
                // napalm-room loop). A room subdivided into a grid
                // of thin segments (centres 0.8-3 m apart, some
                // centres inside glass/frame collision) makes the
                // stock centre-to-centre follower squiggle: at
                // 11-12 m/s the bot overshoots each 2 m waypoint,
                // re-enters an early route segment, and
                // ResyncPathIndex pulls the index back to the
                // route origin -- the loop restarts (flight Dec 11
                // ~20:02: 424->422->420->418->394->374->918->
                // 374->376->378->400->424, dist to key stuck
                // ~130-145, no wedge). The glass detour splice
                // makes it worse: the route itself backtracks
                // through the grid. Jason: one way in, one way
                // out, beeline. So: when the destination is a
                // nearby route segment centre (small-segment
                // grid, not a portal aim, not a doorway leg, no
                // chute active, indoors), aim at the FURTHEST
                // route centre ahead with a clear sphere-cast at
                // bot radius -- the same lookahead pattern the
                // outdoor Autopilot uses. A pane the body cannot
                // pass blocks the cast, so the beeline only
                // shortcuts through real openings; when nothing
                // further is clear, stock centre-following stands.
                // Runs before Cases A/B/C (Dec 12: ahead of the
                // Case B portal-crossing override that stole the
                // beeline aim mid-grid; the doorway gate above
                // keeps Case A legs untouched) so a clear far
                // centre is a beeline, not a clamp or a portal
                // push; an unclear far centre still falls
                // through to Cases B/C as before. The selected
                // aim is latched (see s_beelineLatchValid).
                if (dw == null && !GetTargetIsPortal(bot) &&
                    !IsTerrainCube(cur) &&
                    Vector3.Distance(botPos, dest) < kBeelineDestGate)
                {
                    bool destIsRouteCentre = false;
                    for (int i = pos + 1; i < len && i <= pos + kBeelineLookaheadSegs; i++)
                    {
                        Vector3 c;
                        if (TryGetSegmentCentre(bot.Global_path[i], out c) &&
                            Vector3.Distance(dest, c) < 0.5f)
                        { destIsRouteCentre = true; break; }
                    }
                    // Small-segment grid gate: the traversing leg
                    // or the next leg is short (centres
                    // < 4 m apart). Normal corridors (centres
                    // 6-18 m apart, e.g. 42->807->808->43) never
                    // beeline -- stock centre-following already
                    // flies them clean and a far aim only adds
                    // overshoot at the turns (sim control).
                    bool smallGrid = false;
                    if (destIsRouteCentre && pos + 2 < len)
                    {
                        Vector3 c0, c1, c2;
                        if (TryGetSegmentCentre(fromSeg, out c0) &&
                            TryGetSegmentCentre(toSeg, out c1) &&
                            TryGetSegmentCentre(bot.Global_path[pos + 2], out c2))
                        {
                            smallGrid =
                                Vector3.Distance(c0, c1) < kSmallGridSpacing ||
                                Vector3.Distance(c1, c2) < kSmallGridSpacing;
                        }
                    }
                    if (smallGrid)
                    {
                        bool chuteActiveF = IsSidecarLegActive(fromSeg, toSeg, botPos);
                        if (!chuteActiveF)
                        {
                            float destDist = Vector3.Distance(botPos, dest);
                            int scanEnd = pos + kBeelineLookaheadSegs;
                            if (scanEnd > len - 1)
                                scanEnd = len - 1;
                            for (int j = scanEnd; j >= pos + 2; j--)
                            {
                                Vector3 cand;
                                if (!TryGetSegmentCentre(bot.Global_path[j], out cand))
                                    continue;
                                float candDist = Vector3.Distance(botPos, cand);
                                if (candDist > kBeelineMaxDist ||
                                    candDist < destDist + 0.5f)
                                    continue;
                                if (!IsSphereCastClear(botPos, cand, kBotRadius))
                                    continue;
                                // Latch the beeline aim (Dec 12):
                                // re-asserted each frame ahead of
                                // Cases A-E until a release
                                // condition fires, so a portal-
                                // crossing override cannot steal
                                // it mid-grid at speed.
                                s_beelineLatchDest = cand;
                                s_beelineLatchTargetSeg = bot.Global_path[j];
                                s_beelineLatchGoalSeg = bot.Global_path[len - 1];
                                s_beelineLatchValid = true;
                                SetDestination(bot, cand,
                                    "indoor-beeline latch " + fromSeg + "->" +
                                    bot.Global_path[j] + " (route pos " + j + ")");
                                return;
                            }
                        }
                    }
                }
                // Case A -- doorway hold.
                if (dw != null)
                {
                    bool atPortal = Vector3.Distance(dest, pc) < 0.5f;
                    bool atNext = haveToCentre &&
                        Vector3.Distance(dest, toCentre) < 0.5f;
                    if (atPortal || atNext)
                    {
                        // Fix B, bug (2): once the bot is within
                        // push-through range of the crossing, aim
                        // 1.5 m beyond the plane along the portal
                        // normal instead of parking on the crossing.
                        // (The movement prefix does the same when it
                        // stages the crossing; this covers the frames
                        // where the prefix has handed control back.)
                        if (haveNormal &&
                            Vector3.Distance(botPos, dw.Crossing) < kPushThroughRange)
                        {
                            SetDestination(bot, dw.Crossing + portalNormal * kPushThroughDistance,
                                "portal-crossing doorway-push-through " + fromSeg + "->" + toSeg);
                        }
                        else
                        {
                            SetDestination(bot, dw.Crossing,
                                "portal-crossing doorway-hold " + fromSeg + "->" + toSeg);
                        }
                        return;
                    }
                    // Else fall through to case C (MaybeAdvance clamp).
                }
                else
                {
                    // Case B -- cycle-break (non-doorway legs only).
                    if (haveToCentre &&
                        Vector3.Distance(dest, toCentre) < 0.5f &&
                        !GetTargetIsPortal(bot) &&
                        Vector3.Distance(botPos, pc) < 1.0f)
                    {
                        // Fix B, bug (3): push along the PORTAL
                        // NORMAL, not (toCentre - pc). The old
                        // direction is the line from the portal
                        // centre to the next segment's centre, which
                        // at 28->1706 pointed mostly UP (+1.41 m in
                        // y, only -0.51 m in z) -- sideways into the
                        // jamb, barely 0.1 m past the plane -- while
                        // Case C pulled down to the portal centre and
                        // the stock dest pulled at 1706's centre: a
                        // three-way limit cycle. The normal is the
                        // direction through the plane. Fall back to
                        // the old direction only when the quad cannot
                        // be read.
                        Vector3 dir;
                        if (haveNormal)
                        {
                            dir = portalNormal;
                        }
                        else
                        {
                            dir = toCentre - pc;
                            if (dir.sqrMagnitude < 1e-6f)
                                dir = toCentre - botPos;
                            if (dir.sqrMagnitude < 1e-6f)
                                return;
                            dir.Normalize();
                        }
                        SetDestination(bot, pc + dir * 1.5f,
                            "portal-crossing " + fromSeg + "->" + toSeg);
                        return;
                    }
                }
                // Case C -- far-centre cycle-break (any leg, any
                // level). Generalised Nov 23: the old
                // clamp only fired within 3.0 m of a baked doorway
                // crossing, so a far-centre destination on a plain leg
                // flipped against the portal-centre re-aim every
                // steering cycle and the constant-magnitude AddForce
                // cancelled -- the bot coasted to a stop in OPEN SPACE
                // 13.4 m from the portal (492 stuck-watch lines, zero
                // recovery: the stock reset never fired, stay peaked
                // at 23). The gate is now the destination itself, not
                // the doorway table: when the bot is still in the
                // traversing leg's fromSeg and its destination is the
                // centre of a route segment at pos+2 or beyond (a
                // visibility advance the bot has not earned by crossing
                // the current leg's portal -- MaybeAdvanceSegment
                // advances the index on mere visibility), redirect it
                // to the push-through point the other cases already
                // use (the current leg's portal centre, or its baked
                // crossing on a doorway leg, pushed 1.5 m beyond the
                // plane along the portal normal). The two aims the
                // cycle alternated between (portal centre, far centre)
                // are far apart, so the force cancelled; the portal
                // centre and the push-through point are ~1.5 m apart,
                // so the force builds in one direction and the bot
                // crosses. Does NOT fire when the destination is
                // already the portal centre, the next (pos+1) centre,
                // or a staged crossing/approach from the movement
                // prefix: those are never a pos+2-or-beyond centre
                // (the loop starts at pos+2), and the prefix always
                // gets the first word each movement frame, so a staged
                // waypoint is never overridden here -- this only
                // corrects the stock follower's far-centre re-aim.
                // No crossings-table dependency: the clamp reads only
                // the route, the portal quad, and segment centres, so
                // it applies on any leg of any level, table or not.
                for (int i = pos + 2; i < len; i++)
                {
                    Vector3 far;
                    if (!TryGetSegmentCentre(bot.Global_path[i], out far))
                        continue;
                    if (Vector3.Distance(dest, far) < 0.5f)
                    {
                        Vector3 clampTarget;
                        if (dw != null)
                        {
                            clampTarget = haveNormal
                                ? dw.Crossing + portalNormal * kPushThroughDistance
                                : dw.Crossing;
                        }
                        else
                        {
                            clampTarget = haveNormal
                                ? pc + portalNormal * kPushThroughDistance
                                : pc;
                        }
                        SetDestination(bot, clampTarget,
                            "portal-crossing far-centre clamp " + fromSeg + "->" + toSeg);
                        return;
                    }
                }
                // Case E -- exit-aligned portal aim (any leg, any
                // level; Dec 6 seg-8 stall). Case D never fires
                // on 8->791, and the portal centre is the wrong
                // aim there anyway. WHY Case D never fires:
                // its gate tests whether the destination is
                // the bot's own segment centre (within 0.5 m),
                // but on this leg the destination is the seg-8
                // chute's last waypoint (514.0, 52.0, 566.5),
                // which is 28.7 m from the true seg-8 centre
                // (488.9, 49.0, 553.1) -- the waypoint was
                // mislabelled as the seg-8 centre in the
                // analysis, but it is a waypoint near the
                // north edge of seg 8, not the centre. The
                // gate can never be satisfied by a chute
                // waypoint. And even if it fired, it would
                // aim at the portal centre (520.1, 49.0,
                // 553.1), which is 16.8 m SOUTH of the only
                // exit out of the 0.5 m seg-791 slab (the
                // 791->792 doorway at Z ~569.4) -- aiming at
                // the portal centre points the bot AWAY from
                // the exit. This rule does not depend on the
                // destination at all: when the onward exit
                // (toSeg->nextSeg portal centre) projected
                // onto this portal's plane is offset from
                // the portal centre by more than
                // kExitAlignThreshold, aim at the point on
                // this portal's face that lines up with the
                // exit (the projection, clamped inside the
                // quad), pushed 1.5 m beyond the plane along
                // the portal normal -- the same push-through
                // point the other cases use. Re-asserted
                // every frame until the segment changes, so
                // the re-aim HOLDS persistently through the
                // slit. General: reads only the route, the
                // portal quads, and the portal normal -- no
                // segment numbers or coordinates are
                // hardcoded. Runs before Case D so the
                // exit-aligned aim wins over the portal-
                // centre aim on a misaligned leg; on an
                // aligned leg it no-ops and Case D works as
                // before. Does not override an active chute:
                // the chute owns the destination while it
                // applies (blade avoidance in seg 8), and
                // Case E only fires once the chute has
                // handed back to stock. Does not fire when
                // the bot is already at the portal (within
                // push-through range) -- the crossing point
                // is already set by then.
                if (haveNormal && pos + 2 < len &&
                    Vector3.Distance(botPos, pc) > kPushThroughRange)
                {
                    int nextSeg = bot.Global_path[pos + 2];
                    Vector3 exitCentre;
                    if (GetPortalCentre(bot, toSeg, nextSeg, out exitCentre))
                    {
                        bool chuteActive = IsSidecarLegActive(fromSeg, toSeg, botPos);
                        // Ridge ownership (Dec 13): a table ridge
                        // leg's climb sequence owns the crossing;
                        // the exit-aligned aim points low across
                        // the slope the climb exists to clear, and
                        // latching it blocks the prefix ridge
                        // staging for the whole leg. Defer the way
                        // Case E defers to an active chute. A
                        // doorway leg is NOT deferred (Dec 11: the
                        // baked crossing alone wedged there).
                        bool ridgeLeg = IsRidgeLeg(table, fromSeg, toSeg);
                        if (!chuteActive && !ridgeLeg)
                        {
                            Vector3 toExit = exitCentre - pc;
                            float along = Vector3.Dot(toExit, portalNormal);
                            Vector3 proj = exitCentre - portalNormal * along;
                            float offset = Vector3.Distance(proj, pc);
                            if (offset > kExitAlignThreshold)
                            {
                                Vector3 faceAim;
                                if (TryClampPointToPortalQuad(bot, fromSeg, toSeg, proj, kPortalAimInset, out faceAim))
                                {
                                    // Latch this aim for the leg
                                    // (override arbitration, Dec 11):
                                    // the doorway rule must not
                                    // alternate against it next tick.
                                    s_exitAlignLatchDest = faceAim + portalNormal * kPushThroughDistance;
                                    s_exitAlignLatchFrom = fromSeg;
                                    s_exitAlignLatchTo = toSeg;
                                    s_exitAlignLatchValid = true;
                                    SetDestination(bot, s_exitAlignLatchDest,
                                        "portal-crossing exit-aligned aim " + fromSeg + "->" + toSeg);
                                    return;
                                }
                            }
                        }
                    }
                }
                // Case D -- own-centre cycle-break (any leg, any
                // level; Dec 6 seg-8 stall). The gate is the
                // destination itself, like Case C: when it is the
                // bot's own segment centre while traversing a leg
                // (pos+1 exists), redirect it to the same
                // push-through point Case C uses, re-asserted every
                // frame until the segment changes. The own centre
                // is never a useful aim while traversing a leg.
                Vector3 ownCentre;
                if (TryGetSegmentCentre(fromSeg, out ownCentre) &&
                    Vector3.Distance(dest, ownCentre) < 0.5f)
                {
                    Vector3 holdTarget;
                    if (dw != null)
                    {
                        holdTarget = haveNormal
                            ? dw.Crossing + portalNormal * kPushThroughDistance
                            : dw.Crossing;
                    }
                    else
                    {
                        holdTarget = haveNormal
                            ? pc + portalNormal * kPushThroughDistance
                            : pc;
                    }
                    SetDestination(bot, holdTarget,
                        "portal-crossing own-centre hold " + fromSeg + "->" + toSeg);
                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] HoldPortalLine failed: " + ex.ToString());
            }
        }

        // No-progress recovery (Dec 6, seg-8 stall, defense in
        // depth). Runs in the DoPathFollow postfix, after
        // HoldPortalLine and the terrain lift, before LogDestination
        // -- so the log records the re-aim. Fires when the bot has
        // not moved more than kNoProgressMoveDistance (0.5 m) in
        // kNoProgressWindowSeconds (5 s) while a destination more
        // than 1 m away is set: the bot is stalled on a constant aim
        // (a limit cycle Case D does not cover, or a physically
        // blocked portal). The action is a re-aim at the traversing
        // leg's push-through point (the portal centre, or its baked
        // crossing on a doorway leg, pushed 1.5 m beyond the plane
        // along the portal normal) -- the portal line, which is the
        // one direction that is clear in a tube. If there is no
        // traversing leg or no portal centre, it logs and resets the
        // anchor without re-aiming (fail-open: the stock destination
        // stands). Positional movement ONLY counts as progress (the
        // Dec 2 prefix recovery counts route-index changes as
        // progress, and the index flips every frame during the seg-8
        // stall, so that recovery never fired). Does NOT run on
        // bnode-chain frames (the postfix returns early on
        // chain-active frames before reaching here). A stale anchor
        // (> 60 s, e.g. level load / bot deactivated and
        // re-released) resets without firing. Re-arms after firing
        // so a still-stuck bot fires again after another window.
        // Internal (not private): the DoPathFollow postfix calls it.
        internal static void NoProgressRecovery(Robot bot)
        {
            try
            {
                if (bot.Global_path == null || bot.Global_path_length <= 0)
                {
                    s_noProgressArmed = false;
                    s_recoveryHoldValid = false;
                    s_recoveryBackoffValid = false;
                    return;
                }
                Vector3 botPos = bot.transform.position;
                Vector3 dest = bot.m_next_destination_position;
                float now = Time.time;
                // Recent traversed positions for the clearance-
                // checked back-off retreat (Dec 12).
                RecordRecentPosition(botPos);
                // Recovery back-off (Dec 7, teleport-count job): the
                // escalation's retreat to the current segment's
                // centre, re-asserted every frame until the bot moves
                // toward it, changes segment, the goal changes, or
                // the back-off times out. Then the back-off clears
                // and stock re-derives the dest (the bot re-approaches
                // the portal from a clean centred position).
                if (s_recoveryBackoffValid)
                {
                    int boCur = bot.m_current_segment;
                    int boGoal = -1;
                    if (bot.Global_path != null && bot.Global_path_length > 0)
                        boGoal = bot.Global_path[bot.Global_path_length - 1];
                    bool boDone = (boCur != s_recoveryBackoffSeg) ||
                        (boGoal != s_recoveryBackoffGoalSeg) ||
                        (Vector3.Distance(botPos, s_recoveryBackoffTarget) <= kRecoveryBackoffReach) ||
                        (now - s_recoveryBackoffStartTime >= kRecoveryBackoffSeconds);
                    if (boDone)
                    {
                        s_recoveryBackoffValid = false;
                    }
                    else
                    {
                        SetDestination(bot, s_recoveryBackoffTarget, "no-progress recovery back-off");
                        return;
                    }
                }
                // Recovery hold (Dec 7): re-assert the recovery aim
                // every frame while the bot is still in the same
                // segment and the goal/path hasn't changed. This is
                // what makes the recovery steer -- a one-frame re-aim
                // is discarded by ClearStalePortalFlag. The hold is
                // the last destination writer in the frame on
                // non-chain frames (NoProgressRecovery runs after
                // HoldPortalLine and the terrain lift in the postfix).
                if (s_recoveryHoldValid)
                {
                    int holdCur = bot.m_current_segment;
                    int holdGoal = -1;
                    if (bot.Global_path != null && bot.Global_path_length > 0)
                        holdGoal = bot.Global_path[bot.Global_path_length - 1];
                    bool holdDone = (holdCur != s_recoveryHoldSeg) ||
                        (holdGoal != s_recoveryHoldGoalSeg) ||
                        (Vector3.Distance(botPos, s_recoveryHoldTarget) <= 1.0f);
                    if (holdDone)
                    {
                        s_recoveryHoldValid = false;
                    }
                    else
                    {
                        // (Dec 7, teleport-count job): hold escalation.
                        // The hold is failing -- the bot has not
                        // approached the hold target for 5 s, so it is
                        // wedged, not just slow. Back off to the
                        // current segment's centre (open space) to
                        // free the wedge, then re-approach.
                        float holdDistNow = Vector3.Distance(botPos, s_recoveryHoldTarget);
                        if (now - s_recoveryHoldStartTime >= kRecoveryHoldEscalateSeconds &&
                            s_recoveryHoldStartDist - holdDistNow < kNoProgressMoveDistance)
                        {
                            // Clearance-checked back-off (Dec 12):
                            // own centre only if cast-clear with
                            // endpoint clearance and a real retreat
                            // distance; else route centre behind /
                            // last clear position.
                            Vector3 backoff;
                            string backoffKind;
                            int holdPos = FindRoutePosition(bot, holdCur,
                                bot.Global_path_index);
                            bool haveBackoff = TryClearanceCheckedBackoff(
                                bot, botPos, holdCur, holdPos,
                                out backoff, out backoffKind);
                            if (haveBackoff)
                            {
                                s_recoveryBackoffTarget = backoff;
                                s_recoveryBackoffSeg = holdCur;
                                s_recoveryBackoffGoalSeg = holdGoal;
                                s_recoveryBackoffStartTime = now;
                                s_recoveryBackoffValid = true;
                                s_recoveryHoldValid = false;
                                SetDestination(bot, backoff, "no-progress recovery back-off");
                                Debug.Log("[GuidebotSteering] no-progress recovery escalation: hold target " +
                                    s_recoveryHoldTarget.ToString() + " not approached in " +
                                    kRecoveryHoldEscalateSeconds.ToString("F1", CultureInfo.InvariantCulture) +
                                    " s (bot wedged in seg " + holdCur + ") -- backing off to " +
                                    backoffKind + " " + backoff.ToString() +
                                    " (clearance-checked)");
                                return;
                            }
                            // No clearance-clear back-off exists:
                            // log it, drop the failing hold and
                            // re-arm, so the stall -> return/
                            // teleport backstop owns the bot
                            // instead of a blocked centre aim.
                            Debug.Log("[GuidebotSteering] no-progress recovery escalation: no clearance-clear back-off from seg " +
                                holdCur + " at " + botPos.ToString() +
                                " -- dropping hold, stall backstop owns recovery");
                            s_recoveryHoldValid = false;
                            s_noProgressAnchorPos = botPos;
                            s_noProgressAnchorTime = now;
                            s_noProgressAnchorDest = dest;
                            s_noProgressAnchorDestDist =
                                Vector3.Distance(botPos, dest);
                            return;
                        }
                        SetDestination(bot, s_recoveryHoldTarget, "no-progress recovery hold");
                        return;
                    }
                }
                if (!s_noProgressArmed)
                {
                    s_noProgressAnchorPos = botPos;
                    s_noProgressAnchorTime = now;
                    s_noProgressAnchorDest = dest;
                    s_noProgressAnchorDestDist = Vector3.Distance(botPos, dest);
                    s_noProgressArmed = true;
                    return;
                }
                // At the destination: not a stall. Reset the anchor.
                if (Vector3.Distance(dest, botPos) <= 1.0f)
                {
                    s_noProgressAnchorPos = botPos;
                    s_noProgressAnchorTime = now;
                    s_noProgressAnchorDest = dest;
                    s_noProgressAnchorDestDist = Vector3.Distance(botPos, dest);
                    return;
                }
                // Progress (Dec 7, teleport-count job, T7): the old
                // test reset the anchor on GROSS movement (> 0.5 m
                // from the anchor), so a bot oscillating in place --
                // moving back and forth but never getting closer to
                // its destination -- reset the anchor forever and the
                // recovery never fired, while the stall sensor (net
                // displacement over 12 s) still fired (flight 11 T7:
                // the bot moved at 1.55 m/s but oscillated between the
                // portal centre and the next segment centre and made
                // no net progress). Progress now means getting CLOSER
                // to the destination: reset only when the bot's
                // distance to the dest has shrunk by > 0.5 m since
                // the anchor was set. A changed destination (> 1.0 m
                // from the anchored dest) also resets the anchor --
                // the old progress measurement is invalid for a new
                // dest.
                if (Vector3.Distance(dest, s_noProgressAnchorDest) > 1.0f)
                {
                    s_noProgressAnchorPos = botPos;
                    s_noProgressAnchorTime = now;
                    s_noProgressAnchorDest = dest;
                    s_noProgressAnchorDestDist = Vector3.Distance(botPos, dest);
                    return;
                }
                float destDistNow = Vector3.Distance(botPos, dest);
                if (s_noProgressAnchorDestDist - destDistNow > kNoProgressMoveDistance)
                {
                    s_noProgressAnchorPos = botPos;
                    s_noProgressAnchorTime = now;
                    s_noProgressAnchorDest = dest;
                    s_noProgressAnchorDestDist = destDistNow;
                    return;
                }
                float waited = now - s_noProgressAnchorTime;
                // Stale anchor (level load / deactivation / long
                // pause): reset without firing.
                if (waited > kNoProgressStaleSeconds)
                {
                    s_noProgressAnchorPos = botPos;
                    s_noProgressAnchorTime = now;
                    s_noProgressAnchorDest = dest;
                    s_noProgressAnchorDestDist = Vector3.Distance(botPos, dest);
                    return;
                }
                // (Dec 7, teleport-count job): a wedged bot -- in wall
                // contact AND nearly still -- fires on a shorter window.
                // The stock wall-contact trigger (3 stuck-resets) fires
                // ~5-6 s after wedging, faster than the 12 s free-space
                // sensor, so a 5 s window is too slow for a hard wedge
                // (flight 11 T4/T5). A wedged bot is clearly stuck, not
                // just pausing, so 3 s is safe. The window reduction
                // applies in terrain too (it requests the chain sooner
                // for a 1252-style blockage); only the direct back-off
                // below is indoor-only.
                bool wedged = GetCollidedStayCount(bot) > 0 &&
                    GetBotVelocity(bot).sqrMagnitude < 0.25f; // |v| < 0.5 m/s
                float window = wedged ? kRecoveryWedgedWindowSeconds : kNoProgressWindowSeconds;
                if (waited < window)
                    return;
                // Fire: re-aim at the traversing leg's push-through
                // point (same point Case D holds).
                int len = bot.Global_path_length;
                int cur = bot.m_current_segment;
                int pos = FindRoutePosition(bot, cur, bot.Global_path_index);
                Vector3 target = Vector3.zero;
                string legName = "?->?";
                bool haveTarget = false;
                Vector3 pushNormal = Vector3.zero;
                bool havePushNormal = false;
                if (pos >= 0 && pos + 1 < len)
                {
                    int fromSeg = bot.Global_path[pos];
                    int toSeg = bot.Global_path[pos + 1];
                    legName = fromSeg + "->" + toSeg;
                    Vector3 pc;
                    if (GetPortalCentre(bot, fromSeg, toSeg, out pc))
                    {
                        Vector3 normal;
                        bool haveNormal = GetPortalNormal(fromSeg, toSeg, out normal);
                        pushNormal = normal;
                        havePushNormal = haveNormal;
                        CrossingsTable table = GetTable();
                        DoorwayEntry dw = null;
                        if (table != null)
                        {
                            foreach (DoorwayEntry e in table.Doorways)
                            {
                                if ((e.From == fromSeg && e.To == toSeg) ||
                                    (e.From == toSeg && e.To == fromSeg))
                                { dw = e; break; }
                            }
                        }
                        if (dw != null)
                        {
                            target = haveNormal
                                ? dw.Crossing + normal * kPushThroughDistance
                                : dw.Crossing;
                        }
                        else
                        {
                            target = haveNormal
                                ? pc + normal * kPushThroughDistance
                                : pc;
                        }
                        haveTarget = true;
                    }
                }
                if (haveTarget)
                {
                    // Level clamp (Dec 7, 1252 stall): when the
                    // portal normal is mostly horizontal (a vertical
                    // portal -- a doorway/wall opening, not a
                    // floor/ceiling portal), the push-through point
                    // must be at the bot's current height, not at the
                    // portal centre's height. The portal centre can
                    // sit inside solid collision -- the 1252->1247
                    // centre at y=68.0 is inside the chunk-11 slab at
                    // y 67.5-68.0 -- and a bot steering at a point
                    // inside solid can never reach it. Level flight
                    // lets the bot slide through the portal at its
                    // current height instead of climbing into the
                    // slab. Do not clamp for a floor/ceiling portal
                    // (|normal.y| >= 0.5): there the height IS the
                    // traversal.
                    if (havePushNormal && Mathf.Abs(pushNormal.y) < 0.5f)
                        target.y = botPos.y;
                    // (Dec 7, teleport-count job): a wedged bot goes
                    // straight to the back-off -- the push-through hold
                    // cannot free a bot pinned against a wall, and the
                    // wall-contact trigger fires before a 5 s hold
                    // escalation (flight 11 T4/T5). Back off to the
                    // current segment's centre now. Indoor only: a
                    // wedged bot in TERRAIN needs the chain request
                    // below (the 1252 fix), not a back-off -- the
                    // back-off would bypass the chain and leave the bot
                    // on the blocked BFS portal. The hold (and its
                    // escalation) remain for bots that are stalled but
                    // not wedged.
                    if (wedged && !IsTerrainCube(cur))
                    {
                        LevelData wLd = null;
                        try { wLd = GameManager.m_level_data; } catch (Exception) { }
                        if (wLd != null && wLd.Segments != null &&
                            cur >= 0 && cur < wLd.Segments.Length)
                        {
                            // (Dec 7, seg-41 wedge job, Fix 5):
                            // wedge-cycle escalation. The leg the bot
                            // is traversing, from the route (pos/len
                            // are in scope here; fromSeg/toSeg are
                            // not -- they were declared inside the
                            // pos-guard block above).
                            int wFrom = cur;
                            int wTo = -1;
                            if (bot.Global_path != null && pos >= 0 &&
                                pos < len)
                            {
                                wFrom = bot.Global_path[pos];
                                if (pos + 1 < len)
                                    wTo = bot.Global_path[pos + 1];
                            }
                            // Give-up in force for this leg: do not
                            // recover at all -- sit still so the 12 s
                            // stall -> teleport backstop can fire.
                            // Re-arm the anchor so the recovery does
                            // not spin, and return.
                            if (wFrom == s_wedgeGiveUpLegFrom &&
                                wTo == s_wedgeGiveUpLegTo &&
                                now < s_wedgeGiveUpUntil)
                            {
                                s_noProgressAnchorPos = botPos;
                                s_noProgressAnchorTime = now;
                                s_noProgressAnchorDest = dest;
                                s_noProgressAnchorDestDist =
                                    Vector3.Distance(botPos, dest);
                                return;
                            }
                            if (wFrom == s_wedgeLegFrom &&
                                wTo == s_wedgeLegTo &&
                                now - s_wedgeLastTime <=
                                    kWedgeCycleWindowSeconds)
                            {
                                s_wedgeCount++;
                            }
                            else
                            {
                                s_wedgeLegFrom = wFrom;
                                s_wedgeLegTo = wTo;
                                s_wedgeCount = 1;
                            }
                            s_wedgeLastTime = now;
                            // 3rd wedge at the same leg: the back-off
                            // and the nudge have both failed to free
                            // it. Give up for 15 s -- longer than
                            // the 12 s stall sensor -- so the
                            // teleport backstop can fire. The wedge
                            // count stays, so a further wedge at
                            // this leg after the window gives up
                            // again until the bot moves or the leg
                            // changes.
                            if (s_wedgeCount >= kWedgeGiveUpCount)
                            {
                                s_wedgeGiveUpLegFrom = wFrom;
                                s_wedgeGiveUpLegTo = wTo;
                                s_wedgeGiveUpUntil =
                                    now + kWedgeGiveUpSeconds;
                                s_recoveryBackoffValid = false;
                                s_recoveryHoldValid = false;
                                Debug.Log("[GuidebotSteering] no-progress recovery: wedge escalation -- " +
                                    s_wedgeCount + " wedges at leg " + legName +
                                    " (seg " + cur + "); giving up for " +
                                    kWedgeGiveUpSeconds.ToString("F0", CultureInfo.InvariantCulture) +
                                    " s so the stall -> teleport backstop can fire");
                                s_noProgressAnchorPos = botPos;
                                s_noProgressAnchorTime = now;
                                s_noProgressAnchorDest = dest;
                                s_noProgressAnchorDestDist =
                                    Vector3.Distance(botPos, dest);
                                return;
                            }
                            // 2nd wedge at the same leg: the back-off
                            // retreated the bot but it re-pinned at
                            // the same low height -- the portal ahead
                            // is a step-up and the bot is below the
                            // clearance. Lift it (a positional nudge)
                            // to the crossing height -- the higher of
                            // the portal dest's height and the next
                            // segment's centre height -- clamped so
                            // the sphere stays below this segment's
                            // ceiling. Then drive forward through
                            // the portal at the new height instead of
                            // backing off again.
                            if (s_wedgeCount >= kWedgeNudgeCount)
                            {
                                float nudgeY = dest.y;
                                if (wTo >= 0 && wTo < wLd.Segments.Length)
                                {
                                    float toCentreY =
                                        wLd.Segments[wTo].Center.y;
                                    if (toCentreY > nudgeY)
                                        nudgeY = toCentreY;
                                }
                                float ceilY;
                                if (TryGetSegmentMaxY(wLd, cur, out ceilY))
                                {
                                    float cap = ceilY - kBotRadius - 0.1f;
                                    if (nudgeY > cap)
                                        nudgeY = cap;
                                }
                                if (nudgeY > botPos.y + 0.1f)
                                {
                                    Vector3 nudgePos = botPos;
                                    nudgePos.y = nudgeY;
                                    if (bot.c_rigidbody != null)
                                        bot.c_rigidbody.position = nudgePos;
                                    else
                                        bot.transform.position = nudgePos;
                                    s_recoveryBackoffValid = false;
                                    s_recoveryHoldValid = false;
                                    Debug.Log("[GuidebotSteering] no-progress recovery: wedge escalation -- climb nudge at leg " +
                                        legName + " (seg " + cur + ", wedge #" + s_wedgeCount +
                                        "): lifting bot " + botPos.ToString() + " -> " +
                                        nudgePos.ToString() + " to clear the step-up, then driving to " +
                                        dest.ToString());
                                    s_noProgressAnchorPos = nudgePos;
                                    s_noProgressAnchorTime = now;
                                    s_noProgressAnchorDest = dest;
                                    s_noProgressAnchorDestDist =
                                        Vector3.Distance(nudgePos, dest);
                                    SetDestination(bot, dest,
                                        "wedge escalation climb nudge");
                                    return;
                                }
                                // Already at/above the crossing
                                // height: the nudge cannot help.
                                // Fall through to the normal back-off.
                            }
                            // Clearance-checked back-off (Dec 12):
                            // the own centre is rejected when it is
                            // cast-blocked, lacks endpoint
                            // clearance, or is inside the back-off
                            // reach (a no-op retreat); fall back to
                            // the nearest clear route centre behind
                            // / last clear position.
                            Vector3 wBackoff;
                            string wBackoffKind;
                            if (!TryClearanceCheckedBackoff(bot, botPos,
                                    cur, pos, out wBackoff, out wBackoffKind))
                            {
                                Debug.Log("[GuidebotSteering] no-progress recovery: bot wedged in seg " + cur +
                                    " (stay=" + GetCollidedStayCount(bot) +
                                    ") -- no clearance-clear back-off; leaving aim for the stall -> return/teleport backstop (" +
                                    legName + ")");
                                s_noProgressAnchorPos = botPos;
                                s_noProgressAnchorTime = now;
                                s_noProgressAnchorDest = dest;
                                s_noProgressAnchorDestDist =
                                    Vector3.Distance(botPos, dest);
                                return;
                            }
                            s_recoveryBackoffTarget = wBackoff;
                            s_recoveryBackoffSeg = cur;
                            s_recoveryBackoffGoalSeg = (len > 0) ? bot.Global_path[len - 1] : -1;
                            s_recoveryBackoffStartTime = now;
                            s_recoveryBackoffValid = true;
                            SetDestination(bot, wBackoff, "no-progress recovery back-off (wedged)");
                            Debug.Log("[GuidebotSteering] no-progress recovery: bot wedged in seg " + cur +
                                " (stay=" + GetCollidedStayCount(bot) + ") -- backing off to " +
                                wBackoffKind + " " + wBackoff.ToString() +
                                " (clearance-checked, " + legName + ")");
                            // Re-arm so a still-stuck bot fires again after another window.
                            s_noProgressAnchorPos = botPos;
                            s_noProgressAnchorTime = now;
                            s_noProgressAnchorDest = dest;
                            s_noProgressAnchorDestDist = Vector3.Distance(botPos, dest);
                            return;
                        }
                        // No back-off point (no level data / bad
                        // segment): fall through to the hold.
                    }
                    // Terrain pin back-off (Dec 13 doorway
                    // overshoot): the bot is stalled in a terrain
                    // cube and the push-through aim is cast-blocked
                    // at bot radius -- in the flight the re-created
                    // route aimed down through the terrain surface
                    // to the cube below, the hold pressed the bot
                    // into the slope, the chain request never
                    // engaged, and only the teleport backstop
                    // (player ahead) freed it, twice. A blocked aim
                    // cannot free a pin; retreat instead to the
                    // clearance-checked back-off (own centre, route
                    // centre behind, or last clear position -- the
                    // Dec 12 candidates), then re-approach. A
                    // cast-CLEAR push-through keeps the hold +
                    // chain request below unchanged. General:
                    // terrain cube + blocked cast, no segment
                    // literal. No clear back-off: fall through to
                    // the hold / chain / teleport backstop as
                    // before, logged.
                    if (IsTerrainCube(cur) &&
                        !IsSphereCastClear(botPos, target, kBotRadius))
                    {
                        Vector3 tBackoff;
                        string tBackoffKind;
                        if (TryClearanceCheckedBackoff(bot, botPos,
                                cur, pos, out tBackoff, out tBackoffKind))
                        {
                            s_recoveryBackoffTarget = tBackoff;
                            s_recoveryBackoffSeg = cur;
                            s_recoveryBackoffGoalSeg = (len > 0) ? bot.Global_path[len - 1] : -1;
                            s_recoveryBackoffStartTime = now;
                            s_recoveryBackoffValid = true;
                            s_recoveryHoldValid = false;
                            SetDestination(bot, tBackoff,
                                "no-progress recovery back-off (terrain pin)");
                            Debug.Log("[GuidebotSteering] no-progress recovery: bot pinned in terrain seg " + cur +
                                ", push-through " + target.ToString() +
                                " cast-blocked -- backing off to " +
                                tBackoffKind + " " + tBackoff.ToString() +
                                " (clearance-checked, " + legName + ")");
                            s_noProgressAnchorPos = botPos;
                            s_noProgressAnchorTime = now;
                            s_noProgressAnchorDest = dest;
                            s_noProgressAnchorDestDist =
                                Vector3.Distance(botPos, dest);
                            return;
                        }
                        Debug.Log("[GuidebotSteering] no-progress recovery: bot pinned in terrain seg " + cur +
                            ", push-through cast-blocked and no clearance-clear back-off; leaving aim for the chain / stall backstop (" +
                            legName + ")");
                    }
                    // Recovery hold (Dec 7): remember the aim so it
                    // is re-asserted every frame until the bot
                    // changes segment, the goal/path changes, or the
                    // bot reaches the target.
                    s_recoveryHoldTarget = target;
                    s_recoveryHoldSeg = cur;
                    s_recoveryHoldGoalSeg = (len > 0) ? bot.Global_path[len - 1] : -1;
                    s_recoveryHoldValid = true;
                    // (Dec 7, teleport-count job): record the hold
                    // start so the escalation can tell a failing hold
                    // (no approach to the target in 5 s) from a
                    // working one.
                    s_recoveryHoldStartPos = botPos;
                    s_recoveryHoldStartTime = now;
                    s_recoveryHoldStartDist = Vector3.Distance(botPos, target);
                    // Chain request (Dec 7, 1252 stall): the bot is
                    // stalled in an outdoor terrain segment. The
                    // stock BFS routes through a portal the bot
                    // cannot physically cross (a ramp rising into the
                    // chunk-11 slab -- the 1252->1247 portal is
                    // blocked across its full width), so a level
                    // re-aim alone cannot free it (the sim proves a
                    // level aim moves it 0.01 m in 5 s -- it is
                    // wedged, not just mis-aimed). Ask the B-node
                    // chain to take over: its valley route goes
                    // around the blockage. The chain engages on the
                    // next tick (PrefixInner); if it cannot engage
                    // (no sidecar / no chain / no join) the level
                    // re-aim above stands as the fallback.
                    if (IsTerrainCube(cur))
                    {
                        s_bnodeChainStallRequest = true;
                        Debug.Log("[GuidebotSteering] no-progress recovery: bot stalled in terrain seg " + cur + " -- requesting B-node chain (valley route around blocked portal " + legName + ")");
                    }
                    SetDestination(bot, target, "no-progress recovery " + legName);
                    Debug.Log("[GuidebotSteering] no-progress recovery: bot at " + botPos.ToString() +
                        " has not approached dest by > " + kNoProgressMoveDistance + " m in " +
                        waited.ToString("F1", CultureInfo.InvariantCulture) +
                        " s, dest " + dest.ToString() + " " +
                        Vector3.Distance(dest, botPos).ToString("F1", CultureInfo.InvariantCulture) +
                        " m away; re-aiming at push-through " + target.ToString() + " (" + legName + ")");
                }
                else
                {
                    Debug.Log("[GuidebotSteering] no-progress recovery: bot at " + botPos.ToString() +
                        " has not approached dest by > " + kNoProgressMoveDistance + " m in " +
                        waited.ToString("F1", CultureInfo.InvariantCulture) +
                        " s, dest " + dest.ToString() + " " +
                        Vector3.Distance(dest, botPos).ToString("F1", CultureInfo.InvariantCulture) +
                        " m away; no traversing leg/portal, no re-aim (" + legName + ")");
                }
                // Re-arm: reset the anchor so a still-stuck bot fires
                // again after another window.
                s_noProgressAnchorPos = botPos;
                s_noProgressAnchorTime = now;
                s_noProgressAnchorDest = dest;
                s_noProgressAnchorDestDist = Vector3.Distance(botPos, dest);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] no-progress recovery failed: " + ex.ToString());
            }
        }

        // Fix C (Nov 23) -- general terrain-clearance lift on outdoor
        // aims. The 1437 z=512 stall is a portal centre 3.78 m under
        // the hill: the stock destination is a buried point, the bot
        // beaches on the slope edge (stay climbing to 50), and no
        // baked crossing exists for that leg. The lift is general,
        // not per-leg: whenever the destination sits in an outdoor
        // terrain cube, a downward raycast from 40 m above it finds
        // the ground, and the destination is raised to ground + 2.5 m
        // (bot radius 0.60 + 1.9 m of air). It only ever lifts UP
        // (never pushes a destination down), and caps at +20 m so a
        // bogus ray cannot fling the bot into the sky. The
        // destination-segment guard is what makes the ray safe: a
        // terrain cube is open-top, so the first hit below the ray
        // start IS the ground -- there is no ceiling above the dest
        // to confuse it (the 42->807 doorway roof is exactly the case
        // the guard excludes: neither 42 nor 807 is a terrain cube).
        // CORRECTION (Nov 29, seg-1389): that assumption is FALSE for
        // the outdoor lattice. The live .sp's chunk-11 collision mesh
        // holds a 0.5 m slab at y 67.5-68.0 spanning x[365,675]
        // z[368,669] -- the whole outdoor area -- so the first hit
        // below dest+40y is the slab's top face, not the ground. The
        // lift then raises the dest to 70.5, ABOVE the slab, while the
        // bot is below it; the bot flies up, hits the slab underside
        // at 67.5, and pins at y=66.9 with vel 0 (Nov 28 flight,
        // seg 1389). The reachability guard below fixes it: only lift
        // when the bot can fly straight to the lifted dest (a raycast
        // from the bot toward it must be clear). The guard preserves
        // Fix C: over a hill the ray to the lifted dest is clear (the
        // bot climbs over the slope), so the lift still fires there.
        // The portal flag is cleared (the lifted point is a
        // free-space point, not a portal point -- the same rationale
        // as RepairStaleDestination). Runs in the DoPathFollow
        // postfix, after HoldPortalLine and before LogDestination, so
        // it covers stock destinations as well as overrides, and the
        // log records the lifted destination. Validated crossings sit
        // above ground + 2.5 m already (1442->1437: ground + 2.07 m
        // clearance means ground + 2.5 = crossing - 0.43 m, no lift),
        // so the lift does not fight the table. Fail-open: no ray hit
        // (or any exception) leaves the stock destination alone.
        // Internal (not private): the DoPathFollow postfix calls it.
        internal static void LiftDestinationForTerrain(Robot bot)
        {
            try
            {
                if (bot.Global_path == null || bot.Global_path_length <= 0)
                    return;
                int cur = bot.m_current_segment;
                if (cur < 0)
                    return;
                Vector3 dest = bot.m_next_destination_position;
                // Destination must sit in a terrain cube (see above).
                int destSeg = -1;
                try
                {
                    LevelData ld = GameManager.m_level_data;
                    if (ld != null)
                        destSeg = ld.FindSegmentContainingWorldPosition(dest, cur);
                }
                catch (Exception) { }
                if (destSeg < 0 || !IsTerrainCube(destSeg))
                    return;
                Vector3 origin = dest + new Vector3(0f, 40f, 0f);
                int mask = ~(1 << 11); // everything except the robot layer
                RaycastHit hit;
                if (!Physics.Raycast(origin, Vector3.down, out hit, 80f, mask,
                    QueryTriggerInteraction.Ignore))
                    return; // no ground under the dest: leave it alone
                float lifted = hit.point.y + 2.5f;
                if (lifted <= dest.y || lifted > dest.y + 20f)
                    return;
                Vector3 liftedDest = new Vector3(dest.x, lifted, dest.z);
                // Reachability guard (Nov 29, seg-1389): the ray above
                // finds the FIRST surface below dest+40y, which may be
                // a CEILING (the chunk-11 slab) rather than the ground.
                // Only lift when the bot can fly straight to the lifted
                // dest: raycast from the bot toward it; a hit means a
                // solid surface is between the bot and the dest, so
                // leave the stock destination alone. Fail-open: a
                // blocked ray (or any exception, caught below) leaves
                // the dest alone -- not lifting can never pin the bot
                // under a ceiling.
                Vector3 botPos = bot.transform.position;
                Vector3 toLifted = liftedDest - botPos;
                float distToLifted = toLifted.magnitude;
                if (distToLifted > 0.05f)
                {
                    RaycastHit guardHit;
                    if (Physics.Raycast(botPos, toLifted / distToLifted,
                            out guardHit, distToLifted, mask,
                            QueryTriggerInteraction.Ignore))
                        return; // blocked: a ceiling (or wall) is in the way
                }
                bot.m_next_destination_position = liftedDest;
                SetTargetIsPortal(bot, false); // a free-space point, not a portal point
                SetDestination(bot, liftedDest,
                    "terrain-lift seg " + cur + " dest-seg " + destSeg);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] terrain lift failed: " + ex.ToString());
            }
        }

        // Segment centre, fail-open (false when the level data is not
        // there or the segment number is out of range). Same idiom as
        // IsValidSegment / IsTerrainCube above.
        static bool TryGetSegmentCentre(int seg, out Vector3 centre)
        {
            centre = Vector3.zero;
            try
            {
                LevelData ld = null;
                try { ld = GameManager.m_level_data; } catch (Exception) { }
                if (ld == null || ld.Segments == null ||
                    seg < 0 || seg >= ld.Segments.Length)
                    return false;
                centre = ld.Segments[seg].Center;
                return true;
            }
            catch (Exception) { return false; }
        }

        // Portal quad (Case E, Dec 6): the four vertices of
        // the portal shared by two segments, in order.
        // Same side-finding as GetPortalCentre. Returns
        // false when the two segments share no portal, or
        // when any of the data is missing. Fail-open on any
        // exception.
        static bool TryGetPortalQuad(Robot bot, int fromSeg, int toSeg, out Vector3[] quad)
        {
            quad = null;
            try
            {
                LevelData ld = null;
                try { ld = GameManager.m_level_data; } catch (Exception) { }
                if (ld == null || ld.Segments == null || ld.SegmentVerts == null)
                    return false;
                if (fromSeg < 0 || fromSeg >= ld.Segments.Length ||
                    toSeg < 0 || toSeg >= ld.Segments.Length)
                    return false;
                int[] fromPorts = ld.Segments[fromSeg].Portals;
                int[] toPorts = ld.Segments[toSeg].Portals;
                int[] verts = ld.Segments[fromSeg].VertIndices;
                if (fromPorts == null || toPorts == null || verts == null)
                    return false;
                int n = fromPorts.Length < 6 ? fromPorts.Length : 6;
                int m = toPorts.Length < 6 ? toPorts.Length : 6;
                for (int i = 0; i < n; i++)
                {
                    if (fromPorts[i] < 0)
                        continue;
                    for (int j = 0; j < m; j++)
                    {
                        if (toPorts[j] < 0)
                            continue;
                        if (fromPorts[i] == toPorts[j])
                        {
                            quad = new Vector3[4];
                            for (int k = 0; k < 4; k++)
                            {
                                int vi = verts[SegmentData.SideVertexOrder[i][k]];
                                quad[k] = ld.SegmentVerts[vi];
                            }
                            return true;
                        }
                    }
                }
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] TryGetPortalQuad failed: " + ex.ToString());
                return false;
            }
        }

        // Clamp a point (on the shared portal's plane) to
        // inside the portal quad, inset by `margin` from
        // the edges, so the bot's 0.60 m radius clears the
        // jamb. The quad is convex, so the clamped point is
        // found by pulling the point toward the quad
        // centroid until it is inside (binary search; the
        // inside set is convex, so this is monotonic). A
        // point already inside is returned unchanged.
        // Returns false when the two segments share no
        // portal or the data is missing. Fail-open on any
        // exception.
        static bool TryClampPointToPortalQuad(Robot bot, int fromSeg, int toSeg,
            Vector3 point, float margin, out Vector3 clamped)
        {
            clamped = Vector3.zero;
            try
            {
                Vector3[] quad;
                if (!TryGetPortalQuad(bot, fromSeg, toSeg, out quad))
                    return false;
                Vector3 centroid = Vector3.zero;
                for (int k = 0; k < 4; k++)
                    centroid += quad[k];
                centroid *= 0.25f;
                Vector3 normal = Vector3.Cross(quad[1] - quad[0], quad[3] - quad[0]);
                if (normal.sqrMagnitude < 1e-6f)
                    return false;
                normal.Normalize();
                if (IsPointInsidePortalQuad(quad, normal, centroid, point, margin))
                {
                    clamped = point;
                    return true;
                }
                if (!IsPointInsidePortalQuad(quad, normal, centroid, centroid, margin))
                {
                    clamped = centroid;
                    return true;
                }
                float lo = 0f, hi = 1f;
                for (int it = 0; it < 24; it++)
                {
                    float mid = (lo + hi) * 0.5f;
                    Vector3 p = centroid + (point - centroid) * mid;
                    if (IsPointInsidePortalQuad(quad, normal, centroid, p, margin))
                        lo = mid;
                    else
                        hi = mid;
                }
                clamped = centroid + (point - centroid) * lo;
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] TryClampPointToPortalQuad failed: " + ex.ToString());
                return false;
            }
        }

        // Segment ceiling (seg-41 wedge job, Fix 5 helper): the
        // maximum Y of a segment's vertices, from the level data.
        // Used to clamp a climb nudge so the bot is never lifted
        // into the segment's ceiling. Fail-open: false when the
        // level data or the segment is missing.
        static bool TryGetSegmentMaxY(LevelData ld, int seg, out float maxY)
        {
            maxY = 0f;
            if (ld == null || ld.Segments == null || ld.SegmentVerts == null)
                return false;
            if (seg < 0 || seg >= ld.Segments.Length)
                return false;
            int[] verts = ld.Segments[seg].VertIndices;
            if (verts == null || verts.Length == 0)
                return false;
            float m = float.MinValue;
            for (int i = 0; i < verts.Length; i++)
            {
                int vi = verts[i];
                if (vi < 0 || vi >= ld.SegmentVerts.Length)
                    continue;
                float y = ld.SegmentVerts[vi].y;
                if (y > m)
                    m = y;
            }
            if (m == float.MinValue)
                return false;
            maxY = m;
            return true;
        }

        // Point-in-quad test (Case E helper): true when the
        // point is at least `margin` inside every edge's
        // half-plane (toward the centroid). The quad must
        // be convex and its vertices in order.
        static bool IsPointInsidePortalQuad(Vector3[] quad, Vector3 normal,
            Vector3 centroid, Vector3 point, float margin)
        {
            for (int e = 0; e < 4; e++)
            {
                Vector3 a = quad[e];
                Vector3 b = quad[(e + 1) % 4];
                Vector3 edge = b - a;
                Vector3 inward = Vector3.Cross(normal, edge);
                if (inward.sqrMagnitude < 1e-9f)
                    return false;
                inward.Normalize();
                if (Vector3.Dot(inward, centroid - a) < 0f)
                    inward = -inward;
                if (Vector3.Dot(point - a, inward) < margin)
                    return false;
            }
            return true;
        }

        // Portal centre (portal-crossing fix, Nov 22): replicate stock
        // Robot.GetTargetPointFromPortal (decompile L101753), which
        // returns the centre of the portal shared by two segments: the
        // first side whose portal index matches a side of the other
        // segment, averaged over its four vertices
        // (SegmentData.SideVertexOrder gives the vertex order per side;
        // LevelData.SegmentVerts holds the world vertices). Returns
        // false when the two segments share no portal, or when any of
        // the data is missing -- HoldPortalLine then leaves the stock
        // destination alone. Fail-open on any exception.
        static bool GetPortalCentre(Robot bot, int fromSeg, int toSeg, out Vector3 centre)
        {
            centre = Vector3.zero;
            try
            {
                LevelData ld = null;
                try { ld = GameManager.m_level_data; } catch (Exception) { }
                if (ld == null || ld.Segments == null || ld.SegmentVerts == null)
                    return false;
                if (fromSeg < 0 || fromSeg >= ld.Segments.Length ||
                    toSeg < 0 || toSeg >= ld.Segments.Length)
                    return false;
                int[] fromPorts = ld.Segments[fromSeg].Portals;
                int[] toPorts = ld.Segments[toSeg].Portals;
                int[] verts = ld.Segments[fromSeg].VertIndices;
                if (fromPorts == null || toPorts == null || verts == null)
                    return false;
                int n = fromPorts.Length < 6 ? fromPorts.Length : 6;
                int m = toPorts.Length < 6 ? toPorts.Length : 6;
                for (int i = 0; i < n; i++)
                {
                    if (fromPorts[i] < 0)
                        continue;
                    for (int j = 0; j < m; j++)
                    {
                        if (toPorts[j] < 0)
                            continue;
                        if (fromPorts[i] == toPorts[j])
                        {
                            Vector3 sum = Vector3.zero;
                            for (int k = 0; k < 4; k++)
                            {
                                int vi = verts[SegmentData.SideVertexOrder[i][k]];
                                sum += ld.SegmentVerts[vi];
                            }
                            centre = sum * 0.25f;
                            return true;
                        }
                    }
                }
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] GetPortalCentre failed: " + ex.ToString());
                return false;
            }
        }

        // Portal normal (Fix B, Nov 23): the unit direction through
        // the portal shared by two segments, pointing from fromSeg
        // toward toSeg. Same side-finding as GetPortalCentre (the
        // first side whose portal index matches a side of the other
        // segment), kept as a parallel method so GetPortalCentre --
        // verified by flight logs -- stays byte-identical. The normal
        // is the Newell normal of the shared quad (cross of the
        // diagonals would do for a rectangle, but the quad may be a
        // general quadrilateral); it is flipped when it points away
        // from the next segment's centre. Degenerate quads (zero
        // area, or a to-centre that coincides with the portal centre)
        // return false -- the callers fall back to the old
        // centre-to-centre direction. Fail-open on any exception.
        static bool GetPortalNormal(int fromSeg, int toSeg, out Vector3 normal)
        {
            normal = Vector3.zero;
            try
            {
                LevelData ld = null;
                try { ld = GameManager.m_level_data; } catch (Exception) { }
                if (ld == null || ld.Segments == null || ld.SegmentVerts == null)
                    return false;
                if (fromSeg < 0 || fromSeg >= ld.Segments.Length ||
                    toSeg < 0 || toSeg >= ld.Segments.Length)
                    return false;
                int[] fromPorts = ld.Segments[fromSeg].Portals;
                int[] toPorts = ld.Segments[toSeg].Portals;
                int[] verts = ld.Segments[fromSeg].VertIndices;
                if (fromPorts == null || toPorts == null || verts == null)
                    return false;
                int n = fromPorts.Length < 6 ? fromPorts.Length : 6;
                int m = toPorts.Length < 6 ? toPorts.Length : 6;
                for (int i = 0; i < n; i++)
                {
                    if (fromPorts[i] < 0)
                        continue;
                    for (int j = 0; j < m; j++)
                    {
                        if (toPorts[j] < 0)
                            continue;
                        if (fromPorts[i] == toPorts[j])
                        {
                            Vector3[] q = new Vector3[4];
                            for (int k = 0; k < 4; k++)
                            {
                                int vi = verts[SegmentData.SideVertexOrder[i][k]];
                                q[k] = ld.SegmentVerts[vi];
                            }
                            // Newell normal over the quad.
                            Vector3 nn = Vector3.zero;
                            for (int k = 0; k < 4; k++)
                            {
                                Vector3 a = q[k];
                                Vector3 b = q[(k + 1) % 4];
                                nn.x += (a.y - b.y) * (a.z + b.z);
                                nn.y += (a.z - b.z) * (a.x + b.x);
                                nn.z += (a.x - b.x) * (a.y + b.y);
                            }
                            if (nn.sqrMagnitude < 1e-12f)
                                return false;
                            nn.Normalize();
                            // Orient toward the next segment.
                            Vector3 toCentre;
                            if (!TryGetSegmentCentre(toSeg, out toCentre))
                                return false;
                            Vector3 pc = (q[0] + q[1] + q[2] + q[3]) * 0.25f;
                            if (Vector3.Dot(nn, toCentre - pc) < 0f)
                                nn = -nn;
                            normal = nn;
                            return true;
                        }
                    }
                }
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] GetPortalNormal failed: " + ex.ToString());
                return false;
            }
        }

        // True when the bot is within kRidgeProximity of any waypoint
        // of the ridge entry (3D distance). The ridge waypoints ARE the
        // climb, so this is the location the z-band was standing in for.
        static bool IsNearRidge(RidgeEntry rg, Vector3 botPos)
        {
            if (rg.Waypoints == null || rg.Waypoints.Count == 0)
                return false;
            float d2 = kRidgeProximity * kRidgeProximity;
            foreach (Vector3 wp in rg.Waypoints)
            {
                if ((botPos - wp).sqrMagnitude <= d2)
                    return true;
            }
            return false;
        }

        static bool TryRidgeDestination(RidgeEntry rg, int fromSeg, int toSeg,
            Vector3 botPos, out Vector3 dest)
        {
            dest = Vector3.zero;
            if (rg.Waypoints == null || rg.Waypoints.Count == 0)
                return false;

            // RIDGE scope (Dec 9, Outdoor Autopilot): the rule fires
            // ONLY when the bot's current leg IS a ridge leg
            // (807->808, 808->43, 43->804, either direction). The
            // z-band + proximity gate alone hijacked the bot in
            // flight 16: in seg 1415 (route 1415->1414, not a ridge
            // leg) it overrode the correct Room 46 route and sent
            // the bot over the ridge to Swatter 2. During the
            // legitimate climb the route leg IS a ridge leg, so the
            // rule still fires there (fromSeg/toSeg come from the
            // route via ResyncPathIndex, not the bot's physical
            // segment in 1470).
            bool legMatch = false;
            if (fromSeg >= 0 && toSeg >= 0 && rg.Legs != null)
            {
                foreach (var leg in rg.Legs)
                {
                    if ((leg.From == fromSeg && leg.To == toSeg) ||
                        (leg.From == toSeg && leg.To == fromSeg))
                    {
                        legMatch = true;
                        break;
                    }
                }
            }
            if (!legMatch)
                return false;

            // Travel direction: from the leg if it matches a ridge leg
            // (forward or reverse); otherwise default to forward
            // (spawn->key). The return leg (key->exit) always has a valid
            // path, so the leg signal covers it.
            bool forward = true;
            if (fromSeg >= 0 && toSeg >= 0)
            {
                bool isForward = false, isReverse = false;
                foreach (var leg in rg.Legs)
                {
                    if (leg.From == fromSeg && leg.To == toSeg) isForward = true;
                    if (leg.From == toSeg && leg.To == fromSeg) isReverse = true;
                }
                if (isReverse && !isForward) forward = false;
            }

            // Route direction (horizontal) from first to last waypoint.
            Vector3 first = rg.Waypoints[0];
            Vector3 last = rg.Waypoints[rg.Waypoints.Count - 1];
            Vector3 dir = new Vector3(last.x - first.x, 0f, last.z - first.z);
            if (dir.sqrMagnitude < 1e-6f)
                return false;
            dir.Normalize();

            // Next unpassed waypoint in travel order. A waypoint is
            // passed when the bot is within reach of it or beyond it
            // along the route direction.
            for (int i = 0; i < rg.Waypoints.Count; i++)
            {
                int k = forward ? i : (rg.Waypoints.Count - 1 - i);
                Vector3 wp = rg.Waypoints[k];
                if (IsPassed(wp, botPos, dir, forward, kWaypointReach))
                    continue;
                dest = wp;
                // Forward guard: never aim behind the bot along the
                // route direction (prevents turning back / hovering).
                float ahead = Vector3.Dot(dest - botPos, dir) * (forward ? 1f : -1f);
                if (ahead <= 0f)
                {
                    float s = forward ? 1f : -1f;
                    dest = botPos + dir * (8f * s);
                    dest.y = rg.ClimbY;
                }
                return true;
            }
            // Past all waypoints: resume stock pathing.
            return false;
        }

        // True when the traversing leg is a crossings-table ridge
        // leg, either direction (Dec 13 ridge ownership). Reads
        // only the table the converter baked; no segment literal.
        // Fail-open: no table / no ridge entries -> false, and
        // Case E behaves as before.
        static bool IsRidgeLeg(CrossingsTable table, int fromSeg, int toSeg)
        {
            if (table == null || table.Ridges == null ||
                fromSeg < 0 || toSeg < 0)
                return false;
            foreach (RidgeEntry rg in table.Ridges)
            {
                if (rg.Legs == null)
                    continue;
                foreach (RidgeLeg leg in rg.Legs)
                {
                    if ((leg.From == fromSeg && leg.To == toSeg) ||
                        (leg.From == toSeg && leg.To == fromSeg))
                        return true;
                }
            }
            return false;
        }

        // Ridge re-assert (Dec 13 doorway overshoot): while the
        // movement prefix staged a ridge climb aim this tick, it
        // is the frame-final destination -- HoldPortalLine (Cases
        // B/C/D/E low portal aims) and the terrain lift must not
        // overwrite it after the prefix, and Case E must not latch
        // a competing aim on the ridge leg. Same last-writer
        // pattern as ReassertTowerMazeDestination, including
        // clearing m_target_is_portal (the climb waypoint is not
        // a portal point). Movement thrust is unchanged (the
        // prefix already set this aim before DoPathfindMovement
        // read it); this fixes the frame-final state the stock
        // follower, the resync, and recovery read, and stops a
        // segment flip back onto the first ridge leg from
        // re-latching the low exit-aligned aim. Internal: the
        // DoPathFollow postfix calls it. Fail-open.
        internal static bool ReassertRidgeDestination(Robot bot)
        {
            try
            {
                if (!s_ridgeLastDestValid || bot == null)
                    return false;
                SetDestination(bot, s_ridgeLastDest, "ridge");
                SetTargetIsPortal(bot, false);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] ReassertRidgeDestination failed: " + ex.ToString());
                return false;
            }
        }

        // Seg-8 chute (Nov 28): an 8-point waypoint sequence that
        // threads the Room 2 tube past the sagging ceiling blade
        // (pin-down v2: room_10 tri 182 + room_2 tris 100/101). The
        // stock centre aim slides the bot down the blade and pins it
        // at (488.68, 46.5, 553.47); the sequence instead follows the
        // diagonal chute the blade's own faces form -- down from the
        // entry to (490, 45, 554.5), then back up the north side to
        // the 8->791 portal at (514, 52, 566.5). Waypoints were found
        // by a 0.5 m clearance grid over the tube (every point is
        // inside the free-space component, 0.61 m clearance or more
        // for the 0.60 m sphere) and proven end-to-end in the
        // steering sim (steer_sim_spawn_key: baseline STUCK seg 8
        // t=31.1 s; with this sequence the bot clears seg 8, 791,
        // 792, 22-28, 1706, 1707, 1257, 1250, and stalls next at seg
        // 1249 t=44.0 s -- a separate downstream item, NOT this job).
        // Single-point fixes were all sim-DISPROVEN, which is why this
        // is a sequence: low aim y=44 at the seg-8 centre reaches the
        // point and parks (no waypoint consumption) and cannot turn
        // east past the blade's low edge; z-offset aims (z=543 /
        // z=564.5) are funnelled north by the blade's west faces into
        // the same pocket. The sequence reuses the ridge IsPassed /
        // forward-guard pattern. Forward direction ONLY (legs
        // 790->789 staging, 789->8, 8->791); the return leg keeps
        // stock behaviour. Hard-coded here (DLL-only job -- the
        // crossings table is baked by the converter, which this job
        // must not touch); a future converter job may move these
        // into the table like the ridge waypoints.
        // ===== Universal Sidecar guidebot_legs[] Runner (Dec 21 2026) =====
        // Replaces all 4 hardcoded L1 chute arrays/methods with one general
        // data-driven runner consuming D3Sidecar.Get().GuidebotLegs.
        // Supports monotonic (horizontal chord + forward guard), ordered
        // (monotonic over any ordered_segments pair fromIdx < toIdx), and
        // non_monotonic (sticky 3D distance index + optional frame-final
        // re-assert). Zero per-level segment IDs or coordinates live here.
        private static string s_activeLegName;
        private static int s_activeLegNextIndex = -1;
        private static Vector3 s_sidecarLegLastDest = Vector3.zero;
        private static string s_sidecarLegLastName;
        private static bool s_sidecarLegLastDestValid;

        private static bool LegMatchesSegments(D3Sidecar.GuidebotLegRecord leg,
            int fromSeg, int toSeg)
        {
            if (leg == null)
                return false;
            if (leg.Mode == "ordered" || leg.OrderedSegments.Count >= 2)
            {
                int fromIdx = leg.OrderedSegments.IndexOf(fromSeg);
                int toIdx = leg.OrderedSegments.IndexOf(toSeg);
                if (fromIdx >= 0 && toIdx > fromIdx)
                    return true;
            }
            for (int i = 0; i < leg.Legs.Count; i++)
            {
                int[] pair = leg.Legs[i];
                if (pair != null && pair.Length == 2 &&
                    pair[0] == fromSeg && pair[1] == toSeg)
                    return true;
            }
            return false;
        }

        // Pure evaluation of one sidecar leg record (also driven directly
        // by offline verification harness without Unity scene state).
        internal static bool EvalSidecarLegPure(D3Sidecar.GuidebotLegRecord leg,
            int fromSeg, int toSeg, Vector3 botPos, ref int nextIndex,
            out Vector3 dest)
        {
            dest = Vector3.zero;
            if (leg == null || leg.Waypoints == null || leg.Waypoints.Count == 0)
                return false;
            if (!LegMatchesSegments(leg, fromSeg, toSeg))
                return false;

            float reach = (leg.ReachM > 0f) ? leg.ReachM : kWaypointReach;
            int n = leg.Waypoints.Count;

            if (leg.Mode == "non_monotonic")
            {
                if (nextIndex < 0)
                {
                    int startIdx;
                    if (leg.StartIndexByToSeg != null &&
                        leg.StartIndexByToSeg.TryGetValue(toSeg, out startIdx))
                    {
                        nextIndex = startIdx;
                    }
                    else
                    {
                        // Universal initializer: if horizontal span >= 1.5 m and
                        // entry is monotonic, advance past already-passed wps;
                        // else snap to nearest waypoint (never dragging bot back
                        // to wp[0] if it entered mid-leg or inside a vertical shaft).
                        Vector3 first = leg.Waypoints[0];
                        Vector3 last = leg.Waypoints[n - 1];
                        Vector3 hdir = new Vector3(last.x - first.x, 0f, last.z - first.z);
                        if (hdir.sqrMagnitude >= 2.25f && leg.StartIndexByToSeg != null &&
                            leg.StartIndexByToSeg.Count > 0)
                        {
                            hdir.Normalize();
                            int idx = 0;
                            while (idx < n && IsPassed(leg.Waypoints[idx], botPos, hdir, true, reach))
                                idx++;
                            nextIndex = idx;
                        }
                        else
                        {
                            int nearestIdx = 0;
                            float nearestD = float.MaxValue;
                            for (int i = 0; i < n; i++)
                            {
                                float d = Vector3.Distance(botPos, leg.Waypoints[i]);
                                if (d < nearestD)
                                {
                                    nearestD = d;
                                    nearestIdx = i;
                                }
                            }
                            nextIndex = nearestIdx;
                        }
                    }
                }
                while (nextIndex < n &&
                    Vector3.Distance(botPos, leg.Waypoints[nextIndex]) < reach)
                    nextIndex++;
                if (nextIndex >= n)
                    return false;
                dest = leg.Waypoints[nextIndex];
                return true;
            }

            // Monotonic / Ordered mode (exact L1 seg8_chute / seg87_chute /
            // descent semantics: horizontal chord from first to last,
            // IsPassed + 8 m forward guard).
            Vector3 pFirst = leg.Waypoints[0];
            Vector3 pLast = leg.Waypoints[n - 1];
            Vector3 dir = new Vector3(pLast.x - pFirst.x, 0f, pLast.z - pFirst.z);
            if (dir.sqrMagnitude < 1e-6f)
            {
                // Degenerate horizontal span (pure vertical): use 3D distance
                for (int i = 0; i < n; i++)
                {
                    if (Vector3.Distance(botPos, leg.Waypoints[i]) >= reach)
                    {
                        dest = leg.Waypoints[i];
                        return true;
                    }
                }
                return false;
            }
            dir.Normalize();
            for (int i = 0; i < n; i++)
            {
                Vector3 wp = leg.Waypoints[i];
                if (IsPassed(wp, botPos, dir, true, reach))
                    continue;
                dest = wp;
                float ahead = Vector3.Dot(dest - botPos, dir);
                if (ahead <= 0f)
                    dest = botPos + dir * 8f;
                return true;
            }
            return false;
        }

        static bool TrySidecarLegDestination(int fromSeg, int toSeg,
            Vector3 botPos, out Vector3 dest, out string legName, out bool wantReassert)
        {
            dest = Vector3.zero;
            legName = null;
            wantReassert = false;
            D3Sidecar.SidecarData sc = D3Sidecar.Get();
            if (sc == null || sc.GuidebotLegs == null || sc.GuidebotLegs.Count == 0)
            {
                s_activeLegName = null;
                s_activeLegNextIndex = -1;
                return false;
            }
            D3Sidecar.GuidebotLegRecord matched = null;
            for (int i = 0; i < sc.GuidebotLegs.Count; i++)
            {
                if (LegMatchesSegments(sc.GuidebotLegs[i], fromSeg, toSeg))
                {
                    matched = sc.GuidebotLegs[i];
                    break;
                }
            }
            if (matched == null)
            {
                s_activeLegName = null;
                s_activeLegNextIndex = -1;
                return false;
            }
            if (s_activeLegName != matched.Name)
            {
                s_activeLegName = matched.Name;
                s_activeLegNextIndex = -1;
            }
            // Dec 22 L3 flight 2 -- Y-clamp collapse deadlock.
            // EvalSidecarLegPure's reach test uses the RAW waypoint:
            // a non-monotonic waypoint far above the leg volume
            // (raw distance >> reach) is never "reached", but the
            // Y-clamp below can collapse its destination onto the
            // bot itself when the bot is already at the waypoint's
            // XZ at leg-centre height. The leg then frame-final
            // re-asserts a self-destination forever: no drive, and
            // every stall sensor gated on dest > 1 m away stays
            // blind (L3 r81_n0_n1_rev 3087->3088: waypoint
            // (191.2, 33.6, 137.6), leg Y -12.2..19.7, clamp dest
            // (191.2, 3.8, 137.6) == bot, frozen ~17k dest lines
            // until stock deactivated the bot). Universal rule:
            // a waypoint whose CLAMPED destination is within reach
            // is reached in clamped space -- advance past it and
            // re-evaluate; if every remaining waypoint collapses,
            // hand back to stock instead of self-aiming. Legs the
            // clamp does not touch (incl. L1 hand legs) are
            // byte-for-byte the old path.
            float legReach = (matched.ReachM > 0f)
                ? matched.ReachM : kWaypointReach;
            for (int guard = 0; guard <= matched.Waypoints.Count; guard++)
            {
                if (!EvalSidecarLegPure(matched, fromSeg, toSeg, botPos,
                    ref s_activeLegNextIndex, out dest))
                    return false;
                Vector3 rawDest = dest;
                dest = ClampSidecarLegDestinationY(dest, fromSeg, toSeg,
                    botPos);
                bool collapsed = Mathf.Abs(dest.y - rawDest.y) > 0.01f &&
                    Vector3.Distance(botPos, dest) < legReach;
                if (!collapsed)
                    break;
                if (matched.Mode != "non_monotonic")
                    return false; // no sticky index to advance: stock owns it
                Debug.Log("[GuidebotSteering] sidecar-leg waypoint " +
                    s_activeLegNextIndex + " of " + matched.Name +
                    " reached in Y-clamped space (raw dest " +
                    rawDest.ToString() + ", clamped " + dest.ToString() +
                    " at bot) -- advancing");
                s_activeLegNextIndex++;
                if (guard == matched.Waypoints.Count)
                    return false;
            }
            legName = matched.Name;
            wantReassert = matched.Reassert;
            return true;
        }

        // Dec 22 L3 routing fix -- unreachable waypoint height.
        // Derived sidecar legs carry D3 node waypoints whose Y can
        // sit far outside the traversing segments' volume (L3 leg
        // r53_n0_n1_rev 2530->4365: waypoint y=65.8, segments span
        // y 16.1-33.7; bot pressed the ceiling at y~33.6 for
        // hundreds of frames, alternating against the portal
        // clamp, never crossing into 4365. Same shape r31
        // 2219->4290: waypoint y=69.2, segments y 45.2-55.4).
        // Universal rule, no level/seg data: when the BOT is
        // inside the traversing leg's Y range but the selected
        // destination Y is >1 m outside it, the destination is
        // unreachable through the leg's floor/ceiling -- aim
        // dest Y at the leg volume's centre height (the height
        // stock segment-centre following uses; clamping to the
        // ceiling corner would press the door frame), preserving XZ
        // direction. When the bot is also outside the range
        // (vertical shaft / descent legs, where the leg owns the
        // vertical travel) or the dest is only slightly outside
        // (deliberate exit aims), the destination is untouched --
        // L1 hand legs are unaffected (their selected dests are
        // inside the leg Y range, or the bot is outside it).
        static Vector3 ClampSidecarLegDestinationY(Vector3 dest,
            int fromSeg, int toSeg, Vector3 botPos)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return dest;
                if (fromSeg < 0 || toSeg < 0 ||
                    fromSeg >= ld.Segments.Length ||
                    toSeg >= ld.Segments.Length)
                    return dest;
                float lo = Mathf.Min(
                    ld.Segments[fromSeg].MinCornerPos.y,
                    ld.Segments[toSeg].MinCornerPos.y);
                float hi = Mathf.Max(
                    ld.Segments[fromSeg].MaxCornerPos.y,
                    ld.Segments[toSeg].MaxCornerPos.y);
                if (botPos.y < lo || botPos.y > hi)
                    return dest; // bot outside leg volume: leg owns Y
                if (dest.y >= lo - 1f && dest.y <= hi + 1f)
                    return dest; // reachable / deliberate slight exit
                float clampedY = (lo + hi) * 0.5f;
                if (LevelSessionCore.ShouldLog(
                        "guidebot-leg-yclamp", Time.time, 5f))
                    Debug.Log("[GuidebotSteering] sidecar-leg dest Y clamped " +
                        dest.y.ToString("F1") + " -> " +
                        clampedY.ToString("F1") + " (leg " + fromSeg +
                        "->" + toSeg + " Y range " + lo.ToString("F1") +
                        "-" + hi.ToString("F1") + ", bot Y " +
                        botPos.y.ToString("F1") + ")");
                dest.y = clampedY;
                return dest;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] leg Y clamp failed: " +
                    ex.Message);
                return dest;
            }
        }

        // Read-only probe for HoldPortalLine Case E / Case F (does not mutate
        // sticky non-monotonic index).
        static bool IsSidecarLegActive(int fromSeg, int toSeg, Vector3 botPos)
        {
            D3Sidecar.SidecarData sc = D3Sidecar.Get();
            if (sc == null || sc.GuidebotLegs == null || sc.GuidebotLegs.Count == 0)
                return false;
            for (int i = 0; i < sc.GuidebotLegs.Count; i++)
            {
                D3Sidecar.GuidebotLegRecord leg = sc.GuidebotLegs[i];
                if (!LegMatchesSegments(leg, fromSeg, toSeg))
                    continue;
                int probeIdx = (s_activeLegName == leg.Name) ? s_activeLegNextIndex : -1;
                Vector3 ignored;
                if (EvalSidecarLegPure(leg, fromSeg, toSeg, botPos, ref probeIdx, out ignored))
                    return true;
            }
            return false;
        }

        internal static bool ReassertSidecarLegDestination(Robot bot)
        {
            try
            {
                if (!s_sidecarLegLastDestValid || bot == null)
                    return false;
                SetDestination(bot, s_sidecarLegLastDest,
                    "sidecar-leg " + (s_sidecarLegLastName ?? "?"));
                SetTargetIsPortal(bot, false);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] ReassertSidecarLegDestination failed: " + ex.ToString());
                return false;
            }
        }

        // Stuck-recovery state update (Dec 2, overnight job): called
        // from PrefixInner every frame, BEFORE any destination rule,
        // so the stuck signal is fresh even on legs where a chute
        // fired. A leg change resets the recovery (new leg, new
        // problem); progress is the bot moving > 0.5 m or the route
        // index advancing.
        internal static void StuckRecoveryUpdate(Robot bot, int fromSeg,
            int toSeg, Vector3 botPos)
        {
            try
            {
                float now = Time.time;
                if (fromSeg != s_recoveryLegFrom || toSeg != s_recoveryLegTo)
                {
                    s_recoveryActive = false;
                    s_recoveryAttempt = 0;
                    s_recoveryLegFrom = fromSeg;
                    s_recoveryLegTo = toSeg;
                    s_recoveryLastProgressPos = botPos;
                    s_recoveryLastProgressTime = now;
                    s_recoveryLastIndex = bot.Global_path_index;
                    return;
                }
                int idx = bot.Global_path_index;
                if (Vector3.Distance(botPos, s_recoveryLastProgressPos) >
                        kRecoveryProgressDistance || idx != s_recoveryLastIndex)
                {
                    s_recoveryLastProgressPos = botPos;
                    s_recoveryLastProgressTime = now;
                    s_recoveryLastIndex = idx;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] stuck-recovery update failed: " + ex.ToString());
            }
        }

        // Stuck recovery (Dec 2, overnight job): when the bot is
        // stuck on a blocked aim, try ALTERNATIVE aims instead of
        // re-aiming at the same blocked centre. Called from
        // PrefixInner AFTER the chute checks, so on a chute leg the
        // chute owns the destination and this never fires.
        //
        // Trigger: no progress for kRecoveryNoProgressSeconds at
        // < kRecoverySpeedMax with the destination > 1 m away (the
        // same stuck shape the stock reset sees, minus the
        // re-aim-at-centre). Candidates are lateral offsets off the
        // blocked chord (bot -> current destination), in order:
        // near-right, near-left, far-right, far-left, climb, back
        // off. Each is validated by a Physics.Raycast from the bot
        // (the LiftDestinationForTerrain guard's mask: everything
        // except the robot layer); the first clear ray wins and is
        // held up to kRecoveryHoldSeconds, or until the bot reaches
        // it / moves 2 m. The attempt index persists across
        // activations on the same leg, so a re-stall tries the NEXT
        // alternative. If no candidate has a clear ray, the stock
        // destination stands and a 10 s cooldown applies, after
        // which the cycle restarts from the first candidate.
        // Fail-open throughout: any exception (or a missing
        // rigidbody / raycast failure) returns false and the stock
        // destination stands.
        static bool TryStuckRecoveryDestination(Robot bot, int fromSeg,
            int toSeg, Vector3 botPos, out Vector3 dest)
        {
            dest = Vector3.zero;
            try
            {
                float now = Time.time;
                // Hold: while active, re-assert the chosen aim until
                // it is served (reached, or the bot moved on) or it
                // expires. Then fall through to a fresh trigger.
                if (s_recoveryActive)
                {
                    bool served = Vector3.Distance(botPos, s_recoveryAim) <
                            kRecoveryAimReach ||
                        Vector3.Distance(botPos, s_recoveryStartPos) >
                            kRecoveryGiveUpDistance;
                    bool expired = now - s_recoverySetTime > kRecoveryHoldSeconds;
                    if (!served && !expired)
                    {
                        dest = s_recoveryAim;
                        return true;
                    }
                    s_recoveryActive = false;
                }
                // Trigger gates.
                if (now < s_recoveryCooldownUntil)
                    return false;
                if (now - s_recoveryLastProgressTime < kRecoveryNoProgressSeconds)
                    return false;
                Vector3 vel = GetBotVelocity(bot);
                if (vel.magnitude >= kRecoverySpeedMax)
                    return false;
                Vector3 blockedAim = bot.m_next_destination_position;
                if (Vector3.Distance(botPos, blockedAim) < 1.0f)
                    return false;
                // Candidate alternatives off the blocked chord.
                Vector3 toAim = blockedAim - botPos;
                toAim.y = 0f;
                if (toAim.sqrMagnitude < 1e-6f)
                    return false;
                toAim.Normalize();
                Vector3 perp = new Vector3(-toAim.z, 0f, toAim.x);
                Vector3[] candidates = new Vector3[]
                {
                    botPos + toAim * 2f + perp * 2.5f,
                    botPos + toAim * 2f - perp * 2.5f,
                    botPos + toAim * 4f + perp * 4f,
                    botPos + toAim * 4f - perp * 4f,
                    botPos + toAim * 2f + new Vector3(0f, 2f, 0f),
                    botPos - toAim * 2f,
                };
                int mask = ~(1 << 11); // everything except the robot layer
                for (int i = s_recoveryAttempt; i < candidates.Length; i++)
                {
                    Vector3 cand = candidates[i];
                    Vector3 toCand = cand - botPos;
                    float dist = toCand.magnitude;
                    if (dist < 0.05f)
                        continue;
                    RaycastHit hit;
                    if (Physics.Raycast(botPos, toCand / dist, out hit, dist, mask,
                            QueryTriggerInteraction.Ignore))
                        continue; // blocked: try the next alternative
                    s_recoveryAim = cand;
                    s_recoveryActive = true;
                    s_recoverySetTime = now;
                    s_recoveryStartPos = botPos;
                    s_recoveryAttempt = i + 1;
                    Debug.Log("[GuidebotSteering] stuck-recovery leg " + fromSeg + "->" + toSeg +
                        " attempt " + (i + 1) + "/" + candidates.Length +
                        " blocked aim " + blockedAim.ToString() +
                        " alt aim " + cand.ToString() + " from " + botPos.ToString());
                    dest = cand;
                    return true;
                }
                // No clear alternative: cool down, then retry from the
                // first candidate. The stock destination stands.
                s_recoveryAttempt = 0;
                s_recoveryCooldownUntil = now + kRecoveryCooldownSeconds;
                Debug.Log("[GuidebotSteering] stuck-recovery leg " + fromSeg + "->" + toSeg +
                    " NO clear alternative for blocked aim " + blockedAim.ToString() +
                    " from " + botPos.ToString() +
                    " (cooling down " + kRecoveryCooldownSeconds + " s)");
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] stuck-recovery failed: " + ex.ToString());
                return false;
            }
        }


        // (Descent chute migrated to sidecar guidebot_legs[] mode="ordered", Dec 21 2026.)

        // Doorway waypoint sequence (spawn-exit fix, Nov 22): the same
        // pattern as TryRidgeDestination, over the doorway's waypoint
        // list (approach waypoints in from->to order, crossing last).
        // Forward (leg From->To) plays the list in order; reverse
        // (leg To->From) plays it reversed, so the crossing comes
        // first and the approach points trail behind it. No approach
        // waypoints = the original single-point doorway (the list is
        // just [crossing]). The forward guard pushes 8 m ahead along
        // the route direction at the waypoint's own height (the ridge
        // guard pushes at ClimbY; doorway waypoints carry their own
        // y). Returns false once the bot is past every waypoint, so
        // normal pathing resumes. `kind` names the waypoint for the
        // log: "doorway-approach" or "doorway-crossing".
        static bool TryDoorwayDestination(DoorwayEntry dw, bool forward,
            Vector3 botPos, out Vector3 dest, out string kind)
        {
            dest = Vector3.zero;
            kind = null;
            // Ordered waypoint list, from->to (approach, then crossing).
            var seq = new List<Vector3>(dw.Approach);
            seq.Add(dw.Crossing);
            if (seq.Count == 0)
                return false;

            // Route direction (horizontal) from first to last waypoint.
            Vector3 first = seq[0];
            Vector3 last = seq[seq.Count - 1];
            Vector3 dir = new Vector3(last.x - first.x, 0f, last.z - first.z);
            if (dir.sqrMagnitude < 1e-6f)
            {
                // Degenerate (single point, or approach == crossing):
                // aim at the crossing directly.
                dest = dw.Crossing;
                kind = "doorway-crossing";
                return true;
            }
            dir.Normalize();

            // Next unpassed waypoint in travel order. The crossing
            // itself uses the tighter kCrossingReach (Fix B, Nov 23):
            // at kWaypointReach the sequence ended 2.0 m early and
            // handed back to the stock flip. (wp == dw.Crossing is an
            // exact-value comparison: seq holds the crossing itself.)
            for (int i = 0; i < seq.Count; i++)
            {
                int k = forward ? i : (seq.Count - 1 - i);
                Vector3 wp = seq[k];
                float reach = (wp == dw.Crossing) ? kCrossingReach : kWaypointReach;
                if (IsPassed(wp, botPos, dir, forward, reach))
                    continue;
                dest = wp;
                kind = (wp == dw.Crossing) ? "doorway-crossing" : "doorway-approach";
                // Forward guard: never aim behind the bot along the
                // route direction (prevents turning back / hovering).
                float ahead = Vector3.Dot(dest - botPos, dir) * (forward ? 1f : -1f);
                if (ahead <= 0f)
                {
                    float s = forward ? 1f : -1f;
                    dest = botPos + dir * (8f * s);
                    dest.y = wp.y;
                }
                return true;
            }
            // Past all waypoints: resume stock pathing.
            return false;
        }

        static bool IsPassed(Vector3 wp, Vector3 botPos, Vector3 dir, bool forward, float reach)
        {
            if (Vector3.Distance(botPos, wp) < reach)
                return true;
            float along = Vector3.Dot(botPos - wp, dir);
            return forward ? (along > 0f) : (along < 0f);
        }

        internal static void SetDestination(Robot bot, Vector3 dest, string what)
        {
            bot.m_next_destination_position = dest;
            // Log only when the destination changes (one line per leg /
            // waypoint, not one per frame).
            string key = dest.x.ToString("F2", CultureInfo.InvariantCulture) + "," +
                dest.y.ToString("F2", CultureInfo.InvariantCulture) + "," +
                dest.z.ToString("F2", CultureInfo.InvariantCulture);
            if (s_lastDest != key)
            {
                s_lastDest = key;
                // Throttled (Dec 22 session leak): a moving
                // destination changed the key every tick --
                // 6,250 lines in one level. At most one
                // line per 5 s; destination itself ungated.
                if (LevelSessionCore.ShouldLog(
                        "guidebot-dest", Time.time, 5f))
                    Debug.Log("[GuidebotSteering] overriding destination -> " +
                        dest.ToString() + " (" + what + ")");
            }
        }

        // B-node terrain scaffolding (Dec 5): the outside-waypoint
        // rule. Runs FIRST in PrefixInner, before the resync and the
        // crossings table. Returns true while the chain owns the
        // destination this tick (the caller calls SetDestination and
        // returns); false means "not outside, or no chain" -- fall
        // through to the normal rules, stock destination untouched.
        //
        //   (a) Outside test = a FRESH
        //       FindSegmentContainingWorldPosition(botPos) == -1.
        //       NEVER SegmentIndex / m_current_segment / m_my_seg --
        //       all sticky (Q2 §2): a bot standing on the terrain
        //       still reports its last inside segment (e.g. 782).
        //   (b) Chain selection covers BOTH chains + reverses, picked
        //       by objective -- see SelectBNodeChain. The bot joins
        //       via BuildBNodeRoute: the cost-shortest path through
        //       intermediate OUTSIDE nodes to the nearest outside
        //       chain node, then the chain remainder, every leg
        //       subdivided to kBNodeMaxLeg (35 m) -- never a straight
        //       steer at a far chain node (the Dec 5 room-13 stall).
        //       Outside means the node's D3 room is an outdoor room
        //       from the sidecar's portal handoffs (room 103 here) --
        //       see GuidebotBnodes.EnsureOutsideNodes. If no routed
        //       join can be built the rule hands back to stock; it
        //       never flies the raw chain.
        //       While a chain is active the destination sticks: the
        //       DoPathFollow postfix re-asserts the chain's aim after
        //       the stock follower runs (ReassertBNodeDestination),
        //       so the stock destination cannot overwrite it
        //       mid-chain -- in the Dec 5 re-flight the frame-final
        //       destination was the stock far-centre clamp, not the
        //       chain's waypoint.
        //       It then advances forward with the reach-based
        //       IsPassed pattern (the final indoor node uses the
        //       tighter kCrossingReach, the doorway pattern: it must
        //       be CROSSED, not parked on).
        //   (c) Own terrain lift: raycast-down to ground + 2.5 m --
        //       the LiftDestinationForTerrain pattern WITHOUT its
        //       destSeg/IsTerrainCube early-return (it returns early
        //       for points outside all segments, so it cannot be
        //       reused as-is) -- plus the same straight-line clearance
        //       guard from the bot to the lifted point.
        //   (d) Holds a valid m_guidebot_goal_segment while
        //       the chain is active, and refreshes the 30 s
        //       deactivate timer directly, so the timer cannot fire
        //       mid-chain and SetPathSegmentInfo does not hit its
        //       goal-segment == -1 abort. It does NOT overwrite the
        //       submode (Dec 7, Rank 2: the old GO_TO_SURFACE hold
        //       made stock clear the special goal segment -- flight
        //       8). The pre-chain objective is saved at engagement
        //       and restored at the grace-release handoff (see the
        //       s_bnodeSaved* fields): stock does NOT re-derive it --
        //       flight 8 refuted that assumption (the bot stayed
        //       GO_TO_SURFACE / goal 0 / special 0 for ~30 s after
        //       release, then stock derived GO_TO_EXIT).
        //   (e) Fail-open handoff on re-entry: the moment the fresh
        //       containment query returns a valid segment for the bot
        //       again, the chain state is cleared and the rule returns
        //       false -- stock re-paths within 3 s in TO_GOAL.
        //   (f) Logs the chain's outside/waypoint state EVERY tick
        //       while active (one compact line): the Dec 4 log's
        //       probe gap must not repeat.
        // Fail-open throughout: no sidecar, no chain, any exception
        // -> stock destination untouched.
        //
        // NOTE on m_target_is_portal: the rule deliberately does NOT
        // touch it. The flag drives stock DoPathFollow machinery
        // whose destination output the movement prefix overwrites
        // every tick while the chain is active, and whose
        // post-movement overwrite the DoPathFollow postfix undoes
        // by re-asserting the chain's aim (ReassertBNodeDestination);
        // clearing it would only change which stale inside aim the
        // stock code logs, never the bot's motion (the chain owns
        // m_next_destination_position at movement time and again
        // at the end of the frame).
        // DELETED Dec 9 (Outdoor Autopilot): the Dec 5 B-node
        // chain, the Dec 9 terrain beeline, the Dec 8 hand-back and
        // the global-chord outdoor IsPassed advance are all replaced
        // by the Outdoor Autopilot (TryEngageAutopilot /
        // TryAutopilotDestination, top of PrefixInner). This stub
        // stays so the call site and the chain helpers still compile
        // -- it always returns false (fail-open to stock). The chain
        // state fields and helpers below are unreachable dead code;
        // delete them in a cleanup pass once the Autopilot is
        // flight-proven.
        static bool TryBNodeOutsideDestination(Robot bot, out Vector3 dest)
        {
            dest = Vector3.zero;
            return false;
        }

        // Re-entry grace (Dec 6): reset the grace state only.
        // Called by ClearBNodeChain and by the outside-bounce reset.
        static void ResetBNodeGrace()
        {
            s_bnodeGraceSeg = -1;
            s_bnodeGraceTicks = 0;
            s_bnodeGraceEntryPos = Vector3.zero;
            s_bnodeGraceEntryVel = Vector3.zero;
            s_bnodeGraceEntryDot = -1f;
            s_bnodeGraceEntryIndex = 0;
        }

        // Re-entry grace (Dec 6): cosine between the bot's velocity
        // and the direction to the chain's current waypoint (the
        // lifted point -- the actual aim). 1.0 = flying straight at
        // the waypoint; ~0.5 = the flight-3 entry misalignment.
        // -1 when the bot is nearly still or the chain has no
        // waypoint (alignment is meaningless -- never spuriously
        // satisfied). Never throws.
        static float BNodeGraceAlignDot(Vector3 botPos, Vector3 vel)
        {
            try
            {
                if (s_bnodeNodes == null || s_bnodeIndex < 0 || s_bnodeIndex >= s_bnodeNodes.Length)
                    return -1f;
                if (vel.sqrMagnitude < 0.25f)
                    return -1f;
                Vector3 wp = LiftBNodeWaypoint(s_bnodeNodes[s_bnodeIndex], botPos);
                Vector3 toWp = wp - botPos;
                if (toWp.sqrMagnitude < 1e-6f)
                    return -1f;
                return Vector3.Dot(vel.normalized, toWp.normalized);
            }
            catch (Exception) { return -1f; }
        }

        static void ClearBNodeChain()
        {
            s_bnodeChain = null;
            s_bnodeChainStallRequest = false;
            s_bnodeNodes = null;
            s_bnodeDir = Vector3.zero;
            s_bnodeIndex = 0;
            s_bnodeGoalSeg = -1;
            s_bnodeReturning = false;
            s_bnodeSavedSubmode = AIGuidebotSubmodeType.NONE;
            s_bnodeSavedGoalSeg = -1;
            s_bnodeSavedSpecialGoalSeg = -1;
            s_bnodeSavedValid = false;
            s_bnodeLevel = null;
            s_bnodeJoinInfo = null;
            s_bnodeLastDest = Vector3.zero;
            s_bnodeLastDestValid = false;
            s_chainProgressArmed = false;
            ResetBNodeGrace();
            // Outdoor Autopilot (Dec 9): same level-change clear.
            ClearAutopilot();
            // The chain owned the destination; its beams go with it
            // (a no-op when the beams are off or were never drawn).
            GuidebotDebugBeams.Clear();
        }

        // Room-13 chain fix, round 2 (Dec 5): sticky destination
        // override. While a chain is active the stock follower
        // re-asserts its own destination AFTER the movement prefix
        // every frame -- DoPathFollowPreDefined re-derives it from
        // the stale inside route, RepairStaleDestination (inside
        // the resync) repairs it to a route segment centre, and
        // HoldPortalLine clamps it to a portal push-through point.
        // In the Dec 5 re-flight the frame-final destination was
        // the stock far-centre clamp (390.6, 54.8, 460.6), not the
        // chain's waypoint, and the per-tick log showed the two
        // systems alternating control. The movement prefix alone
        // cannot fix that: it runs BEFORE the stock follower in
        // the frame. This is called by the DoPathFollow postfix
        // AFTER the stock follower (and after the resync) -- the
        // last destination writer in the frame -- and re-asserts
        // the chain's aim from the last tick the outside rule ran,
        // so the frame-final destination is the chain's waypoint.
        // The stock destination rewrites are skipped on the same
        // frames (the postfix returns after this call): they read
        // stale inside-segment state that is meaningless while the
        // bot is outside. True = a chain is active and the
        // destination was re-asserted; false = no chain -- the
        // caller runs the stock HoldPortalLine / terrain lift /
        // log as before. A level change since the chain was built
        // clears the chain instead of re-asserting a stale aim.
        // Fail-open: any exception leaves the stock destination
        // in place (the movement prefix re-asserts the chain's aim
        // again on the next tick it runs).
        // Internal (not private): the DoPathFollow postfix calls it.
        internal static bool ReassertBNodeDestination(Robot bot)
        {
            try
            {
                if (s_bnodeChain == null || s_bnodeNodes == null || !s_bnodeLastDestValid)
                    return false;
                if (s_bnodeLevel != null)
                {
                    string level = null;
                    try
                    {
                        if (GameplayManager.Level != null)
                            level = GameplayManager.Level.FileName;
                    }
                    catch (Exception) { }
                    if (level != s_bnodeLevel)
                    {
                        ClearBNodeChain();
                        return false;
                    }
                }
                SetDestination(bot, s_bnodeLastDest,
                    "bnode stick " + s_bnodeChain + " wp " + s_bnodeIndex + "/" + s_bnodeNodes.Length);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotBnodes] sticky override failed: " + ex.ToString());
                return false;
            }
        }

        // Room-13 chain fix (Dec 5, round 2): build the route the
        // bot flies when a chain is (re)selected -- join + chain
        // remainder, every leg subdivided to kBNodeMaxLeg. General
        // rule, no room-13 values anywhere:
        //
        //   1. Join target = the chain node nearest the bot (3D)
        //      that is OUTSIDE (in the graph's outside set -- the
        //      sidecar's outdoor-room nodes). The chain's indoor
        //      endpoints can never be the target -- they fail the
        //      outside test by construction.
        //   2. Join start = the outside node nearest the bot.
        //   3. Join path = the cost-shortest path (Dijkstra on the
        //      D3 edge cost) from start to target over OUTSIDE nodes
        //      only. Never the full graph: from the Dec 5 stuck spot
        //      the nearest node overall is [34,4] (4.2 m) and the
        //      full-graph path to the room-13 join runs through
        //      indoor rooms 33->31->29->28->27->26->25->20->11->10->13
        //      -- walls the outside bot cannot fly through. The
        //      outside-only path instead follows D3's own
        //      traversable open-air edges (for the stuck spot:
        //      103:20 -> 103:19 -> 103:15 -> 103:6 -> 103:5, around
        //      the south side through the valley instead of straight
        //      east across the ridge that pinned the bot).
        //   4. Route = join path + chain nodes after the join target
        //      (travel order, join target deduped), then Subdivide:
        //      the first bot->node leg and every chain leg over
        //      kBNodeMaxLeg are split into equal sub-legs, so no
        //      straight steer is ever longer than the threshold.
        //
        // Fail-open at every step, and the failure mode changed in
        // round 2: no chain keys, no outside set, no outside chain
        // node, no join path -> null, and the caller hands back to
        // stock. The fix #1 fallback (steer at the nearest chain
        // node and subdivide from there) is GONE: a subdivided 167 m
        // straight leg is still the original bug, and the Dec 5
        // re-flight proved it -- the fallback fired, the bot sat at
        // wp 0/11 for 23 ticks and re-entered after 2.5 m. The
        // full-graph Dijkstra was considered as the fallback and
        // rejected for the reason in (3): its path runs through the
        // mine interior, so steering an outside bot along it would
        // pin the bot on the mine wall -- the same failure in a new
        // direction. Stock handoff is the only fallback.
        // s_bnodeJoinInfo records how the route was built (or why
        // it was not) for the selection log line. Never throws: any
        // exception returns null.
        static Vector3[] BuildBNodeRoute(GuidebotBnodes.BNodeGraph graph,
            Vector3 botPos, Vector3[] chainNodes, string[] chainKeys)
        {
            s_bnodeJoinInfo = "(no routed join: route not built)";
            try
            {
                if (chainKeys == null || chainKeys.Length != chainNodes.Length)
                    return null;
                if (!GuidebotBnodes.EnsureOutsideNodes(graph))
                {
                    s_bnodeJoinInfo = "(no routed join: no outside nodes)";
                    return null;
                }
                HashSet<string> outside = graph.OutsideNodes;
                // (1) Join target: nearest OUTSIDE chain node.
                int joinIdx = -1;
                float bestTarget = float.MaxValue;
                for (int i = 0; i < chainKeys.Length; i++)
                {
                    if (!outside.Contains(chainKeys[i]))
                        continue;
                    float d2 = (botPos - chainNodes[i]).sqrMagnitude;
                    if (d2 < bestTarget) { bestTarget = d2; joinIdx = i; }
                }
                if (joinIdx < 0)
                {
                    // No chain node is outside: there is no routed
                    // join to build. Hand back to stock (the caller
                    // returns false) -- never steer at the nearest
                    // chain node instead.
                    s_bnodeJoinInfo = "(no routed join: no outside chain node)";
                    return null;
                }
                string targetKey = chainKeys[joinIdx];
                // (2) Join start: nearest OUTSIDE node to the bot.
                string startKey = null;
                float bestStart = float.MaxValue;
                foreach (string key in outside)
                {
                    Vector3 p = Vector3.zero;
                    if (!graph.Nodes.TryGetValue(key, out p))
                        continue;
                    float d2 = (botPos - p).sqrMagnitude;
                    if (d2 < bestStart) { bestStart = d2; startKey = key; }
                }
                if (startKey == null)
                {
                    s_bnodeJoinInfo = "(no routed join: no outside start node)";
                    return null;
                }
                // (3) Join path over outside nodes only.
                List<string> joinPath = null;
                if (!GuidebotBnodes.TryFindPath(graph, startKey, targetKey, outside, out joinPath) ||
                    joinPath == null || joinPath.Count == 0)
                {
                    s_bnodeJoinInfo = "(no routed join: no outside path " + startKey +
                        " -> " + targetKey + ")";
                    return null;
                }
                // (4) Route = join path + chain remainder after the
                // join target, then subdivide every leg.
                var pts = new List<Vector3>();
                foreach (string key in joinPath)
                {
                    Vector3 p = Vector3.zero;
                    if (graph.Nodes.TryGetValue(key, out p))
                        pts.Add(p);
                }
                for (int i = joinIdx + 1; i < chainNodes.Length; i++)
                    pts.Add(chainNodes[i]);
                string info = "";
                Vector3[] route = SubdivideBNodeRoute(pts, botPos, out info);
                s_bnodeJoinInfo = "(join " + startKey + " -> " + targetKey +
                    " via " + (joinPath.Count - 1) + " hops, " + info + ")";
                return route;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotBnodes] route build failed: " + ex.ToString());
                s_bnodeJoinInfo = "(no routed join: route build threw)";
                return null;
            }
        }

        // Subdivide every leg of a waypoint list to at most
        // kBNodeMaxLeg: for a leg A->B of length d, insert
        // ceil(d / kBNodeMaxLeg) - 1 evenly spaced points, so the
        // resulting sub-legs are all <= kBNodeMaxLeg. The FIRST leg
        // runs from `fromPos` (the bot's position at route-build
        // time) to pts[0] -- it is subdivided the same way, so the
        // bot never steers straight at a first waypoint more than
        // the threshold away either. Endpoints are preserved exactly
        // (the route still ends at the chain's last node). `info`
        // reports the input/output waypoint counts for the log.
        static Vector3[] SubdivideBNodeRoute(List<Vector3> pts, Vector3 fromPos, out string info)
        {
            info = "";
            var route = new List<Vector3>();
            if (pts == null || pts.Count == 0)
                return route.ToArray();
            int subdivided = 0;
            Vector3 prev = fromPos;
            foreach (Vector3 pt in pts)
            {
                float d = Vector3.Distance(prev, pt);
                if (d > kBNodeMaxLeg)
                {
                    int segs = (int)Math.Ceiling(d / kBNodeMaxLeg);
                    if (segs < 2)
                        segs = 2;
                    for (int s = 1; s < segs; s++)
                    {
                        float t = (float)s / segs;
                        route.Add(prev + (pt - prev) * t);
                        subdivided++;
                    }
                }
                route.Add(pt);
                prev = pt;
            }
            info = pts.Count + " pts -> " + route.Count + " wps (" + subdivided + " subdivided)";
            return route.ToArray();
        }

        // Goal-component filter (Dec 7, Rank 2): among the
        // candidate chains, keep only those whose far-end indoor
        // segment can reach the bot's special goal segment WITHOUT
        // leaving indoor volume (indoor reachability: no terrain
        // cubes, no active forcefield). A chain whose far end is in
        // a different indoor building (no indoor path to the goal)
        // is dropped -- on D3 Level 1 that is exit_to_room13 for
        // GO_TO_KEY (its far end, Room 13, is in Building A; the
        // only route to the key goes back outside through the
        // 1706<->1707 portal and across the terrain, which stock
        // steering cannot fly), while exit_to_room46 reaches the
        // key in 113 indoor hops. General: the far end comes from
        // the chain's own last node, the reachability from the
        // indoor BFS -- no segment, coordinate, or chain names.
        // Fail-open: if the goal is unknown (<= 0), the check
        // throws, a chain's far end cannot be contained, or NO
        // candidate reaches the goal, the unfiltered candidates are
        // returned and the existing proximity rule decides.
        static string[] FilterChainsByGoal(GuidebotBnodes.BNodeGraph graph, LevelData ld, Robot bot, string[] candidates, int goalSeg)
        {
            if (candidates == null || candidates.Length == 0 || goalSeg <= 0 || ld == null || bot == null)
                return candidates;
            try
            {
                var kept = new List<string>();
                foreach (string name in candidates)
                {
                    Vector3[] nodes = null;
                    if (!GuidebotBnodes.TryGetChain(graph, name, out nodes) || nodes == null || nodes.Length < 2)
                        continue;
                    int farSeg = -1;
                    try { farSeg = ld.FindSegmentContainingWorldPosition(nodes[nodes.Length - 1], bot.m_current_segment); } catch (Exception) { }
                    if (farSeg < 0)
                        continue;
                    if (Pathfinding_FindShortestPath_ForcefieldAware.IsIndoorReachable(farSeg, goalSeg))
                        kept.Add(name);
                }
                if (kept.Count > 0)
                    return kept.ToArray();
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotBnodes] goal-component chain filter failed: " + ex.ToString());
            }
            return candidates;
        }

        // Refresh the 30 s GuideBot deactivate timer directly (Dec 7,
        // Rank 2): the (d) hold no longer overwrites the submode to
        // GO_TO_SURFACE, so DoModeGuidebot does not refresh the timer
        // for GO_TO_PLAYER / WANDER_NEAR_PLAYER -- the direct refresh
        // covers every submode. Same pattern as GuidebotStuckReturn
        // (reflection on the private static Robot field, cached,
        // fail-open). The value is GameplayManager.m_game_time + 30,
        // exactly what stock sets.
        private static System.Reflection.FieldInfo s_deactivateTimerField;
        private static bool s_deactivateTimerLookedUp;

        internal static void RefreshDeactivateTimer()
        {
            try
            {
                if (!s_deactivateTimerLookedUp)
                {
                    s_deactivateTimerLookedUp = true;
                    s_deactivateTimerField = typeof(Robot).GetField("m_guidebot_deactivate_timer",
                        System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Static);
                    if (s_deactivateTimerField == null)
                    {
                        Debug.Log("[GuidebotSteering] m_guidebot_deactivate_timer field not found -- timer refresh disabled");
                    }
                }
                if (s_deactivateTimerField == null)
                    return;
                s_deactivateTimerField.SetValue(null, (float)GameplayManager.m_game_time + 30f);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] deactivate-timer refresh failed: " + ex.ToString());
            }
        }

        // Spawn-gap probe distance (Dec 7, Rank 2): the bot reads
        // outside (botSeg == -1) but is within this distance of an
        // indoor segment -- a geometry crack, not open terrain.
        private const float kBNodeGapProbe = 3.0f;

        // Spawn-gap test (Dec 7, Rank 2): probe the six axis
        // directions around the bot; true if any probe point lands
        // inside a NON-TERRAIN segment. General: no segment numbers
        // or coordinates -- it is a property of the bot's position
        // relative to indoor volume. Fail-open: any exception returns
        // false (do not suppress engagement on a lookup problem).
        static bool IsNearIndoorSegment(LevelData ld, Vector3 botPos)
        {
            try
            {
                if (ld == null)
                    return false;
                Vector3[] offsets = new Vector3[]
                {
                    new Vector3(kBNodeGapProbe, 0f, 0f),
                    new Vector3(-kBNodeGapProbe, 0f, 0f),
                    new Vector3(0f, kBNodeGapProbe, 0f),
                    new Vector3(0f, -kBNodeGapProbe, 0f),
                    new Vector3(0f, 0f, kBNodeGapProbe),
                    new Vector3(0f, 0f, -kBNodeGapProbe),
                };
                foreach (Vector3 off in offsets)
                {
                    int seg = -1;
                    try { seg = ld.FindSegmentContainingWorldPosition(botPos + off); } catch (Exception) { }
                    if (seg >= 0 && !IsTerrainCube(seg))
                        return true;
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Chain selection -- covers BOTH chains + reverses. Two
        // orthogonal choices:
        //   - DIRECTION (which end of the pair): from the bot's GOAL
        //     (Dec 7, chain-direction fix). The pre-fix code decided
        //     direction from the PLAYER's position alone (inside ->
        //     *_to_exit, outside -> exit_to_room*), which is
        //     goal-blind: in flight 6 the bot's submode was GO_TO_KEY
        //     (goal 752, the key, inside the level) and the player
        //     was inside, so it picked room13_to_exit (goalSeg 1708,
        //     the forcefield exit) and the bot flew to the exit
        //     instead of crossing the terrain to the open Room 46 entrance.
        //     The submode is the bot's objective: GO_TO_EXIT (or
        //     GO_TO_SURFACE) means the exit/surface is the goal
        //     (traverse toward the exit); GO_TO_KEY and the other
        //     indoor objectives mean the goal is inside the level
        //     (traverse toward a room/re-entry point). GO_TO_PLAYER
        //     / WANDER_NEAR_PLAYER mean the goal IS the player, so
        //     the direction follows the player (inside -> into the
        //     level; outside -> to the exit). A 3D-distance rule
        //     ("closest chain end to the goal") does NOT work: the
        //     key (736.7, 37.0, 420.5) is 75 m from the exit end but
        //     248 m from the room-13 end, so it would pick the exit
        //     end -- the wrong direction. The submode is the only
        //     signal that carries the objective.
        //   - ROOM (13 vs 46): as before -- nearest chain to the bot
        //     when there is no player or the player is inside; when
        //     the player is outside and the direction is into the
        //     level, the outbound chain whose FAR end (room node) is
        //     nearest (3D) to the player. When the direction is to
        //     the exit and the player is outside, both chains end at
        //     the same exit, so the far end cannot discriminate the
        //     room -- fall back to the chain nearest the bot.
        //     Tie (or ambiguous) defaults to room 46 (nearer,
        //     ground-level).
        // With kBNodePreferOpenAir false the ground-hugging variant
        // names ("<chain>_ground") are selected instead; sidecar v1
        // carries only the cost-shortest chains, so those lookups
        // fail and SelectBNodeChain returns null (fail-open).
        // Null = no chain is sensible -> stock destination untouched.
        // NOTE: the caller latches the chain (only selects at fresh
        // engagement). The engagement no longer overwrites the submode
        // (Dec 7, Rank 2 dropped the GO_TO_SURFACE hold), but the
        // latch stays: a mid-leg re-selection could still flip the
        // chain if the submode changes (player command), and the
        // active chain never changes mid-leg.
        static string SelectBNodeChain(GuidebotBnodes.BNodeGraph graph, LevelData ld, Robot bot, Vector3 botPos,
            Vector3 playerPos, bool havePlayer, bool playerInside,
            AIGuidebotSubmodeType botSubmode, int goalSeg)
        {
            string suffix = kBNodePreferOpenAir ? "" : "_ground";
            bool wantExit = ChainDirectionToExit(botSubmode, playerInside, havePlayer);
            // The two chains in the chosen direction (room 46 vs room
            // 13). The goal-component filter (Dec 7, Rank 2) drops
            // any whose far-end indoor segment cannot reach the
            // bot's special goal WITHOUT leaving indoor volume
            // (indoor reachability: no terrain, no active
            // forcefield) -- on D3 Level 1 that drops
            // exit_to_room13 for GO_TO_KEY (Room 13 is in Building
            // A; the only route to the key goes back outside) and
            // keeps exit_to_room46 (Room 46 reaches the key in 113
            // indoor hops). If none reaches, or the check is
            // unavailable, the unfiltered pair stands and the
            // proximity rule below decides (fail-open).
            string c46 = (wantExit ? "room46_to_exit" : "exit_to_room46") + suffix;
            string c13 = (wantExit ? "room13_to_exit" : "exit_to_room13") + suffix;
            string[] reaching = FilterChainsByGoal(graph, ld, bot, new string[] { c46, c13 }, goalSeg);
            if (reaching == null || reaching.Length == 0)
                return null;
            if (reaching.Length == 1)
                return reaching[0];
            // Two candidates in the chosen direction: the existing
            // proximity rule decides.
            if (!havePlayer || playerInside)
            {
                float d0 = GuidebotBnodes.NearestChainDistance(graph, reaching[0], botPos);
                float d1 = GuidebotBnodes.NearestChainDistance(graph, reaching[1], botPos);
                if (d0 < 0f && d1 < 0f)
                    return null;
                if (d0 < 0f)
                    return reaching[1];
                if (d1 < 0f)
                    return reaching[0];
                return (d0 <= d1) ? reaching[0] : reaching[1];
            }
            if (!wantExit)
            {
                Vector3 far0 = Vector3.zero;
                Vector3 far1 = Vector3.zero;
                bool have0 = GuidebotBnodes.TryGetChainEnd(graph, reaching[0], out far0);
                bool have1 = GuidebotBnodes.TryGetChainEnd(graph, reaching[1], out far1);
                if (!have0 && !have1)
                    return null;
                if (!have0)
                    return reaching[1];
                if (!have1)
                    return reaching[0];
                float dist0 = Vector3.Distance(playerPos, far0);
                float dist1 = Vector3.Distance(playerPos, far1);
                return (dist0 <= dist1) ? reaching[0] : reaching[1];
            }
            // Player outside and direction is to the exit: both
            // *_to_exit chains end at the same exit, so the far end
            // cannot discriminate the room -- nearest chain to the
            // bot instead.
            {
                float d0 = GuidebotBnodes.NearestChainDistance(graph, reaching[0], botPos);
                float d1 = GuidebotBnodes.NearestChainDistance(graph, reaching[1], botPos);
                if (d0 < 0f && d1 < 0f)
                    return null;
                if (d0 < 0f)
                    return reaching[1];
                if (d1 < 0f)
                    return reaching[0];
                return (d0 <= d1) ? reaching[0] : reaching[1];
            }
        }

        // Chain direction (Dec 7, chain-direction fix): which end of
        // the chain pair the bot traverses toward. True = toward the
        // exit (*_to_exit); false = toward a room/re-entry point
        // (exit_to_room*). Decided by the bot's submode (its
        // objective), NOT by the player's position alone:
        //   GO_TO_EXIT / GO_TO_SURFACE: the exit/surface is the goal.
        //   GO_TO_KEY and every other indoor objective: the goal is
        //     inside the level (a key, door, robot, powerup, ...).
        //   GO_TO_PLAYER / WANDER_NEAR_PLAYER: the goal IS the
        //     player, so the direction follows the player (inside ->
        //     into the level; outside -> to the exit). No player to
        //     judge by -> to the exit (fail-open, the pre-fix
        //     behaviour for !havePlayer).
        static bool ChainDirectionToExit(AIGuidebotSubmodeType botSubmode,
            bool playerInside, bool havePlayer)
        {
            switch (botSubmode)
            {
                case AIGuidebotSubmodeType.GO_TO_EXIT:
                case AIGuidebotSubmodeType.GO_TO_SURFACE:
                    return true;
                case AIGuidebotSubmodeType.GO_TO_KEY:
                    return false;
                case AIGuidebotSubmodeType.GO_TO_PLAYER:
                case AIGuidebotSubmodeType.WANDER_NEAR_PLAYER:
                    return !havePlayer || !playerInside;
                default:
                    // Every other submode is an indoor objective
                    // (security door, reactor/boss, robot, armor,
                    // energy/ammo, powerup, cryotube, energy center,
                    // alien ship, go-away, none/start/napping).
                    return false;
            }
        }

        // The far doorway's indoor segment: the segment containing
        // the chain's last node (0.15 m inside the portal plane).
        // Fallbacks: the player's sticky segment, then the bot's.
        // -1 when nothing valid is available (the caller then leaves
        // m_guidebot_goal_segment alone).
        static int FindBNodeGoalSegment(LevelData ld, Robot bot, Vector3 farIndoorNode)
        {
            try
            {
                int seg = -1;
                try { seg = ld.FindSegmentContainingWorldPosition(farIndoorNode, bot.m_current_segment); } catch (Exception) { }
                if (seg >= 0 && ld.Segments != null && seg < ld.Segments.Length)
                    return seg;
            }
            catch (Exception) { }
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship != null)
                {
                    int playerSeg = ship.GetMovingObject().CurrentSegmentIndex;
                    if (playerSeg >= 0)
                        return playerSeg;
                }
            }
            catch (Exception) { }
            try
            {
                if (bot.m_current_segment >= 0)
                    return bot.m_current_segment;
            }
            catch (Exception) { }
            return -1;
        }

        // Terrain beeline (Dec 9, flight-14 fix): is the straight
        // line from the bot to a target clear of collision? Same
        // mask as LiftBNodeWaypoint (everything except the robot
        // layer), triggers ignored. True when the ray reaches the
        // target with no hit; false when anything -- the ridge, a
        // building wall, the chunk-11 slab -- is in the way. Exact
        // test, no tolerance: a hit even just short of the target
        // is a wall face the bot cannot fly through (flight 13:
        // the line to the doorway node crosses the solid west
        // face of seg 1711 0.9 m north of the doorway). Fail-open:
        // any exception returns false and the chain stands.
        static bool IsBNodeLineClear(Vector3 from, Vector3 to)
        {
            try
            {
                Vector3 d = to - from;
                float dist = d.magnitude;
                if (dist < 0.05f)
                    return true;
                int mask = ~(1 << 11); // everything except the robot layer
                RaycastHit hit;
                return !Physics.Raycast(from, d / dist, out hit, dist, mask,
                    QueryTriggerInteraction.Ignore);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Own terrain lift for a B-node waypoint: raycast down from
        // waypoint + 40y (mask everything except the robot layer,
        // QueryTriggerInteraction.Ignore, 80 m) and aim at ground +
        // 2.5 m -- the SAME pattern as LiftDestinationForTerrain, but
        // WITHOUT its destSeg/IsTerrainCube early-return (it returns
        // early for points outside all segments, so it cannot be
        // reused as-is). Never lowers the waypoint; never lifts more
        // than 20 m. The straight-line clearance guard from the bot
        // to the lifted point (a hit means a ceiling/wall is in the
        // way -- the seg-1389 chunk-11 slab lesson) leaves the
        // waypoint unlifted. Fail-open: no ray hit or any exception
        // leaves the waypoint alone.
        static Vector3 LiftBNodeWaypoint(Vector3 wp, Vector3 botPos)
        {
            try
            {
                Vector3 origin = wp + new Vector3(0f, 40f, 0f);
                int mask = ~(1 << 11); // everything except the robot layer
                RaycastHit hit;
                if (!Physics.Raycast(origin, Vector3.down, out hit, 80f, mask,
                    QueryTriggerInteraction.Ignore))
                    return wp; // no ground under the waypoint: leave it alone
                float lifted = hit.point.y + 2.5f;
                if (lifted <= wp.y || lifted > wp.y + 20f)
                    return wp;
                Vector3 liftedWp = new Vector3(wp.x, lifted, wp.z);
                Vector3 toLifted = liftedWp - botPos;
                float distToLifted = toLifted.magnitude;
                if (distToLifted > 0.05f)
                {
                    RaycastHit guardHit;
                    if (Physics.Raycast(botPos, toLifted / distToLifted,
                            out guardHit, distToLifted, mask,
                            QueryTriggerInteraction.Ignore))
                        return wp; // blocked: a ceiling (or wall) is in the way
                }
                return liftedWp;
            }
            catch (Exception)
            {
                return wp;
            }
        }

        // Glass-route fix (Fix list #5, Nov 22): splice baked detours
        // for BLOCKED (glass) legs into a freshly built GuideBot path.
        // The stock pathfinder has no glass concept, so the avoidance
        // happens here, at path-build time, in the CreatePathToSegment
        // postfix -- after a NEW path was built (never on a kept-path
        // skip: a spliced path stays spliced when re-used) and before
        // the m_target_is_portal reset / any index logic reads it.
        // One pass over the path's adjacent pairs; each pair matching
        // a blocked leg (either direction) is replaced by the baked
        // detour -- forward order [a, v1..vn, b] for a path pair (a,b),
        // REVERSED [b, vn..v1, a] for a path pair (b,a). A path can
        // contain several blocked legs (the L1 spawn->key route uses
        // two); all are replaced in the one pass. Detours contain no
        // blocked legs (bake guarantee), so no chained re-splice.
        // Fail-open: a blocked leg with no detour, an empty detour,
        // or a splice that would overflow Global_path leaves the
        // stock path untouched and logs once. GuideBot only (the
        // postfix gates on m_is_guide_bot); every other robot's paths
        // never reach this code.
        internal static void SpliceBlockedLegs(Robot bot)
        {
            try
            {
                if (bot == null || bot.Global_path == null || bot.Global_path_length <= 0)
                    return;
                CrossingsTable table = GetTable();
                if (table == null || (table.BlockedLegs.Count == 0 && table.DirectedBlocks.Count == 0))
                    return;
                int len = bot.Global_path_length;
                var path = new List<int>(len);
                for (int i = 0; i < len; i++)
                    path.Add(bot.Global_path[i]);
                List<int> spliced = SpliceBlockedLegsIntoPath(path, table, bot.Global_path.Length);
                if (object.ReferenceEquals(spliced, path))
                    return; // unchanged (nothing spliced, or fail-open)
                for (int i = 0; i < spliced.Count; i++)
                    bot.Global_path[i] = spliced[i];
                bot.Global_path_length = spliced.Count;
            }
            catch (Exception ex)
            {
                // Fail-open: a splice bug must never break pathing --
                // the stock path stands.
                Debug.Log("[GuidebotSteering] BLOCKED splice failed: " + ex.ToString());
            }
        }

        static BlockedLeg FindBlockedLeg(CrossingsTable table, int a, int b)
        {
            foreach (BlockedLeg leg in table.BlockedLegs)
            {
                if ((leg.A == a && leg.B == b) || (leg.A == b && leg.B == a))
                    return leg;
            }
            return null;
        }

        static DirectedBlock FindDirectedBlock(CrossingsTable table, int fromSeg, int toSeg)
        {
            foreach (DirectedBlock db in table.DirectedBlocks)
            {
                if (db.From == fromSeg && db.To == toSeg)
                    return db;
            }
            return null;
        }

        // Pure path rebuild (no Robot access, so it is unit-testable):
        // returns a NEW list when at least one leg was spliced, the
        // INPUT list (same reference) when nothing changed or when a
        // fail-open bail left the stock path untouched. maxLen is the
        // Global_path array capacity (1000): a splice that would
        // overflow it returns the input unchanged.
        static void LogSteer(string msg)
        {
            if (D3Sidecar.LogSink != null)
                D3Sidecar.LogSink(msg);
            else
                Debug.Log(msg);
        }

        static List<int> SpliceBlockedLegsIntoPath(List<int> path, CrossingsTable table, int maxLen)
        {
            if (path == null || path.Count < 2 || table == null ||
                (table.BlockedLegs.Count == 0 && table.DirectedBlocks.Count == 0))
                return path;
            var outPath = new List<int>(path.Count);
            outPath.Add(path[0]);
            bool changed = false;
            for (int i = 0; i + 1 < path.Count; i++)
            {
                int a = path[i], b = path[i + 1];
                BlockedLeg leg = FindBlockedLeg(table, a, b);
                if (leg != null)
                {
                    if (leg.Via.Count == 0)
                    {
                        LogSteer("[GuidebotSteering] BLOCKED leg " + leg.A + "<->" + leg.B +
                            " has no detour -- leaving stock path");
                        outPath.Add(b);
                        continue;
                    }
                    changed = true;
                    if (a == leg.A && b == leg.B)
                    {
                        foreach (int v in leg.Via)
                            outPath.Add(v);
                        outPath.Add(b);
                    }
                    else
                    {
                        for (int k = leg.Via.Count - 1; k >= 0; k--)
                            outPath.Add(leg.Via[k]);
                        outPath.Add(b);
                    }
                    if (outPath.Count > maxLen)
                    {
                        LogSteer("[GuidebotSteering] BLOCKED splice would exceed path capacity (" +
                            outPath.Count + " > " + maxLen + ") -- leaving stock path");
                        return path;
                    }
                    LogSteer("[GuidebotSteering] spliced BLOCKED leg " + leg.A + "<->" + leg.B +
                        ": inserted " + leg.Via.Count + " detour segments");
                    continue;
                }
                DirectedBlock db = FindDirectedBlock(table, a, b);
                if (db != null)
                {
                    if (db.Via.Count == 0)
                    {
                        outPath.Add(b);
                        continue;
                    }
                    changed = true;
                    foreach (int v in db.Via)
                        outPath.Add(v);
                    outPath.Add(b);
                    if (outPath.Count > maxLen)
                    {
                        LogSteer("[GuidebotSteering] DIRECTED_BLOCK splice would exceed path capacity (" +
                            outPath.Count + " > " + maxLen + ") -- leaving stock path");
                        return path;
                    }
                    LogSteer("[GuidebotSteering] spliced DIRECTED_BLOCK " + db.From + "->" + db.To +
                        ": inserted " + db.Via.Count + " detour segments");
                    continue;
                }
                outPath.Add(b);
            }
            if (!changed)
                return path;
            return outPath;
        }

        internal static List<int> SpliceSidecarCrossingsForTest(List<int> path,
            D3Sidecar.GuidebotCrossingsRecord gc, int maxLen)
        {
            CrossingsTable t = BuildTableFromSidecar(gc);
            return SpliceBlockedLegsIntoPath(path, t, maxLen);
        }

        static CrossingsTable BuildTableFromSidecar(D3Sidecar.GuidebotCrossingsRecord gc)
        {
            var table = new CrossingsTable { Source = "sidecar:" + (gc != null ? (gc.Source ?? "unknown") : "none") };
            if (gc == null)
                return table;
            foreach (D3Sidecar.GuidebotDoorwayRecord d in gc.Doorways)
            {
                var dw = new DoorwayEntry { From = d.FromSeg, To = d.ToSeg, Crossing = d.Crossing };
                if (d.Approach != null)
                    dw.Approach.AddRange(d.Approach);
                table.Doorways.Add(dw);
            }
            foreach (D3Sidecar.GuidebotRidgeRecord r in gc.Ridges)
            {
                var rg = new RidgeEntry { ZMin = r.ZMin, ZMax = r.ZMax, ClimbY = r.ClimbY };
                foreach (int[] p in r.Legs)
                    rg.Legs.Add(new RidgeLeg { From = p[0], To = p[1] });
                rg.Waypoints.AddRange(r.Waypoints);
                table.Ridges.Add(rg);
            }
            foreach (D3Sidecar.GuidebotBlockedLegRecord b in gc.BlockedLegs)
            {
                var bl = new BlockedLeg { A = b.SegA, B = b.SegB };
                bl.Via.AddRange(b.Detour);
                table.BlockedLegs.Add(bl);
            }
            foreach (D3Sidecar.GuidebotDirectedBlockRecord db in gc.DirectedBlocks)
            {
                var dbe = new DirectedBlock { From = db.FromSeg, To = db.ToSeg };
                dbe.Via.AddRange(db.Detour);
                table.DirectedBlocks.Add(dbe);
            }
            return table;
        }

        // Dec 22 2026: F6 A/B toggle clears the crossings table
        // cache so the next tick rebuilds from the active set.
        public static void ClearCrossingsTableCache()
        {
            s_table = null;
            s_tableFailed = false;
            s_tableLevel = null;
            s_lastDest = null;
        }

        static CrossingsTable GetTable()
        {
            string level = null;
            try
            {
                if (GameplayManager.Level != null)
                    level = GameplayManager.Level.FileName;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] level name read failed: " + ex.Message);
            }
            if (s_table != null && s_tableLevel == level)
                return s_table;
            if (s_tableFailed && s_tableLevel == level)
                return new CrossingsTable { Source = "empty" };

            // (Re)load for this level.
            s_table = null;
            s_tableFailed = false;
            s_tableLevel = level;
            s_lastDest = null;

            // Dec 22 2026 A/B: universal mode must NOT read the
            // legacy canonical txt (that is the hand control);
            // it falls through to the universal sidecar set.
            bool universalAb = false;
            try
            {
                D3Sidecar.SidecarData scAb = D3Sidecar.Get();
                universalAb = scAb != null &&
                    scAb.GuidebotLegsAbAvailable &&
                    scAb.GuidebotLegsMode == "universal";
            }
            catch (Exception) { }
            // 1. Legacy canonical crossings .txt first (L1 verbatim,
            // hand mode only when A/B sections are present).
            string text = null;
            try
            {
                if (!universalAb)
                    text = DataReader.GetGuidebotCrossingsData();
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] crossings txt loader failed: " + ex.ToString());
            }
            if (!string.IsNullOrEmpty(text))
            {
                s_table = Parse(text);
                if (s_table != null)
                {
                    s_table.Source = "legacy_txt";
                    Debug.Log("[GuidebotSteering] loaded crossings table (txt) for level " + level +
                        " (" + s_table.Doorways.Count + " doorway, " +
                        s_table.Ridges.Count + " ridge, " +
                        s_table.BlockedLegs.Count + " blocked)");
                    return s_table;
                }
            }

            // 2. Universal sidecar.guidebot_crossings (L2-L15, Dec 21 2026).
            try
            {
                D3Sidecar.SidecarData sc = D3Sidecar.Get();
                if (sc != null && sc.GuidebotCrossings != null)
                {
                    s_table = BuildTableFromSidecar(sc.GuidebotCrossings);
                    Debug.Log("[GuidebotSteering] loaded crossings table (sidecar) for level " + level +
                        " (" + s_table.Doorways.Count + " doorway, " +
                        s_table.Ridges.Count + " ridge, " +
                        s_table.BlockedLegs.Count + " blocked, " +
                        s_table.DirectedBlocks.Count + " directed)");
                    return s_table;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] sidecar crossings build failed: " + ex.Message);
            }

            // 3. Always return an empty table instead of null so sidecar
            //    guidebot_legs[] and stuck-recovery still run on every level.
            s_table = new CrossingsTable { Source = "empty" };
            return s_table;
        }

        static string[] Tokens(string line)
        {
            return line.Split(new char[] { ' ', '\t', ';' },
                StringSplitOptions.RemoveEmptyEntries);
        }

        static bool TryFloat(string s, out float v)
        {
            return float.TryParse(s, NumberStyles.Float,
                CultureInfo.InvariantCulture, out v);
        }

        static bool TryInt(string s, out int v)
        {
            return int.TryParse(s, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out v);
        }

        static CrossingsTable Parse(string text)
        {
            string[] lines = text.Split(new char[] { '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2)
            {
                Debug.Log("[GuidebotSteering] bad crossings table (too few lines).");
                return null;
            }
            if (lines[0].Trim() != "GUIDEBOT_CROSSINGS")
            {
                Debug.Log("[GuidebotSteering] bad crossings header (expected GUIDEBOT_CROSSINGS).");
                return null;
            }
            int version;
            if (!TryInt(lines[1].Trim(), out version) || version != 1)
            {
                Debug.Log("[GuidebotSteering] bad crossings version (expected 1).");
                return null;
            }
            var table = new CrossingsTable();
            int i = 2;
            while (i < lines.Length)
            {
                string[] t = Tokens(lines[i].Trim());
                if (t.Length == 0) { i++; continue; }
                if (t[0] == "DOORWAY")
                {
                    // DOORWAY <from> <to> <cx> <cy> <cz> <near> <far>
                    //   [<n_appr> <ax> <ay> <az> ...]
                    // The optional approach suffix (spawn-exit fix,
                    // Nov 22) lists staging points on the FROM side,
                    // in from->to order. No suffix = the original
                    // single-point doorway (42<->807).
                    if (t.Length < 8)
                    {
                        Debug.Log("[GuidebotSteering] bad DOORWAY line: " + lines[i]);
                        return null;
                    }
                    var dw = new DoorwayEntry();
                    float cx, cy, cz;
                    if (!TryInt(t[1], out dw.From) || !TryInt(t[2], out dw.To) ||
                        !TryFloat(t[3], out cx) || !TryFloat(t[4], out cy) ||
                        !TryFloat(t[5], out cz))
                    {
                        Debug.Log("[GuidebotSteering] bad DOORWAY numbers: " + lines[i]);
                        return null;
                    }
                    dw.Crossing = new Vector3(cx, cy, cz);
                    if (t.Length >= 9)
                    {
                        int nAppr;
                        if (!TryInt(t[8], out nAppr) || nAppr < 0 ||
                            t.Length < 9 + 3 * nAppr)
                        {
                            Debug.Log("[GuidebotSteering] bad DOORWAY approach: " + lines[i]);
                            return null;
                        }
                        for (int k = 0; k < nAppr; k++)
                        {
                            float ax, ay, az;
                            if (!TryFloat(t[9 + 3 * k], out ax) ||
                                !TryFloat(t[10 + 3 * k], out ay) ||
                                !TryFloat(t[11 + 3 * k], out az))
                            {
                                Debug.Log("[GuidebotSteering] bad DOORWAY approach numbers: " + lines[i]);
                                return null;
                            }
                            dw.Approach.Add(new Vector3(ax, ay, az));
                        }
                    }
                    table.Doorways.Add(dw);
                    i++;
                }
                else if (t[0] == "RIDGE")
                {
                    // RIDGE <z_min> <z_max> <climb_y> <n_wp> <n_legs>
                    //       <leg_from> <leg_to> ...
                    if (t.Length < 6)
                    {
                        Debug.Log("[GuidebotSteering] bad RIDGE line: " + lines[i]);
                        return null;
                    }
                    var rg = new RidgeEntry();
                    int nWp, nLegs;
                    if (!TryFloat(t[1], out rg.ZMin) || !TryFloat(t[2], out rg.ZMax) ||
                        !TryFloat(t[3], out rg.ClimbY) ||
                        !TryInt(t[4], out nWp) || !TryInt(t[5], out nLegs))
                    {
                        Debug.Log("[GuidebotSteering] bad RIDGE numbers: " + lines[i]);
                        return null;
                    }
                    if (t.Length < 6 + 2 * nLegs)
                    {
                        Debug.Log("[GuidebotSteering] RIDGE line missing legs: " + lines[i]);
                        return null;
                    }
                    for (int l = 0; l < nLegs; l++)
                    {
                        int lf, lt;
                        if (!TryInt(t[6 + 2 * l], out lf) || !TryInt(t[7 + 2 * l], out lt))
                        {
                            Debug.Log("[GuidebotSteering] bad RIDGE leg: " + lines[i]);
                            return null;
                        }
                        rg.Legs.Add(new RidgeLeg { From = lf, To = lt });
                    }
                    i++;
                    for (int w = 0; w < nWp; w++, i++)
                    {
                        if (i >= lines.Length)
                        {
                            Debug.Log("[GuidebotSteering] RIDGE missing waypoint lines.");
                            return null;
                        }
                        string[] wt = Tokens(lines[i].Trim());
                        float wx, wy, wz;
                        if (wt.Length < 3 || !TryFloat(wt[0], out wx) ||
                            !TryFloat(wt[1], out wy) || !TryFloat(wt[2], out wz))
                        {
                            Debug.Log("[GuidebotSteering] bad RIDGE waypoint: " + lines[i]);
                            return null;
                        }
                        rg.Waypoints.Add(new Vector3(wx, wy, wz));
                    }
                    table.Ridges.Add(rg);
                }
                else if (t[0] == "BLOCKED")
                {
                    // BLOCKED <a> <b> <v1> <v2> ... <vn>
                    // Glass leg a<->b (a<b) with a baked detour: the
                    // full detour path is [a, v1, ..., vn, b].
                    // Same strictness as the rest of the parser: bad
                    // ints, or fewer than 2 endpoints, fail the WHOLE
                    // table (return null). An old table has no BLOCKED
                    // lines and parses exactly as before.
                    if (t.Length < 3)
                    {
                        Debug.Log("[GuidebotSteering] bad BLOCKED line: " + lines[i]);
                        return null;
                    }
                    var bl = new BlockedLeg();
                    if (!TryInt(t[1], out bl.A) || !TryInt(t[2], out bl.B))
                    {
                        Debug.Log("[GuidebotSteering] bad BLOCKED numbers: " + lines[i]);
                        return null;
                    }
                    for (int k = 3; k < t.Length; k++)
                    {
                        int v;
                        if (!TryInt(t[k], out v))
                        {
                            Debug.Log("[GuidebotSteering] bad BLOCKED detour: " + lines[i]);
                            return null;
                        }
                        bl.Via.Add(v);
                    }
                    table.BlockedLegs.Add(bl);
                    i++;
                }
                else
                {
                    Debug.Log("[GuidebotSteering] unknown crossings line: " + lines[i]);
                    return null;
                }
            }
            return table;
        }
    }

    // Route-resync fix, part 1 (Nov 22): stop the index reset at its
    // source. GuideBotLeadPlayer re-creates the path every 3 s via
    // Robot.CreatePathToSegment -> InitPath -> Global_path_index = 0
    // (decompile L92942 / L101898 / L101919 / L101676). This prefix
    // skips that re-creation when the GuideBot already has a valid path
    // to the SAME goal and is ON it -- the path is still good, so
    // rebuilding it only throws the accumulated index away. The caller
    // sees success (__result = true): GuideBotLeadPlayer keeps its goal
    // (and does not reset the destination to Global_path[0].Center in
    // a way that survives -- the DoPathfindMovement prefix overwrites
    // the destination the same frame), and FindSegmentContainingKey
    // still returns 1 for a key the bot is already routed to. When the
    // goal differs, the bot is off the path, or there is no path, the
    // original runs and the path is (re)built -- the reset is legitimate
    // then, and the resync re-syncs onto the fresh path. Fail-open: any
    // exception runs the original (stock behaviour). Only the GuideBot
    // is affected; every other robot returns true immediately.
    [HarmonyPatch(typeof(Robot), "CreatePathToSegment")]
    public class Robot_CreatePathToSegment_GuidebotSteering
    {
        // Set by the prefix on every call: true ONLY when the prefix
        // skipped the re-create (same goal, bot on path), false when
        // the original ran (or will run). Read by the Fix B postfix
        // (Robot_CreatePathToSegment_GuidebotSteering_Postfix, below):
        // the postfix must reset m_target_is_portal ONLY when a new
        // path was actually built. Single-threaded game loop, so no
        // race: prefix -> original-or-skip -> postfix, in that order,
        // within one call.
        internal static bool s_createPathSkipped = false;

        // Dec 25 Leap 0 (L3 save-load flood, log
        // output_log_20261225_184741_17bd846e.txt): stock
        // GuideBotLeadPlayer trusts a true CreatePathToSegment /
        // CreatePathToPlayer result and immediately indexes
        // Segments[Global_path[0]] and
        // Global_path[Global_path_length - 1] with no bounds check
        // (decompile GuideBotLeadPlayer, all four lead branches).
        // The BnodeNav skip below returned true without building a
        // stock path while Global_path_length was 0 (the stock BFS
        // 347 -> 323 had just found no path, and stock failure sets
        // length 0; a fresh/save-loaded bot starts at -1), so the
        // caller read Global_path[-1], threw before
        // sub_move_timer = 3f, and re-threw every FixedUpdate
        // (1,583 exceptions) until Escort deactivated the router.
        // Contract for every skip that reports success: the stock
        // path invariant must hold first -- 1 <= length <= array
        // length, both end segments valid in the loaded level.
        // When it does not, seed a one-segment path at the bot's
        // own segment (the unified navigator / steering override
        // owns the real destination every frame; the seed only
        // satisfies the stock caller's indexing and its
        // destination-to-origin-centre write). If no valid seed
        // segment exists, report failure instead of success so
        // the stock caller never indexes. Pure helpers first so
        // the regression harness can execute the exact decision
        // offline (tools/verify_dec25_leap0_guidebot_harness.cs).
        internal static bool StockPathInvariantHolds(int[] path,
            int len, int numSegments)
        {
            return path != null && numSegments > 0 &&
                len >= 1 && len <= path.Length &&
                path[0] >= 0 && path[0] < numSegments &&
                path[len - 1] >= 0 && path[len - 1] < numSegments;
        }

        internal static int StockPathSeedSegment(int botSeg,
            int endSeg, int numSegments)
        {
            if (numSegments <= 0)
                return -1;
            if (botSeg >= 0 && botSeg < numSegments)
                return botSeg;
            if (endSeg >= 0 && endSeg < numSegments)
                return endSeg;
            return -1;
        }

        private static int s_pathSeedLogCount;

        internal static bool EnsureStockPathInvariant(Robot bot,
            int end_seg, string why)
        {
            try
            {
                if (bot == null)
                    return false;
                int numSegments = -1;
                try
                {
                    LevelData ld = GameManager.m_level_data;
                    if (ld != null && ld.Segments != null)
                        numSegments = ld.Segments.Length;
                }
                catch (System.Exception) { }
                int[] path = bot.Global_path;
                int len = bot.Global_path_length;
                if (StockPathInvariantHolds(path, len, numSegments))
                    return true;
                int botSeg = -1;
                try { botSeg = bot.SegmentIndex; }
                catch (System.Exception) { }
                int seed = StockPathSeedSegment(botSeg,
                    end_seg, numSegments);
                if (seed < 0)
                    return false;
                if (path == null || path.Length < 1)
                {
                    path = new int[1000];
                    bot.Global_path = path;
                }
                if (++s_pathSeedLogCount % 300 == 1)
                    Debug.Log("[GuidebotSteering] stock path " +
                        "invariant seeded (" + why + "): was " +
                        "length " + len + ", seeded 1-seg path " +
                        "at seg " + seed + " (seed #" +
                        s_pathSeedLogCount + ", rate-limited)");
                path[0] = seed;
                bot.Global_path_length = 1;
                bot.Global_path_index = 0;
                return true;
            }
            catch (System.Exception ex)
            {
                Debug.Log("[GuidebotSteering] " +
                    "EnsureStockPathInvariant failed: " + ex.Message);
                return false;
            }
        }

        static bool Prefix(Robot __instance, int end_seg,
            out float actual_distance, ref bool __result)
        {
            // An out parameter must be assigned on every path: the
            // original overwrites it when it runs; 0 is the value the
            // caller sees when the original is skipped (callers ignore
            // it -- GuideBotLeadPlayer uses `out var _`).
            actual_distance = 0f;
            s_createPathSkipped = false;
            try { return PrefixInner(__instance, end_seg, ref __result); }
            catch (System.Exception ex)
            {
                Debug.Log("[GuidebotSteering] CreatePathToSegment prefix failed: " + ex.ToString());
                return true;
            }
        }

        static bool PrefixInner(Robot __instance, int end_seg, ref bool __result)
        {
            if (__instance == null || !__instance.m_is_guide_bot)
                return true;
            // Dec 22 BNode nav: stock cube BFS is not run while
            // the unified navigator owns travel. A failed
            // cross-terrain BFS zeroed Global_path_length and
            // early-returned every rescue for 8 minutes.
            if (GuidebotBnodeNav.OwnsTravel())
            {
                // Leap 0: success only with the stock path
                // invariant ensured (see EnsureStockPathInvariant).
                __result = EnsureStockPathInvariant(
                    __instance, end_seg, "bnode-nav skip");
                s_createPathSkipped = true;
                if (LevelSessionCore.ShouldLog(
                        "guidebot-bnode-nav-skip-bfs", Time.time, 30f))
                    Debug.Log("[GuidebotBnodeNav] stock " +
                        "CreatePathToSegment skipped (unified " +
                        "navigator owns travel)");
                return false;
            }
            // Dec 22 L2 hang guard: never feed a terrain-cube goal
            // segment into stock CreatePathToSegment/BFS while the
            // router's outdoor leg owns travel. The Autopilot
            // (DoPathfindMovement, same GuideBotLeadPlayer call)
            // owns the outdoor leg; stock BFS to a terrain goal
            // is the hang path. Fail-open: bot parks / Autopilot
            // engages, GuideBotLeadPlayer sees no indoor path.
            if (GuidebotGoalRouter.IsActive &&
                (GuidebotGoalRouter.ActiveRouteMode ==
                     GuidebotGoalRouter.RouteMode.OutdoorPoint ||
                 GuidebotGoalRouter.ActiveRouteMode ==
                     GuidebotGoalRouter.RouteMode.OutdoorEntry) &&
                Robot_DoPathfindMovement_GuidebotSteering
                    .IsTerrainCube(end_seg))
            {
                __result = false;
                s_createPathSkipped = true;
                if (LevelSessionCore.ShouldLog(
                        "guidebot-terrain-goal-skip", Time.time, 5f))
                    Debug.Log("[GuidebotSteering] HANG GUARD: " +
                        "outdoor leg owns terrain goal seg " + end_seg +
                        " -- stock CreatePathToSegment/BFS skipped");
                return false;
            }
            // Dec 22: never build a path starting in an overlap
            // terrain cube when the bot is physically indoors.
            Robot_DoPathfindMovement_GuidebotSteering.ReanchorBotSegment(
                __instance);
            if (GuidebotGoalRouter.ConsumeForceReplan())
                return true; // Dynamic state or objective changed: force fresh BFS.
            if (__instance.Global_path == null || __instance.Global_path_length <= 0)
                return true; // No path yet: build it.
            int len = __instance.Global_path_length;
            if (len > __instance.Global_path.Length)
                return true; // Stale length past the array: rebuild.
            int goal = __instance.Global_path[len - 1];
            if (end_seg != goal)
            {
                Debug.Log("[GuidebotSteering] re-creating path to " + end_seg +
                    " (goal changed from " + goal + ") -- InitPath will reset index to 0");
                return true;
            }
            int cur = __instance.SegmentIndex;
            if (cur < 0)
                return true; // Bot outside the world: let the original handle it.
            int pos = -1;
            for (int i = 0; i < len; i++)
            {
                if (__instance.Global_path[i] == cur) { pos = i; break; }
            }
            if (pos < 0)
            {
                Debug.Log("[GuidebotSteering] re-creating path to " + end_seg +
                    " (bot seg " + cur + " off path) -- InitPath will reset index to 0");
                return true;
            }
            // Valid path to the same goal, bot on it: keep it. The index
            // is preserved (the resync already points it at/after the
            // bot's position); the caller sees success -- Leap 0:
            // only with the stock path invariant ensured.
            __result = EnsureStockPathInvariant(
                __instance, end_seg, "kept-path skip");
            s_createPathSkipped = true;
            Debug.Log("[GuidebotSteering] kept path to " + end_seg +
                " (bot seg " + cur + " at path pos " + pos +
                ", index " + __instance.Global_path_index +
                " preserved) -- skipped CreatePathToSegment re-create (InitPath would reset index to 0)");
            return false;
        }
    }

    // Spawn-exit fix, part B (Nov 22): reset the stale
    // m_target_is_portal flag when a NEW path is built. InitPath
    // (decompile L101676) sets the destination to the bot's own
    // segment centre but never resets the flag (it is only set false
    // at L101706/L101723 and true at L101731, all inside
    // DoPathFollowPreDefined). If the flag was true from the previous
    // path -- the bot was aiming at a portal centre when the goal
    // flipped -- it stays true after the re-create: the bot aims at
    // its own segment centre *as a portal* and must get within 1 m of
    // it before the flag clears and the advance can fire. That is the
    // 216 stall (index never leaves 0 for 87 events in the e3e42ff9
    // flight). After InitPath the destination IS a segment centre, so
    // the flag is incoherent -- resetting it corrects an
    // inconsistency, it does not change intended behaviour.
    //
    // WHY THE GUARD (s_createPathSkipped): Harmony postfixes run EVEN
    // WHEN the original was skipped -- a prefix returning false skips
    // the original body only; postfixes (and finalizers) are not
    // affected (Harmony docs: "Postfixes and Finalizers are not
    // affected"). GuideBotLeadPlayer calls CreatePathToSegment every
    // FixedUpdate and our prefix skips the re-create most of the time,
    // so a bare postfix would clear the flag every frame -- including
    // while the bot is legitimately aiming at a portal centre
    // mid-path. That would defeat the stock 1 m portal-proximity
    // gate: DoPathFollowPreDefined would treat the portal destination
    // as a segment centre and advance the index (and the doorway leg)
    // before the bot has crossed the portal. So the postfix resets
    // ONLY when the prefix did NOT skip the re-create, via the flag
    // the prefix sets. When the prefix skips, accumulated state is
    // preserved. Fail-open: any exception (including the private
    // field ever moving) leaves the flag alone and logs.
    // GuideBot only.
    [HarmonyPatch(typeof(Robot), "CreatePathToSegment")]
    public class Robot_CreatePathToSegment_GuidebotSteering_Postfix
    {
        // Cached reflection handle for the private flag (decompile
        // L90080: private bool m_target_is_portal). No public accessor
        // exists, so reflection with a cached FieldInfo; resolved once.
        private static System.Reflection.FieldInfo s_portalFlag;
        private static bool s_portalFlagLookedUp;

        static void Postfix(Robot __instance)
        {
            try
            {
                if (__instance == null || !__instance.m_is_guide_bot)
                    return;
                if (Robot_CreatePathToSegment_GuidebotSteering.s_createPathSkipped)
                    return; // re-create skipped: preserve accumulated state
                // Glass-route fix (Fix list #5, Nov 22): splice baked
                // BLOCKED-leg detours into the fresh path now, before
                // the portal-flag reset below / any index logic reads
                // it. Runs ONLY on a new path (kept-path skips return
                // above, so a spliced path stays spliced).
                Robot_DoPathfindMovement_GuidebotSteering.SpliceBlockedLegs(__instance);
                if (!s_portalFlagLookedUp)
                {
                    s_portalFlagLookedUp = true;
                    s_portalFlag = typeof(Robot).GetField("m_target_is_portal",
                        System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Instance);
                    if (s_portalFlag == null)
                    {
                        Debug.Log("[GuidebotSteering] CreatePathToSegment postfix: " +
                            "m_target_is_portal field not found -- reset disabled");
                    }
                }
                if (s_portalFlag == null)
                    return;
                s_portalFlag.SetValue(__instance, false);
                Debug.Log("[GuidebotSteering] CreatePathToSegment postfix: " +
                    "m_target_is_portal reset (new path built, InitPath " +
                    "destination is the bot's own segment centre)");
            }
            catch (System.Exception ex)
            {
                Debug.Log("[GuidebotSteering] CreatePathToSegment postfix failed: " + ex.ToString());
            }
        }
    }

    // Forcefield-aware GuideBot BFS (Dec 7, fresh-eyes Rank 1):
    // stock Forcefield.UpdateSegmentsForForcefields() marks active
    // forcefield segments PathfindingType.GUIDEBOT_ONLY, and the BFS
    // only blocks those when !is_guide_bot -- so the GuideBot's BFS
    // treats sealed forcefields as open. On D3 Level 1 that makes the
    // 60-hop shortcut through the sealed exit tube (1708 -> 775 ->
    // 779) beat the 128-hop open Room 46 route, so the bot slams into
    // the 1252 wedge and the exit_to_room13 chain loops it back to
    // Building A's own exit (flight 9: 5 identical cycles). This
    // prefix+postfix pair on Pathfinding.FindShortestPath runs a
    // 2-pass BFS for the GuideBot only:
    //   Pass 1: active forcefield segments are treated as NONE
    //     (blocked), so the BFS finds a forcefield-free path when one
    //     exists (after Forcefield #1 drops: the open 128-hop route
    //     via Room 46, never visiting 1252 / 1613 / 1708 / 775).
    //   Pass 2 (fallback): only if Pass 1 finds no path, the
    //     forcefield segments are restored and the stock BFS runs --
    //     so the bot still leads the player to a forcefield when no
    //     open path exists (at level start, Forcefield #1 seals
    //     Building A, so Pass 1 fails and Pass 2 routes to it).
    // General: no segment numbers, coordinates, chain names, or
    // forcefield IDs anywhere -- the active forcefields are
    // enumerated live from the scene (FindObjectsOfType<Forcefield>,
    // gameObject.activeSelf; Deactivate() calls c_go.SetActive(false),
    // so an inactive gameObject means the forcefield is off).
    // Fail-open: any exception leaves the stock call untouched, and
    // the segment flags are always restored (the postfix restores
    // before any Pass-2 re-run, in try/finally). Only is_guide_bot
    // calls are touched; every other caller (robots, exit pathing)
    // passes is_guide_bot: false and is untouched.
    [HarmonyPatch(typeof(Pathfinding), "FindShortestPath")]
    public class Pathfinding_FindShortestPath_ForcefieldAware
    {
        // Segments flipped by the outermost prefix, with their
        // original Pathfinding values (restored by the postfix).
        // Non-null only while a 2-pass is in flight.
        internal static List<int> s_ffFlippedSegs;
        internal static List<PathfindingType> s_ffFlippedOrig;
        // Depth of nested FindShortestPath calls: the outermost call
        // owns the flip; nested calls (there are none in the stock
        // BFS, but the guard is cheap) neither flip nor restore.
        internal static int s_ffBfsDepth;
        // True while the postfix's Pass-2 re-run (or a helper's direct
        // stock call) is executing: the prefix must not flip again
        // inside it, or Pass 2 would not be stock.
        internal static bool s_ffPass2Guard;

        // Active forcefield segments, enumerated live (no hardcoding).
        // A forcefield counts as active iff its gameObject is active.
        internal static List<int> ActiveForcefieldSegments()
        {
            var segs = new List<int>();
            try
            {
                Forcefield[] ffs = UnityEngine.Object.FindObjectsOfType<Forcefield>();
                if (ffs == null)
                    return segs;
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return segs;
                foreach (Forcefield ff in ffs)
                {
                    if (ff == null)
                        continue;
                    try
                    {
                        if (ff.gameObject == null || !ff.gameObject.activeSelf)
                            continue;
                        // Pass-owned forcefields (Dec 21 2026): if player already
                        // holds the pass that opens this checkpoint, leave it open
                        // in Pass 1 so the GuideBot leads the player through it.
                        if (ForcefieldGates.IsPassOwnedForcefieldAt(ff.transform.position))
                            continue;
                        int seg = ff.SegmentIndex;
                        if (seg < 0 || seg >= ld.Segments.Length)
                            continue;
                        if (!segs.Contains(seg))
                            segs.Add(seg);
                    }
                    catch (Exception ex)
                    {
                        Debug.Log("[GuidebotSteering] ActiveForcefieldSegments item failed: " + ex.Message);
                    }
                }
                // Locked circular doors without DF_GB_IGNORE_LOCKED (Dec 21 2026):
                // block in Pass 1 (same 2-pass semantics as forcefields).
                List<int> lockedIrises = CircularDoorPatch.ActiveLockedGuidebotSegments();
                for (int i = 0; i < lockedIrises.Count; i++)
                {
                    if (!segs.Contains(lockedIrises[i]))
                        segs.Add(lockedIrises[i]);
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] ActiveForcefieldSegments failed: " + ex.ToString());
            }
            return segs;
        }

        // Block the given segments (except the two named ones, which
        // the stock BFS already exempts as start/end) by setting them
        // to NONE, recording their original values for restore.
        // Returns the flipped segments + originals via the out lists.
        internal static void BlockForcefieldSegments(List<int> segs, int exceptA, int exceptB,
            out List<int> flipped, out List<PathfindingType> orig)
        {
            flipped = new List<int>();
            orig = new List<PathfindingType>();
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null || segs == null)
                    return;
                foreach (int seg in segs)
                {
                    if (seg == exceptA || seg == exceptB)
                        continue;
                    if (seg < 0 || seg >= ld.Segments.Length)
                        continue;
                    PathfindingType cur = ld.Segments[seg].Pathfinding;
                    if (cur == PathfindingType.NONE)
                        continue; // already blocked; nothing to record
                    flipped.Add(seg);
                    orig.Add(cur);
                    ld.Segments[seg].Pathfinding = PathfindingType.NONE;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] BlockForcefieldSegments failed: " + ex.ToString());
            }
        }

        // Restore segment flags recorded by BlockForcefieldSegments.
        internal static void RestoreForcefieldSegments(List<int> flipped, List<PathfindingType> orig)
        {
            try
            {
                if (flipped == null || orig == null)
                    return;
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return;
                for (int i = 0; i < flipped.Count && i < orig.Count; i++)
                {
                    int seg = flipped[i];
                    if (seg >= 0 && seg < ld.Segments.Length)
                        ld.Segments[seg].Pathfinding = orig[i];
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] RestoreForcefieldSegments failed: " + ex.ToString());
            }
        }

        // Indoor reachability (Rank 2, goal-component chain
        // selection, revised Dec 7): can the bot get from fromSeg to
        // toSeg WITHOUT leaving indoor volume and WITHOUT crossing
        // an active forcefield? This is the test the filter needs --
        // NOT the plain forcefield-free BFS. The plain FF-free BFS
        // is too permissive: the .overload graph has a direct
        // 1706<->1707 portal that bypasses the Forcefield #1
        // collider, so Room 13 "reaches" the key in 129 hops via the
        // outdoor route -- but stock steering cannot fly that
        // outdoor leg (it stalls at the 1249 wedge; Part 0). A chain
        // whose far end only reaches the goal by going back outside
        // has NOT delivered the bot to the goal's building. So the
        // filter requires indoor reachability: block the active
        // forcefield segments AND every terrain cube
        // (IsTerrainCube), then run the stock pathfinder once and
        // restore. The guard keeps the 2-pass prefix from flipping
        // again inside the direct call. Fail-open: any exception (or
        // an unknown/degenerate endpoint) returns true -- a lookup
        // problem must never veto a chain.
        internal static bool IsIndoorReachable(int fromSeg, int toSeg)
        {
            if (fromSeg < 0 || toSeg < 0 || fromSeg == toSeg)
                return true;
            List<int> flipped = null;
            List<PathfindingType> orig = null;
            try
            {
                LevelData ld = GameManager.m_level_data;
                List<int> blocked = new List<int>(ActiveForcefieldSegments());
                if (ld != null && ld.Segments != null)
                {
                    for (int i = 0; i < ld.Segments.Length; i++)
                    {
                        if (Robot_DoPathfindMovement_GuidebotSteering.IsTerrainCube(i))
                            blocked.Add(i);
                    }
                }
                // BlockForcefieldSegments is generic over the segment
                // list (it flips any listed segment to NONE and
                // records the originals); the name is historical.
                BlockForcefieldSegments(blocked, fromSeg, toSeg,
                    out flipped, out orig);
                s_ffPass2Guard = true;
                try
                {
                    int len;
                    float dist;
                    return Pathfinding.FindShortestPath(fromSeg, toSeg, -1, 9999f, null,
                        out len, out dist, true);
                }
                finally { s_ffPass2Guard = false; }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] IsIndoorReachable failed: " + ex.ToString());
                return true;
            }
            finally
            {
                RestoreForcefieldSegments(flipped, orig);
            }
        }

        // All terrain-cube segments (Dec 22): GuideBot segment BFS
        // must never route THROUGH terrain cubes. Outdoor travel is
        // the Autopilot/nav graph; a terrain-cube BFS path (L3
        // 4804->4805->4806 up through the ceiling to seg 3552)
        // wedges the bot and reads as "commands don't act".
        internal static List<int> TerrainCubeSegments()
        {
            var segs = new List<int>();
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null || ld.Segments == null)
                    return segs;
                for (int i = 0; i < ld.Segments.Length; i++)
                    if (Robot_DoPathfindMovement_GuidebotSteering.IsTerrainCube(i))
                        segs.Add(i);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] TerrainCubeSegments failed: " +
                    ex.Message);
            }
            return segs;
        }

        // Dec 22 L3 routing fix: anchored BFS endpoints, set by
        // the prefix below and read by the postfix Pass-2 re-run.
        static int s_bfsAnchoredStart = -1;
        static int s_bfsAnchoredEnd = -1;

        static void Prefix(ref int start_seg, ref int end_seg,
            bool is_guide_bot)
        {
            // Only the GuideBot's BFS, and only the outermost call.
            if (!is_guide_bot || s_ffPass2Guard || s_ffBfsDepth > 0)
                return;
            s_bfsAnchoredStart = -1;
            s_bfsAnchoredEnd = -1;
            try
            {
                // Anchor terrain-cube endpoints to the indoor
                // segment containing the bot/player position.
                // Stock CreatePathToSegment starts the BFS at the
                // position segment, which in an overlap area is a
                // terrain cube (L3: 5234 over indoor 2219, 4796
                // over 2520); ReanchorBotSegment only fixes
                // m_current_segment, which stock recomputes from
                // position every frame. A terrain-cube start can
                // never exit: its portal neighbours are terrain
                // cubes, all blocked below, so BFS 5234->2223 and
                // 4796->3552 found no path in both passes while
                // the anchored indoor BFS (2219->2223, 6 segs)
                // exists. The autopilot gate had already deferred
                // to indoor routing because the anchor reaches
                // the goal -- so nobody owned the bot. Anchoring
                // the endpoint here makes the BFS start where the
                // bot physically is. True-outdoor endpoints (no
                // indoor segment contains the position) are left
                // alone: BFS honestly fails and the Autopilot
                // owns outdoor travel.
                if (Robot_DoPathfindMovement_GuidebotSteering
                        .IsTerrainCube(start_seg))
                {
                    Robot bot = Robot.m_guidebot;
                    if (bot != null && bot.transform != null)
                    {
                        int anchor = Robot_DoPathfindMovement_GuidebotSteering
                            .ResolveAnchorSegment(
                                bot.transform.position, start_seg);
                        if (anchor >= 0 && anchor != start_seg &&
                            !Robot_DoPathfindMovement_GuidebotSteering
                                .IsTerrainCube(anchor))
                        {
                            if (LevelSessionCore.ShouldLog(
                                    "guidebot-bfs-anchor", Time.time, 5f))
                                Debug.Log("[GuidebotSteering] BFS start anchored " +
                                    start_seg + " (terrain cube) -> " +
                                    anchor + " (indoor segment containing bot)");
                            start_seg = anchor;
                            s_bfsAnchoredStart = anchor;
                        }
                    }
                }
                if (Robot_DoPathfindMovement_GuidebotSteering
                        .IsTerrainCube(end_seg))
                {
                    try
                    {
                        if (GameManager.m_player_ship != null)
                        {
                            Vector3 playerPos = GameManager.m_player_ship
                                .transform.position;
                            int anchor = Robot_DoPathfindMovement_GuidebotSteering
                                .ResolveAnchorSegment(playerPos, end_seg);
                            if (anchor >= 0 && anchor != end_seg &&
                                !Robot_DoPathfindMovement_GuidebotSteering
                                    .IsTerrainCube(anchor))
                            {
                                end_seg = anchor;
                                s_bfsAnchoredEnd = anchor;
                            }
                        }
                    }
                    catch (Exception) { }
                }
                // Pass 1: block active forcefields AND terrain cubes
                // (endpoints exempted by BlockForcefieldSegments, so
                // a bot/target in a terrain cube can still step to an
                // adjacent indoor segment, never travel cube-to-cube).
                List<int> blocked = new List<int>(ActiveForcefieldSegments());
                blocked.AddRange(TerrainCubeSegments());
                List<int> flipped;
                List<PathfindingType> orig;
                BlockForcefieldSegments(blocked, start_seg, end_seg,
                    out flipped, out orig);
                if (flipped.Count == 0)
                    return; // nothing to block: Pass 1 IS stock
                s_ffFlippedSegs = flipped;
                s_ffFlippedOrig = orig;
                s_ffBfsDepth = 1;
                Debug.Log("[GuidebotSteering] guidebot BFS Pass 1: blocked " +
                    flipped.Count + " forcefield/terrain seg(s) for " +
                    start_seg + " -> " + end_seg);
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] forcefield BFS prefix failed: " + ex.ToString());
            }
        }

        static void Postfix(int start_seg, int end_seg, int avoid_seg, float max_distance, int[] path,
            ref int path_length, ref float path_distance, bool is_guide_bot, ref bool __result)
        {
            // Not ours (non-GuideBot call, nested call, or the prefix
            // did not flip): nothing to restore or re-run.
            if (s_ffBfsDepth == 0 || s_ffFlippedSegs == null)
                return;
            List<int> flipped = s_ffFlippedSegs;
            List<PathfindingType> orig = s_ffFlippedOrig;
            s_ffFlippedSegs = null;
            s_ffFlippedOrig = null;
            s_ffBfsDepth = 0;
            try
            {
                // Restore FIRST: the Pass-2 re-run (and every later
                // stock call) must see the stock flags.
                RestoreForcefieldSegments(flipped, orig);
                if (__result)
                    return; // Pass 1 found a forcefield-free path: done
                // Pass 1 found NO path. Pass 2 (Dec 22): forcefields
                // allowed again (lead to the forcefield mouth), but
                // terrain cubes STILL blocked -- the old stock Pass 2
                // is what routed L3 up through terrain cubes
                // 4805/4806. No terrain path is ever returned; the
                // caller/router then stages via nav/Autopilot or
                // honestly reports no route.
                List<int> flipped2 = null;
                List<PathfindingType> orig2 = null;
                // Pass 2 must re-run from the same anchored
                // endpoints Pass 1 used (Dec 22 routing fix).
                int pass2Start = s_bfsAnchoredStart >= 0
                    ? s_bfsAnchoredStart : start_seg;
                int pass2End = s_bfsAnchoredEnd >= 0
                    ? s_bfsAnchoredEnd : end_seg;
                BlockForcefieldSegments(TerrainCubeSegments(),
                    pass2Start, pass2End, out flipped2, out orig2);
                s_ffPass2Guard = true;
                try
                {
                    int len2;
                    float dist2;
                    bool ok2 = Pathfinding.FindShortestPath(pass2Start, pass2End, avoid_seg,
                        max_distance, path, out len2, out dist2, is_guide_bot);
                    __result = ok2;
                    path_length = len2;
                    path_distance = dist2;
                    Debug.Log("[GuidebotSteering] guidebot BFS Pass 1 found no path for " +
                        pass2Start + " -> " + pass2End +
                        " -- Pass 2 (forcefields allowed, terrain blocked) " +
                        (ok2 ? ("found a path (" + len2 + " segs)") : "also found no path"));
                }
                finally
                {
                    s_ffPass2Guard = false;
                    RestoreForcefieldSegments(flipped2, orig2);
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotSteering] forcefield BFS postfix failed: " + ex.ToString());
                // __result stays as Pass 1 left it; flags restored.
            }
        }
    }

    // Route-resync fix, part 2 (Nov 22): persistent resync. Re-run
    // ResyncPathIndex AFTER the stock follower (DoPathFollowPreDefined)
    // runs, so a Global_path_index reset anywhere in the stock code --
    // CreatePathToSegment/InitPath, CreatePathToBelievedPlayerPosition,
    // GuidebotChooseWanderSegment -- cannot stick past the frame it
    // happened in. ResyncPathIndex pulls the index back to the bot's
    // position on-route (Nov 22 pull-back fix), so a stock advance
    // past the bot cannot stick past the frame it happened in either;
    // the off-route branch stays forward-only. It also logs the
    // destination (LogDestination, Nov 22, e5a796ff flight), so the
    // next flight's log shows what the bot was flying toward.
    // Fail-open: any exception is logged and the stock destination
    // stands. GuideBot only.
    [HarmonyPatch(typeof(Robot), "DoPathFollow")]
    public class Robot_DoPathFollow_GuidebotSteering
    {
        static void Postfix(Robot __instance)
        {
            try
            {
                if (__instance == null || !__instance.m_is_guide_bot)
                    return;
                // D3 Wait / Arrive hold (Dec 21 2026): keep hover aim frame-final.
                if (GuidebotGoalRouter.IsHoldingForPlayer || GuidebotGoalRouter.IsArrived)
                {
                    Robot_DoPathfindMovement_GuidebotSteering.SetDestination(__instance,
                        GuidebotGoalRouter.HoldAimTarget,
                        GuidebotGoalRouter.IsArrived ? "goal-arrived-hold" : "wait-for-player-hold");
                    return;
                }
                // BNode nav frame-final re-assert (Dec 22): one
                // writer, after stock DoPathFollowPreDefined.
                if (GuidebotBnodeNav.Reassert(__instance))
                {
                    Robot_DoPathfindMovement_GuidebotSteering.LogDestination(__instance);
                    return;
                }
                Robot_DoPathfindMovement_GuidebotSteering.ResyncPathIndex(__instance);
                // Outdoor Autopilot (Dec 9): while the Autopilot is
                // active, the frame-final destination is its aim --
                // the stock follower (HoldPortalLine, terrain lift,
                // stall recovery) must not overwrite it after the
                // prefix. Same last-writer pattern as the chain
                // re-assert below; the Autopilot takes precedence
                // (the chain is a stub now and never re-asserts).
                if (Robot_DoPathfindMovement_GuidebotSteering.ReassertAutopilotDestination(__instance))
                {
                    Robot_DoPathfindMovement_GuidebotSteering.LogDestination(__instance);
                    return;
                }
                // Room-13 chain fix, round 2 (Dec 5): sticky B-node
                // destination override. While a chain is active the
                // stock follower has already re-asserted its own
                // destination this frame (DoPathFollowPreDefined,
                // RepairStaleDestination inside the resync above,
                // HoldPortalLine, the terrain lift) -- in the Dec 5
                // re-flight the frame-final destination was the
                // stock far-centre clamp (390.6, 54.8, 460.6), not
                // the chain's waypoint. Re-assert the chain's aim
                // AFTER all of them -- this is the last destination
                // writer in the frame -- and skip the stock
                // destination rewrites on the same frames (they read
                // stale inside-segment state that is meaningless
                // while the bot is outside). The log line below then
                // records the chain's aim, not the stock flip.
                if (Robot_DoPathfindMovement_GuidebotSteering.ReassertBNodeDestination(__instance))
                {
                    Robot_DoPathfindMovement_GuidebotSteering.LogDestination(__instance);
                    return;
                }
                // Sidecar leg re-assert (universal L1 tower_maze + L2-L15
                // non-monotonic legs): re-assert the leg aim frame-final.
                if (Robot_DoPathfindMovement_GuidebotSteering.ReassertSidecarLegDestination(__instance))
                {
                    Robot_DoPathfindMovement_GuidebotSteering.NoProgressRecovery(__instance);
                    Robot_DoPathfindMovement_GuidebotSteering.LogDestination(__instance);
                    return;
                }
                // Ridge ownership (Dec 13): while the prefix staged
                // a ridge climb aim, it is frame-final -- skip the
                // HoldPortalLine low portal aims and the terrain
                // lift on ridge frames (the climb waypoint is
                // already above the terrain). No-progress recovery
                // still runs, with a stable destination anchor.
                if (Robot_DoPathfindMovement_GuidebotSteering.ReassertRidgeDestination(__instance))
                {
                    Robot_DoPathfindMovement_GuidebotSteering.NoProgressRecovery(__instance);
                    Robot_DoPathfindMovement_GuidebotSteering.LogDestination(__instance);
                    return;
                }
                // Portal-crossing fix (Nov 22): break the portal-centre
                // <-> next-centre limit cycle and hold doorway crossings,
                // before the log line -- so the line records the
                // overridden destination, not the stock flip.
                Robot_DoPathfindMovement_GuidebotSteering.HoldPortalLine(__instance);
                // Fix C (Nov 23): lift outdoor aims above the terrain
                // (buried portal centres), before the log line -- so
                // the line records the lifted destination.
                Robot_DoPathfindMovement_GuidebotSteering.LiftDestinationForTerrain(__instance);
                // No-progress recovery (Dec 6, seg-8 stall, defense
                // in depth): re-aim at the traversing leg's
                // push-through point when the bot has not moved >
                // 0.5 m in ~5 s with a destination > 1 m away, before
                // the log line -- so the line records the re-aim.
                Robot_DoPathfindMovement_GuidebotSteering.NoProgressRecovery(__instance);
                // Destination logging (Nov 22, e5a796ff flight): after
                // the resync, so the line records the destination the
                // stock follower set for the next frame with the
                // resynced index.
                Robot_DoPathfindMovement_GuidebotSteering.LogDestination(__instance);
            }
            catch (System.Exception ex)
            {
                Debug.Log("[GuidebotSteering] DoPathFollow postfix failed: " + ex.ToString());
            }
        }
    }

    // TO_GOAL HOLD -- TEST-FLIGHT SETTING, NOT A HARD RULE (Jason,
    // Nov 22, for the next test flight ONLY -- he explicitly said this
    // is NOT a hard rule, he is just talking it through, and the
    // follow behavior is to be revisited later).
    //
    // What it does: while the flag below is true, the GuideBot holds
    // TO_GOAL en route -- it goes for the key regardless of where the
    // player is -- so Fixes A-C can be judged on a clean run. The
    // stock flip (decompile GuideBotLeadPlayer L92889, TO_GOAL case)
    // fires when the player is > 30 m away (m_target_dist > 30f) or
    // invisible for > 0.7 s; this patch neutralises that flip
    // condition for ONE call at a time and restores the inputs
    // afterwards. The prefix presents the in-range + visible inputs
    // the stock code already uses to STAY on TO_GOAL
    // (m_target_dist = 0, target_visible = 2 -- both public fields,
    // saved first); the postfix restores the real values before
    // anything else reads them. The original GuideBotLeadPlayer body
    // always runs (the prefix returns true on every path) and the
    // TO_PLAYER path is NOT deleted: flip the flag to false (and
    // rebuild) and the stock TO_GOAL <-> TO_PLAYER flipping runs
    // unchanged, including following the player. Single-threaded game
    // loop: prefix -> original -> postfix, in that order, within one
    // call, so the static save slots cannot interleave. Fail-open:
    // any exception runs the original unmodified (and the postfix
    // restores the saved values, so a fake can never leak past the
    // call; m_target_dist / target_visible are recomputed every
    // FixedUpdate anyway).
    //
    // Fix D (Nov 23) -- kept-path destination stomp. The TO_GOAL case
    // (decompile L92935-ish) sets m_next_destination_position =
    // Segments[Global_path[0]].Center after ANY successful
    // CreatePathToSegment -- including our kept-path skip, where the
    // prefix returns __result = true without rebuilding the path, so
    // InitPath never re-runs and the destination is never re-derived:
    // the accumulated destination (portal aim, doorway hold, terrain
    // lift) is stomped to the route-origin centre every 3 s
    // (sub_move_timer). The prefix therefore saves the destination on
    // entry (and resets the shared kept-path marker, so a true
    // observed in the postfix was set during THIS call), and the
    // postfix restores it when the path was kept and the dest was
    // stomped to the origin centre. Unlike the hold inputs, this runs
    // regardless of kHoldGuidebotToGoal_TestFlight: it is a permanent
    // fix, not a test setting. The movement prefix's
    // RepairStaleDestination already repairs the stomp on most frames
    // (pos > 0, now pos 0 too); this preserves the accumulated state
    // across the call for the frames where the follower does not
    // re-derive it (off-route, ridge climb). Fail-open: any exception
    // leaves the stomped destination in place (the repair still runs).
    // GuideBot only.
    [HarmonyPatch(typeof(Robot), "GuideBotLeadPlayer")]
    public class Robot_GuideBotLeadPlayer_GuidebotSteering
    {
        // TEST-FLIGHT SETTING (Nov 22): true = hold TO_GOAL en route
        // for the next test flight; false = stock follow behavior.
        // This is a reversible test configuration, NOT a permanent
        // behavior change. Revisit with Jason before any later flight.
        private const bool kHoldGuidebotToGoal_TestFlight = true;

        // Save slots for the one-call input neutralisation (see above).
        private static float s_savedTargetDist;
        private static int s_savedTargetVisible;
        private static bool s_holdActive;
        private static int s_lastHoldGoal = -1;

        // Fix D save slots: the destination on entry, and whether it
        // is valid (set by the prefix, consumed by the postfix).
        private static Vector3 s_savedDestination;
        private static bool s_savedDestValid;

        static bool Prefix(Robot __instance, int goal_seg)
        {
            if (__instance == null || !__instance.m_is_guide_bot)
                return true;
            try
            {
                // Fix D: save the destination and reset the kept-path
                // marker BEFORE the original runs (see above). This
                // runs regardless of the test-flight hold flag.
                s_savedDestination = __instance.m_next_destination_position;
                s_savedDestValid = true;
                Robot_CreatePathToSegment_GuidebotSteering.s_createPathSkipped = false;
                // Scope TO_GOAL hold cleanly (Dec 21 2026):
                //  - L1 canonical stock GO_TO_KEY preserves kHoldGuidebotToGoal_TestFlight
                //    identically when GuidebotGoalRouter is not active.
                //  - When GuidebotGoalRouter is active, hold TO_GOAL while Leading
                //    (GuidebotGoalRouter drives its own D3 wait/return state machine)
                //    and release hold when GuidebotGoalRouter enters Returning!
                bool shouldHold = GuidebotGoalRouter.IsActive
                    ? !GuidebotGoalRouter.IsReturningToPlayer
                    : (kHoldGuidebotToGoal_TestFlight &&
                       Robot.AI_guidebot_submode == AIGuidebotSubmodeType.GO_TO_KEY);
                if (!shouldHold)
                    return true;
                s_savedTargetDist = __instance.m_target_dist;
                s_savedTargetVisible = __instance.target_visible;
                s_holdActive = true;
                __instance.m_target_dist = 0f;
                __instance.target_visible = 2;
                if (s_lastHoldGoal != goal_seg)
                {
                    s_lastHoldGoal = goal_seg;
                    Debug.Log("[GuidebotSteering] TO_GOAL hold (test flight): " +
                        "holding goal " + goal_seg +
                        ", TO_PLAYER flip suppressed -- reversible test " +
                        "setting, not a hard rule");
                }
                return true;
            }
            catch (System.Exception ex)
            {
                s_holdActive = false;
                s_savedDestValid = false;
                Debug.Log("[GuidebotSteering] GuideBotLeadPlayer hold prefix failed: " + ex.ToString());
                return true;
            }
        }

        static void Postfix(Robot __instance)
        {
            // Restore the hold inputs first (existing behaviour).
            if (s_holdActive)
            {
                s_holdActive = false;
                try
                {
                    if (__instance != null)
                    {
                        __instance.m_target_dist = s_savedTargetDist;
                        __instance.target_visible = s_savedTargetVisible;
                    }
                }
                catch (System.Exception ex)
                {
                    Debug.Log("[GuidebotSteering] GuideBotLeadPlayer hold postfix failed: " + ex.ToString());
                }
            }
            // Fix D: undo the kept-path destination stomp (see above).
            if (!s_savedDestValid)
                return;
            s_savedDestValid = false;
            try
            {
                if (__instance == null)
                    return;
                if (!Robot_CreatePathToSegment_GuidebotSteering.s_createPathSkipped)
                    return; // original ran (new path): the reset is legitimate
                if (__instance.Global_path == null || __instance.Global_path_length <= 0)
                    return;
                LevelData ld = null;
                try { ld = GameManager.m_level_data; } catch (System.Exception) { }
                if (ld == null || ld.Segments == null)
                    return;
                int origin = __instance.Global_path[0];
                if (origin < 0 || origin >= ld.Segments.Length)
                    return;
                Vector3 originCentre = ld.Segments[origin].Center;
                Vector3 now = __instance.m_next_destination_position;
                if ((now - originCentre).sqrMagnitude > 0.25f)
                    return; // not stomped: the original left another destination
                if ((s_savedDestination - originCentre).sqrMagnitude <= 0.25f)
                    return; // saved dest WAS the origin centre: nothing to restore
                __instance.m_next_destination_position = s_savedDestination;
                Debug.Log("[GuidebotSteering] kept-path dest stomp undone: restored " +
                    s_savedDestination.ToString() + " (GuideBotLeadPlayer had reset it to route-origin seg " +
                    origin + " centre)");
            }
            catch (System.Exception ex)
            {
                Debug.Log("[GuidebotSteering] GuideBotLeadPlayer dest-restore postfix failed: " + ex.ToString());
            }
        }

        // Dec 25 Leap 0 backstop. The primary fix is the stock
        // path invariant at every CreatePathToSegment skip that
        // reports success (EnsureStockPathInvariant above); this
        // finalizer is the belt for any other stale-path state
        // reaching the stock body's unchecked indexing (save
        // load, level transition, a future skip site). It
        // swallows ONLY IndexOutOfRangeException, heals the
        // invariant, restores the hold inputs the postfix may
        // not have run to restore (Harmony skips postfixes when
        // the original throws, finalizers always run), and sets
        // sub_move_timer = 3f -- the assignment the throw
        // skipped, whose absence made the flood repeat every
        // FixedUpdate. Logging is rate-limited (1st, then every
        // 300th) so a residual case can never flood the log
        // again. Every other exception passes through untouched.
        private static int s_leadFinalizerLogCount;

        static System.Exception Finalizer(Robot __instance,
            System.Exception __exception)
        {
            if (__exception == null)
                return null;
            if (!(__exception is System.IndexOutOfRangeException))
                return __exception;
            try
            {
                if (s_holdActive)
                {
                    s_holdActive = false;
                    if (__instance != null)
                    {
                        __instance.m_target_dist = s_savedTargetDist;
                        __instance.target_visible =
                            s_savedTargetVisible;
                    }
                }
                s_savedDestValid = false;
                if (__instance != null)
                {
                    Robot_CreatePathToSegment_GuidebotSteering
                        .EnsureStockPathInvariant(__instance,
                            Robot.m_guidebot_special_goal_segment,
                            "lead-player finalizer");
                    __instance.sub_move_timer = 3f;
                }
                if (++s_leadFinalizerLogCount % 300 == 1)
                    Debug.Log("[GuidebotSteering] " +
                        "GuideBotLeadPlayer IndexOutOfRange " +
                        "swallowed, path invariant healed, " +
                        "sub_move_timer reset (occurrence #" +
                        s_leadFinalizerLogCount + ", rate-limited)");
            }
            catch (System.Exception) { }
            return null;
        }
    }

    // Wander guard (Nov 22, 7481ae07 flight): a deactivation in the
    // terrain threw IndexOutOfRangeException ~26 times in
    // GuidebotChooseWanderSegment -> Pathfinding.FindGoodNearbySegment
    // (the bot's segment lookup is unreliable in the big open terrain
    // cubes, so my_seg -- Robot.SegmentIndex, set each frame in
    // DoModeGuidebot -- can be invalid), the exception broke the AI,
    // and the bot fell out of the world (the failsafe put it in seg 0
    // and it sat stuck in seg 1). Fail-open: when the bot's segment
    // is a terrain cube or invalid, skip the wander pick entirely --
    // the bot stays where it is instead of throwing. In GO_AWAY it
    // keeps fading out via DoModeGuidebot's end-of-frame fade (the
    // fade does not depend on the wander pick); in WANDER it stays
    // put. The stock wander is only a "pick a nearby segment to idle
    // near" convenience; skipping it loses nothing the bot needs.
    // GuideBot only (the method is GuideBot-only by construction, but
    // the guard is explicit). Fail-open: a guard bug runs the
    // original.
    [HarmonyPatch(typeof(Robot), "GuidebotChooseWanderSegment")]
    public class Robot_GuidebotChooseWanderSegment_GuidebotSteering
    {
        private static int s_wanderGuardLogCount;

        static bool Prefix(Robot __instance, ref int my_seg)
        {
            try
            {
                if (__instance == null || !__instance.m_is_guide_bot)
                    return true;
                if (!Robot_DoPathfindMovement_GuidebotSteering.IsValidSegment(my_seg))
                {
                    if (++s_wanderGuardLogCount % 300 == 1)
                        Debug.Log("[GuidebotSteering] wander guard: skipping GuidebotChooseWanderSegment, my_seg invalid (" + my_seg + ") -- fail-open, bot stays put");
                    return false;
                }
                if (Robot_DoPathfindMovement_GuidebotSteering.IsTerrainCube(my_seg))
                {
                    // Dec 22: overlap cube -- if the bot is physically
                    // in an indoor segment, wander from there instead
                    // of staying put forever (882 guard hits in the
                    // Dec 22 L3 log). True outdoors (no anchor) keeps
                    // the original fail-open guard, log throttled.
                    int anchor = Robot_DoPathfindMovement_GuidebotSteering
                        .ReanchorBotSegment(__instance);
                    if (anchor >= 0 && anchor != my_seg &&
                        !Robot_DoPathfindMovement_GuidebotSteering.IsTerrainCube(anchor))
                    {
                        my_seg = anchor;
                        return true;
                    }
                    if (++s_wanderGuardLogCount % 300 == 1)
                        Debug.Log("[GuidebotSteering] wander guard: skipping GuidebotChooseWanderSegment, my_seg " + my_seg + " is a terrain cube with no indoor anchor -- fail-open, bot stays put (throttled)");
                    return false;
                }
                return true;
            }
            catch (System.Exception ex)
            {
                Debug.Log("[GuidebotSteering] wander guard failed: " + ex.ToString());
                return true;
            }
        }
    }

    // FindGoodNearbySegment safety net (Nov 22, 7481ae07 flight): the
    // method indexes Segments[start_seg] and m_SegmentBuffer[start_seg]
    // with no bounds check, so an invalid start_seg throws
    // IndexOutOfRangeException (the throw site in the 7481ae07
    // flight, <0x001a7> in the stack trace). This prefix is the safety
    // net for ALL callers -- the GuideBot wander path and
    // Robot.FindBackupSegment's stuck recovery: an invalid start_seg
    // returns false with actual_path_length = -1, exactly the stock
    // failure value (the level_data == null branch does the same), so
    // every caller handles it as "no nearby segment found". A valid
    // terrain-cube start_seg does NOT throw here (all indices are in
    // range for a valid segment), so no terrain check is needed at
    // this level -- the GuideBot's terrain policy lives in the
    // GuidebotChooseWanderSegment prefix above. Fail-open: a guard bug
    // runs the original (which throws only if start_seg is genuinely
    // invalid, as before).
    [HarmonyPatch(typeof(Pathfinding), "FindGoodNearbySegment")]
    public class Pathfinding_FindGoodNearbySegment_GuidebotSteering
    {
        static bool Prefix(int start_seg, ref int actual_path_length, ref bool __result)
        {
            try
            {
                if (Robot_DoPathfindMovement_GuidebotSteering.IsValidSegment(start_seg))
                    return true;
                actual_path_length = -1;
                __result = false;
                Debug.Log("[GuidebotSteering] FindGoodNearbySegment guard: start_seg invalid (" + start_seg + ") -- fail-open, no nearby segment");
                return false;
            }
            catch (System.Exception ex)
            {
                Debug.Log("[GuidebotSteering] FindGoodNearbySegment guard failed: " + ex.ToString());
                return true;
            }
        }
    }
}
