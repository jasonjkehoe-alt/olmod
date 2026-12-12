// DEBUG BUILD ONLY (Phase 3, Jason Dec 10 decision): diagnostic
// probe -- compiled only in the Debug configuration, absent
// from the shipped Release DLL. See LevelLifecycle.cs.
#if DEBUG
// MaybeFireFinalizer.cs -- logging-only Finalizer probe that catches
// the MaybeFire storm's throw itself (Dec 5).
//
// Proven (investigation maybefire-storm-investigation-2026-12-05.md):
// the throw is fire_pos[fire_pos_index] on a robot whose fire_pos
// has Length == 0 -- every fire_pos read in the real Robot.MaybeFire()
// is modulo fire_pos.Length, so it can only throw when the array is
// empty. But the Prefix probe (MaybeFireProbe.cs) saw ZERO robots
// with an empty fire_pos while the storm threw 7,744 times in the
// Dec 5 probe flight, and the matcen is cleared at runtime (17/17
// spawns, fire_pos_len=2). The live evidence contradicts the static
// conclusion -- either the array is emptied between the Prefix and
// the throw, or the throw is not from fire_pos at all.
//
// This probe settles that fork. A Harmony Finalizer on
// Robot.MaybeFire runs when the original THROWS (__exception != null)
// and logs the robot's state AT THAT EXACT MOMENT: exception type,
// type, name, position, segment, m_init_hidden, m_spawned_by_matcen,
// fire_pos (null? Length), fire_pos_index, m_fire_projectile,
// m_firing_distribution, and the first stack frame if available.
// Throttled to once per robot per second so the log stays readable.
//
// CRITICAL: the Finalizer must NEVER swallow the exception. It is a
// void Finalizer that never assigns __exception (it is passed by
// value, not ref) and never returns an Exception, so the exception
// propagates EXACTLY as before -- the storm still throws and logs as
// before; this probe only reads state at the throw.
//
// Additive patch only: one new file, one .csproj Compile line. No
// existing patch is modified, no gameplay behaviour is changed -- the
// probe only reads state and logs. Fail-open throughout.

