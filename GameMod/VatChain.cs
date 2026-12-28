using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Chemical-vat SPUD actor chain (Dec 17 2026, Child C).
    //
    // D3 truth (level2.cpp scripts 22-28/32/33, ChemicalControlCen
    // room 188 / AcidVatRoom 184): shoot START, SPUD + chemical
    // capsule are produced, SPUD picks the capsule up in front of
    // the MeshGlass1 window and carries it across the acid vat;
    // shoot KILL while it is over the vat and the capsule drops
    // in: contamination, spewers, window glass breaks scripted,
    // cell fields drop, evacuation +10 s, Sweitzer transfer goal.
    // Too early/late: capsule falls outside the acid trigger,
    // explodes detached after 12 s, retry. SPUD reaching the
    // KILLroom deletes both, retry.
    //
    // This is the scripted-actor MEDIUM option, not the faithful
    // systems build: no non-enemy matcen prods, no EVT_MATCEN_
    // CREATE / AI pickup / goto-room consumers (named large
    // follow-up in the report). The actor flies the sidecar
    // vat_chain path (spawn -> capsule -> vat cross -> exit,
    // positions resolved by the converter from Dallas/MTCN, no
    // level literals here) wearing the real chemicaldroid.OOF /
    // chemicaldroidbarrel.OOF / tntswitches.OOF poc meshes.
    // Contamination fires the EXISTING consumers externally
    // (spewers, forcefield gates, goals, script-state root 28
    // incl. +10 s evacuation ghost swaps) plus GlassGuard
    // scripted pane break -- the capsule, not the player, is
    // the actor, which the old player-dive approximation got
    // wrong. Named not-done: monitor face swaps / fog wave /
    // sirens / VOX (script 28 scripted-lighting records stay
    // census-inactive), switch keyframe anim (lever tilts as
    // one piece), SPUD save/load state (resets at StartLevel;
    // contamination glass/fields/goals persist via their own
    // consumers), capsule splash art.
    //
    // Switch observation: damage prefix, nearest switch record
    // wins (the pair is 2.58 m apart; the old 3 m all-roots
    // ScriptState match cross-fired both). Damage to a vat
    // switch is swallowed so the stock button carrier never
    // explodes and the switch can re-fire for retries; the real
    // TNT lever graft hides the stock carrier whole.
    // Poc preload MUST run in the PostLoadCleanup prefix, while
    // the poc bundle is still loaded (LevelLifecycle phase 1;
    // the cleanup body unloads bundles). Dec 17 14:15 flight:
    // loading only at StartLevel logged "poc vat assets NOT in
    // any loaded bundle", the stock switch carriers were hidden
    // anyway, and SPUD/capsule/levers were all invisible, so
    // the KILL timing was blind and the chain never completed.
    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixVatChain)]
    public class UserLevelLoader_PostLoadCleanup_VatChain
    {
        static void Prefix()
        {
            try { VatChain.PreloadPocAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[VatChain] poc preload failed: " + ex);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelVatChain)]
    public class GameplayManager_StartLevel_VatChain
    {
        static void Postfix()
        {
            try { VatChain.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[VatChain] StartLevel failed: " + ex);
            }
        }
    }

    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    [HarmonyPriority(850)]
    public class Destroyable_ApplyDamage_VatChain
    {
        static bool Prefix(Destroyable __instance, DamageInfo di)
        {
            try { return VatChain.OnDamage(__instance, di); }
            catch (Exception ex)
            {
                Debug.Log("[VatChain] damage prefix failed " +
                    "(fail open): " + ex.Message);
                return true;
            }
        }
    }

    internal static class VatChain
    {
        private const string kTag = "[VatChain]";
        // Poc asset table mirrors tools/export_vat_items.py /
        // vat_items_manifest.json (verifier cross-checks).
        private static readonly string[] kKeys =
            { "tntswitch", "chemicaldroid", "chemicalbarrel" };
        private static readonly int[] kSubs = { 2, 19, 1 };
        // SPUD crossing speed: D3 Chemical droid is a slow utility
        // drone; the timing puzzle needs a readable window over
        // the vat. Tuning value, flight-judged (named earmark).
        private const float kSpudSpeedMps = 3.2f;
        private const float kCapsuleGravity = 6.0f;
        private const float kSwitchMatchRadiusM = 1.6f;

        private enum Phase
        {
            Idle, Producing, ToBall, Carry, Dropping,
            Contaminated, Resetting
        }

        private class Spec
        {
            public Vector3 StartPos, KillPos;
            public Vector3 Spawn, Ball, Cross, Exit;
            public Vector3 VatCentre;
            public float VatRadius;
            public List<Vector3> Panes = new List<Vector3>();
            public string MsgStart, MsgLockdown, MsgKill;
            public string MsgPickup, MsgLeft, MsgContamination;
            public float BallProdS, DroidProdS, DetachedExplodeS;
            public int ContaminationScript;
            public string VatTriggerName;
        }

        private static Spec s_spec;
        private static Phase s_phase = Phase.Idle;
        private static GameObject s_driver;
        private static GameObject s_spud;
        private static GameObject s_capsule;
        private static GameObject s_startLever;
        private static GameObject s_killLever;
        private static float s_timer;
        private static float s_dropVel;
        private static bool s_ballSpawned;
        private static bool s_spudSpawned;
        private static bool s_overVatPrompted;
        private static readonly Dictionary<string, List<Mesh>>
            s_meshes = new Dictionary<string, List<Mesh>>();
        private static readonly Dictionary<string, List<Material[]>>
            s_mats = new Dictionary<string, List<Material[]>>();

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

        private static float Flt(JObject o, string key, float dflt)
        {
            JToken t = o == null ? null : o[key];
            return t == null || t.Type == JTokenType.Null
                ? dflt : (float)(double)t;
        }

        internal static void StartLevel()
        {
            s_spec = null;
            s_phase = Phase.Idle;
            s_spud = s_capsule = null;
            s_startLever = s_killLever = null;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            JObject rec = data == null || data.Root == null
                ? null : data.Root["vat_chain"] as JObject;
            if (rec == null)
            {
                Debug.Log(kTag + " no vat_chain record; OFF.");
                return;
            }
            try
            {
                JObject path = rec["path"] as JObject;
                JObject msgs = rec["messages"] as JObject;
                JObject timing = rec["timing"] as JObject;
                JObject vat = rec["vat_trigger"] as JObject;
                JObject scripts = rec["scripts"] as JObject;
                var spec = new Spec
                {
                    StartPos = Pos((rec["start_switch"] as JObject)
                        ["pos"]),
                    KillPos = Pos((rec["kill_switch"] as JObject)
                        ["pos"]),
                    Spawn = Pos(path["spawn"]),
                    Ball = Pos(path["ball"]),
                    Cross = Pos(path["cross"]),
                    Exit = Pos(path["exit"]),
                    VatCentre = Pos(vat["centre"]),
                    VatTriggerName = Str(vat, "name"),
                    VatRadius = Flt(vat, "radius_m", 4.5f),
                    MsgStart = Str(msgs, "start"),
                    MsgLockdown = Str(msgs, "lockdown"),
                    MsgKill = Str(msgs, "kill"),
                    MsgPickup = Str(msgs, "pickup"),
                    MsgLeft = Str(msgs, "left_area"),
                    MsgContamination = Str(msgs, "contamination"),
                    BallProdS = Flt(timing, "ball_prod_s", 2f),
                    DroidProdS = Flt(timing, "droid_prod_s", 3f),
                    DetachedExplodeS = Flt(timing,
                        "ball_detached_explode_s", 12f),
                    ContaminationScript = scripts == null ? -1
                        : (int)scripts["contamination"],
                };
                JArray panes = rec["window_panes"] as JArray;
                if (panes != null)
                    foreach (JToken p in panes)
                        spec.Panes.Add(Pos((p as JObject)["pos"]));
                if (spec.Panes.Count == 0 ||
                    spec.StartPos == spec.KillPos)
                {
                    Debug.Log(kTag + " vat_chain record malformed " +
                        "(panes " + spec.Panes.Count + "); OFF " +
                        "(fail open, level untouched).");
                    return;
                }
                s_spec = spec;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " vat_chain parse failed (fail " +
                    "open): " + ex.Message);
                s_spec = null;
                return;
            }
            if (s_meshes.Count < kKeys.Length)
                LoadPocAssets();
            GraftSwitches();
            // See-through window (Dec 17 2026 vat flight): D3
            // script 33 retextures both portal faces to
            // MeshGlass1 alpha 0.21 -- exactly two faces, carried
            // by the ScriptedFaceSwaps overlays. The pane prop
            // was a third bright Dirty-glass layer; hide its
            // visual, keep collider/scripted break.
            GlassGuard.HidePaneVisuals(s_spec.Panes);
            s_driver = new GameObject("VatChainDriver");
            s_driver.AddComponent<VatChainDriver>();
            Debug.Log(kTag + " armed: start " + s_spec.StartPos +
                " kill " + s_spec.KillPos + " panes " +
                s_spec.Panes.Count + " vat " + s_spec.VatCentre +
                " r=" + s_spec.VatRadius.ToString("F2"));
        }

        // Clear + reload every level (the D3Globes Dec 17
        // lesson): a cached load from an earlier level/bundle
        // must never persist, and each key loads from ANY loaded
        // bundle (loose ProgramData + DLC + in-zip poc copies
        // can coexist at different vintages). Per-key logging
        // names the bundle or the miss.
        internal static void PreloadPocAssets()
        {
            s_meshes.Clear();
            s_mats.Clear();
            LoadPocAssets();
        }

        private static void LoadPocAssets()
        {
            int bundleIndex = 0;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                bundleIndex++;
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
                            Material m = bundle.LoadAsset<Material>(
                                "mat_" + kKeys[k] + "_vat_sub" + s +
                                "_" + i);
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
                    Debug.Log(kTag + " poc vat asset " + kKeys[k] +
                        " loaded from bundle '" + bundle.name +
                        "' (#" + bundleIndex + ") subs=" +
                        kSubs[k]);
                }
                if (s_meshes.Count == kKeys.Length)
                    break;
            }
            if (s_meshes.Count == kKeys.Length)
            {
                Debug.Log(kTag + " poc vat assets loaded " +
                    "(tntswitch 2 / chemicaldroid 19 / " +
                    "chemicalbarrel 1 submodels).");
                return;
            }
            foreach (string key in kKeys)
                if (!s_meshes.ContainsKey(key))
                    Debug.Log(kTag + " poc vat asset " + key +
                        " NOT in any loaded bundle (fail open; " +
                        "stock switch carriers stay visible).");
        }

        private static bool HasActor(string key)
        {
            return s_meshes.ContainsKey(key);
        }

        private static GameObject BuildActor(string key, string name,
            Vector3 pos)
        {
            var go = new GameObject(name);
            go.transform.position = pos;
            List<Mesh> meshes;
            List<Material[]> mats;
            if (!s_meshes.TryGetValue(key, out meshes) ||
                !s_mats.TryGetValue(key, out mats))
            {
                Debug.Log(kTag + " actor " + name + " (" + key +
                    ") has no poc meshes; INVISIBLE (preload " +
                    "miss -- see poc vat asset lines at load).");
                return go;
            }
            for (int s = 0; s < meshes.Count; s++)
            {
                if (meshes[s] == null)
                    continue;
                var child = new GameObject(key + "_sub" + s);
                child.transform.SetParent(go.transform, false);
                MeshFilter mf = child.AddComponent<MeshFilter>();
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

        // Real TNT lever over the stock button carrier: hide every
        // renderer of the nearest stock switch prop, graft the
        // D3 model at the D3 position. Collider/Destroyable stay
        // (damage observation + swallow below).
        private static void GraftSwitches()
        {
            s_startLever = GraftOneSwitch(s_spec.StartPos, "start");
            s_killLever = GraftOneSwitch(s_spec.KillPos, "kill");
        }

        private static GameObject GraftOneSwitch(Vector3 pos,
            string which)
        {
            if (!HasActor("tntswitch"))
            {
                // Never hide the stock carrier without a lever
                // to replace it (Dec 17 flight: both switches
                // invisible). Stock switch stays visible and
                // shootable; the mechanism still runs.
                Debug.Log(kTag + " " + which + " switch: TNT " +
                    "lever mesh missing; stock carrier left " +
                    "visible (fail open).");
                return null;
            }
            Destroyable best = null;
            float bestDist = kSwitchMatchRadiusM;
            foreach (Destroyable d in
                     UnityEngine.Object.FindObjectsOfType<
                         Destroyable>())
            {
                if (d == null)
                    continue;
                float dist = Vector3.Distance(
                    d.transform.position, pos);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = d;
                }
            }
            if (best != null)
            {
                foreach (Renderer r in
                         best.GetComponentsInChildren<Renderer>(
                             true))
                    if (r != null)
                        r.enabled = false;
                Debug.Log(kTag + " " + which + " switch stock " +
                    "carrier hidden at " + bestDist.ToString("F2") +
                    " m; TNT lever grafted.");
            }
            else
            {
                Debug.Log(kTag + " " + which + " switch: no stock " +
                    "carrier within " + kSwitchMatchRadiusM +
                    " m; lever grafted alone (damage route may " +
                    "miss -- named).");
            }
            GameObject lever = BuildActor("tntswitch",
                "VatTntSwitch_" + which, pos);
            // Lever authored +Y up, base at origin; face the
            // control room (away from the vat window).
            Vector3 away = pos - s_spec.VatCentre;
            away.y = 0f;
            if (away.sqrMagnitude > 0.01f)
                lever.transform.rotation = Quaternion.LookRotation(
                    away.normalized, Vector3.up);
            return lever;
        }

        private static void Hud(string msg)
        {
            if (string.IsNullOrEmpty(msg))
                return;
            try { GameplayManager.AddHUDMessage(msg, -1, true); }
            catch (Exception ex)
            {
                Debug.Log(kTag + " HUD failed: " + ex.Message);
            }
            Debug.Log(kTag + " HUD: " + msg);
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
                o["drop_vel"] = s_dropVel;
                o["ball_spawned"] = s_ballSpawned;
                o["spud_spawned"] = s_spudSpawned;
                o["crossed"] = s_crossed;
                o["over_vat_prompted"] =
                    s_overVatPrompted;
                if (s_spud != null)
                {
                    Vector3 p = s_spud.transform.position;
                    o["spud_pos"] =
                        new JArray(p.x, p.y, p.z);
                }
                if (s_capsule != null)
                {
                    Vector3 p =
                        s_capsule.transform.position;
                    o["capsule_pos"] =
                        new JArray(p.x, p.y, p.z);
                }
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
                        "Idle,Producing,ToBall,Carry," +
                        "Dropping,Contaminated,Resetting"))
                {
                    degraded = 1;
                    return;
                }
                s_phase = (Phase)Enum.Parse(
                    typeof(Phase), phase);
                s_timer = Flt(o, "timer_s", 0f);
                s_dropVel = Flt(o, "drop_vel", 0f);
                s_ballSpawned =
                    o["ball_spawned"] != null &&
                    o["ball_spawned"].Value<bool>();
                s_spudSpawned =
                    o["spud_spawned"] != null &&
                    o["spud_spawned"].Value<bool>();
                s_crossed = o["crossed"] != null &&
                    o["crossed"].Value<bool>();
                s_overVatPrompted =
                    o["over_vat_prompted"] != null &&
                    o["over_vat_prompted"].Value<bool>();
                // Rebuild actors the phase needs.
                if (s_spud != null)
                {
                    UnityEngine.Object.Destroy(s_spud);
                    s_spud = null;
                }
                if (s_capsule != null)
                {
                    UnityEngine.Object.Destroy(s_capsule);
                    s_capsule = null;
                }
                bool needCapsule = s_ballSpawned &&
                    s_phase != Phase.Contaminated &&
                    s_phase != Phase.Idle;
                bool needSpud = s_spudSpawned &&
                    (s_phase == Phase.ToBall ||
                     s_phase == Phase.Carry);
                if (needCapsule)
                    s_capsule = BuildActor(
                        "chemicalbarrel", "VatCapsule",
                        o["capsule_pos"] != null
                            ? Pos(o["capsule_pos"])
                            : s_spec.Ball);
                if (needSpud)
                    s_spud = BuildActor("chemicaldroid",
                        "VatSpud",
                        o["spud_pos"] != null
                            ? Pos(o["spud_pos"])
                            : s_spec.Spawn);
                TiltLever(s_startLever,
                    s_phase == Phase.Idle ||
                    s_phase == Phase.Contaminated
                        ? 0f : -35f);
                TiltLever(s_killLever,
                    s_phase == Phase.Dropping ||
                    s_phase == Phase.Contaminated
                        ? -35f : 0f);
                restored = 1;
                Debug.Log(kTag + " [D3Reconcile] vat " +
                    "phase=" + s_phase + " timer=" +
                    s_timer.ToString("F1") +
                    " spud=" + (s_spud != null) +
                    " capsule=" + (s_capsule != null));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " restore failed " +
                    "(fail open): " + ex.Message);
                degraded = 1;
            }
        }

        // Returns false to swallow damage to a vat switch.
        internal static bool OnDamage(Destroyable instance,
            DamageInfo di)
        {
            if (s_spec == null || instance == null)
                return true;
            Vector3 pos = instance.transform.position;
            float dStart = Vector3.Distance(pos, s_spec.StartPos);
            float dKill = Vector3.Distance(pos, s_spec.KillPos);
            bool isStart = dStart <= dKill;
            float nearest = isStart ? dStart : dKill;
            if (nearest > kSwitchMatchRadiusM)
                return true;
            // Nearest switch wins; the other (2.58 m away) never
            // cross-fires. Swallow so the carrier never explodes
            // and retries stay possible.
            if (isStart)
                OnStartSwitch();
            else
                OnKillSwitch();
            return false;
        }

        private static void TiltLever(GameObject lever, float deg)
        {
            if (lever == null)
                return;
            // One-piece tilt (keyframe anim is the named earmark;
            // D3 aObjPlayAnim frames 0-10 / 0-20 / reset 10-20).
            Vector3 e = lever.transform.eulerAngles;
            lever.transform.rotation = Quaternion.Euler(
                deg, e.y, 0f);
        }

        private static void OnStartSwitch()
        {
            if (s_phase == Phase.Contaminated)
            {
                Hud(s_spec.MsgLockdown);
                return;
            }
            if (s_phase != Phase.Idle)
            {
                Debug.Log(kTag + " START shot while " + s_phase +
                    "; D3 guard flag6 already true, ignored.");
                return;
            }
            Hud(s_spec.MsgStart);
            Hud("GUIDEBOT: \"Wait for the drone to pick " +
                "up the capsule and carry it over the " +
                "acid, then shoot the KILL switch.\"");
            TiltLever(s_startLever, -35f);
            s_phase = Phase.Producing;
            s_timer = 0f;
            s_ballSpawned = s_spudSpawned = false;
            s_overVatPrompted = false;
            Debug.Log(kTag + " START: producing capsule (" +
                s_spec.BallProdS + " s) + SPUD (" +
                s_spec.DroidProdS + " s).");
        }

        private static void OnKillSwitch()
        {
            if (s_phase == Phase.Contaminated)
            {
                Hud(s_spec.MsgLockdown);
                return;
            }
            if (s_phase == Phase.Idle || s_phase == Phase.Dropping)
            {
                Debug.Log(kTag + " KILL shot while " + s_phase +
                    "; D3 guard flag6 false, ignored.");
                return;
            }
            Hud(s_spec.MsgKill);
            TiltLever(s_killLever, -35f);
            TiltLever(s_startLever, 0f);
            if (s_spud != null)
            {
                UnityEngine.Object.Destroy(s_spud);
                s_spud = null;
            }
            if (s_capsule == null)
            {
                Hud("GUIDEBOT: \"Too soon -- the capsule " +
                    "was not over the acid yet. Shoot " +
                    "START and wait for the pickup.\"");
                ResetRetry("KILL before capsule produced");
                return;
            }
            if (s_phase != Phase.Carry)
            {
                Hud("GUIDEBOT: \"Too soon -- wait until " +
                    "the drone is carrying the capsule " +
                    "over the acid, then shoot KILL.\"");
                Debug.Log(kTag + " KILL early in phase " +
                    s_phase + "; capsule not over vat.");
                ResetRetry("KILL before carry");
                return;
            }
            s_phase = Phase.Dropping;
            s_timer = 0f;
            s_dropVel = 0f;
            Debug.Log(kTag + " KILL: SPUD destroyed, capsule " +
                "dropping at " + s_capsule.transform.position +
                " (vat centre " + s_spec.VatCentre + ").");
        }

        private static void ResetRetry(string why)
        {
            Debug.Log(kTag + " reset/retry: " + why);
            if (s_spud != null)
                UnityEngine.Object.Destroy(s_spud);
            if (s_capsule != null)
                UnityEngine.Object.Destroy(s_capsule);
            s_spud = s_capsule = null;
            s_overVatPrompted = false;
            TiltLever(s_startLever, 0f);
            TiltLever(s_killLever, 0f);
            s_phase = Phase.Idle;
        }

        private static bool MoveToward(GameObject go, Vector3 target,
            float dt)
        {
            if (go == null)
                return true;
            Vector3 pos = go.transform.position;
            Vector3 delta = target - pos;
            float dist = delta.magnitude;
            float step = kSpudSpeedMps * dt;
            if (dist <= step || dist < 0.05f)
            {
                go.transform.position = target;
                return true;
            }
            go.transform.position = pos + delta / dist * step;
            Vector3 flat = new Vector3(delta.x, 0f, delta.z);
            if (flat.sqrMagnitude > 0.01f)
                go.transform.rotation = Quaternion.LookRotation(
                    flat.normalized, Vector3.up);
            return false;
        }

        internal static void Tick(float dt)
        {
            if (s_spec == null)
                return;
            switch (s_phase)
            {
                case Phase.Producing:
                    s_timer += dt;
                    if (!s_ballSpawned &&
                        s_timer >= s_spec.BallProdS)
                    {
                        s_ballSpawned = true;
                        s_capsule = BuildActor("chemicalbarrel",
                            "VatCapsule", s_spec.Ball);
                        Debug.Log(kTag + " capsule produced at " +
                            s_spec.Ball);
                    }
                    if (!s_spudSpawned &&
                        s_timer >= s_spec.DroidProdS)
                    {
                        s_spudSpawned = true;
                        s_spud = BuildActor("chemicaldroid",
                            "VatSpud", s_spec.Spawn);
                        s_phase = Phase.ToBall;
                        Debug.Log(kTag + " SPUD produced at " +
                            s_spec.Spawn + "; flying to capsule.");
                    }
                    break;
                case Phase.ToBall:
                    if (MoveToward(s_spud, s_spec.Ball +
                            new Vector3(0f, 0.9f, 0f), dt))
                    {
                        Hud(s_spec.MsgPickup);
                        Hud("GUIDEBOT: \"Capsule picked up. " +
                            "Shoot the KILL switch while " +
                            "it is over the acid.\"");
                        // Dallas pickup goal uid 0
                        // (scripts 24/25 assign, 26 reads).
                        ScriptState.OnGoalCompleteExternal(
                            0, "vat_spud", 2);
                        s_phase = Phase.Carry;
                        Debug.Log(kTag + " SPUD picked up capsule; " +
                            "crossing the vat. Shoot KILL over " +
                            "the acid.");
                    }
                    break;
                case Phase.Carry:
                {
                    // Capsule hangs below SPUD; path Ball -> Cross
                    // -> Exit at capsule height.
                    Vector3 spudTarget =
                        (Vector3.Distance(
                            s_capsule.transform.position,
                            s_spec.Cross) > 0.4f &&
                         !s_crossed)
                            ? s_spec.Cross + new Vector3(0f, 0.9f, 0f)
                            : s_spec.Exit + new Vector3(0f, 0.9f, 0f);
                    if (!s_crossed &&
                        Vector3.Distance(
                            s_capsule.transform.position,
                            s_spec.Cross) <= 0.4f)
                        s_crossed = true;
                    if (!s_overVatPrompted &&
                        s_capsule != null)
                    {
                        float dx = s_capsule.transform.position.x -
                            s_spec.VatCentre.x;
                        float dz = s_capsule.transform.position.z -
                            s_spec.VatCentre.z;
                        if (dx * dx + dz * dz <=
                            s_spec.VatRadius * s_spec.VatRadius)
                        {
                            s_overVatPrompted = true;
                            Hud("GUIDEBOT: \"Capsule over " +
                                "the acid -- shoot KILL " +
                                "now!\"");
                            Debug.Log(kTag + " capsule over " +
                                "vat; KILL prompt shown.");
                        }
                    }
                    bool done = MoveToward(s_spud, spudTarget, dt);
                    if (s_capsule != null && s_spud != null)
                        s_capsule.transform.position =
                            s_spud.transform.position +
                            new Vector3(0f, -0.9f, 0f);
                    if (done && s_crossed)
                    {
                        // Dallas goto-room goal uid 1
                        // (script 26 assigns, 27 reads:
                        // delete drone/capsule, matcens
                        // off, flag/HUD).
                        ScriptState.OnGoalCompleteExternal(
                            1, "vat_spud", 2);
                        Hud(s_spec.MsgLeft);
                        Hud("GUIDEBOT: \"Too late -- shoot " +
                            "KILL while the capsule is " +
                            "over the acid. Try START " +
                            "again.\"");
                        ResetRetry("SPUD reached KILLroom side");
                        s_crossed = false;
                    }
                    break;
                }
                case Phase.Dropping:
                {
                    s_timer += dt;
                    if (s_capsule == null)
                    {
                        ResetRetry("capsule gone while dropping");
                        break;
                    }
                    s_dropVel += kCapsuleGravity * dt;
                    Vector3 p = s_capsule.transform.position;
                    p.y -= s_dropVel * dt;
                    s_capsule.transform.position = p;
                    float dx = p.x - s_spec.VatCentre.x;
                    float dz = p.z - s_spec.VatCentre.z;
                    bool overVat = dx * dx + dz * dz <=
                        s_spec.VatRadius * s_spec.VatRadius;
                    if (overVat && p.y <= s_spec.VatCentre.y + 0.5f)
                    {
                        Contaminate();
                    }
                    else if (p.y <= s_spec.VatCentre.y - 2f ||
                             s_timer >= s_spec.DetachedExplodeS)
                    {
                        Hud("GUIDEBOT: \"The capsule " +
                            "missed the acid. Shoot START " +
                            "and drop it over the vat.\"");
                        Debug.Log(kTag + " capsule missed the " +
                            "acid (overVat=" + overVat + ", t=" +
                            s_timer.ToString("F1") +
                            " s); detached explosion, retry.");
                        ResetRetry("capsule missed acid");
                        s_crossed = false;
                    }
                    break;
                }
            }
        }

        private static bool s_crossed;

        private static void Contaminate()
        {
            s_phase = Phase.Contaminated;
            s_crossed = false;
            Hud(s_spec.MsgContamination);
            Debug.Log(kTag + " CONTAMINATION: capsule in acid " +
                "at " + s_capsule.transform.position +
                "; breaking window glass scripted, firing " +
                "spewers/fields/goals/script root " +
                s_spec.ContaminationScript + ".");
            if (s_capsule != null)
            {
                UnityEngine.Object.Destroy(s_capsule);
                s_capsule = null;
            }
            // Chemical explosion breaks the window: fly-in access
            // from Chemical Control into the vat room opens.
            GlassGuard.ScriptedBreak(s_spec.Panes);
            // Scripted-lighting trigger volume (Dec 18 2026):
            // the ball is the type-11 clutter object the
            // AcidVat Dallas guard tests; fire the face-swap
            // schedules + fog wave attached to that volume.
            ScriptedFaceSwaps.StartExternalTrigger(
                s_spec.VatTriggerName);
            RoomFog.StartExternalTrigger(s_spec.VatTriggerName);
            SpewerState.ObserveExternal(s_spec.VatCentre);
            ForcefieldGates.ObserveExternal(s_spec.VatCentre);
            LevelGoals.ObserveExternal(s_spec.VatCentre);
            if (s_spec.ContaminationScript >= 0)
            {
                ScriptState.SetFlagExternal(7, 1f);
                // Capsule is the type-11 clutter object
                // AcidVat's qObjType guard tests.
                ScriptState.FireRootExternal(
                    s_spec.ContaminationScript, 11,
                    "vat_capsule");
            }
        }
    }

    public class VatChainDriver : MonoBehaviour
    {
        private void Update()
        {
            try { VatChain.Tick(Time.deltaTime); }
            catch (Exception ex)
            {
                Debug.Log("[VatChain] driver failed: " + ex);
                enabled = false;
            }
        }
    }
}
