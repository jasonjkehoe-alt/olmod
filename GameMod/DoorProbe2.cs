// DEBUG BUILD ONLY (Phase 3, Jason Dec 10 decision): diagnostic
// probe -- compiled only in the Debug configuration, absent
// from the shipped Release DLL. See LevelLifecycle.cs.
#if DEBUG
// DoorProbe2.cs -- second-stage runtime diagnostic for the trans-panel
// pink (Nov 30, 2026).
//
// Background: the DoorProbe flight (Nov 30 ~19:44, DLL 15019fd4) PROVED
// the clone sticks: every door renderer holds the Covert 1 clone
// ("Legacy Shaders/Diffuse", tex=D_1top, both trans-panel slots) at
// level load AND at 30 s, with ZERO stock textures anywhere. Yet the
// panels still render pink. The probe only reads sharedMaterials, so
// it cannot see (a) whether the renderer is actually rendering a
// different MATERIAL INSTANCE than the shared one, or (b) whether the
// pink is on a NON-door renderer the probe never dumps.
//
// The decisive new fact (proven from the decompile + converter code):
// the Covert 1 clone is NOT a copy of stock alien_door_02. Cmd 11
// registers it with lookup name "alien_door_02", but
// ResourceDatabase.m_materials has NO "alien_door_02" entry
// (metalbeam_01 IS there: L157052), so ExecuteCmdAssetRegisterMaterial
// falls back to `new Material(Shader.Find("Diffuse"))` with
// `material.color = Color.green`. The CustomMaterialCloneFix then
// clones that fallback on the first Cmd 29. So the clone is a green
// Diffuse-shader material, NOT a Standard-shader copy of the stock
// door material -- unlike the Covert D clone, which IS a real copy of
// stock metalbeam_01.
//
// Color math: a green (0,1,0) Diffuse material CANNOT render magenta
// (255,14,254) -- green zeroes the red channel. So the trans-panels
// are NOT rendering the green clone, even though sharedMaterials
// shows it. Either they render a stale material INSTANCE (stock),
// or the pink is on a non-door renderer.
//
// This probe settles both in one flight:
//  - Per door renderer: sharedMaterials vs .materials (the instance
//    array) -- name, shader name, _Color, _MainTex per slot. If the
//    instance shows STOCK names (alien_door_01_glow / alien_door_02)
//    while shared shows the clone, the renderer had a pre-existing
//    stale instance and sharedMaterials assignment never reached the
//    render path. If instance == shared (same name/shader/color/tex),
//    the renderer IS using the clone and the pink is a shader/mesh
//    issue or a non-door renderer.
//  - Non-door renderers within 8 m of any door: GO name, position,
//    shared materials (name/shader/tex). Names the pink renderer if
//    it is not a door renderer at all.
//
// NOTE on .materials (CORRECTED Nov 30 -- the original claim below
// was WRONG): reading Renderer.materials INSTANTIATES a copy of every
// shared material if no instance exists yet -- AND it instantiates a
// NULL shared slot into a default WHITE Standard material (color
// white, no texture) that PERSISTS and renders BRIGHT WHITE. That is
// exactly what happened in the probe-2 flight (Nov 30 ~20:14): the
// FACTORY1 sliding doors' middle slot is null in sharedMaterials,
// the probe read .materials, and the white instance rendered -- the
// white panels Jason reported ("instead of being pink, it's white").
// The probe is therefore NOT read-only as originally claimed. The fix
// (this file, LogDoorInstances): NEVER read .materials on a renderer
// whose shared array has a null slot -- log inst as skipped instead.
// For renderers with no null slot, reading .materials instantiates
// value-copies of the shared materials (rendering unchanged). The
// diagnostic signal is the VALUES: a stale instance shows stock
// names/shader, a fresh one shows the clone. Fail-open throughout;
// logs once at load and once at 30 s.
//
// Reading the verdict (for the report, not the code):
// - trans_panel inst=[alien_door_01_glow / alien_door_02 ...] while
//   shared=[Legacy Shaders/Diffuse ...]: STALE INSTANCE -- the fix
//   is to make the DoorSkin hook clear/replace the instance, not
//   just sharedMaterials.
// - trans_panel inst == shared == clone (Diffuse, green, D_1top):
//   the renderer IS using the clone; the pink is a shader/mesh
//   issue with the clone on the trans_panel, or a non-door renderer
//   (see the nearby dump).
// - nearby dump shows a non-door renderer holding stock
//   alien_door_02 / glow near a door: THAT is the pink -- name it.