using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    public static class MaybeFireFinalizerPatch
    {
        private const string kTag = "[MAYBEFIRE FINALIZER]";
        private const float kThrottleSeconds = 1.0f;

        // Last log time per robot instance (instance id -> Time.time),
        // so one throwing robot writes at most one line per second
        // instead of one per frame (~60/s each) while the storm runs.
        private static readonly Dictionary<int, float> s_lastLog = new Dictionary<int, float>();

        // fire_pos_index is a PRIVATE field on Robot; read it via
        // cached reflection. -1 means "unreadable" (never a real index).
        private static FieldInfo s_firePosIndexField = null;
        private static bool s_firePosIndexLookedUp = false;

        // Finalizer on Robot.MaybeFire -- runs after the original,
        // whether it returned normally or threw. __exception is null
        // when the original did not throw; we only log when it did.
        // Void, __exception passed by value, never assigned: the
        // exception propagates exactly as before. The storm still
        // throws; this probe only reads state at the throw.
        [HarmonyPatch(typeof(Robot), "MaybeFire")]
        public static class MaybeFireFinalizer
        {
            static void Finalizer(Robot __instance, Exception __exception)
            {
                try
                {
                    MaybeFireFinalizerPatch.CheckThrow(__instance, __exception);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " finalizer failed (fail open): " + ex.ToString());
                }
            }
        }

        // Postfix on GameplayManager.StartLevel -- one line per level
        // load so the flight log proves the probe is active (same
        // pattern as LiveLightProbe.cs and MaybeFireProbe.cs).
        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelProbeMaybeFireFinalizer)]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try
                {
                    Debug.Log(kTag + " probe loaded -- logging robot state at the moment MaybeFire throws (type, name, position, seg, hidden, matcen, fire_pos, fire_pos_index); the storm still throws, the log names the thrower");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " level-load hook failed (fail open): " + ex.ToString());
                }
            }
        }

        internal static string FmtVec(Vector3 v)
        {
            return "(" + v.x.ToString("F1") + "," + v.y.ToString("F1") + "," + v.z.ToString("F1") + ")";
        }

        private static int FirePosIndex(Robot robot)
        {
            try
            {
                if (!s_firePosIndexLookedUp)
                {
                    s_firePosIndexLookedUp = true;
                    s_firePosIndexField = typeof(Robot).GetField("fire_pos_index", BindingFlags.NonPublic | BindingFlags.Instance);
                }
                if (s_firePosIndexField == null)
                    return -1;
                object v = s_firePosIndexField.GetValue(robot);
                if (v is int)
                    return (int)v;
                return -1;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        // The throw check: log once per robot per second, only when
        // MaybeFire actually threw (__exception != null). Silent for
        // healthy calls. Records the robot's state at the throw, so
        // the log settles whether fire_pos is empty at the throw or
        // the throw comes from a different array entirely.
        internal static void CheckThrow(Robot robot, Exception ex)
        {
            if (robot == null || ex == null)
                return;
            int id = 0;
            try { id = robot.GetInstanceID(); }
            catch (Exception) { return; }
            float now = 0f;
            try { now = Time.time; }
            catch (Exception) { }
            float last;
            if (s_lastLog.TryGetValue(id, out last) && now - last < kThrottleSeconds)
                return;
            s_lastLog[id] = now;
            string excType = "n/a";
            try { excType = ex.GetType().Name; }
            catch (Exception) { }
            string stack = "n/a";
            try
            {
                string st = ex.StackTrace;
                if (!string.IsNullOrEmpty(st))
                {
                    int nl = st.IndexOf('\n');
                    stack = (nl >= 0 ? st.Substring(0, nl) : st).Trim();
                    if (stack.Length > 240)
                        stack = stack.Substring(0, 240);
                }
            }
            catch (Exception) { }
            string type = "n/a";
            try { type = robot.robot_type.ToString() + "(" + ((int)robot.robot_type) + ")"; }
            catch (Exception) { }
            string name = "n/a";
            try { name = robot.name; }
            catch (Exception) { }
            string pos = "n/a";
            try { pos = FmtVec(robot.transform.position); }
            catch (Exception) { }
            string seg = "n/a";
            try { seg = robot.SegmentIndex.ToString(); }
            catch (Exception) { }
            string hidden = "n/a";
            try { hidden = robot.m_init_hidden.ToString(); }
            catch (Exception) { }
            string spawnedBy = "null";
            try
            {
                RobotMatcen m = robot.m_spawned_by_matcen;
                if (m != null)
                {
                    string mpos = "n/a";
                    try { if (m.transform != null) mpos = FmtVec(m.transform.position); }
                    catch (Exception) { }
                    spawnedBy = "matcen@" + mpos;
                }
            }
            catch (Exception) { }
            string fp = "n/a";
            try
            {
                Transform[] arr = robot.fire_pos;
                fp = (arr == null) ? "null" : arr.Length.ToString();
            }
            catch (Exception) { }
            string fpi = "n/a";
            try
            {
                int idx = FirePosIndex(robot);
                if (idx >= 0)
                    fpi = idx.ToString();
            }
            catch (Exception) { }
            string proj = "n/a";
            try { proj = robot.m_fire_projectile.ToString(); }
            catch (Exception) { }
            string dist = "n/a";
            try { dist = robot.m_firing_distribution.ToString(); }
            catch (Exception) { }
            Debug.Log(kTag + " THROW exc=" + excType
                + " type=" + type
                + " name=" + name
                + " pos=" + pos
                + " seg=" + seg
                + " hidden=" + hidden
                + " spawned_by=" + spawnedBy
                + " fire_pos_len=" + fp
                + " fire_pos_index=" + fpi
                + " projectile=" + proj
                + " distribution=" + dist
                + " stack=" + stack
                + " t=" + now.ToString("F1"));
        }
    }
}
#endif // DEBUG
