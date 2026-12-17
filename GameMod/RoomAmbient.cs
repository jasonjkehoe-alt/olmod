using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Room ambient pattern consumer (Wave 2C/3, Dec 14,
    // 2026): D3 rooms name an ambient.dat pattern; while the
    // player is in such a room, pattern elements play at
    // random delays (ambient.cpp DoAmbientSounds). The
    // sidecar room_ambient[] section carries the resolved
    // pattern + room AABB. This scheduler plays elements
    // 2D (D3 pattern sounds are non-positional environment
    // sounds) with probability-weighted choice and volume
    // in the element's range.
    //
    // Pattern clips staged in the poc Dec 17, 2026 (all
    // 37 ambient.dat patterns); records whose clips are
    // staged are consumer_active. A record with an
    // unstaged/missing clip degrades alone (logged loud),
    // never the whole section.
    //
    // D3 semantics (ambient.cpp ProcessASP/DoAmbientSounds):
    // 2D sound, element volume range, probability-weighted
    // pick (probabilities sum to 100 in the data), delay
    // uniform in [min,max] held PER PATTERN (not per room),
    // decremented only while the player is in a room naming
    // that pattern, initialised random at level start.
    // Deviation, named: one AudioSource voice (no stacking;
    // D3 voices can overlap) and the voice stops on a
    // pattern change / leaving pattern rooms (D3 lets the
    // 2D voice ring out) so AABB room approximation never
    // bleeds a pattern into the wrong area.
    //
    // Honest limits: room membership is the room AABB
    // (smallest containing room wins), not D3 room/portal
    // membership; overlapping AABBs can pick a neighbour.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelRoomAmbient)]
    public class GameplayManager_StartLevel_RoomAmbient
    {
        static void Postfix()
        {
            try { RoomAmbient.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[RoomAmbient] StartLevel postfix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    public static class RoomAmbient
    {
        // Pure weighted pick (offline-verifier driven):
        // rng01 in [0,1) over probability weights; silent
        // elements (weight with no clip) are picked as
        // silence exactly as D3's empty-name elements do.
        internal static int PickElement(int[] weights,
            float rng01)
        {
            int total = 0;
            foreach (int w in weights)
                if (w > 0)
                    total += w;
            if (total <= 0)
                return -1;
            float roll = rng01 * total;
            for (int i = 0; i < weights.Length; i++)
            {
                if (weights[i] <= 0)
                    continue;
                roll -= weights[i];
                if (roll < 0f)
                    return i;
            }
            return weights.Length - 1;
        }

        // Pure delay roll: uniform in [min,max]; a pattern
        // with max < min (BigEmptyAmbi 5/1 in the data)
        // rolls in [max,min] instead of going negative.
        internal static float NextDelay(float minS, float maxS,
            float rng01)
        {
            float lo = Math.Min(minS, maxS);
            float hi = Math.Max(minS, maxS);
            if (lo < 0f) lo = 0f;
            return lo + rng01 * (hi - lo);
        }

        private static List<D3Sidecar.RoomAmbientRecord>
            s_active = new List<D3Sidecar.RoomAmbientRecord>();
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static readonly Dictionary<string, float>
            s_pattern_delay = new Dictionary<string, float>();
        private static readonly HashSet<string>
            s_missing_logged = new HashSet<string>();
        private static GameObject s_driver;

        internal static void StartLevel()
        {
            s_active =
                new List<D3Sidecar.RoomAmbientRecord>();
            s_clips.Clear();
            s_pattern_delay.Clear();
            s_missing_logged.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.RoomAmbient.Count == 0)
            {
                Debug.Log("[RoomAmbient] no bound sidecar " +
                    "room_ambient; room patterns OFF.");
                return;
            }
            foreach (D3Sidecar.RoomAmbientRecord rec in
                    data.RoomAmbient)
                if (rec.ConsumerActive)
                    s_active.Add(rec);
            Debug.Log("[RoomAmbient] " + s_active.Count + "/" +
                data.RoomAmbient.Count +
                " room pattern(s) consumer-active" +
                (s_active.Count == 0
                    ? " (census only -- pattern clips not " +
                      "staged in poc; see sidecar " +
                      "inactive_reason)"
                    : ""));
            if (s_active.Count == 0)
                return;
            foreach (D3Sidecar.RoomAmbientRecord rec in s_active)
                foreach (D3Sidecar.RoomAmbientSoundRecord snd
                        in rec.Sounds)
                    if (!string.IsNullOrEmpty(snd.Clip) &&
                        !s_clips.ContainsKey(snd.Clip))
                    {
                        AudioClip clip = LoadClip(snd.Clip);
                        if (clip != null)
                            s_clips[snd.Clip] = clip;
                    }
            int missing = 0;
            foreach (D3Sidecar.RoomAmbientRecord rec in s_active)
            {
                if (!s_pattern_delay.ContainsKey(rec.Pattern))
                    s_pattern_delay[rec.Pattern] = NextDelay(
                        rec.MinDelayS, rec.MaxDelayS,
                        UnityEngine.Random.value);
                foreach (D3Sidecar.RoomAmbientSoundRecord snd
                        in rec.Sounds)
                    if (!string.IsNullOrEmpty(snd.Clip) &&
                        !s_clips.ContainsKey(snd.Clip) &&
                        s_missing_logged.Add(snd.Clip))
                    {
                        missing++;
                        Debug.Log("[RoomAmbient] FAIL-OPEN " +
                            "pattern " + rec.Pattern +
                            " clip " + snd.Clip +
                            " not in poc bundle; that element " +
                            "is silent, other records play.");
                    }
            }
            if (missing > 0)
                Debug.Log("[RoomAmbient] " + missing +
                    " pattern clip(s) missing from poc bundle");
            s_driver = new GameObject("RoomAmbientDriver");
            s_driver.AddComponent<RoomAmbientDriver>();
        }

        private static AudioClip LoadClip(string name)
        {
            try
            {
                foreach (AssetBundle bundle in
                        AssetBundle.GetAllLoadedAssetBundles())
                {
                    AudioClip clip =
                        bundle.LoadAsset<AudioClip>(name);
                    if (clip != null)
                        return clip;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[RoomAmbient] LoadClip " + name +
                    " failed (fail open): " + ex.Message);
            }
            return null;
        }

        // Smallest containing room AABB wins.
        internal static D3Sidecar.RoomAmbientRecord RoomAt(
            Vector3 pos)
        {
            D3Sidecar.RoomAmbientRecord best = null;
            float bestVolume = float.MaxValue;
            foreach (D3Sidecar.RoomAmbientRecord rec in s_active)
            {
                Vector3 d = pos - rec.Centre;
                if (Math.Abs(d.x) > rec.Extents.x ||
                    Math.Abs(d.y) > rec.Extents.y ||
                    Math.Abs(d.z) > rec.Extents.z)
                    continue;
                float volume = rec.Extents.x * rec.Extents.y *
                               rec.Extents.z;
                if (volume < bestVolume)
                {
                    bestVolume = volume;
                    best = rec;
                }
            }
            return best;
        }

        internal static bool TryGetPatternDelay(
            string pattern, out float delay)
        {
            return s_pattern_delay.TryGetValue(pattern,
                out delay);
        }

        internal static void SetPatternDelay(
            string pattern, float delay)
        {
            s_pattern_delay[pattern] = delay;
        }

        internal static bool TryPlay(
            D3Sidecar.RoomAmbientRecord rec, AudioSource src)
        {
            var weights = new int[rec.Sounds.Count];
            for (int i = 0; i < rec.Sounds.Count; i++)
                weights[i] = rec.Sounds[i].Probability;
            int pick = PickElement(weights,
                UnityEngine.Random.value);
            if (pick < 0)
                return false;
            D3Sidecar.RoomAmbientSoundRecord snd =
                rec.Sounds[pick];
            if (string.IsNullOrEmpty(snd.Clip))
                return true; // silent element, as authored
            AudioClip clip;
            if (!s_clips.TryGetValue(snd.Clip, out clip) ||
                clip == null)
                return false;
            src.clip = clip;
            src.volume = snd.MinVolume +
                UnityEngine.Random.value *
                Math.Max(0f, snd.MaxVolume - snd.MinVolume);
            if (src.isActiveAndEnabled)
                src.Play();
            return true;
        }
    }

    public class RoomAmbientDriver : MonoBehaviour
    {
        private AudioSource m_source;
        private D3Sidecar.RoomAmbientRecord m_room;
        private bool m_error_logged;

        private void Awake()
        {
            m_source = gameObject.AddComponent<AudioSource>();
            m_source.spatialBlend = 0f;
            m_source.playOnAwake = false;
            m_source.loop = false;
        }

        private void Update()
        {
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null)
                    return;
                D3Sidecar.RoomAmbientRecord room =
                    RoomAmbient.RoomAt(ship.transform.position);
                if (room != m_room)
                {
                    string oldPattern = m_room == null
                        ? null : m_room.Pattern;
                    string newPattern = room == null
                        ? null : room.Pattern;
                    m_room = room;
                    // Clean transition: stop the old pattern
                    // voice when the pattern changes or the
                    // player leaves pattern rooms. Same
                    // pattern in a neighbouring room keeps
                    // playing (D3 delay is per pattern).
                    if (oldPattern != newPattern &&
                        m_source.isPlaying)
                        m_source.Stop();
                    if (room != null)
                        Debug.Log("[RoomAmbient] entered " +
                            room.Pattern + " room " + room.Room);
                }
                if (m_room == null)
                    return;
                float countdown;
                if (!RoomAmbient.TryGetPatternDelay(
                        m_room.Pattern, out countdown))
                    countdown = RoomAmbient.NextDelay(
                        m_room.MinDelayS, m_room.MaxDelayS,
                        UnityEngine.Random.value);
                countdown -= Time.deltaTime;
                if (countdown > 0f)
                {
                    RoomAmbient.SetPatternDelay(
                        m_room.Pattern, countdown);
                    return;
                }
                RoomAmbient.TryPlay(m_room, m_source);
                RoomAmbient.SetPatternDelay(m_room.Pattern,
                    RoomAmbient.NextDelay(m_room.MinDelayS,
                        m_room.MaxDelayS,
                        UnityEngine.Random.value));
            }
            catch (Exception ex)
            {
                // Fail open: log once, disable this driver
                // only; the level and other consumers run.
                if (!m_error_logged)
                {
                    m_error_logged = true;
                    Debug.Log("[RoomAmbient] driver failed " +
                        "(fail open, ambient off): " +
                        ex.ToString());
                }
                enabled = false;
            }
        }
    }
}
