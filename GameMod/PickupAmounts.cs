using System;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Pickup amounts consumer (Wave 1C, Dec 13 2026): D3
    // amounts for placed pickups, from the sidecar pickups[]
    // d3_name + d3_ammo_count (table.gam generic ammo_count).
    //
    // D3 semantics (multisafe.cpp):
    //   - Shield / Energy: 12 x Diff_shield_energy_scalar
    //     (D3Difficulty.ShieldEnergyAmount). Stock Overload
    //     gives dl_powerup_shields/energy {20,18,15,12,10};
    //     D3 Hotshot gives 12. MAX is 200 in both games.
    //     Gated on the exact D3 name: Cloak/Invulnerability/
    //     Invisiblepowerup degrade to a SHIELDS item and
    //     Converter/Fullmap to ENERGY in the converter --
    //     those keep the stock amount (their real D3 effect
    //     is a separate build, audit bucket 3), never the
    //     Shield/Energy amount by item type alone.
    //   - Missile secondaries: ammo_count missiles
    //     (Concussion 1, 4packConc 4, Homing 1, 4packHoming
    //     4, Guided 1, Mega/Smart 1). Stock uses the prefab
    //     m_amount; the D3 count makes singles vs 4-packs
    //     data-driven. Count 0 (Betty4pack, Seeker3pack --
    //     table carries no count) keeps stock.
    //   - POWERUP_AMMO: Wave 3 (Dec 14) named default,
    //     Jason's call to change: 1 generic Overload ammo
    //     unit = 1 D3 shot/fuel unit of the named weapon.
    //     Vauss clip ammo_count 1250 tenths = 125 rounds;
    //     MassDriverAmmo 5 rounds; NapalmTank 100 fuel.
    //     Stock dl_powerup_ammo is {130,120,110,100,100,100}
    //     (real DLL static init, Dec 14), so a Vauss clip
    //     (125) sits right at stock scale and the default
    //     is sane until the player-guns slice maps D3
    //     weapons to slots with real per-shot costs, at
    //     which point this table is the named place to
    //     revisit. Only the three exact D3 names apply;
    //     guidebot items (Buddyextinguisher/antivirus,
    //     ammo_count 0) and every other AMMO pickup keep
    //     stock. The grant substitutes Player.AddAmmo via
    //     the same pending-amount mechanism.
    //   - Multiplayer: stock amounts stand (D3 SP model).
    //
    // Mechanism: Item.OnTriggerEnter prefix matches the item
    // to the nearest sidecar pickup record (typed by the
    // decision below, which keys on both the runtime item
    // type and the D3 name, so a nearest-match anomaly like
    // an upgrade orb beside a 4-pack cannot cross-apply) and
    // stashes a pending amount; Player.AddArmor/AddEnergy/
    // AddMissileAmmo prefixes substitute it. Stock removal,
    // FX, stats, and full-inventory refusal all stay stock.
    // Postfix clears the pending amount, so a refused pickup
    // (full shields) cannot leak into a later grant.
    internal static class PickupAmounts
    {
        private const string kTag = "[D3PickupAmounts]";
        private const float kMatchTolerance = 1f;

        internal const int kKindNone = 0;
        internal const int kKindArmor = 1;
        internal const int kKindEnergy = 2;
        internal const int kKindMissile = 3;
        internal const int kKindAmmo = 4;

        // POWERUP_AMMO named default table (see header):
        // exact D3 name -> generic ammo units granted.
        // Vauss clip is ammo_count/10 (tenths -> rounds);
        // the other two are ammo_count as-is. Decide()
        // re-derives from the sidecar ammo_count and only
        // applies when it matches the table, so a data
        // change fails open to stock instead of granting a
        // stale amount.
        private static bool AmmoDefault(string d3Name,
            int ammoCount, out float amount)
        {
            amount = 0f;
            if (d3Name == "Vauss clip" && ammoCount == 1250)
                amount = 125f;
            else if (d3Name == "MassDriverAmmo" &&
                     ammoCount == 5)
                amount = 5f;
            else if (d3Name == "NapalmTank" && ammoCount == 100)
                amount = 100f;
            else
                return false;
            return true;
        }

        private static int s_pendingKind = kKindNone;
        private static float s_pendingAmount;

        // Pure decision (offline-verifier driven): which D3
        // amount, if any, this pickup grants. Returns the
        // kind; amount is the grant (armor/energy points or
        // missile count). difficulty is the Overload level.
        internal static int Decide(string d3Name, string itemType,
            int ammoCount, int difficulty, bool isMultiplayer,
            out float amount)
        {
            amount = 0f;
            if (isMultiplayer || d3Name == null || itemType == null)
                return kKindNone;
            if (itemType == "POWERUP_SHIELD" && d3Name == "Shield")
            {
                amount = D3Difficulty.ShieldEnergyAmount(difficulty);
                return kKindArmor;
            }
            if (itemType == "POWERUP_ENERGY" && d3Name == "Energy")
            {
                amount = D3Difficulty.ShieldEnergyAmount(difficulty);
                return kKindEnergy;
            }
            if (itemType.StartsWith("MISSILE_") && ammoCount > 0)
            {
                amount = ammoCount;
                return kKindMissile;
            }
            if (itemType == "POWERUP_AMMO" &&
                AmmoDefault(d3Name, ammoCount, out amount))
                return kKindAmmo;
            amount = 0f;
            return kKindNone;
        }

        [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
        internal static class ItemOnTriggerEnterPatch
        {
            private static void Prefix(Item __instance)
            {
                try
                {
                    s_pendingKind = kKindNone;
                    if (__instance == null)
                        return;
                    // Dec 22 2026: bound instance identity
                    // first (matcen-spawned items have no
                    // placed record at their position).
                    PickupIdentity.Bound bound =
                        PickupIdentity.ForItem(__instance);
                    if (bound != null && bound.Record != null)
                    {
                        float boundAmount;
                        int boundKind = Decide(
                            bound.Record.D3Name,
                            __instance.m_type.ToString(),
                            bound.Record.D3AmmoCount,
                            D3Difficulty.CurrentDifficulty(),
                            GameplayManager.IsMultiplayerActive,
                            out boundAmount);
                        if (boundKind != kKindNone)
                        {
                            s_pendingKind = boundKind;
                            s_pendingAmount = boundAmount;
                            Debug.Log(kTag + " " +
                                bound.Record.D3Name + " (" +
                                __instance.m_type +
                                ") D3 amount " + boundAmount +
                                " kind " + boundKind +
                                " (bound)");
                        }
                        return;
                    }
                    D3Sidecar.SidecarData data = D3Sidecar.Get();
                    if (data == null || data.Pickups.Count == 0)
                        return;
                    Vector3 pos = __instance.transform.position;
                    // Shared PickupMatch helper (Dec 18 2026):
                    // 0.5 m margin inside the 1.0 m gate.
                    PickupMatch.Result match =
                        PickupMatch.Match(data, pos,
                            kMatchTolerance, null);
                    if (match.Ambiguous)
                        Debug.Log(kTag + " MISS amount at " +
                            pos + " " +
                            PickupMatch.Describe(match) +
                            " (stock amount stands)");
                    D3Sidecar.PickupRecord best = match.Record;
                    if (best == null)
                        return;
                    float amount;
                    int kind = Decide(
                        best.D3Name, __instance.m_type.ToString(),
                        best.D3AmmoCount,
                        D3Difficulty.CurrentDifficulty(),
                        GameplayManager.IsMultiplayerActive,
                        out amount);
                    if (kind == kKindNone)
                        return;
                    s_pendingKind = kind;
                    s_pendingAmount = amount;
                    Debug.Log(kTag + " " + best.D3Name + " (" +
                              __instance.m_type + ") D3 amount " +
                              amount + " kind " + kind);
                }
                catch (Exception ex)
                {
                    s_pendingKind = kKindNone;
                    Debug.Log(kTag + " OnTriggerEnter prefix " +
                              "failed (fail open): " + ex.Message);
                }
            }

            private static void Postfix()
            {
                s_pendingKind = kKindNone;
            }
        }

        [HarmonyPatch(typeof(Player), "AddArmor")]
        internal static class AddArmorPatch
        {
            private static void Prefix(ref float armor)
            {
                if (s_pendingKind == kKindArmor)
                    armor = s_pendingAmount;
            }
        }

        [HarmonyPatch(typeof(Player), "AddEnergy")]
        internal static class AddEnergyPatch
        {
            private static void Prefix(ref float energy)
            {
                if (s_pendingKind == kKindEnergy)
                    energy = s_pendingAmount;
            }
        }

        [HarmonyPatch(typeof(Player), "AddAmmo")]
        internal static class AddAmmoPatch
        {
            private static void Prefix(ref int ammo)
            {
                if (s_pendingKind == kKindAmmo)
                    ammo = (int)s_pendingAmount;
            }
        }

        [HarmonyPatch(typeof(Player), "AddMissileAmmo")]
        internal static class AddMissileAmmoPatch
        {
            private static void Prefix(ref int amt)
            {
                if (s_pendingKind == kKindMissile)
                    amt = (int)s_pendingAmount;
            }
        }
    }
}
