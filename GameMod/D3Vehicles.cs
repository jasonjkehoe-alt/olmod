// D3Vehicles.cs -- Dec 24 2026 L4 comb: D3 vehicle matcens
// (subway trains, street cars) ON by default per Jason
// Dec 24 "Turn trains on for now. I want to see them work."
// Switch: olmodsettings.json "d3_trains" (default ON) or
// env D3_TRAINS=0 to turn off. Logged at StartLevel.
//
// Model: sidecar vehicles[] (spawner matcens, real .oof
// graft via D3Graft) + paths[] (D3 PATH chunk). Dallas
// scripts drive the puzzle: matcen_create -> ghost spawned
// train + save_handle; level timer (difficulty delay) ->
// unghost, clipboard teleport to template pose,
// ai_follow_path_simple; EVT_AIN_GOALCOMPLETE -> delete;
// matcen disable after spawn. Cars: ai_goto_object on
// matcen_create, delete on goal_uid 6, respawn while
// matcen enabled (max_alive 1).
//
// Movement: kinematic rail-lock, accel to D3 max speed
// (train 140 m/s), plane-crossing node advance (no sphere
// waypoint miss at 140 m/s), orient to velocity. Lethal
// contact for DestroyOnContact trains: player + robots
// die on contact, GuideBot explicitly exempt (D3 Obj_Kill).
// Cars non-lethal, destructible HP from generic page
// (named earmark: no damage consumer yet, bump only).

using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Overload;
using UnityEngine;

namespace GameMod
{
    internal static class D3Vehicles
    {
        internal const string kTag = "[D3Vehicles]";

        internal class PathDef
        {
            public string Name;
            public int Flags;
            public Vector3[] Nodes;
        }

        internal class ProdDef
        {
            public string Name;
            public string Model;
            public float Speed;
            public float Accel;
            public bool Lethal;
            public float Hp;
            public Vector3 Dims;
        }

        internal class Spawner
        {
            public string Name;
            public Vector3 Pos;
            public float PreprodS;
            public float PostprodS;
            public int MaxAlive;
            public bool SpawnRandom;
            public List<ProdDef> Prods = new List<ProdDef>();
            public bool Enabled = true;
            public float NextSpawnAt;
            public int Alive;
            public int SpawnedTotal;
        }

        internal class Vehicle
        {
            public GameObject Root;
            public string ProdName;
            public string SpawnerName;
            public ProdDef Prod;
            public bool Ghosted;
            public bool Deleted;
            public int SavedSlot = -1;
            // Path following
            public PathDef Path;
            public int NodeIndex;
            public int Gid = -1;
            public float SpeedNow;
            public bool Following;
            public Vector3 GotoTarget;
            public bool HasGoto;
            public int GotoGid = -1;
            public bool GoalFired;
        }

        private static readonly Dictionary<string, PathDef>
            s_paths = new Dictionary<string, PathDef>();
        private static readonly List<Spawner> s_spawners =
            new List<Spawner>();
        private static readonly List<Vehicle> s_vehicles =
            new List<Vehicle>();
        private static readonly Dictionary<string, Vector3>
            s_templates = new Dictionary<string, Vector3>();
        private static GameObject s_driver;
        private static System.Random s_rng =
            new System.Random(12345);

        // Switch: default ON. olmodsettings.json
        // "d3_trains": false, or env D3_TRAINS=0, turns off.
        internal static bool TrainsEnabled()
        {
            try
            {
                string env = Environment.GetEnvironmentVariable(
                    "D3_TRAINS");
                if (env == "0" ||
                    string.Equals(env, "false",
                        StringComparison.OrdinalIgnoreCase))
                    return false;
                if (Config.Settings != null)
                {
                    JToken t = Config.Settings["d3_trains"];
                    if (t != null &&
                        t.Type == JTokenType.Boolean &&
                        !(bool)t)
                        return false;
                }
            }
            catch (Exception) { }
            return true;
        }

        private static Vector3 JPos(JToken t)
        {
            var a = t as JArray;
            if (a == null || a.Count < 3) return Vector3.zero;
            return new Vector3((float)a[0], (float)a[1],
                (float)a[2]);
        }

