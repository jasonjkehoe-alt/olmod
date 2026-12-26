// D3Reactors.cs -- Dec 24 2026 reactor/goals/timers slice.
//
// General BUILDING-object consumer: sidecar building_objects[]
// (otype 16, converter d3_vehicles.build_building_object_records)
// consumer_active records become real scene entities wearing the
// real D3 .oof graft model (ReactorGraftData via D3Graft), a
// box collider from model dims, and a stock Destroyable
// (ExplodeType.NONE, never REACTOR: stock reactor objective /
// exit countdown must not hijack the Dallas script) whose hp
// mirrors the ScriptState store shields. No level/name/coordinate
// literals: identity, hp, model, pos, rotation all ride the
// sidecar record.
//
// Damage truth: the store Shields dict is authoritative.
// ScriptState seeds it from initial_shields before level_start
// roots fire, feeds Destroyable hp drops back in, fires the
// Dallas threshold/destroyed roots (object_activation
// EVT_COLLIDE with object_shields guards) once per crossing,
// and this file mirrors store -> Destroyable hp/invulnerable
// each tick so player weapons, splash and script damage all
// converge on one pool. Objective-bot DPS (converter
// extra.objective_dps from table.gam battery) is applied by
// the ScriptState objective driver as a named approximation
// (no projectile visual yet; earmark in slice report).
//
// HUD: own OnGUI driver, independent of D3Hud enable state.
// Reactor percent block only after aCustomReactorDisplayInit
// (store.ReactorDisplayInit), percent = ceil(shields/initial
// *100) exactly as level5.cpp aCustomReactorDisplayUpdate,
// red text, label from sidecar .msg. Timer countdown only
// while store.ShownTimerId names an armed timer
// (aTimerShow); expires/cancels hide it. Placement/feel are
// flight-owed (earmark), data is D3-true.

