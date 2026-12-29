using System;
using System.Collections.Generic;
using Overload;
using UnityEngine;

namespace GameMod
{
    // aAISetTeam / aAIFlags physical consumer (Dec 28 2026
    // overnight bundle5). Until now both ops executed in the
    // script-state store only (AiGoals strings); the census
    // is 77 ai_team + 75 ai_flags calls, mostly L12 arena
    // teams, L10 Hood neutral-until-shot, L5 matcen
    // persistant. Bit definitions are D3 source
    // aistruct_external.h AIF_*; team lives in bits 16-17
    // (PTMC 0, REBEL 0x10000, HOSTILE 0x20000, NEUTRAL
    // 0x30000 -- the same mask D3Difficulty.IsRebelTeam
    // reads from the generic page).
    //
    // Implemented effects (physical_active honesty: the
    // converter/DLL derivation credits only these):
    // - TEAM_REBEL / TEAM_NEUTRAL: the bot does not fire
    //   or melee the player (rebel = player side; neutral
    //   = nobody, until shot). BotWeapons MaybeFire gate +
    //   BotMelee alert gate consult SuppressFire/Melee.
    // - AIF_ACT_AS_NEUTRAL_UNTIL_SHOT (0x20): no fire /
    //   melee until the bot takes damage (RobotDamage
    //   prefix NoteShot), then normal hostility.
    // - AIF_DISABLE_FIRING (0x800000) / DISABLE_MELEE
    //   (0x1000000): hard gates while set.
    // - AIF_PERSISTANT (0x40): never gives up the chase --
    //   awaken distance raised so stock AI keeps the
    //   player acquired (named approximation; D3 keeps
    //   the goal, stock keeps awareness).
    // Recorded-only bits (registry keeps them, no consumer
    // yet, named): STAYS_INOUT, DETERMINE_TARGET,
    // FLUCTUATE_SPEED_PROPERTIES, AUTO_AVOID_FRIENDS and
    // the rest. A mask touching only those bits stays
    // physical_active=false in the sidecar derivation.
    // Non-robot targets (L5 reactors, L9 covert ship)
    // keep a named registry entry + log; no shooter
    // consults building team yet, so those records also
    // stay physical_active=false.
    internal static class D3AiFlags
    {
        internal const string kTag = "[D3AiFlags]";
        internal const int kNeutralUntilShot = 0x00000020;
        internal const int kPersistant = 0x00000040;
        internal const int kTeamMask = 0x00030000;
        internal const int kTeamRebel = 0x00010000;
        internal const int kTeamHostile = 0x00020000;
        internal const int kTeamNeutral = 0x00030000;
        internal const int kDisableFiring = 0x00800000;
        internal const int kDisableMelee = 0x01000000;
        // Bits with a delivered consumer (derivation mirror
        // in converters/d3_script_state.py + D3Sidecar).
        internal const int kImplementedMask =
            kNeutralUntilShot | kPersistant | kTeamMask |
            kDisableFiring | kDisableMelee;

        // ---- pure decisions (offline-verifier driven) ----

        internal static int ApplyTeam(int flags, int team)
        {
            return (flags & ~kTeamMask) | (team & kTeamMask);
        }

        internal static int ApplyFlags(int flags, bool on,
            int mask)
        {
            return on ? flags | mask : flags & ~mask;
        }

        internal static bool MaskImplemented(int mask)
        {
            return (mask & kImplementedMask) != 0;
        }

        internal static bool SuppressFirePure(int flags,
            bool shot)
        {
            if ((flags & kDisableFiring) != 0)
                return true;
            int team = flags & kTeamMask;
            if (team == kTeamRebel)
                return true;
            if (team == kTeamNeutral && !shot)
                return true;
            if ((flags & kNeutralUntilShot) != 0 && !shot)
                return true;
            return false;
        }

        internal static bool SuppressMeleePure(int flags,
            bool shot)
        {
            if ((flags & kDisableMelee) != 0)
                return true;
            return SuppressFirePure(flags, shot);
        }

        internal static string TeamName(int flags)
        {
            switch (flags & kTeamMask)
            {
                case kTeamRebel: return "REBEL";
                case kTeamHostile: return "HOSTILE";
                case kTeamNeutral: return "NEUTRAL";
                default: return "PTMC";
            }
        }

        // ---- per-instance registry ----

