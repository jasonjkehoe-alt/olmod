using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // D3 Covert D prop-door mirror (Dec 1, 2026 -- BENCHMARK, first door
    // only; Jason's go Dec 1 ~15:20; GENERALIZED Dec 1 to ALL Covert D
    // prop doors -- first (room 20) + second (room 21); see
    // docs/reports/covertd-prop-door-dll-2026-12-01.md,
    // docs/reports/covertd-prop-door-2-dll-2026-12-01.md and
    // ~/workspace/flight-video/door-type-mismatch-2026-12-01.md).
    //
    // The design (agreed with Jason): the stock FACTORY1 door stays in
    // the .sp (room 20, Portal 91, (444.54, 51.09, 530.41)) and keeps ALL
    // gameplay -- blocking/collision, proximity open, nav link, GuideBot
    // pathing, sounds -- but its renderers are hidden; the VISIBLE door
    // is a D3 prop the converter builds from covertd.OOF (shell static
    // frame, COB_DOOR moving leaf, covdlock latch), placed at exactly
    // the same position. The DLL animates the prop leaf to mirror the
    // stock door's motion with D3's timing. The SAME treatment applies
    // to the second Covert D door (room 21, (530.16, 51.09, 576.81)):
    // its stock door is hidden and its prop mirrored, each door
    // independently -- a door with no prop is never hidden (fail-open
    // per door).
    //
    // Why the stock door must be slowed (TIMING INVESTIGATION, from
    // Assembly-CSharp.decompiled.cs + the Nov 30 door audit
    // ~/workspace/flight-video/door-audit-2026-11-30.md):
    //   - The stock motion is a baked Animator clip; DoorAnimating plays
    //     constant clip names (door_open / door_close / door_close_rev)
    //     at 1x speed, with NO speed or travel parameter (audit 2.1).
    //     The ONLY runtime handle on the clip's wall-clock duration is
    //     Animator.speed (public, settable -- verified by reflection
    //     against the real Assembly-CSharp.dll).
    //   - FACTORY1's clips are door_factory1_open / door_factory1_close,
    //     0.5 s each; door_close is the exact reverse of door_open, same
    //     duration, on every prefab decoded (audit 2.2, line 115). D3's
    //     Covert D needs open 1.0 s / close 1.0 s / stay 3.0 s (audit
    //     line 47). So Animator.speed = 0.5 makes BOTH clips 1.0 s --
    //     exactly D3's open and close. The stay needs no change:
    //     DoorAnimating.m_door_stay_open_time defaults to 3.0 s, which
    //     IS D3's stay (audit line 175).
    //   - The CLOSING state machine (DoorAnimating.UpdateStatic) holds
    //     the CLOSING state for m_close_timer = 1.0 s and keeps
    //     m_door_open true until it expires. At stock speed the 0.5 s
    //     close clip finishes 0.5 s BEFORE the flag flips (a stock
    //     flag/visual skew); at 0.5x speed the 1.0 s visual close ends
    //     exactly when the flag flips -- the slowdown makes the flag and
    //     the visual agree.
    //   - The prop leaf is slaved to the stock DoorAnimating STATE
    //     MACHINE every frame (DoorPropMirrorMotion.Update), NOT to the
    //     Animator's normalizedTime (see MIRROR DESYNC, Dec 2, below):
    //     the prop fraction follows the state's own transition clock --
    //     CLOSED 0, OPEN ramps to 1, CLOSING ramps to 0 -- so the prop
    //     can never be pinned shut by a runaway normalizedTime while
    //     the door is logically open. The stock clip still sets the
    //     visual durations (the ramp lengths below), so blocking (the
    //     stock colliders, moving with the same clip) and the visible
    //     prop stay on the same clock.
    //   - BLOCKING: physical blocking is the stock panels' colliders
    //     (DoorAnimatingPart), which move with the clip -- so at 0.5x
    //     they clear over exactly the same 1.0 s the prop takes. The
    //     visible opening (prop leaf, 3.54 m x fraction) is always >=
    //     the physical opening (stock panels, 1.85 m x fraction) at
    //     every fraction, so the player can never pass while the prop
    //     still looks closed, and the prop can never lag the stock door.
    //     The nav/visibility layer (ChunkManager m_door_open flag,
    //     DoorAnimating.IsOpen) is untouched stock behavior: the flag
    //     goes true the frame the door starts opening and false 1.0 s
    //     after close starts -- same as a stock door, so GuideBot
    //     pathing sees the same timing it always did.
    //   - ALTERNATIVES CONSIDERED AND REJECTED: (a) leave the stock
    //     clip at 0.5 s and run the prop on its own 1.0 s timer --
    //     the doorway would be physically open (colliders clear in
    //     0.5 s) while the prop still looks half-closed for another
    //     0.5 s; the player could fly through a visibly-closed door.
    //     (b) Gate the stock colliders by prop fraction -- more
    //     invasive (touching DoorAnimatingPart colliders risks the
    //     proximity-trigger path and the GuideBot's collision-open)
    //     and unnecessary, since the slowdown keeps stock blocking
    //     exactly on the prop's clock. (c) Replace the Animator
    //     controller / rewrite the clip -- the clips are baked prefab
    //     assets; replacing the controller at runtime is fragile and
    //     would break the state names the decompile relies on.
    //
    // Why the hide needs a patch of its own (CHUNK RE-ACTIVATION):
    //   - A one-time renderer disable at load does NOT stick.
    //     RobotManager.SetDoorRenderers(DoorBase, bool) -- called by
    //     ActivateDoor on every chunk update -- sets renderer.enabled =
    //     state on ALL of a door's renderers (via DoorBase
    //     .m_renderer_list, decompile L103427-103439). When the player
    //     approaches, the chunk manager re-ENABLES the door's
    //     renderers, and the invisible stock door would come back --
    //     double doors (stock FACTORY1 + D3 prop). (Props do NOT get
    //     this treatment -- ActivateProp only toggles the GO's active
    //     state, which is why the matcen-hide one-time hide sticks
    //     but a door hide does not.)
    //   - So KeepHiddenPatch (below) is a Postfix on
    //     RobotManager.SetDoorRenderers: whenever the game re-enables
    //     a mirrored door's renderers, the patch re-disables exactly
    //     the renderers the setup hid, synchronously inside the same
    //     call -- no flash frame possible. It touches ONLY the
    //     mirrored doors (one registry entry per door, set by
    //     TrySetupForDoor, cleared once per level load by
    //     ClearRegistry so a stale level can never match). Each
    //     door's first re-hide is logged once, with its own label
    //     (`[DoorPropMirror] chunk manager re-enabled the hidden first door...`).
    //
    // Atomicity (fail-open): the stock door is hidden ONLY if the prop
    // is found. If the prop is absent (the live .sp has no prop yet --
    // the converter stages it separately), the stock door stays fully
    // visible and skinned, exactly as live behaves today. A missing
    // prop can never produce an invisible doorway.
    //
    // Prop lookup (contract with the converter, fixed -- do not change):
    //   - The prop is placed at EXACTLY its door's position (first
    //     door (444.54, 51.09, 530.41), second door
    //     (530.16, 51.09, 576.81)); the carrier is found by POSITION
    //     within 0.05 m of the door being set up (the same tolerance
    //     the door-skin hook uses). The stock door root sits at the
    //     same position, so door-side candidates are excluded
    //     (IsDoorSide: a DoorBase on the transform, in its subtree, or
    //     on any ancestor).
    //   - The moving leaf (COB_DOOR) is a DISTINCT child GameObject
    //     named after the .oof submodel. Pass 1 finds it by name
    //     (case-insensitive contains "COB_DOOR" -- covers the
    //     trapdoor-style "moving_COB_DOOR" prefix). Pass 2 (fallback)
    //     takes the carrier at the target position and picks its leaf
    //     by FindLeafIndex: contains "DOOR", else the only child that
    //     is not the shell / latch / frontface. "Most vertices" is
    //     deliberately NOT used: the shell has 120 verts vs COB_DOOR's
    //     40, so it would pick the frame.
    //   - The leaf slides along its LOCAL +X axis (the .oof frame,
    //     preserved by the poc prop builder -- the trapdoor precedent:
    //     children sit at their .oof chain offsets with identity
    //     rotation, RANI rotations about .oof axes). D3's slide is +X
    //     in that frame (audit line 47). The closed local position is
    //     recorded at attach time, so any chain offset is honored.
    //   - The latch (covdlock) is a SIBLING of the leaf in OUR prop
    //     (the converter emits it flat, not nested), found by name
    //     (case-insensitive contains "COVDLOCK") at setup. In D3's
    //     .oof it is NESTED under COB_DOOR (parent=2, proven by
    //     D:\dump_parents.py Dec 1 -- see LATCH2 below), so it
    //     inherits the leaf's 3.54 m slide and adds its own 0.43 m:
    //     the mirror slides it +X 3.97 m x the same fraction, which
    //     is exactly equivalent to nesting because the leaf only
    //     translates (no rotation). Its closed local position is
    //     recorded at attach time, like the leaf's. A missing latch
    //     is logged and the leaf mirror still works.
    //
    // LATCH (Dec 1, Jason's flight follow-up -- the benchmark flight
    // passed but the covdlock latch stayed frozen while the leaf
    // slid: in D3 the latch slides +X 0.43 m with the leaf (audit
    // line 47 + door-type-mismatch report lines 80-81). The latch
    // is a SIBLING of the leaf in our prop (not nested under it),
    // so the mirror slides it by the SAME Animator fraction: latch
    // offset = 3.97 m x fraction, leaf offset = 3.54 m x fraction,
    // both from the same Update, so they can never desync. If the
    // latch child is not found the leaf mirror still works
    // (fail-safe -- a missing latch is logged, not fatal).
    //
    // LATCH2 (Dec 1, Jason's verdict "door is worse" -- the 0.43 m
    // latch fix made it worse): the 0.43 m was misread as the
    // latch's TOTAL motion. It is the latch's motion ON TOP of the
    // leaf's. D3's covertd.OOF submodel tree (dumped from d3.hog
    // with the converter's oof_parser.py, D:\dump_parents.py):
    // covdlock's parent is 2 (COB_DOOR) -- the latch is NESTED
    // under the leaf, so it inherits the leaf's 3.54 m slide and
    // adds its own 0.43 m: total world motion +X 3.97 m. The
    // converter report's nesting call ("nesting would drag it
    // 3.54 m") treated 0.43 m as absolute, which the .oof
    // hierarchy disproves. The D3 video confirms it: when the D3
    // door opens the doorway is COMPLETELY clear -- leaf and
    // latch both disappear behind the wall. Sliding the latch by
    // the summed 3.97 m is exactly equivalent to nesting it
    // under the leaf, because the leaf only translates (no
    // rotation). The latch flight log confirmed the old code ran
    // as written (latch +X 0.43 m, 0 NREs) -- the code was
    // correct, the 0.43 m number was the wrong total.
    //
    // Scope (generalized Dec 1): ALL Covert D prop doors -- the first
    // (room 20, Portal 91) and the second (room 21,
    // (530.16, 51.09, 576.81)). Each door is set up independently:
    // its stock renderers are hidden and its prop mirrored only if a
    // covertd prop sits at that door's position; a door with no prop
    // keeps its skin exactly as today (fail-open per door).
    // The [DoorSkin] summary line is unchanged by this feature (the
    // mirror runs after the skin loop and never touches the counts).
    //
    // COVERT 1 (Dec 1, first door only -- room 22, Portal 102;
    // Jason's go Dec 1 ~16:58, one door at a time; see
    // docs/reports/covertd-prop-door-covert1-1-dll-2026-12-01.md and
    // ~/workspace/flight-video/covert1-door-investigation-2026-12-01.md):
    // the same pattern with a different mechanism. The stock door is
    // ALIEN2 (4-way split, clips door_open 1.0 s / door_close
    // 0.9667 s -- corrected Dec 2, see below); the visible prop is
    // built from door1sean.OOF (mine 27)
    // with five leaves -- Door_1 (top), Door_4 (bottom), Door_2
    // (left), Door_3 (right), and Door_5 (center, NESTED under
    // Door_1, so it rides the top leaf for free -- the DLL moves
    // FOUR leaves only and never moves Door_5 independently; that
    // was the covdlock latch mistake, see LATCH2 above). D3's
    // distances, simultaneous split (Jason's phasing call -- NOT
    // D3's two-phase vertical-then-horizontal): all four leaves ride
    // the SAME state-driven fraction f (DoorPropMirror.StateFraction,
    // Dec 2 -- NOT the Animator's normalizedTime; see MIRROR DESYNC
    // below), so the door opens all at once like ALIEN2 instead of
    // vertical-then-horizontal like D3. Per-state Animator speed (a single speed
    // cannot match both: open 0.89x so the 0.667 s effective open clip
    // becomes D3's 0.75 s; close 0.64x so the 0.644 s effective close
    // clip becomes D3's 1.0 s; stay 3.0 s needs no change -- corrected
    // Dec 2, see below). The Covert 1 mirror is keyed by PROP TYPE, not by
    // room: DoorSkinFix hands a door to the mirror iff it is a
    // Covert D prop door by position OR its sidecar type is
    // "PTMC Covert 1" (IsCovert1PropDoor), and TrySetupForDoor
    // dispatches on WHICH prop it finds at the door's position
    // (door1sean leaves Door_1..Door_4 first, covertd COB_DOOR
    // second). Room 22 is the FIRST Covert 1 door (its position is
    // pinned for the log label + the contract check), but the other
    // six Covert 1 doors need no DLL change when the converter
    // emits their props -- a door with no prop fails open, as
    // always. The prop is yaw-180 at room 22, so ALL leaf offsets
    // are applied in the prop's LOCAL space (localPosition + local
    // axes), exactly like the Covert D slide -- a world-space
    // offset would split the door the wrong way for this door.
    //
    // MIRROR DESYNC (Dec 2, 2026 -- log-proven in the Dec 1 stay-fix
    // flight, ~/workspace/flight-video/output_log_2026-12-01_stay-fix-flight.txt):
    // OpenDoor fired mid-close does NOT re-play the open clip. The game
    // plays door_close_rev (the close clip backwards, controller state
    // speed -1.5) and the Animator's normalizedTime keeps counting UP
    // past 1 while the state is OPEN (portal 102: norm 0.53 -> 26.5
    // over 17 s, state=OPEN, doorOpen=True, openTimer counting down
    // from 3.0; same pattern on portal 91). The old OpenFraction
    // mapped that runaway clock as if it were the clip position
    // (close clip: f = 1 - Clamp01(norm)), so it pinned f=0 -- the
    // prop looked SHUT while the door was logically OPEN and passable
    // (a visually-closed door you can fly through). The close clip is
    // WrapMode Once, so the reversed playback reaches the clip start
    // (fully OPEN pose) and HOLDS there -- the stock pose IS open
    // during the desync; only the mirror's reading of it was wrong.
    // Fix: the prop is driven from the DoorAnimating state machine +
    // the mirror's transition clock (StateFraction), never from
    // normalizedTime. CLOSED -> 0, OPEN -> ramp to 1 and hold,
    // CLOSING -> ramp to 0 and hold. The ramp durations are the D3
    // durations (Covert D 1.0/1.0 s, Covert 1 0.75/1.0 s -- which,
    // after the speed correction above, ARE the stock visual
    // durations). m_open_timer cannot drive the open ramp:
    // BasicTrigger re-fires OpenDoor every physics frame while the
    // player stands in the doorway, resetting it to stay, so
    // stay - openTimer never measures time since the open started.
    // The per-state Animator.speed logic is unchanged (it reads state
    // NAMES, not normalizedTime) -- only its VALUES are corrected
    // (0.89x/0.64x, above). DoorProbe3 logging is untouched.
    //
    // ALIEN2 PURPLE GLOW (Dec 2, 2026 -- proven Dec 1,
    // ~/workspace/flight-video/alien2-door-purple-glow-2026-12-01.md):
    // the stock ALIEN2 prefab carries 8 real Point lights (4 pink
    // (1.0, 0.659, 0.95) @ 3.2, range 4.5 m, on the side leaves; 4
    // warm orange (1.0, 0.7, 0.25) @ 1.2, range 4.0 m, top/bottom).
    // The mirror hid the renderers and left the lights on, so room 22
    // glowed magenta from its hidden stock door. Fix (DLL only): when
    // a stock door is hidden, its Light components are disabled too
    // (HideDoorLights -- ALL lights found, not just the pink ones;
    // D3 doors carry no lights), with the same rollback/rehide
    // discipline as the renderers (KeepHiddenPatch re-disables them
    // on chunk re-activation). The skin hook (DoorSkinFix) disables
    // the lights on EVERY matched ALIEN2 door (all 7: rooms 22, 23,
    // 24, 43, 83, 94, 95), not just prop doors -- a stock-only ALIEN2
    // door glows exactly like a prop door's hidden stock door. Lights
    // in the door's c_security_lights array are NEVER disabled
    // (defensive -- ALIEN2 doors have none, but a security door's
    // indicator lights must keep working). Emission, trans-panel
    // handling, and overbrighten are untouched.
    public static class DoorPropMirror
    {
        public const string kTag = "[DoorPropMirror]";
        public const float kMatchToleranceM = 0.05f;
        public static readonly Vector3 kFirstDoorPos = new Vector3(444.54f, 51.09f, 530.41f);

        // Second Covert D door (room 21) -- same type, same prop
        // (mine 9, covertd.OOF), same timing, same latch travel.
        public static readonly Vector3 kSecondDoorPos = new Vector3(530.16f, 51.09f, 576.81f);

        // D3 Covert D timing (door audit line 47) + stock clip length
        // (audit 2.2: FACTORY1 door_factory1_open is 0.5 s).
        public const float kOpenDurationS = 1.0f;
        public const float kCloseDurationS = 1.0f;
        public const float kStayOpenS = 3.0f;
        public const float kTravelM = 3.54f;
        // The latch's OWN relative slide (D3, audit line 47). Its
        // TOTAL world slide is kTravelM + kLatchOwnTravelM = 3.97 m:
        // covdlock's .oof parent is COB_DOOR, so it inherits the
        // leaf's 3.54 m and adds its own 0.43 m (see LATCH2 above).
        public const float kLatchOwnTravelM = 0.43f;
        public const float kLatchTravelM = kTravelM + kLatchOwnTravelM;
        public const float kStockClipS = 0.5f;
        public const float kAnimatorSpeed = 0.5f;

        // ---- Covert 1 (Dec 1, first door room 22, Portal 102) ----
        // D3 Covert 1 (door1sean.OOF, mine 27) timing + distances
        // (covert1-door-investigation-2026-12-01.md §2-§4: PANI
        // keyframes, audit line 43): open 0.75 s, close 1.0 s, stay
        // 3.0 s (the stay is the shared kStayOpenS -- DoorAnimating's
        // default, no change needed). Stock ALIEN2 clips (CORRECTED
        // Dec 2 -- the investigation's "32 frames @ 30 fps ≈ 1.033 s"
        // missed the controller's 1.5x state speed; asset-proven
        // with UnityPy on resources.assets: door_open path 4258,
        // StopTime 1.0 s; door_close path 4303, StopTime 0.9667 s;
        // controller alien_door_02a path 5578, state speeds door_open
        // 1.5 / door_close 1.5 / door_close_rev -1.5, clips WrapMode
        // Once): effective wall time at Animator.speed 1.0 is open
        // 1.0/1.5 = 0.667 s, close 0.9667/1.5 = 0.644 s -- confirmed
        // independently by the stay-fix flight log (portal 102 open
        // norm rate 2.07/s at speed 1.38, close norm rate 1.56/s at
        // speed 1.0). The old 1.38x open speed therefore opened the
        // door in 0.48 s, NOT 0.75 s; see the per-state speeds below.
        //
        // Per-state Animator speed (investigation §6.2 -- a single
        // speed cannot match both; CORRECTED Dec 2 -- the 1.38x/1.0x
        // speeds were computed from the 1.033 s / 1.0 s clip lengths
        // with state speed assumed 1.0, but the controller's state
        // speed is 1.5, so the true speeds for D3 timing are open
        // 0.89x (effective open clip 0.667 s / 0.75 s = 0.889) and
        // close 0.64x (effective close clip 0.644 s / 1.0 s = 0.644):
        // open 0.89x makes the ~0.667 s effective open clip D3's
        // 0.75 s (achieved 0.749 s); close 0.64x makes the ~0.644 s
        // effective close clip D3's 1.0 s (achieved 1.007 s -- and
        // the visual close now ends exactly when the 1.0 s CLOSING
        // state flips, removing the 0.36 s stock flag/visual skew).
        // The Covert D doors keep their single 0.5x speed --
        // per-state speed is NEVER applied to them.
        //
        // Split distances (D3 PANI, absolute -- investigation §3):
        // top +Y 2.551 m, bottom -Y 1.477 m, left -X 1.603 m, right
        // +X 1.738 m, all on the SAME fraction f (simultaneous --
        // Jason's phasing call, investigation §6.1 option (a), NOT
        // D3's two-phase vertical-then-horizontal). The center leaf
        // Door_5 has zero PANI of its own: it is NESTED under Door_1
        // in the .oof (parent = 2), so it rides the top leaf up
        // 2.551 m for free. The DLL moves FOUR leaves only and
        // never moves Door_5 independently.
        public static readonly Vector3 kCovert1FirstDoorPos = new Vector3(530.11f, 58.43f, 576.79f);
        public const string kCovert1TypeName = "PTMC Covert 1";
        public const int kCovert1MineIndex = 27;
        public const float kCovert1OpenDurationS = 0.75f;
        public const float kCovert1CloseDurationS = 1.0f;
        // CORRECTED Dec 2 (asset-proven, see the file header):
        // door_open is 1.0 s (not 1.033 s) and door_close is 0.9667 s
        // (not 1.0 s) -- resources.assets path_ids 4258/4303
        // (StopTime). The controller's state speed is 1.5 (alien_door_02a
        // path 5578), so the EFFECTIVE clip wall times at
        // Animator.speed 1.0 are open 1.0/1.5 = 0.667 s and close
        // 0.9667/1.5 = 0.644 s. The per-state Animator speeds are
        // therefore 0.89x open (0.667/0.75 = 0.889 -> 0.749 s achieved)
        // and 0.64x close (0.644/1.0 = 0.644 -> 1.007 s achieved) --
        // the old 1.38x/1.0x (computed with state speed assumed 1.0)
        // opened in 0.48 s and closed in 0.64 s, not D3's 0.75/1.0 s.
        public const float kCovert1OpenClipS = 1.0f;
        public const float kCovert1CloseClipS = 0.9667f;
        public const float kCovert1StateSpeed = 1.5f;
        public const float kCovert1OpenClipEffectiveS = 0.667f;
        public const float kCovert1CloseClipEffectiveS = 0.644f;
        public const float kCovert1OpenSpeed = 0.89f;
        public const float kCovert1CloseSpeed = 0.64f;
        public const float kCovert1TopTravelM = 2.551f;
        public const float kCovert1BottomTravelM = 1.477f;
        public const float kCovert1LeftTravelM = 1.603f;
        public const float kCovert1RightTravelM = 1.738f;

        // Covert 1 leaf names (contract): the moving leaves are named
        // after the .oof submodels Door_1..Door_4 (case-insensitive
        // contains, like COB_DOOR). Door_5 is the center leaf --
        // nested under Door_1, never moved independently (see above).
        public const string kCovert1TopLeafName = "Door_1";
        public const string kCovert1LeftLeafName = "Door_2";
        public const string kCovert1RightLeafName = "Door_3";
        public const string kCovert1BottomLeafName = "Door_4";
        public const string kCovert1CenterLeafName = "Door_5";

        // Leaf name (contract): the moving leaf is named after the .oof
        // submodel COB_DOOR (case-insensitive contains).
        public const string kLeafNameContains = "COB_DOOR";

        // Latch name (contract): the small latch is named after the
        // .oof submodel covdlock (case-insensitive contains).
        public const string kLatchNameContains = "COVDLOCK";

        // DoorAnimating.DoorAnimState values (decompile L45229-45236):
        // CLOSED = 0, OPEN = 1, CLOSING = 2.
        public const int kAnimClosed = 0;
        public const int kAnimOpen = 1;
        public const int kAnimClosing = 2;

        // Hide registry for the KeepHiddenPatch Postfix: one entry per
        // mirrored door -- the door whose renderers were hidden +
        // exactly the renderers the setup disabled
        // (previously-enabled ones only, so a rollback can restore the
        // exact prior state) + the log label for that door. Cleared
        // once per level load by ClearRegistry (called by the
        // door-skin Postfix before the setup loop) so a stale level
        // can never match; a setup also replaces any existing entry
        // for its own door, so a re-setup can never double-hide.
        internal sealed class HiddenDoorEntry
        {
            internal DoorBase door;
            internal Renderer[] renderers;
            // Dec 2 (ALIEN2 glow): the Light components this entry's
            // door had disabled -- the same rollback/rehide discipline
            // as the renderers. A lights-only entry (renderers empty)
            // is a stock-only ALIEN2 door whose lights the skin hook
            // disabled; a prop door's entry carries both.
            internal Light[] lights;
            internal string label;
            internal bool rehideLogged;
        }

        internal static List<HiddenDoorEntry> s_hiddenDoors = new List<HiddenDoorEntry>();

        // Clear the hide registry (once per level load, before the
        // setup loop -- see the header). Called by the door-skin
        // Postfix, not by the per-door setup: clearing per door
        // would wipe the first door's entry while setting up the
        // second.
        internal static void ClearRegistry()
        {
            if (s_hiddenDoors != null)
                s_hiddenDoors.Clear();
        }

        // ---- Pure helpers (no Unity engine calls, except the Vector3
        // value type) so an independent C# harness can drive the exact
        // compiled DLL logic directly. ----

        // True iff pos is the first door (room 20) within tolerance.
        // Same 0.05 m tolerance as the door-skin hook's FindMatch.
        internal static bool IsFirstDoor(Vector3 pos)
        {
            Vector3 d = pos - kFirstDoorPos;
            return d.sqrMagnitude <= kMatchToleranceM * kMatchToleranceM;
        }

        // True iff pos is the second door (room 21) within tolerance.
        internal static bool IsSecondDoor(Vector3 pos)
        {
            Vector3 d = pos - kSecondDoorPos;
            return d.sqrMagnitude <= kMatchToleranceM * kMatchToleranceM;
        }

        // True iff pos is ANY prop door (first or second Covert D,
        // or the first Covert 1 door) within tolerance. The
        // door-skin Postfix hands a door to the mirror iff this is
        // true (or its sidecar type is PTMC Covert 1 -- see
        // IsCovert1PropDoor), so every prop door with a prop gets
        // mirrored and every other door is never touched.
        internal static bool IsPropDoor(Vector3 pos)
        {
            return IsFirstDoor(pos) || IsSecondDoor(pos) || IsCovert1FirstDoor(pos);
        }

        // True iff pos is the first Covert 1 door (room 22, Portal
        // 102) within tolerance. Room 22 is the FIRST Covert 1
        // door -- its position is pinned for the log label + the
        // contract check -- but the mirror is NOT keyed by room
        // (see IsCovert1PropDoor): any Covert 1 door with a
        // door1sean prop gets mirrored.
        internal static bool IsCovert1FirstDoor(Vector3 pos)
        {
            Vector3 d = pos - kCovert1FirstDoorPos;
            return d.sqrMagnitude <= kMatchToleranceM * kMatchToleranceM;
        }

        // True iff the sidecar D3 type is PTMC Covert 1 -- the
        // TYPE-keyed gate for the Covert 1 mirror (the mirror is
        // keyed by prop type, not by room: DoorSkinFix hands ANY
        // Covert 1 door to TrySetupForDoor, which mirrors it iff a
        // door1sean prop sits at that door's position and fails open
        // otherwise, so the other six Covert 1 doors need no DLL
        // change when the converter emits their props).
        internal static bool IsCovert1PropDoor(string d3Type)
        {
            return string.Equals(d3Type, kCovert1TypeName, StringComparison.Ordinal);
        }

        // Log label for a prop door position: "first door" (room 20),
        // "second door" (room 21), "first Covert 1 door" (room 22),
        // or "prop door" (any other position -- a future Covert D or
        // Covert 1 door the table does not name yet).
        internal static string DoorLabel(Vector3 pos)
        {
            if (IsFirstDoor(pos))
                return "first door";
            if (IsSecondDoor(pos))
                return "second door";
            if (IsCovert1FirstDoor(pos))
                return "first Covert 1 door";
            return "prop door";
        }

        // True iff pos is within tolerance of the target position
        // (the door whose prop is being looked up).
        internal static bool IsWithinTolerance(Vector3 pos, Vector3 target)
        {
            Vector3 d = pos - target;
            return d.sqrMagnitude <= kMatchToleranceM * kMatchToleranceM;
        }

        // Index of the moving leaf among a carrier's direct-child names,
        // or -1. Rule 1: contains "COB_DOOR" (the contract -- covers
        // "moving_COB_DOOR"). Rule 2: contains "DOOR" (a renamed leaf),
        // but NOT "SLIDING" -- the stock FACTORY1 panels are named
        // rust_door1_sliding1/2, so without that exclusion a fallback
        // run over the stock door's own children would misfire on a
        // panel (the door root is excluded as door-side before this
        // runs, but the exclusion is cheap insurance). Rule 3: the
        // ONLY child that is not the shell / latch / frontface /
        // automap (the .oof's other submodels: "shell", "covdlock",
        // "frontface" -- the opening polygon, non-renderable -- and
        // "_automap", which belongs to doors, never to a prop).
        // Anything else (ambiguous, or no leaf at all) returns -1:
        // fail-open, no mirror, no hide. "Most vertices" is NOT a
        // rule: the shell has 120 verts vs COB_DOOR's 40, so it would
        // pick the frame.
        internal static int FindLeafIndex(IList<string> childNames)
        {
            if (childNames == null || childNames.Count == 0)
                return -1;
            for (int i = 0; i < childNames.Count; i++)
            {
                string n = childNames[i];
                if (!string.IsNullOrEmpty(n) &&
                    n.IndexOf(kLeafNameContains, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            for (int i = 0; i < childNames.Count; i++)
            {
                string n = childNames[i];
                if (string.IsNullOrEmpty(n))
                    continue;
                if (n.IndexOf("DOOR", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (n.IndexOf("SLIDING", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                return i;
            }
            int found = -1;
            int count = 0;
            for (int i = 0; i < childNames.Count; i++)
            {
                string n = childNames[i];
                if (string.IsNullOrEmpty(n))
                    continue;
                if (n.IndexOf("SHELL", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                if (n.IndexOf("LOCK", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                if (n.IndexOf("FRONTFACE", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                if (n.IndexOf("AUTOMAP", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                found = i;
                count++;
            }
            return (count == 1) ? found : -1;
        }

        internal static float Clamp01(float v)
        {
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }

        // Open fraction of the prop leaf (0 = closed, 1 = fully open)
        // from the stock DoorAnimating STATE MACHINE + the mirror's
        // transition clock -- NEVER from the Animator's normalizedTime
        // (Dec 2, MIRROR DESYNC -- see the file header).
        //
        // animState is DoorAnimating.DoorAnimState as an int (CLOSED 0,
        // OPEN 1, CLOSING 2). elapsedS is the seconds since the current
        // state was entered (the motion component records Time.time at
        // each state transition). fractionAtEntry is the prop fraction
        // when the state was entered. openDurationS / closeDurationS
        // are the VISUAL open/close durations at the current Animator
        // speed -- the D3 durations (Covert D 1.0/1.0 s, Covert 1
        // 0.75/1.0 s), which after the Dec 2 speed correction ARE the
        // stock visual durations, so the prop and the stock colliders
        // move on the same clock.
        //
        //   - CLOSED always returns 0: the settled state is closed.
        //   - OPEN ramps fractionAtEntry -> 1 over the REMAINING open
        //     distance at the open rate: duration = (1 -
        //     fractionAtEntry) * openDurationS. A fresh open (from
        //     CLOSED, fractionAtEntry 0) takes the full open duration;
        //     a mid-close re-open (from CLOSING, fractionAtEntry f)
        //     takes (1 - f) * openDurationS -- the stock reverse
        //     playback returns the leaves over exactly that distance.
        //     After the ramp, 1 (held -- the door stays open for the
        //     whole stay, however many times OpenDoor re-fires and
        //     resets m_open_timer; the timer is never read here).
        //   - CLOSING ramps fractionAtEntry -> 0 over fractionAtEntry
        //     * closeDurationS (a full close from 1 takes the full
        //     close duration). After the ramp, 0 (held until CLOSED).
        //   - Any other animState value holds fractionAtEntry (never
        //     snaps the prop).
        //
        // The old normalizedTime mapping is DELETED, not kept: it was
        // the bug. Its door_close_rev branch ("visual fraction 1 - u")
        // assumed the state's normalized time equals the clip position,
        // which is false for the reversed state -- the clip is sampled
        // backwards while the state clock runs forward (log-proven:
        // portal 102 norm 0.53 -> 26.5 while state=OPEN), so the old
        // code pinned the prop SHUT on a logically-open door.
        internal static float StateFraction(int animState, float elapsedS, float fractionAtEntry, float openDurationS, float closeDurationS)
        {
            if (animState == kAnimClosed)
                return 0f;
            if (animState == kAnimOpen)
            {
                if (fractionAtEntry >= 1f)
                    return 1f;
                float dur = (1f - fractionAtEntry) * openDurationS;
                if (dur <= 0f)
                    return 1f;
                return fractionAtEntry + (1f - fractionAtEntry) * Clamp01(elapsedS / dur);
            }
            if (animState == kAnimClosing)
            {
                if (fractionAtEntry <= 0f)
                    return 0f;
                float dur = fractionAtEntry * closeDurationS;
                if (dur <= 0f)
                    return 0f;
                return fractionAtEntry * (1f - Clamp01(elapsedS / dur));
            }
            return fractionAtEntry;
        }

        // Pure core of the light decision (Dec 2, ALIEN2 glow -- see
        // the file header): a light is disabled iff it is currently
        // enabled AND it is not one of the door's security lights.
        // An already-disabled light stays off (never re-enabled by
        // this code); a security light (c_security_lights -- the lock
        // indicator) is never touched, whatever its state.
        internal static bool ShouldDisableLight(bool isEnabled, bool isSecurityLight)
        {
            return isEnabled && !isSecurityLight;
        }

        // Pure core of the light tracking decision (Dec 4, purple-glow fix):
        // every non-security Light on a door MUST be tracked in entry.lights
        // and kept off/zeroed regardless of its current enabled state,
        // because RobotManager.SetDoorRenderers caches m_light_list via
        // GetComponentsInChildren<Light>() (ignoring light.enabled) and
        // re-enables every light on chunk re-activation.
        internal static bool ShouldTrackDoorLight(bool isSecurityLight)
        {
            return !isSecurityLight;
        }

        // Pure core of the re-hide decision (Dec 4, purple-glow fix):
        // a tracked door light must be re-hidden if either its enabled flag
        // was flipped back on (e.g. by RobotManager.SetDoorRenderers) OR
        // its intensity is non-zero.
        internal static bool ShouldRehideLight(bool isEnabled, float intensity)
        {
            return isEnabled || intensity != 0f;
        }

        // Leaf-local slide for a fraction: +X in the leaf's local frame
        // (the .oof frame -- see the file header).
        internal static Vector3 LeafOffset(float fraction)
        {
            return Vector3.right * kTravelM * fraction;
        }

        // Index of the covdlock latch among a carrier's direct-child
        // names, or -1. The latch is named after the .oof submodel
        // covdlock (case-insensitive contains -- covers a "moving_"
        // prefix the same way the leaf lookup does). A missing latch
        // returns -1: fail-safe, the leaf mirror still works.
        internal static int FindLatchIndex(IList<string> childNames)
        {
            if (childNames == null || childNames.Count == 0)
                return -1;
            for (int i = 0; i < childNames.Count; i++)
            {
                string n = childNames[i];
                if (!string.IsNullOrEmpty(n) &&
                    n.IndexOf(kLatchNameContains, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            return -1;
        }

        // Latch slide for a fraction: +X, 3.97 m at full open
        // (3.54 m inherited from the leaf + 0.43 m of its own --
        // covdlock's .oof parent is COB_DOOR, see LATCH2 above).
        // Same fraction as the leaf, so the two can never desync.
        internal static Vector3 LatchOffset(float fraction)
        {
            return Vector3.right * kLatchTravelM * fraction;
        }

        // ---- Covert 1 pure helpers (no Unity engine calls, except
        // the Vector3 value type) so the C# harness can drive the
        // exact compiled DLL logic directly. ----

        // Index of the first direct-child name containing the given
        // text (case-insensitive), or -1. The Covert 1 leaf lookup
        // below uses it once per leaf name.
        private static int FindNameIndex(IList<string> childNames, string contains)
        {
            if (childNames == null || string.IsNullOrEmpty(contains))
                return -1;
            for (int i = 0; i < childNames.Count; i++)
            {
                string n = childNames[i];
                if (!string.IsNullOrEmpty(n) &&
                    n.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            return -1;
        }

        // Indices of the four moving Covert 1 leaves among a
        // carrier's direct-child names (top Door_1, left Door_2,
        // right Door_3, bottom Door_4), or false. ALL FOUR must be
        // present -- a partial set is a fail-open, never a half
        // mirror. Door_5 (center) is deliberately NOT looked up
        // here: it is nested under Door_1 in the prop and rides the
        // top leaf for free, so it is never moved independently. A
        // carrier whose children contain COB_DOOR is a Covert D
        // prop, not a Covert 1 prop -- false, so the two prop types
        // can never be confused.
        internal static bool FindCovert1LeafIndices(IList<string> childNames, out int top, out int left, out int right, out int bottom)
        {
            top = -1;
            left = -1;
            right = -1;
            bottom = -1;
            if (childNames == null || childNames.Count == 0)
                return false;
            if (FindNameIndex(childNames, kLeafNameContains) >= 0)
                return false;
            top = FindNameIndex(childNames, kCovert1TopLeafName);
            left = FindNameIndex(childNames, kCovert1LeftLeafName);
            right = FindNameIndex(childNames, kCovert1RightLeafName);
            bottom = FindNameIndex(childNames, kCovert1BottomLeafName);
            return top >= 0 && left >= 0 && right >= 0 && bottom >= 0;
        }

        // Covert 1 leaf-local slides for a fraction, all in the
        // leaf's LOCAL space (the .oof frame -- see the file header).
        // The prop is yaw-180 at room 22, so local +Y is still
        // world +Y but local +X is world -X: applying these in
        // localPosition splits the door the right way for a door
        // facing the opposite way; a world-space offset would not.
        // Simultaneous split (Jason's phasing call): all four ride
        // the SAME fraction f.
        internal static Vector3 Covert1TopOffset(float fraction)
        {
            return Vector3.up * kCovert1TopTravelM * fraction;
        }

        internal static Vector3 Covert1BottomOffset(float fraction)
        {
            return Vector3.down * kCovert1BottomTravelM * fraction;
        }

        internal static Vector3 Covert1LeftOffset(float fraction)
        {
            return Vector3.left * kCovert1LeftTravelM * fraction;
        }

        internal static Vector3 Covert1RightOffset(float fraction)
        {
            return Vector3.right * kCovert1RightTravelM * fraction;
        }

        // Per-state Animator speed for a Covert 1 door (see the
        // constants above): opening -> 0.89x (the 0.667 s effective
        // open clip becomes D3's 0.75 s), closing -> 0.64x (the
        // 0.644 s effective close clip becomes D3's 1.0 s -- corrected
        // Dec 2). Any other motion name (settled OPEN/CLOSED,
        // unknown) returns currentSpeed unchanged -- the speed is
        // only ever set while a clip is actually playing, so a
        // settled door is never re-timed. "door_close_rev" is a
        // closing state (the close clip played backwards), so it
        // takes the close speed like "door_close".
        internal static float Covert1AnimatorSpeed(string motionName, float currentSpeed)
        {
            if (!string.IsNullOrEmpty(motionName))
            {
                if (motionName.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0)
                    return kCovert1CloseSpeed;
                if (motionName.IndexOf("open", StringComparison.OrdinalIgnoreCase) >= 0)
                    return kCovert1OpenSpeed;
            }
            return currentSpeed;
        }

        // Animator speed that stretches a clip of clipSeconds to
        // targetSeconds (0.5 s stock clip -> 1.0 s D3 timing = 0.5).
        internal static float AnimatorSpeedFor(float clipSeconds, float targetSeconds)
        {
            if (targetSeconds <= 0f)
                return 1f;
            return clipSeconds / targetSeconds;
        }

        // ---- Runtime setup (called once per prop door, from the
        // door-skin Postfix after the skin loop) ----

        // Hide + mirror ONE prop door. Returns true iff the prop was
        // found and the mirror attached. ATOMIC per door: the stock
        // door is hidden only if the prop exists; anything else
        // leaves the stock door exactly as the skin loop left it
        // (fail-open). A door with no prop (the second door against
        // a .sp that has no second prop yet, or a Covert 1 door
        // against a .sp with no door1sean prop yet) is never hidden.
        //
        // PROP-TYPE DISPATCH: the Covert 1 prop is looked up FIRST
        // (door1sean leaves Door_1..Door_4). A Covert 1 prop at this
        // door means Covert 1 mode (4-way split, per-state speed);
        // otherwise the Covert D prop is looked up (COB_DOOR leaf +
        // covdlock latch, 0.5x). The order matters: the Covert D
        // fallback leaf lookup (FindLeafIndex rule 2, contains
        // "DOOR") would match a Covert 1 leaf name, so the Covert 1
        // check must run before the Covert D check can see the prop.
        internal static bool TrySetupForDoor(DoorBase door, GameObject doorRoot)
        {
            if (door == null || doorRoot == null)
            {
                Debug.Log(kTag + " prop door not matched in this level; nothing to mirror.");
                return false;
            }

            string label = DoorLabel(doorRoot.transform.position);
            Vector3 doorPos = doorRoot.transform.position;

            Transform c1Carrier;
            Transform c1Top;
            Transform c1Bottom;
            Transform c1Left;
            Transform c1Right;
            Transform c1Center;
            string c1Rule;
            if (FindPropCovert1(doorPos, out c1Carrier, out c1Top, out c1Bottom, out c1Left, out c1Right, out c1Center, out c1Rule))
                return SetupCovert1Door(door, doorRoot, label, doorPos, c1Carrier, c1Top, c1Bottom, c1Left, c1Right, c1Center, c1Rule);

            Transform carrier;
            Transform leaf;
            Transform latch;
            string rule;
            if (!FindProp(doorPos, out carrier, out leaf, out latch, out rule))
            {
                Debug.Log(kTag + " prop NOT found at " + doorPos + " (" + label + " -- live .sp has no prop yet) -- stock door left visible: no hide, no mirror.");
                return false;
            }

            DoorAnimating doorAnim = door as DoorAnimating;
            if (doorAnim == null)
            {
                Debug.Log(kTag + " " + label + " is not a DoorAnimating (cannot mirror its motion) -- stock door left visible.");
                return false;
            }
            Animator anim = door.GetComponent<Animator>();
            if (anim == null)
            {
                Debug.Log(kTag + " " + label + " has no Animator (stock door cannot animate) -- stock door left visible.");
                return false;
            }

            Renderer[] hidden = null;
            Light[] lightsOff = null;
            float oldSpeed = -1f;
            HiddenDoorEntry entry = null;
            bool entryCreated = false;
            try
            {
                hidden = HideDoorRenderers(doorRoot);

                // Dec 2 (ALIEN2 glow): the stock door's lights go off
                // with its renderers (HideDoorLights -- ALL lights
                // found, D3 doors carry none). A Covert D door is
                // FACTORY1 (no lights), so this is a no-op here; it
                // is still called so the two setups share the same
                // shape. A door the skin hook already light-disabled
                // has no enabled lights left, so this returns an
                // empty array and the entry keeps the skin pass's
                // lights (see the merge below).
                lightsOff = HideDoorLights(doorRoot, doorAnim);

                // Merge with any existing entry for this door (a
                // re-setup can never double-hide, and a skin-pass
                // lights-only entry must survive): create it only if
                // none exists, and only overwrite the renderer /
                // light lists when THIS setup actually disabled some,
                // then register it so the KeepHidden patch keeps the
                // hide across chunk re-activation.
                entry = FindEntryFor(door);
                if (entry == null)
                {
                    entry = new HiddenDoorEntry();
                    entry.door = door;
                    entryCreated = true;
                }
                if (hidden != null && hidden.Length > 0)
                    entry.renderers = hidden;
                if (lightsOff != null && lightsOff.Length > 0)
                    entry.lights = lightsOff;
                entry.label = label;
                entry.rehideLogged = false;
                if (entryCreated)
                    s_hiddenDoors.Add(entry);

                oldSpeed = anim.speed;
                anim.speed = kAnimatorSpeed;

                if (carrier.gameObject.GetComponent<DoorPropMirrorMotion>() != null)
                {
                    Debug.Log(kTag + " mirror already attached to the prop carrier; keeping the existing one.");
                }
                else
                {
                    DoorPropMirrorMotion motion = carrier.gameObject.AddComponent<DoorPropMirrorMotion>();
                    motion.Init(doorAnim, leaf, latch);
                }
            }
            catch (Exception ex)
            {
                // Rollback: restore exactly the renderers AND lights
                // this setup disabled, so a failed setup leaves the
                // stock door exactly as the skin loop left it. An
                // entry this setup did NOT create (the skin pass's
                // lights-only entry) is kept -- its lights were
                // disabled by the skin pass, not by this setup, and
                // they stay off.
                if (hidden != null)
                {
                    for (int i = 0; i < hidden.Length; i++)
                    {
                        try { if (hidden[i] != null) hidden[i].enabled = true; } catch { }
                    }
                }
                if (lightsOff != null)
                {
                    for (int i = 0; i < lightsOff.Length; i++)
                    {
                        try { if (lightsOff[i] != null) lightsOff[i].enabled = true; } catch { }
                    }
                }
                if (entryCreated)
                    RemoveEntryFor(door);
                Debug.Log(kTag + " setup failed (fail open, stock door restored): " + ex.Message);
                return false;
            }

            string latchNote;
            if (latch != null)
                latchNote = "latch '" + latch.name + "' slide +X " + kLatchTravelM + " m (" + kTravelM + " leaf + " + kLatchOwnTravelM + " own)";
            else
                latchNote = "latch NOT found -- leaf mirror only (D3 latch absent)";

            int lightCount = 0;
            try
            {
                Light[] lights = doorRoot.GetComponentsInChildren<Light>(true);
                lightCount = (lights != null) ? lights.Length : 0;
            }
            catch (Exception) { }
            Debug.Log(kTag + " " + label + " " + doorPos + ": prop found (leaf '" + leaf.name + "' via " + rule + "), " + hidden.Length + " renderers hidden (_automap kept), stock Animator speed " + oldSpeed + " -> " + kAnimatorSpeed + " (" + kStockClipS + " s clip -> " + kOpenDurationS + " s open/close, D3 timing), slide +X " + kTravelM + " m, " + latchNote + ", stay " + kStayOpenS + " s, lights on door: " + lightCount + " (disabled -- D3 doors carry no lights).");
            return true;
        }

        // Hide + mirror ONE Covert 1 prop door (the door1sean prop
        // was already found at this door's position by
        // FindPropCovert1). Same atomicity as the Covert D setup:
        // the stock ALIEN2 door is hidden only now that the prop
        // exists; a failure rolls the stock door back to exactly
        // how the skin loop left it. The Animator starts at the
        // OPEN speed (0.89x -- the door is closed at setup, so its
        // first motion is an open; corrected Dec 2, see the file
        // header); the motion component then sets the speed per
        // state every frame (open 0.89x, close 0.64x). The Covert D
        // doors keep their single 0.5x speed -- this per-state speed
        // is never applied to them.
        internal static bool SetupCovert1Door(DoorBase door, GameObject doorRoot, string label, Vector3 doorPos, Transform carrier, Transform top, Transform bottom, Transform left, Transform right, Transform centerNested, string rule)
        {
            DoorAnimating doorAnim = door as DoorAnimating;
            if (doorAnim == null)
            {
                Debug.Log(kTag + " " + label + " is not a DoorAnimating (cannot mirror its motion) -- stock door left visible.");
                return false;
            }
            Animator anim = door.GetComponent<Animator>();
            if (anim == null)
            {
                Debug.Log(kTag + " " + label + " has no Animator (stock door cannot animate) -- stock door left visible.");
                return false;
            }

            Renderer[] hidden = null;
            Light[] lightsOff = null;
            float oldSpeed = -1f;
            HiddenDoorEntry entry = null;
            bool entryCreated = false;
            try
            {
                hidden = HideDoorRenderers(doorRoot);

                // Dec 2 (ALIEN2 glow): the stock door's lights go off
                // with its renderers (HideDoorLights -- ALL 8 lights
                // found on an ALIEN2 door). The skin hook's ALIEN2
                // pass runs first and already disabled them, so this
                // usually returns an empty array and the entry keeps
                // the skin pass's lights (see the merge below).
                lightsOff = HideDoorLights(doorRoot, doorAnim);

                // Merge with any existing entry for this door (a
                // re-setup can never double-hide, and a skin-pass
                // lights-only entry must survive): create it only if
                // none exists, and only overwrite the renderer /
                // light lists when THIS setup actually disabled some,
                // then register it so the KeepHidden patch keeps the
                // hide across chunk re-activation.
                entry = FindEntryFor(door);
                if (entry == null)
                {
                    entry = new HiddenDoorEntry();
                    entry.door = door;
                    entryCreated = true;
                }
                if (hidden != null && hidden.Length > 0)
                    entry.renderers = hidden;
                if (lightsOff != null && lightsOff.Length > 0)
                    entry.lights = lightsOff;
                entry.label = label;
                entry.rehideLogged = false;
                if (entryCreated)
                    s_hiddenDoors.Add(entry);

                oldSpeed = anim.speed;
                anim.speed = kCovert1OpenSpeed;

                if (carrier.gameObject.GetComponent<Covert1DoorPropMirrorMotion>() != null)
                {
                    Debug.Log(kTag + " Covert 1 mirror already attached to the prop carrier; keeping the existing one.");
                }
                else
                {
                    Covert1DoorPropMirrorMotion motion = carrier.gameObject.AddComponent<Covert1DoorPropMirrorMotion>();
                    motion.Init(doorAnim, anim, top, bottom, left, right);
                }
            }
            catch (Exception ex)
            {
                // Rollback: restore exactly the renderers AND lights
                // this setup disabled, so a failed setup leaves the
                // stock door exactly as the skin loop left it. An
                // entry this setup did NOT create (the skin pass's
                // lights-only entry) is kept -- its lights were
                // disabled by the skin pass, not by this setup, and
                // they stay off.
                if (hidden != null)
                {
                    for (int i = 0; i < hidden.Length; i++)
                    {
                        try { if (hidden[i] != null) hidden[i].enabled = true; } catch { }
                    }
                }
                if (lightsOff != null && entryCreated)
                {
                    for (int i = 0; i < lightsOff.Length; i++)
                    {
                        try { if (lightsOff[i] != null) lightsOff[i].enabled = true; } catch { }
                    }
                }
                if (entryCreated)
                    RemoveEntryFor(door);
                Debug.Log(kTag + " Covert 1 setup failed (fail open, stock door restored): " + ex.Message);
                return false;
            }

            string centerNote;
            if (centerNested != null)
                centerNote = "center leaf '" + centerNested.name + "' nested under Door_1 -- rides free (never moved independently)";
            else
                centerNote = "center leaf 'Door_5' NOT found nested under Door_1 (prop may predate nesting) -- leaves mirror without it";

            int trackedLights = (entry != null && entry.lights != null) ? entry.lights.Length : 0;
            Debug.Log(kTag + " " + label + " " + doorPos + ": prop found (mine " + kCovert1MineIndex + " door1sean leaves '" + top.name + "'/'" + left.name + "'/'" + right.name + "'/'" + bottom.name + "' via " + rule + "), " + hidden.Length + " renderers hidden (_automap kept), stock Animator speed " + oldSpeed + " -> " + kCovert1OpenSpeed + " opening / " + kCovert1CloseSpeed + " closing (per-state: " + kCovert1OpenClipEffectiveS + " s effective open clip @ " + kCovert1OpenSpeed + "x -> " + kCovert1OpenDurationS + " s open, " + kCovert1CloseClipEffectiveS + " s effective close clip @ " + kCovert1CloseSpeed + "x -> " + kCovert1CloseDurationS + " s close, D3 timing), split +Y " + kCovert1TopTravelM + " / -Y " + kCovert1BottomTravelM + " / -X " + kCovert1LeftTravelM + " / +X " + kCovert1RightTravelM + " m (simultaneous, same fraction), " + centerNote + ", stay " + kStayOpenS + " s, trackedLights=" + trackedLights + " (disabled -- D3 doors carry no lights).");
            return true;
        }

        // Find the Covert 1 prop (carrier + four moving leaves) by
        // the contract: the carrier sits at exactly targetPos -- the
        // door's own position -- (0.05 m tolerance). Pass 1: top
        // leaf by name (contains Door_1), carrier = its parent, the
        // other three leaves by name among the carrier's children.
        // Pass 2 (fallback): carrier at the target position, leaves
        // by FindCovert1LeafIndices over its direct children.
        // Door-side candidates (the stock door root sits at the same
        // position) are excluded in both passes. The center leaf
        // Door_5 is looked up ONLY as a child of Door_1 (the
        // nesting check -- it is never a setup requirement and never
        // moved); a missing nested center leaf is logged by the
        // caller, never a setup failure.
        private static bool FindPropCovert1(Vector3 targetPos, out Transform carrier, out Transform top, out Transform bottom, out Transform left, out Transform right, out Transform centerNested, out string rule)
        {
            carrier = null;
            top = null;
            bottom = null;
            left = null;
            right = null;
            centerNested = null;
            rule = null;
            Transform[] all;
            try
            {
                all = UnityEngine.Object.FindObjectsOfType<Transform>();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Covert 1 prop search failed (fail open): " + ex.Message);
                return false;
            }
            if (all == null)
                return false;

            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || string.IsNullOrEmpty(t.name))
                    continue;
                if (t.name.IndexOf(kCovert1TopLeafName, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                Transform c = t.parent;
                if (c == null)
                    continue;
                if (!IsWithinTolerance(c.position, targetPos))
                    continue;
                if (IsDoorSide(c))
                    continue;
                Transform l = FindChildByName(c, kCovert1LeftLeafName);
                Transform r = FindChildByName(c, kCovert1RightLeafName);
                Transform b = FindChildByName(c, kCovert1BottomLeafName);
                if (l == null || r == null || b == null)
                    continue;
                carrier = c;
                top = t;
                left = l;
                right = r;
                bottom = b;
                centerNested = FindChildByName(t, kCovert1CenterLeafName);
                rule = "name contains Door_1";
                return true;
            }

            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null)
                    continue;
                if (!IsWithinTolerance(t.position, targetPos))
                    continue;
                if (IsDoorSide(t))
                    continue;
                int n = t.childCount;
                if (n == 0)
                    continue;
                List<string> names = new List<string>(n);
                List<Transform> children = new List<Transform>(n);
                for (int k = 0; k < n; k++)
                {
                    Transform ch = t.GetChild(k);
                    if (ch == null)
                        continue;
                    children.Add(ch);
                    names.Add(ch.name);
                }
                int topIdx;
                int leftIdx;
                int rightIdx;
                int bottomIdx;
                if (!FindCovert1LeafIndices(names, out topIdx, out leftIdx, out rightIdx, out bottomIdx))
                    continue;
                carrier = t;
                top = children[topIdx];
                left = children[leftIdx];
                right = children[rightIdx];
                bottom = children[bottomIdx];
                centerNested = FindChildByName(top, kCovert1CenterLeafName);
                rule = "fallback (children '" + names[topIdx] + "'/'" + names[leftIdx] + "'/'" + names[rightIdx] + "'/'" + names[bottomIdx] + "')";
                return true;
            }
            return false;
        }

        // Drop any registry entry for this door (re-setup safety --
        // a door is never registered twice).
        private static void RemoveEntryFor(DoorBase door)
        {
            if (s_hiddenDoors == null || door == null)
                return;
            for (int i = s_hiddenDoors.Count - 1; i >= 0; i--)
            {
                HiddenDoorEntry e = s_hiddenDoors[i];
                if (e != null && ReferenceEquals(e.door, door))
                    s_hiddenDoors.RemoveAt(i);
            }
        }

        // Find the registry entry for this door, or null. The setup
        // paths use it to MERGE with an existing entry (a skin-pass
        // lights-only entry must survive a later mirror setup) instead
        // of blindly replacing it.
        internal static HiddenDoorEntry FindEntryFor(DoorBase door)
        {
            if (s_hiddenDoors == null || door == null)
                return null;
            for (int i = 0; i < s_hiddenDoors.Count; i++)
            {
                HiddenDoorEntry e = s_hiddenDoors[i];
                if (e != null && ReferenceEquals(e.door, door))
                    return e;
            }
            return null;
        }

        // Disable a door's lights and register them (Dec 2, ALIEN2
        // glow -- the skin hook's entry point, called by
        // DoorSkinFix.ApplySkinToDoor for every matched ALIEN2 door,
        // prop or stock-only). Returns the number of lights disabled
        // (0 for a FACTORY1 door, which has none). The entry is
        // created only if none exists, and only the light list is
        // overwritten -- and only when this call actually disabled
        // some -- so a mirror setup's renderer list on the same
        // entry is never clobbered. Fail-open: any exception is
        // logged and the door keeps its lights (the skin loop that
        // called this continues unaffected).
        internal static int DisableDoorLights(DoorBase door, GameObject root, string label)
        {
            try
            {
                DoorAnimating doorAnim = door as DoorAnimating;
                Light[] disabled = HideDoorLights(root, doorAnim);
                int n = (disabled != null) ? disabled.Length : 0;
                if (n > 0)
                {
                    HiddenDoorEntry entry = FindEntryFor(door);
                    if (entry == null)
                    {
                        entry = new HiddenDoorEntry();
                        entry.door = door;
                        entry.label = label;
                        entry.rehideLogged = false;
                        s_hiddenDoors.Add(entry);
                    }
                    entry.lights = disabled;
                    entry.label = label;
                    Debug.Log(kTag + " " + label + ": ALIEN2 door lights disabled: " + n + " (D3 doors carry no lights; the stock prefab's pink + orange point lights are off).");
                }
                return n;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " " + label + " light disable failed (fail open, lights left on): " + ex.Message);
                return 0;
            }
        }

        // Find the prop (carrier + moving leaf) by the contract: the
        // carrier sits at exactly targetPos -- the door's own position
        // -- (0.05 m tolerance). Pass 1: leaf by name (contains
        // COB_DOOR), carrier = its parent. Pass 2 (fallback): carrier
        // at the target position, leaf by FindLeafIndex over its direct
        // children. Door-side candidates (the stock door root sits at
        // the same position) are excluded in both passes. The latch is
        // a sibling of the leaf in both passes (found by name, may be
        // null -- a missing latch never fails the setup).
        // First direct child of parent whose name contains the given
        // text (case-insensitive), or null.
        private static Transform FindChildByName(Transform parent, string contains)
        {
            if (parent == null || string.IsNullOrEmpty(contains))
                return null;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform ch = parent.GetChild(i);
                if (ch != null && !string.IsNullOrEmpty(ch.name) &&
                    ch.name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0)
                    return ch;
            }
            return null;
        }

        private static bool FindProp(Vector3 targetPos, out Transform carrier, out Transform leaf, out Transform latch, out string rule)
        {
            carrier = null;
            leaf = null;
            latch = null;
            rule = null;
            Transform[] all;
            try
            {
                all = UnityEngine.Object.FindObjectsOfType<Transform>();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " prop search failed (fail open): " + ex.Message);
                return false;
            }
            if (all == null)
                return false;

            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || string.IsNullOrEmpty(t.name))
                    continue;
                if (t.name.IndexOf(kLeafNameContains, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                Transform c = t.parent;
                if (c == null)
                    continue;
                if (!IsWithinTolerance(c.position, targetPos))
                    continue;
                if (IsDoorSide(c))
                    continue;
                carrier = c;
                leaf = t;
                latch = FindChildByName(c, kLatchNameContains);
                rule = "name contains COB_DOOR";
                return true;
            }

            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null)
                    continue;
                if (!IsWithinTolerance(t.position, targetPos))
                    continue;
                if (IsDoorSide(t))
                    continue;
                int n = t.childCount;
                if (n == 0)
                    continue;
                List<string> names = new List<string>(n);
                List<Transform> children = new List<Transform>(n);
                for (int k = 0; k < n; k++)
                {
                    Transform ch = t.GetChild(k);
                    if (ch == null)
                        continue;
                    children.Add(ch);
                    names.Add(ch.name);
                }
                int idx = FindLeafIndex(names);
                if (idx < 0 || idx >= children.Count)
                    continue;
                carrier = t;
                leaf = children[idx];
                int latchIdx = FindLatchIndex(names);
                latch = (latchIdx >= 0 && latchIdx < children.Count) ? children[latchIdx] : null;
                rule = "fallback (child #" + idx + " '" + names[idx] + "')";
                return true;
            }
            return false;
        }

        // True iff t is part of the stock door: a DoorBase on t itself,
        // in its subtree, or on any ancestor. (The DoorBase sits on the
        // assembly child _frame, so the door root itself carries no
        // DoorBase -- the subtree check is what excludes it.)
        private static bool IsDoorSide(Transform t)
        {
            if (t == null)
                return false;
            try
            {
                if (t.GetComponentInChildren<DoorBase>(true) != null)
                    return true;
                Transform p = t.parent;
                while (p != null)
                {
                    if (p.GetComponent<DoorBase>() != null)
                        return true;
                    p = p.parent;
                }
            }
            catch (Exception) { }
            return false;
        }

        // Hide ALL of the stock door's MeshRenderers (the same
        // GetComponentsInChildren<MeshRenderer>(true) enumeration the
        // door-skin hook uses) EXCEPT the _automap child -- the automap
        // glyph still works (DoorAnimating.AutomapOn/Off toggles the GO,
        // not the renderer). Only renderers that are currently enabled
        // are recorded (the rollback and the KeepHidden patch touch
        // exactly those). The door's LIGHTS are hidden by
        // HideDoorLights (Dec 2, ALIEN2 glow -- see the file header),
        // not here; their count is logged by the caller.
        private static Renderer[] HideDoorRenderers(GameObject root)
        {
            MeshRenderer[] renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            List<Renderer> hidden = new List<Renderer>();
            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    MeshRenderer r = renderers[i];
                    if (r == null)
                        continue;
                    if (r.gameObject != null &&
                        string.Equals(r.gameObject.name, DoorSkinFix.kAutomapObjectName, StringComparison.Ordinal))
                        continue;
                    if (!r.enabled)
                        continue;
                    r.enabled = false;
                    hidden.Add(r);
                }
            }
            return hidden.ToArray();
        }

        // Disable ALL of the stock door's Light components (Dec 2,
        // ALIEN2 glow -- see the file header): the stock ALIEN2
        // prefab carries 8 real Point lights (4 pink on the side
        // leaves, 4 warm orange top/bottom), and the mirror hides the
        // renderers but left the lights on, so the hidden door glowed
        // magenta from lights that travel with its leaves. D3 doors
        // carry no lights, so ALL of them go off -- not just the pink
        // ones (the orange ones wash the doorway warm too, and a
        // half-lit doorway is still a lit doorway). Dec 4 (purple-glow
        // fix): collects EVERY non-security Light regardless of current
        // l.enabled and sets BOTH l.enabled = false AND l.intensity = 0f.
        // RobotManager.SetDoorRenderers in Assembly-CSharp.dll populates
        // DoorBase.m_light_list via GetComponentsInChildren<Light>()
        // (ignoring light.enabled) and calls Behaviour.set_enabled(true)
        // on every light when a chunk re-activates -- so every
        // non-security light MUST stay tracked in entry.lights even if
        // an earlier pass already disabled it, and zeroing intensity
        // ensures zero light output even before KeepHiddenPatch runs.
        // A light in the door's c_security_lights array is NEVER
        // disabled (defensive -- ALIEN2 doors have none, but a security
        // door's lock indicator must keep working).
        // On any exception mid-loop the lights modified by THIS call are
        // restored before the exception propagates (atomicity: a
        // half-disabled door is never left behind).
        private static Light[] HideDoorLights(GameObject root, DoorAnimating door)
        {
            List<Light> tracked = new List<Light>();
            List<Light> modified = new List<Light>();
            List<bool> prevEnabled = new List<bool>();
            List<float> prevIntensity = new List<float>();
            try
            {
                if (root == null)
                    return tracked.ToArray();
                Light[] lights = root.GetComponentsInChildren<Light>(true);
                if (lights == null)
                    return tracked.ToArray();
                for (int i = 0; i < lights.Length; i++)
                {
                    Light l = lights[i];
                    if (l == null)
                        continue;
                    if (!ShouldTrackDoorLight(IsSecurityLight(door, l)))
                        continue;
                    if (l.enabled || l.intensity != 0f)
                    {
                        modified.Add(l);
                        prevEnabled.Add(l.enabled);
                        prevIntensity.Add(l.intensity);
                    }
                    l.enabled = false;
                    l.intensity = 0f;
                    tracked.Add(l);
                }
                return tracked.ToArray();
            }
            catch (Exception)
            {
                for (int i = 0; i < modified.Count; i++)
                {
                    try
                    {
                        if (modified[i] != null)
                        {
                            modified[i].intensity = prevIntensity[i];
                            modified[i].enabled = prevEnabled[i];
                        }
                    }
                    catch { }
                }
                throw;
            }
        }

        // True iff l is one of the door's security lights
        // (c_security_lights -- the lock indicator lights
        // DoorAnimating.UpdateLock colors for LEVEL1-4/EXIT doors).
        // A null door or a null/empty array means "no security
        // lights" (ALIEN2 doors are NONE/LOCKED, so the array is
        // empty for them).
        private static bool IsSecurityLight(DoorAnimating door, Light l)
        {
            if (door == null || l == null)
                return false;
            try
            {
                Light[] security = door.c_security_lights;
                if (security == null)
                    return false;
                for (int i = 0; i < security.Length; i++)
                {
                    if (ReferenceEquals(security[i], l))
                        return true;
                }
            }
            catch (Exception) { }
            return false;
        }

        // Keep the hide across chunk re-activation (see the file header):
        // RobotManager.SetDoorRenderers re-enables a door's renderers
        // whenever the player comes back into range. This Postfix
        // re-disables exactly the renderers AND lights the setup hid,
        // synchronously inside the same call -- no flash frame
        // possible. It touches ONLY the mirrored doors (one registry
        // entry each); every other door is untouched. Each door logs
        // its first re-hide once, with its own label. (Dec 2: a
        // lights-only entry -- a stock-only ALIEN2 door whose lights
        // the skin hook disabled -- has no renderers, so the old
        // early-return on an empty renderer list would have skipped
        // its lights; the re-hide now covers both lists.)
        [HarmonyPatch(typeof(RobotManager), "SetDoorRenderers")]
        public static class KeepHiddenPatch
        {
            private static void Postfix(DoorBase door, bool state)
            {
                try
                {
                    if (door == null || !state)
                        return;
                    List<HiddenDoorEntry> entries = s_hiddenDoors;
                    if (entries == null)
                        return;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        HiddenDoorEntry e = entries[i];
                        if (e == null || e.door == null)
                            continue;
                        if (!ReferenceEquals(door, e.door))
                            continue;
                        // Dec 2 (ALIEN2 glow): re-disable the lights
                        // the setup hid, exactly like the renderers.
                        // No early return on an empty renderer list --
                        // a lights-only entry still needs its lights
                        // re-disabled if anything re-enabled them.
                        int rehiddenRenderers = 0;
                        Renderer[] rs = e.renderers;
                        if (rs != null)
                        {
                            for (int j = 0; j < rs.Length; j++)
                            {
                                if (rs[j] != null && rs[j].enabled)
                                {
                                    rs[j].enabled = false;
                                    rehiddenRenderers++;
                                }
                            }
                        }
                        int rehiddenLights = 0;
                        Light[] ls = e.lights;
                        if (ls != null)
                        {
                            for (int j = 0; j < ls.Length; j++)
                            {
                                if (ls[j] != null && ShouldRehideLight(ls[j].enabled, ls[j].intensity))
                                {
                                    ls[j].enabled = false;
                                    ls[j].intensity = 0f;
                                    rehiddenLights++;
                                }
                            }
                        }
                        if (!e.rehideLogged)
                        {
                            e.rehideLogged = true;
                            Debug.Log(kTag + " chunk manager re-enabled the hidden " + e.label + "; " + rehiddenRenderers + " renderers and " + rehiddenLights + " lights re-hidden (hide persists across chunk re-activation).");
                        }
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " KeepHidden postfix failed (fail open): " + ex.Message);
                }
            }
        }
    }

    // Per-frame prop animator. Attached to the prop CARRIER at setup
    // (trapdoor precedent: TrapdoorMotion is added to the pit carrier
    // at StartLevel). Slaves the leaf's slide -- and the covdlock
    // latch's slide, same fraction -- to the stock DoorAnimating
    // STATE MACHINE via this component's transition clock (Dec 2,
    // MIRROR DESYNC -- see the file header): the prop fraction
    // ramps with the state's own clock, so blocking (the stock
    // colliders, moving with the same clip) can never be ahead of --
    // or behind -- the visible prop, and a mid-close re-open can
    // never pin the prop shut on a passable door. The Animator is
    // NOT read here at all (no normalizedTime, no state name) -- the
    // state machine is the truth, and the fraction needs nothing
    // else. (The Animator param was dropped from Init for the same
    // reason: an unused field would be a CS0414 warning.)
    public class DoorPropMirrorMotion : MonoBehaviour
    {
        private DoorAnimating m_door;
        private Transform m_leaf;
        private Transform m_latch;
        private Vector3 m_closedLocalPos;
        private Vector3 m_latchClosedLocalPos;
        private float m_lastFraction;
        private bool m_init;
        // Transition clock (Dec 2): the state this component last
        // saw, the Time.time it was entered, and the prop fraction
        // at entry. A state change re-bases the clock; StateFraction
        // ramps from the entry fraction over the D3 durations.
        private int m_prevAnimState;
        private float m_stateEnterTime;
        private float m_fractionAtEntry;

        public void Init(DoorAnimating door, Transform leaf, Transform latch)
        {
            if (door == null)
                throw new ArgumentNullException("door");
            if (leaf == null)
                throw new ArgumentNullException("leaf");
            m_door = door;
            m_leaf = leaf;
            m_closedLocalPos = leaf.localPosition;
            // The latch is optional: a null latch means the prop has
            // no covdlock child -- the leaf mirror still works.
            m_latch = latch;
            if (latch != null)
                m_latchClosedLocalPos = latch.localPosition;
            // The transition clock starts NOW, in the door's current
            // state. At setup the door is CLOSED, so the fraction is
            // 0; the settled-open branch (state OPEN at Init) starts
            // at 1 so the prop never ramps from 0 on a door that is
            // already open.
            m_prevAnimState = (int)door.m_anim_state;
            m_stateEnterTime = Time.time;
            m_fractionAtEntry = (m_prevAnimState == DoorPropMirror.kAnimOpen) ? 1f : 0f;
            m_lastFraction = m_fractionAtEntry;
            m_init = true;
        }

        void Update()
        {
            if (!m_init)
                return;
            try
            {
                if (m_door == null || m_leaf == null)
                {
                    enabled = false;
                    return;
                }
                // Dec 2 (MIRROR DESYNC): the fraction comes from the
                // DoorAnimating state machine + this component's
                // transition clock -- NEVER from the Animator's
                // normalizedTime (a mid-close re-open leaves the
                // close clip with normalizedTime running away past 1
                // while the state is OPEN; reading it pinned the prop
                // shut on a passable door). A state change re-bases
                // the clock and records the fraction at entry;
                // StateFraction ramps from there over the D3
                // open/close durations (1.0/1.0 s Covert D -- the
                // stock visual durations at 0.5x speed).
                int animState = (int)m_door.m_anim_state;
                if (animState != m_prevAnimState)
                {
                    m_stateEnterTime = Time.time;
                    m_fractionAtEntry = m_lastFraction;
                    m_prevAnimState = animState;
                }
                float elapsed = Time.time - m_stateEnterTime;
                if (elapsed < 0f)
                    elapsed = 0f;
                float f = DoorPropMirror.StateFraction(animState, elapsed, m_fractionAtEntry, DoorPropMirror.kOpenDurationS, DoorPropMirror.kCloseDurationS);
                m_lastFraction = f;
                m_leaf.localPosition = m_closedLocalPos + Vector3.right * DoorPropMirror.kTravelM * f;
                // The latch rides the leaf, same fraction,
                // 3.97 m at full open (3.54 leaf + 0.43 own, D3). A missing or destroyed
                // latch never freezes the leaf: it is skipped and
                // forgotten, and the leaf keeps mirroring.
                if (m_latch != null)
                {
                    try { m_latch.localPosition = m_latchClosedLocalPos + DoorPropMirror.LatchOffset(f); }
                    catch (Exception) { m_latch = null; }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(DoorPropMirror.kTag + " Update failed (fail open, prop frozen): " + ex.Message);
                enabled = false;
            }
        }
    }

    // Per-frame Covert 1 prop animator. Attached to the prop CARRIER
    // at setup (same pattern as DoorPropMirrorMotion above). Slaves
    // the FOUR leaves' simultaneous split -- top +Y 2.551 m, bottom
    // -Y 1.477 m, left -X 1.603 m, right +X 1.738 m, all on the SAME
    // state-driven fraction (Dec 2, MIRROR DESYNC -- see the file
    // header; NOT the Animator's normalizedTime) -- to the stock
    // ALIEN2 door's motion, and sets the Animator speed per state
    // every frame (opening 0.89x, closing 0.64x -- corrected Dec 2).
    // All offsets are applied in the leaves' LOCAL space
    // (localPosition + local axes): the prop is yaw-180 at room 22,
    // so local +X is world -X and a world-space offset would split
    // the door the wrong way.
    //
    // The center leaf Door_5 is NOT a field here and is NEVER moved:
    // it is nested under Door_1 in the prop, so it rides the top
    // leaf for free (the covdlock lesson: a nested child's motion
    // is inherited, never driven independently).
    public class Covert1DoorPropMirrorMotion : MonoBehaviour
    {
        private DoorAnimating m_door;
        private Animator m_anim;
        private Transform m_top;
        private Transform m_bottom;
        private Transform m_left;
        private Transform m_right;
        private Vector3 m_topClosedLocalPos;
        private Vector3 m_bottomClosedLocalPos;
        private Vector3 m_leftClosedLocalPos;
        private Vector3 m_rightClosedLocalPos;
        private float m_lastFraction;
        private bool m_init;
        // Transition clock (Dec 2 -- same as DoorPropMirrorMotion):
        // the state last seen, the Time.time it was entered, and the
        // prop fraction at entry.
        private int m_prevAnimState;
        private float m_stateEnterTime;
        private float m_fractionAtEntry;

        public void Init(DoorAnimating door, Animator anim, Transform top, Transform bottom, Transform left, Transform right)
        {
            if (door == null)
                throw new ArgumentNullException("door");
            if (anim == null)
                throw new ArgumentNullException("anim");
            if (top == null)
                throw new ArgumentNullException("top");
            if (bottom == null)
                throw new ArgumentNullException("bottom");
            if (left == null)
                throw new ArgumentNullException("left");
            if (right == null)
                throw new ArgumentNullException("right");
            m_door = door;
            m_anim = anim;
            m_top = top;
            m_bottom = bottom;
            m_left = left;
            m_right = right;
            m_topClosedLocalPos = top.localPosition;
            m_bottomClosedLocalPos = bottom.localPosition;
            m_leftClosedLocalPos = left.localPosition;
            m_rightClosedLocalPos = right.localPosition;
            // The transition clock starts NOW, in the door's current
            // state (same as DoorPropMirrorMotion -- at setup the door
            // is CLOSED, so the fraction is 0; a settled-open door
            // starts at 1).
            m_prevAnimState = (int)door.m_anim_state;
            m_stateEnterTime = Time.time;
            m_fractionAtEntry = (m_prevAnimState == DoorPropMirror.kAnimOpen) ? 1f : 0f;
            m_lastFraction = m_fractionAtEntry;
            m_init = true;
        }

        void Update()
        {
            if (!m_init)
                return;
            try
            {
                if (m_door == null || m_top == null || m_bottom == null || m_left == null || m_right == null)
                {
                    enabled = false;
                    return;
                }
                // Dec 2 (MIRROR DESYNC): the fraction comes from the
                // state machine + the transition clock (same as
                // DoorPropMirrorMotion.Update). The Animator state
                // NAME is still read here -- but ONLY to set the
                // per-state speed; the normalizedTime is never read.
                int animState = (int)m_door.m_anim_state;
                if (animState != m_prevAnimState)
                {
                    m_stateEnterTime = Time.time;
                    m_fractionAtEntry = m_lastFraction;
                    m_prevAnimState = animState;
                }
                float elapsed = Time.time - m_stateEnterTime;
                if (elapsed < 0f)
                    elapsed = 0f;
                if (animState != DoorPropMirror.kAnimClosed && m_anim != null)
                {
                    AnimatorStateInfo st = m_anim.GetCurrentAnimatorStateInfo(0);
                    string motionName = null;
                    if (st.IsName(DoorAnimating.ANIM_OPEN))
                        motionName = DoorAnimating.ANIM_OPEN;
                    else if (st.IsName(DoorAnimating.ANIM_CLOSE))
                        motionName = DoorAnimating.ANIM_CLOSE;
                    else if (st.IsName(DoorAnimating.ANIM_CLOSE_REV))
                        motionName = DoorAnimating.ANIM_CLOSE_REV;
                    else
                    {
                        AnimatorClipInfo[] clips = m_anim.GetCurrentAnimatorClipInfo(0);
                        if (clips != null && clips.Length > 0 && clips[0].clip != null)
                            motionName = clips[0].clip.name;
                    }
                    // Per-state speed (Covert 1 only -- the Covert D
                    // doors keep their single 0.5x): while a clip is
                    // playing, the Animator runs at the speed that
                    // makes that clip D3-timed (open 0.89x, close
                    // 0.64x -- corrected Dec 2, see the file header).
                    // Covert1AnimatorSpeed returns the current speed
                    // unchanged for an unknown motion name, so a
                    // settled door is never re-timed.
                    m_anim.speed = DoorPropMirror.Covert1AnimatorSpeed(motionName, m_anim.speed);
                }
                float f = DoorPropMirror.StateFraction(animState, elapsed, m_fractionAtEntry, DoorPropMirror.kCovert1OpenDurationS, DoorPropMirror.kCovert1CloseDurationS);
                m_lastFraction = f;
                // Simultaneous split, local space: every leaf rides
                // the same fraction f from its own closed position.
                m_top.localPosition = m_topClosedLocalPos + DoorPropMirror.Covert1TopOffset(f);
                m_bottom.localPosition = m_bottomClosedLocalPos + DoorPropMirror.Covert1BottomOffset(f);
                m_left.localPosition = m_leftClosedLocalPos + DoorPropMirror.Covert1LeftOffset(f);
                m_right.localPosition = m_rightClosedLocalPos + DoorPropMirror.Covert1RightOffset(f);
            }
            catch (Exception ex)
            {
                Debug.Log(DoorPropMirror.kTag + " Covert 1 Update failed (fail open, prop frozen): " + ex.Message);
                enabled = false;
            }
        }
    }
}
