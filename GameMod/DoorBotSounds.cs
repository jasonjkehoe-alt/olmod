// DoorBotSounds.cs -- D3 door + bot sounds (Wave 2B, Dec 13, 2026).
//
// Jason go Dec 13: door sounds/seethrough/HP were unparsed and bot
// alert/angry/death sounds were stock with no consumer (unused-data
// audit). The converter now parses the full door page (flags,
// hit_points, open/close sound names) and the generic-page obj/AI
// sound slots, and emits per-record sounds on doors[] /
// circular_doors[] / pits[] / robots[] (docs/sidecar-contract.md
// section 4). This consumer plays them, general and sidecar-driven:
// clip names, distances and volumes all come from the sidecar
// sound-page records, never from literals here.
//
// Slot semantics are the D3 source enums: obj ambient (looping
// engine, StartObjectSounds) / explode (PlayObjectExplosionSound,
// empty = DefaultRobotExplode1/2 at 50/50); AI attack / see / flee
// / angry / turret. Angry is empty on all 786 generics and has no
// stock hook distinct from attack, so it stays census-only in the
// sidecar (consumer_active false, enforced at parse).
//
// Consumers:
//   - Native doors: Harmony prefix on DoorAnimating.PlayOpenSound /
//     PlayCloseSound (reflection-verified public on the real
//     Assembly-CSharp 1.1.1886.0). The door is matched to a doors[]
//     record by position (nearest active record; a different-type
//     record nearly as near is ambiguous and fails open to stock).
//     Played on an own positional AudioSource with the sound page's
//     min/max distance and import volume; stock cue suppressed only
//     when the D3 clip actually plays. Locked-door sound stays stock
//     (the D3 door page has no lock sound).
//   - Trapdoor pits / circular doors: TrapdoorMotion /
//     CircularDoorController call PlayDoorRecordSound on their
//     cycle/state transitions with the record matched at build.
//   - Bot see -> MaybePlayAlertSound cue swap; bot attack ->
//     MaybePlayAngrySound cue swap. The swap installs the D3 clip
//     into every SoundEffect slot the robot's cue reads (BotWeapons
//     SwapCue pattern; m_sound_effects is indexed by SoundEffect,
//     not SFXCue ordinal) for the duration of the stock call, so
//     stock timers/cooldowns/super-bot 2D behaviour are preserved
//     exactly and restored in a finalizer. Import volume and page
//     distances are NOT folded into cue swaps (stock cue volume /
//     distance stands) -- named earmark, flight judges.
//   - Bot death: StartExploding (private, reflection-verified) and
//     ExplodeNow bracketed with the death-cue swap (nested call
//     pushes a no-op marker, never restores early). Explode slot if
//     authored, else the D3 default pair at random. The dying loop
//     (m_sound_death_loop) and the heavy-hit death grunt in
//     ApplyDamage stay stock: the D3 explode sound is a one-shot.
//   - Bot ambient: looping AudioSource child on the latched robot,
//     page distances (min floored at 2 m, Wave 1B convention),
//     import volume, distance-gated by the ticker so a level of
//     bots does not mix dozens of inaudible loops.
//   - Bot flee: ticker polls AI_mode; transition into RUNAWAY /
//     COWARD plays the flee clip with D3's >5 s gate and 25% chance
//     (AImain.cpp move-away goal analogue -- Overload mode, not the
//     exact D3 goal; flight risk named in the Wave 2B report).
//   - Bot turret: ticker polls heading; a >=25 degree turn since
//     the last servo sound, >=0.8 s apart (MIN_TURRET_SOUND_TIME),
//     awake and within page max distance, plays the turret clip.
//
// Identity is per-instance (robots[] instance positions latched at
// level load / Robot.Start / ticker rescan, matcen-prod naming for
// spawns -- RobotHp/BotWeapons pattern), never enemy_type alone.
// GuideBot/variant/super/alien robots are excluded. A missing poc
// clip fails open to the stock cue; ambient/flee/turret simply stay
// silent. No bound sidecar / no sounds = stock sounds stand.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    public static class DoorBotSounds
    {
        private const string kTag = "[D3DoorBotSounds]";
        private const float kDoorMatchToleranceM = 2.0f;
        private const float kRobotMatchToleranceM = 6.0f;
        private const float kTickIntervalS = 0.25f;
        private const float kRescanIntervalS = 2.0f;

        // ---- Pure decisions (offline-verifier driven) ----

        // Nearest candidate within tolerance wins. Ambiguous when
        // a different-type candidate is also within tolerance and
        // nearly as near (<1 m farther): guessing would play the
        // wrong door's sound, so the caller fails open to stock.
        // Same-type neighbours are harmless (identical sounds).
        internal static int ChooseDoorRecord(float[] distances,
            string[] types, float tolerance, out bool ambiguous)
        {
            ambiguous = false;
            int best = -1;
            float bestDist = float.MaxValue;
            for (int i = 0; i < distances.Length; i++)
            {
                if (distances[i] <= tolerance &&
                    distances[i] < bestDist)
                {
                    bestDist = distances[i];
                    best = i;
                }
            }
            if (best < 0)
                return -1;
            for (int i = 0; i < distances.Length; i++)
            {
                if (i == best || distances[i] > tolerance)
                    continue;
                if (types[i] != types[best] &&
                    distances[i] - bestDist < 1.0f)
                {
                    ambiguous = true;
                    return -1;
                }
            }
            return best;
        }

        // D3 flee vocalization (AImain.cpp): on entering the flee
        // state, >5 s since the last flee sound, 25% chance.
        internal static bool FleeDecision(bool wasFlee, bool isFlee,
            float now, float lastPlayed, float rng01)
        {
            return isFlee && !wasFlee &&
                now - lastPlayed > 5.0f && rng01 < 0.25f;
        }

        // D3 see vocalization (AImain.cpp AISeeTarget,
        // Dec 20 2026 bot voices): on seeing the player
        // after >7 s without seeing them
        // (CHECK_VIS_INFREQUENTLY_TIME) or while unaware,
        // 90% chance, at most once per 7 s. The stock
        // MaybePlayAlertSound path (visibility transition +
        // 8-12 s timer, burned by PrepareToFight at spawn)
        // left Jason never hearing Tubbs' see line; the
        // ticker owns the trigger now and the stock cue is
        // suppressed for latched see bots.
        internal static bool SeeDecision(bool wasVisible,
            bool visible, float now, float lastSeenAt,
            float lastSeeSoundAt, float rng01)
        {
            return visible && !wasVisible &&
                now - lastSeenAt > 7.0f &&
                now - lastSeeSoundAt >= 7.0f &&
                rng01 < 0.9f;
        }

        // D3 turret servo (AImain.cpp): heading change with a
        // 0.8 s minimum spacing. The 25-degree threshold is the
        // Overload analogue tuning (Swatter aim tracking), flight
        // judges; distance gate is the sound page's max.
        internal static bool TurretDecision(float angleDeg,
            float now, float lastPlayed, float distM,
            float maxDistM)
        {
            return angleDeg >= 25.0f &&
                now - lastPlayed >= 0.8f &&
                maxDistM > 0f && distM <= maxDistM;
        }

        // D3 default explode pair pick (fireball.cpp 50/50).
        internal static int DeathFallbackIndex(float rng01,
            int count)
        {
            if (count <= 0)
                return -1;
            int pick = (int)(rng01 * count);
            if (pick < 0) pick = 0;
            if (pick >= count) pick = count - 1;
            return pick;
        }

        // Own-source volume: the sound page's import volume,
        // clamped to Unity's 0..1 source range.
        internal static float SourceVolume(float importVolume)
        {
            if (importVolume < 0f) return 0f;
            if (importVolume > 1f) return 1f;
            return importVolume;
        }

        // Own-source min distance: page value exact
        // under the D3 linear falloff law (Dec 26 2026
        // slice 4; the old 2 m floor existed only for
        // Unity logarithmic rolloff), capped at page
        // max. Delegates to D3AudioFalloff.
        internal static float SourceMinDistM(float minDistM,
            float maxDistM)
        {
            return D3AudioFalloff.SourceMinDistM(
                minDistM, maxDistM);
        }

        // Bot ambient gate (Wave 3, Dec 14): the Dec 14 flight
        // logged 1,160 "Can not play a disabled audio source"
        // warnings, new in Wave 2B. The ticker called Play()
        // every 0.25 s on any latched bot in range whose loop
        // was not playing -- including hidden container bots
        // (GameObject inactive, so the child AudioSource is
        // disabled): Play() warns, isPlaying stays false, and
        // the next tick warns again. A hidden bot is not
        // spawned in D3 terms and must not sound anyway, so
        // want requires the source active in the hierarchy.
        // Pure decision: 1 = Play, -1 = Pause, 0 = nothing.
        internal static int AmbientDecision(bool want,
            bool isPlaying, bool sourceActive)
        {
            if (!sourceActive)
                return 0;
            if (want && !isPlaying)
                return 1;
            if (!want && isPlaying)
                return -1;
            return 0;
        }

        // Level-load lifecycle (BotWeapons pattern): 1 = (re)latch
        // for this D3 level, -1 = clear (stock level), 0 = no-op
        // (ticker rescan still catches late releases).
        internal static int LifecycleDecision(bool known,
            bool d3Applied, bool isD3, bool authoritative)
        {
            if (authoritative)
                return isD3 ? 1 : -1;
            if (isD3)
                return (known && d3Applied) ? 0 : 1;
            return (known && !d3Applied) ? 0 : -1;
        }

        // ---- Runtime state ----

        private class BotState
        {
            public D3Sidecar.RobotRecord Record;
            public Robot Robot;
            public AudioSource Ambient;
            public bool WasFlee;
            public float LastFlee = -100f;
            public bool WasVisible;
            public float LastSeenAt = -100f;
            public float LastSeeSoundAt = -100f;
            public float LastTurret = -100f;
            public Vector3 TurretRefForward;
            public bool HasTurretRef;
            public bool Dead;
        }

        private class CueCapture
        {
            public int RobotId;
            public string Kind;
            public List<KeyValuePair<int, AudioClip>> Slots;
        }

        private static readonly Dictionary<int, BotState> s_bots =
            new Dictionary<int, BotState>();
        private static int s_lastLatchLogCount = -1;
        private static readonly HashSet<string> s_claimed =
            new HashSet<string>();
        private static readonly HashSet<int> s_rejected =
            new HashSet<int>();
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static readonly List<CueCapture> s_cueStack =
            new List<CueCapture>();
        private static bool s_lifecycleKnown;
        private static bool s_lifecycleD3Applied;
        private static string s_levelTag;
        private static GameObject s_tickerGo;
        private static float s_nextTick;
        // FPS slice A: -1 = unphased; first Tick sets
        // +0.47 s so the 2 s robot rescan does not
        // stack with the 1 s pickup/NanGuard cadence.
        // Level-load latch already ran.
        private static float s_nextRescan = -1f;
        private static bool s_ambiguousDoorLogged;
        private static int s_ambientSuppressed;

        private static bool IsD3Level()
        {
            try
            {
                if (GameplayManager.IsMultiplayer)
                    return false;
                if (GameplayManager.Level == null ||
                    !GameplayManager.Level.IsAddOn)
                    return false;
                return D3Sidecar.Get() != null;
            }
            catch
            {
                return false;
            }
        }

        private static void ClearAll(string why)
        {
            if (s_bots.Count > 0 || s_lifecycleD3Applied)
                Debug.Log(kTag + " clearing door/bot sound state (" +
                    why + "), latched bots=" + s_bots.Count);
            foreach (BotState state in s_bots.Values)
                StopAmbient(state);
            s_bots.Clear();
            s_lastLatchLogCount = -1;
            s_claimed.Clear();
            s_rejected.Clear();
            s_cueStack.Clear();
            s_clips.Clear();
            s_levelTag = null;
            s_ambiguousDoorLogged = false;
            s_ambientSuppressed = 0;
        }

        // ---- Clips (poc bundle, BotWeapons LoadClip pattern) ----

        private static bool LoadClip(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            if (s_clips.ContainsKey(name))
                return true;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    AudioClip clip =
                        bundle.LoadAsset<AudioClip>(name);
                    if (clip != null)
                    {
                        s_clips[name] = clip;
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadClip " + name +
                    " failed (fail open): " + ex.Message);
            }
            // Dec 26 overnight slice B audio closure:
            // poc-missing bot voice clips are embedded
            // in the DLL (botclip_<lower>.wav).
            try
            {
                AudioClip embedded =
                    BotWeapons.LoadEmbeddedClip(name);
                if (embedded != null)
                {
                    s_clips[name] = embedded;
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " embedded clip " + name +
                    " failed (fail open): " + ex.Message);
            }
            return false;
        }

        private static AudioClip ClipFor(
            D3Sidecar.SoundRecord rec)
        {
            if (rec == null || !rec.ConsumerActive)
                return null;
            AudioClip clip;
            if (s_clips.TryGetValue(rec.Clip, out clip) &&
                clip != null)
                return clip;
            // Bundle may have loaded after LoadClips ran.
            if (LoadClip(rec.Clip) &&
                s_clips.TryGetValue(rec.Clip, out clip))
                return clip;
            return null;
        }

        private static void LoadClips()
        {
            try
            {
                var wanted = new List<string>();
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data != null)
                {
                    foreach (D3Sidecar.DoorRecord rec in data.Doors)
                        AddDoorClips(wanted, rec.Sounds);
                    foreach (D3Sidecar.CircularDoorRecord rec in
                             data.CircularDoors)
                        AddDoorClips(wanted, rec.Sounds);
                    foreach (D3Sidecar.PitRecord rec in data.Pits)
                        AddDoorClips(wanted, rec.Sounds);
                    foreach (D3Sidecar.RobotRecord rec in
                             data.Robots)
                    {
                        if (rec.Sounds == null)
                            continue;
                        AddClip(wanted, rec.Sounds.Ambient);
                        AddClip(wanted, rec.Sounds.Explode);
                        AddClip(wanted, rec.Sounds.Attack);
                        AddClip(wanted, rec.Sounds.See);
                        AddClip(wanted, rec.Sounds.Flee);
                        AddClip(wanted, rec.Sounds.Turret);
                        foreach (D3Sidecar.SoundRecord fb in
                                 rec.Sounds.ExplodeFallback)
                            AddClip(wanted, fb);
                    }
                }
                var report = new List<string>();
                foreach (string name in wanted)
                    report.Add(name + "=" + LoadClip(name));
                Debug.Log(kTag + " clips: " +
                    string.Join(" ", report.ToArray()));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadClips failed (fail open): " +
                    ex.Message);
            }
        }

        private static void AddDoorClips(List<string> wanted,
            D3Sidecar.DoorSoundsRecord sounds)
        {
            if (sounds == null)
                return;
            AddClip(wanted, sounds.Open);
            AddClip(wanted, sounds.Close);
        }

        private static void AddClip(List<string> wanted,
            D3Sidecar.SoundRecord rec)
        {
            if (rec != null && rec.ConsumerActive &&
                !string.IsNullOrEmpty(rec.Clip) &&
                !wanted.Contains(rec.Clip))
                wanted.Add(rec.Clip);
        }

        // ---- Own positional playback (doors, flee, turret) ----

        private static void ConfigureSource(AudioSource src,
            D3Sidecar.SoundRecord rec, bool loop)
        {
            // D3 linear falloff to zero at page max
            // (slice 4; was Unity logarithmic).
            D3AudioFalloff.Configure(src, rec.MinDistM,
                                     rec.MaxDistM);
            src.volume = SourceVolume(rec.ImportVolume);
            src.loop = loop;
            src.playOnAwake = false;
        }

        // Play one sound record at a position on a throwaway
        // source. Returns true only when the D3 clip actually
        // started (the door prefix suppresses stock on true).
        internal static bool PlayRecordAt(
            D3Sidecar.SoundRecord rec, Vector3 pos)
        {
            try
            {
                AudioClip clip = ClipFor(rec);
                if (clip == null)
                    return false;
                var go = new GameObject("D3DoorBotSound");
                go.transform.position = pos;
                AudioSource src = go.AddComponent<AudioSource>();
                src.clip = clip;
                ConfigureSource(src, rec, false);
                src.Play();
                UnityEngine.Object.Destroy(go,
                    clip.length + 0.25f);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " PlayRecordAt failed " +
                    "(fail open): " + ex.Message);
                return false;
            }
        }

        // Trapdoor/circular transition entry point.
        internal static bool PlayDoorRecordSound(
            D3Sidecar.DoorSoundsRecord sounds, bool open,
            Vector3 pos)
        {
            if (sounds == null || !IsD3Level())
                return false;
            return PlayRecordAt(open ? sounds.Open : sounds.Close,
                pos);
        }

        // ---- Native door matching ----

        private static bool TryPlayNativeDoor(
            DoorAnimating door, bool open)
        {
            try
            {
                if (door == null || !IsD3Level())
                    return false;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return false;
                Vector3 pos = door.c_transform != null
                    ? door.c_transform.position
                    : door.transform.position;
                var candidates =
                    new List<D3Sidecar.DoorRecord>();
                var distances = new List<float>();
                var types = new List<string>();
                foreach (D3Sidecar.DoorRecord rec in data.Doors)
                {
                    if (rec.Role != "door" || rec.Sounds == null)
                        continue;
                    D3Sidecar.SoundRecord slot = open
                        ? rec.Sounds.Open : rec.Sounds.Close;
                    if (slot == null || !slot.ConsumerActive)
                        continue;
                    candidates.Add(rec);
                    distances.Add(Vector3.Distance(pos, rec.Pos));
                    types.Add(rec.D3Type);
                }
                bool ambiguous;
                int pick = ChooseDoorRecord(distances.ToArray(),
                    types.ToArray(), kDoorMatchToleranceM,
                    out ambiguous);
                if (ambiguous)
                {
                    if (!s_ambiguousDoorLogged)
                    {
                        s_ambiguousDoorLogged = true;
                        Debug.Log(kTag + " ambiguous door match " +
                            "at " + pos +
                            " -- stock door sound stands");
                    }
                    return false;
                }
                if (pick < 0)
                    return false;
                D3Sidecar.DoorRecord chosen = candidates[pick];
                return PlayRecordAt(open ? chosen.Sounds.Open
                    : chosen.Sounds.Close, chosen.Pos);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " native door sound failed " +
                    "(fail open): " + ex.Message);
                return false;
            }
        }

        [HarmonyPatch(typeof(DoorAnimating), "PlayOpenSound")]
        public static class PlayOpenSoundPatch
        {
            public static bool Prefix(DoorAnimating __instance)
            {
                // False suppresses the stock cue only when the
                // D3 open clip actually played.
                return !TryPlayNativeDoor(__instance, true);
            }
        }

        [HarmonyPatch(typeof(DoorAnimating), "PlayCloseSound")]
        public static class PlayCloseSoundPatch
        {
            public static bool Prefix(DoorAnimating __instance)
            {
                return !TryPlayNativeDoor(__instance, false);
            }
        }

        // ---- Bot identity latching (RobotHp pattern) ----

        private static bool RecordHasActiveSound(
            D3Sidecar.RobotRecord rec)
        {
            if (rec == null || rec.Sounds == null)
                return false;
            D3Sidecar.RobotSoundsRecord s = rec.Sounds;
            if (IsActive(s.Ambient) || IsActive(s.Explode) ||
                IsActive(s.Attack) || IsActive(s.See) ||
                IsActive(s.Flee) || IsActive(s.Turret))
                return true;
            foreach (D3Sidecar.SoundRecord fb in
                     s.ExplodeFallback)
                if (IsActive(fb))
                    return true;
            return false;
        }

        private static bool IsActive(D3Sidecar.SoundRecord rec)
        {
            return rec != null && rec.ConsumerActive;
        }

        private static bool RobotEligible(Robot robot)
        {
            return robot != null && !robot.m_is_guide_bot &&
                !robot.m_variant && !robot.m_super &&
                !robot.m_alien;
        }

        private static BotState Latch(Robot robot,
            D3Sidecar.RobotRecord rec, string via)
        {
            var state = new BotState
            {
                Record = rec,
                Robot = robot,
                WasFlee = IsFleeMode(robot),
            };
            s_bots[robot.GetInstanceID()] = state;
            AttachAmbient(state);
            Debug.Log(kTag + " latched " + rec.Gname + " via " +
                via + " type=" + robot.robot_type);
            return state;
        }

        private static bool TryLatch(Robot robot, float maxDist)
        {
            if (robot == null)
                return false;
            int id = robot.GetInstanceID();
            if (s_bots.ContainsKey(id) || s_rejected.Contains(id))
                return s_bots.ContainsKey(id);
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return false;
            Vector3 pos = robot.transform.position;
            D3Sidecar.RobotRecord best = null;
            int bestIndex = -1;
            float bestDist = float.MaxValue;
            foreach (D3Sidecar.RobotRecord rec in data.Robots)
            {
                if (!RecordHasActiveSound(rec))
                    continue;
                if (rec.EnemyType != null &&
                    robot.robot_type.ToString() != rec.EnemyType)
                    continue;
                for (int i = 0; i < rec.Instances.Count; i++)
                {
                    if (s_claimed.Contains(rec.Gname + "#" + i))
                        continue;
                    float d = Vector3.Distance(pos,
                        rec.Instances[i].Pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = rec;
                        bestIndex = i;
                    }
                }
            }
            if (best == null || bestDist > maxDist)
                return false;
            if (!RobotEligible(robot))
            {
                s_rejected.Add(id);
                Debug.Log(kTag + " not sounding " + best.Gname +
                    " instance (variant/super/alien/guidebot) " +
                    "type=" + robot.robot_type);
                return false;
            }
            s_claimed.Add(best.Gname + "#" + bestIndex);
            Latch(robot, best, "instance");
            return true;
        }

        // Save-load restore (D3SaveRobotIdentity): latch
        // D3 bot sounds under the known gname; placed
        // claims/distance gates do not apply to a
        // respawned bot, eligibility still does.
        internal static bool ForceLatchSaveLoad(Robot robot,
            string gname)
        {
            if (robot == null || string.IsNullOrEmpty(gname))
                return false;
            int id = robot.GetInstanceID();
            BotState existing;
            if (s_bots.TryGetValue(id, out existing) &&
                existing.Record != null &&
                existing.Record.Gname == gname)
                return true;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || !RobotEligible(robot))
                return false;
            foreach (D3Sidecar.RobotRecord rec in data.Robots)
            {
                if (rec.Gname != gname ||
                    !RecordHasActiveSound(rec))
                    continue;
                int bestIndex = -1;
                float bestDist = float.MaxValue;
                for (int i = 0; i < rec.Instances.Count; i++)
                {
                    float d = Vector3.Distance(
                        robot.transform.position,
                        rec.Instances[i].Pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestIndex = i;
                    }
                }
                if (bestIndex >= 0)
                    s_claimed.Add(gname + "#" + bestIndex);
                s_rejected.Remove(id);
                Latch(robot, rec, "save-load");
                return true;
            }
            return false;
        }

        private static void LatchLevelRobots()
        {
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return;
                Robot[] robots =
                    UnityEngine.Object.FindObjectsOfType<Robot>();
                var pairs =
                    new List<KeyValuePair<float, Robot>>();
                foreach (Robot robot in robots)
                {
                    if (robot == null || robot.m_is_guide_bot)
                        continue;
                    // Track D (Dec 16 2026): the 2 s rescan
                    // recomputed nearest-instance pairs for
                    // every already-latched bot (97 x instances
                    // distance checks) only for TryLatch to
                    // early-out. Skip known bots; only new
                    // robots (container release / save-load)
                    // need matching.
                    int knownId = robot.GetInstanceID();
                    if (s_bots.ContainsKey(knownId) ||
                        s_rejected.Contains(knownId))
                        continue;
                    float best = float.MaxValue;
                    foreach (D3Sidecar.RobotRecord rec in
                             data.Robots)
                    {
                        if (!RecordHasActiveSound(rec))
                            continue;
                        if (rec.EnemyType != null &&
                            robot.robot_type.ToString() !=
                                rec.EnemyType)
                            continue;
                        foreach (D3Sidecar.BotWeaponInstanceRecord
                                 inst in rec.Instances)
                        {
                            float d = Vector3.Distance(
                                robot.transform.position, inst.Pos);
                            if (d < best) best = d;
                        }
                    }
                    if (best <= kRobotMatchToleranceM)
                        pairs.Add(new KeyValuePair<float, Robot>(
                            best, robot));
                }
                pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
                foreach (KeyValuePair<float, Robot> pair in pairs)
                    TryLatch(pair.Value, kRobotMatchToleranceM);
                // Track D: log on change only. The Dec 16 L2
                // log carried 215 identical-cadence latch
                // lines (one per 2 s rescan); Debug.Log file
                // I/O on the main thread is not free.
                if (s_bots.Count != s_lastLatchLogCount)
                {
                    s_lastLatchLogCount = s_bots.Count;
                    Debug.Log(kTag + " level latch: " + s_bots.Count +
                        " bot(s) sounding on " + data.LevelTag);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LatchLevelRobots failed " +
                    "(fail open): " + ex.Message);
            }
        }

        // ---- Ambient loop ----

        private static void AttachAmbient(BotState state)
        {
            try
            {
                D3Sidecar.SoundRecord rec =
                    state.Record.Sounds.Ambient;
                if (!IsActive(rec) || state.Robot == null)
                    return;
                if (state.Ambient != null)
                    return;
                AudioClip clip = ClipFor(rec);
                if (clip == null)
                    return;
                var go = new GameObject("D3BotAmbient");
                go.transform.SetParent(state.Robot.transform,
                    false);
                go.transform.localPosition = Vector3.zero;
                AudioSource src = go.AddComponent<AudioSource>();
                src.clip = clip;
                ConfigureSource(src, rec, true);
                state.Ambient = src;
                // Ticker starts it when the player is in range.
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " AttachAmbient failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static void StopAmbient(BotState state)
        {
            try
            {
                if (state != null && state.Ambient != null)
                {
                    state.Ambient.Stop();
                    if (state.Ambient.gameObject != null)
                        UnityEngine.Object.Destroy(
                            state.Ambient.gameObject);
                    state.Ambient = null;
                }
            }
            catch
            {
                // Level teardown: source dies with the robot.
            }
        }

        // ---- Cue swap (BotWeapons SwapCue pattern) ----

        private static AudioClip[] SoundEffectsArray()
        {
            try
            {
                UnityAudio audio = GameManager.m_audio;
                if (audio == null)
                    return null;
                FieldInfo f = typeof(UnityAudio).GetField(
                    "m_sound_effects",
                    BindingFlags.NonPublic |
                    BindingFlags.Instance);
                if (f == null)
                    return null;
                return (AudioClip[])f.GetValue(audio);
            }
            catch
            {
                return null;
            }
        }

        // Push a cue swap for the stock call about to run. A
        // nested call for the same robot+kind (StartExploding ->
        // ExplodeNow) pushes a null marker so the inner finalizer
        // never restores early. Missing clip = null marker =
        // stock cue stands.
        private static void BeginCueSwap(Robot robot, SFXCue cue,
            D3Sidecar.SoundRecord rec, string kind)
        {
            CueCapture capture = null;
            try
            {
                int robotId = robot.GetInstanceID();
                foreach (CueCapture open in s_cueStack)
                {
                    if (open != null && open.RobotId == robotId &&
                        open.Kind == kind)
                    {
                        s_cueStack.Add(null);
                        return;
                    }
                }
                AudioClip clip = ClipFor(rec);
                AudioClip[] arr = SoundEffectsArray();
                if (clip != null && arr != null &&
                    cue != SFXCue.none &&
                    SFXCueManager.cue_data != null &&
                    (int)cue < SFXCueManager.cue_data.Count)
                {
                    SFXCueData data =
                        SFXCueManager.cue_data[(int)cue];
                    if (data != null)
                    {
                        var slots = new List<
                            KeyValuePair<int, AudioClip>>();
                        for (int i = 0; i < data.num_layers &&
                             i < data.layers.Length; i++)
                        {
                            SFXCueLayer layer = data.layers[i];
                            if (layer == null) continue;
                            for (int j = 0;
                                 j < layer.num_elements &&
                                 j < layer.elements.Length; j++)
                            {
                                SFXCueElement el =
                                    layer.elements[j];
                                if (el == null) continue;
                                int slot = (int)el.effect;
                                if (slot < 0 ||
                                    slot >= arr.Length)
                                    continue;
                                bool seen = false;
                                foreach (KeyValuePair<int,
                                         AudioClip> kv in slots)
                                    if (kv.Key == slot)
                                    {
                                        seen = true;
                                        break;
                                    }
                                if (!seen)
                                    slots.Add(new KeyValuePair<
                                        int, AudioClip>(slot,
                                        arr[slot]));
                                arr[slot] = clip;
                            }
                        }
                        if (slots.Count > 0)
                            capture = new CueCapture
                            {
                                RobotId = robotId,
                                Kind = kind,
                                Slots = slots,
                            };
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " BeginCueSwap " + kind +
                    " failed (fail open): " + ex.Message);
                capture = null;
            }
            s_cueStack.Add(capture);
        }

        private static void EndCueSwap()
        {
            try
            {
                if (s_cueStack.Count == 0)
                    return;
                CueCapture capture =
                    s_cueStack[s_cueStack.Count - 1];
                s_cueStack.RemoveAt(s_cueStack.Count - 1);
                if (capture == null)
                    return;
                AudioClip[] arr = SoundEffectsArray();
                if (arr != null)
                {
                    foreach (KeyValuePair<int, AudioClip> kv in
                             capture.Slots)
                    {
                        if (kv.Key >= 0 && kv.Key < arr.Length)
                            arr[kv.Key] = kv.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " EndCueSwap failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static BotState StateFor(Robot robot)
        {
            if (robot == null)
                return null;
            BotState state;
            return s_bots.TryGetValue(robot.GetInstanceID(),
                out state) ? state : null;
        }

        // D3 see vocalization is ticker-owned (AISeeTarget
        // semantics, Dec 20 2026); the stock alert cue is
        // suppressed for latched see bots so the D3 line is
        // the only voice and its page volume/distance stand.
        [HarmonyPatch(typeof(Robot), "MaybePlayAlertSound")]
        public static class MaybePlayAlertSoundPatch
        {
            public static bool Prefix(Robot __instance)
            {
                BotState state = StateFor(__instance);
                if (state != null &&
                    IsActive(state.Record.Sounds.See))
                {
                    // Finalizer still pops the cue stack:
                    // push the null marker it expects.
                    s_cueStack.Add(null);
                    return false;
                }
                BeginCueSwap(__instance,
                    __instance.m_sound_alert,
                    state != null ? state.Record.Sounds.See
                        : null, "alert");
                return true;
            }

            public static Exception Finalizer(
                Exception __exception)
            {
                EndCueSwap();
                return __exception;
            }
        }

        // D3 attack -> stock angry vocalization, D3 clip.
        [HarmonyPatch(typeof(Robot), "MaybePlayAngrySound")]
        public static class MaybePlayAngrySoundPatch
        {
            public static void Prefix(Robot __instance)
            {
                BotState state = StateFor(__instance);
                BeginCueSwap(__instance,
                    __instance.m_sound_angry,
                    state != null ? state.Record.Sounds.Attack
                        : null, "angry");
            }

            public static Exception Finalizer(
                Exception __exception)
            {
                EndCueSwap();
                return __exception;
            }
        }

        private static D3Sidecar.SoundRecord DeathRecord(
            BotState state)
        {
            if (state == null)
                return null;
            if (IsActive(state.Record.Sounds.Explode))
                return state.Record.Sounds.Explode;
            var active = new List<D3Sidecar.SoundRecord>();
            foreach (D3Sidecar.SoundRecord fb in
                     state.Record.Sounds.ExplodeFallback)
                if (IsActive(fb))
                    active.Add(fb);
            int pick = DeathFallbackIndex(
                UnityEngine.Random.value, active.Count);
            return pick >= 0 ? active[pick] : null;
        }

        private static void BeginDeath(Robot robot)
        {
            BotState state = StateFor(robot);
            if (state != null)
            {
                state.Dead = true;
                StopAmbient(state);
            }
            BeginCueSwap(robot, robot.m_sound_death,
                DeathRecord(state), "death");
        }

        [HarmonyPatch(typeof(Robot), "StartExploding")]
        public static class StartExplodingPatch
        {
            public static void Prefix(Robot __instance)
            {
                BeginDeath(__instance);
            }

            public static Exception Finalizer(
                Exception __exception)
            {
                EndCueSwap();
                return __exception;
            }
        }

        [HarmonyPatch(typeof(Robot), "ExplodeNow")]
        public static class ExplodeNowPatch
        {
            public static void Prefix(Robot __instance)
            {
                BeginDeath(__instance);
            }

            public static Exception Finalizer(
                Exception __exception)
            {
                EndCueSwap();
                return __exception;
            }
        }

        // ---- Spawn / reveal identity ----

        [HarmonyPatch(typeof(Robot), "Start")]
        public static class RobotStartPatch
        {
            public static void Postfix(Robot __instance)
            {
                try
                {
                    if (__instance != null && IsD3Level())
                        TryLatch(__instance,
                            kRobotMatchToleranceM);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " Robot.Start postfix " +
                        "failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(Robot), "RevealRobot")]
        public static class RevealRobotPatch
        {
            public static void Postfix(Robot __instance)
            {
                try
                {
                    if (__instance == null || !IsD3Level())
                        return;
                    BotState state = StateFor(__instance);
                    if (state != null)
                        AttachAmbient(state);
                    else
                        TryLatch(__instance,
                            kRobotMatchToleranceM);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " RevealRobot postfix " +
                        "failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(Robot), "SpawnRobotFromMatcen")]
        public static class SpawnRobotFromMatcenPatch
        {
            public static void Postfix(Vector3 spawn_position,
                RobotMatcen matcen)
            {
                try
                {
                    if (!IsD3Level() || matcen == null)
                        return;
                    D3Sidecar.SidecarData data = D3Sidecar.Get();
                    if (data == null)
                        return;
                    Vector3 mpos = matcen.transform != null
                        ? matcen.transform.position
                        : spawn_position;
                    D3Sidecar.MatcenRecord best = null;
                    float bestDist = float.MaxValue;
                    foreach (D3Sidecar.MatcenRecord rec in
                             data.Matcens)
                    {
                        float d = Vector3.Distance(mpos, rec.Pos);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = rec;
                        }
                    }
                    if (best == null || bestDist > 6f)
                        return;
                    Robot[] robots = UnityEngine.Object
                        .FindObjectsOfType<Robot>();
                    Robot spawned = null;
                    float sd = float.MaxValue;
                    foreach (Robot robot in robots)
                    {
                        if (robot == null ||
                            s_bots.ContainsKey(
                                robot.GetInstanceID()))
                            continue;
                        float d = Vector3.Distance(
                            robot.transform.position,
                            spawn_position);
                        if (d < sd)
                        {
                            sd = d;
                            spawned = robot;
                        }
                    }
                    if (spawned == null || sd > 6f ||
                        !RobotEligible(spawned))
                        return;
                    // Prod choice: same gname both slots, or the
                    // one prod whose enemy_type matches the spawn
                    // (RobotHp ChooseProd rule); ambiguous = stock.
                    D3Sidecar.RobotRecord r1 = RecordForGname(
                        data, best.Prod1);
                    D3Sidecar.RobotRecord r2 = RecordForGname(
                        data, best.Prod2);
                    string spawnedType =
                        spawned.robot_type.ToString();
                    D3Sidecar.RobotRecord chosen = null;
                    string rotationProd = MatcenProduction
                        .RotationProdFor(matcen);
                    if (rotationProd != null)
                        chosen = RecordForGname(data,
                            rotationProd);
                    else if (best.Prod1 != null &&
                        best.Prod1 == best.Prod2)
                        chosen = r1;
                    else
                    {
                        bool m1 = r1 != null &&
                            r1.EnemyType == spawnedType;
                        bool m2 = r2 != null &&
                            r2.EnemyType == spawnedType;
                        if (m1 && !m2) chosen = r1;
                        else if (m2 && !m1) chosen = r2;
                    }
                    if (chosen == null ||
                        !RecordHasActiveSound(chosen))
                        return;
                    Latch(spawned, chosen, "matcen");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " SpawnRobotFromMatcen " +
                        "postfix failed (fail open): " +
                        ex.Message);
                }
            }
        }

        private static D3Sidecar.RobotRecord RecordForGname(
            D3Sidecar.SidecarData data, string gname)
        {
            if (gname == null)
                return null;
            foreach (D3Sidecar.RobotRecord rec in data.Robots)
                if (rec.Gname == gname)
                    return rec;
            return null;
        }

        // ---- Ticker: ambient gate, flee, turret, rescan ----

        public class Ticker : MonoBehaviour
        {
            void Update()
            {
                DoorBotSounds.Tick();
            }
        }

        private static void EnsureTicker()
        {
            if (s_tickerGo != null)
                return;
            s_tickerGo = new GameObject("D3DoorBotSoundsTicker");
            UnityEngine.Object.DontDestroyOnLoad(s_tickerGo);
            s_tickerGo.AddComponent<Ticker>();
        }

        private static bool PlayerPos(out Vector3 pos)
        {
            pos = Vector3.zero;
            try
            {
                if (GameManager.m_player_ship != null &&
                    GameManager.m_player_ship.transform != null)
                {
                    pos = GameManager.m_player_ship.transform
                        .position;
                    return true;
                }
                if (GameManager.m_local_player != null &&
                    GameManager.m_local_player.transform != null)
                {
                    pos = GameManager.m_local_player.transform
                        .position;
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static bool IsFleeMode(Robot robot)
        {
            return robot != null &&
                (robot.AI_mode == AIModeType.RUNAWAY ||
                 robot.AI_mode == AIModeType.COWARD);
        }

        private static void Tick()
        {
            try
            {
                if (!s_lifecycleD3Applied || s_bots.Count == 0)
                    return;
                float now = Time.time;
                if (now < s_nextTick)
                    return;
                s_nextTick = now + kTickIntervalS;
                Vector3 player;
                bool hasPlayer = PlayerPos(out player);
                var deadIds = new List<int>();
                foreach (KeyValuePair<int, BotState> kv in s_bots)
                {
                    BotState state = kv.Value;
                    Robot robot = state.Robot;
                    if (robot == null)
                    {
                        deadIds.Add(kv.Key);
                        continue;
                    }
                    bool alive = !state.Dead && robot.m_hp > 0f &&
                        robot.AI_mode != AIModeType.DYING;
                    Vector3 pos = robot.transform.position;
                    float playerDist = hasPlayer
                        ? Vector3.Distance(player, pos)
                        : float.MaxValue;

                    // Ambient distance gate.
                    D3Sidecar.SoundRecord ambient =
                        state.Record.Sounds.Ambient;
                    if (IsActive(ambient))
                    {
                        if (state.Ambient == null && alive)
                            AttachAmbient(state);
                        if (state.Ambient != null)
                        {
                            // Ghosted/cloaked bot is not in
                            // the world: no ambient (Dec 22
                            // 2026 invisible superthief).
                            bool want = alive && hasPlayer &&
                                playerDist <= ambient.MaxDistM &&
                                ThiefSteal.IsVisible(robot);
                            bool sourceActive =
                                state.Ambient.isActiveAndEnabled;
                            int decision = AmbientDecision(want,
                                state.Ambient.isPlaying,
                                sourceActive);
                            if (decision > 0)
                                state.Ambient.Play();
                            else if (decision < 0)
                                state.Ambient.Pause();
                            else if (want && !sourceActive)
                            {
                                // Hidden/disabled bot in range:
                                // counted, logged once, never
                                // Play()-warned (see
                                // AmbientDecision).
                                s_ambientSuppressed++;
                                if (s_ambientSuppressed == 1)
                                    Debug.Log(kTag +
                                        " bot ambient suppressed" +
                                        " for inactive source" +
                                        " (hidden bot in range);" +
                                        " further suppressions" +
                                        " counted silently");
                            }
                        }
                    }

                    if (!alive)
                        continue;

                    // See vocalization (D3 AISeeTarget).
                    D3Sidecar.SoundRecord seeRec =
                        state.Record.Sounds.See;
                    if (IsActive(seeRec))
                    {
                        bool visible = false;
                        try
                        {
                            visible = robot.TargetVisible() &&
                                ThiefSteal.IsVisible(robot);
                        }
                        catch
                        {
                        }
                        if (SeeDecision(state.WasVisible,
                                visible, now, state.LastSeenAt,
                                state.LastSeeSoundAt,
                                UnityEngine.Random.value) &&
                            playerDist <= seeRec.MaxDistM)
                        {
                            if (PlayRecordAt(seeRec, pos))
                            {
                                state.LastSeeSoundAt = now;
                                Debug.Log(kTag + " see " +
                                    state.Record.Gname + " " +
                                    seeRec.Name + " dist=" +
                                    playerDist.ToString("0.0"));
                            }
                        }
                        if (visible)
                            state.LastSeenAt = now;
                        state.WasVisible = visible;
                    }

                    // Flee transition.
                    bool flee = IsFleeMode(robot);
                    D3Sidecar.SoundRecord fleeRec =
                        state.Record.Sounds.Flee;
                    if (IsActive(fleeRec) &&
                        FleeDecision(state.WasFlee, flee, now,
                            state.LastFlee,
                            UnityEngine.Random.value))
                    {
                        if (PlayRecordAt(fleeRec, pos))
                            state.LastFlee = now;
                    }
                    state.WasFlee = flee;

                    // Turret servo on heading change.
                    D3Sidecar.SoundRecord turret =
                        state.Record.Sounds.Turret;
                    if (IsActive(turret) &&
                        robot.AI_mode != AIModeType.ASLEEP)
                    {
                        Vector3 forward = robot.c_transform_forward;
                        if (forward.sqrMagnitude < 0.0001f &&
                            robot.transform != null)
                            forward = robot.transform.forward;
                        if (forward.sqrMagnitude >= 0.0001f)
                        {
                            forward.Normalize();
                            if (!state.HasTurretRef)
                            {
                                state.TurretRefForward = forward;
                                state.HasTurretRef = true;
                            }
                            else
                            {
                                float angle = Vector3.Angle(
                                    state.TurretRefForward,
                                    forward);
                                if (TurretDecision(angle, now,
                                        state.LastTurret,
                                        playerDist,
                                        turret.MaxDistM))
                                {
                                    if (PlayRecordAt(turret, pos))
                                    {
                                        state.LastTurret = now;
                                        state.TurretRefForward =
                                            forward;
                                    }
                                }
                            }
                        }
                    }
                }
                foreach (int id in deadIds)
                    s_bots.Remove(id);

                // Container releases / save-load: latch robots
                // that appeared since level load.
                if (s_nextRescan < 0f)
                    s_nextRescan = now + 0.47f;
                if (now >= s_nextRescan)
                {
                    s_nextRescan = now + kRescanIntervalS;
                    LatchLevelRobots();
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Tick failed (fail open): " +
                    ex.Message);
            }
        }

        // ---- Lifecycle ----

        private static void OnLevelLoad(bool authoritative,
            string source)
        {
            bool isD3 = IsD3Level();
            int decision = LifecycleDecision(s_lifecycleKnown,
                s_lifecycleD3Applied, isD3, authoritative);
            if (decision == 0)
            {
                if (isD3)
                    LatchLevelRobots();
                return;
            }
            if (decision > 0)
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                string tag = data != null ? data.LevelTag : null;
                // Fresh latch every authoritative D3 load:
                // instance IDs and claimed instances from a
                // previous run of the same level must not carry.
                ClearAll("D3 level load " + tag + " via " + source);
                s_levelTag = tag;
                LoadClips();
                LatchLevelRobots();
                EnsureTicker();
                s_lifecycleKnown = true;
                s_lifecycleD3Applied = true;
            }
            else
            {
                ClearAll("non-D3 level load via " + source);
                s_lifecycleKnown = true;
                s_lifecycleD3Applied = false;
            }
        }

        [HarmonyPatch(typeof(UserLevelLoader),
            "PostLoadCleanup")]
        public static class PostLoadCleanupPatch
        {
            public static void Prefix()
            {
                try
                {
                    // Bundle still loaded here: clips load now.
                    OnLevelLoad(true, "PostLoadCleanup");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " PostLoadCleanup prefix " +
                        "failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        public static class StartLevelPatch
        {
            public static void Postfix()
            {
                try
                {
                    OnLevelLoad(false, "StartLevel");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " StartLevel postfix " +
                        "failed (fail open): " + ex.Message);
                }
            }
        }
    }
}
