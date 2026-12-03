// PickupPopin.cs -- force pickups/items always active (Dec 3, 2026; pickup pop-in job).
//
// The game switches a pickup's whole GameObject off when the player is in a
// segment the baked segment x segment visibility table calls invisible from
// the pickup's segment (RobotManager.ItemInRelevantSegment). Our deploy
// pipeline caps that table at 45 m centre-to-centre (GuideBot fix 5,
// _patch_sp_visibility), so distant pickups pop in only when the player gets
// close. D3 has no such gate indoors: every object in a portal-visible room
// renders, however far away.
//
// Fix (option B): a Harmony Postfix on RobotManager.ItemInRelevantSegment
// forces the result true. The original still runs (so Item.UpdateSegmentIndex
// still refreshes the item's cached segment); only the boolean is overridden.
// Scope is exactly the item gate: ItemInRelevantSegment has one caller
// (RobotManager.ActivateItem). Doors (DoorInRelevantSegment), chunks, robots,
// triggers and props use separate methods and are untouched. The Automap reads
// the baked table, never this method, and the table itself is untouched -- so
// the 100,000-element door-blocker cap is unaffected.
//
// Effect: items stay SetActive(true) with m_active=true, so their bob/spin/
// ping UpdateDynamic keeps running (D3-faithful). Unity frustum-culls them
// and the depth buffer hides them behind walls -- "active" only means the
// renderer runs, not "visible through walls". Collected items are removed
// from m_master_item_list, so they cannot reappear. Cost: ~105 small item
// renderers always on -- trivial next to a 1,754-segment level.
//
// Does NOT touch: m_use_segment_visibility, the camera far plane, the
// export-time matrix computation, the visibility table, or Automap code.
// Pattern: mirrors MPDoors.MPDoorVisible (Postfix on the sibling private
// static bool RobotManager.DoorInRelevantSegment, forcing __result = true).
using HarmonyLib;
using Overload;

namespace GameMod
{
    [HarmonyPatch(typeof(RobotManager), "ItemInRelevantSegment")]
    internal class PickupPopin_RobotManager_ItemInRelevantSegment
    {
        private static void Postfix(Item item, ref bool __result)
        {
            // Pickups are always in a relevant segment: D3 renders every
            // object in a portal-visible room, however far away.
            __result = true;
        }
    }
}
