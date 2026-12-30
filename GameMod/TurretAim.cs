using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // TurretAim driver -- Dec 29 2026 patrol/pest/turret slice.
    //
    // Problem (Jason L7 flight Dec 29): big building turrets
    // (Repeater) barely fired, and the turret BASE rotates /
    // moves off the building face. Root cause class, census
    // all 15 sidecars: 8 turret types (D3 ai_type 4 /
    // movement_type 0), 210 placed instances. Only Swatter
    // (split base/moving_yaw/moving_pitch prefab) had a head
    // driver (SwatterAim). Every other type kept stock
    // AimTowardsTarget whole-root aim: the base plate pitches
    // and yaws off its mounting face, exactly the defect
    // SwatterAim fixed for one type. D3BotTurn named this
    // earmark Dec 26: "freezing root would freeze stock fire
    // gate for every turret without a head driver; D3
    // turret-submodel aim (Diff_ai_turret_speed) is a named
    // earmark".
    //
    // D3 truth (table.gam generic + model .oof $fov props,
    // parsed converter-side, census Dec 29): every turret
    // model carries exactly two $fov submodels -- a yaw ring
    // $fov=360 (unconstrained) and a pitch head $fov=45..120
    // (TOTAL traverse; clamp is +/-fov/2, polymodel.cpp
    // fov_angle/720, AImain.cpp band outside +/-fov invalid;
    // SwatterAim header carries the proof chain). The base
    // submodel never moves in D3.
    //
    // Fix (general, no per-level coords): for every turret-
    // class robot whose model hierarchy carries the D3
    // moving_smN yaw/pitch nodes:
    //   1. clamp root position AND rotation to spawn every
    //      LateUpdate (base solid to the building face,
    //      wall/ceiling mounts included -- full spawn
    //      quaternion captured, not yaw-only);
    //   2. yaw moving_sm<yaw> 360 deg and pitch
    //      moving_sm<pitch> clamped to +/-pitchFov/2, in
    //      root-local space, composing on the nodes' rest
    //      local rotations;
    //   3. re-point Robot.fire_pos at runtime muzzle
    //      transforms under the pitch node so stock
    //      MaybeFire shot direction inherits head rotation
    //      (placed poc fire_pos is [root, root]; with the
    //      root frozen that would fire along spawn facing);
    //   4. recompute m_target_angle_diff from HEAD forward
    //      (SwatterAim option (a)) so the frozen root does
    //      not freeze the stock fire gate.
    // Aim gates on awareness (target_visible > 0 or
    // m_has_seen_player): an unaware turret eases back to
    // rest instead of tracking through walls. Head snap is
    // the SwatterAim precedent; D3 Diff_ai_turret_speed
    // {0.6,0.7,1,1,1} x submodel rate remains a named
    // earmark (rate not in sidecar; snap never lags the
    // fire gate).
    //
    // Data: sidecar robots[].ai.turret_aim (converter emits
    // yaw_sm/pitch_sm/pitch_fov_deg/model from the .oof
    // $fov props) preferred; embedded census table by gname
    // is the fallback for deployed sidecars that predate the
    // emission (EvaderDriver/ScriptClass precedent). Swatter
    // itself is excluded: SwatterAim owns its split prefab.
    // L10 Swatter (specialswatter.OOF, moving_sm5/6, the L11
    // 46) is included -- SwatterAim matches it by position
    // but disables itself (no moving_yaw/pitch children), so
    // it rotated whole-root until now.
    //
    // Fail-open: missing nodes / no record = no driver,
    // stock behaviour stands, logged once per robot.
    public class TurretAim : MonoBehaviour
    {
        private const float kMatchToleranceM = 6f;
        private const float kTargetStaleSeconds = 0.5f;
        private const float kRestReturnRateDegPerSec = 90f;

        // Embedded $fov census (Dec 29, table.gam + .oof):
        // gname -> yawSm, pitchSm, pitchFovDeg, model.
        // Converter turret_aim emission supersedes this.
        private static readonly Dictionary<string, object[]>
            s_embedded = new Dictionary<string, object[]>
        {
            { "Repeater", new object[] { 1, 2, 85f,
                "repeater.OOF" } },
            { "small repeater", new object[] { 1, 2, 85f,
                "smallrepeater.OOF" } },
            { "Lance", new object[] { 1, 2, 120f,
                "lance.OOF" } },
            { "L10 Swatter", new object[] { 5, 6, 80f,
                "specialswatter.OOF" } },
            { "Hangturret", new object[] { 1, 2, 90f,
                "securityturret.OOF" } },
            { "Turret2", new object[] { 1, 2, 110f,
                "turret2high.OOF" } },
            { "cons monitr droid", new object[] { 2, 4, 45f,
                "moniter.OOF" } },
            { "Swatter", new object[] { 3, 4, 60f,
                "swatter.OOF" } },
        };

        public static bool TryEmbedded(string gname,
            out int yawSm, out int pitchSm,
            out float pitchFovDeg, out string model)
        {
            yawSm = -1; pitchSm = -1; pitchFovDeg = 0f;
            model = null;
            if (string.IsNullOrEmpty(gname)) return false;
            object[] row;
            if (!s_embedded.TryGetValue(gname, out row))
                return false;
            yawSm = (int)row[0];
            pitchSm = (int)row[1];
            pitchFovDeg = (float)row[2];
            model = (string)row[3];
            return true;
        }

        public static int EmbeddedCount
        {
            get { return s_embedded.Count; }
        }

        // D3 pitch clamp: $fov is TOTAL traverse.
        public static float PitchLimitDeg(float pitchFovDeg)
        {
            return pitchFovDeg * 0.5f;
        }

        public static float ClampPitchDeg(float pitchDeg,
            float pitchFovDeg)
        {
            float lim = PitchLimitDeg(pitchFovDeg);
            if (pitchDeg > lim) return lim;
            if (pitchDeg < -lim) return -lim;
            return pitchDeg;
        }

        // Pure aim math (harness-checked): root-local target
        // direction -> yaw about +Y (atan2(x,z), +90 takes
        // +Z to +X) and clamped elevation pitch. Positive
        // pitch = muzzle up; node rotation is
        // AngleAxis(-pitch, right).
        public static void YawPitchDeg(Vector3 localDir,
            float pitchFovDeg, out float yawDeg,
            out float pitchDeg)
        {
            yawDeg = Mathf.Atan2(localDir.x, localDir.z)
                * Mathf.Rad2Deg;
            float horiz = Mathf.Sqrt(localDir.x * localDir.x
                + localDir.z * localDir.z);
            pitchDeg = ClampPitchDeg(
                Mathf.Atan2(localDir.y, horiz)
                    * Mathf.Rad2Deg,
                pitchFovDeg);
        }

        private Robot m_robot;
        private Rigidbody m_rigidbody;
        private Transform m_yaw;
        private Transform m_pitch;
        private Quaternion m_yawRest;
        private Quaternion m_pitchRest;
        private Vector3 m_spawnPos;
        private Quaternion m_spawnRot;
        private float m_pitchFovDeg = 90f;
        private string m_gname;
        private Vector3 m_aimTarget;
        private float m_aimTargetTime = -100f;
        private bool m_hasTarget;
        private float m_curYaw;
        private float m_curPitch;
        private float m_yawRps;
        private float m_pitchRps;
        // Pure rate math (harness): D3 rps rotations/s
        // x Diff_ai_turret_speed -> deg/s; 0/absent =
        // snap (older sidecar, named fallback).
        public static float RateDegPerSec(float rps,
            int overloadDifficulty)
        {
            if (rps <= 0f) return 0f;
            return rps * 360f
                * TurretSpeedMult(overloadDifficulty);
        }
        public static float MoveAngleRate(float cur,
            float target, float rateDegPerSec, float dt,
            bool wrap)
        {
            if (rateDegPerSec <= 0f) return target;
            float delta = target - cur;
            if (wrap)
            {
                while (delta > 180f) delta -= 360f;
                while (delta < -180f) delta += 360f;
            }
            float step = rateDegPerSec * dt;
            if (delta > step) delta = step;
            if (delta < -step) delta = -step;
            return cur + delta;
        }
        private bool m_ready;
        private bool m_clampOnly;

        public Transform PitchHead
        {
            get { return m_pitch != null
                ? m_pitch : transform; }
        }
        public bool ClampOnly { get { return m_clampOnly; } }
        // difficulty.cpp Diff_ai_turret_speed, D3 0..4.
        // Pure. The submodel base rate it multiplies is
        // not carried in sidecar/poc, so head snap stands
        // (never lags fire gate) and this table is the
        // named earmark input for the reconvert that
        // emits submodel rate.
        private static readonly float[] kTurretSpeed =
            { 0.6f, 0.7f, 1f, 1f, 1f };
        public static float TurretSpeedMult(
            int overloadDifficulty)
        {
            return kTurretSpeed[D3Difficulty.MapLevel(
                overloadDifficulty)];
        }
        public bool Ready { get { return m_ready; } }

        // Lazy: a static initializer touching Robot would
        // force Assembly-CSharp load at type-init (harness
        // + any early reflection consumer).
        private static System.Reflection.FieldInfo
            s_hasSeenField;
        private static bool s_hasSeenLookedUp;
        private static System.Reflection.FieldInfo
            HasSeenField()
        {
            if (!s_hasSeenLookedUp)
            {
                s_hasSeenLookedUp = true;
                try
                {
                    s_hasSeenField = AccessTools.Field(
                        typeof(Robot), "m_has_seen_player");
                }
                catch { s_hasSeenField = null; }
            }
            return s_hasSeenField;
        }

        private bool Aware()
        {
            if (m_robot == null) return false;
            if (m_robot.target_visible > 0) return true;
            System.Reflection.FieldInfo f = HasSeenField();
            if (f != null)
            {
                object v = f.GetValue(m_robot);
                if (v is bool && (bool)v) return true;
            }
            return false;
        }

        public void SetTargetPos(Vector3 targetPos)
        {
            m_aimTarget = targetPos;
            m_aimTargetTime = Time.time;
            m_hasTarget = true;
        }

        // Attach if this robot is a turret-class sidecar
        // record with $fov data (sidecar or embedded) and
        // is not the SwatterAim-owned Swatter. Idempotent.
        public static void TryAttach(Robot robot)
        {
            try { TryAttachInner(robot); }
            catch (Exception ex)
            {
                Debug.Log("[TurretAim] TryAttach failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static void TryAttachInner(Robot robot)
        {
            if (robot == null || robot.m_is_guide_bot)
                return;
            if (robot.GetComponent<TurretAim>() != null)
                return;
            if (robot.GetComponent<SwatterAim>() != null
                && robot.GetComponent<SwatterAim>().PitchHead
                    != null)
                return; // SwatterAim driving: leave it.
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Robots == null)
                return;
            Vector3 pos = robot.transform.position;
            string typeName = robot.robot_type.ToString();
            D3Sidecar.RobotRecord best = null;
            float bestDist = kMatchToleranceM;
            foreach (D3Sidecar.RobotRecord rec in data.Robots)
            {
                if (rec == null || rec.Ai == null) continue;
                bool turret = rec.Ai.AiType == 4
                    || rec.Ai.MovementType == 0;
                if (!turret) continue;
                if (rec.Gname == "Swatter") continue;
                if (!string.IsNullOrEmpty(rec.EnemyType)
                    && rec.EnemyType != typeName)
                    continue;
                foreach (D3Sidecar.BotWeaponInstanceRecord
                    inst in rec.Instances)
                {
                    float d = Vector3.Distance(pos, inst.Pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = rec;
                    }
                }
            }
            if (best == null) return;
            int yawSm, pitchSm;
            float pitchFov;
            string model;
            if (best.Ai.TurretYawSm.HasValue
                && best.Ai.TurretPitchSm.HasValue
                && best.Ai.TurretPitchFovDeg.HasValue)
            {
                yawSm = best.Ai.TurretYawSm.Value;
                pitchSm = best.Ai.TurretPitchSm.Value;
                pitchFov = best.Ai.TurretPitchFovDeg.Value;
                model = best.Ai.TurretModel;
            }
            else if (!TryEmbedded(best.Gname, out yawSm,
                out pitchSm, out pitchFov, out model))
            {
                Debug.Log("[TurretAim] " + best.Gname +
                    " turret class but no $fov data " +
                    "(sidecar turret_aim absent, no embedded" +
                    " row); stock root aim stands.");
                return;
            }
            TurretAim aim = robot.gameObject
                .AddComponent<TurretAim>();
            aim.m_yawRps = best.Ai.TurretYawRps ?? 0f;
            aim.m_pitchRps = best.Ai.TurretPitchRps ?? 0f;
            aim.Init(robot, best.Gname, yawSm, pitchSm,
                pitchFov, model);
        }

        private Transform FindSm(int sm)
        {
            string want = "moving_sm" + sm;
            Transform[] all = GetComponentsInChildren
                <Transform>(true);
            foreach (Transform t in all)
                if (t != null && t.name == want)
                    return t;
            return null;
        }

        private void Init(Robot robot, string gname,
            int yawSm, int pitchSm, float pitchFovDeg,
            string model)
        {
            m_robot = robot;
            m_gname = gname;
            m_pitchFovDeg = pitchFovDeg;
            m_rigidbody = GetComponent<Rigidbody>();
            // Spawn pose: attach runs at level init /
            // Robot.Start, before gameplay aim. Full
            // quaternion: building turrets mount on walls
            // and ceilings, spawn facing is not yaw-only.
            m_spawnPos = transform.position;
            m_spawnRot = transform.rotation;
            m_yaw = FindSm(yawSm);
            m_pitch = FindSm(pitchSm);
            if (m_yaw == null || m_pitch == null)
            {
                // Dec 30 Wave C Lance/cons fail-open fix:
                // missing moving_sm nodes used to disable
                // the driver, so stock whole-root aim
                // rotated the BASE off its mounting.
                // Now root-clamp-only mode: base solid,
                // fire_pos at root forward, angle diff
                // from root forward (PitchHead falls
                // back to transform). Head aim absent is
                // logged loud, base motion is not.
                m_clampOnly = true;
                m_ready = true;
                m_robot.AI_robot_no_move = true;
                m_robot.AI_max_combat_speed = 0f;
                m_robot.AI_approach_max_speed = 0f;
                m_robot.AI_path_move_speed = 0f;
                Debug.Log("[TurretAim] " + gname + " (" +
                    model + ") at " + m_spawnPos +
                    ": moving_sm" + yawSm + "/moving_sm" +
                    pitchSm + " not found; ROOT-CLAMP-ONLY" +
                    " (base solid, no head aim).");
                return;
            }
            m_yawRest = m_yaw.localRotation;
            m_pitchRest = m_pitch.localRotation;
            // Muzzle transforms under the pitch node:
            // MaybeFire uses fire_pos rotation for shot
            // direction when root is not facing target
            // (nearly always, root frozen). Origin near
            // the head pivot, forward offset small so
            // CanSeePoint(root->fire_pos) stays inside
            // the turret's own clearance. Exact D3
            // gunpoint offsets are a named earmark.
            try
            {
                // Dec 30 Wave C muzzle from the real
                // pitch-head mesh bounds (was invented
                // +/-0.15 / 0.5): forward face centre,
                // lateral offsets at half extents.
                Vector3 muzzleLocal = MuzzleLocal(m_pitch);
                Transform[] muzzles = new Transform[2];
                for (int i = 0; i < 2; i++)
                {
                    GameObject go = new GameObject(
                        "_turret_fire_pos" + i);
                    go.transform.SetParent(m_pitch, false);
                    go.transform.localPosition =
                        new Vector3(
                            muzzleLocal.x *
                                (i == 0 ? -1f : 1f),
                            muzzleLocal.y, muzzleLocal.z);
                    go.transform.localRotation =
                        Quaternion.identity;
                    muzzles[i] = go.transform;
                }
                m_robot.fire_pos = muzzles;
                MaybeFireIndexFix.ResetFirePosIndex(m_robot);
            }
            catch (Exception ex)
            {
                Debug.Log("[TurretAim] " + gname +
                    " fire_pos re-point failed (head aim " +
                    "still runs): " + ex.Message);
            }
            // Stationary lock, same fields RobotAi pins.
            m_robot.AI_robot_no_move = true;
            m_robot.AI_max_combat_speed = 0f;
            m_robot.AI_approach_max_speed = 0f;
            m_robot.AI_path_move_speed = 0f;
            m_ready = true;
            Debug.Log("[TurretAim] " + gname + " (" + model +
                ") at " + m_spawnPos + ": base clamped, " +
                "yaw moving_sm" + yawSm + " 360, pitch " +
                "moving_sm" + pitchSm + " +/-" +
                PitchLimitDeg(pitchFovDeg) + " deg.");
        }

        // Pitch-head local muzzle: renderer bounds
        // transformed into pitch space; x = half
        // lateral extent, z = forward face. Fallback
        // is the old invented offset, logged by caller
        // only via bounds absence. Pure-ish (scene read).
        internal static Vector3 MuzzleLocal(Transform pitch)
        {
            bool any = false;
            Bounds b = new Bounds();
            foreach (Renderer r in pitch
                         .GetComponentsInChildren<Renderer>(
                             true))
            {
                if (r == null) continue;
                Bounds wb = r.bounds;
                for (int cx = -1; cx <= 1; cx += 2)
                for (int cy = -1; cy <= 1; cy += 2)
                for (int cz = -1; cz <= 1; cz += 2)
                {
                    Vector3 corner = wb.center +
                        Vector3.Scale(wb.extents,
                            new Vector3(cx, cy, cz));
                    Vector3 local = pitch
                        .InverseTransformPoint(corner);
                    if (!any) { b = new Bounds(local,
                        Vector3.zero); any = true; }
                    else b.Encapsulate(local);
                }
            }
            if (!any)
                return new Vector3(0.15f, 0f, 0.5f);
            return new Vector3(
                Mathf.Max(0.05f, b.extents.x * 0.5f),
                b.center.y, b.max.z);
        }

        void LateUpdate()
        {
            try { LateUpdateInner(); }
            catch (Exception ex)
            {
                Debug.Log("[TurretAim] LateUpdate failed " +
                    "(fail open): " + ex.Message);
                enabled = false;
            }
        }

        private void LateUpdateInner()
        {
            if (!m_ready || m_robot == null)
                return;
            if (m_clampOnly)
            {
                transform.position = m_spawnPos;
                transform.rotation = m_spawnRot;
                if (m_rigidbody != null)
                {
                    m_rigidbody.MovePosition(m_spawnPos);
                    m_rigidbody.MoveRotation(m_spawnRot);
                }
                return;
            }
            if (m_yaw == null || m_pitch == null)
                return;
            // 1. Base clamp: root back to spawn pos+rot,
            // undoing stock AimTowardsTarget this frame.
            transform.position = m_spawnPos;
            transform.rotation = m_spawnRot;
            if (m_rigidbody != null)
            {
                m_rigidbody.MovePosition(m_spawnPos);
                m_rigidbody.MoveRotation(m_spawnRot);
            }
            // 2. Head aim when aware + fresh target, else
            // ease to rest.
            bool fresh = m_hasTarget
                && (Time.time - m_aimTargetTime)
                    <= kTargetStaleSeconds
                && Aware();
            if (fresh)
            {
                Vector3 toTarget = m_aimTarget
                    - m_pitch.position;
                if (toTarget.sqrMagnitude < 0.01f)
                    return;
                Vector3 d = transform
                    .InverseTransformDirection(toTarget);
                float yaw, pitch;
                YawPitchDeg(d, m_pitchFovDeg,
                    out yaw, out pitch);
                int diff = (int)GameplayManager.DifficultyLevel;
                m_curYaw = MoveAngleRate(m_curYaw, yaw,
                    RateDegPerSec(m_yawRps, diff),
                    Time.deltaTime, true);
                m_curPitch = MoveAngleRate(m_curPitch,
                    pitch,
                    RateDegPerSec(m_pitchRps, diff),
                    Time.deltaTime, false);
            }
            else
            {
                float restRate = RateDegPerSec(
                    Math.Max(m_yawRps, m_pitchRps),
                    (int)GameplayManager.DifficultyLevel);
                float step = (restRate > 0f ? restRate
                    : kRestReturnRateDegPerSec)
                    * Time.deltaTime;
                m_curYaw = Mathf.MoveTowards(m_curYaw, 0f,
                    step);
                m_curPitch = Mathf.MoveTowards(m_curPitch,
                    0f, step);
            }
            m_yaw.localRotation = m_yawRest
                * Quaternion.AngleAxis(m_curYaw,
                    Vector3.up);
            m_pitch.localRotation = m_pitchRest
                * Quaternion.AngleAxis(-m_curPitch,
                    Vector3.right);
        }
    }

    [HarmonyPatch(typeof(RobotManager), "ReadPresetData")]
    public class RobotManager_ReadPresetData_TurretAim
    {
        static void Postfix(GameObject[] robot_prefab)
        {
            try
            {
                if (robot_prefab != null) return;
                Robot[] robots = UnityEngine.Object
                    .FindObjectsOfType<Robot>();
                if (robots == null) return;
                foreach (Robot robot in robots)
                    TurretAim.TryAttach(robot);
            }
            catch (Exception ex)
            {
                Debug.Log("[TurretAim] ReadPresetData " +
                    "postfix failed: " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Robot), "Start")]
    public class Robot_Start_TurretAim
    {
        static void Postfix(Robot __instance)
        {
            try { TurretAim.TryAttach(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[TurretAim] Robot.Start " +
                    "postfix failed: " + ex.Message);
            }
        }
    }

    // Fire-gate: angle diff from HEAD forward (SwatterAim
    // option (a), stock lead halving replicated).
    [HarmonyPatch(typeof(Robot), "UpdateTargetInfo")]
    public class Robot_UpdateTargetInfo_TurretAim
    {
        static void Postfix(Robot __instance,
            ref float ___m_target_angle_diff,
            Vector3 ___m_target_diff_norm,
            Vector3 ___m_target_pos)
        {
            try
            {
                if (__instance == null) return;
                TurretAim aim = __instance
                    .GetComponent<TurretAim>();
                if (aim == null || !aim.Ready) return;
                aim.SetTargetPos(___m_target_pos);
                Transform head = aim.PitchHead;
                if (head == null) return;
                float angle = RUtility
                    .AngleBetweenVectorsDegrees(
                        ___m_target_diff_norm, head.forward);
                if (__instance.AI_target_lead_scale > 0f)
                    angle /= 2f;
                ___m_target_angle_diff = angle;
            }
            catch (Exception ex)
            {
                Debug.Log("[TurretAim] UpdateTargetInfo " +
                    "postfix failed: " + ex.Message);
            }
        }
    }
}
