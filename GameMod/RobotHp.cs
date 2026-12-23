using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Robot HP consumer (Wave 1C, Dec 13 2026): per-instance
    // D3 hit_points from the sidecar robots[] section,
    // generalizing SwatterHp (which stays as the fallback for
    // older sidecars without robots[]; both set Swatter 500,
    // idempotent).
    //
    // Why per-instance: robotdata HP is per enemy_type, and
    // types are shared (DRONEA = Orbot 20 and 18 other D3
    // bots; GRUNTA = RAS1 55, Lev0specialRAS 7, Swatter 500).
    // Stock robotdata values were wrong for most of the
    // roster (Squidnew RECOILB 220 vs D3 50, Orbot DRONEA 60
    // vs D3 20, Scrubber RECOILA 130 vs D3 10).
    //
    // Application points, all idempotent exact sets:
    //   - RobotManager.ReadPresetData postfix (level init /
    //     restart; stock clobbers m_hp from robotdata there).
    //   - Robot.Start postfix (after MakeRobotSuper/Variant
    //     scale HP in Start -- superthief is a super CLAWBOTB
    //     and must land on exactly 800, not 800 scaled).
    //     Guarded by DecideHp so a save-loaded damaged robot
    //     is not healed: only m_hp_starting is corrected and
    //     current HP is clamped, never raised.
    //   - Robot.RevealRobot postfix (lockdown reveal applies
    //     super/variant scaling to hidden bots).
    //   - Robot.SpawnRobotFromMatcen postfix (matcen prods;
    //     identity by the sidecar matcens[] prod names, same
    //     rule as BotWeapons, plus a typed disambiguation
    //     when the two prods differ).
    // Identity is typed-then-nearest against robots[]
    // instances (enemy_type must match, nearest instance
    // wins, greedy by distance at level scan so close pairs
    // claim correctly -- BotWeapons latch pattern). No bound
    // sidecar / no robots[] = stock HP stands.
    internal static class RobotHp
    {
        private const string kTag = "[D3RobotHp]";
        private const float kMatchTolerance = 6f;

        // instanceID -> applied HP, for Reveal/re-apply.
        private static readonly Dictionary<int, int> s_latched =
            new Dictionary<int, int>();
        private static string s_latchedLevelTag;

        // Pure HP decision (offline-verifier driven): given a
        // robot's current/starting HP and the D3 target,
        // return the pair to write. Undamaged (current >=
        // starting, incl. fresh spawn after super/variant
        // scaling and ReadPresetData resets) lands exactly on
        // target. Damaged (save-load) keeps its current HP,
        // clamped to the target, with starting corrected --
        // never healed by the patch.
        internal static void DecideHp(float current, float starting,
            int target, out float newCurrent, out float newStarting)
        {
            newStarting = target;
            if (current >= starting)
                newCurrent = target;
            else
                newCurrent = Math.Min(current, target);
        }

        // Pure matcen-prod choice (offline-verifier driven):
        // both slots the same gname wins; differing slots win
        // only when exactly one prod's record enemy_type
        // matches the spawned robot type; otherwise null
        // (ambiguous -- stock HP, never guess).
        internal static string ChooseProd(string prod1, string prod2,
            string prod1EnemyType, string prod2EnemyType,
            string spawnedEnemyType)
        {
            if (prod1 != null && prod1 == prod2)
                return prod1;
            bool m1 = prod1 != null && prod1EnemyType != null &&
                      prod1EnemyType == spawnedEnemyType;
            bool m2 = prod2 != null && prod2EnemyType != null &&
                      prod2EnemyType == spawnedEnemyType;
            if (m1 && !m2) return prod1;
            if (m2 && !m1) return prod2;
            return null;
        }

        private static D3Sidecar.RobotRecord RecordForGname(
            D3Sidecar.SidecarData data, string gname)
        {
            foreach (D3Sidecar.RobotRecord rec in data.Robots)
                if (rec.Gname == gname)
                    return rec;
            return null;
        }

        private static void ApplyExact(Robot robot, int hp,
            string gname, string via)
        {
            robot.m_hp = hp;
            robot.m_hp_starting = hp;
            s_latched[robot.GetInstanceID()] = hp;
            Debug.Log(kTag + " " + gname + " HP " + hp + " via " +
                      via + " at " + robot.transform.position +
                      " type=" + robot.robot_type);
        }

        private static void ApplyDecided(Robot robot, int hp,
            string gname, string via)
        {
            float cur, start;
            DecideHp(robot.m_hp, robot.m_hp_starting, hp,
                     out cur, out start);
            robot.m_hp = cur;
            robot.m_hp_starting = start;
            s_latched[robot.GetInstanceID()] = hp;
            Debug.Log(kTag + " " + gname + " HP " + cur + "/" +
                      start + " via " + via + " at " +
                      robot.transform.position +
                      " type=" + robot.robot_type);
        }

        // Match one robot to the nearest robots[] instance of
        // a matching enemy type. Claimed instances are tracked
        // by (record, index) in the level scan; single-robot
        // hooks (Start) match nearest within tolerance.
        private static D3Sidecar.RobotRecord MatchRobot(
            D3Sidecar.SidecarData data, Robot robot,
            HashSet<string> claimed, out string claimKey)
        {
            claimKey = null;
            if (robot.m_is_guide_bot)
                return null;
            Vector3 pos = robot.transform.position;
            D3Sidecar.RobotRecord best = null;
            string bestKey = null;
            float bestDist = float.MaxValue;
            foreach (D3Sidecar.RobotRecord rec in data.Robots)
            {
                if (rec.Hp <= 0)
                    continue;
                if (rec.EnemyType != null &&
                    robot.robot_type.ToString() != rec.EnemyType)
                    continue;
                for (int i = 0; i < rec.Instances.Count; i++)
                {
                    string key = rec.Gname + "#" + i;
                    if (claimed != null && claimed.Contains(key))
                        continue;
                    float d = Vector3.Distance(
                        pos, rec.Instances[i].Pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = rec;
                        bestKey = key;
                    }
                }
            }
            if (best == null || bestDist > kMatchTolerance)
                return null;
            claimKey = bestKey;
            return best;
        }

        // Save-load restore (D3SaveRobotIdentity): D3
        // starting HP under the known gname, saved current
        // HP preserved exactly (never healed, never
        // re-scaled by stock super/variant rules).
        internal static bool ForceRestoreSaveLoad(
            Robot robot, string gname, float savedHp)
        {
            if (robot == null || robot.m_is_guide_bot ||
                string.IsNullOrEmpty(gname))
                return false;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return false;
            D3Sidecar.RobotRecord rec =
                RecordForGname(data, gname);
            if (rec == null || rec.Hp <= 0)
            {
                if (savedHp > 0f)
                    robot.m_hp = savedHp;
                return false;
            }
            robot.m_hp_starting = rec.Hp;
            if (savedHp > 0f)
                robot.m_hp = savedHp;
            s_latched[robot.GetInstanceID()] = rec.Hp;
            if (data.LevelTag != s_latchedLevelTag)
            {
                s_latched.Clear();
                s_latchedLevelTag = data.LevelTag;
            }
            Debug.Log(kTag + " " + gname + " HP " +
                robot.m_hp + "/" + robot.m_hp_starting +
                " via SaveLoad at " +
                robot.transform.position + " type=" +
                robot.robot_type);
            return true;
        }

        private static void LevelScan(string via, bool exact)
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Robots.Count == 0)
                return;
            if (data.LevelTag != s_latchedLevelTag)
            {
                s_latched.Clear();
                s_latchedLevelTag = data.LevelTag;
            }
            Robot[] robots =
                UnityEngine.Object.FindObjectsOfType<Robot>();
            if (robots == null || robots.Length == 0)
                return;
            // Greedy by distance (BotWeapons latch pattern).
            var pairs = new List<KeyValuePair<float, Robot>>();
            foreach (Robot robot in robots)
            {
                if (robot == null || robot.m_is_guide_bot)
                    continue;
                string key;
                D3Sidecar.RobotRecord rec =
                    MatchRobot(data, robot, null, out key);
                if (rec == null)
                    continue;
                float best = float.MaxValue;
                foreach (var inst in rec.Instances)
                {
                    float d = Vector3.Distance(
                        robot.transform.position, inst.Pos);
                    if (d < best) best = d;
                }
                pairs.Add(new KeyValuePair<float, Robot>(best, robot));
            }
            pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
            var claimed = new HashSet<string>();
            int patched = 0;
            foreach (KeyValuePair<float, Robot> pair in pairs)
            {
                string key;
                D3Sidecar.RobotRecord rec = MatchRobot(
                    data, pair.Value, claimed, out key);
                if (rec == null)
                    continue;
                claimed.Add(key);
                if (exact)
                    ApplyExact(pair.Value, rec.Hp, rec.Gname, via);
                else
                    ApplyDecided(pair.Value, rec.Hp, rec.Gname, via);
                patched++;
            }
            if (patched > 0)
                Debug.Log(kTag + " patched " + patched +
                          " robot(s) via " + via + " on " +
                          data.LevelTag);
        }

        [HarmonyPatch(typeof(RobotManager), "ReadPresetData")]
        internal static class ReadPresetDataPatch
        {
            private static void Postfix(GameObject[] robot_prefab)
            {
                try
                {
                    if (robot_prefab != null)
                        return; // prefab templates: never touch
                    LevelScan("ReadPresetData", exact: true);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " ReadPresetData postfix " +
                              "failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(Robot), "Start")]
        internal static class RobotStartPatch
        {
            private static void Postfix(Robot __instance)
            {
                try
                {
                    if (__instance == null ||
                        __instance.m_is_guide_bot)
                        return;
                    D3Sidecar.SidecarData data = D3Sidecar.Get();
                    if (data == null || data.Robots.Count == 0)
                        return;
                    string key;
                    D3Sidecar.RobotRecord rec = MatchRobot(
                        data, __instance, null, out key);
                    if (rec == null)
                        return;
                    ApplyDecided(__instance, rec.Hp, rec.Gname,
                                 "Robot.Start");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " Robot.Start postfix " +
                              "failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(Robot), "RevealRobot")]
        internal static class RevealRobotPatch
        {
            private static void Postfix(Robot __instance)
            {
                try
                {
                    int hp;
                    if (__instance == null ||
                        !s_latched.TryGetValue(
                            __instance.GetInstanceID(), out hp))
                        return;
                    ApplyDecided(__instance, hp, "latched",
                                 "RevealRobot");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " RevealRobot postfix " +
                              "failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(Robot), "SpawnRobotFromMatcen")]
        internal static class SpawnRobotFromMatcenPatch
        {
            private static void Postfix(Vector3 spawn_position,
                RobotMatcen matcen)
            {
                try
                {
                    if (matcen == null)
                        return;
                    D3Sidecar.SidecarData data = D3Sidecar.Get();
                    if (data == null || data.Robots.Count == 0)
                        return;
                    Vector3 mpos = matcen.transform != null
                        ? matcen.transform.position
                        : spawn_position;
                    D3Sidecar.MatcenRecord best = null;
                    float bestDist = float.MaxValue;
                    foreach (D3Sidecar.MatcenRecord rec in
                             data.Matcens)
                    {
                        float d = Vector3.Distance(mpos, rec.Pos);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = rec;
                        }
                    }
                    if (best == null || bestDist > 6f)
                        return;
                    // Spawned robot: nearest to the spawn point.
                    Robot[] robots = UnityEngine.Object
                        .FindObjectsOfType<Robot>();
                    Robot spawned = null;
                    float sd = float.MaxValue;
                    foreach (Robot robot in robots)
                    {
                        // Dec 14 overnight heal guard: never
                        // pick an already-latched (placed, maybe
                        // damaged) bot as the matcen spawn --
                        // ApplyExact on it healed it to full.
                        if (robot == null || robot.m_is_guide_bot ||
                            s_latched.ContainsKey(
                                robot.GetInstanceID()))
                            continue;
                        float d = Vector3.Distance(
                            robot.transform.position, spawn_position);
                        if (d < sd)
                        {
                            sd = d;
                            spawned = robot;
                        }
                    }
                    if (spawned == null || sd > 6f)
                        return;
                    D3Sidecar.RobotRecord r1 = best.Prod1 != null
                        ? RecordForGname(data, best.Prod1) : null;
                    D3Sidecar.RobotRecord r2 = best.Prod2 != null
                        ? RecordForGname(data, best.Prod2) : null;
                    string prod = MatcenProduction
                        .RotationProdFor(matcen) ??
                        ChooseProd(
                        best.Prod1, best.Prod2,
                        r1 != null ? r1.EnemyType : null,
                        r2 != null ? r2.EnemyType : null,
                        spawned.robot_type.ToString());
                    if (prod == null)
                        return;
                    D3Sidecar.RobotRecord record =
                        RecordForGname(data, prod);
                    if (record == null || record.Hp <= 0)
                        return;
                    // Belt and braces: a damaged robot is
                    // never healed by a matcen spawn, even if
                    // identity resolution picked wrong.
                    if (spawned.m_hp < spawned.m_hp_starting)
                        ApplyDecided(spawned, record.Hp, prod,
                                     "matcen spawn (damaged, " +
                                     "not healed)");
                    else
                        ApplyExact(spawned, record.Hp, prod,
                                   "matcen spawn");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " SpawnRobotFromMatcen " +
                              "postfix failed (fail open): " +
                              ex.Message);
                }
            }
        }
    }
}
