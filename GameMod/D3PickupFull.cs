using System;
using System.Collections.Generic;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 pickup-full feedback (Dec 21 2026, Jason: touching
    // a missile pickup while full gave no message/blink).
    //
    // D3 truth (PiccuEngine Descent3/multisafe.cpp
    // HandleWeaponPowerups + D3.STR): when a secondary pool
    // is full, added == 0, the pickup is NOT taken in SP
    // (*pickup = multi || added != 0) and the player gets a
    // normal (non-blinking) HUD message, e.g. "Concussion
    // Missiles Full" (TXI_MSG_CONCFULL, D3.STR 613). A
    // partial grant (added > 0, capped) still takes the
    // pickup. Same shape for primary ammo weapons (Vauss /
    // Napalm / Mass Driver "full" messages, D3.STR
    // 627/631/629), ammo pickups, GunBoy at cap
    // ("You Can't Carry Any More GunBoys", 656) and quad
    // already installed ("You already have Quad Lasers",
    // 639). Shield/energy globes stay on the stock path,
    // which already messages armor/energy maximum; D3 text
    // there is "Shields Full" / "Energy Full" (635/43) --
    // named earmark, not changed here.
    //
    // Our identity grant paths already refused full pools
    // and left the item in place; they just never said so.
    // This helper is the one place that says it: exact D3
    // text, throttled per message so standing on the item
    // (repeated OnTriggerEnter) does not spam the HUD.
    // D3 HUD messages live HUD_MESSAGE_TIME = 5 s
    // (hudmessage.cpp:57); throttle matches that.
    internal static class D3PickupFull
    {
        private const string kTag = "[D3PickupFull]";
        internal const float kThrottleSeconds = 5f;

        // Secondary identity order (PlayerSecondaries):
        // concussion homing impactmortar smart mega frag
        // guided napalmrocket cyclone blackshark.
        // D3.STR 613/615/605/617/619/603/621/607/609/611.
        private static readonly string[] kSecondaryFull =
        {
            "Concussion Missiles Full",
            "Homing Missiles Full",
            "Impact Mortars Full",
            "Smart Missiles Full",
            "Mega Missiles Full",
            "Frag Missiles Full",
            "Guided Missiles Full",
            "Napalm Rockets Full",
            "Cyclone Missiles Full",
            "Black Shark Missiles Full",
        };

        // Primary identity order (PlayerWeapons): Laser
        // Vauss Microwave Plasma Fusion SuperLaser
        // MassDriver Napalm EMD Omega. Only the ammo guns
        // have a D3 full message (627/629/631); energy guns
        // convert an already-owned pickup to energy in D3
        // and never refuse as full.
        private static readonly string[] kPrimaryFull =
        {
            null, "Vauss Cannon full", null, null, null,
            null, "Mass Driver full", "Napalm Cannon full",
            null, null,
        };

        internal const string kGunboyFull =
            "You Can't Carry Any More GunBoys";

        // Countermeasure full texts (Dec 22 2026 deploy
        // job). D3 caps 12/12/12/12 (multisafe.cpp
        // HandleCounterMeasurePowerups); the exact D3.STR
        // strings for these four were not in the audit
        // evidence, so these follow the GunBoy shape and
        // are named tuning, not quoted D3 text. Keyed by
        // D3PickupCoverage spec id.
        internal static string CounterMessage(string specId)
        {
            switch (specId)
            {
                case "chaff":
                    return "You Can't Carry Any More Chaff";
                case "proxminepowerup":
                    return "You Can't Carry Any More " +
                        "Proximity Mines";
                case "seeker3pack":
                    return "You Can't Carry Any More " +
                        "Seeker Mines";
                case "betty4pack":
                    return "You Can't Carry Any More " +
                        "Bouncing Betties";
                default:
                    return null;
            }
        }
        internal const string kQuadHave =
            "You already have Quad Lasers";

        // Pure message lookup (offline-verifier driven).
        // Null = D3 has no full message for this identity.
        internal static string SecondaryMessage(int index)
        {
            return index >= 0 && index < kSecondaryFull.Length
                ? kSecondaryFull[index] : null;
        }

        internal static string PrimaryMessage(int index)
        {
            return index >= 0 && index < kPrimaryFull.Length
                ? kPrimaryFull[index] : null;
        }

        // Pure throttle decision: show when this message was
        // last shown at least kThrottleSeconds ago (or
        // never). Times are realtime seconds.
        internal static bool ShouldShow(float lastShownAt,
            float now)
        {
            return lastShownAt < 0f ||
                now - lastShownAt >= kThrottleSeconds;
        }

        private static readonly Dictionary<string, float>
            s_lastShown = new Dictionary<string, float>();

        // Show the D3 full message (throttled) and log the
        // refusal once per shown message, so a flight log
        // proves the touch was seen. Item stays in place;
        // the caller owns that refusal.
        internal static void Show(Player player, string message)
        {
            if (player == null || message == null)
                return;
            float now = Time.realtimeSinceStartup;
            float last;
            if (!s_lastShown.TryGetValue(message, out last))
                last = -1f;
            if (!ShouldShow(last, now))
                return;
            s_lastShown[message] = now;
            player.CallTargetAddHUDMessage(
                player.connectionToClient, message, -1,
                priority: false);
            Debug.Log(kTag + " full pickup refused, item " +
                "left in place, HUD: " + message);
        }
    }
}
