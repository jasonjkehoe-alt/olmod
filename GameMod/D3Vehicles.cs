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
            public Quaternion[] Rots;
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

        // Pure: a vehicle prod with no D3 speed is a
        // stationary dispenser product (TNT crate), solid
        // + shootable; moving prods (train/cars) keep the
        // rail/contact model, no collider (Dec 30 Wave B).
        internal static bool IsStationarySolid(
            float speedMps, float hp)
        {
            return speedMps <= 0f && hp > 0f;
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
        // FPS slice A (Dec 27 2026, ranked 3):
        // LethalContact ran FindObjectsOfType<Robot>()
        // every Update per lethal vehicle (L4: 2-3 scene
        // scans/frame + 1,527 contact logs for a bot
        // already at hp 0). Robot list is now cached
        // (refresh 1/s, shared across vehicles), dead/
        // dying bots are skipped before the box test,
        // far bots are sphere-rejected before the
        // inverse-transform, and contact logs are once
        // per bot per 10 s (player 1/s). A bot spawned
        // inside the box joins within the 1 s refresh.
        private static Robot[] s_lethalRobots;
        private static float s_lethalRobotsAt = -100f;
        private static readonly Dictionary<int, float>
            s_lethalLoggedAt = new Dictionary<int, float>();
        private static float s_lethalPlayerLoggedAt = -100f;
        private static float s_lethalFailLoggedAt = -100f;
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
            s_restoreDone = false;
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
                            Rots = new Quaternion[nodes.Count],
                        };
                        for (int i = 0; i < nodes.Count; i++)
                        {
                            JObject node =
                                (JObject)nodes[i];
                            def.Nodes[i] = JPos(
                                node["pos"]);
                            def.Rots[i] = NodeRotation(
                                node);
                        }
                        if (def.Name != null)
                            s_paths[def.Name] = def;
                    }
                var vehicles = data.Root["vehicles"] as JArray;
                if (vehicles == null || vehicles.Count == 0)
                    return;
                foreach (JObject v in vehicles)
                {
                    // Dec 26 fixall slice B: owner-attributed
                    // makers (Chemical -> VatChain) are
                    // consumer_active but not ours to spawn.
                    string vOwner =
                        (string)v["consumer_owner"];
                    if (!string.IsNullOrEmpty(vOwner) &&
                        vOwner != "vehicles")
                    {
                        Debug.Log(kTag + " vehicle matcen " +
                            (string)v["name"] + " owned by " +
                            vOwner + "; spawner skipped.");
                        continue;
                    }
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
                    // Root destroyed outside DeleteVehicle
                    // (shot TNT crate): free the spawner
                    // alive slot exactly once. DeleteVehicle
                    // already decremented + set Deleted, so
                    // only the Root-null path decrements.
                    if (!v.Deleted)
                        foreach (Spawner sp in s_spawners)
                            if (sp.Name == v.SpawnerName &&
                                sp.Alive > 0)
                                sp.Alive--;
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
            if (IsStationarySolid(prod.Speed, prod.Hp))
            {
                // Stationary dispenser product (TNT crate):
                // solid + shootable at D3 generic hp, stock
                // destroyable-prop pattern (layer 18 +
                // kinematic rigidbody, D3Reactors slice).
                // Death destroys the root; Tick reaps it and
                // frees the matcen alive slot for the next
                // dispense.
                root.layer = 18;
                Rigidbody rb = root.AddComponent<Rigidbody>();
                rb.isKinematic = true;
                rb.useGravity = false;
                BoxCollider col =
                    root.AddComponent<BoxCollider>();
                col.size = new Vector3(
                    Math.Max(0.5f, prod.Dims.x),
                    Math.Max(0.5f, prod.Dims.y),
                    Math.Max(0.5f, prod.Dims.z));
                col.center = new Vector3(0f,
                    col.size.y * 0.25f, 0f);
                Destroyable dest =
                    root.AddComponent<Destroyable>();
                dest.m_explode_type =
                    Destroyable.ExplodeType.NONE;
                dest.m_hp_starting = prod.Hp;
                dest.m_hp = prod.Hp;
                dest.m_alive = true;
                dest.m_special_index = -1;
            }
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

        // DestroyOnContact: player + robots die,
        // GuideBot exempt (D3 Obj_Kill). Box test in
        // vehicle local space (dims from .oof bbox).
        private static Robot[] LethalRobots()
        {
            float now = Time.time;
            if (s_lethalRobots == null ||
                now - s_lethalRobotsAt >= 1f)
            {
                s_lethalRobotsAt = now;
                s_lethalRobots = UnityEngine.Object
                    .FindObjectsOfType<Robot>();
                if (s_lethalLoggedAt.Count > 256)
                    s_lethalLoggedAt.Clear();
            }
            return s_lethalRobots;
        }

        // Pure (offline-verifier driven): sphere reject
        // radius for the lethal box + pad.
        internal static float LethalRejectRadius(
            Vector3 half, float pad)
        {
            return half.magnitude + pad;
        }

        private static void LethalContact(Vehicle v)
        {
            Vector3 half = v.Prod.Dims * 0.5f;
            if (half.sqrMagnitude < 0.01f) return;
            try
            {
                Vector3 vpos = v.Root.transform.position;
                float reject = LethalRejectRadius(half, 1.0f);
                float rejectSq = reject * reject;
                Matrix4x4 inv = v.Root.transform
                    .worldToLocalMatrix;
                PlayerShip ship = GameManager.m_player_ship;
                if (ship != null &&
                    (ship.transform.position - vpos)
                        .sqrMagnitude <= rejectSq &&
                    InsideBox(inv,
                        ship.transform.position, half, 1.0f))
                {
                    if (Time.time -
                            s_lethalPlayerLoggedAt >= 1f)
                    {
                        s_lethalPlayerLoggedAt = Time.time;
                        Debug.Log(kTag +
                            " train lethal contact " +
                            "PLAYER at " +
                            ship.transform.position + ".");
                    }
                    KillPlayer(ship);
                }
                Robot[] robots = LethalRobots();
                if (robots == null) return;
                for (int i = 0; i < robots.Length; i++)
                {
                    Robot bot = robots[i];
                    if (bot == null) continue;
                    if (bot == Robot.m_guidebot) continue;
                    // Dead/dying: already killed (the
                    // 1,527-line L4 log class). Skip
                    // before any transform work.
                    if (bot.m_hp <= 0f || bot.m_dying)
                        continue;
                    Vector3 bpos = bot.transform.position;
                    if ((bpos - vpos).sqrMagnitude >
                            rejectSq)
                        continue;
                    if (InsideBox(inv, bpos, half, 1.0f))
                    {
                        int id = bot.GetInstanceID();
                        float loggedAt;
                        if (!s_lethalLoggedAt
                                .TryGetValue(id,
                                    out loggedAt) ||
                            Time.time - loggedAt >= 10f)
                        {
                            s_lethalLoggedAt[id] =
                                Time.time;
                            Debug.Log(kTag +
                                " train lethal " +
                                "contact robot " +
                                bot.name +
                                " (GuideBot exempt).");
                        }
                        bot.m_hp = Math.Min(bot.m_hp, 0f);
                    }
                }
            }
            catch (Exception ex)
            {
                if (Time.time - s_lethalFailLoggedAt >= 10f)
                {
                    s_lethalFailLoggedAt = Time.time;
                    Debug.Log(kTag +
                        " lethal contact failed: " +
                        ex.Message);
                }
            }
        }

        private static bool InsideBox(Matrix4x4 inv,
            Vector3 world, Vector3 half, float pad)
        {
            Vector3 local = inv.MultiplyPoint3x4(world);
            return Math.Abs(local.x) <= half.x + pad &&
                   Math.Abs(local.y) <= half.y + pad &&
                   Math.Abs(local.z) <= half.z + pad;
        }

        // KillPlayer reflection lookups cached (was
        // GetMethod/GetField per contact frame).
        private static System.Reflection.MethodInfo
            s_applyDamage;
        private static bool s_applyDamageChecked;
        private static System.Reflection.FieldInfo
            s_shipHpField;
        private static bool s_shipHpChecked;

        private static void KillPlayer(PlayerShip ship)
        {
            // Stock damage path: massive damage through
            // ApplyDamage if present, else hp field.
            try
            {
                if (!s_applyDamageChecked)
                {
                    s_applyDamageChecked = true;
                    s_applyDamage =
                        ship.GetType()
                            .GetMethod("ApplyDamage");
                    if (s_applyDamage != null &&
                        s_applyDamage.GetParameters()
                            .Length != 1)
                        s_applyDamage = null;
                }
                if (s_applyDamage != null)
                {
                    var ps = s_applyDamage.GetParameters();
                    object di = Activator.CreateInstance(
                        ps[0].ParameterType);
                    var f = ps[0].ParameterType
                        .GetField("damage");
                    if (f != null)
                        f.SetValue(di, 100000f);
                    s_applyDamage.Invoke(ship,
                        new[] { di });
                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " KillPlayer ApplyDamage " +
                    "failed: " + ex.Message);
            }
            try
            {
                if (!s_shipHpChecked)
                {
                    s_shipHpChecked = true;
                    s_shipHpField =
                        ship.GetType().GetField("m_hp");
                }
                if (s_shipHpField != null)
                    s_shipHpField.SetValue(ship, 0f);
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

        // Wave E: D3 path node orientation (fvec/uvec
        // in sidecar paths[]) for rail actor rotation
        // (tug speed/rotation D3-true). Identity when
        // the node carries no orientation.
        internal static Quaternion[] PathRotations(
            string pathName)
        {
            PathDef path;
            if (pathName != null &&
                s_paths.TryGetValue(pathName, out path))
                return path.Rots;
            return null;
        }

        internal static Quaternion NodeRotation(
            JObject node)
        {
            try
            {
                Vector3 f = JPos(node["fvec"]);
                Vector3 u = JPos(node["uvec"]);
                if (f.sqrMagnitude < 0.001f)
                    return Quaternion.identity;
                if (u.sqrMagnitude < 0.001f)
                    u = Vector3.up;
                return Quaternion.LookRotation(
                    f.normalized, u.normalized);
            }
            catch (Exception)
            {
                return Quaternion.identity;
            }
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

        // ---- Dec 26 S2 vehicles/spawners persistence ----
        // Additive D3State "vehicles" section {v:1};
        // schema stays 2, old DLLs ignore the unknown
        // key (GateLoad reads named keys only). Times
        // relative, identities by spawner/prod/path
        // name + slot, never instanceID. Missing
        // section = legacy heal (Slice-0 backfill).
        private static bool s_restoreDone;
        internal static void ClearRecordedStates()
        {
            if (s_recordedActive.Count > 0 ||
                s_recordedDisabled.Count > 0)
                Debug.Log(kTag + " recorded matcen states" +
                    " cleared (active=" +
                    s_recordedActive.Count + " disabled=" +
                    s_recordedDisabled.Count +
                    ") at level start.");
            s_recordedActive.Clear();
            s_recordedDisabled.Clear();
        }
        internal static bool SlotIsTemplate(int slot)
        {
            return s_slotTemplates.ContainsKey(slot);
        }
        // Pure (verifier): phase index clamp.
        internal static int VehicleRestorePhase(int phase)
        {
            if (phase < 0) return 0;
            if (phase > 2) return 2;
            return phase;
        }
        // Pure (verifier): relative remain clamp (a
        // saved remain can never exceed a sane FSM
        // window; negative = due now).
        internal static float VehicleRemainS(float rem)
        {
            if (float.IsNaN(rem) || rem < 0f) return 0f;
            return Math.Min(rem, 3600f);
        }
        // Pure (verifier): slot binding index valid.
        internal static bool VehicleSlotBindingValid(
            int liveIndex, int liveCount)
        {
            return liveIndex >= 0 &&
                   liveIndex < liveCount;
        }
        // Pure (verifier): alive truth is the rebuilt
        // live count, never the saved counter alone.
        internal static int SpawnerAliveReconcile(
            int savedAlive, int liveCount)
        {
            return liveCount >= 0 ? liveCount
                                  : Math.Max(0, savedAlive);
        }

        internal static JObject SnapshotJson()
        {
            if (s_spawners.Count == 0) return null;
            float now = Time.time;
            var o = new JObject();
            o["v"] = 1;
            var spawners = new JArray();
            foreach (Spawner sp in s_spawners)
            {
                var e = new JObject();
                e["name"] = sp.Name;
                e["active"] = sp.Active;
                e["disabled"] = sp.Disabled;
                e["phase"] = (int)sp.Phase;
                e["phase_rem_s"] = VehicleRemainS(
                    sp.PhaseUntil - now);
                e["prod_rem_s"] = VehicleRemainS(
                    sp.CachedProdAt - now);
                e["alive"] = sp.Alive;
                e["spawned_total"] = sp.SpawnedTotal;
                e["cursor"] = sp.ProdCursor;
                spawners.Add(e);
            }
            o["spawners"] = spawners;
            var live = new JArray();
            var liveIndex = new Dictionary<Vehicle, int>();
            foreach (Vehicle v in s_vehicles)
            {
                if (v.Deleted || v.Root == null) continue;
                liveIndex[v] = live.Count;
                Vector3 pos = v.Root.transform.position;
                Quaternion rot = v.Root.transform.rotation;
                var e = new JObject();
                e["prod"] = v.ProdName;
                e["spawner"] = v.SpawnerName;
                e["pos"] = new JArray(pos.x, pos.y, pos.z);
                e["rot"] = new JArray(rot.x, rot.y, rot.z,
                    rot.w);
                e["ghosted"] = v.Ghosted;
                e["slot"] = v.SavedSlot;
                e["path"] = v.Path != null
                    ? v.Path.Name : null;
                e["node"] = v.NodeIndex;
                e["gid"] = v.Gid;
                e["speed"] = v.SpeedNow;
                e["following"] = v.Following;
                e["goto"] = v.HasGoto
                    ? (JToken)new JArray(v.GotoTarget.x,
                        v.GotoTarget.y, v.GotoTarget.z)
                    : null;
                e["goto_gid"] = v.GotoGid;
                e["goal_fired"] = v.GoalFired;
                live.Add(e);
            }
            o["live"] = live;
            var slots = new JArray();
            foreach (KeyValuePair<int, Vehicle> kv in
                     s_slots)
            {
                int idx;
                if (kv.Value == null ||
                    !liveIndex.TryGetValue(kv.Value,
                        out idx))
                    continue;
                var e = new JObject();
                e["slot"] = kv.Key;
                e["live_index"] = idx;
                slots.Add(e);
            }
            o["slots"] = slots;
            var tmpls = new JArray();
            foreach (KeyValuePair<int, string> kv in
                     s_slotTemplates)
            {
                var e = new JObject();
                e["slot"] = kv.Key;
                e["name"] = kv.Value;
                tmpls.Add(e);
            }
            o["slot_templates"] = tmpls;
            return o;
        }

        // Returns true when a vehicles section was
        // present and applied (exact state; caller
        // skips legacy backfill). Idempotent per level
        // instance: RestoreStateJson runs at StartLevel
        // and again at CompleteGameLoad.
        internal static bool RestoreJson(JObject o)
        {
            if (o == null) return false;
            if (s_restoreDone)
            {
                Debug.Log(kTag + " [D3Reconcile] vehicles" +
                    " restore already applied this level;" +
                    " second call skipped (idempotent).");
                return true;
            }
            if (s_spawners.Count == 0)
            {
                Debug.Log(kTag + " [D3Reconcile] vehicles" +
                    " section present but no spawners" +
                    " bound; degraded, legacy heal stands.");
                return false;
            }
            s_restoreDone = true;
            float now = Time.time;
            int restored = 0, degraded = 0;
            try
            {
                var spawners = o["spawners"] as JArray;
                if (spawners != null)
                    foreach (JToken tok in spawners)
                    {
                        JObject e = tok as JObject;
                        if (e == null) continue;
                        string name = (string)e["name"];
                        Spawner sp = null;
                        foreach (Spawner cand in s_spawners)
                            if (cand.Name == name)
                                sp = cand;
                        if (sp == null)
                        {
                            degraded++;
                            continue;
                        }
                        sp.Active = e["active"] != null &&
                            e["active"].Value<bool>();
                        sp.Disabled =
                            e["disabled"] != null &&
                            e["disabled"].Value<bool>();
                        sp.Phase = (MatcenPhase)
                            VehicleRestorePhase(
                                e["phase"] == null ? 0
                                    : e["phase"]
                                        .Value<int>());
                        sp.PhaseUntil = now + VehicleRemainS(
                            e["phase_rem_s"] == null ? 0f
                                : e["phase_rem_s"]
                                    .Value<float>());
                        sp.CachedProdAt = now +
                            VehicleRemainS(
                                e["prod_rem_s"] == null
                                    ? 0f
                                    : e["prod_rem_s"]
                                        .Value<float>());
                        sp.SpawnedTotal =
                            e["spawned_total"] == null ? 0
                                : e["spawned_total"]
                                    .Value<int>();
                        sp.ProdCursor =
                            e["cursor"] == null ? 0
                                : e["cursor"].Value<int>();
                        if (sp.Name != null)
                        {
                            s_recordedActive[sp.Name] =
                                sp.Active;
                            s_recordedDisabled[sp.Name] =
                                sp.Disabled;
                        }
                        restored++;
                    }
                // Live vehicles rebuild (ghosted slot
                // trains + following trains + cars).
                var rebuilt = new List<Vehicle>();
                var live = o["live"] as JArray;
                if (live != null)
                    foreach (JToken tok in live)
                    {
                        JObject e = tok as JObject;
                        if (e == null)
                        {
                            rebuilt.Add(null);
                            degraded++;
                            continue;
                        }
                        string prodName =
                            (string)e["prod"];
                        string spawnerName =
                            (string)e["spawner"];
                        Spawner sp = null;
                        ProdDef prod = null;
                        foreach (Spawner cand in s_spawners)
                        {
                            if (cand.Name != spawnerName)
                                continue;
                            sp = cand;
                            foreach (ProdDef pr in
                                     cand.Prods)
                                if (pr.Name == prodName)
                                    prod = pr;
                        }
                        if (sp == null || prod == null)
                        {
                            rebuilt.Add(null);
                            degraded++;
                            Debug.Log(kTag + " vehicle" +
                                " restore degraded: prod " +
                                prodName + " spawner " +
                                spawnerName +
                                " unresolved; skipped.");
                            continue;
                        }
                        GameObject root = D3Graft.Build(
                            prod.Model,
                            "D3Vehicle_" + prod.Name +
                            "_restored" + rebuilt.Count);
                        if (root == null)
                        {
                            rebuilt.Add(null);
                            degraded++;
                            continue;
                        }
                        root.transform.position =
                            JPos(e["pos"]);
                        var rotArr = e["rot"] as JArray;
                        if (rotArr != null &&
                            rotArr.Count >= 4)
                            root.transform.rotation =
                                new Quaternion(
                                    rotArr[0].Value<float>(),
                                    rotArr[1].Value<float>(),
                                    rotArr[2].Value<float>(),
                                    rotArr[3].Value<float>());
                        var v = new Vehicle
                        {
                            Root = root,
                            ProdName = prod.Name,
                            SpawnerName = sp.Name,
                            Prod = prod,
                            Ghosted = e["ghosted"] != null &&
                                e["ghosted"].Value<bool>(),
                            SavedSlot =
                                e["slot"] == null ? -1
                                    : e["slot"].Value<int>(),
                            NodeIndex =
                                e["node"] == null ? 0
                                    : e["node"].Value<int>(),
                            Gid = e["gid"] == null ? -1
                                : e["gid"].Value<int>(),
                            SpeedNow =
                                e["speed"] == null ? 0f
                                    : e["speed"]
                                        .Value<float>(),
                            Following =
                                e["following"] != null &&
                                e["following"]
                                    .Value<bool>(),
                            GotoGid =
                                e["goto_gid"] == null ? -1
                                    : e["goto_gid"]
                                        .Value<int>(),
                            GoalFired =
                                e["goal_fired"] != null &&
                                e["goal_fired"]
                                    .Value<bool>(),
                        };
                        string pathName =
                            (string)e["path"];
                        PathDef path;
                        if (pathName != null &&
                            s_paths.TryGetValue(pathName,
                                out path))
                        {
                            v.Path = path;
                            if (v.NodeIndex < 0)
                                v.NodeIndex = 0;
                            if (v.NodeIndex >
                                path.Nodes.Length)
                                v.NodeIndex =
                                    path.Nodes.Length;
                        }
                        else if (v.Following)
                        {
                            v.Following = false;
                            degraded++;
                        }
                        var gotoArr = e["goto"] as JArray;
                        if (gotoArr != null &&
                            gotoArr.Count >= 3)
                        {
                            v.GotoTarget = JPos(gotoArr);
                            v.HasGoto = true;
                        }
                        root.SetActive(!v.Ghosted);
                        s_vehicles.Add(v);
                        rebuilt.Add(v);
                        restored++;
                        Debug.Log(kTag + " vehicle restored" +
                            " " + v.ProdName + " from " +
                            v.SpawnerName + " pos=" +
                            root.transform.position +
                            " ghosted=" + v.Ghosted +
                            " slot=" + v.SavedSlot +
                            " following=" + v.Following +
                            " node=" + v.NodeIndex +
                            " speed=" +
                            v.SpeedNow.ToString("F1") +
                            ".");
                    }
                // Slot bindings (incl. aliases).
                s_slots.Clear();
                var slots = o["slots"] as JArray;
                if (slots != null)
                    foreach (JToken tok in slots)
                    {
                        JObject e = tok as JObject;
                        if (e == null) continue;
                        int slot = e["slot"].Value<int>();
                        int idx = e["live_index"]
                            .Value<int>();
                        if (!VehicleSlotBindingValid(idx,
                                rebuilt.Count) ||
                            rebuilt[idx] == null)
                        {
                            degraded++;
                            continue;
                        }
                        s_slots[slot] = rebuilt[idx];
                    }
                // Primary SavedSlot fallback binding.
                foreach (Vehicle v in rebuilt)
                    if (v != null && v.SavedSlot >= 0 &&
                        !s_slots.ContainsKey(v.SavedSlot))
                        s_slots[v.SavedSlot] = v;
                s_slotTemplates.Clear();
                var tmpls = o["slot_templates"] as JArray;
                if (tmpls != null)
                    foreach (JToken tok in tmpls)
                    {
                        JObject e = tok as JObject;
                        if (e == null) continue;
                        string name = (string)e["name"];
                        if (name != null &&
                            s_templates.ContainsKey(name))
                            s_slotTemplates[
                                e["slot"].Value<int>()] =
                                name;
                        else
                            degraded++;
                    }
                // Alive = rebuilt live truth.
                foreach (Spawner sp in s_spawners)
                {
                    int liveCount = 0;
                    foreach (Vehicle v in s_vehicles)
                        if (!v.Deleted &&
                            v.SpawnerName == sp.Name)
                            liveCount++;
                    int reconciled =
                        SpawnerAliveReconcile(sp.Alive,
                            liveCount);
                    if (reconciled != sp.Alive)
                        Debug.Log(kTag + " spawner " +
                            sp.Name + " alive reconciled " +
                            sp.Alive + " -> " +
                            reconciled + ".");
                    sp.Alive = reconciled;
                }
                Debug.Log(kTag + " [D3Reconcile] vehicles" +
                    " restored=" + restored +
                    " degraded=" + degraded +
                    " live=" + s_vehicles.Count +
                    " slots=" + s_slots.Count +
                    " templates=" +
                    s_slotTemplates.Count + ".");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " vehicles restore" +
                    " failed (fail open): " + ex);
            }
            return true;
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
