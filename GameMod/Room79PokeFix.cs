using HarmonyLib;
using Overload;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Room-79 poke fix (Nov 29, 2026): hide room 79's faces from the
    // matcen tubes the way D3 does — by visibility, not by geometry.
    //
    // UNIVERSALIZATION EXCEPTION (Jason, Dec 11, 2026): this file
    // is the single deliberate hardcoded exception to the sidecar
    // universalization program -- every other consumer reads level
    // data from the bound sidecar; this one keeps its literals.
    // Root cause pinned Dec 11 (report
    // room79-pokefix-root-cause-2026-12-11.md, SHA-256
    // 813c6fd2...): not a converter or data defect. Room 79's
    // shell genuinely overlaps the matcen tubes (74/75) in D3's
    // authored data; D3 hid it with per-frame portal-window face
    // marking (runtime-only, no stored flag); Overload has no
    // portal-window culling, so the poke renders. The intrusion
    // condition is detectable at convert time in principle
    // (6 candidate pairs in L1, 2 analogs in L2) but not safely
    // gateable yet: candidates beyond room 79 are unprobed in
    // flight, victim+neighbours gating would cut legitimate
    // 2-hop portal visibility, and runtime mesh names are fragile
    // editor-export numbering. Contract record:
    // docs/sidecar-contract.md section 5 (converter repo).
    // REVISIT TRIGGER: a second flight-proven poke (candidates
    // L1 rooms 64/65/84, L2 rooms 21/25, or any future level) --
    // then build the general Option B poke_regions[] sidecar
    // section (schema_version bump) instead of a second
    // hardcoded file. One hardcoded file is an exception; two
    // would be a pattern done wrong.
    //
    // Phase 0 (verified on disk, live .sp 28ed89b3):
    //   D3 room 79 (417 faces, centre (757.43, 42.61, 451.18)) sits
    //   underneath the matcen tubes (rooms 74/75). Its ceiling (y=49.02,
    //   C-SSFloor2 faces f248/f249/f250) pokes into the north tube 74 and
    //   its tall P-She Pan2 walls (faces 261/262 among them, y 34.46-
    //   49.02) rise beside the south tube 75: 3 faces with centroids
    //   inside tube 74 + 17 with vertices inside; 12 with vertices
    //   inside tube 75. The live .sp carries them as ordinary render
    //   meshes (340 tris in the matcen-tube area, all is_render=True)
    //   and Overload renders every static mesh in view, so the poke
    //   shows. D3 hides them with per-frame portal-window face marking
    //   (render.cpp BuildRoomListSub + MarkFacesForRendering) — there is
    //   NO face flag that hides them (fflags 5 is the modal value).
    //   Room 79 is a REAL room the player can enter; its faces must
    //   stay visible from inside it. The room-25 tube slab is a
    //   SEPARATE sighting (room 20/26 floors, D3-faithful) and is NOT
    //   touched by this patch.
    //
    // Approach (a) DLL room-gated visibility (Phase 0 recommendation):
    //   the 15 room-79 render meshes (sm_0065_001-015, one per
    //   material, verified by position matching D3 room-79 dmesh tris
    //   to .sp tris: 799/876 at 0.05 m, same in 04d7de88 and 28ed89b3)
    //   are shown only while the player is in D3 rooms 78, 79 or 80 —
    //   the only rooms from which room 79 is visible through its
    //   portals (78 via the floor portal, 80 via the glass portals) —
    //   and hidden otherwise. This mirrors D3's portal-window outcome:
    //   from the tubes (74/75), the hub (76) and everywhere else, D3
    //   never marks a room-79 face visible. The poking faces sit on 4
    //   of the 15 meshes (0065_002 P-NovStripes, 0065_003 P-She Pan2,
    //   0065_005 P-CovPlain3, 0065_012 C-SSFloor2; 79 tris); gating all
    //   15 is the uniform rule and is robust to .sp changes.
    //   sm_0064_016 (glass, shared across rooms by design, 1
    //   room-79 tri) is deliberately NOT gated: hiding it would hide
    //   glass in other rooms.
    //
    // Why NOT (b) converter clipping: the poke faces ARE room 79's
    //   ceiling and walls — cutting them at the tube floor plane would
    //   cut holes in room 79's shell, visible from inside room 79.
    //   The "tube floor plane" is not a single plane (sloped floors
    //   51.50 -> 46.18). And (b) needs a full L1 reconvert + sky gate +
    //   passkey .sp patch re-application, risking the live 28ed89b3
    //   build for a problem the DLL solves without touching level
    //   data. D3 itself solves this with per-frame visibility, not
    //   geometry removal — this patch mirrors D3's mechanism. Full
    //   portal-window culling (c) is out of scope.
    //
    // Player-room test (Phase 0): POSITION-based, not segment-based.
    //   Segments cannot resolve the player's room here: .sp segments
    //   700/713 span the 76/78 portal region (the player in room 76
    //   and the player in room 78 share them), and room 79's interior
    //   has no dedicated .sp segment AABBs (98/125 grid points inside
    //   room 79 fall in ZERO segment AABBs — the player inside room 79
    //   keeps the segment they entered through). Position is exact:
    //   room 78 is a small box (x[752.51,761.76] y[50.75,57.46]
    //   z[446.55,455.80]) sitting in room 76's volume, joined by 4
    //   small portals; room 79 is a box up to its flat ceiling
    //   (y=49.02) plus the 78->79 portal shaft (room 78's x/z
    //   footprint) up to y=50.75; room 80 is its own box. The gate is
    //   evaluated every frame from GameManager.m_local_player's ship
    //   position and applied only on change.
    //
    // Fail-open: any exception logs and leaves the renderers as they
    //   are (visible = today's behavior). On a level without the 15
    //   meshes (any level but D3 L1) the manager does not start. Only
    //   Renderer.enabled is toggled — collision is untouched
    //   (CollisionMesh0065_000 is a separate object and is never
    //   gated), so the player cannot fly through anything new; the
    //   poke faces' collision was already there before this patch,
    //   exactly as in D3.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelRoom79)]
    public class GameplayManager_StartLevel_Room79PokeFix
    {
        static void Postfix()
        {
            try { Room79PokeFixManager.Start(); }
            catch (System.Exception ex)
            {
                Debug.Log("[Room79Poke] StartLevel postfix failed: " + ex.ToString());
            }
        }
    }

    public static class Room79PokeFixManager
    {
        private const string kManagerObjectName = "Room79PokeFixManager";
        private static GameObject s_manager;

        // The 15 room-79 render meshes in the live .sp (05ea2bd8).
        // Matched by name SUFFIX on the runtime GameObject name.
        // The level loader names the scene GameObject from the
        // per-mesh INSTANCE name ("sm_0065_001" etc., parented
        // under chunk Chunk0065) -- NOT the shared Mesh asset
        // name. (Nov 29 fix: the original suffixes matched the
        // asset names and never matched a runtime GameObject, so
        // the manager never started.)
        private static readonly string[] kMeshSuffixes = {
            "sm_0065_001", "sm_0065_002", "sm_0065_003",
            "sm_0065_004", "sm_0065_005", "sm_0065_006",
            "sm_0065_007", "sm_0065_008", "sm_0065_009",
            "sm_0065_010", "sm_0065_011", "sm_0065_012",
            "sm_0065_013", "sm_0065_014", "sm_0065_015",
        };

        public static void Start()
        {
            // Destroy a stale manager from an earlier StartLevel in this
            // scene (e.g. StartLevel called twice without a scene reload).
            if (s_manager != null)
                GameObject.Destroy(s_manager);
            s_manager = null;

            // Dec 28 squeeze2: room-79 meshes exist only on
            // D3 L1. On every other level the scan+retry ran
            // FindObjectsOfType<MeshRenderer> up to 11x in
            // the first 5 s (census: top consumer, 30-177 ms
            // scans averaged into the first windows). Gate on
            // level identity; unknown name fails open to the
            // old scan path (never skip a level we cannot name).
            string levelName = null;
            try { levelName = GameplayManager.Level.FileName; }
            catch (System.Exception) { levelName = null; }
            if (levelName != null &&
                levelName.ToLowerInvariant() != "d3_sp_level01")
            {
                Debug.Log("[Room79Poke] not D3 L1 (" +
                    levelName + "); scan skipped.");
                return;
            }
            List<Renderer> renderers = Scan();
            if (renderers.Count > 0)
            {
                StartGating(new GameObject(kManagerObjectName), renderers);
                return;
            }

            // No meshes on the first scan: do NOT conclude "not D3 L1"
            // yet. A one-shot scan at StartLevel is fragile (the scene
            // may still be settling), so retry for a few seconds and
            // only give up after the retry window expires.
            GameObject go = new GameObject(kManagerObjectName);
            Room79PokeFixRetryBehaviour retry = go.AddComponent<Room79PokeFixRetryBehaviour>();
            retry.Init();
            s_manager = go;
            Debug.Log("[Room79Poke] no room-79 render meshes on first scan; retrying for a few seconds.");
        }

        // Adds the gating behaviour to the given GameObject (which
        // becomes the manager) and logs the "started" line. Used by
        // Start() for the first-scan path and by the retry behaviour
        // when the meshes appear after StartLevel.
        public static void StartGating(GameObject go, List<Renderer> renderers)
        {
            Room79PokeFixBehaviour behaviour = go.AddComponent<Room79PokeFixBehaviour>();
            behaviour.Init(renderers);
            s_manager = go;
            Debug.Log("[Room79Poke] started: " + renderers.Count + " room-79 mesh renderer(s) gated.");
        }

        // Called by the retry behaviour when the retry window expires
        // with no meshes found: clear the manager slot (the retry
        // GameObject destroys itself).
        public static void Abandon()
        {
            s_manager = null;
        }

        internal static List<Renderer> Scan()
        {
            List<Renderer> found = new List<Renderer>();
            MeshRenderer[] all = Object.FindObjectsOfType<MeshRenderer>();
            foreach (MeshRenderer mr in all)
            {
                if (mr == null || mr.gameObject == null)
                    continue;
                string n = mr.gameObject.name;
                for (int i = 0; i < kMeshSuffixes.Length; i++)
                {
                    if (n.EndsWith(kMeshSuffixes[i]))
                    {
                        found.Add(mr);
                        break;
                    }
                }
            }
            return found;
        }
    }

    // Retries the mesh scan for a few seconds after StartLevel when the
    // first scan finds nothing. The scene may still be settling at
    // StartLevel; concluding "not D3 L1" on a single attempt is fragile
    // by construction. Uses wall-clock time (realtimeSinceStartup) so a
    // paused timeScale cannot stall the retry. Fail-open: the meshes
    // stay visible until the manager starts and the gate decides.
    public class Room79PokeFixRetryBehaviour : MonoBehaviour
    {
        private const float kRetryWindowSeconds = 5.0f;
        private const float kRetryIntervalSeconds = 0.5f;
        private float m_deadline;
        private float m_nextScan;

        public void Init()
        {
            m_deadline = Time.realtimeSinceStartup + kRetryWindowSeconds;
            m_nextScan = Time.realtimeSinceStartup + kRetryIntervalSeconds;
        }

        void Update()
        {
            if (Time.realtimeSinceStartup < m_nextScan)
                return;
            m_nextScan = Time.realtimeSinceStartup + kRetryIntervalSeconds;
            List<Renderer> renderers = Room79PokeFixManager.Scan();
            if (renderers.Count > 0)
            {
                Debug.Log("[Room79Poke] room-79 render meshes found on retry.");
                Room79PokeFixManager.StartGating(gameObject, renderers);
                Destroy(this);
                return;
            }
            if (Time.realtimeSinceStartup >= m_deadline)
            {
                Debug.Log("[Room79Poke] no room-79 render meshes in the scene (not D3 L1); manager not started.");
                Room79PokeFixManager.Abandon();
                Destroy(gameObject);
            }
        }
    }

    public class Room79PokeFixBehaviour : MonoBehaviour
    {
        private List<Renderer> m_renderers;
        private bool m_haveState;
        private bool m_shown;

        public void Init(List<Renderer> renderers)
        {
            m_renderers = renderers;
            m_haveState = false;
            m_shown = true;
            ApplyGate();
        }

        void Update()
        {
            try { ApplyGate(); }
            catch (System.Exception ex)
            {
                Debug.Log("[Room79Poke] Update failed: " + ex.ToString());
                enabled = false;
            }
        }

        private void ApplyGate()
        {
            bool show = PlayerInShowRegion();
            if (m_haveState && show == m_shown)
                return;
            m_haveState = true;
            m_shown = show;
            foreach (Renderer r in m_renderers)
            {
                if (r != null)
                    r.enabled = show;
            }
            Vector3 p = PlayerPosition();
            Debug.Log("[Room79Poke] room-79 meshes " + (show ? "SHOWN" : "HIDDEN") +
                " (player at " + p.x.ToString("F1") + ", " + p.y.ToString("F1") + ", " + p.z.ToString("F1") + ")");
        }

        private static Vector3 PlayerPosition()
        {
            Vector3 pos;
            if (TryPlayerPosition(out pos))
                return pos;
            return Vector3.zero;
        }

        private static bool TryPlayerPosition(out Vector3 pos)
        {
            pos = Vector3.zero;
            if (GameManager.m_local_player == null)
                return false;
            PlayerShip ship = GameManager.m_local_player.c_player_ship;
            if (ship != null && ship.transform != null)
            {
                pos = ship.transform.position;
                return true;
            }
            if (GameManager.m_local_player.transform != null)
            {
                pos = GameManager.m_local_player.transform.position;
                return true;
            }
            return false;
        }

        // SHOW iff the player is in D3 rooms 78, 79 or 80. Unknown
        // player position fails OPEN (visible = today's behavior).
        private static bool PlayerInShowRegion()
        {
            Vector3 p;
            if (!TryPlayerPosition(out p))
                return true;
            return InRoom78(p) || InRoom79(p) || InRoom80(p);
        }

        private static bool InBox(Vector3 p, float x0, float x1, float y0, float y1, float z0, float z1)
        {
            return p.x >= x0 && p.x <= x1 && p.y >= y0 && p.y <= y1 && p.z >= z0 && p.z <= z1;
        }

        // Room 78: small box (x[752.51,761.76] y[50.75,57.46]
        // z[446.55,455.80]) inside room 76's volume, joined by 4 small
        // portals; its floor (y=50.75) is the portal into room 79.
        private static bool InRoom78(Vector3 p)
        {
            return InBox(p, 752.51f, 761.76f, 50.75f, 57.46f, 446.55f, 455.80f);
        }

        // Room 79: box (x[731.79,783.06] y[34.46,50.75]
        // z[425.83,476.52]) up to its flat ceiling (y=49.02), plus the
        // 78->79 portal shaft (room 78's x/z footprint) up to y=50.75.
        // Above the ceiling outside the shaft is room 76/77 floor space.
        private static bool InRoom79(Vector3 p)
        {
            if (!InBox(p, 731.79f, 783.06f, 34.46f, 50.75f, 425.83f, 476.52f))
                return false;
            if (p.y <= 49.02f)
                return true;
            return p.x >= 752.51f && p.x <= 761.76f && p.z >= 446.55f && p.z <= 455.80f;
        }

        // Room 80: box (x[781.00,804.89] y[33.78,64.61]
        // z[438.73,463.62]); its glass portals look into room 79.
        private static bool InRoom80(Vector3 p)
        {
            return InBox(p, 781.00f, 804.89f, 33.78f, 64.61f, 438.73f, 463.62f);
        }
    }
}
