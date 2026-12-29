using System;
using System.Collections;
using System.Collections.Generic;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Script sound consumer (Dec 21 2026 sounds class): the
    // physical half of the script_state sound family.
    // Dallas aSoundPlayObject / aSoundPlay2D / aSoundPlay2DObj
    // / aSoundPlaySteaming(Obj) / aSoundStopObj /
    // aSoundVolumeObj (DallasFuncs.cpp MSAFE_SOUND_*) execute
    // in ScriptStateCore and play here: real D3 clips staged
    // in the poc (tools/stage_sounds_class_clips.py), loaded
    // by name from the bundle (DoorBotSounds pattern).
    //
    // Semantics: play_object is positional at the target with
    // the sound page's min/max distance (metres, sidecar
    // extra) and loop flag (siren/drone pages loop until
    // aSoundStopObj; one-shots ring out). play_2d /
    // play_streaming are non-positional (VOX voice). A repeat
    // play of the same clip on the same target replaces the
    // voice (D3 object sounds are per-object). stop/volume
    // address every voice on the target.
    //
    // Comms-audio fix (Dec 22 2026, Jason L3 flight:
    // periodic comm VO chipmunks/wrong speed, first at
    // level start into a black screen):
    // (1) Rate: the decoded Vox*.wav staged in the poc are
    // mono 22050 Hz sample sequences mislabelled stereo
    // 22050 (census: 82/83 Vox clips smoothness ratio
    // 0.506-0.629 + L/R corr >0.70; the one true-stereo
    // outlier VoxL02SpecificB is 0.879/0.162 and is spared;
    // mono controls AmbSwitch3/ltng1 untouched). Played as
    // stereo, each ear hears every other sample at 22050:
    // 2x pitch, half duration. CorrectClip detects the
    // interleaved-mono signature from the clip data itself
    // (no name list) and rebuilds a mono 22050 clip from
    // the same samples in order: pitch ratio 0.5, duration
    // ratio 2.0 vs the broken playback.
    // (2) Gate: level-start cues/VO fired from StartLevel
    // (root script 0, VoxL03StartLevel) played before the
    // first rendered frame. Play() now queues while the
    // gate is closed; the gate opens only after GAMEPLAY
    // + player ship + 2 end-of-frame renders, then the
    // queue flushes in order. 30 s fail-open so a cue is
    // never lost if gameplay state never reports.
    //
    // Honest limits: voices sit at the target's placed
    // position, not parented to a moving entity (switches /
    // anchors are static; a moving carrier's sound stays at
    // its Dallas position). Volume is the Dallas volume
    // (0..1); page import_volume is not folded in (poc clip
    // levels are the flight-proven ones, d3_sounds precedent).
    internal static class ScriptSounds
    {
        private const string kTag = "[ScriptSounds]";

        private class Voice
        {
            public string TargetKey;
            public string Clip;
            public string Op;
            public GameObject Go;
            public AudioSource Source;
        }

        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static readonly List<Voice> s_voices =
            new List<Voice>();
        private static readonly HashSet<string> s_missingLogged =
            new HashSet<string>();

        // Level-start gate state (see header). Reset() at
        // StartLevel closes it; the driver opens it after
        // the first rendered gameplay frames.
        internal const float kGateFailOpenSeconds = 30f;
        private static bool s_gateOpen;
        private static float s_resetTime;
        private static GameObject s_gateDriver;

        private class QueuedPlay
        {
            public D3Sidecar.ScriptStateActionRecord Action;
            public Vector3 Pos;
            public bool HasPos;
            public float VolumeOverride = -1f;
        }

        private static readonly List<QueuedPlay> s_queue =
            new List<QueuedPlay>();

        // Pure gate laws (offline-verifier driven).
        internal static bool GateShouldQueue(bool gateOpen,
            float secondsSinceReset)
        {
            return !gateOpen &&
                secondsSinceReset < kGateFailOpenSeconds;
        }

        internal static bool GateShouldOpen(bool gameplay,
            bool playerShip, int renderedFrames,
            float secondsSinceReset)
        {
            if (secondsSinceReset >= kGateFailOpenSeconds)
                return true;
            return gameplay && playerShip &&
                renderedFrames >= 2;
        }

        // Pure interleaved-mono law (offline-verifier
        // driven): stereo 22050 clip whose interleaved
        // sample sequence is far smoother than either
        // channel alone (smoothRatio < 0.70) with highly
        // correlated channels (corr > 0.70) is a mono
        // 22050 sequence mislabelled stereo.
        internal static bool IsInterleavedMono(
            float smoothRatio, float corr, int channels,
            int frequency)
        {
            return channels == 2 && frequency == 22050 &&
                smoothRatio < 0.70f && corr > 0.70f;
        }

        // Playback correction ratios vs broken stereo
        // playback: pitch halves, duration doubles.
        internal static float CorrectedPitchRatio(
            bool interleavedMono)
        {
            return interleavedMono ? 0.5f : 1f;
        }

        internal static float CorrectedDurationRatio(
            bool interleavedMono)
        {
            return interleavedMono ? 2f : 1f;
        }

        // Comms/VOX playing query for music ducking (Dec 26
        // 2026 two-track): streaming ops are VOX voice; Vox*
        // clips on any op count too.
        internal static bool CommsPlaying()
        {
            Prune();
            foreach (Voice v in s_voices)
            {
                if (v.Source == null || !v.Source.isPlaying)
                    continue;
                if (v.Op == "play_streaming_sound" ||
                    v.Op == "play_streaming_obj_sound" ||
                    (v.Clip != null && v.Clip.StartsWith(
                        "Vox", StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            return false;
        }

        internal static void Reset()
        {
            s_gateOpen = false;
            s_resetTime = Time.time;
            s_queue.Clear();
            if (s_gateDriver != null)
            {
                UnityEngine.Object.Destroy(s_gateDriver);
                s_gateDriver = null;
            }
            s_gateDriver = new GameObject(
                "ScriptSoundsGateDriver");
            s_gateDriver.AddComponent<ScriptSoundsGateDriver>();
            foreach (Voice v in s_voices)
                if (v.Go != null)
                    UnityEngine.Object.Destroy(v.Go);
            s_voices.Clear();
            // Preloaded clips survive Reset (Dec 22 2026):
            // StartLevel Reset runs after the PostLoadCleanup
            // preload; clearing here re-broke AmbSwitch.
            s_missingLogged.Clear();
        }

        // PostLoadCleanup Prefix preload (Dec 22 2026, Jason
        // L3 flight: AmbSwitch3 "not in any loaded bundle"):
        // the poc bundle is unloaded before any switch is
        // shot, so LoadClip's loaded-bundle scan found
        // nothing. Cache every sidecar script-sound clip
        // (plus AmbSwitch1-4) while the bundle is loaded --
        // GuideBotReskin preload pattern.
        // Dec 29 2026: miss-log latch clear for the
        // explicit-poc-load preload rerun (LevelLifecycle).
        internal static void ClearMissLatches()
        {
            s_missingLogged.Clear();
        }

        internal static void Preload()
        {
            var wanted = new HashSet<string>
            {
                "AmbSwitch1", "AmbSwitch2", "AmbSwitch3",
                "AmbSwitch4",
            };
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data != null)
                foreach (D3Sidecar.ScriptStateActionRecord a in
                         data.ScriptStateActions)
                    if (!string.IsNullOrEmpty(a.SoundClip))
                        wanted.Add(a.SoundClip);
            int found = 0;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                foreach (string name in wanted)
                {
                    AudioClip clip;
                    if (s_clips.TryGetValue(name, out clip) &&
                        clip != null)
                        continue;
                    clip = bundle.LoadAsset<AudioClip>(name);
                    if (clip != null)
                    {
                        s_clips[name] = CorrectClip(clip, name);
                        found++;
                    }
                }
            }
            Debug.Log(kTag + " preloaded " + found +
                " script clip(s) in PostLoadCleanup prefix" +
                " (cache " + s_clips.Count + ")");
        }

        // Rebuild an interleaved-mono clip as mono 22050
        // from the same samples in order; anything else
        // (mono controls, true stereo) passes through
        // untouched. Fail-open: any error returns the
        // original clip.
        internal static AudioClip CorrectClip(AudioClip clip,
            string name)
        {
            try
            {
                if (clip == null || clip.channels != 2 ||
                    clip.frequency != 22050 || clip.samples <= 0)
                    return clip;
                float[] data = new float[clip.samples * 2];
                if (!clip.GetData(data, 0))
                    return clip;
                double madAll = 0, madL = 0;
                double sumL = 0, sumR = 0, sumLR = 0;
                int frames = clip.samples;
                for (int i = 0; i < frames; i++)
                {
                    float l = data[i * 2];
                    float r = data[i * 2 + 1];
                    sumL += (double)l * l;
                    sumR += (double)r * r;
                    sumLR += (double)l * r;
                    if (i + 1 < frames)
                    {
                        madAll += Math.Abs(data[i * 2 + 1] - l) +
                            Math.Abs(data[i * 2 + 2] - r);
                        madL += Math.Abs(data[i * 2 + 2] - l);
                    }
                }
                if (madL <= 0 || sumL <= 0 || sumR <= 0)
                    return clip;
                float smooth = (float)((madAll / 2.0) / madL);
                float corr = (float)(sumLR /
                    Math.Sqrt(sumL * sumR));
                if (!IsInterleavedMono(smooth, corr,
                        clip.channels, clip.frequency))
                    return clip;
                AudioClip fixedClip = AudioClip.Create(
                    name + "_mono22050", data.Length, 1,
                    22050, false);
                fixedClip.SetData(data, 0);
                Debug.Log(kTag + " rate-corrected " + name +
                    ": interleaved mono mislabelled stereo" +
                    " 22050 (smooth=" + smooth.ToString("0.000") +
                    " corr=" + corr.ToString("0.000") +
                    "); rebuilt mono 22050, pitch ratio " +
                    CorrectedPitchRatio(true) +
                    " duration ratio " +
                    CorrectedDurationRatio(true) +
                    " (" + clip.length.ToString("0.00") +
                    "s -> " + fixedClip.length.ToString("0.00") +
                    "s).");
                return fixedClip;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " CorrectClip " + name +
                    " failed (fail open): " + ex.Message);
                return clip;
            }
        }

        internal static void OpenGate(string reason)
        {
            if (s_gateOpen)
                return;
            s_gateOpen = true;
            int queued = s_queue.Count;
            Debug.Log(kTag + " level-start gate OPEN (" +
                reason + "); flushing " + queued +
                " queued cue(s).");
            var flush = new List<QueuedPlay>(s_queue);
            s_queue.Clear();
            foreach (QueuedPlay q in flush)
            {
                if (q.VolumeOverride >= 0f)
                {
                    // Volume addressed while queued: play
                    // at the addressed volume via a shallow
                    // value swap, restored after.
                    float oldValue = q.Action.Value;
                    bool oldHas = q.Action.HasValue;
                    q.Action.Value = q.VolumeOverride;
                    q.Action.HasValue = true;
                    PlayNow(q.Action, q.Pos, q.HasPos);
                    q.Action.Value = oldValue;
                    q.Action.HasValue = oldHas;
                }
                else
                {
                    PlayNow(q.Action, q.Pos, q.HasPos);
                }
            }
        }

        // Pure volume law (offline-verifier driven): Dallas
        // volume clamped 0..1, absent value = full.
        internal static float PlayVolume(float value,
            bool hasValue)
        {
            if (!hasValue)
                return 1f;
            if (value < 0f) return 0f;
            if (value > 1f) return 1f;
            return value;
        }

        private static AudioClip LoadClip(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            AudioClip clip;
            if (s_clips.TryGetValue(name, out clip) &&
                clip != null)
                return clip;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    clip = bundle.LoadAsset<AudioClip>(name);
                    if (clip != null)
                    {
                        clip = CorrectClip(clip, name);
                        s_clips[name] = clip;
                        return clip;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadClip " + name +
                    " failed (fail open): " + ex.Message);
            }
            if (s_missingLogged.Add(name))
                Debug.Log(kTag + " clip " + name +
                    " not in any loaded bundle; sound skipped " +
                    "(fail open, logged once).");
            return null;
        }

        private static void Prune()
        {
            for (int i = s_voices.Count - 1; i >= 0; i--)
                if (s_voices[i].Go == null ||
                    s_voices[i].Source == null)
                    s_voices.RemoveAt(i);
        }

        // Play one script_state sound action. positional =
        // play_object_sound; everything else is 2D.
        internal static bool Play(
            D3Sidecar.ScriptStateActionRecord a,
            Vector3 pos, bool hasPos)
        {
            if (GateShouldQueue(s_gateOpen,
                    Time.time - s_resetTime))
            {
                s_queue.Add(new QueuedPlay
                {
                    Action = a,
                    Pos = pos,
                    HasPos = hasPos,
                });
                Debug.Log(kTag + " queued level-start cue " +
                    a.Op + " " + a.SoundName + " clip=" +
                    a.SoundClip + " (gate closed, " +
                    s_queue.Count + " queued; plays after" +
                    " first rendered gameplay frame).");
                return true;
            }
            if (!s_gateOpen)
                OpenGate("fail-open timeout at Play");
            return PlayNow(a, pos, hasPos);
        }

        private static bool PlayNow(
            D3Sidecar.ScriptStateActionRecord a,
            Vector3 pos, bool hasPos)
        {
            try
            {
                Prune();
                AudioClip clip = LoadClip(a.SoundClip);
                if (clip == null)
                    return false;
                string targetKey = ScriptStateCore.TargetKey(a);
                // Replace same clip on same target.
                for (int i = s_voices.Count - 1; i >= 0; i--)
                {
                    Voice old = s_voices[i];
                    if (old.TargetKey == targetKey &&
                        old.Clip == a.SoundClip)
                    {
                        if (old.Go != null)
                            UnityEngine.Object.Destroy(old.Go);
                        s_voices.RemoveAt(i);
                    }
                }
                bool positional = a.Op == "play_object_sound" &&
                    hasPos;
                var go = new GameObject("D3ScriptSound");
                if (positional)
                    go.transform.position = pos;
                AudioSource src = go.AddComponent<AudioSource>();
                src.clip = clip;
                src.volume = PlayVolume(a.Value, a.HasValue);
                src.loop = a.SoundLoop;
                src.playOnAwake = false;
                if (positional)
                {
                    // D3 linear falloff (slice 4; was
                    // Unity logarithmic with a 2 m min
                    // floor). Page min exact.
                    float maxDist = a.SoundMaxDistM > 0f
                        ? a.SoundMaxDistM : 51.2f;
                    D3AudioFalloff.Configure(src,
                        a.SoundMinDistM, maxDist);
                }
                else
                {
                    src.spatialBlend = 0.0f;
                }
                src.Play();
                s_voices.Add(new Voice
                {
                    TargetKey = targetKey,
                    Clip = a.SoundClip,
                    Op = a.Op,
                    Go = go,
                    Source = src,
                });
                if (!a.SoundLoop)
                    UnityEngine.Object.Destroy(go,
                        clip.length + 0.25f);
                Debug.Log(kTag + " " + a.Op + " " +
                    a.SoundName + " clip=" + a.SoundClip +
                    (positional
                        ? " at " + pos
                        : " 2D") +
                    " vol=" + src.volume +
                    (a.SoundLoop ? " LOOP" : "") +
                    " (script " + a.Script + ").");
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Play failed (fail open): " +
                    ex.Message);
                return false;
            }
        }

        internal static int StopForTarget(
            D3Sidecar.ScriptStateActionRecord a)
        {
            Prune();
            string targetKey = ScriptStateCore.TargetKey(a);
            int stopped = 0;
            for (int i = s_queue.Count - 1; i >= 0; i--)
            {
                if (ScriptStateCore.TargetKey(
                        s_queue[i].Action) != targetKey)
                    continue;
                s_queue.RemoveAt(i);
                stopped++;
            }
            for (int i = s_voices.Count - 1; i >= 0; i--)
            {
                if (s_voices[i].TargetKey != targetKey)
                    continue;
                if (s_voices[i].Go != null)
                    UnityEngine.Object.Destroy(s_voices[i].Go);
                s_voices.RemoveAt(i);
                stopped++;
            }
            Debug.Log(kTag + " stop_object_sound " + targetKey +
                ": " + stopped + " voice(s) stopped.");
            return stopped;
        }

        internal static int VolumeForTarget(
            D3Sidecar.ScriptStateActionRecord a)
        {
            Prune();
            string targetKey = ScriptStateCore.TargetKey(a);
            float volume = PlayVolume(a.Value, a.HasValue);
            int touched = 0;
            foreach (QueuedPlay q in s_queue)
            {
                if (ScriptStateCore.TargetKey(q.Action) !=
                        targetKey)
                    continue;
                q.VolumeOverride = volume;
                touched++;
            }
            foreach (Voice v in s_voices)
            {
                if (v.TargetKey != targetKey ||
                    v.Source == null)
                    continue;
                v.Source.volume = volume;
                touched++;
            }
            Debug.Log(kTag + " volume_object_sound " +
                targetKey + " vol=" + volume + ": " + touched +
                " voice(s).");
            return touched;
        }
    }

    // Waits for GAMEPLAY + player ship, then two
    // end-of-frame renders (first rendered frame has
    // actually presented; nothing plays into black),
    // then opens the ScriptSounds level-start gate.
    // 30 s fail-open.
    public class ScriptSoundsGateDriver : MonoBehaviour
    {
        private IEnumerator Start()
        {
            float start = Time.time;
            int rendered = 0;
            while (true)
            {
                float elapsed = Time.time - start;
                bool gameplay = false;
                bool ship = false;
                try
                {
                    gameplay = GameManager.m_game_state ==
                        GameManager.GameState.GAMEPLAY;
                    ship = GameManager.m_player_ship != null;
                }
                catch (Exception)
                {
                    // Fail open via timeout below.
                }
                if (ScriptSounds.GateShouldOpen(gameplay,
                        ship, rendered, elapsed))
                {
                    ScriptSounds.OpenGate(
                        elapsed >=
                            ScriptSounds.kGateFailOpenSeconds
                            ? "fail-open timeout"
                            : "gameplay + player ship + " +
                              rendered + " rendered frame(s)");
                    yield break;
                }
                if (gameplay && ship)
                {
                    yield return new WaitForEndOfFrame();
                    rendered++;
                }
                else
                {
                    yield return null;
                }
            }
        }
    }
}
