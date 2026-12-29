// LevelLifecycle.cs -- Phase 3 lifecycle/Harmony contract (Dec 11, 2026).
//
// THE ORDERED LEVEL-LOAD PIPELINE. Before this file, the 27 compiled
// GameplayManager.StartLevel hooks and 9 UserLevelLoader.PostLoadCleanup
// hooks carried no ordering attributes at all (audit Dec 10, section 5
// Phase 3): execution order was reflection-enumeration luck. Every hook
// class now declares [HarmonyPriority(<const below>)] -- higher runs
// earlier -- so the order is encoded here, in one place, instead of
// being left to chance. CORRECTION (Dec 29 2026, weapon museum log
// output_log_20261229_155710): a CLASS-level [HarmonyPriority] is NOT
// honoured by the shipped Harmony (csproj reference 1.2.0.1): the
// museum PocEnsure (class 985) ran AFTER the preload prefixes it was
// meant to precede (missiles preloaded 0/0/0 at log 13801, poc
// explicitly loaded only at 13815, grafted 0/28), and D3Rebind
// (class 990) bound after them too. Method-level priority IS
// honoured (PlayerSecondaries method 460 ran first, ahead of every
// default-400 class-level prefix -- same order in the L6 control
// log). PocEnsure (985) and D3Rebind (990) therefore carry their
// priority on the Prefix METHOD. The remaining class-level bands
// below still encode intent only; campaign order today is the
// discovery order the logs show, and re-banding every hook at once
// is a separate, flight-gated change (named earmark, not this job).
// The one exception is
// GuidebotSteering.StartLevelPatch, deliberately untouched in Phase 3
// (the spawn-to-key perfect flight on live b33f5d51 is the regression
// control): it keeps Harmony's default priority 400, and every other
// StartLevel hook is ordered around it (D3 consumers above 400, stock
// multiplayer hooks below 400).
//
// Phase order on an add-on (custom/D3) level load:
//   1. UserLevelLoader.Awake -> PostLoadCleanup PREFIXES (960..915):
//      snapshot clone materials / prefabs BEFORE the original body
//      clears m_assetDatabaseAssets and unloads bundles; the laser
//      applies/restores here while the poc bundle is still loaded.
//   2. PostLoadCleanup body (stock): activation, bundle unload.
//   3. PostLoadCleanup POSTFIXES (560..530): door skins + prop-door
//      mirror, matcen skin/bot data, reflection-probe disable -- all
//      act on the now-active scene objects.
//   4. GameplayManager.StartLevel PREFIXES, original, then POSTFIXES
//      (900..250): laser lifecycle re-check FIRST (900 -- authoritative
//      stock restore / D3 apply, see LaserLookSound), then D3 scene
//      consumers, sky, nav/beams tickers, GuideBot (400, untouched),
//      stock multiplayer hooks, and -- DEBUG builds only -- probes.
// On a STOCK level load only step 4 runs (UserLevelLoader exists only
// in the add-on scene), which is exactly why the laser restore lives
// at StartLevel as well as PostLoadCleanup: stock loads never see
// PostLoadCleanup (the audit section 4 laser-sound lifecycle bug).
//
// No StartLevel consumer reads another StartLevel consumer's output
// (each scans the scene / sidecar independently; tickers read state
// on later frames), so the bands encode determinism, not a fragile
// dependency chain. The hard dependencies are phase-shaped and
// guaranteed by Harmony itself: prefixes before the original body,
// postfixes after it, PostLoadCleanup before StartLevel.
//
// PROBES (Jason, Dec 10 decision): the nine diagnostic probe files
// (CombinedProbe, ScreenProbe, SkyProbe, LiveLightProbe,
// MaybeFireProbe, MaybeFireFinalizer, DoorProbe, DoorProbe2,
// DoorProbe3) are wrapped in #if DEBUG and exist only in the Debug
// build configuration (csproj: Debug defines DEBUG;TRACE, Release
// defines TRACE only). The shipped Release DLL contains none of
// their types or strings. Their live callers (DoorSkinFix) are
// guarded the same way. GuidebotDebugBeams (F6) and NavEdgeArrow /
// NavRibbon (F5) are editing aids Jason uses in flight and stay in
// Release, default off.
using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    internal static class LevelLifecycle
    {
        // D3Rebind prime (Dec 20 2026 fail-open fix): force
        // the sidecar bind before ANY consumer reads Get(), so
        // a cached refusal / transient defer can never leave
        // one-shot consumers stock for the whole level.
        internal const int PrioPostLoadPrefixRebind = 990;
        // Poc bundle ensure (Dec 29 2026 weapon museum): a bound
        // D3 sidecar level whose .sp references NO poc prefab
        // (museum: stock ITEM entities only) never triggers the
        // engine's poc bundle load, so every preload prefix below
        // caches nothing and all pickup/missile/HUD visuals stand
        // stock (log: bound 72/78, MISS spec x16, grafted 0/28).
        // Load poc explicitly right after the rebind prime,
        // before any preload consumer (960..904). Campaign levels
        // already have poc loaded and skip untouched.
        internal const int PrioPostLoadPrefixPocEnsure = 985;
        // PostLoadCleanup prefixes (snapshot/apply before cleanup body).
        internal const int PrioPostLoadPrefixCustomMaterial = 960;
        internal const int PrioPostLoadPrefixDoorSkin = 950;
        internal const int PrioPostLoadPrefixMatcenSkin = 940;
        internal const int PrioPostLoadPrefixMatcenD3Bot = 930;
        internal const int PrioPostLoadPrefixLaser = 920;
        // Afterburner visual asset preload (bundle still loaded;
        // graft itself runs at StartLevel, priority 823 below).
        internal const int PrioPostLoadPrefixAfterburner = 915;
        internal const int PrioPostLoadPrefixGlobes = 914;
        // Rapidfire clip preload (bundle still loaded).
        internal const int PrioPostLoadPrefixRapidfire = 913;
        // Player-weapons poc preload (Vauss clip; bundle loaded).
        internal const int PrioPostLoadPrefixPlayerWeapons = 912;
        // VatChain poc preload (Dec 17 2026 flight 14:15): the
        // tntswitch/chemicaldroid/chemicalbarrel meshes must be
        // captured while the poc bundle is still loaded; loading
        // at StartLevel found no bundle (actor + levers invisible,
        // stock carriers hidden anyway) -- Jason's vat flight.
        internal const int PrioPostLoadPrefixVatChain = 911;
        internal const int PrioPostLoadPrefixRescueChain = 910;
        internal const int PrioPostLoadPrefixKeys = 909;
        // Pickup coverage graft preload (Dec 18 2026).
        internal const int PrioPostLoadPrefixPickupCoverage = 908;
        // GuideBot Buddybot reskin preload (Dec 22 2026: graft
        // ran after bundle unload, assets missing, s_failed
        // latched; preload+cache while bundle still loaded).
        internal const int PrioPostLoadPrefixGuideBotReskin = 907;
        internal const int PrioPostLoadPrefixSwitchGraft = 906;
        // Superthief skin prefab preload (Dec 22 2026).
        internal const int PrioPostLoadPrefixSuperThief = 905;
        // PocPreload (Dec 22 2026 gate/poc audit): RoomAmbient,
        // TerrainReverb, BotMelee and BotKeyframeDriver loaded
        // clips lazily AFTER PostLoadCleanup unloaded poc --
        // log-proven silent (29 ambient clips missing, 0/3
        // terrain bands, melee clips not in bundle). Targeted
        // sidecar-named preload + shader donors, bundle loaded.
        internal const int PrioPostLoadPrefixPocPreload = 904;
        // PostLoadCleanup postfixes (act on activated scene).
        internal const int PrioPostLoadPostfixReflectionProbeFix = 560;
        internal const int PrioPostLoadPostfixDoorSkin = 550;
        internal const int PrioPostLoadPostfixMatcenSkin = 540;
        // Track F matcen ghost: after skin/light settle.
        internal const int PrioPostLoadPostfixMatcenGhost = 535;
        // Dec 29 envelope barrier: after CageCollision
        // (535) so barrier colliders never enter its
        // bounds-fingerprint match.
        internal const int PrioPostLoadPostfixEnvelopeBarrier = 534;
        internal const int PrioPostLoadPostfixMatcenD3Bot = 530;
        // StartLevel postfixes: laser lifecycle first, then D3
        // consumers, sky, nav/beams; GuideBot default 400 untouched;
        // stock multiplayer below it; probes (DEBUG only) last.
        // D3Rebind StartLevel prime runs before the laser
        // lifecycle check; its verify postfix runs after every
        // D3 consumer (below MP hooks is fine: it only logs,
        // arms the re-assert watcher, and fails closed).
        internal const int PrioStartLevelRebindPrime = 990;
        internal const int PrioStartLevelRebindVerify = 100;
        internal const int PrioStartLevelLaser = 900;
        internal const int PrioStartLevelReflectionProbeFix = 890;
        internal const int PrioStartLevelMaybeFireIndexFix = 880;
        internal const int PrioStartLevelTrapdoor = 870;
        internal const int PrioStartLevelRotatingLights = 860;
        internal const int PrioStartLevelLoginAlarm = 850;
        internal const int PrioStartLevelConsoleMotion = 840;
        internal const int PrioStartLevelScriptedFaceSwaps = 835;
        internal const int PrioStartLevelRoomFog = 832;
        internal const int PrioStartLevelStaticFog = 831;
        internal const int PrioStartLevelSpewerState = 826;
        // Clutter/set-piece placed-object lights (class 10).
        internal const int PrioStartLevelClutterLights = 828;
        internal const int PrioStartLevelRoomPulse = 827;
        internal const int PrioStartLevelLevelGoals = 825;
        internal const int PrioStartLevelScriptState = 822;
        internal const int PrioStartLevelRoomAmbient = 824;
        internal const int PrioStartLevelTerrainReverb = 823;
        internal const int PrioStartLevelAfterburner = 823;
        internal const int PrioStartLevelGlobes = 822;
        internal const int PrioStartLevelPlayerWeapons = 822;
        internal const int PrioStartLevelCircularDoor = 830;
        internal const int PrioStartLevelRobotDamage = 822;
        internal const int PrioStartLevelKeyframes = 821;
        // Clutter ambient-cycle driver (Dec 15 2026 universal
        // animation): binds general-playback keyframe instances
        // with a converter cycle_anim (prisoner guys).
        internal const int PrioStartLevelClutterAnimation = 819;
        internal const int PrioStartLevelKeys = 819;
        internal const int PrioStartLevelItemNanGuard = 818;
        // GlassGuard (Dec 16 2026): bind sidecar glass panes
        // after clutter/NaN guards settle, before texture
        // motion; re-asserts pane visibility/collider state.
        internal const int PrioStartLevelGlassGuard = 817;
        internal const int PrioStartLevelRapidfire = 815;
        // BarrelBlast (Dec 17 2026): bind sidecar barrel_blasts
        // records after GlassGuard/VatChain; no consumer reads
        // its output at load, tickers act on ExplodeNow.
        internal const int PrioStartLevelBarrelBlast = 814;
        // VatChain StartLevel (Dec 17 2026): after GlassGuard
        // bind (817) so SetPaneAlpha sees bound panes; the
        // pending-alpha store in GlassGuard makes this belt and
        // braces, not the only ordering guarantee.
        internal const int PrioStartLevelVatChain = 816;
        internal const int PrioStartLevelRescueChain = 813;
        // Pickup coverage graft/grant (Dec 18 2026): after
        // keys/rapidfire/rescue so their grafts win ties.
        internal const int PrioStartLevelPickupCoverage = 812;
        internal const int PrioStartLevelSwitchGraft = 811;
        internal const int PrioStartLevelFireDamage = 820;
        internal const int PrioStartLevelBlackSteam = 810;
        // DoorActorProps (Dec 26 2026): bind door_props /
        // spawn actor_props after switch grafts settle.
        internal const int PrioStartLevelDoorActorProps = 809;
        internal const int PrioStartLevelTextureMotion = 800;
        internal const int PrioStartLevelSkyboxFix = 790;
        // Dec 29 envelope barrier: after CageCollision
        // StartLevel re-assert (790, same slot as skybox).
        internal const int PrioStartLevelEnvelopeBarrier = 789;
        internal const int PrioStartLevelSkyFarClip = 780;
        internal const int PrioStartLevelSkyLightGate = 770;
        internal const int PrioStartLevelRoom79 = 760;
        internal const int PrioStartLevelNavEdgeArrow = 750;
        internal const int PrioStartLevelGuidebotBeams = 740;
        internal const int PrioStartLevelGuidebotGoalRouter = 735;
        // Dec 27 FPS slice C: entity renderer gate +
        // light budget register after every D3 consumer
        // above has built its grafts/lights, so base
        // visible/enabled state is the settled state.
        internal const int PrioStartLevelEntityGate = 728;
        // GuidebotSteering.StartLevelPatch: default 400, untouched.
        internal const int PrioStartLevelMpAutomap = 390;
        internal const int PrioStartLevelMpTweaks = 380;
        internal const int PrioStartLevelMpTeams = 370;
        internal const int PrioStartLevelMatchModeRace = 360;
        internal const int PrioStartLevelProbeCombined = 300;
        internal const int PrioStartLevelProbeScreen = 290;
        internal const int PrioStartLevelProbeSky = 280;
        internal const int PrioStartLevelProbeLiveLight = 270;
        internal const int PrioStartLevelProbeMaybeFire = 260;
        internal const int PrioStartLevelProbeMaybeFireFinalizer = 250;
    }

    // PocPreload -- targeted poc asset cache (Dec 22 2026).
    // Loads ONLY sidecar-named clips/materials for the four
    // post-unload consumers plus two shader-donor materials
    // (Particles/Additive and Particles/Alpha Blended exist
    // only inside poc; Shader.Find returns null in the shipped
    // game -- 118-shader table verified). Fail-open: a missing
    // asset logs once here and the consumer keeps its existing
    // fail-open path. Cache survives StartLevel/ClearAll; it is
    // refreshed every PostLoadCleanup prefix.
    internal static class PocPreload
    {
        private const string kTag = "[PocPreload]";
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>(
                StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Material>
            s_mats = new Dictionary<string, Material>(
                StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Shader>
            s_shaders = new Dictionary<string, Shader>(
                StringComparer.OrdinalIgnoreCase);

        internal static AudioClip Clip(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            AudioClip clip;
            if (s_clips.TryGetValue(name, out clip) &&
                clip != null)
                return clip;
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
            return null;
        }

        internal static Material MaterialFor(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            Material mat;
            if (s_mats.TryGetValue(name, out mat) && mat != null)
                return mat;
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                mat = bundle.LoadAsset<Material>(name);
                if (mat != null)
                {
                    s_mats[name] = mat;
                    if (mat.shader != null)
                        s_shaders[mat.shader.name] = mat.shader;
                    return mat;
                }
            }
            return null;
        }

        // Shader by name via poc donor cache first (the only
        // place Particles/* shaders exist), Shader.Find second.
        internal static Shader ShaderFor(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            Shader shader;
            if (s_shaders.TryGetValue(name, out shader) &&
                shader != null)
                return shader;
            shader = Shader.Find(name);
            if (shader != null)
                s_shaders[name] = shader;
            return shader;
        }

        // ---- Poc bundle ensure (Dec 29 2026) ----
        // Pure decision, harness-tested: only a bound D3 sidecar
        // level with no poc assets already loaded loads poc.
        internal static string PocBundleDecision(
            bool sidecarBound, bool pocAlreadyLoaded)
        {
            if (!sidecarBound)
                return "skip-unbound";
            if (pocAlreadyLoaded)
                return "skip-already-loaded";
            return "load";
        }

        internal static string PocPlatformDir(string platform)
        {
            if (platform == null)
                return "windows";
            string p = platform.ToLowerInvariant();
            if (p.Contains("osx") || p.Contains("mac"))
                return "osx";
            if (p.Contains("linux"))
                return "linux";
            return "windows";
        }

        // Loose poc beside the level file / beside its zip (the
        // deploy model: both roots carry poc/<platform>/poc).
        internal static string[] PocCandidatePaths(
            string levelFilePath, string zipPath,
            string platformDir)
        {
            var paths = new List<string>();
            foreach (string anchor in
                     new[] { levelFilePath, zipPath })
            {
                if (string.IsNullOrEmpty(anchor))
                    continue;
                string dir = Path.GetDirectoryName(anchor);
                if (string.IsNullOrEmpty(dir))
                    continue;
                string candidate = Path.Combine(dir,
                    Path.Combine("poc",
                        Path.Combine(platformDir, "poc")));
                if (!paths.Contains(candidate))
                    paths.Add(candidate);
            }
            return paths.ToArray();
        }

        private static bool PocAssetsLoaded()
        {
            foreach (AssetBundle bundle in
                     AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null)
                    continue;
                // PocPreload shader-donor material: exists only
                // inside poc (container-verified Dec 22).
                if (bundle.LoadAsset<Material>(
                        "mat_laser_red_1") != null)
                    return true;
            }
            return false;
        }

        internal static void EnsureBundleLoaded()
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            string decision = PocBundleDecision(
                data != null, PocAssetsLoaded());
            if (decision != "load")
                return; // unbound/stock or campaign: untouched
            string platformDir = PocPlatformDir(
                Application.platform.ToString());
            string levelPath = null;
            string zipPath = null;
            try
            {
                if (GameplayManager.Level != null)
                {
                    levelPath = GameplayManager.Level.FilePath;
                    zipPath = GameplayManager.Level.ZipPath;
                }
            }
            catch (Exception) { }
            AssetBundle loaded = null;
            string source = null;
            foreach (string candidate in PocCandidatePaths(
                         levelPath, zipPath, platformDir))
            {
                if (!File.Exists(candidate))
                    continue;
                loaded = AssetBundle.LoadFromFile(candidate);
                if (loaded != null)
                {
                    source = candidate;
                    break;
                }
            }
            if (loaded == null &&
                !string.IsNullOrEmpty(zipPath) &&
                File.Exists(zipPath))
            {
                // Zip-only install: poc rides inside the level
                // zip at poc/<platform>/poc (campaign shape).
                string entry = "poc/" + platformDir + "/poc";
                using (var zip = Ionic.Zip.ZipFile.Read(zipPath))
                {
                    Ionic.Zip.ZipEntry zipEntry = zip[entry];
                    if (zipEntry != null)
                    {
                        using (var ms = new MemoryStream())
                        {
                            zipEntry.Extract(ms);
                            loaded = AssetBundle.LoadFromMemory(
                                ms.ToArray());
                            if (loaded != null)
                                source = zipPath + "!" + entry;
                        }
                    }
                }
            }
            if (loaded != null && PocAssetsLoaded())
            {
                Debug.Log(kTag + " poc bundle explicitly " +
                    "loaded for " + data.LevelTag + " from " +
                    source + " (bound sidecar, no poc-" +
                    "referencing entities in .sp)");
                RerunPreloadsAfterExplicitPocLoad();
            }
            else
                Debug.Log(kTag + " poc bundle load FAILED for " +
                    data.LevelTag + " (fail open; D3 visuals " +
                    "stand stock this level)");
        }

        // Dec 29 2026 weapon-template fix: belt and braces
        // for the class-level-priority miss above. Even with
        // method-level 985, any preload prefix that somehow
        // already ran against the unloaded bundle cached
        // nothing and may have latched a miss (museum log:
        // missiles 0/0/0, ringMat=False, napalm frames=0,
        // globes/keys/rapidfire missing at StartLevel). After
        // an EXPLICIT poc load -- and only then; campaign
        // already-loaded and unbound levels never reach here
        // -- clear the miss latches and rerun the idempotent
        // preloads. Every entry below is merge/reload-safe by
        // construction (ContainsKey guards, clear+reload, or
        // latch re-arm in the preload itself); the normal
        // PostLoadCleanup prefixes running afterwards simply
        // re-confirm the same counts. Each rerun is isolated
        // fail-open so one consumer cannot block the rest.
        internal static void RerunPreloadsAfterExplicitPocLoad()
        {
            Debug.Log(kTag + " rerunning preloads after " +
                "explicit poc load (miss latches cleared): " +
                "PocPreload,PlayerWeapons,PlayerSecondaries," +
                "GuideBot,Switch,ScriptSounds,Vat,Rescue," +
                "Thief,Globes,Keys,Rapidfire");
            RerunOne("PocPreload", delegate { Preload(); });
            RerunOne("PlayerWeapons", delegate {
                PlayerWeapons.ClearMissLatches();
                PlayerWeapons.PreloadAssets();
            });
            RerunOne("PlayerSecondaries", delegate {
                PlayerSecondaries.ClearMissLatches();
                PlayerSecondaries.PreloadAssets();
            });
            RerunOne("GuideBot", delegate {
                GuideBotReskin.Preload();
            });
            RerunOne("Switch", delegate {
                SwitchGraft.Preload();
            });
            RerunOne("ScriptSounds", delegate {
                ScriptSounds.ClearMissLatches();
                ScriptSounds.Preload();
            });
            RerunOne("Vat", delegate {
                VatChain.PreloadPocAssets();
            });
            RerunOne("Rescue", delegate {
                RescueChain.PreloadPocAssets();
            });
            RerunOne("Thief", delegate {
                ThiefSteal.PreloadSkin();
            });
            RerunOne("Globes", delegate {
                D3GlobePickups.PreloadVisualAssets();
            });
            RerunOne("Keys", delegate {
                D3KeyPickups.PreloadVisualAssets();
            });
            RerunOne("Rapidfire", delegate {
                D3Rapidfire.PreloadClips();
            });
            Debug.Log(kTag + " preload rerun complete");
        }

        private static void RerunOne(string name, Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Debug.Log(kTag + " preload rerun " + name +
                    " failed (fail open): " + ex.Message);
            }
        }

        internal static void Preload()
        {
            s_clips.Clear();
            s_mats.Clear();
            s_shaders.Clear();
            var clipNames = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            var matNames = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            // Shader donors (container-verified Dec 22).
            matNames.Add("mat_laser_red_1");
            matNames.Add("mat_weaponfx_explosione_0");
            // Spark consumer material (Dec 23 2026 effects):
            // real D3 bluespark weaponfx material, cached
            // while the poc bundle is loaded.
            matNames.Add("mat_weaponfx_bluespark_0");
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data != null)
            {
                foreach (var rec in data.RoomAmbient)
                    foreach (var snd in rec.Sounds)
                        if (!string.IsNullOrEmpty(snd.Clip))
                            clipNames.Add(snd.Clip);
                foreach (var rec in data.TerrainSounds)
                    if (!string.IsNullOrEmpty(rec.Clip))
                        clipNames.Add(rec.Clip);
                foreach (var rec in data.BotWeapons)
                {
                    var melee = rec.Melee;
                    if (melee == null)
                        continue;
                    foreach (var snd in melee.SwingSounds)
                        if (snd != null &&
                            !string.IsNullOrEmpty(snd.Clip))
                            clipNames.Add(snd.Clip);
                    foreach (var snd in melee.RecoilSounds)
                        if (snd != null &&
                            !string.IsNullOrEmpty(snd.Clip))
                            clipNames.Add(snd.Clip);
                    foreach (string hit in melee.HitSoundClips)
                        if (!string.IsNullOrEmpty(hit))
                            clipNames.Add(hit);
                    if (melee.Burst != null)
                    {
                        if (melee.Burst.Sound != null &&
                            !string.IsNullOrEmpty(
                                melee.Burst.Sound.Clip))
                            clipNames.Add(
                                melee.Burst.Sound.Clip);
                        string ring = BotMelee.RingMaterialName(
                            melee.Burst.ExplodeImage);
                        if (!string.IsNullOrEmpty(ring))
                            matNames.Add(ring);
                    }
                }
                foreach (var kf in data.Keyframes)
                    foreach (var anim in kf.Anims)
                        if (anim.SoundRec != null &&
                            !string.IsNullOrEmpty(
                                anim.SoundRec.Clip))
                            clipNames.Add(anim.SoundRec.Clip);
            }
            int clipsOk = 0;
            foreach (string name in clipNames)
                if (Clip(name) != null)
                    clipsOk++;
            int matsOk = 0;
            foreach (string name in matNames)
                if (MaterialFor(name) != null)
                    matsOk++;
            Debug.Log(kTag + " preload clips=" + clipsOk + "/" +
                clipNames.Count + " mats=" + matsOk + "/" +
                matNames.Count + " shaders=" +
                string.Join(",", new List<string>(
                    s_shaders.Keys).ToArray()) +
                " (PostLoadCleanup prefix, bundle loaded)");
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    public class UserLevelLoader_PostLoadCleanup_PocEnsure
    {
        // Method-level priority (Dec 29 2026): class-level
        // [HarmonyPriority] is ignored by the shipped
        // Harmony -- see the header correction. 985 runs
        // after D3Rebind prime (990, also method-level) and
        // before every default-400 preload prefix.
        [HarmonyPriority(
            LevelLifecycle.PrioPostLoadPrefixPocEnsure)]
        static void Prefix()
        {
            try { PocPreload.EnsureBundleLoaded(); }
            catch (Exception ex)
            {
                Debug.Log("[PocPreload] poc ensure failed " +
                    "(fail open): " + ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(
        LevelLifecycle.PrioPostLoadPrefixPocPreload)]
    public class UserLevelLoader_PostLoadCleanup_PocPreload
    {
        static void Prefix()
        {
            try { PocPreload.Preload(); }
            catch (Exception ex)
            {
                Debug.Log("[PocPreload] preload failed " +
                    "(fail open): " + ex.ToString());
            }
        }
    }
}
