using HarmonyLib;
using Overload;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // D3 laser build (Dec 9, 2026, Jason's go, v3 laser-only): the
    // Super Laser pickup (in L1, the tower-room pickup in R88
    // RightConsoleRoom) is a D3 laser powerup, not a Reflex unlock.
    // On grab it sets the player's Impulse tier LEVEL_0 -> LEVEL_1
    // (laser 1 -> 2) and does NOT unlock Reflex -- like Descent 3, a
    // laser powerup upgrades your laser and nothing else. Consequence
    // (intended, Jason Dec 9 ~11:24): Reflex is no longer obtainable
    // in SP Level 1 -- the Superlaser was the only Reflex pickup
    // there.
    //
    // One patch, one place: a Harmony Prefix on Item.OnTriggerEnter.
    // Gate (Universalization Phase 2b-5, Dec 11): SP addon level
    // with a bound D3 sidecar, the WEAPON_REFLEX item type, AND
    // position within 2 m of a sidecar pickups[role=super_laser]
    // record (the single source shared with LaserLookSound's item
    // mesh swap; in L1 that record is the R88 pickup). The old
    // level-name + pinned-position literals are deleted. No
    // sidecar / refused sidecar / no super_laser record = the
    // original runs untouched: the player gets the stock Reflex
    // unlock, exactly as on a stock level -- no half-applied
    // upgrade. Other pickups (e.g. the L1 Afterburner orb) are NOT
    // this pickup and are untouched by this patch.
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
        // Super Laser match radius (class (a) tuning). The pickup
        // position itself is level data: sidecar
        // pickups[role=super_laser].
        private const float kGateRadius = 2.0f;

        private static readonly MethodInfo s_playItemPickupFX =
            typeof(Item).GetMethod("PlayItemPickupFX", BindingFlags.NonPublic | BindingFlags.Instance);

        // Pure gate helper (no Unity engine calls beyond the
        // Vector3 value type) so the offline verifier harness can
        // drive the exact shipped logic against synthetic sidecar
        // data. True iff a bound sidecar is present AND pos sits
        // within kGateRadius of a super_laser record. The caller
        // has already checked the runtime item type
        // (WEAPON_REFLEX) -- typed first, then nearest (contract
        // section 3).
        internal static bool IsSuperLaserPickup(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            return data != null &&
                   data.MatchesSuperLaser(pos, kGateRadius);
        }

        // Instance identity (Dec 21 2026, same class as
        // quad/afterburner): bound super_laser carrier
        // grants at any displacement.
        internal static bool IsSuperLaserItem(
            D3Sidecar.SidecarData data, Item item)
        {
            if (item == null || item.transform == null)
                return false;
            PickupIdentity.Bound b =
                PickupIdentity.ForItem(item);
            if (b != null && b.Role == "super_laser")
                return true;
            return IsSuperLaserPickup(data,
                item.transform.position);
        }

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
            // Gate: SP only, addon level with a bound sidecar only,
            // the WEAPON_REFLEX pickup only, and only at a sidecar
            // super_laser record's position. Stock levels return
            // before the loader is consulted (no REFUSED log spam);
            // an addon level with no/refused sidecar logs loudly
            // once in the loader and the stock pickup runs.
            if (GameplayManager.IsMultiplayer) return true;
            if (__instance == null || __instance.m_type != ItemType.WEAPON_REFLEX) return true;
            if (GameplayManager.Level == null || !GameplayManager.Level.IsAddOn) return true;
            if (!IsSuperLaserItem(D3Sidecar.Get(),
                    __instance)) return true;

            // We own this pickup (matched super_laser
            // identity). Dec 18 2026 quad-fix class: a
            // matched pickup is never silently handed to
            // stock; PickupReach gate decides (<=3m touch
            // bypasses the segment veto, beyond that the
            // item is left in place with a loud log).
            PlayerShip component = other == null ||
                other.attachedRigidbody == null ? null
                : other.attachedRigidbody
                    .GetComponent<PlayerShip>();
            if (component == null ||
                component.c_player == null)
            {
                PickupReach.LogRefuse("[LaserPickupUpgrade]",
                    "super_laser", __instance,
                    other != null ? other.transform.position
                        : __instance.transform.position,
                    false, false, "no-player-ship");
                return false;
            }
            Player c_player = component.c_player;
            Vector3 playerPos = component.transform.position;
            float dist = Vector3.Distance(playerPos,
                __instance.transform.position);
            bool reachable = PickupReach.IsReachable(
                __instance, other);
            if (PickupReach.Decide(true, reachable,
                    component.m_dying, dist) ==
                PickupReach.kRefuseLog)
            {
                PickupReach.LogRefuse("[LaserPickupUpgrade]",
                    "super_laser", __instance, playerPos,
                    reachable, component.m_dying,
                    component.m_dying ? "dying"
                        : "unreachable-beyond-3m");
                return false; // item left, stock skipped
            }
            if (!reachable)
                PickupReach.LogBypass("[LaserPickupUpgrade]",
                    "super_laser", __instance, playerPos);

            // GuideBot powerup-goal bookkeeping, same as the original.
            if (Robot.m_guidebot_powerup_goal == ItemType.NUM || __instance.m_type == Robot.m_guidebot_powerup_goal || (Robot.m_guidebot_powerup_goal == ItemType.POWERUP_ENERGY && __instance.m_type == ItemType.POWERUP_AMMO))
            {
                Robot.m_player_picked_up_guidebot_powerup = true;
            }

            c_player.AddXP(1);
            // Dec 20 2026: grant into the identity layer
            // (owned[5] + super flag + auto-select 5), not
            // just the stock IMPULSE tier. The tier-only
            // grant left selected=0, so TryFireLaser kept
            // firing identity 0 blue and the campaign
            // snapshot carried primaries=[0:0] into L2.
            bool wasOwned =
                PlayerWeapons.GrantSuperLaser(
                    "super laser pickup");
            bool flag;
            if (!wasOwned)
            {
                // First Super Laser: identity 5 selected,
                // tier LEVEL_1 yellow (ApplyCarrierState
                // syncs the tier; set it here too for the
                // identity-core-inactive fallback).
                c_player.m_weapon_level[(int)WeaponType.IMPULSE] = WeaponUnlock.LEVEL_1;
                SFXCueManager.PlayCue2D(SFXCue.ui_upgrade, 0.8f, 0f);
                c_player.CallTargetAddHUDMessage(c_player.connectionToClient, Loc.LSN("SUPER LASER"), -1, priority: false);
                flag = true;
            }
            else
            {
                // Already have the Super Laser: D3 owned
                // energy-gun behaviour, +20 energy, current
                // selection kept. No Reflex unlock.
                flag = c_player.AddEnergy(20f);
            }
            Debug.Log("[LaserPickupUpgrade] pickup " +
                "super_laser wasOwned=" + wasOwned +
                " tier=" +
                c_player.m_weapon_level[
                    (int)WeaponType.IMPULSE] +
                " selected=" + PlayerWeapons.Selected);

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
