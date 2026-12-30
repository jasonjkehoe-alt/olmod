// MaybeFireIndexFix.cs -- the fix for the MaybeFire IndexOutOfRange
// storm (Dec 5). NOT a blanket try/catch around MaybeFire.
//
// PROVEN MECHANISM (IL of the real Assembly-CSharp.dll v1.1.1886.0,
// probes IlProbe6/7/8/9):
//
//   1. RobotManager.SpawnNewRobotNoParent instantiates the robot
//      (Awake runs; fire_pos is still the STOCK length-4 array from
//      the poc prefab), then -- because SpawnRobotFromMatcen passes
//      arg2 = 1 (true) -- calls `callvirt SaveLoadBase.Start`.
//   2. Robot.Start is a VIRTUAL OVERRIDE of SaveLoadBase.Start, so
//      that callvirt DISPATCHES to Robot.Start, synchronously, DURING
//      the spawn -- before SpawnRobotFromMatcen returns and before
//      the graft Postfix runs.
//   3. Robot.Start -> PrepareToFight -> InitFirePosIndex(num=4):
//      index = Random.Range(0, num/2) * 2 = Random.Range(0,2) * 2,
//      i.e. 0 or 2 with 50/50 probability. The index is set while
//      the array is still length 4, so 2 is a VALID index at that
//      moment.
//   4. SpawnRobotFromMatcen returns; the graft Postfix
//      (MatcenD3BotFix) replaces fire_pos with [root, root]
//      (length 2) but does NOT reset fire_pos_index. A robot that
//      drew 2 now has fire_pos_index = 2 on a length-2 array.
//   5. First MaybeFire: the PAIRED_BURST case does the BARE read
//      fire_pos[fire_pos_index] (IL_0527) -- no modulo -- and
//      throws IndexOutOfRangeException. The throw happens BEFORE
//      the method's end-update (index+2) % Len (IL_08D0), so the
//      index is never normalised and the SAME read throws EVERY
//      frame until the robot dies. That is the storm: 1,505 throws
//      in ~9 s from one matcen-spawned RECOILB (finalizer flight).
//
// Why PAIRED_BURST does not advance the index by itself: the case
// at IL_0514 fires the pair and does NOT update the index; the
// end-update is (index+2) % Len, which is modulo-safe. ALL
// in-MaybeFire updates are modulo or Random.Range(0,Len) -- none
// can produce 2 with Len 2. The ONLY writer that can produce 2 is
// InitFirePosIndex with num=4. The earlier "PAIRED_BURST advances
// the index by 2 per pair and the read doesn't wrap it" suspect is
// REFUTED. The fix therefore closes the hole at the read, not at
// a phantom increment.
//
// THE FIX -- two parts, both general rules, no hand-fed values:
//
//   (a) A Harmony Prefix on Robot.MaybeFire normalises
//       fire_pos_index into [0, fire_pos.Length) BEFORE the
//       original runs (index %= Length, negative-safe). It runs
//       before EVERY bare read in MaybeFire -- PAIRED_BURST and
//       every other distribution -- so it fixes the index
//       regardless of which writer produced it and which
//       distribution reads it. Robots whose index is already in
//       range are untouched (no behaviour change for healthy
//       robots). Null / empty fire_pos is left alone (the
//       original throws as before -- a genuinely empty array is a
//       different bug and must stay visible). The Prefix is void,
//       so the original ALWAYS runs; the robot fires its pairs.
//       It logs once per robot when it wraps an index, so the
//       flight log proves the fix engaged.
//   (b) The matcen graft resets fire_pos_index to 0 after
//       replacing fire_pos (defence in depth for the shrink
//       path: the array is replaced, so the index is reset with
//       it). See MatcenD3BotFix.cs GraftSquidBody.
//
// The probes stay live (MaybeFireProbe Prefix, MaybeFireFinalizer,
// light probe): the verification flight confirms 0 THROW lines
// and 0 IndexOutOfRangeExceptions with the probes still running.
//
// Additive patch plus one line in the graft: one new file, one
// .csproj Compile line, one call in GraftSquidBody. No existing
// patch is modified, no gameplay behaviour changes for healthy
// robots. Fail-open throughout.

