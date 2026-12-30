using System;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Guided remote-pilot camera (Dec 29 2026). D3 truth:
    // firing a Guided missile puts the player's view in
    // the missile nose and the flight controls steer the
    // missile; the ship sits frozen. Until now we had
    // aim-direction steering (Dec 28 unit3) with the
    // camera earmark open.
    //
    // Mechanism (decompile-proven): the ship rewrites
    // c_camera_transform localPosition/rotation every
    // frame (AddCameraSway), so a LateUpdate override to
    // the missile nose rides the missile and restore is
    // automatic when the override stops. Cockpit hides
    // via c_cockpit.SetActive(false) (rear-view
    // precedent), restored exactly on exit. Input:
    // Controls.AnalogValue pitch/yaw/roll captured in a
    // FixedUpdateReadCachedControls postfix, ship
    // cc_turn_vec/cc_move_vec/cc_mouse_raw zeroed while
    // piloting (ship frozen, D3 behaviour).
    //
    // Exits (idempotent): missile explode/dead, thrust
    // timeout 30 s (life 35 s, missile coasts), fire
    // press detonate after grace, player death, level
    // start/load. VR/MP: no camera steal, aim-steer
    // fallback stands (named earmark). Pilot state is
    // never saved; StartLevel clears it. Mouse/gyro
    // steering (Dec 30, Jason: gyro-as-mouse could not
    // steer): cc_mouse_raw is captured BEFORE zeroing
    // and steers the missile; ship stays frozen.

    // Plain pure core (harness-loadable, no Unity fields).
    internal static class D3GuidedPilotCore
    {
        // Named tuning: input-rate caps (D3 page phys is
        // input-rate limited; 120 deg/s matches the
        // interim aim-steer cap, roll faster).
        public const float kPitchYawDegPerSec = 120f;
        public const float kRollDegPerSec = 180f;
        public const float kThrustTimeoutS = 30f;
        public const float kDetonateGraceS = 0.5f;
        public const float kNoseOffsetM = 0.6f;

        // Camera steal only in flat SP. VR/MP keep the
        // aim-direction steer fallback.
        public static bool PilotAllowed(bool vrActive,
            bool multiplayer)
        {
            return !vrActive && !multiplayer;
        }

        // Steer angle (deg) for one axis this tick.
        // axis: 0 pitch, 1 yaw, 2 roll. Input clamped.
        public static float SteerDeg(int axis, float input,
            float dt)
        {
            float rate = axis == 2
                ? kRollDegPerSec : kPitchYawDegPerSec;
            float v = input;
            if (v > 1f) v = 1f;
            if (v < -1f) v = -1f;
            if (dt < 0f) dt = 0f;
            return v * rate * dt;
        }

        // Mouse/gyro steer (Dec 30): raw mouse units to
        // degrees, clamped per capture so a flick cannot
        // snap the missile. Named tuning sensitivity;
        // first-input log in CaptureInput calibrates the
        // raw unit scale from Jason's flight log.
        public const float kMouseDegPerUnit = 0.15f;
        public const float kMouseMaxDegPerCapture = 12f;
        public static float MouseSteerDeg(float raw)
        {
            float deg = raw * kMouseDegPerUnit;
            if (deg > kMouseMaxDegPerCapture)
                deg = kMouseMaxDegPerCapture;
            if (deg < -kMouseMaxDegPerCapture)
                deg = -kMouseMaxDegPerCapture;
            return deg;
        }
        // Mouse right = yaw right; mouse up (raw y
        // positive in Unity convention) = nose up =
        // negative pitch in +pitch-down convention.
        public static float MouseYawDeg(float rawX)
        {
            return MouseSteerDeg(rawX);
        }
        public static float MousePitchDeg(float rawY)
        {
            return -MouseSteerDeg(rawY);
        }

        public static bool TimeoutDue(float elapsedS)
        {
            return elapsedS >= kThrustTimeoutS;
        }

        public static bool DetonateDue(float elapsedS,
            bool fireJustPressed)
        {
            return fireJustPressed &&
                elapsedS >= kDetonateGraceS;
        }

        // Exit decision, priority: dead missile, player
        // death, detonate, timeout. Returns reason or
        // null to keep piloting. detonate=true means the
        // caller explodes the missile on exit.
        public static string ExitReason(bool missileAlive,
            bool playerDying, float elapsedS,
            bool fireJustPressed, out bool detonate)
        {
            detonate = false;
            if (!missileAlive)
                return "explode";
            if (playerDying)
                return "player death";
            if (DetonateDue(elapsedS, fireJustPressed))
            {
                detonate = true;
                return "fire detonate";
            }
            if (TimeoutDue(elapsedS))
                return "thrust timeout";
            return null;
        }
    }

    internal static class D3GuidedPilot
    {
        private const string kTag = "[D3GuidedPilot]";
        private static Projectile s_proj;
        private static float s_speed;
        private static float s_startedAt;
        private static Quaternion s_orient;
        private static GameObject s_driver;
        private static bool s_cockpitWasActive;
        private static bool s_cockpitHidden;
        // Captured AnalogValue axes (FixedUpdate postfix):
        // pitch + = down input, yaw + = right, roll + =
        // right (cc_turn_vec sign conventions).
        internal static float s_pitch;
        internal static float s_yaw;
        internal static float s_roll;
        // Accumulated mouse/gyro degrees since last
        // FixedTick consumed them.
        private static float s_mousePitchDeg;
        private static float s_mouseYawDeg;
        private static bool s_mouseLogged;

        internal static bool IsPiloting(Projectile proj)
        {
            return s_proj != null && proj != null &&
                s_proj.GetInstanceID() ==
                    proj.GetInstanceID();
        }

        internal static bool Active
        {
            get { return s_proj != null; }
        }

        // Begin piloting a just-fired Guided missile.
        // Returns false (aim-steer fallback) in VR/MP or
        // when the ship/camera is unavailable.
        internal static bool Begin(Projectile proj,
            float speedMps)
        {
            try
            {
                if (proj == null || proj.c_rigidbody == null)
                    return false;
                if (!D3GuidedPilotCore.PilotAllowed(
                        GameplayManager.VRActive,
                        GameplayManager.IsMultiplayer ||
                        GameplayManager
                            .IsMultiplayerActive))
                {
                    Debug.Log(kTag + " VR/MP: no camera " +
                        "steal, aim-steer fallback " +
                        "(named earmark).");
                    return false;
                }
                Player player = GameManager.m_local_player;
                PlayerShip ship = player != null
                    ? player.c_player_ship : null;
                if (ship == null ||
                    ship.c_camera_transform == null)
                    return false;
                if (s_proj != null)
                    Exit("replaced by new guided shot");
                s_proj = proj;
                s_speed = speedMps > 0f ? speedMps
                    : proj.c_rigidbody.velocity.magnitude;
                s_startedAt = Time.time;
                Vector3 vel = proj.c_rigidbody.velocity;
                s_orient = vel.sqrMagnitude > 0.0001f
                    ? Quaternion.LookRotation(
                        vel.normalized,
                        ship.c_camera_transform.up)
                    : proj.transform.rotation;
                s_pitch = s_yaw = s_roll = 0f;
                s_mousePitchDeg = s_mouseYawDeg = 0f;
                s_mouseLogged = false;
                if (ship.c_cockpit != null)
                {
                    s_cockpitWasActive =
                        ship.c_cockpit.activeSelf;
                    ship.c_cockpit.SetActive(false);
                    s_cockpitHidden = true;
                }
                s_driver = new GameObject(
                    "D3GuidedPilotDriver");
                s_driver.AddComponent<
                    D3GuidedPilotDriver>();
                Debug.Log(kTag + " piloting speed=" +
                    s_speed + " thrustTimeout=" +
                    D3GuidedPilotCore.kThrustTimeoutS +
                    "s pitchYaw=" +
                    D3GuidedPilotCore
                        .kPitchYawDegPerSec +
                    "dps roll=" +
                    D3GuidedPilotCore.kRollDegPerSec +
                    "dps");
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Begin failed (fail " +
                    "open, aim-steer): " + ex.Message);
                s_proj = null;
                return false;
            }
        }

        // Idempotent exit: restore cockpit exactly, drop
        // the driver; camera restore is automatic (ship
        // rewrites c_camera_transform every frame).
        internal static void Exit(string reason)
        {
            if (s_proj == null && s_driver == null &&
                !s_cockpitHidden)
                return;
            try
            {
                Player player = GameManager.m_local_player;
                PlayerShip ship = player != null
                    ? player.c_player_ship : null;
                if (s_cockpitHidden && ship != null &&
                    ship.c_cockpit != null)
                    ship.c_cockpit.SetActive(
                        s_cockpitWasActive);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Exit cockpit restore " +
                    "failed: " + ex.Message);
            }
            s_cockpitHidden = false;
            s_proj = null;
            s_pitch = s_yaw = s_roll = 0f;
            s_mousePitchDeg = s_mouseYawDeg = 0f;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            Debug.Log(kTag + " exit: " + reason);
        }

        internal static void OnMissileExploded(
            Projectile proj)
        {
            if (IsPiloting(proj))
                Exit("explode");
        }

        // Driver tick (Update): exit checks + detonate.
        internal static void Tick()
        {
            if (s_proj == null)
                return;
            Player player = GameManager.m_local_player;
            PlayerShip ship = player != null
                ? player.c_player_ship : null;
            bool dying = ship == null ||
                (bool)ship.m_dying || (bool)ship.m_dead;
            bool alive = s_proj.m_alive &&
                s_proj.c_rigidbody != null;
            float elapsed = Time.time - s_startedAt;
            bool fire = Controls.JustPressed(
                    CCInput.FIRE_MISSILE) ||
                Controls.JustPressed(CCInput.FIRE_WEAPON);
            bool detonate;
            string reason = D3GuidedPilotCore.ExitReason(
                alive, dying, elapsed, fire,
                out detonate);
            if (reason == null)
                return;
            Projectile proj = s_proj;
            Exit(reason);
            if (detonate && proj != null && proj.m_alive)
                proj.Explode(false);
        }

        // Driver FixedUpdate: steer the missile from the
        // captured axes at the named rates, speed pinned
        // to the page speed.
        internal static void FixedTick()
        {
            if (s_proj == null || !s_proj.m_alive ||
                s_proj.c_rigidbody == null)
                return;
            float dt = Time.fixedDeltaTime;
            float pitchDeg = D3GuidedPilotCore.SteerDeg(
                0, s_pitch, dt) + s_mousePitchDeg;
            float yawDeg = D3GuidedPilotCore.SteerDeg(
                1, s_yaw, dt) + s_mouseYawDeg;
            s_mousePitchDeg = 0f;
            s_mouseYawDeg = 0f;
            float rollDeg = D3GuidedPilotCore.SteerDeg(
                2, s_roll, dt);
            if (pitchDeg != 0f || yawDeg != 0f ||
                rollDeg != 0f)
            {
                // Local-frame rotations: +pitch input
                // (down) about +right pitches nose down,
                // +yaw about +up turns right, +roll
                // about +forward rolls right.
                Quaternion q =
                    Quaternion.AngleAxis(yawDeg,
                        Vector3.up) *
                    Quaternion.AngleAxis(pitchDeg,
                        Vector3.right) *
                    Quaternion.AngleAxis(rollDeg,
                        Vector3.forward);
                s_orient = s_orient * q;
            }
            Vector3 dir = s_orient * Vector3.forward;
            s_proj.c_rigidbody.velocity =
                dir.normalized * s_speed;
            s_proj.transform.rotation = s_orient;
        }

        // Driver LateUpdate: nose camera override, after
        // the ship rewrote c_camera_transform this frame.
        internal static void LateTick()
        {
            if (s_proj == null || !s_proj.m_alive)
                return;
            Player player = GameManager.m_local_player;
            PlayerShip ship = player != null
                ? player.c_player_ship : null;
            if (ship == null ||
                ship.c_camera_transform == null)
                return;
            Vector3 dir = s_orient * Vector3.forward;
            Vector3 pos = s_proj.transform.position +
                dir.normalized *
                    D3GuidedPilotCore.kNoseOffsetM;
            ship.c_camera_transform.position = pos;
            ship.c_camera_transform.rotation = s_orient;
        }

        internal static float ElapsedS
        {
            get
            {
                return s_proj == null ? 0f
                    : Time.time - s_startedAt;
            }
        }

        // Input capture postfix body: read AnalogValue
        // axes, then freeze the ship.
        internal static void CaptureInput(PlayerShip ship)
        {
            if (s_proj == null || ship == null ||
                ship.c_player == null)
                return;
            s_pitch = Controls.AnalogValue(
                CCInput.PITCH_UP, CCInput.PITCH_DOWN);
            s_yaw = Controls.AnalogValue(
                CCInput.TURN_LEFT, CCInput.TURN_RIGHT);
            s_roll = Controls.AnalogValue(
                CCInput.ROLL_LEFT, CCInput.ROLL_RIGHT);
            // Mouse/gyro (Dec 30): capture raw BEFORE
            // zeroing; gyro-as-mouse arrives here, not
            // in AnalogValue stick axes.
            Vector2 mouse = ship.c_player.cc_mouse_raw;
            if (mouse.x != 0f || mouse.y != 0f)
            {
                s_mouseYawDeg +=
                    D3GuidedPilotCore.MouseYawDeg(mouse.x);
                s_mousePitchDeg +=
                    D3GuidedPilotCore.MousePitchDeg(mouse.y);
                if (!s_mouseLogged)
                {
                    s_mouseLogged = true;
                    Debug.Log(kTag + " mouse steer first" +
                        " raw=(" + mouse.x + "," +
                        mouse.y + ") deg_per_unit=" +
                        D3GuidedPilotCore.kMouseDegPerUnit);
                }
            }
            ship.c_player.cc_turn_vec = Vector3.zero;
            ship.c_player.cc_move_vec = Vector3.zero;
            ship.c_player.cc_mouse_raw = Vector2.zero;
        }
    }

    public class D3GuidedPilotDriver : MonoBehaviour
    {
        private void Update()
        {
            try { D3GuidedPilot.Tick(); }
            catch (Exception ex)
            {
                Debug.Log("[D3GuidedPilot] Tick failed: " +
                    ex.Message);
                D3GuidedPilot.Exit("tick error");
            }
        }

        private void FixedUpdate()
        {
            try { D3GuidedPilot.FixedTick(); }
            catch (Exception ex)
            {
                Debug.Log("[D3GuidedPilot] FixedTick " +
                    "failed: " + ex.Message);
            }
        }

        private void LateUpdate()
        {
            try { D3GuidedPilot.LateTick(); }
            catch (Exception ex)
            {
                Debug.Log("[D3GuidedPilot] LateTick " +
                    "failed: " + ex.Message);
            }
        }

        // Green cross + GUIDED/time overlay.
        private void OnGUI()
        {
            if (!D3GuidedPilot.Active)
                return;
            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;
            Color old = GUI.color;
            GUI.color = Color.green;
            GUI.DrawTexture(new Rect(cx - 14f, cy - 1f,
                28f, 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(cx - 1f, cy - 14f,
                2f, 28f), Texture2D.whiteTexture);
            float remain = D3GuidedPilotCore
                .kThrustTimeoutS -
                D3GuidedPilot.ElapsedS;
            if (remain < 0f) remain = 0f;
            GUI.Label(new Rect(cx - 60f, cy + 22f, 120f,
                24f), "GUIDED " +
                remain.ToString("0.0") + "s");
            GUI.color = old;
        }
    }

    [HarmonyPatch(typeof(PlayerShip),
        "FixedUpdateReadCachedControls")]
    public class D3GuidedPilot_ReadControls
    {
        static void Postfix(PlayerShip __instance)
        {
            try { D3GuidedPilot.CaptureInput(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[D3GuidedPilot] input capture " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }
}
