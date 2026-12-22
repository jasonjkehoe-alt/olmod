using HarmonyLib;
using Overload;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Hatch handle press (Nov 22, 2026; Jason's decision): the fire-room
    // exterior hatch handle (mine_32, handleswitchsean.OOF, entity_mine_32,
    // outside the FireDoor, [530.57, 52.28, 618.20], seg 257) must NOT
    // explode when shot -- it presses DOWN and triggers the FireDoor.
    // Follows SwitchRotateOnce.cs exactly (mine_31 twist): Harmony prefix
    // on Destroyable.ApplyDamage, animate instead of exploding, fire the
    // Destroyable's triggered_on_death list with the same
    // SendMessage("ActivateScriptLink") call Destroyable.ExplodeNow uses,
    // swallow the damage.
    //
    // Identification (CORRECTED Nov 22, route-resync fix): the handle
    // is the SWITCH Destroyable that is NOT a mine_31 switch -- the
    // converter marks every mine_31 with m_special_index = 31 and
    // leaves mine_32 at the default 0, and the deployed .sp (parsed,
    // 78b6f162) proves the handle is the ONLY SWITCH Destroyable with
    // m_special_index 0 (the three mine_31 have 31; every other
    // Destroyable is ALIEN_POD or REACTOR, never SWITCH). This is the
    // exact complement of SwitchRotateOnce (which fires on
    // m_special_index == 31), so the two patches never both fire.
    // The previous build identified the handle by prefab name
    // (entity_mine_32) -- WRONG: the runtime GameObject name is
    // entity_prop_n0000_mine for EVERY prop carrier (the .sp
    // GameObject name, verified by parsing the deployed .sp), so
    // StartsWith("entity_mine_32") never matched and the patch never
    // fired (0 [HatchHandlePress] lines in the flight log). Every
    // mine_32 prop IS a hatch handle by definition
    // (HANDLE_SWITCH_MINE_INDEX = 32), so the rule is general, not
    // L1-specific; no converter change and no reconvert were needed.
    // Every SWITCH intercept is logged (only 4 SWITCH Destroyables
    // in L1: the 3 mine_31 + the handle) so a silent 0-line flight
    // log can never happen again.
    //
    // Animation: the "moving" child (the lever, one rigid part -- the
    // same single-"moving"-child prefab as newswitch) translates DOWN
    // 0.18 m over 0.75 s, smoothstep ease-in-out (HatchPressAnimator,
    // mirroring SwitchTwistAnimator), and stays pressed (latched). Down
    // is world -Y converted into the carrier's local frame, so the press
    // reads as down whatever the handle's wall orientation.
    //
    // Fail-open twice: if the "moving" child is missing, the prefix falls
    // through to the stock method (old explode behaviour) instead of
    // breaking the switch; if the animator cannot start, the press snaps
    // instantly (the handle must still end up pressed). A patch exception
    // fails open to stock behaviour for the same reason.
    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    public class Destroyable_ApplyDamage_HatchHandlePress
    {
        // The mine_31 marker (SwitchRotateOnce.cs). The handle is a
        // SWITCH whose m_special_index is NOT this value.
        private const int kMine31SpecialIndex = 31;
        // Press depth: reads clearly on the lever without burying it.
        private const float kPressDistance = 0.18f;

        private static readonly HashSet<int> s_activated = new HashSet<int>();

        static bool Prefix(Destroyable __instance, DamageInfo di)
        {
            try { return PrefixInner(__instance, di); }
            catch (System.Exception ex)
            {
                // Fail open to stock behaviour: a patch bug must never
                // break a switch (or any Destroyable) in flight.
                Debug.Log("[HatchHandlePress] prefix failed: " + ex.ToString());
                return true;
            }
        }

        static bool PrefixInner(Destroyable __instance, DamageInfo di)
        {
            if (__instance == null)
                return true;
            // Log every SWITCH intercept (only 5 SWITCH Destroyables in
            // L1: the 3 mine_31 + the handle + the circular-door marker)
            // so the log proves the patch
            // is live and shows which one was hit. Non-SWITCH
            // Destroyables (barrels, grates, reactors, panels) are not
            // logged -- they are numerous and irrelevant here.
            bool isSwitch = __instance.m_explode_type == Destroyable.ExplodeType.SWITCH;
            if (isSwitch)
            {
                Debug.Log("[HatchHandlePress] SWITCH intercept: m_special_index=" +
                    __instance.m_special_index + " at " + __instance.transform.position);
            }
            // Only the mine_32 hatch handle: a SWITCH that is NOT a
            // mine_31 and NOT a circular-door marker (33 -- CircularDoor.cs
            // owns those; without this exclusion the handle patch would
            // claim the marker, find no "moving" child, and fall through
            // to stock explode). Everything else (mine_31 switches -- left
            // to SwitchRotateOnce -- barrels, grates, reactors, secret
            // panels) runs the stock method untouched.
            if (!isSwitch || __instance.m_special_index == kMine31SpecialIndex
                || __instance.m_special_index == CircularDoorPatch.kCircularDoorSpecialIndex)
                return true;
            // Dec 20 2026 universal destroyable death: never
            // claim a stock-carrier D3 switch (guard below owns
            // it, repeatable) or a BarrelBlast-bound SWITCH
            // destroyable (guys, destroyable switches -- those
            // must die with the D3 fireball, not press-latch).
            if (D3SwitchCarrierGuard.IsGuarded(__instance)
                || BarrelBlast.IsBound(__instance))
                return true;

            int id = __instance.GetInstanceID();
            // Already activated: one-time switch, swallow further damage.
            if (s_activated.Contains(id))
                return false;

            Transform moving = __instance.transform.Find("moving");
            if (moving == null)
            {
                Debug.Log("[HatchHandlePress] hatch handle has no 'moving' child; falling through to stock explode.");
                return true;
            }

            // 1. Press down once and stay. Target is absolute (start +
            // world-down in carrier-local space), so a re-activation
            // (e.g. after a save/load, when the in-memory set is empty)
            // is idempotent. Animated over ~0.75 s (smoothstep
            // ease-in-out) via the animator component; if it cannot
            // start, snap instantly (fail-open: the handle must still
            // end up pressed).
            Vector3 downLocal = __instance.transform.InverseTransformDirection(Vector3.down);
            Vector3 target = moving.localPosition + downLocal * kPressDistance;
            bool animated = false;
            try
            {
                HatchPressAnimator animator = __instance.gameObject.AddComponent<HatchPressAnimator>();
                animator.Begin(moving, target);
                animated = true;
            }
            catch (System.Exception ex)
            {
                Debug.Log("[HatchHandlePress] press animator failed, snapping instantly: " + ex.ToString());
            }
            if (!animated)
                moving.localPosition = target;
            // 2. Fire the ON_DESTROY logic exactly as ExplodeNow does
            // (link0 = hatch switch, link1 = flames DEACTIVATE, link2 =
            // FireDoor UNLOCK, link3 = FireDoor OPEN, link4 = Emergency
            // Hatch comm -- the converter's ON_DESTROY script wiring).
            List<ScriptBase> links = __instance.triggered_on_death;
            int linkCount = 0;
            if (links != null)
            {
                linkCount = links.Count;
                foreach (ScriptBase item in links)
                    item.SendMessage("ActivateScriptLink", null, SendMessageOptions.DontRequireReceiver);
            }
            s_activated.Add(id);
            Debug.Log("[HatchHandlePress] hatch handle activated at " + __instance.transform.position +
                ": pressing 'moving' down " + kPressDistance + " m over 0.75 s, fired " + linkCount + " on-destroy link(s).");
            // 3. Swallow the damage: no explosion, no destruction.
            return false;
        }
    }

    // Animates one hatch-handle press: the "moving" child translates
    // from its current position to the pressed pose over kDuration
    // seconds (smoothstep ease-in-out: slow at both ends, fastest
    // mid-press), snaps exactly to the target at the end, and removes
    // itself. Fail-open: if this component is destroyed before the
    // animation finishes (level unload, etc.), OnDestroy snaps the
    // handle to the target pose so it is never left half-pressed.
    public class HatchPressAnimator : MonoBehaviour
    {
        // Press duration: the same 0.75 s as the switch twist.
        private const float kDuration = 0.75f;

        private Transform m_moving;
        private Vector3 m_start;
        private Vector3 m_target;
        private float m_elapsed;
        private bool m_finished;

        public void Begin(Transform moving, Vector3 target)
        {
            m_moving = moving;
            m_target = target;
            m_start = moving.localPosition;
            m_elapsed = 0f;
            m_finished = false;
        }

        void Update()
        {
            if (m_moving == null)
            {
                Destroy(this);
                return;
            }
            m_elapsed += Time.deltaTime;
            float u = Mathf.Clamp01(m_elapsed / kDuration);
            // Smoothstep ease-in-out.
            float eased = u * u * (3f - 2f * u);
            m_moving.localPosition = Vector3.Lerp(m_start, m_target, eased);
            if (u >= 1f)
            {
                m_moving.localPosition = m_target;
                m_finished = true;
                Destroy(this);
            }
        }

        void OnDestroy()
        {
            // Fail-open: never leave the handle half-pressed if this
            // component is removed before the animation completes.
            if (!m_finished && m_moving != null)
                m_moving.localPosition = m_target;
        }
    }

    // D3 switch-carrier guard (Dec 20 2026, scripted-effects
    // catalogue P0-1 switch scope): non-destroyable D3
    // switches on the stock SWITCH_ONETIME carrier (94
    // campaign-wide; L3 RadioToggle1-4, RadioDoorSwitch1/2,
    // DataTransferSwitch) must NOT disappear when shot. D3
    // truth: generic flags 1 (not destroyable), shooting
    // fires EVT_COLLIDE + toggle anim + AmbSwitch sound and
    // it can be shot again. Before this guard HatchHandlePress
    // claimed every SWITCH destroyable: no "moving" child ->
    // stock explode (button gone); with one -> one-shot latch.
    //
    // HOW: sidecar switches[] records with carrier "stock"
    // and destroyable=false bind at StartLevel (after
    // BarrelBlast, priority 813 < 814) to the nearest SWITCH
    // Destroyable within 2 m that is not mine_31 (31),
    // circular-door marker (33) or BarrelBlast-bound.
    // ApplyDamage prefix on a bound switch: fire its
    // triggered_on_death links (same ActivateScriptLink call
    // ExplodeNow uses) EVERY hit -- repeatable, 0.25 s
    // per-switch cooldown against pellet/link spam (named
    // tuning) -- and swallow the damage. The switch never
    // dies, never latches in our code.
    //
    // Dec 22 2026 (Jason L3 flight): the Dec 20 assumption
    // that script-side gating still applies was WRONG for
    // switches whose Dallas EVT_COLLIDE root has no
    // converter-wired ON_DESTROY link: fired 0 links, no
    // ScriptBase.did_activate ever set, ObserveFired saw
    // nothing, RadioDoorLock scripts 9/17 never fired and
    // the Datalink door stayed locked (85 hits in the log).
    // A zero-link hit now notifies ScriptState.OnSwitchHit,
    // which guard-prechecks and fires the switch's Dallas
    // root(s) by name. With links, the wired script feeds
    // ObserveFired as before (no double notification).
    //
    // EARMARKS (named, not silent): toggle animation
    // (aObjPlayAnim, anim_carrier no_carrier on stock
    // switches) still has no D3 model to animate.
    // mine_31 twist / mine_32 press keep their latch
    // behaviour untouched.
    public static class D3SwitchCarrierGuard
    {
        private const string kTag = "[D3SwitchCarrier]";
        private const float kMatchToleranceM = 2.0f;
        private const float kRefireCooldownS = 0.25f;

        private class Guarded
        {
            public D3Sidecar.SwitchRecord Record;
            public float LastFiredAt = -10f;
            public int FireCount;
        }

        private static readonly Dictionary<int, Guarded>
            s_guarded = new Dictionary<int, Guarded>();

        internal static bool IsGuarded(Destroyable d)
        {
            return d != null && s_guarded.ContainsKey(
                d.GetInstanceID());
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(813)]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try { Bind(); }
                catch (System.Exception ex)
                {
                    Debug.Log(kTag + " bind failed (fail open): "
                        + ex.Message);
                }
            }
        }

        internal static void Bind()
        {
            s_guarded.Clear();
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Switches == null
                || data.Switches.Count == 0)
            {
                Debug.Log(kTag + " no sidecar switches records"
                    + " -- stock switches stay stock");
                return;
            }
            var candidates = new List<D3Sidecar.SwitchRecord>();
            foreach (var rec in data.Switches)
            {
                if (rec.Carrier == "stock" && !rec.Destroyable)
                    candidates.Add(rec);
            }
            if (candidates.Count == 0)
            {
                Debug.Log(kTag + " no non-destroyable stock"
                    + " switches in this level");
                return;
            }
            var dests = new List<Destroyable>();
            foreach (Destroyable d in
                UnityEngine.Object.FindObjectsOfType<Destroyable>())
            {
                if (d != null
                    && d.m_explode_type
                        == Destroyable.ExplodeType.SWITCH
                    && d.m_special_index != 31
                    && d.m_special_index != 33
                    && !BarrelBlast.IsBound(d))
                    dests.Add(d);
            }
            var pairs = new List<KeyValuePair<float,
                KeyValuePair<int, int>>>();
            for (int i = 0; i < candidates.Count; i++)
            {
                for (int j = 0; j < dests.Count; j++)
                {
                    float dist = Vector3.Distance(
                        candidates[i].Pos,
                        dests[j].transform.position);
                    if (dist <= kMatchToleranceM)
                        pairs.Add(new KeyValuePair<float,
                            KeyValuePair<int, int>>(dist,
                            new KeyValuePair<int, int>(i, j)));
                }
            }
            pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
            var usedRec = new HashSet<int>();
            var usedDest = new HashSet<int>();
            foreach (var pair in pairs)
            {
                int i = pair.Value.Key;
                int j = pair.Value.Value;
                if (usedRec.Contains(i) || usedDest.Contains(j))
                    continue;
                usedRec.Add(i);
                usedDest.Add(j);
                s_guarded[dests[j].GetInstanceID()] = new Guarded
                {
                    Record = candidates[i],
                };
            }
            Debug.Log(kTag + " guarded " + s_guarded.Count
                + " of " + candidates.Count
                + " non-destroyable stock switch(es) "
                + "(repeatable, never disappear; AmbSwitch "
                + "clips not in poc -- earmark)");
        }

        [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
        public static class ApplyDamagePatch
        {
            static bool Prefix(Destroyable __instance,
                DamageInfo di)
            {
                try
                {
                    Guarded g;
                    if (__instance == null
                        || !s_guarded.TryGetValue(
                            __instance.GetInstanceID(), out g))
                        return true;
                    if (Time.time - g.LastFiredAt
                        < kRefireCooldownS)
                        return false;
                    g.LastFiredAt = Time.time;
                    g.FireCount++;
                    int linkCount = 0;
                    List<ScriptBase> links =
                        __instance.triggered_on_death;
                    if (links != null)
                    {
                        linkCount = links.Count;
                        foreach (ScriptBase item in links)
                            item.SendMessage(
                                "ActivateScriptLink", null,
                                SendMessageOptions
                                    .DontRequireReceiver);
                    }
                    int scriptRoots = 0;
                    if (linkCount == 0)
                        scriptRoots = ScriptState.OnSwitchHit(
                            g.Record.Pos, g.Record.Name);
                    Debug.Log(kTag + " switch '"
                        + (g.Record.Name ?? g.Record.Gname)
                        + "' (" + g.Record.Gname + ") hit #"
                        + g.FireCount + " at "
                        + __instance.transform.position
                        + ": fired " + linkCount
                        + " link(s), " + scriptRoots
                        + " Dallas root(s), damage swallowed "
                        + "(D3 flags 1, not destroyable)");
                    return false;
                }
                catch (System.Exception ex)
                {
                    Debug.Log(kTag + " prefix failed "
                        + "(fail open): " + ex.Message);
                    return true;
                }
            }
        }
    }
}
