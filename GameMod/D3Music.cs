using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Two-track music consumer (Dec 26 2026, Jason decision;
    // OMS sequencer deferred, region table preserved in the
    // sidecar music section, converters/d3_music.py).
    //
    // Dallas aMusicSetRegion(All) selects the ambient track for
    // that D3 region (the region's .omf idle sequence rendered
    // to one looping .ogg staged loose beside the level, L1
    // region 1 = Jason's d3_sp_level01_music01.wav preserved).
    // Engagement crossfades to the level combat track (highest-
    // intensity region sequence): enter after sustained hostile
    // LOS/range or player damage, exit after the peace timer
    // (D3 MUSICREG_PEACE_TIMER semantics, musicapi.cpp) with no
    // engagement -- hysteresis both ways, never a per-frame
    // flap. Comms/VOX playback ducks music gain. Volume follows
    // the stock music volume option. Region + combat state ride
    // the script-state store serialize (save/load).
    //
    // Fail-open: no music section / missing track file = stock
    // mission music stands, logged loud once per track.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelRoomAmbient)]
    public class GameplayManager_StartLevel_D3Music
    {
        static void Postfix()
        {
            try { D3Music.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Music] StartLevel postfix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    internal static class D3Music
    {
        private const string kTag = "[D3Music]";
        // Contract numbers mirror converters/d3_music.py; the
        // sidecar carries them and StartLevel adopts the
        // sidecar values when present (verifier asserts equal).
        internal const float kCrossfadeS = 2.5f;
        internal const float kCombatEnterS = 0.75f;
        internal const float kCombatExitPeaceS = 8.0f;
        internal const float kCommsDuckGain = 0.35f;
        internal const float kAmbientGain = 0.8f;
        internal const float kCombatGain = 0.9f;
        internal const float kEngageRangeM = 45f;
        internal const float kDamageHoldS = 6f;
        // Stock LOS mask (Robot.VisibilityRaycast: Level,
        // Door, Lava; same 67256320 as RobotAi/BarrelBlast).
        // Dec 26 2026 L5/L6/L7 flight: combat never entered
        // (0 COMBAT enter lines all session) -- Engaged()
        // used an unmasked Physics.Linecast from robot
        // centre to player centre, which hits the player /
        // robot colliders and triggers on the segment, so
        // LOS read blocked even in the open.
        internal const int kLosMask = 67256320;

        // Pure hysteresis law (offline-verifier driven): combat
        // enters only after enterS of sustained engagement and
        // exits only after peaceS with none. Returns new state.
        internal static bool NextCombat(bool combat,
            float engagedForS, float peaceForS,
            float enterS, float peaceS)
        {
            if (!combat)
                return engagedForS >= enterS;
            return peaceForS < peaceS;
        }

        // Pure equal-power crossfade gains at t in [0,1].
        internal static void CrossfadeGains(float t,
            out float outGain, out float inGain)
        {
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            double a = t * Math.PI / 2.0;
            outGain = (float)Math.Cos(a);
            inGain = (float)Math.Sin(a);
        }

        // Pure duck law: comms playing scales music gain.
        internal static float DuckedGain(float gain,
            bool commsPlaying, float duckGain)
        {
            return commsPlaying ? gain * duckGain : gain;
        }

        // Pure (verifier): stock opt_volume_music is an int
        // percent 0..100 (MenuManager default 70, slider
        // value/100, UnityAudio.MusicVolume value/100).
        // The old read divided by 10 and clamped to 1, so
        // any setting >=10% played at full gain. Jason's
        // profile is 0 (OFF), which is why the Dec 26
        // crossfades logged gain=0.000 -- his setting, not
        // a dead consumer; ducking did fire in L6/L7.
        internal static float MusicVolumeFromPercent(
            int percent)
        {
            float v = percent / 100f;
            if (v < 0f) v = 0f;
            if (v > 1f) v = 1f;
            return v;
        }

        private static D3Sidecar.MusicRecord s_music;
        private static GameObject s_driver;
        private static AudioSource s_srcA;
        private static AudioSource s_srcB;
        private static AudioSource s_current; // ambient voice
        private static AudioSource s_combatSrc;
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static readonly HashSet<string> s_missingLogged =
            new HashSet<string>();
        private static int s_region = -1;
        private static bool s_combat;
        private static float s_engagedFor;
        private static float s_peaceFor;
        private static float s_lastDamageAt = -999f;
        private static float s_lastShields = -1f;
        private static float s_fadeT = 1f; // 1 = fade complete
        private static string s_fadingTo; // track name or null
        private static bool s_stockSilencedLogged;

        internal static int Region { get { return s_region; } }
        internal static bool Combat { get { return s_combat; } }
        internal static bool Active { get { return s_music != null; } }

        internal static void StartLevel()
        {
            s_music = null;
            s_clips.Clear();
            s_missingLogged.Clear();
            s_region = -1;
            s_combat = false;
            s_engagedFor = 0f;
            s_peaceFor = 0f;
            s_lastShields = -1f;
            s_fadeT = 1f;
            s_fadingTo = null;
            s_stockSilencedLogged = false;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            s_srcA = s_srcB = s_current = s_combatSrc = null;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Music == null ||
                data.Music.Regions.Count == 0 ||
                string.IsNullOrEmpty(data.Music.CombatTrack))
            {
                Debug.Log(kTag + " no bound sidecar music " +
                    "section; stock mission music stands.");
                return;
            }
            s_music = data.Music;
            s_driver = new GameObject("D3MusicDriver");
            s_srcA = MakeSource(s_driver);
            s_srcB = MakeSource(s_driver);
            s_current = s_srcA;
            s_driver.AddComponent<D3MusicDriver>();
            Debug.Log(kTag + " armed " + s_music.Regions.Count +
                " region ambient track(s) + combat " +
                s_music.CombatTrack + " (source region " +
                s_music.CombatSourceRegion + " " +
                s_music.CombatSourceName + ") crossfade=" +
                s_music.CrossfadeS + "s enter=" +
                s_music.CombatEnterS + "s peace=" +
                s_music.CombatExitPeaceS + "s duck=" +
                s_music.CommsDuckGain);
            // Save/load restore may already hold a region in the
            // store before the first tick; the driver syncs.
        }

        private static AudioSource MakeSource(GameObject go)
        {
            AudioSource src = go.AddComponent<AudioSource>();
            src.loop = true;
            src.playOnAwake = false;
            src.spatialBlend = 0f;
            src.volume = 0f;
            return src;
        }

        // Region op consumer (ScriptState physical dispatch).
        internal static bool SetRegion(int region)
        {
            if (s_music == null)
            {
                Debug.Log(kTag + " region " + region +
                    " recorded only (no music section; stock " +
                    "track stands)");
                return false;
            }
            if (region < 0 || region >= s_music.Regions.Count)
            {
                Debug.Log(kTag + " region " + region +
                    " outside music table 0.." +
                    (s_music.Regions.Count - 1) +
                    "; current track stands (fail open)");
                return false;
            }
            bool changed = region != s_region;
            s_region = region;
            if (changed)
                Debug.Log(kTag + " region " + region + " " +
                    s_music.Regions[region].Name + " ambient=" +
                    s_music.Regions[region].AmbientTrack +
                    (s_combat ? " (combat holds)" : ""));
            if (!s_combat)
                CrossfadeTo(
                    s_music.Regions[region].AmbientTrack);
            return true;
        }

        private static AudioClip LoadTrack(string track)
        {
            if (string.IsNullOrEmpty(track))
                return null;
            AudioClip clip;
            if (s_clips.TryGetValue(track, out clip) &&
                clip != null)
                return clip;
            try
            {
                // Loose beside the level first (deploy model,
                // MusicCustom pattern), then zip entry.
                string file = null;
                string ext = null;
                LevelInfo level = GameplayManager.Level;
                if (level != null && level.FilePath != null)
                {
                    string dir = Path.GetDirectoryName(
                        level.FilePath);
                    string stem = Path.GetFileNameWithoutExtension(
                        track);
                    if (level.ZipPath != null)
                    {
                        byte[] bytes = Mission.LoadAddonData(
                            level.ZipPath,
                            Path.Combine(dir, stem), ref ext,
                            new[] { ".ogg", ".wav" });
                        if (bytes != null)
                        {
                            file = Path.GetTempFileName() + ext;
                            File.WriteAllBytes(file, bytes);
                        }
                    }
                    if (file == null)
                        file = Mission.FindAddonFile(
                            Path.Combine(dir, stem), ref ext,
                            new[] { ".ogg", ".wav" });
                }
                if (file != null)
                {
                    WWW www = new WWW("file:///" + file);
                    while (!www.isDone) { }
                    if (string.IsNullOrEmpty(www.error))
                        clip = www.GetAudioClip(true, false);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadTrack " + track +
                    " failed (fail open): " + ex.Message);
            }
            if (clip == null)
            {
                if (s_missingLogged.Add(track))
                    Debug.Log(kTag + " FAIL-OPEN track " + track +
                        " not found loose/in zip; stock/current " +
                        "music stands for this region");
                return null;
            }
            s_clips[track] = clip;
            return clip;
        }

        private static void CrossfadeTo(string track)
        {
            if (s_music == null || track == null)
                return;
            if (s_fadingTo == track)
                return;
            AudioSource target =
                s_current == s_srcA ? s_srcB : s_srcA;
            if (target.clip != null && s_current.clip != null &&
                target.clip.name == s_current.clip.name &&
                s_fadeT >= 1f)
                return;
            AudioClip clip = LoadTrack(track);
            if (clip == null)
                return;
            target.clip = clip;
            target.volume = 0f;
            target.Play();
            s_combatSrc = s_combat ? target : null;
            s_fadingTo = track;
            s_fadeT = 0f;
            SilenceStockMusic();
        }

        private static void SilenceStockMusic()
        {
            // Our two voices own music in D3 levels; stop the
            // stock mission track (outer_01 / L1 recording via
            // UnityAudio) so tracks never stack. Reflection,
            // fail-open, logged once.
            try
            {
                object audio = GameManager.m_audio;
                if (audio == null)
                    return;
                FieldInfo f = audio.GetType().GetField(
                    "m_music_source",
                    BindingFlags.NonPublic |
                    BindingFlags.Instance);
                AudioSource stock = f != null
                    ? f.GetValue(audio) as AudioSource : null;
                if (stock != null && stock.isPlaying)
                {
                    stock.Stop();
                    if (!s_stockSilencedLogged)
                    {
                        s_stockSilencedLogged = true;
                        Debug.Log(kTag + " stock mission " +
                            "music stopped; two-track consumer " +
                            "owns music this level");
                    }
                }
            }
            catch (Exception ex)
            {
                if (!s_stockSilencedLogged)
                {
                    s_stockSilencedLogged = true;
                    Debug.Log(kTag + " stock music silence " +
                        "failed (fail open): " + ex.Message);
                }
            }
        }

        private static float MusicVolume()
        {
            try
            {
                return MusicVolumeFromPercent(
                    MenuManager.opt_volume_music);
            }
            catch (Exception)
            {
                return 0.8f;
            }
        }

        private static bool Engaged()
        {
            // Player damaged recently (shields drop) holds
            // engagement, D3 player_damaged input.
            if (Time.time - s_lastDamageAt <= kDamageHoldS)
                return true;
            // Hostile robot in range with LOS (D3 n_hostiles
            // proxy; guide bot excluded).
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null)
                    return false;
                Vector3 pp = ship.transform.position;
                var robots = RobotManager.m_master_robot_list;
                if (robots == null)
                    return false;
                for (int i = 0; i < robots.Count; i++)
                {
                    Robot r = robots[i];
                    if (r == null || r.m_is_guide_bot ||
                        r.transform == null)
                        continue;
                    Vector3 rp = r.transform.position;
                    float d = Vector3.Distance(rp, pp);
                    float range = Math.Max(kEngageRangeM,
                        r.AI_awaken_dist);
                    if (d > range)
                        continue;
                    if (!Physics.Linecast(rp, pp,
                            kLosMask,
                            QueryTriggerInteraction.Ignore))
                        return true;
                }
            }
            catch (Exception) { }
            return false;
        }

        internal static void Tick(float dt)
        {
            if (s_music == null || s_driver == null)
                return;
            // Save/load + op sync: store region is truth.
            int storeRegion;
            bool storeCombat;
            if (ScriptState.MusicState(out storeRegion,
                    out storeCombat))
            {
                if (storeRegion >= 0 &&
                    storeRegion != s_region)
                    SetRegion(storeRegion);
                // Restored combat state applies once at load:
                // driver peace/engage timers then own it.
                if (s_region >= 0 && storeCombat != s_combat &&
                    s_engagedFor == 0f && s_peaceFor == 0f)
                    ApplyCombat(storeCombat, "save-load restore");
            }
            // Player damage edge.
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship != null && ship.c_player != null)
                {
                    // Shields are Player.m_hitpoints; the
                    // old reflection read a nonexistent
                    // PlayerShip.m_armor, so the damage
                    // hold never fired (Dec 26 slice).
                    float shields =
                        (float)ship.c_player.m_hitpoints;
                    if (s_lastShields >= 0f &&
                        shields < s_lastShields - 0.01f)
                        s_lastDamageAt = Time.time;
                    s_lastShields = shields;
                }
            }
            catch (Exception) { }

            bool engaged = Engaged();
            if (engaged)
            {
                s_engagedFor += dt;
                s_peaceFor = 0f;
            }
            else
            {
                s_peaceFor += dt;
                s_engagedFor = 0f;
            }
            bool want = NextCombat(s_combat, s_engagedFor,
                s_peaceFor, s_music.CombatEnterS,
                s_music.CombatExitPeaceS);
            if (want != s_combat)
                ApplyCombat(want, engaged
                    ? "engagement sustained " +
                      s_engagedFor.ToString("F2") + "s"
                    : "peace timer " +
                      s_peaceFor.ToString("F1") + "s");

            // Crossfade + volume/duck each frame.
            float baseGain = (s_combat ? s_music.CombatGain
                : s_music.AmbientGain) * MusicVolume();
            bool duck = false;
            try { duck = ScriptSounds.CommsPlaying(); }
            catch (Exception) { }
            float gain = DuckedGain(baseGain, duck,
                s_music.CommsDuckGain);
            if (s_fadeT < 1f)
            {
                s_fadeT = Math.Min(1f, s_fadeT +
                    dt / Math.Max(0.1f, s_music.CrossfadeS));
                float og, ig;
                CrossfadeGains(s_fadeT, out og, out ig);
                AudioSource incoming =
                    s_current == s_srcA ? s_srcB : s_srcA;
                s_current.volume = gain * og;
                incoming.volume = gain * ig;
                if (s_fadeT >= 1f)
                {
                    s_current.Stop();
                    s_current = incoming;
                    s_fadingTo = null;
                    Debug.Log(kTag + " crossfade complete -> " +
                        (s_current.clip != null
                            ? s_current.clip.name : "?") +
                        " region=" + s_region + " combat=" +
                        s_combat + " gain=" +
                        gain.ToString("F3") +
                        (duck ? " ducked(comms)" : ""));
                }
            }
            else if (s_current != null && s_current.isPlaying)
            {
                s_current.volume = gain;
            }
            SilenceStockMusic();
        }

        private static void ApplyCombat(bool combat, string why)
        {
            s_combat = combat;
            s_engagedFor = 0f;
            s_peaceFor = 0f;
            try { ScriptState.SetMusicCombat(combat); }
            catch (Exception) { }
            Debug.Log(kTag + (combat
                ? " COMBAT enter (" + why + ") -> " +
                  s_music.CombatTrack
                : " COMBAT exit (" + why + ") -> region " +
                  s_region + " ambient"));
            if (combat)
                CrossfadeTo(s_music.CombatTrack);
            else if (s_region >= 0 &&
                     s_region < s_music.Regions.Count)
                CrossfadeTo(
                    s_music.Regions[s_region].AmbientTrack);
        }
    }

    public class D3MusicDriver : MonoBehaviour
    {
        private void Update()
        {
            try { D3Music.Tick(Time.deltaTime); }
            catch (Exception ex)
            {
                Debug.Log("[D3Music] tick failed: " +
                    ex.ToString());
            }
        }
    }
}
