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

    // Object-destroy schedules (Dec 15 2026 universal
    // animation): EVT_DESTROY face swaps (L2 records nodes /
    // data sphere -> Staticscrolling). Prefix at priority 800
    // like RoomFog so the shot is seen before any swallow;
    // never swallows itself. Death is judged in the consumer
    // (HP reaches 0), not on any damage.
    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    [HarmonyPriority(800)]
    public class Destroyable_ApplyDamage_ScriptedFaceSwaps
    {
        static void Prefix(Destroyable __instance)
        {
            try { ScriptedFaceSwaps.OnDestroyableDamage(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[ScriptedFaceSwaps] damage prefix failed: " + ex.ToString());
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

        // Branch stage selection (Dec 18 2026 EVT_USE pass
        // screens): Dallas if/else branches emit several
        // stages at the same at_s (InvWait when var<1, else
        // InvalidAlert -- the converter keeps both guards).
        // Among the stages due at the latest at_s <= elapsed,
        // the FIRST whose guard passes applies; none passing
        // returns -1 (hold the previous stage). Single-stage
        // groups behave exactly like StageIndexAt + guard.
        public static int SelectStage(float[] atS,
            bool[] guardPass, float elapsed)
        {
            int due = StageIndexAt(atS, elapsed);
            if (due < 0)
                return -1;
            for (int i = 0; i <= due; i++)
            {
                if (atS[i] != atS[due])
                    continue;
                if (guardPass == null || i >= guardPass.Length
                        || guardPass[i])
                    return i;
            }
            return -1;
        }

        // Shields-threshold screens (Dec 24 2026 reactor
        // slice): several schedules share one face, each a
        // single stage at at_s 0 guarded <75%/<50%/<25%/<=0.
        // Within one schedule SelectStage stands; across
        // schedules the shared material last-applied wins,
        // so TickAll must apply in severity order. Pure:
        // threshold value from guard conds, lower = severer;
        // no shields cond = +infinity (applies first).
        public static float StageSeverity(float[] thresholds)
        {
            float best = float.PositiveInfinity;
            if (thresholds != null)
                foreach (float t in thresholds)
                    if (t < best) best = t;
            return best;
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

        // Guard semantics (Dec 16 2026 flight): a stage guard is
        // the Dallas ENTRY condition for applying that stage, not
        // a continuing condition for showing/scrolling it. L1's
        // console stage 0 is DataScroll guarded by
        // qUserFlag(n)==false; the same console script sets that
        // flag true immediately after the touch, so re-checking
        // the guard every tick froze DataScroll at offset 0 for
        // its whole 6 s window (black/red screen, no scrolling)
        // on all three consoles. Apply only on entry when the
        // guard passes; once applied, the stage scrolls until
        // the next stage replaces it. A due stage whose guard
        // has not passed yet (L2 records var>7) holds the
        // previous stage, which keeps scrolling meanwhile.
        public static bool ShouldApplyStage(int appliedStage,
            int dueStage, bool guardPass)
        {
            return dueStage >= 0 && dueStage != appliedStage &&
                guardPass;
        }

        // Index of the stage whose slide offsets tick this
        // frame: the due stage when it is already applied or
        // about to apply, otherwise the held previous stage
        // (-1 before any stage has applied).
        public static int ScrollStageIndex(int appliedStage,
            int dueStage, bool guardPass)
        {
            if (dueStage < 0)
                return -1;
            if (dueStage == appliedStage || guardPass)
                return dueStage;
            return appliedStage;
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
            public GameObject OverlayGo;
            public Vector3 Centre;
            public Material Material;
            public Shader OriginalShader;
            public float[] AtS;
            public bool Started;
            public bool Finished;
            public float Elapsed;
            public int AppliedStage = -1;
            public int HeldStage = -1;
            // EVT_USE entry-edge tracking (Dec 18 2026).
            public bool WasInGuardRoom;
        }

        private static readonly List<ActiveSchedule> s_schedules =
            new List<ActiveSchedule>();
        private static readonly Dictionary<string, Texture2D> s_textures =
            new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        // One overlay material per (room, face) (Dec 15 2026):
        // several schedules can target the same face (L2 records
        // nodes share faces 64/65 across 16 objects); identical
        // coplanar overlays would z-fight. Schedules on a shared
        // face share the material; the last stage applied wins,
        // which matches D3 (one face, one texture).
        private static readonly Dictionary<string, Material> s_faceMaterials =
            new Dictionary<string, Material>();
        private static readonly Dictionary<string, GameObject>
            s_faceOverlayGos =
                new Dictionary<string, GameObject>();
        private static GameObject s_driver;

        internal static void StartLevel()
        {
            s_schedules.Clear();
            s_textures.Clear();
            s_faceMaterials.Clear();
            s_faceOverlayGos.Clear();
            s_pendingDestroy.Clear();
            s_pendingTarget.Clear();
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
            // Level-start schedules (Dec 15 2026: L2 dirty glass
            // -> MeshGlass1 at 0 s) start now.
            foreach (ActiveSchedule sched in s_schedules)
            {
                if ((sched.Record.TriggerKind == "level_start" ||
                     (sched.Record.TriggerKind == "object" &&
                      sched.Record.TriggerEvent == "EVT_COLLIDE" &&
                      sched.Record.Stages.Count > 0 &&
                      sched.Record.Stages[0].GuardConditions
                          .Exists(c => c.Kind ==
                              "object_shields"))) &&
                    !sched.Started)
                {
                    sched.Started = true;
                    sched.Elapsed = 0f;
                    Debug.Log("[ScriptedFaceSwaps] level-start schedule: " +
                        sched.Record.TriggerName + " room " +
                        sched.Record.RoomNum + " face " +
                        sched.Record.Face + ".");
                    TickSchedule(sched, 0f);
                }
            }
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
            string faceKey = rec.RoomNum + "|" + rec.Face;
            Material sharedMat;
            if (rec.RoomNum >= 0 && rec.Face >= 0 &&
                s_faceMaterials.TryGetValue(faceKey, out sharedMat) &&
                sharedMat != null)
            {
                float[] sharedAtS = new float[rec.Stages.Count];
                for (int i = 0; i < sharedAtS.Length; i++)
                    sharedAtS[i] = rec.Stages[i].AtS;
                Debug.Log("[ScriptedFaceSwaps] schedule for " +
                    rec.TriggerName + " shares overlay room " +
                    rec.RoomNum + " face " + rec.Face + ".");
                GameObject sharedGo;
                s_faceOverlayGos.TryGetValue(faceKey,
                    out sharedGo);
                return new ActiveSchedule
                {
                    Record = rec,
                    Material = sharedMat,
                    AtS = sharedAtS,
                    OverlayGo = sharedGo,
                    Centre = rec.FaceCentre,
                };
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

            if (rec.RoomNum >= 0 && rec.Face >= 0)
            {
                s_faceMaterials[faceKey] = mat;
                s_faceOverlayGos[faceKey] = go;
            }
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
                OverlayGo = go,
                Centre = rec.FaceCentre,
            };
        }

        internal static int HideGlassOverlaysNear(
            List<Vector3> positions)
        {
            int hidden = 0;
            if (positions == null)
                return 0;
            foreach (ActiveSchedule sched in s_schedules)
            {
                if (sched == null || sched.OverlayGo == null ||
                    sched.Record == null ||
                    sched.Record.Stages == null)
                    continue;
                bool isGlass = false;
                foreach (D3Sidecar.FaceSwapStage st in
                         sched.Record.Stages)
                {
                    if (st.Texture != null &&
                        st.Texture.IndexOf("glass",
                            StringComparison.OrdinalIgnoreCase)
                            >= 0)
                        isGlass = true;
                }
                if (!isGlass)
                    continue;
                foreach (Vector3 pos in positions)
                {
                    if (Vector3.Distance(sched.Centre, pos)
                            > 2.0f)
                        continue;
                    foreach (Renderer r in sched.OverlayGo
                                 .GetComponentsInChildren
                                     <Renderer>(true))
                    {
                        if (r != null && r.enabled)
                        {
                            r.enabled = false;
                            hidden++;
                        }
                    }
                    Debug.Log("[ScriptedFaceSwaps] glass " +
                        "overlay hidden at " + sched.Centre +
                        " room " + sched.Record.RoomNum +
                        " face " + sched.Record.Face +
                        " (scripted break; fly-through " +
                        "visual clear).");
                    break;
                }
            }
            return hidden;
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
                        // External staging (Dec 15 2026): converter
                        // writes <tag>-face-textures/face_<lower>.png
                        // next to the sidecar; embedded resources
                        // stay first so L1 is bit-identical.
                        tex = LoadExternalStageTexture(texName);
                        if (tex == null)
                            Debug.Log("[ScriptedFaceSwaps] stage texture missing (embedded + external): '" +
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

        private static Texture2D LoadExternalStageTexture(string texName)
        {
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                string tag = data != null ? data.LevelTag : null;
                if (string.IsNullOrEmpty(tag))
                    return null;
                string file = "face_" + texName.ToLowerInvariant() + ".png";
                // Dec 29 2026 triage loader unify: Steam
                // DLC before ProgramData (engine order);
                // was reversed.
                string[] roots = new string[]
                {
                    @"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC",
                    @"C:\ProgramData\Revival\Overload",
                    Application.persistentDataPath,
                };
                foreach (string root in roots)
                {
                    string path = Path.Combine(Path.Combine(root,
                        tag + "-face-textures"), file);
                    if (!File.Exists(path))
                        continue;
                    byte[] bytes = File.ReadAllBytes(path);
                    Texture2D tex = new Texture2D(2, 2,
                        TextureFormat.ARGB32, false);
                    if (!ImageConversion.LoadImage(tex, bytes))
                    {
                        UnityEngine.Object.Destroy(tex);
                        continue;
                    }
                    tex.name = texName;
                    tex.wrapMode = TextureWrapMode.Repeat;
                    tex.filterMode = FilterMode.Bilinear;
                    Debug.Log("[ScriptedFaceSwaps] stage texture '" +
                        texName + "' loaded external: " + path);
                    return tex;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[ScriptedFaceSwaps] external texture load failed for '" +
                    texName + "': " + ex.Message);
            }
            return null;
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
                if (sched.Record.TriggerKind != "object" ||
                    sched.Record.TriggerEvent == "EVT_DESTROY" ||
                    sched.Record.TriggerEvent == "EVT_USE")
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

        // Dec 26 fixall slice B: switch-collide screens
        // (EVT_COLLIDE on a SWITCH root). ScriptState calls
        // this from OnSwitchHit BEFORE scheduling the root
        // actions, so stage guards read pre-toggle user vars
        // exactly as Dallas evaluated them; EventIsWeapon is
        // already set by the caller. Schedules re-arm on
        // every activation (toggle screens flip repeatedly).
        // Pure match rule, verifier-driven.
        internal static bool CollideScheduleMatches(
            string triggerKind, string triggerEvent,
            string triggerName, Vector3 triggerPos,
            string switchName, Vector3 switchPos)
        {
            if (triggerKind != "object" ||
                triggerEvent != "EVT_COLLIDE")
                return false;
            if (!string.IsNullOrEmpty(switchName) &&
                string.Equals(triggerName, switchName,
                    StringComparison.OrdinalIgnoreCase))
                return true;
            return Vector3.Distance(triggerPos, switchPos) <=
                kGateRadius;
        }

        internal static int OnObjectActivated(
            string switchName, Vector3 switchPos)
        {
            int started = 0;
            try
            {
                foreach (ActiveSchedule sched in s_schedules)
                {
                    if (!CollideScheduleMatches(
                            sched.Record.TriggerKind,
                            sched.Record.TriggerEvent,
                            sched.Record.TriggerName,
                            sched.Record.TriggerPos,
                            switchName, switchPos))
                        continue;
                    // Reactor shield screens also match
                    // EVT_COLLIDE but start at level start and
                    // tick guards; never re-arm those here.
                    if (sched.Record.Stages.Count > 0 &&
                        sched.Record.Stages[0].GuardConditions
                            .Exists(c => c.Kind ==
                                "object_shields"))
                        continue;
                    sched.Started = true;
                    sched.Finished = false;
                    sched.Elapsed = 0f;
                    sched.AppliedStage = -1;
                    sched.HeldStage = -1;
                    started++;
                    Debug.Log("[ScriptedFaceSwaps] collide " +
                        "schedule (re)started: " +
                        sched.Record.TriggerName + " (" +
                        sched.Record.Stages.Count +
                        " stages).");
                    TickSchedule(sched, 0f);
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[ScriptedFaceSwaps] collide " +
                    "activation failed (fail open): " +
                    ex.Message);
            }
            return started;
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
                    if (sched.Started ||
                        sched.Record.TriggerKind != "object" ||
                        sched.Record.TriggerEvent == "EVT_DESTROY" ||
                        sched.Record.TriggerEvent == "EVT_USE")
                        continue;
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

        // EVT_DESTROY schedules: start when the destroyable at
        // the trigger position dies. ApplyDamage prefix runs
        // before damage lands, so death is confirmed on the
        // next tick via the pending list (HP <= 0 or object
        // gone/inactive). Guarded stages (records var5/6 > 7)
        // are re-evaluated every tick until they pass.
        private static readonly List<ActiveSchedule> s_pendingDestroy =
            new List<ActiveSchedule>();
        private static readonly Dictionary<ActiveSchedule, Destroyable>
            s_pendingTarget =
                new Dictionary<ActiveSchedule, Destroyable>();

        internal static void OnDestroyableDamage(Destroyable instance)
        {
            if (instance == null || s_schedules.Count == 0)
                return;
            Vector3 pos = instance.transform.position;
            foreach (ActiveSchedule sched in s_schedules)
            {
                if (sched.Started ||
                    sched.Record.TriggerEvent != "EVT_DESTROY" ||
                    !sched.Record.HasTriggerPos)
                    continue;
                if (Vector3.Distance(pos, sched.Record.TriggerPos) >
                        kGateRadius)
                    continue;
                if (!s_pendingDestroy.Contains(sched))
                {
                    s_pendingDestroy.Add(sched);
                    s_pendingTarget[sched] = instance;
                }
            }
        }

        private static void TickPendingDestroy()
        {
            for (int i = s_pendingDestroy.Count - 1; i >= 0; i--)
            {
                ActiveSchedule sched = s_pendingDestroy[i];
                Destroyable target;
                s_pendingTarget.TryGetValue(sched, out target);
                bool dead = target == null ||
                    !target.gameObject.activeInHierarchy ||
                    DestroyableHp(target) <= 0f;
                if (!dead)
                    continue;
                s_pendingDestroy.RemoveAt(i);
                s_pendingTarget.Remove(sched);
                if (sched.Started)
                    continue;
                sched.Started = true;
                sched.Elapsed = 0f;
                Debug.Log("[ScriptedFaceSwaps] destroy schedule started: " +
                    sched.Record.TriggerName + " room " +
                    sched.Record.RoomNum + " face " + sched.Record.Face +
                    " -> " + sched.Record.Stages[0].Texture + ".");
                TickSchedule(sched, 0f);
            }
        }

        // Destroyable HP field via reflection (name not in the
        // decompile notes): m_hp / hp / m_health candidates;
        // unknown = +infinity (death then judged by the object
        // going inactive/destroyed, the ExplodeNow pattern).
        private static float DestroyableHp(Destroyable d)
        {
            try
            {
                foreach (string name in new[] { "m_hp", "hp", "m_health" })
                {
                    FieldInfo f = typeof(Destroyable).GetField(name,
                        BindingFlags.Public | BindingFlags.NonPublic |
                        BindingFlags.Instance);
                    if (f != null)
                        return Convert.ToSingle(f.GetValue(d));
                }
            }
            catch { }
            return float.PositiveInfinity;
        }

        // ---- Dec 18 2026 observation routes ----
        // EVT_USE inventory-pass screens, interval checkpoint
        // resets chained off them, and trigger-volume
        // schedules fired by name from an actor chain
        // (VatChain). Converter activation is data-driven:
        // EVT_USE records carry the qObjRoom AABB in their
        // stage guard; interval records share room+face with
        // an EVT_USE record; trigger records are active only
        // when the sidecar actor chain owns the volume.

        // Dec 30 Wave D monitor collide/AIN/destroy/
        // trigger/USE routes: ScriptState notifies every
        // Dallas root firing; schedules whose
        // trigger.script matches start (re-arm) here.
        // Guard evaluation stays in TickSchedule, and
        // notification runs before root actions apply,
        // so stage guards read pre-event vars.
        // Reactor shield screens (object_shields guard)
        // start at level start and never re-arm here.
        internal static int OnScriptRootFired(int root)
        {
            int started = 0;
            try
            {
                foreach (ActiveSchedule sched in s_schedules)
                {
                    if (sched.Record.TriggerScript != root)
                        continue;
                    if (sched.Record.Stages.Count > 0
                        && sched.Record.Stages[0]
                            .GuardConditions.Exists(c =>
                                c.Kind
                                    == "object_shields"))
                        continue;
                    if (sched.Record.TriggerEvent
                            == "EVT_USE"
                        && sched.Record.Stages.Exists(st =>
                            st.GuardConditions.Exists(c =>
                                c.Kind
                                    == "event_in_room")))
                        continue; // pass-entry route owns it
                    StartSchedule(sched,
                        "script root " + root + " "
                        + sched.Record.TriggerEvent);
                    started++;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[ScriptedFaceSwaps] root "
                    + root + " route failed (fail open): "
                    + ex.Message);
            }
            return started;
        }

        internal static void StartExternalTrigger(string name)
        {
            if (string.IsNullOrEmpty(name))
                return;
            foreach (ActiveSchedule sched in s_schedules)
            {
                if (sched.Started ||
                    sched.Record.TriggerKind != "trigger" ||
                    sched.Record.TriggerName != name)
                    continue;
                StartSchedule(sched, "external trigger " + name);
            }
        }

        private static void StartSchedule(ActiveSchedule sched,
            string why)
        {
            sched.Started = true;
            sched.Finished = false;
            sched.Elapsed = 0f;
            Debug.Log("[ScriptedFaceSwaps] schedule started (" +
                why + "): " + sched.Record.TriggerName +
                " room " + sched.Record.RoomNum + " face " +
                sched.Record.Face + " (" +
                sched.Record.Stages.Count + " stages).");
            TickSchedule(sched, 0f);
            if (sched.Record.TriggerEvent == "EVT_USE")
            {
                // Interval reset partner(s) on the same face:
                // stage at_s is the Dallas reset delay.
                foreach (ActiveSchedule other in s_schedules)
                {
                    if (other.Started ||
                        other.Record.TriggerKind != "interval" ||
                        other.Record.RoomNum !=
                            sched.Record.RoomNum ||
                        other.Record.Face != sched.Record.Face)
                        continue;
                    StartSchedule(other,
                        "interval reset chained off EVT_USE");
                }
            }
        }

        private static bool PlayerInGuardRoom(
            ActiveSchedule sched, Vector3 playerPos)
        {
            foreach (D3Sidecar.FaceSwapStage st in
                     sched.Record.Stages)
                foreach (D3Sidecar.GuardConditionRecord c in
                         st.GuardConditions)
                {
                    if (c.Kind != "event_in_room" ||
                        c.Bounds == null || c.Bounds.Length != 6)
                        continue;
                    return playerPos.x >= c.Bounds[0] &&
                        playerPos.y >= c.Bounds[1] &&
                        playerPos.z >= c.Bounds[2] &&
                        playerPos.x <= c.Bounds[3] &&
                        playerPos.y <= c.Bounds[4] &&
                        playerPos.z <= c.Bounds[5];
                }
            return false;
        }

        private static void PollPassUseSchedules()
        {
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null)
                return;
            Vector3 pos = ship.transform.position;
            // Candidates: entry edge into the guard room while
            // owning the pass the script is attached to. When
            // several passes are owned, the direct-accept
            // branch (single stage) wins over the invalid
            // wait/alert branch on the same face -- Dallas
            // USEs one inventory item; possession of the
            // checkpoint's own pass is that use.
            var candidates = new List<ActiveSchedule>();
            foreach (ActiveSchedule sched in s_schedules)
            {
                if (sched.Record.TriggerEvent != "EVT_USE")
                    continue;
                bool inRoom = PlayerInGuardRoom(sched, pos);
                bool edge = inRoom && !sched.WasInGuardRoom;
                sched.WasInGuardRoom = inRoom;
                if (sched.Started || !edge)
                    continue;
                string code = ForcefieldGates.PassCode(
                    sched.Record.TriggerName);
                if (!ForcefieldGates.OwnsPassCode(code))
                    continue;
                candidates.Add(sched);
            }
            foreach (ActiveSchedule sched in candidates)
            {
                bool suppressed = false;
                foreach (ActiveSchedule other in candidates)
                {
                    if (other == sched ||
                        other.Record.RoomNum !=
                            sched.Record.RoomNum ||
                        other.Record.Face != sched.Record.Face)
                        continue;
                    if (other.Record.Stages.Count <
                            sched.Record.Stages.Count)
                        suppressed = true;
                }
                if (!suppressed && !sched.Started)
                    StartSchedule(sched, "EVT_USE pass entry");
            }
        }

        private static void RearmAfterIntervalReset(
            ActiveSchedule interval)
        {
            // Reset texture applied: the checkpoint screen is
            // back to insert-pass, so the EVT_USE schedule (and
            // this interval) can fire on the next entry edge.
            foreach (ActiveSchedule sched in s_schedules)
            {
                bool partner = sched == interval ||
                    (sched.Record.TriggerEvent == "EVT_USE" &&
                     sched.Record.RoomNum ==
                         interval.Record.RoomNum &&
                     sched.Record.Face == interval.Record.Face);
                if (!partner)
                    continue;
                sched.Started = false;
                sched.Finished = false;
                sched.Elapsed = 0f;
                sched.AppliedStage = -1;
                sched.HeldStage = -1;
            }
            Debug.Log("[ScriptedFaceSwaps] checkpoint screen " +
                "reset; EVT_USE re-armed room " +
                interval.Record.RoomNum + " face " +
                interval.Record.Face + ".");
        }

        private static float SeverityOf(ActiveSchedule sched)
        {
            var vals = new List<float>();
            foreach (D3Sidecar.FaceSwapStage st in
                     sched.Record.Stages)
                foreach (D3Sidecar.GuardConditionRecord c in
                         st.GuardConditions)
                    if (c.Kind == "object_shields")
                        vals.Add(c.Value);
            return FaceSwapScheduleMath.StageSeverity(
                vals.ToArray());
        }

        internal static void TickAll(float dt)
        {
            TickPendingDestroy();
            PollPassUseSchedules();
            var ordered = new List<ActiveSchedule>(s_schedules);
            ordered.Sort((x, y) =>
                SeverityOf(y).CompareTo(SeverityOf(x)));
            foreach (ActiveSchedule sched in ordered)
            {
                if (!sched.Started || sched.Finished)
                    continue;
                sched.Elapsed += dt;
                TickSchedule(sched, dt);
                if (sched.Finished &&
                    sched.Record.TriggerKind == "interval")
                    RearmAfterIntervalReset(sched);
            }
        }

        private static void TickSchedule(ActiveSchedule sched, float dt)
        {
            int dueIdx = FaceSwapScheduleMath.StageIndexAt(
                sched.AtS, sched.Elapsed);
            if (dueIdx < 0)
                return;
            bool[] guardPasses =
                new bool[sched.Record.Stages.Count];
            for (int i = 0; i < guardPasses.Length; i++)
            {
                D3Sidecar.FaceSwapStage st = sched.Record.Stages[i];
                guardPasses[i] = st.GuardSupported &&
                    ScriptState.GuardConditionsPass(
                        st.GuardConditions);
            }
            int idx = FaceSwapScheduleMath.SelectStage(
                sched.AtS, guardPasses, sched.Elapsed);
            if (idx < 0)
                idx = dueIdx; // held: no branch guard passes yet
            D3Sidecar.FaceSwapStage dueStage = sched.Record.Stages[idx];
            bool guardPass = guardPasses[idx];
            if (FaceSwapScheduleMath.ShouldApplyStage(
                    sched.AppliedStage, idx, guardPass))
            {
                ApplyStage(sched, idx);
                sched.HeldStage = -1;
            }
            else if (idx != sched.AppliedStage &&
                sched.HeldStage != idx)
            {
                // Due stage's Dallas guard not met yet: hold the
                // previous texture (it keeps scrolling below).
                sched.HeldStage = idx;
                Debug.Log("[ScriptedFaceSwaps] " +
                    sched.Record.TriggerName + " stage " +
                    dueStage.AtS + "s:" + dueStage.Texture +
                    " held by guard; previous stage stands.");
            }
            // Scroll the applied stage. The guard is NOT
            // re-checked here: it gated entry only, and the
            // console scripts flip their own flag right after
            // entry (Dec 16 frozen-DataScroll flight).
            int scrollIdx = FaceSwapScheduleMath.ScrollStageIndex(
                sched.AppliedStage, idx, guardPass);
            if (scrollIdx >= 0)
            {
                D3Sidecar.FaceSwapStage stage =
                    sched.Record.Stages[scrollIdx];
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
                        sched.Material.SetTextureOffset(
                            "_EmissionMap", offset);
                }
                if (scrollIdx == sched.AtS.Length - 1 &&
                    sched.AppliedStage == scrollIdx &&
                    stage.SlideU == 0f && stage.SlideV == 0f)
                    sched.Finished = true;
            }
        }

        // Dallas aRoomSetFaceTexture direct dispatch
        // (Dec 26 2026): script-state observed the root
        // (toggle hit / trigger / timer), so apply the exact
        // texture now. Builds the overlay on demand for
        // records whose own trigger route never fires (L3
        // EVT_COLLIDE toggles); idempotent for active
        // schedules (same stage texture the schedule would
        // apply).
        internal static bool ApplyDallas(int roomNum, int face,
            string texture)
        {
            if (roomNum < 0 || face < 0 ||
                string.IsNullOrEmpty(texture))
                return false;
            ActiveSchedule sched = null;
            foreach (ActiveSchedule s in s_schedules)
                if (s.Record.RoomNum == roomNum &&
                    s.Record.Face == face)
                {
                    sched = s;
                    break;
                }
            if (sched == null)
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return false;
                foreach (D3Sidecar.ScriptedLightingRecord rec
                         in data.ScriptedLighting)
                {
                    if (rec.Kind != "face_texture_swap" ||
                        rec.RoomNum != roomNum ||
                        rec.Face != face)
                        continue;
                    try
                    {
                        sched = BuildOverlay(rec);
                    }
                    catch (Exception ex)
                    {
                        Debug.Log("[ScriptedFaceSwaps] " +
                            "ApplyDallas overlay failed room " +
                            roomNum + " face " + face + ": " +
                            ex.Message);
                        return false;
                    }
                    if (sched != null)
                    {
                        s_schedules.Add(sched);
                        if (s_driver == null)
                        {
                            s_driver = new GameObject(
                                "ScriptedFaceSwapsDriver");
                            s_driver.AddComponent<
                                ScriptedFaceSwapsDriver>();
                        }
                    }
                    break;
                }
            }
            if (sched == null)
            {
                Debug.Log("[ScriptedFaceSwaps] ApplyDallas " +
                    "no overlay record room " + roomNum +
                    " face " + face + " tex " + texture +
                    "; stock stands.");
                return false;
            }
            int idx = -1;
            for (int i = 0; i < sched.Record.Stages.Count; i++)
                if (string.Equals(
                        sched.Record.Stages[i].Texture,
                        texture,
                        StringComparison.OrdinalIgnoreCase))
                    idx = i;
            sched.Started = true;
            if (idx >= 0)
            {
                ApplyStage(sched, idx);
            }
            else
            {
                Texture2D tex = LoadStageTexture(texture);
                if (tex == null)
                {
                    Debug.Log("[ScriptedFaceSwaps] " +
                        "ApplyDallas texture '" + texture +
                        "' unavailable; keeping previous.");
                    return false;
                }
                sched.Material.mainTexture = tex;
                sched.Material.mainTextureOffset =
                    Vector2.zero;
                if (sched.Material.HasProperty(
                        "_EmissionMap"))
                {
                    sched.Material.SetTexture(
                        "_EmissionMap", tex);
                    sched.Material.EnableKeyword(
                        "_EMISSION");
                }
                Debug.Log("[ScriptedFaceSwaps] ApplyDallas " +
                    "room " + roomNum + " face " + face +
                    " -> " + texture + " (no stage row).");
            }
            return true;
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
            // See-through glass (Dec 17 2026 Child C): a stage
            // texture with D3 page alpha < 1 (MeshGlass1 0.21,
            // Dirty glass 0.12) renders transparent at that
            // alpha; the cloned initial material was opaque, so
            // the Chemical Control window read as a solid wall.
            // Opaque stages restore the opaque mode so a later
            // monitor/screen swap never stays ghosted.
            if (stage.Alpha >= 0f && stage.Alpha < 0.999f)
            {
                Material m = sched.Material;
                bool glassStage = stage.Texture != null &&
                    stage.Texture.IndexOf("glass",
                        StringComparison.OrdinalIgnoreCase) >= 0;
                if (glassStage &&
                    GlassGuard.ApplyUnlitGlassBlend(m,
                        GlassGuard.kClearGlassStageAlpha))
                {
                    // vat-glass4: Standard-alpha recipe never
                    // blended in this build (opaque black
                    // cover, alpha fixes were no-ops).
                    // Unlit Particles/Alpha Blended is proven
                    // in flight and reads identical both
                    // sides. Dec 19 2026 clear glass: Jason
                    // could see the vat but the MeshGlass1
                    // hatch on two misaligned panes blocked
                    // the view, so ApplyUnlitGlassBlend now
                    // REMOVES the stage texture (uniform
                    // white + faint tint, effective 0.06
                    // per pane, 0.116 for the vat pair).
                    Debug.Log("[ScriptedFaceSwaps] " +
                        sched.Record.TriggerName +
                        " face -> " + stage.Texture + " at " +
                        stage.AtS + "s alpha=" + stage.Alpha +
                        " CLEAR unlit alpha-blend alpha=" +
                        GlassGuard.kClearGlassStageAlpha +
                        " (hatch texture removed).");
                    return;
                }
                // The cloned initial material can wear a custom
                // opaque level shader with no _Mode/_SrcBlend
                // properties, so the Standard transparent-mode
                // setters below silently no-op and the glass
                // reads as a solid wall (Dec 17 14:15 Chemical
                // window: alpha 0.21 in the sidecar, opaque in
                // flight). Force the Standard shader for alpha
                // stages; opaque stages restore the clone's
                // original shader (stored on first alpha apply).
                if (m.shader == null ||
                    m.shader.name != "Standard")
                {
                    if (sched.OriginalShader == null)
                        sched.OriginalShader = m.shader;
                    Shader std = Shader.Find("Standard");
                    if (std != null)
                    {
                        m.shader = std;
                        m.mainTexture = tex;
                    }
                }
                // D3 glass has no specular sheen (Dec 17 2026
                // vat flight: glossy Standard overlay + pane
                // washed the window out under the room light).
                GlassGuard.ZeroGlassGloss(m);
                m.DisableKeyword("_EMISSION");
                if (m.HasProperty("_EmissionColor"))
                    m.SetColor("_EmissionColor", Color.black);
                m.SetFloat("_Mode", 3f);
                m.SetInt("_SrcBlend", (int)
                    UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)
                    UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.SetInt("_ZWrite", 0);
                m.DisableKeyword("_ALPHATEST_ON");
                m.EnableKeyword("_ALPHABLEND_ON");
                m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                m.renderQueue = 3000;
                // Glass stages get the really-see-through
                // treatment (alpha x0.38, tint capped; see
                // GlassGuard.ApplySeeThroughTint). Non-glass
                // alpha stages keep their authored alpha.
                bool isGlass = stage.Texture != null &&
                    stage.Texture.IndexOf("glass",
                        StringComparison.OrdinalIgnoreCase) >= 0;
                if (isGlass)
                {
                    // Fallback (Particles shader missing)
                    // is clear too: hatch texture off,
                    // faint alpha only.
                    m.mainTexture = Texture2D.whiteTexture;
                    m.mainTextureScale = Vector2.one;
                    m.mainTextureOffset = Vector2.zero;
                    GlassGuard.ApplySeeThroughTint(m,
                        GlassGuard.kClearGlassStageAlpha);
                }
                else if (m.HasProperty("_Color"))
                {
                    Color c = m.color;
                    c.a = stage.Alpha;
                    m.color = c;
                }
            }
            else if (stage.Alpha >= 0.999f)
            {
                Material m = sched.Material;
                if (sched.OriginalShader != null &&
                    m.shader != sched.OriginalShader)
                {
                    m.shader = sched.OriginalShader;
                    m.mainTexture = tex;
                }
                m.SetFloat("_Mode", 0f);
                m.SetInt("_SrcBlend", (int)
                    UnityEngine.Rendering.BlendMode.One);
                m.SetInt("_DstBlend", (int)
                    UnityEngine.Rendering.BlendMode.Zero);
                m.SetInt("_ZWrite", 1);
                m.DisableKeyword("_ALPHABLEND_ON");
                m.renderQueue = -1;
                if (m.HasProperty("_Color"))
                {
                    Color c = m.color;
                    c.a = 1f;
                    m.color = c;
                }
            }
            if (!(stage.Alpha >= 0f && stage.Alpha < 0.999f) &&
                sched.Material.HasProperty("_EmissionMap"))
            {
                sched.Material.SetTexture("_EmissionMap", tex);
                sched.Material.SetTextureOffset("_EmissionMap", Vector2.zero);
                sched.Material.EnableKeyword("_EMISSION");
            }
            Debug.Log("[ScriptedFaceSwaps] " + sched.Record.TriggerName +
                " face -> " + stage.Texture + " at " + stage.AtS +
                "s alpha=" + stage.Alpha + " gloss=0 shader=" +
                (sched.Material.shader != null
                    ? sched.Material.shader.name : "null") +
                ((stage.SlideU != 0f || stage.SlideV != 0f)
                    ? " (slide " + stage.SlideU + "," + stage.SlideV +
                      " scrolling)"
                    : "") + ".");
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
