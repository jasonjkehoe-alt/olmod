using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace GameMod
{
    // D3SaveState.cs -- save-state v2 (Dec 22 2026 overnight,
    // Antigravity save-identity report verified on disk).
    //
    // root["D3State"] schema 2 rides beside the legacy
    // root["D3Identity"] schema 1 (kept readable/written for
    // older DLLs and slot 1/6/7/8 upgrade). D3State carries:
    //   compat      level/sp/source/scale/segment/manifest
    //               fingerprint of the bound sidecar
    //   robots[]    inst_id-keyed D3 identity (gname, custom
    //               name, prefab, hp, ghosted/cloaked) for
    //               active AND chunked-out robots
    //   items[]     inst_id-keyed item identity (role, D3
    //               name, ghosted) incl. displaced/dropped
    //   player      identity loadout (same surface as v1
    //               plus mission/buddy/converter/fullmap)
    //   goals       exact LevelGoals tracker state
    //   script_state exact Dallas store + fired roots +
    //               clipboard + dead robot roots + timers
    //   guidebot    phase/goal/pos snapshot (recorded; the
    //               router re-derives from restored goals)
    //   world       door_locked/object_states mirror
    //
    // Load gate (pre-scene, SaveLoad.LoadGame prefix): a D3
    // save whose structural manifest / source / scale no
    // longer matches the live sidecar is REFUSE_LOUD
    // (IncompatibleVersion + native modal naming the diff)
    // BEFORE CreateLoadGame -- never silent stock bots.
    // DLL-only swaps always LOAD_EXACT; lighting/material
    // reconverts LOAD_COMPATIBLE_EXACT_TOPO; segment-count
    // reconverts with identical structure LOAD_MIGRATED
    // (automap clamp, door Portal preserved, segment
    // indices re-derived). Legacy pre-v2 saves LOAD_LEGACY
    // with a loud log/HUD notice and upgrade on re-save.
    // Between-levels saves always load (player only).
    // Stock/MP/challenge paths pass through untouched.
    //
    // Identity backbone: stock DeserializeObjectsTransient
    // already built SaveLoad.ObjectMapping[savedInstId] ->
    // respawned GameObject for every Robot/Item. We attach
    // D3EntityTag through that map (zero distance guessing)
    // and D3SaveRobotIdentity prefers it over greedy match.

    public class D3EntityTag : MonoBehaviour
    {
        public int D3Handle = -1;
        public string CustomName;
        public string Gname;
        public string Role;
        public string PrefabName;
        public bool FromMatcen;
        public bool FromDrop;
        public bool Ghosted;
        public bool Cloaked;
        // Save-restore bookkeeping (not identity): saved HP
        // to re-assert after Robot.Start/Deserialize, once.
        public float SaveHp = -1f;
        public bool SaveApplied;
    }

    // Pure decisions (offline verifier harness driven).
    public static class D3SaveStateCore
    {
        public static string Sha256Hex(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(text ?? ""));
                var sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h)
                    sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        // Returns "VERDICT|reason". chunk -1 = unknown.
        public static string EvaluateCompatibility(
            string saveLevel, string saveSp, string saveSource,
            double saveScale, string saveManifest,
            int saveSeg, int saveChunk, int saveDoors,
            int saveGoals,
            string liveLevel, string liveSp, string liveSource,
            double liveScale, string liveManifest,
            int liveSeg, int liveChunk, int liveDoors,
            int liveGoals,
            bool hasD3State, bool betweenLevels,
            bool liveSidecarValid, string liveSidecarReason)
        {
            if (betweenLevels)
                return "LOAD_BETWEEN_LEVELS|between-levels " +
                    "save carries player loadout only";
            if (!liveSidecarValid)
                return "REFUSE_LOUD|D3 sidecar missing/" +
                    "mismatched for " + (liveLevel ?? "?") +
                    " (" + (liveSidecarReason ?? "unknown") +
                    ") -- refusing to load into stock " +
                    "Overload content";
            if (!hasD3State)
                return "LOAD_LEGACY|legacy pre-v2 save: D3 " +
                    "bots/loadout restored, script/goal " +
                    "state approximated -- re-save to upgrade";
            if (!string.Equals(saveLevel, liveLevel,
                    StringComparison.OrdinalIgnoreCase))
                return "REFUSE_LOUD|level_tag " +
                    (saveLevel ?? "?") + " -> " +
                    (liveLevel ?? "?");
            if (!string.IsNullOrEmpty(saveSp) &&
                string.Equals(saveSp, liveSp,
                    StringComparison.OrdinalIgnoreCase))
                return "LOAD_EXACT|sp_sha256 match " +
                    Short(saveSp);
            if (!string.Equals(saveSource ?? "",
                    liveSource ?? "",
                    StringComparison.OrdinalIgnoreCase))
                return "REFUSE_LOUD|source_d3l_sha256 " +
                    "changed " + Short(saveSource) + " -> " +
                    Short(liveSource) + " (different D3 " +
                    "level source; doors " + saveDoors +
                    "->" + liveDoors + ", goals " + saveGoals +
                    "->" + liveGoals + ")";
            if (Math.Abs(saveScale - liveScale) > 0.000001)
                return "REFUSE_LOUD|scale changed " +
                    saveScale + " -> " + liveScale;
            if (!string.Equals(saveManifest ?? "",
                    liveManifest ?? "",
                    StringComparison.OrdinalIgnoreCase))
                // Dec 25 2026 (Jason save/load priority):
                // reconverted .sp/sidecar must heal, not
                // refuse, existing mid-level saves (Slot 1
                // class) when level/source/scale match.
                // Per-entity degradation + migration shim
                // re-derive segments/portals; loud log.
                return "LOAD_MIGRATED_SOFT|compat_manifest " +
                    "changed (doors " + saveDoors + "->" +
                    liveDoors + ", goals " + saveGoals +
                    "->" + liveGoals + ") sp " +
                    Short(saveSp) + " -> " + Short(liveSp) +
                    "; soft migration, entities re-derived";
            bool topoSame = saveSeg == liveSeg &&
                (saveChunk < 0 || liveChunk < 0 ||
                 saveChunk == liveChunk);
            if (topoSame)
                return "LOAD_COMPATIBLE_EXACT_TOPO|" +
                    "compatible reconvert sp " +
                    Short(saveSp) + " -> " + Short(liveSp) +
                    ", segments " + liveSeg;
            return "LOAD_MIGRATED|geometry reconvert sp " +
                Short(saveSp) + " -> " + Short(liveSp) +
                ", segments " + saveSeg + "->" + liveSeg +
                ", chunks " + saveChunk + "->" + liveChunk +
                "; segment indices re-derived, automap " +
                "clamped, door portals preserved";
        }

        private static string Short(string hash)
        {
            if (string.IsNullOrEmpty(hash))
                return "<none>";
            return hash.Length <= 12
                ? hash : hash.Substring(0, 12);
        }

        // Goal proximity observation gate: a disabled or
        // completed goal never completes by proximity, and
        // a Dallas guard-flag event defers to ScriptState
        // until every guard flag is true. (Dec 22 L3: G8
        // completed disabled with flag9 false on 3.5 m
        // proximity to DataTransferSwitch.)
        public static bool GoalObserveAllowed(bool enabled,
            bool completed, int[] guardFlags,
            bool[] flagValues)
        {
            if (!enabled || completed)
                return false;
            if (guardFlags == null || guardFlags.Length == 0)
                return true;
            if (flagValues == null ||
                flagValues.Length < guardFlags.Length)
                return false;
            for (int i = 0; i < guardFlags.Length; i++)
                if (!flagValues[i])
                    return false;
            return true;
        }

        // Automap chunk array clamp decision: saved length
        // vs live RuntimeChunk length. Returns live length
        // to use (pad false / truncate), never throws.
        public static int AutomapClampLength(int savedLen,
            int liveLen)
        {
            if (liveLen < 0) return 0;
            return liveLen;
        }
    }

    internal static class D3SaveState
    {
        internal const string kTag = "[D3SaveCompat]";
        private const string kRootKey = "D3State";
        private const int kSchema = 2;

        private static JObject s_pending;
        private static string s_pendingLevel;
        private static string s_verdict;
        private static bool s_legacyNoticePending;
        internal static string RefusalMessage;
        // Migration shim state (LOAD_MIGRATED only).
        private static Dictionary<string, int> s_doorPortals;

        internal static bool HasPendingRestore(string levelTag)
        {
            return s_pending != null &&
                (string.IsNullOrEmpty(s_pendingLevel) ||
                 string.IsNullOrEmpty(levelTag) ||
                 string.Equals(s_pendingLevel, levelTag,
                     StringComparison.OrdinalIgnoreCase));
        }

        internal static string PendingVerdict
        {
            get { return s_verdict; }
        }

        internal static JObject PendingSection(string key)
        {
            return s_pending == null
                ? null : s_pending[key] as JObject;
        }

        internal static void ClearStalePending(
            string levelTag)
        {
            if (s_pending != null &&
                !string.Equals(s_pendingLevel, levelTag,
                    StringComparison.OrdinalIgnoreCase))
                ClearPending("stale-other-level");
        }

        internal static void ClearPending(string why)
        {
            if (s_pending != null)
                Debug.Log(kTag + " pending D3State cleared (" +
                    why + ") level=" + s_pendingLevel);
            s_pending = null;
            s_pendingLevel = null;
            s_verdict = null;
            s_doorPortals = null;
        }

        // ---- Compat fingerprint from sidecar Root ----

        // Structural canonical text: doors/props/scripts/
        // goals/handles identity, NOT lighting/materials/
        // sky/sounds. A lighting reconvert keeps the same
        // manifest; adding/removing/relocating a door,
        // switch, script root, goal or placed handle
        // changes it and refuses loudly.
        internal static string ManifestCanonical(JObject root)
        {
            var sb = new StringBuilder();
            AppendSection(sb, root, "doors",
                new[] { "role", "pos", "lock", "mine_index" });
            AppendSection(sb, root, "circular_doors",
                new[] { "pos", "name" });
            AppendSection(sb, root, "forcefields",
                new[] { "pos", "kind", "room", "portal" });
            AppendSection(sb, root, "switches",
                new[] { "pos", "name", "gname" });
            AppendSection(sb, root, "glass",
                new[] { "pos", "room", "portal" });
            AppendSection(sb, root, "matcens",
                new[] { "pos", "name", "prod1", "prod2" });
            AppendSection(sb, root, "goals",
                new[] { "index", "title" });
            AppendSection(sb, root, "pickups",
                new[] { "pos", "d3_name", "d3_handle",
                        "role" });
            AppendSection(sb, root, "objects",
                new[] { "handle", "name", "gname", "type" });
            JObject ss = root == null
                ? null : root["script_state"] as JObject;
            JArray acts = ss == null
                ? null : ss["actions"] as JArray;
            sb.Append("script_actions=");
            sb.Append(acts == null ? 0 : acts.Count);
            sb.Append('\n');
            if (acts != null)
                foreach (JToken t in acts)
                {
                    JObject a = t as JObject;
                    if (a == null) continue;
                    JObject tgt = a["target"] as JObject;
                    sb.Append(Str(a["root_script"]));
                    sb.Append('|');
                    sb.Append(Str(a["op"]));
                    sb.Append('|');
                    sb.Append(tgt == null
                        ? "" : Str(tgt["name"]));
                    sb.Append('|');
                    sb.Append(tgt == null
                        ? "" : Str(tgt["gname"]));
                    sb.Append('|');
                    sb.Append(tgt == null
                        ? "" : Str(tgt["type"]));
                    sb.Append('\n');
                }
            return sb.ToString();
        }

        private static void AppendSection(StringBuilder sb,
            JObject root, string section, string[] fields)
        {
            JArray arr = root == null
                ? null : root[section] as JArray;
            sb.Append(section);
            sb.Append('=');
            sb.Append(arr == null ? 0 : arr.Count);
            sb.Append('\n');
            if (arr == null) return;
            foreach (JToken t in arr)
            {
                JObject o = t as JObject;
                if (o == null) continue;
                foreach (string f in fields)
                {
                    sb.Append(Str(o[f]));
                    sb.Append('|');
                }
                sb.Append('\n');
            }
        }

        private static string Str(JToken t)
        {
            if (t == null) return "";
            JArray a = t as JArray;
            if (a != null)
            {
                var parts = new List<string>();
                foreach (JToken e in a)
                {
                    double d;
                    if (double.TryParse(e.ToString(),
                            System.Globalization.NumberStyles
                                .Float,
                            System.Globalization.CultureInfo
                                .InvariantCulture, out d))
                        parts.Add(d.ToString("0.00",
                            System.Globalization.CultureInfo
                                .InvariantCulture));
                    else
                        parts.Add(e.ToString());
                }
                return string.Join(",", parts.ToArray());
            }
            return t.ToString();
        }

        internal static JObject CompatFromRoot(JObject root,
            int chunkCount)
        {
            var c = new JObject();
            if (root == null) return c;
            c["level_tag"] = Str(root["level_tag"]);
            c["sp_sha256"] = Str(root["sp_sha256"]);
            c["source_d3l_sha256"] =
                Str(root["source_d3l_sha256"]);
            double scale = 0;
            try { scale = root["scale"].Value<double>(); }
            catch (Exception) { }
            c["scale"] = scale;
            int seg = -1;
            try { seg = root["sp_segment_count"].Value<int>(); }
            catch (Exception) { }
            c["sp_segment_count"] = seg;
            c["sp_chunk_count"] = chunkCount;
            c["compat_manifest_sha256"] =
                D3SaveStateCore.Sha256Hex(
                    ManifestCanonical(root));
            c["doors"] = CountOf(root, "doors");
            c["goals"] = CountOf(root, "goals");
            c["scripts"] = ScriptCount(root);
            return c;
        }

        private static int CountOf(JObject root, string key)
        {
            JArray a = root == null
                ? null : root[key] as JArray;
            return a == null ? 0 : a.Count;
        }

        private static int ScriptCount(JObject root)
        {
            JObject ss = root == null
                ? null : root["script_state"] as JObject;
            JArray a = ss == null
                ? null : ss["actions"] as JArray;
            return a == null ? 0 : a.Count;
        }

        // ---- Save: embed D3State v2 ----

        internal static string EmbedState(string jsonText)
        {
            try
            {
                if (GameplayManager.IsMultiplayer)
                    return jsonText;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.Root == null)
                    return jsonText;
                JObject root = JObject.Parse(jsonText);
                int chunks = -1;
                try
                {
                    if (GameplayManager.m_automap != null &&
                        GameplayManager.m_automap
                            .RuntimeChunk != null)
                        chunks = GameplayManager.m_automap
                            .RuntimeChunk.Length;
                }
                catch (Exception) { }
                var state = new JObject();
                state["schema"] = kSchema;
                state["compat"] =
                    CompatFromRoot(data.Root, chunks);
                state["robots"] = SnapshotRobots();
                state["items"] = SnapshotItems();
                state["player"] = SnapshotPlayer();
                state["goals"] = LevelGoals.SnapshotJson();
                state["script_state"] =
                    ScriptState.SnapshotStateJson();
                state["guidebot"] = SnapshotGuidebot();
                // Dec 26 S2 additive section (schema
                // stays 2; old DLL ignores unknown key).
                JObject vehicles = D3Vehicles.SnapshotJson();
                if (vehicles != null)
                    state["vehicles"] = vehicles;
                JObject ss = state["script_state"] as JObject;
                var world = new JObject();
                if (ss != null)
                {
                    world["door_locked"] = ss["door_locked"];
                    world["obj_states"] = ss["obj_states"];
                }
                state["world"] = world;
                root[kRootKey] = state;
                Debug.Log(kTag + " embedded D3State v2 level=" +
                    data.LevelTag + " robots=" +
                    ((JArray)state["robots"]).Count +
                    " items=" +
                    ((JArray)state["items"]).Count +
                    " manifest=" +
                    ((string)state["compat"]
                        ["compat_manifest_sha256"])
                        .Substring(0, 12));
                return root.ToString(
                    Newtonsoft.Json.Formatting.None);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " embed failed (save " +
                    "unchanged): " + ex.Message);
                return jsonText;
            }
        }

        private static JArray SnapshotRobots()
        {
            var arr = new JArray();
            Robot[] robots =
                Resources.FindObjectsOfTypeAll<Robot>();
            if (robots == null) return arr;
            foreach (Robot robot in robots)
            {
                try
                {
                    if (robot == null ||
                        robot.gameObject == null ||
                        robot.gameObject.scene.name == null ||
                        robot.m_is_guide_bot ||
                        robot.transform == null)
                        continue;
                    D3EntityTag tag =
                        robot.gameObject
                            .GetComponent<D3EntityTag>();
                    string prefab = D3SaveRobotIdentity
                        .PrefabNameFromSavedName(
                            robot.gameObject.name);
                    if (prefab == null && tag != null)
                        prefab = tag.PrefabName;
                    if (prefab == null) continue;
                    string gname = tag != null &&
                        !string.IsNullOrEmpty(tag.Gname)
                        ? tag.Gname
                        : BotWeapons.D3NameFor(robot);
                    Vector3 p = robot.transform.position;
                    var e = new JObject();
                    e["inst_id"] = robot.gameObject
                        .GetInstanceID();
                    e["name"] = prefab;
                    e["prefab"] = prefab;
                    if (!string.IsNullOrEmpty(gname))
                        e["gname"] = gname;
                    if (tag != null &&
                        !string.IsNullOrEmpty(tag.CustomName))
                        e["custom_name"] = tag.CustomName;
                    if (tag != null && tag.D3Handle >= 0)
                        e["d3_handle"] = tag.D3Handle;
                    e["type"] = (int)robot.robot_type;
                    e["hp"] = robot.m_hp;
                    e["max_hp"] = robot.m_hp_starting;
                    e["pos"] = new JArray(p.x, p.y, p.z);
                    e["ghosted"] = tag != null && tag.Ghosted;
                    e["cloaked"] = tag != null && tag.Cloaked;
                    e["from_matcen"] =
                        tag != null && tag.FromMatcen;
                    arr.Add(e);
                }
                catch (Exception) { }
            }
            return arr;
        }

        private static JArray SnapshotItems()
        {
            var arr = new JArray();
            Item[] items =
                Resources.FindObjectsOfTypeAll<Item>();
            if (items == null) return arr;
            foreach (Item item in items)
            {
                try
                {
                    if (item == null ||
                        item.gameObject == null ||
                        item.gameObject.scene.name == null ||
                        item.transform == null)
                        continue;
                    D3EntityTag tag =
                        item.gameObject
                            .GetComponent<D3EntityTag>();
                    PickupIdentity.Bound bound =
                        PickupIdentity.ForItem(item);
                    Vector3 p = item.transform.position;
                    if (float.IsNaN(p.x) || float.IsNaN(p.y) ||
                        float.IsNaN(p.z))
                        continue;
                    var e = new JObject();
                    e["inst_id"] = item.gameObject
                        .GetInstanceID();
                    e["name"] = item.gameObject.name;
                    e["type"] = (int)item.m_type;
                    e["pos"] = new JArray(p.x, p.y, p.z);
                    string role = tag != null &&
                        !string.IsNullOrEmpty(tag.Role)
                        ? tag.Role
                        : bound != null ? bound.Role : null;
                    if (!string.IsNullOrEmpty(role))
                        e["role"] = role;
                    string gname = tag != null &&
                        !string.IsNullOrEmpty(tag.Gname)
                        ? tag.Gname
                        : bound != null && bound.Record != null
                            ? bound.Record.D3Name : null;
                    if (!string.IsNullOrEmpty(gname))
                        e["gname"] = gname;
                    if (tag != null &&
                        !string.IsNullOrEmpty(tag.CustomName))
                        e["custom_name"] = tag.CustomName;
                    if (tag != null && tag.D3Handle >= 0)
                        e["d3_handle"] = tag.D3Handle;
                    e["ghosted"] =
                        (tag != null && tag.Ghosted) ||
                        ScriptState.IsGhostedItem(item);
                    e["from_drop"] =
                        tag != null && tag.FromDrop;
                    arr.Add(e);
                }
                catch (Exception) { }
            }
            return arr;
        }

        private static JObject SnapshotPlayer()
        {
            var p = new JObject();
            bool[] po; int[] pa; int psel; bool quad;
            int gunboy;
            PlayerWeapons.CampaignSnapshot(out po, out pa,
                out psel, out quad, out gunboy);
            bool[] so; int[] sa; int ssel;
            PlayerSecondaries.CampaignSnapshot(out so,
                out sa, out ssel);
            p["prim_owned"] = new JArray(po);
            p["prim_ammo"] = new JArray(pa);
            p["prim_selected"] = psel;
            p["quad"] = quad;
            p["gunboy"] = gunboy;
            p["sec_owned"] = new JArray(so);
            p["sec_ammo"] = new JArray(sa);
            p["sec_selected"] = ssel;
            p["afterburner"] =
                AfterburnerPickup.CampaignCollected;
            p["counters"] = new JArray(
                D3PickupCoverage.CampaignSnapshotCounters());
            p["mission"] = new JArray(
                D3PickupCoverage.MissionSnapshot());
            string[] inv; int[] flags; int[] roots;
            ScriptState.PersistSnapshot(out inv, out flags,
                out roots);
            p["dallas_inventory"] = new JArray(inv);
            return p;
        }

        private static JObject SnapshotGuidebot()
        {
            var g = new JObject();
            try
            {
                g["phase"] =
                    GuidebotGoalRouter.Phase.ToString();
                g["goal_index"] =
                    GuidebotGoalRouter.ActiveGoalIndex;
                g["router_active"] =
                    GuidebotGoalRouter.IsActive;
                Robot[] robots =
                    Resources.FindObjectsOfTypeAll<Robot>();
                foreach (Robot r in robots)
                    if (r != null && r.m_is_guide_bot &&
                        r.gameObject != null &&
                        r.gameObject.scene.name != null)
                    {
                        Vector3 p = r.transform.position;
                        g["pos"] = new JArray(p.x, p.y, p.z);
                        g["active"] =
                            r.gameObject.activeInHierarchy;
                        break;
                    }
            }
            catch (Exception) { }
            return g;
        }

        // Tag scene robots/items at level start so identity
        // travels with the instance (matcen/drop spawns get
        // tagged by their consumers / at snapshot).
        internal static void TagSceneEntities()
        {
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null) return;
                Robot[] robots =
                    Resources.FindObjectsOfTypeAll<Robot>();
                if (robots != null)
                    foreach (Robot robot in robots)
                    {
                        if (robot == null ||
                            robot.gameObject == null ||
                            robot.gameObject.scene.name ==
                                null || robot.m_is_guide_bot)
                            continue;
                        D3EntityTag tag = robot.gameObject
                            .GetComponent<D3EntityTag>();
                        if (tag == null)
                            tag = robot.gameObject
                                .AddComponent<D3EntityTag>();
                        if (string.IsNullOrEmpty(tag.PrefabName))
                            tag.PrefabName =
                                D3SaveRobotIdentity
                                .PrefabNameFromSavedName(
                                    robot.gameObject.name);
                        if (string.IsNullOrEmpty(tag.Gname))
                            tag.Gname =
                                BotWeapons.D3NameFor(robot);
                        // Custom name by Dallas target at
                        // placed pos (exact placed match).
                        if (string.IsNullOrEmpty(
                                tag.CustomName) &&
                            robot.transform != null)
                            tag.CustomName =
                                ScriptState.CustomNameAt(
                                    robot.transform.position,
                                    "ENEMY");
                        // Ghost op may have run before
                        // this tag existed (fresh start);
                        // recorded Dallas state wins
                        // (Dec 23 2026 re-diagnosis).
                        if (ScriptState.IsGhostedRobot(robot))
                            tag.Ghosted = true;
                    }
                Item[] items =
                    Resources.FindObjectsOfTypeAll<Item>();
                if (items != null)
                    foreach (Item item in items)
                    {
                        if (item == null ||
                            item.gameObject == null ||
                            item.gameObject.scene.name ==
                                null)
                            continue;
                        D3EntityTag tag = item.gameObject
                            .GetComponent<D3EntityTag>();
                        if (tag == null)
                            tag = item.gameObject
                                .AddComponent<D3EntityTag>();
                        PickupIdentity.Bound bound =
                            PickupIdentity.ForItem(item);
                        if (bound != null)
                        {
                            if (string.IsNullOrEmpty(tag.Role))
                                tag.Role = bound.Role;
                            if (string.IsNullOrEmpty(
                                    tag.Gname) &&
                                bound.Record != null)
                                tag.Gname =
                                    bound.Record.D3Name;
                        }
                        if (string.IsNullOrEmpty(
                                tag.CustomName) &&
                            item.transform != null)
                            tag.CustomName =
                                ScriptState.CustomNameAt(
                                    item.transform.position,
                                    "ITEM");
                        if (ScriptState.IsGhostedItem(item))
                            tag.Ghosted = true;
                    }
                ScriptState.HealGhostedRobots("tag-scene");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " tag scene failed (fail " +
                    "open): " + ex.Message);
            }
        }

        // ---- Load gate (pre-scene) ----

        private static string ReadSaveText(string filename)
        {
            try
            {
                MethodInfo m = typeof(SaveLoad).GetMethod(
                    "LoadSaveData",
                    BindingFlags.NonPublic |
                    BindingFlags.Static);
                if (m == null) return null;
                return m.Invoke(null,
                    new object[] { filename }) as string;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " gate read failed: " +
                    ex.Message);
                return null;
            }
        }

        private static bool FindLiveSidecar(string levelTag,
            out JObject root, out string reason)
        {
            root = null;
            reason = null;
            var dirs = new List<string>();
            try
            {
                string common = Environment.GetFolderPath(
                    Environment.SpecialFolder
                        .CommonApplicationData);
                if (!string.IsNullOrEmpty(common))
                {
                    dirs.Add(Path.Combine(common,
                        "Revival\\Overload"));
                    dirs.Add(Path.Combine(common,
                        "Revival\\Overload\\DLC"));
                }
            }
            catch (Exception) { }
            dirs.Add(
                "C:\\ProgramData\\Revival\\Overload");
            dirs.Add(
                "C:\\ProgramData\\Revival\\Overload\\DLC");
            foreach (string dir in dirs)
            {
                string path = Path.Combine(dir,
                    levelTag + "-sidecar.json");
                if (!File.Exists(path)) continue;
                try
                {
                    root = JObject.Parse(
                        File.ReadAllText(path));
                }
                catch (Exception ex)
                {
                    reason = "sidecar unreadable " + path +
                        ": " + ex.Message;
                    return false;
                }
                // Live .sp <-> sidecar binding.
                string spPath = Path.Combine(dir,
                    levelTag + ".sp");
                if (File.Exists(spPath))
                {
                    string sidecarSp =
                        Str(root["sp_sha256"]);
                    string actual = Sha256HexOfFile(spPath);
                    if (!string.Equals(sidecarSp, actual,
                            StringComparison
                                .OrdinalIgnoreCase))
                    {
                        reason = "sidecar sp_sha256 " +
                            sidecarSp.Substring(0,
                                Math.Min(12,
                                    sidecarSp.Length)) +
                            " != .sp on disk " +
                            actual.Substring(0, 12) +
                            " (" + spPath + ")";
                        root = null;
                        return false;
                    }
                }
                return true;
            }
            reason = "no " + levelTag +
                "-sidecar.json beside the .sp";
            return false;
        }

        private static string Sha256HexOfFile(string path)
        {
            using (FileStream fs = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(fs);
                var sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h)
                    sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        // True = let stock LoadGame proceed.
        internal static bool GateLoad(string filename,
            out SaveLoad.SaveLoadResult refuseResult)
        {
            refuseResult =
                SaveLoad.SaveLoadResult.IncompatibleVersion;
            try
            {
                RefusalMessage = null;
                string text = ReadSaveText(filename);
                if (string.IsNullOrEmpty(text))
                    return true; // stock decides
                JObject root = JObject.Parse(text);
                JObject game = root["Game"] as JObject;
                if (game == null) return true;
                int type = 0;
                try { type = game["type"].Value<int>(); }
                catch (Exception) { }
                JObject levelInfo =
                    game["LevelInfo"] as JObject;
                string levelTag = levelInfo == null
                    ? null
                    : Str(levelInfo["LevelFileName"]);
                JObject state = root[kRootKey] as JObject;
                JObject identity =
                    root["D3Identity"] as JObject;
                bool isD3 = state != null ||
                    identity != null ||
                    (levelTag != null &&
                     levelTag.StartsWith("d3_sp_level",
                         StringComparison.OrdinalIgnoreCase));
                if (!isD3 || string.IsNullOrEmpty(levelTag))
                {
                    ClearPending("non-D3 save");
                    return true;
                }
                JObject liveRoot;
                string liveReason;
                bool liveValid = FindLiveSidecar(levelTag,
                    out liveRoot, out liveReason);
                JObject liveCompat = liveValid
                    ? CompatFromRoot(liveRoot, -1)
                    : new JObject();
                JObject saveCompat = state == null
                    ? new JObject()
                    : state["compat"] as JObject ??
                      new JObject();
                string verdict = D3SaveStateCore
                    .EvaluateCompatibility(
                        Str(saveCompat["level_tag"]),
                        Str(saveCompat["sp_sha256"]),
                        Str(saveCompat["source_d3l_sha256"]),
                        Dbl(saveCompat["scale"]),
                        Str(saveCompat[
                            "compat_manifest_sha256"]),
                        Int(saveCompat["sp_segment_count"]),
                        Int(saveCompat["sp_chunk_count"]),
                        Int(saveCompat["doors"]),
                        Int(saveCompat["goals"]),
                        levelTag,
                        Str(liveCompat["sp_sha256"]),
                        Str(liveCompat["source_d3l_sha256"]),
                        Dbl(liveCompat["scale"]),
                        Str(liveCompat[
                            "compat_manifest_sha256"]),
                        Int(liveCompat["sp_segment_count"]),
                        Int(liveCompat["sp_chunk_count"]),
                        Int(liveCompat["doors"]),
                        Int(liveCompat["goals"]),
                        state != null, type == 1,
                        liveValid, liveReason);
                int bar = verdict.IndexOf('|');
                string code = bar >= 0
                    ? verdict.Substring(0, bar) : verdict;
                string reason = bar >= 0
                    ? verdict.Substring(bar + 1) : "";
                Debug.Log(kTag + " " + code + " level=" +
                    levelTag + " " + reason);
                if (code == "REFUSE_LOUD")
                {
                    RefusalMessage =
                        "D3 SAVE INCOMPATIBLE\n" + levelTag +
                        "\n" + reason +
                        "\nThe level changed structurally " +
                        "since this save. Start the level " +
                        "fresh or restore the matching " +
                        "level files.";
                    ClearPending("refused");
                    try
                    {
                        D3SaveIdentity.ClearPending(
                            "refused");
                        D3SaveRobotIdentity.ClearPending(
                            "refused");
                    }
                    catch (Exception) { }
                    return false;
                }
                s_verdict = code;
                s_legacyNoticePending =
                    code == "LOAD_LEGACY";
                if (state != null && type != 1)
                {
                    s_pending = state;
                    s_pendingLevel = levelTag;
                }
                else
                {
                    s_pending = null;
                    s_pendingLevel = levelTag;
                    // Between-levels: player section rides
                    // D3Identity v1 merge as before.
                    if (state != null && type == 1)
                        Debug.Log(kTag + " between-levels " +
                            "D3State player carry noted; " +
                            "v1 identity merge applies.");
                }
                return true;
            }
            catch (Exception ex)
            {
                // Gate failure must never brick a load that
                // stock would accept -- except it logs loud.
                Debug.Log(kTag + " gate failed (fail open, " +
                    "stock load proceeds): " + ex);
                return true;
            }
        }

        private static double Dbl(JToken t)
        {
            try { return t == null ? 0 : t.Value<double>(); }
            catch (Exception) { return 0; }
        }

        private static int Int(JToken t)
        {
            try { return t == null ? -1 : t.Value<int>(); }
            catch (Exception) { return -1; }
        }

        // ---- Restore after CompleteGameLoad ----

        internal static void OnCompleteGameLoad()
        {
            try
            {
                if (s_legacyNoticePending)
                {
                    s_legacyNoticePending = false;
                    Debug.Log(kTag + " LEGACY PRE-V2 SAVE: " +
                        "D3 BOTS RESTORED; SCRIPT/GOAL " +
                        "STATE APPROXIMATED -- RE-SAVE TO " +
                        "UPGRADE.");
                    try
                    {
                        GameplayManager.AddHUDMessage(
                            "LEGACY SAVE: RE-SAVE TO " +
                            "UPGRADE SAVE STATE", -1, true);
                    }
                    catch (Exception) { }
                }
                if (s_pending == null) return;
                ApplyObjectMappingTags();
                if (s_verdict == "LOAD_MIGRATED" ||
                    s_verdict == "LOAD_MIGRATED_SOFT")
                    ApplyMigrationShim();
                // Script/goal exact restore already ran in
                // their StartLevel postfixes (pending gate);
                // if ordering differed, run it now too --
                // both restores are idempotent.
                ScriptState.RestoreStateJson(
                    s_pending["script_state"] as JObject);
                ScriptState.HealGhostedRobots(
                    "complete-load");
                LevelGoals.RestoreJson(
                    s_pending["goals"] as JObject);
                // Dec 26 S1: GuideBot phase snapshot was
                // write-only; consume it (goal match
                // enforced at activation).
                JObject gb = s_pending["guidebot"]
                    as JObject;
                if (gb != null)
                    GuidebotGoalRouter.RestorePhaseSnapshot(
                        gb["phase"] == null ? null
                            : gb["phase"].ToString(),
                        gb["goal_index"] == null ? -1
                            : gb["goal_index"].Value<int>());
                Debug.Log(kTag + " D3State v2 restored " +
                    "verdict=" + s_verdict + " level=" +
                    s_pendingLevel);
                // Dec 25: never leak a restored pending
                // state into a later new game / level.
                ClearPending("restore-complete");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " restore failed (fail " +
                    "open): " + ex);
            }
        }

        private static void ApplyObjectMappingTags()
        {
            if (SaveLoad.ObjectMapping == null) return;
            int robots = 0, items = 0, missed = 0;
            JArray rarr = s_pending["robots"] as JArray;
            if (rarr != null)
                foreach (JToken t in rarr)
                {
                    JObject e = t as JObject;
                    if (e == null) continue;
                    GameObject go;
                    if (!SaveLoad.ObjectMapping.TryGetValue(
                            Int(e["inst_id"]), out go) ||
                        go == null)
                    {
                        missed++;
                        continue;
                    }
                    D3EntityTag tag = go
                        .GetComponent<D3EntityTag>();
                    if (tag == null)
                        tag = go.AddComponent<D3EntityTag>();
                    tag.Gname = Str(e["gname"]);
                    tag.CustomName = Str(e["custom_name"]);
                    tag.PrefabName = Str(e["prefab"]);
                    tag.D3Handle = Int(e["d3_handle"]);
                    tag.Ghosted = Bool(e["ghosted"]);
                    tag.Cloaked = Bool(e["cloaked"]);
                    tag.FromMatcen = Bool(e["from_matcen"]);
                    tag.SaveHp = (float)Dbl(e["hp"]);
                    tag.SaveApplied = false;
                    if (!string.IsNullOrEmpty(tag.PrefabName))
                        go.name = tag.PrefabName;
                    robots++;
                }
            JArray iarr = s_pending["items"] as JArray;
            if (iarr != null)
                foreach (JToken t in iarr)
                {
                    JObject e = t as JObject;
                    if (e == null) continue;
                    GameObject go;
                    if (!SaveLoad.ObjectMapping.TryGetValue(
                            Int(e["inst_id"]), out go) ||
                        go == null)
                    {
                        missed++;
                        continue;
                    }
                    D3EntityTag tag = go
                        .GetComponent<D3EntityTag>();
                    if (tag == null)
                        tag = go.AddComponent<D3EntityTag>();
                    tag.Gname = Str(e["gname"]);
                    tag.CustomName = Str(e["custom_name"]);
                    tag.Role = Str(e["role"]);
                    tag.D3Handle = Int(e["d3_handle"]);
                    tag.Ghosted = Bool(e["ghosted"]);
                    tag.FromDrop = Bool(e["from_drop"]);
                    if (!string.IsNullOrEmpty(Str(e["name"])))
                        go.name = Str(e["name"]);
                    // Re-bind pickup identity by exact
                    // instance: displaced/dropped items keep
                    // D3 identity across save/load.
                    Item item = go.GetComponent<Item>();
                    if (item != null)
                    {
                        D3Sidecar.SidecarData data =
                            D3Sidecar.Get();
                        if (data != null &&
                            !string.IsNullOrEmpty(tag.Gname))
                            foreach (D3Sidecar.PickupRecord
                                     rec in data.Pickups)
                                if (string.Equals(rec.D3Name,
                                        tag.Gname,
                                        StringComparison
                                            .OrdinalIgnoreCase) &&
                                    (string.IsNullOrEmpty(
                                         tag.Role) ||
                                     rec.Role == tag.Role))
                                {
                                    // Nearest record of this
                                    // identity to saved pos.
                                    PickupIdentity.Bind(item,
                                        rec);
                                    break;
                                }
                        if (tag.Ghosted)
                            ScriptState.MarkGhostedItem(
                                item);
                    }
                    items++;
                }
            Debug.Log(kTag + " ObjectMapping identity: " +
                "robots=" + robots + " items=" + items +
                " missed=" + missed);
        }

        private static bool Bool(JToken t)
        {
            try { return t != null && t.Value<bool>(); }
            catch (Exception) { return false; }
        }

        // LOAD_MIGRATED: fresh .sp topology wins. Door
        // Portal indices were overwritten by stock
        // DoorBase.Deserialize from the stale save; the
        // pre-load snapshot (CompleteGameLoad prefix)
        // restores them. Segment indices re-derive from
        // world position. Automap clamp is its own patch.
        internal static void SnapshotDoorPortals()
        {
            if (s_verdict != "LOAD_MIGRATED" &&
                s_verdict != "LOAD_MIGRATED_SOFT") return;
            s_doorPortals = new Dictionary<string, int>();
            DoorBase[] doors =
                Resources.FindObjectsOfTypeAll<DoorBase>();
            if (doors == null) return;
            foreach (DoorBase d in doors)
            {
                if (d == null || d.gameObject == null ||
                    d.gameObject.scene.name == null ||
                    d.transform == null)
                    continue;
                Vector3 p = d.transform.position;
                string key = d.gameObject.name + "@" +
                    p.x.ToString("0.0") + "," +
                    p.y.ToString("0.0") + "," +
                    p.z.ToString("0.0");
                s_doorPortals[key] = d.Portal;
            }
            Debug.Log(kTag + " migration: snapshotted " +
                s_doorPortals.Count + " door portal(s)");
        }

        private static void ApplyMigrationShim()
        {
            int portals = 0, segs = 0;
            if (s_doorPortals != null)
            {
                DoorBase[] doors =
                    Resources.FindObjectsOfTypeAll<DoorBase>();
                if (doors != null)
                    foreach (DoorBase d in doors)
                    {
                        if (d == null ||
                            d.gameObject == null ||
                            d.gameObject.scene.name ==
                                null || d.transform == null)
                            continue;
                        Vector3 p = d.transform.position;
                        string key = d.gameObject.name +
                            "@" + p.x.ToString("0.0") +
                            "," + p.y.ToString("0.0") +
                            "," + p.z.ToString("0.0");
                        int portal;
                        if (s_doorPortals.TryGetValue(key,
                                out portal) &&
                            d.Portal != portal)
                        {
                            d.Portal = portal;
                            portals++;
                        }
                    }
            }
            try
            {
                if (GameManager.m_level_data != null)
                {
                    Robot[] robots = Resources
                        .FindObjectsOfTypeAll<Robot>();
                    if (robots != null)
                        foreach (Robot r in robots)
                        {
                            if (r == null ||
                                r.gameObject == null ||
                                r.gameObject.scene.name ==
                                    null)
                                continue;
                            int seg = GameManager
                                .m_level_data
                                .FindSegmentContainingWorldPosition(
                                    r.transform.position);
                            if (seg >= 0)
                            {
                                // Dec 25: was computed
                                // and discarded; write it.
                                r.m_current_segment = seg;
                                segs++;
                            }
                        }
                    if (GameManager.m_player_ship != null)
                    {
                        int seg = GameManager.m_level_data
                            .FindSegmentContainingWorldPosition(
                                GameManager.m_player_ship
                                    .transform.position);
                        if (seg >= 0)
                            GameManager.m_player_ship
                                .SegmentIndex = seg;
                        Debug.Log(kTag + " migration: " +
                            "player segment re-derived=" +
                            seg + " robot segments ok=" +
                            segs + " portals restored=" +
                            portals);
                        if (seg < 0)
                            Debug.Log(kTag + " migration " +
                                "WARNING player position " +
                                "outside segments");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " migration shim failed " +
                    "(fail open): " + ex.Message);
            }
        }

        // Robot.Start re-assert: stock Deserialize runs in
        // Start AFTER CompleteGameLoad restore and would
        // overwrite hp/AI. Re-latch from the tag once.
        internal static void OnRobotStart(Robot robot)
        {
            try
            {
                if (robot == null || robot.m_is_guide_bot ||
                    robot.gameObject == null)
                    return;
                D3EntityTag tag = robot.gameObject
                    .GetComponent<D3EntityTag>();
                // Heal even when the save re-assert
                // below early-returns: an awakened
                // ghosted bot must re-inert at Start.
                ScriptState.HealGhostedRobot(robot,
                    "robot-start");
                if (tag == null || tag.SaveApplied ||
                    string.IsNullOrEmpty(tag.Gname))
                    return;
                tag.SaveApplied = true;
                // Dec 28: Robot.Start is the last dressing
                // chance for a respawn the saved-set matcher
                // missed. Dress by body inspection first
                // (poc carrier graft if undressed); the
                // force-latches below then ride the same
                // gname. Idempotent: dressed bots skip.
                if (!D3LoadReconciler.BodyDressed(robot))
                {
                    bool bw, ba, bh, bs;
                    string body = D3LoadReconciler
                        .ReconcileRobot(robot, tag.PrefabName,
                            tag.Gname,
                            tag.SaveHp > 0 ? tag.SaveHp
                                : robot.m_hp,
                            out bw, out ba, out bh, out bs);
                    Debug.Log(kTag + " robot Start dress " +
                        tag.Gname + " body=" + body);
                }
                bool weapons = false, ai = false,
                     hp = false, sounds = false;
                try
                {
                    weapons = BotWeapons
                        .ForceLatchSaveLoad(robot, tag.Gname);
                }
                catch (Exception) { }
                try
                {
                    ai = RobotAi.ForceApplySaveLoad(robot,
                        tag.Gname);
                }
                catch (Exception) { }
                try
                {
                    hp = RobotHp.ForceRestoreSaveLoad(robot,
                        tag.Gname,
                        tag.SaveHp > 0 ? tag.SaveHp
                            : robot.m_hp);
                }
                catch (Exception) { }
                try
                {
                    sounds = DoorBotSounds
                        .ForceLatchSaveLoad(robot, tag.Gname);
                }
                catch (Exception) { }
                if (tag.Ghosted || tag.Cloaked)
                    ScriptState.SetVisibleExternal(
                        robot.gameObject, false,
                        tag.Cloaked && !tag.Ghosted);
                Debug.Log(kTag + " robot Start re-assert " +
                    tag.Gname + " weapons=" + weapons +
                    " ai=" + ai + " hp=" + hp +
                    " sounds=" + sounds + " hpNow=" +
                    robot.m_hp + "/" +
                    robot.m_hp_starting);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " robot Start re-assert " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(SaveLoad), "WriteSaveData")]
    internal static class D3SaveState_WriteSaveData
    {
        private static void Prefix(string filename,
            ref string json_text)
        {
            json_text = D3SaveState.EmbedState(json_text);
        }
    }

    [HarmonyPatch(typeof(SaveLoad), "LoadGame",
        new Type[] { typeof(string) })]
    internal static class D3SaveState_LoadGame
    {
        private static bool Prefix(string filename,
            ref SaveLoad.SaveLoadResult __result)
        {
            SaveLoad.SaveLoadResult refuse;
            if (D3SaveState.GateLoad(filename, out refuse))
                return true;
            __result = refuse;
            return false;
        }
    }

    [HarmonyPatch(typeof(SaveLoad), "CompleteGameLoad")]
    internal static class D3SaveState_CompleteGameLoad
    {
        private static void Prefix()
        {
            try { D3SaveState.SnapshotDoorPortals(); }
            catch (Exception) { }
        }

        private static void Postfix()
        {
            try { D3SaveState.OnCompleteGameLoad(); }
            catch (Exception ex)
            {
                Debug.Log("[D3SaveCompat] complete failed: " +
                    ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(688)]
    internal static class D3SaveState_StartLevel
    {
        private static void Postfix()
        {
            try { D3SaveState.TagSceneEntities(); }
            catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Robot), "Start")]
    internal static class D3SaveState_RobotStart
    {
        private static void Postfix(Robot __instance)
        {
            D3SaveState.OnRobotStart(__instance);
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "PlayerHasDied")]
    internal static class D3SaveState_PlayerHasDied
    {
        private static void Postfix()
        {
            D3SaveState.ClearPending("death");
        }
    }

    // Automap chunk-count crash guard: stock Deserialize
    // indexes saved RuntimeChunk[i] up to live length.
    // Clamp the saved array to live length (pad hidden).
    [HarmonyPatch(typeof(Automap), "Deserialize")]
    internal static class D3SaveState_AutomapDeserialize
    {
        private static void Prefix(Automap __instance,
            ref JToken root)
        {
            try
            {
                if (__instance == null ||
                    __instance.RuntimeChunk == null ||
                    root == null)
                    return;
                JObject o = root as JObject;
                if (o == null) return;
                JArray saved = o["RuntimeChunk"] as JArray;
                if (saved == null) return;
                int live = D3SaveStateCore
                    .AutomapClampLength(saved.Count,
                        __instance.RuntimeChunk.Length);
                if (saved.Count == live) return;
                var clamped = new JArray();
                for (int i = 0; i < live; i++)
                    clamped.Add(i < saved.Count
                        ? saved[i] : new JValue(false));
                o = (JObject)o.DeepClone();
                o["RuntimeChunk"] = clamped;
                root = o;
                Debug.Log("[D3SaveCompat] automap chunk " +
                    "clamp saved=" + saved.Count +
                    " live=" + live);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3SaveCompat] automap clamp " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    // Native modal with the exact mismatch on REFUSE_LOUD.
    [HarmonyPatch(typeof(UIElement), "DrawSaveLoadError")]
    internal static class D3SaveState_DrawSaveLoadError
    {
        private static bool Prefix(UIElement __instance, bool save)
        {
            try
            {
                if (save ||
                    string.IsNullOrEmpty(
                        D3SaveState.RefusalMessage))
                    return true;
                MethodInfo m = typeof(UIElement).GetMethod(
                    "DrawMessage",
                    BindingFlags.NonPublic |
                    BindingFlags.Static |
                    BindingFlags.Instance);
                if (m == null) return true;
                ParameterInfo[] ps = m.GetParameters();
                object[] args = new object[ps.Length];
                args[0] = "ERROR LOADING GAME";
                if (ps.Length > 1)
                    args[1] = D3SaveState.RefusalMessage;
                for (int i = 2; i < ps.Length; i++)
                    args[i] = ps[i].DefaultValue;
                m.Invoke(__instance, args);
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }
}
