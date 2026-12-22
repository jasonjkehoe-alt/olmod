using System;
using System.Collections.Generic;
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
            public GameObject Go;
            public AudioSource Source;
        }

        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static readonly List<Voice> s_voices =
            new List<Voice>();
        private static readonly HashSet<string> s_missingLogged =
            new HashSet<string>();

        internal static void Reset()
        {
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
                        s_clips[name] = clip;
                        found++;
                    }
                }
            }
            Debug.Log(kTag + " preloaded " + found +
                " script clip(s) in PostLoadCleanup prefix" +
                " (cache " + s_clips.Count + ")");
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
                    src.spatialBlend = 1.0f;
                    src.rolloffMode =
                        AudioRolloffMode.Logarithmic;
                    float maxDist = a.SoundMaxDistM > 0f
                        ? a.SoundMaxDistM : 51.2f;
                    float minDist = Math.Max(
                        a.SoundMinDistM, 2.0f);
                    if (minDist > maxDist)
                        minDist = maxDist;
                    src.minDistance = minDist;
                    src.maxDistance = maxDist;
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
}
