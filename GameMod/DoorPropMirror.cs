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
    //   - The prop leaf is slaved to the stock Animator's normalizedTime
    //     every frame (DoorPropMirrorMotion.Update), so the prop fraction
    //     EQUALS the stock fraction at every frame BY CONSTRUCTION -- no
    //     timer drift, no frame-hitch desync, and it survives save/load
    //     (Deserialize re-plays the clip at its saved normalizedTime).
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

        // True iff pos is ANY prop door (first or second) within
        // tolerance. The door-skin Postfix hands a door to the mirror
        // iff this is true, so every Covert D door with a prop gets
        // mirrored and every other door is never touched.
        internal static bool IsPropDoor(Vector3 pos)
        {
            return IsFirstDoor(pos) || IsSecondDoor(pos);
        }

        // Log label for a prop door position: "first door" (room 20),
        // "second door" (room 21), or "prop door" (any other position
        // -- a future Covert D door the table does not name yet).
        internal static string DoorLabel(Vector3 pos)
        {
            if (IsFirstDoor(pos))
                return "first door";
            if (IsSecondDoor(pos))
                return "second door";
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
        // from the stock door's Animator motion.
        //
        // motionName is the current Animator state name ("door_open" /
        // "door_close" / "door_close_rev") or, if no state name
        // matched, the current clip name ("door_factory1_open" /
        // "door_factory1_close"). Both forms classify the same way: a
        // name containing "close" is closing, a name containing "open"
        // is opening. normalizedTime is the state's normalized time.
        // animState is DoorAnimating.DoorAnimState as an int (CLOSED 0,
        // OPEN 1, CLOSING 2). lastFraction is the previous frame's
        // fraction (the hold value for the unknown-motion case).
        //
        //   - CLOSED always returns 0: the settled state is closed, and
        //     at load (before any clip has played) the Animator's
        //     default state name/time mean nothing yet.
        //   - "door_open" (or an open clip): the clip runs 0 -> 1 as
        //     the door opens, so f = normalizedTime.
        //   - "door_close" (or a close clip): the clip runs 0 -> 1 as
        //     the door closes, so f = 1 - normalizedTime.
        //   - "door_close_rev": the state plays the door_close clip
        //     BACKWARDS (it is a state name, not a separate clip --
        //     audit 2.2), so at state time u the displayed frame is the
        //     close clip's frame at u, i.e. visual fraction 1 - u --
        //     the same mapping as door_close, whatever direction u
        //     moves. The prop tracks the stock visual exactly, even
        //     through the stock mid-close re-open jump (the stock
        //     colliders jump with it -- blocking stays in sync because
        //     both follow the same Animator).
        //   - OPEN with an unknown motion name returns 1 (settled open);
        //     CLOSING with an unknown motion name holds lastFraction
        //     (never snaps the prop).
        internal static float OpenFraction(string motionName, float normalizedTime, int animState, float lastFraction)
        {
            if (animState == kAnimClosed)
                return 0f;
            if (!string.IsNullOrEmpty(motionName))
            {
                if (motionName.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0)
                    return 1f - Clamp01(normalizedTime);
                if (motionName.IndexOf("open", StringComparison.OrdinalIgnoreCase) >= 0)
                    return Clamp01(normalizedTime);
            }
            if (animState == kAnimOpen)
                return 1f;
            return lastFraction;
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
        // a .sp that has no second prop yet) is never hidden.
        internal static bool TrySetupForDoor(DoorBase door, GameObject doorRoot)
        {
            if (door == null || doorRoot == null)
            {
                Debug.Log(kTag + " prop door not matched in this level; nothing to mirror.");
                return false;
            }

            string label = DoorLabel(doorRoot.transform.position);
            Vector3 doorPos = doorRoot.transform.position;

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
            float oldSpeed = -1f;
            HiddenDoorEntry entry = null;
            try
            {
                hidden = HideDoorRenderers(doorRoot);

                // Replace any existing entry for this door (a re-setup
                // can never double-hide), then register the hide so
                // the KeepHidden patch keeps it across chunk
                // re-activation.
                RemoveEntryFor(door);
                entry = new HiddenDoorEntry();
                entry.door = door;
                entry.renderers = hidden;
                entry.label = label;
                entry.rehideLogged = false;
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
                    motion.Init(doorAnim, anim, leaf, latch);
                }
            }
            catch (Exception ex)
            {
                // Rollback: restore exactly the renderers this setup
                // disabled, so a failed setup leaves the stock door
                // exactly as the skin loop left it.
                if (hidden != null)
                {
                    for (int i = 0; i < hidden.Length; i++)
                    {
                        try { if (hidden[i] != null) hidden[i].enabled = true; } catch { }
                    }
                }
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
            Debug.Log(kTag + " " + label + " " + doorPos + ": prop found (leaf '" + leaf.name + "' via " + rule + "), " + hidden.Length + " renderers hidden (_automap kept), stock Animator speed " + oldSpeed + " -> " + kAnimatorSpeed + " (" + kStockClipS + " s clip -> " + kOpenDurationS + " s open/close, D3 timing), slide +X " + kTravelM + " m, " + latchNote + ", stay " + kStayOpenS + " s, lights on door: " + lightCount + " (left enabled).");
            return true;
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
        // exactly those). Lights are NOT hidden (out of scope -- the
        // task is renderers only); their count is logged by the caller.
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

        // Keep the hide across chunk re-activation (see the file header):
        // RobotManager.SetDoorRenderers re-enables a door's renderers
        // whenever the player comes back into range. This Postfix
        // re-disables exactly the renderers the setup hid, synchronously
        // inside the same call -- no flash frame possible. It touches
        // ONLY the mirrored doors (one registry entry each); every
        // other door is untouched. Each door logs its first re-hide
        // once, with its own label.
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
                        Renderer[] rs = e.renderers;
                        if (rs == null || rs.Length == 0)
                            return;
                        for (int j = 0; j < rs.Length; j++)
                        {
                            if (rs[j] != null)
                                rs[j].enabled = false;
                        }
                        if (!e.rehideLogged)
                        {
                            e.rehideLogged = true;
                            Debug.Log(kTag + " chunk manager re-enabled the hidden " + e.label + "; renderers re-hidden (hide persists across chunk re-activation).");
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
    // latch's slide, same fraction -- to the stock door's Animator
    // normalizedTime (see the file header for why): the prop
    // fraction equals the stock fraction at every frame, so blocking
    // (the stock colliders, moving with the same clip) can never be
    // ahead of -- or behind -- the visible prop.
    public class DoorPropMirrorMotion : MonoBehaviour
    {
        private DoorAnimating m_door;
        private Animator m_anim;
        private Transform m_leaf;
        private Transform m_latch;
        private Vector3 m_closedLocalPos;
        private Vector3 m_latchClosedLocalPos;
        private float m_lastFraction;
        private bool m_init;

        public void Init(DoorAnimating door, Animator anim, Transform leaf, Transform latch)
        {
            if (door == null)
                throw new ArgumentNullException("door");
            if (anim == null)
                throw new ArgumentNullException("anim");
            if (leaf == null)
                throw new ArgumentNullException("leaf");
            m_door = door;
            m_anim = anim;
            m_leaf = leaf;
            m_closedLocalPos = leaf.localPosition;
            // The latch is optional: a null latch means the prop has
            // no covdlock child -- the leaf mirror still works.
            m_latch = latch;
            if (latch != null)
                m_latchClosedLocalPos = latch.localPosition;
            m_lastFraction = 0f;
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
                int animState = (int)m_door.m_anim_state;
                string motionName = null;
                float t = 0f;
                // CLOSED needs no Animator read: the fraction is 0 by
                // definition (and at load, before any clip has played,
                // the Animator's default state name/time mean nothing).
                // Otherwise read the current state name, falling back
                // to the clip name (door_factory1_open /
                // door_factory1_close) when no state name matches.
                if (animState != DoorPropMirror.kAnimClosed && m_anim != null)
                {
                    AnimatorStateInfo st = m_anim.GetCurrentAnimatorStateInfo(0);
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
                    t = st.normalizedTime;
                }
                float f = DoorPropMirror.OpenFraction(motionName, t, animState, m_lastFraction);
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
}