        internal static void StartLevel()
        {
            s_paths.Clear();
            s_spawners.Clear();
            s_vehicles.Clear();
            s_templates.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            bool enabled = TrainsEnabled();
            Debug.Log(kTag + " d3_trains switch " +
                (enabled ? "ON (default)" : "OFF") + ".");
            if (!enabled) return;
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.Root == null) return;
                var paths = data.Root["paths"] as JArray;
                if (paths != null)
                    foreach (JObject p in paths)
                    {
                        var nodes = p["nodes"] as JArray;
                        if (nodes == null) continue;
                        var def = new PathDef
                        {
                            Name = (string)p["name"],
                            Flags = p["flags"] != null
                                ? (int)p["flags"] : 0,
                            Nodes = new Vector3[nodes.Count],
                        };
                        for (int i = 0; i < nodes.Count; i++)
                            def.Nodes[i] = JPos(
                                ((JObject)nodes[i])["pos"]);
                        if (def.Name != null)
                            s_paths[def.Name] = def;
                    }
                var vehicles = data.Root["vehicles"] as JArray;
                if (vehicles == null || vehicles.Count == 0)
                    return;
                foreach (JObject v in vehicles)
                {
                    if (v["consumer_active"] == null ||
                        !(bool)v["consumer_active"])
                    {
                        Debug.Log(kTag + " vehicle matcen " +
                            (string)v["name"] + " inactive: " +
                            (string)v["inactive_reason"]);
                        continue;
                    }
                    var sp = new Spawner
                    {
                        Name = (string)v["name"],
                        Pos = JPos(v["pos"]),
                        PreprodS = v["preprod_s"] != null
                            ? (float)v["preprod_s"] : 0f,
                        PostprodS = v["postprod_s"] != null
                            ? (float)v["postprod_s"] : 0f,
                        MaxAlive = v["max_alive"] != null
                            ? (int)v["max_alive"] : -1,
                        SpawnRandom = v["spawn_random"] != null &&
                            (bool)v["spawn_random"],
                        NextSpawnAt = Time.time +
                            (v["preprod_s"] != null
                                ? (float)v["preprod_s"] : 0f),
                    };
                    var prods = v["prods"] as JArray;
                    if (prods != null)
                        foreach (JObject pr in prods)
                        {
                            if (pr["graft_model"] == null ||
                                !(bool)pr["graft_model"])
                                continue;
                            sp.Prods.Add(new ProdDef
                            {
                                Name = (string)pr["name"],
                                Model = (string)pr["model"],
                                Speed = pr["speed_m_s"] != null
                                    ? (float)pr["speed_m_s"] : 0f,
                                Accel = pr["accel_m_s2"] != null
                                    ? (float)pr["accel_m_s2"] : 0f,
                                Lethal = pr["lethal_contact"] !=
                                    null &&
                                    (bool)pr["lethal_contact"],
                                Hp = pr["hp"] != null
                                    ? (float)pr["hp"] : 0f,
                                Dims = JPos(pr["dims_m"]),
                            });
                        }
                    if (sp.Prods.Count > 0)
                        s_spawners.Add(sp);
                }
                // Templates: placed vehicle objects (Train1-4)
                // from objects[] -- ghosted by Dallas at
                // level start, clipboard source pose.
                var objects = data.Root["objects"] as JArray;
                if (objects != null)
                    foreach (JObject o in objects)
                    {
                        string gname = (string)o["gname"];
                        string name = (string)o["name"];
                        if (name == null || gname == null)
                            continue;
                        foreach (Spawner sp in s_spawners)
                            foreach (ProdDef pr in sp.Prods)
                                if (pr.Name == gname)
                                    s_templates[name] =
                                        JPos(o["pos"]);
                    }
                if (s_spawners.Count == 0) return;
                s_driver = new GameObject("D3VehicleDriver");
                s_driver.AddComponent<D3VehicleDriver>();
                Debug.Log(kTag + " spawners " + s_spawners.Count +
                    " paths " + s_paths.Count + " templates " +
                    s_templates.Count + " (trains ON).");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " StartLevel failed " +
                    "(fail open): " + ex);
            }
        }

        internal static void Tick()
        {
            float now = Time.time;
            foreach (Spawner sp in s_spawners)
            {
                if (!sp.Enabled) continue;
                if (sp.MaxAlive > 0 && sp.Alive >= sp.MaxAlive)
                    continue;
                if (now < sp.NextSpawnAt) continue;
                Spawn(sp);
                sp.NextSpawnAt = now + Math.Max(0.1f,
                    sp.PostprodS);
            }
            for (int i = s_vehicles.Count - 1; i >= 0; i--)
            {
                Vehicle v = s_vehicles[i];
                if (v.Deleted || v.Root == null)
                {
                    s_vehicles.RemoveAt(i);
                    continue;
                }
                TickVehicle(v, Time.deltaTime);
            }
        }

        private static void Spawn(Spawner sp)
        {
            ProdDef prod = sp.Prods[0];
            if (sp.SpawnRandom && sp.Prods.Count > 1)
                prod = sp.Prods[s_rng.Next(sp.Prods.Count)];
            GameObject root = D3Graft.Build(prod.Model,
                "D3Vehicle_" + prod.Name + "_" +
                sp.SpawnedTotal);
            if (root == null)
            {
                sp.Enabled = false;
                Debug.Log(kTag + " spawn " + sp.Name +
                    " model " + prod.Model +
                    " missing; spawner disabled (earmark).");
                return;
            }
            root.transform.position = sp.Pos;
            var v = new Vehicle
            {
                Root = root,
                ProdName = prod.Name,
                SpawnerName = sp.Name,
                Prod = prod,
            };
            s_vehicles.Add(v);
            sp.Alive++;
            sp.SpawnedTotal++;
            Debug.Log(kTag + " spawned " + prod.Name + " from " +
                sp.Name + " at " + sp.Pos + " alive " +
                sp.Alive + ".");
            // Dallas EVT_MATCEN_CREATE: ghost + save_handle
            // (trains) / ai_goto_object (cars) fire here.
            ScriptState.OnMatcenSpawn(sp.Pos, sp.Pos);
        }

        private static void TickVehicle(Vehicle v, float dt)
        {
            if (v.Ghosted || dt <= 0f) return;
            Vector3 target;
            int gid;
            if (v.Following && v.Path != null &&
                v.NodeIndex < v.Path.Nodes.Length)
            {
                target = v.Path.Nodes[v.NodeIndex];
                gid = v.Gid;
            }
            else if (v.HasGoto)
            {
                target = v.GotoTarget;
                gid = v.GotoGid;
            }
            else return;
            Vector3 pos = v.Root.transform.position;
            Vector3 to = target - pos;
            float dist = to.magnitude;
            float accel = v.Prod.Accel > 0f
                ? v.Prod.Accel : 100f;
            v.SpeedNow = Math.Min(v.Prod.Speed,
                v.SpeedNow + accel * dt);
            float step = v.SpeedNow * dt;
            if (dist <= Math.Max(step, 0.5f))
            {
                // Plane-crossing arrival: snap through node.
                v.Root.transform.position = target;
                if (v.Following && v.Path != null)
                {
                    v.NodeIndex++;
                    if (v.NodeIndex < v.Path.Nodes.Length)
                        return;
                    v.Following = false;
                }
                else v.HasGoto = false;
                if (!v.GoalFired)
                {
                    v.GoalFired = true;
                    Debug.Log(kTag + " " + v.ProdName +
                        " goal complete gid " + gid +
                        " at " + target + ".");
                    ScriptState.OnGoalComplete(gid, v);
                }
                return;
            }
            Vector3 dir = to / dist;
            v.Root.transform.position = pos + dir * step;
            // Orient velocity: model forward is +Z local
            // (train nose +Z, car headlights +Z... car
            // glow at -Z rear; verified in render proof).
            if (dir.sqrMagnitude > 0.001f)
                v.Root.transform.rotation =
                    Quaternion.LookRotation(dir, Vector3.up);
            if (v.Prod.Lethal)
                LethalContact(v);
        }

        // DestroyOnContact: player + robots die, GuideBot
        // exempt (D3 Obj_Kill). Box test in vehicle local
        // space (dims from .oof bbox).
        private static void LethalContact(Vehicle v)
        {
            Vector3 half = v.Prod.Dims * 0.5f;
            if (half.sqrMagnitude < 0.01f) return;
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship != null && InsideBox(v,
                        ship.transform.position, half, 1.0f))
                {
                    Debug.Log(kTag + " train lethal contact " +
                        "PLAYER at " +
                        ship.transform.position + ".");
                    KillPlayer(ship);
                }
                foreach (Robot bot in
                         UnityEngine.Object
                             .FindObjectsOfType<Robot>())
                {
                    if (bot == null) continue;
                    if (bot == Robot.m_guidebot) continue;
                    if (InsideBox(v, bot.transform.position,
                            half, 1.0f))
                    {
                        Debug.Log(kTag + " train lethal " +
                            "contact robot " + bot.name +
                            " (GuideBot exempt).");
                        bot.m_hp = Math.Min(bot.m_hp, 0f);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " lethal contact failed: " +
                    ex.Message);
            }
        }

        private static bool InsideBox(Vehicle v, Vector3 world,
            Vector3 half, float pad)
        {
            Vector3 local = v.Root.transform
                .InverseTransformPoint(world);
            return Math.Abs(local.x) <= half.x + pad &&
                   Math.Abs(local.y) <= half.y + pad &&
                   Math.Abs(local.z) <= half.z + pad;
        }

        private static void KillPlayer(PlayerShip ship)
        {
            // Stock damage path: massive damage through
            // ApplyDamage if present, else hp field.
            try
            {
                var m = ship.GetType().GetMethod("ApplyDamage");
                if (m != null)
                {
                    var ps = m.GetParameters();
                    if (ps.Length == 1)
                    {
                        object di = Activator.CreateInstance(
                            ps[0].ParameterType);
                        var f = ps[0].ParameterType
                            .GetField("damage");
                        if (f != null)
                            f.SetValue(di, 100000f);
                        m.Invoke(ship, new[] { di });
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " KillPlayer ApplyDamage " +
                    "failed: " + ex.Message);
            }
            try
            {
                var hp = ship.GetType().GetField("m_hp");
                if (hp != null) hp.SetValue(ship, 0f);
            }
            catch (Exception) { }
        }

        // ---- ScriptState hooks ----
        internal static Vehicle BySlot(int slot)
        {
            foreach (Vehicle v in s_vehicles)
                if (!v.Deleted && v.SavedSlot == slot)
                    return v;
            return null;
        }

        internal static Vehicle NearestVehicle(Vector3 pos,
            float radius)
        {
            Vehicle best = null;
            float bestD = radius;
            foreach (Vehicle v in s_vehicles)
            {
                if (v.Deleted || v.Root == null) continue;
                float d = Vector3.Distance(
                    v.Root.transform.position, pos);
                if (d < bestD) { bestD = d; best = v; }
            }
            return best;
        }

        internal static bool BindSavedSlot(int slot,
            Vector3 eventPos, bool hasEventPos)
        {
            if (!hasEventPos) return false;
            Vehicle v = NearestVehicle(eventPos, 10f);
            if (v == null) return false;
            v.SavedSlot = slot;
            Debug.Log(kTag + " saved_handle slot " + slot +
                " = " + v.ProdName + " from " +
                v.SpawnerName + ".");
            return true;
        }

        internal static bool SetGhost(string targetName,
            int slot, Vector3 effPos, bool hasEffPos,
            bool ghosted)
        {
            // Template ghost: no scene object (never built);
            // record only.
            if (targetName != null &&
                s_templates.ContainsKey(targetName))
            {
                Debug.Log(kTag + " template " + targetName +
                    " ghost=" + ghosted +
                    " (pose clipboard source).");
                return true;
            }
            Vehicle v = slot >= 0 ? BySlot(slot) : null;
            if (v == null && hasEffPos)
                v = NearestVehicle(effPos, 10f);
            if (v == null) return false;
            v.Ghosted = ghosted;
            if (v.Root != null)
                v.Root.SetActive(!ghosted);
            Debug.Log(kTag + " " + v.ProdName + " ghost=" +
                ghosted + ".");
            return true;
        }

        internal static bool ClipboardStore(string targetName,
            Vector3 targetPos, out Vector3 pos)
        {
            pos = targetPos;
            if (targetName != null &&
                s_templates.TryGetValue(targetName, out pos))
                return true;
            return false;
        }

        internal static bool ClipboardMove(int slot,
            Vector3 clipboardPos)
        {
            Vehicle v = BySlot(slot);
            if (v == null || v.Root == null) return false;
            v.Root.transform.position = clipboardPos;
            v.SpeedNow = 0f;
            Debug.Log(kTag + " clipboard_move " + v.ProdName +
                " -> " + clipboardPos + ".");
            return true;
        }

        internal static bool FollowPath(int slot,
            string pathName, int gid)
        {
            Vehicle v = BySlot(slot);
            PathDef path;
            if (v == null || pathName == null ||
                !s_paths.TryGetValue(pathName, out path))
            {
                Debug.Log(kTag + " ai_follow_path_simple " +
                    "slot " + slot + " path " + pathName +
                    " UNBOUND (vehicle/path missing).");
                return false;
            }
            v.Path = path;
            v.NodeIndex = 0;
            v.Gid = gid;
            v.Following = true;
            v.GoalFired = false;
            v.Ghosted = false;
            if (v.Root != null) v.Root.SetActive(true);
            Debug.Log(kTag + " " + v.ProdName +
                " following path " + pathName + " gid " +
                gid + " nodes " + path.Nodes.Length +
                " speed " + v.Prod.Speed + " m/s.");
            return true;
        }

        internal static bool GotoObject(Vector3 eventPos,
            Vector3 targetPos, int gid)
        {
            Vehicle v = NearestVehicle(eventPos, 10f);
            if (v == null) return false;
            v.GotoTarget = targetPos;
            v.HasGoto = true;
            v.GotoGid = gid;
            v.GoalFired = false;
            Debug.Log(kTag + " " + v.ProdName +
                " goto object " + targetPos + " gid " + gid +
                ".");
            return true;
        }

        internal static bool DeleteVehicle(Vehicle v)
        {
            if (v == null || v.Deleted) return false;
            v.Deleted = true;
            foreach (Spawner sp in s_spawners)
                if (sp.Name == v.SpawnerName && sp.Alive > 0)
                    sp.Alive--;
            if (v.Root != null)
                UnityEngine.Object.Destroy(v.Root);
            Debug.Log(kTag + " deleted " + v.ProdName +
                " from " + v.SpawnerName + ".");
            return true;
        }

        internal static bool SetMatcenEnabled(string name,
            bool enabled)
        {
            foreach (Spawner sp in s_spawners)
                if (sp.Name == name)
                {
                    sp.Enabled = enabled;
                    if (enabled)
                        sp.NextSpawnAt = Math.Min(
                            sp.NextSpawnAt,
                            Time.time + sp.PreprodS);
                    Debug.Log(kTag + " matcen " + name +
                        " enabled=" + enabled + ".");
                    return true;
                }
            return false;
        }

        internal static int VehicleCount
        {
            get { return s_vehicles.Count; }
        }
        internal static int SpawnerCount
        {
            get { return s_spawners.Count; }
        }
    }

    public class D3VehicleDriver : MonoBehaviour
    {
        void Update()
        {
            D3Vehicles.Tick();
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(GameplayManager),
        "StartLevel")]
    [HarmonyLib.HarmonyPriority(
        LevelLifecycle.PrioStartLevelCircularDoor + 1)]
    public static class D3VehiclesStartLevelPatch
    {
        static void Postfix()
        {
            D3Vehicles.StartLevel();
        }
    }
}