using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    public static class MaybeFireIndexFix
    {
        private const string kTag = "[MAYBEFIRE FIX]";

        // Robot instance ids already logged once for a wrap, so one
        // wrapping robot writes one line instead of one per frame.
        private static readonly HashSet<int> s_logged = new HashSet<int>();

        // fire_pos_index is a PRIVATE field on Robot; read/write it
        // via cached reflection (same pattern as the probes). -1
        // means "unreadable" (never a real index).
        private static FieldInfo s_firePosIndexField = null;
        private static bool s_firePosIndexLookedUp = false;

        // The wrap, as a pure function: index into [0, length).
        // length <= 0 returns the index unchanged (caller leaves
        // null/empty fire_pos alone). Negative-safe.
        internal static int NormalizeIndex(int index, int length)
        {
            if (length <= 0)
                return index;
            int r = index % length;
            if (r < 0)
                r += length;
            return r;
        }

        private static FieldInfo FirePosIndexField()
        {
            if (!s_firePosIndexLookedUp)
            {
                s_firePosIndexLookedUp = true;
                s_firePosIndexField = typeof(Robot).GetField("fire_pos_index", BindingFlags.NonPublic | BindingFlags.Instance);
            }
            return s_firePosIndexField;
        }

        private static int GetFirePosIndex(Robot robot)
        {
            try
            {
                FieldInfo f = FirePosIndexField();
                if (f == null)
                    return -1;
                object v = f.GetValue(robot);
                if (v is int)
                    return (int)v;
                return -1;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private static bool SetFirePosIndex(Robot robot, int index)
        {
            try
            {
                FieldInfo f = FirePosIndexField();
                if (f == null)
                    return false;
                f.SetValue(robot, index);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Reset fire_pos_index to 0. Called by the matcen graft
        // (MatcenD3BotFix.GraftSquidBody) right after it replaces
        // fire_pos: the array is replaced, so the index is reset
        // with it. Fail-open: returns false if the field is
        // unreadable; the MaybeFire Prefix is the primary fix.
        // Dec 30 Wave D exact gunpoint: point the stock
        // MaybeFire read at the D3 gunpoint slot for this
        // battery step. Bounds-checked, fail-open.
        public static bool SetExactFirePosIndex(Robot robot,
            int index)
        {
            if (robot == null || robot.fire_pos == null
                || index < 0
                || index >= robot.fire_pos.Length)
                return false;
            return SetFirePosIndex(robot, index);
        }

        public static bool ResetFirePosIndex(Robot robot)
        {
            if (robot == null)
                return false;
            return SetFirePosIndex(robot, 0);
        }

        // Normalise the robot's fire_pos_index into range, if it is
        // out of range. Returns true when it changed the index
        // (old/new/len reported); false when nothing was done
        // (in range, null/empty fire_pos, or unreadable). Never
        // throws.
        internal static bool TryNormalizeFirePosIndex(Robot robot, out int oldIndex, out int newIndex, out int len)
        {
            oldIndex = -1;
            newIndex = -1;
            len = -1;
            if (robot == null)
                return false;
            Transform[] fp = null;
            try { fp = robot.fire_pos; }
            catch (Exception) { return false; }
            if (fp == null || fp.Length == 0)
                return false;
            len = fp.Length;
            int idx = GetFirePosIndex(robot);
            if (idx < 0)
                return false;
            oldIndex = idx;
            newIndex = NormalizeIndex(idx, len);
            if (newIndex == idx)
                return false;
            if (!SetFirePosIndex(robot, newIndex))
                return false;
            return true;
        }

        // Prefix on Robot.MaybeFire -- runs before the original,
        // normalises fire_pos_index into range so the bare reads
        // (PAIRED_BURST IL_0527 and the other per-distribution
        // reads) cannot throw on a stale index. Void, so the
        // original ALWAYS runs; the robot fires its pairs.
        [HarmonyPatch(typeof(Robot), "MaybeFire")]
        public static class MaybeFirePatch
        {
            static void Prefix(Robot __instance)
            {
                try
                {
                    MaybeFireIndexFix.NormalizeBeforeFire(__instance);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " prefix failed (fail open): " + ex.ToString());
                }
            }
        }

        // Postfix on GameplayManager.StartLevel -- one line per level
        // load so the flight log proves the fix is active (same
        // pattern as the probes).
        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelMaybeFireIndexFix)]
        public static class StartLevelPatch
        {
            static void Postfix()
            {
                try
                {
                    Debug.Log(kTag + " fix loaded -- MaybeFire fire_pos_index wrapped (index %= Length) before every read; graft resets index to 0 after replacing fire_pos; probes still live");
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

        // The per-call normalise: wrap the index if out of range,
        // log once per robot when a wrap happens (proof the fix
        // engaged, without spamming the log once per frame).
        internal static void NormalizeBeforeFire(Robot robot)
        {
            if (robot == null)
                return;
            int oldIndex, newIndex, len;
            if (!TryNormalizeFirePosIndex(robot, out oldIndex, out newIndex, out len))
                return;
            int id = 0;
            try { id = robot.GetInstanceID(); }
            catch (Exception) { return; }
            if (s_logged.Contains(id))
                return;
            s_logged.Add(id);
            string type = "n/a";
            try { type = robot.robot_type.ToString() + "(" + ((int)robot.robot_type) + ")"; }
            catch (Exception) { }
            string name = "n/a";
            try { name = robot.name; }
            catch (Exception) { }
            string pos = "n/a";
            try { pos = FmtVec(robot.transform.position); }
            catch (Exception) { }
            string dist = "n/a";
            try { dist = robot.m_firing_distribution.ToString(); }
            catch (Exception) { }
            Debug.Log(kTag + " WRAPPED type=" + type
                + " name=" + name
                + " pos=" + pos
                + " distribution=" + dist
                + " fire_pos_len=" + len
                + " fire_pos_index " + oldIndex + " -> " + newIndex
                + " (stale index from InitFirePosIndex num=4 draw during spawn; array shrunk to " + len + " by graft)");
        }
    }
}
