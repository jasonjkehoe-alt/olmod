using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Unified BNode navigator (Dec 22 2026, Antigravity pinning
    // report verified on disk): single owner of GuideBot travel
    // whenever GuidebotGoalRouter owns the objective on a D3 level.
    //
    // Why: the Dec 22 L3 flight pinned for ~8 minutes at
    // (449.8, 38.4, 666.3) because three owners fought -- GoalRouter
    // (GO_TO_EXIT/Returning), the outdoor Autopilot (single-hop
    // funnel pick across terrain slots + no-clearance fallback
    // aiming through solid rock + single-closest-ray wall
    // repulsion manufacturing a perpendicular corner pin), and
    // stock cube BFS (failed cross-terrain BFS zeroes
    // Global_path_length, which early-returned every rescue).
    // Descent 3 never had this: one unified room+terrain BNode
    // graph, sphere-clear entry join, one flat waypoint list,
    // summed wall avoidance (aipath.cpp / bnode.cpp / AImain.cpp).
    //
    // This file is that design on the data we already ship:
    // sidecar.nav carries the real D3 indoor+outdoor BNode graph
    // on all 15 levels (11,749 nodes; L3/L6/L8 multi-slot with
    // zero inter-slot outdoor edges -- the multi-hop route goes
    // terrain -> indoor tunnel -> terrain -> mine in ONE Dijkstra).
    //
    // Ownership contract (single writer):
    //  - Active only while GuidebotGoalRouter is active AND
    //    ShouldHandleFindObjective() is true AND legs mode is not
    //    "hand". L1 canonical spawn->key (router inactive) and the
    //    F6 hand A/B therefore run the legacy stack byte-for-byte.
    //  - While active, GuidebotSteering's DoPathfindMovement
    //    prefix takes the destination from here and returns;
    //    Autopilot / guidebot_legs / HoldPortalLine / resync /
    //    no-progress recovery never write. The DoPathFollow
    //    postfix re-asserts this aim frame-final.
    //  - Stock CreatePathToSegment/CreatePathToPlayer are skipped
    //    while this owns travel (no cube BFS, no
    //    Global_path_length=0 rescue kill).
    //  - NO_ROUTE is honest: park, log, retry with backoff, and
    //    let the mode-independent 12 s wedge backstop teleport.
    //    Never aim through a wall (the deleted no-clearance
    //    fallback was the pin's root cause).
    //
    // The planner/steering math lives in GuidebotBnodeNavCore as
    // pure float-array functions so the offline verifier
    // (tools/verify_guidebot_bnode_nav.py) can drive the exact
    // shipped DLL inside a .sp collision sim. Runtime code below
    // only supplies Unity Physics clearance/raycast answers.
    //
    // Earmarks (named, not final):
    //  E1 runtime <2 m clear portal bridges should move into the
    //     converter sidecar.nav emitter once flight-proven.
    //  E2 legacy Autopilot/legs stay compiled behind the L1/F6
    //     gate until L1 is flight-verified on this navigator.
    //  E4 dynamic glass/forcefield revalidation happens on
    //     plan/replan/stall, not instantly on pane break.

    public static class GuidebotBnodeNavCore
    {
        private static int[] s_adjEdgeFrom, s_adjEdgeTo;
        private static int[] s_adjBridgeFrom, s_adjBridgeTo;
        private static bool[] s_adjBridgeClear;
        private static int s_adjN = -1;
        private static List<int>[] s_adjTo, s_adjEdge;
        private static List<float>[] s_adjCost;

        // Pure plan rate-limit (harness): a fresh plan at
        // most every kMinPlanIntervalS unless forced
        // (player command / phase change / stall). Moving
        // targets (Return to Ship) otherwise replan every
        // time the ship crosses the 6 m threshold.
        internal const float kMinPlanIntervalS = 0.4f;
        public static bool PlanDue(float now, float lastPlanAt,
            bool forced)
        {
            return forced || lastPlanAt <= 0f ||
                now - lastPlanAt >= kMinPlanIntervalS;
        }

        // Plan a unified route. Returns null for NO_ROUTE.
        // Otherwise int[] where [0] is the pass (0 = direct
        // beeline, 1 = blockers blocked, 2 = forcefields allowed
        // to the mouth) and [1..] are node indices in travel
        // order (empty node list = fly straight at the target).
        // Clearance/blocked answers are supplied by the caller
        // (Unity SphereCast at runtime, .sp sweep in verifier):
        //  entryClear[i]  bot -> node i sphere-clear
        //  goalClear[i]   node i -> target sphere-clear
        //  edgeBlocked1/2 per directed edge, pass 1 / pass 2
        //  bridges        extra <2 m inter-room pairs, bridgeClear
        // Hang guards: Dijkstra pops each node at most once
        // (iteration cap V+16), NaN/negative costs skipped,
        // reconstruction cycle-capped at V+16.
        public static int[] Plan(
            float[] nodeXyz, int[] nodeRooms,
            int[] edgeFrom, int[] edgeTo,
            float[] bot, float[] target, bool directClear,
            bool[] entryClear, bool[] goalClear,
            bool[] edgeBlocked1, bool[] edgeBlocked2,
            int[] bridgeFrom, int[] bridgeTo, bool[] bridgeClear,
            int[] blacklistFrom, int[] blacklistTo)
        {
            if (nodeXyz == null || bot == null || target == null)
                return null;
            int n = nodeXyz.Length / 3;
            if (n == 0)
                return directClear ? new int[] { 0 } : null;
            if (directClear)
                return new int[] { 0 };

            // Dec 28 2026 wave1 hitch fix (L6 p95 143-150 ms,
            // GuideBot repath churn suspected): adjacency is
            // cached by edge/bridge array identity -- the
            // runtime now passes cached graph arrays, so
            // repeat plans skip the rebuild entirely.
            List<int>[] adjTo; List<float>[] adjCost;
            List<int>[] adjEdge;
            if (s_adjEdgeFrom == edgeFrom &&
                s_adjEdgeTo == edgeTo &&
                s_adjBridgeFrom == bridgeFrom &&
                s_adjBridgeTo == bridgeTo &&
                s_adjBridgeClear == bridgeClear &&
                s_adjN == n && s_adjTo != null)
            {
                adjTo = s_adjTo; adjCost = s_adjCost;
                adjEdge = s_adjEdge;
            }
            else
            {
            // Adjacency with Euclidean costs.
            adjTo = new List<int>[n];
            adjCost = new List<float>[n];
            adjEdge = new List<int>[n]; // edge idx, -1 bridge
            for (int i = 0; i < n; i++)
            {
                adjTo[i] = new List<int>();
                adjCost[i] = new List<float>();
                adjEdge[i] = new List<int>();
            }
            int m = edgeFrom != null ? edgeFrom.Length : 0;
            for (int e = 0; e < m; e++)
            {
                int a = edgeFrom[e], b = edgeTo[e];
                if (a < 0 || b < 0 || a >= n || b >= n || a == b)
                    continue;
                float c = Dist(nodeXyz, a, nodeXyz, b);
                if (float.IsNaN(c) || c < 0f)
                    continue;
                adjTo[a].Add(b);
                adjCost[a].Add(Math.Max(c, 0.01f));
                adjEdge[a].Add(e);
            }
            int bm = bridgeFrom != null ? bridgeFrom.Length : 0;
            for (int e = 0; e < bm; e++)
            {
                if (bridgeClear == null || e >= bridgeClear.Length ||
                    !bridgeClear[e])
                    continue;
                int a = bridgeFrom[e], b = bridgeTo[e];
                if (a < 0 || b < 0 || a >= n || b >= n || a == b)
                    continue;
                float c = Math.Max(Dist(nodeXyz, a, nodeXyz, b), 0.01f);
                adjTo[a].Add(b); adjCost[a].Add(c); adjEdge[a].Add(-1);
                adjTo[b].Add(a); adjCost[b].Add(c); adjEdge[b].Add(-1);
            }

            s_adjEdgeFrom = edgeFrom; s_adjEdgeTo = edgeTo;
            s_adjBridgeFrom = bridgeFrom;
            s_adjBridgeTo = bridgeTo;
            s_adjBridgeClear = bridgeClear;
            s_adjN = n; s_adjTo = adjTo;
            s_adjCost = adjCost; s_adjEdge = adjEdge;
            }
            for (int pass = 1; pass <= 2; pass++)
            {
                bool[] blocked = pass == 1 ? edgeBlocked1 : edgeBlocked2;
                int[] route = Dijkstra(n, nodeXyz, adjTo, adjCost,
                    adjEdge, blocked, bot, target, entryClear,
                    goalClear, blacklistFrom, blacklistTo);
                if (route != null)
                {
                    int[] outArr = new int[route.Length + 1];
                    outArr[0] = pass;
                    Array.Copy(route, 0, outArr, 1, route.Length);
                    return outArr;
                }
            }
            return null;
        }

        static int[] Dijkstra(int n, float[] nodeXyz,
            List<int>[] adjTo, List<float>[] adjCost,
            List<int>[] adjEdge, bool[] blocked,
            float[] bot, float[] target,
            bool[] entryClear, bool[] goalClear,
            int[] blacklistFrom, int[] blacklistTo)
        {
            float[] dist = new float[n];
            int[] prev = new int[n];
            bool[] done = new bool[n];
            for (int i = 0; i < n; i++)
            {
                dist[i] = float.MaxValue;
                prev[i] = -1;
            }
            bool anyEntry = false;
            for (int i = 0; i < n; i++)
            {
                if (entryClear != null && i < entryClear.Length &&
                    entryClear[i])
                {
                    float d = DistPt(bot, nodeXyz, i);
                    if (!float.IsNaN(d) && d < dist[i])
                    {
                        dist[i] = d;
                        anyEntry = true;
                    }
                }
            }
            if (!anyEntry)
                return null;

            float bestTotal = float.MaxValue;
            int bestGoal = -1;
            // Dec 28 2026 wave1: binary-heap Dijkstra
            // (was O(n^2) min-scan; n=894 on L6, and the
            // probe fallback could run it ~78x per plan).
            int[] heap = new int[n + 16];
            int heapN = 0;
            for (int i = 0; i < n; i++)
                if (dist[i] < float.MaxValue)
                {
                    int c = heapN++;
                    heap[c] = i;
                    while (c > 0)
                    {
                        int par = (c - 1) / 2;
                        if (dist[heap[par]] <= dist[heap[c]])
                            break;
                        int tmp = heap[par];
                        heap[par] = heap[c]; heap[c] = tmp;
                        c = par;
                    }
                }
            while (heapN > 0)
            {
                int u = heap[0];
                heapN--;
                if (heapN > 0)
                {
                    heap[0] = heap[heapN];
                    int c = 0;
                    for (;;)
                    {
                        int l = c * 2 + 1, r = l + 1, m = c;
                        if (l < heapN &&
                            dist[heap[l]] < dist[heap[m]]) m = l;
                        if (r < heapN &&
                            dist[heap[r]] < dist[heap[m]]) m = r;
                        if (m == c) break;
                        int tmp = heap[m];
                        heap[m] = heap[c]; heap[c] = tmp;
                        c = m;
                    }
                }
                if (done[u])
                    continue;
                float du = dist[u];
                if (du >= bestTotal)
                    break;
                done[u] = true;

                // Goal exit: clear node -> target. If no node is
                // goal-clear (target inside clutter), the nearest
                // reached node still counts with its full distance
                // as penalty -- handled after the loop.
                if (goalClear != null && u < goalClear.Length &&
                    goalClear[u])
                {
                    float total = du + DistPt(target, nodeXyz, u);
                    if (total < bestTotal)
                    {
                        bestTotal = total;
                        bestGoal = u;
                    }
                }

                for (int k = 0; k < adjTo[u].Count; k++)
                {
                    int v = adjTo[u][k];
                    if (done[v])
                        continue;
                    int e = adjEdge[u][k];
                    if (e >= 0 && blocked != null &&
                        e < blocked.Length && blocked[e])
                        continue;
                    if (IsBlacklisted(u, v, blacklistFrom,
                            blacklistTo))
                        continue;
                    float c = adjCost[u][k];
                    if (float.IsNaN(c) || c < 0f)
                        continue;
                    float nd = du + c;
                    if (nd < dist[v])
                    {
                        dist[v] = nd;
                        prev[v] = u;
                        if (heapN < heap.Length)
                        {
                            int hc = heapN++;
                            heap[hc] = v;
                            while (hc > 0)
                            {
                                int par = (hc - 1) / 2;
                                if (dist[heap[par]] <=
                                    dist[heap[hc]]) break;
                                int tmp = heap[par];
                                heap[par] = heap[hc];
                                heap[hc] = tmp;
                                hc = par;
                            }
                        }
                    }
                }
            }

            if (bestGoal < 0)
            {
                // No clear goal node reached. Accept the reached
                // node nearest the target only when it is close
                // (target tucked in clutter/geometry); a far node
                // would aim the bot across the level at a wall.
                float bestD = 12.0f;
                for (int i = 0; i < n; i++)
                {
                    if (dist[i] >= float.MaxValue)
                        continue;
                    float d = DistPt(target, nodeXyz, i);
                    if (d < bestD)
                    {
                        bestD = d;
                        bestGoal = i;
                    }
                }
                if (bestGoal < 0)
                    return null;
            }

            List<int> rev = new List<int>();
            int cur = bestGoal;
            int guard = n + 16;
            while (cur >= 0 && guard-- > 0)
            {
                rev.Add(cur);
                cur = prev[cur];
            }
            if (guard <= 0)
                return null; // cycle: hang guard
            rev.Reverse();
            return rev.ToArray();
        }

        // Undirected node components (Dec 23 2026 L4 city):
        // D3 BNode graphs contain enclosed basins with no
        // exit edge (L4 car roads, rooms 224-227: cars
        // spawn/despawn there, the GuideBot must never be
        // stranded in one). Component id per node over
        // directed edges treated undirected + clear bridges.
        public static int[] Components(int n,
            int[] edgeFrom, int[] edgeTo,
            int[] bridgeFrom, int[] bridgeTo,
            bool[] bridgeClear)
        {
            int[] comp = new int[n];
            for (int i = 0; i < n; i++)
                comp[i] = -1;
            List<int>[] adj = new List<int>[n];
            for (int i = 0; i < n; i++)
                adj[i] = new List<int>();
            int m = edgeFrom != null ? edgeFrom.Length : 0;
            for (int e = 0; e < m; e++)
            {
                int a = edgeFrom[e], b = edgeTo[e];
                if (a < 0 || b < 0 || a >= n || b >= n || a == b)
                    continue;
                adj[a].Add(b);
                adj[b].Add(a);
            }
            int bm = bridgeFrom != null ? bridgeFrom.Length : 0;
            for (int e = 0; e < bm; e++)
            {
                if (bridgeClear == null ||
                    e >= bridgeClear.Length || !bridgeClear[e])
                    continue;
                int a = bridgeFrom[e], b = bridgeTo[e];
                if (a < 0 || b < 0 || a >= n || b >= n || a == b)
                    continue;
                adj[a].Add(b);
                adj[b].Add(a);
            }
            int next = 0;
            var stack = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (comp[i] >= 0)
                    continue;
                comp[i] = next;
                stack.Clear();
                stack.Add(i);
                while (stack.Count > 0)
                {
                    int u = stack[stack.Count - 1];
                    stack.RemoveAt(stack.Count - 1);
                    foreach (int v in adj[u])
                        if (comp[v] < 0)
                        {
                            comp[v] = next;
                            stack.Add(v);
                        }
                }
                next++;
            }
            return comp;
        }

        static bool IsBlacklisted(int a, int b,
            int[] bf, int[] bt)
        {
            if (bf == null || bt == null)
                return false;
            for (int i = 0; i < bf.Length && i < bt.Length; i++)
                if (bf[i] == a && bt[i] == b)
                    return true;
            return false;
        }

        // Waypoint advance: plane-crossing projection (D3
        // aipath.cpp) or radial reach (2.2 m en-route, 1.5 m at
        // room-change throat nodes), then sphere-clear lookahead
        // up to +4 that never skips a throat node.
        // lookClear[j] = clear from bot to route[index+1+j].
        public static int AdvanceIndex(float[] pos, float[] routeXyz,
            int[] routeRooms, bool[] throat, int index,
            bool[] lookClear)
        {
            if (pos == null || routeXyz == null)
                return index;
            int count = routeXyz.Length / 3;
            if (count == 0)
                return 0;
            if (index < 0) index = 0;
            if (index >= count) index = count - 1;

            while (index < count - 1)
            {
                float wx = routeXyz[index * 3] - pos[0];
                float wy = routeXyz[index * 3 + 1] - pos[1];
                float wz = routeXyz[index * 3 + 2] - pos[2];
                float d = (float)Math.Sqrt(wx * wx + wy * wy + wz * wz);
                float reach = (throat != null && index < throat.Length &&
                    throat[index]) ? 1.5f : 2.2f;
                bool passed = d < reach;
                if (!passed && index > 0)
                {
                    float px = routeXyz[(index - 1) * 3];
                    float py = routeXyz[(index - 1) * 3 + 1];
                    float pz = routeXyz[(index - 1) * 3 + 2];
                    float sx = routeXyz[index * 3] - px;
                    float sy = routeXyz[index * 3 + 1] - py;
                    float sz = routeXyz[index * 3 + 2] - pz;
                    float segLen2 = sx * sx + sy * sy + sz * sz;
                    if (segLen2 > 0.01f)
                    {
                        float dot = (pos[0] - px) * sx +
                            (pos[1] - py) * sy + (pos[2] - pz) * sz;
                        passed = dot >= segLen2;
                    }
                }
                if (!passed)
                    break;
                index++;
            }

            if (lookClear != null)
            {
                int best = index;
                for (int j = 1; j <= 4 && index + j < count; j++)
                {
                    if (j - 1 >= lookClear.Length || !lookClear[j - 1])
                        break;
                    bool crossesThroat = false;
                    for (int k = index + 1; k <= index + j; k++)
                        if (throat != null && k < throat.Length &&
                            throat[k])
                            crossesThroat = true;
                    if (crossesThroat)
                        break;
                    best = index + j;
                }
                index = best;
            }
            return index;
        }

        // Summed multi-surface wall repulsion (D3
        // goal_do_avoid_walls): every nearby surface contributes
        // ((r-d)/r)*normal. In an inside corner the two wall
        // normals sum to a diagonal push OUT of the corner --
        // the single-closest-ray version cancelled one axis and
        // rammed the bot perpendicular into the second wall.
        public static float[] SummedRepulsion(float[] wallDist,
            float[] wallNormalXyz, float radius)
        {
            float[] sum = new float[3];
            if (wallDist == null || wallNormalXyz == null)
                return sum;
            for (int i = 0; i < wallDist.Length; i++)
            {
                float d = wallDist[i];
                if (float.IsNaN(d) || d < 0f || d >= radius)
                    continue;
                if (i * 3 + 2 >= wallNormalXyz.Length)
                    break;
                float w = (radius - d) / radius;
                sum[0] += w * wallNormalXyz[i * 3];
                sum[1] += w * wallNormalXyz[i * 3 + 1];
                sum[2] += w * wallNormalXyz[i * 3 + 2];
            }
            float mag = (float)Math.Sqrt(sum[0] * sum[0] +
                sum[1] * sum[1] + sum[2] * sum[2]);
            float cap = 1.2f;
            if (mag > cap)
            {
                sum[0] *= cap / mag;
                sum[1] *= cap / mag;
                sum[2] *= cap / mag;
            }
            return sum;
        }

        // Velocity-damped aim (same formula the outdoor
        // Autopilot flight-proved) + summed repulsion + D3
        // 7 s-class wall-escape pulse bias after 1.5 s stalled.
        // Returns the destination point 10 m along the aim.
        public static float[] Aim(float[] pos, float[] vel,
            float[] wp, float aiSpeed, bool throat,
            float[] wallDist, float[] wallNormalXyz,
            float stallSeconds)
        {
            float dx = wp[0] - pos[0];
            float dy = wp[1] - pos[1];
            float dz = wp[2] - pos[2];
            float dWp = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dWp < 1e-4f)
            {
                dx = 0f; dy = 0f; dz = 1f; dWp = 1f;
            }
            float inv = 1f / dWp;
            float dirx = dx * inv, diry = dy * inv, dirz = dz * inv;
            float vAlong = vel[0] * dirx + vel[1] * diry + vel[2] * dirz;
            float vpx = vel[0] - dirx * vAlong;
            float vpy = vel[1] - diry * vAlong;
            float vpz = vel[2] - dirz * vAlong;
            float accelMag = aiSpeed * (1.5f - Math.Min(20f, 10f) / 20f);
            float maxSpd = accelMag / 1.5f;
            float vDesMag = throat
                ? Math.Min(10f, Math.Max(4f, dWp * 1.4f))
                : Math.Min(maxSpd, Math.Max(5f, dWp * 1.6f));
            float sx = dirx * vDesMag - (vel[0] * 0.85f + vpx * 1.35f);
            float sy = diry * vDesMag - (vel[1] * 0.85f + vpy * 1.35f);
            float sz = dirz * vDesMag - (vel[2] * 0.85f + vpz * 1.35f);
            float smag = (float)Math.Sqrt(sx * sx + sy * sy + sz * sz);
            float ax, ay, az;
            if (smag > 0.2f)
            {
                ax = sx / smag; ay = sy / smag; az = sz / smag;
            }
            else
            {
                ax = dirx; ay = diry; az = dirz;
            }
            float[] rep = SummedRepulsion(wallDist, wallNormalXyz, 1.3f);
            ax += rep[0]; ay += rep[1]; az += rep[2];
            if (stallSeconds > 1.5f)
                ay += 0.35f; // escape pulse bias (open ray is up
                             // in the proven corner geometry)
            float amag = (float)Math.Sqrt(ax * ax + ay * ay + az * az);
            if (amag < 1e-4f)
            {
                ax = dirx; ay = diry; az = dirz; amag = 1f;
            }
            return new float[]
            {
                pos[0] + ax / amag * 10f,
                pos[1] + ay / amag * 10f,
                pos[2] + az / amag * 10f,
            };
        }

        // Stall policy: 0 = keep flying, 1 = blacklist current
        // edge + replan, 2 = escalate (release to wedge
        // backstop; never stay latched forever).
        public static int StallDecision(float progressAgeSeconds,
            int replansUsed)
        {
            if (progressAgeSeconds <= 2.5f)
                return 0;
            return replansUsed < 3 ? 1 : 2;
        }

        static float Dist(float[] a, int ai, float[] b, int bi)
        {
            float dx = a[ai * 3] - b[bi * 3];
            float dy = a[ai * 3 + 1] - b[bi * 3 + 1];
            float dz = a[ai * 3 + 2] - b[bi * 3 + 2];
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        static float DistPt(float[] p, float[] a, int ai)
        {
            float dx = p[0] - a[ai * 3];
            float dy = p[1] - a[ai * 3 + 1];
            float dz = p[2] - a[ai * 3 + 2];
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }

    internal static class GuidebotBnodeNav
    {
        private const string kTag = "[GuidebotBnodeNav]";
        private const int kMask = ~(1 << 11); // not robot layer

        private static List<Vector3> s_route;
        private static List<string> s_routeKeys;
        private static List<int> s_routeRooms;
        private static List<int> s_routeNodeIdx;
        private static int s_index;
        private static Vector3 s_plannedTarget;
        private static int s_plannedPhase = -1;
        private static int s_planPass = -1;
        private static bool s_noRoute;
        private static bool s_escalated;
        private static float s_nextRetry;
        private static float s_retryBackoff = 1f;
        private static int s_replans;
        private static Vector3 s_lastProgressPos;
        private static float s_lastProgressTime;
        private static Vector3 s_lastDest;
        private static bool s_haveDest;
        private static float s_nextLookahead;
        private static readonly Dictionary<string, float> s_blacklist =
            new Dictionary<string, float>();

        // Bridge cache (per graph instance).
        private static GuidebotBnodes.BNodeGraph s_bridgeGraph;
        private static int[] s_bridgeFrom;
        private static int[] s_bridgeTo;
        private static bool[] s_bridgeClear;
        private static string[] s_nodeKeys; // index -> "room:index"
        private static int[] s_nodeComp; // basin component per node
        private static GuidebotBnodes.BNodeGraph s_compGraph;
        private static bool s_rescueGuard;
        // Dec 28 2026 wave1 hitch fix: cached graph arrays
        // (rebuilt per plan before: dict + 894 nodes +
        // 4456 edges of lookups), plan rate-limit clock,
        // rotating probe-fallback budget.
        private static GuidebotBnodes.BNodeGraph s_arrayGraph;
        private static float[] s_nodeXyz;
        private static int[] s_nodeRooms;
        private static int[] s_edgeFrom, s_edgeTo;
        private static float s_lastPlanAt;
        private static bool s_forceNextPlan = true;
        private static int s_probeRound;

        internal static bool IsNoRoute { get { return s_noRoute; } }
        internal static bool IsEscalated { get { return s_escalated; } }
        internal static int PlanPass { get { return s_planPass; } }
        internal static int RouteCount
        {
            get { return s_route != null ? s_route.Count : 0; }
        }

        // Single-owner gate. L1 canonical pre-key: GoalRouter is
        // inactive and ShouldHandleFindObjective is false, so the
        // hand route / stock GO_TO_KEY stack is untouched. F6
        // "hand" mode: legacy legs own travel again.
        internal static bool OwnsTravel()
        {
            try
            {
                if (!GuidebotGoalRouter.IsActive)
                    return false;
                // Holding/Arrived still counts as owned for the
                // stock-BFS skip; TryDestination itself yields to
                // the router hold aim in those phases.
                if (!GuidebotGoalRouter.ShouldHandleFindObjective())
                    return false;
                D3Sidecar.SidecarData sc = D3Sidecar.Get();
                if (sc != null && sc.GuidebotLegsAbAvailable &&
                    sc.GuidebotLegsMode == "hand")
                    return false;
                return GuidebotBnodes.GetGraph() != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static void Clear(string reason)
        {
            if (s_route != null || s_noRoute || s_escalated)
                Debug.Log(kTag + " clear (" + reason + ")");
            s_route = null;
            s_routeKeys = null;
            s_routeRooms = null;
            s_routeNodeIdx = null;
            s_index = 0;
            s_plannedPhase = -1;
            s_planPass = -1;
            s_noRoute = false;
            s_escalated = false;
            s_nextRetry = 0f;
            s_retryBackoff = 1f;
            s_replans = 0;
            s_haveDest = false;
            s_forceNextPlan = true;
            s_blacklist.Clear();
        }

        // Explicit player command / phase transition: always a
        // fresh plan, never a same-target no-op.
        internal static void ForceReplan(string reason)
        {
            s_route = null;
            s_index = 0;
            s_noRoute = false;
            s_escalated = false;
            s_nextRetry = 0f;
            s_retryBackoff = 1f;
            s_replans = 0;
            s_forceNextPlan = true;
            s_lastProgressTime = (float)GameplayManager.m_game_time;
            Debug.Log(kTag + " force replan (" + reason + ")");
        }

        internal static bool IsProgressingOrHolding()
        {
            if (GuidebotGoalRouter.IsHoldingForPlayer ||
                GuidebotGoalRouter.IsArrived)
                return true;
            if (!GuidebotGoalRouter.IsActive)
                return true;
            float now = (float)GameplayManager.m_game_time;
            return now - s_lastProgressTime <= 5f && !s_escalated;
        }

        static Vector3 DesiredTarget(Robot bot)
        {
            if (GuidebotGoalRouter.IsReturningToPlayer &&
                GameManager.m_player_ship != null)
                return GameManager.m_player_ship.transform.position;
            return GuidebotGoalRouter.ActiveTargetPos;
        }

        static int PhaseKey()
        {
            return (int)GuidebotGoalRouter.Phase;
        }

        // Destination for this tick. True = this navigator owns
        // the destination (including honest NO_ROUTE park).
        internal static bool TryDestination(Robot bot, out Vector3 dest)
        {
            dest = Vector3.zero;
            try
            {
                if (bot == null || !bot.m_is_guide_bot || !OwnsTravel())
                    return false;
                if (GuidebotGoalRouter.IsHoldingForPlayer ||
                    GuidebotGoalRouter.IsArrived)
                    return false;
                float now = (float)GameplayManager.m_game_time;
                Vector3 botPos = bot.transform.position;
                Vector3 target = DesiredTarget(bot);
                int phase = PhaseKey();

                bool needPlan = s_route == null && !s_noRoute;
                if (s_route != null &&
                    (phase != s_plannedPhase ||
                     Vector3.Distance(target, s_plannedTarget) >
                         (GuidebotGoalRouter.IsReturningToPlayer
                             ? 6f : 2f)))
                    needPlan = true;
                if (s_noRoute && now >= s_nextRetry)
                    needPlan = true;
                if (needPlan && !s_escalated &&
                    GuidebotBnodeNavCore.PlanDue(now,
                        s_lastPlanAt, s_forceNextPlan))
                {
                    D3FrameBudget.NoteGuidePlan();
                    Plan(bot, botPos, target, phase, now);
                }

                if (s_noRoute || s_escalated || s_route == null ||
                    s_route.Count == 0)
                {
                    // Honest park: hover, never aim through rock.
                    // The 12 s wedge backstop (StuckReturn, now
                    // mode-independent) teleports to the player.
                    dest = botPos + bot.transform.forward * 0.25f;
                    s_lastDest = dest;
                    s_haveDest = true;
                    return true;
                }

                // Progress / stall tracking.
                if (Vector3.Distance(botPos, s_lastProgressPos) > 1f)
                {
                    s_lastProgressPos = botPos;
                    s_lastProgressTime = now;
                    s_replans = 0;
                }
                float stallAge = now - s_lastProgressTime;
                int decision = GuidebotBnodeNavCore.StallDecision(
                    stallAge, s_replans);
                if (decision == 1)
                {
                    BlacklistCurrentEdge(now);
                    s_replans++;
                    Debug.Log(kTag + " stall replan #" + s_replans +
                        " (no 1 m progress in " +
                        stallAge.ToString("F1") + " s)");
                    s_lastProgressPos = botPos;
                    s_lastProgressTime = now;
                    Plan(bot, botPos, target, phase, now);
                    if (s_route == null || s_route.Count == 0)
                    {
                        dest = botPos + bot.transform.forward * 0.25f;
                        s_lastDest = dest;
                        s_haveDest = true;
                        return true;
                    }
                }
                else if (decision == 2 && !s_escalated)
                {
                    s_escalated = true;
                    Debug.Log(kTag + " ESCALATED: 3 replans failed, " +
                        "releasing to wedge backstop (teleport)");
                }
                if (s_escalated)
                {
                    dest = botPos + bot.transform.forward * 0.25f;
                    s_lastDest = dest;
                    s_haveDest = true;
                    return true;
                }

                // Advance + lookahead (clear casts at 5 Hz).
                int count = s_route.Count;
                float[] routeXyz = new float[count * 3];
                int[] routeRooms = new int[count];
                bool[] throat = new bool[count];
                for (int i = 0; i < count; i++)
                {
                    routeXyz[i * 3] = s_route[i].x;
                    routeXyz[i * 3 + 1] = s_route[i].y;
                    routeXyz[i * 3 + 2] = s_route[i].z;
                    routeRooms[i] = s_routeRooms[i];
                    throat[i] = i > 0 &&
                        s_routeRooms[i] != s_routeRooms[i - 1];
                }
                bool[] lookClear = null;
                if (now >= s_nextLookahead)
                {
                    s_nextLookahead = now + 0.2f;
                    lookClear = new bool[4];
                    for (int j = 1; j <= 4; j++)
                    {
                        int idx = s_index + j;
                        lookClear[j - 1] = idx < count &&
                            IsClear(botPos, s_route[idx], 0.55f);
                    }
                }
                s_index = GuidebotBnodeNavCore.AdvanceIndex(
                    new float[] { botPos.x, botPos.y, botPos.z },
                    routeXyz, routeRooms, throat, s_index, lookClear);
                if (s_index >= count)
                    s_index = count - 1;

                Vector3 wp = s_route[s_index];
                Vector3 vel =
                    Robot_DoPathfindMovement_GuidebotSteering
                        .GetBotVelocity(bot);

                // 14-direction summed wall repulsion probes.
                Vector3[] dirs = ProbeDirs();
                float[] wallDist = new float[dirs.Length];
                float[] wallNormal = new float[dirs.Length * 3];
                for (int i = 0; i < dirs.Length; i++)
                {
                    RaycastHit hit;
                    if (Physics.Raycast(botPos, dirs[i], out hit,
                            1.6f, kMask))
                    {
                        wallDist[i] = hit.distance;
                        wallNormal[i * 3] = hit.normal.x;
                        wallNormal[i * 3 + 1] = hit.normal.y;
                        wallNormal[i * 3 + 2] = hit.normal.z;
                    }
                    else
                    {
                        wallDist[i] = 99f;
                    }
                }

                float[] aim = GuidebotBnodeNavCore.Aim(
                    new float[] { botPos.x, botPos.y, botPos.z },
                    new float[] { vel.x, vel.y, vel.z },
                    new float[] { wp.x, wp.y, wp.z },
                    bot.AI_path_move_speed,
                    throat[s_index], wallDist, wallNormal,
                    stallAge);
                dest = new Vector3(aim[0], aim[1], aim[2]);
                s_lastDest = dest;
                s_haveDest = true;
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " TryDestination failed: " + ex);
                return false;
            }
        }

        internal static bool Reassert(Robot bot)
        {
            try
            {
                if (bot == null || !s_haveDest || !OwnsTravel())
                    return false;
                Robot_DoPathfindMovement_GuidebotSteering
                    .SetDestination(bot, s_lastDest, "bnode-nav");
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static Vector3[] ProbeDirs()
        {
            float d = 0.70710678f;
            return new Vector3[]
            {
                Vector3.right, Vector3.left, Vector3.up,
                Vector3.down, Vector3.forward, Vector3.back,
                new Vector3(d, 0, d), new Vector3(d, 0, -d),
                new Vector3(-d, 0, d), new Vector3(-d, 0, -d),
                new Vector3(d, d, 0), new Vector3(-d, d, 0),
                new Vector3(0, d, d), new Vector3(0, d, -d),
            };
        }

        static bool IsClear(Vector3 from, Vector3 to, float radius)
        {
            try
            {
                Vector3 delta = to - from;
                float dist = delta.magnitude;
                if (dist < 1e-4f)
                    return true;
                RaycastHit hit;
                return !Physics.SphereCast(from, radius,
                    delta / dist, out hit, dist, kMask);
            }
            catch (Exception)
            {
                return false;
            }
        }

        static void BlacklistCurrentEdge(float now)
        {
            if (s_routeNodeIdx == null || s_index <= 0 ||
                s_index >= s_routeNodeIdx.Count)
                return;
            int a = s_routeNodeIdx[s_index - 1];
            int b = s_routeNodeIdx[s_index];
            if (a < 0 || b < 0)
                return;
            s_blacklist[a + ">" + b] = now + 15f;
            s_blacklist[b + ">" + a] = now + 15f;
        }

        static void Plan(Robot bot, Vector3 botPos, Vector3 target,
            int phase, float now)
        {
            GuidebotBnodes.BNodeGraph graph = GuidebotBnodes.GetGraph();
            if (graph == null)
            {
                s_noRoute = true;
                s_nextRetry = now + s_retryBackoff;
                return;
            }
            EnsureBridges(graph);
            s_lastPlanAt = now;
            s_forceNextPlan = false;
            int n = s_nodeKeys.Length;
            if (s_arrayGraph != graph || s_nodeXyz == null)
            {
                Dictionary<string, int> indexOf =
                    new Dictionary<string, int>();
                s_nodeXyz = new float[n * 3];
                s_nodeRooms = new int[n];
                for (int i = 0; i < n; i++)
                {
                    indexOf[s_nodeKeys[i]] = i;
                    Vector3 p = graph.Nodes[s_nodeKeys[i]];
                    s_nodeXyz[i * 3] = p.x;
                    s_nodeXyz[i * 3 + 1] = p.y;
                    s_nodeXyz[i * 3 + 2] = p.z;
                    int room;
                    s_nodeRooms[i] = graph.NodeRooms.TryGetValue(
                        s_nodeKeys[i], out room) ? room : -1;
                }
                List<int> efL = new List<int>();
                List<int> etL = new List<int>();
                foreach (KeyValuePair<string, List<GuidebotBnodes.BNodeEdge>> kv
                         in graph.Edges)
                {
                    int a;
                    if (!indexOf.TryGetValue(kv.Key, out a))
                        continue;
                    foreach (GuidebotBnodes.BNodeEdge e in kv.Value)
                    {
                        int b;
                        if (indexOf.TryGetValue(e.To, out b))
                        {
                            efL.Add(a);
                            etL.Add(b);
                        }
                    }
                }
                s_edgeFrom = efL.ToArray();
                s_edgeTo = etL.ToArray();
                s_arrayGraph = graph;
            }
            float[] nodeXyz = s_nodeXyz;
            int[] nodeRooms = s_nodeRooms;
            int[] ef = s_edgeFrom;
            int[] et = s_edgeTo;

            // Live blockers: dynamic-gating handoffs currently
            // closed (forcefield / locked circular door) + active
            // non-pass-owned forcefields. Pass 1 blocks all;
            // pass 2 allows forcefields (lead to the mouth),
            // still blocks locked doors. Intact glass panes are
            // physical colliders, so entry/goal/direct sphere
            // casts already see them; broken panes are clear.
            List<Vector3> ffBlockers = new List<Vector3>();
            List<Vector3> doorBlockers = new List<Vector3>();
            try
            {
                foreach (GuidebotBnodes.BNodeHandoff h in graph.Handoffs)
                {
                    if (!h.DynamicGating || h.BlockerKind == null)
                        continue;
                    D3Sidecar.NavBlockerRefRecord bref =
                        new D3Sidecar.NavBlockerRefRecord
                        {
                            Kind = h.BlockerKind,
                            Pos = h.BlockerPos,
                        };
                    if (!GuidebotGoalRouter.IsBlockerCurrentlyClosed(bref))
                        continue;
                    if (h.BlockerKind == "circular_door")
                        doorBlockers.Add(h.BlockerPos);
                    else
                        ffBlockers.Add(h.BlockerPos);
                }
                Forcefield[] ffs =
                    UnityEngine.Object.FindObjectsOfType<Forcefield>();
                if (ffs != null)
                    foreach (Forcefield ff in ffs)
                    {
                        if (ff == null || ff.gameObject == null ||
                            !ff.gameObject.activeSelf)
                            continue;
                        if (ForcefieldGates.IsPassOwnedForcefieldAt(
                                ff.transform.position))
                            continue;
                        ffBlockers.Add(ff.transform.position);
                    }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " blocker scan failed: " + ex.Message);
            }

            bool[] blocked1 = new bool[ef.Length];
            bool[] blocked2 = new bool[ef.Length];
            for (int e = 0; e < ef.Length; e++)
            {
                Vector3 a = graph.Nodes[s_nodeKeys[ef[e]]];
                Vector3 b = graph.Nodes[s_nodeKeys[et[e]]];
                bool door = NearSegment(a, b, doorBlockers, 2.0f);
                bool ff = NearSegment(a, b, ffBlockers, 2.0f);
                blocked1[e] = door || ff;
                blocked2[e] = door;
            }

            bool directClear = IsClear(botPos, target, 0.65f) &&
                !NearSegment(botPos, target, doorBlockers, 2.0f) &&
                !NearSegment(botPos, target, ffBlockers, 2.0f);

            bool[] entryClear = ClearNearest(graph, botPos, 0.55f);
            bool[] goalClear = ClearNearest(graph, target, 0.55f);

            // Blacklist (expired entries dropped).
            List<int> bf = new List<int>();
            List<int> bt = new List<int>();
            List<string> expired = new List<string>();
            foreach (KeyValuePair<string, float> kv in s_blacklist)
            {
                if (kv.Value < now)
                {
                    expired.Add(kv.Key);
                    continue;
                }
                string[] parts = kv.Key.Split('>');
                bf.Add(int.Parse(parts[0]));
                bt.Add(int.Parse(parts[1]));
            }
            foreach (string k in expired)
                s_blacklist.Remove(k);

            int[] plan = GuidebotBnodeNavCore.Plan(
                nodeXyz, nodeRooms, ef, et,
                new float[] { botPos.x, botPos.y, botPos.z },
                new float[] { target.x, target.y, target.z },
                directClear, entryClear, goalClear,
                blocked1, blocked2,
                s_bridgeFrom, s_bridgeTo, s_bridgeClear,
                bf.ToArray(), bt.ToArray());

            // Entry fallback: +5 m lift, then plan from there
            // (D3 local join; never a no-clearance join).
            Vector3 liftPrefix = Vector3.zero;
            bool hasLift = false;
            if (plan == null)
            {
                Vector3 lift = botPos + Vector3.up * 5f;
                if (IsClear(botPos, lift, 0.55f))
                {
                    bool[] liftEntry = ClearNearest(graph, lift, 0.55f);
                    plan = GuidebotBnodeNavCore.Plan(
                        nodeXyz, nodeRooms, ef, et,
                        new float[] { lift.x, lift.y, lift.z },
                        new float[] { target.x, target.y, target.z },
                        false, liftEntry, goalClear,
                        blocked1, blocked2,
                        s_bridgeFrom, s_bridgeTo, s_bridgeClear,
                        bf.ToArray(), bt.ToArray());
                    if (plan != null)
                    {
                        liftPrefix = lift;
                        hasLift = true;
                    }
                }
            }

            // Probe-offset entry join (Dec 23 2026 L4 goal 1,
            // Jason flight): bot grazing city clutter had
            // ZERO sphere-clear entry anchors among the 32
            // nearest nodes (main-component node 6.4 m away),
            // and the +5 m lift was blocked too -- 22
            // NO_ROUTE lines, parked beside Jason. D3 local
            // join steps aside first: try offset probes
            // (26 dirs x 4/8/12 m), each sphere-clear from
            // the bot, plan from the probe, prefix the route
            // with the probe waypoint. Never through a wall.
            Vector3 probePrefix = Vector3.zero;
            bool hasProbe = false;
            if (plan == null && !hasLift)
            {
                // Wave1 probe budget: one distance ring
                // per plan (was 3 rings x 26 dirs, each a
                // ClearNearest + full Plan -- the hitch).
                // Rings rotate across NO_ROUTE retries
                // (backoff 1-8 s), so coverage is kept.
                float[] probeRings = new float[] { 4f, 8f, 12f };
                float probeDist =
                    probeRings[s_probeRound % probeRings.Length];
                s_probeRound++;
                {
                    if (plan != null)
                        probeDist = -1f;
                    else
                    foreach (Vector3 dir in ProbeDirs26())
                    {
                        Vector3 probe = botPos +
                            dir * probeDist;
                        if (!IsClear(botPos, probe, 0.55f))
                            continue;
                        bool[] probeEntry = ClearNearest(
                            graph, probe, 0.55f, 16);
                        bool anyEntry = false;
                        foreach (bool c in probeEntry)
                            if (c) { anyEntry = true; break; }
                        if (!anyEntry)
                            continue;
                        plan = GuidebotBnodeNavCore.Plan(
                            nodeXyz, nodeRooms,
                            ef, et,
                            new float[] { probe.x, probe.y,
                                probe.z },
                            new float[] { target.x, target.y,
                                target.z },
                            false, probeEntry, goalClear,
                            blocked1, blocked2,
                            s_bridgeFrom, s_bridgeTo,
                            s_bridgeClear,
                            bf.ToArray(), bt.ToArray());
                        if (plan != null)
                        {
                            probePrefix = probe;
                            hasProbe = true;
                            Debug.Log(kTag +
                                " probe-offset join via " +
                                probe + " (" +
                                probeDist.ToString("F0") +
                                " m) after direct+lift " +
                                "NO_ROUTE");
                            break;
                        }
                    }
                }
            }

            // Component-aware basin handling (Dec 23 2026
            // L4): entry anchors only in a component that
            // cannot reach the goal component = enclosed
            // basin (car roads). Leading to the objective:
            // rescue-teleport to the nearest goal-component
            // node and replan (the wedge backstop teleports
            // INTO the basin beside the player, which is how
            // Jason's bot got stranded). Returning to a
            // player inside a basin: partial route to the
            // bot-component node nearest the player and wait
            // at the basin edge -- never teleport in.
            if (plan == null && !s_rescueGuard)
            {
                int[] comp = EnsureComponents(graph,
                    ef, et);
                int goalComp = -1;
                float goalBest = float.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    float d = Vector3.Distance(target,
                        graph.Nodes[s_nodeKeys[i]]);
                    if (goalClear[i] && d < goalBest)
                    {
                        goalBest = d;
                        goalComp = comp[i];
                    }
                }
                if (goalComp < 0)
                {
                    goalBest = float.MaxValue;
                    for (int i = 0; i < n; i++)
                    {
                        float d = Vector3.Distance(target,
                            graph.Nodes[s_nodeKeys[i]]);
                        if (d < goalBest)
                        {
                            goalBest = d;
                            goalComp = comp[i];
                        }
                    }
                }
                bool entryInGoal = false;
                bool anyEntry2 = false;
                int entryComp = -1;
                for (int i = 0; i < n; i++)
                    if (entryClear[i])
                    {
                        anyEntry2 = true;
                        entryComp = comp[i];
                        if (comp[i] == goalComp)
                            entryInGoal = true;
                    }
                if (anyEntry2 && !entryInGoal && goalComp >= 0)
                {
                    if (GuidebotGoalRouter
                            .IsReturningToPlayer)
                    {
                        int edgeNode = -1;
                        float edgeBest = float.MaxValue;
                        for (int i = 0; i < n; i++)
                        {
                            if (comp[i] != entryComp)
                                continue;
                            float d = Vector3.Distance(
                                target,
                                graph.Nodes[s_nodeKeys[i]]);
                            if (d < edgeBest)
                            {
                                edgeBest = d;
                                edgeNode = i;
                            }
                        }
                        if (edgeNode >= 0)
                        {
                            Vector3 edgePos =
                                graph.Nodes[s_nodeKeys[edgeNode]];
                            bool[] edgeGoal = new bool[n];
                            edgeGoal[edgeNode] = true;
                            plan = GuidebotBnodeNavCore.Plan(
                                nodeXyz, nodeRooms,
                                ef, et,
                                new float[] { botPos.x,
                                    botPos.y, botPos.z },
                                new float[] { edgePos.x,
                                    edgePos.y, edgePos.z },
                                false, entryClear, edgeGoal,
                                blocked1, blocked2,
                                s_bridgeFrom, s_bridgeTo,
                                s_bridgeClear,
                                bf.ToArray(), bt.ToArray());
                            if (plan != null)
                            {
                                target = edgePos;
                                Debug.Log(kTag +
                                    " PARTIAL basin-edge " +
                                    "route: player in " +
                                    "enclosed component " +
                                    goalComp + ", waiting " +
                                    "at " +
                                    s_nodeKeys[edgeNode] +
                                    " " + edgePos);
                            }
                        }
                    }
                    else
                    {
                        int rescueNode = -1;
                        float rescueBest = float.MaxValue;
                        for (int i = 0; i < n; i++)
                        {
                            if (comp[i] != goalComp)
                                continue;
                            float d = Vector3.Distance(
                                botPos,
                                graph.Nodes[s_nodeKeys[i]]);
                            if (d < rescueBest)
                            {
                                rescueBest = d;
                                rescueNode = i;
                            }
                        }
                        if (rescueNode >= 0 &&
                            RescueTeleport(bot,
                                graph.Nodes[
                                    s_nodeKeys[rescueNode]]))
                        {
                            Debug.Log(kTag +
                                " RESCUE bot stranded in " +
                                "enclosed component " +
                                entryComp + "; teleported " +
                                "to goal-component node " +
                                s_nodeKeys[rescueNode] +
                                " (" +
                                rescueBest.ToString("F0") +
                                " m)");
                            s_rescueGuard = true;
                            try
                            {
                                Plan(bot,
                                    bot.transform.position,
                                    target, phase, now);
                            }
                            finally
                            {
                                s_rescueGuard = false;
                            }
                            return;
                        }
                    }
                }
            }

            s_plannedTarget = target;
            s_plannedPhase = phase;
            if (plan == null)
            {
                s_route = null;
                s_noRoute = true;
                s_planPass = -1;
                s_nextRetry = now + s_retryBackoff;
                s_retryBackoff = Math.Min(s_retryBackoff * 2f, 8f);
                if (s_retryBackoff <= 1f)
                {
                    try
                    {
                        GameplayManager.AddHUDMessage(
                            "GUIDEBOT: NO ROUTE - RE-COMMAND OR COME CLOSER",
                            -1, true);
                    }
                    catch (Exception) { }
                }
                Debug.Log(kTag + " NO_ROUTE bot=" + botPos +
                    " target=" + target + " phase=" + phase +
                    " retry in " + s_retryBackoff.ToString("F0") +
                    " s (honest park, no through-wall aim)");
                return;
            }

            s_noRoute = false;
            s_retryBackoff = 1f;
            s_planPass = plan[0];
            s_route = new List<Vector3>();
            s_routeKeys = new List<string>();
            s_routeRooms = new List<int>();
            s_routeNodeIdx = new List<int>();
            if (hasLift)
            {
                s_route.Add(liftPrefix);
                s_routeKeys.Add("lift");
                s_routeRooms.Add(-1);
                s_routeNodeIdx.Add(-1);
            }
            if (hasProbe)
            {
                s_route.Add(probePrefix);
                s_routeKeys.Add("probe");
                s_routeRooms.Add(-1);
                s_routeNodeIdx.Add(-1);
            }
            float routeLen = 0f;
            Vector3 prevPt = botPos;
            for (int i = 1; i < plan.Length; i++)
            {
                int idx = plan[i];
                Vector3 p = graph.Nodes[s_nodeKeys[idx]];
                routeLen += Vector3.Distance(prevPt, p);
                prevPt = p;
                s_route.Add(p);
                s_routeKeys.Add(s_nodeKeys[idx]);
                s_routeRooms.Add(nodeRooms[idx]);
                s_routeNodeIdx.Add(idx);
            }
            routeLen += Vector3.Distance(prevPt, target);
            s_route.Add(target);
            s_routeKeys.Add("target");
            s_routeRooms.Add(s_routeRooms.Count > 0
                ? s_routeRooms[s_routeRooms.Count - 1] : -1);
            s_routeNodeIdx.Add(-1);
            s_index = 0;
            s_lastProgressPos = botPos;
            s_lastProgressTime = now;
            Debug.Log(kTag + " PLAN pass=" + s_planPass + " wps=" +
                s_route.Count + " len=" + routeLen.ToString("F0") +
                " m phase=" + phase + " first=" +
                (s_routeKeys.Count > 0 ? s_routeKeys[0] : "?") +
                " last=" + (s_routeKeys.Count > 1
                    ? s_routeKeys[s_routeKeys.Count - 2] : "direct"));
        }

        static bool[] ClearNearest(GuidebotBnodes.BNodeGraph graph,
            Vector3 from, float radius)
        {
            return ClearNearest(graph, from, radius, 32);
        }

        static bool[] ClearNearest(GuidebotBnodes.BNodeGraph graph,
            Vector3 from, float radius, int takeMax)
        {
            int n = s_nodeKeys.Length;
            bool[] clear = new bool[n];
            List<KeyValuePair<float, int>> cand =
                new List<KeyValuePair<float, int>>();
            for (int i = 0; i < n; i++)
            {
                float d = Vector3.Distance(from,
                    graph.Nodes[s_nodeKeys[i]]);
                cand.Add(new KeyValuePair<float, int>(d, i));
            }
            cand.Sort(delegate (KeyValuePair<float, int> a,
                KeyValuePair<float, int> b)
            {
                return a.Key.CompareTo(b.Key);
            });
            int take = Math.Min(takeMax, cand.Count);
            for (int k = 0; k < take; k++)
            {
                int i = cand[k].Value;
                clear[i] = IsClear(from, graph.Nodes[s_nodeKeys[i]],
                    radius);
            }
            return clear;
        }

        static bool NearSegment(Vector3 a, Vector3 b,
            List<Vector3> points, float radius)
        {
            if (points == null || points.Count == 0)
                return false;
            Vector3 ab = b - a;
            float len2 = ab.sqrMagnitude;
            foreach (Vector3 p in points)
            {
                float t = len2 < 1e-6f ? 0f
                    : Mathf.Clamp01(Vector3.Dot(p - a, ab) / len2);
                Vector3 q = a + ab * t;
                if (Vector3.Distance(p, q) < radius)
                    return true;
            }
            return false;
        }

        static Vector3[] ProbeDirs26()
        {
            var dirs = new List<Vector3>();
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                    {
                        if (x == 0 && y == 0 && z == 0)
                            continue;
                        dirs.Add(new Vector3(x, y, z)
                            .normalized);
                    }
            return dirs.ToArray();
        }

        static int[] EnsureComponents(
            GuidebotBnodes.BNodeGraph graph,
            int[] edgeFrom, int[] edgeTo)
        {
            if (s_compGraph == graph && s_nodeComp != null &&
                s_nodeComp.Length == s_nodeKeys.Length)
                return s_nodeComp;
            s_nodeComp = GuidebotBnodeNavCore.Components(
                s_nodeKeys.Length, edgeFrom, edgeTo,
                s_bridgeFrom, s_bridgeTo, s_bridgeClear);
            s_compGraph = graph;
            var sizes = new Dictionary<int, int>();
            foreach (int c in s_nodeComp)
            {
                int v;
                sizes.TryGetValue(c, out v);
                sizes[c] = v + 1;
            }
            Debug.Log(kTag + " components: " + sizes.Count +
                " basin(s) over " + s_nodeKeys.Length +
                " nodes");
            return s_nodeComp;
        }

        // Basin rescue teleport, StuckReturn pattern:
        // validate containing segment, move, zero velocity,
        // force segment update, appear cue. Never respawn.
        static bool RescueTeleport(Robot bot, Vector3 pos)
        {
            try
            {
                int seg = GameManager.m_level_data
                    .FindSegmentContainingWorldPosition(pos, -1);
                if (seg == -1)
                {
                    Debug.Log(kTag + " rescue aborted: no " +
                        "containing segment at " + pos);
                    return false;
                }
                bot.transform.position = pos;
                Rigidbody rb =
                    bot.gameObject.GetComponent<Rigidbody>();
                if (rb != null)
                    rb.velocity = Vector3.zero;
                MovingObject mo =
                    bot.gameObject.GetMovingObject();
                if (mo != null)
                    mo.UpdateCurrSegment();
                try
                {
                    ParticleManager.psm[0].StartParticle(66,
                        pos, bot.transform.rotation,
                        bot.transform);
                    SFXCueManager.PlayCue2D(
                        SFXCue.guidebot_response_appear);
                }
                catch (Exception) { }
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " rescue failed: " +
                    ex.Message);
                return false;
            }
        }

        // Load-time <2 m inter-room portal bridges, sphere-clear
        // verified (E1). Computed once per graph.
        static void EnsureBridges(GuidebotBnodes.BNodeGraph graph)
        {
            if (s_bridgeGraph == graph && s_nodeKeys != null)
                return;
            List<string> keys = new List<string>(graph.Nodes.Keys);
            keys.Sort();
            s_nodeKeys = keys.ToArray();
            List<int> bf = new List<int>();
            List<int> bt = new List<int>();
            List<bool> bc = new List<bool>();
            for (int i = 0; i < keys.Count; i++)
            {
                Vector3 a = graph.Nodes[keys[i]];
                int roomA;
                graph.NodeRooms.TryGetValue(keys[i], out roomA);
                for (int j = i + 1; j < keys.Count; j++)
                {
                    int roomB;
                    graph.NodeRooms.TryGetValue(keys[j], out roomB);
                    if (roomA == roomB)
                        continue;
                    Vector3 b = graph.Nodes[keys[j]];
                    if (Vector3.Distance(a, b) > 2.0f)
                        continue;
                    bf.Add(i);
                    bt.Add(j);
                    bc.Add(IsClear(a, b, 0.50f));
                }
            }
            s_bridgeFrom = bf.ToArray();
            s_bridgeTo = bt.ToArray();
            s_bridgeClear = bc.ToArray();
            s_bridgeGraph = graph;
            int clearCount = 0;
            foreach (bool c in bc)
                if (c) clearCount++;
            Debug.Log(kTag + " bridges: " + bc.Count +
                " inter-room <2 m pairs, " + clearCount +
                " sphere-clear (nodes=" + keys.Count + ")");
        }
    }
}