using Overload;
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace GameMod
{
    public static class DoorProbe2
    {
        public const string kTag = "[DoorProbe2]";
        private const float kResampleDelaySec = 30f;
        private const float kNearbyRadiusM = 8f;
        private static GameObject s_resamplerHost;

        private static string MatDesc(Material m)
        {
            if (m == null)
                return "<null>";
            string shaderName = "?";
            try
            {
                if (m.shader != null)
                    shaderName = m.shader.name;
            }
            catch { shaderName = "?"; }
            string colorStr = "?";
            try
            {
                Color c = m.color;
                colorStr = "(" + c.r.ToString("F2") + "," + c.g.ToString("F2") + "," + c.b.ToString("F2") + "," + c.a.ToString("F2") + ")";
            }
            catch { colorStr = "?"; }
            string texName = "null";
            try
            {
                Texture t = m.mainTexture;
                if (t != null)
                    texName = t.name;
            }
            catch { texName = "?"; }
            return m.name + " shader=" + shaderName + " color=" + colorStr + " tex=" + texName;
        }

        private static string F(Vector3 v)
        {
            return v.x.ToString("F2") + "," + v.y.ToString("F2") + "," + v.z.ToString("F2");
        }

        // Per door renderer: shared vs instance materials.
        public static void LogDoorInstances(string when)
        {
            try
            {
                DoorBase[] doors = UnityEngine.Object.FindObjectsOfType<DoorBase>();
                if (doors == null || doors.Length == 0)
                {
                    Debug.Log(kTag + " when=" + when + " no doors found");
                    return;
                }
                foreach (DoorBase door in doors)
                {
                    if (door == null || door.transform == null)
                        continue;
                    Vector3 pos = door.transform.position;
                    MeshRenderer[] renderers = door.GetComponentsInChildren<MeshRenderer>(true);
                    if (renderers == null)
                        continue;
                    foreach (MeshRenderer renderer in renderers)
                    {
                        if (renderer == null || renderer.gameObject == null)
                            continue;
                        string goName = renderer.gameObject.name;
                        Material[] shared = null;
                        Material[] inst = null;
                        bool sharedHasNull = false;
                        try { shared = renderer.sharedMaterials; }
                        catch (Exception ex)
                        {
                            Debug.Log(kTag + " when=" + when + " door=(" + F(pos) + ") renderer=" + goName + " sharedMaterials read failed: " + ex.Message);
                            continue;
                        }
                        // NULL-SLOT GUARD (Nov 30 -- probe side-effect fix):
                        // reading Renderer.materials INSTANTIATES a null
                        // shared slot into a default WHITE Standard
                        // material (color white, no texture) that persists
                        // and renders BRIGHT WHITE (the white FACTORY1
                        // panels in the probe-2 flight screenshot). NEVER
                        // read .materials on a renderer whose shared array
                        // has a null slot -- log inst as skipped instead.
                        // This makes the probe truly read-only.
                        if (shared != null)
                        {
                            for (int i = 0; i < shared.Length; i++)
                            {
                                if (shared[i] == null) { sharedHasNull = true; break; }
                            }
                        }
                        if (!sharedHasNull)
                        {
                            try { inst = renderer.materials; }
                            catch (Exception ex)
                            {
                                Debug.Log(kTag + " when=" + when + " door=(" + F(pos) + ") renderer=" + goName + " materials (instance) read failed: " + ex.Message);
                                continue;
                            }
                        }
                        StringBuilder sb = new StringBuilder();
                        sb.Append(kTag).Append(" when=").Append(when);
                        sb.Append(" door=(").Append(F(pos)).Append(")");
                        sb.Append(" renderer=").Append(goName);
                        sb.Append(" shared=[");
                        if (shared == null)
                            sb.Append("null");
                        else
                        {
                            for (int i = 0; i < shared.Length; i++)
                            {
                                if (i > 0) sb.Append(" | ");
                                sb.Append(MatDesc(shared[i]));
                            }
                        }
                        sb.Append("] inst=[");
                        if (sharedHasNull)
                            sb.Append("skipped (shared has null slot -- .materials not read)");
                        else if (inst == null)
                            sb.Append("null");
                        else
                        {
                            for (int i = 0; i < inst.Length; i++)
                            {
                                if (i > 0) sb.Append(" | ");
                                sb.Append(MatDesc(inst[i]));
                            }
                        }
                        sb.Append("]");
                        Debug.Log(sb.ToString());
                    }
                }
                Debug.Log(kTag + " when=" + when + " door-instances done doors=" + doors.Length);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " when=" + when + " door-instances failed (fail open): " + ex.Message);
            }
        }

        // Non-door renderers near any door (within kNearbyRadiusM).
        public static void LogNearbyNonDoorRenderers(string when)
        {
            try
            {
                DoorBase[] doors = UnityEngine.Object.FindObjectsOfType<DoorBase>();
                if (doors == null || doors.Length == 0)
                    return;
                List<Vector3> doorPos = new List<Vector3>();
                foreach (DoorBase d in doors)
                {
                    if (d != null && d.transform != null)
                        doorPos.Add(d.transform.position);
                }
                MeshRenderer[] all = UnityEngine.Object.FindObjectsOfType<MeshRenderer>();
                if (all == null)
                    return;
                int logged = 0;
                foreach (MeshRenderer renderer in all)
                {
                    if (renderer == null || renderer.gameObject == null || renderer.transform == null)
                        continue;
                    // Skip anything under a DoorBase (those are the door
                    // renderers DoorProbe already covers).
                    try
                    {
                        if (renderer.GetComponentInParent<DoorBase>() != null)
                            continue;
                    }
                    catch { }
                    Vector3 p = renderer.transform.position;
                    Vector3 nearest = Vector3.zero;
                    float best = float.MaxValue;
                    foreach (Vector3 dp in doorPos)
                    {
                        float d = Vector3.Distance(p, dp);
                        if (d < best) { best = d; nearest = dp; }
                    }
                    if (best > kNearbyRadiusM)
                        continue;
                    Material[] shared = null;
                    try { shared = renderer.sharedMaterials; }
                    catch { shared = null; }
                    StringBuilder sb = new StringBuilder();
                    sb.Append(kTag).Append(" when=").Append(when);
                    sb.Append(" near-door=(").Append(F(nearest)).Append(")");
                    sb.Append(" renderer=").Append(renderer.gameObject.name);
                    sb.Append(" pos=(").Append(F(p)).Append(")");
                    sb.Append(" dist=").Append(best.ToString("F2"));
                    sb.Append(" shared=[");
                    if (shared == null)
                        sb.Append("null");
                    else
                    {
                        for (int i = 0; i < shared.Length; i++)
                        {
                            if (i > 0) sb.Append(" | ");
                            sb.Append(MatDesc(shared[i]));
                        }
                    }
                    sb.Append("]");
                    Debug.Log(sb.ToString());
                    logged++;
                }
                Debug.Log(kTag + " when=" + when + " nearby-non-door done logged=" + logged);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " when=" + when + " nearby-non-door failed (fail open): " + ex.Message);
            }
        }

        public static void LogAll(string when)
        {
            LogDoorInstances(when);
            LogNearbyNonDoorRenderers(when);
        }

        public static void Arm()
        {
            try
            {
                if (s_resamplerHost != null)
                {
                    try { GameObject.Destroy(s_resamplerHost); }
                    catch { }
                    s_resamplerHost = null;
                }
                s_resamplerHost = new GameObject("DoorProbe2Resampler");
                DoorProbe2Resampler resampler = s_resamplerHost.AddComponent<DoorProbe2Resampler>();
                resampler.Arm();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " arm failed (fail open): " + ex.Message);
            }
        }

        public class DoorProbe2Resampler : MonoBehaviour
        {
            private bool m_armed;
            private float m_startTime;

            public void Arm()
            {
                m_startTime = Time.time;
                m_armed = true;
            }

            private void Update()
            {
                if (!m_armed)
                    return;
                try
                {
                    if (Time.time - m_startTime >= 30f)
                    {
                        m_armed = false;
                        DoorProbe2.LogAll("30s");
                    }
                }
                catch (Exception ex)
                {
                    m_armed = false;
                    Debug.Log(kTag + " resampler failed (fail open): " + ex.ToString());
                }
            }
        }
    }
}
#endif // DEBUG
