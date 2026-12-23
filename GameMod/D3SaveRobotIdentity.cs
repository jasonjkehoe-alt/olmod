using System;
using System.Collections.Generic;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3SaveRobotIdentity.cs -- save-load robot identity
    // restoration (Jason, Dec 22 2026 20:37 CT: loading the
    // slot-6 L3 dome save gave default Overload bots; he
    // restarted L3 from scratch).
    //
    // ROOT CAUSE (live log output_log_20261222_203535 +
    // decoded slot-1/6 save + code): the save itself carries
    // D3 robot identity -- Game.Robots[] names are the D3 poc
    // prefabs (entity_enemy_bladesa/recoilb/clawbotb/dronea)
    // with type/hp/position, and D3SaveIdentity restored the
    // player (quad/afterburner, dome position, shield 200 /
    // energy 164, sidecar sp_sha256=381554734156 BOUND,
    // switches grafted 7/7). Stock deserialize, however,
    // respawns transient robots by Robot.type alone from the
    // STOCK prefab table: the loaded bots are
    // entity_enemy_BladesA(Clone) / entity_enemy_RecoilB(Clone)
    // (29-46 stock renderers, vs 6-16 on the D3 poc bodies a
    // fresh start places). Every D3 robot consumer then
    // misses them: identity matching is nearest placed
    // sidecar instance within 6 m plus a claimed-instance
    // set, and (a) the placed instances were already claimed
    // at PostLoadCleanup by the placed robots deserialize
    // replaced, and (b) awakened bots had moved 13-33 m from
    // their placed instance (the six L3 Tubbs), so
    // BotWeapons/RobotAi/RobotHp/DoorBotSounds never latch
    // them. Only the 7 bots still sitting on their spawn
    // point got D3 AI/HP via Robot.Start. D3Rebind's
    // re-assert list never included any robot consumer.
    //
    // FIX (general, no level literals):
    //  1. Stash Game.Robots[] identity (name/type/hp/pos,
    //     plus gname when a newer save embedded it) at the
    //     LoadSaveData funnel, before deserialize discards
    //     the name.
    //  2. After CompleteGameLoad / StartLevel, in an
    //     idempotent retry window (sidecar may bind late),
    //     match live robots to saved entries greedily by
    //     type + distance, graft the D3 poc body named by
    //     the save (MatcenD3BotFix.GraftD3Body -- the same
    //     validated graft matcen spawns use; failure leaves
    //     the stock body visible/hittable), rename the robot
    //     back to its D3 prefab name so the NEXT save carries
    //     D3 identity again, and force-latch the D3
    //     consumers (weapons/keyframes/thief/melee, AI,
    //     HP starting value with saved HP preserved, bot
    //     sounds) under the bot's D3 gname.
    //  3. Gname for pre-fix saves: nearest unclaimed sidecar
    //     instance of the same enemy type, greedy across the
    //     whole saved set, no 6 m cap (moved bots are the
    //     point) but a sanity cap; the assignment distance
    //     is logged per robot. Body identity is exact from
    //     the saved name regardless of gname confidence.
    //  4. Future saves embed D3Identity.robots[]
    //     {name,gname,type,hp,pos} (via D3SaveIdentity's
    //     embed), so gname stops being an inference.
    // GuideBot is excluded (GuideBotReskin owns it; it
    // already re-grafts on load). Death clears the stash.
    // Fail-open everywhere: a robot we cannot restore stays
    // stock and one log line says why; the save load itself
    // is never blocked.
    internal static class D3SaveRobotIdentity
    {
        internal const string kTag = "[D3SaveRobots]";
        private const float kApplySeconds = 15f;
        // Gname inference sanity cap for pre-fix saves.
        // Moved L3 Tubbs sat 13-33 m from spawn; a bot
        // further than this from every same-type instance
        // keeps its exact D3 body but stock consumers.
        private const float kGnameMaxDistM = 100f;
        // Live-to-saved match cap: deserialize respawns at
        // the saved position, so this is generous; it only
        // guards against matching a matcen spawn that
        // appeared during the window to a saved entry.
        private const float kMatchMaxDistM = 30f;

        internal sealed class SavedRobot
        {
            public string Name;      // entity_enemy_bladesa
            public string Gname;     // Tubbs, may be null
            public int Type;         // EnemyType value, -1 ?
            public float Hp;
            public float[] Pos;      // xyz
            // Save-state v2 ObjectMapping identity.
            public int InstId;
            public string CustomName;
            public bool Ghosted;
        }

        private static List<SavedRobot> s_pending;
        private static string s_levelTag;
        private static bool s_armed;
        private static float s_applyUntil;
        private static GameObject s_driver;
        private static readonly HashSet<int> s_restored =
            new HashSet<int>();
        private static bool s_summaryLogged;

        // ---- Pure helpers (offline-harness driven) ----

        // Stock respawn name: entity_enemy_<Type>(Clone)
        // with a capitalised type, or any (Clone) enemy.
        // Placed D3 bots carry the poc prefab name with no
        // (Clone) suffix. GuideBot is stock-named by design
        // and excluded by the caller.
        internal static bool IsStockCloneName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            return name.StartsWith("entity_enemy_",
                       StringComparison.OrdinalIgnoreCase) &&
                   name.EndsWith("(Clone)",
                       StringComparison.Ordinal);
        }

        // Poc prefab name from a saved robot name: strip
        // the (Clone) suffix stock adds to spawned copies.
        // Null when the name is not an enemy prefab name.
        internal static string PrefabNameFromSavedName(
            string name)
        {
            if (string.IsNullOrEmpty(name) ||
                !name.StartsWith("entity_enemy_",
                    StringComparison.OrdinalIgnoreCase))
                return null;
            string n = name;
            if (n.EndsWith("(Clone)",
                    StringComparison.Ordinal))
                n = n.Substring(0, n.Length - 7);
            return n.Length > "entity_enemy_".Length
                ? n : null;
        }

        // Restore decision for one matched robot.
        //   2 = graft D3 body + rename + force-latch
        //   1 = already D3-bodied: rename/latch only
        //   0 = leave alone (guidebot / no saved prefab)
        internal static int DecideRestore(string savedName,
            string liveName, bool isGuideBot,
            bool alreadyGrafted)
        {
            if (isGuideBot)
                return 0;
            if (PrefabNameFromSavedName(savedName) == null)
                return 0;
            if (alreadyGrafted)
                return 1;
            if (IsStockCloneName(liveName))
                return 2;
            // Live name already the D3 prefab name (placed
            // bot deserialize kept, or a previous restore):
            // no graft needed.
            if (string.Equals(liveName,
                    PrefabNameFromSavedName(savedName),
                    StringComparison.OrdinalIgnoreCase))
                return 1;
            return 2;
        }

        // Greedy assignment saved->live by type + distance.
        // savedTypes/liveTypes are EnemyType values (-1 =
        // unknown, matches anything); positions are xyz
        // triples. Returns per-saved live index or -1.
        // Global greedy (closest pair first) so close pairs
        // claim correctly; each live robot used once.
        internal static int[] MatchGreedy(int[] savedTypes,
            float[][] savedPos, int[] liveTypes,
            float[][] livePos, float maxDist)
        {
            int ns = savedTypes == null ? 0 : savedTypes.Length;
            int nl = liveTypes == null ? 0 : liveTypes.Length;
            int[] result = new int[ns];
            for (int i = 0; i < ns; i++) result[i] = -1;
            var pairs = new List<KeyValuePair<float, long>>();
            for (int s = 0; s < ns; s++)
            {
                if (savedPos == null || s >= savedPos.Length ||
                    savedPos[s] == null || savedPos[s].Length < 3)
                    continue;
                for (int l = 0; l < nl; l++)
                {
                    if (livePos == null || l >= livePos.Length ||
                        livePos[l] == null ||
                        livePos[l].Length < 3)
                        continue;
                    if (savedTypes[s] >= 0 && liveTypes[l] >= 0 &&
                        savedTypes[s] != liveTypes[l])
                        continue;
                    float dx = savedPos[s][0] - livePos[l][0];
                    float dy = savedPos[s][1] - livePos[l][1];
                    float dz = savedPos[s][2] - livePos[l][2];
                    float d = (float)Math.Sqrt(
                        dx * dx + dy * dy + dz * dz);
                    if (d <= maxDist)
                        pairs.Add(new KeyValuePair<float, long>(
                            d, ((long)s << 32) | (uint)l));
                }
            }
            pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
            var usedLive = new HashSet<int>();
            foreach (KeyValuePair<float, long> p in pairs)
            {
                int s = (int)(p.Value >> 32);
                int l = (int)(p.Value & 0xffffffffL);
                if (result[s] >= 0 || usedLive.Contains(l))
                    continue;
                result[s] = l;
                usedLive.Add(l);
            }
            return result;
        }

        // Parse saved robot identity from save JSON text:
        // Game.Robots[] (stock, always present) enriched by
        // D3Identity.robots[] gnames when a newer save
        // embedded them (matched by type + nearest pos).
        // Per-record degrade: a malformed entry is skipped
        // alone. Never throws.
        internal static List<SavedRobot> ParseSavedRobots(
            string jsonText)
        {
            var list = new List<SavedRobot>();
            if (string.IsNullOrEmpty(jsonText))
                return list;
            try
            {
                JObject root = JObject.Parse(jsonText);
                JObject game = root["Game"] as JObject;
                JArray robots = game == null
                    ? null : game["Robots"] as JArray;
                if (robots != null)
                {
                    foreach (JToken tok in robots)
                    {
                        try
                        {
                            SavedRobot sr = ParseOne(tok as JObject);
                            if (sr != null)
                                list.Add(sr);
                        }
                        catch (Exception) { }
                    }
                }
                // Save-state v2 robots: inst_id exact
                // identity enriches stock entries.
                JObject state = root["D3State"] as JObject;
                JArray stateRobots = state == null
                    ? null : state["robots"] as JArray;
                if (stateRobots != null)
                {
                    var v2 = new List<SavedRobot>();
                    foreach (JToken tok in stateRobots)
                    {
                        try
                        {
                            SavedRobot sr =
                                ParseEmbedded(tok as JObject);
                            if (sr != null)
                                v2.Add(sr);
                        }
                        catch (Exception) { }
                    }
                    if (list.Count == 0)
                    {
                        list.AddRange(v2);
                    }
                    else
                    {
                        int[] assign2 = MatchGreedy(
                            TypesOf(v2), PosOf(v2),
                            TypesOf(list), PosOf(list), 5f);
                        for (int i = 0; i < v2.Count; i++)
                        {
                            int j = assign2[i];
                            if (j < 0) continue;
                            list[j].InstId = v2[i].InstId;
                            list[j].CustomName =
                                v2[i].CustomName;
                            list[j].Ghosted = v2[i].Ghosted;
                            if (!string.IsNullOrEmpty(
                                    v2[i].Gname))
                                list[j].Gname = v2[i].Gname;
                            if (!string.IsNullOrEmpty(
                                    v2[i].Name))
                                list[j].Name = v2[i].Name;
                        }
                    }
                }
                // Embedded gnames (future saves).
                JObject id = root["D3Identity"] as JObject;
                JArray idRobots = id == null
                    ? null : id["robots"] as JArray;
                if (idRobots != null)
                {
                    var embedded = new List<SavedRobot>();
                    foreach (JToken tok in idRobots)
                    {
                        try
                        {
                            SavedRobot sr =
                                ParseEmbedded(tok as JObject);
                            if (sr != null)
                                embedded.Add(sr);
                        }
                        catch (Exception) { }
                    }
                    if (list.Count == 0)
                    {
                        list.AddRange(embedded);
                    }
                    else
                    {
                        // Enrich: greedy type+pos match.
                        int[] assign = MatchGreedy(
                            TypesOf(embedded), PosOf(embedded),
                            TypesOf(list), PosOf(list), 5f);
                        for (int i = 0; i < embedded.Count; i++)
                        {
                            int j = assign[i];
                            if (j >= 0 &&
                                !string.IsNullOrEmpty(
                                    embedded[i].Gname))
                                list[j].Gname = embedded[i].Gname;
                        }
                    }
                }
            }
            catch (Exception) { }
            return list;
        }

        private static int[] TypesOf(List<SavedRobot> l)
        {
            int[] t = new int[l.Count];
            for (int i = 0; i < l.Count; i++) t[i] = l[i].Type;
            return t;
        }

        private static float[][] PosOf(List<SavedRobot> l)
        {
            float[][] p = new float[l.Count][];
            for (int i = 0; i < l.Count; i++) p[i] = l[i].Pos;
            return p;
        }

        private static SavedRobot ParseOne(JObject entry)
        {
            if (entry == null)
                return null;
            JObject go = entry["gameObject"] as JObject;
            if (go == null)
                return null;
            string name = (string)go["name"];
            if (PrefabNameFromSavedName(name) == null)
                return null;
            float[] pos = null;
            JObject tr = go["transform"] as JObject;
            JArray lp = tr == null
                ? null : tr["localPosition"] as JArray;
            if (lp == null)
                lp = go["position"] as JArray;
            if (lp != null && lp.Count >= 3)
                pos = new float[] {
                    lp[0].Value<float>(), lp[1].Value<float>(),
                    lp[2].Value<float>() };
            if (pos == null)
                return null;
            int type = -1;
            float hp = 0f;
            JObject robot = entry["Robot"] as JObject;
            if (robot != null)
            {
                try { type = robot["type"].Value<int>(); }
                catch (Exception) { }
                try { hp = robot["hp"].Value<float>(); }
                catch (Exception) { }
            }
            return new SavedRobot {
                Name = name, Type = type, Hp = hp, Pos = pos };
        }

        private static SavedRobot ParseEmbedded(JObject e)
        {
            if (e == null)
                return null;
            string name = (string)e["name"] ??
                (string)e["prefab"];
            if (PrefabNameFromSavedName(name) == null)
                return null;
            JArray p = e["pos"] as JArray;
            if (p == null || p.Count < 3)
                return null;
            int type = -1;
            float hp = 0f;
            try { type = e["type"].Value<int>(); }
            catch (Exception) { }
            try { hp = e["hp"].Value<float>(); }
            catch (Exception) { }
            int instId = 0;
            bool ghosted = false;
            try { instId = e["inst_id"].Value<int>(); }
            catch (Exception) { }
            try { ghosted = e["ghosted"].Value<bool>(); }
            catch (Exception) { }
            return new SavedRobot {
                Name = name,
                Gname = (string)e["gname"],
                Type = type, Hp = hp,
                InstId = instId,
                CustomName = (string)e["custom_name"],
                Ghosted = ghosted,
                Pos = new float[] {
                    p[0].Value<float>(), p[1].Value<float>(),
                    p[2].Value<float>() } };
        }

        // ---- Save: snapshot for D3Identity embed ----

        // Live robot identity for the next save: D3 prefab
        // name (restored robots were renamed to it; placed
        // robots already carry it), latched gname when
        // known, type/hp/pos. Empty array on any failure --
        // identity must never break a save.
        internal static JArray SnapshotJson()
        {
            var arr = new JArray();
            try
            {
                // Active AND chunked-out (save-state v2:
                // stock serialize uses FindObjectsOfTypeAll;
                // active-only dropped the chunked-out L3
                // dronea from slot 7 identity).
                Robot[] robots = Resources
                    .FindObjectsOfTypeAll<Robot>();
                if (robots == null)
                    return arr;
                foreach (Robot robot in robots)
                {
                    try
                    {
                        if (robot == null ||
                            robot.gameObject == null ||
                            robot.gameObject.scene.name ==
                                null ||
                            robot.m_is_guide_bot ||
                            robot.transform == null)
                            continue;
                        string prefab =
                            PrefabNameFromSavedName(
                                robot.gameObject.name);
                        if (prefab == null)
                            continue;
                        Vector3 p = robot.transform.position;
                        var e = new JObject();
                        e["name"] = prefab;
                        e["inst_id"] = robot.gameObject
                            .GetInstanceID();
                        D3EntityTag tag = robot.gameObject
                            .GetComponent<D3EntityTag>();
                        string gname = tag != null &&
                            !string.IsNullOrEmpty(tag.Gname)
                            ? tag.Gname
                            : BotWeapons.D3NameFor(robot);
                        if (tag != null &&
                            !string.IsNullOrEmpty(
                                tag.CustomName))
                            e["custom_name"] =
                                tag.CustomName;
                        e["ghosted"] =
                            tag != null && tag.Ghosted;
                        if (!string.IsNullOrEmpty(gname))
                            e["gname"] = gname;
                        e["type"] = (int)robot.robot_type;
                        e["hp"] = robot.m_hp;
                        e["pos"] = new JArray(
                            p.x, p.y, p.z);
                        arr.Add(e);
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            return arr;
        }

        // ---- Load: stash, arm, restore ----

        internal static void StashFromSaveText(string text)
        {
            try
            {
                List<SavedRobot> list = ParseSavedRobots(text);
                // GuideBot rides in Game.Robots too; it is
                // not ours to restore.
                list.RemoveAll(sr =>
                    string.Equals(
                        PrefabNameFromSavedName(sr.Name),
                        "entity_enemy_Guidebot",
                        StringComparison.OrdinalIgnoreCase) ||
                    sr.Type == (int)EnemyType.GUIDEBOT);
                s_pending = list.Count > 0 ? list : null;
                s_restored.Clear();
                s_summaryLogged = false;
                s_armed = false;
                if (s_pending != null)
                    Debug.Log(kTag + " stashed " +
                        s_pending.Count +
                        " saved robot identit(ies) for " +
                        "save-load restore");
            }
            catch (Exception ex)
            {
                s_pending = null;
                Debug.Log(kTag + " stash failed (stock " +
                    "respawn stands): " + ex.Message);
            }
        }

        internal static void Arm(string why)
        {
            if (s_pending == null)
                return;
            try
            {
                s_levelTag = GameplayManager.Level == null
                    ? null : GameplayManager.Level.FileName;
            }
            catch (Exception) { }
            s_armed = true;
            s_applyUntil = Time.time + kApplySeconds;
            if (s_driver == null)
            {
                s_driver = new GameObject(
                    "D3SaveRobotIdentityDriver");
                UnityEngine.Object.DontDestroyOnLoad(s_driver);
                s_driver.AddComponent<
                    D3SaveRobotIdentityDriver>();
            }
            Debug.Log(kTag + " armed (" + why + ") level=" +
                (s_levelTag ?? "<none>") + " robots=" +
                s_pending.Count);
            Tick();
        }

        internal static void ClearPending(string why)
        {
            if (s_pending != null)
                Debug.Log(kTag + " pending cleared (" + why +
                    ") restored=" + s_restored.Count + "/" +
                    s_pending.Count);
            s_pending = null;
            s_armed = false;
            s_restored.Clear();
        }

        internal static void Tick()
        {
            if (s_pending == null || !s_armed)
                return;
            try
            {
                if (Time.time > s_applyUntil)
                {
                    if (!s_summaryLogged)
                    {
                        s_summaryLogged = true;
                        Debug.Log(kTag + " restore window " +
                            "over: restored " +
                            s_restored.Count + "/" +
                            s_pending.Count +
                            " saved robot(s); unrestored " +
                            "stay stock (see per-robot " +
                            "lines).");
                    }
                    ClearPending("window over");
                    return;
                }
                if (GameplayManager.IsMultiplayer)
                {
                    ClearPending("multiplayer");
                    return;
                }
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return; // not bound yet; retry in window
                string tag = GameplayManager.Level == null
                    ? null : GameplayManager.Level.FileName;
                if (tag == null ||
                    (s_levelTag != null && tag != s_levelTag))
                    return;
                RestoreAll(data);
                if (s_restored.Count >= s_pending.Count &&
                    !s_summaryLogged)
                {
                    s_summaryLogged = true;
                    Debug.Log(kTag + " restore complete: " +
                        s_restored.Count + "/" +
                        s_pending.Count +
                        " saved robot(s) D3-restored on " +
                        tag);
                    ClearPending("complete");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " tick failed (fail open): " +
                    ex.Message);
            }
        }

        private static void RestoreAll(
            D3Sidecar.SidecarData data)
        {
            Robot[] live =
                Resources.FindObjectsOfTypeAll<Robot>();
            if (live == null || live.Length == 0)
                return;
            var liveList = new List<Robot>();
            foreach (Robot r in live)
            {
                if (r != null && r.gameObject != null &&
                    r.gameObject.scene.name != null &&
                    !r.m_is_guide_bot &&
                    r.transform != null)
                    liveList.Add(r);
            }
            int[] savedTypes = TypesOf(s_pending);
            float[][] savedPos = PosOf(s_pending);
            int[] liveTypes = new int[liveList.Count];
            float[][] livePos = new float[liveList.Count][];
            for (int i = 0; i < liveList.Count; i++)
            {
                liveTypes[i] = (int)liveList[i].robot_type;
                Vector3 p = liveList[i].transform.position;
                livePos[i] = new float[] { p.x, p.y, p.z };
            }
            int[] assign = MatchGreedy(savedTypes, savedPos,
                liveTypes, livePos, kMatchMaxDistM);
            // ObjectMapping exact identity wins over greedy
            // (save-state v2): saved inst_id -> respawned
            // GameObject, zero distance guessing.
            if (SaveLoad.ObjectMapping != null)
            {
                var claimed = new HashSet<int>();
                for (int s = 0; s < s_pending.Count; s++)
                {
                    if (s_pending[s].InstId == 0)
                        continue;
                    GameObject go;
                    if (!SaveLoad.ObjectMapping.TryGetValue(
                            s_pending[s].InstId, out go) ||
                        go == null)
                        continue;
                    Robot exact = go.GetComponent<Robot>();
                    if (exact == null) continue;
                    int idx = liveList.IndexOf(exact);
                    if (idx < 0 || claimed.Contains(idx))
                        continue;
                    // Release any greedy claim on idx.
                    for (int s2 = 0; s2 < assign.Length; s2++)
                        if (s2 != s && assign[s2] == idx)
                            assign[s2] = -1;
                    assign[s] = idx;
                    claimed.Add(idx);
                }
            }
            // Gname inference for entries without one:
            // greedy nearest unclaimed same-type instance.
            Dictionary<int, string> gnames =
                InferGnames(data, assign, liveList);
            for (int s = 0; s < s_pending.Count; s++)
            {
                int l = assign[s];
                if (l < 0)
                    continue;
                Robot robot = liveList[l];
                int id = robot.GetInstanceID();
                if (s_restored.Contains(id))
                    continue;
                string gname;
                gnames.TryGetValue(s, out gname);
                if (RestoreOne(data, robot, s_pending[s],
                        gname))
                    s_restored.Add(id);
            }
        }

        // Per saved-index gname: embedded gname wins;
        // otherwise greedy assignment to sidecar robot
        // instances of the live robot's enemy type.
        private static Dictionary<int, string> InferGnames(
            D3Sidecar.SidecarData data, int[] assign,
            List<Robot> liveList)
        {
            var result = new Dictionary<int, string>();
            var pairs = new List<KeyValuePair<float, long>>();
            var pairGname = new Dictionary<long, string>();
            for (int s = 0; s < s_pending.Count; s++)
            {
                if (!string.IsNullOrEmpty(s_pending[s].Gname))
                {
                    result[s] = s_pending[s].Gname;
                    continue;
                }
                int l = assign[s];
                if (l < 0)
                    continue;
                string typeName =
                    liveList[l].robot_type.ToString();
                Vector3 pos = liveList[l].transform.position;
                foreach (D3Sidecar.RobotRecord rec in
                         data.Robots)
                {
                    if (rec.EnemyType != null &&
                        rec.EnemyType != typeName)
                        continue;
                    for (int i = 0; i < rec.Instances.Count;
                         i++)
                    {
                        float d = Vector3.Distance(pos,
                            rec.Instances[i].Pos);
                        if (d > kGnameMaxDistM)
                            continue;
                        // Instance identity for claiming
                        // rides a side table keyed by a
                        // unique pair id.
                        long pairId = ((long)s << 32) |
                            (uint)pairs.Count;
                        pairs.Add(
                            new KeyValuePair<float, long>(
                                d, pairId));
                        pairGname[pairId] = rec.Gname + "#" + i;
                    }
                }
            }
            pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
            var claimedInstances = new HashSet<string>();
            foreach (KeyValuePair<float, long> p in pairs)
            {
                int s = (int)(p.Value >> 32);
                if (result.ContainsKey(s))
                    continue;
                string instKey;
                if (!pairGname.TryGetValue(p.Value,
                        out instKey))
                    continue;
                if (claimedInstances.Contains(instKey))
                    continue;
                claimedInstances.Add(instKey);
                int hash = instKey.LastIndexOf('#');
                result[s] = hash > 0
                    ? instKey.Substring(0, hash) : instKey;
                Debug.Log(kTag + " gname inferred " +
                    result[s] + " for saved " +
                    s_pending[s].Name + " (nearest instance " +
                    p.Key.ToString("0.0") + " m; pre-fix " +
                    "save, body identity exact, gname " +
                    "nearest-instance)");
            }
            return result;
        }

        private static bool RestoreOne(
            D3Sidecar.SidecarData data, Robot robot,
            SavedRobot saved, string gname)
        {
            try
            {
                string prefabName =
                    PrefabNameFromSavedName(saved.Name);
                bool grafted = MatcenD3BotFix.HasGraft(robot);
                int decision = DecideRestore(saved.Name,
                    robot.gameObject.name,
                    robot.m_is_guide_bot, grafted);
                if (decision == 0)
                    return true; // nothing to do, counts done
                string graftResult = "already-d3";
                if (decision == 2)
                {
                    GameObject poc;
                    if (!MatcenD3BotFix.TryGetPrefab(
                            prefabName, out poc) &&
                        !MatcenD3BotFix.TryGetPrefab(
                            MatcenD3BotFix.PrefabNameFor(
                                robot.robot_type), out poc))
                    {
                        Debug.Log(kTag + " no poc prefab " +
                            prefabName + " for " +
                            (gname ?? saved.Name) +
                            " -- stock body stands, " +
                            "consumers still latched");
                        graftResult = "no-prefab";
                    }
                    else
                    {
                        string fail;
                        MatcenD3BotFix.GraftCounts? g =
                            MatcenD3BotFix.GraftD3Body(
                                robot, poc, out fail);
                        graftResult = g.HasValue
                            ? "grafted renderers=" +
                              g.Value.renderers +
                              " hidden_stock=" +
                              g.Value.hiddenBody
                            : "graft-failed:" + fail;
                    }
                }
                // Rename back to the D3 prefab name so the
                // next save carries D3 identity (stock
                // serialize writes the GO name; deserialize
                // ignores it, we stash it).
                try { robot.gameObject.name = prefabName; }
                catch (Exception) { }
                bool weapons = false, ai = false,
                     hp = false, sounds = false;
                if (!string.IsNullOrEmpty(gname))
                {
                    try
                    {
                        weapons = BotWeapons
                            .ForceLatchSaveLoad(robot, gname);
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " weapons latch " +
                            "failed: " + ex.Message);
                    }
                    try
                    {
                        ai = RobotAi.ForceApplySaveLoad(
                            robot, gname);
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " ai apply " +
                            "failed: " + ex.Message);
                    }
                    try
                    {
                        hp = RobotHp.ForceRestoreSaveLoad(
                            robot, gname, saved.Hp);
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " hp restore " +
                            "failed: " + ex.Message);
                    }
                    try
                    {
                        sounds = DoorBotSounds
                            .ForceLatchSaveLoad(robot, gname);
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " sounds latch " +
                            "failed: " + ex.Message);
                    }
                }
                Vector3 p = robot.transform.position;
                Debug.Log(kTag + " restored " +
                    (gname ?? "<no-gname>") + " prefab=" +
                    prefabName + " type=" + robot.robot_type +
                    " pos=(" + p.x.ToString("0.0") + "," +
                    p.y.ToString("0.0") + "," +
                    p.z.ToString("0.0") + ") hp=" +
                    robot.m_hp + "/" + robot.m_hp_starting +
                    " body=" + graftResult +
                    " weapons=" + weapons + " ai=" + ai +
                    " hpLatch=" + hp + " sounds=" + sounds);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " restore failed (fail " +
                    "open) " + saved.Name + ": " + ex.Message);
                return false;
            }
        }
    }

    public class D3SaveRobotIdentityDriver : MonoBehaviour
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
                D3SaveRobotIdentity.Tick();
            }
            catch (Exception ex)
            {
                Debug.Log("[D3SaveRobots] driver failed: " +
                    ex);
                enabled = false;
            }
        }
    }

    // Stash at the same funnel D3SaveIdentity uses:
    // LoadSaveData returns the save JSON text before
    // deserialize discards robot names.
    [HarmonyPatch(typeof(SaveLoad), "LoadSaveData")]
    internal static class D3SaveRobots_LoadSaveData
    {
        private static void Postfix(string __result)
        {
            D3SaveRobotIdentity.StashFromSaveText(__result);
        }
    }

    [HarmonyPatch(typeof(SaveLoad), "CompleteGameLoad")]
    internal static class D3SaveRobots_CompleteGameLoad
    {
        private static void Postfix()
        {
            try
            {
                D3SaveRobotIdentity.Arm("CompleteGameLoad");
            }
            catch (Exception ex)
            {
                Debug.Log("[D3SaveRobots] arm failed: " +
                    ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(689)]
    internal static class D3SaveRobots_StartLevel
    {
        private static void Postfix()
        {
            try { D3SaveRobotIdentity.Arm("StartLevel"); }
            catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "PlayerHasDied")]
    internal static class D3SaveRobots_PlayerHasDied
    {
        private static void Postfix()
        {
            D3SaveRobotIdentity.ClearPending("death");
        }
    }
}
