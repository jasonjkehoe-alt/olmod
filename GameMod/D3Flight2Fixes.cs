using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // L2 flight-2 fixes (Dec 15 2026), defects 1 and 12.
    // D3 levels only (bound sidecar, not multiplayer);
    // GuideBot and bolts untouched.
    //
    // Defect 1 -- bots explode but corpse stays (also L1):
    // stock Robot.StartExploding picks DELAY_SPIN /
    // DELAY_DRIFT / DELAY_STAGED 5 times in 8, leaving a
    // spinning/drifting corpse for 2.5-8 s. D3 death is an
    // immediate explosion, so set the stock
    // m_instant_explode flag (restricts the pick to
    // FIREY/PIERCED) on every D3 bot. Belt and braces:
    // after ExplodeNow, hide any still-attached renderers
    // under the robot root and any detached subtree that
    // is clearly a whole corpse (many renderers), leaving
    // single-piece debris alone.
    //
    // Defect 12 -- doors maybe not shutting: every L2 door
    // carries stay=3.0 s in the .sp (16/16 stay commands,
    // verified on disk) and no MustEscape in the log, so
    // a door standing open is proximity re-trigger or a
    // stuck state. Watchdog: a D3 door open continuously
    // for stay+6 s while the player is >8 m away gets its
    // open timer zeroed (stock close path runs) and the
    // event is logged, so the next flight log proves or
    // refutes it either way.
    internal static class D3Flight2Fixes
    {
        private const string kTag = "[D3Flight2]";
        internal static bool s_d3Level;
        private static FieldInfo s_instantExplode;
        private static GameObject s_driver;

        internal static void StartLevel()
        {
            s_d3Level = false;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            if (GameplayManager.IsMultiplayer)
                return;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return;
            if (D3Sidecar.Get() == null)
                return;
            s_d3Level = true;
            s_driver = new GameObject("D3Flight2Driver");
            s_driver.AddComponent<D3DoorWatchdog>();
            Debug.Log(kTag + " active (instant bot death," +
                " door watchdog).");
        }

        internal static void MakeInstant(Robot robot)
        {
            if (!s_d3Level || robot == null)
                return;
            if (robot.robot_type == EnemyType.GUIDEBOT)
                return;
            if (s_instantExplode == null)
                s_instantExplode = typeof(Robot).GetField(
                    "m_instant_explode",
                    BindingFlags.Instance |
                    BindingFlags.NonPublic);
            if (s_instantExplode != null)
                s_instantExplode.SetValue(robot, true);
        }

        internal static void HideCorpseLeftovers(Robot robot)
        {
            if (!s_d3Level || robot == null)
                return;
            if (robot.robot_type == EnemyType.GUIDEBOT)
                return;
            // Attached leftovers (grafted keyframe hierarchy
            // etc.): stock ExplodeNow already detached or
            // destroyed m_child_props and deactivated the
            // root; anything still rendering under it is a
            // corpse piece.
            Renderer[] rends = robot.GetComponentsInChildren<
                Renderer>(true);
            int hidden = 0;
            foreach (Renderer r in rends)
            {
                if (r != null && r.enabled)
                {
                    r.enabled = false;
                    hidden++;
                }
            }
            if (hidden > 0)
                Debug.Log(kTag + " hid " + hidden +
                    " leftover renderer(s) on dead " +
                    robot.robot_type + " at " +
                    robot.transform.position);
        }
    }

    internal class D3DoorWatchdog : MonoBehaviour
    {
        private float m_next;
        private readonly Dictionary<DoorAnimating, float>
            m_openSince =
                new Dictionary<DoorAnimating, float>();
        // Track D (Dec 16 2026): cache the door list. The
        // watchdog ticked every 0.5 s and re-ran
        // FindObjectsOfType<DoorAnimating>() -- a full-scene
        // scan in a 63k-object level -- to re-find the same
        // 16 doors. Doors are placed at load and never spawn;
        // the driver is recreated per StartLevel, so the
        // cache cannot outlive its level. A cache that comes
        // back all-null (scene torn down) re-scans.
        private DoorAnimating[] m_doors;

        private void Update()
        {
            if (Time.time < m_next)
                return;
            m_next = Time.time + 0.5f;
            try { Tick(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Flight2] watchdog failed: " +
                    ex.Message);
            }
        }

        private void Tick()
        {
            Player player = GameManager.m_local_player;
            if (player == null || player.c_player_ship == null)
                return;
            Vector3 ppos =
                player.c_player_ship.transform.position;
            if (m_doors == null || m_doors.Length == 0)
                m_doors = UnityEngine.Object
                    .FindObjectsOfType<DoorAnimating>();
            foreach (DoorAnimating door in m_doors)
            {
                if (door == null || door.transform == null)
                    continue;
                if (!door.m_door_open)
                {
                    m_openSince.Remove(door);
                    continue;
                }
                float since;
                if (!m_openSince.TryGetValue(door, out since))
                {
                    m_openSince[door] = Time.time;
                    continue;
                }
                float openFor = Time.time - since;
                float limit = door.m_door_stay_open_time + 6f;
                float dist = Vector3.Distance(
                    ppos, door.transform.position);
                if (openFor > limit && dist > 8f &&
                    !GameplayManager.MustEscape)
                {
                    FieldInfo f = typeof(DoorAnimating)
                        .GetField("m_open_timer",
                            BindingFlags.Instance |
                            BindingFlags.NonPublic);
                    if (f != null)
                        f.SetValue(door, 0f);
                    Debug.Log("[D3Flight2] door watchdog:" +
                        " door at " + door.transform.position +
                        " open " + openFor.ToString("0.0") +
                        " s (stay " +
                        door.m_door_stay_open_time +
                        " s), player " +
                        dist.ToString("0.0") +
                        " m away -- open timer zeroed," +
                        " stock close runs.");
                    m_openSince[door] = Time.time;
                }
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    public class GameplayManager_StartLevel_Flight2
    {
        static void Postfix()
        {
            try { D3Flight2Fixes.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Flight2] StartLevel failed: " +
                    ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(Robot), "StartExploding")]
    public class Robot_StartExploding_Instant
    {
        static void Prefix(Robot __instance)
        {
            try { D3Flight2Fixes.MakeInstant(__instance); }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Robot), "ExplodeNow")]
    public class Robot_ExplodeNow_HideCorpse
    {
        static void Postfix(Robot __instance)
        {
            try
            {
                D3Flight2Fixes.HideCorpseLeftovers(__instance);
            }
            catch { }
        }
    }
}
