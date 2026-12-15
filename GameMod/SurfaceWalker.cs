using System;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Surface-bound walker driver (Dec 15 2026, Jason's D3
    // comparison flight): D3 movement_type 3 = MC_WALKING
    // (object_external.h; AImain.cpp movement strings
    // Standing/Flying/Rolling/Walking). A D3 walker is
    // surface-bound by construction: walker path direction
    // has the up-vector component removed (aipath.cpp) and
    // physics strips velocity along orient.uvec every cycle
    // (physics.cpp), so a Scrubber placed on a wall/floor/
    // ceiling (movement_subtype 3 = Non-restricted) scrubs
    // that surface and never leaves it. Overload has no
    // walker class: our Scrubber rides a stock RECOILA
    // flyer, so without this driver it uprights and flies
    // off its surface.
    //
    // Universal, data-driven: keyed ONLY by the sidecar
    // robots[].ai.raw movement_type == 3 (parsed in
    // D3Sidecar.TryParseRobotAi), never by gname or level.
    // Any future walker (Pest-class included, if the
    // converter ever places one) gets the same treatment.
    //
    // Behaviour: pin the robot to its placed position and
    // rotation (captured at first latch, before stock AI
    // moves it), AI_robot_no_move + zero stock speeds,
    // rigidbody velocity zeroed each LateUpdate. Scrubber
    // D3 params support in-place scrubbing: roaming 0,
    // aggression 0, curiousity 0, circle_distance 0,
    // attack_vel_percent 0.2 -- it does not chase, circle
    // or roam in D3 either; the keyframe driver supplies
    // the scrub/alert motion. Named not-done: tangent-plane
    // crawling across surface changes (a walker whose D3
    // roaming/aggression demand travel needs a crawl path;
    // none placed in L1/L2 does). Death is untouched: pin
    // releases when dying/dead so explosion/corpse stock
    // behaviour stands. Fail-open: any exception logs once
    // and the stock flyer stands.
    internal static class SurfaceWalker
    {
        internal const string kTag = "[D3SurfaceWalker]";

        // Pure decision (offline-verifier driven).
        internal static bool IsSurfaceBound(int? movementType)
        {
            return movementType.HasValue &&
                   movementType.Value == 3; // MC_WALKING
        }

        internal static void Attach(Robot robot, string gname)
        {
            if (robot == null || robot.m_is_guide_bot)
                return;
            SurfaceWalkerMotion motion =
                robot.GetComponent<SurfaceWalkerMotion>();
            if (motion == null)
            {
                motion = robot.gameObject
                    .AddComponent<SurfaceWalkerMotion>();
                motion.Init(robot, gname);
            }
            motion.Enforce();
        }
    }

    internal class SurfaceWalkerMotion : MonoBehaviour
    {
        private Robot m_robot;
        private Vector3 m_pos;
        private Quaternion m_rot;
        private bool m_loggedFail;

        internal void Init(Robot robot, string gname)
        {
            m_robot = robot;
            m_pos = robot.transform.position;
            m_rot = robot.transform.rotation;
            Debug.Log(SurfaceWalker.kTag + " " + gname +
                      " surface-bound at " + m_pos +
                      " up=" + (m_rot * Vector3.up));
        }

        internal void Enforce()
        {
            if (m_robot == null)
                return;
            m_robot.AI_robot_no_move = true;
            m_robot.AI_max_combat_speed = 0f;
            m_robot.AI_approach_max_speed = 0f;
            m_robot.AI_path_move_speed = 0f;
            m_robot.m_dodge_speed = 0f;
            m_robot.AI_legal_BACKOFF = false;
            m_robot.AI_legal_RUNAWAY = false;
            m_robot.AI_legal_CIRCLE = false;
            m_robot.AI_legal_CHARGER = false;
            m_robot.AI_legal_GETBEHIND = false;
            m_robot.AI_legal_ZOOM = false;
            m_robot.AI_legal_CLAW = false;
        }

        private void LateUpdate()
        {
            try
            {
                if (m_robot == null || m_robot.m_dying ||
                    m_robot.m_hp <= 0f)
                    return;
                Enforce();
                transform.position = m_pos;
                transform.rotation = m_rot;
                Rigidbody rb = m_robot.c_rigidbody;
                if (rb != null)
                {
                    rb.velocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
            }
            catch (Exception ex)
            {
                if (!m_loggedFail)
                {
                    m_loggedFail = true;
                    Debug.Log(SurfaceWalker.kTag +
                              " LateUpdate failed (fail open): " +
                              ex.Message);
                }
            }
        }
    }
}
