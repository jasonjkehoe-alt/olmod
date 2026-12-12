// DEBUG BUILD ONLY (Phase 3, Jason Dec 10 decision): diagnostic
// probe -- compiled only in the Debug configuration, absent
// from the shipped Release DLL. See LevelLifecycle.cs.
#if DEBUG
// CombinedProbe.cs -- combined diagnostic probe: key probe + position logger
// (Nov 29, 2026).
//
// Jason's go: Nov 29 ~21:39 ("Yes, build the combined probe").
// Two read-only, log-only probes in one DLL build, both read from the same
// flight (fly to the key in room 86 with the GuideBot leading, try to grab
// the key). One build, one deploy, one flight settles both the key grab and
// the bot's route.
//
// Part A -- key probe (P0; the L1 blocker). The key *should* work on disk
// and doesn't in flight, and the failure leaves no log trace. Background:
// ~/workspace/flight-video/d3-key-grab-investigation-2026-11-29.md (§1, §6,
// §8). Every link testable from disk is exonerated against the stock key
// (prefab, segment, .sp entity, ship geometry, physics matrix, runtime
// Item alive). The failure is runtime-only. This probe makes the runtime
// visible:
//   - On level load: the key Item's m_type, m_active, m_current_segment,
//     c_player_trigger.enabled/radius, Light presence (c_light is private,
//     so GetComponentInChildren<Light>() -- exactly what Item.Awake does),
//     and the key's runtime position.
//   - While the player is within 5 m of the key (at most once per second):
//     the player's segment and the key's segment (both from
//     LevelData.FindSegmentContainingWorldPosition, the same call the game
//     uses) and the ItemIsReachable result. ItemIsReachable itself is
//     private, so the reachability test is reimplemented here exactly as
//     the decompile has it (L53819-53826): same segment -> true, else
//     Pathfinding.SegmentsAreConnected(playerSeg, keySeg, -1, 3f).
//   - On any OnTriggerEnter on the key: the entering collider, the
//     player's segment, m_unlock_level, and whether AddKey() returned
//     true (unlock level before vs after).
//
//   Decisive reading:
//   - The [KEY PROBE] OnTriggerEnter pair fires and the prefix line names
//     the failing gate -> the fix targets that gate.
//   - The [KEY PROBE] proximity lines show the player inside the trigger
//     volume (inside_trigger_volume=true) but no OnTriggerEnter pair ever
//     fires -> event-delivery failure; the fix targets the event
//     delivery, not the gates.
//
// Part B -- position logger (GuideBot route ground truth). Once per second
// while a level is loaded: the player's position + segment, the GuideBot's
// position + segment + goal segment + lead mode + submode, and the key's
// position + segment + distance. The recorded flight is the ground truth
// for the bot's route: Bob lays Jason's flown path next to the bot's
// computed route, and the difference pinpoints exactly where the bot goes
// wrong (which segment it stalls in, a None cell, a wedge).
//
// READ-ONLY, by construction: the probe only reads state and logs. It
// never calls SetTexture / SetColor / EnableKeyword, never assigns a
// material or texture, never creates or destroys any level object (the
// only GameObject created is the probe's own manager host, destroyed and
// recreated per level load, mirroring Room79PokeFixManager). It never
// changes any Item field, trigger radius, layer, or Light. The Harmony
// prefix/postfix on Item.OnTriggerEnter only read state and log; they
// never skip or alter the original call.
// Fail-open throughout: any failure is logged and the level loads and
// plays unchanged.

