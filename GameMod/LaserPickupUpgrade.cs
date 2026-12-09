using HarmonyLib;
using Overload;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // D3 laser build (Dec 9, 2026, Jason's go, v3 laser-only): the tower-room
    // Superlaser pickup in R88 (RightConsoleRoom) is a D3 laser powerup, not
    // a Reflex unlock. On grab it sets the player's Impulse tier LEVEL_0 ->
    // LEVEL_1 (laser 1 -> 2) and does NOT unlock Reflex — like Descent 3, a
    // laser powerup upgrades your laser and nothing else. Consequence
    // (intended, Jason Dec 9 ~11:24): Reflex is no longer obtainable in SP
    // Level 1 — the Superlaser was the only Reflex pickup there.
    //
    // One patch, one place: a Harmony Prefix on Item.OnTriggerEnter, gated
    // by level name (d3_sp_level01) AND position (within 2 m of the R88
    // Superlaser at (735.5594, 37.8575, 482.9797), live .sp entity_item_reflex,
    // .overload segnum 760). The Afterburner orb in R45 (fire room) is NOT
    // this pickup and is untouched by this patch.
    //
    // When the gate matches, the Prefix skips the original and performs the
    // whole pickup itself (same structure as MPSpew_Item_OnTriggerEnter,
    // which also skips the original for its items): the original's guards,
    // AddXP(1), the tier set (or +20 energy if already upgraded), then the
    // original's flag tail (stats, pickup FX, scripts, list removal, destroy).
    // When the gate does not match, the original runs untouched.
    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    public class LaserPickupUpgrade_Item_OnTriggerEnter
    {
        // R88 Superlaser pickup position (live .sp, entity_item_reflex).
        private static readonly Vector3 kLaserPickupPos = new Vector3(735.5594f, 37.8575f, 482.9797f);
        private const float kGateRadius = 2.0f;
        private const string kLevelFileName = "d3_sp_level01";

        private static readonly MethodInfo s_itemIsReachable =
            typeof(Item).GetMethod("ItemIsReachable", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo s_playItemPickupFX =
            typeof(Item).GetMethod("PlayItemPickupFX", BindingFlags.NonPublic | BindingFlags.Instance);

        static bool Prefix(Item __instance, Collider other)
        {
            try { return PrefixInner(__instance, other); }
            catch (System.Exception ex)
            {
                Debug.Log("[LaserPickupUpgrade] prefix failed: " + ex.ToString());
                return true;
            }
        }

        static bool PrefixInner(Item __instance, Collider other)
        {
            // Gate: SP only, our level only, the WEAPON_REFLEX pickup only,
            // and only at the R88 Superlaser position.
            if (GameplayManager.IsMultiplayer) return true;
            if (__instance == null || __instance.m_type != ItemType.WEAPON_REFLEX) return true;
            if (GameplayManager.Level == null || GameplayManager.LevelFileName != kLevelFileName) return true;
            if (Vector3.Distance(__instance.transform.position, kLaserPickupPos) > kGateRadius) return true;

            // We own this pickup. Replicate the original's guards; if they
            // fail, let the original run (it returns early the same way).
            if (other == null || other.attachedRigidbody == null) return true;
            PlayerShip component = other.attachedRigidbody.GetComponent<PlayerShip>();
            if (component == null) return true;
            Player c_player = component.c_player;
            if (c_player == null) return true;
            bool reachable = (bool)s_itemIsReachable.Invoke(__instance, new object[] { other });
            if (!reachable || component.m_dying) return true;

            // GuideBot powerup-goal bookkeeping, same as the original.
            if (Robot.m_guidebot_powerup_goal == ItemType.NUM || __instance.m_type == Robot.m_guidebot_powerup_goal || (Robot.m_guidebot_powerup_goal == ItemType.POWERUP_ENERGY && __instance.m_type == ItemType.POWERUP_AMMO))
            {
                Robot.m_player_picked_up_guidebot_powerup = true;
            }

            c_player.AddXP(1);
            bool flag;
            if (c_player.m_weapon_level[(int)WeaponType.IMPULSE] == WeaponUnlock.LEVEL_0)
            {
                // Laser 1 -> 2. The tier set is the whole effect — no Reflex
                // unlock, no other weapon. Mirror the menu's LEVEL_1 purchase
                // feedback (MapCamera.UpgradeUpdate case 0): upgrade sound.
                c_player.m_weapon_level[(int)WeaponType.IMPULSE] = WeaponUnlock.LEVEL_1;
                SFXCueManager.PlayCue2D(SFXCue.ui_upgrade, 0.8f, 0f);
                c_player.CallTargetAddHUDMessage(c_player.connectionToClient, Loc.LSN("LASER UPGRADED"), -1, priority: false);
                flag = true;
            }
            else
            {
                // Already LEVEL_1+ (or LOCKED — cannot happen in SP, the player
                // starts with Impulse): consume as a normal owned-weapon
                // pickup. Reflex is an energy weapon, so the owned behaviour
                // is +20 energy. No tier set, no Reflex unlock.
                flag = c_player.AddEnergy(20f);
            }

            GameplayManager.AddStatsPowerup(__instance.m_type, __instance.m_secret);
            if (flag)
            {
                if (__instance.m_secret)
                {
                    c_player.AddXP(2);
                }
                if (GameplayManager.IsMultiplayerActive)
                {
                    c_player.CallRpcPlayItemPickupFX(__instance.m_type, __instance.m_super);
                }
                else
                {
                    s_playItemPickupFX.Invoke(__instance, new object[] { c_player });
                }
                foreach (ScriptBase item in __instance.triggered_on_pickup)
                {
                    item.SendMessage("ActivateScriptLink", null, SendMessageOptions.DontRequireReceiver);
                }
                if (__instance.m_spawn_point > -1 && __instance.m_spawn_point < Item.HasLiveItem.Length)
                {
                    Item.HasLiveItem[__instance.m_spawn_point] = false;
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
