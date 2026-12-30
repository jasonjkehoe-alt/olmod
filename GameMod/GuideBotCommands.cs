using HarmonyLib;
using Overload;
using System;
using UnityEngine;

namespace GameMod
{
    // D3 GuideBot F4 command menu skeleton (Dec 21 2026, Slice B;
    // applied on OLMod a56d16f with Jason's fresh-checkout approval
    // Dec 21 07:14 CT). Flight proof owed. See report
    // guidebot-sound-deployed-2026-12-21.md.
    //
    // D3 (manual p30-32): F4 menu, Shift+number quick commands:
    // exit ship, return to ship, find objective/shield/energy/
    // powerup/my powerups/robot/thief/marker, escort, repair,
    // rename, use item, chatter toggle.
    //
    // Dec 22 2026 (L3 flight: "menu comes up, commands don't
    // act"): every menu entry now acts or is not on the menu.
    //   1 Find Objective: GuidebotGoalRouter (universal route
    //     tiers; L1 canonical spawn->key stock path preserved).
    //   2 Return to Ship: router Player target (tracks ship) --
    //     the old code set only m_guidebot_goal, which stock
    //     GuidebotSetGoal overwrote; submode is what acts.
    //   3 Escort/Wait: AI_guidebot_submode = WANDER_NEAR_PLAYER
    //     (same fix; goal enum alone did nothing).
    //   4/5/6 Find Shield/Energy/Powerup: nearest live item of
    //     that type -> router Command target (same route tiers
    //     as Find Objective, incl. terrain/outdoor staging).
    //   7 Find Robot/Thief: thief if live, else nearest robot.
    //   8 Chatter toggle: consumer is the router's phase HUD
    //     messages (waiting/coming-back/come-on).
    // Exit ship / repair / rename / use item / find marker have
    // no honest implementation (bot always out, no supplies or
    // markers in converted levels) and are NOT on the menu --
    // removed Dec 22 instead of "(not wired)" entries Jason
    // could press to no effect. Every command gives HUD
    // feedback, including none-found / unreachable.
    // Shift+1..8 are D3 quick commands (no menu needed).
    //
    // Driver pattern mirrors D3HudDriver (MonoBehaviour Update +
    // OnGUI, DontDestroyOnLoad). Spawned from a DoModeGuidebot
    // prefix so it exists only once a GuideBot is live. F4 is
    // unbound in current GameMod (grep: no KeyCode.F4). Menu
    // does not pause the game (D3 does not either for F4 list
    // selection by number key). Fail-open: any exception logs
    // once and disables the menu, stock guidebot untouched.
    [HarmonyPatch(typeof(Robot), "DoModeGuidebot")]
    [HarmonyPriority(500)]
    public class Robot_DoModeGuidebot_GuideBotCommandsSpawn
    {
        static void Prefix(Robot __instance)
        {
            try
            {
                if (__instance.m_is_guide_bot)
                    GuideBotCommands.EnsureDriver();
            }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotCommands] spawn failed: " +
                    ex.Message);
            }
        }
    }

    // Centered D3 wheel (Dec 22 2026, Jason L3 flight): he
    // likes the big centered circle, wants it closer/smaller
    // (radius 0.34 -> 0.23 of min screen dim, font 20 -> 17),
    // the OTHER stock wheel gone, and D3 commands in the
    // centered wheel. So on D3 sidecar levels the stock
    // UIElement.DrawGuidebotWheel draw is suppressed (prefix
    // below; stock levels untouched) and the 12 sectors are
    // D3-first: 0 Find Objective, 1 Return, 2 Escort,
    // 3 Find Shield, 4 Find Energy, 5 Find Powerup,
    // 6 Find Robot, 7 Chatter (the wired F4 Command(1..8)),
    // then the stock leftovers that still act: 8 Energy
    // Center, 9 Armor, 10 Go Away, 11 Cryotube (same goal
    // assignments/flags as IssueGuidebotCommandFromWheel).
    // Legs A/B is OFF the wheel (F6 keeps it). F4 alias
    // retained. Selection: WHEEL analog stick; no-stick
    // release fallback unchanged (no pending sector = stock
    // move-direction command stands). On release the
    // IssueGuidebotCommandFromWheel prefix consumes our
    // pending sector and skips stock issue. Eye-call: if the
    // HOLOGUIDE STATUS panel lived inside DrawGuidebotWheel
    // it is suppressed with the stock wheel -- Jason's eye
    // decides whether it comes back.
    [HarmonyPatch(typeof(PlayerShip),
        "IssueGuidebotCommandFromWheel")]
    public class PlayerShip_IssueGuidebot_CombinedWheel
    {
        static bool Prefix(ref bool __result)
        {
            try
            {
                if (GuideBotCommands.ConsumeWheelSector())
                {
                    __result = true;
                    return false;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotWheel] issue failed (stock " +
                    "stands): " + ex.Message);
            }
            return true;
        }
    }

    // Suppress the stock wheel draw on D3 sidecar levels only
    // (Dec 22 2026): Jason saw two wheels -- stock + centered
    // D3. Stock levels / multiplayer keep the stock wheel.
    [HarmonyPatch(typeof(UIElement), "DrawGuidebotWheel")]
    public class UIElement_DrawGuidebotWheel_SuppressStock
    {
        private static bool s_logged;

        static bool Prefix()
        {
            try
            {
                if (!GameplayManager.IsMultiplayer &&
                    D3Sidecar.Get() != null)
                {
                    if (!s_logged)
                    {
                        s_logged = true;
                        Debug.Log("[GuideBotWheel] stock " +
                            "DrawGuidebotWheel suppressed on " +
                            "D3 level (centered D3 wheel only)");
                    }
                    return false;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotWheel] stock-wheel " +
                    "suppress failed (stock stands): " +
                    ex.Message);
            }
            return true;
        }
    }

    internal static class GuideBotCommands
    {
        internal static readonly string[] WheelLabels =
        {
            "Find Objective", "Return to Ship", "Escort/Wait",
            "Find Shield", "Find Energy", "Find Powerup",
            "Find Robot", "Chatter", "Find Energy",
            "Armor", "Go Away", "Cryotube",
        };
        private static int s_wheelSector = -1;
        private static int s_wheelPending = -1;
        private static float s_wheelPendingAt;
        private static bool s_wheelOpen;

        // Pure angle->sector (0 = top, clockwise, 12 sectors).
        internal static int SectorForAngle(float x, float y)
        {
            if (x * x + y * y < 0.04f)
                return -1;
            double deg = Math.Atan2(x, y) * 180.0 / Math.PI;
            if (deg < 0) deg += 360.0;
            return (int)((deg + 15.0) / 30.0) % 12;
        }

        internal static bool ConsumeWheelSector()
        {
            if (s_wheelPending < 0)
                return false;
            if (Time.time - s_wheelPendingAt > 2f)
            {
                s_wheelPending = -1;
                return false;
            }
            int sector = s_wheelPending;
            s_wheelPending = -1;
            ExecuteWheelSector(sector);
            Robot.m_guidebot_command = -1;
            return true;
        }

        private static void ExecuteWheelSector(int sector)
        {
            Debug.Log("[GuideBotWheel] sector " + sector + " " +
                WheelLabels[sector]);
            try
            {
                GameplayManager.AddHUDMessage("GUIDEBOT: " +
                    WheelLabels[sector].ToUpper());
            }
            catch (Exception) { }
            if (sector >= 8 && sector <= 11)
                s_lastCommand = 101 + sector - 8;
            switch (sector)
            {
                // D3-first sectors 0-7 = wired F4 Command(1..8).
                case 0: Command(1); break;
                case 1: Command(2); break;
                case 2: Command(3); break;
                case 3: Command(4); break;
                case 4: Command(5); break;
                case 5: Command(6); break;
                case 6: Command(7); break;
                case 7: Command(8); break;
                // Stock leftovers that still act.
                case 8:
                    // Dec 28 2026 unit4 sector-8 remap: D3
                    // levels have no energy centers, so the
                    // stock GO_TO_ENERGY_CENTER goal routes
                    // to nothing, ever (Dec 23 L4 flight).
                    // Sector 8 = Find Energy (Command 5),
                    // same as sector 4.
                    Command(5);
                    break;
                case 9:
                    GuidebotGoalRouter.Deactivate("wheel armor");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.GO_TO_ARMOR;
                    Robot.m_player_picked_up_guidebot_powerup =
                        false;
                    break;
                case 10:
                    GuidebotGoalRouter.Deactivate("wheel away");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.GO_AWAY;
                    Robot.m_guidebot_go_away = true;
                    Hud("GUIDEBOT GOING AWAY");
                    break;
                case 11:
                    GuidebotGoalRouter.Deactivate("wheel cryo");
                    Robot.m_guidebot_goal =
                        AIGuidebotSubmodeType.GO_TO_CRYOTUBE;
                    Robot.m_player_reached_cryotube = false;
                    break;
            }
            if (sector != 10)
                Robot.m_guidebot_go_away = false;
        }

        private static void TickWheel()
        {
            Player player = GameManager.m_local_player;
            bool open = player != null &&
                player.c_player_ship != null &&
                player.c_player_ship.m_wheel_select_state ==
                    WheelSelectState.GUIDEBOT &&
                Robot.GuidebotAlive;
            if (open)
            {
                float x = Controls.AnalogValue(
                    CCInput.WHEEL_LEFT, CCInput.WHEEL_RIGHT, false);
                float y = Controls.AnalogValue(
                    CCInput.WHEEL_DOWN, CCInput.WHEEL_UP, false);
                int sector = SectorForAngle(x, y);
                if (sector >= 0)
                    s_wheelSector = sector;
                if (!s_wheelOpen)
                {
                    // Dec 28 2026 wave1 (Jason L6: wheel
                    // only Find Objective selectable): log
                    // the analog read once per open so the
                    // next flight names whether the stick
                    // reaches us; keyboard fallback below
                    // makes every sector selectable anyway.
                    Debug.Log("[GuideBotWheel] open analog=(" +
                        x.ToString("F2") + "," +
                        y.ToString("F2") + ") sector=" +
                        s_wheelSector);
                    if (s_wheelSector < 0)
                        s_wheelSector = 0;
                }
                // Keyboard fallback while wheel is open:
                // Left/Right cycle sectors, 1-9/0 pick
                // sectors 0-9 directly. Controller stick
                // still wins whenever it deflects.
                if (Input.GetKeyDown(KeyCode.RightArrow))
                    s_wheelSector = (s_wheelSector + 1) % 12;
                if (Input.GetKeyDown(KeyCode.LeftArrow))
                    s_wheelSector = (s_wheelSector + 11) % 12;
                for (int n = 1; n <= 9; n++)
                    if (Input.GetKeyDown(KeyCode.Alpha0 + n))
                        s_wheelSector = n - 1;
                if (Input.GetKeyDown(KeyCode.Alpha0))
                    s_wheelSector = 9;
                s_wheelOpen = true;
            }
            else if (s_wheelOpen)
            {
                s_wheelOpen = false;
                if (s_wheelSector >= 0)
                {
                    s_wheelPending = s_wheelSector;
                    s_wheelPendingAt = Time.time;
                    s_wheelSector = -1;
                }
            }
        }

        private static GameObject s_driver;
        private static bool s_open;
        private static bool s_chatter = true;
        internal static bool ChatterEnabled { get { return s_chatter; } }
        // Dec 28 unit2: F4 command persistence.
        // 1..8 F4, 101..104 wheel stock leftovers.
        private static int s_lastCommand;
        private static int s_pendingCommand;
        internal static int LastCommand
        {
            get { return s_lastCommand; }
        }
        internal static void ResetForLevel()
        {
            s_lastCommand = 0;
            s_pendingCommand = 0;
        }
        internal static void RestoreCommand(int n,
            bool chatter)
        {
            s_chatter = chatter;
            if (!D3SaveSectionsCore.CommandKnown(n))
                return;
            s_lastCommand = n;
            if (n == 8) return; // chatter set above
            s_pendingCommand = n;
            EnsureDriver();
            Debug.Log("[GuideBotCommands] " +
                "[D3Reconcile] F4 command " + n +
                " pending re-issue, chatter=" +
                chatter);
        }
        private static void ApplyPendingCommand()
        {
            if (s_pendingCommand == 0) return;
            Robot bot = Bot();
            if (bot == null || !Robot.GuidebotAlive)
                return;
            int n = s_pendingCommand;
            s_pendingCommand = 0;
            Debug.Log("[GuideBotCommands] re-issuing " +
                "restored F4 command " + n);
            if (n >= 101)
                ExecuteWheelSector(n - 101 + 8);
            else
                Command(n);
        }
        private static bool s_failed;

        internal static void EnsureDriver()
        {
            if (s_driver != null || s_failed)
                return;
            s_driver = new GameObject("GuideBotCommandsDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<GuideBotCommandsDriver>();
            Debug.Log("[GuideBotCommands] F4 menu driver live " +
                "(1-8 wired Dec 22; unwired D3 entries removed)");
        }

        internal static void Tick()
        {
            try { ApplyPendingCommand(); }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotCommands] pending " +
                    "command failed (fail open): " +
                    ex.Message);
                s_pendingCommand = 0;
            }
            try { TickInner(); }
            catch (Exception ex)
            {
                if (!s_failed)
                    Debug.Log("[GuideBotCommands] tick failed, " +
                        "menu disabled (fail open): " + ex.Message);
                s_failed = true;
                s_open = false;
            }
        }

        // Dec 28 2026 unit4 GuideBot powerup weapons
        // (audit item 9; D3 AIGame.cpp GBM_RTYPE /
        // GBM_EXTINGUISH, dec27-guidebot-fight.md):
        // buddyassist = R-Type: GuideBot mimics player
        // primary fire (AIF_GB_MIMIC_PLAYER_FIRING_HACK,
        // robotfire.cpp) -- one player-team bolt from the
        // bot along ship aim while FIRE_WEAPON is held,
        // 0.22 s cadence (named tuning; D3 copy uses the
        // player's weapon page, Omega/Napalm excluded --
        // bolt carrier is the approximation, earmarked).
        // buddyextinguisher: D3 starts with 3/level; ours
        // requires the pickup grant (named deviation --
        // grant recorded in D3PickupCoverage). When the
        // player burns and the bot is within 20 D3 units
        // (4 m, AIGame circle dist 20 x0.20) for 1.5 s of
        // spray, the burn is extinguished.
        private static float s_rtypeNextAt;
        private static float s_extinguishSince = -1f;
        internal static bool RTypeShouldFire(bool hasAssist,
            bool fireHeld, float now, float nextAt)
        {
            return hasAssist && fireHeld && now >= nextAt;
        }
        internal static bool ExtinguishReady(bool hasExt,
            bool burning, float distM, float sprayS)
        {
            return hasExt && burning && distM <= 4f &&
                sprayS >= 1.5f;
        }
        private static void TickPowerups()
        {
            Robot bot = Bot();
            if (bot == null || !Robot.GuidebotAlive)
                return;
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null)
                return;
            if (RTypeShouldFire(
                    D3PickupCoverage.HasBuddy("buddyassist"),
                    Controls.IsPressed(CCInput.FIRE_WEAPON),
                    Time.time, s_rtypeNextAt))
            {
                s_rtypeNextAt = Time.time + 0.22f;
                Vector3 dir = ship.transform.forward;
                try
                {
                    Player player = GameManager.m_local_player;
                    if (player != null)
                        ProjectileManager.PlayerFire(player,
                            ProjPrefab.proj_beam,
                            bot.transform.position +
                                dir * 0.5f,
                            Quaternion.LookRotation(dir),
                            0f, WeaponUnlock.LEVEL_0, true, 0);
                    Debug.Log("[GuideBotPowerup] R-Type mimic" +
                        " fire from GuideBot.");
                }
                catch (Exception ex)
                {
                    Debug.Log("[GuideBotPowerup] R-Type " +
                        "fire failed (fail open): " +
                        ex.Message);
                }
            }
            bool burning = PlayerWeapons.PlayerBurning;
            float dist = Vector3.Distance(
                bot.transform.position,
                ship.transform.position);
            if (D3PickupCoverage.HasBuddy(
                    "buddyextinguisher") && burning &&
                dist <= 4f)
            {
                if (s_extinguishSince < 0f)
                    s_extinguishSince = Time.time;
                if (ExtinguishReady(true, true, dist,
                        Time.time - s_extinguishSince))
                {
                    PlayerWeapons.ExtinguishPlayerBurn(
                        "GuideBot extinguisher");
                    Hud("GUIDEBOT EXTINGUISHED FIRE");
                    s_extinguishSince = -1f;
                }
            }
            else
                s_extinguishSince = -1f;
        }

        private static void TickInner()
        {
            if (s_failed)
                return;
            TickWheel();
            try { TickPowerups(); }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotPowerup] tick failed " +
                    "(fail open): " + ex.Message);
            }
            // Dec 22 2026 A/B: F6 toggles universal <-> hand
            // GuideBot legs live (rollback without redeploy).
            if (Input.GetKeyDown(KeyCode.F6))
            {
                ToggleLegsAb();
                return;
            }
            if (Input.GetKeyDown(KeyCode.F4))
            {
                s_open = !s_open;
                Debug.Log("[GuideBotCommands] F4 menu " +
                    (s_open ? "open" : "closed"));
                return;
            }
            // D3 quick commands: Shift+number, menu closed.
            if (!s_open && (Input.GetKey(KeyCode.LeftShift) ||
                    Input.GetKey(KeyCode.RightShift)))
            {
                for (int n = 1; n <= 8; n++)
                    if (Input.GetKeyDown(KeyCode.Alpha0 + n))
                    {
                        Command(n);
                        return;
                    }
            }
            if (!s_open)
                return;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                s_open = false;
                return;
            }
            for (int n = 1; n <= 9; n++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha0 + n))
                {
                    Command(n);
                    s_open = false;
                    return;
                }
            }
        }

        internal static void ToggleLegsAb()
        {
            try
            {
                D3Sidecar.SidecarData sc = D3Sidecar.Get();
                if (sc == null || !sc.GuidebotLegsAbAvailable)
                {
                    Debug.Log("[GuideBotCommands] F6 legs A/B: " +
                        "no A/B sections on this level");
                    return;
                }
                string next = sc.GuidebotLegsMode == "universal"
                    ? "hand" : "universal";
                if (sc.ApplyGuidebotLegsMode(next))
                {
                    Robot_DoPathfindMovement_GuidebotSteering
                        .ClearCrossingsTableCache();
                    GuidebotGoalRouter.Deactivate(
                        "F6 legs A/B -> " + next);
                    GuidebotBnodeNav.Clear("F6 legs A/B");
                    Debug.Log("[GuideBotCommands] F6 legs A/B -> " +
                        next + " (legs=" + sc.GuidebotLegs.Count +
                        ", crossings source=" +
                        (sc.GuidebotCrossings != null
                            ? sc.GuidebotCrossings.Source : "none") +
                        ")");
                    try
                    {
                        GameplayManager.AddHUDMessage(
                            "GUIDEBOT LEGS: " + next.ToUpper());
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotCommands] F6 toggle failed: " +
                    ex.Message);
            }
        }

        private static void Hud(string msg)
        {
            try { GameplayManager.AddHUDMessage(msg, -1, true); }
            catch (Exception) { }
            Debug.Log("[GuideBotCommands] " + msg);
        }

        private static Robot Bot()
        {
            return Robot.m_guidebot;
        }

        // Nearest live item matching a predicate, from the bot.
        private static bool FindLiveItem(
            Func<Item, bool> match, out Vector3 pos, out int seg,
            out string label)
        {
            pos = Vector3.zero; seg = -1; label = null;
            Robot bot = Bot();
            if (bot == null || RobotManager.m_master_item_list == null)
                return false;
            Vector3 from = bot.transform.position;
            float best = float.MaxValue;
            for (int i = 0; i < RobotManager.m_master_item_list.Count; i++)
            {
                Item it = RobotManager.m_master_item_list[i];
                if (it == null || it.gameObject == null ||
                    !it.gameObject.activeInHierarchy || !match(it))
                    continue;
                float d = Vector3.Distance(from, it.transform.position);
                if (d < best)
                {
                    best = d;
                    pos = it.transform.position;
                    seg = it.m_current_segment;
                    label = it.m_type.ToString();
                }
            }
            return seg >= 0 || best < float.MaxValue;
        }

        private static bool FindLiveRobot(out Vector3 pos, out int seg,
            out string label)
        {
            pos = Vector3.zero; seg = -1; label = null;
            Robot bot = Bot();
            if (bot == null)
                return false;
            Vector3 from = bot.transform.position;
            float best = float.MaxValue;
            float bestThief = float.MaxValue;
            Vector3 thiefPos = Vector3.zero;
            int thiefSeg = -1;
            // Dec 26 2026: placed+matcen (Find Robot /
            // thief was blind to placed bots).
            Robot[] allRobots = RobotAi.AllRobotsCached();
            for (int i = 0; i < allRobots.Length; i++)
            {
                Robot r = allRobots[i];
                if (r == null || r.m_is_guide_bot || r.c_go == null ||
                    !r.c_go.activeInHierarchy || r.m_hp <= 0f)
                    continue;
                float d = Vector3.Distance(from, r.transform.position);
                string name = r.c_go.name != null
                    ? r.c_go.name.ToLowerInvariant() : "";
                if (name.Contains("thief") && d < bestThief)
                {
                    bestThief = d;
                    thiefPos = r.transform.position;
                    thiefSeg = r.SegmentIndex;
                }
                if (d < best)
                {
                    best = d;
                    pos = r.transform.position;
                    seg = r.SegmentIndex;
                    label = "ROBOT";
                }
            }
            if (thiefSeg >= 0 || bestThief < float.MaxValue)
            {
                pos = thiefPos; seg = thiefSeg; label = "THIEF";
                return true;
            }
            return best < float.MaxValue;
        }

        private static void FindTarget(string title, bool found,
            Vector3 pos, int seg, string label)
        {
            Robot bot = Bot();
            if (bot == null)
            {
                Hud("GUIDEBOT NOT DEPLOYED");
                return;
            }
            if (!found)
            {
                Hud("NO " + title.ToUpperInvariant() + " FOUND");
                return;
            }
            bool outdoor = seg >= 0 &&
                Robot_DoPathfindMovement_GuidebotSteering
                    .IsTerrainCube(seg) &&
                Robot_DoPathfindMovement_GuidebotSteering
                    .ResolveAnchorSegment(pos, seg) == seg;
            bool ok = GuidebotGoalRouter.ActivateTarget(bot, pos, seg,
                outdoor, title + (label != null ? " (" + label + ")" : ""),
                -1, -1, GuidebotGoalRouter.TargetKind.Command, true);
            if (!ok)
                Hud(title.ToUpperInvariant() + " UNREACHABLE");
        }

        private static bool FindEnergyCenter(
            out Vector3 pos, out string label)
        {
            pos = Vector3.zero; label = null;
            try
            {
                D3Sidecar.SidecarData sc = D3Sidecar.Get();
                if (sc == null || sc.Root == null)
                    return false;
                var arr = sc.Root["energy_centers"] as
                    Newtonsoft.Json.Linq.JArray;
                if (arr == null || arr.Count == 0)
                    return false;
                Robot bot = Bot();
                Vector3 from = bot != null
                    ? bot.transform.position : Vector3.zero;
                float best = float.MaxValue;
                foreach (var tok in arr)
                {
                    // Dec 30 Wave B: Dallas fuelcen
                    // off rooms are not Find Energy
                    // targets.
                    if (!ScriptState.IsRoomFuelcenOn(
                            (string)tok["room_name"],
                            tok["room"] != null
                                ? (int)tok["room"] : -1))
                        continue;
                    var pa = tok["pos"] as
                        Newtonsoft.Json.Linq.JArray;
                    if (pa == null || pa.Count < 3) continue;
                    Vector3 p = new Vector3(
                        (float)pa[0], (float)pa[1],
                        (float)pa[2]);
                    float d = Vector3.Distance(from, p);
                    if (d < best)
                    {
                        best = d; pos = p;
                        label = "room " + tok["room"] +
                            " " + tok["room_name"];
                    }
                }
                return best < float.MaxValue;
            }
            catch (Exception ex)
            {
                Debug.Log("[GuideBotCommands] energy " +
                    "center lookup failed (fail open): " +
                    ex.Message);
                return false;
            }
        }

        private static void Command(int n)
        {
            if (D3SaveSectionsCore.CommandKnown(n))
                s_lastCommand = n;
            Robot bot = Bot();
            switch (n)
            {
                case 1:
                    if (GuidebotGoalRouter.ShouldHandleFindObjective())
                    {
                        if (!GuidebotGoalRouter.ActivateCurrentGoal(bot, true))
                            Hud("OBJECTIVE UNREACHABLE / NONE ACTIVE");
                        break;
                    }
                    int next = Robot.FindNextGuidebotObjective(
                        force_find: true);
                    if (next == -1)
                    {
                        Hud("NO OBJECTIVE REMAINING");
                        return;
                    }
                    Robot.m_guidebot_goal =
                        (AIGuidebotSubmodeType)next;
                    Hud("FIND OBJECTIVE: " +
                        (AIGuidebotSubmodeType)next);
                    break;
                case 2:
                {
                    // Return to Ship: router Player target tracks
                    // the ship through the same route tiers.
                    PlayerShip ship = GameManager.m_player_ship;
                    if (bot == null || ship == null)
                    {
                        Hud("GUIDEBOT NOT DEPLOYED");
                        break;
                    }
                    bool ok = GuidebotGoalRouter.ActivateTarget(bot,
                        ship.transform.position, ship.SegmentIndex,
                        ship.SegmentIndex >= 0 &&
                            Robot_DoPathfindMovement_GuidebotSteering
                                .IsTerrainCube(ship.SegmentIndex),
                        "Return to Ship", -1, -1,
                        GuidebotGoalRouter.TargetKind.Player, true);
                    if (!ok)
                    {
                        // Fallback that still acts: stock submode.
                        GuidebotGoalRouter.Deactivate("F4 return fallback");
                        Robot.AI_guidebot_submode =
                            AIGuidebotSubmodeType.GO_TO_PLAYER;
                        Robot.m_guidebot_goal =
                            AIGuidebotSubmodeType.NONE;
                        Robot.m_guidebot_lead_mode =
                            Robot.GuidebotLeadModes.TO_PLAYER;
                        Hud("RETURNING TO SHIP");
                    }
                    break;
                }
                case 3:
                    GuidebotGoalRouter.Deactivate("F4 escort/wait");
                    Robot.AI_guidebot_submode =
                        AIGuidebotSubmodeType.WANDER_NEAR_PLAYER;
                    Robot.m_guidebot_goal = AIGuidebotSubmodeType.NONE;
                    Robot.m_guidebot_lead_mode =
                        Robot.GuidebotLeadModes.TO_PLAYER;
                    Hud("GUIDEBOT ESCORTING / WAITING");
                    break;
                case 4:
                {
                    Vector3 pos; int seg; string label;
                    bool found = FindLiveItem(
                        it => it.m_type == ItemType.POWERUP_SHIELD,
                        out pos, out seg, out label);
                    FindTarget("Shield", found, pos, seg, label);
                    break;
                }
                case 5:
                {
                    // Dec 28 2026 wave1: energy CENTERS
                    // first (sidecar energy_centers[],
                    // RF_FUELCEN rooms -- Jason L6 "no
                    // energy center" though centers exist;
                    // the old search only saw pickup
                    // items). Nearest center to the bot,
                    // routed like any command target.
                    Vector3 cpos; string clabel;
                    if (FindEnergyCenter(out cpos, out clabel))
                    {
                        int cseg = -1;
                        try
                        {
                            cseg = GameManager.m_level_data
                                .FindSegmentContainingWorldPosition(
                                    cpos, -1);
                        }
                        catch (Exception) { }
                        FindTarget("Energy Center", true,
                            cpos, cseg, clabel);
                        break;
                    }
                    Vector3 pos; int seg; string label;
                    bool found = FindLiveItem(
                        it => it.m_type == ItemType.POWERUP_ENERGY ||
                              it.m_type == ItemType.POWERUP_AMMO,
                        out pos, out seg, out label);
                    FindTarget("Energy", found, pos, seg, label);
                    break;
                }
                case 6:
                {
                    Vector3 pos; int seg; string label;
                    bool found = FindLiveItem(
                        it => it.m_type != ItemType.NONE &&
                              it.m_type != ItemType.NUM &&
                              it.m_type != ItemType.KEY_SECURITY,
                        out pos, out seg, out label);
                    FindTarget("Powerup", found, pos, seg, label);
                    break;
                }
                case 7:
                {
                    Vector3 pos; int seg; string label;
                    bool found = FindLiveRobot(out pos, out seg, out label);
                    FindTarget("Robot", found, pos, seg, label);
                    break;
                }
                case 8:
                    s_chatter = !s_chatter;
                    Hud("GUIDEBOT CHATTER " +
                        (s_chatter ? "ON" : "OFF"));
                    break;
                default:
                    Hud("NO GUIDEBOT COMMAND " + n +
                        " (1-8; exit/repair/rename/marker not in D3 levels)");
                    break;
            }
        }

        internal static void DrawMenu()
        {
            if (s_failed)
                return;
            if (s_wheelOpen)
                DrawWheel();
            if (!s_open)
                return;
            string[] lines =
            {
                "GUIDEBOT (F4)",
                "1 Find Objective",
                "2 Return to Ship",
                "3 Escort / Wait",
                "4 Find Shield",
                "5 Find Energy",
                "6 Find Powerup",
                "7 Find Robot/Thief",
                "8 Chatter " + (s_chatter ? "on" : "off"),
                "Shift+1-8 quick commands",
                "Esc close",
            };
            GUI.Box(new Rect(40, 40, 320, 24 * lines.Length + 16),
                string.Join("\n", lines));
        }

        private static void DrawWheel()
        {
            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;
            float radius = Mathf.Min(Screen.width,
                Screen.height) * 0.23f;
            var style = new GUIStyle(GUI.skin.label);
            style.alignment = TextAnchor.MiddleCenter;
            style.fontSize = 17;
            for (int i = 0; i < 12; i++)
            {
                double a = i * Math.PI / 6.0;
                float x = cx + (float)Math.Sin(a) * radius;
                float y = cy - (float)Math.Cos(a) * radius;
                style.normal.textColor = i == s_wheelSector
                    ? Color.yellow : Color.white;
                GUI.Label(new Rect(x - 110, y - 16, 220, 32),
                    (i == s_wheelSector ? "> " : "") +
                    WheelLabels[i], style);
            }
            style.normal.textColor = Color.cyan;
            GUI.Label(new Rect(cx - 160, cy - 16, 320, 32),
                s_wheelSector >= 0
                    ? WheelLabels[s_wheelSector]
                    : "GUIDEBOT (stick to select)", style);
        }
    }

    public class GuideBotCommandsDriver : MonoBehaviour
    {
        private void Update() { GuideBotCommands.Tick(); }
        private void OnGUI() { GuideBotCommands.DrawMenu(); }
    }
}
