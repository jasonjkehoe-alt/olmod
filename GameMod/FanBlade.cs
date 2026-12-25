// FanBlade.cs -- Dec 24 2026 L5 slice C.
//
// Continuous-rotation clutter (cooling fans L8 x17+1, L15
// x1; none placed in L5 -- verified, no fan object or fan
// face texture in level5.d3l). The converter now marks a
// single-axis RANI-only track ending in a real rotation as
// cycle source "continuous_rotation" (d3_keyframes.py);
// before this slice the fans looped frame 0->10 over 30 s
// (59 deg, snap back) through ClutterAnimation, which now
// skips this source. Here each placed instance's
// moving_sm<track> hub rotates continuously about the D3
// track axis at span_deg/cycle_s (coolingfan: 59 deg per
// 0.5 s = 118 deg/s at the 20 fps anim-rate earmark).
//
// Hazard: fan_hazards[] (converters/d3_doorsfan.py) carries
// the Dallas damage-script literal per named fan
// ("Outer Fan A Damage" aObjApplyDamage(it_handle, 0.25);
// DeadlyCoolingShaft 50). Player inside the blade disc
// (radius from the model, axial slab 1.5 m) takes that
// damage on a 0.25 s cooldown -- D3 EVT_COLLIDE cadence is
// not in the data, cooldown is the named earmark. Damage
// type GENERIC, no push (script applies none).
//
// Fail-open: no sidecar/records/carrier = fans stand as
// today, logged with counts.
using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    // After ClutterAnimation (819); literal, shared
    // LevelLifecycle untouched.
    [HarmonyPriority(818)]
    public static class FanBladePatch
    {
        static void Postfix()
        {
            try { FanBlade.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log(FanBlade.kTag +
                    " StartLevel failed (fail open): " +
                    ex.ToString());
            }
        }
    }

    public static class FanBlade
    {
        internal const string kTag = "[FanBlade]";
        internal const float kHazardCooldownS = 0.25f;
        internal const float kAxialSlabM = 1.5f;

        internal class Spinner
        {
            public Transform Hub;
            public Vector3 Axis;
            public float DegPerS;
            public float PhaseDeg;
        }

        internal class Hazard
        {
            public Vector3 Pos;
            public Vector3 Axis;
            public float RadiusM;
            public float Damage;
            public string Name;
            public float NextHitTime;
        }

        private static readonly List<Spinner> s_spinners =
            new List<Spinner>();
        private static readonly List<Hazard> s_hazards =
            new List<Hazard>();
        private static GameObject s_driver;
        private static float s_startTime;

        // Pure: degrees at elapsed seconds. Harness-driven.
        internal static float AngleAt(float degPerS,
            float phaseDeg, float elapsedS)
        {
            return phaseDeg + degPerS * elapsedS;
        }

        // Pure: blade-disc contact test. Harness-driven.
        internal static bool InDisc(Vector3 player,
            Vector3 centre, Vector3 axis, float radiusM,
            float axialSlabM)
        {
            Vector3 d = player - centre;
            float axial = Vector3.Dot(d, axis);
            if (Math.Abs(axial) > axialSlabM)
                return false;
            Vector3 radial = d - axis * axial;
            return radial.sqrMagnitude <= radiusM * radiusM;
        }

        internal static void StartLevel()
        {
            s_spinners.Clear();
            s_hazards.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Root == null)
                return;
            s_startTime = Time.time;

            // Spinners from keyframes[] continuous records.
            var kf = data.Root["keyframes"] as
                Newtonsoft.Json.Linq.JArray;
            if (kf != null)
                foreach (Newtonsoft.Json.Linq.JObject rec
                         in kf)
                    BindRecord(rec);

            // Hazards from fan_hazards[].
            var hz = data.Root["fan_hazards"] as
                Newtonsoft.Json.Linq.JArray;
            if (hz != null)
                foreach (Newtonsoft.Json.Linq.JObject rec
                         in hz)
                {
                    Vector3 pos = JPos(rec["pos"]);
                    Vector3 axis = Vector3.forward;
                    var rot = rec["rotation"] as
                        Newtonsoft.Json.Linq.JArray;
                    if (rot != null && rot.Count >= 11)
                        axis = new Vector3((float)rot[8],
                            (float)rot[9], (float)rot[10]);
                    if (axis.sqrMagnitude < 0.25f)
                        axis = Vector3.forward;
                    s_hazards.Add(new Hazard
                    {
                        Pos = pos,
                        Axis = axis.normalized,
                        RadiusM = rec["radius_m"] != null
                            ? (float)rec["radius_m"] : 2f,
                        Damage = rec["damage"] != null
                            ? (float)rec["damage"] : 0f,
                        Name = (string)rec["d3_name"] ?? "fan",
                    });
                }
            if (s_spinners.Count == 0 && s_hazards.Count == 0)
                return;
            Debug.Log(kTag + " spinners " + s_spinners.Count +
                " hazards " + s_hazards.Count + ".");
            s_driver = new GameObject("FanBladeDriver");
            s_driver.AddComponent<FanBladeDriver>();
            Tick();
        }

        private static void BindRecord(
            Newtonsoft.Json.Linq.JObject rec)
        {
            var cycle = rec["cycle_anim"] as
                Newtonsoft.Json.Linq.JObject;
            if (cycle == null ||
                (string)cycle["source"] !=
                    "continuous_rotation")
                return;
            var poc = rec["poc"] as
                Newtonsoft.Json.Linq.JObject;
            if (poc == null ||
                (string)poc["playback"] != "general")
                return;
            var tracks = rec["tracks"] as
                Newtonsoft.Json.Linq.JArray;
            if (tracks == null || tracks.Count != 1)
                return;
            var track = tracks[0] as
                Newtonsoft.Json.Linq.JObject;
            var rani = track["rani"] as
                Newtonsoft.Json.Linq.JArray;
            if (rani == null || rani.Count < 2)
                return;
            int sm = track["sm"] != null
                ? (int)track["sm"] : 0;
            var last = rani[rani.Count - 1] as
                Newtonsoft.Json.Linq.JObject;
            var q = last["cum_quat"] as
                Newtonsoft.Json.Linq.JArray;
            if (q == null || q.Count < 4)
                return;
            Vector3 axis = new Vector3((float)q[0],
                (float)q[1], (float)q[2]);
            float qw = Math.Abs((float)q[3]);
            if (axis.sqrMagnitude < 1e-6f)
                return;
            // Sign: rotation direction from the quat vector
            // part; angle magnitude from w.
            float spanDeg = cycle["span_deg"] != null
                ? (float)cycle["span_deg"]
                : 2f * (float)(Math.Acos(
                    Math.Min(1f, qw)) * 180.0 / Math.PI);
            float cycleS = cycle["cycle_s"] != null
                ? (float)cycle["cycle_s"] : 0.5f;
            if (cycleS <= 0f)
                return;
            float degPerS = spanDeg / cycleS;
            string childName = "moving_sm" + sm;
            var instances = rec["instances"] as
                Newtonsoft.Json.Linq.JArray;
            if (instances == null)
                return;
            var used = new HashSet<int>();
            int bound = 0;
            foreach (Newtonsoft.Json.Linq.JObject inst
                     in instances)
            {
                Vector3 pos = JPos(inst["pos"]);
                Transform hub = FindHub(childName, pos, used);
                if (hub == null)
                {
                    Debug.Log(kTag + " MISSING carrier for " +
                        (string)rec["gname"] + " at " + pos +
                        " (prefab not placed?).");
                    continue;
                }
                used.Add(hub.GetInstanceID());
                int handle = inst["handle"] != null
                    ? (int)inst["handle"] : 0;
                s_spinners.Add(new Spinner
                {
                    Hub = hub,
                    Axis = axis.normalized,
                    DegPerS = degPerS,
                    PhaseDeg = (Math.Abs(handle) % 360),
                });
                bound++;
            }
            Debug.Log(kTag + " " + (string)rec["gname"] +
                ": bound " + bound + "/" + instances.Count +
                " spinner(s) at " + degPerS.ToString("F1") +
                " deg/s about " + axis.normalized + ".");
        }

        private static Transform FindHub(string childName,
            Vector3 pos, HashSet<int> used)
        {
            Transform best = null;
            float bestDist = 3.0f;
            foreach (Transform t in
                     UnityEngine.Object
                         .FindObjectsOfType<Transform>())
            {
                if (t == null || t.name != childName)
                    continue;
                if (used.Contains(t.GetInstanceID()))
                    continue;
                // Hub sits at the placed instance position
                // (carrier root may be the hub's parent).
                float d = Vector3.Distance(pos, t.position);
                Transform root = t;
                while (root.parent != null &&
                       root.parent.name.StartsWith(
                           "moving_sm"))
                    root = root.parent;
                if (root.parent != null)
                    d = Math.Min(d, Vector3.Distance(
                        pos, root.parent.position));
                if (d < bestDist)
                {
                    bestDist = d;
                    best = t;
                }
            }
            return best;
        }

        private static Vector3 JPos(
            Newtonsoft.Json.Linq.JToken t)
        {
            var a = t as Newtonsoft.Json.Linq.JArray;
            if (a == null || a.Count < 3) return Vector3.zero;
            return new Vector3((float)a[0], (float)a[1],
                (float)a[2]);
        }

        internal static void Tick()
        {
            float elapsed = Time.time - s_startTime;
            foreach (Spinner s in s_spinners)
            {
                if (s.Hub == null)
                    continue;
                if (!s.Hub.gameObject.activeInHierarchy)
                    continue;
                s.Hub.localRotation = Quaternion.AngleAxis(
                    AngleAt(s.DegPerS, s.PhaseDeg, elapsed),
                    s.Axis);
            }
            if (s_hazards.Count == 0)
                return;
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null)
                return;
            Vector3 playerPos = ship.transform.position;
            foreach (Hazard h in s_hazards)
            {
                if (h.Damage <= 0f ||
                    Time.time < h.NextHitTime)
                    continue;
                if (!InDisc(playerPos, h.Pos, h.Axis,
                        h.RadiusM, kAxialSlabM))
                    continue;
                h.NextHitTime = Time.time + kHazardCooldownS;
                Vector3 dir = playerPos - h.Pos;
                if (dir.sqrMagnitude > 0.0001f)
                    dir.Normalize();
                else
                    dir = Vector3.up;
                ship.ApplyDamage(new DamageInfo
                {
                    owner = s_driver,
                    damage = h.Damage,
                    stun_multiplier = 0f,
                    push_force = 0f,
                    push_torque = 0f,
                    pos = h.Pos,
                    push_dir = dir,
                    type = DamageType.GENERIC,
                    weapon = ProjPrefab.none,
                });
                Debug.Log(kTag + " " + h.Name +
                    " blade hit dmg=" + h.Damage + ".");
            }
        }
    }

    public class FanBladeDriver : MonoBehaviour
    {
        private void Update()
        {
            try { FanBlade.Tick(); }
            catch (Exception ex)
            {
                Debug.Log(FanBlade.kTag +
                    " driver failed: " + ex.Message);
                enabled = false;
            }
        }
    }
}
