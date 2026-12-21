using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Terrain weather bands + room reverb consumer
    // (Dec 21 2026 sounds class).
    //
    // Terrain bands: TSND chunk records (sidecar
    // terrain_sounds[]; L3/L11/L15 rain/wind). D3 semantics
    // (GameLoop.cpp UpdateTerrainSound): each band is a 2D
    // loop whose volume is linear in player altitude
    // alt = pos.y / TERRAIN_HEIGHT_INCREMENT (clamped
    // 0..255, zero outside [low_alt, high_alt]), faded
    // in/out over 1 s on inside/outside transitions. The
    // sidecar carries alt_step_m (350/255 D3 units x 0.20);
    // alt here is player Y / alt_step_m.
    //
    // Outside approximation, named: D3 OBJECT_OUTSIDE is
    // room/portal membership; here outside = inside
    // terrain_bounds AND (no reverb room AABB contains the
    // player, or the containing preset is an outdoor preset:
    // MOUNTAINS/QUARRY/ARENA/FOREST/CITY/PLAIN/ALLEY).
    //
    // Room reverb: ROOM record preset byte (sidecar
    // room_reverb[]; hlsoundlib.h ENVAUD_PRESET_* 1..25).
    // One AudioReverbZone follows the player with the
    // smallest containing room's preset (room_ambient AABB
    // membership approximation); preset mapped by NAME to
    // Unity AudioReverbPreset (same EAX names, offset by
    // Generic). No containing room = Off.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelTerrainReverb)]
    public class GameplayManager_StartLevel_TerrainReverb
    {
        static void Postfix()
        {
            try { TerrainReverb.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[TerrainReverb] StartLevel postfix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    internal static class TerrainReverb
    {
        private const string kTag = "[TerrainReverb]";
        private const float kFadeSeconds = 1.0f;

        // Pure band volume law (offline-verifier driven),
        // GameLoop.cpp UpdateTerrainSound exactly.
        internal static float BandVolume(int lowAlt, int highAlt,
            float lowVolume, float highVolume, float alt)
        {
            if (highAlt <= lowAlt)
                return 0f;
            if (alt < lowAlt || alt > highAlt)
                return 0f;
            return lowVolume + (highVolume - lowVolume) *
                (alt - lowAlt) / (highAlt - lowAlt);
        }

        // Pure preset name map (offline-verifier driven):
        // D3 ENVAUD_PRESET name -> Unity AudioReverbPreset.
        internal static AudioReverbPreset PresetFor(string name)
        {
            switch (name)
            {
                case "PADDEDCELL":
                    return AudioReverbPreset.PaddedCell;
                case "ROOM": return AudioReverbPreset.Room;
                case "BATHROOM":
                    return AudioReverbPreset.Bathroom;
                case "LIVINGROOM":
                    return AudioReverbPreset.Livingroom;
                case "STONEROOM":
                    return AudioReverbPreset.Stoneroom;
                case "AUDITORIUM":
                    return AudioReverbPreset.Auditorium;
                case "CONCERTHALL":
                    return AudioReverbPreset.Concerthall;
                case "CAVE": return AudioReverbPreset.Cave;
                case "ARENA": return AudioReverbPreset.Arena;
                case "HANGAR": return AudioReverbPreset.Hangar;
                case "CARPETEDHALLWAY":
                    return AudioReverbPreset.CarpetedHallway;
                case "HALLWAY":
                    return AudioReverbPreset.Hallway;
                case "STONECORRIDOR":
                    return AudioReverbPreset.StoneCorridor;
                case "ALLEY": return AudioReverbPreset.Alley;
                case "FOREST": return AudioReverbPreset.Forest;
                case "CITY": return AudioReverbPreset.City;
                case "MOUNTAINS":
                    return AudioReverbPreset.Mountains;
                case "QUARRY": return AudioReverbPreset.Quarry;
                case "PLAIN": return AudioReverbPreset.Plain;
                case "PARKINGLOT":
                    return AudioReverbPreset.ParkingLot;
                case "SEWERPIPE":
                    return AudioReverbPreset.SewerPipe;
                case "UNDERWATER":
                    return AudioReverbPreset.Underwater;
                case "DRUGGED":
                    return AudioReverbPreset.Drugged;
                case "DIZZY": return AudioReverbPreset.Dizzy;
                case "PSYCHOTIC":
                    return AudioReverbPreset.Psychotic;
                default: return AudioReverbPreset.Off;
            }
        }

        internal static bool IsOutdoorPreset(string name)
        {
            return name == "MOUNTAINS" || name == "QUARRY" ||
                name == "ARENA" || name == "FOREST" ||
                name == "CITY" || name == "PLAIN" ||
                name == "ALLEY";
        }

        private class BandVoice
        {
            public D3Sidecar.TerrainSoundRecord Record;
            public AudioSource Source;
        }

        private static readonly List<BandVoice> s_bands =
            new List<BandVoice>();
        private static List<D3Sidecar.RoomReverbRecord> s_rooms =
            new List<D3Sidecar.RoomReverbRecord>();
        private static GameObject s_driver;
        private static AudioReverbZone s_zone;
        private static float s_fade;
        private static string s_lastPreset = "";

        internal static void StartLevel()
        {
            s_bands.Clear();
            s_rooms = new List<D3Sidecar.RoomReverbRecord>();
            s_fade = 0f;
            s_lastPreset = "";
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
                s_zone = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null ||
                (data.TerrainSounds.Count == 0 &&
                 data.RoomReverb.Count == 0))
            {
                Debug.Log(kTag + " no bound sidecar " +
                    "terrain_sounds/room_reverb; OFF.");
                return;
            }
            s_rooms = data.RoomReverb;
            s_driver = new GameObject("TerrainReverbDriver");
            foreach (D3Sidecar.TerrainSoundRecord rec in
                     data.TerrainSounds)
            {
                if (!rec.ConsumerActive)
                    continue;
                AudioClip clip = LoadClip(rec.Clip);
                if (clip == null)
                {
                    Debug.Log(kTag + " band clip " + rec.Clip +
                        " not in bundle; band skipped " +
                        "(fail open).");
                    continue;
                }
                AudioSource src =
                    s_driver.AddComponent<AudioSource>();
                src.clip = clip;
                src.loop = true;
                src.spatialBlend = 0.0f;
                src.volume = 0f;
                src.playOnAwake = false;
                src.Play();
                s_bands.Add(new BandVoice
                {
                    Record = rec, Source = src,
                });
            }
            if (s_rooms.Count > 0)
            {
                s_zone = s_driver.AddComponent<AudioReverbZone>();
                s_zone.minDistance = 50f;
                s_zone.maxDistance = 60f;
                s_zone.reverbPreset = AudioReverbPreset.Off;
            }
            s_driver.AddComponent<TerrainReverbDriver>();
            Debug.Log(kTag + " " + s_bands.Count + "/" +
                data.TerrainSounds.Count +
                " terrain band(s) playing, " + s_rooms.Count +
                " reverb room(s).");
        }

        private static AudioClip LoadClip(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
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
                Debug.Log(kTag + " LoadClip " + name +
                    " failed (fail open): " + ex.Message);
            }
            return null;
        }

        // Smallest containing reverb room (room_ambient
        // membership approximation), or null.
        private static D3Sidecar.RoomReverbRecord RoomAt(
            Vector3 pos)
        {
            D3Sidecar.RoomReverbRecord best = null;
            float bestVolume = float.MaxValue;
            foreach (D3Sidecar.RoomReverbRecord rec in s_rooms)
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

        // Shared outside test (Dec 21 2026 L3 completion):
        // D3 qObjOnTerrain is ROOMNUM_OUTSIDE membership;
        // the Overload approximation is inside the D3
        // terrain bounds and not inside an indoor reverb
        // room AABB (outdoor-preset rooms count as outside).
        internal static bool IsOutside(Vector3 pos)
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || !data.IsInsideTerrainBounds(pos))
                return false;
            D3Sidecar.RoomReverbRecord best = null;
            float bestVolume = float.MaxValue;
            foreach (D3Sidecar.RoomReverbRecord rec in
                     data.RoomReverb)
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
            return best == null || IsOutdoorPreset(best.Preset);
        }

        internal static void Tick(float dt)
        {
            try
            {
                PlayerShip ship = GameManager.m_player_ship;
                if (ship == null)
                    return;
                Vector3 pos = ship.transform.position;
                D3Sidecar.RoomReverbRecord room = RoomAt(pos);
                string preset = room != null ? room.Preset : "";
                if (s_zone != null)
                {
                    s_driver.transform.position = pos;
                    if (preset != s_lastPreset)
                    {
                        s_lastPreset = preset;
                        s_zone.reverbPreset = PresetFor(preset);
                        Debug.Log(kTag + " reverb preset " +
                            (preset == "" ? "OFF" : preset) +
                            (room != null
                                ? " (room " + room.Room + " " +
                                  room.RoomName + ")"
                                : "") + ".");
                    }
                }
                if (s_bands.Count == 0)
                    return;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                bool outside = data != null &&
                    data.IsInsideTerrainBounds(pos) &&
                    (room == null || IsOutdoorPreset(preset));
                if (outside)
                    s_fade = Math.Min(1f,
                        s_fade + dt / kFadeSeconds);
                else
                    s_fade = Math.Max(0f,
                        s_fade - dt / kFadeSeconds);
                foreach (BandVoice band in s_bands)
                {
                    float step = band.Record.AltStepM > 0f
                        ? band.Record.AltStepM : 0.2745f;
                    float alt = pos.y / step;
                    if (alt > 255f) alt = 255f;
                    if (alt < 0f) alt = 0f;
                    band.Source.volume = BandVolume(
                        band.Record.LowAlt, band.Record.HighAlt,
                        band.Record.LowVolume,
                        band.Record.HighVolume, alt) * s_fade;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Tick failed (fail open): " +
                    ex.Message);
            }
        }
    }

    public class TerrainReverbDriver : MonoBehaviour
    {
        private float m_timer;

        private void Update()
        {
            m_timer += Time.deltaTime;
            if (m_timer < 0.1f)
                return;
            float dt = m_timer;
            m_timer = 0f;
            TerrainReverb.Tick(dt);
        }
    }
}
