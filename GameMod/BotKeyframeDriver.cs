using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Bot keyframe driver (bot completion, Dec 15 2026):
    // poses the hierarchical moving_smN enemy prefabs
    // (tools/export_bot_rig.py + SetupPropAssets rig branch)
    // from sidecar keyframes[] anim ranges, so L1/L2 bots
    // move with their D3 animation instead of riding a flat
    // mesh. Identity is BotWeapons' latch (per-instance,
    // matcen-aware; never enemy_type alone) -- this driver
    // is notified on latch/spawn and binds the gname's
    // keyframe record to the robot's own hierarchy.
    //
    // Anim selection (D3 aistruct_external.h enum, verified
    // in source): AS_ALERT 0, AS_DEATH 1, AS_MELEE1 6,
    // AS_IDLE 10, AS_QUIRK 11, AS_FLINCH 12. Class index =
    // movement type (standing 0 / flying 1 / rolling 2 /
    // walking 3); the record's ranges are searched by
    // (anim) preferring the class the record carries most
    // ranges for, so no per-bot table is hardcoded.
    // Selector inputs are observable stock state: dying,
    // hp drop (flinch), player distance vs AI_awaken_dist
    // (alert), melee range, else idle. Death keeps the
    // stock explosion (named: AS_DEATH pose not driven).
    //
    // Fail-open: no record / playback not general / carrier
    // lacks a track child = stock stands, logged once.
    // Swatter never latches here (turret driver owns it; its
    // record has 0 anim ranges). GuideBot excluded by the
    // BotWeapons eligibility gate upstream.
    internal static class BotKeyframeDriver
    {
        internal const string kTag = "[D3BotKeyframes]";

        internal const int AS_ALERT = 0;
        internal const int AS_DEATH = 1;
        internal const int AS_MELEE1 = 6;
        internal const int AS_MELEE1_RECOIL = 7;
        internal const int AS_MELEE2 = 8;
        internal const int AS_MELEE2_RECOIL = 9;
        internal const int AS_IDLE = 10;
        internal const int AS_QUIRK = 11;
        internal const int AS_FLINCH = 12;
        internal const int AS_TAUNT = 13;

        private static readonly Dictionary<int, BotKeyframeMotion>
            s_drivers = new Dictionary<int, BotKeyframeMotion>();
        private static readonly HashSet<string> s_logged =
            new HashSet<string>();
        // BotMelee swing/recoil override (Dec 20 2026): the
        // melee consumer owns swing timing, so it pins the
        // exact D3 anim (MELEE1/MELEE2/recoil) for the swing
        // duration instead of the distance-looped MELEE1.
        private static readonly Dictionary<int, int>
            s_overrideAnim = new Dictionary<int, int>();
        private static readonly Dictionary<int, float>
            s_overrideUntil = new Dictionary<int, float>();
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();

        internal static void SetAnimOverride(Robot robot,
            int anim, float durationS)
        {
            if (robot == null)
                return;
            int id = robot.GetInstanceID();
            s_overrideAnim[id] = anim;
            s_overrideUntil[id] = Time.time + durationS;
        }

        internal static int AnimOverrideFor(Robot robot)
        {
            if (robot == null)
                return -1;
            int id = robot.GetInstanceID();
            int anim;
            float until;
            if (s_overrideAnim.TryGetValue(id, out anim) &&
                s_overrideUntil.TryGetValue(id, out until) &&
                Time.time < until)
                return anim;
            return -1;
        }

        internal static AudioClip ClipFor(string clipName)
        {
            if (string.IsNullOrEmpty(clipName))
                return null;
            AudioClip clip;
            if (s_clips.TryGetValue(clipName, out clip) &&
                clip != null)
                return clip;
            clip = PocPreload.Clip(clipName);
            if (clip == null)
                // Slice B audio closure: embedded D3
                // anim clip fallback (poc-missing).
                clip = BotWeapons.LoadEmbeddedClip(
                    clipName);
            s_clips[clipName] = clip;
            return clip;
        }

        // Pure selector (offline-verifier driven): which D3
        // anim index for this observable state.
        internal static int SelectAnim(bool dying, bool flinching,
            bool alert, bool meleeRange, bool hasMelee,
            bool hasAlert, bool hasIdle)
        {
            if (dying)
                return -1; // stock explosion stands
            if (flinching)
                return AS_FLINCH;
            if (alert && meleeRange && hasMelee)
                return AS_MELEE1;
            if (alert && hasAlert)
                return AS_ALERT;
            if (hasIdle)
                return AS_IDLE;
            if (hasAlert)
                return AS_ALERT;
            return -1;
        }

        // Best range for an anim index: prefer the movement
        // class with the most ranges in the record (the
        // bot's own class), then any class.
        internal static D3Sidecar.KeyframeAnimRecord RangeFor(
            D3Sidecar.KeyframeRecord rec, int anim)
        {
            if (rec == null)
                return null;
            var classCount = new Dictionary<int, int>();
            foreach (D3Sidecar.KeyframeAnimRecord a in rec.Anims)
            {
                int n;
                classCount.TryGetValue(a.Class, out n);
                classCount[a.Class] = n + 1;
            }
            int bestClass = -1, bestCount = -1;
            foreach (KeyValuePair<int, int> kv in classCount)
                if (kv.Value > bestCount)
                {
                    bestCount = kv.Value;
                    bestClass = kv.Key;
                }
            D3Sidecar.KeyframeAnimRecord fallback = null;
            foreach (D3Sidecar.KeyframeAnimRecord a in rec.Anims)
            {
                if (a.Anim != anim)
                    continue;
                if (a.Class == bestClass)
                    return a;
                if (fallback == null)
                    fallback = a;
            }
            return fallback;
        }

        internal static void OnLatched(Robot robot, string gname)
        {
            try
            {
                if (robot == null || gname == null)
                    return;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                D3Sidecar.KeyframeRecord rec =
                    KeyframePlayer.RecordForGname(data, gname);
                // Dec 26 CED graft: a stock_fallback record
                // becomes playable once RobotBodyGraft has
                // given the robot the gname's exact moving_smN
                // rig (Bind is all-or-nothing per track).
                bool graftPlayable = rec != null
                    && rec.Playback == "stock_fallback"
                    && rec.Tracks.Count > 0
                    && RobotBodyGraft.HasBody(robot);
                if ((!KeyframePlayer.IsPlayable(rec)
                        && !graftPlayable)
                    || rec.Anims.Count == 0)
                {
                    if (s_logged.Add("noplay:" + gname))
                        Debug.Log(kTag + " " + gname
                            + " not keyframe-driven ("
                            + (rec == null ? "no record"
                               : rec.Playback + ", "
                                 + rec.Anims.Count + " ranges")
                            + "); stock stands");
                    return;
                }
                int id = robot.GetInstanceID();
                BotKeyframeMotion motion;
                if (!s_drivers.TryGetValue(id, out motion)
                    || motion == null)
                {
                    motion = robot.gameObject
                        .GetComponent<BotKeyframeMotion>();
                    if (motion == null)
                        motion = robot.gameObject
                            .AddComponent<BotKeyframeMotion>();
                    s_drivers[id] = motion;
                }
                motion.Bind(robot, rec, gname);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " OnLatched failed (fail open): "
                    + ex.Message);
            }
        }

        internal static void ClearAll(string why)
        {
            foreach (KeyValuePair<int, BotKeyframeMotion> kv
                     in s_drivers)
                if (kv.Value != null)
                    kv.Value.ResetPose();
            s_drivers.Clear();
            s_logged.Clear();
            s_overrideAnim.Clear();
            s_overrideUntil.Clear();
            s_clips.Clear();
        }
    }

    // Per-robot animator: owns one KeyframeMotion bind and
    // the state->range selection loop. Pose blend: range
    // switches restart the cycle (D3 ai_do_animation shape);
    // the bracket sampler keeps sparse tracks smooth.
    public class BotKeyframeMotion : MonoBehaviour
    {
        private Robot m_robot;
        private D3Sidecar.KeyframeRecord m_rec;
        private string m_gname;
        private KeyframeMotion m_motion;
        private int m_currentAnim = -2;
        private float m_lastHp = -1f;
        private float m_flinchUntil;
        private bool m_bound;
        private AudioSource m_source;
        private float m_nextAnimSoundAt;
        private float m_nextQuirkAt;
        private float m_quirkUntil;
        private float m_nextFarEvalAt;

        internal void Bind(Robot robot,
            D3Sidecar.KeyframeRecord rec, string gname)
        {
            m_robot = robot;
            m_rec = rec;
            m_gname = gname;
            m_currentAnim = -2;
            m_lastHp = robot.m_hp;
            m_flinchUntil = 0f;
            m_nextAnimSoundAt = 0f;
            m_nextQuirkAt = Time.time +
                UnityEngine.Random.Range(7f, 15f);
            m_quirkUntil = 0f;
            if (m_motion == null)
                m_motion = gameObject.GetComponent<KeyframeMotion>();
            if (m_motion == null)
                m_motion = gameObject.AddComponent<KeyframeMotion>();
            // Bind captures base localPositions: must happen
            // before any pose is applied (latch time, identity
            // pose from the prefab / pool reset).
            m_bound = m_motion.Bind(rec);
            if (!m_bound)
                Debug.Log(BotKeyframeDriver.kTag + " " + gname
                    + " carrier lacks a track child; stock stands");
            else
                Debug.Log(BotKeyframeDriver.kTag + " driving "
                    + gname + " (" + rec.Tracks.Count
                    + " tracks, " + rec.Anims.Count + " ranges)");
        }

        internal void ResetPose()
        {
            if (m_motion != null)
                m_motion.Stop();
            m_currentAnim = -2;
        }

        private void Update()
        {
            try
            {
                if (!m_bound || m_robot == null || m_rec == null)
                    return;
                // Bundle C: far/idle/unaware sleep
                // (default off) skips cosmetic anim eval;
                // stock AI/damage untouched.
                if (D3ObjectSleep.IsSleeping(m_robot))
                    return;
                if (m_robot.m_dying)
                {
                    if (m_currentAnim != -1)
                    {
                        m_currentAnim = -1;
                        m_motion.Stop();
                    }
                    return;
                }
                float hp = m_robot.m_hp;
                if (m_lastHp >= 0f && hp < m_lastHp - 0.01f)
                    m_flinchUntil = Time.time + 0.35f;
                m_lastHp = hp;

                Player player = GameManager.m_local_player;
                Vector3 playerPos = player != null
                    && player.c_player_ship != null
                    ? player.c_player_ship.transform.position
                    : transform.position + Vector3.forward * 999f;
                float dist = Vector3.Distance(
                    transform.position, playerPos);
                bool alert = dist <= m_robot.AI_awaken_dist
                    || hp < m_robot.m_hp_starting - 0.01f;
                // Dec 28 squeeze2: far + unalerted bots
                // evaluate anim state at 4 Hz staggered
                // (pose itself is KeyframeMotion far-gated
                // at 160 m since squeeze1). Alert/hurt/
                // flinch always evaluate this frame, so
                // approach behaviour is unchanged.
                if (!alert && dist > 120f &&
                    Time.time >= m_flinchUntil)
                {
                    if (Time.time < m_nextFarEvalAt)
                        return;
                    m_nextFarEvalAt = Time.time + 0.25f +
                        (Math.Abs(GetInstanceID()) % 10)
                        * 0.025f;
                }
                bool meleeRange = dist <= 3.5f;
                int overrideAnim =
                    BotKeyframeDriver.AnimOverrideFor(m_robot);
                int anim;
                if (overrideAnim >= 0)
                {
                    anim = overrideAnim;
                }
                else if (!alert && Time.time < m_quirkUntil &&
                    BotKeyframeDriver.RangeFor(m_rec,
                        BotKeyframeDriver.AS_QUIRK) != null)
                {
                    anim = BotKeyframeDriver.AS_QUIRK;
                }
                else
                {
                    // Idle quirk voice (Dec 20 2026 bot
                    // voices): D3 bots quirk when idle;
                    // schedule occasionally while unalerted
                    // and in earshot.
                    if (!alert && dist <= 40f &&
                        Time.time >= m_nextQuirkAt &&
                        BotKeyframeDriver.RangeFor(m_rec,
                            BotKeyframeDriver.AS_QUIRK) != null)
                    {
                        D3Sidecar.KeyframeAnimRecord quirk =
                            BotKeyframeDriver.RangeFor(m_rec,
                                BotKeyframeDriver.AS_QUIRK);
                        m_quirkUntil = Time.time +
                            Mathf.Max(quirk.CycleS, 0.5f);
                        m_nextQuirkAt = m_quirkUntil +
                            UnityEngine.Random.Range(9f, 20f);
                        anim = BotKeyframeDriver.AS_QUIRK;
                    }
                    else
                    {
                        anim = BotKeyframeDriver.SelectAnim(
                    false, Time.time < m_flinchUntil, alert,
                    meleeRange,
                    BotKeyframeDriver.RangeFor(m_rec,
                        BotKeyframeDriver.AS_MELEE1) != null,
                    BotKeyframeDriver.RangeFor(m_rec,
                        BotKeyframeDriver.AS_ALERT) != null,
                            BotKeyframeDriver.RangeFor(m_rec,
                                BotKeyframeDriver.AS_IDLE)
                                != null);
                    }
                }
                if (anim == m_currentAnim)
                    return;
                D3Sidecar.KeyframeAnimRecord range =
                    BotKeyframeDriver.RangeFor(m_rec, anim);
                if (range == null)
                {
                    // Flinch/melee range missing: fall back to
                    // alert/idle rather than freezing.
                    range = BotKeyframeDriver.RangeFor(m_rec,
                        alert ? BotKeyframeDriver.AS_ALERT
                              : BotKeyframeDriver.AS_IDLE);
                    if (range == null)
                        return;
                    anim = range.Anim;
                    if (anim == m_currentAnim)
                        return;
                }
                m_currentAnim = anim;
                bool loop = anim != BotKeyframeDriver.AS_FLINCH
                    && anim != BotKeyframeDriver.AS_QUIRK;
                m_motion.Play(range.Start, range.End,
                    range.CycleS, loop);
                PlayAnimSound(range, dist);
            }
            catch (Exception ex)
            {
                Debug.Log(BotKeyframeDriver.kTag
                    + " Update failed (fail open): " + ex.Message);
                m_bound = false;
            }
        }

        // Anim voice (Dec 20 2026 bot voices): D3 plays the
        // anim slot's sound at anim start (alert/idle/quirk/
        // flinch/taunt/melee). Melee slots 6-9 are owned by
        // BotMelee for driven robots (swing/recoil timing);
        // other bots (Stinger buzz) play here. Idle/alert
        // loops are distance-gated by the sound page and
        // rate-limited so a room of bots does not chatter.
        private void PlayAnimSound(
            D3Sidecar.KeyframeAnimRecord range, float dist)
        {
            try
            {
                D3Sidecar.SoundRecord rec = range.SoundRec;
                if (rec == null || !rec.ConsumerActive)
                    return;
                if (range.Anim >= 6 && range.Anim <= 9 &&
                    BotMelee.IsDriven(m_robot))
                    return;
                if (rec.MaxDistM > 0f && dist > rec.MaxDistM)
                    return;
                bool loopish = range.Anim ==
                        BotKeyframeDriver.AS_IDLE ||
                    range.Anim == BotKeyframeDriver.AS_ALERT;
                if (loopish && Time.time < m_nextAnimSoundAt)
                    return;
                AudioClip clip =
                    BotKeyframeDriver.ClipFor(rec.Clip);
                if (clip == null)
                    return;
                if (m_source == null)
                {
                    var go = new GameObject("D3AnimSound");
                    go.transform.SetParent(transform, false);
                    m_source = go.AddComponent<AudioSource>();
                    m_source.spatialBlend = 1f;
                    m_source.rolloffMode =
                        AudioRolloffMode.Linear;
                }
                m_source.minDistance =
                    Mathf.Max(rec.MinDistM, 2f);
                m_source.maxDistance = rec.MaxDistM > 0f
                    ? rec.MaxDistM : 60f;
                float vol = rec.ImportVolume;
                if (vol < 0f) vol = 0f;
                if (vol > 1f) vol = 1f;
                m_source.PlayOneShot(clip, vol);
                if (loopish)
                    m_nextAnimSoundAt = Time.time +
                        Mathf.Max(range.CycleS, 4f);
            }
            catch (Exception ex)
            {
                Debug.Log(BotKeyframeDriver.kTag
                    + " PlayAnimSound failed (fail open): "
                    + ex.Message);
            }
        }
    }
}
