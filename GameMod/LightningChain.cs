using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GameMod
{
    // Lightning-tower actor chain (Dec 18 2026, L3 antennas/
    // lightning, Jason overnight go).
    //
    // D3 truth (level3.cpp + AIGame.cpp): four Death
    // Collectors (Collectorbase + destroyable Collectortarget
    // HP 50 + rod + ball) feed the Lightning Tower
    // (Ltowerbase + gun + ball). Ambient sky lightning runs
    // from level start (aLightningTurnOn 2.0 s check, 0.1
    // probability); the first outdoor forcefield switch
    // intensifies it (0.3 s, 0.08) and arms the bolt cycle:
    // sky camera -> tower ball, tower gun -> nearest
    // surviving collector ball, collector ball -> player
    // (10 damage inside 200 D3 units = 40 m, shields > 0)
    // or ground spike, on Dallas timers (random 10-15 s,
    // then 2 s / 2 s / random 5-10 s). Destroying all four
    // targets completes the goal, shows the self-destruct
    // message, and after the AIGame 3 s scripted-death delay
    // the tower collapses to the Ltowergone wreck, the
    // ReturnInsideRoom forcefield drops and the dead-tower
    // spewers turn on.
    //
    // Scripted-actor medium option (VatChain/RescueChain
    // pattern): real D3 collector/tower composite poc
    // prefabs (mine 53/55, AIGame attach tree baked in by
    // tools/export_lightning_props.py), real FunkyEffect5
    // bolt texture + ltng1/HitEnergy clips, every timing/
    // position/message from the sidecar lightning_chain
    // record, no level literals here. Named not-done: D3
    // spark/burning particle systems (D3 fireball death
    // explosion Dec 20 2026 + bolt + HUD +
    // wreck swap carry the read), the tower collapse anim
    // frames 0-10 (wreck swap instead), rain, music region,
    // save/load mid-chain state (reset at StartLevel; a
    // completed goal/forcefield re-derives only by replay).
    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixRescueChain)]
    public class UserLevelLoader_PostLoadCleanup_LightningChain
    {
        static void Prefix()
        {
            try { LightningChain.PreloadPocAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[LightningChain] poc preload " +
                    "failed: " + ex);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelRescueChain)]
    public class GameplayManager_StartLevel_LightningChain
    {
        static void Postfix()
        {
            try { LightningChain.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[LightningChain] StartLevel " +
                    "failed: " + ex);
            }
        }
    }

    // Start-switch observation: damage to the Destroyable
    // nearest the sidecar start-switch position arms the
    // cycle (the Dallas EVT_COLLIDE player-weapon script).
    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    public class Destroyable_ApplyDamage_LightningChain
    {
        static void Postfix(Destroyable __instance)
        {
            try { LightningChain.OnDestroyableDamage(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[LightningChain] damage observe " +
                    "failed: " + ex.Message);
            }
        }
    }

    internal static class LightningChain
    {
        private const string kTag = "[LightningChain]";
        private const float kBindRadius = 6.0f;
        private const float kSwitchRadius = 4.0f;
        // AIGame scripted death: 3.0 s to gun blast/collapse.
        private const float kDeathDelayS = 3.0f;

        private class BoltSpec
        {
            public float LifetimeS, Thickness, SlideS;
            public int NumTiles, TimesDrawn;
            public Color Color;
            public string Texture;
        }

        private class Collector
        {
            public string Name;
            public Vector3 Pos, GroundPos;
            public GameObject Root, Target, Rod, Ball;
            public Destroyable TargetDest;
            public bool Dead;
            public float BallFlyUntil;
            public Vector3 BallVel;
        }

        private class Spec
        {
            public Vector3 TowerPos, SkyPos, StartSwitchPos;
            public string GoalTitle, SelfDestructMsg, FfMsg;
            public string FfRoom;
            public int FfPortal, DestroyScript;
            public Vector3 FfPos;
            public float TargetHp, Damage, RangeM;
            public float StartMin, StartMax;
            public float SkyToBaseS, BaseToDischargeS;
            public float DischargeMin, DischargeMax;
            public float AmbientCheckS, AmbientProb;
            public float AmbientHotCheckS, AmbientHotProb;
            public BoltSpec BoltSky, BoltBase, BoltDischarge;
            public string BoltSound, HitSound;
            public List<Collector> Collectors =
                new List<Collector>();
        }

        private enum Phase
        {
            Idle, Ambient, WaitSky, WaitBase, WaitDischarge,
            Dying, Done
        }

        private static Spec s_spec;
        private static Phase s_phase = Phase.Idle;
        private static GameObject s_driver, s_tower;
        private static GameObject s_gun, s_towerBall, s_gone;
        private static GameObject s_towerBody;
        private static float s_timer, s_ambientTimer;
        private static Collector s_selected;
        private static bool s_hot;
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static Texture2D s_boltTex;
        private static AudioSource s_audio;
        private static readonly List<GameObject> s_bolts =
            new List<GameObject>();
        private static readonly List<float> s_boltUntil =
            new List<float>();

        private static Vector3 Pos(JToken t)
        {
            JArray a = t as JArray;
            if (a == null || a.Count != 3)
                return Vector3.zero;
            return new Vector3((float)(double)a[0],
                (float)(double)a[1], (float)(double)a[2]);
        }

        private static string Str(JObject o, string key)
        {
            JToken t = o == null ? null : o[key];
            return t == null || t.Type == JTokenType.Null
                ? null : (string)t;
        }

        private static float Flt(JObject o, string key,
            float dflt)
        {
            JToken t = o == null ? null : o[key];
            return t == null || t.Type == JTokenType.Null
                ? dflt : (float)(double)t;
        }

        private static BoltSpec Bolt(JObject rec, string key)
        {
            JObject b = rec == null ? null : rec[key] as JObject;
            if (b == null)
                return null;
            JArray col = b["color"] as JArray;
            return new BoltSpec
            {
                LifetimeS = Flt(b, "lifetime_s", 0.6f),
                Thickness = Flt(b, "thickness", 4f),
                SlideS = Flt(b, "slide_time_s", 0.3f),
                NumTiles = (int)Flt(b, "num_tiles", 2f),
                TimesDrawn = (int)Flt(b, "times_drawn", 3f),
                Texture = Str(b, "texture"),
                Color = col != null && col.Count == 3
                    ? new Color((float)(double)col[0] / 255f,
                                (float)(double)col[1] / 255f,
                                (float)(double)col[2] / 255f)
                    : Color.white,
            };
        }

        internal static void PreloadPocAssets()
        {
            // PostLoadCleanup Prefix: bundle still loaded.
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                foreach (string name in
                         new[] { "ltng1", "HitEnergy" })
                {
                    if (s_clips.ContainsKey(name))
                        continue;
                    AudioClip clip =
                        bundle.LoadAsset<AudioClip>(name);
                    if (clip != null)
                    {
                        s_clips[name] = clip;
                        Debug.Log(kTag + " preloaded clip " +
                            clip.name);
                    }
                }
                if (s_boltTex == null)
                {
                    // FunkyEffect5 poc texture (prop_tex_
                    // funkyeffect5 from the exporter).
                    foreach (string name in new[]
                             { "prop_tex_funkyeffect5",
                               "FunkyEffect5" })
                    {
                        s_boltTex =
                            bundle.LoadAsset<Texture2D>(name);
                        if (s_boltTex != null)
                            break;
                    }
                    if (s_boltTex != null)
                        Debug.Log(kTag + " preloaded bolt " +
                            "texture " + s_boltTex.name);
                }
            }
        }

        // Composite prefab part names (export_lightning_props
        // attach tree: carrier -> body -> target -> rod ->
        // ball, carrier -> body -> gun/ball/gone).
        private static bool IsPartName(string name)
        {
            return name == "body" || name == "target" ||
                name == "rod" || name == "ball" ||
                name == "gun" || name == "gone";
        }

        private static GameObject FindProp(Vector3 pos,
            string childName,
            HashSet<int> usedRoots)
        {
            // Nearest carrier within bind radius that has a
            // descendant named childName. Carrier = parent of
            // the topmost composite part (ClutterAnimation
            // pattern). The old climb to the topmost ancestor
            // landed on the scene container root, whose
            // position is nowhere near the sidecar pos, so
            // every collector/tower failed to bind (bound
            // tower=False collectors=0/4, chain OFF, antennas
            // never got a Destroyable -- Dec 18 2026 flight).
            GameObject best = null;
            float bestDist = float.MaxValue;
            foreach (Transform t in
                     UnityEngine.Object.FindObjectsOfType
                         <Transform>())
            {
                if (t == null || t.name != childName)
                    continue;
                Transform root = t;
                while (root.parent != null &&
                       IsPartName(root.parent.name))
                    root = root.parent;
                if (root.parent != null)
                    root = root.parent;
                if (usedRoots != null &&
                    usedRoots.Contains(
                        root.GetInstanceID()))
                    continue;
                float d = Vector3.Distance(
                    root.position, pos);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = root.gameObject;
                }
            }
            if (best != null && bestDist <= kBindRadius)
            {
                if (usedRoots != null)
                    usedRoots.Add(best.GetInstanceID());
                Debug.Log(kTag + " carrier bind " +
                    childName + " at " +
                    best.transform.position.ToString("0.0") +
                    " dist=" + bestDist.ToString("0.00") +
                    "m name=" + best.name);
                return best;
            }
            Debug.Log(kTag + " carrier MISS " + childName +
                " nearestDist=" +
                (best == null ? -1f : bestDist)
                    .ToString("0.00") + "m");
            return null;
        }

        private static GameObject Child(GameObject root,
            string name)
        {
            if (root == null)
                return null;
            foreach (Transform t in
                     root.GetComponentsInChildren<Transform>(true))
                if (t.name == name)
                    return t.gameObject;
            return null;
        }

        internal static void StartLevel()
        {
            s_spec = null;
            s_phase = Phase.Idle;
            s_tower = s_gun = s_towerBall = s_gone = null;
            s_towerBody = null;
            s_selected = null;
            s_hot = false;
            s_bolts.Clear();
            s_boltUntil.Clear();
            foreach (GeneralBolt b in s_generalBolts)
                if (b.Go != null)
                    UnityEngine.Object.Destroy(b.Go);
            s_generalBolts.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            JObject rec = data == null || data.Root == null
                ? null : data.Root["lightning_chain"] as JObject;
            if (rec == null)
            {
                Debug.Log(kTag + " no lightning_chain record; " +
                    "OFF.");
                return;
            }
            try
            {
                var spec = new Spec();
                JObject tower = rec["tower"] as JObject;
                JObject sky = rec["sky"] as JObject;
                JObject ff = rec["forcefield"] as JObject;
                JObject startSw = rec["start_switch"] as JObject;
                JObject ambient = rec["ambient"] as JObject;
                JObject ambientHot =
                    rec["ambient_hot"] as JObject;
                spec.TowerPos = Pos(tower["pos"]);
                spec.SkyPos = Pos(sky["pos"]);
                spec.StartSwitchPos = Pos(startSw["pos"]);
                spec.GoalTitle = Str(rec, "goal_title");
                spec.SelfDestructMsg =
                    Str(rec, "self_destruct_message");
                spec.FfMsg = Str(rec, "forcefield_message");
                spec.FfRoom = Str(ff, "room");
                spec.FfPortal = (int)Flt(ff, "portal", -1f);
                spec.FfPos = Pos(ff["pos"]);
                spec.DestroyScript =
                    (int)Flt(rec, "destroy_script", -1f);
                spec.TargetHp = Flt(rec, "target_hp", 50f);
                spec.Damage = Flt(rec, "damage", 10f);
                spec.RangeM = Flt(rec, "range_m", 40f);
                JArray startDelay = rec["start_delay_s"] as JArray;
                spec.StartMin = startDelay != null
                    ? (float)(double)startDelay[0] : 10f;
                spec.StartMax = startDelay != null
                    ? (float)(double)startDelay[1] : 15f;
                spec.SkyToBaseS = Flt(rec, "sky_to_base_s", 2f);
                spec.BaseToDischargeS =
                    Flt(rec, "base_to_discharge_s", 2f);
                JArray disDelay =
                    rec["discharge_to_sky_s"] as JArray;
                spec.DischargeMin = disDelay != null
                    ? (float)(double)disDelay[0] : 5f;
                spec.DischargeMax = disDelay != null
                    ? (float)(double)disDelay[1] : 10f;
                spec.AmbientCheckS =
                    Flt(ambient, "check_s", 2f);
                spec.AmbientProb =
                    Flt(ambient, "probability", 0.1f);
                spec.AmbientHotCheckS =
                    Flt(ambientHot, "check_s", 0.3f);
                spec.AmbientHotProb =
                    Flt(ambientHot, "probability", 0.08f);
                spec.BoltSky = Bolt(rec, "bolt_sky");
                spec.BoltBase = Bolt(rec, "bolt_base");
                spec.BoltDischarge = Bolt(rec, "bolt_discharge");
                spec.BoltSound = Str(rec, "bolt_sound");
                spec.HitSound = Str(rec, "hit_sound");
                JArray cols = rec["collectors"] as JArray;
                if (cols == null || cols.Count == 0 ||
                    spec.BoltSky == null ||
                    spec.BoltBase == null ||
                    spec.BoltDischarge == null)
                {
                    Debug.Log(kTag + " lightning_chain record " +
                        "malformed; OFF (fail open).");
                    return;
                }
                foreach (JToken ct in cols)
                {
                    JObject c = ct as JObject;
                    spec.Collectors.Add(new Collector
                    {
                        Name = Str(c, "name"),
                        Pos = Pos(c["pos"]),
                        GroundPos = Pos(c["ground_pos"]),
                    });
                }
                s_spec = spec;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " parse failed (fail open): " +
                    ex.Message);
                s_spec = null;
                return;
            }

            // Bind composite props by position.
            var usedRoots = new HashSet<int>();
            s_tower = FindProp(s_spec.TowerPos, "gun",
                usedRoots);
            if (s_tower != null)
            {
                s_towerBody = Child(s_tower, "body");
                s_gun = Child(s_tower, "gun");
                s_towerBall = Child(s_tower, "ball");
                s_gone = Child(s_tower, "gone");
                if (s_gone != null)
                    s_gone.SetActive(false);
            }
            int bound = 0;
            foreach (Collector col in s_spec.Collectors)
            {
                col.Root = FindProp(col.Pos, "target",
                    usedRoots);
                if (col.Root == null)
                    continue;
                col.Target = Child(col.Root, "target");
                col.Rod = Child(col.Root, "rod");
                col.Ball = Child(col.Root, "ball");
                if (col.Target != null)
                {
                    // The destroyable antenna: D3 target
                    // generic HP, layer 18 (Destroyable),
                    // bounds collider + kinematic rigidbody
                    // (stock destroyable-prop pattern).
                    col.Target.layer = 18;
                    MeshRenderer mr =
                        col.Target.GetComponent<MeshRenderer>();
                    BoxCollider bc =
                        col.Target.AddComponent<BoxCollider>();
                    if (mr != null)
                    {
                        // Hit box = target+rod+ball bounds (Dec 18
                        // 2026 flight: antennas read indestructible;
                        // the D3 target alone is a 0.7x2.0 m box
                        // 11 m up, rod/ball had no collider at all
                        // so shots through the antenna did nothing
                        // and Standard-shader parts show no damage
                        // glow). The whole antenna above the body
                        // now takes the target's damage.
                        Bounds hb = mr.bounds;
                        foreach (GameObject part in new[]
                                 { col.Rod, col.Ball })
                        {
                            MeshRenderer pr = part == null ? null
                                : part.GetComponent<MeshRenderer>();
                            if (pr != null)
                                hb.Encapsulate(pr.bounds);
                        }
                        bc.center = col.Target.transform
                            .InverseTransformPoint(hb.center);
                        // BoxCollider.size is local; bounds
                        // are world. Divide out the carrier
                        // scale (0.20) or the hit box shrinks
                        // 5x and shots pass through.
                        Vector3 ls = col.Target.transform
                            .lossyScale;
                        Vector3 ws = hb.size;
                        bc.size = new Vector3(
                            ws.x / Math.Max(0.001f,
                                Math.Abs(ls.x)),
                            ws.y / Math.Max(0.001f,
                                Math.Abs(ls.y)),
                            ws.z / Math.Max(0.001f,
                                Math.Abs(ls.z)));
                    }
                    Rigidbody rb =
                        col.Target.AddComponent<Rigidbody>();
                    rb.isKinematic = true;
                    col.TargetDest =
                        col.Target.AddComponent<Destroyable>();
                    col.TargetDest.m_hp = s_spec.TargetHp;
                    col.TargetDest.m_explode_type =
                        Destroyable.ExplodeType.NONE;
                    Debug.Log(kTag + " collector " + col.Name +
                        " target armed hp=" + s_spec.TargetHp +
                        " hitboxWorld=" +
                        bc.size.ToString("0.00") + " layer=" +
                        col.Target.layer);
                    bound++;
                }
            }
            Debug.Log(kTag + " bound tower=" + (s_tower != null) +
                " collectors=" + bound + "/" +
                s_spec.Collectors.Count + " goal=\"" +
                s_spec.GoalTitle + "\" ff=" + s_spec.FfRoom +
                ":" + s_spec.FfPortal);
            if (s_tower == null || bound == 0)
            {
                Debug.Log(kTag + " WARNING: props unbound " +
                    "(poc mine 53/55 missing?); chain OFF.");
                s_spec = null;
                return;
            }
            s_phase = Phase.Ambient;
            NapalmStream.SetRainEnabled(true);
            s_ambientTimer = s_spec.AmbientCheckS;
            s_driver = new GameObject("LightningChainDriver");
            s_driver.AddComponent<LightningChainDriver>();
            s_audio = s_driver.AddComponent<AudioSource>();
            s_audio.playOnAwake = false;
            s_audio.spatialBlend = 0f;
        }


        // Dec 28 unit2 S5: chain phase persistence.
        internal static JObject SnapshotJson()
        {
            try
            {
                if (s_spec == null) return null;
                var o = new JObject();
                o["phase"] = s_phase.ToString();
                o["timer_s"] = s_timer;
                o["ambient_timer_s"] = s_ambientTimer;
                o["hot"] = s_hot;
                o["selected"] = s_selected == null
                    ? null : s_selected.Name;
                var arr = new JArray();
                foreach (Collector col in
                         s_spec.Collectors)
                {
                    var e = new JObject();
                    e["name"] = col.Name;
                    e["dead"] = col.Dead;
                    e["hp"] = col.TargetDest == null
                        ? -1f : col.TargetDest.m_hp;
                    arr.Add(e);
                }
                o["collectors"] = arr;
                return o;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " snapshot failed " +
                    "(fail open): " + ex.Message);
                return null;
            }
        }
        internal static void RestoreJson(JObject o,
            out int restored, out int degraded)
        {
            restored = 0; degraded = 0;
            if (o == null) return;
            try
            {
                if (s_spec == null)
                {
                    degraded = 1;
                    return;
                }
                string phase = (string)o["phase"];
                if (!D3SaveSectionsCore.PhaseKnown(phase,
                        "Idle,Ambient,WaitSky,WaitBase," +
                        "WaitDischarge,Dying,Done"))
                {
                    degraded = 1;
                    return;
                }
                s_phase = (Phase)Enum.Parse(
                    typeof(Phase), phase);
                s_timer = Flt(o, "timer_s", 0f);
                s_ambientTimer =
                    Flt(o, "ambient_timer_s", 0f);
                s_hot = o["hot"] != null &&
                    o["hot"].Value<bool>();
                string sel = (string)o["selected"];
                s_selected = null;
                var arr = o["collectors"] as JArray;
                if (arr != null)
                    foreach (JToken tok in arr)
                    {
                        JObject e = tok as JObject;
                        if (e == null) continue;
                        string name = (string)e["name"];
                        foreach (Collector col in
                                 s_spec.Collectors)
                        {
                            if (col.Name != name)
                                continue;
                            if (sel != null &&
                                col.Name == sel)
                                s_selected = col;
                            bool dead =
                                e["dead"] != null &&
                                e["dead"].Value<bool>();
                            float hp = Flt(e, "hp", -1f);
                            if (col.TargetDest != null &&
                                hp >= 0f)
                                col.TargetDest.m_hp = hp;
                            if (dead && !col.Dead)
                            {
                                // Wreck state without
                                // re-firing explosion.
                                col.Dead = true;
                                if (col.Rod != null)
                                    col.Rod.SetActive(
                                        false);
                                if (col.Target != null)
                                    col.Target.SetActive(
                                        false);
                                if (col.Ball != null)
                                    col.Ball.SetActive(
                                        false);
                                if (col.TargetDest !=
                                        null)
                                    col.TargetDest.m_hp =
                                        0f;
                            }
                        }
                    }
                if (s_phase == Phase.Done)
                {
                    // Tower wreck visuals, no script
                    // re-fire / explosion.
                    if (s_gun != null)
                        s_gun.SetActive(false);
                    if (s_towerBody != null)
                        s_towerBody.SetActive(false);
                    if (s_gone != null)
                        s_gone.SetActive(true);
                    if (s_towerBall != null)
                        s_towerBall.SetActive(false);
                }
                restored = 1;
                Debug.Log(kTag + " [D3Reconcile] " +
                    "lightning phase=" + s_phase +
                    " hot=" + s_hot + " timer=" +
                    s_timer.ToString("F1"));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " restore failed " +
                    "(fail open): " + ex.Message);
                degraded = 1;
            }
        }

        internal static void OnDestroyableDamage(
            Destroyable instance)
        {
            if (s_spec == null || instance == null)
                return;
            // Flight proof a hit landed (Dec 18 2026: no log
            // line existed, so indestructible vs missed was
            // indistinguishable from the log).
            foreach (Collector col in s_spec.Collectors)
                if (col.TargetDest == instance)
                    Debug.Log(kTag + " collector " + col.Name +
                        " target hit, hp left " +
                        instance.m_hp.ToString("0.0"));
            if (s_phase != Phase.Ambient)
                return;
            float d = Vector3.Distance(
                instance.transform.position,
                s_spec.StartSwitchPos);
            if (d > kSwitchRadius)
                return;
            s_hot = true;
            s_phase = Phase.WaitSky;
            s_timer = UnityEngine.Random.Range(
                s_spec.StartMin, s_spec.StartMax);
            Debug.Log(kTag + " start switch hit; bolt cycle " +
                "arms in " + s_timer.ToString("0.0") + " s, " +
                "ambient lightning intensified.");
        }

        private static void Hud(string msg)
        {
            if (string.IsNullOrEmpty(msg))
                return;
            try
            {
                GameplayManager.AddHUDMessage(msg, -1, true);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " HUD failed: " + ex.Message);
            }
        }

        private static void PlayClip(string soundName,
            float volume)
        {
            // Dallas sound name -> poc clip (sound-page wav
            // stem: Lightning -> ltng1, HitEnergy -> HitEnergy).
            string clipName = soundName == "Lightning"
                ? "ltng1" : soundName;
            AudioClip clip;
            if (clipName == null ||
                !s_clips.TryGetValue(clipName, out clip) ||
                clip == null || s_audio == null)
                return;
            try { s_audio.PlayOneShot(clip, volume); }
            catch (Exception ex)
            {
                if (!s_clipFailLogged)
                {
                    s_clipFailLogged = true;
                    Debug.Log(kTag + " clip play failed: " + ex);
                }
            }
        }

        private static bool s_boltFailLogged;
        private static bool s_clipFailLogged;

        // General Dallas aLightningCreate bolts (Dec 23
        // 2026 L4 upload crisscross): same renderer as the
        // flight-proven L3 chain bolts, Dallas params from
        // the sidecar record, lifetime/re-jitter ticked by
        // ScriptState's driver (no lightning_chain record
        // needed). Slide time re-jitters the segments so a
        // 10 s upload bolt crackles instead of freezing.
        private class GeneralBolt
        {
            public GameObject Go;
            public LineRenderer Lr;
            public Vector3 From, To;
            public float Until, NextJitter, SlideS;
            public int Segments;
        }
        private static readonly List<GeneralBolt>
            s_generalBolts = new List<GeneralBolt>();

        internal static void SpawnGeneralBolt(Vector3 from,
            Vector3 to, float lifetimeS, float thickness,
            int numTiles, float slideS, int timesDrawn,
            Color color, string why)
        {
            var spec = new BoltSpec
            {
                LifetimeS = lifetimeS,
                Thickness = thickness,
                NumTiles = Math.Max(1, numTiles),
                SlideS = slideS,
                TimesDrawn = timesDrawn,
                Color = color,
            };
            int before = s_bolts.Count;
            SpawnBolt(from, to, spec, why);
            if (s_bolts.Count == before)
                return;
            GameObject go = s_bolts[s_bolts.Count - 1];
            float until = s_boltUntil[s_boltUntil.Count - 1];
            s_bolts.RemoveAt(s_bolts.Count - 1);
            s_boltUntil.RemoveAt(s_boltUntil.Count - 1);
            LineRenderer lr = go.GetComponent<LineRenderer>();
            s_generalBolts.Add(new GeneralBolt
            {
                Go = go,
                Lr = lr,
                From = from,
                To = to,
                Until = until,
                SlideS = slideS > 0f ? slideS : 0.25f,
                NextJitter = Time.time +
                    (slideS > 0f ? slideS : 0.25f),
                Segments = lr != null
                    ? lr.positionCount - 1 : 8,
            });
            Debug.Log(kTag + " general bolt " + why +
                " life=" + lifetimeS + "s slide=" + slideS +
                "s drawn=" + timesDrawn);
        }

        internal static void TickGeneralBolts()
        {
            for (int i = s_generalBolts.Count - 1; i >= 0; i--)
            {
                GeneralBolt b = s_generalBolts[i];
                if (b.Go == null || Time.time >= b.Until)
                {
                    if (b.Go != null)
                        UnityEngine.Object.Destroy(b.Go);
                    s_generalBolts.RemoveAt(i);
                    continue;
                }
                if (Time.time < b.NextJitter || b.Lr == null)
                    continue;
                b.NextJitter = Time.time + b.SlideS;
                Vector3 dir = b.To - b.From;
                float len = dir.magnitude;
                for (int s = 1; s < b.Segments; s++)
                {
                    float tt = (float)s / b.Segments;
                    Vector3 pos = b.From + dir * tt +
                        UnityEngine.Random.insideUnitSphere *
                        (0.04f * len) *
                        Mathf.Sin(tt * Mathf.PI);
                    b.Lr.SetPosition(s, pos);
                }
            }
        }

        internal static int GeneralBoltCount
        {
            get { return s_generalBolts.Count; }
        }

        private static void SpawnBolt(Vector3 from, Vector3 to,
            BoltSpec spec, string why)
        {
            // Never throw into Tick (Dec 18 2026 flight: a bolt
            // failure retried every frame -- 3416 tick-failed
            // lines, cycle stuck in WaitSky, no bolts). Log the
            // full exception once; the phase machine advances
            // regardless.
            try
            {
            if (spec == null)
                return;
            var go = new GameObject("D3LightningBolt");
            var lr = go.AddComponent<LineRenderer>();
            Shader boltShader =
                PocPreload.ShaderFor("Particles/Additive") ??
                PocPreload.ShaderFor("Particles/Alpha Blended");
            if (boltShader == null)
            {
                if (!s_boltFailLogged)
                {
                    s_boltFailLogged = true;
                    Debug.Log(kTag + " bolt shader missing " +
                        "(Particles/Additive + Alpha Blended " +
                        "both null); bolts skipped.");
                }
                UnityEngine.Object.Destroy(go);
                return;
            }
            lr.material = new Material(boltShader);
            if (s_boltTex != null)
                lr.material.mainTexture = s_boltTex;
            lr.useWorldSpace = true;
            // Thickness is D3 units; x0.20 to metres, floored
            // so the bolt reads at range.
            float width = Math.Max(0.08f,
                spec.Thickness * 0.2f * 0.25f);
            lr.startWidth = width;
            lr.endWidth = width;
            Color col = spec.Color;
            col.a = 0.9f;
            lr.startColor = col;
            lr.endColor = col;
            // NumTiles texture repeats along the bolt;
            // TimesDrawn saturation approximated by alpha.
            lr.textureMode = LineTextureMode.Tile;
            lr.material.mainTextureScale =
                new Vector2(spec.NumTiles, 1f);
            Vector3 dir = to - from;
            float len = dir.magnitude;
            int segments = Math.Max(8,
                Math.Min(48, (int)(len / 2f)));
            lr.positionCount = segments + 1;
            for (int i = 0; i <= segments; i++)
            {
                float t = (float)i / segments;
                Vector3 p = from + dir * t;
                if (i > 0 && i < segments)
                    p += UnityEngine.Random.insideUnitSphere *
                        (0.04f * len) * Mathf.Sin(t * Mathf.PI);
                lr.SetPosition(i, p);
            }
            s_bolts.Add(go);
            s_boltUntil.Add(Time.time + spec.LifetimeS);
            Debug.Log(kTag + " bolt " + why + " " +
                from.ToString("0") + " -> " + to.ToString("0") +
                " len=" + len.ToString("0.0") + "m");
            }
            catch (Exception ex)
            {
                if (!s_boltFailLogged)
                {
                    s_boltFailLogged = true;
                    Debug.Log(kTag + " bolt spawn failed (" +
                        why + "): " + ex);
                }
            }
        }

        private static Vector3 BallPos(Collector col)
        {
            return col.Ball != null
                ? col.Ball.transform.position
                : col.Pos + Vector3.up * 5f;
        }

        private static Vector3 TowerBallPos()
        {
            return s_towerBall != null
                ? s_towerBall.transform.position
                : s_spec.TowerPos + Vector3.up * 8.4f;
        }

        private static Vector3 GunPos()
        {
            return s_gun != null
                ? s_gun.transform.position
                : s_spec.TowerPos + Vector3.up * 6.8f;
        }

        private static bool PlayerShieldPositive(PlayerShip ship)
        {
            // D3 discharge guard: shields > 0. Field name is
            // stock-internal; reflection, fail open (a dead
            // player takes no visible extra hit).
            try
            {
                foreach (FieldInfo f in ship.GetType().GetFields(
                             BindingFlags.Public |
                             BindingFlags.NonPublic |
                             BindingFlags.Instance))
                {
                    if (f.FieldType != typeof(float))
                        continue;
                    string n = f.Name.ToLowerInvariant();
                    if (n.Contains("shield") &&
                        !n.Contains("max"))
                        return (float)f.GetValue(ship) > 0f;
                }
            }
            catch (Exception) { }
            return true;
        }

        private static void KillCollector(Collector col)
        {
            col.Dead = true;
            // D3 death explosion (Dec 20 2026): the target
            // generic dies DF_FIREBALL+DF_BREAKS_APART,
            // instant, no shockwave damage (page impact
            // 0/0/0).  Fireball centred on the antenna head
            // (target/ball), diameter covers target+rod.
            Vector3 boomPos = col.Target != null
                ? col.Target.transform.position : col.Pos;
            if (col.Ball != null)
                boomPos = (boomPos +
                    col.Ball.transform.position) * 0.5f;
            D3DeathExplosion.Spawn(boomPos, 4.5f,
                "collector-" + col.Name);
            // AIGame death: rod blasts away, ball flings up
            // burning, base burns. Particle systems are the
            // named not-done; the visual state change is
            // rod gone + ball fling + target gone.
            if (col.Rod != null)
                col.Rod.SetActive(false);
            if (col.Target != null)
                col.Target.SetActive(false);
            if (col.Ball != null)
            {
                col.Ball.transform.SetParent(null, true);
                col.BallVel = Vector3.up * 6f +
                    UnityEngine.Random.insideUnitSphere * 2f;
                col.BallFlyUntil = Time.time + 4f;
            }
            int alive = 0;
            foreach (Collector c in s_spec.Collectors)
                if (!c.Dead)
                    alive++;
            Debug.Log(kTag + " collector " + col.Name +
                " target destroyed; " + alive + " remaining.");
        }

        private static void BeginTowerDeath()
        {
            s_phase = Phase.Dying;
            s_timer = kDeathDelayS;
            LevelGoals.CompleteExternal(s_spec.GoalTitle);
            Hud(s_spec.SelfDestructMsg);
            PlayClip(s_spec.BoltSound, 1f);
            Debug.Log(kTag + " all collectors dead; goal \"" +
                s_spec.GoalTitle + "\" complete, tower " +
                "scripted death in " + kDeathDelayS + " s.");
        }

        private static void FinishTowerDeath()
        {
            s_phase = Phase.Done;
            // AIGame: gun blasts, ball flings, tower collapses
            // (anim 0-10) to the wreck. Wreck swap + fling
            // here; collapse anim named not-done.
            if (s_gun != null)
                s_gun.SetActive(false);
            if (s_towerBody != null)
                s_towerBody.SetActive(false);
            if (s_gone != null)
                s_gone.SetActive(true);
            if (s_towerBall != null)
            {
                s_towerBall.transform.SetParent(null, true);
                s_towerBall.AddComponent<Rigidbody>();
                Rigidbody rb =
                    s_towerBall.GetComponent<Rigidbody>();
                rb.velocity = Vector3.up * 8f +
                    UnityEngine.Random.insideUnitSphere * 3f;
            }
            // Tower collapse explosion (Dec 20 2026):
            // bigger fireball at the gun/ball; the wreck
            // swap + forcefield drop below are unchanged.
            Vector3 towerBoom = s_gun != null
                ? s_gun.transform.position : GunPos();
            if (s_towerBall != null)
                towerBoom = (towerBoom +
                    s_towerBall.transform.position) * 0.5f;
            D3DeathExplosion.Spawn(towerBoom, 9f, "tower");
            // Center tower upward column (Dec 20 2026,
            // Jason: four collectors explode awesome,
            // center tower just disappeared). D3 scripted
            // death: gun blasts + ball flings + collapse;
            // column of fireballs up the tower + sky bolt
            // back down + shake carries the read. Chain
            // state below unchanged.
            D3DeathExplosion.SpawnColumn(
                s_spec.TowerPos, 14f, 7f, "tower-column");
            SpawnBolt(s_spec.SkyPos, TowerBallPos(),
                s_spec.BoltSky, "tower-death sky bolt");
            PlayClip(s_spec.BoltSound, 1f);
            bool dropped = ForcefieldGates.DropExternal(
                s_spec.FfRoom, s_spec.FfPortal, s_spec.FfPos);
            Hud(s_spec.FfMsg);
            if (s_spec.DestroyScript >= 0)
                ScriptState.FireRootExternal(
                    s_spec.DestroyScript);
            Debug.Log(kTag + " tower collapsed to wreck; " +
                "forcefield " + s_spec.FfRoom + " dropped=" +
                dropped + ", destroy script " +
                s_spec.DestroyScript + " fired.");
        }

        internal static void Tick()
        {
            if (s_spec == null || s_phase == Phase.Idle)
                return;
            float dt = Time.deltaTime;
            // Bolt lifetimes.
            for (int i = s_bolts.Count - 1; i >= 0; i--)
            {
                if (Time.time >= s_boltUntil[i])
                {
                    if (s_bolts[i] != null)
                        UnityEngine.Object.Destroy(s_bolts[i]);
                    s_bolts.RemoveAt(i);
                    s_boltUntil.RemoveAt(i);
                }
            }
            // Collector death watch + ball fling.
            foreach (Collector col in s_spec.Collectors)
            {
                if (!col.Dead && col.TargetDest != null &&
                    (col.Target == null ||
                     !col.Target.activeSelf ||
                     col.TargetDest.m_hp <= 0f))
                    KillCollector(col);
                if (col.Ball != null &&
                    Time.time < col.BallFlyUntil)
                {
                    col.BallVel += Vector3.down * 4f * dt;
                    col.Ball.transform.position +=
                        col.BallVel * dt;
                }
                else if (col.Dead && col.Ball != null &&
                         col.Ball.activeSelf &&
                         col.BallFlyUntil > 0f &&
                         Time.time >= col.BallFlyUntil)
                    col.Ball.SetActive(false);
            }
            if (s_phase == Phase.Done)
                return;
            if (s_phase == Phase.Dying)
            {
                s_timer -= dt;
                if (s_timer <= 0f)
                    FinishTowerDeath();
                return;
            }
            // Ambient sky lightning (aLightningTurnOn):
            // check every check_s, probability per check.
            // Stops once the tower is dying/done (above).
            s_ambientTimer -= dt;
            if (s_ambientTimer <= 0f)
            {
                float check = s_hot
                    ? s_spec.AmbientHotCheckS
                    : s_spec.AmbientCheckS;
                float prob = s_hot
                    ? s_spec.AmbientHotProb
                    : s_spec.AmbientProb;
                s_ambientTimer = check;
                if (UnityEngine.Random.value < prob)
                {
                    SpawnBolt(s_spec.SkyPos, TowerBallPos(),
                        s_spec.BoltSky, "ambient sky");
                    PlayClip(s_spec.BoltSound, 0.5f);
                }
            }
            if (s_phase == Phase.Ambient)
                return;
            s_timer -= dt;
            if (s_timer > 0f)
                return;
            Player player = GameManager.m_local_player;
            PlayerShip ship = player != null
                ? player.c_player_ship : null;
            Vector3 ppos = ship != null
                ? ship.transform.position : Vector3.zero;
            switch (s_phase)
            {
                case Phase.WaitSky:
                {
                    // Script 058: sky -> tower ball.
                    SpawnBolt(s_spec.SkyPos, TowerBallPos(),
                        s_spec.BoltSky, "sky");
                    PlayClip(s_spec.BoltSound, 0.8f);
                    s_phase = Phase.WaitBase;
                    s_timer = s_spec.SkyToBaseS;
                    break;
                }
                case Phase.WaitBase:
                {
                    // Script 063: all targets dead -> goal +
                    // scripted death; else gun -> nearest
                    // surviving collector ball.
                    Collector nearest = null;
                    float best = float.MaxValue;
                    foreach (Collector col in s_spec.Collectors)
                    {
                        if (col.Dead)
                            continue;
                        float d = Vector3.Distance(
                            BallPos(col), ppos);
                        if (d < best)
                        {
                            best = d;
                            nearest = col;
                        }
                    }
                    if (nearest == null)
                    {
                        BeginTowerDeath();
                        break;
                    }
                    s_selected = nearest;
                    SpawnBolt(GunPos(), BallPos(nearest),
                        s_spec.BoltBase, "base->" + nearest.Name);
                    PlayClip(s_spec.BoltSound, 0.8f);
                    s_phase = Phase.WaitDischarge;
                    s_timer = s_spec.BaseToDischargeS;
                    break;
                }
                case Phase.WaitDischarge:
                {
                    // Script 064: ball -> player (damage) or
                    // ground spike.
                    if (s_selected != null && !s_selected.Dead)
                    {
                        float dist = Vector3.Distance(
                            s_selected.Pos, ppos);
                        if (ship != null &&
                            dist < s_spec.RangeM &&
                            PlayerShieldPositive(ship))
                        {
                            SpawnBolt(BallPos(s_selected),
                                ppos, s_spec.BoltDischarge,
                                "discharge->player");
                            PlayClip(s_spec.HitSound, 0.9f);
                            var di = new DamageInfo
                            {
                                owner = null,
                                damage = s_spec.Damage,
                                stun_multiplier = 0f,
                                push_force = 0f,
                                push_torque = 0f,
                                pos = ppos,
                                push_dir = Vector3.zero,
                                type = DamageType.GENERIC,
                                weapon =
                                    ProjPrefab.proj_flak_cannon,
                            };
                            ship.ApplyDamage(di);
                            Debug.Log(kTag + " discharge hit " +
                                "player for " + s_spec.Damage +
                                " at " + dist.ToString("0.0") +
                                " m.");
                        }
                        else
                        {
                            SpawnBolt(BallPos(s_selected),
                                s_selected.GroundPos,
                                s_spec.BoltDischarge,
                                "discharge->ground");
                            PlayClip(s_spec.BoltSound, 0.6f);
                        }
                    }
                    s_phase = Phase.WaitSky;
                    s_timer = UnityEngine.Random.Range(
                        s_spec.DischargeMin,
                        s_spec.DischargeMax);
                    break;
                }
            }
        }
    }

    internal class LightningChainDriver : MonoBehaviour
    {
        private int m_failCount;
        private float m_nextLog;

        private void Update()
        {
            try { LightningChain.Tick(); }
            catch (Exception ex)
            {
                // Full exception (Message alone was empty in
                // the Dec 18 2026 flight log), throttled so a
                // per-frame failure cannot flood the log.
                m_failCount++;
                if (Time.time >= m_nextLog)
                {
                    m_nextLog = Time.time + 10f;
                    Debug.Log("[LightningChain] tick failed x" +
                        m_failCount + ": " + ex);
                }
            }
        }
    }
}
