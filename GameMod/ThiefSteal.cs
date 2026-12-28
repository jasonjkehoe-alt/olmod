using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Thiefbot steal mechanic (bot completion Dec 15 2026;
    // D3-truth repair Dec 17 2026, Jason flight report:
    // "Thiefbot doesn't steal anything; in D3 he steals,
    // record what he takes, drop/recover on his death,
    // on-screen message Thiefbot stole X").
    //
    // D3 source truth (D:\temp\Descent3-src):
    // - scripts/AIGame.cpp ThiefableItems table
    //   L1602-1632: 27 entries. Primaries 0-9
    //   0.70/0.50/0.70; secondaries 10-19
    //   0.50..0.90 / 0.00 / 0.90 (attempt_two_no_one is
    //   0.90 for every secondary, NOT the attempt_one
    //   value the Dec 15 disassembly read); accessories
    //   automap 1 (.2/.2/.2), headlight 2 (0/.2/.2),
    //   E2S converter 3 (.8/.4/.8), cloak 4 (1/.6/1),
    //   invulnerability 5 (1/.6/1), rapidfire 6
    //   (1/.6/1), quad lasers 7 (1/.6/1). Accessory ids
    //   are THIEFITEM_* in scripts/osiris_common.h
    //   L773-779: RAPIDFIRE=6, QUADFIRE=7 (the Dec 15
    //   build had quad on 6 and 7 inert).
    // - Thief::DoSteal L6193-6366: random entry order,
    //   each entry tried once per attempt, probability
    //   roll BEFORE the eligibility check; attempt 1
    //   uses attempt_one, attempt 2 uses attempt_two if
    //   attempt 1 succeeded else attempt_two_no_one.
    //   Trigger is AIN_MELEE_HIT (DoNotify L6594-6605):
    //   two attempts per melee hit. Capacity 25 stolen
    //   weapons + 10 stolen inventory items, checked
    //   per entry kind. Laser (primary index 0) is
    //   NEVER stolen (index != 0, L6259); keys/security
    //   passes and energy are not in the table at all,
    //   so a thief can never soft-lock a level.
    // - Secondary amount L6270-6284: eligible when
    //   ammo > 0 (not > 1); amount =
    //   min(ammo, rand * max + 1) with
    //   max = (int)((index > 14 ? 19-index : 14-index)
    //   / 2.5f + 1).
    // - Messages L149-154 + L6261/6289/6291/6315:
    //   primary/accessory "The thief stole your %s!",
    //   secondary 1 "The thief stole a %s!", secondary
    //   N "The thief stole %d of your %ss!", via
    //   Player_AddHudMessage. Laugh L6326-6330:
    //   rand()%50 truthy (49/50) RbtThiefHehHehHeh,
    //   else RbtThiefLaugh (Dec 15 odds inverted).
    // - Accessory eligibility/effects: Descent3/
    //   Player.cpp ThiefPlayerHasItem L3987-4056 +
    //   ThiefStealItem L3880-3960 + ThiefReturnItem
    //   L3963-3984. Automap: always has it in SP;
    //   steal hides visited rooms (VisMap 1->2), return
    //   restores them. Headlight: always has it unless
    //   already stolen; steal turns it off + stolen
    //   flag, return clears the flag. Converter: only
    //   if in inventory. Cloak/invuln: only while
    //   active, steal ends the effect. Quad: only with
    //   DWBF_QUAD. RapidFire: only while recharge
    //   scalar < 1.
    // - Death/surrender: Thief::DoDestroy L6844 and
    //   surrender (shields crossing below 20, L6729;
    //   spew at surrender+2.2 s, L6711) call
    //   SpewEverything L6746-6842: every stolen weapon
    //   and accessory is thrown out as a pickup.
    // - SuperThief::DoSteal L1837-1966: weapons only,
    //   NO accessories, NO probability roll (the
    //   SuperThiefableItems float column L1708-1730 is
    //   fire_delay for the stolen weapon it then
    //   fires, not a steal chance -- the Dec 15 build
    //   used it as one). Random order, first eligible
    //   wins, one steal per melee hit; Laser excluded
    //   (L1882); messages "The Super Thief stole a
    //   %s!" / "... %d of your %ss!" for secondaries
    //   (L1912-1914), plain thief wording for primaries
    //   (L1884, D3 quirk kept). It USES the stolen
    //   weapon -- not built here, named earmark.
    //
    // Dec 17 flight gap (output_log 08:37 CT, L2):
    // thief tracked, 4 bumps, "not taking anything"
    // every time, died with no loot. Player state then:
    // primaries owned=[0] Laser only (never stealable
    // in D3 either), quad=False, D3 missile pools
    // Concussion 0 / Homing 0 (fired dry before the
    // thief). The only D3-eligible entries were
    // automap + headlight, which the Dec 15 build left
    // inert -- so the eligible set was empty and no
    // steal could ever fire. Two more latent gaps:
    // secondaries were stolen from the stock
    // m_missile_ammo mirror (selected carrier only,
    // 0/desync for every other identity; the real pool
    // is PlayerSecondaries.s_ammo since Dec 16), and
    // death-drop carrier items could not re-grant the
    // D3 identity (MatchPickup only grants within 2 m
    // of a placed sidecar pickup), so a dropped gun /
    // quad was lost as a stock item. There was also
    // no HUD message at all.
    //
    // This build: D3 table/messages/amounts exact;
    // automap + headlight + cloak + invuln + rapid +
    // quad accessories steal with real effects and
    // exact return; secondaries steal from the
    // identity pool; every steal is recorded per thief
    // instance and dropped on death / surrender spew
    // as a registered pickup that grants the exact
    // recorded item back on proximity (stock item
    // pickup disabled on the drop so it cannot grant
    // a stock carrier instead); thief despawn /
    // level clear returns loot directly so gear is
    // never lost. Bump = thief within 2.2 m with a
    // 1.5 s re-arm (named approximation of the D3
    // melee-hit event; flee is stock CLAWBOTB AI).
    // Converter accessory stays inert (no E2S
    // converter inventory exists in our player state;
    // probability mass stays, entry never succeeds --
    // named earmark). Secondary drop is one pickup
    // carrying the exact stolen amount (D3 spews one
    // powerup per unit; named deviation, exact
    // recovery either way). Identity: BotWeapons
    // latch (Thiefbot/superthief gnames only).
    // Fail-open everywhere.
    // SuperThief script consumer (Dec 23 2026, Jason L3
    // flight: touched twice, stole weapons both times,
    // never chased, no red laser sight, cartridge never
    // felt taken). D3 truth (scripts/AIGame.cpp
    // SuperThief L1736-2210): the generic's ai_type is
    // AIT_AIS (5, script-driven) -- SetMode switches the
    // AI type dynamically: WAIT -> INTRO (movie) ->
    // RANGED (AIT_EVADER1) <-> MELEE (AIT_MELEE1) every
    // 5-8 s / 3-6 s (rand()%150 > 20 to enter melee),
    // forced RANGED below shields/15. DoInit attaches
    // STEmitter at gunpoint 2 and arms Laser Level 1 -
    // Red; at intro anim frame 234 laser_on creates the
    // sight bolt (texture "Stlaser", emitter to raycast
    // hit point along facing, updated every interval).
    // The cartridge itself is NOT in DoSteal (weapons
    // only): Dallas level3 script 91 ghosts the Final
    // Cartridge at uncloak -- the script steals it.
    // Ours had no mode consumer at all: EvaderDriver
    // goal=False (ai_type 5), stock CLAWBOTB CLAW mode
    // jittered in place, battery declined, no sight.
    // This build drives the D3 modes: MELEE chases the
    // player to bump/steal range, RANGED flies Evader
    // move-relative at circle distance with CLAW illegal
    // so the representable battery can fire, red sight
    // beam from the head emitter while visible. Named
    // earmarks: Stlaser.ogf / superthiefemitter.OOF are
    // not in the poc bundle (verified Dec 23: 0 hits),
    // so the beam is a red LineRenderer until a poc
    // rebuild carries the real D3 texture -- Jason
    // approval needed for that approximation to stay;
    // stolen-weapon use + flares + Laser Level 5 table
    // battery (converter proj recipe absent) unbuilt.
    // Superthief D3 skin preload (Dec 22 2026, GuideBot
    // reskin pattern): entity_enemy_Superthief is a real poc
    // prefab (superthief.OOF, 18 mesh submodels + fi_mat_
    // superthief_* materials) but the .sp spawns the bot as
    // CLAWBOTB, so without this graft it wears the thiefbot
    // body -- and in Jason's Dec 22 L3 flight it wore nothing
    // at all (Dallas ghost never lifted, see ScriptState).
    // Cache the prefab while the poc bundle is still loaded
    // in PostLoadCleanup; the graft runs at latch.
    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(
        LevelLifecycle.PrioPostLoadPrefixSuperThief)]
    public class UserLevelLoader_PostLoadCleanup_SuperThief
    {
        static void Prefix()
        {
            try { ThiefSteal.PreloadSkin(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Thief] PostLoadCleanup skin " +
                    "preload failed (fail open): " + ex.Message);
            }
        }
    }

    internal static class ThiefSteal
    {
        internal const string kTag = "[D3Thief]";

        internal struct Entry
        {
            public int Id;
            public int Kind;
            public float F1, F2, F3;
        }

        internal static readonly Entry[] kTable =
            BuildTable();

        private static Entry[] BuildTable()
        {
            var list = new List<Entry>();
            for (int i = 0; i < 10; i++)
                list.Add(new Entry { Id = i, Kind = 0,
                    F1 = 0.7f, F2 = 0.5f, F3 = 0.7f });
            float[] sec = { 0.5f, 0.6f, 0.7f, 0.8f, 0.9f,
                            0.5f, 0.6f, 0.7f, 0.8f, 0.9f };
            for (int i = 0; i < 10; i++)
                list.Add(new Entry { Id = 10 + i, Kind = 1,
                    F1 = sec[i], F2 = 0f, F3 = 0.9f });
            list.Add(new Entry { Id = 1, Kind = 2,
                F1 = 0.2f, F2 = 0.2f, F3 = 0.2f });
            list.Add(new Entry { Id = 2, Kind = 2,
                F1 = 0f, F2 = 0.2f, F3 = 0.2f });
            list.Add(new Entry { Id = 3, Kind = 2,
                F1 = 0.8f, F2 = 0.4f, F3 = 0.8f });
            for (int i = 4; i <= 7; i++)
                list.Add(new Entry { Id = i, Kind = 2,
                    F1 = 1.0f, F2 = 0.6f, F3 = 1.0f });
            return list.ToArray();
        }

        // D3 secondary amount (AIGame.cpp L6270-6284).
        internal static int SecondaryAmount(int id,
            int ammo, float rand01)
        {
            if (ammo <= 0)
                return 0;
            int max = (int)((id > 14 ? 19 - id : 14 - id)
                / 2.5f + 1f);
            int amount = (int)(rand01 * max + 1f);
            return Math.Min(ammo, Math.Max(1, amount));
        }

        internal static string AccessoryName(int id)
        {
            switch (id)
            {
                case 1: return "Automap";
                case 2: return "Headlight";
                case 3: return "E2S Converter";
                case 4: return "Cloak";
                case 5: return "Invulnerability";
                case 6: return "RapidFire";
                case 7: return "Quad Lasers";
                default: return "accessory " + id;
            }
        }

        // D3 HUD wording (AIGame.cpp L149-154).
        internal static string StealMessage(bool super,
            int kind, string name, int amount)
        {
            if (kind == 1 && amount == 1)
                return super
                    ? "The Super Thief stole a " + name + "!"
                    : "The thief stole a " + name + "!";
            if (kind == 1)
                return super
                    ? "The Super Thief stole " + amount
                        + " of your " + name + "s!"
                    : "The thief stole " + amount
                        + " of your " + name + "s!";
            return "The thief stole your " + name + "!";
        }

        private class Stolen
        {
            public int Kind;
            public int Id;
            public int Amount;
            public float Timer;
            public string Name;
        }

        private class ThiefState
        {
            public Robot Robot;
            public bool Super;
            public float RearmAt;
            public float LastHp = -1f;
            public float SpewAt = -1f;
            public Vector3 LastPos;
            public bool HasLastPos;
            // SuperThief mode consumer state.
            public int Mode;
            public float ModeUntil;
            public float MaxHp;
            public LineRenderer Laser;
            public bool LaserOn;
            public readonly List<Stolen> Loot =
                new List<Stolen>();
        }

        private class Dropped
        {
            public GameObject Go;
            public Stolen Loot;
            public float BornAt;
        }

        private static readonly Dictionary<int, ThiefState>
            s_thieves = new Dictionary<int, ThiefState>();
        private static readonly List<Dropped> s_dropped =
            new List<Dropped>();
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static GameObject s_ticker;
        private static GameObject s_skinPrefab;
        private static AudioClip s_introClip;
        internal const string kSkinChild = "D3SuperThiefVisual";
        internal const string kStockHiddenPrefix =
            "D3StockHidden_";
        private static bool s_automapStolen;
        private static bool[] s_automapSnapshot;
        private static bool s_headlightStolen;

        internal static void OnLatched(Robot robot,
            string gname)
        {
            try
            {
                bool isThief = gname == "Thiefbot";
                bool isSuper = gname == "superthief";
                if (!isThief && !isSuper)
                    return;
                int id = robot.GetInstanceID();
                if (!s_thieves.ContainsKey(id))
                {
                    s_thieves[id] = new ThiefState
                    {
                        Robot = robot,
                        Super = isSuper,
                        RearmAt = 0f,
                    };
                    Debug.Log(kTag + " tracking " + gname
                        + " (steal on bump, drop on death)");
                }
                if (isSuper)
                {
                    GraftSuperSkin(robot);
                    if (robot.GetComponent<SuperMotion>()
                        == null)
                        robot.gameObject
                            .AddComponent<SuperMotion>();
                }
                EnsureTicker();
                LoadClips();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " OnLatched failed "
                    + "(fail open): " + ex.Message);
            }
        }


        // ---- Dec 28 unit2 S4: thief loot persistence --
        // Loot/mode/timers per thief (custom_name +
        // gname + pos identity), dropped loot with its
        // return payload, automap/headlight stolen
        // flags. Restore replaces same-process state
        // silently (ClearAll would return the loot to
        // the player -- the save is the truth).
        private static JObject LootJson(Stolen s)
        {
            var e = new JObject();
            e["kind"] = s.Kind;
            e["id"] = s.Id;
            e["amount"] = s.Amount;
            e["timer"] = s.Timer;
            e["name"] = s.Name;
            e["enc"] = D3SaveSectionsCore.LootEncode(
                s.Kind, s.Id, s.Amount, s.Timer, s.Name);
            return e;
        }
        private static Stolen LootFrom(JObject e)
        {
            if (e == null) return null;
            int kind, id, amount;
            string enc = (string)e["enc"];
            if (enc != null &&
                !D3SaveSectionsCore.LootDecodeOk(enc,
                    out kind, out id, out amount))
                return null;
            return new Stolen
            {
                Kind = e["kind"] == null ? 0
                    : e["kind"].Value<int>(),
                Id = e["id"] == null ? 0
                    : e["id"].Value<int>(),
                Amount = e["amount"] == null ? 0
                    : e["amount"].Value<int>(),
                Timer = e["timer"] == null ? 0f
                    : e["timer"].Value<float>(),
                Name = (string)e["name"],
            };
        }
        internal static JObject SnapshotJson()
        {
            try
            {
                bool anyLoot = s_dropped.Count > 0;
                foreach (KeyValuePair<int, ThiefState> kv
                         in s_thieves)
                    if (kv.Value.Loot.Count > 0 ||
                        kv.Value.Super)
                        anyLoot = true;
                if (s_thieves.Count == 0 && !anyLoot)
                    return null;
                var o = new JObject();
                o["v"] = 1;
                o["automap_stolen"] = s_automapStolen;
                if (s_automapSnapshot != null)
                {
                    var bits = new System.Text
                        .StringBuilder();
                    foreach (bool b in s_automapSnapshot)
                        bits.Append(b ? '1' : '0');
                    o["automap_bits"] = bits.ToString();
                }
                o["headlight_stolen"] = s_headlightStolen;
                var arr = new JArray();
                foreach (KeyValuePair<int, ThiefState> kv
                         in s_thieves)
                {
                    ThiefState st = kv.Value;
                    var e = new JObject();
                    e["super"] = st.Super;
                    e["gname"] = st.Super
                        ? "superthief" : "Thiefbot";
                    string custom = null;
                    Vector3 pos = st.LastPos;
                    if (st.Robot != null &&
                        st.Robot.gameObject != null)
                    {
                        pos = st.Robot.transform.position;
                        D3EntityTag tag = st.Robot
                            .gameObject
                            .GetComponent<D3EntityTag>();
                        if (tag != null)
                            custom = tag.CustomName;
                    }
                    e["custom_name"] = custom;
                    e["pos"] = new JArray(pos.x, pos.y,
                        pos.z);
                    e["mode"] = st.Mode;
                    e["mode_rem_s"] =
                        D3SaveSectionsCore.RelRemain(
                            st.ModeUntil, Time.time);
                    e["rearm_rem_s"] =
                        D3SaveSectionsCore.RelRemain(
                            st.RearmAt, Time.time);
                    e["spew_rem_s"] =
                        D3SaveSectionsCore.RelRemain(
                            st.SpewAt, Time.time);
                    e["last_hp"] = st.LastHp;
                    var loot = new JArray();
                    foreach (Stolen s in st.Loot)
                        loot.Add(LootJson(s));
                    e["loot"] = loot;
                    arr.Add(e);
                }
                o["states"] = arr;
                var darr = new JArray();
                foreach (Dropped d in s_dropped)
                {
                    if (d.Go == null) continue;
                    var e = new JObject();
                    Vector3 pos = d.Go.transform.position;
                    e["pos"] = new JArray(pos.x, pos.y,
                        pos.z);
                    e["loot"] = LootJson(d.Loot);
                    darr.Add(e);
                }
                o["dropped"] = darr;
                return o;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " snapshot failed " +
                    "(fail open): " + ex.Message);
                return null;
            }
        }
        private static Robot FindThiefRobot(string gname,
            string custom, Vector3 pos)
        {
            Robot best = null;
            float bestDist = float.MaxValue;
            Robot[] robots =
                Resources.FindObjectsOfTypeAll<Robot>();
            if (robots == null) return null;
            foreach (Robot r in robots)
            {
                if (r == null || r.gameObject == null ||
                    r.gameObject.scene.name == null ||
                    r.m_is_guide_bot || r.m_dying ||
                    r.m_hp <= 0f ||
                    !r.gameObject.activeInHierarchy)
                    continue;
                D3EntityTag tag = r.gameObject
                    .GetComponent<D3EntityTag>();
                bool gnameMatch = tag != null &&
                    string.Equals(tag.Gname, gname,
                        StringComparison
                            .OrdinalIgnoreCase);
                bool customMatch = custom != null &&
                    tag != null &&
                    string.Equals(tag.CustomName, custom,
                        StringComparison
                            .OrdinalIgnoreCase);
                string n = r.gameObject.name == null
                    ? "" : r.gameObject.name
                        .ToLowerInvariant();
                bool nameMatch = n.Contains("thief");
                if (!gnameMatch && !customMatch &&
                    !nameMatch)
                    continue;
                float d = Vector3.Distance(
                    r.transform.position, pos);
                if (customMatch) d -= 1000f;
                else if (gnameMatch) d -= 100f;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = r;
                }
            }
            return best;
        }
        internal static void RestoreJson(JObject o,
            bool finalCall, out int restored,
            out int degraded)
        {
            restored = 0; degraded = 0;
            if (o == null) { degraded = 1; return; }
            try
            {
                // Silent replace: no loot return.
                foreach (Dropped d in s_dropped)
                    if (d.Go != null)
                        UnityEngine.Object.Destroy(d.Go);
                s_dropped.Clear();
                s_thieves.Clear();
                s_spewCleanup.Clear();
                s_automapStolen =
                    o["automap_stolen"] != null &&
                    o["automap_stolen"].Value<bool>();
                s_headlightStolen =
                    o["headlight_stolen"] != null &&
                    o["headlight_stolen"].Value<bool>();
                string bits = (string)o["automap_bits"];
                if (bits != null)
                {
                    s_automapSnapshot =
                        new bool[bits.Length];
                    for (int i = 0; i < bits.Length; i++)
                        s_automapSnapshot[i] =
                            bits[i] == '1';
                    if (s_automapStolen)
                    {
                        Automap map =
                            GameplayManager.m_automap;
                        if (map != null &&
                            map.RuntimeChunk != null)
                            foreach (var chunk in
                                     map.RuntimeChunk)
                                if (chunk != null)
                                    chunk.VisibleOnMap =
                                        false;
                    }
                }
                if (s_headlightStolen)
                {
                    Player player =
                        GameManager.m_local_player;
                    if (player != null)
                    {
                        player.m_unlock_headlight = false;
                        if (player.c_player_ship != null)
                            player.c_player_ship
                                .DeactivateHeadlights();
                    }
                }
                var arr = o["states"] as JArray;
                if (arr != null)
                    foreach (JToken tok in arr)
                    {
                        JObject e = tok as JObject;
                        if (e == null)
                        {
                            degraded++;
                            continue;
                        }
                        string gname = (string)e["gname"]
                            ?? "Thiefbot";
                        string custom =
                            (string)e["custom_name"];
                        Vector3 pos = Vector3.zero;
                        var pa = e["pos"] as JArray;
                        if (pa != null && pa.Count >= 3)
                            pos = new Vector3(
                                pa[0].Value<float>(),
                                pa[1].Value<float>(),
                                pa[2].Value<float>());
                        var loot = new List<Stolen>();
                        var larr = e["loot"] as JArray;
                        if (larr != null)
                            foreach (JToken lt in larr)
                            {
                                Stolen s = LootFrom(
                                    lt as JObject);
                                if (s != null) loot.Add(s);
                                else degraded++;
                            }
                        Robot robot = FindThiefRobot(
                            gname, custom, pos);
                        if (robot == null)
                        {
                            degraded++;
                            if (finalCall)
                            {
                                // Never vanish: thief
                                // gone at load, gear
                                // returns to player.
                                foreach (Stolen s in loot)
                                    ReturnLoot(s);
                                if (loot.Count > 0)
                                    Debug.Log(kTag +
                                        " [D3Reconcile] " +
                                        "thief " + gname +
                                        " not found at " +
                                        "load; returned " +
                                        loot.Count +
                                        " loot item(s)");
                            }
                            continue;
                        }
                        OnLatched(robot, gname);
                        ThiefState st;
                        if (!s_thieves.TryGetValue(
                                robot.GetInstanceID(),
                                out st))
                        {
                            degraded++;
                            continue;
                        }
                        st.Loot.Clear();
                        st.Loot.AddRange(loot);
                        st.Mode = e["mode"] == null ? 0
                            : e["mode"].Value<int>();
                        st.ModeUntil =
                            D3SaveSectionsCore
                                .AbsFromRemain(
                                    e["mode_rem_s"] == null
                                        ? -1f
                                        : e["mode_rem_s"]
                                            .Value<float>(),
                                    Time.time);
                        st.RearmAt = Time.time +
                            Math.Max(0f,
                                e["rearm_rem_s"] == null
                                    ? 0f
                                    : e["rearm_rem_s"]
                                        .Value<float>());
                        st.SpewAt =
                            D3SaveSectionsCore
                                .AbsFromRemain(
                                    e["spew_rem_s"] == null
                                        ? -1f
                                        : e["spew_rem_s"]
                                            .Value<float>(),
                                    Time.time);
                        st.LastHp = e["last_hp"] == null
                            ? -1f
                            : e["last_hp"].Value<float>();
                        st.LastPos =
                            robot.transform.position;
                        st.HasLastPos = true;
                        restored++;
                        Debug.Log(kTag +
                            " [D3Reconcile] thief " +
                            gname + " custom=" +
                            (custom ?? "-") + " loot=" +
                            loot.Count + " mode=" +
                            st.Mode);
                    }
                // Dropped loot: kill strays stock
                // deserialize may have respawned, then
                // respawn with return payload.
                Item[] items =
                    Resources.FindObjectsOfTypeAll<Item>();
                if (items != null)
                    foreach (Item item in items)
                        if (item != null &&
                            item.gameObject != null &&
                            item.gameObject.name ==
                                "D3ThiefLoot" &&
                            item.gameObject.scene.name !=
                                null)
                            UnityEngine.Object.Destroy(
                                item.gameObject);
                var darr = o["dropped"] as JArray;
                if (darr != null)
                    foreach (JToken tok in darr)
                    {
                        JObject e = tok as JObject;
                        if (e == null)
                        {
                            degraded++;
                            continue;
                        }
                        Stolen s = LootFrom(
                            e["loot"] as JObject);
                        var pa = e["pos"] as JArray;
                        if (s == null || pa == null ||
                            pa.Count < 3)
                        {
                            degraded++;
                            continue;
                        }
                        Vector3 pos = new Vector3(
                            pa[0].Value<float>(),
                            pa[1].Value<float>(),
                            pa[2].Value<float>());
                        if (SpawnDrop(s, pos))
                            restored++;
                        else
                        {
                            ReturnLoot(s);
                            degraded++;
                        }
                    }
                EnsureTicker();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " restore failed " +
                    "(fail open): " + ex.Message);
                degraded++;
            }
        }

        internal static void ClearAll(string why)
        {
            try
            {
                int returned = 0;
                foreach (KeyValuePair<int, ThiefState> kv
                         in s_thieves)
                    foreach (Stolen s in kv.Value.Loot)
                    {
                        ReturnLoot(s);
                        returned++;
                    }
                foreach (Dropped d in s_dropped)
                {
                    ReturnLoot(d.Loot);
                    returned++;
                    if (d.Go != null)
                        UnityEngine.Object.Destroy(d.Go);
                }
                if (returned > 0)
                    Debug.Log(kTag + " ClearAll (" + why
                        + ") returned " + returned
                        + " stolen item(s) directly");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ClearAll return failed "
                    + "(fail open): " + ex.Message);
            }
            s_thieves.Clear();
            s_dropped.Clear();
            s_automapStolen = false;
            s_automapSnapshot = null;
            s_headlightStolen = false;
        }

        private static void EnsureTicker()
        {
            if (s_ticker != null)
                return;
            s_ticker = new GameObject("D3ThiefTicker");
            UnityEngine.Object.DontDestroyOnLoad(s_ticker);
            s_ticker.AddComponent<ThiefTicker>();
        }

        private static void LoadClips()
        {
            foreach (string name in new[]
                { "RbtThiefLaugh", "RbtThiefHehHehHeh",
                  "RbtThiefGrab", "RbtThiefOveracting" })
            {
                if (s_clips.ContainsKey(name))
                    continue;
                foreach (AssetBundle bundle in
                         AssetBundle
                             .GetAllLoadedAssetBundles())
                {
                    if (bundle == null)
                        continue;
                    AudioClip clip =
                        bundle.LoadAsset<AudioClip>(name);
                    if (clip != null)
                    {
                        s_clips[name] = clip;
                        break;
                    }
                }
            }
        }

        private static void PlayAt(string name, Vector3 pos)
        {
            AudioClip clip;
            if (s_clips.TryGetValue(name, out clip)
                && clip != null)
                AudioSource.PlayClipAtPoint(clip, pos);
        }

        private static void Hud(string msg)
        {
            try
            {
                GameplayManager.AddHUDMessage(msg, -1, true);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " HUD message failed "
                    + "(fail open): " + ex.Message);
            }
            Debug.Log(kTag + " HUD: " + msg);
        }

        internal static void Tick()
        {
            TickSpewCleanup();
            Player player = GameManager.m_local_player;
            if (player == null
                || player.c_player_ship == null)
                return;
            Vector3 playerPos =
                player.c_player_ship.transform.position;
            for (int i = s_dropped.Count - 1; i >= 0; i--)
            {
                Dropped d = s_dropped[i];
                if (d.Go == null)
                {
                    ReturnLoot(d.Loot);
                    s_dropped.RemoveAt(i);
                    continue;
                }
                // A deactivated drop (chunk/NaN guard) is
                // reactivated, never silently unrecoverable
                // (Dec 21 2026 death-drop class).
                if (!d.Go.activeSelf)
                    d.Go.SetActive(true);
                if (Time.time - d.BornAt < 1.0f)
                    continue;
                if (Vector3.Distance(
                        d.Go.transform.position, playerPos)
                    <= 2.0f)
                {
                    ReturnLoot(d.Loot);
                    Hud("Recovered your " + d.Loot.Name
                        + "!");
                    UnityEngine.Object.Destroy(d.Go);
                    s_dropped.RemoveAt(i);
                }
            }
            if (s_thieves.Count == 0)
                return;
            var dead = new List<int>();
            foreach (KeyValuePair<int, ThiefState> kv
                     in s_thieves)
            {
                ThiefState state = kv.Value;
                Robot robot = state.Robot;
                if (robot == null)
                {
                    // Destroyed between ticks (explosion
                    // removed it before m_dying was seen):
                    // D3 DoDestroy still spews -- drop at
                    // the last known position, do not
                    // silently return loot directly.
                    if (state.Loot.Count > 0 &&
                        state.HasLastPos)
                        DropLoot(state, state.LastPos,
                            "death (destroyed)");
                    else
                    {
                        foreach (Stolen s in state.Loot)
                            ReturnLoot(s);
                        if (state.Loot.Count > 0)
                            Debug.Log(kTag + " thief gone "
                                + "with no last pos, "
                                + "returned "
                                + state.Loot.Count
                                + " stolen item(s) directly");
                    }
                    dead.Add(kv.Key);
                    continue;
                }
                state.LastPos = robot.transform.position;
                state.HasLastPos = true;
                if (robot.m_dying || robot.m_hp <= 0f)
                {
                    DropLoot(state,
                        robot.transform.position, "death");
                    dead.Add(kv.Key);
                    continue;
                }
                float hp = robot.m_hp;
                if (!state.Super && state.Loot.Count > 0
                    && state.SpewAt < 0f
                    && state.LastHp >= 20f && hp < 20f)
                {
                    state.SpewAt = Time.time + 2.2f;
                    Debug.Log(kTag + " thief surrendering "
                        + "(hp " + hp + "), spew in 2.2 s");
                }
                state.LastHp = hp;
                if (state.SpewAt >= 0f
                    && Time.time >= state.SpewAt)
                {
                    state.SpewAt = -1f;
                    DropLoot(state,
                        robot.transform.position,
                        "surrender spew");
                }
                float dist = Vector3.Distance(
                    robot.transform.position, playerPos);
                // Ghosted/cloaked thieves do not steal (Dec 22
                // 2026: the Dallas-ghosted superthief roamed
                // invisible + audible; D3 ghost = not in the
                // world until the intro unghosts it).
                if (dist <= BumpRadius(robot,
                        player.c_player_ship)
                    && Time.time >= state.RearmAt
                    && IsVisible(robot))
                {
                    state.RearmAt = Time.time + 1.5f;
                    Bump(state);
                }
            }
            foreach (int id in dead)
                s_thieves.Remove(id);
        }

        // D3 steal trigger is the melee hit (thief hull
        // contacts ship hull), not a fixed centre distance:
        // bump radius = thief bounds + ship bounds + slack,
        // clamped so a huge bounds read cannot steal
        // across a room. Pure core verifier-driven.
        internal static float BumpRadiusFor(float thiefR,
            float shipR)
        {
            float r = thiefR + shipR + 0.3f;
            if (r < 2.2f) r = 2.2f;
            if (r > 4.0f) r = 4.0f;
            return r;
        }

        // ---- SuperThief D3 mode cores (pure, verifier
        // driven; AIGame.cpp SetMode/DoInterval) ----
        internal const int kSuperWait = 0;
        internal const int kSuperRanged = 1;
        internal const int kSuperMelee = 2;

        // Mode transition: WAIT holds until visible
        // (intro uncloak), then RANGED. Expiry: MELEE ->
        // RANGED; RANGED -> MELEE when rand()%150 > 20
        // (rand01 > 20/150), else stays RANGED. Shields
        // below max/15 force RANGED (f_very_hurt).
        internal static int SuperModeStep(int mode,
            bool visible, bool expired, float rand01,
            float hpFrac)
        {
            if (!visible)
                return kSuperWait;
            if (mode == kSuperWait)
                return kSuperRanged;
            if (hpFrac < 1f / 15f)
                return kSuperRanged;
            if (!expired)
                return mode;
            if (mode == kSuperMelee)
                return kSuperRanged;
            return rand01 > 20f / 150f
                ? kSuperMelee : kSuperRanged;
        }

        // D3 next_mode_time spans: RANGED 5 + rand*3 s,
        // MELEE 3 + rand*3 s.
        internal static float SuperModeDuration(int mode,
            float rand01)
        {
            return mode == kSuperMelee
                ? 3f + rand01 * 3f
                : 5f + rand01 * 3f;
        }

        // Desired velocity for the active D3 mode.
        // MELEE (AIT_MELEE1): chase the player to melee
        // range at combat speed -- this is what brings
        // him to steal (bump) range without the player
        // closing the gap. RANGED (AIT_EVADER1
        // MOVE_RELATIVE): outside circle distance toward
        // the player, inside 0.7 x circle flee, between
        // strafe in 2 s axis blocks.
        internal static Vector3 SuperDesiredVelocity(
            int mode, Vector3 pos, Vector3 player,
            Vector3 right, Vector3 up, float circleM,
            float combatSpeed, float fleeSpeed,
            float time, int phase)
        {
            Vector3 to = player - pos;
            float dist = to.magnitude;
            if (dist < 0.01f)
                return Vector3.zero;
            Vector3 dir = to / dist;
            if (mode == kSuperMelee)
                return dir * combatSpeed;
            if (mode != kSuperRanged)
                return Vector3.zero;
            if (dist > circleM)
                return dir * combatSpeed;
            if (dist < 0.7f * circleM)
                return -dir * fleeSpeed;
            int axis = EvaderDriver.StrafeAxis(time, phase);
            Vector3 strafe = axis == 0 ? right
                : axis == 1 ? -right
                : axis == 2 ? up : -up;
            return strafe.normalized * combatSpeed;
        }

        // AIMoveTowardsDir accel cap (EvaderDriver
        // precedent): velocity toward goal velocity.
        internal static Vector3 SteerVelocity(Vector3 vel,
            Vector3 desired, float accel, float dt)
        {
            return Vector3.MoveTowards(vel, desired,
                accel > 0f ? accel * dt : float.MaxValue);
        }

        // Sight bolt end: emitter origin + facing x hit
        // distance, D3 ray length 2000 units x 0.20
        // scale = 400 m cap.
        internal static Vector3 LaserSightEnd(
            Vector3 origin, Vector3 forward, float hitDist)
        {
            float d = hitDist;
            if (d < 0f) d = 0f;
            if (d > 400f) d = 400f;
            return origin + forward.normalized * d;
        }

        private static float BumpRadius(Robot robot,
            PlayerShip ship)
        {
            float thiefR = 0f, shipR = 0f;
            try
            {
                foreach (Collider c in robot
                             .GetComponentsInChildren<
                                 Collider>(true))
                    if (c != null && c.enabled)
                        thiefR = Math.Max(thiefR,
                            c.bounds.extents.magnitude);
                if (ship != null)
                    foreach (Collider c in ship
                                 .GetComponentsInChildren<
                                     Collider>(true))
                        if (c != null && c.enabled)
                            shipR = Math.Max(shipR,
                                c.bounds.extents.magnitude);
            }
            catch (Exception) { }
            return BumpRadiusFor(thiefR, shipR);
        }

        // D3 spewed generic per stolen entry (AIGame.cpp
        // SpewEverything L6746-6842): the drop wears this
        // identity's real D3 model. Pure, verifier-driven.
        internal static string DropD3Name(int kind, int id,
            string name)
        {
            if (kind == 2)
            {
                switch (id)
                {
                    case 1: return "ThiefAutoMap";
                    case 2: return "HeadlightPowerup";
                    case 3: return "Converter";
                    case 4: return "Cloak";
                    case 5: return "Invulnerability";
                    case 6: return "Rapidfire";
                    case 7: return "QuadLaser";
                    default: return name;
                }
            }
            if (kind == 0 && id == 5)
                return "Superlaser";
            return name;
        }

        // Stock carrier prefab name per stolen entry.
        // Pure, verifier-driven. Quad rides the IMPULSE
        // carrier (its placed-pickup carrier), never the
        // rapid carrier; automap/headlight/converter ride
        // a neutral ammo carrier under their D3 graft,
        // never the afterburner/energy identity carriers.
        internal static string PrefabNameFor(int kind,
            int id)
        {
            if (kind == 0)
            {
                string[] items =
                {
                    "entity_item_impulse",
                    "entity_item_cyclone",
                    "entity_item_reflex",
                    "entity_item_crusher",
                    "entity_item_driller",
                    "entity_item_impulse",
                    "entity_item_lancer",
                    "entity_item_flak",
                    "entity_item_thunderbolt",
                    "entity_item_reflex",
                };
                return id >= 0 && id < items.Length
                    ? items[id] : "entity_item_ammo";
            }
            if (kind == 2)
            {
                switch (id)
                {
                    case 4: return "entity_item_cloak";
                    case 5: return "entity_item_invuln";
                    case 6: return "entity_item_rapid";
                    case 7: return "entity_item_impulse";
                    default: return "entity_item_ammo";
                }
            }
            return null; // secondaries: carrier table
        }

        private static string EligibleCensus()
        {
            int primaries = 0, missiles = 0;
            for (int i = 1; i < 10; i++)
                if (PlayerWeapons.ThiefOwnsPrimary(i))
                    primaries++;
            for (int i = 0; i < 10; i++)
                missiles += PlayerSecondaries.ThiefAmmo(i);
            return "eligible: non-laser primaries="
                + primaries + " missile ammo=" + missiles
                + " quad=" + PlayerWeapons.ThiefHasQuad
                + " automap=" + !s_automapStolen
                + " headlight=" + !s_headlightStolen;
        }

        private static void Bump(ThiefState state)
        {
            try
            {
                PlayAt("RbtThiefGrab",
                    state.Robot.transform.position);
                bool stole;
                if (state.Super)
                {
                    stole = StealPassSuper(state);
                }
                else
                {
                    bool first = StealPass(state, 1, false);
                    bool second =
                        StealPass(state, 2, first);
                    stole = first || second;
                }
                if (stole)
                {
                    string laugh =
                        UnityEngine.Random.Range(0, 50) != 0
                        ? "RbtThiefHehHehHeh"
                        : "RbtThiefLaugh";
                    PlayAt(laugh,
                        state.Robot.transform.position);
                }
                else
                {
                    Debug.Log(kTag + " bump: not taking "
                        + "anything (" + EligibleCensus()
                        + ")");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Bump failed "
                    + "(fail open): " + ex.Message);
            }
        }

        private static List<Entry> ShuffledTable()
        {
            var order = new List<Entry>(kTable);
            for (int i = order.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                Entry tmp = order[i];
                order[i] = order[j];
                order[j] = tmp;
            }
            return order;
        }

        private static bool CapacityFull(ThiefState state,
            int kind)
        {
            int weaponLoot = 0, itemLoot = 0;
            foreach (Stolen s in state.Loot)
            {
                if (s.Kind == 2) itemLoot++;
                else weaponLoot++;
            }
            return kind == 2 ? itemLoot >= 10
                             : weaponLoot >= 25;
        }

        private static bool StealPass(ThiefState state,
            int pass, bool firstSucceeded)
        {
            foreach (Entry e in ShuffledTable())
            {
                float prob = pass == 1 ? e.F1
                    : (firstSucceeded ? e.F2 : e.F3);
                if (prob <= 0f
                    || UnityEngine.Random.value > prob)
                    continue;
                if (CapacityFull(state, e.Kind))
                    continue;
                if (TrySteal(state, e))
                    return true;
            }
            return false;
        }

        private static bool StealPassSuper(
            ThiefState state)
        {
            foreach (Entry e in ShuffledTable())
            {
                if (e.Kind == 2)
                    continue;
                if (CapacityFull(state, e.Kind))
                    continue;
                if (TrySteal(state, e))
                    return true;
            }
            return false;
        }

        private static bool TrySteal(ThiefState state,
            Entry e)
        {
            Stolen loot = null;
            if (e.Kind == 0)
            {
                if (e.Id == 0)
                    return false;
                int ammo;
                if (!PlayerWeapons.ThiefStealPrimary(
                        e.Id, out ammo))
                    return false;
                loot = new Stolen
                {
                    Kind = 0, Id = e.Id, Amount = ammo,
                    Name = PlayerWeapons
                        .ThiefPrimaryName(e.Id),
                };
            }
            else if (e.Kind == 1)
            {
                int idx = e.Id - 10;
                int amount = SecondaryAmount(e.Id,
                    PlayerSecondaries.ThiefAmmo(idx),
                    UnityEngine.Random.value);
                if (amount <= 0)
                    return false;
                int taken = PlayerSecondaries
                    .ThiefStealAmmo(idx, amount);
                if (taken <= 0)
                    return false;
                loot = new Stolen
                {
                    Kind = 1, Id = e.Id, Amount = taken,
                    Name = PlayerSecondaries
                        .ThiefName(idx),
                };
            }
            else
            {
                float timer;
                if (!TryStealAccessory(e.Id, out timer))
                    return false;
                loot = new Stolen
                {
                    Kind = 2, Id = e.Id, Amount = 1,
                    Timer = timer,
                    Name = AccessoryName(e.Id),
                };
            }
            state.Loot.Add(loot);
            Hud(StealMessage(state.Super, loot.Kind,
                loot.Name, loot.Amount));
            Debug.Log(kTag + " taking kind=" + loot.Kind
                + " id=" + loot.Id + " amount="
                + loot.Amount + " name=" + loot.Name
                + " loot now " + state.Loot.Count);
            return true;
        }

        private static bool TryStealAccessory(int id,
            out float timer)
        {
            timer = 0f;
            Player player = GameManager.m_local_player;
            if (player == null)
                return false;
            PlayerShip ship = player.c_player_ship;
            switch (id)
            {
                case 1:
                    if (s_automapStolen)
                        return false;
                    SnapshotAndHideAutomap();
                    s_automapStolen = true;
                    return true;
                case 2:
                    if (s_headlightStolen
                        || !player.m_unlock_headlight)
                        return false;
                    player.m_unlock_headlight = false;
                    if (ship != null)
                        ship.DeactivateHeadlights();
                    s_headlightStolen = true;
                    return true;
                case 3:
                    // E2S converter (Dec 18 2026): inventory
                    // state lives in D3PickupCoverage now.
                    return D3PickupCoverage.StealConverter();
                case 4:
                    if ((float)player.m_timer_cloak <= 0f
                        && !player.m_cloaked)
                        return false;
                    timer = (float)player.m_timer_cloak;
                    player.m_timer_cloak = 0f;
                    player.m_cloaked = false;
                    if (ship != null)
                        ship.DeactivateCloak();
                    return true;
                case 5:
                    if ((float)player.m_timer_invuln <= 0f)
                        return false;
                    timer = (float)player.m_timer_invuln;
                    player.m_timer_invuln = 0f;
                    player.m_invulnerable = false;
                    return true;
                case 6:
                    // D3 Rapidfire (Dec 17 2026) never sets
                    // the stock overdrive timer; steal the
                    // D3 timer when it is the active one.
                    if (D3Rapidfire.IsActive)
                    {
                        timer = D3Rapidfire.StealCancel();
                        return timer > 0f;
                    }
                    if ((float)player.m_timer_rapid <= 0f)
                        return false;
                    timer = (float)player.m_timer_rapid;
                    player.m_timer_rapid = 0f;
                    player.m_overdrive = false;
                    return true;
                case 7:
                    return PlayerWeapons.ThiefStealQuad();
                default:
                    return false;
            }
        }

        private static void SnapshotAndHideAutomap()
        {
            try
            {
                Automap map = GameplayManager.m_automap;
                if (map == null || map.RuntimeChunk == null)
                    return;
                s_automapSnapshot =
                    new bool[map.RuntimeChunk.Length];
                for (int i = 0;
                     i < map.RuntimeChunk.Length; i++)
                {
                    if (map.RuntimeChunk[i] == null)
                        continue;
                    s_automapSnapshot[i] =
                        map.RuntimeChunk[i].VisibleOnMap;
                    map.RuntimeChunk[i].VisibleOnMap = false;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " automap hide failed "
                    + "(fail open): " + ex.Message);
            }
        }

        private static void RestoreAutomap()
        {
            try
            {
                Automap map = GameplayManager.m_automap;
                if (map != null && map.RuntimeChunk != null
                    && s_automapSnapshot != null)
                {
                    int n = Math.Min(
                        map.RuntimeChunk.Length,
                        s_automapSnapshot.Length);
                    for (int i = 0; i < n; i++)
                        if (map.RuntimeChunk[i] != null
                            && s_automapSnapshot[i])
                            map.RuntimeChunk[i]
                                .VisibleOnMap = true;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " automap restore failed "
                    + "(fail open): " + ex.Message);
            }
            s_automapSnapshot = null;
            s_automapStolen = false;
        }

        private static void ReturnLoot(Stolen s)
        {
            try
            {
                Player player = GameManager.m_local_player;
                PlayerShip ship = player != null
                    ? player.c_player_ship : null;
                if (s.Kind == 0)
                {
                    PlayerWeapons.ThiefReturnPrimary(
                        s.Id, s.Amount);
                }
                else if (s.Kind == 1)
                {
                    PlayerSecondaries.ThiefReturnAmmo(
                        s.Id - 10, s.Amount);
                }
                else if (s.Id == 1)
                {
                    RestoreAutomap();
                }
                else if (s.Id == 2)
                {
                    if (player != null)
                        player.m_unlock_headlight = true;
                    s_headlightStolen = false;
                }
                else if (s.Id == 3)
                {
                    D3PickupCoverage.ReturnConverter();
                }
                else if (s.Id == 4 && player != null)
                {
                    player.m_timer_cloak = s.Timer;
                    player.m_cloaked = s.Timer > 0f;
                    if (ship != null && s.Timer > 0f)
                        ship.ActivateCloak();
                }
                else if (s.Id == 5 && player != null)
                {
                    player.m_timer_invuln = s.Timer;
                    player.m_invulnerable = s.Timer > 0f;
                }
                else if (s.Id == 6 && player != null)
                {
                    // Return as D3 Rapidfire remaining time
                    // (the steal source in a D3 level).
                    D3Rapidfire.RestoreRemaining(s.Timer);
                }
                else if (s.Id == 7)
                {
                    PlayerWeapons.ThiefReturnQuad();
                }
                Debug.Log(kTag + " returned kind=" + s.Kind
                    + " id=" + s.Id + " amount=" + s.Amount
                    + " name=" + s.Name);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ReturnLoot failed "
                    + "(fail open): " + ex.Message);
            }
        }

        // Dec 25 2026 L3: D3 thief/superthief spews
        // NOTHING but stolen loot (SpewEverything); the
        // stock Overload robot death spew dropped
        // shield+energy globes at the cartridge drop
        // spot -- Jason's yellow globe masking the
        // cartridge. Remove ungrafted, unplaced stock
        // shield/energy items at the death spot shortly
        // after death. Grafted scripted items (cartridge)
        // and sidecar-placed pickups are protected.
        internal static bool ShouldRemoveStockSpew(
            string itemType, float dist, bool hasGraft,
            bool hasSidecarRecord, bool isThiefLoot)
        {
            if (isThiefLoot || hasGraft || hasSidecarRecord)
                return false;
            if (dist > 3.5f)
                return false;
            return itemType == "POWERUP_SHIELD" ||
                itemType == "POWERUP_ENERGY";
        }

        private static readonly List<KeyValuePair<Vector3,
            float>> s_spewCleanup =
            new List<KeyValuePair<Vector3, float>>();

        internal static void TickSpewCleanup()
        {
            for (int i = s_spewCleanup.Count - 1; i >= 0; i--)
            {
                if (Time.time < s_spewCleanup[i].Value)
                    continue;
                Vector3 pos = s_spewCleanup[i].Key;
                s_spewCleanup.RemoveAt(i);
                try
                {
                    D3Sidecar.SidecarData data =
                        D3Sidecar.Get();
                    foreach (Item item in
                             Item.m_ItemList.ToArray())
                    {
                        if (item == null ||
                            item.transform == null)
                            continue;
                        float dist = Vector3.Distance(
                            item.transform.position, pos);
                        bool placed = false;
                        if (data != null)
                            foreach (D3Sidecar.PickupRecord
                                         rec in data.Pickups)
                                if (Vector3.Distance(rec.Pos,
                                        item.transform
                                            .position) <= 2f)
                                {
                                    placed = true;
                                    break;
                                }
                        if (ShouldRemoveStockSpew(
                                item.m_type.ToString(), dist,
                                D3PickupCoverage.HasAnyGraft(
                                    item.transform),
                                placed,
                                item.gameObject.name ==
                                    "D3ThiefLoot"))
                        {
                            Debug.Log(kTag +
                                " removed stock death-spew " +
                                item.m_type + " at " +
                                item.transform.position +
                                " (D3 thief spews loot only)");
                            UnityEngine.Object.Destroy(
                                item.gameObject);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " spew cleanup failed" +
                        " (fail open): " + ex.Message);
                }
            }
        }

        private static void DropLoot(ThiefState state,
            Vector3 pos, string why)
        {
            if (why.StartsWith("death"))
                s_spewCleanup.Add(
                    new KeyValuePair<Vector3, float>(
                        pos, Time.time + 0.75f));
            PlayAt("RbtThiefOveracting", pos);
            if (state.Loot.Count == 0)
            {
                // D3 truth (SpewEverything): a thief that
                // stole nothing spews nothing on death;
                // stock shield/energy spew is cleaned up
                // above (Dec 25 2026).
                Debug.Log(kTag + " thief " + why
                    + " with no loot (D3: spews nothing; "
                    + "stock spew cleanup scheduled)");
                return;
            }
            Debug.Log(kTag + " thief " + why
                + ", dropping " + state.Loot.Count
                + " stolen item(s)");
            Hud("The thief dropped your stolen gear!");
            int i = 0;
            foreach (Stolen s in state.Loot)
            {
                float angle = i * 2.399963f;
                Vector3 dropPos = pos + new Vector3(
                    Mathf.Cos(angle) * 1.2f, 0.3f,
                    Mathf.Sin(angle) * 1.2f);
                i++;
                if (!SpawnDrop(s, dropPos))
                    ReturnLoot(s);
            }
            state.Loot.Clear();
        }

        private static ItemPrefab PrefabFor(Stolen s)
        {
            string name = PrefabNameFor(s.Kind, s.Id);
            if (name != null)
            {
                try
                {
                    return (ItemPrefab)Enum.Parse(
                        typeof(ItemPrefab), name);
                }
                catch (Exception)
                {
                    return ItemPrefab.entity_item_ammo;
                }
            }
            switch (PlayerSecondaries
                        .ThiefCarrier(s.Id - 10))
            {
                case "FALCON":
                    return ItemPrefab
                        .entity_item_falcon4pack;
                case "HUNTER":
                    return ItemPrefab
                        .entity_item_hunter4pack;
                case "MISSILE_POD":
                    return ItemPrefab
                        .entity_item_missile_pod;
                case "CREEPER":
                    return ItemPrefab
                        .entity_item_creeper;
                case "NOVA":
                    return ItemPrefab.entity_item_nova;
                case "DEVASTATOR":
                    return ItemPrefab
                        .entity_item_devastator;
                case "TIMEBOMB":
                    return ItemPrefab
                        .entity_item_timebomb;
                case "VORTEX":
                    return ItemPrefab.entity_item_vortex;
                default:
                    return ItemPrefab.entity_item_ammo;
            }
        }

        private static bool SpawnDrop(Stolen s, Vector3 pos)
        {
            try
            {
                GameObject prefab = PrefabManager
                    .item_prefabs[(int)PrefabFor(s)];
                if (prefab == null)
                    return false;
                GameObject go = UnityEngine.Object
                    .Instantiate(prefab, pos,
                        Quaternion.identity);
                go.name = "D3ThiefLoot";
                foreach (Collider c in
                         go.GetComponentsInChildren<Collider>(
                             true))
                    c.enabled = false;
                Item dropItem = null;
                foreach (Item item in
                         go.GetComponentsInChildren<Item>(
                             true))
                {
                    item.enabled = false;
                    if (dropItem == null)
                        dropItem = item;
                }
                // Real D3 art for the spewed generic
                // (Dec 21 2026): quad wears QuadLaser,
                // accessories/primaries their coverage
                // model; stock carrier is only the
                // fail-open fallback. Protected from
                // NaN-guard neutralization.
                string d3Name = DropD3Name(s.Kind, s.Id,
                    s.Name);
                bool grafted = false;
                if (dropItem != null)
                {
                    if (d3Name == "QuadLaser")
                        grafted = PlayerWeapons
                            .GraftQuadVisual(dropItem);
                    else
                        grafted = D3PickupCoverage
                            .GraftDropVisual(dropItem,
                                d3Name);
                }
                PickupIdentity.ProtectLoot(go, pos,
                    d3Name);
                Debug.Log(kTag + " drop visual " + d3Name +
                    " grafted=" + grafted +
                    " carrier=" + PrefabFor(s));
                s_dropped.Add(new Dropped
                {
                    Go = go, Loot = s,
                    BornAt = Time.time,
                });
                Debug.Log(kTag + " dropped " + s.Name
                    + " at " + pos);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SpawnDrop failed: "
                    + ex.Message);
                return false;
            }
        }

        // Visible = any non-stock-hidden renderer enabled.
        // Pure core verifier-driven via the name rule.
        internal static bool RendererCountsVisible(
            string goName, bool enabled)
        {
            return enabled && (goName == null ||
                !goName.StartsWith(kStockHiddenPrefix));
        }

        internal static bool IsVisible(Robot robot)
        {
            if (robot == null)
                return false;
            foreach (Renderer r in robot
                         .GetComponentsInChildren<Renderer>(
                             true))
                if (r != null && RendererCountsVisible(
                        r.gameObject.name, r.enabled))
                    return true;
            return false;
        }

        // ScriptState ghost/cloak binding: the tracked thief
        // instance itself, wherever it has roamed -- never a
        // nearest-robot guess at its placed position.
        internal static Robot RobotForGname(string gname)
        {
            // Prefer the alive, active instance (Dec 22
            // 2026 cartridge/thief slice): after a
            // save-load the placed instance can linger
            // inactive beside the respawned thief, and
            // binding physical ops to it leaves the real
            // bot ghosted/invisible/unhittable.
            Robot fallback = null;
            foreach (KeyValuePair<int, ThiefState> kv
                     in s_thieves)
            {
                ThiefState st = kv.Value;
                if (st.Robot == null)
                    continue;
                if (!((gname == "superthief" && st.Super) ||
                      (gname == "Thiefbot" && !st.Super)))
                    continue;
                try
                {
                    if (st.Robot.gameObject
                            .activeInHierarchy &&
                        !st.Robot.m_dying &&
                        st.Robot.m_hp > 0f)
                        return st.Robot;
                }
                catch (Exception) { }
                if (fallback == null)
                    fallback = st.Robot;
            }
            return fallback;
        }

        internal static void PreloadSkin()
        {
            s_skinPrefab = null;
            s_introClip = null;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                if (s_skinPrefab == null)
                    s_skinPrefab = bundle.LoadAsset<GameObject>(
                        "entity_enemy_Superthief");
                if (s_introClip == null)
                    s_introClip = bundle.LoadAsset<AudioClip>(
                        "RbtSuperThiefIntroB");
                if (s_skinPrefab != null &&
                    s_introClip != null)
                    break;
            }
            Debug.Log(kTag + " superthief skin preload: prefab="
                + (s_skinPrefab != null)
                + " introClip=" + (s_introClip != null)
                + " (PostLoadCleanup prefix, bundle loaded)");
        }

        // Real D3 superthief body over the CLAWBOTB carrier.
        // Stock renderers hidden + renamed (ScriptState
        // SetVisible skips D3StockHidden_* so unghost never
        // resurrects the thiefbot body); stock moving_sm*
        // renamed so BotKeyframeDriver binds the graft rig.
        // Ghost state is preserved: graft renderers copy the
        // carrier's pre-graft visibility.
        private static void GraftSuperSkin(Robot robot)
        {
            try
            {
                if (robot == null ||
                    robot.transform.Find(kSkinChild) != null)
                    return;
                GameObject prefab = s_skinPrefab;
                if (prefab == null)
                {
                    foreach (AssetBundle bundle in AssetBundle
                                 .GetAllLoadedAssetBundles())
                    {
                        if (bundle == null)
                            continue;
                        prefab = bundle.LoadAsset<GameObject>(
                            "entity_enemy_Superthief");
                        if (prefab != null)
                            break;
                    }
                }
                if (prefab == null)
                {
                    Debug.Log(kTag + " superthief skin: poc " +
                        "entity_enemy_Superthief missing; " +
                        "carrier body stands (fail open)");
                    return;
                }
                bool wasVisible = IsVisible(robot);
                GameObject graft = UnityEngine.Object
                    .Instantiate(prefab, robot.transform,
                        false);
                graft.name = kSkinChild;
                graft.transform.localPosition = Vector3.zero;
                graft.transform.localRotation =
                    Quaternion.identity;
                graft.transform.localScale = Vector3.one;
                // Visual only: no second robot/rigidbody/
                // colliders/lights inside the carrier.
                foreach (MonoBehaviour mb in graft
                             .GetComponentsInChildren<
                                 MonoBehaviour>(true))
                    if (mb != null)
                        UnityEngine.Object.Destroy(mb);
                foreach (Rigidbody rb in graft
                             .GetComponentsInChildren<
                                 Rigidbody>(true))
                    if (rb != null)
                        UnityEngine.Object.Destroy(rb);
                foreach (Collider c in graft
                             .GetComponentsInChildren<
                                 Collider>(true))
                    if (c != null)
                        UnityEngine.Object.Destroy(c);
                foreach (Light l in graft
                             .GetComponentsInChildren<
                                 Light>(true))
                    if (l != null)
                        l.enabled = false;
                int graftRenderers = 0;
                foreach (Renderer r in graft
                             .GetComponentsInChildren<
                                 Renderer>(true))
                {
                    if (r == null)
                        continue;
                    r.enabled = wasVisible;
                    graftRenderers++;
                }
                int hidden = 0;
                foreach (Transform t in robot
                             .GetComponentsInChildren<
                                 Transform>(true))
                {
                    if (t == null ||
                        t.IsChildOf(graft.transform) ||
                        t == robot.transform)
                        continue;
                    if (t.name.StartsWith("moving_sm"))
                        t.name = kStockHiddenPrefix + t.name;
                }
                foreach (Renderer r in robot
                             .GetComponentsInChildren<
                                 Renderer>(true))
                {
                    if (r == null ||
                        r.transform.IsChildOf(
                            graft.transform))
                        continue;
                    r.enabled = false;
                    if (!r.gameObject.name.StartsWith(
                            kStockHiddenPrefix))
                        r.gameObject.name =
                            kStockHiddenPrefix +
                            r.gameObject.name;
                    hidden++;
                }
                Debug.Log(kTag + " superthief skin grafted: " +
                    "entity_enemy_Superthief renderers=" +
                    graftRenderers + " stockHidden=" + hidden +
                    " visible=" + wasVisible +
                    " (ghost state preserved)");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " superthief skin graft " +
                    "failed (fail open): " + ex.Message);
            }
        }

        // Intro reveal (Dallas script 91 uncloak): the D3
        // AIN movie/camera cut has no Overload equivalent --
        // named substitute, not a silent skip: intro clip +
        // HUD line at the moment the Super Thief appears and
        // the Final Cartridge ghosts (stolen).
        internal static void AnnounceIntro(Robot robot)
        {
            try
            {
                if (robot != null && s_introClip != null)
                    AudioSource.PlayClipAtPoint(s_introClip,
                        robot.transform.position);
                Hud("The Super Thief stole the data " +
                    "cartridge!");
                Debug.Log(kTag + " superthief intro reveal " +
                    "(uncloak): HUD + RbtSuperThiefIntroB; " +
                    "camera-cut/AIN movie = named earmark, " +
                    "no Overload equivalent");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " intro announce failed " +
                    "(fail open): " + ex.Message);
            }
        }

        // SuperThief mode driver, called from the
        // robot's FixedUpdate (SuperMotion). Ghosted /
        // cloaked: WAIT, stock roam stands, sight off --
        // D3 ghost is not in the world. Visible: D3 mode
        // cycle owns velocity; stock combat modes that
        // fight the goal velocity are illegal (Evader
        // precedent), CLAW legal only in MELEE so the
        // battery can fire in RANGED.
        internal static void DriveSuper(Robot robot)
        {
            ThiefState state;
            if (robot == null || !s_thieves.TryGetValue(
                    robot.GetInstanceID(), out state)
                || !state.Super)
                return;
            bool visible = IsVisible(robot)
                && !robot.m_dying && robot.m_hp > 0f;
            if (state.MaxHp <= 0f)
                state.MaxHp = Math.Max(robot.m_hp, 1f);
            int mode = SuperModeStep(state.Mode, visible,
                Time.time >= state.ModeUntil,
                UnityEngine.Random.value,
                robot.m_hp / state.MaxHp);
            if (mode != state.Mode)
            {
                state.Mode = mode;
                state.ModeUntil = Time.time
                    + SuperModeDuration(mode,
                        UnityEngine.Random.value);
                Debug.Log(kTag + " superthief mode -> "
                    + (mode == kSuperMelee ? "MELEE (chase/steal)"
                        : mode == kSuperRanged
                            ? "RANGED (evader + fire)"
                            : "WAIT (ghosted)")
                    + " hp=" + robot.m_hp + "/"
                    + state.MaxHp);
            }
            UpdateLaser(state, robot, visible);
            if (!visible || mode == kSuperWait)
                return;
            robot.AI_legal_CIRCLE = false;
            robot.AI_legal_ZIGZAG = false;
            robot.AI_legal_CHARGER = false;
            robot.AI_legal_GETBEHIND = false;
            robot.AI_legal_ZOOM = false;
            robot.AI_legal_BACKOFF = false;
            robot.AI_legal_CLAW = mode == kSuperMelee;
            Player player = GameManager.m_local_player;
            if (player == null
                || player.c_player_ship == null
                || robot.c_rigidbody == null)
                return;
            float circleM = 6f, combat = 8f, flee = 8f;
            float accel = 21.2f;
            D3Sidecar.RobotAiRecord ai;
            if (RobotAi.TryGetAi(robot, out ai) && ai != null)
            {
                int diff = D3Difficulty
                    .CurrentDifficulty();
                float? c = EvaderDriver.CircleDistM(ai);
                if (c.HasValue)
                    circleM = D3Difficulty.CircleDist(
                        c.Value, diff);
                float? combatTruth =
                    D3BotSpeed.CombatMps(ai);
                if (combatTruth.HasValue)
                    combat = D3Difficulty.EvaderGoalSpeed(
                        combatTruth.Value, diff);
                float? backoffTruth =
                    D3BotSpeed.BackoffMps(ai);
                flee = backoffTruth.HasValue
                    ? D3Difficulty.EvaderGoalSpeed(
                        Math.Abs(backoffTruth.Value),
                        diff)
                    : combat;
                float? a = EvaderDriver.AccelMps2(ai);
                if (a.HasValue)
                    accel = a.Value;
            }
            Vector3 desired = SuperDesiredVelocity(mode,
                robot.transform.position,
                player.c_player_ship.transform.position,
                robot.transform.right, robot.transform.up,
                circleM, combat, flee, Time.time,
                Math.Abs(robot.GetInstanceID()) % 8);
            Rigidbody rb = robot.c_rigidbody;
            if (float.IsNaN(rb.velocity.x)
                || float.IsNaN(desired.x))
                return;
            rb.velocity = SteerVelocity(rb.velocity,
                desired, accel, Time.fixedDeltaTime);
        }

        // Red head laser sight (D3 STEmitter + Stlaser
        // bolt; texture not in poc -- named earmark in
        // the file header). Beam from above/forward of
        // the hull centre along facing to the first hit.
        private static void UpdateLaser(ThiefState state,
            Robot robot, bool visible)
        {
            try
            {
                if (!visible)
                {
                    if (state.Laser != null)
                        state.Laser.enabled = false;
                    state.LaserOn = false;
                    return;
                }
                if (state.Laser == null)
                {
                    GameObject go = new GameObject(
                        "D3SuperThiefLaserSight");
                    go.transform.SetParent(
                        robot.transform, false);
                    LineRenderer lr = go.AddComponent
                        <LineRenderer>();
                    lr.useWorldSpace = true;
                    lr.positionCount = 2;
                    lr.startWidth = 0.035f;
                    lr.endWidth = 0.035f;
                    Shader sh = Shader.Find(
                        "Sprites/Default");
                    if (sh == null)
                        sh = Shader.Find("Unlit/Color");
                    if (sh != null)
                        lr.material = new Material(sh);
                    lr.startColor = new Color(1f, 0f, 0f,
                        0.9f);
                    lr.endColor = new Color(1f, 0f, 0f,
                        0.9f);
                    state.Laser = lr;
                    Debug.Log(kTag + " superthief laser "
                        + "sight ON (red beam, Stlaser "
                        + "texture earmark)");
                }
                Vector3 origin = robot.transform.position
                    + robot.transform.up * 0.55f
                    + robot.transform.forward * 0.6f;
                Vector3 fwd = robot.transform.forward;
                RaycastHit hit;
                float dist = Physics.Raycast(origin, fwd,
                    out hit, 400f,
                    ~0, QueryTriggerInteraction.Ignore)
                    ? hit.distance : 400f;
                state.Laser.enabled = true;
                state.Laser.SetPosition(0, origin);
                state.Laser.SetPosition(1,
                    LaserSightEnd(origin, fwd, dist));
                state.LaserOn = true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " laser sight failed "
                    + "(fail open): " + ex.Message);
            }
        }

        // Dev console for flight proof: uConsole
        // "d3thief [status|steal|drop]".
        internal static void DevCommand()
        {
            try
            {
                string arg = uConsole.GetNumParameters() > 0
                    ? uConsole.GetString() : "status";
                Debug.Log(kTag + " dev " + arg + ": thieves="
                    + s_thieves.Count + " dropped="
                    + s_dropped.Count + " "
                    + EligibleCensus());
                foreach (KeyValuePair<int, ThiefState> kv
                         in s_thieves)
                {
                    ThiefState state = kv.Value;
                    Debug.Log(kTag + " dev thief super="
                        + state.Super + " loot="
                        + state.Loot.Count + " hp="
                        + (state.Robot != null
                            ? state.Robot.m_hp : -1f));
                    if (arg == "steal"
                        && state.Robot != null)
                        Bump(state);
                    else if (arg == "drop"
                        && state.Robot != null)
                        DropLoot(state,
                            state.Robot.transform.position,
                            "dev drop");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " dev command failed: "
                    + ex.Message);
            }
        }
    }

    public class SuperMotion : MonoBehaviour
    {
        private void FixedUpdate()
        {
            try
            {
                ThiefSteal.DriveSuper(
                    GetComponent<Robot>());
            }
            catch (Exception ex)
            {
                Debug.Log(ThiefSteal.kTag
                    + " super motion failed (fail open): "
                    + ex.Message);
                enabled = false;
            }
        }
    }

    public class ThiefTicker : MonoBehaviour
    {
        private void Update()
        {
            try { ThiefSteal.Tick(); }
            catch (Exception ex)
            {
                Debug.Log(ThiefSteal.kTag
                    + " tick failed (fail open): "
                    + ex.Message);
            }
        }
    }
}