        private class Entry
        {
            public int Flags;
            public bool Shot;
            public string Name;
        }

        private static readonly Dictionary<int, Entry>
            s_byRobot = new Dictionary<int, Entry>();
        private static readonly Dictionary<string, Entry>
            s_byName = new Dictionary<string, Entry>();
        private static string s_levelTag;

        private static void CheckLevel()
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            string tag = data != null ? data.LevelTag : null;
            if (tag != s_levelTag)
            {
                s_byRobot.Clear();
                s_byName.Clear();
                s_levelTag = tag;
            }
        }

        private static Entry ForRobot(Robot robot,
            string name)
        {
            CheckLevel();
            int id = robot.GetInstanceID();
            Entry e;
            if (!s_byRobot.TryGetValue(id, out e))
            {
                e = new Entry { Name = name };
                s_byRobot[id] = e;
            }
            if (name != null)
                e.Name = name;
            return e;
        }

        // aAISetTeam(team, obj) on a bound robot.
        internal static void SetTeam(Robot robot,
            string name, int team)
        {
            if (robot == null)
                return;
            Entry e = ForRobot(robot, name);
            e.Flags = ApplyTeam(e.Flags, team);
            Debug.Log(kTag + " ai_team " + (name ?? "?") +
                " -> " + TeamName(e.Flags) + " flags=0x" +
                e.Flags.ToString("X") + " suppressFire=" +
                SuppressFirePure(e.Flags, e.Shot) + ".");
        }

        // aAIFlags(on, mask, obj) on a bound robot.
        internal static void SetFlags(Robot robot,
            string name, bool on, int mask)
        {
            if (robot == null)
                return;
            Entry e = ForRobot(robot, name);
            e.Flags = ApplyFlags(e.Flags, on, mask);
            if (on && (mask & kPersistant) != 0 &&
                robot.AI_awaken_dist < 999f)
                // Persistant: stock awareness never drops
                // the player (named approximation above).
                robot.AI_awaken_dist = 999f;
            Debug.Log(kTag + " ai_flags " + (name ?? "?") +
                " " + (on ? "set" : "clear") + " 0x" +
                mask.ToString("X") + " -> flags=0x" +
                e.Flags.ToString("X") + " team=" +
                TeamName(e.Flags) + " suppressFire=" +
                SuppressFirePure(e.Flags, e.Shot) + ".");
        }

        // Non-robot target (reactor/ship): named registry
        // + log only; derivation keeps it recorded-only.
        internal static void SetNamed(string name, int team,
            bool isTeam, bool on, int mask)
        {
            if (name == null)
                return;
            CheckLevel();
            Entry e;
            if (!s_byName.TryGetValue(name, out e))
            {
                e = new Entry { Name = name };
                s_byName[name] = e;
            }
            e.Flags = isTeam
                ? ApplyTeam(e.Flags, team)
                : ApplyFlags(e.Flags, on, mask);
            Debug.Log(kTag + " " +
                (isTeam ? "ai_team" : "ai_flags") + " " +
                name + " (non-robot, recorded) team=" +
                TeamName(e.Flags) + " flags=0x" +
                e.Flags.ToString("X") + ".");
        }

        internal static bool SuppressFire(Robot robot)
        {
            if (robot == null)
                return false;
            Entry e;
            return s_byRobot.TryGetValue(
                       robot.GetInstanceID(), out e) &&
                   SuppressFirePure(e.Flags, e.Shot);
        }

        internal static bool SuppressMelee(Robot robot)
        {
            if (robot == null)
                return false;
            Entry e;
            return s_byRobot.TryGetValue(
                       robot.GetInstanceID(), out e) &&
                   SuppressMeleePure(e.Flags, e.Shot);
        }

        // Damage hook (RobotDamage prefix): first hit ends
        // neutral-until-shot / neutral-team passivity.
        internal static void NoteShot(Robot robot)
        {
            if (robot == null)
                return;
            Entry e;
            if (s_byRobot.TryGetValue(
                    robot.GetInstanceID(), out e) &&
                !e.Shot)
            {
                e.Shot = true;
                if ((e.Flags & kNeutralUntilShot) != 0 ||
                    (e.Flags & kTeamMask) == kTeamNeutral)
                    Debug.Log(kTag + " " +
                        (e.Name ?? "bot") +
                        " shot: neutral passivity ends, " +
                        "hostile now.");
            }
        }
    }
}
