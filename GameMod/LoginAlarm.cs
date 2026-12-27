using HarmonyLib;
using Overload;
using System;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // Login alarm (Dec 3, 2026): D3 Level 1's red-alert sequence at the
    // Primary Login Switch (room 87) -- Script 004 in level1.cpp:
    //   aObjSetLightingDist(handles 19-32, 70.0f)   (rotators on, 70 m)
    //   aSoundPlayObject(AmbSirenBRedAcrop, each rotator, 1.0f)
    //   aSoundPlaySteaming("VoxL01EndLevel.osf", 0.75f)
    // The trigger box + comms + timer chain + matcen activation are already
    // in the live .sp and flight-proven; this job adds only the alarm's
    // visible/audible core on top of the same login event. The EndSquids
    // (G3) are a separate converter job and are NOT touched here.
    //
    // D3 facts (all measured from D3's own data, see the report):
    // - Siren: table.gam sound page AmbSirenBRedAcrop, flags 0x85 =
    //   SPF_LOOPED + SPF_OBJ_UPDATE + SPF_LISTENER_UPDATE, loop 0..22144
    //   (the whole 1.004 s clip), max_distance 150.0, import_volume 0.2.
    //   It LOOPS on every rotator until the level ends; the script never
    //   stops it. The 1 s clip is one whoop (loud 0-0.35 s, decay tail);
    //   looping it is what D3 does.
    // - Voiceover: VoxL01EndLevel.osf from d3voice1.hog, ACM 22050 Hz
    //   mono, 15.04 s of speech with a 1.2 s phrase pause at 4.35-5.57 s.
    //   Played ONCE, streaming (non-positional), 0.75 volume.
    // - Positions are 1:1 between D3 and Overload (the .sp carries D3
    //   positions unscaled; the 0.20 scale is model geometry only), so
    //   the table's max_distance 150.0 is 150 m here. The nearest
    //   rotators (E/F) sit 28.3 m from the switch, so all 14 sirens are
    //   audible at login.
    //
    // Route: DLL hook (not a new .sp sound-script type). The converter has
    // no "play sound on trigger" script type, and a .sp change would need
    // a reconvert + .sp deploy colliding with the staged Job C / EndSquids
    // .sp work. The DLL already detects the login event (the same
    // TriggerBase.OnTrigger prefix + console proximity gate as
    // DataClawMotion), so the alarm rides that hook. Sounds are shipped
    // as .wav files next to GameMod.dll and loaded with the proven
    // MusicCustom WWW file:// pattern.
    //
    // Universalization Phase 2b-2 (Dec 11, 2026): the alarm console
    // position and the two .wav file names are sidecar data now (the
    // alarm record + its resolved consoles[] record), replacing the
    // hardcoded Primary position (duplicated in DataClawMotion) and
    // file-name constants this file used to carry. No bound sidecar,
    // or a sidecar with alarm: null, = no login alarm on that level
    // (the loader logs a refusal loudly; there is no literal
    // fallback). RotatingLights reads LoginAlarmState.LoginLevel /
    // AlarmOn exactly as before -- its gate inherits this resolution.
    //
    // Fail-open throughout: if the clips fail to load, the lights still
    // work and the log says so; the level never depends on this patch.
    public static class LoginAlarmState
    {
        // Gate/search radii are generic tuning (class (a)); the alarm
        // console position itself is sidecar data (Phase 2b-2). The
        // other consoles are ~78 m away, so a 5 m gate is unambiguous.
        internal const float kPrimaryGateRadius = 5.0f;
        internal const float kSearchRadius = 2.0f;

        internal static bool AlarmOn { get; private set; }

        // Resolved sidecar for this level (null until resolved, and
        // null for good when the sidecar is absent/refused or the
        // level carries no alarm record).
        internal static D3Sidecar.SidecarData Data { get; private set; }

        private static bool s_loginLevel;
        private static bool s_resolved;
        private static int s_resolveAttempts;
        private static int s_nextResolveRetryMs;

        // Is this the login level (a bound sidecar with an alarm
        // record whose console carrier is present)? RotatingLights
        // reads this every frame, so resolution is cached; while
        // unresolved the getter retries at most once a second. The
        // retry exists because StartLevel may run before the loader
        // can see level geometry (its transient "geometry not
        // ready" outcome): a one-shot resolution there could
        // silently disable the alarm for the whole level. A refused
        // sidecar is cached by the loader, so retries are cheap and
        // log nothing; after a bounded number of attempts the alarm
        // is declared off for the level, loudly, once.
        internal static bool LoginLevel
        {
            get
            {
                if (!s_resolved)
                    TryResolve(false);
                return s_loginLevel;
            }
            set { s_loginLevel = value; }
        }

        // Monotonic millisecond clock for the retry throttle.
        // Environment.TickCount, not Time.time: the LoginLevel
        // getter must not depend on Unity main-thread state.
        private static int NowMs()
        {
            return Environment.TickCount;
        }

        // Resolve the sidecar + alarm for this level: load the
        // clips named by the alarm record, detect the login level,
        // restore a post-login save. Idempotent once resolved.
        internal static void TryResolve(bool force)
        {
            if (s_resolved)
                return;
            if (!force && (int)(NowMs() - s_nextResolveRetryMs) < 0)
                return;
            s_resolveAttempts++;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
            {
                if (s_resolveAttempts >= 60)
                {
                    s_resolved = true;
                    s_loginLevel = false;
                    Debug.Log("[LoginAlarm] no bound sidecar after " +
                        s_resolveAttempts + " attempts; login alarm " +
                        "OFF for this level (see [D3Sidecar] refusal).");
                }
                else
                {
                    s_nextResolveRetryMs = NowMs() + 1000;
                }
                return;
            }
            s_resolved = true;
            Data = data;
            if (data.Alarm == null)
            {
                s_loginLevel = false;
                Debug.Log("[LoginAlarm] sidecar for " + data.LevelTag +
                    " has no alarm record; login alarm OFF.");
                return;
            }
            LoginAlarmAudio.LoadClips(data.Alarm);
            s_loginLevel = IsLoginLevel(data);
            if (s_loginLevel)
                RestoreIfAlreadyTriggered(data);
            Debug.Log("[LoginAlarm] resolved: loginLevel=" + s_loginLevel +
                " alarmOn=" + AlarmOn +
                " alarmConsole=" + (data.Alarm.Console.Name ??
                    data.Alarm.Console.Role) +
                " siren=" + (LoginAlarmAudio.SirenClip != null) +
                " voice=" + (LoginAlarmAudio.VoiceClip != null));
        }

        // Alarm-console gate from sidecar data alone (no game
        // state), so the offline verifier can drive the exact
        // shipped gate: true iff a bound sidecar carries an alarm
        // record and pos sits within the gate radius of its
        // resolved console. Null data / alarm: null = feature off.
        internal static bool IsAlarmConsole(
            D3Sidecar.SidecarData data, Vector3 pos)
        {
            if (data == null || data.Alarm == null)
                return false;
            return Vector3.Distance(pos, data.Alarm.Console.Pos) <=
                kPrimaryGateRadius;
        }

        // 2 s pulse cycle (OLF_PULSE, time_interval 1.0 s): 0 -> 1 over
        // 1 s, 1 -> 0 over the next 1 s. t = seconds since the alarm
        // fired (or since level start for ungated fixtures).
        internal static float PulseTriangle(float t)
        {
            float phase = (t % 2.0f) / 2.0f;
            return phase < 0.5f ? phase * 2.0f : 2.0f - phase * 2.0f;
        }

        internal static void SetAlarm()
        {
            if (AlarmOn)
                return;
            AlarmOn = true;
            Debug.Log("[LoginAlarm] login alarm ON");
        }

        internal static void ResetForLevel()
        {
            AlarmOn = false;
            s_loginLevel = false;
            s_resolved = false;
            s_resolveAttempts = 0;
            s_nextResolveRetryMs = 0;
            Data = null;
        }

        // Is this the login level? A bound sidecar with an alarm
        // record whose console carrier is present in the scene.
        // Other levels' rotators use the D3 generic light (red,
        // 70 m, pulsing) from level start.
        internal static bool IsLoginLevel(D3Sidecar.SidecarData data)
        {
            if (data == null || data.Alarm == null)
                return false;
            try
            {
                Transform[] all = UnityEngine.Object.FindObjectsOfType<Transform>();
                foreach (Transform t in all)
                {
                    if (t == null || t.name != "moving_sm1" || t.parent == null)
                        continue;
                    if (IsAlarmConsole(data, t.parent.position))
                        return true;
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[LoginAlarm] IsLoginLevel failed: " + ex.ToString());
            }
            return false;
        }

        // Save/load restore: if the login trigger already fired (the
        // player saved after login and reloaded), the alarm must come
        // back on -- the trigger box will never re-fire (m_has_triggered
        // persists). Lights + siren restore; the voiceover does NOT
        // replay (it was a one-time line). The RotatingLight components
        // pick the state up in Update, so postfix order does not matter.
        internal static void RestoreIfAlreadyTriggered(
            D3Sidecar.SidecarData data)
        {
            if (data == null || data.Alarm == null || !s_loginLevel ||
                AlarmOn)
                return;
            try
            {
                FieldInfo f = AccessTools.Field(typeof(TriggerBase), "m_has_triggered");
                if (f == null)
                {
                    Debug.Log("[LoginAlarm] restore: m_has_triggered field not found");
                    return;
                }
                TriggerBase[] boxes = UnityEngine.Object.FindObjectsOfType<TriggerBase>();
                foreach (TriggerBase tb in boxes)
                {
                    if (tb == null || tb.transform == null)
                        continue;
                    if (Vector3.Distance(tb.transform.position,
                            data.Alarm.Console.Pos) > kSearchRadius)
                        continue;
                    bool fired = false;
                    try { fired = (bool)f.GetValue(tb); }
                    catch { continue; }
                    if (fired)
                    {
                        Debug.Log("[LoginAlarm] restore: login trigger already fired (save/load) at " + tb.transform.position);
                        SetAlarm();
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[LoginAlarm] restore failed: " + ex.ToString());
            }
        }
    }

    // The alarm sounds. Clips are loaded once per level load from the
    // .wav files named by the sidecar alarm record, shipped next to
    // GameMod.dll (see LoginAlarmAudio.LoadClips).
    public static class LoginAlarmAudio
    {
        internal const float kSirenVolume = 1.0f;
        internal const float kVoiceVolume = 0.75f;
        internal const float kSirenMaxDistance = 150.0f;

        internal static AudioClip SirenClip { get; private set; }
        internal static AudioClip VoiceClip { get; private set; }
        private static bool s_voicePlayed;

        internal static void ResetForLevel()
        {
            SirenClip = null;
            VoiceClip = null;
            s_voicePlayed = false;
        }

        internal static void LoadClips(D3Sidecar.AlarmRecord alarm)
        {
            try
            {
                if (alarm == null)
                    return;
                string dir = ResolveSoundDir(alarm.SirenFile);
                if (string.IsNullOrEmpty(dir))
                {
                    Debug.Log("[LoginAlarm] audio: cannot resolve sound directory; sounds disabled.");
                    return;
                }
                SirenClip = LoadClip(Path.Combine(dir, alarm.SirenFile), true);
                VoiceClip = LoadClip(Path.Combine(dir, alarm.VoiceFile), false);
                Debug.Log("[LoginAlarm] audio: siren=" + (SirenClip != null ? SirenClip.length + "s" : "MISSING")
                    + " voice=" + (VoiceClip != null ? VoiceClip.length + "s" : "MISSING")
                    + " dir=" + dir);
            }
            catch (Exception ex)
            {
                Debug.Log("[LoginAlarm] audio load failed: " + ex.ToString());
            }
        }

        // Where the .wav files live: next to GameMod.dll. Primary path is
        // the assembly's own directory; fallback scans the install dir
        // for an olmod-* folder holding the siren (covers load-from-bytes).
        private static string ResolveSoundDir(string sirenFile)
        {
            try
            {
                string dir = null;
                try { dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); }
                catch { }
                if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, sirenFile)))
                    return dir;
                string installDir = null;
                try { installDir = Path.GetDirectoryName(Application.dataPath); }
                catch { }
                if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
                {
                    foreach (string sub in Directory.GetDirectories(installDir, "olmod-*"))
                    {
                        if (File.Exists(Path.Combine(sub, sirenFile)))
                            return sub;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[LoginAlarm] ResolveSoundDir failed: " + ex.ToString());
            }
            return null;
        }

        // The MusicCustom WWW file:// pattern (proven in this game): load
        // a .wav/.ogg from disk. threeD=true for the positional siren,
        // false for the 2D voiceover.
        private static AudioClip LoadClip(string path, bool threeD)
        {
            try
            {
                if (!File.Exists(path))
                {
                    Debug.Log("[LoginAlarm] audio file missing: " + path);
                    return null;
                }
                WWW www = new WWW("file:///" + path);
                while (!www.isDone) { }
                if (!string.IsNullOrEmpty(www.error))
                {
                    Debug.Log("[LoginAlarm] audio load error " + path + ": " + www.error);
                    return null;
                }
                AudioClip clip = www.GetAudioClip(threeD, false);
                // Dec22 comms-audio: same interleaved-mono
                // rate correction as ScriptSounds (VOX voice
                // chipmunk); mono siren passes through.
                if (clip != null)
                    clip = ScriptSounds.CorrectClip(clip,
                        Path.GetFileNameWithoutExtension(path));
                if (clip == null)
                    Debug.Log("[LoginAlarm] audio: GetAudioClip returned null for " + path);
                return clip;
            }
            catch (Exception ex)
            {
                Debug.Log("[LoginAlarm] audio load failed " + path + ": " + ex.ToString());
                return null;
            }
        }

        // Looping siren on one rotator carrier (D3: aSoundPlayObject on
        // each of the 14 rotators, SPF_LOOPED). Created once per carrier;
        // the RotatingLight component calls this when the alarm fires.
        internal static void StartSirenOn(GameObject carrier)
        {
            try
            {
                if (carrier == null || SirenClip == null)
                    return;
                if (carrier.transform.Find("login_alarm_siren") != null)
                    return;
                GameObject go = new GameObject("login_alarm_siren");
                go.transform.SetParent(carrier.transform, false);
                go.transform.localPosition = Vector3.zero;
                AudioSource src = go.AddComponent<AudioSource>();
                src.clip = SirenClip;
                src.loop = true;
                src.volume = kSirenVolume;
                // D3 linear falloff (slice 4; was Unity
                // logarithmic default).
                D3AudioFalloff.Configure(src, 0f,
                                         kSirenMaxDistance);
                src.dopplerLevel = 0f; // SPF_FIXED_FREQ: no doppler shift
                src.Play();
                Debug.Log("[LoginAlarm] siren started on rotator at " + carrier.transform.position);
            }
            catch (Exception ex)
            {
                Debug.Log("[LoginAlarm] siren start failed: " + ex.ToString());
            }
        }

        // One-time streaming voiceover (D3: aSoundPlaySteaming, 0.75 vol).
        // Non-positional; plays once per level load, never on restore.
        internal static void PlayVoiceover()
        {
            try
            {
                if (s_voicePlayed || VoiceClip == null)
                    return;
                s_voicePlayed = true;
                GameObject go = new GameObject("login_alarm_voice");
                AudioSource src = go.AddComponent<AudioSource>();
                src.clip = VoiceClip;
                src.loop = false;
                src.volume = kVoiceVolume;
                src.spatialBlend = 0f;
                src.Play();
                Debug.Log("[LoginAlarm] voiceover playing (" + VoiceClip.length + "s)");
            }
            catch (Exception ex)
            {
                Debug.Log("[LoginAlarm] voiceover failed: " + ex.ToString());
            }
        }
    }

    // Login-event detection: the SAME TriggerBase.OnTrigger prefix +
    // Primary-console proximity gate as DataClawMotion (the .sp wires
    // TRIGGER:BOX -> the console's scripts; the alarm has no trigger of
    // its own). The two Primary trigger boxes fire on the same touch.
    [HarmonyPatch(typeof(TriggerBase), "OnTrigger")]
    public class TriggerBase_OnTrigger_LoginAlarm
    {
        static void Prefix(TriggerBase __instance, Collider other, bool ___m_has_triggered)
        {
            try { PrefixInner(__instance, other, ___m_has_triggered); }
            catch (Exception ex)
            {
                Debug.Log("[LoginAlarm] prefix failed: " + ex.ToString());
            }
        }

        static void PrefixInner(TriggerBase __instance, Collider other, bool hasTriggered)
        {
            if (__instance == null || other == null)
                return;
            // Replicate TriggerBase.OnTrigger's fire condition (same as
            // ConsoleMotion/DataClawMotion): a one-time trigger that
            // already fired, or a weapon hitting a touch-only box, must
            // not fire the alarm.
            if ((__instance.m_one_time && hasTriggered) ||
                (other.gameObject.layer == 12 && !__instance.m_player_weapons))
                return;
            if (LoginAlarmState.AlarmOn)
                return;
            Transform consoleCarrier = FindConsoleCarrier(__instance.transform.position);
            if (consoleCarrier == null)
                return;
            // Resolve the sidecar if StartLevel ran before the loader
            // could (geometry transient); a console touch is rare, so
            // force the attempt. No bound sidecar / no alarm record
            // = feature off (refusal already logged loudly).
            LoginAlarmState.TryResolve(true);
            // SCOPE GATE: only the alarm record's console starts the
            // alarm.
            if (!LoginAlarmState.IsAlarmConsole(LoginAlarmState.Data,
                    consoleCarrier.position))
                return;
            LoginAlarmState.SetAlarm();
            LoginAlarmAudio.PlayVoiceover();
            Debug.Log("[LoginAlarm] login switch fired at " + __instance.transform.position + " (console at " + consoleCarrier.position + ")");
        }

        static Transform FindConsoleCarrier(Vector3 triggerPos)
        {
            // Same as ConsoleMotion/DataClawMotion: the console carriers
            // are the parents of the distinctive moving_sm1 children
            // (Tier 2 poc). Runs once per Primary touch, so no cache.
            Transform[] all = UnityEngine.Object.FindObjectsOfType<Transform>();
            Transform best = null;
            float bestDist = LoginAlarmState.kSearchRadius;
            foreach (Transform t in all)
            {
                if (t == null || t.name != "moving_sm1" || t.parent == null)
                    continue;
                Transform carrier = t.parent;
                float d = Vector3.Distance(triggerPos, carrier.position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = carrier;
                }
            }
            return best;
        }
    }

    // Per-level setup: reset the alarm state and resolve the sidecar
    // alarm (loads the clips, detects the login level, restores a
    // post-login save). Runs on every level load (the static state
    // must not leak from one level to the next). If the loader cannot
    // resolve yet (geometry transient), LoginLevel's getter and the
    // trigger prefix retry -- see LoginAlarmState.TryResolve.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelLoginAlarm)]
    public class GameplayManager_StartLevel_LoginAlarm
    {
        static void Postfix()
        {
            try
            {
                LoginAlarmState.ResetForLevel();
                LoginAlarmAudio.ResetForLevel();
                LoginAlarmState.TryResolve(true);
                Debug.Log("[LoginAlarm] StartLevel: loginLevel=" + LoginAlarmState.LoginLevel
                    + " alarmOn=" + LoginAlarmState.AlarmOn
                    + " siren=" + (LoginAlarmAudio.SirenClip != null)
                    + " voice=" + (LoginAlarmAudio.VoiceClip != null));
            }
            catch (Exception ex)
            {
                Debug.Log("[LoginAlarm] StartLevel postfix failed: " + ex.ToString());
            }
        }
    }
}
