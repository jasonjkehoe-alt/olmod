using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // SwatterAim driver — APPLIED Dec 2, 2026 on branch swatter-redo
    // (off door-guidebot-matcen-merged @ d924022); staged only, NOT
    // deployed. See DESIGN.md in the draft folder for the evidence
    // and the checklist that was run against the merged line.
    //
    // Problem (investigation ~/workspace/flight-video/
    // swatter-swivel-investigation-2026-12-02.md): D3 aims a Swatter by
    // rotating only its two turret submodels about their own pivots; the
    // base never moves. Our build flattens all 11 submodels into one
    // rigid mesh, and Overload's aim code (Robot.AimTowardsTarget,
    // decompile L97674) rotates the WHOLE mesh about the model origin in
    // full 3D — so the 3 m base pitches with the aim and lifts up to
    // ~0.9 m off the ledge at 20 deg of aim pitch.
    //
    // Fix (Option A, D3-faithful): the Tier 2 re-export splits the mesh
    // into base + moving_yaw + moving_pitch (prefab contract §7.2 of the
    // investigation). This driver, attached to the two Swatter Robots:
    //   1. forces the root back to its spawn rotation every LateUpdate
    //      (undoing whatever AimTowardsTarget applied that frame), so
    //      the base never moves;
    //   2. yaws moving_yaw to face the target (360 deg traverse, D3
    //      $fov=360.0) and pitches moving_pitch to the target elevation,
    //      clamped to +/-30 deg (D3 $fov=60.0 = 60 deg TOTAL traverse —
    //      see kPitchLimitDeg and DESIGN.md for the proof);
    //   3. re-points Robot.fire_pos at the pitch child's _fire_pos0/1 so
    //      shots originate at the gun and inherit the head's rotation;
    //   4. recomputes m_target_angle_diff from the HEAD's forward (see
    //      Robot_UpdateTargetInfo_SwatterAim below), because the frozen
    //      root would otherwise freeze the stock fire gate.
    //
    // Identification (Phase 2b-1, Dec 11, 2026): the level's D3
    // sidecar (D3Sidecar.cs) carries the one swatters[] list, shared
    // with SwatterHp.cs — the hardcoded positions that used to be
    // duplicated here (precise) and in SwatterHp.cs (rounded to
    // 1 decimal) are deleted; the sidecar carries the precise entity
    // positions. A Robot matches when its robot_type name equals a
    // record's enemy_type AND its position is within 1.0 m of that
    // record. No bound sidecar = no driver (the loader logs the
    // refusal loudly); there is no literal fallback. The
    // GameObject/prefab name is logged for confirmation but is NOT
    // the matcher.
    //
    // Fail-open: if moving_yaw / moving_pitch are missing (old prefab,
    // bad bundle) the component disables itself and the bot behaves
    // exactly as today (lifts, but loads and fires). If the _fire_pos
    // children are missing, fire_pos is left untouched and only the
    // head aim runs. No NREs, no load failures; every patch method is
    // wrapped in try/catch that logs and falls through to stock.
    //
    // Scope: Swatter-gated by position only. The shared GRUNTA entry,
    // Goblins, and every other bot are untouched — the only shared-code
    // hooks are the two postfixes below, which no-op for any Robot
    // without a SwatterAim component. SwatterHp.cs behaviour and the HP
    // value are NOT touched by this file (the HP 500 change is separate).
    public class SwatterAim : MonoBehaviour
    {
        // D3 head-pitch traverse: $fov=60.0 on the high-turret submodel
        // (sm4). D3 stores submodel.fov = fov_angle / 720 (polymodel.cpp
        // L1155: "720 = 360 * 2 and we want to make fov the amount we
        // can move in either direction"), so 60 deg -> 1/12 turn = 30
        // deg each way, and AImain.cpp L5227-5244 treats exactly the
        // band outside +/-fov as invalid. So the clamp is +/-30 deg
        // (60 deg TOTAL traverse), NOT +/-60 deg. The yaw ring's
        // $fov=360.0 -> 0.5 turn -> AImain.cpp lifts the constraint
        // entirely (min_invalid_ang >= 0.5f), i.e. full 360 deg — so
        // the yaw needs no clamp. See DESIGN.md for the full chain.
        private const float kPitchLimitDeg = 30f;

        // Position match tolerance (m) against the sidecar's
        // swatters[] positions (see the identification note above).
        // 1.0 m is generous: the sidecar positions are the emitted
        // entity positions, identical to the precise literals this
        // file used to carry.
        private const float kMatchTolerance = 1.0f;

        // Child names in the Tier 2 prefab (investigation §7.2).
        private const string kYawChildName = "moving_yaw";
        private const string kPitchChildName = "moving_pitch";

        // No fresh aim target for this long -> the head eases back to
        // its rest pose (D3 turrets return to rest with no target).
        // UpdateTargetInfo runs every frame for a live Robot, so a
        // stale stash means the Robot is dying / has no target.
        private const float kTargetStaleSeconds = 0.5f;
        private const float kRestReturnRateDegPerSec = 90f;

        private Robot m_robot;
        private Rigidbody m_rigidbody;
        private Transform m_yaw;
        private Transform m_pitch;
        private Quaternion m_spawnRotation;
        private Vector3 m_aimTarget;
        private float m_aimTargetTime = -100f;
        private bool m_hasTarget;
        private float m_curYaw;
        private float m_curPitch;

        // True when this component is driving the head (children found).
        // The UpdateTargetInfo postfix reads this through PitchHead.
        public Transform PitchHead { get { return m_pitch; } }

        // Position matcher shared by the attach points: typed first
        // (the record's enemy_type must equal the robot's type name,
        // ruling out a different robot placed at the same spot), then
        // nearest within tolerance. The name is never the matcher.
        // No bound sidecar = false (feature off; D3Sidecar.Get() has
        // already logged the refusal reason loudly).
        public static bool IsSwatter(Robot robot)
        {
            if (robot == null)
                return false;
            D3Sidecar.SidecarData sidecar = D3Sidecar.Get();
            if (sidecar == null)
                return false;
            Vector3 pos = robot.transform.position;
            bool ambiguous;
            bool isSwatter = sidecar.MatchesSwatter(pos,
                robot.robot_type.ToString(), kMatchTolerance,
                out ambiguous);
            if (ambiguous)
                Debug.Log("[SwatterAim] Robot at " + pos.ToString() +
                    " is within tolerance of multiple sidecar Swatter " +
                    "records; refusing the match rather than guessing.");
            return isSwatter;
        }

        // Attach the driver to a Swatter if it does not already have
        // one. Idempotent: safe to call from both attach points (the
        // ReadPresetData postfix on a fresh load AND the Robot.Start
        // postfix, which is what covers Continue/save-load — see the
        // note on Robot_Start_SwatterAim below).
        // Restore the stationary-turret brain fields that
        // RobotManager.ReadPresetData clobbers with the shared
        // GRUNTA robotdata entry (Dec 14 overnight audit):
        // the .sp writes AI_robot_no_move=True and zero speeds,
        // ReadPresetData overwrites them, and nothing restored
        // them -- so Swatters never entered AIModeType.STILL
        // and rotated/pathfound away when LOS broke. Called
        // on every attach point and every UpdateTargetInfo,
        // so it holds regardless of patch ordering (RobotAi
        // may re-apply D3 speeds in its own ReadPresetData
        // postfix) and even if the prefab head is missing.
        public static void RestoreNoMove(Robot robot)
        {
            if (robot == null)
                return;
            robot.AI_robot_no_move = true;
            robot.AI_max_combat_speed = 0f;
            robot.AI_approach_max_speed = 0f;
            robot.AI_path_move_speed = 0f;
        }

        public static void TryAttach(Robot robot)
        {
            if (!IsSwatter(robot))
                return;
            RestoreNoMove(robot);
            if (robot.GetComponent<SwatterAim>() != null)
                return;
            SwatterAim aim = robot.gameObject.AddComponent<SwatterAim>();
            if (aim != null)
                Debug.Log("[SwatterAim] driver attached to Swatter at " + robot.transform.position + " (" + robot.gameObject.name + ").");
        }

        void Awake()
        {
            try
            {
                m_robot = GetComponent<Robot>();
                if (m_robot == null)
                    throw new System.Exception("no Robot on " + gameObject.name);
                m_rigidbody = GetComponent<Rigidbody>();

                // Spawn rotation: the .sp facings are yaw-only (S1 180
                // deg, S2 0 deg), so rebuild as yaw-only. This also
                // normalises away any tilt if the root was ever pitched
                // before this ran. Captured here — Awake runs
                // synchronously on AddComponent during ReadPresetData
                // (level init, before any gameplay Update), and on the
                // Robot.Start path the root is likewise still at its
                // spawn pose — so this IS the spawn rotation.
                m_spawnRotation = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);

                // The base child is static and the driver never touches
                // it, so its absence is a warning, not a failure. The
                // yaw/pitch children are the ones this driver rotates:
                // without them there is nothing to drive.
                if (transform.Find("base") == null)
                    Debug.Log("[SwatterAim] Swatter at " + transform.position + " has no 'base' child (unexpected prefab); continuing — base is never rotated.");
                m_yaw = transform.Find(kYawChildName);
                m_pitch = (m_yaw != null) ? m_yaw.Find(kPitchChildName) : null;
                if (m_yaw == null || m_pitch == null)
                {
                    Debug.Log("[SwatterAim] Swatter at " + transform.position + " has no '" + kYawChildName + "'/'" + kPitchChildName + "' children (old prefab?); driver disabled — bot behaves as today.");
                    enabled = false;
                    return;
                }

                // Muzzle: re-point fire_pos at the pitch child's gun
                // transforms so shots originate at the gun and inherit
                // the head's rotation. MaybeFire (decompile L91458)
                // uses fire_pos[fire_pos_index].rotation for the shot
                // direction whenever the root is not facing the target
                // (Dot <= 0.966) — which, with the root frozen, is
                // nearly always. If the children are missing, leave
                // fire_pos exactly as the .sp set it ([root, root]):
                // the head still aims, only the muzzle stays central.
                Transform fire0 = m_pitch.Find("_fire_pos0");
                Transform fire1 = m_pitch.Find("_fire_pos1");
                if (fire0 != null && fire1 != null)
                {
                    m_robot.fire_pos = new Transform[] { fire0, fire1 };
                    Debug.Log("[SwatterAim] Swatter at " + transform.position + ": fire_pos re-pointed to moving_pitch _fire_pos0/1.");
                }
                else
                {
                    Debug.Log("[SwatterAim] Swatter at " + transform.position + ": no _fire_pos0/1 under moving_pitch; fire_pos left as loaded.");
                }
            }
            catch (System.Exception ex)
            {
                // Fail open: a driver setup bug must never break level
                // init or the Robot. The bot keeps its stock behaviour.
                Debug.Log("[SwatterAim] Awake failed: " + ex.ToString());
                enabled = false;
            }
        }

        // Called every frame by the UpdateTargetInfo postfix with the
        // Robot's current aim target (m_target_pos — cloak-correct:
        // the believed cloak position while the player is cloaked,
        // exactly what the stock aim code uses). The driver itself is
        // a plain MonoBehaviour and cannot read Robot's private
        // m_target_pos, so the postfix is the carrier.
        public void SetTargetPos(Vector3 targetPos)
        {
            m_aimTarget = targetPos;
            m_aimTargetTime = Time.time;
            m_hasTarget = true;
        }

        void LateUpdate()
        {
            try { LateUpdateInner(); }
            catch (System.Exception ex)
            {
                // Fail open mid-flight: log once and stop driving.
                // The root stays where it was last set and the Robot's
                // own aim takes over again — the bot degrades to its
                // current (lifting) behaviour, never to a broken one.
                Debug.Log("[SwatterAim] LateUpdate failed: " + ex.ToString());
                enabled = false;
            }
        }

        void LateUpdateInner()
        {
            if (m_robot == null || m_yaw == null || m_pitch == null)
                return;

            // 1. Force the root back to its spawn rotation, undoing
            // whatever AimTowardsTarget applied this frame (Robot.Update
            // runs before LateUpdate, so the Robot's MoveRotation has
            // already happened). The transform set is what renders;
            // the MoveRotation keeps the kinematic Rigidbody's own
            // rotation in agreement so the next frame's RotateTowards
            // starts from the spawn pose instead of accumulating. The
            // root can carry at most one frame's aim step (a couple of
            // degrees at most: AimTowardsTarget caps maxDegreesDelta
            // at 0.3 * aim_str) between the Robot's Update and this
            // reset — invisible.
            transform.rotation = m_spawnRotation;
            if (m_rigidbody != null)
                m_rigidbody.MoveRotation(m_spawnRotation);

            // 2. Aim the head. Direction from the PITCH pivot (where
            // the gun is) to the target, in root-local space — the
            // root is at its spawn rotation now, and the spawn rotation
            // is level (yaw-only), so local Y is true world up.
            bool fresh = m_hasTarget && (Time.time - m_aimTargetTime) <= kTargetStaleSeconds;
            if (fresh)
            {
                Vector3 toTarget = m_aimTarget - m_pitch.position;
                if (toTarget.sqrMagnitude < 0.01f)
                    return; // target essentially at the pivot; hold pose
                Vector3 d = transform.InverseTransformDirection(toTarget);

                // Yaw: angle of the target's horizontal projection
                // from the root's forward (+Z), about +Y. atan2(x, z)
                // matches AngleAxis about +Y: +90 deg takes +Z to +X.
                // D3 yaw traverse is a full 360 deg ($fov=360.0), so
                // no clamp.
                float yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;

                // Pitch: elevation of the target above the horizontal.
                // Positive pitch must tilt the muzzle UP. Rotation
                // about +X by p maps forward (0,0,1) to (0,-sin p,
                // cos p) — i.e. positive p pitches DOWN — so the
                // elevation e needs AngleAxis(-e, right). Clamped to
                // D3's +/-30 deg (see kPitchLimitDeg). FLIGHT CHECK:
                // the head must visibly track the player up AND down;
                // if it tracks inverted, this sign is the one line to
                // flip (the yaw sign is fixed by the atan2 derivation).
                float horiz = Mathf.Sqrt(d.x * d.x + d.z * d.z);
                float pitch = Mathf.Atan2(d.y, horiz) * Mathf.Rad2Deg;
                pitch = Mathf.Clamp(pitch, -kPitchLimitDeg, kPitchLimitDeg);

                m_curYaw = yaw;
                m_curPitch = pitch;
                m_yaw.localRotation = Quaternion.AngleAxis(yaw, Vector3.up);
                m_pitch.localRotation = Quaternion.AngleAxis(-pitch, Vector3.right);
            }
            else
            {
                // No live target (dying, or UpdateTargetInfo has
                // stopped reporting): ease the head back to rest.
                m_curYaw = Mathf.MoveTowards(m_curYaw, 0f, kRestReturnRateDegPerSec * Time.deltaTime);
                m_curPitch = Mathf.MoveTowards(m_curPitch, 0f, kRestReturnRateDegPerSec * Time.deltaTime);
                m_yaw.localRotation = Quaternion.AngleAxis(m_curYaw, Vector3.up);
                m_pitch.localRotation = Quaternion.AngleAxis(-m_curPitch, Vector3.right);
            }
        }
    }

    // Attach point 1 (fresh level load): postfix on
    // RobotManager.ReadPresetData(GameObject[]). Runs at level init
    // (InitializeForNewLevel -> ReadPresetData(null)), after the .sp
    // has instantiated the robots at their spawn poses and before any
    // gameplay Update. The robot_prefab != null path sets fields on
    // the prefab templates — return immediately there (same guard as
    // SwatterHp.cs: attaching to the GRUNTA prefab would give every
    // future Goblin a driver).
    [HarmonyPatch(typeof(RobotManager), "ReadPresetData")]
    public class RobotManager_ReadPresetData_SwatterAim
    {
        static void Postfix(GameObject[] robot_prefab)
        {
            try { PostfixInner(robot_prefab); }
            catch (System.Exception ex)
            {
                Debug.Log("[SwatterAim] ReadPresetData postfix failed: " + ex.ToString());
            }
        }

        static void PostfixInner(GameObject[] robot_prefab)
        {
            if (robot_prefab != null)
                return;
            Robot[] robots = UnityEngine.Object.FindObjectsOfType<Robot>();
            if (robots == null || robots.Length == 0)
                return;
            foreach (Robot robot in robots)
                SwatterAim.TryAttach(robot);
        }
    }

    // Attach point 2 (Continue / save-load): postfix on Robot.Start.
    // ReadPresetData does NOT run when loading a saved game
    // (InitializeForNewLevel(loading_saved_game: true) skips it —
    // decompile L103042), so attach point 1 never fires on Continue
    // and the driver would silently be absent for the rest of the
    // session. Robot.Start runs for every Robot when the level scene
    // loads, fresh or continued, and by then the .sp has set the
    // spawn position — so the position gate works here too.
    // TryAttach is idempotent, so on a fresh load this is a no-op
    // (attach point 1 already added the component).
    // APPLYING WORKER: check the merged line for any other patch on
    // Robot.Start before adding this — Harmony chains multiple
    // patches, but confirm none of them assumes it runs first/last.
    [HarmonyPatch(typeof(Robot), "Start")]
    public class Robot_Start_SwatterAim
    {
        static void Postfix(Robot __instance)
        {
            try { SwatterAim.TryAttach(__instance); }
            catch (System.Exception ex)
            {
                Debug.Log("[SwatterAim] Robot.Start postfix failed: " + ex.ToString());
            }
        }
    }

    // Fire-gate fix — option (a): recompute m_target_angle_diff from
    // the HEAD's forward. See DESIGN.md for why (a) was picked over
    // (b) (set AI_fire_angle wide via the .sp): the .sp cannot set it
    // — ReadPresetData overwrites AI_fire_angle with the GRUNTA
    // robotdata value on every live Robot at level init: stock 25,
    // but EFFECTIVE 45 in L1 (generated d3_sp_level01-robotdata.txt
    // / robotdata_overrides.json; the live .sp's 46 Goblins carry
    // 45.0 and the Swatters carry no value, so they inherit 45).
    // The fire-gate logic compares against whatever AI_fire_angle
    // is set to, so no code change is needed for this — comment only.
    //
    // Why this is needed: UpdateTargetInfo (decompile L91291) sets
    // m_target_angle_diff = angle(target dir, ROOT forward). With the
    // root frozen at its spawn rotation that angle freezes too, and
    // MaybeFire (L91448) would only fire while the player happens to
    // be within AI_fire_angle of the spawn facing. The other half of
    // the fire path needs no fix: UpdateVisibility (L97015) is a pure
    // line-of-sight raycast from the root position — it never uses the
    // root's forward or AI_fov — and MaybeFire's muzzle branch
    // (L91458) already uses the fire_pos rotation, which Awake
    // re-pointed at the head.
    //
    // Timing: UpdateTargetInfo runs in Robot.Update before MaybeFire
    // in the same frame, so the recomputed angle is what MaybeFire
    // reads. The head's forward here is last frame's LateUpdate pose
    // — one frame of lag, irrelevant at 60 Hz.
    //
    // The stock halving (UpdateTargetInfo L91292-91294: if
    // AI_target_lead_scale > 0, m_target_angle_diff /= 2) is
    // replicated exactly, so MaybeFire's effective cone is unchanged
    // in structure — only the reference forward changes, root -> head.
    // GRUNTA's AI_target_lead_scale is 0.2 (robot_data), so the
    // halving applies. If the head is missing (old prefab — the
    // component disabled itself in Awake), the stock angle is left
    // untouched: fail-open to today's behaviour.
    [HarmonyPatch(typeof(Robot), "UpdateTargetInfo")]
    public class Robot_UpdateTargetInfo_SwatterAim
    {
        static void Postfix(Robot __instance, ref float ___m_target_angle_diff, Vector3 ___m_target_diff_norm, Vector3 ___m_target_pos)
        {
            try { PostfixInner(__instance, ref ___m_target_angle_diff, ___m_target_diff_norm, ___m_target_pos); }
            catch (System.Exception ex)
            {
                Debug.Log("[SwatterAim] UpdateTargetInfo postfix failed: " + ex.ToString());
            }
        }

        static void PostfixInner(Robot __instance, ref float ___m_target_angle_diff, Vector3 targetDiffNorm, Vector3 targetPos)
        {
            if (__instance == null)
                return;
            // Scope gate: only Robots carrying the driver. Every
            // Goblin and every other bot returns here with the stock
            // angle untouched. (GetComponent per Robot per frame is
            // cheap — ~44 robots — and it is the correctness gate;
            // no static ID cache, so nothing can go stale across
            // level loads.)
            SwatterAim aim = __instance.GetComponent<SwatterAim>();
            if (aim == null)
                return;
            // Keep the turret stationary even if another
            // consumer re-applies speeds after attach.
            SwatterAim.RestoreNoMove(__instance);
            // Stash the aim target for LateUpdate (cloak-correct —
            // this is m_target_pos, the same value the stock aim
            // code uses). Stashed even if the head is missing, so a
            // partially-built prefab still tracks the target value.
            aim.SetTargetPos(targetPos);
            Transform head = aim.PitchHead;
            if (head == null)
                return; // old prefab: keep the stock angle (fail-open)
            float angle = RUtility.AngleBetweenVectorsDegrees(targetDiffNorm, head.forward);
            if (__instance.AI_target_lead_scale > 0f)
                angle /= 2f;
            ___m_target_angle_diff = angle;
        }
    }
}
