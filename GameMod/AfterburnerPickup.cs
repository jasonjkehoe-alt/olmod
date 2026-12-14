using System;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 afterburner pickup (Dec 13, 2026, Jason): in Descent 3
    // the ship starts WITHOUT an afterburner; the Afterburner
    // powerup (in L1, the upgrade globe at the fire-room centre)
    // grants it. Overload's stock ship has boost from spawn:
    // Player.InitializeForNewGame sets m_unlock_boost = true
    // (IL-verified, Assembly-CSharp 1.1.1886.0) and
    // PlayerShip.FixedUpdateProcessControlsInternal gates the
    // USE_BOOST input on that field. Serialize/Deserialize carry
    // it in saves.
    //
    // General, data-driven: a level whose bound D3 sidecar has
    // pickups[role=afterburner] records (converter: D3 object
    // named Afterburner, emitted as the stock UPGRADE_L1 globe)
    // starts with m_unlock_boost = false; touching that globe
    // grants the afterburner instead of the stock upgrade point.
    // A level with no afterburner record (or no/refused sidecar,
    // or multiplayer) is untouched stock -- boost as today.
    //
    // State across death/restart/save-load is derived from the
    // world, not from a saved flag of ours: at StartLevel, if
    // the afterburner item still exists at its sidecar position
    // it has not been collected (fresh start, checkpoint before
    // the globe, or a save from before pickup -- including old
    // saves whose serialized m_unlock_boost is still the stock
    // true), so boost is stripped; if the item is gone it was
    // collected (save/checkpoint after pickup), so boost is
    // granted. A short ticker re-asserts the derived state for
    // the first seconds so a late Deserialize/Initialize order
    // cannot fail open to the standard afterburner, then stops:
    // after that only the pickup changes the state. Known
    // limits, named: buying the stock ship boost upgrade with
    // upgrade points before the globe is overridden until the
    // globe (the D3 model Jason asked for; the points are not
    // refunded), and a same-level reload that respawns the item
    // while keeping a post-pickup checkpoint would re-strip
    // boost until the globe is re-touched -- the item-presence
    // rule is the authority either way.
    internal static class AfterburnerPickup
    {
        private const string kTag = "[AfterburnerPickup]";
        internal const float kGateRadius = 2.0f;
        private const float kEnforceSeconds = 10f;

        private static bool s_active;
        private static bool s_collected;
        private static float s_enforceUntil;
        private static GameObject s_driver;

        // Pure start-state decision (offline-verifier driven):
        // returns the m_unlock_boost value to assert, or null
        // to leave the stock value untouched.
        internal static bool? DecideStartUnlock(
            int afterburnerRecords, bool itemPresent,
            bool isMultiplayer)
        {
            if (isMultiplayer || afterburnerRecords <= 0)
                return null;
            return !itemPresent;
        }

        internal static bool IsAfterburnerPickup(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            return data != null &&
                   data.MatchesAfterburner(pos, kGateRadius);
        }

        internal static void StartLevel()
        {
            s_active = false;
            s_collected = false;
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
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.AfterburnerCount == 0)
            {
                Debug.Log(kTag + " no afterburner record; " +
                    "stock boost stands.");
                return;
            }
            bool itemPresent = ItemPresent(data);
            bool? unlock = DecideStartUnlock(
                data.AfterburnerCount, itemPresent, false);
            if (!unlock.HasValue)
                return;
            s_active = true;
            s_collected = unlock.Value;
            ApplyUnlock(unlock.Value, "StartLevel itemPresent=" +
                itemPresent);
            s_enforceUntil = Time.time + kEnforceSeconds;
            s_driver = new GameObject("AfterburnerPickupDriver");
            s_driver.AddComponent<AfterburnerPickupDriver>();
        }

        private static bool ItemPresent(
            D3Sidecar.SidecarData data)
        {
            foreach (Item item in
                     UnityEngine.Object.FindObjectsOfType<Item>())
            {
                if (item == null || item.transform == null)
                    continue;
                if (item.m_type != ItemType.UPGRADE_L1)
                    continue;
                if (IsAfterburnerPickup(data,
                        item.transform.position))
                    return true;
            }
            return false;
        }

        private static void ApplyUnlock(bool unlock, string why)
        {
            Player player = GameManager.m_local_player;
            if (player == null)
            {
                Debug.Log(kTag + " no local player yet (" + why +
                    "); ticker will re-assert.");
                return;
            }
            if (player.m_unlock_boost != unlock)
            {
                player.m_unlock_boost = unlock;
                Debug.Log(kTag + " m_unlock_boost=" + unlock +
                    " (" + why + ")");
            }
            if (!unlock && player.c_player_ship != null)
                player.c_player_ship.m_boosting = false;
        }

        internal static void Tick()
        {
            if (!s_active)
                return;
            if (Time.time > s_enforceUntil)
            {
                if (s_driver != null)
                {
                    UnityEngine.Object.Destroy(s_driver);
                    s_driver = null;
                }
                return;
            }
            ApplyUnlock(s_collected, "ticker enforce");
        }

        internal static void OnCollected(Player player)
        {
            s_active = true;
            s_collected = true;
            s_enforceUntil = Time.time + kEnforceSeconds;
            if (player != null)
                player.m_unlock_boost = true;
            Debug.Log(kTag + " afterburner granted.");
        }
    }

    public class AfterburnerPickupDriver : MonoBehaviour
    {
        private float m_timer;

        private void Update()
        {
            try
            {
                m_timer += Time.deltaTime;
                if (m_timer < 0.25f)
                    return;
                m_timer = 0f;
                AfterburnerPickup.Tick();
            }
            catch (Exception ex)
            {
                Debug.Log("[AfterburnerPickup] driver failed: " +
                    ex.ToString());
                enabled = false;
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelAfterburner)]
    public class GameplayManager_StartLevel_AfterburnerPickup
    {
        static void Postfix()
        {
            try { AfterburnerPickup.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[AfterburnerPickup] StartLevel " +
                    "postfix failed: " + ex.ToString());
            }
        }
    }

    // The globe itself: same structure as LaserPickupUpgrade
    // (guards, guidebot bookkeeping, AddXP, flag tail), with
    // the grant swapped: afterburner, no upgrade point.
    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    public class AfterburnerPickup_Item_OnTriggerEnter
    {
        private static readonly MethodInfo s_itemIsReachable =
            typeof(Item).GetMethod("ItemIsReachable",
                BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo s_playItemPickupFX =
            typeof(Item).GetMethod("PlayItemPickupFX",
                BindingFlags.NonPublic | BindingFlags.Instance);

        static bool Prefix(Item __instance, Collider other)
        {
            try { return PrefixInner(__instance, other); }
            catch (Exception ex)
            {
                Debug.Log("[AfterburnerPickup] prefix failed: " +
                    ex.ToString());
                return true;
            }
        }

        static bool PrefixInner(Item __instance, Collider other)
        {
            if (GameplayManager.IsMultiplayer) return true;
            if (__instance == null ||
                __instance.m_type != ItemType.UPGRADE_L1)
                return true;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return true;
            if (!AfterburnerPickup.IsAfterburnerPickup(
                    D3Sidecar.Get(),
                    __instance.transform.position))
                return true;

            if (other == null || other.attachedRigidbody == null)
                return true;
            PlayerShip component = other.attachedRigidbody
                .GetComponent<PlayerShip>();
            if (component == null) return true;
            Player c_player = component.c_player;
            if (c_player == null) return true;
            bool reachable = (bool)s_itemIsReachable.Invoke(
                __instance, new object[] { other });
            if (!reachable || component.m_dying) return true;

            if (Robot.m_guidebot_powerup_goal == ItemType.NUM ||
                __instance.m_type ==
                    Robot.m_guidebot_powerup_goal ||
                (Robot.m_guidebot_powerup_goal ==
                    ItemType.POWERUP_ENERGY &&
                 __instance.m_type == ItemType.POWERUP_AMMO))
            {
                Robot.m_player_picked_up_guidebot_powerup = true;
            }

            c_player.AddXP(1);
            bool flag;
            if (!c_player.m_unlock_boost)
            {
                AfterburnerPickup.OnCollected(c_player);
                SFXCueManager.PlayCue2D(SFXCue.ui_upgrade,
                    0.8f, 0f);
                c_player.CallTargetAddHUDMessage(
                    c_player.connectionToClient,
                    Loc.LSN("AFTERBURNER"), -1, priority: false);
                flag = true;
            }
            else
            {
                // Already have the afterburner (determination
                // said collected but the globe is here): consume
                // as energy, no upgrade point either way.
                AfterburnerPickup.OnCollected(c_player);
                flag = c_player.AddEnergy(20f);
            }

            GameplayManager.AddStatsPowerup(__instance.m_type,
                __instance.m_secret);
            if (flag)
            {
                if (__instance.m_secret)
                    c_player.AddXP(2);
                if (GameplayManager.IsMultiplayerActive)
                {
                    c_player.CallRpcPlayItemPickupFX(
                        __instance.m_type, __instance.m_super);
                }
                else
                {
                    s_playItemPickupFX.Invoke(__instance,
                        new object[] { c_player });
                }
                foreach (ScriptBase item in
                         __instance.triggered_on_pickup)
                {
                    item.SendMessage("ActivateScriptLink", null,
                        SendMessageOptions.DontRequireReceiver);
                }
                if (__instance.m_spawn_point > -1 &&
                    __instance.m_spawn_point <
                        Item.HasLiveItem.Length)
                {
                    Item.HasLiveItem[__instance.m_spawn_point] =
                        false;
                }
                RobotManager.RemoveItemFromList(__instance);
                UnityEngine.Object.Destroy(__instance.c_go);
            }
            else
            {
                __instance.m_secret = false;
            }
            return false;
        }
    }
}
