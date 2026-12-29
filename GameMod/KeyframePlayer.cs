using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // General D3 keyframe animation player (Wave 3 keyframes,
    // Dec 14 2026): plays sidecar keyframes[] records (generic
    // anim ranges + .oof RANI/PANI tracks, converter
    // converters/d3_keyframes.py) on any poc carrier with a D3
    // moving_smN submodel hierarchy. This is the consumer the
    // hand motions (DataClaw/Console/Trapdoor) were prototypes
    // of; TrapdoorMotion is migrated onto it this slice as the
    // proof carrier, DataClaw/Console stay hand_existing (their
    // records ride the sidecar, the player refuses to
    // double-drive them), robots are stock_fallback (poc skins
    // ride stock rigs -- no D3 submodels exist to drive, stock
    // animation stands whole), and props without a poc
    // hierarchy are no_carrier. A future poc hierarchy prefab
    // flips its records to playback "general" in converter data
    // and plays here with no DLL change; the script-state
    // aObjPlayAnim consumer calls PlayByHandle/PlayAt with the
    // Dallas (startframe, endframe, cycletime, looping) args.
    //
    // Sampler semantics (D3 polymodel.cpp
    // SetModelAnglesAndPosTimed): bracket interpolation
    // between the surrounding sparse keys -- RANI cumulative
    // quaternion slerp, PANI position lerp; hold outside the
    // key range. Explicit zero pins are converter-preserved
    // (dataclaw sm3 hits (0,0,0) at frames 7/15/22 because
    // those frames carry explicit zero keys).
    // Frame->time: anim_frame advances linearly from `from` to
    // `to` over cycletime (ai_do_animation), looping wraps.
    //
    // Fail-open everywhere: no sidecar / no record / playback
    // not general / carrier hierarchy missing a track's
    // moving_smN child = stock behaviour stands, logged once
    // per record. Never half-drive: Bind requires EVERY track
    // child present before any pose is applied.
    internal static class KeyframePlayer
    {
        internal const string kTag = "[D3Keyframes]";
        private static readonly HashSet<string> s_logged =
            new HashSet<string>();
        private static string s_loggedLevelTag;

        // ---- pure sampler (offline-verifier driven) ----

        // Frame at elapsed seconds into a from->to cycle.
        internal static float FrameAt(float from, float to,
            float cycleS, float elapsed, bool loop)
        {
            if (cycleS <= 0f)
                return to;
            float f = elapsed / cycleS;
            if (loop)
                f = f - (float)Math.Floor(f);
            else
                f = Math.Max(0f, Math.Min(1f, f));
            return from + (to - from) * f;
        }

        // Bracket interpolation (bot completion, Dec 15
        // 2026): D3 polymodel.cpp SetModelAnglesAndPosTimed
        // interpolates between the surrounding SPARSE keys
        // (ticks_between_frames = next key time - current key
        // time). The old sampler step-held RANI and returned
        // Vector3.zero for PANI on non-key frames, so sparse
        // bot tracks snapped to origin / froze then snapped.
        // Now: before the first key hold it, after the last
        // hold it, between keys slerp/lerp by frame fraction.
        // Explicit zero PANI pins and zero-delta RANI hold
        // pins are preserved by the converter, so dataclaw
        // still hits (0,0,0) at frames 7/15/22 and dense
        // tracks sample identically to before.
        // Bracket index (Dec 28 bundle5 squeeze): first key
        // with Frame >= frame, binary search. The linear
        // scan was per track per frame for every near
        // carrier (census top consumer KeyframeMotion
        // 0.48 ms/frame L6); pose values are identical --
        // same bracket, same interpolation. Pure.
        internal static int BracketIndex(float[] frames,
            float frame)
        {
            int lo = 0, hi = frames.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (frames[mid] < frame)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo;
        }

        // Pose-rate tier (Dec 28 bundle5): full rate inside
        // 40 m, 20 Hz pose sampling 40-160 m (cycle clock
        // exact, pose exact at sample times), skip beyond
        // 160 m (squeeze1). Returns min seconds between
        // pose applies; negative = skip pose. Pure.
        internal static float PoseIntervalS(float distSq)
        {
            if (distSq > 160f * 160f)
                return -1f;
            if (distSq > 40f * 40f)
                return 0.05f;
            return 0f;
        }

        private static Quaternion RaniAt(
            D3Sidecar.KeyframeTrackRecord track, float frame)
        {
            if (track.Rani.Count == 0)
                return Quaternion.identity;
            D3Sidecar.KeyframeRaniKey first = track.Rani[0];
            if (frame <= first.Frame)
                return first.CumQuat;
            int lo = 0, hi = track.Rani.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (track.Rani[mid].Frame < frame)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            if (lo >= track.Rani.Count)
                return track.Rani[track.Rani.Count - 1]
                    .CumQuat;
            D3Sidecar.KeyframeRaniKey key = track.Rani[lo];
            D3Sidecar.KeyframeRaniKey prev = track.Rani[lo - 1];
            float span = key.Frame - prev.Frame;
            float t = span > 0f
                ? (frame - prev.Frame) / span : 0f;
            return SlerpManaged(prev.CumQuat, key.CumQuat, t);
        }

        private static Vector3 PaniAt(
            D3Sidecar.KeyframeTrackRecord track, float frame)
        {
            if (track.Pani.Count == 0)
                return Vector3.zero;
            D3Sidecar.KeyframePaniKey first = track.Pani[0];
            if (frame <= first.Frame)
                return first.PosM;
            int lo = 0, hi = track.Pani.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (track.Pani[mid].Frame < frame)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            if (lo >= track.Pani.Count)
                return track.Pani[track.Pani.Count - 1].PosM;
            D3Sidecar.KeyframePaniKey key = track.Pani[lo];
            D3Sidecar.KeyframePaniKey prev = track.Pani[lo - 1];
            float span = key.Frame - prev.Frame;
            float t = span > 0f
                ? (frame - prev.Frame) / span : 0f;
            Vector3 a = prev.PosM;
            Vector3 b = key.PosM;
            return new Vector3(
                a.x + (b.x - a.x) * t,
                a.y + (b.y - a.y) * t,
                a.z + (b.z - a.z) * t);
        }

        // Pose of one submodel track at a fractional frame.
        internal static void SampleTrack(
            D3Sidecar.KeyframeTrackRecord track, float frame,
            out Quaternion rot, out Vector3 pos)
        {
            rot = RaniAt(track, frame);
            pos = PaniAt(track, frame);
        }

        // Managed slerp (Quaternion.Slerp is a Unity ECall and
        // cannot run in the offline reflection harness; this
        // keeps the shipped sampler harness-drivable, the
        // RobotAi pure-decision pattern).
        private static Quaternion SlerpManaged(Quaternion a,
            Quaternion b, float t)
        {
            double dot = a.x * b.x + a.y * b.y + a.z * b.z
                + a.w * b.w;
            if (dot < 0.0)
            {
                b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
                dot = -dot;
            }
            if (dot > 0.9995)
            {
                Quaternion q = new Quaternion(
                    a.x + (b.x - a.x) * t,
                    a.y + (b.y - a.y) * t,
                    a.z + (b.z - a.z) * t,
                    a.w + (b.w - a.w) * t);
                float n = (float)Math.Sqrt(q.x * q.x + q.y * q.y
                    + q.z * q.z + q.w * q.w);
                return n > 0f
                    ? new Quaternion(q.x / n, q.y / n, q.z / n,
                                     q.w / n)
                    : a;
            }
            double theta = Math.Acos(Math.Min(1.0, dot));
            double sin = Math.Sin(theta);
            double wa = Math.Sin((1.0 - t) * theta) / sin;
            double wb = Math.Sin(t * theta) / sin;
            return new Quaternion(
                (float)(a.x * wa + b.x * wb),
                (float)(a.y * wa + b.y * wb),
                (float)(a.z * wa + b.z * wb),
                (float)(a.w * wa + b.w * wb));
        }

        internal static D3Sidecar.KeyframeRecord RecordForGname(
            D3Sidecar.SidecarData data, string gname)
        {
            if (data == null || gname == null)
                return null;
            foreach (D3Sidecar.KeyframeRecord rec in data.Keyframes)
                if (rec.Gname == gname)
                    return rec;
            return null;
        }

        // Playback gate, data-only: only "general" records may
        // be driven. hand_existing would double-drive a hand
        // motion; stock_fallback/no_carrier have no hierarchy.
        internal static bool IsPlayable(
            D3Sidecar.KeyframeRecord rec)
        {
            return rec != null && rec.Playback == "general"
                && rec.Tracks.Count > 0;
        }

        private static void LogOnce(string key, string msg)
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            string tag = data != null ? data.LevelTag : null;
            if (tag != s_loggedLevelTag)
            {
                s_logged.Clear();
                s_loggedLevelTag = tag;
            }
            if (s_logged.Add(key))
                Debug.Log(kTag + " " + msg);
        }

        // Find a carrier: the nearest transform at/near pos that
        // has at least one moving_smN descendant (the poc
        // hierarchy root sits at the emitted prop position).
        private static Transform FindCarrier(Vector3 pos,
            float radius)
        {
            Transform best = null;
            float bestDist = float.MaxValue;
            foreach (Transform t in
                     UnityEngine.Object.FindObjectsOfType<Transform>())
            {
                if (t == null || !t.name.StartsWith("moving_sm")
                    || t.parent == null)
                    continue;
                // Walk to the hierarchy root: the highest
                // ancestor still named moving_smN, then its
                // parent is the carrier.
                Transform node = t;
                while (node.parent != null
                       && node.parent.name.StartsWith("moving_sm"))
                    node = node.parent;
                Transform carrier = node.parent;
                if (carrier == null)
                    continue;
                float d = Vector3.Distance(carrier.position, pos);
                if (d <= radius && d < bestDist)
                {
                    bestDist = d;
                    best = carrier;
                }
            }
            return best;
        }

        // aObjPlayAnim entry: play gname's tracks on the carrier
        // at pos. Returns false (stock stands) for any
        // non-general record or missing carrier.
        internal static bool PlayAt(D3Sidecar.SidecarData data,
            string gname, Vector3 pos, float from, float to,
            float cycleS, bool loop)
        {
            D3Sidecar.KeyframeRecord rec =
                RecordForGname(data, gname);
            if (!IsPlayable(rec))
            {
                LogOnce("play:" + gname,
                    "PlayAt " + gname + " not playable ("
                    + (rec == null ? "no record"
                       : rec.Playback) + "); stock stands");
                return false;
            }
            Transform carrier = FindCarrier(pos, 3f);
            if (carrier == null)
            {
                LogOnce("carrier:" + gname,
                    "PlayAt " + gname + " no moving_sm carrier "
                    + "near " + pos + "; stock stands");
                return false;
            }
            return PlayOn(rec, carrier, from, to, cycleS, loop);
        }

        // aObjPlayAnim by D3 object handle (script-state
        // consumer identity): the record instance carrying the
        // handle gives the carrier position.
        internal static bool PlayByHandle(
            D3Sidecar.SidecarData data, int handle, float from,
            float to, float cycleS, bool loop)
        {
            if (data == null)
                return false;
            foreach (D3Sidecar.KeyframeRecord rec in data.Keyframes)
                foreach (D3Sidecar.KeyframeInstanceRecord inst
                         in rec.Instances)
                    if (inst.Handle == handle && inst.HasPos)
                        return PlayAt(data, rec.Gname, inst.Pos,
                                      from, to, cycleS, loop);
            LogOnce("handle:" + handle,
                "PlayByHandle " + handle
                + " no keyframes instance; stock stands");
            return false;
        }

        // Switch-lever carrier (Dec 21 2026): poc switch
        // prefabs (mine_31 newswitch, mine_32 handleswitchsean)
        // carry ONE "moving" child, not a moving_smN hierarchy.
        // Drive it with the model's single D3 track (sm from the
        // converter census) and supersede the press/twist
        // approximation animators on that carrier -- Dallas
        // aObjPlayAnim is the truth they approximated. The
        // ON_DESTROY links those patches fired already fired at
        // damage time; destroying the animator only ends the
        // pose fight.
        internal static bool PlayMovingChild(
            D3Sidecar.SidecarData data, string gname, Vector3 pos,
            int sm, float from, float to, float cycleS, bool loop)
        {
            D3Sidecar.KeyframeRecord rec =
                RecordForGname(data, gname);
            if (rec == null || rec.Tracks.Count == 0)
            {
                LogOnce("movingchild:" + gname,
                    "PlayMovingChild " + gname +
                    " no keyframes record/tracks; stock stands");
                return false;
            }
            int trackIndex = -1;
            for (int i = 0; i < rec.Tracks.Count; i++)
                if (rec.Tracks[i].Sm == sm)
                    trackIndex = i;
            if (trackIndex < 0)
            {
                LogOnce("movingchild-sm:" + gname,
                    "PlayMovingChild " + gname + " no track sm" +
                    sm + "; stock stands");
                return false;
            }
            Transform best = null;
            float bestDist = 3f;
            foreach (Transform t in
                     UnityEngine.Object.FindObjectsOfType<Transform>())
            {
                if (t == null || t.name != "moving" ||
                    t.parent == null)
                    continue;
                float d = Vector3.Distance(t.parent.position, pos);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = t.parent;
                }
            }
            if (best == null)
            {
                LogOnce("movingchild-carrier:" + gname,
                    "PlayMovingChild " + gname +
                    " no 'moving' carrier near " + pos +
                    "; stock stands");
                return false;
            }
            foreach (MonoBehaviour approx in
                     best.gameObject.GetComponents<MonoBehaviour>())
            {
                if (approx is SwitchTwistAnimator ||
                    approx is HatchPressAnimator)
                {
                    Debug.Log(kTag + " play_anim supersedes " +
                        approx.GetType().Name + " on carrier at " +
                        best.position);
                    UnityEngine.Object.Destroy(approx);
                }
            }
            KeyframeMotion motion =
                best.gameObject.GetComponent<KeyframeMotion>();
            if (motion == null)
                motion = best.gameObject.AddComponent<KeyframeMotion>();
            if (!motion.BindTrack(rec, trackIndex,
                    best.Find("moving")))
                return false;
            motion.Play(from, to, cycleS, loop);
            Debug.Log(kTag + " playing " + gname + " moving-child" +
                " sm" + sm + " frames " + from + "->" + to +
                " over " + cycleS + "s on carrier at " +
                best.position);
            return true;
        }

        // Switch-graft carrier (Dec 22 2026): the record is
        // no_carrier in the sidecar, but SwitchGraft built the
        // exact moving_smN hierarchy, so the playback gate
        // does not apply. Bind still requires every track
        // child (never half-drive).
        internal static bool PlayOnGraft(
            D3Sidecar.KeyframeRecord rec, Transform carrier,
            float from, float to, float cycleS, bool loop)
        {
            if (rec == null || rec.Tracks.Count == 0 ||
                carrier == null)
                return false;
            KeyframeMotion motion =
                carrier.gameObject.GetComponent<KeyframeMotion>();
            if (motion == null)
                motion = carrier.gameObject
                    .AddComponent<KeyframeMotion>();
            if (!motion.Bind(rec))
                return false;
            motion.Play(from, to, cycleS, loop);
            return true;
        }

        internal static bool PlayOn(D3Sidecar.KeyframeRecord rec,
            Transform carrier, float from, float to, float cycleS,
            bool loop)
        {
            if (!IsPlayable(rec) || carrier == null)
                return false;
            KeyframeMotion motion =
                carrier.gameObject.GetComponent<KeyframeMotion>();
            if (motion == null)
                motion = carrier.gameObject
                    .AddComponent<KeyframeMotion>();
            if (!motion.Bind(rec))
            {
                LogOnce("bind:" + rec.Gname,
                    "carrier for " + rec.Gname + " at "
                    + carrier.position
                    + " lacks a track child; stock stands");
                return false;
            }
            motion.Play(from, to, cycleS, loop);
            Debug.Log(kTag + " playing " + rec.Gname + " frames "
                + from + "->" + to + " over " + cycleS + "s"
                + (loop ? " looping" : "")
                + " on carrier at " + carrier.position);
            return true;
        }

        // Prop-transform carrier (Dec 26 2026 L1 rotating
        // lights): the placed prop itself is the moving
        // part -- D3 model has a single sm0 root track and
        // no poc hierarchy (fixedrotatinglight02). Drive the
        // whole prop transform with that track; RotatingLight
        // yields its hand rotation while driven. Refuses
        // (logs, stock stands) when the record has no sm0
        // track -- switch levers (sm1+) never take this route.
        private static readonly HashSet<int> s_driven =
            new HashSet<int>();

        internal static bool IsDriven(Transform t)
        {
            return t != null &&
                s_driven.Contains(t.GetInstanceID());
        }

        internal static bool PlayPropTransform(
            D3Sidecar.SidecarData data, string gname,
            Vector3 pos, float from, float to, float cycleS,
            bool loop)
        {
            D3Sidecar.KeyframeRecord rec =
                RecordForGname(data, gname);
            int trackIndex = -1;
            if (rec != null)
                for (int i = 0; i < rec.Tracks.Count; i++)
                    if (rec.Tracks[i].Sm == 0)
                        trackIndex = i;
            if (rec == null || trackIndex < 0)
            {
                LogOnce("proptransform:" + gname,
                    "PlayPropTransform " + gname +
                    " no sm0 track; stock stands");
                return false;
            }
            Transform best = null;
            float bestDist = 3.5f;
            foreach (Destroyable d in
                     UnityEngine.Object
                         .FindObjectsOfType<Destroyable>())
            {
                if (d == null)
                    continue;
                float dist = Vector3.Distance(
                    d.transform.position, pos);
                if (dist <= bestDist)
                {
                    bestDist = dist;
                    best = d.transform;
                }
            }
            if (best == null)
                foreach (RotatingLight rl in
                         UnityEngine.Object
                             .FindObjectsOfType<RotatingLight>())
                {
                    if (rl == null)
                        continue;
                    float dist = Vector3.Distance(
                        rl.transform.position, pos);
                    if (dist <= bestDist)
                    {
                        bestDist = dist;
                        best = rl.transform;
                    }
                }
            if (best == null)
            {
                LogOnce("proptransform-carrier:" + gname,
                    "PlayPropTransform " + gname +
                    " no prop carrier near " + pos +
                    "; stock stands");
                return false;
            }
            KeyframeMotion motion =
                best.gameObject.GetComponent<KeyframeMotion>();
            if (motion == null)
                motion = best.gameObject
                    .AddComponent<KeyframeMotion>();
            if (!motion.BindSelf(rec, trackIndex))
                return false;
            s_driven.Add(best.GetInstanceID());
            motion.Play(from, to, cycleS, loop);
            Debug.Log(kTag + " playing " + gname +
                " prop-transform sm0 frames " + from + "->" +
                to + " over " + cycleS + "s" +
                (loop ? " looping" : "") + " on prop at " +
                best.position);
            return true;
        }

        // Level census: what the data says vs what can play.
        // No auto-play here -- triggers belong to the owning
        // consumers (TrapdoorMotion, script-state aObjPlayAnim,
        // future bot state machine); this log is the flight
        // evidence that records bound and fallbacks are named.
        internal static void Census()
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Keyframes.Count == 0)
            {
                Debug.Log(kTag + " no keyframes[] records; "
                    + "stock animation stands whole");
                return;
            }
            int general = 0, hand = 0, stock = 0, none = 0;
            int anims = 0, tracks = 0;
            foreach (D3Sidecar.KeyframeRecord rec in data.Keyframes)
            {
                anims += rec.Anims.Count;
                tracks += rec.Tracks.Count;
                if (rec.Playback == "general") general++;
                else if (rec.Playback == "hand_existing") hand++;
                else if (rec.Playback == "stock_fallback") stock++;
                else none++;
            }
            Debug.Log(kTag + " census: " + data.Keyframes.Count
                + " records (" + general + " general, " + hand
                + " hand_existing, " + stock + " stock_fallback, "
                + none + " no_carrier), " + anims
                + " anim ranges, " + tracks + " submodel tracks");
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelKeyframes)]
    public class GameplayManager_StartLevel_Keyframes
    {
        static void Postfix()
        {
            try { KeyframePlayer.Census(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Keyframes] census failed: " + ex);
            }
        }
    }

    // Per-carrier animator. Bind captures each track child's
    // base localPosition; Play drives frame over cycle time;
    // pose = cum_quat rotation + base + PANI offset, the exact
    // hand-motion application shape. One-shot latches the final
    // pose; looping wraps. Re-Play restarts the cycle.
    public class KeyframeMotion : MonoBehaviour
    {
        private D3Sidecar.KeyframeRecord m_rec;
        private Transform[] m_children;
        private Vector3[] m_basePos;
        private float m_from, m_to, m_cycleS, m_elapsed;
        private bool m_loop, m_playing;
        private float m_lastPoseAt = -1f;
        private float m_lastFrame = float.NaN;

        internal bool Bind(D3Sidecar.KeyframeRecord rec)
        {
            if (m_rec == rec && m_children != null)
                return true;
            Transform[] all =
                GetComponentsInChildren<Transform>(true);
            var children = new Transform[rec.Tracks.Count];
            var bases = new Vector3[rec.Tracks.Count];
            for (int i = 0; i < rec.Tracks.Count; i++)
            {
                string name = "moving_sm" + rec.Tracks[i].Sm;
                Transform found = null;
                foreach (Transform t in all)
                    if (t != transform && t.name == name)
                    {
                        found = t;
                        break;
                    }
                if (found == null)
                    return false; // never half-drive
                children[i] = found;
                bases[i] = found.localPosition;
            }
            m_rec = rec;
            m_children = children;
            m_basePos = bases;
            m_trackOnly = -1;
            return true;
        }

        // Single-track bind to an explicit child (switch
        // "moving" lever, Dec 21 2026). Rotation-only when the
        // track has no PANI, so a RANI-only lever never fights
        // a press translation on localPosition.
        internal bool BindTrack(D3Sidecar.KeyframeRecord rec,
            int trackIndex, Transform child)
        {
            if (rec == null || child == null ||
                trackIndex < 0 || trackIndex >= rec.Tracks.Count)
                return false;
            m_rec = rec;
            m_children = new Transform[rec.Tracks.Count];
            m_basePos = new Vector3[rec.Tracks.Count];
            for (int i = 0; i < rec.Tracks.Count; i++)
            {
                m_children[i] = i == trackIndex ? child : null;
                m_basePos[i] = child.localPosition;
            }
            m_trackOnly = trackIndex;
            return true;
        }

        private int m_trackOnly = -1;
        private bool m_selfDrive;
        private Quaternion m_baseRot = Quaternion.identity;

        // Whole-prop drive (Dec 26 2026): the carrier
        // transform itself follows the sm0 track, composed
        // on its placed rotation.
        internal bool BindSelf(D3Sidecar.KeyframeRecord rec,
            int trackIndex)
        {
            if (rec == null || trackIndex < 0 ||
                trackIndex >= rec.Tracks.Count)
                return false;
            if (!m_selfDrive)
                m_baseRot = transform.localRotation;
            m_rec = rec;
            m_children = new Transform[rec.Tracks.Count];
            m_basePos = new Vector3[rec.Tracks.Count];
            for (int i = 0; i < rec.Tracks.Count; i++)
            {
                m_children[i] = i == trackIndex
                    ? transform : null;
                m_basePos[i] = transform.localPosition;
            }
            m_trackOnly = trackIndex;
            m_selfDrive = true;
            return true;
        }

        internal void Play(float from, float to, float cycleS,
            bool loop)
        {
            m_from = from;
            m_to = to;
            m_cycleS = cycleS;
            m_loop = loop;
            m_elapsed = 0f;
            m_playing = true;
            m_lastPoseAt = -1f;
            m_lastFrame = float.NaN;
            Apply(0f);
        }

        internal void Stop()
        {
            m_playing = false;
        }

        // Apply the pose at a fractional frame (also the
        // TrapdoorMotion migration path: its cycle state
        // machine owns timing, this owns the pose).
        internal void ApplyFrame(float frame)
        {
            if (m_rec == null || m_children == null)
                return;
            for (int i = 0; i < m_rec.Tracks.Count; i++)
            {
                if (m_children[i] == null)
                    continue;
                Quaternion rot;
                Vector3 pos;
                KeyframePlayer.SampleTrack(m_rec.Tracks[i], frame,
                                           out rot, out pos);
                m_children[i].localRotation = m_selfDrive
                    ? m_baseRot * rot : rot;
                if (m_rec.Tracks[i].Pani.Count > 0)
                    m_children[i].localPosition =
                        m_basePos[i] + pos;
            }
        }

        private void Apply(float elapsed)
        {
            float frame = KeyframePlayer.FrameAt(m_from,
                m_to, m_cycleS, elapsed, m_loop);
            // Unchanged pose (held cycle / zero span):
            // sampling again is pure waste.
            if (frame == m_lastFrame)
                return;
            m_lastFrame = frame;
            m_lastPoseAt = elapsed;
            ApplyFrame(frame);
        }

        void Update()
        {
            if (!m_playing)
                return;
            try
            {
                m_elapsed += Time.deltaTime;
                // Dec 28 FPS squeeze + bundle5 tiers: far
                // carriers are entity-gated invisible
                // anyway; advance the cycle clock, skip
                // pose sampling beyond 160 m (pose exact
                // on return), 20 Hz pose sampling at
                // 40-160 m, full rate inside 40 m.
                if (GameManager.m_player_ship != null)
                {
                    float interval =
                        KeyframePlayer.PoseIntervalS(
                            (transform.position -
                             GameManager.m_player_ship
                                 .transform.position)
                                .sqrMagnitude);
                    if (interval < 0f)
                    {
                        if (!m_loop &&
                            m_elapsed >= m_cycleS)
                            m_playing = false;
                        return;
                    }
                    if (interval > 0f &&
                        m_lastPoseAt >= 0f &&
                        m_elapsed - m_lastPoseAt <
                            interval &&
                        (m_loop || m_elapsed < m_cycleS))
                        return;
                }
                Apply(m_elapsed);
                if (!m_loop && m_elapsed >= m_cycleS)
                    m_playing = false; // final pose latched
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Keyframes] update failed: " + ex);
                m_playing = false;
            }
        }
    }
}
