using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // D3 switch graft (Dec 22 2026, Jason L3 flight: RadioDoor
    // switches "still the exact same overload switches. And
    // they don't work").
    //
    // Root cause chain, measured in the flight log: the Dec 22
    // OnSwitchHit dispatch DID fire (RadioDoorSwitch1 root 17,
    // door unlock correctly guard-held for switch2), but the
    // carrier is the stock SWITCH_ONETIME button -- no D3 model
    // in the poc for lukeleverswitch/handleswitch/
    // forcefieldswitch/tntswitches/switch10-50/matcenswitches/
    // purgetorchswitch/cedbutton (converter SWITCH_TAXONOMY
    // carrier "stock" placeholder since Dec 13), play_anim
    // physical_active=false (anim_carrier no_carrier) so the
    // lever never moved, and AmbSwitch3 clip lookup failed
    // ("not in any loaded bundle") because ScriptSounds only
    // searched loaded bundles long after PostLoadCleanup
    // unloaded the poc (Buddybot reskin failure shape). Hit
    // with no look, no motion, no sound reads as dead.
    //
    // Fix, general, no level hardcode, no poc rebuild, no
    // reconvert (works on live sidecars):
    //  - Exact D3 switch geometry (SwitchGraftData, generated
    //    from the .oof models, scale 0.20) grafted onto every
    //    stock-carrier switch at StartLevel; stock renderers
    //    hidden only after the graft builds. Textures are the
    //    real D3 textures from the poc bundle
    //    (prop_tex_<name>), preloaded + cached in a
    //    PostLoadCleanup Prefix while the bundle is loaded.
    //    Missing poc textures (blueplasma, cedlogo,
    //    metalpanel02/06/07x, p-covfloor3) fall back to the
    //    donor material untextured, logged -- named earmark.
    //  - Dallas aObjPlayAnim now drives the graft hierarchy
    //    (moving_smN parts, KeyframePlayer tracks): ScriptState
    //    marks graft play_anim physical and routes no_carrier
    //    play_anim here. Lever throws 0->2 over the Dallas
    //    2 s, toggles flip per their var guards.
    //  - Bump/touch: D3 qObjIsPlayerOrPlayerWeapon guards
    //    (GoodieRoomSwitch, FirstOutsideDoorSw, L10/L14 mine
    //    switches) allow bump OR shoot; qObjIsPlayerWeapon
    //    guards (RadioDoorLock, RadioToggle, DataTransfer)
    //    are shoot-only. The converter collapsed both to
    //    event_is_player; the Dallas guard text in the sidecar
    //    still distinguishes them, and ScriptState now
    //    evaluates it. A proximity driver edge-triggers bump
    //    dispatch for bound switches; weapon-only roots
    //    guard-hold on bump and are NOT consumed.
    //  - ScriptSounds preloads its clips the same way, so
    //    AmbSwitch sounds actually play.
    //
    // Fail-open per switch: missing model/texture/bundle =
    // stock switch stands, logged. Cooling Control switches
    // have no D3 model in the taxonomy (model null) and stay
    // stock -- named earmark.
    internal static class SwitchGraft
    {
        internal const string kTag = "[D3SwitchGraft]";
        private const float kMatchToleranceM = 2.0f;
        private const float kBumpRadiusM = 1.5f;
        private const float kBumpRearmM = 2.1f;

        internal class Bound
        {
            public D3Sidecar.SwitchRecord Record;
            public Destroyable Dest;
            public Transform GraftRoot;
            public bool InsideBump;
            public bool BumpLatched;
        }

        private static readonly List<Bound> s_bound =
            new List<Bound>();
        private static readonly Dictionary<string, Texture2D>
            s_textures = new Dictionary<string, Texture2D>();
        private static readonly Dictionary<string, Material>
            s_materials = new Dictionary<string, Material>();
        private static readonly Dictionary<string, Mesh>
            s_meshes = new Dictionary<string, Mesh>();
        private static Material s_donor;
        private static Material s_antliteDonor;
        private static GameObject s_driver;

        // Pure model lookup (offline-verifier driven).
        internal static SwitchGraftData.Model ModelFor(
            string modelName)
        {
            if (string.IsNullOrEmpty(modelName))
                return null;
            string key = modelName.ToLowerInvariant();
            foreach (SwitchGraftData.Model m in
                     SwitchGraftData.Models)
                if (m.Name == key)
                    return m;
            return null;
        }

        internal static bool IsGraftable(string modelName)
        {
            return ModelFor(modelName) != null;
        }

        // PostLoadCleanup Prefix: poc bundle still loaded.
        // Cache every switch texture + donor materials so the
        // StartLevel graft (after bundle unload) finds them.
        internal static void Preload()
        {
            s_textures.Clear();
            s_materials.Clear();
            s_donor = null;
            s_antliteDonor = null;
            var wanted = new HashSet<string>();
            foreach (SwitchGraftData.Model m in
                     SwitchGraftData.Models)
                foreach (string t in m.Textures)
                {
                    string key = t.ToLowerInvariant()
                        .Replace(' ', '_');
                    wanted.Add("prop_tex_" + key);
                    wanted.Add(key);
                }
            int found = 0;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                foreach (string name in wanted)
                {
                    if (s_textures.ContainsKey(name))
                        continue;
                    Texture2D tex =
                        bundle.LoadAsset<Texture2D>(name);
                    if (tex != null)
                    {
                        s_textures[name] = tex;
                        found++;
                    }
                }
                if (s_donor == null)
                    s_donor = bundle.LoadAsset<Material>(
                        "mat_prop_newswitch_0");
                if (s_antliteDonor == null)
                    s_antliteDonor = bundle.LoadAsset<Material>(
                        "mat_prop_newswitch_moving_3");
            }
            Debug.Log(kTag + " preloaded " + found +
                " switch texture(s), donor=" +
                (s_donor != null) + " antliteDonor=" +
                (s_antliteDonor != null) +
                " in PostLoadCleanup prefix");
        }

        private static Material MaterialFor(string texName)
        {
            string key = texName.ToLowerInvariant()
                .Replace(' ', '_');
            Material mat;
            if (s_materials.TryGetValue(key, out mat))
                return mat;
            Texture2D tex;
            if (!s_textures.TryGetValue("prop_tex_" + key,
                    out tex) &&
                !s_textures.TryGetValue(key, out tex))
                tex = null;
            Material donor = key == "antlite000" &&
                s_antliteDonor != null
                ? s_antliteDonor : s_donor;
            if (donor == null)
                return null;
            mat = new Material(donor);
            mat.name = "mat_d3switch_" + key;
            if (tex != null)
                mat.mainTexture = tex;
            else
                Debug.Log(kTag + " texture " + texName +
                    " not in poc; donor material untextured" +
                    " (named earmark)");
            s_materials[key] = mat;
            return mat;
        }

        private static Mesh MeshFor(
            SwitchGraftData.Model model, int partIndex)
        {
            string key = model.Name + "#" + partIndex;
            Mesh mesh;
            if (s_meshes.TryGetValue(key, out mesh))
                return mesh;
            SwitchGraftData.Part part = model.Parts[partIndex];
            mesh = new Mesh();
            mesh.name = "mesh_d3switch_" + key;
            int n = part.Verts.Length / 3;
            var verts = new Vector3[n];
            var norms = new Vector3[n];
            var uvs = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                verts[i] = new Vector3(part.Verts[i * 3],
                    part.Verts[i * 3 + 1],
                    part.Verts[i * 3 + 2]);
                norms[i] = new Vector3(part.Normals[i * 3],
                    part.Normals[i * 3 + 1],
                    part.Normals[i * 3 + 2]);
                uvs[i] = new Vector2(part.Uvs[i * 2],
                    part.Uvs[i * 2 + 1]);
            }
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.subMeshCount = part.SubTex.Length;
            int offset = 0;
            for (int s = 0; s < part.SubTex.Length; s++)
            {
                int count = part.SubTriCounts[s];
                var tris = new int[count];
                Array.Copy(part.Tris, offset, tris, 0, count);
                mesh.SetTriangles(tris, s);
                offset += count;
            }
            mesh.RecalculateBounds();
            s_meshes[key] = mesh;
            return mesh;
        }

        // Mark Dallas play_anim on graftable stock switches
        // physical (sidecar says physical_active=false /
        // anim_carrier no_carrier; the graft is the carrier
        // now). Called by ScriptState.StartLevel.
        internal static int MarkPlayAnimPhysical(
            D3Sidecar.SidecarData data)
        {
            if (data == null)
                return 0;
            var graftGnames = new HashSet<string>();
            foreach (D3Sidecar.SwitchRecord rec in data.Switches)
                if (rec.Carrier == "stock" &&
                    IsGraftable(rec.Model))
                    graftGnames.Add(rec.Gname);
            int marked = 0;
            foreach (D3Sidecar.ScriptStateActionRecord a in
                     data.ScriptStateActions)
            {
                if (a.Op == "play_anim" &&
                    a.AnimCarrier == "no_carrier" &&
                    a.TargetGname != null &&
                    graftGnames.Contains(a.TargetGname) &&
                    !a.PhysicalActive)
                {
                    a.PhysicalActive = true;
                    marked++;
                }
            }
            if (marked > 0)
                Debug.Log(kTag + " marked " + marked +
                    " graft play_anim action(s) physical");
            return marked;
        }

        internal static void Bind()
        {
            s_bound.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Switches.Count == 0)
                return;
            var dests = new List<Destroyable>();
            foreach (Destroyable d in
                UnityEngine.Object.FindObjectsOfType<Destroyable>())
            {
                if (d != null &&
                    d.m_explode_type ==
                        Destroyable.ExplodeType.SWITCH &&
                    d.m_special_index != 33)
                    dests.Add(d);
            }
            // Nearest-pair matching, stock graft candidates
            // first, then mine carriers for bump dispatch.
            var pairs = new List<KeyValuePair<float,
                KeyValuePair<int, int>>>();
            for (int i = 0; i < data.Switches.Count; i++)
                for (int j = 0; j < dests.Count; j++)
                {
                    float dist = Vector3.Distance(
                        data.Switches[i].Pos,
                        dests[j].transform.position);
                    if (dist <= kMatchToleranceM)
                        pairs.Add(new KeyValuePair<float,
                            KeyValuePair<int, int>>(dist,
                            new KeyValuePair<int, int>(i, j)));
                }
            pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
            var usedRec = new HashSet<int>();
            var usedDest = new HashSet<int>();
            int grafted = 0, stockTotal = 0, bumpBound = 0;
            foreach (D3Sidecar.SwitchRecord rec in data.Switches)
                if (rec.Carrier == "stock")
                    stockTotal++;
            foreach (var pair in pairs)
            {
                int i = pair.Value.Key, j = pair.Value.Value;
                if (usedRec.Contains(i) || usedDest.Contains(j))
                    continue;
                usedRec.Add(i);
                usedDest.Add(j);
                D3Sidecar.SwitchRecord rec = data.Switches[i];
                Destroyable dest = dests[j];
                var bound = new Bound
                {
                    Record = rec,
                    Dest = dest,
                };
                if (rec.Carrier == "stock")
                {
                    SwitchGraftData.Model model =
                        ModelFor(rec.Model);
                    if (model != null &&
                        Graft(bound, model))
                        grafted++;
                    else
                        Debug.Log(kTag + " switch '" + rec.Name +
                            "' (" + rec.Gname + ", model " +
                            (rec.Model ?? "null") +
                            ") not grafted; stock stands" +
                            " (named earmark)");
                }
                s_bound.Add(bound);
                bumpBound++;
            }
            Debug.Log(kTag + " grafted " + grafted + " of " +
                stockTotal + " stock switch(es) with exact D3" +
                " models; bump-bound " + bumpBound + " of " +
                data.Switches.Count + " switch record(s)");
            if (s_bound.Count > 0)
            {
                s_driver = new GameObject("D3SwitchBumpDriver");
                s_driver.AddComponent<SwitchBumpDriver>();
            }
        }

        private static bool Graft(Bound bound,
            SwitchGraftData.Model model)
        {
            try
            {
                if (s_donor == null)
                {
                    // Preload miss: one live bundle scan.
                    Preload();
                    if (s_donor == null)
                        return false;
                }
                Transform carrier = bound.Dest.transform;
                if (carrier.Find("D3SwitchGraft") != null)
                {
                    bound.GraftRoot =
                        carrier.Find("D3SwitchGraft");
                    return true;
                }
                var root = new GameObject("D3SwitchGraft");
                root.transform.SetParent(carrier, false);
                Vector3 lossy = carrier.lossyScale;
                root.transform.localScale = new Vector3(
                    lossy.x != 0f ? 1f / lossy.x : 1f,
                    lossy.y != 0f ? 1f / lossy.y : 1f,
                    lossy.z != 0f ? 1f / lossy.z : 1f);
                var nodes = new GameObject[model.Parts.Length];
                for (int i = 0; i < model.Parts.Length; i++)
                {
                    SwitchGraftData.Part part = model.Parts[i];
                    var node = new GameObject("moving_sm" + i);
                    Transform parent = part.Parent >= 0 &&
                        part.Parent < nodes.Length &&
                        nodes[part.Parent] != null
                        ? nodes[part.Parent].transform
                        : root.transform;
                    node.transform.SetParent(parent, false);
                    node.transform.localPosition = new Vector3(
                        part.Offset[0], part.Offset[1],
                        part.Offset[2]);
                    node.layer = 11;
                    if (part.Verts.Length > 0)
                    {
                        var mf = node.AddComponent<MeshFilter>();
                        mf.sharedMesh = MeshFor(model, i);
                        var mr = node.AddComponent<MeshRenderer>();
                        var mats =
                            new Material[part.SubTex.Length];
                        for (int s = 0; s < part.SubTex.Length; s++)
                            mats[s] = MaterialFor(
                                model.Textures[part.SubTex[s]]);
                        mr.sharedMaterials = mats;
                    }
                    nodes[i] = node;
                }
                int hidden = 0;
                foreach (Renderer r in
                    carrier.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null ||
                        r.transform.IsChildOf(root.transform))
                        continue;
                    r.enabled = false;
                    hidden++;
                }
                bound.GraftRoot = root.transform;
                Debug.Log(kTag + " grafted " + model.Name +
                    " on '" + bound.Record.Name + "' at " +
                    carrier.position + " (parts " +
                    model.Parts.Length + ", stock renderers" +
                    " hidden=" + hidden + ", carrierScale=" +
                    lossy + ")");
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " graft failed for '" +
                    bound.Record.Name + "' (stock stands): " +
                    ex.Message);
                return false;
            }
        }

        // Dallas aObjPlayAnim on a grafted switch: drive the
        // moving_smN hierarchy with the model's D3 tracks.
        internal static bool PlayAnim(string targetName,
            Vector3 pos, string gname, float from, float to,
            float cycleS, bool loop)
        {
            Bound best = null;
            float bestDist = 3f;
            foreach (Bound b in s_bound)
            {
                if (b.GraftRoot == null)
                    continue;
                if (!string.IsNullOrEmpty(targetName) &&
                    b.Record.Name == targetName)
                {
                    best = b;
                    break;
                }
                float d = Vector3.Distance(b.Record.Pos, pos);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = b;
                }
            }
            if (best == null)
                return false;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            D3Sidecar.KeyframeRecord rec =
                KeyframePlayer.RecordForGname(data, gname);
            if (rec == null || rec.Tracks.Count == 0)
            {
                Debug.Log(kTag + " play_anim " + targetName +
                    " no keyframe tracks for " + gname);
                return false;
            }
            bool played = KeyframePlayer.PlayOnGraft(rec,
                best.GraftRoot, from, to, cycleS, loop);
            Debug.Log(kTag + " play_anim " + targetName + " (" +
                gname + ") frames " + from + "->" + to +
                " over " + cycleS + "s graft " +
                (played ? "PLAYING" : "BIND FAILED"));
            return played;
        }

        // Bump edge dispatch. Weapon-only Dallas roots
        // guard-hold inside OnSwitchHit (not consumed);
        // player-or-weapon roots fire. Mine carriers fire
        // their converter-wired links once, only when the
        // Dallas guard allows bump.
        internal static void DispatchBump(Bound bound)
        {
            D3Sidecar.SwitchRecord rec = bound.Record;
            try
            {
                if (rec.Carrier == "stock")
                {
                    int links = bound.Dest.triggered_on_death
                        != null
                        ? bound.Dest.triggered_on_death.Count
                        : 0;
                    if (links > 0)
                    {
                        if (!ScriptState.BumpAllowed(rec.Name))
                        {
                            Debug.Log(kTag + " bump '" +
                                rec.Name + "' link-wired but" +
                                " Dallas guard is weapon-only;" +
                                " held");
                            return;
                        }
                        FireLinks(bound);
                        Debug.Log(kTag + " bump '" + rec.Name +
                            "' fired " + links + " link(s)");
                    }
                    else
                    {
                        int roots = ScriptState.OnSwitchHit(
                            rec.Pos, rec.Name, false);
                        Debug.Log(kTag + " bump '" + rec.Name +
                            "' -> " + roots +
                            " Dallas root(s) fired" +
                            (roots == 0
                                ? " (weapon-only guard held," +
                                  " shoot it)"
                                : ""));
                    }
                }
                else
                {
                    if (bound.BumpLatched)
                        return;
                    if (!ScriptState.BumpAllowed(rec.Name))
                        return;
                    bound.BumpLatched = true;
                    int links = FireLinks(bound);
                    Debug.Log(kTag + " bump '" + rec.Name +
                        "' (" + rec.Carrier + ") fired " +
                        links + " link(s) (D3 player-or-" +
                        "weapon guard)");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " bump dispatch failed for '" +
                    rec.Name + "' (fail open): " + ex.Message);
            }
        }

        private static int FireLinks(Bound bound)
        {
            int n = 0;
            List<ScriptBase> links =
                bound.Dest.triggered_on_death;
            if (links != null)
                foreach (ScriptBase item in links)
                {
                    item.SendMessage("ActivateScriptLink",
                        null,
                        SendMessageOptions.DontRequireReceiver);
                    n++;
                }
            return n;
        }

        internal static void TickBump()
        {
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null)
                return;
            Vector3 pos = ship.transform.position;
            foreach (Bound bound in s_bound)
            {
                if (bound.Dest == null)
                    continue;
                float d = Vector3.Distance(pos,
                    bound.Record.Pos);
                if (!bound.InsideBump && d <= kBumpRadiusM)
                {
                    bound.InsideBump = true;
                    DispatchBump(bound);
                }
                else if (bound.InsideBump && d > kBumpRearmM)
                    bound.InsideBump = false;
            }
        }
    }

    public class SwitchBumpDriver : MonoBehaviour
    {
        private float m_timer;
        private void Update()
        {
            m_timer += Time.deltaTime;
            if (m_timer < 0.1f)
                return;
            m_timer = 0f;
            try { SwitchGraft.TickBump(); }
            catch (Exception ex)
            {
                Debug.Log(SwitchGraft.kTag +
                    " bump tick failed (fail open): " +
                    ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(
        LevelLifecycle.PrioPostLoadPrefixSwitchGraft)]
    public class UserLevelLoader_PostLoadCleanup_SwitchGraft
    {
        static void Prefix()
        {
            try
            {
                SwitchGraft.Preload();
                ScriptSounds.Preload();
            }
            catch (Exception ex)
            {
                Debug.Log(SwitchGraft.kTag +
                    " preload failed (fail open): " +
                    ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelSwitchGraft)]
    public class GameplayManager_StartLevel_SwitchGraft
    {
        static void Postfix()
        {
            try { SwitchGraft.Bind(); }
            catch (Exception ex)
            {
                Debug.Log(SwitchGraft.kTag +
                    " bind failed (fail open): " + ex.Message);
            }
        }
    }
}
