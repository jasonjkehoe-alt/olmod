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
        // Phase 2b-4 (Dec 11, 2026): every level-specific value
        // this file used to hardcode -- the three pinned door
        // positions, the Covert 1 type name + mine index, leaf
        // travels, latch travel, open/close/stay durations, leaf
        // and latch names -- now comes from the bound sidecar's
        // doors[] records (D3Sidecar.DoorRecord: pos, d3_type,
        // mine_index, kinematics). The gate is the data: a door
        // mirrors iff a mirrorable doors[] record sits at its
        // position (role door, route stock, motion slide|split,
        // leaf names present -- D3Sidecar.DoorRecord.IsMirrorable).
        // No sidecar / refused sidecar / no mirrorable record =
        // feature off: stock doors stay visible and keep all
        // gameplay (blocking/locking is the invisible stock door),
        // never a fallback to the deleted literals. The historical
        // header above records where the numbers came from; the
        // sidecar values are the precise emitted values those
        // literals rounded (contract section 6).
        //
        // What stays in code is class (a): the match tolerance,
        // the STOCK prefabs' clip timings (FACTORY1 slide clip
        // 0.5 s; ALIEN2 split effective clip times 0.667/0.644 s
        // at Animator.speed 1.0 -- prefab/controller data, asset-
        // proven Dec 2, see the header), and the DoorAnimating
        // state values. Animator speeds are DERIVED per door:
        // stock clip time / the record's open_s (or close_s), so
        // a door type with different D3 timing re-times correctly
        // with no code change. On L1 that reproduces the deleted
        // speed literals as their precise values (slide 0.5 exact;
        // split open 0.667/0.75 = 0.889 vs the 0.89 literal,
        // close 0.644/1.0 = 0.644 vs the 0.64 literal -- the
        // prop ramp uses the record durations either way, so prop
        // motion is identical; the stock close clip now ends at
        // exactly the 1.0 s CLOSING flip instead of 1.007 s).
        public const float kMatchToleranceM = 0.05f;
        public const float kSlideStockClipS = 0.5f;
        public const float kSplitOpenClipEffectiveS = 0.667f;
        public const float kSplitCloseClipEffectiveS = 0.644f;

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

        // The mirrorable sidecar door record at pos, or null
        // (no sidecar, refused sidecar, no mirrorable record
        // within tolerance, or ambiguous -- two mirrorable
        // records within tolerance; the caller logs ambiguity).
        // This is the ONLY gate: role/motion/route/leaf-names
        // from the record (IsMirrorable), position from the
        // record -- never a pinned L1 position or room number.
        internal static D3Sidecar.DoorRecord MatchMirrorDoor(
            D3Sidecar.SidecarData data, Vector3 pos, out bool ambiguous)
        {
            ambiguous = false;
            if (data == null)
                return null;
            return data.MatchDoor(pos, kMatchToleranceM, out ambiguous);
        }

        // True iff pos is a prop door the mirror should set up:
        // a mirrorable doors[] record sits there. The door-skin
        // Postfix hands a door to the mirror iff this is true
        // (or IsCovert1PropDoor below), so every mirrorable door
        // with a prop gets mirrored and every other door is
        // never touched. Sidecar absent/refused = false for
        // every door (feature off, stock doors visible).
        internal static bool IsPropDoor(Vector3 pos)
        {
            bool ambiguous;
            return MatchMirrorDoor(D3Sidecar.Get(), pos,
                out ambiguous) != null;
        }

        // Type-keyed handoff gate (name retained for the
        // door-skin caller): true iff this level's bound sidecar
        // carries a mirrorable door of this D3 type. It no
        // longer compares against a hardcoded type name -- the
        // type must exist as mirrorable data in the sidecar --
        // and TrySetupForDoor still matches the individual door
        // to its record by position before mirroring, so a door
        // of a mirrorable type with no record at its position
        // fails open there. Sidecar absent/refused = false.
        internal static bool IsCovert1PropDoor(string d3Type)
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            return data != null && data.HasMirrorableDoorType(d3Type);
        }

        // Log label for a door position, from its sidecar record
        // ("<d3_type> portal <n>"), or "prop door" when no
        // mirrorable record matches (e.g. a stock-only door whose
        // lights are being disabled).
        internal static string DoorLabel(Vector3 pos)
        {
            bool ambiguous;
            D3Sidecar.DoorRecord rec = MatchMirrorDoor(
                D3Sidecar.Get(), pos, out ambiguous);
            if (rec == null)
                return "prop door";
            string label = string.IsNullOrEmpty(rec.D3Type)
                ? "door" : rec.D3Type;
            if (rec.Portal >= 0)
                label += " portal " + rec.Portal;
            return label;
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
        internal static int FindLeafIndex(IList<string> childNames,
            string leafName)
        {
            if (childNames == null || childNames.Count == 0)
                return -1;
            if (!string.IsNullOrEmpty(leafName))
            {
                for (int i = 0; i < childNames.Count; i++)
                {
                    string n = childNames[i];
                    if (!string.IsNullOrEmpty(n) &&
                        n.IndexOf(leafName, StringComparison.OrdinalIgnoreCase) >= 0)
                        return i;
                }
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
        // Hatch slab panel offset at fraction f (pure, harness-
        // driven): PANI travel in model space, simultaneous.
        internal static Vector3 SlabPanelOffset(float f, Vector3 travel)
        {
            if (f < 0f) f = 0f;
            if (f > 1f) f = 1f;
            return travel * f;
        }

        // Stock leaf colliders release only near full open, so a
        // closing hatch blocks before the visual slab seals
        // (pure, harness-driven; hysteresis in the motion).
        internal static bool SlabLeafCollidersOff(float f)
        {
            return f >= 0.95f;
        }

        internal static bool ShouldRehideLight(bool isEnabled, float intensity)
        {
            return isEnabled || intensity != 0f;
        }

        // Leaf-local slide for a fraction: +X in the leaf's local frame
        // (the .oof frame -- see the file header).
        internal static Vector3 LeafOffset(float fraction,
            float travelM)
        {
            return Vector3.right * travelM * fraction;
        }

        // Index of the covdlock latch among a carrier's direct-child
        // names, or -1. The latch is named after the .oof submodel
        // covdlock (case-insensitive contains -- covers a "moving_"
        // prefix the same way the leaf lookup does). A missing latch
        // returns -1: fail-safe, the leaf mirror still works.
        internal static int FindLatchIndex(IList<string> childNames,
            string latchName)
        {
            if (childNames == null || childNames.Count == 0 ||
                string.IsNullOrEmpty(latchName))
                return -1;
            for (int i = 0; i < childNames.Count; i++)
            {
                string n = childNames[i];
                if (!string.IsNullOrEmpty(n) &&
                    n.IndexOf(latchName, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            return -1;
        }

        // Latch slide for a fraction: +X, 3.97 m at full open
        // (3.54 m inherited from the leaf + 0.43 m of its own --
        // covdlock's .oof parent is COB_DOOR, see LATCH2 above).
        // Same fraction as the leaf, so the two can never desync.
        internal static Vector3 LatchOffset(float fraction,
            float latchTravelTotalM)
        {
            return Vector3.right * latchTravelTotalM * fraction;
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

        // Indices of the four moving split leaves among a
        // carrier's direct-child names (top/left/right/bottom,
        // names from the door record's leaf_names), or false.
        // ALL FOUR must be present -- a partial set is a
        // fail-open, never a half mirror. The center leaf is
        // deliberately NOT looked up here: it is nested under
        // the top leaf in the prop and rides it for free, so it
        // is never moved independently.
        internal static bool FindSplitLeafIndices(
            IList<string> childNames, string topName,
            string leftName, string rightName, string bottomName,
            out int top, out int left, out int right, out int bottom)
        {
            top = -1;
            left = -1;
            right = -1;
            bottom = -1;
            if (childNames == null || childNames.Count == 0)
                return false;
            top = FindNameIndex(childNames, topName);
            left = FindNameIndex(childNames, leftName);
            right = FindNameIndex(childNames, rightName);
            bottom = FindNameIndex(childNames, bottomName);
            return top >= 0 && left >= 0 && right >= 0 && bottom >= 0;
        }

        // Split leaf-local slides for a fraction, all in the
        // leaf's LOCAL space (the .oof frame -- see the file
        // header). Travels come from the door record's
        // kinematics. Simultaneous split: all four ride the
        // SAME fraction f.
        internal static Vector3 SplitTopOffset(float fraction,
            float travelM)
        {
            return Vector3.up * travelM * fraction;
        }

        internal static Vector3 SplitBottomOffset(float fraction,
            float travelM)
        {
            return Vector3.down * travelM * fraction;
        }

        internal static Vector3 SplitLeftOffset(float fraction,
            float travelM)
        {
            return Vector3.left * travelM * fraction;
        }

        internal static Vector3 SplitRightOffset(float fraction,
            float travelM)
        {
            return Vector3.right * travelM * fraction;
        }

        // Per-state Animator speed for a split door: opening ->
        // openSpeed, closing -> closeSpeed (both derived at
        // setup from the stock effective clip times and the
        // record's open_s/close_s). Any other motion name
        // (settled OPEN/CLOSED, unknown) returns currentSpeed
        // unchanged -- the speed is only ever set while a clip
        // is actually playing, so a settled door is never
        // re-timed. "door_close_rev" is a closing state (the
        // close clip played backwards), so it takes the close
        // speed like "door_close".
        internal static float SplitAnimatorSpeed(string motionName,
            float currentSpeed, float openSpeed, float closeSpeed)
        {
            if (!string.IsNullOrEmpty(motionName))
            {
                if (motionName.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0)
                    return closeSpeed;
                if (motionName.IndexOf("open", StringComparison.OrdinalIgnoreCase) >= 0)
                    return openSpeed;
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

        // Iris panel pose at fraction f (Dec 22 2026 Covert H):
        // outer panels translate travel*f in carrier local space;
        // inner panels rotate rotateDeg*f about local Z at pivot.
        internal static Vector3 IrisPanelOffset(float f, Vector3 travel)
        {
            float c = f < 0f ? 0f : (f > 1f ? 1f : f);
            return travel * c;
        }
        internal static float IrisPanelAngle(float f, float rotateDeg)
        {
            float c = f < 0f ? 0f : (f > 1f ? 1f : f);
            return rotateDeg * c;
        }
        // OM2 stock clip (table stock_open_s) for iris speed derive.
        internal const float kIrisStockClipS = 0.967f;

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

            Vector3 doorPos = doorRoot.transform.position;

            // Phase 2b-4: the sidecar record is the gate. No
            // sidecar / refused sidecar / no mirrorable record at
            // this door = feature off for this door: the stock
            // door stays visible and keeps all gameplay
            // (blocking/locking is the stock door), exactly the
            // fail-open shape a missing prop always had. There is
            // no fallback to the deleted position literals.
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
            {
                Debug.Log(kTag + " no bound sidecar; prop-door mirror OFF at " + doorPos + " -- stock door left visible: no hide, no mirror.");
                return false;
            }
            bool ambiguous;
            D3Sidecar.DoorRecord rec = MatchMirrorDoor(data, doorPos,
                out ambiguous);
            if (rec == null)
            {
                Debug.Log(kTag + " no mirrorable doors[] record at " + doorPos + (ambiguous ? " (ambiguous: two mirrorable records within tolerance)" : "") + " -- stock door left visible: no hide, no mirror.");
                return false;
            }
            string label = DoorLabel(doorPos);

            // Dispatch on the record's motion kind; the prop
            // lookup then verifies the prop's leaf shape against
            // the record's leaf names, so a prop that does not
            // match its record fails open instead of mirroring
            // the wrong leaves.
            if (rec.MotionKind == "iris")
            {
                Transform iCarrier;
                Transform[] iPanels;
                if (!FindPropIris(doorPos, rec, out iCarrier, out iPanels))
                {
                    Debug.Log(kTag + " iris prop NOT found at " + doorPos + " (" + label + " -- no prop with " + rec.IrisPanels.Count + " panels) -- stock door left visible: no hide, no mirror.");
                    return false;
                }
                return SetupIrisDoor(door, doorRoot, label, doorPos, rec, iCarrier, iPanels);
            }
            // Hatch slab (Dec 22 2026): checked BEFORE the split
            // dispatch -- a hatch Industrial 6 record is
            // motion_kind split with only left/right leaf names,
            // so FindPropSplit would fail it open. The slab
            // fields (hatch_slab + slab_panels, converter-gated
            // on door-plane orientation) are the dispatch key.
            if (rec.HatchSlab && rec.SlabPanels != null &&
                rec.SlabPanels.Count > 0)
            {
                Transform sCarrier;
                List<Transform> sPanels;
                string sRule;
                if (!FindPropSlab(doorPos, rec, out sCarrier,
                        out sPanels, out sRule))
                {
                    Debug.Log(kTag + " hatch slab prop NOT found at " + doorPos + " (" + label + " -- no " + rec.PropMirrorModel + " prop with panels '" + rec.SlabPanels[0].Name + "'...) -- stock door left visible: no hide, no mirror.");
                    return false;
                }
                return SetupSlabDoor(door, doorRoot, label, doorPos,
                    rec, sCarrier, sPanels, sRule);
            }
            if (rec.MotionKind == "split")
            {
                Transform cCarrier;
                Transform cTop;
                Transform cBottom;
                Transform cLeft;
                Transform cRight;
                Transform cCenter;
                string cRule;
                if (!FindPropSplit(doorPos, rec, out cCarrier, out cTop,
                        out cBottom, out cLeft, out cRight, out cCenter,
                        out cRule))
                {
                    Debug.Log(kTag + " split prop NOT found at " + doorPos + " (" + label + " -- no prop with leaves '" + rec.TopLeafName + "'/'" + rec.LeftLeafName + "'/'" + rec.RightLeafName + "'/'" + rec.BottomLeafName + "') -- stock door left visible: no hide, no mirror.");
                    return false;
                }
                return SetupSplitDoor(door, doorRoot, label, doorPos,
                    rec, cCarrier, cTop, cBottom, cLeft, cRight,
                    cCenter, cRule);
            }

            Transform carrier;
            Transform leaf;
            Transform latch;
            string rule;
            if (!FindProp(doorPos, rec, out carrier, out leaf,
                    out latch, out rule))
            {
                Debug.Log(kTag + " prop NOT found at " + doorPos + " (" + label + " -- no prop with leaf '" + rec.LeafName + "') -- stock door left visible: no hide, no mirror.");
                return false;
            }
            return SetupSlideDoor(door, doorRoot, label, doorPos, rec,
                carrier, leaf, latch, rule);
        }

        // Hide + mirror ONE slide prop door (the prop was already
        // found at this door's position). Atomic: the stock door
        // is hidden only now that the prop exists; a failure
        // rolls the stock door back to exactly how the skin loop
        // left it. Animator speed is derived: stock clip time /
        // the record's open_s (L1: 0.5 / 1.0 = 0.5, the deleted
        // literal exactly).
        internal static bool SetupSlideDoor(DoorBase door, GameObject doorRoot, string label, Vector3 doorPos, D3Sidecar.DoorRecord rec, Transform carrier, Transform leaf, Transform latch, string rule)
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

            float animatorSpeed = AnimatorSpeedFor(kSlideStockClipS,
                rec.OpenS);
            float latchTravelTotal = rec.TravelM + rec.LatchTravelM;
            Renderer[] hidden = null;
            Light[] lightsOff = null;
            float oldSpeed = -1f;
            HiddenDoorEntry entry = null;
            bool entryCreated = false;
            try
            {
                hidden = HideDoorRenderers(doorRoot);
                lightsOff = HideDoorLights(doorRoot, doorAnim);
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
                anim.speed = animatorSpeed;

                if (carrier.gameObject.GetComponent<SlideDoorPropMirrorMotion>() != null)
                {
                    Debug.Log(kTag + " mirror already attached to the prop carrier; keeping the existing one.");
                }
                else
                {
                    SlideDoorPropMirrorMotion motion = carrier.gameObject.AddComponent<SlideDoorPropMirrorMotion>();
                    motion.Init(doorAnim, leaf, latch, rec.OpenS,
                        rec.CloseS, rec.TravelM, latchTravelTotal);
                }
            }
            catch (Exception ex)
            {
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
                latchNote = "latch '" + latch.name + "' slide +X " + latchTravelTotal + " m (" + rec.TravelM + " leaf + " + rec.LatchTravelM + " own)";
            else
                latchNote = "latch NOT found -- leaf mirror only";

            int lightCount = 0;
            try
            {
                Light[] lights = doorRoot.GetComponentsInChildren<Light>(true);
                lightCount = (lights != null) ? lights.Length : 0;
            }
            catch (Exception) { }
            Debug.Log(kTag + " " + label + " " + doorPos + ": prop found (leaf '" + leaf.name + "' via " + rule + "), " + hidden.Length + " renderers hidden (_automap kept), stock Animator speed " + oldSpeed + " -> " + animatorSpeed + " (" + kSlideStockClipS + " s clip -> " + rec.OpenS + " s open / " + rec.CloseS + " s close, sidecar kinematics), slide +X " + rec.TravelM + " m, " + latchNote + ", stay " + rec.StayS + " s, lights on door: " + lightCount + " (disabled -- D3 doors carry no lights).");
            return true;
        }

        // Hide + mirror ONE split prop door (the prop was
        // already found at this door's position by FindPropSplit).
        // Same atomicity as the slide setup. Per-state Animator
        // speeds are derived: stock effective clip time / the
        // record's open_s (or close_s) -- L1: 0.667/0.75 = 0.889
        // opening, 0.644/1.0 = 0.644 closing, the precise values
        // the deleted 0.89/0.64 literals rounded. The Animator
        // starts at the open speed (the door is closed at setup,
        // so its first motion is an open); the motion component
        // then sets the speed per state every frame. Slide doors
        // keep their single derived speed -- per-state speed is
        // never applied to them.
        internal static bool SetupSplitDoor(DoorBase door, GameObject doorRoot, string label, Vector3 doorPos, D3Sidecar.DoorRecord rec, Transform carrier, Transform top, Transform bottom, Transform left, Transform right, Transform centerNested, string rule)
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

            float openSpeed = AnimatorSpeedFor(
                kSplitOpenClipEffectiveS, rec.OpenS);
            float closeSpeed = AnimatorSpeedFor(
                kSplitCloseClipEffectiveS, rec.CloseS);
            Renderer[] hidden = null;
            Light[] lightsOff = null;
            float oldSpeed = -1f;
            HiddenDoorEntry entry = null;
            bool entryCreated = false;
            try
            {
                hidden = HideDoorRenderers(doorRoot);
                lightsOff = HideDoorLights(doorRoot, doorAnim);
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
                anim.speed = openSpeed;

                if (carrier.gameObject.GetComponent<SplitDoorPropMirrorMotion>() != null)
                {
                    Debug.Log(kTag + " split mirror already attached to the prop carrier; keeping the existing one.");
                }
                else
                {
                    SplitDoorPropMirrorMotion motion = carrier.gameObject.AddComponent<SplitDoorPropMirrorMotion>();
                    motion.Init(doorAnim, anim, top, bottom, left,
                        right, rec.OpenS, rec.CloseS, rec.TravelUp,
                        rec.TravelDown, rec.TravelLeft,
                        rec.TravelRight, openSpeed, closeSpeed);
                }
            }
            catch (Exception ex)
            {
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
                Debug.Log(kTag + " split setup failed (fail open, stock door restored): " + ex.Message);
                return false;
            }

            string centerNote;
            if (centerNested != null)
                centerNote = "center leaf '" + centerNested.name + "' nested under top leaf -- rides free (never moved independently)";
            else
                centerNote = "center leaf NOT found nested under top leaf (prop may predate nesting) -- leaves mirror without it";

            int trackedLights = (entry != null && entry.lights != null) ? entry.lights.Length : 0;
            Debug.Log(kTag + " " + label + " " + doorPos + ": prop found (mine " + rec.MineIndex + " " + (rec.D3Model ?? "split") + " leaves '" + top.name + "'/'" + left.name + "'/'" + right.name + "'/'" + bottom.name + "' via " + rule + "), " + hidden.Length + " renderers hidden (_automap kept), stock Animator speed " + oldSpeed + " -> " + openSpeed + " opening / " + closeSpeed + " closing (per-state: " + kSplitOpenClipEffectiveS + " s effective open clip @ " + openSpeed + "x -> " + rec.OpenS + " s open, " + kSplitCloseClipEffectiveS + " s effective close clip @ " + closeSpeed + "x -> " + rec.CloseS + " s close, sidecar kinematics), split +Y " + rec.TravelUp + " / -Y " + rec.TravelDown + " / -X " + rec.TravelLeft + " / +X " + rec.TravelRight + " m (simultaneous, same fraction), " + centerNote + ", stay " + rec.StayS + " s, trackedLights=" + trackedLights + " (disabled -- D3 doors carry no lights).");
            return true;
        }


        // Find iris prop: carrier at doorPos (not door-side) whose
        // direct children include every panel name in the record.
        private static bool FindPropIris(Vector3 targetPos,
            D3Sidecar.DoorRecord rec, out Transform carrier,
            out Transform[] panels)
        {
            carrier = null; panels = null;
            Transform[] all;
            try { all = UnityEngine.Object.FindObjectsOfType<Transform>(); }
            catch (Exception ex)
            {
                Debug.Log(kTag + " iris prop search failed (fail open): " + ex.Message);
                return false;
            }
            if (all == null) return false;
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || !IsWithinTolerance(t.position, targetPos))
                    continue;
                if (IsDoorSide(t)) continue;
                Transform[] found = new Transform[rec.IrisPanels.Count];
                bool ok = true;
                for (int pi = 0; pi < rec.IrisPanels.Count; pi++)
                {
                    found[pi] = FindChildByName(t, rec.IrisPanels[pi].Name);
                    if (found[pi] == null) { ok = false; break; }
                }
                if (!ok) continue;
                carrier = t; panels = found; return true;
            }
            return false;
        }

        // Hide + mirror ONE iris prop door (Dec 22 2026 Covert H).
        // Same atomicity/per-state speed shape as split; OM2 clip
        // 0.967 s stretched to D3 open/close.
        internal static bool SetupIrisDoor(DoorBase door,
            GameObject doorRoot, string label, Vector3 doorPos,
            D3Sidecar.DoorRecord rec, Transform carrier,
            Transform[] panels)
        {
            DoorAnimating doorAnim = door as DoorAnimating;
            if (doorAnim == null) return false;
            Animator anim = door.GetComponent<Animator>();
            if (anim == null) return false;
            float openSpeed = AnimatorSpeedFor(kIrisStockClipS, rec.OpenS);
            float closeSpeed = AnimatorSpeedFor(kIrisStockClipS, rec.CloseS);
            Renderer[] hidden = null; Light[] lightsOff = null;
            float oldSpeed = -1f; HiddenDoorEntry entry = null;
            bool entryCreated = false;
            try
            {
                hidden = HideDoorRenderers(doorRoot);
                lightsOff = HideDoorLights(doorRoot, doorAnim);
                entry = FindEntryFor(door);
                if (entry == null)
                {
                    entry = new HiddenDoorEntry(); entry.door = door;
                    entryCreated = true;
                }
                if (hidden != null && hidden.Length > 0)
                    entry.renderers = hidden;
                if (lightsOff != null && lightsOff.Length > 0)
                    entry.lights = lightsOff;
                entry.label = label; entry.rehideLogged = false;
                if (entryCreated) s_hiddenDoors.Add(entry);
                oldSpeed = anim.speed; anim.speed = openSpeed;
                if (carrier.gameObject.GetComponent<IrisDoorPropMirrorMotion>() == null)
                {
                    IrisDoorPropMirrorMotion motion =
                        carrier.gameObject.AddComponent<IrisDoorPropMirrorMotion>();
                    motion.Init(doorAnim, anim, panels, rec,
                        openSpeed, closeSpeed);
                }
            }
            catch (Exception ex)
            {
                if (hidden != null)
                    for (int i = 0; i < hidden.Length; i++)
                        try { if (hidden[i] != null) hidden[i].enabled = true; } catch { }
                if (lightsOff != null && entryCreated)
                    for (int i = 0; i < lightsOff.Length; i++)
                        try { if (lightsOff[i] != null) lightsOff[i].enabled = true; } catch { }
                if (entryCreated) RemoveEntryFor(door);
                Debug.Log(kTag + " iris setup failed (fail open, stock door restored): " + ex.Message);
                return false;
            }
            int trackedLights = (entry != null && entry.lights != null) ? entry.lights.Length : 0;
            Debug.Log(kTag + " " + label + " " + doorPos + ": iris prop found (mine " + rec.MineIndex + " " + panels.Length + " panels), " + hidden.Length + " renderers hidden (_automap kept), stock Animator speed " + oldSpeed + " -> " + openSpeed + " opening / " + closeSpeed + " closing, stay " + rec.StayS + " s, trackedLights=" + trackedLights + " (disabled -- D3 doors carry no lights).");
            return true;
        }

        // Find the hatch slab prop (carrier + named panels) by
        // the contract: carrier at the door's own position
        // (0.05 m tolerance), panels are direct children whose
        // names match slab_panels exactly. Door-side candidates
        // excluded. Any missing panel fails the whole lookup
        // (fail-open: stock door stays visible).
        private static bool FindPropSlab(Vector3 targetPos, D3Sidecar.DoorRecord rec, out Transform carrier, out List<Transform> panels, out string rule)
        {
            carrier = null;
            panels = null;
            rule = null;
            Transform[] all;
            try
            {
                all = UnityEngine.Object.FindObjectsOfType<Transform>();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " hatch slab prop search failed (fail open): " + ex.Message);
                return false;
            }
            if (all == null)
                return false;
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || t.childCount == 0)
                    continue;
                if (!IsWithinTolerance(t.position, targetPos))
                    continue;
                if (IsDoorSide(t))
                    continue;
                List<Transform> found = new List<Transform>();
                bool ok = true;
                for (int q = 0; q < rec.SlabPanels.Count; q++)
                {
                    Transform panel = null;
                    for (int k = 0; k < t.childCount; k++)
                    {
                        Transform ch = t.GetChild(k);
                        if (ch != null && string.Equals(ch.name,
                                rec.SlabPanels[q].Name,
                                StringComparison.Ordinal))
                        {
                            panel = ch;
                            break;
                        }
                    }
                    if (panel == null)
                    {
                        ok = false;
                        break;
                    }
                    found.Add(panel);
                }
                if (!ok)
                    continue;
                carrier = t;
                panels = found;
                rule = "carrier '" + t.name + "' panels exact-name";
                return true;
            }
            return false;
        }

        // Hide + mirror ONE hatch slab door. Same atomicity as
        // slide/split. Differences: stock frame renderers stay
        // visible (rim seal), stock leaf colliders are handed
        // to the motion (released near full open so the ship
        // path through the hatch is the D3 slab's, not the
        // rolled stock leaves'), panels ride PANI travel in
        // model space on the shared state-fraction clock.
        internal static bool SetupSlabDoor(DoorBase door, GameObject doorRoot, string label, Vector3 doorPos, D3Sidecar.DoorRecord rec, Transform carrier, List<Transform> panels, string rule)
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
            float openSpeed = AnimatorSpeedFor(
                kSplitOpenClipEffectiveS, rec.OpenS);
            float closeSpeed = AnimatorSpeedFor(
                kSplitCloseClipEffectiveS, rec.CloseS);
            Renderer[] hidden = null;
            Light[] lightsOff = null;
            float oldSpeed = -1f;
            HiddenDoorEntry entry = null;
            bool entryCreated = false;
            List<Collider> leafColliders = new List<Collider>();
            try
            {
                hidden = HideDoorRenderers(doorRoot, true);
                lightsOff = HideDoorLights(doorRoot, doorAnim);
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
                // Leaf colliders = colliders on the GOs whose
                // renderers just hid (frame colliders stay).
                if (hidden != null)
                {
                    for (int i = 0; i < hidden.Length; i++)
                    {
                        if (hidden[i] == null ||
                            hidden[i].gameObject == null)
                            continue;
                        Collider[] cols = hidden[i].gameObject
                            .GetComponents<Collider>();
                        if (cols != null)
                            leafColliders.AddRange(cols);
                    }
                }
                oldSpeed = anim.speed;
                anim.speed = openSpeed;
                if (carrier.gameObject.GetComponent<SlabDoorPropMirrorMotion>() != null)
                {
                    Debug.Log(kTag + " hatch slab mirror already attached to the prop carrier; keeping the existing one.");
                }
                else
                {
                    SlabDoorPropMirrorMotion motion = carrier.gameObject.AddComponent<SlabDoorPropMirrorMotion>();
                    List<Vector3> travels = new List<Vector3>();
                    for (int q = 0; q < rec.SlabPanels.Count; q++)
                        travels.Add(rec.SlabPanels[q].Travel);
                    motion.Init(doorAnim, anim, panels, travels,
                        leafColliders, rec.OpenS, rec.CloseS,
                        openSpeed, closeSpeed);
                }
            }
            catch (Exception ex)
            {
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
                Debug.Log(kTag + " hatch slab setup failed (fail open, stock door restored): " + ex.Message);
                return false;
            }
            string panelNote = "";
            for (int q = 0; q < rec.SlabPanels.Count; q++)
                panelNote += (q > 0 ? ", " : "") +
                    rec.SlabPanels[q].Name + " travel " +
                    rec.SlabPanels[q].Travel;
            Debug.Log(kTag + " " + label + " " + doorPos + ": HATCH SLAB prop found (mine " + rec.MineIndex + " " + rec.PropMirrorModel + " via " + rule + "), " + hidden.Length + " stock leaf renderers hidden (frame + _automap kept), " + leafColliders.Count + " stock leaf colliders gated near full open, stock Animator speed " + oldSpeed + " -> " + openSpeed + " opening / " + closeSpeed + " closing (per-state, sidecar kinematics), panels " + panelNote + " (model space, simultaneous fraction), stay " + rec.StayS + " s, lights disabled " + (lightsOff != null ? lightsOff.Length : 0) + " (D3 doors carry no lights).");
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
        private static bool FindPropSplit(Vector3 targetPos, D3Sidecar.DoorRecord rec, out Transform carrier, out Transform top, out Transform bottom, out Transform left, out Transform right, out Transform centerNested, out string rule)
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
                Debug.Log(kTag + " split prop search failed (fail open): " + ex.Message);
                return false;
            }
            if (all == null)
                return false;

            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || string.IsNullOrEmpty(t.name))
                    continue;
                if (t.name.IndexOf(rec.TopLeafName, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                Transform c = t.parent;
                if (c == null)
                    continue;
                if (!IsWithinTolerance(c.position, targetPos))
                    continue;
                if (IsDoorSide(c))
                    continue;
                Transform l = FindChildByName(c, rec.LeftLeafName);
                Transform r = FindChildByName(c, rec.RightLeafName);
                Transform b = FindChildByName(c, rec.BottomLeafName);
                if (l == null || r == null || b == null)
                    continue;
                carrier = c;
                top = t;
                left = l;
                right = r;
                bottom = b;
                centerNested = FindChildByName(t, rec.CenterLeafName);
                rule = "name contains " + rec.TopLeafName;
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
                if (!FindSplitLeafIndices(names, rec.TopLeafName, rec.LeftLeafName, rec.RightLeafName, rec.BottomLeafName, out topIdx, out leftIdx, out rightIdx, out bottomIdx))
                    continue;
                carrier = t;
                top = children[topIdx];
                left = children[leftIdx];
                right = children[rightIdx];
                bottom = children[bottomIdx];
                centerNested = FindChildByName(top, rec.CenterLeafName);
                rule = "fallback (children '" + names[topIdx] + "'/'" + names[leftIdx] + "'/'" + names[rightIdx] + "'/'" + names[bottomIdx] + "')";
                return true;
            }
            return false;
        }

        // Drop any registry entry for this door (re-setup safety --
        // a door is never registered twice).
        internal static void RemoveEntryFor(DoorBase door)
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

        private static bool FindProp(Vector3 targetPos, D3Sidecar.DoorRecord rec, out Transform carrier, out Transform leaf, out Transform latch, out string rule)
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
                if (t.name.IndexOf(rec.LeafName, StringComparison.OrdinalIgnoreCase) < 0)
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
                latch = FindChildByName(c, rec.LatchName);
                rule = "name contains " + rec.LeafName;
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
                int idx = FindLeafIndex(names, rec.LeafName);
                if (idx < 0 || idx >= children.Count)
                    continue;
                carrier = t;
                leaf = children[idx];
                int latchIdx = FindLatchIndex(names, rec.LatchName);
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
        internal static Renderer[] HideDoorRenderers(GameObject root)
        {
            return HideDoorRenderers(root, false);
        }

        // keepFrameRenderers (hatch slab, Dec 22 2026): the real
        // D3 slab (3.86 m) is narrower than the portal (4.27 m);
        // keeping the stock frame ring seals the rim gap in the
        // shaft wall. Leaf/panel renderers still hide.
        private static Renderer[] HideDoorRenderers(GameObject root, bool keepFrameRenderers)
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
                    if (keepFrameRenderers && r.gameObject != null &&
                        r.gameObject.name != null &&
                        r.gameObject.name.IndexOf("frame", StringComparison.OrdinalIgnoreCase) >= 0)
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
        internal static Light[] HideDoorLights(GameObject root, DoorAnimating door)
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
    public class SlideDoorPropMirrorMotion : MonoBehaviour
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
        // Sidecar kinematics for this door (Phase 2b-4).
        private float m_openS;
        private float m_closeS;
        private float m_travelM;
        private float m_latchTravelTotalM;

        public void Init(DoorAnimating door, Transform leaf, Transform latch, float openS, float closeS, float travelM, float latchTravelTotalM)
        {
            if (door == null)
                throw new ArgumentNullException("door");
            if (leaf == null)
                throw new ArgumentNullException("leaf");
            m_door = door;
            m_leaf = leaf;
            m_openS = openS;
            m_closeS = closeS;
            m_travelM = travelM;
            m_latchTravelTotalM = latchTravelTotalM;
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
                float f = DoorPropMirror.StateFraction(animState, elapsed, m_fractionAtEntry, m_openS, m_closeS);
                m_lastFraction = f;
                m_leaf.localPosition = m_closedLocalPos + DoorPropMirror.LeafOffset(f, m_travelM);
                // The latch rides the leaf, same fraction,
                // 3.97 m at full open (3.54 leaf + 0.43 own, D3). A missing or destroyed
                // latch never freezes the leaf: it is skipped and
                // forgotten, and the leaf keeps mirroring.
                if (m_latch != null)
                {
                    try { m_latch.localPosition = m_latchClosedLocalPos + DoorPropMirror.LatchOffset(f, m_latchTravelTotalM); }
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
    public class SplitDoorPropMirrorMotion : MonoBehaviour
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
        // Sidecar kinematics for this door (Phase 2b-4).
        private float m_openS;
        private float m_closeS;
        private float m_travelUpM;
        private float m_travelDownM;
        private float m_travelLeftM;
        private float m_travelRightM;
        private float m_openSpeed;
        private float m_closeSpeed;

        internal void Init(DoorAnimating door, Animator anim, Transform top, Transform bottom, Transform left, Transform right, float openS, float closeS, float travelUpM, float travelDownM, float travelLeftM, float travelRightM, float openSpeed, float closeSpeed)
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
            m_openS = openS;
            m_closeS = closeS;
            m_travelUpM = travelUpM;
            m_travelDownM = travelDownM;
            m_travelLeftM = travelLeftM;
            m_travelRightM = travelRightM;
            m_openSpeed = openSpeed;
            m_closeSpeed = closeSpeed;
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
                    m_anim.speed = DoorPropMirror.SplitAnimatorSpeed(motionName, m_anim.speed, m_openSpeed, m_closeSpeed);
                }
                float f = DoorPropMirror.StateFraction(animState, elapsed, m_fractionAtEntry, m_openS, m_closeS);
                m_lastFraction = f;
                // Simultaneous split, local space: every leaf rides
                // the same fraction f from its own closed position.
                m_top.localPosition = m_topClosedLocalPos + DoorPropMirror.SplitTopOffset(f, m_travelUpM);
                m_bottom.localPosition = m_bottomClosedLocalPos + DoorPropMirror.SplitBottomOffset(f, m_travelDownM);
                m_left.localPosition = m_leftClosedLocalPos + DoorPropMirror.SplitLeftOffset(f, m_travelLeftM);
                m_right.localPosition = m_rightClosedLocalPos + DoorPropMirror.SplitRightOffset(f, m_travelRightM);
            }
            catch (Exception ex)
            {
                Debug.Log(DoorPropMirror.kTag + " split Update failed (fail open, prop frozen): " + ex.Message);
                enabled = false;
            }
        }
    }

    // Per-frame iris prop animator (Dec 22 2026 Covert H): outer
    // panels PANI travel*f, inner panels RANI rotate*f about local
    // Z at pivot, same state-driven fraction as slide/split.
    public class IrisDoorPropMirrorMotion : MonoBehaviour
    {
        private DoorAnimating m_door;
        private Animator m_anim;
        private Transform[] m_panels;
        private Vector3[] m_closedPos;
        private Quaternion[] m_closedRot;
        private Vector3[] m_travel;
        private float[] m_rotateDeg;
        private float m_openS, m_closeS, m_openSpeed, m_closeSpeed;
        private float m_lastFraction;
        private bool m_init;
        private int m_prevAnimState;
        private float m_stateEnterTime;
        private float m_fractionAtEntry;

        internal void Init(DoorAnimating door, Animator anim,
            Transform[] panels, D3Sidecar.DoorRecord rec,
            float openSpeed, float closeSpeed)
        {
            if (door == null) throw new ArgumentNullException("door");
            if (panels == null) throw new ArgumentNullException("panels");
            m_door = door; m_anim = anim; m_panels = panels;
            m_openS = rec.OpenS; m_closeS = rec.CloseS;
            m_openSpeed = openSpeed; m_closeSpeed = closeSpeed;
            int n = panels.Length;
            m_closedPos = new Vector3[n]; m_closedRot = new Quaternion[n];
            m_travel = new Vector3[n]; m_rotateDeg = new float[n];
            for (int i = 0; i < n; i++)
            {
                m_closedPos[i] = panels[i].localPosition;
                m_closedRot[i] = panels[i].localRotation;
                m_travel[i] = rec.IrisPanels[i].HasTravel
                    ? rec.IrisPanels[i].Travel : Vector3.zero;
                m_rotateDeg[i] = rec.IrisPanels[i].RotateDeg;
            }
            m_prevAnimState = (int)door.m_anim_state;
            m_stateEnterTime = Time.time;
            m_fractionAtEntry = (m_prevAnimState == DoorPropMirror.kAnimOpen) ? 1f : 0f;
            m_lastFraction = m_fractionAtEntry;
            m_init = true;
        }

        void Update()
        {
            if (!m_init) return;
            try
            {
                if (m_door == null) { enabled = false; return; }
                int animState = (int)m_door.m_anim_state;
                if (animState != m_prevAnimState)
                {
                    m_stateEnterTime = Time.time;
                    m_fractionAtEntry = m_lastFraction;
                    m_prevAnimState = animState;
                }
                float elapsed = Time.time - m_stateEnterTime;
                if (elapsed < 0f) elapsed = 0f;
                if (animState != DoorPropMirror.kAnimClosed && m_anim != null)
                {
                    AnimatorStateInfo st = m_anim.GetCurrentAnimatorStateInfo(0);
                    string motionName = null;
                    if (st.IsName(DoorAnimating.ANIM_OPEN)) motionName = DoorAnimating.ANIM_OPEN;
                    else if (st.IsName(DoorAnimating.ANIM_CLOSE)) motionName = DoorAnimating.ANIM_CLOSE;
                    else if (st.IsName(DoorAnimating.ANIM_CLOSE_REV)) motionName = DoorAnimating.ANIM_CLOSE_REV;
                    else
                    {
                        AnimatorClipInfo[] clips = m_anim.GetCurrentAnimatorClipInfo(0);
                        if (clips != null && clips.Length > 0 && clips[0].clip != null)
                            motionName = clips[0].clip.name;
                    }
                    m_anim.speed = DoorPropMirror.SplitAnimatorSpeed(motionName, m_anim.speed, m_openSpeed, m_closeSpeed);
                }
                float f = DoorPropMirror.StateFraction(animState, elapsed, m_fractionAtEntry, m_openS, m_closeS);
                m_lastFraction = f;
                for (int i = 0; i < m_panels.Length; i++)
                {
                    if (m_panels[i] == null) continue;
                    m_panels[i].localPosition = m_closedPos[i] +
                        DoorPropMirror.IrisPanelOffset(f, m_travel[i]);
                    if (m_rotateDeg[i] != 0f)
                        m_panels[i].localRotation = m_closedRot[i] *
                            Quaternion.AngleAxis(
                                DoorPropMirror.IrisPanelAngle(f, m_rotateDeg[i]),
                                Vector3.forward);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(DoorPropMirror.kTag + " iris Update failed (fail open, prop frozen): " + ex.Message);
                enabled = false;
            }
        }
    }
    // Hatch slab mirror motion (Dec 22 2026, Jason L3 room 44
    // floor hatch): N named panels ride PANI travel in model
    // space on the shared state-fraction clock; stock leaf
    // colliders release near full open (hysteresis) so the
    // ship path is governed by the D3 slab, and re-arm as it
    // closes. Per-state Animator speed like the split mirror.
    public class SlabDoorPropMirrorMotion : MonoBehaviour
    {
        private DoorAnimating m_door;
        private Animator m_anim;
        private List<Transform> m_panels;
        private List<Vector3> m_closed;
        private List<Vector3> m_travels;
        private List<Collider> m_leafColliders;
        private bool m_collidersOff;
        private float m_lastFraction;
        private bool m_init;
        private int m_prevAnimState;
        private float m_stateEnterTime;
        private float m_fractionAtEntry;
        private float m_openS;
        private float m_closeS;
        private float m_openSpeed;
        private float m_closeSpeed;

        public void Init(DoorAnimating door, Animator anim, List<Transform> panels, List<Vector3> travels, List<Collider> leafColliders, float openS, float closeS, float openSpeed, float closeSpeed)
        {
            if (door == null)
                throw new ArgumentNullException("door");
            if (anim == null)
                throw new ArgumentNullException("anim");
            if (panels == null || panels.Count == 0)
                throw new ArgumentNullException("panels");
            if (travels == null || travels.Count != panels.Count)
                throw new ArgumentException("travels");
            m_door = door;
            m_anim = anim;
            m_panels = panels;
            m_travels = travels;
            m_leafColliders = leafColliders;
            m_openS = openS;
            m_closeS = closeS;
            m_openSpeed = openSpeed;
            m_closeSpeed = closeSpeed;
            m_closed = new List<Vector3>();
            for (int i = 0; i < panels.Count; i++)
                m_closed.Add(panels[i].localPosition);
            m_prevAnimState = (int)door.m_anim_state;
            m_stateEnterTime = Time.time;
            m_fractionAtEntry = (m_prevAnimState == DoorPropMirror.kAnimOpen) ? 1f : 0f;
            m_lastFraction = m_fractionAtEntry;
            m_collidersOff = false;
            m_init = true;
        }

        void Update()
        {
            if (!m_init)
                return;
            try
            {
                if (m_door == null || m_panels == null)
                {
                    enabled = false;
                    return;
                }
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
                    m_anim.speed = DoorPropMirror.SplitAnimatorSpeed(motionName, m_anim.speed, m_openSpeed, m_closeSpeed);
                }
                float f = DoorPropMirror.StateFraction(animState, elapsed, m_fractionAtEntry, m_openS, m_closeS);
                m_lastFraction = f;
                for (int i = 0; i < m_panels.Count; i++)
                {
                    if (m_panels[i] == null)
                        continue;
                    m_panels[i].localPosition = m_closed[i] +
                        DoorPropMirror.SlabPanelOffset(f, m_travels[i]);
                }
                bool wantOff = DoorPropMirror.SlabLeafCollidersOff(f);
                if (!wantOff && f < 0.9f)
                    wantOff = false;
                else if (m_collidersOff && f >= 0.9f)
                    wantOff = true;
                if (wantOff != m_collidersOff && m_leafColliders != null)
                {
                    for (int i = 0; i < m_leafColliders.Count; i++)
                    {
                        try
                        {
                            if (m_leafColliders[i] != null)
                                m_leafColliders[i].enabled = !wantOff;
                        }
                        catch { }
                    }
                    m_collidersOff = wantOff;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(DoorPropMirror.kTag + " hatch slab Update failed (fail open, prop frozen): " + ex.Message);
                enabled = false;
            }
        }
    }

}