using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    internal static class D3Reactors
    {
        internal const string kTag = "[D3Reactors]";

        internal class Entity
        {
            public string Name;
            public string Gname;
            public string Model;
            public float InitialShields;
            public Vector3 Pos;
            public GameObject Go;
            public Destroyable Destroyable;
            public float LastHp;
            public bool AnimOn;
            public bool Damageable = true;
            public bool DestroyedVisualApplied;
            public Light Glow;
            public List<Material> GlowMats =
                new List<Material>();
        }

        private static readonly List<Entity> s_entities =
            new List<Entity>();
        private static GameObject s_driver;

        internal static List<Entity> Entities
        {
            get { return s_entities; }
        }

        internal static Entity ByName(string name)
        {
            if (name == null) return null;
            foreach (Entity e in s_entities)
                if (e.Name == name) return e;
            return null;
        }

        internal static Entity ByDestroyable(Destroyable d)
        {
            if (d == null) return null;
            foreach (Entity e in s_entities)
                if (e.Destroyable == d) return e;
            return null;
        }

        // Parse building_objects[] from the bound sidecar root.
        // Fail-open per record; absent section = no entities
        // (older sidecars, bad control).
        internal static List<Entity> ParseRecords()
        {
            var outList = new List<Entity>();
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.Root == null)
                    return outList;
                JArray arr = data.Root["building_objects"]
                    as JArray;
                if (arr == null) return outList;
                foreach (JToken tok in arr)
                {
                    JObject rec = tok as JObject;
                    if (rec == null) continue;
                    bool active = rec["consumer_active"] != null &&
                        rec["consumer_active"].Type ==
                            JTokenType.Boolean &&
                        rec["consumer_active"].Value<bool>();
                    if (!active) continue;
                    // Dec 26 fixall slice B: owner-attributed
                    // buildings (LT poc composite / subway
                    // vehicles) already render elsewhere; a
                    // graft here would double them.
                    string owner = (string)rec["consumer_owner"];
                    if (!string.IsNullOrEmpty(owner) &&
                        owner != "building_graft")
                        continue;
                    string name = (string)rec["name"];
                    string model = (string)rec["model"];
                    float hp = rec["initial_shields"] != null
                        ? rec["initial_shields"].Value<float>()
                        : 0f;
                    JArray pos = rec["pos"] as JArray;
                    if (string.IsNullOrEmpty(name) ||
                        string.IsNullOrEmpty(model) || hp <= 0f ||
                        pos == null || pos.Count != 3)
                    {
                        Debug.Log(kTag + " building_object " +
                            name + " consumer_active but " +
                            "name/model/hp/pos unresolved; " +
                            "skipped fail-open.");
                        continue;
                    }
                    var e = new Entity
                    {
                        Name = name,
                        Gname = (string)rec["gname"],
                        Model = model,
                        InitialShields = hp,
                        Pos = new Vector3(
                            pos[0].Value<float>(),
                            pos[1].Value<float>(),
                            pos[2].Value<float>()),
                        LastHp = hp,
                    };
                    outList.Add(e);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " parse failed (fail open): " +
                    ex.Message);
            }
            return outList;
        }

        // Rotation: raw D3 3x3 matrix rows are right/up/forward
        // in D3 coords (x right, y up, z forward); Overload/
        // Unity is x right, y up, z forward with mirrored
        // handedness in the converter position map, so the
        // forward row negates. Control: L5 reactors are
        // yaw-only (up row ~[0,1,0]); yaw sign is the only
        // degree that matters and flight verdict is owed
        // (earmark). Identity when absent/malformed.
        internal static Quaternion RotationFromMatrix(
            JArray rot)
        {
            try
            {
                if (rot == null || rot.Count != 9)
                    return Quaternion.identity;
                var right = new Vector3(
                    rot[0].Value<float>(), rot[1].Value<float>(),
                    rot[2].Value<float>());
                var up = new Vector3(
                    rot[3].Value<float>(), rot[4].Value<float>(),
                    rot[5].Value<float>());
                var fwd = new Vector3(
                    -rot[6].Value<float>(),
                    -rot[7].Value<float>(),
                    -rot[8].Value<float>());
                if (fwd.sqrMagnitude < 0.5f ||
                    up.sqrMagnitude < 0.5f)
                    return Quaternion.identity;
                return Quaternion.LookRotation(
                    fwd.normalized, up.normalized);
            }
            catch (Exception)
            {
                return Quaternion.identity;
            }
        }

        private static bool recDamageable(
            D3Sidecar.SidecarData data, string name)
        {
            try
            {
                JArray arr = data != null && data.Root != null
                    ? data.Root["building_objects"] as JArray
                    : null;
                if (arr == null) return true;
                foreach (JToken tok in arr)
                {
                    JObject rec = tok as JObject;
                    if (rec == null ||
                        (string)rec["name"] != name)
                        continue;
                    JToken d = rec["damageable"];
                    return d == null ||
                        d.Type != JTokenType.Boolean ||
                        d.Value<bool>();
                }
            }
            catch (Exception) { }
            return true;
        }

        // Build entities. Called by ScriptState.StartLevel
        // BEFORE level_start roots fire (display init /
        // timer_show / ai_team observe seeded shields), and
        // re-called after v2 restore to mirror restored hp.
        internal static void StartLevel(
            ScriptStateCore.Store store, bool v2Restore)
        {
            foreach (Entity e in s_entities)
                if (e.Go != null)
                    UnityEngine.Object.Destroy(e.Go);
            s_entities.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            List<Entity> records = ParseRecords();
            if (records.Count == 0)
            {
                Debug.Log(kTag + " no consumer_active " +
                    "building_objects; reactor consumer OFF.");
                return;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            JArray arr = data != null && data.Root != null
                ? data.Root["building_objects"] as JArray
                : null;
            foreach (Entity e in records)
            {
                try
                {
                    GameObject go = D3Graft.Build(e.Model,
                        "D3Building_" + e.Name);
                    if (go == null)
                    {
                        Debug.Log(kTag + " " + e.Name +
                            " graft model " + e.Model +
                            " unavailable; entity skipped " +
                            "(named earmark, no placeholder).");
                        continue;
                    }
                    go.transform.position = e.Pos;
                    // rotation from its own record
                    if (arr != null)
                        foreach (JToken tok in arr)
                        {
                            JObject rec = tok as JObject;
                            if (rec != null &&
                                (string)rec["name"] == e.Name)
                            {
                                go.transform.rotation =
                                    RotationFromMatrix(
                                        rec["rotation"] as JArray);
                                break;
                            }
                        }
                    float shields = e.InitialShields;
                    if (store != null)
                    {
                        float saved;
                        if (v2Restore &&
                            store.Shields.TryGetValue(e.Name,
                                out saved))
                            shields = saved;
                        else if (!store.Shields.ContainsKey(
                                     e.Name))
                            store.Shields[e.Name] =
                                e.InitialShields;
                        else
                            shields = store.Shields[e.Name];
                    }
                    // Collider from graft dims when carried,
                    // else generic size; box centred on pos.
                    Vector3 size = new Vector3(12f, 16f, 12f);
                    if (arr != null)
                        foreach (JToken tok in arr)
                        {
                            JObject rec = tok as JObject;
                            if (rec == null ||
                                (string)rec["name"] != e.Name)
                                continue;
                            JArray dims = rec["dims_m"] as JArray;
                            if (dims != null && dims.Count == 3)
                                size = new Vector3(
                                    Math.Max(2f,
                                        dims[0].Value<float>()),
                                    Math.Max(2f,
                                        dims[1].Value<float>()),
                                    Math.Max(2f,
                                        dims[2].Value<float>()));
                            break;
                        }
                    BoxCollider col =
                        go.AddComponent<BoxCollider>();
                    col.size = size;
                    col.center = new Vector3(0f, size.y * 0.25f,
                        0f);
                    Destroyable dest =
                        go.AddComponent<Destroyable>();
                    dest.m_explode_type =
                        Destroyable.ExplodeType.NONE;
                    dest.m_hp_starting = e.InitialShields;
                    dest.m_hp = Math.Max(0f, shields);
                    // Dec 26 fixall slice B: unaddressed
                    // scenery buildings (rockpile, commtower,
                    // lava planes) are solid + invulnerable;
                    // only Dallas/goal-addressed buildings
                    // (damageable=true, absent = legacy true)
                    // take weapon damage.
                    bool damageable =
                        recDamageable(data, e.Name);
                    e.Damageable = damageable;
                    dest.m_invulnerable = !damageable ||
                        ScriptStateCore.DamageBlocked(store,
                            e.Name, ScriptState.NowExternal());
                    dest.m_alive = shields > 0f;
                    dest.m_special_index = -1;
                    e.Go = go;
                    e.Destroyable = dest;
                    BuildGlow(e, go, size);
                    e.LastHp = dest.m_hp;
                    s_entities.Add(e);
                    ApplyDestroyedVisual(e, shields);
                    Debug.Log(kTag + " building entity " +
                        e.Name + " (" + e.Gname + ") model=" +
                        e.Model + " shields=" + shields + "/" +
                        e.InitialShields + " pos=" + e.Pos +
                        " size=" + size + ".");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " build " + e.Name +
                        " failed (fail open): " + ex.Message);
                }
            }
            if (s_entities.Count > 0)
            {
                s_driver = new GameObject("D3ReactorsDriver");
                s_driver.AddComponent<D3ReactorsDriver>();
            }
        }

        // Lit state (Dec 25 2026): graft materials clear
        // emission (SwitchGraft.MaterialFor), so the real
        // D3 blue-flare $facing rectangles rendered dark
        // and no light existed -- reactors "not on".
        // Clone flare/glow/matcen-textured materials per
        // entity, drive emission from the same texture,
        // add a point light coloured by texture name
        // (blue flare -> blue). On/off follows Dallas
        // play_anim (SetAnimState); pulse is presentation
        // earmark, flight judges intensity.
        private static void BuildGlow(Entity e, GameObject go,
            Vector3 size)
        {
            try
            {
                Color col = Color.white;
                bool any = false;
                foreach (MeshRenderer mr in
                         go.GetComponentsInChildren
                             <MeshRenderer>(true))
                {
                    Material[] mats = mr.sharedMaterials;
                    bool changed = false;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        Material m = mats[i];
                        if (m == null || m.mainTexture == null)
                            continue;
                        string tn = (m.name + " " +
                            m.mainTexture.name)
                            .ToLowerInvariant();
                        if (!tn.Contains("flare") &&
                            !tn.Contains("glow") &&
                            !tn.Contains("matcen"))
                            continue;
                        Material clone = new Material(m);
                        clone.name = m.name + "_lit_" + e.Name;
                        if (clone.HasProperty("_EmissionMap"))
                            clone.SetTexture("_EmissionMap",
                                m.mainTexture);
                        if (clone.HasProperty("_EmissionColor"))
                            clone.SetColor("_EmissionColor",
                                Color.black);
                        clone.EnableKeyword("_EMISSION");
                        mats[i] = clone;
                        e.GlowMats.Add(clone);
                        changed = true;
                        any = true;
                        if (tn.Contains("blue"))
                            col = new Color(0.35f, 0.6f, 1f);
                        else if (tn.Contains("red"))
                            col = new Color(1f, 0.35f, 0.25f);
                        else if (tn.Contains("green"))
                            col = new Color(0.35f, 1f, 0.5f);
                    }
                    if (changed)
                        mr.sharedMaterials = mats;
                }
                if (!any)
                    return;
                var lightGo = new GameObject("D3BuildingGlow");
                lightGo.transform.SetParent(go.transform, false);
                lightGo.transform.localPosition =
                    new Vector3(0f, size.y * 0.25f, 0f);
                Light li = lightGo.AddComponent<Light>();
                li.type = LightType.Point;
                li.color = col;
                li.range = Math.Max(size.x, size.z) * 2.2f;
                li.intensity = 0f;
                li.enabled = false;
                e.Glow = li;
                Debug.Log(kTag + " " + e.Name + " glow built: " +
                    e.GlowMats.Count + " emission material(s), " +
                    "light range=" + li.range + " (off until " +
                    "Dallas play_anim).");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " glow build " + e.Name +
                    " failed (fail open): " + ex.Message);
            }
        }

        // Pure (verifier) Dec 26 S1: a destroyed
        // building/reactor (shields<=0) is neither
        // solid nor visible. Before: load rebuilt mesh
        // + solid BoxCollider with m_alive=false only
        // -- a solid invisible-HP reactor.
        internal static bool ReactorSolid(float shields)
        {
            return shields > 0f;
        }
        private static void ApplyDestroyedVisual(
            Entity e, float shields)
        {
            bool solid = ReactorSolid(shields);
            if (e.Go == null) return;
            if (!solid && !e.DestroyedVisualApplied)
            {
                e.DestroyedVisualApplied = true;
                foreach (Renderer r in e.Go
                             .GetComponentsInChildren
                                 <Renderer>(true))
                    r.enabled = false;
                foreach (Collider c in e.Go
                             .GetComponentsInChildren
                                 <Collider>(true))
                    c.enabled = false;
                if (e.Glow != null)
                    e.Glow.enabled = false;
                e.AnimOn = false;
                Debug.Log(kTag + " " + e.Name +
                    " destroyed (shields=" + shields +
                    "): renderers+colliders OFF " +
                    "(non-solid, invisible).");
            }
            else if (solid && e.DestroyedVisualApplied)
            {
                // Shields restored above zero (script
                // revive): bring it back.
                e.DestroyedVisualApplied = false;
                foreach (Renderer r in e.Go
                             .GetComponentsInChildren
                                 <Renderer>(true))
                    r.enabled = true;
                foreach (Collider c in e.Go
                             .GetComponentsInChildren
                                 <Collider>(true))
                    c.enabled = true;
                Debug.Log(kTag + " " + e.Name +
                    " shields back above zero: " +
                    "renderers+colliders ON.");
            }
        }

        internal static void SetAnimState(string name, bool on)
        {
            Entity e = ByName(name);
            if (e == null)
                return;
            if (e.AnimOn != on)
                Debug.Log(kTag + " " + name + " anim/lit " +
                    (on ? "ON (Dallas play_anim loop)"
                        : "OFF (Dallas play_anim stop)"));
            e.AnimOn = on;
        }

        internal static void TickVisuals()
        {
            foreach (Entity e in s_entities)
            {
                bool alive = e.Destroyable != null &&
                    e.Destroyable.m_alive;
                bool on = e.AnimOn && alive;
                float pulse = on
                    ? 0.85f + 0.3f * Mathf.Sin(
                        Time.time * 2.4f +
                        e.Pos.x * 0.01f)
                    : 0f;
                if (e.Glow != null)
                {
                    e.Glow.enabled = on;
                    e.Glow.intensity = 1.6f * pulse;
                }
                foreach (Material m in e.GlowMats)
                    if (m != null &&
                        m.HasProperty("_EmissionColor"))
                        m.SetColor("_EmissionColor",
                            Color.white * (1.4f * pulse));
            }
        }

        // Mirror store shields -> Destroyable hp/invulnerable.
        // Hp drops caused by stock damage are read back by
        // ScriptState before this runs (Tick order), so this
        // never resurrects damage the player just dealt.
        internal static void SyncFromStore(
            ScriptStateCore.Store store, float now)
        {
            if (store == null) return;
            foreach (Entity e in s_entities)
            {
                if (e.Destroyable == null) continue;
                float shields;
                if (!store.Shields.TryGetValue(e.Name,
                        out shields))
                    shields = e.InitialShields;
                e.Destroyable.m_hp = Math.Max(0f, shields);
                e.Destroyable.m_invulnerable =
                    !e.Damageable ||
                    ScriptStateCore.DamageBlocked(store, e.Name,
                        now);
                e.Destroyable.m_alive = shields > 0f;
                e.LastHp = e.Destroyable.m_hp;
                ApplyDestroyedVisual(e, shields);
            }
        }

        internal static string ReactorHudText(
            ScriptStateCore.Store store)
        {
            if (store == null || !store.ReactorDisplayInit ||
                s_entities.Count == 0)
                return null;
            string label = store.ReactorDisplayLabel;
            if (string.IsNullOrEmpty(label))
                label = "Reactors:";
            string text = label;
            for (int i = 0; i < s_entities.Count; i++)
            {
                Entity e = s_entities[i];
                float shields;
                if (!store.Shields.TryGetValue(e.Name,
                        out shields))
                    shields = e.InitialShields;
                text += "\n " + (i + 1) + ": " +
                    ScriptStateCore.ReactorPercent(shields,
                        e.InitialShields) + "%";
            }
            return text;
        }

        internal static string TimerHudText(
            ScriptStateCore.Store store, float now)
        {
            if (store == null || store.ShownTimerId < 0)
                return null;
            float due;
            if (!store.ArmedTimers.TryGetValue(
                    store.ShownTimerId, out due))
                return null;
            float remaining = due - now;
            if (remaining < 0f) return null;
            return ScriptStateCore.FormatTimer(remaining);
        }
    }

    internal class D3ReactorsDriver : MonoBehaviour
    {
        private GUIStyle s_style;
        private GUIStyle s_timerStyle;

        private void OnGUI()
        {
            try
            {
                if (!LevelSession.InGameplay())
                    return;
                ScriptStateCore.Store store =
                    ScriptState.StoreExternal();
                if (store == null) return;
                float now = ScriptState.NowExternal();
                string reactor = D3Reactors.ReactorHudText(store);
                string timer = D3Reactors.TimerHudText(store,
                    now);
                if (reactor == null && timer == null)
                    return;
                if (s_style == null)
                {
                    s_style = new GUIStyle(GUI.skin.label);
                    s_style.fontSize = 18;
                    s_style.normal.textColor = Color.red;
                    s_timerStyle = new GUIStyle(GUI.skin.label);
                    s_timerStyle.fontSize = 28;
                    s_timerStyle.alignment =
                        TextAnchor.MiddleCenter;
                    s_timerStyle.normal.textColor = Color.red;
                }
                if (reactor != null)
                    GUI.Label(new Rect(24f, 120f, 260f, 180f),
                        reactor, s_style);
                if (timer != null)
                    GUI.Label(new Rect(Screen.width / 2f - 100f,
                        36f, 200f, 44f), timer, s_timerStyle);
            }
            catch (Exception)
            {
                // HUD fail-open: never break gameplay.
            }
        }
    }
}
