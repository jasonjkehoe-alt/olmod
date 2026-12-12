// DEBUG BUILD ONLY (Phase 3, Jason Dec 10 decision): diagnostic
// probe -- compiled only in the Debug configuration, absent
// from the shipped Release DLL. See LevelLifecycle.cs.
#if DEBUG
// MaybeFireProbe.cs -- logging-only probe that names the MaybeFire
// storm's throwing robot (Dec 5).
//
// Proven (investigation maybefire-storm-investigation-2026-12-05.md):
// the throw is fire_pos[fire_pos_index] on a robot whose fire_pos
// has Length == 0 -- every fire_pos read in the real Robot.MaybeFire()
// is modulo fire_pos.Length, so it can only throw when the array is
// empty. Every robot checkable statically is clean (77/77 placed bots
// have Cmd 10 fire_pos length 2; matcen grafts 14/14), so the empty
// array comes from a runtime step static analysis cannot see.
//
// This probe is identification only. A Harmony Prefix on
// Robot.MaybeFire logs, once per robot per second, every robot with
// an empty fire_pos: type, name, position, segment, m_init_hidden,
// m_spawned_by_matcen, fire_pos.Length, fire_pos_index,
// m_fire_projectile, m_firing_distribution. The Prefix returns void,
// so the original ALWAYS runs -- the storm still throws, and the log
// names the thrower. It never swallows or guards the throw (no
// blanket guard; that would mask the cause).
//
// A second Postfix on Robot.SpawnRobotFromMatcen (ordered AFTER the
// graft, same HarmonyAfter class-name pattern the graft uses for the
// v1 skin) logs each spawned bot's fire_pos.Length immediately after
// spawn, so the matcen path is confirmed or cleared at runtime too.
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
    public static class MaybeFireProbePatch
    {
        private const string kTag = "[MAYBEFIRE PROBE]";
        private const float kThrottleSeconds = 1.0f;

        // Last log time per robot instance (instance id -> Time.time),
        // so one throwing robot writes at most one line per second
        // instead of one per frame (~60/s each).
        private static readonly Dictionary<int, float> s_lastLog = new Dictionary<int, float>();

        // fire_pos_index is a PRIVATE field on Robot; read it via
        // cached reflection. -1 means "unreadable" (never a real index).
        private static FieldInfo s_firePosIndexField = null;
        private static bool s_firePosIndexLookedUp = false;

        // Prefix on Robot.MaybeFire -- runs before the original, logs
        // only, returns void so the original ALWAYS runs.
        [HarmonyPatch(typeof(Robot), "MaybeFire")]
        public static class MaybeFirePatch
        {
            static void Prefix(Robot __instance)
            {
                try
                {
                    MaybeFireProbePatch.CheckThrower(__instance);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " prefix failed (fail open): " + ex.ToString());
                }
            }
        }

        // Postfix on GameplayManager.StartLevel -- one line per level
        // load so the flight log proves the probe is active (same
        // pattern as LiveLightProbe.cs).
        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelProbeMaybeFire)]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try
                {
                    Debug.Log(kTag + " probe loaded -- logging robots with empty fire_pos (type, name, position, seg, hidden, matcen, fire_pos_index); the storm still throws, the log names the thrower");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " level-load hook failed (fail open): " + ex.ToString());
                }
            }
        }

        // Postfix on Robot.SpawnRobotFromMatcen -- runs AFTER the
        // graft (HarmonyAfter the graft patch class, the same
        // class-name pattern the graft uses for the v1 skin), so it
        // measures the spawned bot's FINAL fire_pos.
        [HarmonyPatch(typeof(Robot), "SpawnRobotFromMatcen")]
        [HarmonyAfter("GameMod.MatcenD3BotFix+SpawnRobotFromMatcenPatch")]
        public static class SpawnRobotFromMatcenPatch
        {
            static void Postfix(Vector3 spawn_position, Quaternion spawn_orient, int robot_type_1, int robot_type_2, RobotMatcen matcen)
            {
                try
                {
                    MaybeFireProbePatch.CheckSpawn(matcen);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " spawn check failed (fail open): " + ex.ToString());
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

        // The MaybeFire check: log once per robot per second, only
        // when fire_pos is null or empty. Silent for healthy robots.
        internal static void CheckThrower(Robot robot)
        {
            if (robot == null)
                return;
            Transform[] fp = null;
            try { fp = robot.fire_pos; }
            catch (Exception) { return; }
            if (fp != null && fp.Length != 0)
                return;
            int len = (fp == null) ? -1 : fp.Length;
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
            Debug.Log(kTag + " EMPTY fire_pos len=" + len
                + " type=" + type
                + " name=" + name
                + " pos=" + pos
                + " seg=" + seg
                + " hidden=" + hidden
                + " spawned_by=" + spawnedBy
                + " fire_pos_index=" + fpi
                + " projectile=" + proj
                + " distribution=" + dist
                + " t=" + now.ToString("F1"));
        }

        // The matcen spawn check: one line per spawn, recording the
        // spawned bot's fire_pos.Length after the graft has run.
        internal static void CheckSpawn(RobotMatcen matcen)
        {
            if (matcen == null)
                return;
            string mpos = "n/a";
            try { if (matcen.transform != null) mpos = FmtVec(matcen.transform.position); }
            catch (Exception) { }
            Robot robot = null;
            try { robot = MatcenSkinFix.FindSpawnedRobot(matcen); }
            catch (Exception) { return; }
            if (robot == null)
            {
                Debug.Log(kTag + " SPAWN matcen=" + mpos + " robot=NOT FOUND");
                return;
            }
            int len = -1;
            try
            {
                Transform[] fp = robot.fire_pos;
                len = (fp == null) ? -1 : fp.Length;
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
            Debug.Log(kTag + " SPAWN matcen=" + mpos
                + " type=" + type
                + " name=" + name
                + " pos=" + pos
                + " fire_pos_len=" + len);
        }
    }
}
#endif // DEBUG
