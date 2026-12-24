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
            public float TimeS; // D3 prod time (FSM)
            public int Max; // per-prod max, -1 = none
            public int Priority;
        }

        internal class TemplateDef
        {
            public string Name;
            public string Gname;
            public Vector3 Pos;
            public Quaternion Rot;
            public bool HasRot;
        }

        // D3 matcen FSM (matcen.cpp): NOTPROD waits until
        // cached_prod_time (compute + prod_time), PREPROD
        // waits preprod, spawn, POSTPROD waits postprod,
        // Finish recomputes. ACTIVE (2) / DISABLED (1) are
        // separate status bits: aMatcenSetState drives
        // ACTIVE, aMatcenSetEnableState drives DISABLED.
        // Train headway with script disable-at-spawn /
        // enable-at-launch(delay): max(3.5, delay+1.5) s.
        internal enum MatcenPhase
        { NotProd = 0, PreProd = 1, PostProd = 2 }
        internal class Spawner
        {
            public string Name;
            public Vector3 Pos;
            public float PreprodS;
            public float PostprodS;
            public int MaxAlive;
            public int MaxProd = -1;
            public bool SpawnRandom;
            public List<ProdDef> Prods = new List<ProdDef>();
            public bool Active;
            public bool Disabled;
            public int Status;
            public int ControlType;
            public MatcenPhase Phase = MatcenPhase.NotProd;
            public float CachedProdAt;
            public float PhaseUntil;
            public int Alive;
            public int SpawnedTotal;
            public int ProdCursor;
            public bool LeakLogged;
            public bool Enabled
            {
                get { return Active && !Disabled; }
            }
        }
        // Pure FSM headway (verifier): spawn-to-spawn when
        // disabled at spawn and re-enabled delay s later.
        internal static float HeadwayS(float prodS,
            float preS, float postS, float delayS)
        {
            float floor = postS + prodS + preS;
            return Math.Max(floor, delayS + preS);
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
        private static readonly Dictionary<string,
            TemplateDef> s_templates =
            new Dictionary<string, TemplateDef>();
        // Saved-handle identity (Dec 24 trains): slot ->
        // vehicle, assignment REPLACES (Dallas variable).
        // Old first-match scan returned train #1 forever:
        // yo-yo teleport, 0 goal-complete, unbounded leak.
        private static readonly Dictionary<int, Vehicle>
            s_slots = new Dictionary<int, Vehicle>();
        private static readonly Dictionary<int, string>
            s_slotTemplates = new Dictionary<int, string>();
        // Recorded script state before StartLevel binding.
        private static readonly Dictionary<string, bool>
            s_recordedActive = new Dictionary<string, bool>();
        private static readonly Dictionary<string, bool>
            s_recordedDisabled =
                new Dictionary<string, bool>();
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
            s_slots.Clear();
            s_slotTemplates.Clear();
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
                    bool hasStatus = v["status"] != null;
                    int status = hasStatus
                        ? (int)v["status"] : 2;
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
                        MaxProd = v["max_prod"] != null
                            ? (int)v["max_prod"] : -1,
                        SpawnRandom = v["spawn_random"] != null &&
                            (bool)v["spawn_random"],
                        Status = status,
                        ControlType =
                            v["control_type"] != null
                                ? (int)v["control_type"] : 0,
                        // Old sidecars (no status): active
                        // as before. New: D3 bits; Dallas
                        // level-start script activates.
                        Active = (status & 2) != 0,
                        Disabled = (status & 1) != 0,
                        Phase = MatcenPhase.NotProd,
                        CachedProdAt = Time.time,
                    };
                    bool rec;
                    if (sp.Name != null &&
                        s_recordedActive.TryGetValue(
                            sp.Name, out rec))
                        sp.Active = rec;
                    if (sp.Name != null &&
                        s_recordedDisabled.TryGetValue(
                            sp.Name, out rec))
                        sp.Disabled = rec;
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
                                TimeS = pr["time_s"] != null
                                    ? (float)pr["time_s"] : 0f,
                                Max = pr["max"] != null
                                    ? (int)pr["max"] : -1,
                                Priority =
                                    pr["priority"] != null
                                        ? (int)pr["priority"]
                                        : 0,
                            });
                        }
                    if (sp.Prods.Count > 0)
                        s_spawners.Add(sp);
                }
                // Templates: placed vehicle objects (Train1-4,
                // otype 16) from templates[] (converter raw
                // OBJS scan, Dec 24) with objects[] fallback.
                // Ghosted by Dallas at level start, clipboard
                // source pose incl. rotation.
                var templates = data.Root["templates"]
                    as JArray;
                if (templates != null)
                    foreach (JObject o in templates)
                    {
                        string name = (string)o["name"];
                        if (name == null) continue;
                        var td = new TemplateDef
                        {
                            Name = name,
                            Gname = (string)o["gname"],
                            Pos = JPos(o["pos"]),
                        };
                        var rot = o["rotation"] as JArray;
                        if (rot != null && rot.Count >= 11)
                        {
                            var r = new Vector3((float)rot[0],
                                (float)rot[1], (float)rot[2]);
                            var u = new Vector3((float)rot[4],
                                (float)rot[5], (float)rot[6]);
                            var f = new Vector3((float)rot[8],
                                (float)rot[9], (float)rot[10]);
                            if (f.sqrMagnitude > 0.25f &&
                                u.sqrMagnitude > 0.25f)
                            {
                                td.Rot = Quaternion
                                    .LookRotation(
                                        f.normalized,
                                        u.normalized);
                                td.HasRot = true;
                            }
                        }
                        s_templates[name] = td;
                    }
                var objects = data.Root["objects"] as JArray;
                if (objects != null)
                    foreach (JObject o in objects)
                    {
                        string gname = (string)o["gname"];
                        string name = (string)o["name"];
                        if (name == null || gname == null ||
                            s_templates.ContainsKey(name))
                            continue;
                        foreach (Spawner sp in s_spawners)
                            foreach (ProdDef pr in sp.Prods)
                                if (pr.Name == gname)
                                    s_templates[name] =
                                        new TemplateDef
                                        {
                                            Name = name,
                                            Gname = gname,
                                            Pos = JPos(o["pos"]),
                                        };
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
                TickSpawner(sp, now);
            // Leak guard: alive beyond in-flight bound is
            // loud, never silent accumulation.
            foreach (Spawner sp in s_spawners)
                if (!sp.LeakLogged && sp.Alive > 12 &&
                    (sp.MaxAlive <= 0 || sp.Alive >
                        sp.MaxAlive))
                {
                    sp.LeakLogged = true;
                    Debug.Log(kTag + " LEAK GUARD " + sp.Name +
                        " alive=" + sp.Alive +
                        " max_alive=" + sp.MaxAlive +
                        " spawned=" + sp.SpawnedTotal +
                        " (goal/delete chain broken?)");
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

        private static ProdDef ChooseProd(Spawner sp)
        {
            if (sp.Prods.Count == 0) return null;
            if (!sp.SpawnRandom)
            {
                ProdDef p = sp.Prods[sp.ProdCursor %
                    sp.Prods.Count];
                sp.ProdCursor++;
                return p;
            }
            float total = 0f;
            foreach (ProdDef p in sp.Prods)
                total += Math.Max(0, p.Priority);
            if (total <= 0f)
                return sp.Prods[s_rng.Next(sp.Prods.Count)];
            float roll = (float)s_rng.NextDouble() * total;
            foreach (ProdDef p in sp.Prods)
            {
                roll -= Math.Max(0, p.Priority);
                if (roll <= 0f) return p;
            }
            return sp.Prods[sp.Prods.Count - 1];
        }

        private static void TickSpawner(Spawner sp, float now)
        {
            if (sp.Prods.Count == 0) return;
            if (sp.MaxProd > 0 &&
                sp.SpawnedTotal >= sp.MaxProd) return;
            switch (sp.Phase)
            {
                case MatcenPhase.NotProd:
                    if (!sp.Enabled) return;
                    if (now < sp.CachedProdAt) return;
                    if (sp.MaxAlive > 0 &&
                        sp.Alive >= sp.MaxAlive) return;
                    sp.Phase = MatcenPhase.PreProd;
                    sp.PhaseUntil = now + sp.PreprodS;
                    break;
                case MatcenPhase.PreProd:
                    if (!sp.Enabled) return;
                    if (now < sp.PhaseUntil) return;
                    if (sp.MaxAlive > 0 &&
                        sp.Alive >= sp.MaxAlive) return;
                    Spawn(sp);
                    sp.Phase = MatcenPhase.PostProd;
                    sp.PhaseUntil = now + sp.PostprodS;
                    break;
                case MatcenPhase.PostProd:
                    if (now < sp.PhaseUntil) return;
                    // Finish: recompute cached prod time
                    // from the next prod's time.
                    float prodS = sp.Prods[0].TimeS;
                    sp.CachedProdAt = now + prodS;
                    sp.Phase = MatcenPhase.NotProd;
                    break;
            }
        }

        private static void Spawn(Spawner sp)
        {
            ProdDef prod = ChooseProd(sp);
            if (prod == null) return;
            GameObject root = D3Graft.Build(prod.Model,
                "D3Vehicle_" + prod.Name + "_" +
                sp.SpawnedTotal);
            if (root == null)
            {
                sp.Active = false;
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
            ScriptState.OnMatcenSpawn(sp.Pos, sp.Pos, v);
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
                float remainder = Math.Max(0f, step - dist);
                v.Root.transform.position = target;
                if (v.Following && v.Path != null)
                {
                    v.NodeIndex++;
                    if (v.NodeIndex < v.Path.Nodes.Length)
                    {
                        // Carry overshoot into next segment
                        // (no snap judder at 140 m/s).
                        Vector3 next = v.Path.Nodes[
                            v.NodeIndex];
                        Vector3 nd = next - target;
                        if (nd.sqrMagnitude > 0.001f &&
                            remainder > 0f)
                            v.Root.transform.position =
                                target + nd.normalized *
                                Math.Min(remainder,
                                    nd.magnitude);
                        if (v.Prod.Lethal)
                            LethalContact(v);
                        return;
                    }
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
            Vehicle v;
            if (s_slots.TryGetValue(slot, out v) &&
                v != null && !v.Deleted)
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
            Vehicle vehicle)
        {
            if (vehicle == null || vehicle.Deleted)
                return false;
            Vehicle old;
            if (s_slots.TryGetValue(slot, out old) &&
                old != null && old != vehicle &&
                old.SavedSlot == slot)
                old.SavedSlot = -1;
            s_slots[slot] = vehicle;
            s_slotTemplates.Remove(slot);
            vehicle.SavedSlot = slot;
            Debug.Log(kTag + " saved_handle slot " + slot +
                " = " + vehicle.ProdName + " from " +
                vehicle.SpawnerName + ".");
            return true;
        }

        internal static bool BindSavedSlot(int slot,
            Vector3 eventPos, bool hasEventPos)
        {
            if (!hasEventPos) return false;
            Vehicle v = NearestVehicle(eventPos, 10f);
            if (v == null) return false;
            return BindSavedSlot(slot, v);
        }

        // aObjSaveHandle(qObjSavedHandle(src), dst) alias
        // (train shaker ring slots 4-13, L3 aliases).
        internal static bool CopySavedSlot(int src, int dst)
        {
            Vehicle v = BySlot(src);
            if (v != null)
                return BindSavedSlot(dst, v);
            string tmpl;
            if (s_slotTemplates.TryGetValue(src, out tmpl))
            {
                s_slotTemplates[dst] = tmpl;
                s_slots.Remove(dst);
                return true;
            }
            return false;
        }

        internal static bool BindSavedSlotTemplate(int slot,
            string templateName)
        {
            if (templateName == null ||
                !s_templates.ContainsKey(templateName))
                return false;
            s_slotTemplates[slot] = templateName;
            Vehicle old;
            if (s_slots.TryGetValue(slot, out old) &&
                old != null && old.SavedSlot == slot)
                old.SavedSlot = -1;
            s_slots.Remove(slot);
            return true;
        }

        internal static bool IsTemplate(string name)
        {
            return name != null &&
                s_templates.ContainsKey(name);
        }

        internal static bool SetGhost(string targetName,
            int slot, Vector3 effPos, bool hasEffPos,
            bool ghosted)
        {
            return SetGhost(targetName, slot, effPos,
                hasEffPos, ghosted, null);
        }

        internal static bool SetGhost(string targetName,
            int slot, Vector3 effPos, bool hasEffPos,
            bool ghosted, Vehicle eventVehicle)
        {
            // Template ghost: no scene object (never built);
            // record only. A retry must never land on a
            // spawned vehicle by proximity (Dec 24 Bug C).
            string tmplName = targetName;
            if (tmplName == null && slot >= 0)
                s_slotTemplates.TryGetValue(slot,
                    out tmplName);
            if (tmplName != null &&
                s_templates.ContainsKey(tmplName))
            {
                Debug.Log(kTag + " template " + tmplName +
                    " ghost=" + ghosted +
                    " (pose clipboard source).");
                return true;
            }
            Vehicle v = eventVehicle != null &&
                !eventVehicle.Deleted ? eventVehicle
                : slot >= 0 ? BySlot(slot) : null;
            if (v == null && targetName == null &&
                hasEffPos)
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
            Quaternion rot; bool hasRot;
            return ClipboardStore(targetName, targetPos,
                out pos, out rot, out hasRot);
        }

        internal static bool ClipboardStore(string targetName,
            Vector3 targetPos, out Vector3 pos,
            out Quaternion rot, out bool hasRot)
        {
            pos = targetPos;
            rot = Quaternion.identity;
            hasRot = false;
            TemplateDef td;
            if (targetName != null &&
                s_templates.TryGetValue(targetName, out td))
            {
                pos = td.Pos;
                rot = td.Rot;
                hasRot = td.HasRot;
                return true;
            }
            return false;
        }

        internal static bool ClipboardMove(int slot,
            Vector3 clipboardPos)
        {
            return ClipboardMove(slot, clipboardPos,
                Quaternion.identity, false);
        }

        internal static bool ClipboardMove(int slot,
            Vector3 clipboardPos, Quaternion rot,
            bool hasRot)
        {
            Vehicle v = BySlot(slot);
            if (v == null || v.Root == null) return false;
            v.Root.transform.position = clipboardPos;
            if (hasRot)
                v.Root.transform.rotation = rot;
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

        internal static Vector3[] PathNodes(string pathName)
        {
            PathDef path;
            if (pathName != null &&
                s_paths.TryGetValue(pathName, out path))
                return path.Nodes;
            return null;
        }

        internal static bool GotoObject(Vector3 eventPos,
            Vector3 targetPos, int gid)
        {
            return GotoObject(NearestVehicle(eventPos, 10f),
                targetPos, gid);
        }

        internal static bool GotoObject(Vehicle v,
            Vector3 targetPos, int gid)
        {
            if (v == null || v.Deleted) return false;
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
            var deadSlots = new List<int>();
            foreach (KeyValuePair<int, Vehicle> kv in s_slots)
                if (kv.Value == v) deadSlots.Add(kv.Key);
            foreach (int slot in deadSlots)
                s_slots.Remove(slot);
            v.SavedSlot = -1;
            foreach (Spawner sp in s_spawners)
                if (sp.Name == v.SpawnerName && sp.Alive > 0)
                    sp.Alive--;
            if (v.Root != null)
                UnityEngine.Object.Destroy(v.Root);
            Debug.Log(kTag + " deleted " + v.ProdName +
                " from " + v.SpawnerName + ".");
            return true;
        }

        // aMatcenSetState -> ACTIVE bit.
        internal static bool SetMatcenActive(string name,
            bool active)
        {
            if (name != null)
                s_recordedActive[name] = active;
            foreach (Spawner sp in s_spawners)
                if (sp.Name == name)
                {
                    sp.Active = active;
                    Debug.Log(kTag + " matcen " + name +
                        " active=" + active + ".");
                    return true;
                }
            return false;
        }

        // aMatcenSetEnableState -> DISABLED bit
        // (value true = enabled = not disabled).
        internal static bool SetMatcenEnabled(string name,
            bool enabled)
        {
            if (name != null)
                s_recordedDisabled[name] = !enabled;
            foreach (Spawner sp in s_spawners)
                if (sp.Name == name)
                {
                    sp.Disabled = !enabled;
                    Debug.Log(kTag + " matcen " + name +
                        " enabled=" + enabled + ".");
                    return true;
                }
            return false;
        }

        internal static bool IsVehicleMatcen(string name)
        {
            foreach (Spawner sp in s_spawners)
                if (sp.Name == name) return true;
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
