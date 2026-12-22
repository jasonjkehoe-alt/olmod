using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace GameMod
{
    // GuideBot terrain scaffolding (Dec 5): B-node graph loader.
    //
    // The converter exports D3's NODE (B-node) graph as a sidecar
    // "<tag>-bnodes.json" (390 nodes / 1,214 edges for d3_sp_level01,
    // Overload coords = D3 raw x 0.20, max_rad already in metres) plus
    // the three portal handoffs and the precomputed canonical chains
    // (exit -> room 46, exit -> room 13, and their reverses), computed
    // by per-list Dijkstra + portal-bnode stitching exactly as D3's
    // aipath.cpp does. This loader reads that sidecar at runtime; it
    // does NOT run Dijkstra itself and does NOT need a fresh .sp.
    //
    // Load path (follows the DataReader.GetGuidebotCrossingsData
    // pattern exactly, PresetData.cs L202): the level ZIP via
    // Mission.LoadAddonData for "<Level.FileName>-bnodes" /
    // "<Mission.FileName>-bnodes" / "bnodes" -- full-path tries first
    // (loose case: ZipPath == null -> FindAddonFile reads the loose
    // file next to the .sp), then bare-name tries (zip case: exact
    // match on the bare entry; a full Windows path NEVER matches a
    // bare zip entry -- proven Nov 20), extension ".json" -- then
    // fallback to OLMODDIR/<level>-bnodes.json, then
    // Config.OLModDir/<level>-bnodes.json. The sidecar is deployed
    // loose next to the .sp at both level locations (DLC/ and
    // ProgramData/), so the LoadAddonData full-path tries are the
    // live path; the OLMODDIR fallbacks are belt-and-braces.
    //
    // Cached per level; a failed load is remembered so the prefix
    // does not retry -- and log-spam -- every frame (same pattern as
    // the crossings table's s_tableFailed). Validated on load by
    // CONSISTENCY, not by L1 constants (J-C2, Dec 11 2026): format
    // BNODES, version 1, header counts equal to the recount from
    // the slots, every edge target / handoff key / chain node
    // resolving, chain hops == nodes-1, all costs > 0. Chains are
    // optional (an editor add/delete save may drop or recompute
    // them; TryGetChain already reports absence). The old strict
    // gate (exactly 390 nodes / 1,214 edges + canonical chain
    // hops/costs) silently disabled the autopilot on any editor
    // add/delete save. A validation failure is a load failure,
    // logged with its reason: the follower fails open to stock
    // steering.
    internal static class GuidebotBnodes
    {
        // One loaded sidecar: node positions keyed "room:index", and
        // the canonical chains as ordered Vector3 arrays in travel
        // order (the stored node lists already are travel order).
        // Edges is the adjacency list (D3 cost per edge) keyed the
        // same way, for the join-path Dijkstra; ChainNodeKeys is the
        // parallel key list per chain (the chain's Vector3 arrays
        // alone cannot address the graph). NodeRooms maps each node
        // key to its D3 room. OutdoorRooms is the set of D3 rooms
        // the sidecar's portal handoffs name as the outdoor side of
        // a doorway (room 103 on this level) -- a node is outside
        // iff its room is in this set. OutsideNodes is the lazily
        // computed set of outside node keys; null until computed
        // for this level.
        internal class BNodeGraph
        {
            public string Level;
            public Dictionary<string, Vector3> Nodes = new Dictionary<string, Vector3>();
            public Dictionary<string, Vector3[]> Chains = new Dictionary<string, Vector3[]>();
            public Dictionary<string, int> ChainCosts = new Dictionary<string, int>();
            public Dictionary<string, string[]> ChainNodeKeys = new Dictionary<string, string[]>();
            public Dictionary<string, List<BNodeEdge>> Edges = new Dictionary<string, List<BNodeEdge>>();
            public Dictionary<string, int> NodeRooms = new Dictionary<string, int>();
            public HashSet<int> OutdoorRooms;
            public HashSet<string> OutsideNodes;
            // Portal handoffs (Dec 9, Outdoor Autopilot): one per
            // indoor/outdoor doorway, parsed from the sidecar's
            // "handoffs" array -- name + indoor node key + outdoor
            // node key ("room:index"). The Autopilot derives its
            // 3-point Door-Mouth Funnel from each handoff (mouth =
            // outdoor node, commit = indoor neighbour of the indoor
            // node, approach = best outdoor neighbour of the mouth);
            // no funnel coordinate is ever hardcoded.
            public List<BNodeHandoff> Handoffs = new List<BNodeHandoff>();
            public int TotalNodes;
            public int TotalEdges;
        }

        // One portal handoff: the indoor/outdoor node pair at a
        // doorway, named by the sidecar (exit / room46 / room13 on
        // this level). Keys are "room:index" into BNodeGraph.Nodes.
        internal class BNodeHandoff
        {
            public string Name;
            public string IndoorKey;
            public string OutdoorKey;
            public int TerrainSlot = -1;
            public int CommitSeg = -1;
            public Vector3 CommitPos;
            public bool HasCommitPos;
            public string BlockerKind;
            public Vector3 BlockerPos;
            public bool DynamicGating;
        }

        // One directed B-node graph edge: target node key
        // ("room:index") + D3 cost (aipath cost, ~5 per metre except
        // cost-1 portal crossings).
        internal class BNodeEdge
        {
            public string To;
            public int Cost;
        }

        private static BNodeGraph s_graph;
        private static string s_graphLevel;
        private static bool s_graphFailed;

        internal static BNodeGraph GetGraph()
        {
            string level = null;
            try
            {
                if (GameplayManager.Level != null)
                    level = GameplayManager.Level.FileName;
            }
            catch (Exception) { }
            if (s_graph != null && s_graphLevel == level)
                return s_graph;
            if (s_graphFailed && s_graphLevel == level)
                return null;

            // (Re)load for this level.
            s_graph = null;
            s_graphFailed = false;
            s_graphLevel = level;

            // Universal D3 sidecar nav first (Dec 21 2026): every
            // converted D3 level carries sidecar.nav (nodes, edges,
            // terrain_slots, handoffs with precomputed commit_seg +
            // blocker_ref, and cross-slot chains). Legacy <level>-bnodes.json
            // remains as fallback only when sidecar.nav is absent.
            try
            {
                D3Sidecar.SidecarData sc = D3Sidecar.Get();
                if (sc != null && sc.Nav != null && sc.Nav.TotalNodes > 0)
                {
                    BNodeGraph scGraph = BuildFromSidecarNav(sc.Nav, level);
                    if (scGraph != null)
                    {
                        s_graph = scGraph;
                        Debug.Log("[GuidebotBnodes] loaded from sidecar.nav for level " + level +
                            " (" + scGraph.TotalNodes + " nodes, " + scGraph.TotalEdges +
                            " edges, " + scGraph.Handoffs.Count + " handoffs, " +
                            scGraph.Chains.Count + " chains)");
                        return s_graph;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotBnodes] sidecar.nav build failed (falling back to legacy bnodes.json): " + ex.Message);
            }

            string text = null;
            try { text = LoadBnodesData(); }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotBnodes] loader failed: " + ex.ToString());
            }
            if (string.IsNullOrEmpty(text))
            {
                s_graphFailed = true;
                Debug.Log("[GuidebotBnodes] no bnodes sidecar for level " + level);
                return null;
            }
            BNodeGraph graph = null;
            try { graph = ParseBnodes(text, level); }
            catch (Exception ex)
            {
                Debug.Log("[GuidebotBnodes] parse failed: " + ex.ToString());
            }
            if (graph == null)
            {
                s_graphFailed = true;
                Debug.Log("[GuidebotBnodes] could not parse bnodes sidecar for level " + level);
                return null;
            }
            s_graph = graph;
            Debug.Log("[GuidebotBnodes] loaded bnodes for level " + level +
                " (" + graph.TotalNodes + " nodes, " + graph.TotalEdges +
                " edges, " + graph.Chains.Count + " chains)");
            return s_graph;
        }

        // Build a BNodeGraph directly from D3Sidecar.NavGraphRecord
        // (universal L1-L15 path, Dec 21 2026). Also callable directly
        // by offline verification harnesses without Unity scene state.
        internal static BNodeGraph BuildFromSidecarNav(
            D3Sidecar.NavGraphRecord nav, string level)
        {
            if (nav == null || nav.Slots == null || nav.Slots.Count == 0)
                return null;
            var graph = new BNodeGraph();
            graph.Level = level ?? "";
            graph.TotalNodes = nav.TotalNodes;
            graph.TotalEdges = nav.TotalEdges;
            foreach (KeyValuePair<int, List<D3Sidecar.NavNodeRecord>> kv in nav.Slots)
            {
                int roomNum = kv.Key;
                List<D3Sidecar.NavNodeRecord> nodes = kv.Value;
                if (nodes == null)
                    continue;
                for (int i = 0; i < nodes.Count; i++)
                {
                    D3Sidecar.NavNodeRecord nd = nodes[i];
                    if (nd == null)
                        continue;
                    string key = roomNum.ToString() + ":" + i.ToString();
                    graph.Nodes[key] = nd.Pos;
                    graph.NodeRooms[key] = roomNum;
                    var edgeList = new List<BNodeEdge>(nd.Edges.Count);
                    for (int e = 0; e < nd.Edges.Count; e++)
                    {
                        D3Sidecar.NavEdgeRecord er = nd.Edges[e];
                        edgeList.Add(new BNodeEdge
                        {
                            To = er.ToRoom.ToString() + ":" + er.ToIndex.ToString(),
                            Cost = er.Cost,
                        });
                    }
                    graph.Edges[key] = edgeList;
                }
            }
            var outdoorRooms = new HashSet<int>();
            foreach (int ts in nav.TerrainSlots)
                outdoorRooms.Add(ts);
            for (int hi = 0; hi < nav.Handoffs.Count; hi++)
            {
                D3Sidecar.NavHandoffRecord h = nav.Handoffs[hi];
                string inKey = h.IndoorRoom.ToString() + ":" + h.IndoorNode.ToString();
                string outKey = h.TerrainSlot.ToString() + ":" + h.OutdoorNode.ToString();
                if (!graph.Nodes.ContainsKey(inKey) || !graph.Nodes.ContainsKey(outKey))
                    continue;
                outdoorRooms.Add(h.TerrainSlot);
                graph.Handoffs.Add(new BNodeHandoff
                {
                    Name = "h" + hi + "_r" + h.IndoorRoom,
                    IndoorKey = inKey,
                    OutdoorKey = outKey,
                    TerrainSlot = h.TerrainSlot,
                    CommitSeg = h.CommitSeg,
                    CommitPos = h.CommitPos,
                    HasCommitPos = h.HasCommitPos,
                    BlockerKind = h.BlockerRef != null ? h.BlockerRef.Kind : null,
                    BlockerPos = h.BlockerRef != null ? h.BlockerRef.Pos : Vector3.zero,
                    DynamicGating = h.DynamicGating,
                });
            }
            graph.OutdoorRooms = outdoorRooms;
            for (int ci = 0; ci < nav.Chains.Count; ci++)
            {
                D3Sidecar.NavChainRecord ch = nav.Chains[ci];
                if (ch.Nodes == null || ch.Nodes.Count < 2)
                    continue;
                string cName = "h" + ch.FromHandoff + "_to_h" + ch.ToHandoff;
                var pts = new Vector3[ch.Nodes.Count];
                var keys = new string[ch.Nodes.Count];
                bool ok = true;
                for (int k = 0; k < ch.Nodes.Count; k++)
                {
                    string nk = ch.Nodes[k][0].ToString() + ":" + ch.Nodes[k][1].ToString();
                    Vector3 p;
                    if (!graph.Nodes.TryGetValue(nk, out p))
                    {
                        ok = false;
                        break;
                    }
                    keys[k] = nk;
                    pts[k] = p;
                }
                if (!ok)
                    continue;
                graph.Chains[cName] = pts;
                graph.ChainNodeKeys[cName] = keys;
                graph.ChainCosts[cName] = ch.Cost;
            }
            return graph;
        }

        internal static void ClearCache()
        {
            s_graph = null;
            s_graphLevel = null;
            s_graphFailed = false;
        }

        // Raw sidecar text, following the DataReader sidecar pattern
        // (see the file header): LoadAddonData full-path tries, then
        // bare-name tries, extension ".json", then the OLMODDIR /
        // Config.OLModDir loose fallbacks. Null when not found.
        internal static string LoadBnodesData()
        {
            if (!GameplayManager.IsMultiplayer && GameplayManager.Level != null &&
                GameplayManager.Level.IsAddOn)
            {
                string levelDir = null;
                string levelName = null;
                string missionName = null;
                try { levelDir = Path.GetDirectoryName(GameplayManager.Level.FilePath); } catch (Exception) { }
                try { levelName = GameplayManager.Level.FileName; } catch (Exception) { }
                try
                {
                    if (GameplayManager.Level.Mission != null)
                        missionName = GameplayManager.Level.Mission.FileName;
                }
                catch (Exception) { }
                var fullPaths = new List<string>();
                var bareNames = new List<string>();
                if (!string.IsNullOrEmpty(levelName))
                {
                    if (!string.IsNullOrEmpty(levelDir))
                        fullPaths.Add(Path.Combine(levelDir, levelName + "-bnodes"));
                    bareNames.Add(levelName + "-bnodes");
                }
                if (!string.IsNullOrEmpty(missionName) && missionName != levelName)
                {
                    if (!string.IsNullOrEmpty(levelDir))
                        fullPaths.Add(Path.Combine(levelDir, missionName + "-bnodes"));
                    bareNames.Add(missionName + "-bnodes");
                }
                if (!string.IsNullOrEmpty(levelDir))
                    fullPaths.Add(Path.Combine(levelDir, "bnodes"));
                bareNames.Add("bnodes");
                // Full-path tries (loose case: FindAddonFile; zip case: miss).
                foreach (string filepath in fullPaths)
                {
                    string text3 = null;
                    byte[] array = Mission.LoadAddonData(GameplayManager.Level.ZipPath, filepath, ref text3, new string[]
                    {
                        ".json"
                    });
                    if (array != null)
                        return System.Text.Encoding.UTF8.GetString(array);
                }
                // Bare-filename tries (zip case: exact match on the bare entry).
                foreach (string bareName in bareNames)
                {
                    string text3 = null;
                    byte[] array = Mission.LoadAddonData(GameplayManager.Level.ZipPath, bareName, ref text3, new string[]
                    {
                        ".json"
                    });
                    if (array != null)
                        return System.Text.Encoding.UTF8.GetString(array);
                }
            }
            // Fallbacks: OLMODDIR/<level>-bnodes.json, then
            // Config.OLModDir/<level>-bnodes.json (loose overrides).
            // The mission-name and bare variants ride along; the
            // level-qualified name is tried first in each directory.
            var dirs = new List<string>();
            try
            {
                string envDir = Environment.GetEnvironmentVariable("OLMODDIR");
                if (!string.IsNullOrEmpty(envDir))
                    dirs.Add(envDir);
            }
            catch (Exception) { }
            try
            {
                if (!string.IsNullOrEmpty(Config.OLModDir) && !dirs.Contains(Config.OLModDir))
                    dirs.Add(Config.OLModDir);
            }
            catch (Exception) { }
            var fileNames = new List<string>();
            try
            {
                if (GameplayManager.Level != null && !string.IsNullOrEmpty(GameplayManager.Level.FileName))
                    fileNames.Add(GameplayManager.Level.FileName + "-bnodes.json");
            }
            catch (Exception) { }
            try
            {
                if (GameplayManager.Level != null && GameplayManager.Level.Mission != null &&
                    !string.IsNullOrEmpty(GameplayManager.Level.Mission.FileName))
                {
                    string missionFile = GameplayManager.Level.Mission.FileName + "-bnodes.json";
                    if (!fileNames.Contains(missionFile))
                        fileNames.Add(missionFile);
                }
            }
            catch (Exception) { }
            fileNames.Add("bnodes.json");
            foreach (string dir in dirs)
            {
                foreach (string fileName in fileNames)
                {
                    try
                    {
                        string path = Path.Combine(dir, fileName);
                        if (File.Exists(path))
                            return File.ReadAllText(path);
                    }
                    catch (Exception) { }
                }
            }
            return null;
        }

        private static int JArrayCount(JToken token)
        {
            JArray array = token as JArray;
            return array == null ? 0 : array.Count;
        }

        // Validate + build the graph. Null on any validation failure,
        // each logged with its reason (the caller remembers the
        // failure). Consistency validation only (J-C2): format
        // BNODES, version 1, header counts re-counted from the slots
        // and required to match, tag matching the level when both
        // are known, every edge target / handoff key / chain node
        // resolving, chain hops == nodes-1, edge and chain costs
        // > 0. No node/edge/chain counts are hardcoded, so an
        // editor add/delete save loads; chains may be absent.
        internal static BNodeGraph ParseBnodes(string text, string level)
        {
            JObject root = JObject.Parse(text);
            if (root == null)
            {
                Debug.Log("[GuidebotBnodes] bnodes sidecar is not a JSON object");
                return null;
            }
            if (root["format"] == null || root["version"] == null ||
                root["total_nodes"] == null || root["total_edges"] == null ||
                root["scale"] == null)
            {
                Debug.Log("[GuidebotBnodes] bnodes sidecar is missing a header field " +
                    "(format/version/total_nodes/total_edges/scale)");
                return null;
            }
            string format = (string)root["format"];
            if (format != "BNODES")
            {
                Debug.Log("[GuidebotBnodes] bad bnodes format (expected BNODES, got " + format + ")");
                return null;
            }
            int version = (int)root["version"];
            if (version != 1)
            {
                Debug.Log("[GuidebotBnodes] bad bnodes version (expected 1, got " + version + ")");
                return null;
            }
            int totalNodes = (int)root["total_nodes"];
            int totalEdges = (int)root["total_edges"];
            if (totalNodes <= 0 || totalEdges < 0)
            {
                Debug.Log("[GuidebotBnodes] bad bnodes counts (total_nodes must be > 0 " +
                    "and total_edges >= 0, got " + totalNodes + " / " + totalEdges + ")");
                return null;
            }
            float scale = (float)root["scale"];
            if (scale <= 0f)
            {
                Debug.Log("[GuidebotBnodes] bad bnodes scale (" + scale + ")");
                return null;
            }
            string tag = (string)root["tag"];
            if (!string.IsNullOrEmpty(tag) && !string.IsNullOrEmpty(level) && tag != level)
            {
                string missionName = null;
                try
                {
                    if (GameplayManager.Level != null && GameplayManager.Level.Mission != null)
                        missionName = GameplayManager.Level.Mission.FileName;
                }
                catch (Exception) { }
                if (tag != missionName)
                {
                    Debug.Log("[GuidebotBnodes] bnodes tag mismatch (sidecar " + tag + ", level " + level + ")");
                    return null;
                }
            }
            JObject slots = root["slots"] as JObject;
            if (slots == null)
            {
                Debug.Log("[GuidebotBnodes] bnodes sidecar has no slots object");
                return null;
            }
            var graph = new BNodeGraph();
            graph.Level = level;
            graph.TotalNodes = totalNodes;
            graph.TotalEdges = totalEdges;
            // First pass: node positions + counts. Slot keys are room
            // numbers as strings; nodes are in slot order (index = the
            // array position).
            int countedNodes = 0;
            int countedEdges = 0;
            var slotCounts = new Dictionary<string, int>();
            foreach (KeyValuePair<string, JToken> slot in slots)
            {
                JArray nodes = slot.Value as JArray;
                if (nodes == null)
                {
                    Debug.Log("[GuidebotBnodes] bnodes slot " + slot.Key + " is not an array");
                    return null;
                }
                int roomNum = -1;
                if (!int.TryParse(slot.Key, out roomNum))
                {
                    Debug.Log("[GuidebotBnodes] bnodes slot key " + slot.Key + " is not a room number");
                    return null;
                }
                slotCounts[slot.Key] = nodes.Count;
                for (int i = 0; i < nodes.Count; i++)
                {
                    JObject node = nodes[i] as JObject;
                    if (node == null)
                    {
                        Debug.Log("[GuidebotBnodes] bnodes slot " + slot.Key + " node " + i + " is not an object");
                        return null;
                    }
                    JArray pos = node["pos"] as JArray;
                    if (pos == null || pos.Count != 3)
                    {
                        Debug.Log("[GuidebotBnodes] bnodes slot " + slot.Key + " node " + i + " has no 3-number pos");
                        return null;
                    }
                    Vector3 p = new Vector3((float)pos[0], (float)pos[1], (float)pos[2]);
                    string key = slot.Key + ":" + i;
                    graph.Nodes[key] = p;
                    graph.NodeRooms[key] = roomNum;
                    countedNodes++;
                    // Store the adjacency list (the second pass below
                    // validates every target resolves; the counts here
                    // are the same recount the loader already did).
                    var edgeList = new List<BNodeEdge>();
                    JArray edgeArray = node["edges"] as JArray;
                    if (edgeArray != null)
                    {
                        foreach (JToken edgeToken in edgeArray)
                        {
                            JObject edge = edgeToken as JObject;
                            if (edge == null || edge["to_room"] == null ||
                                edge["to_index"] == null || edge["cost"] == null)
                            {
                                Debug.Log("[GuidebotBnodes] bnodes slot " + slot.Key +
                                    " node " + i + " has a malformed edge");
                                return null;
                            }
                            int edgeCost = (int)edge["cost"];
                            if (edgeCost <= 0)
                            {
                                Debug.Log("[GuidebotBnodes] bnodes edge " + slot.Key +
                                    ":" + i + " has non-positive cost (" + edgeCost + ")");
                                return null;
                            }
                            edgeList.Add(new BNodeEdge
                            {
                                To = ((int)edge["to_room"]).ToString() + ":" + (int)edge["to_index"],
                                Cost = edgeCost,
                            });
                        }
                    }
                    graph.Edges[key] = edgeList;
                    countedEdges += edgeList.Count;
                }
            }
            if (countedNodes != totalNodes || countedEdges != totalEdges)
            {
                Debug.Log("[GuidebotBnodes] bnodes recount mismatch (counted " +
                    countedNodes + " nodes / " + countedEdges + " edges, header " +
                    totalNodes + " / " + totalEdges + ")");
                return null;
            }
            // Second pass: every edge target must resolve to a slot node.
            foreach (KeyValuePair<string, JToken> slot in slots)
            {
                JArray nodes = slot.Value as JArray;
                for (int i = 0; i < nodes.Count; i++)
                {
                    JObject node = nodes[i] as JObject;
                    JArray edges = node["edges"] as JArray;
                    if (edges == null)
                        continue;
                    foreach (JToken edgeToken in edges)
                    {
                        JObject edge = edgeToken as JObject;
                        if (edge == null)
                        {
                            Debug.Log("[GuidebotBnodes] bnodes slot " + slot.Key + " node " + i + " has a non-object edge");
                            return null;
                        }
                        int toRoom = (int)edge["to_room"];
                        int toIndex = (int)edge["to_index"];
                        int targetCount = 0;
                        if (!slotCounts.TryGetValue(toRoom.ToString(), out targetCount) ||
                            toIndex < 0 || toIndex >= targetCount)
                        {
                            Debug.Log("[GuidebotBnodes] bnodes dangling edge " + slot.Key + ":" + i +
                                " -> " + toRoom + ":" + toIndex);
                            return null;
                        }
                    }
                }
            }
            // Chains are optional (J-C2): an editor add/delete save
            // may drop them or recompute them at new hops/cost, and
            // the graph (autopilot Dijkstra + handoffs) must still
            // load. When present, every listed node must resolve,
            // hops must equal nodes-1, and cost must be > 0. A
            // present-but-not-an-object chains value is malformed.
            JObject chains = root["chains"] as JObject;
            if (chains == null)
            {
                if (root["chains"] != null)
                {
                    Debug.Log("[GuidebotBnodes] bnodes chains is not an object");
                    return null;
                }
                // No log here: GetGraph's loaded line reports the
                // chain count (0), which is the visible signal.
                chains = new JObject();
            }
            foreach (KeyValuePair<string, JToken> chain in chains)
            {
                JObject chainObj = chain.Value as JObject;
                if (chainObj == null)
                {
                    Debug.Log("[GuidebotBnodes] bnodes chain " + chain.Key + " is not an object");
                    return null;
                }
                int hops = (int)chainObj["hops"];
                int cost = (int)chainObj["cost"];
                JArray chainNodes = chainObj["nodes"] as JArray;
                if (chainNodes == null || chainNodes.Count < 2)
                {
                    Debug.Log("[GuidebotBnodes] bnodes chain " + chain.Key + " has no node list");
                    return null;
                }
                if (hops != chainNodes.Count - 1)
                {
                    Debug.Log("[GuidebotBnodes] bnodes chain " + chain.Key + " hops mismatch (header " +
                        hops + ", nodes " + chainNodes.Count + ")");
                    return null;
                }
                if (cost <= 0)
                {
                    Debug.Log("[GuidebotBnodes] bnodes chain " + chain.Key + " has non-positive cost");
                    return null;
                }
                var pts = new Vector3[chainNodes.Count];
                var keys = new string[chainNodes.Count];
                for (int i = 0; i < chainNodes.Count; i++)
                {
                    JArray pair = chainNodes[i] as JArray;
                    if (pair == null || pair.Count != 2)
                    {
                        Debug.Log("[GuidebotBnodes] bnodes chain " + chain.Key + " node " + i + " is not a pair");
                        return null;
                    }
                    int room = (int)pair[0];
                    int index = (int)pair[1];
                    keys[i] = room.ToString() + ":" + index;
                    Vector3 p = Vector3.zero;
                    if (!graph.Nodes.TryGetValue(keys[i], out p))
                    {
                        Debug.Log("[GuidebotBnodes] bnodes chain " + chain.Key + " node " + i +
                            " (" + room + ":" + index + ") does not resolve");
                        return null;
                    }
                    pts[i] = p;
                }
                graph.Chains[chain.Key] = pts;
                graph.ChainNodeKeys[chain.Key] = keys;
                graph.ChainCosts[chain.Key] = cost;
            }
            // Handoffs: the portal handoffs name the outdoor room
            // for each doorway (room 103 on this level -- the
            // outdoor side of the exit, room 46, and room 13
            // doorways). The outdoor-room set is what
            // EnsureOutsideNodes classifies nodes by: a node is
            // outside iff its D3 room is an outdoor room. Read
            // from the sidecar, never a hand-fed room number and
            // never a runtime geometric test -- the sidecar is the
            // authority on which D3 room is the terrain. Every
            // outdoor room must hold at least one node, or the
            // outside set would be empty by construction.
            JArray handoffs = root["handoffs"] as JArray;
            if (handoffs == null || handoffs.Count == 0)
            {
                Debug.Log("[GuidebotBnodes] bnodes sidecar has no handoffs array");
                return null;
            }
            var outdoorRooms = new HashSet<int>();
            var handoffsOut = new List<BNodeHandoff>();
            foreach (JToken handoffToken in handoffs)
            {
                JObject handoff = handoffToken as JObject;
                if (handoff == null)
                {
                    Debug.Log("[GuidebotBnodes] bnodes handoff is not an object");
                    return null;
                }
                JObject outdoor = handoff["outdoor"] as JObject;
                if (outdoor == null)
                {
                    Debug.Log("[GuidebotBnodes] bnodes handoff has no outdoor object");
                    return null;
                }
                int outdoorRoom = (int)outdoor["room"];
                outdoorRooms.Add(outdoorRoom);
                // Autopilot funnel source (Dec 9): keep the full
                // triple -- name + indoor key + outdoor key -- so
                // the funnel is derived from the sidecar, never
                // hardcoded. Both keys must resolve to loaded nodes.
                JObject indoor = handoff["indoor"] as JObject;
                if (indoor == null)
                {
                    Debug.Log("[GuidebotBnodes] bnodes handoff has no indoor object");
                    return null;
                }
                string name = (string)handoff["name"];
                int indoorRoom = (int)indoor["room"];
                int indoorIndex = (int)indoor["index"];
                int outdoorIndex = (int)outdoor["index"];
                string indoorKey = indoorRoom + ":" + indoorIndex;
                string outdoorKey = outdoorRoom + ":" + outdoorIndex;
                if (string.IsNullOrEmpty(name) || !graph.Nodes.ContainsKey(indoorKey) ||
                    !graph.Nodes.ContainsKey(outdoorKey))
                {
                    Debug.Log("[GuidebotBnodes] bnodes handoff " + name +
                        " has an unresolvable node key (" + indoorKey + " / " + outdoorKey + ")");
                    return null;
                }
                handoffsOut.Add(new BNodeHandoff
                {
                    Name = name,
                    IndoorKey = indoorKey,
                    OutdoorKey = outdoorKey,
                });
            }
            graph.Handoffs = handoffsOut;
            if (outdoorRooms.Count == 0)
            {
                Debug.Log("[GuidebotBnodes] bnodes handoffs name no outdoor room");
                return null;
            }
            foreach (int outdoorRoom in outdoorRooms)
            {
                int nodeCount = 0;
                if (!slotCounts.TryGetValue(outdoorRoom.ToString(), out nodeCount) || nodeCount == 0)
                {
                    Debug.Log("[GuidebotBnodes] bnodes outdoor room " + outdoorRoom + " has no nodes");
                    return null;
                }
            }
            graph.OutdoorRooms = outdoorRooms;
            return graph;
        }

        internal static bool TryGetChain(BNodeGraph graph, string name, out Vector3[] nodes)
        {
            nodes = null;
            if (graph == null || string.IsNullOrEmpty(name))
                return false;
            return graph.Chains.TryGetValue(name, out nodes) && nodes != null && nodes.Length >= 2;
        }

        // Parallel key list for a chain ("room:index" per node, travel
        // order) -- the keys the join-path Dijkstra addresses. False
        // when the chain is absent or has no stored keys.
        internal static bool TryGetChainKeys(BNodeGraph graph, string name, out string[] keys)
        {
            keys = null;
            if (graph == null || string.IsNullOrEmpty(name))
                return false;
            return graph.ChainNodeKeys.TryGetValue(name, out keys) && keys != null && keys.Length >= 2;
        }

        // Outside-node set for this level's graph, computed once and
        // cached on the graph (the graph itself is cached per level):
        // every node whose D3 room is an outdoor room from the
        // sidecar's portal handoffs (room 103 on this level). This
        // is correct by construction -- D3 NODEs in the outdoor
        // room are on the terrain by definition -- and it gives
        // ~23 outside nodes including all chain outdoor nodes.
        //
        // Round 2 (Dec 5): this REPLACES the fix #1 classification
        // (a fresh containment test per node). That test asks
        // whether a point sits inside the level's segment geometry,
        // and the level's segment geometry covers the terrain where
        // the chains run -- so only 2/390 nodes passed, no chain
        // node was outside, and the join fell back to a straight
        // steer at the nearest chain node (the Dec 5 re-flight:
        // "outside nodes: 2 / 390", then a 167 m leg). The
        // containment test is still the right test for the BOT's
        // own position (it works there: the bot at the start-area
        // mouth correctly returns -1) and for the player's -- it
        // is kept for those, in GuidebotSteering.cs, and used
        // NOWHERE in this file for nodes.
        //
        // WHY outside-only: the naive join (nearest node in the full
        // graph, then Dijkstra over all edges) routes an outside bot
        // THROUGH the mine -- from the Dec 5 stuck spot the nearest
        // node is [34,4] (4.2 m) and the cost-shortest path to the
        // room-13 join runs 33->31->29->28->27->26->25->20->11->10->13,
        // all indoor rooms the bot cannot fly through. The join may
        // only traverse nodes the bot could stand at while outside.
        // True when at least one outside node exists; false (empty
        // set) means the caller must hand back to stock, never
        // steer at a far chain node. Logged once per level.
        internal static bool EnsureOutsideNodes(BNodeGraph graph)
        {
            if (graph == null)
                return false;
            if (graph.OutsideNodes != null)
                return graph.OutsideNodes.Count > 0;
            var outside = new HashSet<string>();
            if (graph.OutdoorRooms != null)
            {
                foreach (KeyValuePair<string, int> kv in graph.NodeRooms)
                {
                    if (graph.OutdoorRooms.Contains(kv.Value))
                        outside.Add(kv.Key);
                }
            }
            graph.OutsideNodes = outside;
            string rooms = "";
            if (graph.OutdoorRooms != null)
            {
                foreach (int room in graph.OutdoorRooms)
                {
                    if (rooms.Length > 0)
                        rooms += ",";
                    rooms += room.ToString();
                }
            }
            Debug.Log("[GuidebotBnodes] outside nodes: " + outside.Count + " / " +
                graph.Nodes.Count + " for level " + graph.Level +
                " (outdoor rooms: " + rooms + ")");
            return outside.Count > 0;
        }

        // Cost-shortest path (Dijkstra on the D3 edge cost, the same
        // metric the sidecar's chains were computed with) from
        // startKey to goalKey, traversing ONLY nodes in `allowed`
        // (the outside set for a join). O(V^2) over the graph's node
        // keys -- 390 nodes, run once per chain selection, never per
        // tick. False when either endpoint is missing, not allowed,
        // or unreachable (the caller hands back to stock -- it never
        // steers at a far chain node).
        // The returned list runs start -> goal inclusive.
        internal static bool TryFindPath(BNodeGraph graph, string startKey, string goalKey,
            HashSet<string> allowed, out List<string> path)
        {
            path = null;
            if (graph == null || string.IsNullOrEmpty(startKey) ||
                string.IsNullOrEmpty(goalKey) || allowed == null ||
                !allowed.Contains(startKey) || !allowed.Contains(goalKey))
                return false;
            if (startKey == goalKey)
            {
                path = new List<string> { startKey };
                return true;
            }
            var dist = new Dictionary<string, float>();
            var prev = new Dictionary<string, string>();
            var unvisited = new HashSet<string>();
            foreach (string key in graph.Nodes.Keys)
            {
                if (!allowed.Contains(key))
                    continue;
                dist[key] = float.MaxValue;
                unvisited.Add(key);
            }
            dist[startKey] = 0f;
            while (unvisited.Count > 0)
            {
                string u = null;
                float best = float.MaxValue;
                foreach (string key in unvisited)
                {
                    float d = dist[key];
                    if (d < best) { best = d; u = key; }
                }
                if (u == null || best == float.MaxValue)
                    break;
                unvisited.Remove(u);
                if (u == goalKey)
                    break;
                List<BNodeEdge> edges = null;
                if (!graph.Edges.TryGetValue(u, out edges) || edges == null)
                    continue;
                foreach (BNodeEdge edge in edges)
                {
                    if (edge == null || edge.Cost < 0)
                        continue;
                    if (!allowed.Contains(edge.To) || !dist.ContainsKey(edge.To))
                        continue;
                    float nd = best + edge.Cost;
                    if (nd < dist[edge.To])
                    {
                        dist[edge.To] = nd;
                        prev[edge.To] = u;
                    }
                }
            }
            if (!prev.ContainsKey(goalKey) && goalKey != startKey)
                return false;
            var rev = new List<string>();
            string cur = goalKey;
            rev.Add(cur);
            var prevSeen = new HashSet<string> { cur };
            while (cur != startKey)
            {
                string p = null;
                if (!prev.TryGetValue(cur, out p) || p == null)
                    return false;
                if (!prevSeen.Add(p) || prevSeen.Count > dist.Count + 16)
                {
                    Debug.Log("[GuidebotBnodes] HANG GUARD: " +
                        "TryFindPath prev-chain cycle at " + p +
                        " (" + startKey + " -> " + goalKey + ")");
                    return false;
                }
                cur = p;
                rev.Add(cur);
            }
            rev.Reverse();
            path = rev;
            return true;
        }

        // Last node (travel order) of a chain -- the far doorway's
        // indoor node for an outbound chain, the exit indoor node
        // for a return chain. False when the chain is absent.
        internal static bool TryGetChainEnd(BNodeGraph graph, string name, out Vector3 end)
        {
            end = Vector3.zero;
            Vector3[] nodes = null;
            if (!TryGetChain(graph, name, out nodes))
                return false;
            end = nodes[nodes.Length - 1];
            return true;
        }

        // Shortest 3D distance from a point to any node of a chain,
        // or -1 when the chain is absent.
        internal static float NearestChainDistance(BNodeGraph graph, string name, Vector3 point)
        {
            Vector3[] nodes = null;
            if (!TryGetChain(graph, name, out nodes))
                return -1f;
            float best = float.MaxValue;
            foreach (Vector3 p in nodes)
            {
                float d = (point - p).sqrMagnitude;
                if (d < best)
                    best = d;
            }
            return Mathf.Sqrt(best);
        }
    }
}
