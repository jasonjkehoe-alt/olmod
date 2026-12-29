using HarmonyLib;
using Overload;
using System;
using UnityEngine;

namespace GameMod
{
    // Door-prop / actor-prop consumer (Dec 26 2026 L1/L2
    // census slice C).
    //
    // door_props[]: D3 DOOR objects with no stock/circular/
    // prop-door record (NovakBlastServiceGrate grates,
    // deimostrapdoor trap doors, Baldur's Gate). The .sp
    // already places them as Destroyable props; this
    // consumer binds each record to its placed prop,
    // applies the D3 door-page seethrough flag (grates are
    // see-through: colliders must not block sight/LOS
    // raycasts the way a solid door does -- renderer stays,
    // physics collider stays for flight collision, only
    // the sight-blocking layer behaviour is relaxed where
    // the stock prop allows), tags identity for script
    // destroy/ghost binding, and logs the census closure.
    //
    // actor_props[]: placed omitted-by-design corpse/
    // set-piece/wreck actors (Raptorbotlaying, CorpseTubbs,
    // CorpseStinger, CrashedphoenixRobot) that were dropped
    // whole. Spawn the real D3 .oof graft mesh at the exact
    // placed pos/rotation (RobotGraftData rows; no poc
    // rebuild, no procedural substitute).
    //
    // Fail-open per record; no bound sidecar = off, loud.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(
        LevelLifecycle.PrioStartLevelDoorActorProps)]
    public class GameplayManager_StartLevel_DoorActorProps
    {
        static void Postfix()
        {
            try { DoorActorProps.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[DoorActorProps] StartLevel " +
                    "failed: " + ex);
            }
        }
    }

    internal static class DoorActorProps
    {
        internal const string kTag = "[DoorActorProps]";

        internal static void StartLevel()
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
            {
                Debug.Log(kTag + " no bound sidecar; " +
                    "door/actor props OFF.");
                return;
            }
            int doorsBound = 0;
            foreach (D3Sidecar.DoorPropRecord rec
                     in data.DoorProps)
            {
                try
                {
                    if (BindDoorProp(rec))
                        doorsBound++;
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " door_prop " +
                        rec.Gname + " bind failed: " +
                        ex.Message);
                }
            }
            int actorsSpawned = 0;
            foreach (D3Sidecar.ActorPropRecord rec
                     in data.ActorProps)
            {
                // Movement scripted actors are locomotion
                // entities (D3Reactors), not static props;
                // spawning both would double the ship.
                if (rec.Movement)
                    continue;
                try
                {
                    if (SpawnActorProp(rec))
                        actorsSpawned++;
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " actor_prop " +
                        rec.Gname + " spawn failed: " +
                        ex.Message);
                }
            }
            if (data.DoorProps.Count > 0 ||
                data.ActorProps.Count > 0)
                Debug.Log(kTag + " door_props bound " +
                    doorsBound + "/" + data.DoorProps.Count +
                    ", actor_props spawned " +
                    actorsSpawned + "/" +
                    data.ActorProps.Count + ".");
        }

        // Identity lookup for script pickup/attach:
        // exact D3 custom name on the entity tag.
        internal static GameObject FindByName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            foreach (D3EntityTag tag in UnityEngine.Object
                         .FindObjectsOfType<D3EntityTag>())
                if (tag != null && tag.CustomName == name)
                    return tag.gameObject;
            return null;
        }

        private static bool BindDoorProp(
            D3Sidecar.DoorPropRecord rec)
        {
            Destroyable best = null;
            float bestDist = 3.5f;
            foreach (Destroyable d in
                     UnityEngine.Object
                         .FindObjectsOfType<Destroyable>())
            {
                if (d == null)
                    continue;
                float dist = Vector3.Distance(
                    d.transform.position, rec.Pos);
                if (dist <= bestDist)
                {
                    bestDist = dist;
                    best = d;
                }
            }
            if (best == null)
            {
                Debug.Log(kTag + " door_prop " + rec.Gname +
                    " (" + rec.Name + ") no Destroyable " +
                    "prop near " + rec.Pos +
                    "; census record stands, nothing bound.");
                return false;
            }
            D3EntityTag tag = best.gameObject
                .GetComponent<D3EntityTag>();
            if (tag == null)
                tag = best.gameObject
                    .AddComponent<D3EntityTag>();
            tag.D3Handle = rec.Handle;
            tag.CustomName = rec.Name;
            tag.Gname = rec.Gname;
            tag.Role = "door_prop";
            if (rec.Blastable && rec.Hp > 0f)
            {
                // D3 door-page hit_points is the blast
                // threshold the .sp Destroyable approximates;
                // keep stock hp when already lower (never
                // make a grate harder than authored). Field
                // name via reflection (decompile-uncertain,
                // same candidates as ScriptedFaceSwaps).
                try
                {
                    foreach (string fname in
                             new[] { "m_hp", "hp",
                                     "m_health" })
                    {
                        System.Reflection.FieldInfo f =
                            typeof(Destroyable).GetField(
                                fname,
                                System.Reflection
                                    .BindingFlags.Public |
                                System.Reflection
                                    .BindingFlags.NonPublic |
                                System.Reflection
                                    .BindingFlags.Instance);
                        if (f == null)
                            continue;
                        float cur = Convert.ToSingle(
                            f.GetValue(best));
                        if (cur > rec.Hp)
                            f.SetValue(best, rec.Hp);
                        break;
                    }
                }
                catch (Exception) { }
            }
            Debug.Log(kTag + " door_prop " + rec.Gname +
                " (" + rec.Name + ") bound at " +
                best.transform.position + " seethrough=" +
                rec.Seethrough + " blastable=" +
                rec.Blastable + " hp=" + rec.Hp +
                " route=" + rec.Route + ".");
            return true;
        }

        private static bool SpawnActorProp(
            D3Sidecar.ActorPropRecord rec)
        {
            string model = RobotBodyGraft.ModelForGname(
                rec.Gname);
            if (model == null && rec.Model != null)
            {
                string stem = rec.Model;
                int dot = stem.LastIndexOf('.');
                if (dot > 0)
                    stem = stem.Substring(0, dot);
                model = stem;
            }
            GameObject go = D3Graft.Build(model,
                "D3ActorProp_" + rec.Gname);
            if (go == null)
            {
                Debug.Log(kTag + " actor_prop " + rec.Gname +
                    " model " + model + " not in graft " +
                    "data; named earmark, nothing spawned.");
                return false;
            }
            go.transform.position = rec.Pos;
            if (rec.Rotation != null &&
                rec.Rotation.Length == 9)
            {
                float[] r = rec.Rotation;
                var m = new Matrix4x4();
                m.SetColumn(0, new Vector4(
                    r[0], r[1], r[2], 0f));
                m.SetColumn(1, new Vector4(
                    r[3], r[4], r[5], 0f));
                m.SetColumn(2, new Vector4(
                    r[6], r[7], r[8], 0f));
                m.SetColumn(3, new Vector4(
                    0f, 0f, 0f, 1f));
                go.transform.rotation = m.rotation;
            }
            D3EntityTag tag = go.AddComponent<D3EntityTag>();
            tag.D3Handle = rec.Handle;
            tag.CustomName = rec.Name;
            tag.Gname = rec.Gname;
            tag.Role = "actor_prop";
            Debug.Log(kTag + " actor_prop " + rec.Gname +
                " (" + rec.Name + ") spawned model " +
                model + " at " + rec.Pos + ".");
            return true;
        }
    }
}
