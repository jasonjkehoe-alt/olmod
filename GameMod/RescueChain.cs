using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Rescue-shuttle completion chain (Dec 17 2026, L2).
    //
    // D3 truth (level2.cpp): destroy perimeter turrets and
    // the shuttle flies RescueShuttleStartPath to the tower
    // (scripts 1/3/4/5/6, impatient path 29); find Sweitzer
    // in Maximum (34, message + locate goal), contaminate
    // the vat (28, flag 7), evacuation transfers him to
    // Minimum (32), find his Minimum cell (38, flag 9,
    // hangar goal enabled, DockingDoor unlocked), disable
    // the tower hangar forcefield (39, flag 8) and the end
    // cinematic runs 113-123: shuttle enters through the
    // hangar, Sweitzer boards, shuttle escapes, player exit
    // shot ends the level. The gameplay variants 41/57 are
    // disabled in D3 itself by a literal (1==false) guard.
    //
    // Scripted-actor medium option (VatChain pattern): real
    // rescueshipS.OOF / drsweitzer.OOF / floorbox poc
    // meshes, real D3 paths/messages/flags/goals from the
    // sidecar rescue_chain record, no level literals here.
    // Camera shots are NOT reproduced (named not-done): the
    // player watches/follows in first person. The cinematic
    // is gated on found-minimum AND upper-switch (Dallas
    // 41's flag guard), so shooting the upper switch early
    // cannot skip the rescue. The gate is polled, so an
    // early upper switch is remembered, never lost; but it
    // must not be silent (Dec 18 2026 flight: top switch
    // hit before the vat transfer, nothing happened and
    // nothing said why). The upper-flag rising edge now
    // HUDs the missing prerequisite by goal title. Level end: after loading,
    // touching the EndLevelTrigger (script 56 flag) starts
    // the stock exit sequence; a fallback timer ends the
    // level if the player never returns to the hangar.
    // Dont-shoot/under-fire HUD (21/40) and shuttle damage
    // are named not-done: the actor has no Destroyable.
    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixRescueChain)]
    public class UserLevelLoader_PostLoadCleanup_RescueChain
    {
        static void Prefix()
        {
            try { RescueChain.PreloadPocAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[RescueChain] poc preload failed: "
                    + ex);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelRescueChain)]
    public class GameplayManager_StartLevel_RescueChain
    {
        static void Postfix()
        {
            try { RescueChain.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[RescueChain] StartLevel failed: "
                    + ex);
            }
        }
    }

    internal static class RescueChain
    {
        private const string kTag = "[RescueChain]";
        private static readonly string[] kKeys =
            { "rescueship", "drsweitzer",
              "rescueshuttlefloorbox" };
        private static readonly int[] kSubs = { 13, 14, 1 };
        // D3 aAISetMaxSpeed values x 0.20 (converter emits
        // exit_shot; the rest are Dallas script constants
        // named here): impatient 35, going 25, landing 4,
        // tunnel 16, leaving 10, exit 75 D3 units/s.
        private const float kStartSpeed = 35f * 0.2f;
        private const float kEnterSpeed = 25f * 0.2f;
        private const float kEscapeSpeed = 25f * 0.2f;
        private const float kWalkSpeed = 1.2f;
        private const float kEscortRangeM = 45f;
        private const float kExitTriggerRangeM = 5f;
        private const float kEndFallbackS = 90f;

        private enum Phase
        {
            Idle, WaitingTurrets, StartPath, Impatient,
            CinematicDelay, Enter, Loading, LoadedWait,
            Escape, EndPath, AwaitExit, Ending
        }

        private class Spec
        {
            public Vector3 ShuttlePos, SweitzerMaxPos;
            public Vector3 SweitzerMinPos, ActorPos;
            public Vector3 PlatformPos, LocatorMaxPos;
            public Vector3 LocatorMinPos, ExitTriggerPos;
            public List<Vector3> StartPath, EnterPath, EndPath;
            public List<Vector3> ImpatientPath, DestPath;
            public int FlagContamination, FlagFoundMin;
            public int FlagUpper, FlagEndReady;
            public string GoalLocate, GoalTransfer, GoalFindMin;
            public string GoalHangar, GoalRescue, GoalExit;
            public string GoalFindShuttle, GoalPerimeter;
            public string MsgFoundMax, MsgFoundMin;
            public string MsgLoading, MsgLoaded, MsgEscort;
            public float CinematicDelayS, LoadingS, LoadedS;
            // Ship/actor animation (Dec 20 2026 ramp):
            // Dallas aObjPlayAnim ranges + OOF layout/tracks
            // from rescue_chain ship_anim/actor_anim; absent
            // = static actors as before (fail open).
            public JObject ShipAnim, ActorAnim;
            public float EscortIntervalS, FoundRangeM;
            public float ExitSpeed;
        }

        private static Spec s_spec;
        private static Phase s_phase = Phase.Idle;
        private static GameObject s_driver, s_shuttle;
        private static GameObject s_sweitzerMax;
        private static GameObject s_sweitzerMin;
        private static GameObject s_actor;
        private static bool s_foundMax, s_foundMin;
        private static bool s_evacSeen;
        private static bool s_upperSeen;
        // Wrong-cell-block hint latches (Dec 18 2026 flight:
        // after the transfer Jason searched the Maximum cell
        // row -- twice within 2 m of the old locator -- with
        // no feedback; the Minimum cell is on another level
        // and closed, so nothing told him he was in the
        // wrong block or that fly-up proximity counts).
        private static bool s_wrongMaxHint, s_wrongMinHint;
        private static float s_searchHintTimer;
        private static float s_timer, s_escortTimer;
        private static AnimRig s_shipRig, s_actorRig;
        private static float s_phaseElapsed;
        private static int s_node;
        private static readonly Dictionary<string, List<Mesh>>
            s_meshes = new Dictionary<string, List<Mesh>>();
        private static readonly Dictionary<string,
            List<Material[]>> s_mats =
            new Dictionary<string, List<Material[]>>();

        private static Vector3 Pos(JToken t)
        {
            JArray a = t as JArray;
            if (a == null || a.Count != 3)
                return Vector3.zero;
            return new Vector3((float)(double)a[0],
                (float)(double)a[1], (float)(double)a[2]);
        }

        private static string Str(JObject o, string key)
        {
            JToken t = o == null ? null : o[key];
            return t == null || t.Type == JTokenType.Null
                ? null : (string)t;
        }

        private static float Flt(JObject o, string key,
            float dflt)
        {
            JToken t = o == null ? null : o[key];
            return t == null || t.Type == JTokenType.Null
                ? dflt : (float)(double)t;
        }

        private static int Int(JObject o, string key, int dflt)
        {
            JToken t = o == null ? null : o[key];
            return t == null || t.Type == JTokenType.Null
                ? dflt : (int)t;
        }

        private static List<Vector3> Nodes(JObject paths,
            string key)
        {
            var list = new List<Vector3>();
            JObject p = paths == null ? null
                : paths[key] as JObject;
            JArray nodes = p == null ? null
                : p["nodes"] as JArray;
            if (nodes != null)
                foreach (JToken n in nodes)
                    list.Add(Pos(n));
            return list;
        }

        private static Vector3 ObjPos(JObject objs, string key)
        {
            JObject o = objs == null ? null
                : objs[key] as JObject;
            return o == null ? Vector3.zero : Pos(o["pos"]);
        }

        internal static void StartLevel()
        {
            s_spec = null;
            s_phase = Phase.Idle;
            s_foundMax = s_foundMin = s_evacSeen = false;
            s_upperSeen = false;
            s_wrongMaxHint = s_wrongMinHint = false;
            s_searchHintTimer = 0f;
            s_shuttle = s_sweitzerMax = null;
            s_sweitzerMin = s_actor = null;
            s_shipRig = s_actorRig = null;
            s_phaseElapsed = 0f;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            JObject rec = data == null || data.Root == null
                ? null : data.Root["rescue_chain"] as JObject;
            if (rec == null)
            {
                Debug.Log(kTag + " no rescue_chain record; OFF.");
                return;
            }
            try
            {
                JObject objs = rec["objects"] as JObject;
                JObject paths = rec["paths"] as JObject;
                JObject goals = rec["goals"] as JObject;
                JObject msgs = rec["messages"] as JObject;
                JObject flags = rec["flags"] as JObject;
                JObject timing = rec["timing"] as JObject;
                JObject speeds = rec["speeds_mps"] as JObject;
                var spec = new Spec
                {
                    ShuttlePos = ObjPos(objs, "shuttle"),
                    SweitzerMaxPos = ObjPos(objs,
                        "sweitzer_max"),
                    SweitzerMinPos = ObjPos(objs,
                        "sweitzer_min"),
                    ActorPos = ObjPos(objs, "sweitzer_actor"),
                    PlatformPos = ObjPos(objs,
                        "docking_platform"),
                    LocatorMaxPos = ObjPos(objs, "locator_max"),
                    LocatorMinPos = ObjPos(objs, "locator_min"),
                    ExitTriggerPos = Pos(
                        (rec["exit_trigger"] as JObject)["pos"]),
                    StartPath = Nodes(paths, "start"),
                    EnterPath = Nodes(paths, "enter"),
                    EndPath = Nodes(paths, "end"),
                    ImpatientPath = Nodes(paths, "impatient"),
                    DestPath = Nodes(paths, "sweitzer_dest"),
                    FlagContamination = Int(flags,
                        "contamination", 7),
                    FlagFoundMin = Int(flags, "found_min", 9),
                    FlagUpper = Int(flags, "upper", 8),
                    FlagEndReady = Int(flags, "end_ready", 14),
                    GoalLocate = Str(goals, "locate_max"),
                    GoalTransfer = Str(goals, "transfer"),
                    GoalFindMin = Str(goals, "find_min"),
                    GoalHangar = Str(goals, "hangar"),
                    GoalRescue = Str(goals, "rescue"),
                    GoalExit = Str(goals, "exit"),
                    GoalFindShuttle = Str(goals, "find_shuttle"),
                    GoalPerimeter = Str(goals, "perimeter"),
                    MsgFoundMax = Str(msgs, "found_max"),
                    MsgFoundMin = Str(msgs, "found_min"),
                    MsgLoading = Str(msgs, "loading"),
                    MsgLoaded = Str(msgs, "loaded"),
                    MsgEscort = Str(msgs, "escort"),
                    CinematicDelayS = Flt(timing,
                        "cinematic_delay_s", 2f),
                    LoadingS = Flt(timing, "loading_s", 7.3f),
                    LoadedS = Flt(timing, "loaded_s", 3f),
                    EscortIntervalS = Flt(timing,
                        "escort_interval_s", 5f),
                    FoundRangeM = Flt(rec, "found_range_m",
                        16f),
                    ExitSpeed = Flt(speeds, "exit_shot", 8.8f),
                    ShipAnim = rec["ship_anim"] as JObject,
                    ActorAnim = rec["actor_anim"] as JObject,
                };
                if (spec.EnterPath.Count < 2 ||
                    spec.StartPath.Count < 2 ||
                    spec.EndPath.Count < 2 ||
                    spec.GoalRescue == null)
                {
                    Debug.Log(kTag + " rescue_chain malformed; "
                        + "OFF (fail open).");
                    return;
                }
                s_spec = spec;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " parse failed (fail open): "
                    + ex.Message);
                s_spec = null;
                return;
            }
            if (s_meshes.Count < kKeys.Length)
                LoadPocAssets();
            s_shuttle = BuildActor("rescueship",
                "RescueShuttleActor", s_spec.ShuttlePos,
                s_spec.ShipAnim, out s_shipRig);
            s_sweitzerMax = BuildActor("drsweitzer",
                "SweitzerMAXActor", s_spec.SweitzerMaxPos);
            s_sweitzerMin = BuildActor("drsweitzer",
                "SweitzerMINActor", s_spec.SweitzerMinPos);
            s_sweitzerMin.SetActive(false);
            s_actor = BuildActor("drsweitzer",
                "SweitzerWalkActor", s_spec.ActorPos,
                s_spec.ActorAnim, out s_actorRig);
            s_actor.SetActive(false);
            if (s_spec.PlatformPos != Vector3.zero)
                BuildActor("rescueshuttlefloorbox",
                    "RescueShuttleDockingPlatform",
                    s_spec.PlatformPos);
            s_phase = Phase.WaitingTurrets;
            s_driver = new GameObject("RescueChainDriver");
            s_driver.AddComponent<RescueChainDriver>();
            Debug.Log(kTag + " armed: shuttle " +
                s_spec.ShuttlePos + " enter nodes " +
                s_spec.EnterPath.Count + " exit trigger " +
                s_spec.ExitTriggerPos);
        }

        internal static void PreloadPocAssets()
        {
            s_meshes.Clear();
            s_mats.Clear();
            LoadPocAssets();
        }

        private static void LoadPocAssets()
        {
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                for (int k = 0; k < kKeys.Length; k++)
                {
                    if (s_meshes.ContainsKey(kKeys[k]))
                        continue;
                    var meshes = new List<Mesh>();
                    var mats = new List<Material[]>();
                    bool complete = true;
                    for (int s = 0; s < kSubs[k]; s++)
                    {
                        Mesh mesh = bundle.LoadAsset<Mesh>(
                            "mesh_" + kKeys[k] + "_vat_sub" + s);
                        if (mesh == null)
                        {
                            complete = false;
                            break;
                        }
                        meshes.Add(mesh);
                        var sub = new List<Material>();
                        for (int i = 0; ; i++)
                        {
                            Material m =
                                bundle.LoadAsset<Material>(
                                    "mat_" + kKeys[k] +
                                    "_vat_sub" + s + "_" + i);
                            if (m == null)
                                break;
                            sub.Add(m);
                        }
                        mats.Add(sub.ToArray());
                    }
                    if (!complete)
                        continue;
                    s_meshes[kKeys[k]] = meshes;
                    s_mats[kKeys[k]] = mats;
                    Debug.Log(kTag + " poc asset " + kKeys[k] +
                        " loaded from bundle '" + bundle.name +
                        "' subs=" + kSubs[k]);
                }
                if (s_meshes.Count == kKeys.Length)
                    break;
            }
            foreach (string key in kKeys)
                if (!s_meshes.ContainsKey(key))
                    Debug.Log(kTag + " poc asset " + key +
                        " NOT in any loaded bundle (fail " +
                        "open; actor invisible, chain runs).");
        }


        // OOF submodel pivot rig (Dec 20 2026 ship ramp):
        // poc meshes are flattened world verts (chain offset
        // baked), so each submodel gets a pivot node at its
        // chain-offset pivot_m nested by OOF parent, mesh
        // child at -pivot_m; PANI adds to pivot local pos,
        // RANI cum_quat is pivot local rotation, sampled
        // with KeyframePlayer.SampleTrack bracket lerp.
        // $glow subs (texnum -1 point sprites in D3) are
        // billboarded to the camera each Tick instead of
        // standing as fixed single-sided triangles.
        private class AnimRig
        {
            public Transform[] Pivots;
            public Vector3[] PivotM;
            public int[] Parent;
            public bool[] Glow;
            public Dictionary<int,
                D3Sidecar.KeyframeTrackRecord> Tracks =
                new Dictionary<int,
                    D3Sidecar.KeyframeTrackRecord>();

            public void Pose(float frame)
            {
                for (int i = 0; i < Pivots.Length; i++)
                {
                    if (Pivots[i] == null) continue;
                    Quaternion rot = Quaternion.identity;
                    Vector3 pani = Vector3.zero;
                    D3Sidecar.KeyframeTrackRecord track;
                    if (Tracks.TryGetValue(i, out track))
                        KeyframePlayer.SampleTrack(track,
                            frame, out rot, out pani);
                    Vector3 parentPivot = Parent[i] >= 0 &&
                        Parent[i] < PivotM.Length
                        ? PivotM[Parent[i]] : Vector3.zero;
                    Pivots[i].localPosition =
                        (PivotM[i] - parentPivot) + pani;
                    Pivots[i].localRotation = rot;
                }
            }

            public void BillboardGlow()
            {
                Camera cam = Camera.main;
                if (cam == null) return;
                for (int i = 0; i < Pivots.Length; i++)
                    if (Glow[i] && Pivots[i] != null)
                        Pivots[i].rotation =
                            cam.transform.rotation;
            }
        }

        private static bool AnimRange(JObject anim,
            string key, out float from, out float to,
            out float cycleS)
        {
            from = to = cycleS = 0f;
            JObject r = anim == null ? null
                : anim[key] as JObject;
            if (r == null) return false;
            from = Flt(r, "from", 0f);
            to = Flt(r, "to", 0f);
            cycleS = Flt(r, "cycle_s", 0f);
            return cycleS > 0f;
        }

        private static GameObject BuildActor(string key,
            string name, Vector3 pos, JObject anim,
            out AnimRig rig)
        {
            rig = null;
            JArray layout = anim == null ? null
                : anim["layout"] as JArray;
            if (layout == null || layout.Count == 0)
                return BuildActor(key, name, pos);
            List<Mesh> meshes;
            List<Material[]> mats;
            if (!s_meshes.TryGetValue(key, out meshes) ||
                !s_mats.TryGetValue(key, out mats))
                return BuildActor(key, name, pos);
            var go = new GameObject(name);
            go.transform.position = pos;
            int n = Math.Min(layout.Count, meshes.Count);
            rig = new AnimRig
            {
                Pivots = new Transform[n],
                PivotM = new Vector3[n],
                Parent = new int[n],
                Glow = new bool[n],
            };
            for (int i = 0; i < n; i++)
            {
                JObject e = layout[i] as JObject;
                rig.Parent[i] = Int(e, "parent", -1);
                rig.PivotM[i] = Pos(e == null ? null
                    : e["pivot_m"]);
                JToken g = e == null ? null : e["glow"];
                rig.Glow[i] = g != null &&
                    g.Type == JTokenType.Boolean && (bool)g;
                var pivot = new GameObject(
                    key + "_pivot" + i);
                rig.Pivots[i] = pivot.transform;
            }
            for (int i = 0; i < n; i++)
            {
                Transform parent = rig.Parent[i] >= 0 &&
                    rig.Parent[i] < n && rig.Parent[i] != i
                    ? rig.Pivots[rig.Parent[i]]
                    : go.transform;
                rig.Pivots[i].SetParent(parent, false);
                if (meshes[i] == null) continue;
                var child = new GameObject(key + "_sub" + i);
                child.transform.SetParent(rig.Pivots[i],
                    false);
                child.transform.localPosition = -rig.PivotM[i];
                MeshFilter mf =
                    child.AddComponent<MeshFilter>();
                mf.sharedMesh = meshes[i];
                MeshRenderer mr =
                    child.AddComponent<MeshRenderer>();
                mr.sharedMaterials = mats[i];
                mr.shadowCastingMode =
                    UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
            JArray tracks = anim["tracks"] as JArray;
            if (tracks != null)
                foreach (JToken tt in tracks)
                {
                    JObject t = tt as JObject;
                    if (t == null) continue;
                    var rec =
                        new D3Sidecar.KeyframeTrackRecord
                        { Sm = Int(t, "sm", -1) };
                    JArray rani = t["rani"] as JArray;
                    if (rani != null)
                        foreach (JToken kk in rani)
                        {
                            JObject k = kk as JObject;
                            JArray q = k == null ? null
                                : k["cum_quat"] as JArray;
                            if (q == null || q.Count != 4)
                                continue;
                            rec.Rani.Add(
                                new D3Sidecar.KeyframeRaniKey
                                {
                                    Frame = Int(k, "frame", 0),
                                    CumQuat = new Quaternion(
                                        (float)(double)q[0],
                                        (float)(double)q[1],
                                        (float)(double)q[2],
                                        (float)(double)q[3]),
                                });
                        }
                    JArray pani = t["pani"] as JArray;
                    if (pani != null)
                        foreach (JToken kk in pani)
                        {
                            JObject k = kk as JObject;
                            if (k == null) continue;
                            rec.Pani.Add(
                                new D3Sidecar.KeyframePaniKey
                                {
                                    Frame = Int(k, "frame", 0),
                                    PosM = Pos(k["pos_m"]),
                                });
                        }
                    if (rec.Sm >= 0)
                        rig.Tracks[rec.Sm] = rec;
                }
            float f0, t0, c0;
            string rangeKey = anim["open"] != null
                ? "open" : "walk";
            if (AnimRange(anim, rangeKey, out f0, out t0,
                    out c0))
                rig.Pose(f0);
            Debug.Log(kTag + " actor " + name + " anim rig: "
                + n + " pivot(s), " + rig.Tracks.Count
                + " track(s), glow subs billboarded.");
            return go;
        }

        private static GameObject BuildActor(string key,
            string name, Vector3 pos)
        {
            var go = new GameObject(name);
            go.transform.position = pos;
            List<Mesh> meshes;
            List<Material[]> mats;
            if (!s_meshes.TryGetValue(key, out meshes) ||
                !s_mats.TryGetValue(key, out mats))
            {
                Debug.Log(kTag + " actor " + name + " (" + key
                    + ") has no poc meshes; INVISIBLE.");
                return go;
            }
            for (int s = 0; s < meshes.Count; s++)
            {
                if (meshes[s] == null)
                    continue;
                var child = new GameObject(key + "_sub" + s);
                child.transform.SetParent(go.transform, false);
                MeshFilter mf =
                    child.AddComponent<MeshFilter>();
                mf.sharedMesh = meshes[s];
                MeshRenderer mr =
                    child.AddComponent<MeshRenderer>();
                mr.sharedMaterials = mats[s];
                mr.shadowCastingMode =
                    UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
            return go;
        }

        private static void Hud(string msg)
        {
            if (string.IsNullOrEmpty(msg))
                return;
            try
            {
                GameplayManager.AddHUDMessage(msg, -1, true);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " HUD failed: " + ex.Message);
            }
            Debug.Log(kTag + " HUD: " + msg);
        }

        private static Vector3 PlayerPos()
        {
            PlayerShip ship = GameManager.m_player_ship;
            return ship == null ? Vector3.zero
                : ship.transform.position;
        }

        // Move actor along path nodes from s_node; returns
        // true when the final node is reached.
        private static bool FollowPath(GameObject actor,
            List<Vector3> path, float speed, float dt,
            bool reverse)
        {
            if (actor == null || path.Count == 0)
                return true;
            int target = reverse
                ? path.Count - 1 - s_node : s_node;
            if (target < 0 || target >= path.Count)
                return true;
            Vector3 goal = path[target];
            Vector3 pos = actor.transform.position;
            Vector3 delta = goal - pos;
            float dist = delta.magnitude;
            float step = speed * dt;
            if (dist <= Mathf.Max(step, 0.05f))
            {
                actor.transform.position = goal;
                s_node++;
                return s_node >= path.Count;
            }
            actor.transform.position =
                pos + delta.normalized * step;
            if (delta.sqrMagnitude > 0.01f)
                actor.transform.rotation = Quaternion.LookRotation(
                    delta.normalized, Vector3.up);
            return false;
        }

        // D3 find trigger (scripts 34/38): the ghosted
        // locator object sees the player -- 360-degree
        // qObjCanSeePlayerAdvancedWithStore, range 80 D3
        // units, no door-open requirement; the cell stays
        // closed and flying up to it is the find. Our
        // consumer keeps the D3 range (sidecar found_range_m)
        // as proximity to the locator OR the prisoner
        // himself, whichever is nearer, with no line-of-sight
        // veto: strictly more generous than D3, never less.
        private static float FindDistance(Vector3 player,
            Vector3 locator, Vector3 prisoner)
        {
            return Mathf.Min(
                Vector3.Distance(player, locator),
                Vector3.Distance(player, prisoner));
        }

        private static string LevelHint()
        {
            // Universal direction from sidecar geometry: is
            // the Minimum locator above the Maximum one?
            float dy = s_spec.LocatorMinPos.y
                - s_spec.LocatorMaxPos.y;
            if (dy > 4f)
                return "the upper cell level, above Maximum";
            if (dy < -4f)
                return "the lower cell level, below Maximum";
            return "the Minimum Security cell level";
        }


        // Dec 28 unit2 S5: chain phase persistence.
        internal static JObject SnapshotJson()
        {
            try
            {
                if (s_spec == null) return null;
                var o = new JObject();
                o["phase"] = s_phase.ToString();
                o["timer_s"] = s_timer;
                o["phase_elapsed_s"] = s_phaseElapsed;
                o["escort_timer_s"] = s_escortTimer;
                o["node"] = s_node;
                o["found_max"] = s_foundMax;
                o["found_min"] = s_foundMin;
                o["evac_seen"] = s_evacSeen;
                o["upper_seen"] = s_upperSeen;
                if (s_shuttle != null)
                {
                    Vector3 p =
                        s_shuttle.transform.position;
                    o["shuttle_pos"] =
                        new JArray(p.x, p.y, p.z);
                }
                if (s_actor != null)
                {
                    Vector3 p =
                        s_actor.transform.position;
                    o["actor_pos"] =
                        new JArray(p.x, p.y, p.z);
                    o["actor_active"] =
                        s_actor.activeSelf;
                }
                o["sweitzer_max_active"] =
                    s_sweitzerMax != null &&
                    s_sweitzerMax.activeSelf;
                o["sweitzer_min_active"] =
                    s_sweitzerMin != null &&
                    s_sweitzerMin.activeSelf;
                return o;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " snapshot failed " +
                    "(fail open): " + ex.Message);
                return null;
            }
        }
        internal static void RestoreJson(JObject o,
            out int restored, out int degraded)
        {
            restored = 0; degraded = 0;
            if (o == null) return;
            try
            {
                if (s_spec == null)
                {
                    degraded = 1;
                    return;
                }
                string phase = (string)o["phase"];
                if (!D3SaveSectionsCore.PhaseKnown(phase,
                        "Idle,WaitingTurrets,StartPath," +
                        "Impatient,CinematicDelay,Enter," +
                        "Loading,LoadedWait,Escape," +
                        "EndPath,AwaitExit,Ending"))
                {
                    degraded = 1;
                    return;
                }
                s_phase = (Phase)Enum.Parse(
                    typeof(Phase), phase);
                s_timer = Flt(o, "timer_s", 0f);
                s_phaseElapsed =
                    Flt(o, "phase_elapsed_s", 0f);
                s_escortTimer =
                    Flt(o, "escort_timer_s", 0f);
                s_node = Int(o, "node", 0);
                s_foundMax = o["found_max"] != null &&
                    o["found_max"].Value<bool>();
                s_foundMin = o["found_min"] != null &&
                    o["found_min"].Value<bool>();
                s_evacSeen = o["evac_seen"] != null &&
                    o["evac_seen"].Value<bool>();
                s_upperSeen = o["upper_seen"] != null &&
                    o["upper_seen"].Value<bool>();
                if (s_shuttle != null &&
                    o["shuttle_pos"] != null)
                    s_shuttle.transform.position =
                        Pos(o["shuttle_pos"]);
                if (s_actor != null)
                {
                    if (o["actor_pos"] != null)
                        s_actor.transform.position =
                            Pos(o["actor_pos"]);
                    s_actor.SetActive(
                        o["actor_active"] != null &&
                        o["actor_active"].Value<bool>());
                }
                if (s_sweitzerMax != null)
                    s_sweitzerMax.SetActive(
                        o["sweitzer_max_active"] == null ||
                        o["sweitzer_max_active"]
                            .Value<bool>());
                if (s_sweitzerMin != null)
                    s_sweitzerMin.SetActive(
                        o["sweitzer_min_active"] != null &&
                        o["sweitzer_min_active"]
                            .Value<bool>());
                restored = 1;
                Debug.Log(kTag + " [D3Reconcile] " +
                    "rescue phase=" + s_phase +
                    " node=" + s_node + " timer=" +
                    s_timer.ToString("F1"));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " restore failed " +
                    "(fail open): " + ex.Message);
                degraded = 1;
            }
        }

        private static void TickAnim(float dt)
        {
            s_phaseElapsed += dt;
            float from, to, cycle;
            if (s_shipRig != null && s_spec != null)
            {
                if (s_phase == Phase.Loading &&
                    AnimRange(s_spec.ShipAnim, "open",
                        out from, out to, out cycle))
                    s_shipRig.Pose(KeyframePlayer.FrameAt(
                        from, to, cycle, s_phaseElapsed,
                        false));
                else if (s_phase == Phase.LoadedWait &&
                    AnimRange(s_spec.ShipAnim, "close",
                        out from, out to, out cycle))
                    s_shipRig.Pose(KeyframePlayer.FrameAt(
                        from, to, cycle, s_phaseElapsed,
                        false));
                s_shipRig.BillboardGlow();
            }
            if (s_actorRig != null && s_spec != null &&
                s_phase == Phase.Loading &&
                AnimRange(s_spec.ActorAnim, "walk",
                    out from, out to, out cycle))
                s_actorRig.Pose(KeyframePlayer.FrameAt(
                    from, to, cycle, s_phaseElapsed, true));
        }

        internal static void Tick(float dt)
        {
            if (s_spec == null || s_phase == Phase.Idle ||
                s_phase == Phase.Ending)
                return;
            TickAnim(dt);
            Vector3 player = PlayerPos();

            // Evacuation ghost swap for Sweitzer himself
            // (scripts 31/32; prisoners ride script-state).
            if (!s_evacSeen &&
                ScriptState.GetFlagExternal(
                    s_spec.FlagContamination))
            {
                s_evacSeen = true;
                if (s_sweitzerMax != null)
                    s_sweitzerMax.SetActive(false);
                if (s_sweitzerMin != null)
                    s_sweitzerMin.SetActive(true);
                Debug.Log(kTag + " evacuation: Sweitzer " +
                    "Maximum -> Minimum actor swap.");
                Hud("GUIDEBOT: \"Sweitzer has been " +
                    "transferred to Minimum Security -- " +
                    LevelHint() + ". Fly up to his closed " +
                    "cell there; it does not need to open, " +
                    "getting close counts.\"");
                s_searchHintTimer = 45f;
            }

            // Found Sweitzer, Maximum (script 34): locator
            // proximity at the Dallas see-range. The Dallas
            // guard also needs Maximum clearance (flag 5);
            // reaching the locator implies it in practice.
            // No contamination guard in D3 script 34, so a
            // late Maximum find still counts (never strand
            // the locate goal if the vat went first).
            float distMax = FindDistance(player,
                s_spec.LocatorMaxPos, s_spec.SweitzerMaxPos);
            float distMin = FindDistance(player,
                s_spec.LocatorMinPos, s_spec.SweitzerMinPos);
            if (!s_foundMax &&
                distMax <= s_spec.FoundRangeM)
            {
                s_foundMax = true;
                Hud(s_spec.MsgFoundMax);
                LevelGoals.CompleteExternal(s_spec.GoalLocate);
                LevelGoals.EnableExternal(s_spec.GoalTransfer);
                Debug.Log(kTag + " found Sweitzer Maximum " +
                    "at " + distMax.ToString("F1") +
                    " m (range " +
                    s_spec.FoundRangeM.ToString("F1") +
                    " m, closed-cell fly-up).");
            }
            // Found Sweitzer, Minimum (script 38): gated on
            // the contamination/transfer flag, exactly as
            // D3 qUserFlag(7); proximity only, cell closed.
            if (!s_foundMin && s_evacSeen &&
                distMin <= s_spec.FoundRangeM)
            {
                s_foundMin = true;
                ScriptState.SetFlagExternal(
                    s_spec.FlagFoundMin, 1f);
                Hud(s_spec.MsgFoundMin);
                LevelGoals.CompleteExternal(
                    s_spec.GoalFindMin);
                LevelGoals.EnableExternal(s_spec.GoalHangar);
                Debug.Log(kTag + " found Sweitzer Minimum " +
                    "at " + distMin.ToString("F1") +
                    " m (range " +
                    s_spec.FoundRangeM.ToString("F1") +
                    " m, closed-cell fly-up).");
                if (ScriptState.GetFlagExternal(
                        s_spec.FlagUpper))
                    Hud("SHUTTLE: \"The tower forcefield " +
                        "is already down -- coming in " +
                        "now. Cover me!\"");
            }

            // Wrong cell block: searching the old Maximum
            // cell after the transfer (or the Minimum cells
            // before it) gets one clear hint per visit, not
            // silence. Latches reset once well away.
            if (s_evacSeen && !s_foundMin &&
                distMax <= s_spec.FoundRangeM)
            {
                if (!s_wrongMaxHint)
                {
                    s_wrongMaxHint = true;
                    Hud("GUIDEBOT: \"That is his old " +
                        "Maximum Security cell -- he is " +
                        "not there any more. Sweitzer is " +
                        "in Minimum Security now: " +
                        LevelHint() + ". Fly up to the " +
                        "closed cell there; getting " +
                        "close counts.\"");
                    Debug.Log(kTag + " wrong-block hint: " +
                        "at Maximum locator (" +
                        distMax.ToString("F1") +
                        " m) after transfer, Minimum " +
                        "cell " + distMin.ToString("F1") +
                        " m away.");
                }
            }
            else if (distMax > s_spec.FoundRangeM * 2f)
                s_wrongMaxHint = false;
            if (!s_evacSeen && !s_foundMax &&
                distMin <= s_spec.FoundRangeM)
            {
                if (!s_wrongMinHint)
                {
                    s_wrongMinHint = true;
                    Hud("GUIDEBOT: \"These are the " +
                        "Minimum Security cells -- " +
                        "Sweitzer is still in Maximum " +
                        "Security. Find his closed cell " +
                        "there first; flying up to it " +
                        "counts.\"");
                    Debug.Log(kTag + " wrong-block hint: " +
                        "at Minimum locator (" +
                        distMin.ToString("F1") +
                        " m) before transfer, Maximum " +
                        "cell " + distMax.ToString("F1") +
                        " m away.");
                }
            }
            else if (distMin > s_spec.FoundRangeM * 2f)
                s_wrongMinHint = false;
            // Still searching for the Minimum cell: periodic
            // distance reminder so the goal is never a
            // silent hunt through closed cells.
            if (s_evacSeen && !s_foundMin)
            {
                s_searchHintTimer -= dt;
                if (s_searchHintTimer <= 0f)
                {
                    s_searchHintTimer = 45f;
                    Hud("GUIDEBOT: \"Sweitzer's Minimum " +
                        "Security cell is about " +
                        Mathf.RoundToInt(distMin) +
                        " m away (" + LevelHint() +
                        "). Fly up to the closed cell; " +
                        "it does not need to open.\"");
                    Debug.Log(kTag + " search reminder: " +
                        "Minimum cell " +
                        distMin.ToString("F1") +
                        " m away, player " + player + ".");
                }
            }

            // Upper-switch rising edge: never silent. If the
            // rescue prerequisites are not met yet, name the
            // missing step; the polled gate below starts the
            // sequence as soon as it is done (the switch does
            // not need shooting again).
            bool upper = ScriptState.GetFlagExternal(
                s_spec.FlagUpper);
            if (upper && !s_upperSeen)
            {
                s_upperSeen = true;
                if (s_foundMin)
                {
                    Hud("SHUTTLE: \"Forcefield down. " +
                        "Coming in now -- cover me!\"");
                    Debug.Log(kTag + " upper switch after " +
                        "found-minimum; rescue sequence " +
                        "starting.");
                }
                else
                {
                    string missing = !s_foundMax
                        ? s_spec.GoalLocate
                        : (!s_evacSeen
                            ? s_spec.GoalTransfer
                            : s_spec.GoalFindMin);
                    Hud("SHUTTLE: \"Forcefield is down, " +
                        "but I cannot dock yet. Still to " +
                        "do: " + missing + ". The " +
                        "forcefield will stay down -- " +
                        "finish that and I will come in.\"");
                    Debug.Log(kTag + " upper switch early; " +
                        "rescue gated, missing: " + missing +
                        " (foundMax=" + s_foundMax +
                        " evac=" + s_evacSeen +
                        " foundMin=" + s_foundMin + ").");
                }
            }

            // Rescue gate can be satisfied before the
            // shuttle finishes its start path (upper switch
            // reached early); do not strand the chain.
            if ((s_phase == Phase.WaitingTurrets ||
                 s_phase == Phase.StartPath) && s_foundMin &&
                upper)
                s_phase = Phase.Impatient;

            switch (s_phase)
            {
                case Phase.WaitingTurrets:
                    if (LevelGoals.IsCompletedExternal(
                            s_spec.GoalPerimeter))
                    {
                        s_phase = Phase.StartPath;
                        s_node = 0;
                        Debug.Log(kTag + " perimeter clear; " +
                            "shuttle start path.");
                    }
                    break;
                case Phase.StartPath:
                    if (FollowPath(s_shuttle, s_spec.StartPath,
                            kStartSpeed, dt, false))
                    {
                        // Dallas start-path goal uid 2
                        // (script 29 reads: impatient
                        // path). Uids 3/5/6 dispatch is
                        // NOT proven against bespoke
                        // phases -- named gap, not guessed.
                        ScriptState.OnGoalCompleteExternal(
                            2, "rescue_shuttle", 2);
                        s_phase = Phase.Impatient;
                        Debug.Log(kTag + " shuttle holding " +
                            "at tower (impatient).");
                    }
                    break;
                case Phase.Impatient:
                    if (s_foundMin && upper)
                    {
                        s_phase = Phase.CinematicDelay;
                        s_timer = s_spec.CinematicDelayS;
                        LevelGoals.CompleteExternal(
                            s_spec.GoalFindShuttle);
                        Debug.Log(kTag + " found-minimum + " +
                            "upper switch: rescue sequence " +
                            "starting.");
                    }
                    break;
                case Phase.CinematicDelay:
                    s_timer -= dt;
                    if (s_timer <= 0f)
                    {
                        // Script 113 teleports the shuttle to
                        // the hangar forcefield start; the
                        // enter path node 0 is that spot.
                        s_shuttle.transform.position =
                            s_spec.EnterPath[0];
                        s_node = 1;
                        s_escortTimer =
                            s_spec.EscortIntervalS;
                        s_phase = Phase.Enter;
                        Debug.Log(kTag + " shuttle entering " +
                            "hangar (enter path).");
                    }
                    break;
                case Phase.Enter:
                    s_escortTimer -= dt;
                    if (s_escortTimer <= 0f)
                    {
                        s_escortTimer =
                            s_spec.EscortIntervalS;
                        if (Vector3.Distance(player,
                                s_shuttle.transform.position)
                                > kEscortRangeM)
                            Hud(s_spec.MsgEscort);
                    }
                    if (FollowPath(s_shuttle, s_spec.EnterPath,
                            kEnterSpeed, dt, false))
                    {
                        s_phase = Phase.Loading;
                        s_timer = s_spec.LoadingS;
                        s_phaseElapsed = 0f;
                        Hud(s_spec.MsgLoading);
                        float af, at, ac;
                        if (AnimRange(s_spec.ShipAnim, "open",
                                out af, out at, out ac))
                            Debug.Log(kTag + " ship anim open "
                                + af + "->" + at + " " + ac
                                + "s (ramp down); sound "
                                + Str(s_spec.ShipAnim, "sound")
                                + " clip earmark if absent "
                                + "from poc.");
                        if (AnimRange(s_spec.ActorAnim, "walk",
                                out af, out at, out ac))
                            Debug.Log(kTag + " actor walk "
                                + af + "->" + at + " " + ac
                                + "s loop.");
                        if (s_actor != null)
                        {
                            s_actor.SetActive(true);
                            s_node = 0;
                        }
                        Debug.Log(kTag + " shuttle at cell; " +
                            "loading Sweitzer.");
                    }
                    break;
                case Phase.Loading:
                    if (s_actor != null &&
                        s_spec.DestPath.Count > 0)
                        FollowPath(s_actor, s_spec.DestPath,
                            kWalkSpeed, dt, false);
                    s_timer -= dt;
                    if (s_timer <= 0f)
                    {
                        if (s_sweitzerMin != null)
                            s_sweitzerMin.SetActive(false);
                        if (s_actor != null)
                            s_actor.SetActive(false);
                        Hud(s_spec.MsgLoaded);
                        LevelGoals.CompleteExternal(
                            s_spec.GoalRescue);
                        LevelGoals.EnableExternal(
                            s_spec.GoalExit);
                        s_phase = Phase.LoadedWait;
                        s_timer = s_spec.LoadedS;
                        s_phaseElapsed = 0f;
                        float cf, ct, cc;
                        if (AnimRange(s_spec.ShipAnim, "close",
                                out cf, out ct, out cc))
                            Debug.Log(kTag + " ship anim close "
                                + cf + "->" + ct + " " + cc
                                + "s (ramp up).");
                        Debug.Log(kTag + " Sweitzer loaded; " +
                            "rescue goal complete.");
                    }
                    break;
                case Phase.LoadedWait:
                    s_timer -= dt;
                    if (s_timer <= 0f)
                    {
                        s_phase = Phase.Escape;
                        s_node = 0;
                        Debug.Log(kTag + " shuttle escaping.");
                    }
                    break;
                case Phase.Escape:
                    if (FollowPath(s_shuttle, s_spec.EnterPath,
                            kEscapeSpeed, dt, true))
                    {
                        s_phase = Phase.EndPath;
                        s_node = 0;
                    }
                    break;
                case Phase.EndPath:
                    if (FollowPath(s_shuttle, s_spec.EndPath,
                            s_spec.ExitSpeed, dt, false))
                    {
                        s_phase = Phase.AwaitExit;
                        s_timer = kEndFallbackS;
                        Debug.Log(kTag + " shuttle exited; " +
                            "awaiting player exit trigger.");
                    }
                    break;
                case Phase.AwaitExit:
                    s_timer -= dt;
                    if (Vector3.Distance(player,
                            s_spec.ExitTriggerPos) <=
                            kExitTriggerRangeM ||
                        ScriptState.GetFlagExternal(
                            s_spec.FlagEndReady) ||
                        s_timer <= 0f)
                    {
                        s_phase = Phase.Ending;
                        LevelGoals.CompleteExternal(
                            s_spec.GoalExit);
                        // Same one-exit latch as the Dallas
                        // end-level consumer: whichever
                        // path ends the level first wins,
                        // a second must not re-enter the
                        // stock exit (double-advance).
                        if (LevelSessionCore.TryBeginExit())
                        {
                            Debug.Log(kTag +
                                " exit trigger; starting" +
                                " stock exit sequence.");
                            GameplayManager
                                .ExitSequenceStart();
                        }
                        else
                        {
                            Debug.Log(kTag +
                                " exit trigger; stock exit" +
                                " already started this" +
                                " level, not re-entered" +
                                " (double-advance guard).");
                        }
                    }
                    break;
            }
            // Early exit-trigger touch before AwaitExit only
            // sets Dallas flag 14 via script-state; it must
            // not end the level before the rescue (the
            // AwaitExit check above honours it after).
        }
    }

    public class RescueChainDriver : MonoBehaviour
    {
        private void Update()
        {
            try { RescueChain.Tick(Time.deltaTime); }
            catch (Exception ex)
            {
                Debug.Log("[RescueChain] driver failed: " +
                    ex);
            }
        }
    }
}
