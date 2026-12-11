using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Hostage billboard (RosetaStone Fix #7, Nov 29, 2026): the D1/D2 hostage is an
    // animated billboard rod (vclip #33, 8 frames, 64x64, 1.5 s loop, 0.1875 s/frame).
    // The roseta prefab (entity_prop_roseta_hostage) is a 1.0 m x 1.0 m vertical quad
    // wearing a 512x64 sprite sheet (the 8 verified D1 frames, left-to-right).
    // This patch adds a HostageBillboard behaviour to every roseta hostage at level
    // start: yaw-only camera facing (matching D1's vertical rod) + 8-frame sheet
    // advance at 0.1875 s. All hostages animate in lockstep from level start,
    // like D1's global vclip.
    //
    // The rescue/counting itself stays 100% stock (PropCryotube touch ->
    // CollectCryotube(m_index)); this script is visual fidelity only, following
    // the ConsoleMotion.cs precedent (Harmony patch + runtime AddComponent,
    // fail-open with try/catch logging). Stock cryotubes (entity_prop_cryotube)
    // are never touched: attachment is by prefab name, not by tag alone.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    public class GameplayManager_StartLevel_HostageBillboard
    {
        static void Postfix()
        {
            try { HostageBillboard.AttachAll(); }
            catch (System.Exception ex)
            {
                Debug.Log("[HostageBillboard] StartLevel postfix failed: " + ex.ToString());
            }
        }
    }

    public class HostageBillboard : MonoBehaviour
    {
        private const float kFrameTime = 0.1875f; // D1 vclip #33: 1.5 s / 8 frames
        private const int kFrames = 8;
        private const float kFrameU = 1f / kFrames; // one frame of the 512x64 sheet

        private Transform m_pod;
        private Material m_sheetMat; // the pod's shared sheet material (one per level)

        public static void AttachAll()
        {
            GameObject[] cryos = GameObject.FindGameObjectsWithTag("Cryotube");
            int attached = 0;
            foreach (GameObject go in cryos)
            {
                if (go == null || !go.name.StartsWith("entity_prop_roseta_hostage"))
                    continue;
                if (go.GetComponent<HostageBillboard>() != null)
                    continue;
                HostageBillboard bb = go.AddComponent<HostageBillboard>();
                if (bb != null)
                    attached++;
            }
            Debug.Log("[HostageBillboard] attached to " + attached + " hostage(s) (" + cryos.Length + " Cryotube-tagged objects).");
        }

        void Start()
        {
            try
            {
                m_pod = transform.Find("hostage_pod");
                if (m_pod == null)
                    throw new System.Exception("hostage_pod child not found");
                MeshRenderer rend = m_pod.GetComponent<MeshRenderer>();
                if (rend == null)
                    throw new System.Exception("hostage_pod has no MeshRenderer");
                m_sheetMat = rend.sharedMaterial;
                if (m_sheetMat == null)
                    throw new System.Exception("hostage_pod has no shared material");
                // One frame of the sheet at a time: scale the sheet UVs to 1/8 wide.
                // The offset (frame) is advanced in Update; the scale is set once here.
                // sharedMaterial is deliberate: all hostages share one sheet material
                // and animate in lockstep (D1's vclip is global too).
                m_sheetMat.mainTextureScale = new Vector2(kFrameU, 1f);
            }
            catch (System.Exception ex)
            {
                Debug.Log("[HostageBillboard] Start failed: " + ex.ToString());
                enabled = false;
            }
        }

        void Update()
        {
            try
            {
                if (m_pod == null || m_sheetMat == null)
                    return;
                Camera cam = Camera.main;
                if (cam != null)
                {
                    // Yaw-only facing: the quad is a vertical rod, so only the
                    // heading turns toward the camera (never pitch/roll).
                    Vector3 toCam = cam.transform.position - m_pod.position;
                    toCam.y = 0f;
                    if (toCam.sqrMagnitude > 0.0001f)
                    {
                        float yaw = Mathf.Atan2(toCam.x, toCam.z) * Mathf.Rad2Deg;
                        m_pod.rotation = Quaternion.Euler(0f, yaw, 0f);
                    }
                }
                // Frame advance: 8 frames at 0.1875 s, looping (D1 vclip #33).
                int frame = (int)(Time.time / kFrameTime) % kFrames;
                if (frame < 0)
                    frame += kFrames;
                m_sheetMat.mainTextureOffset = new Vector2(frame * kFrameU, 0f);
            }
            catch (System.Exception ex)
            {
                Debug.Log("[HostageBillboard] Update failed: " + ex.ToString());
                enabled = false;
            }
        }
    }
}
