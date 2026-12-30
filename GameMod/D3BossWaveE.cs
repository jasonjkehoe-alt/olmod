// D3BossWaveE.cs -- Dec 30 2026 Wave E boss/HUD/GuideBot
// residue (known-list burndown, staged only).
//
// Boss class = anim-guard building entity (D3Reactors).
// D3 truth (AIGame.cpp Humonculous + table.gam generic /
// weapon pages, scaled 0.20):
//  - Joshbots are attached submodels 2/4, indestructible
//    until the mid-damage taunt (shields < 50%, anim
//    360-420) launches them; Joshbot generic hp 50,
//    max_vel 70 -> 14 m/s, impact_damage 25.
//  - Wall-hit at shields < 80% (anim 101-125): hanging
//    rocks fall; Dallas DroppingRocks scripts then fire
//    TubbsHitBlast themselves when rock Y crosses their
//    guard -- this file only releases gravity and feeds
//    store.ObjectLivePos, the scripts stay Dallas-owned.
//  - Ranged battery HumonBarf: real humonculousblob.OOF
//    projectile, velocity 120 -> 24 m/s, player_damage
//    20, life 6 s, fire sound "Drop bomb". Replaces the
//    abstract gated instant hit (dmg 6, no visual).
//  - Boss sounds are the real D3 clips (embedded
//    botclip_rbthmcl*.wav): intro roar, alert, melee,
//    wall-hit, mid taunt, fake death, fake getup, death,
//    engine loop RbtHmclEngineB (obj sound, vol 0.21,
//    max distance 600 D3 -> 120 m).
//  - Scripted-actor rail speed from table.gam generic
//    max_vel x0.20 (Tugship 30 -> 6 m/s; was invented
//    4 m/s for every actor).
//  - Cinematic camera: Dallas aCinematicSimple/Intro
//    plays a camera path; sidecar cinematic actions
//    carry no extra.path_name (converter emission gap,
//    named earmark), so the camera path is derived
//    generally from paths[] names (camera/cinematic
//    class + target/intro/escape class), logged loud,
//    never a level literal. Own camera component, main
//    camera untouched, restored at duration end.
// No poc changes, no saves, bot bolts untouched.

