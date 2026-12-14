using HarmonyLib;
using Overload;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Animated secret trapdoors (Nov 29, 2026): D3's deimostrapdoor
    // (mine_26) in the three secret pits (Start/Key/Tower) animates
    // exactly like D3 — the two leaves swing down into the pit on
    // approach or on a shot, hold, then close. D3-exact (Jason, Nov 29:
    // "do the trap doors as animated doors, do it exactly like [D3],
    // shooting can open too").
    //   D3 truth (secret-trapdoor-probe-2026-11-29.md): deimostrapdoor,
    //   OBJ_DOOR (otype 17, oid 47), door table open 1.0 s / hold 2.0 s /
    //   close 3.0 s, hit_points 0 (it opens, never explodes); trigger is
    //   engine-driven via the generic door script (EVT_COLLIDE — the
    //   player flying into/touching the hatch opens it; a weapon hit
    //   opens it too, never destroys it); closes again (DF_AUTO,
    //   re-triggerable from either side).
    //   The .oof RANI tracks (deimostrapdoor.oof, MD5 bec5bdc5): sm2
    //   (DOOR1, +X leaf) rotates +90 deg about Z, sm3 (DOOR2, -X leaf)
    //   -90 deg, with a +-11 deg / +-5 deg settle wobble; PANI all zero
    //   (pure hinge). RANI keys are DELTAS (polymodel.cpp L1932-1941
    //   composes each key's matrix onto the accumulated base), so the
    //   track here is the CUMULATIVE angle. The tables below are the
    //   12-key compressed track from tools/trapdoor_keyframes.py.
    //   The leaves swing DOWN into the pit (D3's +90 deg about Z for sm2
    //   sends its centre seam from (-2.824,+0.135) relative to the pivot
    //   to (-0.135,-2.824) -- ~2.96 m below the panel plane); both leaves
    //   end hanging vertically along the pit walls.
    //
    // Trigger path: there is NO .sp trigger for the trapdoor (the old
    // panel had none either) — this patch detects the trigger itself:
    //   (a) PROXIMITY: the player inside the trigger box (the hatch
    //       footprint + 1 m horizontally, Y from 7.5 m below the panel
    //       (the pit, ~6.7 m deep) to 3 m above it) — BOTH sides, so the
    //       player inside the pit re-opens the door and can never be
    //       trapped under a closed, indestructible hatch.
    //   (b) SHOOT-TO-OPEN: a player projectile (layer 12) inside the
    //       same box — a shot opens the hatch, no damage (D3's weapon
    //       hit opens it too, never destroys it).
    // The trigger box is evaluated in the carrier's rotated frame
    // (rotation only, scale-independent), so the in-plane yaw of each
    // pit's hatch is handled.
    //
    // Scope gate (Universalization Phase 2b-3, Dec 11, 2026): the
    // carrier must sit at a pit mouth named by the level's D3
    // sidecar pits[] records (role trapdoor_pit; positions are the
    // emitted prop positions — the precise values the deleted 2-dp
    // L1 literals were roundings of). This matters because the
    // mine_26 prefab is SHARED: L2's circular door rides the same
    // carrier, and it must NOT get trapdoor motion (CircularDoor.cs
    // owns that carrier). Its record lives in circular_doors[],
    // which the loader never parses into pits[], so the gate
    // cannot fire on it — strictly safer than the old position
    // list. No bound sidecar (absent/refused) = feature off, no
    // literal fallback. A moving_sm2 carrier anywhere else is
    // skipped (logged, not attached).
    //
    // Collider: the poc _stump BoxCollider (5.66 x 0.30 x 5.06, the pit
    // opening) is DISABLED while the cycle runs (so the player can dive
    // in during the 1 s open swing) and re-enabled when the door is
    // fully closed. The cycle is a pure state machine (TrapdoorCycle,
    // no Unity types) so the C# harness can drive it directly.
    //
    // Fail-open: any exception logs and the door stays closed and solid
    // (today's behavior — the secret is still reachable by the old
    // route only if the panel is gone, so a failed patch degrades to
    // a closed hatch, never a crash or a trap).
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelTrapdoor)]
    public class GameplayManager_StartLevel_TrapdoorMotion
    {
        static void Postfix()
        {
            try { TrapdoorMotionManager.Start(); }
            catch (System.Exception ex)
            {
                Debug.Log("[Trapdoor] StartLevel postfix failed: " + ex.ToString());
            }
        }
    }

    public static class TrapdoorMotionManager
    {
        // Carrier-to-pit-record match tolerance (class (a) tuning,
        // unchanged from the literal gate). Pit positions come
        // from the sidecar pits[] records, never from literals.
        private const float kGateRadius = 2.0f;

        public static void Start()
        {
            // Resolve the sidecar once per level init; null means
            // absent/refused and the gate below matches nothing
            // (feature off, refusal already logged by the loader).
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            Transform[] all = Object.FindObjectsOfType<Transform>();
            int attached = 0, skipped = 0;
            foreach (Transform t in all)
            {
                if (t == null || t.name != "moving_sm2" || t.parent == null)
                    continue;
                Transform carrier = t.parent;
                if (!IsTrapdoorPit(data, carrier.position))
                {
                    Debug.Log("[Trapdoor] moving_sm2 carrier at " + carrier.position +
                        " is not a sidecar trapdoor pit (skipped — e.g. circular door carrier).");
                    skipped++;
                    continue;
                }
                if (carrier.gameObject.GetComponent<TrapdoorMotion>() != null)
                    continue;
                TrapdoorMotion motion =
                    carrier.gameObject.AddComponent<TrapdoorMotion>();
                // Wave 2B: hand the matched pit record's door
                // sounds to the animator (nearest pits[] record
                // inside the same gate radius).
                D3Sidecar.PitRecord pit = MatchPit(data,
                    carrier.position);
                motion.Sounds = pit != null ? pit.Sounds : null;
                // Wave 3 keyframes: the general player drives
                // the pose from the sidecar keyframes[] record
                // for this pit's D3 type (deimostrapdoor,
                // playback general). Absent/non-general record
                // (older sidecar) = hand tables below, the
                // stock fallback; timing/collider/sounds stay
                // with TrapdoorCycle either way.
                D3Sidecar.KeyframeRecord kf = pit != null
                    ? KeyframePlayer.RecordForGname(data,
                        pit.D3Type)
                    : null;
                motion.Keyframes = KeyframePlayer.IsPlayable(kf)
                    ? kf : null;
                attached++;
                Debug.Log("[Trapdoor] attached to pit carrier at " + carrier.position);
            }
            Debug.Log("[Trapdoor] StartLevel: attached " + attached +
                " trapdoor(s), skipped " + skipped + " non-pit moving_sm2 carrier(s).");
        }

        // The shipped gate, factored data-only (no game state) so
        // the offline verifier drives the exact code Start() uses.
        // Null data (sidecar absent/refused) matches nothing.
        internal static bool IsTrapdoorPit(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            if (data == null)
                return false;
            return data.MatchesPit(pos, kGateRadius);
        }

        // Nearest pits[] record inside the gate radius (Wave 2B
        // sound identity); null when none / no sidecar.
        internal static D3Sidecar.PitRecord MatchPit(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            if (data == null)
                return null;
            D3Sidecar.PitRecord best = null;
            float bestDist = float.MaxValue;
            foreach (D3Sidecar.PitRecord rec in data.Pits)
            {
                float d = Vector3.Distance(pos, rec.Pos);
                if (d <= kGateRadius && d < bestDist)
                {
                    bestDist = d;
                    best = rec;
                }
            }
            return best;
        }
    }

    // Pure trapdoor cycle state machine (no Unity types — the C# harness
    // drives this class directly via reflection). Times in seconds since
    // the cycle started; m_time < 0 means idle/closed.
    //   CLOSED: trigger starts the cycle (m_time = 0).
    //   OPENING (0 <= t < 1): a trigger is ignored (already opening).
    //   OPEN (1 <= t < 3): a trigger restarts the hold (m_time = 1).
    //   CLOSING (3 <= t < 6): a trigger restarts the cycle (m_time = 0).
    // The collider is disabled while the cycle runs, enabled when closed.
    public class TrapdoorCycle
    {
        // Keyframe track: (time, angle deg). Open 1.0 s (frames 0->20),
        // hold 2.0 s (frame 20), close 3.0 s (frames 20->0, wobble
        // retraced in reverse). Generated by tools/trapdoor_keyframes.py
        // from the raw .oof RANI deltas (sm2: f10 +90, f13 -11, f16 +11,
        // f18 -5, f20 +5; sm3 is the exact mirror).
        public static readonly float[] kTimes = {
            0.00f, 0.50f, 0.65f, 0.80f, 0.90f, 1.00f,
            3.00f, 3.30f, 3.60f, 4.05f, 4.50f, 6.00f };
        public static readonly float[] kSm2Angles = {
            0f, 90f, 79f, 90f, 85f, 90f,
            90f, 85f, 90f, 79f, 90f, 0f };
        public static readonly float[] kSm3Angles = {
            0f, -90f, -79f, -90f, -85f, -90f,
            -90f, -85f, -90f, -79f, -90f, 0f };
        public const float kCycleDuration = 6.0f;
        public const float kOpenDuration = 1.0f;
        public const float kHoldEnd = 3.0f;

        private float m_time = -1f;

        public bool IsActive { get { return m_time >= 0f; } }
        public float Time { get { return m_time; } }
        public bool ColliderEnabled { get { return !IsActive; } }

        public float Sm2Angle
        {
            get { return IsActive ? SampleFloat(kTimes, kSm2Angles, m_time) : 0f; }
        }

        public float Sm3Angle
        {
            get { return IsActive ? SampleFloat(kTimes, kSm3Angles, m_time) : 0f; }
        }

        // D3 frame at cycle time t (Wave 3 keyframes): open
        // frames 0->20 over 1 s, hold frame 20, close 20->0
        // over 3 s (wobble retraced in reverse). The general
        // sampler's pose at this frame reproduces the hand
        // angle tables above within their whole-degree
        // rounding (verifier control).
        public float Frame
        {
            get
            {
                if (!IsActive)
                    return 0f;
                if (m_time < kOpenDuration)
                    return 20f * m_time / kOpenDuration;
                if (m_time < kHoldEnd)
                    return 20f;
                return 20f * (1f - (m_time - kHoldEnd)
                    / (kCycleDuration - kHoldEnd));
            }
        }

        public void Update(float dt, bool trigger)
        {
            if (trigger)
            {
                if (!IsActive)
                    m_time = 0f;
                else if (m_time >= kOpenDuration && m_time < kHoldEnd)
                    m_time = kOpenDuration;
                else if (m_time >= kHoldEnd)
                    m_time = 0f;
                // OPENING (0 <= t < 1): ignore — already opening.
            }
            if (IsActive)
            {
                m_time += dt;
                if (m_time >= kCycleDuration)
                    m_time = -1f;
            }
        }

        // Piecewise-linear sample of a (time, float) track (same as
        // DataClawMotion/ConsoleMotion). Clamps to the first/last value
        // outside the range.
        public static float SampleFloat(float[] times, float[] values, float t)
        {
            if (t <= times[0])
                return values[0];
            for (int i = 1; i < times.Length; i++)
            {
                if (t <= times[i])
                {
                    float f = (t - times[i - 1]) / (times[i] - times[i - 1]);
                    return values[i - 1] + (values[i] - values[i - 1]) * f;
                }
            }
            return values[values.Length - 1];
        }
    }

    // The per-pit animator. Added to a pit carrier at StartLevel (gated
    // to the sidecar pits[] mouths by TrapdoorMotionManager). Rotates
    // moving_sm2 / moving_sm3 about Z per the D3 RANI track and disables
    // the _stump BoxCollider while the cycle runs. Re-triggerable: a
    // touch or a shot while closing re-opens the door; while open it
    // extends the hold; the player inside the pit holds it open.
    public class TrapdoorMotion : MonoBehaviour
    {
        // Trigger box (carrier-local metres, rotation only): the hatch
        // footprint (half 2.83 x 2.53) + 1 m margin horizontally; Y from
        // 7.5 m below the panel (the pit, ~6.7 m deep) to 3 m above it.
        private const float kHalfX = 3.83f;
        private const float kHalfZ = 3.53f;
        private const float kBelow = 7.5f;
        private const float kAbove = 3.0f;
        private const int kProjectileLayerMask = 1 << 12;

        private static readonly Vector3 kSpinAxis = Vector3.forward; // sm2/sm3 RANI: Z

        // Wave 2B door-page open/close sounds for this pit
        // (sidecar pits[] record matched at attach); null =
        // silent trapdoor, as before.
        internal D3Sidecar.DoorSoundsRecord Sounds;

        // Wave 3 keyframes record (general playback) or null
        // for the hand-table fallback.
        internal D3Sidecar.KeyframeRecord Keyframes;
        private KeyframeMotion m_keyframeMotion;

        private Transform m_sm2, m_sm3;
        private BoxCollider m_stumpCollider;
        private TrapdoorCycle m_cycle;
        private readonly Collider[] m_hitBuffer = new Collider[4];

        void Start()
        {
            try
            {
                m_sm2 = transform.Find("moving_sm2");
                if (m_sm2 == null)
                    throw new System.Exception("moving_sm2 not found");
                m_sm3 = transform.Find("moving_sm3");
                if (m_sm3 == null)
                    throw new System.Exception("moving_sm3 not found");
                Transform stump = transform.Find("_stump");
                if (stump == null)
                    throw new System.Exception("_stump not found");
                m_stumpCollider = stump.GetComponent<BoxCollider>();
                if (m_stumpCollider == null)
                    throw new System.Exception("_stump has no BoxCollider");
                m_cycle = new TrapdoorCycle();
                if (Keyframes != null)
                {
                    m_keyframeMotion =
                        GetComponent<KeyframeMotion>();
                    if (m_keyframeMotion == null)
                        m_keyframeMotion =
                            gameObject.AddComponent<KeyframeMotion>();
                    if (!m_keyframeMotion.Bind(Keyframes))
                    {
                        Debug.Log("[Trapdoor] keyframes bind "
                            + "failed; hand tables stand");
                        m_keyframeMotion = null;
                        Keyframes = null;
                    }
                    else
                        Debug.Log("[Trapdoor] general keyframe "
                            + "player bound (" + Keyframes.Gname
                            + ", " + Keyframes.Tracks.Count
                            + " tracks)");
                }
            }
            catch (System.Exception ex)
            {
                Debug.Log("[Trapdoor] Start failed: " + ex.ToString());
                enabled = false;
            }
        }

        void Update()
        {
            try
            {
                bool trigger = PlayerInTriggerBox() || ProjectileInTriggerBox();
                bool wasActive = m_cycle.IsActive;
                float prevTime = m_cycle.Time;
                m_cycle.Update(Time.deltaTime, trigger);
                // Wave 2B: D3 trapdoor open/close sounds on cycle
                // transitions -- open on a trigger that starts or
                // restarts the cycle (closed, or re-open from
                // closing), close when the hold expires into
                // closing. Hold-restart triggers stay silent.
                if (Sounds != null)
                {
                    if (trigger && (!wasActive ||
                            prevTime >= TrapdoorCycle.kHoldEnd))
                        DoorBotSounds.PlayDoorRecordSound(Sounds,
                            true, transform.position);
                    else if (wasActive &&
                            prevTime < TrapdoorCycle.kHoldEnd &&
                            m_cycle.IsActive &&
                            m_cycle.Time >= TrapdoorCycle.kHoldEnd)
                        DoorBotSounds.PlayDoorRecordSound(Sounds,
                            false, transform.position);
                }
                if (m_keyframeMotion != null)
                    m_keyframeMotion.ApplyFrame(m_cycle.Frame);
                else
                {
                    m_sm2.localRotation = Quaternion.AngleAxis(m_cycle.Sm2Angle, kSpinAxis);
                    m_sm3.localRotation = Quaternion.AngleAxis(m_cycle.Sm3Angle, kSpinAxis);
                }
                m_stumpCollider.enabled = m_cycle.ColliderEnabled;
            }
            catch (System.Exception ex)
            {
                Debug.Log("[Trapdoor] Update failed: " + ex.ToString());
                enabled = false;
            }
        }

        private bool PlayerInTriggerBox()
        {
            if (GameManager.m_local_player == null)
                return false;
            PlayerShip ship = GameManager.m_local_player.c_player_ship;
            Vector3 p;
            if (ship != null && ship.transform != null)
                p = ship.transform.position;
            else if (GameManager.m_local_player.transform != null)
                p = GameManager.m_local_player.transform.position;
            else
                return false;
            // Carrier-local offset (rotation only — independent of the
            // carrier's localScale, which the .sp sets to ~1.0 anyway).
            Vector3 local = Quaternion.Inverse(transform.rotation) * (p - transform.position);
            return local.x >= -kHalfX && local.x <= kHalfX &&
                   local.z >= -kHalfZ && local.z <= kHalfZ &&
                   local.y >= -kBelow && local.y <= kAbove;
        }

        private bool ProjectileInTriggerBox()
        {
            // Same box as the player trigger, as a physics query: centre
            // offset down so the Y range is [-7.5, +3.0] about the panel.
            Vector3 center = transform.position + transform.up * ((kAbove - kBelow) * 0.5f);
            Vector3 halfExtents = new Vector3(kHalfX, (kAbove + kBelow) * 0.5f, kHalfZ);
            int n = Physics.OverlapBoxNonAlloc(center, halfExtents, m_hitBuffer,
                transform.rotation, kProjectileLayerMask);
            return n > 0;
        }
    }
}
