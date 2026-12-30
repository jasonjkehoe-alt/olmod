using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Universal clutter animation (Dec 15 2026, Jason go):
    // "there should just be a big old list of all the things we
    // should be able to just get them to move and do what
    // they're supposed to do."
    //
    // The converter's keyframes[] section is that list. Records
    // whose poc playback is "general" (a poc hierarchy prefab
    // with moving_smN children) and that carry a converter
    // cycle_anim get bound here, per placed instance, and loop
    // their D3 track span. Today: the L2 prisoner guys
    // (Sittingguy x21, Cornerguy x16) -- real D3 .oof tracks
    // and poses; D3 itself holds them static (no cycled-anim
    // range, no script play), so the cycle timing is the named
    // earmark in the sidecar (source
    // track_loop_no_d3_cycle_range) and Jason's flight judges
    // it. True D3 cycles (source d3_cycled_anim, from
    // table.gam anim[0][0]) bind through the same path.
    //
    // Hand-existing records (dataclaw, console switch) and
    // stock-fallback bots are NOT touched here: their drivers
    // own them. Bind requires every track child (KeyframeMotion
    // never half-drives); a missing carrier logs loudly with
    // counts, never silent.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelClutterAnimation)]
    public class GameplayManager_StartLevel_ClutterAnimation
    {
        static void Postfix()
        {
            try { ClutterAnimation.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[ClutterAnimation] StartLevel postfix failed: " + ex.ToString());
            }
        }
    }

    public static class ClutterAnimation
    {
        private const float kCarrierRadius = 3.0f;

        internal class Bound
        {
            public KeyframeMotion Motion;
            public D3Sidecar.KeyframeRecord Record;
            public float PhaseS;
        }

        private static readonly List<Bound> s_bound =
            new List<Bound>();
        private static GameObject s_driver;
        private static float s_startTime;

        internal static void StartLevel()
        {
            s_bound.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
            {
                Debug.Log("[ClutterAnimation] no bound sidecar; clutter animation OFF.");
                return;
            }
            s_startTime = Time.time;
            var usedRoots = new HashSet<int>();
            int expected = 0;
            foreach (D3Sidecar.KeyframeRecord rec in data.Keyframes)
            {
                if (rec.Playback != "general" || !rec.HasCycle ||
                    rec.Tracks.Count == 0)
                    continue;
                // Dec 24 2026 L5 slice C: continuous-
                // rotation records (fan blades) are driven
                // by FanBlade; looping them here gave
                // 59 deg/30 s with a snap back.
                if (rec.CycleSource == "continuous_rotation")
                    continue;
                int boundHere = 0;
                foreach (D3Sidecar.KeyframeInstanceRecord inst in
                         rec.Instances)
                {
                    if (!inst.HasPos)
                        continue;
                    // Dec 30 ghost double: anim-guard
                    // building grafts (boss class) are
                    // posed by D3Reactors (cycle/death/
                    // revive). Cycling them here too
                    // wrote two poses to the same
                    // moving_sm children at different
                    // phases -- Jason: two bosses
                    // glitching fast. Owner wins.
                    if (D3Reactors.AnimGuardOwnsCycleAt(
                            rec.Gname, inst.Pos))
                    {
                        Debug.Log("[ClutterAnimation] " +
                            rec.Gname + " instance " +
                            inst.Name + " owned by " +
                            "anim-guard driver; clutter " +
                            "cycle skipped (single pose " +
                            "writer).");
                        continue;
                    }
                    expected++;
                    Transform root = FindCarrierRoot(rec, inst.Pos,
                        usedRoots);
                    if (root == null)
                    {
                        Debug.Log("[ClutterAnimation] MISSING carrier for " +
                            rec.Gname + " instance " + inst.Name +
                            " at " + inst.Pos + " (prefab " +
                            rec.Prefab + " not placed?).");
                        continue;
                    }
                    usedRoots.Add(root.GetInstanceID());
                    KeyframeMotion motion =
                        root.gameObject.GetComponent<KeyframeMotion>();
                    if (motion == null)
                        motion = root.gameObject
                            .AddComponent<KeyframeMotion>();
                    if (!motion.Bind(rec))
                    {
                        Debug.Log("[ClutterAnimation] Bind FAILED for " +
                            rec.Gname + " instance " + inst.Name +
                            " (moving_sm child missing; not half-driving).");
                        continue;
                    }
                    float phase = rec.CycleS *
                        ((Math.Abs(inst.Handle) % 97) / 97f);
                    s_bound.Add(new Bound
                    {
                        Motion = motion,
                        Record = rec,
                        PhaseS = phase,
                    });
                    boundHere++;
                }
                Debug.Log("[ClutterAnimation] " + rec.Gname + ": bound " +
                    boundHere + "/" + rec.Instances.Count +
                    " instance(s), cycle frames " + rec.CycleFrom +
                    "->" + rec.CycleTo + " over " + rec.CycleS +
                    "s loop (source " + rec.CycleSource + ").");
            }
            Debug.Log("[ClutterAnimation] StartLevel: " + s_bound.Count +
                "/" + expected + " animated clutter instance(s) bound.");
            if (s_bound.Count == 0)
                return;
            s_driver = new GameObject("ClutterAnimationDriver");
            s_driver.AddComponent<ClutterAnimationDriver>();
            TickAll();
        }

        // Carrier root = ancestor of a moving_sm<first track>
        // child nearest the instance position, not already used
        // by another instance.
        private static Transform FindCarrierRoot(
            D3Sidecar.KeyframeRecord rec, Vector3 pos,
            HashSet<int> usedRoots)
        {
            string childName = "moving_sm" + rec.Tracks[0].Sm;
            Transform[] all =
                UnityEngine.Object.FindObjectsOfType<Transform>();
            Transform best = null;
            float bestDist = kCarrierRadius;
            foreach (Transform t in all)
            {
                if (t == null || t.name != childName)
                    continue;
                // KeyframePlayer pattern: climb while parent
                // IS moving_sm, carrier = parent of topmost
                // moving_sm. Old inverted climb ran to scene
                // container root -> bound 0/37 Dec 15 2026.
                Transform root = t;
                while (root.parent != null &&
                       root.parent.name.StartsWith("moving_sm"))
                    root = root.parent;
                if (root.parent != null)
                    root = root.parent;
                if (usedRoots.Contains(root.GetInstanceID()))
                    continue;
                float d = Vector3.Distance(pos, root.position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = root;
                }
            }
            return best;
        }

        internal static void TickAll()
        {
            float elapsed = Time.time - s_startTime;
            foreach (Bound bound in s_bound)
            {
                if (bound.Motion == null)
                    continue;
                // Track D (Dec 16 2026): guys in inactive
                // chunks do not need pose writes every frame;
                // transform writes dirty physics/culling for
                // nothing visible.
                if (!bound.Motion.gameObject.activeInHierarchy)
                    continue;
                float frame = KeyframePlayer.FrameAt(
                    bound.Record.CycleFrom, bound.Record.CycleTo,
                    bound.Record.CycleS, elapsed + bound.PhaseS,
                    true);
                bound.Motion.ApplyFrame(frame);
            }
        }
    }

    public class ClutterAnimationDriver : MonoBehaviour
    {
        // Track D: cap pose application at 30 Hz. The guy
        // cycle is 6 s; per-frame application at high fps
        // bought nothing visible.
        private float m_nextTick;

        private void Update()
        {
            if (Time.time < m_nextTick)
                return;
            m_nextTick = Time.time + 1f / 30f;
            try { ClutterAnimation.TickAll(); }
            catch (Exception ex)
            {
                Debug.Log("[ClutterAnimation] driver failed: " + ex.ToString());
                enabled = false;
            }
        }
    }
}
