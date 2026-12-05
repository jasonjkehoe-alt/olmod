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
    // the crossings table's s_tableFailed). Validated on load:
    // format BNODES, version 1, total_nodes 390, total_edges 1214,
    // and the four chains present with the investigation's hops/cost
    // (exit->46 5/560, exit->13 6/1195, reverses identical). A
    // validation failure is a load failure: the follower fails open
    // to stock steering.
    internal static class GuidebotBnodes
    {
        // One loaded sidecar: node positions keyed "room:index", and
        // the canonical chains as ordered Vector3 arrays in travel
        // order (the stored node lists already are travel order).
        internal class BNodeGraph
        {
            public string Level;
            public Dictionary<string, Vector3> Nodes = new Dictionary<string, Vector3>();
            public Dictionary<string, Vector3[]> Chains = new Dictionary<string, Vector3[]>();
            public Dictionary<string, int> ChainCosts = new Dictionary<string, int>();
            public int TotalNodes;
            public int TotalEdges;
        }

        private static BNodeGraph s_graph;
        private static string s_graphLevel;
        private static bool s_graphFailed;

        // The four chains the follower needs (investigation
        // guidebot-scaffolding-investigation-2026-12-04.md §1):
        // exit->room46 5 hops / cost 560, exit->room13 6 hops /
        // cost 1195, reverses identical. Unknown extra chains in a
        // future sidecar are accepted (hops == nodes-1, cost > 0)
        // but never selected by the follower.
        private static readonly string[] kChainNames = new string[]
        {
            "exit_to_room46", "room46_to_exit",
            "exit_to_room13", "room13_to_exit",
        };

        private static bool ExpectedChain(string name, out int hops, out int cost)
        {
            hops = 0;
            cost = 0;
            if (name == "exit_to_room46" || name == "room46_to_exit")
            {
                hops = 5;
                cost = 560;
                return true;
            }
            if (name == "exit_to_room13" || name == "room13_to_exit")
            {
                hops = 6;
                cost = 1195;
                return true;
            }
            return false;
        }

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

        // Validate + build the graph. Null on any validation failure
        // (the caller logs it and remembers the failure). Validation:
        // format BNODES, version 1, total_nodes 390, total_edges
        // 1214 (both re-counted from the slots), tag matching the
        // level when both are known, every chain node resolving to a
        // slot position, every edge target resolving to a slot node,
        // and the four canonical chains present with the expected
        // hops/cost.
        internal static BNodeGraph ParseBnodes(string text, string level)
        {
            JObject root = JObject.Parse(text);
            if (root == null)
                return null;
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
            if (totalNodes != 390 || totalEdges != 1214)
            {
                Debug.Log("[GuidebotBnodes] bad bnodes counts (expected 390 nodes / 1214 edges, got " +
                    totalNodes + " / " + totalEdges + ")");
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
                    graph.Nodes[slot.Key + ":" + i] = p;
                    countedNodes++;
                    countedEdges += JArrayCount(node["edges"]);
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
            // Chains: every listed node must resolve, hops must equal
            // nodes-1, and the four canonical chains must carry the
            // investigation's hops/cost.
            JObject chains = root["chains"] as JObject;
            if (chains == null)
            {
                Debug.Log("[GuidebotBnodes] bnodes sidecar has no chains object");
                return null;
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
                int expectedHops = 0;
                int expectedCost = 0;
                if (ExpectedChain(chain.Key, out expectedHops, out expectedCost))
                {
                    if (hops != expectedHops || cost != expectedCost)
                    {
                        Debug.Log("[GuidebotBnodes] bnodes chain " + chain.Key + " mismatch (expected " +
                            expectedHops + " hops / cost " + expectedCost + ", got " +
                            hops + " / " + cost + ")");
                        return null;
                    }
                }
                else if (cost <= 0)
                {
                    Debug.Log("[GuidebotBnodes] bnodes chain " + chain.Key + " has non-positive cost");
                    return null;
                }
                var pts = new Vector3[chainNodes.Count];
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
                    Vector3 p = Vector3.zero;
                    if (!graph.Nodes.TryGetValue(room.ToString() + ":" + index, out p))
                    {
                        Debug.Log("[GuidebotBnodes] bnodes chain " + chain.Key + " node " + i +
                            " (" + room + ":" + index + ") does not resolve");
                        return null;
                    }
                    pts[i] = p;
                }
                graph.Chains[chain.Key] = pts;
                graph.ChainCosts[chain.Key] = cost;
            }
            foreach (string name in kChainNames)
            {
                if (!graph.Chains.ContainsKey(name))
                {
                    Debug.Log("[GuidebotBnodes] bnodes sidecar is missing chain " + name);
                    return null;
                }
            }
            return graph;
        }

        internal static bool TryGetChain(BNodeGraph graph, string name, out Vector3[] nodes)
        {
            nodes = null;
            if (graph == null || string.IsNullOrEmpty(name))
                return false;
            return graph.Chains.TryGetValue(name, out nodes) && nodes != null && nodes.Length >= 2;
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
