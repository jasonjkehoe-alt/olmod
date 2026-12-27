// DoorGraftMirror.cs -- Dec 24 2026 L5 slice C.
//
// Native kinematics_only doors (stock OM1/FOUNDRY1 geometry
// + stock split motion wearing a D3 skin clone -- the L5
// Red Acropolis A/B class, 21 doors) whose real D3 model is
// in the graft set get the real door: converter
// door_graft_mirrors[] (converters/d3_doorsfan.py) carries
// model/rotation/PANI/RANI/timings/stock clip. We spawn the
// D3Graft at the stock door, hide the stock renderers/lights
// ONLY after the graft builds (registered in
// DoorPropMirror's hide registry, so KeepHiddenPatch holds
// them down), and mirror the graft pose to the stock
// DoorAnimating state fraction (DoorPropMirror.StateFraction
// -- never Animator normalizedTime). Stock keeps blocking,
// lock, nav, sounds and stay; Animator speed is scaled per
// state (stock clip / D3 open|close) so the invisible stock
// leaves clear the doorway on the D3 clock.
//
// Fail-open per door: no sidecar / no record / no stock door
// at the record / graft build null / any exception = stock
// door stays visible exactly as today, logged. A missing
// graft texture is SwitchGraft's loud MISSING + cleared
// donor, never the caution stripe.
//
// Dec 26 2026 (overnight slice A): graft mirrors built 0/6 in
// Jason's L3 solve and 0/1 in L4 -- every record failed "no
// stock DoorAnimating within 0.5 m" while DoorSkin matched
// 25/25 in the same load. Root cause: this file matched the
// DoorAnimating COMPONENT's transform, but DoorBase sits on
// the assembly child (om_door_hatch_01a / alien_door_02a),
// offset from the door root the sidecar pos names -- the
// exact Nov 30 ALIEN2 lesson DoorSkinFix.FindDoorRootIndex
// exists for. Match (and hide) by door ROOT now, claim each
// stock door once, and log the nearest root distance on a
// miss so a future fail-open is diagnosable from the log.
using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    // After CircularDoor (830), before ClutterLights (828);
    // literal so LevelLifecycle (shared) stays untouched.
    [HarmonyPriority(829)]
    public static class DoorGraftMirrorPatch
    {
        static void Postfix()
        {
            try { DoorGraftMirror.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log(DoorGraftMirror.kTag +
                    " StartLevel failed (fail open): " +
                    ex.ToString());
            }
        }
    }

    public static class DoorGraftMirror
    {
        internal const string kTag = "[DoorGraftMirror]";

        internal static void StartLevel()
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Root == null)
                return;
            var arr = data.Root["door_graft_mirrors"] as
                Newtonsoft.Json.Linq.JArray;
            if (arr == null || arr.Count == 0)
                return;
            DoorAnimating[] doors =
                UnityEngine.Object
                    .FindObjectsOfType<DoorAnimating>();
            int built = 0, failed = 0;
            var claimed = new HashSet<DoorAnimating>();
            foreach (Newtonsoft.Json.Linq.JObject rec in arr)
            {
                try
                {
                    if (BuildOne(rec, doors, claimed)) built++;
                    else failed++;
                }
                catch (Exception ex)
                {
                    failed++;
                    Debug.Log(kTag + " build failed (fail " +
                        "open, stock visible): " + ex.Message);
                }
            }
            Debug.Log(kTag + " graft mirrors built " + built +
                " failed " + failed + " of " + arr.Count + ".");
        }

        private static Vector3 JPos(
            Newtonsoft.Json.Linq.JToken t)
        {
            var a = t as Newtonsoft.Json.Linq.JArray;
            if (a == null || a.Count < 3) return Vector3.zero;
            return new Vector3((float)a[0], (float)a[1],
                (float)a[2]);
        }

        // Pure: Animator speed for a state, stock clip
        // stretched to the D3 duration. Harness-driven.
        internal static float SpeedFor(float stockClipS,
            float targetS)
        {
            return DoorPropMirror.AnimatorSpeedFor(
                stockClipS, targetS);
        }

        // Pure: index of the nearest unclaimed root distance
        // strictly inside tolerance, or -1. Harness-driven;
        // the bad control is component-position distances
        // (assembly-child offset > 0.5 m for every L3 record).
        internal static int DecideMatchIndex(
            float[] rootDists, bool[] claimed, float tolM)
        {
            int bestIdx = -1;
            float best = tolM;
            if (rootDists == null)
                return -1;
            for (int i = 0; i < rootDists.Length; i++)
            {
                if (claimed != null && i < claimed.Length &&
                    claimed[i])
                    continue;
                if (rootDists[i] < best)
                {
                    best = rootDists[i];
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        // Door ROOT transform (entity_door_* ancestor), never
        // the DoorAnimating component GO: the component sits
        // on the assembly child, offset from the root the
        // sidecar pos names (DoorSkinFix header, Nov 30).
        internal static Transform DoorRoot(DoorAnimating door)
        {
            if (door == null || door.transform == null)
                return null;
            var chain = new List<Transform>();
            var names = new List<string>();
            Transform t = door.transform;
            while (t != null && chain.Count < 16)
            {
                chain.Add(t);
                names.Add(t.gameObject != null
                    ? t.gameObject.name : null);
                t = t.parent;
            }
            int idx = DoorSkinFix.FindDoorRootIndex(names);
            if (idx >= 0 && idx < chain.Count)
                return chain[idx];
            return door.transform;
        }

        private static bool BuildOne(
            Newtonsoft.Json.Linq.JObject rec,
            DoorAnimating[] doors,
            HashSet<DoorAnimating> claimed)
        {
            Vector3 pos = JPos(rec["pos"]);
            string model = (string)rec["model"];
            string label = ((string)rec["d3_type"] ?? model) +
                " @" + pos;
            if (model == null)
                return false;
            var dists = new float[doors.Length];
            var claimFlags = new bool[doors.Length];
            float nearest = float.MaxValue;
            for (int i = 0; i < doors.Length; i++)
            {
                DoorAnimating d = doors[i];
                if (d == null)
                {
                    dists[i] = float.MaxValue;
                    claimFlags[i] = true;
                    continue;
                }
                Transform rootT = DoorRoot(d);
                dists[i] = rootT != null
                    ? Vector3.Distance(rootT.position, pos)
                    : float.MaxValue;
                claimFlags[i] = claimed.Contains(d);
                if (!claimFlags[i] && dists[i] < nearest)
                    nearest = dists[i];
            }
            int matchIdx = DecideMatchIndex(
                dists, claimFlags, 0.5f);
            if (matchIdx < 0)
            {
                Debug.Log(kTag + " " + label +
                    ": no stock door root within 0.5 m" +
                    " (nearest root " +
                    (nearest == float.MaxValue
                        ? "none"
                        : nearest.ToString("F2") + " m") +
                    ", " + doors.Length + " doors)" +
                    " -- nothing built (fail open).");
                return false;
            }
            DoorAnimating door = doors[matchIdx];
            claimed.Add(door);
            Transform doorRoot = DoorRoot(door);
            GameObject root = D3Graft.Build(model,
                "D3DoorGraftMirror_" +
                ((string)rec["d3_type"] ?? model));
            if (root == null)
            {
                Debug.Log(kTag + " " + label +
                    ": graft build null -- stock visible.");
                return false;
            }
            root.transform.position = pos;
            var rot = rec["rotation"] as
                Newtonsoft.Json.Linq.JArray;
            Vector3 up = Vector3.up, fwd = Vector3.forward;
            if (rot != null && rot.Count >= 11)
            {
                up = new Vector3((float)rot[4],
                    (float)rot[5], (float)rot[6]);
                fwd = new Vector3((float)rot[8],
                    (float)rot[9], (float)rot[10]);
            }
            if (fwd.sqrMagnitude < 0.25f)
                fwd = Vector3.forward;
            if (up.sqrMagnitude < 0.25f ||
                Vector3.Cross(fwd, up).sqrMagnitude < 0.01f)
                up = Vector3.up;
            root.transform.rotation =
                Quaternion.LookRotation(fwd.normalized,
                    up.normalized);

            var byName = new Dictionary<string, Transform>();
            foreach (Transform tr in
                     root.GetComponentsInChildren<Transform>(
                         true))
                if (tr != null &&
                    !byName.ContainsKey(tr.name))
                    byName[tr.name] = tr;
            var pani = ParseTracks(
                rec["pani"] as Newtonsoft.Json.Linq.JArray,
                byName, false);
            var rani = ParseTracks(
                rec["rani"] as Newtonsoft.Json.Linq.JArray,
                byName, true);
            if (pani.Count == 0 && rani.Count == 0)
            {
                UnityEngine.Object.Destroy(root);
                Debug.Log(kTag + " " + label +
                    ": no leaf tracks bound -- stock visible.");
                return false;
            }
            var timings = rec["timings"] as
                Newtonsoft.Json.Linq.JObject;
            float openS = timings != null &&
                timings["open_s"] != null
                ? (float)timings["open_s"] : 1f;
            float closeS = timings != null &&
                timings["close_s"] != null
                ? (float)timings["close_s"] : 1f;
            float stockClip = rec["stock_clip_s"] != null
                ? (float)rec["stock_clip_s"] : 0.967f;
            float frames = rec["anim_frames"] != null
                ? (float)rec["anim_frames"] : 0f;

            // Graft exists and binds: now hide stock,
            // atomically, with rollback on failure.
            Renderer[] hidden = null;
            Light[] lightsOff = null;
            DoorPropMirror.HiddenDoorEntry entry = null;
            bool entryCreated = false;
            try
            {
                // Hide from the ROOT: renderers/lights on
                // siblings of the assembly child are stock
                // door too (DoorSkin skins from the root).
                GameObject hideRoot = doorRoot != null
                    ? doorRoot.gameObject : door.gameObject;
                hidden = DoorPropMirror.HideDoorRenderers(
                    hideRoot);
                lightsOff = DoorPropMirror.HideDoorLights(
                    hideRoot, door);
                entry = DoorPropMirror.FindEntryFor(door);
                if (entry == null)
                {
                    entry = new
                        DoorPropMirror.HiddenDoorEntry();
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
                    DoorPropMirror.s_hiddenDoors.Add(entry);

                DoorGraftMirrorMotion motion = root
                    .AddComponent<DoorGraftMirrorMotion>();
                motion.Init(door, pani, rani, frames,
                    openS, closeS, stockClip);
            }
            catch (Exception ex)
            {
                if (hidden != null)
                    foreach (Renderer r in hidden)
                        try
                        {
                            if (r != null) r.enabled = true;
                        }
                        catch { }
                if (lightsOff != null && entryCreated)
                    foreach (Light l in lightsOff)
                        try
                        {
                            if (l != null) l.enabled = true;
                        }
                        catch { }
                if (entryCreated)
                    DoorPropMirror.RemoveEntryFor(door);
                UnityEngine.Object.Destroy(root);
                Debug.Log(kTag + " " + label +
                    ": setup failed, stock restored: " +
                    ex.Message);
                return false;
            }
            Debug.Log(kTag + " " + label + ": graft " + model +
                " pani " + pani.Count + " rani " + rani.Count +
                " frames " + frames + " open/close " + openS +
                "/" + closeS + "s stock clip " + stockClip +
                "s, " + (hidden != null ? hidden.Length : 0) +
                " stock renderers hidden.");
            return true;
        }

        internal class Track
        {
            public Transform Leaf;
            public Vector3 ClosedPos;
            public float[] Frames;
            public Vector3[] Pos;
            public Quaternion[] Quats;
        }

        private static List<Track> ParseTracks(
            Newtonsoft.Json.Linq.JArray arr,
            Dictionary<string, Transform> byName, bool rani)
        {
            var outList = new List<Track>();
            if (arr == null) return outList;
            foreach (Newtonsoft.Json.Linq.JObject t in arr)
            {
                int sm = t["sm"] != null ? (int)t["sm"] : -1;
                Transform leaf;
                if (!byName.TryGetValue("moving_sm" + sm,
                        out leaf))
                    continue;
                var keys = t["keys"] as
                    Newtonsoft.Json.Linq.JArray;
                if (keys == null || keys.Count == 0)
                    continue;
                var track = new Track
                {
                    Leaf = leaf,
                    ClosedPos = leaf.localPosition,
                    Frames = new float[keys.Count],
                    Pos = new Vector3[keys.Count],
                    Quats = new Quaternion[keys.Count],
                };
                for (int i = 0; i < keys.Count; i++)
                {
                    var k = keys[i] as
                        Newtonsoft.Json.Linq.JArray;
                    track.Frames[i] = (float)k[0];
                    var v = k[1] as
                        Newtonsoft.Json.Linq.JArray;
                    if (rani && v.Count >= 4)
                        track.Quats[i] = new Quaternion(
                            (float)v[0], (float)v[1],
                            (float)v[2], (float)v[3]);
                    else
                        track.Pos[i] = JPos(v);
                }
                outList.Add(track);
            }
            return outList;
        }

        internal static Vector3 SamplePos(Track track,
            float frame)
        {
            if (frame <= track.Frames[0])
                return track.Pos[0];
            for (int k = 1; k < track.Frames.Length; k++)
            {
                if (frame <= track.Frames[k])
                {
                    float span = track.Frames[k] -
                        track.Frames[k - 1];
                    float a = span > 0f
                        ? (frame - track.Frames[k - 1]) / span
                        : 1f;
                    return Vector3.Lerp(track.Pos[k - 1],
                        track.Pos[k], a);
                }
            }
            return track.Pos[track.Pos.Length - 1];
        }

        internal static Quaternion SampleQuat(Track track,
            float frame)
        {
            if (frame <= track.Frames[0])
                return track.Quats[0];
            for (int k = 1; k < track.Frames.Length; k++)
            {
                if (frame <= track.Frames[k])
                {
                    float span = track.Frames[k] -
                        track.Frames[k - 1];
                    float a = span > 0f
                        ? (frame - track.Frames[k - 1]) / span
                        : 1f;
                    return Quaternion.Slerp(
                        track.Quats[k - 1], track.Quats[k], a);
                }
            }
            return track.Quats[track.Quats.Length - 1];
        }
    }

    public class DoorGraftMirrorMotion : MonoBehaviour
    {
        private DoorAnimating m_door;
        private Animator m_anim;
        private List<DoorGraftMirror.Track> m_pani;
        private List<DoorGraftMirror.Track> m_rani;
        private float m_frames;
        private float m_openS;
        private float m_closeS;
        private float m_openSpeed;
        private float m_closeSpeed;
        private int m_prevState;
        private float m_stateEnterTime;
        private float m_fractionAtEntry;
        private float m_lastFraction;
        private bool m_init;

        internal void Init(DoorAnimating door,
            List<DoorGraftMirror.Track> pani,
            List<DoorGraftMirror.Track> rani, float frames,
            float openS, float closeS, float stockClipS)
        {
            m_door = door;
            m_anim = door.GetComponent<Animator>();
            m_pani = pani;
            m_rani = rani;
            m_frames = frames;
            m_openS = openS;
            m_closeS = closeS;
            m_openSpeed = DoorGraftMirror.SpeedFor(
                stockClipS, openS);
            m_closeSpeed = DoorGraftMirror.SpeedFor(
                stockClipS, closeS);
            m_prevState = (int)door.m_anim_state;
            m_stateEnterTime = Time.time;
            m_fractionAtEntry =
                m_prevState == DoorPropMirror.kAnimOpen
                    ? 1f : 0f;
            m_lastFraction = m_fractionAtEntry;
            Apply(m_fractionAtEntry);
            m_init = true;
        }

        private void Apply(float f)
        {
            float frame = f * m_frames;
            foreach (DoorGraftMirror.Track t in m_pani)
                if (t.Leaf != null)
                    t.Leaf.localPosition = t.ClosedPos +
                        DoorGraftMirror.SamplePos(t, frame);
            foreach (DoorGraftMirror.Track t in m_rani)
                if (t.Leaf != null)
                    t.Leaf.localRotation =
                        DoorGraftMirror.SampleQuat(t, frame);
        }

        void Update()
        {
            if (!m_init)
                return;
            try
            {
                if (m_door == null)
                {
                    enabled = false;
                    return;
                }
                int state = (int)m_door.m_anim_state;
                if (state != m_prevState)
                {
                    m_stateEnterTime = Time.time;
                    m_fractionAtEntry = m_lastFraction;
                    m_prevState = state;
                }
                // Stock clip on the D3 clock, per state.
                if (m_anim != null)
                    m_anim.speed =
                        state == DoorPropMirror.kAnimClosing
                            ? m_closeSpeed : m_openSpeed;
                float elapsed = Time.time - m_stateEnterTime;
                if (elapsed < 0f) elapsed = 0f;
                float f = DoorPropMirror.StateFraction(
                    state, elapsed, m_fractionAtEntry,
                    m_openS, m_closeS);
                m_lastFraction = f;
                Apply(f);
            }
            catch (Exception ex)
            {
                Debug.Log(DoorGraftMirror.kTag +
                    " motion failed (graft frozen): " +
                    ex.Message);
                enabled = false;
            }
        }
    }
}
