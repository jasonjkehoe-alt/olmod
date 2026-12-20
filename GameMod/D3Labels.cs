using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 relabeling (Dec 20 2026, Jason: kill-feed bot
    // names and weapon switch labels to D3 names --
    // Napalm/Vauss, not Driller/Flak).
    //
    // Census of player-visible stock label leaks:
    //  - Weapon switch/selected HUD: ALREADY D3 for
    //    primaries (PlayerWeapons.HudName from sidecar
    //    identity, UpdateCurrentWeaponName postfix).
    //    Secondary label rides stock missile name in
    //    some surfaces -- relabeled here via HUD message
    //    interception table below.
    //  - Kill feed: GameplayManager.AddRecentKill(
    //    EnemyNames[(int)robot_type]) in
    //    Robot.StartExploding -- stock GOBLIN/KRAKEN/...
    //    Relabeled per-robot: StartExploding prefix
    //    captures the dying robot's D3 identity
    //    (BotWeapons latch gname), AddRecentKill prefix
    //    swaps the name. Unknown identity = stock label
    //    stands + loud log (fail-open, never blank).
    //  - Pickup/HUD messages: AddHUDMessage string
    //    interception, stock carrier weapon names ->
    //    D3 identity names (table below, universal).
    //  - Death/upgrade/automap/objective: upgrade screen
    //    is stock carrier tiers (named earmark -- D3 HUD
    //    default-off per Jason, removing upgrade screen
    //    is thinking-only); automap/objective text is
    //    converter/D3 text already. Earmarked in report.
    // Non-D3 levels untouched: gate is PlayerWeapons
    // identity layer active (bound D3 sidecar).
    internal static class D3Labels
    {
        private const string kTag = "[D3Labels]";

        // Stock carrier -> D3 identity (universal table,
        // sidecar carrier map Dec 14 census).
        internal static readonly Dictionary<string, string>
            kWeaponNames = new Dictionary<string, string>
        {
            { "DRILLER", "VAUSS" },
            { "FLAK CANNON", "NAPALM" },
            { "FLAK", "NAPALM" },
            { "CYCLONE", "PLASMA" },
            { "REFLEX", "MICROWAVE" },
            { "THUNDERBOLT", "FUSION" },
            { "LANCER", "MASSDRIVER" },
            { "CRUSHER", "EMD" },
            { "IMPULSE", "LASER" },
            { "FALCON", "CONCUSSION" },
            { "HUNTER", "HOMING" },
            { "TIMEBOMB", "IMPACT MORTAR" },
            { "NOVA", "SMART" },
            { "DEVASTATOR", "MEGA" },
            { "CREEPER", "FRAG" },
            { "MISSILE POD", "CYCLONE" },
            { "VORTEX", "BLACK SHARK" },
        };

        // Pure relabel (verifier): whole-word stock carrier
        // names in a HUD string -> D3 names. Unknown text
        // unchanged. d3Level=false = untouched stock.
        public static string Relabel(string s, bool d3Level)
        {
            if (!d3Level || string.IsNullOrEmpty(s))
                return s;
            string outS = s;
            foreach (KeyValuePair<string, string> kv
                     in kWeaponNames)
            {
                // Case-insensitive whole-phrase replace.
                int idx = 0;
                while (true)
                {
                    int hit = outS.IndexOf(kv.Key, idx,
                        StringComparison.OrdinalIgnoreCase);
                    if (hit < 0) break;
                    bool leftOk = hit == 0 ||
                        !char.IsLetter(outS[hit - 1]);
                    int end = hit + kv.Key.Length;
                    bool rightOk = end >= outS.Length ||
                        !char.IsLetter(outS[end]);
                    if (leftOk && rightOk)
                    {
                        outS = outS.Substring(0, hit) +
                            kv.Value +
                            outS.Substring(end);
                        idx = hit + kv.Value.Length;
                    }
                    else idx = hit + 1;
                }
            }
            return outS;
        }

        private static string s_pendingKillName;
        private static float s_pendingKillAt;
        private static readonly HashSet<string> s_unknownLogged =
            new HashSet<string>();

        internal static void NoteRobotDying(Robot robot)
        {
            if (!PlayerWeapons.IsActive || robot == null)
                return;
            string d3 = BotWeapons.D3NameFor(robot);
            if (d3 == null)
            {
                string stock = robot.robot_type.ToString();
                if (s_unknownLogged.Add(stock))
                    Debug.Log(kTag + " kill-feed unknown " +
                        "D3 identity for " + stock +
                        " -- stock label stands (fail open)");
                return;
            }
            s_pendingKillName = d3.ToUpperInvariant();
            s_pendingKillAt = Time.time;
        }

        internal static string ConsumeKillName(string stock)
        {
            if (!PlayerWeapons.IsActive)
                return stock;
            if (s_pendingKillName != null &&
                Time.time - s_pendingKillAt < 1f)
            {
                string name = s_pendingKillName;
                s_pendingKillName = null;
                // Preserve Super prefix if present.
                if (stock != null &&
                    stock.StartsWith("Super ",
                        StringComparison.OrdinalIgnoreCase))
                    return "Super " + name;
                return name;
            }
            return stock;
        }
    }

    [HarmonyPatch(typeof(Robot), "StartExploding")]
    public class D3Labels_Robot_StartExploding
    {
        static void Prefix(Robot __instance)
        {
            try { D3Labels.NoteRobotDying(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[D3Labels] dying hook failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "AddRecentKill")]
    public class D3Labels_AddRecentKill
    {
        static void Prefix(ref string s)
        {
            try { s = D3Labels.ConsumeKillName(s); }
            catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "AddHUDMessage")]
    public class D3Labels_AddHUDMessage
    {
        static void Prefix(ref string s)
        {
            try
            {
                s = D3Labels.Relabel(s,
                    PlayerWeapons.IsActive);
            }
            catch (Exception) { }
        }
    }
}
