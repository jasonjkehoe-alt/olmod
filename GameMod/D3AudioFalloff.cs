using System;
using UnityEngine;

namespace GameMod
{
    // D3 audio falloff (Dec 26 2026 engine-fix
    // slice 4, ranked modifier #5). D3 truth
    // (sndlib/sdlsound.cpp PlaySound3d/AdjustSound):
    // positional gain is LINEAR between the sound
    // page's min and max distance --
    // vol x= 1 - (dist-min)/(max-min), full inside
    // min, zero at and beyond max. Unity's default
    // AudioSource rolloff is logarithmic
    // (gain = min/dist), and every own-source D3
    // consumer that carried exact page min/max
    // distances still set Logarithmic, so delivered
    // gain was neither D3 nor stock: at the census
    // page (min 2 m, max 51.2 m) 10 m delivered
    // 0.20 against D3 0.84 (-12 dB), 25 m 0.08
    // against 0.53. BotMelee and BotKeyframeDriver
    // already used Linear -- the D3 law exactly --
    // proving the class fix is a curve swap on the
    // sources whose distances are already D3 data,
    // not new data.
    //
    // Swapped here: DoorBotSounds own sources (door
    // open/close, bot ambient/flee/turret/see),
    // ScriptSounds positional voices, D3DeathExplosion
    // default explode, LoginAlarm siren. The 2 m min
    // floor those consumers carried existed only
    // because logarithmic rolloff is inaudible at
    // arm's length with a small min; under the linear
    // law the page min stands exact (census median
    // 2.0 m, many pages 0.4-1.0 m).
    //
    // NOT swapped, named earmarks: stock UnityAudio
    // pool cues (bot see/attack/death cue swaps,
    // weapon and stock SFX) keep stock volume and
    // the 250 m SP maxDistance -- folding the page
    // distance/volume into cue swaps is unbuilt, and
    // a linear curve to 250 m would overshoot D3
    // (zero beyond page max, median 51.2 m) far more
    // than the log curve undershoots it. Delivered
    // loudness vs D3 (import volume, cue volume
    // tables, clip levels) remains UNKNOWN -- this
    // slice fixes the gain LAW where distances are
    // D3 data; it does not fudge a volume to match.
    // Music and voice are 2D (spatialBlend 0) and
    // untouched: the control pair.
    internal static class D3AudioFalloff
    {
        // D3 linear gain law. Pure.
        internal static float LinearGain(float distM,
            float minDistM, float maxDistM)
        {
            if (maxDistM <= minDistM)
                return distM < maxDistM ? 1f : 0f;
            if (distM <= minDistM)
                return 1f;
            if (distM >= maxDistM)
                return 0f;
            return 1f - (distM - minDistM) /
                   (maxDistM - minDistM);
        }

        // Unity logarithmic gain oracle. Pure;
        // verifier/bad-control arithmetic.
        internal static float LogGain(float distM,
            float minDistM, float maxDistM)
        {
            if (distM <= minDistM)
                return 1f;
            if (distM >= maxDistM)
                return 0f;
            return minDistM / distM;
        }

        // Page min distance exact under the linear
        // law (no 2 m floor), capped at page max.
        // Pure.
        internal static float SourceMinDistM(
            float minDistM, float maxDistM)
        {
            float min = minDistM < 0f ? 0f : minDistM;
            if (maxDistM > 0f && min > maxDistM)
                min = maxDistM;
            return min;
        }

        // Swap decision. Pure: positional D3-data
        // sources only; 2D music/voice/HUD never.
        internal static bool ShouldSwap(
            float spatialBlend, bool hasPageDistances)
        {
            return spatialBlend > 0f && hasPageDistances;
        }

        // Configure one own positional source with
        // the D3 law and exact page distances.
        internal static void Configure(AudioSource src,
            float minDistM, float maxDistM)
        {
            if (src == null)
                return;
            src.spatialBlend = 1.0f;
            src.rolloffMode = AudioRolloffMode.Linear;
            src.minDistance = SourceMinDistM(minDistM,
                                             maxDistM);
            src.maxDistance = maxDistM > src.minDistance
                ? maxDistM : src.minDistance + 1.0f;
        }
    }
}
