using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Swatter HP patch (Nov 20, 2026): the Swatters in a D3 level are GRUNTA
    // (robot_type 0) with 55 HP in game because RobotManager.ReadPresetData
    // clobbers the per-instance m_hp=500 Cmd 10 with the GRUNTA robotdata
    // entry (m_hp 55). The type-wide entry cannot be raised -- that would
    // give all 44 Goblins 500 HP. So this Harmony postfix on
    // RobotManager.ReadPresetData sets m_hp=500 (2x the D3-correct 250,
    // Jason Dec 2 -- the 1000 was his own deliberate Nov 20 4x bump)
    // on the Swatter instances only, after ReadPresetData has run.
    //
    // Hook: postfix on RobotManager.ReadPresetData(GameObject[]).
    // Gated on robot_prefab == null, so it only runs on the level-init
    // path (InitializeForNewLevel -> ReadPresetData(null)), which sets
    // fields on the LIVE Robots in the scene. When called with a prefab
    // array, ReadPresetData sets fields on the prefab templates -- the
    // postfix returns immediately there (setting the GRUNTA prefab's HP
    // would give every future Goblin 500 HP).
    //
    // Identification (Phase 2b-1, Dec 11, 2026): the level's D3
    // sidecar (D3Sidecar.cs) carries the one swatters[] list, shared
    // with SwatterAim.cs -- the hardcoded positions that used to be
    // duplicated here (rounded to 1 decimal) and in SwatterAim.cs
    // (precise) are deleted; the sidecar carries the precise entity
    // positions. A Robot matches when its robot_type name equals a
    // record's enemy_type AND its position is within 1.0 m of that
    // record. A regular GRUNTA cannot match: the Goblins are placed
    // elsewhere. No bound sidecar = no patch (the loader logs the
    // refusal loudly); there is no literal fallback. The
    // GameObject name is logged for confirmation (prefab
    // entity_enemy_Swatter) but is not the matcher, because the .sp
    // names instances from the prefab and the runtime name is not
    // guaranteed.
    //
    // Both m_hp and m_hp_starting are set to 500. The robotdata entry
    // has m_hp but no m_hp_starting, so ReadPresetData leaves
    // m_hp_starting at its prior value; setting both keeps the damage
    // display ratio (m_hp / m_hp_starting) correct, the same way
    // Robot.MakeRobotVariant sets them together.
    //
    // Idempotent: if ReadPresetData runs again (level restart), it resets
    // the Swatters to 55 and this postfix sets them to 500 again.
    // On Continue (save/load), ReadPresetData does not run -- the saved
    // HP is used, which is correct.
    [HarmonyPatch(typeof(RobotManager), "ReadPresetData")]
    public class RobotManager_ReadPresetData_SwatterHp
    {
        // Target: 500 HP (2x the D3-correct Swatter HP of 250, Jason Dec 2).
        private const float kSwatterHp = 500f;
        // Position match tolerance (m) against the sidecar's
        // swatters[] positions. 1.0 m is generous: the sidecar
        // positions are the emitted entity positions.
        private const float kMatchTolerance = 1.0f;

        static void Postfix(GameObject[] robot_prefab)
        {
            try { PostfixInner(robot_prefab); }
            catch (System.Exception ex)
            {
                // Fail open: a patch bug must never break level init.
                Debug.Log("[SwatterHp] postfix failed: " + ex.ToString());
            }
        }

        static void PostfixInner(GameObject[] robot_prefab)
        {
            // Only the level-init path (live scene Robots). The prefab
            // path sets fields on templates -- do not touch it.
            if (robot_prefab != null)
                return;

            // No bound sidecar = feature off. D3Sidecar.Get() has
            // already logged the refusal reason loudly.
            D3Sidecar.SidecarData sidecar = D3Sidecar.Get();
            if (sidecar == null)
                return;

            Robot[] robots = UnityEngine.Object.FindObjectsOfType<Robot>();
            if (robots == null || robots.Length == 0)
                return;

            int patched = 0;
            foreach (Robot robot in robots)
            {
                if (robot == null)
                    continue;
                Vector3 pos = robot.transform.position;
                bool ambiguous;
                bool isSwatter = sidecar.MatchesSwatter(pos,
                    robot.robot_type.ToString(), kMatchTolerance,
                    out ambiguous);
                if (ambiguous)
                    Debug.Log("[SwatterHp] Robot at " + pos.ToString() +
                        " is within tolerance of multiple sidecar Swatter " +
                        "records; refusing the match rather than guessing.");
                if (!isSwatter)
                    continue;
                robot.m_hp = kSwatterHp;
                robot.m_hp_starting = kSwatterHp;
                patched++;
                Debug.Log("[SwatterHp] Swatter at " + pos.ToString() + " (" + robot.gameObject.name + ") HP set to " + kSwatterHp + ".");
            }
            if (patched > 0)
                Debug.Log("[SwatterHp] patched " + patched + " Swatter(s) to " + kSwatterHp + " HP.");
        }
    }
}
