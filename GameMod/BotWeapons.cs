// BotWeapons.cs -- D3 bot weapon batteries (Orbot build, Dec 13, 2026).
//
// Jason: the Orbot fired Overload green (stock proj_reflex). D3's
// Orbot (generic D3bot20) runs three independent weapon batteries
// (table.gam static_wb): Robot Purple Laser burst 5x0.4s + 3.0s
// pause (magenta, laser1.wav), Robot Microwave single shots on
// random waits {5,10,13,22,23,25,30}s (blue, WpnRbtMicrowave.wav),
// Concussion missile every 7s. Batteries are independent clocks,
// not alternation (D3 ai_fire loops every battery each frame).
//
// Mechanism (general, sidecar-driven): the converter emits
// bot_weapons[] (docs/sidecar-contract.md section 4) for every D3
// robot gname present; this consumer drives a bot only when its
// record is consumer_active (every armed battery has an Overload
// recipe). Identity is per-instance (sidecar instance positions
// latched at level load / first MaybeFire, matcen-prod naming for
// spawns) -- never enemy_type alone, DRONEA is shared by 19 D3
// bots. Variant/super/alien robots are excluded (stock variant
// behaviour stands).
//
// Firing: Robot.MaybeFire Prefix suppresses stock firing while no
// battery is ready; when one is ready it configures the robot for
// exactly one stock shot of the battery's projectile (burst 1,
// refire 0, SEQUENTIAL) and lets MaybeFire run, so stock aim/LOS/
// angle/dist checks still decide whether the shot actually leaves.
// The battery clock advances only when Projectile.Fire actually
// fires (Postfix), never on a declined MaybeFire. Robot fields are
// restored in the MaybeFire Postfix, so no other system ever sees
// the mutated state. Projectile.Fire Prefix/Postfix bracket the
// fire-sound cue swap (Gyro LaserLookSound pattern); Postfix tints
// the bolt (_CoreColor, streak texture kept -- dropping it was the
// Dec 11 orange blob), sets damage/speed/lifetime from the recipe
// (Projectile.Fire recomputes all three per shot, verified in IL,
// so per-shot overrides are pool-safe), and zeroes homing for the
// dumbfire concussion. Damage override removes stock difficulty
// scaling for these shots; speed is D3 velocity x converter SCALE.
//
// EARMARK (v1, named Dec 13 2026): microwave ring mesh
// (MicrowaveRing.ogf) not built -- blue-tinted stock bolt + D3
// sound. Gyro/RAS1 (Laser Level 1 - Red) deliberately unmapped in
// the converter table: LaserLookSound keeps owning it with stock
// cadence until a separate flight-gated migration.
//
// Restore: stock (non-D3) level load clears all latched state,
// clips and material caches (Phase 3 lifecycle pattern); pooled
// projectile materials restore on the next non-bot-weapons shot
// reusing the slot, before LaserLookSound's postfix runs
// (HarmonyPriority), so a Gyro shot never captures a magenta bolt
// as its "original".
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    public static class BotWeapons
    {
        private const string kTag = "[D3BotWeapons]";

        // ---- Pure schedule / gate logic (offline-verifier driven) ----

        // D3 battery clock: a battery fires when
        // last_fire + waits[cur] < gametime; cur advances after the
        // shot (random pick when WBF_RANDOM_FIRE_ORDER). Given the
        // shot time, the wait index that governed it, and a [0,1)
        // random value, return the next ready time and next index.
        internal static float ScheduleNext(float[] waits, bool randomOrder,
            int maskIndex, float shotTime, float rng01, out int nextMask)
        {
            if (randomOrder)
            {
                int pick = (int)(rng01 * waits.Length);
                if (pick < 0) pick = 0;
                if (pick >= waits.Length) pick = waits.Length - 1;
                nextMask = pick;
            }
            else
            {
                nextMask = (maskIndex + 1) % waits.Length;
            }
            return shotTime + waits[nextMask];
        }

        // First ready time after latching: D3 inits last_fire at
        // spawn with cur_mask 0, so the first shot waits waits[0]
        // (random order: a random pick from the set). Latching
        // happens at level load, so by first contact the battery is
        // simply ready; readiness never expires.
        internal static float InitialReady(float[] waits, bool randomOrder,
            float latchTime, float rng01, out int maskIndex)
        {
            if (randomOrder)
            {
                int pick = (int)(rng01 * waits.Length);
                if (pick < 0) pick = 0;
                if (pick >= waits.Length) pick = waits.Length - 1;
                maskIndex = pick;
            }
            else
            {
                maskIndex = 0;
            }
            return latchTime + waits[maskIndex];
        }

        // Pure identity gate: drive this robot's firing only when a
        // bound sidecar record matched it, the record is
        // consumer-active, the enemy type agrees (when the record
        // names one), and the robot is not a stock variant/super/
        // alien/guidebot.
        internal static bool GateDecision(bool hasRecord,
            bool consumerActive, bool enemyTypeMatches, bool isVariant,
            bool isSuper, bool isAlien, bool isGuidebot)
        {
            return hasRecord && consumerActive && enemyTypeMatches &&
                   !isVariant && !isSuper && !isAlien && !isGuidebot;
        }

        // Level-load lifecycle: 1 = (re)latch for this D3 level,
        // -1 = clear all state (stock level), 0 = no-op. Mirrors
        // LaserLookSound.LifecycleDecision.
        internal static int LifecycleDecision(bool known, bool d3Applied,
            bool isD3, bool authoritative)
        {
            if (authoritative)
                return isD3 ? 1 : -1;
            if (isD3)
                return (known && d3Applied) ? 0 : 1;
            return (known && !d3Applied) ? 0 : -1;
        }

        // ---- Runtime state ----

        private class BatteryState
        {
            public D3Sidecar.BotWeaponBatteryRecord Record;
            public ProjPrefab Proj;
            public float NextReady;
            public int MaskIndex;
            public bool LoggedFirstShot;
        }

        private class BotState
        {
            public D3Sidecar.BotWeaponsRecord Record;
            public List<BatteryState> Batteries =
                new List<BatteryState>();
        }

        // Latched bots by robot instance ID; claimed sidecar
        // instances ("gname#index") so two same-type bots never
        // claim one record instance.
        private static readonly Dictionary<int, BotState> s_bots =
            new Dictionary<int, BotState>();
        private static readonly HashSet<string> s_claimed =
            new HashSet<string>();
        private static readonly HashSet<int> s_rejected =
            new HashSet<int>();

        // In-flight shot: robot instance ID -> battery being fired
        // inside the current MaybeFire call.
        private static int s_pendingRobotId = -1;
        private static BatteryState s_pendingBattery;
        private static BotState s_pendingBot;
        private static int s_pendingExtraShots;

        // Robot fields mutated for the pending shot, restored in the
        // MaybeFire postfix.
        private static bool s_savedValid;
        private static ProjPrefab s_savedProj;
        private static WeaponUnlock s_savedProjLevel;
        private static int s_savedBurstMin;
        private static int s_savedBurstMax;
        private static float s_savedRefireMin;
        private static float s_savedRefireMax;
        private static float s_savedBurstDelayMin;
        private static float s_savedBurstDelayMax;
        private static FiringDistribution s_savedDistribution;
        private static float s_savedRefireTime;

        // Cue-slot capture for the in-flight shot (Gyro pattern).
        private static List<KeyValuePair<int, AudioClip>> s_cueCapture;
        private static readonly Dictionary<string, AudioClip> s_clips =
            new Dictionary<string, AudioClip>();
        private static bool s_clipsLoaded;

        // Bolt tint: clones cached per (source material, tint),
        // originals per pooled projectile instance.
        private static readonly Dictionary<string, Material> s_tintCache =
            new Dictionary<string, Material>();
        private static readonly Dictionary<int,
            List<KeyValuePair<MeshRenderer, Material[]>>> s_origMats =
            new Dictionary<int,
                List<KeyValuePair<MeshRenderer, Material[]>>>();

        private static bool s_lifecycleKnown;
        private static bool s_lifecycleD3Applied;
        private static string s_latchedLevelTag;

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
                Debug.Log(kTag + " clearing bot weapons state (" + why +
                    "), latched bots=" + s_bots.Count);
            s_bots.Clear();
            s_claimed.Clear();
            s_rejected.Clear();
            s_pendingRobotId = -1;
            s_pendingBattery = null;
            s_pendingBot = null;
            s_cueCapture = null;
            s_clips.Clear();
            s_clipsLoaded = false;
            s_tintCache.Clear();
            s_origMats.Clear();
            s_latchedLevelTag = null;
        }

        // ---- Identity latching ----

        private static BotState MakeState(
            D3Sidecar.BotWeaponsRecord record, float now)
        {
            var state = new BotState { Record = record };
            foreach (D3Sidecar.BotWeaponBatteryRecord bat in
                     record.Batteries)
            {
                ProjPrefab proj;
                try
                {
                    proj = (ProjPrefab)Enum.Parse(
                        typeof(ProjPrefab), bat.Proj);
                }
                catch
                {
                    proj = ProjPrefab.none;
                }
                if (proj == ProjPrefab.none ||
                    !Enum.IsDefined(typeof(ProjPrefab), proj))
                {
                    Debug.Log(kTag + " unknown proj '" + bat.Proj +
                        "' for " + record.Gname + " " + bat.Weapon +
                        " -- record not driven");
                    return null;
                }
                int mask;
                float ready = InitialReady(bat.Waits, bat.RandomOrder,
                    now, UnityEngine.Random.value, out mask);
                state.Batteries.Add(new BatteryState
                {
                    Record = bat,
                    Proj = proj,
                    NextReady = ready,
                    MaskIndex = mask,
                });
            }
            return state;
        }

        private static bool RobotEligible(Robot robot,
            D3Sidecar.BotWeaponsRecord record)
        {
            bool typeMatches = record.EnemyType == null ||
                robot.robot_type.ToString() == record.EnemyType;
            return GateDecision(true, record.ConsumerActive, typeMatches,
                robot.m_variant, robot.m_super, robot.m_alien,
                robot.m_is_guide_bot);
        }

        // Match one robot to the nearest unclaimed sidecar instance
        // of a consumer-active record with a matching enemy type.
        // Returns true when latched (or already latched/rejected).
        private static bool TryLatch(Robot robot, float maxDist)
        {
            int id = robot.GetInstanceID();
            if (s_bots.ContainsKey(id) || s_rejected.Contains(id))
                return s_bots.ContainsKey(id);
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return false;
            Vector3 pos = robot.transform.position;
            D3Sidecar.BotWeaponsRecord bestRecord = null;
            int bestIndex = -1;
            float bestDist = float.MaxValue;
            foreach (D3Sidecar.BotWeaponsRecord record in data.BotWeapons)
            {
                if (!record.ConsumerActive)
                    continue;
                if (record.EnemyType != null &&
                    robot.robot_type.ToString() != record.EnemyType)
                    continue;
                for (int i = 0; i < record.Instances.Count; i++)
                {
                    string key = record.Gname + "#" + i;
                    if (s_claimed.Contains(key))
                        continue;
                    float d = Vector3.Distance(pos,
                        record.Instances[i].Pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestRecord = record;
                        bestIndex = i;
                    }
                }
            }
            if (bestRecord == null || bestDist > maxDist)
                return false;
            if (!RobotEligible(robot, bestRecord))
            {
                s_rejected.Add(id);
                Debug.Log(kTag + " not driving " + bestRecord.Gname +
                    " instance (variant/super/alien/guidebot) type=" +
                    robot.robot_type);
                return false;
            }
            BotState state = MakeState(bestRecord, Time.time);
            if (state == null)
            {
                s_rejected.Add(id);
                return false;
            }
            s_claimed.Add(bestRecord.Gname + "#" + bestIndex);
            s_bots[id] = state;
            Debug.Log(kTag + " latched " + bestRecord.Gname + " (" +
                bestRecord.Instances[bestIndex].Source + ") type=" +
                robot.robot_type + " dist=" +
                bestDist.ToString("0.00") + " batteries=" +
                state.Batteries.Count);
            return true;
        }

        // Level-load scan: latch every placed robot sitting on a
        // sidecar instance before anyone moves. Greedy by distance
        // so a close pair (L1 Orbots 2.2 m apart) claims correctly.
        private static void LatchLevelRobots()
        {
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return;
                Robot[] robots = UnityEngine.Object.FindObjectsOfType<Robot>();
                var pairs = new List<KeyValuePair<float, Robot>>();
                foreach (Robot robot in robots)
                {
                    if (robot == null)
                        continue;
                    float best = float.MaxValue;
                    foreach (D3Sidecar.BotWeaponsRecord record in
                             data.BotWeapons)
                    {
                        if (!record.ConsumerActive)
                            continue;
                        if (record.EnemyType != null &&
                            robot.robot_type.ToString() != record.EnemyType)
                            continue;
                        foreach (D3Sidecar.BotWeaponInstanceRecord inst in
                                 record.Instances)
                        {
                            float d = Vector3.Distance(
                                robot.transform.position, inst.Pos);
                            if (d < best) best = d;
                        }
                    }
                    if (best <= 6f)
                        pairs.Add(new KeyValuePair<float, Robot>(
                            best, robot));
                }
                pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
                foreach (KeyValuePair<float, Robot> pair in pairs)
                    TryLatch(pair.Value, 6f);
                Debug.Log(kTag + " level latch: " + s_bots.Count +
                    " bot(s) driven on " + data.LevelTag);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LatchLevelRobots failed (fail open): " +
                    ex.Message);
            }
        }

        // ---- Clips (poc bundle, Gyro LoadAssets pattern) ----

        private static void LoadClips()
        {
            if (s_clipsLoaded)
                return;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    foreach (string name in new[]
                             { "laser1", "WpnRbtMicrowave" })
                    {
                        if (!s_clips.ContainsKey(name))
                        {
                            AudioClip clip =
                                bundle.LoadAsset<AudioClip>(name);
                            if (clip != null)
                                s_clips[name] = clip;
                        }
                    }
                }
                s_clipsLoaded = true;
                Debug.Log(kTag + " clips: laser1=" +
                    s_clips.ContainsKey("laser1") + " WpnRbtMicrowave=" +
                    s_clips.ContainsKey("WpnRbtMicrowave"));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadClips failed (fail open): " +
                    ex.Message);
            }
        }

        private static AudioClip[] SoundEffectsArray()
        {
            try
            {
                UnityAudio audio = GameManager.m_audio;
                if (audio == null)
                    return null;
                FieldInfo f = typeof(UnityAudio).GetField(
                    "m_sound_effects",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (f == null)
                    return null;
                return (AudioClip[])f.GetValue(audio);
            }
            catch
            {
                return null;
            }
        }

        // Private stock fields (refire_time, m_damage, m_lifetime,
        // m_homing_cur_strength are private in Assembly-CSharp;
        // IL-verified present). Cached FieldInfo, fail-open.
        private static readonly Dictionary<string, FieldInfo>
            s_fieldCache = new Dictionary<string, FieldInfo>();

        private static FieldInfo PrivateField(Type type, string name)
        {
            string key = type.FullName + "." + name;
            FieldInfo f;
            if (s_fieldCache.TryGetValue(key, out f))
                return f;
            f = type.GetField(name, BindingFlags.NonPublic |
                BindingFlags.Public | BindingFlags.Instance);
            s_fieldCache[key] = f;
            if (f == null)
                Debug.Log(kTag + " private field not found: " + key);
            return f;
        }

        private static float GetPrivateFloat(object obj, string name,
            float fallback)
        {
            try
            {
                FieldInfo f = PrivateField(obj.GetType(), name);
                return f == null ? fallback : (float)f.GetValue(obj);
            }
            catch
            {
                return fallback;
            }
        }

        private static void SetPrivateFloat(object obj, string name,
            float value)
        {
            try
            {
                FieldInfo f = PrivateField(obj.GetType(), name);
                if (f != null)
                    f.SetValue(obj, value);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SetPrivateFloat " + name +
                    " failed (fail open): " + ex.Message);
            }
        }

        // Install the battery clip into every SoundEffect slot the
        // firing cue reads, capturing originals for restore (the
        // sound plays inside Projectile.Fire, so the swap brackets
        // it; restoring after cannot affect the started source).
        private static void SwapCue(Projectile proj, string clipName)
        {
            try
            {
                s_cueCapture = null;
                if (string.IsNullOrEmpty(clipName))
                    return;
                AudioClip clip;
                if (!s_clips.TryGetValue(clipName, out clip) ||
                    clip == null)
                {
                    LoadClips();
                    if (!s_clips.TryGetValue(clipName, out clip) ||
                        clip == null)
                        return;
                }
                AudioClip[] arr = SoundEffectsArray();
                if (arr == null)
                    return;
                SFXCue cue = proj.m_firing_sfx;
                if (cue == SFXCue.none)
                    return;
                if (SFXCueManager.cue_data == null ||
                    (int)cue >= SFXCueManager.cue_data.Count)
                    return;
                SFXCueData data = SFXCueManager.cue_data[(int)cue];
                if (data == null)
                    return;
                var capture = new List<KeyValuePair<int, AudioClip>>();
                for (int i = 0; i < data.num_layers &&
                     i < data.layers.Length; i++)
                {
                    SFXCueLayer layer = data.layers[i];
                    if (layer == null) continue;
                    for (int j = 0; j < layer.num_elements &&
                         j < layer.elements.Length; j++)
                    {
                        SFXCueElement el = layer.elements[j];
                        if (el == null) continue;
                        int slot = (int)el.effect;
                        if (slot < 0 || slot >= arr.Length) continue;
                        bool seen = false;
                        foreach (KeyValuePair<int, AudioClip> kv in capture)
                            if (kv.Key == slot) { seen = true; break; }
                        if (!seen)
                            capture.Add(new KeyValuePair<int, AudioClip>(
                                slot, arr[slot]));
                        arr[slot] = clip;
                    }
                }
                if (capture.Count > 0)
                    s_cueCapture = capture;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SwapCue failed (fail open): " +
                    ex.Message);
            }
        }

        private static void RestoreCue()
        {
            try
            {
                if (s_cueCapture == null)
                    return;
                AudioClip[] arr = SoundEffectsArray();
                if (arr != null)
                {
                    foreach (KeyValuePair<int, AudioClip> kv in
                             s_cueCapture)
                    {
                        if (kv.Key >= 0 && kv.Key < arr.Length)
                            arr[kv.Key] = kv.Value;
                    }
                }
                s_cueCapture = null;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " RestoreCue failed (fail open): " +
                    ex.Message);
            }
        }

        // ---- Bolt tint (Gyro RedClone generalized) ----

        private static Material TintClone(Material src, Color tint)
        {
            if (src == null) return null;
            string key = src.GetInstanceID() + ":" +
                tint.r.ToString("0.00") + "," +
                tint.g.ToString("0.00") + "," +
                tint.b.ToString("0.00");
            Material clone;
            if (s_tintCache.TryGetValue(key, out clone) && clone != null)
                return clone;
            clone = new Material(src);
            if (clone.HasProperty("_CoreColor"))
            {
                // Keep the streak texture: dropping it was the
                // Dec 11 orange-blob flight.
                clone.SetColor("_CoreColor", tint);
            }
            else if (clone.HasProperty("_MainTex"))
            {
                clone.SetTexture("_MainTex", null);
            }
            if (clone.HasProperty("_Color"))
                clone.SetColor("_Color", tint);
            if (clone.HasProperty("_EmissionColor"))
                clone.SetColor("_EmissionColor", tint);
            if (clone.HasProperty("_TintColor"))
                clone.SetColor("_TintColor", tint);
            s_tintCache[key] = clone;
            return clone;
        }

        private static void ApplyTint(Projectile proj, Color tint)
        {
            int instId = proj.GetInstanceID();
            if (!s_origMats.ContainsKey(instId))
            {
                var orig = new List<KeyValuePair<MeshRenderer,
                    Material[]>>();
                foreach (MeshRenderer mr in
                         proj.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (mr != null)
                        orig.Add(new KeyValuePair<MeshRenderer,
                            Material[]>(mr, mr.sharedMaterials));
                }
                s_origMats[instId] = orig;
            }
            foreach (MeshRenderer mr in
                     proj.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null) continue;
                Material[] cur = mr.sharedMaterials;
                Material[] tinted = new Material[cur.Length];
                for (int i = 0; i < cur.Length; i++)
                    tinted[i] = TintClone(cur[i], tint);
                mr.sharedMaterials = tinted;
            }
            if (proj.c_light != null)
                proj.c_light.color = tint;
        }

        private static void RestoreOrigMats(Projectile proj)
        {
            try
            {
                List<KeyValuePair<MeshRenderer, Material[]>> orig;
                if (!s_origMats.TryGetValue(proj.GetInstanceID(),
                        out orig))
                    return;
                foreach (KeyValuePair<MeshRenderer, Material[]> kv in
                         orig)
                {
                    if (kv.Key != null)
                        kv.Key.sharedMaterials = kv.Value;
                }
                s_origMats.Remove(proj.GetInstanceID());
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " RestoreOrigMats failed (fail open): " +
                    ex.Message);
            }
        }

        // ---- MaybeFire gate ----

        [HarmonyPatch(typeof(Robot), "MaybeFire")]
        public static class MaybeFirePatch
        {
            public static bool Prefix(Robot __instance)
            {
                try
                {
                    if (!IsD3Level())
                        return true;
                    int id = __instance.GetInstanceID();
                    BotState state;
                    if (!s_bots.TryGetValue(id, out state))
                    {
                        // Fallback latch (level-load scan missed it:
                        // container release, late spawn). 8 m window;
                        // claimed instances are never re-claimed.
                        if (!TryLatch(__instance, 8f))
                            return true;
                        state = s_bots[id];
                    }
                    float now = Time.time;
                    BatteryState due = null;
                    foreach (BatteryState bat in state.Batteries)
                    {
                        if (now >= bat.NextReady &&
                            (due == null ||
                             bat.NextReady < due.NextReady))
                            due = bat;
                    }
                    if (due == null)
                        return false; // no battery ready: no stock fire
                    // Configure exactly one stock shot of the due
                    // battery's projectile; stock aim/LOS still
                    // decides. Fields restored in Postfix.
                    s_savedProj = __instance.m_fire_projectile;
                    s_savedProjLevel = __instance.m_fire_proj_level;
                    s_savedBurstMin = __instance.m_burst_fire_min;
                    s_savedBurstMax = __instance.m_burst_fire_max;
                    s_savedRefireMin = __instance.m_refire_time_min;
                    s_savedRefireMax = __instance.m_refire_time_max;
                    s_savedBurstDelayMin =
                        __instance.m_burst_delay_time_min;
                    s_savedBurstDelayMax =
                        __instance.m_burst_delay_time_max;
                    s_savedDistribution =
                        __instance.m_firing_distribution;
                    s_savedRefireTime = GetPrivateFloat(__instance,
                        "refire_time", 0f);
                    s_savedValid = true;

                    __instance.m_fire_projectile = due.Proj;
                    __instance.m_fire_proj_level = WeaponUnlock.LEVEL_0;
                    __instance.m_burst_fire_min = 1;
                    __instance.m_burst_fire_max = 1;
                    __instance.m_refire_time_min = 0f;
                    __instance.m_refire_time_max = 0f;
                    __instance.m_burst_delay_time_min = 0f;
                    __instance.m_burst_delay_time_max = 0f;
                    __instance.m_firing_distribution =
                        FiringDistribution.SEQUENTIAL;
                    SetPrivateFloat(__instance, "refire_time", 0f);

                    s_pendingRobotId = id;
                    s_pendingBattery = due;
                    s_pendingBot = state;
                    s_pendingExtraShots = 0;
                    return true;
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " MaybeFire prefix failed " +
                        "(fail open): " + ex.Message);
                    return true;
                }
            }

            public static void Postfix(Robot __instance)
            {
                try
                {
                    if (s_pendingRobotId == __instance.GetInstanceID())
                    {
                        // Stock declined the shot (no LOS/angle/dist):
                        // battery stays ready, clock does not advance.
                        s_pendingRobotId = -1;
                        s_pendingBattery = null;
                        s_pendingBot = null;
                    }
                    if (s_savedValid)
                    {
                        __instance.m_fire_projectile = s_savedProj;
                        __instance.m_fire_proj_level = s_savedProjLevel;
                        __instance.m_burst_fire_min = s_savedBurstMin;
                        __instance.m_burst_fire_max = s_savedBurstMax;
                        __instance.m_refire_time_min = s_savedRefireMin;
                        __instance.m_refire_time_max = s_savedRefireMax;
                        __instance.m_burst_delay_time_min =
                            s_savedBurstDelayMin;
                        __instance.m_burst_delay_time_max =
                            s_savedBurstDelayMax;
                        __instance.m_firing_distribution =
                            s_savedDistribution;
                        SetPrivateFloat(__instance, "refire_time",
                            s_savedRefireTime);
                        s_savedValid = false;
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " MaybeFire postfix failed " +
                        "(fail open): " + ex.Message);
                }
            }
        }

        // ---- Projectile.Fire bracket ----

        [HarmonyPatch(typeof(Projectile), "Fire")]
        public static class ProjectileFirePatch
        {
            public static void Prefix(Projectile __instance,
                GameObject owner, ProjTeam team)
            {
                try
                {
                    if (s_pendingBattery == null || owner == null ||
                        team != ProjTeam.ENEMY)
                        return;
                    Robot robot = owner.GetComponent<Robot>();
                    if (robot == null)
                        robot = owner.GetComponentInParent<Robot>();
                    if (robot == null ||
                        robot.GetInstanceID() != s_pendingRobotId)
                        return;
                    SwapCue(__instance, s_pendingBattery.Record.Clip);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " Projectile.Fire prefix failed " +
                        "(fail open): " + ex.Message);
                }
            }

            // Priority above LaserLookSound's postfix (default 400)
            // so our pool restore lands before the Gyro tint capture.
            [HarmonyPriority(500)]
            public static void Postfix(Projectile __instance,
                GameObject owner, ProjTeam team)
            {
                try
                {
                    if (__instance == null)
                        return;
                    bool ours = false;
                    if (s_pendingBattery != null && owner != null &&
                        team == ProjTeam.ENEMY)
                    {
                        Robot robot = owner.GetComponent<Robot>();
                        if (robot == null)
                            robot = owner.GetComponentInParent<Robot>();
                        ours = robot != null &&
                            robot.GetInstanceID() == s_pendingRobotId;
                    }
                    if (!ours)
                    {
                        // A stock/Gyro/Swatter/player shot reusing a
                        // pool slot we tinted: restore originals.
                        RestoreOrigMats(__instance);
                        return;
                    }
                    RestoreCue();
                    BatteryState bat = s_pendingBattery;
                    BotState bot = s_pendingBot;
                    if (s_pendingExtraShots > 0)
                    {
                        // Stock fired more than the one configured
                        // shot inside this MaybeFire; clock already
                        // advanced on the first. Counted for the log.
                        Debug.Log(kTag + " extra stock shot inside " +
                            "battery MaybeFire (" + bot.Record.Gname +
                            " " + bat.Record.Weapon + ")");
                        return;
                    }
                    s_pendingExtraShots++;

                    if (bat.Record.HasTint)
                        ApplyTint(__instance, bat.Record.Tint);
                    // Per-shot recipe overrides. Projectile.Fire
                    // recomputes damage/speed/lifetime/homing from
                    // the prefab every shot (IL-verified), so these
                    // writes cannot leak into pooled stock shots.
                    SetPrivateFloat(__instance, "m_damage",
                        bat.Record.Damage);
                    if (bat.Record.LifeS > 0f)
                        SetPrivateFloat(__instance, "m_lifetime",
                            bat.Record.LifeS);
                    if (bat.Record.HasHoming)
                    {
                        __instance.m_homing_strength = bat.Record.Homing;
                        SetPrivateFloat(__instance,
                            "m_homing_cur_strength", bat.Record.Homing);
                    }
                    if (bat.Record.SpeedMps > 0f &&
                        __instance.c_rigidbody != null)
                    {
                        Vector3 vel = __instance.c_rigidbody.velocity;
                        if (vel.sqrMagnitude > 0.0001f)
                            __instance.c_rigidbody.velocity =
                                vel.normalized * bat.Record.SpeedMps;
                    }

                    int nextMask;
                    bat.NextReady = ScheduleNext(bat.Record.Waits,
                        bat.Record.RandomOrder, bat.MaskIndex, Time.time,
                        UnityEngine.Random.value, out nextMask);
                    bat.MaskIndex = nextMask;
                    if (!bat.LoggedFirstShot)
                    {
                        bat.LoggedFirstShot = true;
                        Debug.Log(kTag + " first shot " +
                            bot.Record.Gname + " battery " +
                            bat.Record.Index + " " + bat.Record.Weapon +
                            " proj=" + __instance.m_type + " clip=" +
                            (bat.Record.Clip ?? "stock") + " damage=" +
                            bat.Record.Damage + " speed=" +
                            bat.Record.SpeedMps);
                    }
                    // Pending clears in MaybeFire postfix; extra
                    // shots in the same call are counted above.
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " Projectile.Fire postfix failed " +
                        "(fail open): " + ex.Message);
                }
            }
        }

        // ---- Matcen spawn identity ----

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
                    // Which D3 prods can this matcen spawn? The
                    // sidecar matcens[] record nearest the matcen
                    // names them; only an unambiguous consumer-active
                    // prod (both slots the same gname, or one slot
                    // consumer-active and the spawn type matching
                    // only it) latches.
                    Vector3 mpos = matcen.transform != null
                        ? matcen.transform.position : spawn_position;
                    D3Sidecar.MatcenRecord best = null;
                    float bestDist = float.MaxValue;
                    foreach (D3Sidecar.MatcenRecord rec in data.Matcens)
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
                    string prod = null;
                    if (best.Prod1 != null && best.Prod1 == best.Prod2)
                        prod = best.Prod1;
                    if (prod == null)
                        return; // ambiguous two-prod matcen: stock
                    D3Sidecar.BotWeaponsRecord record = null;
                    foreach (D3Sidecar.BotWeaponsRecord rec in
                             data.BotWeapons)
                    {
                        if (rec.Gname == prod && rec.MatcenProd &&
                            rec.ConsumerActive)
                            record = rec;
                    }
                    if (record == null)
                        return;
                    // Find the spawned robot: nearest unlatched
                    // robot to the spawn position.
                    Robot[] robots =
                        UnityEngine.Object.FindObjectsOfType<Robot>();
                    Robot spawned = null;
                    float sd = float.MaxValue;
                    foreach (Robot robot in robots)
                    {
                        if (robot == null ||
                            s_bots.ContainsKey(robot.GetInstanceID()))
                            continue;
                        float d = Vector3.Distance(
                            robot.transform.position, spawn_position);
                        if (d < sd)
                        {
                            sd = d;
                            spawned = robot;
                        }
                    }
                    if (spawned == null || sd > 6f)
                        return;
                    if (!RobotEligible(spawned, record))
                        return;
                    BotState state = MakeState(record, Time.time);
                    if (state == null)
                        return;
                    s_bots[spawned.GetInstanceID()] = state;
                    Debug.Log(kTag + " latched matcen spawn " + prod +
                        " type=" + spawned.robot_type);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " SpawnRobotFromMatcen postfix " +
                        "failed (fail open): " + ex.Message);
                }
            }
        }

        // ---- Lifecycle ----

        private static void OnLevelLoad(bool authoritative, string source)
        {
            bool isD3 = IsD3Level();
            int decision = LifecycleDecision(s_lifecycleKnown,
                s_lifecycleD3Applied, isD3, authoritative);
            if (decision == 0)
            {
                // Same-state reload/respawn: re-scan for container
                // bots released since, keep existing clocks.
                if (isD3)
                    LatchLevelRobots();
                return;
            }
            if (decision > 0)
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                string tag = data != null ? data.LevelTag : null;
                if (tag != s_latchedLevelTag)
                    ClearAll("new D3 level " + tag);
                s_latchedLevelTag = tag;
                LoadClips();
                LatchLevelRobots();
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

        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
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
                    Debug.Log(kTag + " PostLoadCleanup prefix failed " +
                        "(fail open): " + ex.Message);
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
                    Debug.Log(kTag + " StartLevel postfix failed " +
                        "(fail open): " + ex.Message);
                }
            }
        }
    }
}