using HarmonyLib;
using Overload;
using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameMod
{
    // Harmony patch on Item.OnTriggerEnter (decompile L53830,
    // "private void OnTriggerEnter(Collider other)"). The prefix stashes
    // the pre-call gate state and the postfix logs the outcome. It fires
    // for every Item in the level; both methods return immediately unless
    // the item is a KEY_SECURITY item (there is exactly one in D3 L1).
    // Prefix and postfix are paired per call and physics callbacks are
    // serialized on the main thread, so the static stash is safe.
    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    public static class Item_OnTriggerEnter_CombinedProbe
    {
        private const string kTag = "[KEY PROBE]";

        // Per-call stash, armed by the prefix, consumed by the postfix.
        private static bool s_armed;
        private static int s_unlockBefore;
        private static int s_playerSegBefore;
        private static int s_keySegBefore;
        private static bool s_reachableBefore;

        static void Prefix(Item __instance, Collider other)
        {
            try
            {
                s_armed = false;
                if (__instance == null || __instance.m_type != ItemType.KEY_SECURITY)
                    return;
                if (other == null)
                {
                    Debug.Log(kTag + " OnTriggerEnter: other is null (item=" + ItemName(__instance) + ")");
                    return;
                }

                Rigidbody rb = other.attachedRigidbody;
                PlayerShip ship = (rb != null) ? rb.GetComponent<PlayerShip>() : null;
                bool dying = (ship != null) ? (bool)ship.m_dying : false;

                int playerSeg = CombinedProbeManager.FindSegment(other.transform.position, -1);
                int keySeg = CombinedProbeManager.FindSegment(KeyPosition(__instance), __instance.m_current_segment);
                bool reachable = CombinedProbeManager.IsReachable(playerSeg, keySeg);
                int unlockBefore = CombinedProbeManager.UnlockLevel();

                s_unlockBefore = unlockBefore;
                s_playerSegBefore = playerSeg;
                s_keySegBefore = keySeg;
                s_reachableBefore = reachable;
                s_armed = true;

                Debug.Log(kTag + " OnTriggerEnter: collider=" + other.name +
                    " layer=" + other.gameObject.layer +
                    " rb=" + (rb != null ? "present" : "NULL") +
                    " ship=" + (ship != null ? "present" : "NULL") +
                    " dying=" + dying +
                    " player_seg=" + playerSeg +
                    " key_seg=" + keySeg +
                    " reachable=" + reachable +
                    " unlock_before=" + unlockBefore +
                    " mp=" + GameplayManager.IsMultiplayerActive);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " prefix failed (fail open): " + ex.ToString());
            }
        }

        static void Postfix(Item __instance, Collider other)
        {
            try
            {
                if (!s_armed)
                    return;
                s_armed = false;
                if (__instance == null || __instance.m_type != ItemType.KEY_SECURITY)
                    return;

                int unlockAfter = CombinedProbeManager.UnlockLevel();
                bool addKeyTrue = unlockAfter > s_unlockBefore;
                // c_go is Destroy()ed by the original when AddKey() returns
                // true; Unity's == reports a destroyed object as null.
                bool itemGone = (__instance.c_go == null) || (__instance.gameObject == null);

                Debug.Log(kTag + " OnTriggerEnter result: unlock_after=" + unlockAfter +
                    " addkey=" + addKeyTrue +
                    " item_gone=" + itemGone +
                    " item_active=" + __instance.m_active +
                    " (was: player_seg=" + s_playerSegBefore +
                    " key_seg=" + s_keySegBefore +
                    " reachable=" + s_reachableBefore + ")");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " postfix failed (fail open): " + ex.ToString());
            }
        }

        private static string ItemName(Item item)
        {
            try { return (item != null && item.gameObject != null) ? item.gameObject.name : "null"; }
            catch { return "unknown"; }
        }

        private static Vector3 KeyPosition(Item item)
        {
            if (item.c_transform != null)
                return item.c_transform.position;
            if (item.transform != null)
                return item.transform.position;
            return Vector3.zero;
        }
    }

    // Hook: postfix on GameplayManager.StartLevel -- the same point
    // ScreenProbe / TextureMotionManager / Room79PokeFix / TrapdoorMotion
    // run, by which time the level is fully loaded and the items exist.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelProbeCombined)]
    public static class GameplayManager_StartLevel_CombinedProbe
    {
        static void Postfix()
        {
            try { CombinedProbeManager.Start(); }
            catch (Exception ex)
            {
                Debug.Log("[KEY PROBE] StartLevel postfix failed: " + ex.ToString());
            }
        }
    }

    public static class CombinedProbeManager
    {
        private const string kKeyTag = "[KEY PROBE]";
        private const string kPosTag = "[POS LOG]";
        private const string kManagerObjectName = "CombinedProbeManager";

        // The D3 key's .sp position (live .sp 28ed89b3, key investigation
        // §3/§5). Used only to confirm the found KEY_SECURITY item is the
        // D3 key (it should be within a couple of metres at load).
        private static readonly Vector3 kExpectedKeyPos = new Vector3(736.65f, 37.04f, 420.54f);

        // Proximity radius for Part A.2 (metres, player-centre to
        // key-centre).
        private const float kProximityRadius = 5f;

        // Effective radius of the ship's mesh collider (investigation §4:
        // _ship_mesh_collider r=0.75 x scale 2.5 = 1.875). The trigger
        // overlaps the ship when centre distance < trigger radius + this.
        private const float kShipMeshColliderRadius = 1.875f;

        private static GameObject s_manager;

        public static void Start()
        {
            // Destroy a stale manager from an earlier StartLevel in this
            // scene (e.g. StartLevel called twice without a scene reload).
            if (s_manager != null)
                GameObject.Destroy(s_manager);
            s_manager = null;

            string scene = SceneManager.GetActiveScene().name;
            Item key = FindKeyItem();
            LogLoadState(scene, key);

            GameObject go = new GameObject(kManagerObjectName);
            CombinedProbeBehaviour behaviour = go.AddComponent<CombinedProbeBehaviour>();
            behaviour.Init(key);
            s_manager = go;
            Debug.Log(kPosTag + " started: interval=1.0s scene=" + scene +
                " key=" + (key != null ? "found" : "NOT FOUND"));
        }

        // Find the KEY_SECURITY item in the loaded level (there is exactly
        // one in D3 L1). Matches on m_type only -- no name or prefab
        // assumption, so a renamed/rebuilt key is still found.
        internal static Item FindKeyItem()
        {
            Item[] items = UnityEngine.Object.FindObjectsOfType<Item>();
            foreach (Item item in items)
            {
                if (item == null)
                    continue;
                if (item.m_type == ItemType.KEY_SECURITY)
                    return item;
            }
            return null;
        }

        private static void LogLoadState(string scene, Item key)
        {
            if (key == null)
            {
                Debug.Log(kKeyTag + " level loaded: scene=" + scene +
                    " key=NOT FOUND (no KEY_SECURITY Item in the scene)");
                return;
            }

            Vector3 pos = KeyPosition(key);
            int freshSeg = FindSegment(pos, key.m_current_segment);
            bool triggerEnabled = false;
            float triggerRadius = -1f;
            if (key.c_player_trigger != null)
            {
                triggerEnabled = key.c_player_trigger.enabled;
                triggerRadius = key.c_player_trigger.radius;
            }
            // c_light is private; GetComponentInChildren<Light>() is
            // exactly what Item.Awake uses to bind it.
            Light light = key.GetComponentInChildren<Light>();
            Rigidbody rb = key.c_rigidbody;

            Debug.Log(kKeyTag + " level loaded: scene=" + scene +
                " key=found name=" + key.gameObject.name +
                " pos=" + FmtVec(pos) +
                " dist_from_expected=" + Vector3.Distance(pos, kExpectedKeyPos).ToString("F2") +
                " type=" + ((int)key.m_type) +
                " active=" + key.m_active +
                " seg_stored=" + key.m_current_segment +
                " seg_fresh=" + freshSeg +
                " trigger_enabled=" + triggerEnabled +
                " trigger_radius=" + triggerRadius.ToString("F2") +
                " light=" + (light != null ? "present" : "ABSENT") +
                " light_intensity=" + (light != null ? light.intensity.ToString("F2") : "n/a") +
                " light_range=" + (light != null ? light.range.ToString("F2") : "n/a") +
                " rb_mass=" + (rb != null ? rb.mass.ToString("F2") : "n/a") +
                " rb_gravity=" + (rb != null ? rb.useGravity.ToString() : "n/a") +
                " rb_kinematic=" + (rb != null ? rb.isKinematic.ToString() : "n/a"));
        }

        internal static Vector3 KeyPosition(Item item)
        {
            if (item == null)
                return Vector3.zero;
            if (item.c_transform != null)
                return item.c_transform.position;
            if (item.transform != null)
                return item.transform.position;
            return Vector3.zero;
        }

        // Player position (same helper as TrapdoorMotion.PlayerInTriggerBox):
        // the player ship's transform, else the local player's transform.
        internal static bool TryPlayerPosition(out Vector3 pos)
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

        // The player's current key count (DoorLock enum as int).
        internal static int UnlockLevel()
        {
            if (GameManager.m_local_player == null)
                return -1;
            return (int)GameManager.m_local_player.m_unlock_level;
        }

        // Segment lookup through the game's own LevelData (the same call
        // the game uses). Returns -1 when there is no level data.
        internal static int FindSegment(Vector3 pos, int hint)
        {
            try
            {
                LevelData ld = GameManager.m_level_data;
                if (ld == null)
                    return -1;
                return ld.FindSegmentContainingWorldPosition(pos, hint);
            }
            catch
            {
                return -1;
            }
        }

        // ItemIsReachable reimplemented exactly as the decompile has it
        // (L53819-53826): same segment -> true, else
        // Pathfinding.SegmentsAreConnected(playerSeg, keySeg, -1, 3f).
        // ItemIsReachable itself is private, so it cannot be called.
        internal static bool IsReachable(int playerSeg, int keySeg)
        {
            if (playerSeg < 0 || keySeg < 0)
                return false;
            if (playerSeg == keySeg)
                return true;
            try
            {
                return Pathfinding.SegmentsAreConnected(playerSeg, keySeg, -1, 3f);
            }
            catch
            {
                return false;
            }
        }

        internal static string FmtVec(Vector3 v)
        {
            return "(" + v.x.ToString("F1") + ", " + v.y.ToString("F1") + ", " + v.z.ToString("F1") + ")";
        }
    }

    // Per-second ticker (1 Hz): player + GuideBot + key positions with
    // segments, plus the key-proximity line while the player is within
    // 5 m of the key. Log-only; never touches any level object.
    public class CombinedProbeBehaviour : MonoBehaviour
    {
        private Item m_key;
        private bool m_keyGoneLogged;
        private float m_timer;
        private int m_playerSegHint = -1;
        private int m_botSegHint = -1;
        private int m_keySegHint = -1;

        public void Init(Item key)
        {
            m_key = key;
            m_keyGoneLogged = false;
            m_timer = 0f;
            if (key != null)
                m_keySegHint = key.m_current_segment;
        }

        void Update()
        {
            try { Tick(); }
            catch (Exception ex)
            {
                Debug.Log("[POS LOG] Update failed: " + ex.ToString());
                enabled = false;
            }
        }

        private void Tick()
        {
            m_timer += Time.deltaTime;
            if (m_timer < 1.0f)
                return;
            m_timer = 0f;

            Vector3 playerPos;
            bool havePlayer = CombinedProbeManager.TryPlayerPosition(out playerPos);
            int playerSeg = -1;
            if (havePlayer)
            {
                playerSeg = CombinedProbeManager.FindSegment(playerPos, m_playerSegHint);
                if (playerSeg >= 0)
                    m_playerSegHint = playerSeg;
            }

            // GuideBot: public static Robot.m_guidebot (decompile L89614),
            // alive flag Robot.GuidebotAlive.
            string botPart = "bot=absent";
            if (Robot.GuidebotAlive && Robot.m_guidebot != null)
            {
                Robot bot = Robot.m_guidebot;
                Vector3 botPos = bot.transform.position;
                int botSeg = CombinedProbeManager.FindSegment(botPos, m_botSegHint);
                if (botSeg >= 0)
                    m_botSegHint = botSeg;
                botPart = "bot pos=" + CombinedProbeManager.FmtVec(botPos) +
                    " seg=" + botSeg +
                    " goal=" + Robot.m_guidebot_goal_segment +
                    " special_goal=" + Robot.m_guidebot_special_goal_segment +
                    " lead=" + Robot.m_guidebot_lead_mode +
                    " submode=" + Robot.AI_guidebot_submode;
            }

            // Key: detect the pickup (the original Destroy()s c_go when
            // AddKey() returns true) and log it once, then stop key
            // logging while the position logger keeps running.
            string keyPart = "key=absent";
            float dist = -1f;
            if (m_key != null)
            {
                Vector3 keyPos = CombinedProbeManager.KeyPosition(m_key);
                int keySeg = CombinedProbeManager.FindSegment(keyPos, m_keySegHint);
                if (keySeg >= 0)
                    m_keySegHint = keySeg;
                dist = havePlayer ? Vector3.Distance(playerPos, keyPos) : -1f;
                keyPart = "key pos=" + CombinedProbeManager.FmtVec(keyPos) +
                    " seg=" + keySeg +
                    " seg_stored=" + m_key.m_current_segment +
                    " active=" + m_key.m_active +
                    " dist=" + dist.ToString("F2");
            }
            else if (!m_keyGoneLogged)
            {
                m_keyGoneLogged = true;
                Debug.Log("[KEY PROBE] key gone (picked up or destroyed) at t=" +
                    Time.time.ToString("F1") + "s");
            }

            string playerPart = havePlayer
                ? "player pos=" + CombinedProbeManager.FmtVec(playerPos) + " seg=" + playerSeg
                : "player=absent";
            Debug.Log("[POS LOG] t=" + Time.time.ToString("F1") + "s " +
                playerPart + " " + botPart + " " + keyPart);

            // Part A.2: proximity line while the player is within 5 m of
            // the key. This is the line that decides outcome (b): if
            // inside_trigger_volume=true here and no OnTriggerEnter pair
            // ever fires, the physics event is not being delivered.
            if (m_key != null && havePlayer && dist >= 0f && dist <= 5f)
            {
                int keySeg = CombinedProbeManager.FindSegment(
                    CombinedProbeManager.KeyPosition(m_key), m_keySegHint);
                bool reachable = CombinedProbeManager.IsReachable(playerSeg, keySeg);
                float trigRadius = (m_key.c_player_trigger != null)
                    ? m_key.c_player_trigger.radius : -1f;
                bool insideTriggerVolume = (trigRadius >= 0f) &&
                    (dist < trigRadius + 1.875f);
                Debug.Log("[KEY PROBE] proximity: dist=" + dist.ToString("F2") +
                    " trigger_radius=" + trigRadius.ToString("F2") +
                    " inside_trigger_volume=" + insideTriggerVolume +
                    " player_seg=" + playerSeg +
                    " key_seg=" + keySeg +
                    " reachable=" + reachable);
            }
        }
    }
}
#endif // DEBUG
