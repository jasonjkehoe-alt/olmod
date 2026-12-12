// DEBUG BUILD ONLY (Phase 3, Jason Dec 10 decision): diagnostic
// probe -- compiled only in the Debug configuration, absent
// from the shipped Release DLL. See LevelLifecycle.cs.
#if DEBUG
// DoorProbe.cs -- runtime diagnostic for the trans-panel pink (Nov 30, 2026).
//
// Background: the trans-panel fix (Nov 30, DLL 59217bd4) assigns the
// Covert 1 clone to the 14 ALIEN2 trans_panels via a sharedMaterials
// array write (TrySkinGlowRenderer). The flight-3 log line reads
// skinned=69 skipped_glow=0 (the fix RAN), yet Jason reports the pink
// panels persist (flight Nov 30 ~19:21, restarted twice). The
// [DoorSkin] summary line only proves the assignment CODE ran, not
// that the renderer's materials still hold the clone at render time.
// This probe logs, per door renderer, the CURRENT sharedMaterials
// (material name + mainTexture name) at level load (right after the
// DoorSkin Postfix) AND at 30 s, so a post-load overwrite is visible
// as a load-vs-30s difference.
//
// Reading the verdict (for the report, not the code):
// - trans_panel slots show tex=D_1top at BOTH load and 30s: the
//   assignment stuck and the clone itself renders pink on the
//   trans_panel (a shader/mesh issue with the clone on a
//   multi-material renderer) -- look at the shader path.
// - trans_panel slots show tex=D_1top at load but a stock texture
//   (alien_door_02_basecolor / Smoke01) at 30s: something overwrote
//   the assignment after load -- find the overwriter.
// - trans_panel slots show stock textures at load too: the array
//   assignment never took effect -- TrySkinGlowRenderer itself is
//   the problem.
// - the pink is on a renderer this probe shows holding stock
//   materials (not the trans_panel): the previous attribution was
//   wrong -- name that renderer.
//
// READ-ONLY, by construction: reads renderer.sharedMaterials only
// (never r.materials, which would instantiate a copy of every
// material), never assigns a material/texture/shader, never calls
// SetTexture / SetColor / EnableKeyword, never creates or destroys
// anything except the resampler host (mirroring ScreenProbe's
// PixelProbeResampler). Fail-open throughout: any failure is logged
// and the level loads unchanged. Logs once at load and once at 30 s.

using Overload;
using System;
using System.Text;
using UnityEngine;

namespace GameMod
{
    public static class DoorProbe
    {
        public const string kTag = "[DoorProbe]";
        private const float kResampleDelaySec = 30f;
        private static GameObject s_resamplerHost;

        // Log every door renderer's current materials. `when` is
        // "load" (right after the DoorSkin Postfix) or "30s".
        // One line per MeshRenderer: door position, renderer GO name,
        // and per-slot material name + mainTexture name. The clone
        // and the stock material share a NAME (clone.name = orig.name),
        // so the _MainTex name is what distinguishes them: clone
        // Covert 1 -> D_1top, clone Covert D -> covertd, stock
        // alien_door_02 -> alien_door_02_basecolor, glow ->
        // (no _MainTex; mainTexture null).
        public static void LogDoorMaterials(string when)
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
                        Material[] mats;
                        try
                        {
                            mats = renderer.sharedMaterials;
                        }
                        catch (Exception ex)
                        {
                            Debug.Log(kTag + " when=" + when + " door=(" + F(pos) + ") renderer=" + goName + " sharedMaterials read failed: " + ex.Message);
                            continue;
                        }
                        if (mats == null)
                        {
                            Debug.Log(kTag + " when=" + when + " door=(" + F(pos) + ") renderer=" + goName + " slots=null");
                            continue;
                        }
                        StringBuilder sb = new StringBuilder();
                        sb.Append(kTag).Append(" when=").Append(when);
                        sb.Append(" door=(").Append(F(pos)).Append(")");
                        sb.Append(" renderer=").Append(goName);
                        sb.Append(" slots=[");
                        for (int i = 0; i < mats.Length; i++)
                        {
                            if (i > 0)
                                sb.Append(" | ");
                            Material m = mats[i];
                            if (m == null)
                            {
                                sb.Append("<null>");
                                continue;
                            }
                            string texName = "null";
                            try
                            {
                                Texture t = m.mainTexture;
                                if (t != null)
                                    texName = t.name;
                            }
                            catch
                            {
                                texName = "?";
                            }
                            sb.Append(m.name).Append(" tex=").Append(texName);
                        }
                        sb.Append("]");
                        Debug.Log(sb.ToString());
                    }
                }
                Debug.Log(kTag + " when=" + when + " done doors=" + doors.Length);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " when=" + when + " failed (fail open): " + ex.Message);
            }
        }

        private static string F(Vector3 v)
        {
            return v.x.ToString("F2") + "," + v.y.ToString("F2") + "," + v.z.ToString("F2");
        }

        // Arm the 30 s re-read. Called from the DoorSkin Postfix after
        // the summary line. Mirrors ScreenProbe.ArmPixelResampler:
        // a host GameObject + MonoBehaviour, destroyed and recreated
        // per level load, firing exactly once.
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
                s_resamplerHost = new GameObject("DoorProbeResampler");
                DoorProbeResampler resampler = s_resamplerHost.AddComponent<DoorProbeResampler>();
                resampler.Arm();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " arm failed (fail open): " + ex.Message);
            }
        }

        // The 30 s re-read timer. A plain MonoBehaviour on a host
        // GameObject created per level load. It fires exactly once,
        // ~30 s after level start, calls LogDoorMaterials("30s"),
        // then disarms. If the level unloads before 30 s the host
        // goes with the scene and nothing fires. Never throws out
        // of Update: any failure disarms it.
        public class DoorProbeResampler : MonoBehaviour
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
                        DoorProbe.LogDoorMaterials("30s");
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
