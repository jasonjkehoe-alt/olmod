using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // Scripted face-texture swaps (Dec 13, 2026): D3 Dallas scripts
    // swap room-face textures on a timer schedule -- L1's three
    // console screens (face 148, initial DataLogon) go DataScroll
    // on console touch, then DataSwit/DataMatDef/DataSecAlrt/
    // DataClasLog at login +6/12/18/22 s (Primary) and the
    // Left/Right equivalents at +6/12/16 s. The converter now
    // emits every such schedule (plus the room-pulse / object-
    // lighting / fog / placed-light census) as sidecar
    // scripted_lighting[] records; this consumer drives the
    // consumer_active ones (root script attached to a consoles[]
    // object -- the trigger hook below fires on console touch,
    // same TriggerBase.OnTrigger prefix + carrier proximity as
    // ConsoleMotion/DataClawMotion/LoginAlarm).
    //
    // Rendering: an overlay quad built from the exact D3 face
    // verts/UVs in the sidecar record, offset 2 cm along the face
    // normal, wearing a clone of the initial face material. This
    // avoids hunting segment renderers (whose material slots are
    // shared across faces -- swapping a shared slot would swap
    // every screen wearing DataLogon together) and leaves the
    // level geometry untouched. Stage textures are embedded PNG
    // resources (GameMod.Resources.face_<lower>.png, decoded from
    // the D3 .ogf at build time -- the TextureMotionManager frame
    // pattern); a stage whose texture is not embedded logs and
    // keeps the previous texture (fail-open). Scroll stages
    // (table.gam slide_u/slide_v, e.g. DataScroll slide_v=1)
    // advance mainTextureOffset while active; static stages reset
    // it. _EmissionMap follows the stage texture so the screen
    // glows with its own image, emission colour preserved from
    // the cloned initial material.
    //
    // Save/load: a console trigger that already fired before a
    // reload (m_has_triggered near the console, the LoginAlarm
    // restore pattern) applies the final stage immediately.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelScriptedFaceSwaps)]
    public class GameplayManager_StartLevel_ScriptedFaceSwaps
    {
        static void Postfix()
        {
            try { ScriptedFaceSwaps.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[ScriptedFaceSwaps] StartLevel postfix failed: " + ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(TriggerBase), "OnTrigger")]
    public class TriggerBase_OnTrigger_ScriptedFaceSwaps
    {
        static void Prefix(TriggerBase __instance, Collider other, bool ___m_has_triggered)
        {
            try { ScriptedFaceSwaps.OnTriggerPrefix(__instance, other, ___m_has_triggered); }
            catch (Exception ex)
            {
                Debug.Log("[ScriptedFaceSwaps] prefix failed: " + ex.ToString());
            }
        }
    }

    // Pure schedule math (no Unity types): the verifier harness
    // drives this exact shipped code via reflection.
    public static class FaceSwapScheduleMath
    {
        // Index of the last stage whose at_s <= elapsed, or -1
        // before the first stage. at_s is nondecreasing (validated
        // at sidecar parse for consumer_active records).
        public static int StageIndexAt(float[] atS, float elapsed)
        {
            int idx = -1;
            if (atS == null)
                return idx;
            for (int i = 0; i < atS.Length; i++)
            {
                if (elapsed >= atS[i])
                    idx = i;
                else
                    break;
            }
            return idx;
        }

        // Which scripted_lighting[] records this consumer drives.
        // consumer_active is per-kind, NOT global: room_fog records
        // are consumer_active for the RoomFog consumer and carry no
        // face geometry (FaceVerts/FaceUvs null, Stages empty).
        // Selecting on ConsumerActive alone fed the first active
        // room_fog record (L1 FireRoomTrap) to BuildOverlay, which
        // NRE'd on FaceVerts.Length after the 3 console overlays
        // and aborted StartLevel before the driver was created --
        // so later stages/scroll never ticked (Dec 13, 2026
        // evening flight, the log's sole exception). RoomFog
        // already filters on Kind first; mirror it.
        public static bool IsFaceSwapConsumerRecord(string kind,
            bool consumerActive)
        {
            return consumerActive && kind == "face_texture_swap";
        }

        // Overlay geometry gate (counts, -1 = array absent): a
        // record that reaches BuildOverlay without a real face
        // (future kind, malformed sidecar) is skipped fail-open
        // instead of NRE-ing the whole StartLevel. The sidecar
        // parser deep-validates active face swaps; this is the
        // consumer-side belt to that brace.
        public static bool HasOverlayGeometry(int vertCount,
            int uvCount, int stageCount, float normalSqrMagnitude)
        {
            return vertCount >= 3 && uvCount == vertCount &&
                stageCount > 0 && normalSqrMagnitude > 0f;
        }

        // Scroll offset component wrapped to [0,1): slide is a
        // RATE in UV/s (converter emits 1/period; D3 table.gam
        // slide_u/slide_v are periods -- render.cpp offset =
        // frac(Gametime / slide), Dec 15 2026 acid fix) times
        // seconds since the stage started. table.gam speed is the
        // frame-animation speed and does NOT scale sliding in D3,
        // so it is not applied here. Negative rates wrap upward,
        // matching TextureMotionManager.
        public static float ScrollOffset(float slide, float speed, float stageElapsed)
        {
            float v = slide * stageElapsed;
            v = v - (float)Math.Floor(v);
            return v;
        }
    }

    public static class ScriptedFaceSwaps
    {
        private const float kSearchRadius = 2.0f;
        private const float kGateRadius = 5.0f;
        private const float kOverlayOffsetM = 0.02f;

        internal class ActiveSchedule
        {
            public D3Sidecar.ScriptedLightingRecord Record;
            public Material Material;
            public float[] AtS;
            public bool Started;
            public bool Finished;
            public float Elapsed;
            public int AppliedStage = -1;
        }

        private static readonly List<ActiveSchedule> s_schedules =
            new List<ActiveSchedule>();
        private static readonly Dictionary<string, Texture2D> s_textures =
            new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static GameObject s_driver;

        internal static void StartLevel()
        {
            s_schedules.Clear();
            s_textures.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
            {
                Debug.Log("[ScriptedFaceSwaps] no bound sidecar; face swaps OFF.");
                return;
            }
            int inactive = 0;
            int otherKind = 0;
            foreach (D3Sidecar.ScriptedLightingRecord rec in data.ScriptedLighting)
            {
                if (rec == null ||
                    !FaceSwapScheduleMath.IsFaceSwapConsumerRecord(
                        rec.Kind, rec.ConsumerActive))
                {
                    // Other kinds (room_fog, census) belong to
                    // their own consumers / nobody; never feed
                    // them to BuildOverlay.
                    if (rec != null && rec.Kind == "face_texture_swap")
                        inactive++;
                    else
                        otherKind++;
                    continue;
                }
                // Per-record fail-open: one bad record must not
                // abort StartLevel (driver creation + restore
                // below) or the other consoles' schedules.
                try
                {
                    ActiveSchedule sched = BuildOverlay(rec);
                    if (sched != null)
                        s_schedules.Add(sched);
                }
                catch (Exception ex)
                {
                    Debug.Log("[ScriptedFaceSwaps] overlay failed for " +
                        rec.TriggerName + " (schedule skipped): " +
                        ex.Message);
                }
            }
            Debug.Log("[ScriptedFaceSwaps] StartLevel: " + s_schedules.Count +
                " active face-swap schedule(s), " + inactive +
                " inactive face-swap record(s), " + otherKind +
                " other-kind scripted-lighting record(s) (census).");
            if (s_schedules.Count == 0)
                return;
            s_driver = new GameObject("ScriptedFaceSwapsDriver");
            s_driver.AddComponent<ScriptedFaceSwapsDriver>();
            RestoreFiredConsoles();
        }

        private static ActiveSchedule BuildOverlay(
            D3Sidecar.ScriptedLightingRecord rec)
        {
            int vertCount = rec == null || rec.FaceVerts == null
                ? -1 : rec.FaceVerts.Length;
            int uvCount = rec == null || rec.FaceUvs == null
                ? -1 : rec.FaceUvs.Length;
            int stageCount = rec == null || rec.Stages == null
                ? -1 : rec.Stages.Count;
            float normalSqr = rec == null
                ? 0f : rec.FaceNormal.sqrMagnitude;
            if (!FaceSwapScheduleMath.HasOverlayGeometry(
                    vertCount, uvCount, stageCount, normalSqr))
            {
                Debug.Log("[ScriptedFaceSwaps] overlay skipped: kind '" +
                    (rec == null ? "<null>" : rec.Kind) + "' trigger '" +
                    (rec == null ? "<null>" : rec.TriggerName) +
                    "' has no overlay geometry (verts " + vertCount +
                    ", uvs " + uvCount + ", stages " + stageCount +
                    ", normalSqr " + normalSqr + ").");
                return null;
            }
            Material mat = CloneInitialMaterial(rec.InitialTexture);
            if (mat == null)
            {
                Debug.Log("[ScriptedFaceSwaps] no material for initial texture '" +
                    rec.InitialTexture + "' (console " + rec.TriggerName +
                    "); schedule skipped.");
                return null;
            }
            Vector3 normal = rec.FaceNormal.normalized;
            Vector3[] verts = new Vector3[rec.FaceVerts.Length];
            for (int i = 0; i < verts.Length; i++)
                verts[i] = rec.FaceVerts[i] + normal * kOverlayOffsetM;
            // Fan triangulation; flip winding if the fan normal
            // opposes the authored face normal.
            List<int> tris = new List<int>();
            for (int i = 1; i + 1 < verts.Length; i++)
            {
                tris.Add(0); tris.Add(i); tris.Add(i + 1);
            }
            if (tris.Count >= 3)
            {
                Vector3 n = Vector3.Cross(verts[tris[1]] - verts[tris[0]],
                    verts[tris[2]] - verts[tris[0]]);
                if (Vector3.Dot(n, normal) < 0f)
                    tris.Reverse();
            }
            Mesh mesh = new Mesh();
            mesh.name = "scripted_face_" + rec.TriggerName;
            mesh.vertices = verts;
            mesh.uv = rec.FaceUvs;
            mesh.triangles = tris.ToArray();
            Vector3[] normals = new Vector3[verts.Length];
            for (int i = 0; i < normals.Length; i++)
                normals[i] = normal;
            mesh.normals = normals;
            mesh.RecalculateBounds();

            GameObject go = new GameObject(
                "scripted_face_swap_" + rec.TriggerName);
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode =
                UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            float[] atS = new float[rec.Stages.Count];
            for (int i = 0; i < atS.Length; i++)
                atS[i] = rec.Stages[i].AtS;
            Debug.Log("[ScriptedFaceSwaps] overlay for " + rec.TriggerName +
                " room " + rec.RoomNum + " face " + rec.Face +
                " initial " + rec.InitialTexture + ", stages " +
                string.Join(", ", StageLabels(rec)) + ".");
            return new ActiveSchedule
            {
                Record = rec,
                Material = mat,
                AtS = atS,
            };
        }

        private static string[] StageLabels(
            D3Sidecar.ScriptedLightingRecord rec)
        {
            string[] labels = new string[rec.Stages.Count];
            for (int i = 0; i < labels.Length; i++)
                labels[i] = rec.Stages[i].AtS + "s:" + rec.Stages[i].Texture;
            return labels;
        }

        // Clone the scene material wearing the initial texture
        // (sharedMaterials read-only scan, the TextureMotionManager
        // lesson: never r.materials). Falls back to a plain
        // Standard material so the schedule still shows.
        private static Material CloneInitialMaterial(string initialTexture)
        {
            if (!string.IsNullOrEmpty(initialTexture))
            {
                Renderer[] renderers =
                    UnityEngine.Object.FindObjectsOfType<Renderer>();
                foreach (Renderer r in renderers)
                {
                    if (r == null)
                        continue;
                    Material[] shared = r.sharedMaterials;
                    for (int i = 0; i < shared.Length; i++)
                    {
                        Material m = shared[i];
                        if (m == null || m.mainTexture == null)
                            continue;
                        if (string.Equals(m.mainTexture.name, initialTexture,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            Material clone = new Material(m);
                            clone.name = m.name + "_scripted_face";
                            if (clone.HasProperty("_Cull"))
                                clone.SetFloat("_Cull", 0f); // double-sided
                            return clone;
                        }
                    }
                }
            }
            Shader shader = Shader.Find("Standard");
            if (shader == null)
                return null;
            Material fallback = new Material(shader);
            fallback.name = "scripted_face_fallback";
            if (fallback.HasProperty("_Cull"))
                fallback.SetFloat("_Cull", 0f);
            Texture2D initial = LoadStageTexture(initialTexture);
            if (initial != null)
            {
                fallback.mainTexture = initial;
                if (fallback.HasProperty("_EmissionMap"))
                {
                    fallback.SetTexture("_EmissionMap", initial);
                    fallback.EnableKeyword("_EMISSION");
                }
            }
            return fallback;
        }

        internal static Texture2D LoadStageTexture(string texName)
        {
            if (string.IsNullOrEmpty(texName))
                return null;
            Texture2D cached;
            if (s_textures.TryGetValue(texName, out cached))
                return cached;
            Texture2D tex = null;
            try
            {
                string resName = "GameMod.Resources.face_" +
                    texName.ToLowerInvariant() + ".png";
                using (Stream stream = Assembly.GetExecutingAssembly()
                        .GetManifestResourceStream(resName))
                {
                    if (stream == null)
                    {
                        Debug.Log("[ScriptedFaceSwaps] stage texture resource missing: '" +
                            resName + "' (keeping previous texture).");
                    }
                    else
                    {
                        byte[] bytes = new byte[stream.Length];
                        int read = 0;
                        if (stream.CanSeek && stream.Position != 0)
                            stream.Position = 0;
                        while (read < bytes.Length)
                        {
                            int n = stream.Read(bytes, read,
                                bytes.Length - read);
                            if (n <= 0)
                                break;
                            read += n;
                        }
                        if (read == bytes.Length)
                        {
                            tex = new Texture2D(2, 2,
                                TextureFormat.ARGB32, false);
                            if (!ImageConversion.LoadImage(tex, bytes))
                            {
                                Debug.Log("[ScriptedFaceSwaps] LoadImage failed: '" + resName + "'");
                                UnityEngine.Object.Destroy(tex);
                                tex = null;
                            }
                            else
                            {
                                tex.name = texName;
                                tex.wrapMode = TextureWrapMode.Repeat;
                                tex.filterMode = FilterMode.Bilinear;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[ScriptedFaceSwaps] texture load failed for '" +
                    texName + "': " + ex.Message);
                tex = null;
            }
            s_textures[texName] = tex;
            return tex;
        }

        internal static void OnTriggerPrefix(TriggerBase instance,
            Collider other, bool hasTriggered)
        {
            if (instance == null || other == null || s_schedules.Count == 0)
                return;
            if ((instance.m_one_time && hasTriggered) ||
                (other.gameObject.layer == 12 && !instance.m_player_weapons))
                return;
            Transform carrier = FindConsoleCarrier(instance.transform.position);
            if (carrier == null)
                return;
            foreach (ActiveSchedule sched in s_schedules)
            {
                if (sched.Started)
                    continue;
                if (Vector3.Distance(carrier.position,
                        sched.Record.TriggerPos) > kGateRadius)
                    continue;
                sched.Started = true;
                sched.Elapsed = 0f;
                Debug.Log("[ScriptedFaceSwaps] schedule started: " +
                    sched.Record.TriggerName + " (" +
                    sched.Record.Stages.Count + " stages).");
                TickSchedule(sched, 0f);
            }
        }

        private static Transform FindConsoleCarrier(Vector3 triggerPos)
        {
            Transform[] all = UnityEngine.Object.FindObjectsOfType<Transform>();
            Transform best = null;
            float bestDist = kSearchRadius;
            foreach (Transform t in all)
            {
                if (t == null || t.name != "moving_sm1" || t.parent == null)
                    continue;
                Transform carrier = t.parent;
                float d = Vector3.Distance(triggerPos, carrier.position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = carrier;
                }
            }
            return best;
        }

        // Post-reload restore: a one-time console trigger near the
        // schedule's console that already fired means the sequence
        // ran; show its final stage.
        private static void RestoreFiredConsoles()
        {
            try
            {
                TriggerBase[] triggers =
                    UnityEngine.Object.FindObjectsOfType<TriggerBase>();
                foreach (ActiveSchedule sched in s_schedules)
                {
                    foreach (TriggerBase tb in triggers)
                    {
                        if (tb == null || !tb.m_one_time)
                            continue;
                        if (Vector3.Distance(tb.transform.position,
                                sched.Record.TriggerPos) > kGateRadius)
                            continue;
                        System.Reflection.FieldInfo f = typeof(TriggerBase)
                            .GetField("m_has_triggered",
                                BindingFlags.NonPublic |
                                BindingFlags.Instance);
                        if (f != null && (bool)f.GetValue(tb))
                        {
                            sched.Started = true;
                            sched.Finished = true;
                            sched.Elapsed = sched.AtS[sched.AtS.Length - 1];
                            ApplyStage(sched, sched.AtS.Length - 1);
                            Debug.Log("[ScriptedFaceSwaps] restore: " +
                                sched.Record.TriggerName +
                                " trigger already fired; final stage applied.");
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[ScriptedFaceSwaps] restore failed: " + ex.Message);
            }
        }

        internal static void TickAll(float dt)
        {
            foreach (ActiveSchedule sched in s_schedules)
            {
                if (!sched.Started || sched.Finished)
                    continue;
                sched.Elapsed += dt;
                TickSchedule(sched, dt);
            }
        }

        private static void TickSchedule(ActiveSchedule sched, float dt)
        {
            int idx = FaceSwapScheduleMath.StageIndexAt(
                sched.AtS, sched.Elapsed);
            if (idx < 0)
                return;
            if (idx != sched.AppliedStage)
                ApplyStage(sched, idx);
            // Scroll while a slide stage is active.
            D3Sidecar.FaceSwapStage stage = sched.Record.Stages[idx];
            if (stage.SlideU != 0f || stage.SlideV != 0f)
            {
                float stageElapsed = sched.Elapsed - stage.AtS;
                Vector2 offset = new Vector2(
                    FaceSwapScheduleMath.ScrollOffset(
                        stage.SlideU, stage.Speed, stageElapsed),
                    FaceSwapScheduleMath.ScrollOffset(
                        stage.SlideV, stage.Speed, stageElapsed));
                sched.Material.mainTextureOffset = offset;
                if (sched.Material.HasProperty("_EmissionMap"))
                    sched.Material.SetTextureOffset("_EmissionMap", offset);
            }
            if (idx == sched.AtS.Length - 1 &&
                stage.SlideU == 0f && stage.SlideV == 0f)
                sched.Finished = true;
        }

        private static void ApplyStage(ActiveSchedule sched, int idx)
        {
            D3Sidecar.FaceSwapStage stage = sched.Record.Stages[idx];
            sched.AppliedStage = idx;
            Texture2D tex = LoadStageTexture(stage.Texture);
            if (tex == null)
            {
                Debug.Log("[ScriptedFaceSwaps] " + sched.Record.TriggerName +
                    " stage " + stage.AtS + "s texture '" + stage.Texture +
                    "' unavailable; keeping previous.");
                return;
            }
            sched.Material.mainTexture = tex;
            sched.Material.mainTextureOffset = Vector2.zero;
            if (sched.Material.HasProperty("_EmissionMap"))
            {
                sched.Material.SetTexture("_EmissionMap", tex);
                sched.Material.SetTextureOffset("_EmissionMap", Vector2.zero);
                sched.Material.EnableKeyword("_EMISSION");
            }
            Debug.Log("[ScriptedFaceSwaps] " + sched.Record.TriggerName +
                " face -> " + stage.Texture + " at " + stage.AtS + "s.");
        }
    }

    public class ScriptedFaceSwapsDriver : MonoBehaviour
    {
        private void Update()
        {
            try { ScriptedFaceSwaps.TickAll(Time.deltaTime); }
            catch (Exception ex)
            {
                Debug.Log("[ScriptedFaceSwaps] driver failed: " + ex.ToString());
                enabled = false;
            }
        }
    }
}