using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    internal static class D3BossWaveE
    {
        internal const string kTag = "[D3WaveE]";

        // ---- pure decisions (offline harness) ----

        // Wall-hit once when shields cross below 80%.
        internal static bool WallHitDue(float frac,
            bool already)
        {
            return !already && frac > 0f && frac < 0.80f;
        }

        // Taunt + Joshbot launch once below 50%.
        internal static bool TauntLaunchDue(float frac,
            bool already)
        {
            return !already && frac > 0f && frac < 0.50f;
        }

        internal static float ShieldsFrac(float shields,
            float initial)
        {
            if (initial <= 0f) return 0f;
            float f = shields / initial;
            return f < 0f ? 0f : f > 1f ? 1f : f;
        }

        // HumonBarf weapon page: velocity 120 D3,
        // player_damage 20, life 6 s.
        internal static float BlobSpeedMs()
        { return 120f * 0.2f; }
        internal static float BlobDamage() { return 20f; }
        internal static float BlobLifeS() { return 6f; }
        // Weapon size 0.97 D3 is the blob quad; hit
        // radius vs ship centre, flight-judged earmark.
        internal static float BlobHitRadiusM()
        { return 1.4f; }
        internal static bool BlobHit(float distM)
        { return distM <= BlobHitRadiusM(); }

        // Joshbot generic: max_vel 70, impact_damage 25,
        // hp 50.
        internal static float JoshSpeedMs()
        { return 70f * 0.2f; }
        internal static float JoshImpactDamage()
        { return 25f; }
        internal static float JoshHp() { return 50f; }
        internal static float JoshHitRadiusM()
        { return 1.8f; }

        // Scripted-actor rail speed: table.gam generic
        // max_vel x0.20 by gname (general table, the
        // scripted-vehicle class). Unknown gname keeps
        // the prior 4 m/s named earmark.
        internal static float ActorSpeedMs(string gname)
        {
            if (gname == null) return 4f;
            switch (gname.Trim().ToLowerInvariant())
            {
                case "tugship": return 30f * 0.2f;
                case "rescueships": return 75f * 0.2f;
                case "new medical frigate":
                    return 25f * 0.2f;
                case "covertcargoship": return 35f * 0.2f;
                case "tanker w/lt-maps": return 40f * 0.2f;
                case "capturedship": return 40f * 0.2f;
                case "datship": return 20f * 0.2f;
                case "minecart": return 58f * 0.2f;
                default: return 4f;
            }
        }

        // Boss charge speed: generic max_vel 110 x0.2 =
        // 22 m/s is the D3 ceiling; delivered charge
        // stays below it (attack_vel_percent 2.0 is a
        // battery multiplier, not locomotion). Melee
        // charge faster than ranged, death-charge
        // fastest -- prior invented 5/7/9 kept as named
        // feel earmark, bounded by the D3 ceiling.
        internal static float BossChargeSpeedMs(
            int bossMode, int combatMode)
        {
            float s = bossMode == 3 ? 9f
                : combatMode == 1 ? 7f : 5f;
            float ceiling = 110f * 0.2f;
            return s > ceiling ? ceiling : s;
        }

        // Cinematic camera path derivation (pure):
        // camera-class paths only (name carries camera
        // or cinematic); boss target prefers a boss
        // camera, intro prefers an intro camera, escape
        // prefers a multi-node escape camera for long
        // cinematics. Null = no camera path emitted
        // (fail loud at call site, movie chain still
        // runs on Dallas duration).
        internal static string CinematicPathPick(
            string fn, bool targetIsBoss, float durS,
            string[] pathNames, int[] nodeCounts)
        {
            if (pathNames == null) return null;
            string best = null;
            int bestScore = -1;
            for (int i = 0; i < pathNames.Length; i++)
            {
                string n = pathNames[i];
                if (n == null) continue;
                string low = n.ToLowerInvariant();
                if (!low.Contains("camera") &&
                    !low.Contains("cinematic"))
                    continue;
                int score = 0;
                if (targetIsBoss && low.Contains("boss"))
                    score += 10;
                if (fn == "aCinematicIntro" &&
                    low.Contains("intro"))
                    score += 10;
                if (low.Contains("escape"))
                    score += 4;
                int nodes = nodeCounts != null &&
                    i < nodeCounts.Length
                    ? nodeCounts[i] : 1;
                if (durS >= 8f && nodes > 1)
                    score += 3;
                if (durS < 8f && nodes <= 1)
                    score += 1;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = n;
                }
            }
            return best;
        }

        // ---- runtime state ----

        private class Josh
        {
            public GameObject Go;
            public bool Launched;
            public Vector3 Vel;
            public float Hp = JoshHp();
            public int Side; // -1 / +1 arm
        }

        private class Rock
        {
            public string Name;
            public GameObject Go;
            public bool Released;
            public float VelY;
            public bool Landed;
        }

        private class Blob
        {
            public GameObject Go;
            public Vector3 Vel;
            public float Age;
            public GameObject Owner;
        }

        private class BossState
        {
            public string Name;
            public bool WallHitDone;
            public bool TauntDone;
            public List<Josh> Joshbots = new List<Josh>();
            public AudioSource Engine;
            public int LastDeathStage;
            public int LastBossMode;
            public bool AlertPlayed;
        }

        private static readonly Dictionary<string, BossState>
            s_bosses = new Dictionary<string, BossState>();
        private static readonly List<Rock> s_rocks =
            new List<Rock>();
        private static readonly List<Blob> s_blobs =
            new List<Blob>();
        private static GameObject s_driver;
        private static bool s_rocksSpawned;

        // Cinematic camera state.
        private static Camera s_cineCam;
        private static Vector3[] s_cineNodes;
        private static float s_cineT;
        private static float s_cineDur;
        private static string s_cineTarget;
        private static string s_cinePath;

        internal static void OnLevelStart()
        {
            s_bosses.Clear();
            s_rocks.Clear();
            s_blobs.Clear();
            s_rocksSpawned = false;
            StopCinematic("level start");
            if (s_driver == null)
            {
                s_driver = new GameObject("D3WaveEDriver");
                s_driver.AddComponent<D3WaveEDriver>();
            }
            SpawnRocks();
            CensusPriestSigns();
        }

        // GuideBot/Priest ceiling-arrow carrier census:
        // Priestsign objects ride the placed .sp prop
        // (entity_mine_100 / mesh_prop_priestsign, real
        // PriestSign.OOF: key plaque on tripod legs --
        // render proof dec30-wavee-boss-models-render).
        // Log the sidecar census so a flight log proves
        // carrier presence/count; no hand-placed arrows,
        // no double-spawn over the placed prop.
        private static void CensusPriestSigns()
        {
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.Root == null)
                    return;
                int count = 0;
                var names = new List<string>();
                foreach (string section in new[]
                    { "objects", "clutter",
                      "building_objects" })
                {
                    JArray arr = data.Root[section]
                        as JArray;
                    if (arr == null) continue;
                    foreach (JToken tok in arr)
                    {
                        JObject rec = tok as JObject;
                        if (rec == null) continue;
                        string model =
                            (string)rec["model"] ?? "";
                        string gname =
                            (string)rec["gname"] ?? "";
                        if (model.ToLowerInvariant()
                                .Contains("priestsign") ||
                            gname.ToLowerInvariant()
                                .Contains("priestsign"))
                        {
                            count++;
                            names.Add((string)rec["name"]
                                ?? gname);
                        }
                    }
                }
                if (count > 0)
                    Debug.Log(kTag + " Priestsign " +
                        "ceiling-sign carrier census: " +
                        count + " placed [" +
                        string.Join(",", names.ToArray()) +
                        "] model PriestSign.OOF via " +
                        "entity_mine_100 prop; graft data " +
                        "priestsign.oof present=" +
                        (D3Graft.ModelFor(
                            "priestsign.oof") != null) +
                        ".");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " priestsign census " +
                    "failed (fail open): " + ex.Message);
            }
        }

        private static BossState StateFor(string name)
        {
            BossState st;
            if (!s_bosses.TryGetValue(name, out st))
            {
                st = new BossState { Name = name };
                s_bosses[name] = st;
            }
            return st;
        }

        private static void PlayClipAt(string clip,
            Vector3 pos, float volume)
        {
            try
            {
                AudioClip c =
                    BotWeapons.LoadEmbeddedClip(clip);
                if (c == null)
                {
                    Debug.Log(kTag + " clip " + clip +
                        " NOT embedded (named earmark).");
                    return;
                }
                AudioSource.PlayClipAtPoint(c, pos, volume);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " clip " + clip +
                    " failed (fail open): " + ex.Message);
            }
        }

        // Boss wake (AIN_MOVIE_START): intro roar +
        // alert, engine loop, Joshbots attached at the
        // arm offsets (submodels 2/4 class: hull sides,
        // derived from entity dims, no coordinates).
        internal static void OnBossWake(
            D3Reactors.Entity e)
        {
            try
            {
                if (e == null || e.Go == null) return;
                BossState st = StateFor(e.Name);
                Vector3 pos = e.Go.transform.position;
                PlayClipAt("RbtHmclIntroRoar", pos, 1f);
                if (!st.AlertPlayed)
                {
                    st.AlertPlayed = true;
                    PlayClipAt("RbtHmclAlertBTmp", pos, 1f);
                }
                if (st.Engine == null)
                {
                    AudioClip eng = BotWeapons
                        .LoadEmbeddedClip("RbtHmclEngineB");
                    if (eng != null)
                    {
                        st.Engine = e.Go.AddComponent<
                            AudioSource>();
                        st.Engine.clip = eng;
                        st.Engine.loop = true;
                        st.Engine.volume = 0.21f;
                        st.Engine.spatialBlend = 1f;
                        st.Engine.minDistance = 2f;
                        st.Engine.maxDistance = 120f;
                        st.Engine.Play();
                    }
                }
                AttachJoshbots(e, st);
                Debug.Log(kTag + " " + e.Name +
                    " wake sounds intro+alert, engine " +
                    (st.Engine != null ? "looping" :
                     "MISSING") + ", joshbots attached " +
                    st.Joshbots.Count + ".");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " boss wake failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static void AttachJoshbots(
            D3Reactors.Entity e, BossState st)
        {
            if (st.Joshbots.Count > 0 || st.TauntDone)
                return;
            float halfX = Math.Max(2f, e.Size.x * 0.5f);
            foreach (int side in new[] { -1, 1 })
            {
                GameObject go = D3Graft.Build(
                    "joshbot.oof",
                    "D3Joshbot_" + e.Name + "_" +
                    (side < 0 ? "L" : "R"));
                if (go == null)
                {
                    Debug.Log(kTag + " joshbot graft " +
                        "unavailable (named earmark).");
                    continue;
                }
                go.transform.SetParent(e.Go.transform,
                    false);
                go.transform.localPosition = new Vector3(
                    side * halfX, e.Size.y * 0.1f, 0f);
                go.transform.localRotation =
                    Quaternion.identity;
                st.Joshbots.Add(new Josh
                {
                    Go = go,
                    Side = side,
                });
            }
        }

        // Per logic-tick boss residue: wall-hit /
        // taunt thresholds, death-stage sounds.
        internal static void BossTick(
            D3Reactors.Entity e, float shields, float dt)
        {
            try
            {
                if (e == null || e.Go == null) return;
                BossState st = StateFor(e.Name);
                float frac = ShieldsFrac(shields,
                    e.InitialShields);
                Vector3 pos = e.Go.transform.position;
                if (e.BossMode == 2 || e.BossMode == 3)
                {
                    if (WallHitDue(frac, st.WallHitDone))
                    {
                        st.WallHitDone = true;
                        PlayClipAt("RbtHmclIWallHit", pos,
                            1f);
                        ReleaseRocks();
                        Debug.Log(kTag + " " + e.Name +
                            " WALL-HIT shields frac=" +
                            frac.ToString("F2") +
                            " (<0.80): rocks released " +
                            s_rocks.Count + ".");
                    }
                    if (TauntLaunchDue(frac, st.TauntDone))
                    {
                        st.TauntDone = true;
                        PlayClipAt("RbtHmclMidTaunt", pos,
                            1f);
                        LaunchJoshbots(e, st);
                        Debug.Log(kTag + " " + e.Name +
                            " TAUNT shields frac=" +
                            frac.ToString("F2") +
                            " (<0.50): joshbots launched " +
                            st.Joshbots.Count + ".");
                    }
                }
                // Death-stage sounds (fake death / getup /
                // final death), observed transitions only.
                if (e.DeathStage > st.LastDeathStage)
                {
                    st.LastDeathStage = e.DeathStage;
                    bool further = D3Reactors
                        .NextAnimGuard(e.AnimGuards,
                            e.AnimFrame) > 0f;
                    PlayClipAt(further
                        ? "RbtHmclFakeDeath"
                        : "RbtHmclDeath", pos, 1f);
                    Debug.Log(kTag + " " + e.Name +
                        " death stage " + e.DeathStage +
                        " sound " + (further
                            ? "RbtHmclFakeDeath"
                            : "RbtHmclDeath") + ".");
                }
                if (st.LastBossMode == 4 &&
                    e.BossMode == 3)
                {
                    PlayClipAt("RbtHmclFakeGetUp", pos, 1f);
                    Debug.Log(kTag + " " + e.Name +
                        " REVIVE sound RbtHmclFakeGetUp.");
                }
                st.LastBossMode = e.BossMode;
                if (st.Engine != null &&
                    e.BossMode == 4 &&
                    st.Engine.isPlaying)
                    st.Engine.Stop();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " boss tick failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static void LaunchJoshbots(
            D3Reactors.Entity e, BossState st)
        {
            PlayerShip ship = GameManager.m_player_ship;
            foreach (Josh j in st.Joshbots)
            {
                if (j.Go == null || j.Launched) continue;
                Vector3 world = j.Go.transform.position;
                j.Go.transform.SetParent(null, true);
                j.Go.transform.position = world;
                Vector3 to = ship != null
                    ? ship.transform.position - world
                    : e.Go.transform.forward;
                j.Vel = to.normalized * JoshSpeedMs();
                j.Launched = true;
            }
        }

        internal static void OnBossMelee(
            D3Reactors.Entity e)
        {
            if (e != null && e.Go != null)
                PlayClipAt("RbtHmclMelleC",
                    e.Go.transform.position, 1f);
        }

        // Visible ranged projectile (HumonBarf): real
        // blob graft travelling at D3 speed; damage on
        // arrival, not instant. Fire sound Drop bomb.
        internal static void FireBlob(
            D3Reactors.Entity e, Vector3 from,
            Vector3 targetPos)
        {
            try
            {
                GameObject go = D3Graft.Build(
                    "humonculousblob.oof",
                    "D3HumonBarf_" + e.Name);
                if (go == null)
                {
                    Debug.Log(kTag + " blob graft " +
                        "unavailable; ranged shot lost " +
                        "(named earmark, no abstract hit).");
                    return;
                }
                // Blob quad is ~1 D3 unit; scale to a
                // readable projectile (weapon size 0.97
                // D3 -> ~2 m quad, flight-judged).
                go.transform.localScale =
                    Vector3.one * 2f;
                go.transform.position = from;
                Vector3 dir = (targetPos - from)
                    .normalized;
                go.transform.rotation =
                    Quaternion.LookRotation(dir);
                Light light = go.AddComponent<Light>();
                light.type = LightType.Point;
                light.color = new Color(0.25f, 1f, 0.25f);
                light.range = 8.5f * 0.2f * 4f;
                light.intensity = 1.2f;
                s_blobs.Add(new Blob
                {
                    Go = go,
                    Vel = dir * BlobSpeedMs(),
                    Owner = e.Go,
                });
                PlayClipAt("Dropbomb", from, 1f);
                Debug.Log(kTag + " " + e.Name +
                    " RANGED HumonBarf blob fired speed=" +
                    BlobSpeedMs() + " m/s dmg=" +
                    BlobDamage() + " dist=" +
                    Vector3.Distance(from, targetPos)
                        .ToString("F1") + "m.");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " blob fire failed " +
                    "(fail open): " + ex.Message);
            }
        }

        // Hanging rocks: discover generally from Dallas
        // script targets whose gname model is a hanging
        // rock graft; held at placed pos until wall-hit.
        private static void SpawnRocks()
        {
            if (s_rocksSpawned) return;
            s_rocksSpawned = true;
            try
            {
                D3Sidecar.SidecarData data =
                    D3Sidecar.Get();
                if (data == null || data.Root == null)
                    return;
                var modelByGname =
                    new Dictionary<string, string>(
                        StringComparer
                            .OrdinalIgnoreCase);
                foreach (D3BossGraftData.Model m in
                         D3BossGraftData.Models)
                    if (m.Name.ToLowerInvariant()
                            .Contains("hangingrock"))
                        modelByGname[m.Gname] = m.Name;
                var seen = new HashSet<string>();
                FindRockTargets(data.Root, modelByGname,
                    seen);
                if (s_rocks.Count > 0)
                    Debug.Log(kTag + " hanging rocks " +
                        "held: " + s_rocks.Count +
                        " (release on boss wall-hit).");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " rock spawn failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static void FindRockTargets(JToken tok,
            Dictionary<string, string> modelByGname,
            HashSet<string> seen)
        {
            JObject obj = tok as JObject;
            if (obj != null)
            {
                JObject target = obj["target"] as JObject;
                if (target != null)
                {
                    string gname =
                        (string)target["gname"];
                    string name = (string)target["name"];
                    JArray posArr =
                        target["pos"] as JArray;
                    string model;
                    if (gname != null && name != null &&
                        posArr != null &&
                        posArr.Count == 3 &&
                        modelByGname.TryGetValue(gname,
                            out model) &&
                        seen.Add(name))
                    {
                        Vector3 pos = new Vector3(
                            posArr[0].Value<float>(),
                            posArr[1].Value<float>(),
                            posArr[2].Value<float>());
                        GameObject go = D3Graft.Build(
                            model, "D3Rock_" + name);
                        if (go != null)
                        {
                            go.transform.position = pos;
                            s_rocks.Add(new Rock
                            {
                                Name = name,
                                Go = go,
                            });
                            Debug.Log(kTag + " rock " +
                                name + " (" + gname +
                                ") held at " + pos + ".");
                        }
                    }
                }
                foreach (JProperty p in obj.Properties())
                    FindRockTargets(p.Value,
                        modelByGname, seen);
                return;
            }
            JArray arr = tok as JArray;
            if (arr != null)
                foreach (JToken child in arr)
                    FindRockTargets(child, modelByGname,
                        seen);
        }

        private static void ReleaseRocks()
        {
            foreach (Rock r in s_rocks)
                r.Released = true;
        }

        // ---- cinematic camera ----

        internal static void StartCinematic(string fn,
            string args, string targetName, float durS)
        {
            try
            {
                D3Sidecar.SidecarData data =
                    D3Sidecar.Get();
                if (data == null || data.Root == null)
                    return;
                JArray paths = data.Root["paths"]
                    as JArray;
                if (paths == null) return;
                var names = new List<string>();
                var counts = new List<int>();
                foreach (JToken tok in paths)
                {
                    JObject p = tok as JObject;
                    if (p == null) continue;
                    names.Add((string)p["name"]);
                    JArray nodes = p["nodes"] as JArray;
                    counts.Add(nodes != null
                        ? nodes.Count : 0);
                }
                D3Reactors.Entity target =
                    D3Reactors.ByName(targetName);
                bool targetIsBoss = target != null &&
                    target.AnimGuards != null &&
                    target.AnimGuards.Length > 0;
                string pick = CinematicPathPick(fn,
                    targetIsBoss, durS, names.ToArray(),
                    counts.ToArray());
                if (pick == null)
                {
                    Debug.Log(kTag + " cinematic " + fn +
                        " target=" + targetName +
                        " NO camera-class path emitted; " +
                        "camera stays player (named " +
                        "earmark, movie chain on Dallas " +
                        "duration " + durS + "s).");
                    return;
                }
                Vector3[] cineNodes =
                    D3Vehicles.PathNodes(pick);
                if (cineNodes == null ||
                    cineNodes.Length == 0)
                {
                    Debug.Log(kTag + " cinematic path " +
                        pick + " has no nodes; camera " +
                        "stays player.");
                    return;
                }
                s_cineNodes = cineNodes;
                s_cineT = 0f;
                s_cineDur = durS > 0f ? durS : 5f;
                s_cineTarget = targetName;
                s_cinePath = pick;
                EnsureCineCam();
                if (s_cineCam != null)
                    s_cineCam.enabled = true;
                Debug.Log(kTag + " cinematic camera " +
                    fn + " path=" + pick + " nodes=" +
                    cineNodes.Length + " dur=" + s_cineDur +
                    "s target=" + targetName +
                    " args=" + args + ".");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " cinematic camera " +
                    "failed (fail open): " + ex.Message);
            }
        }

        private static void EnsureCineCam()
        {
            if (s_cineCam != null) return;
            var go = new GameObject("D3CinematicCamera");
            s_cineCam = go.AddComponent<Camera>();
            Camera main = Camera.main;
            if (main != null)
            {
                s_cineCam.fieldOfView =
                    main.fieldOfView;
                s_cineCam.nearClipPlane =
                    main.nearClipPlane;
                s_cineCam.farClipPlane =
                    main.farClipPlane;
                s_cineCam.cullingMask =
                    main.cullingMask;
            }
            s_cineCam.depth = 10f;
            s_cineCam.enabled = false;
        }

        private static void StopCinematic(string why)
        {
            if (s_cineCam != null &&
                s_cineCam.enabled)
                Debug.Log(kTag + " cinematic camera " +
                    "off (" + why + ", path=" +
                    s_cinePath + ").");
            if (s_cineCam != null)
                s_cineCam.enabled = false;
            s_cineNodes = null;
            s_cinePath = null;
        }

        // Path position at fraction t (arc-length).
        internal static Vector3 PathPosAt(
            Vector3[] nodes, float t)
        {
            if (nodes == null || nodes.Length == 0)
                return Vector3.zero;
            if (nodes.Length == 1 || t <= 0f)
                return nodes[0];
            if (t >= 1f)
                return nodes[nodes.Length - 1];
            float total = 0f;
            for (int i = 1; i < nodes.Length; i++)
                total += Vector3.Distance(nodes[i - 1],
                    nodes[i]);
            float want = total * t;
            for (int i = 1; i < nodes.Length; i++)
            {
                float seg = Vector3.Distance(
                    nodes[i - 1], nodes[i]);
                if (want <= seg)
                    return Vector3.Lerp(nodes[i - 1],
                        nodes[i],
                        seg > 0f ? want / seg : 0f);
                want -= seg;
            }
            return nodes[nodes.Length - 1];
        }

        // ---- per-frame ----

        internal static void FrameTick(float dt)
        {
            if (dt <= 0f) return;
            try
            {
                TickBlobs(dt);
                TickJoshbots(dt);
                TickRocks(dt);
                TickCinematic(dt);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " frame tick failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static void TickBlobs(float dt)
        {
            PlayerShip ship = GameManager.m_player_ship;
            for (int i = s_blobs.Count - 1; i >= 0; i--)
            {
                Blob b = s_blobs[i];
                if (b.Go == null)
                {
                    s_blobs.RemoveAt(i);
                    continue;
                }
                b.Age += dt;
                Vector3 pos = b.Go.transform.position +
                    b.Vel * dt;
                b.Go.transform.position = pos;
                if (b.Vel.sqrMagnitude > 0.01f)
                    b.Go.transform.rotation =
                        Quaternion.LookRotation(
                            b.Vel.normalized);
                bool done = b.Age >= BlobLifeS();
                if (ship != null && BlobHit(
                        Vector3.Distance(pos,
                            ship.transform.position)))
                {
                    ship.ApplyDamage(new DamageInfo
                    {
                        damage = BlobDamage(),
                        owner = b.Owner,
                        pos = ship.transform.position,
                        type = DamageType.GENERIC,
                        weapon = ProjPrefab.none
                    });
                    Debug.Log(kTag + " HumonBarf blob " +
                        "HIT dmg=" + BlobDamage() +
                        " age=" + b.Age.ToString("F2") +
                        "s.");
                    done = true;
                }
                else if (!done && Physics.Raycast(
                             pos - b.Vel * dt,
                             b.Vel.normalized,
                             b.Vel.magnitude * dt,
                             (1 << 14) | (1 << 17),
                             QueryTriggerInteraction
                                 .Ignore))
                {
                    Debug.Log(kTag + " HumonBarf blob " +
                        "wall impact age=" +
                        b.Age.ToString("F2") + "s.");
                    done = true;
                }
                if (done)
                {
                    UnityEngine.Object.Destroy(b.Go);
                    s_blobs.RemoveAt(i);
                }
            }
        }

        private static void TickJoshbots(float dt)
        {
            PlayerShip ship = GameManager.m_player_ship;
            foreach (BossState st in s_bosses.Values)
            {
                for (int i = st.Joshbots.Count - 1;
                     i >= 0; i--)
                {
                    Josh j = st.Joshbots[i];
                    if (j.Go == null || !j.Launched)
                        continue;
                    Vector3 pos = j.Go.transform.position;
                    if (ship != null)
                    {
                        Vector3 to = ship.transform
                            .position - pos;
                        if (to.magnitude <=
                            JoshHitRadiusM())
                        {
                            ship.ApplyDamage(
                                new DamageInfo
                                {
                                    damage =
                                        JoshImpactDamage(),
                                    owner = j.Go,
                                    pos = ship.transform
                                        .position,
                                    type = DamageType
                                        .GENERIC,
                                    weapon =
                                        ProjPrefab.none
                                });
                            Debug.Log(kTag +
                                " Joshbot impact HIT " +
                                "dmg=" +
                                JoshImpactDamage() +
                                " (ExplodeOnContact).");
                            UnityEngine.Object
                                .Destroy(j.Go);
                            st.Joshbots.RemoveAt(i);
                            continue;
                        }
                        // Homing steer, D3 max_delta_vel
                        // class: turn toward player.
                        Vector3 want = to.normalized *
                            JoshSpeedMs();
                        j.Vel = Vector3.MoveTowards(
                            j.Vel, want,
                            35f * 0.2f * dt * 4f);
                    }
                    pos += j.Vel * dt;
                    j.Go.transform.position = pos;
                    if (j.Vel.sqrMagnitude > 0.01f)
                        j.Go.transform.rotation =
                            Quaternion.LookRotation(
                                j.Vel.normalized);
                }
            }
        }

        private static void TickRocks(float dt)
        {
            ScriptStateCore.Store store =
                ScriptState.StoreExternal();
            foreach (Rock r in s_rocks)
            {
                if (r.Go == null || !r.Released ||
                    r.Landed)
                    continue;
                r.VelY = D3Reactors.GravityStep(
                    r.VelY, dt);
                Vector3 pos = r.Go.transform.position;
                pos.y += r.VelY * dt;
                r.Go.transform.position = pos;
                // Dallas DroppingRocks guards read live
                // object Y; feed it so scripts fire
                // themselves (TubbsHitBlast + shake +
                // sound stay Dallas-owned).
                if (store != null)
                    store.ObjectLivePos[r.Name] =
                        new float[] { pos.x, pos.y, pos.z };
                if (Physics.Raycast(
                        pos + Vector3.up * 2f,
                        Vector3.down, 2.5f,
                        (1 << 14) | (1 << 17),
                        QueryTriggerInteraction.Ignore) &&
                    r.VelY < -2f)
                {
                    r.Landed = true;
                    Debug.Log(kTag + " rock " + r.Name +
                        " landed y=" +
                        pos.y.ToString("F1") + ".");
                }
            }
        }

        private static void TickCinematic(float dt)
        {
            if (s_cineNodes == null || s_cineCam == null)
                return;
            s_cineT += dt;
            float t = s_cineDur > 0f
                ? s_cineT / s_cineDur : 1f;
            if (t >= 1f)
            {
                StopCinematic("duration end");
                return;
            }
            Vector3 pos = PathPosAt(s_cineNodes, t);
            s_cineCam.transform.position = pos;
            Vector3 look;
            D3Reactors.Entity target =
                D3Reactors.ByName(s_cineTarget);
            if (target != null && target.Go != null)
                look = target.Go.transform.position;
            else
            {
                PlayerShip ship =
                    GameManager.m_player_ship;
                look = ship != null
                    ? ship.transform.position
                    : PathPosAt(s_cineNodes,
                        Math.Min(1f, t + 0.05f));
            }
            Vector3 dir = look - pos;
            if (dir.sqrMagnitude > 0.01f)
                s_cineCam.transform.rotation =
                    Quaternion.LookRotation(
                        dir.normalized, Vector3.up);
        }
    }

    internal class D3WaveEDriver : MonoBehaviour
    {
        private void LateUpdate()
        {
            try
            {
                if (LevelSession.InGameplay())
                    D3BossWaveE.FrameTick(
                        Time.deltaTime);
            }
            catch (Exception) { }
        }
    }
}
