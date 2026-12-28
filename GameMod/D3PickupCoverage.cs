using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Shared sidecar pickup matching (pickup coverage Dec 18
    // 2026). One helper for every pickup consumer: nearest
    // record within the gate radius, accepted only when it
    // beats the runner-up by kMargin (0.5 m, mirroring the
    // converter sidecar rule) or sits essentially exact
    // (<= kExactRadius, identity certain by position even in
    // a tight cluster). Ambiguous matches refuse and log
    // MISS with nearest name + distances: never graft/grant
    // over a wrong identity in a displaced cluster (recon
    // G5: old nearest-only, ties last-wins, cross-bound).
    internal static class PickupMatch
    {
        internal const float kGateRadius = 2.0f;
        internal const float kMargin = 0.5f;
        internal const float kExactRadius = 0.25f;

        internal class Result
        {
            public D3Sidecar.PickupRecord Record; // accepted
            public D3Sidecar.PickupRecord Nearest; // raw nearest
            public float NearestDist = -1f;
            public float RunnerDist = -1f;
            public bool Ambiguous;
        }

        // Pure decision (offline-verifier driven).
        internal static bool DecideAccept(float nearestDist,
            float runnerDist, float gateRadius)
        {
            if (nearestDist < 0f || nearestDist > gateRadius)
                return false;
            if (nearestDist <= kExactRadius)
                return true;
            if (runnerDist < 0f)
                return true;
            return runnerDist - nearestDist >= kMargin;
        }

        internal static Result Match(
            D3Sidecar.SidecarData data, Vector3 pos,
            float gateRadius,
            Func<D3Sidecar.PickupRecord, bool> filter)
        {
            Result r = new Result();
            if (data == null || data.Pickups == null)
                return r;
            foreach (D3Sidecar.PickupRecord rec in data.Pickups)
            {
                if (filter != null && !filter(rec))
                    continue;
                float d = Vector3.Distance(rec.Pos, pos);
                if (r.Nearest == null || d < r.NearestDist)
                {
                    r.RunnerDist = r.NearestDist;
                    r.Nearest = rec;
                    r.NearestDist = d;
                }
                else if (r.RunnerDist < 0f ||
                         d < r.RunnerDist)
                {
                    r.RunnerDist = d;
                }
            }
            if (r.Nearest != null &&
                r.NearestDist <= gateRadius)
            {
                if (DecideAccept(r.NearestDist, r.RunnerDist,
                        gateRadius))
                    r.Record = r.Nearest;
                else
                    r.Ambiguous = true;
            }
            return r;
        }

        internal static string Describe(Result r)
        {
            if (r == null || r.Nearest == null)
                return "nearest=null";
            return "nearest=" +
                (r.Nearest.D3Name ?? "null") + "@" +
                r.NearestDist.ToString("F2") + "m runner@" +
                (r.RunnerDist < 0f
                    ? "none"
                    : r.RunnerDist.ToString("F2") + "m") +
                (r.Ambiguous ? " AMBIGUOUS" : "");
        }
    }

    // Universal D3 pickup graft + grant consumer (pickup
    // coverage Dec 18 2026, recon G2/G3/G4). Identities that
    // rode stock carriers at 1x with wrong/no grant --
    // cloak/invisible/invuln, converter, fullmap, chaff,
    // data cartridge, buddy x6, headlight, prox/seeker/
    // betty countermeasures -- plus primary/gunboy/
    // superlaser pickup visuals (stock carrier 2x, no D3
    // graft) now graft their real D3 model at the universal
    // 2x (keys stay 1x in D3KeyPickups; stock carriers 1x
    // via PickupVisualScale) and grant their D3 effect.
    //
    // Asset contract (poc child): mesh_<key>_item[_subN] +
    // mat_<key>_item[_subN]_<i>, key = lowercase no-space
    // identity. Candidate keys per spec also include the
    // normalized sidecar d3_name (fusioncannon, headlight-
    // powerup, gunboypowerup...) so either naming binds;
    // submodels discovered contiguously from sub0, non-sub
    // mesh_<key>_item accepted (superlaser precedent).
    // Missing assets: stock stands, MISS logged, fail open.
    //
    // Grants (D3 truth): cloak/invuln 30 s (D3 manual);
    // converter E2S inventory, auto-convert 20 energy/s at
    // 2:1 above 100 energy (player.h CONVERTER_RATE/SCALE;
    // D3 is hold-key, auto is the named deviation -- no
    // spare input binding); fullmap reveals automap;
    // headlight unlocks headlights; chaff/seeker/prox/betty
    // countermeasure counts recorded here and deployed by
    // D3Countermeasures (Dec 22 2026 wheel-to-pick /
    // button-to-drop; D3 grants/caps multisafe.cpp
    // HandleCounterMeasurePowerups); buddy GuideBot
    // upgrades recorded
    // (no GuideBot upgrade consumer exists -- named); data
    // cartridge + all mission items (class 11: seismic/
    // virus/rgcartridge/covert/camera/landpoint/data-
    // interface/bypass) mission-inventory flag + message.
    // Primaries/
    // gunboy/superlaser grants stay with PlayerWeapons/
    // LaserPickupUpgrade (graft only here). Thief: converter
    // accessory wired into ThiefSteal (was inert); cloak/
    // invuln/headlight/automap already stealable there.
    // Counter counts re-derive from the world at
    // StartLevel (placed minus present, Gunboy rule) and
    // campaign-carry (CampaignCarry DerivedCounter-
    // measures bit); other state resets at StartLevel.
    internal static class D3PickupCoverage
    {
        private const string kTag = "[D3PickupCov]";
        internal const string kVisualChildName =
            "D3PickupVisual";
        internal const float kCloakSeconds = 30f;
        internal const float kInvulnSeconds = 30f;
        internal const float kConverterRate = 20f;
        internal const float kConverterScale = 2f;
        internal const float kConverterFloor = 100f;
        internal const float kShieldMax = 200f;

        internal const int kGrantStock = 0;
        internal const int kGrantCloak = 1;
        internal const int kGrantInvuln = 2;
        internal const int kGrantConverter = 3;
        internal const int kGrantFullmap = 4;
        internal const int kGrantCounter = 5;
        internal const int kGrantMission = 6;
        internal const int kGrantBuddy = 7;
        internal const int kGrantHeadlight = 8;

        internal class Spec
        {
            public string Id; // canonical lowercase-no-space
            public string[] D3Names; // sidecar aliases
            public string[] Keys; // asset key candidates
            public int Grant;
            public int Count; // countermeasure default count
            public string Hud;
        }

        private static Spec S(string id, int grant, int count,
            string hud, string[] names, string[] keys)
        {
            return new Spec { Id = id, Grant = grant,
                Count = count, Hud = hud, D3Names = names,
                Keys = keys };
        }

        // Pure table (offline-verifier driven).
        internal static readonly Spec[] kSpecs =
        {
            S("cloak", kGrantCloak, 0, "Cloaking Device",
                new[] { "Cloak" }, new[] { "cloak" }),
            S("invisiblepowerup", kGrantCloak, 0,
                "Cloaking Device",
                new[] { "Invisiblepowerup" },
                new[] { "invisiblepowerup" }),
            S("invulnerability", kGrantInvuln, 0,
                "Invulnerability",
                new[] { "Invulnerability" },
                new[] { "invulnerability" }),
            S("converter", kGrantConverter, 0,
                "Energy to Shield Converter",
                new[] { "Converter" }, new[] { "converter" }),
            S("fullmap", kGrantFullmap, 0, "Full Map",
                new[] { "Fullmap", "ThiefAutoMap" },
                new[] { "fullmap" }),
            // D3 grant +4 cap 12 (multisafe.cpp:2803-2812);
            // was +10 uncapped before Dec 22 2026.
            S("chaff", kGrantCounter, 4, "Chaff",
                new[] { "Chaff" }, new[] { "chaff" }),
            S("datacartridge", kGrantMission, 0,
                "Data Cartridge",
                new[] { "Data Cartridge" },
                new[] { "datacartridge" }),
            // Mission-item inventory (class 11, Dec 22 2026):
            // every MISSION_ITEM_IDENTITIES identity now has
            // a spec, so none rides the stock ENERGY grant.
            // Poc item meshes for these eight are not staged
            // yet (named earmark, poc rebuild); graft misses
            // fail open to the stock carrier visual at 1x,
            // the grant + HUD message are the consumer.
            S("seismicdisruptor", kGrantMission, 0,
                "Seismic Disruptor",
                new[] { "Seismic Disruptor" },
                new[] { "seismicdisruptor" }),
            S("virussample", kGrantMission, 0,
                "Virus Sample",
                new[] { "Virus Sample" },
                new[] { "virussample" }),
            S("rgcartridge", kGrantMission, 0,
                "RG Cartridge",
                new[] { "Rgcartridge" },
                new[] { "rgcartridge" }),
            S("coverttransmitter", kGrantMission, 0,
                "Covert Transmitter",
                new[] { "Covert Transmitter" },
                new[] { "coverttransmitter" }),
            S("cameramonitor", kGrantMission, 0,
                "Camera Monitor",
                new[] { "Camera Monitor" },
                new[] { "cameramonitor" }),
            S("landpoint", kGrantMission, 0,
                "Landpoint",
                new[] { "Landpoint" },
                new[] { "landpoint" }),
            S("datainterface", kGrantMission, 0,
                "Data Interface",
                new[] { "Data Interface" },
                new[] { "datainterface" }),
            S("bypassconnector", kGrantMission, 0,
                "Bypass Connector",
                new[] { "Bypass Connector" },
                new[] { "bypassconnector" }),
            // Dec 22 overnight grind5: last unknown_pickup
            // identities (census all15: unknown 6 -> 0).
            // These rode fallback_energy / heuristic
            // carriers with a stock energy/cyclone grant
            // and no mission flag or Dallas feed.
            S("reconinterface", kGrantMission, 0,
                "Recon Interface",
                new[] { "Recon Interface" },
                new[] { "reconinterface" }),
            S("emitterlens", kGrantMission, 0,
                "Emitter Lens",
                new[] { "Emitter Lens" },
                new[] { "emitterlens" }),
            S("antivirusprogram", kGrantMission, 0,
                "Anti-Virus Program",
                new[] { "Anti-Virus Program" },
                new[] { "antivirusprogram" }),
            S("fuse", kGrantMission, 0,
                "Fuse",
                new[] { "Fuse" },
                new[] { "fuse" }),
            S("memoryplasma", kGrantMission, 0,
                "Memory Plasma Blob",
                new[] { "Memoryplasma" },
                new[] { "memoryplasma" }),
            S("buddyextinguisher", kGrantBuddy, 0,
                "GuideBot Fire Extinguisher",
                new[] { "Buddyextinguisher" },
                new[] { "buddyextinguisher" }),
            S("buddyantivirus", kGrantBuddy, 0,
                "GuideBot Anti-Virus",
                new[] { "buddyantivirus" },
                new[] { "buddyantivirus" }),
            S("buddyassist", kGrantBuddy, 0,
                "GuideBot Guardian",
                new[] { "buddyassist" },
                new[] { "buddyassist" }),
            S("buddycontrol", kGrantBuddy, 0,
                "GuideBot Control",
                new[] { "buddycontrol" },
                new[] { "buddycontrol" }),
            S("buddyspeed", kGrantBuddy, 0,
                "GuideBot Accelerator",
                new[] { "buddyspeed" },
                new[] { "buddyspeed" }),
            S("buddywingnut", kGrantBuddy, 0,
                "GuideBot Wingnut",
                new[] { "buddywingnut" },
                new[] { "buddywingnut" }),
            S("headlight", kGrantHeadlight, 0, "Headlight",
                new[] { "HeadlightPowerup", "Headlight" },
                new[] { "headlight", "headlightpowerup" }),
            // D3 grant +4 cap 12 (multisafe.cpp:2947-2956);
            // was +1 uncapped before Dec 22 2026.
            S("proxminepowerup", kGrantCounter, 4,
                "Proximity Mine",
                new[] { "ProxMinePowerup" },
                new[] { "proxminepowerup" }),
            S("seeker3pack", kGrantCounter, 3,
                "Seeker Mines",
                new[] { "Seeker3pack" },
                new[] { "seeker3pack" }),
            S("betty4pack", kGrantCounter, 4,
                "Bouncing Betties",
                new[] { "Betty4pack" },
                new[] { "betty4pack" }),
            S("fusion", kGrantStock, 0, null,
                new[] { "Fusioncannon", "Fusion" },
                new[] { "fusion", "fusioncannon" }),
            S("microwave", kGrantStock, 0, null,
                new[] { "Microwave", "Microwavecannon" },
                new[] { "microwave", "microwavecannon" }),
            S("napalm", kGrantStock, 0, null,
                new[] { "Napalm", "Napalmgun" },
                new[] { "napalm", "napalmgun" }),
            S("omega", kGrantStock, 0, null,
                new[] { "Omegacannon", "Omega" },
                new[] { "omega", "omegacannon" }),
            S("plasma", kGrantStock, 0, null,
                new[] { "Plasmacannon", "Plasma" },
                new[] { "plasma", "plasmacannon" }),
            S("vauss", kGrantStock, 0, null,
                new[] { "Vauss" },
                new[] { "vauss", "vausspowerup" }),
            S("massdriver", kGrantStock, 0, null,
                new[] { "MassDriver" },
                new[] { "massdriver" }),
            S("emd", kGrantStock, 0, null,
                new[] { "EMDlauncher", "EMD" },
                new[] { "emd", "emdlauncher" }),
            S("gunboy", kGrantStock, 0, null,
                new[] { "GunboyPowerup" },
                new[] { "gunboy", "gunboypowerup" }),
            S("superlaser", kGrantStock, 0, null,
                new[] { "Superlaser" },
                new[] { "superlaser" }),
        };

        internal static string Normalize(string name)
        {
            if (name == null)
                return null;
            return name.Replace(" ", "").ToLowerInvariant();
        }

        // Pure identity decision: spec for a sidecar d3_name,
        // null for any other identity (never graft over).
        internal static Spec DecideSpec(string recordD3Name)
        {
            if (recordD3Name == null)
                return null;
            foreach (Spec spec in kSpecs)
                foreach (string name in spec.D3Names)
                    if (string.Equals(name, recordD3Name,
                            StringComparison.OrdinalIgnoreCase))
                        return spec;
            return null;
        }

        // Pure countermeasure count: sidecar ammo_count wins
        // when positive, else the table default. Table
        // defaults are the D3 grants (multisafe.cpp
        // HandleCounterMeasurePowerups: chaff +4, prox +4,
        // seeker +3, betty +4; ammo_count is 0 in live
        // sidecars, so the table is the live path).
        internal static int DecideCount(Spec spec,
            int ammoCount)
        {
            if (spec == null)
                return 0;
            return ammoCount > 0 ? ammoCount : spec.Count;
        }

        // Pure converter math (Player.cpp DoEnergyToShields):
        // energy spent this tick.
        internal static float ConverterEnergySpent(
            float energy, float shields, float dt)
        {
            if (energy <= kConverterFloor ||
                shields >= kShieldMax || dt <= 0f)
                return 0f;
            float amount = dt * kConverterRate;
            amount = Math.Min(amount,
                energy - kConverterFloor);
            amount = Math.Min(amount,
                (kShieldMax - shields) * kConverterScale);
            return Math.Max(0f, amount);
        }

        private class LoadedSpec
        {
            public Spec Spec;
            public string KeyUsed;
            public Mesh[] Meshes;
            public Material[][] Materials;
        }

        private static readonly Dictionary<string, LoadedSpec>
            s_loaded = new Dictionary<string, LoadedSpec>();
        private static readonly HashSet<string> s_missLogged =
            new HashSet<string>();
        private static readonly HashSet<int> s_itemLogged =
            new HashSet<int>();
        private static GameObject s_driver;
        private static D3Sidecar.SidecarData s_data;

        // Recorded grant state (reset per level).
        private static bool s_hasConverter;
        private static bool s_fullmap;
        private static readonly Dictionary<string, int>
            s_counters = new Dictionary<string, int>();
        private static readonly HashSet<string> s_buddy =
            new HashSet<string>();
        private static readonly HashSet<string> s_mission =
            new HashSet<string>();

        internal static bool HasBuddy(string id)
        {
            return s_buddy.Contains(id);
        }

        // Mission-item inventory query (class 11): spec id
        // form (seismicdisruptor, rgcartridge, ...).
        internal static bool HasMission(string id)
        {
            return id != null && s_mission.Contains(id);
        }

        internal static bool HasConverter
        {
            get { return s_hasConverter; }
        }

        internal static bool StealConverter()
        {
            if (!s_hasConverter)
                return false;
            s_hasConverter = false;
            Debug.Log(kTag + " converter stolen by thief");
            return true;
        }

        internal static void ReturnConverter()
        {
            s_hasConverter = true;
            Debug.Log(kTag + " converter returned by thief");
        }

        internal static string StateSummary()
        {
            string s = "converter=" + s_hasConverter +
                " fullmap=" + s_fullmap + " buddy=[" +
                string.Join(",", new List<string>(
                    s_buddy).ToArray()) + "] mission=[" +
                string.Join(",", new List<string>(
                    s_mission).ToArray()) + "] counters={";
            foreach (KeyValuePair<string, int> kv in s_counters)
                s += kv.Key + ":" + kv.Value + " ";
            return s + "}";
        }

        // ---- Countermeasure count API (Dec 22 2026) ----
        // Storage stays here (s_counters keyed by spec id);
        // D3Countermeasures owns the type table, caps and
        // deploy. Cap math is D3 partial-grant: added =
        // min(grant, cap - held); pickup consumed iff
        // added >= 1 (multisafe.cpp:2800-2983).

        internal static int CounterCount(string specId)
        {
            int cur;
            return specId != null &&
                s_counters.TryGetValue(specId, out cur)
                ? cur : 0;
        }

        internal static void SetCounter(string specId,
            int count)
        {
            if (specId == null)
                return;
            s_counters[specId] = Math.Max(0, count);
        }

        internal static bool TryConsumeCounter(string specId)
        {
            int cur = CounterCount(specId);
            if (cur <= 0)
                return false;
            s_counters[specId] = cur - 1;
            return true;
        }

        // Pure grant decision: new total after a capped
        // partial grant; added = result - held.
        internal static int CounterGrant(int held, int cap,
            int grant)
        {
            return Math.Min(cap,
                Math.Max(0, held) + Math.Max(0, grant));
        }

        // Campaign carry order: chaff, prox, seeker, betty
        // (D3Countermeasures type order minus Gunboy, whose
        // count rides PlayerWeapons carry as before).
        internal static readonly string[] kCounterIds =
        {
            "chaff", "proxminepowerup", "seeker3pack",
            "betty4pack",
        };

        internal static int[] CampaignSnapshotCounters()
        {
            int[] counts = new int[kCounterIds.Length];
            for (int i = 0; i < kCounterIds.Length; i++)
                counts[i] = CounterCount(kCounterIds[i]);
            return counts;
        }

        // Merge max(derived, carried) capped at 12 (D3 cap
        // for all four, multisafe.cpp). Returns summary.
        internal static string CampaignRestoreCounters(
            int[] carried)
        {
            string s = "";
            for (int i = 0; i < kCounterIds.Length; i++)
            {
                int carry = carried != null &&
                    i < carried.Length ? carried[i] : 0;
                int merged = Math.Min(
                    D3Countermeasures.kCounterCap,
                    Math.Max(CounterCount(kCounterIds[i]),
                        carry));
                s_counters[kCounterIds[i]] = merged;
                s += kCounterIds[i] + "=" + merged + " ";
            }
            return s.Trim();
        }

        // ---- Mission inventory save/restore/derive ----
        // (Dec 22 2026 cartridge/thief slice) Mission
        // items lived only in s_mission statics: save
        // after Acquire, load, and the cartridge was gone
        // from mission + Dallas inventory, so Place could
        // never arm. Persist spec ids in D3Identity;
        // Dallas names/flags/fired roots persist via
        // ScriptState. Pre-fix saves derive from the
        // world (placed minus present, counter rule):
        // a collected mission pickup is absent, a
        // ghosted one (Final Cartridge) is present with
        // its trigger disabled, so derivation pos-matches
        // the right Dallas object.
        internal static string[] MissionSnapshot()
        {
            return new List<string>(s_mission).ToArray();
        }

        internal static string MissionRestore(string[] ids)
        {
            if (ids == null)
                return "";
            foreach (string id in ids)
                if (!string.IsNullOrEmpty(id))
                    s_mission.Add(id);
            return string.Join(",", ids);
        }

        private static void DeriveMission(
            D3Sidecar.SidecarData data)
        {
            try
            {
                // Save-load only: on a fresh start every
                // placed mission pickup is in the world,
                // and a binding/chunk miss must never
                // false-derive a held cartridge.
                bool loadingSave = false;
                try
                {
                    loadingSave =
                        GameplayManager.IsLoadingSave;
                }
                catch (Exception) { }
                if (!loadingSave)
                    return;
                string levelTag = null;
                try
                {
                    levelTag = GameplayManager.Level.FileName;
                }
                catch (Exception) { }
                PickupIdentity.BindAll(data, levelTag);
                int derived = 0;
                foreach (D3Sidecar.PickupRecord rec
                         in data.Pickups)
                {
                    Spec spec = DecideSpec(rec.D3Name);
                    if (spec == null ||
                        (spec.Grant != kGrantMission &&
                         spec.Grant != kGrantBuddy))
                        continue;
                    if (PickupIdentity.RecordPresent(rec))
                        continue;
                    // Stronger present check: any live
                    // Item at the placed position (bound
                    // or not, ghosted renderers off) is
                    // present, not collected.
                    bool itemThere = false;
                    foreach (Item it in UnityEngine.Object
                                 .FindObjectsOfType<Item>())
                        if (it != null &&
                            Vector3.Distance(
                                it.transform.position,
                                rec.Pos) <= 3.5f)
                        {
                            itemThere = true;
                            break;
                        }
                    if (itemThere)
                        continue;
                    // Absent placed mission pickup =
                    // collected before the save. Feed the
                    // exact Dallas object at this record
                    // position (Original, not Final).
                    if (spec.Grant == kGrantMission)
                        s_mission.Add(spec.Id);
                    else
                        s_buddy.Add(spec.Id);
                    derived++;
                    Debug.Log(kTag + " mission derived " +
                        spec.Id + " at " + rec.Pos +
                        " (placed pickup absent; " +
                        "save-load restore)");
                    ScriptState.OnMissionItemGranted(
                        spec.Id, spec.D3Names, rec.Pos, true,
                        "derived");
                }
                if (derived > 0)
                    Debug.Log(kTag + " mission derivation: " +
                        derived + " item(s) restored from " +
                        "world; state: " + StateSummary());
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " DeriveMission failed " +
                    "(fail open): " + ex.Message);
            }
        }

        // Deployed-visual accessor (Dec 22 2026): the
        // pickup item meshes/materials for a spec id, for
        // D3Countermeasures deployed objects. Named
        // earmark: pickup model stands in for the deployed
        // D3 model (ProxMine.OOF / Seeker.oof / Betty.OOF /
        // Chaff.oof are not in the poc bundle; a poc slice
        // swaps them later). False = caller falls back to
        // a sphere and logs MISS, never invisible-silent.
        internal static bool TryGetDeployedVisual(
            string specId, out Mesh[] meshes,
            out Material[][] materials)
        {
            meshes = null;
            materials = null;
            if (specId == null)
                return false;
            LoadVisualAssets();
            LoadedSpec loaded;
            if (!s_loaded.TryGetValue(specId, out loaded))
                return false;
            meshes = loaded.Meshes;
            materials = loaded.Materials;
            return meshes != null && meshes.Length > 0;
        }

        // Load-attempt cache (Dec 22 session leak): the
        // permanently-missing specs made every 1 s rescan
        // re-probe every bundle and re-log the summary
        // (1,539 lines/level). Only re-probe when the
        // loaded-bundle set changes; log only on change.
        private static int s_loadAttemptBundles = -1;
        private static int s_loadLoggedCount = -1;

        internal static void PreloadVisualAssets()
        {
            s_loaded.Clear();
            s_missLogged.Clear();
            s_loadAttemptBundles = -1;
            s_loadLoggedCount = -1;
            LoadVisualAssets();
        }

        internal static void SessionReset()
        {
            s_data = null;
            s_hasConverter = false;
            s_fullmap = false;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
        }

        private static bool TryLoadKey(AssetBundle bundle,
            Spec spec, string key, out LoadedSpec loaded)
        {
            loaded = null;
            var meshes = new List<Mesh>();
            var mats = new List<Material[]>();
            for (int sub = 0; sub < 24; sub++)
            {
                Mesh mesh = bundle.LoadAsset<Mesh>(
                    "mesh_" + key + "_item_sub" + sub);
                if (mesh == null)
                    break;
                if (mesh.subMeshCount == 0)
                    return false;
                var m = new Material[mesh.subMeshCount];
                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    m[i] = bundle.LoadAsset<Material>(
                        "mat_" + key + "_item_sub" + sub +
                        "_" + i);
                    if (m[i] == null)
                        return false;
                }
                meshes.Add(mesh);
                mats.Add(m);
            }
            if (meshes.Count == 0)
            {
                Mesh mesh = bundle.LoadAsset<Mesh>(
                    "mesh_" + key + "_item");
                if (mesh == null || mesh.subMeshCount == 0)
                    return false;
                var m = new Material[mesh.subMeshCount];
                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    m[i] = bundle.LoadAsset<Material>(
                        "mat_" + key + "_item_" + i);
                    if (m[i] == null)
                        return false;
                }
                meshes.Add(mesh);
                mats.Add(m);
            }
            loaded = new LoadedSpec { Spec = spec,
                KeyUsed = key, Meshes = meshes.ToArray(),
                Materials = mats.ToArray() };
            return true;
        }

        private static bool LoadVisualAssets()
        {
            if (s_loaded.Count == kSpecs.Length)
                return true;
            try
            {
                int bundleCount = 0;
                foreach (AssetBundle b in
                         AssetBundle.GetAllLoadedAssetBundles())
                    if (b != null)
                        bundleCount++;
                if (bundleCount == s_loadAttemptBundles &&
                    s_loaded.Count > 0)
                    return true; // already probed this set
                s_loadAttemptBundles = bundleCount;
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    if (bundle == null)
                        continue;
                    foreach (Spec spec in kSpecs)
                    {
                        if (s_loaded.ContainsKey(spec.Id))
                            continue;
                        foreach (string key in spec.Keys)
                        {
                            LoadedSpec loaded;
                            if (TryLoadKey(bundle, spec, key,
                                    out loaded))
                            {
                                s_loaded[spec.Id] = loaded;
                                Debug.Log(kTag + " spec " +
                                    spec.Id + " loaded key=" +
                                    key + " subs=" +
                                    loaded.Meshes.Length +
                                    " bundle='" + bundle.name +
                                    "'");
                                break;
                            }
                        }
                    }
                }
                if (s_loaded.Count > 0 &&
                    s_loaded.Count != s_loadLoggedCount)
                {
                    s_loadLoggedCount = s_loaded.Count;
                    string missing = "";
                    foreach (Spec spec in kSpecs)
                        if (!s_loaded.ContainsKey(spec.Id))
                            missing += (missing.Length > 0
                                ? "," : "") + spec.Id;
                    Debug.Log(kTag + " poc pickup visuals " +
                        "loaded: " + s_loaded.Count + "/" +
                        kSpecs.Length + " identities" +
                        (missing.Length > 0
                            ? " MISSING " + missing +
                              " (stock stands, fail open)"
                            : ""));
                    return true;
                }
                if (s_loaded.Count > 0)
                    return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadVisualAssets failed " +
                    "(fail open): " + ex.Message);
            }
            return false;
        }

        internal static void StartLevel()
        {
            s_data = null;
            s_itemLogged.Clear();
            s_hasConverter = false;
            s_fullmap = false;
            s_counters.Clear();
            s_buddy.Clear();
            s_mission.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            if (GameplayManager.IsMultiplayer ||
                GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
            {
                CampaignCarry.NoteDerived(
                    CampaignCarry.DerivedCountermeasures,
                    "D3PickupCoverage");
                return;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                // Unbound on an add-on level = not settled;
                // the rebind re-assert StartLevel marks
                // derived instead (PlayerWeapons pattern),
                // so a late bind cannot wipe a carry.
                return;
            s_data = data;
            DeriveCounters(data);
            DeriveMission(data);
            ApplyAll("startlevel");
            s_driver = new GameObject("D3PickupCoverageDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<D3PickupCoverageDriver>();
            CampaignCarry.NoteDerived(
                CampaignCarry.DerivedCountermeasures,
                "D3PickupCoverage");
        }

        // Counter re-derivation (Dec 22 2026): collected
        // countermeasure pickups grant again, capped --
        // placed minus present times grant, the Gunboy
        // rule (PlayerWeapons.DeriveFromWorld). Generous
        // named rule: spent mines come back on save-load /
        // death-restart if the pickup is gone, same as gun
        // ammo. BindAll is idempotent per level tag, so
        // binding here (coverage StartLevel postfix runs
        // before PlayerWeapons') only moves the same bind
        // earlier; RecordPresent then reads bound items.
        private static void DeriveCounters(
            D3Sidecar.SidecarData data)
        {
            try
            {
                string levelTag = null;
                try
                {
                    levelTag = GameplayManager.Level.FileName;
                }
                catch (Exception) { }
                PickupIdentity.BindAll(data, levelTag);
                var placed = new Dictionary<string, int>();
                var present = new Dictionary<string, int>();
                foreach (D3Sidecar.PickupRecord rec
                         in data.Pickups)
                {
                    Spec spec = DecideSpec(rec.D3Name);
                    if (spec == null ||
                        spec.Grant != kGrantCounter)
                        continue;
                    int n;
                    placed.TryGetValue(spec.Id, out n);
                    placed[spec.Id] = n + 1;
                    if (PickupIdentity.RecordPresent(rec))
                    {
                        present.TryGetValue(spec.Id, out n);
                        present[spec.Id] = n + 1;
                    }
                }
                string summary = "";
                foreach (string id in kCounterIds)
                {
                    Spec spec = null;
                    foreach (Spec s in kSpecs)
                        if (s.Id == id)
                            spec = s;
                    int p, q;
                    placed.TryGetValue(id, out p);
                    present.TryGetValue(id, out q);
                    int count = Math.Min(
                        D3Countermeasures.kCounterCap,
                        Math.Max(0, p - q) *
                            (spec != null ? spec.Count : 0));
                    s_counters[id] = count;
                    summary += id + "=" + count +
                        " (placed " + p + " present " + q +
                        ") ";
                }
                Debug.Log(kTag + " countermeasures derived: " +
                    summary.Trim());
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " DeriveCounters failed " +
                    "(fail open, counts zero): " + ex.Message);
            }
        }

        internal static void Tick()
        {
            if (!LevelSession.InGameplay())
                return;
            if (s_data != null)
            {
                ApplyAll("rescan");
                ReassertGraftVisibility();
            }
            TickConverter();
        }

        internal static void TickConverter()
        {
            if (!s_hasConverter)
                return;
            Player player = GameManager.m_local_player;
            if (player == null || player.c_player_ship == null ||
                player.c_player_ship.m_dying)
                return;
            float energy = (float)player.m_energy;
            float shields = (float)player.m_hitpoints;
            float spent = ConverterEnergySpent(energy, shields,
                Time.deltaTime);
            if (spent <= 0f)
                return;
            player.m_energy = energy - spent;
            player.AddArmor(spent / kConverterScale);
        }

        // Dec 25 2026: graft identity + visibility.
        // A grafted item's stock carrier renderers must
        // stay hidden forever (ghost/unghost toggles the
        // graft only); otherwise the stock energy globe
        // resurrects beside/under the D3 model -- Jason's
        // stray yellow globe at the cartridge/holder.
        internal static bool IsUnderGraft(Transform t,
            Transform root)
        {
            for (Transform c = t; c != null; c = c.parent)
            {
                if (c.name == kVisualChildName ||
                    c.name == "D3GlobeVisual" ||
                    c.name == "D3KeyVisual" ||
                    c.name == "D3MissileVisual" ||
                    c.name == "D3QuadLaserVisual" ||
                    c.name == "D3AfterburnerVisual")
                    return true;
                if (c == root)
                    break;
            }
            return false;
        }

        internal static bool HasAnyGraft(Transform root)
        {
            return root != null &&
                (root.Find(kVisualChildName) != null ||
                 root.Find("D3GlobeVisual") != null ||
                 root.Find("D3KeyVisual") != null ||
                 root.Find("D3MissileVisual") != null ||
                 root.Find("D3QuadLaserVisual") != null ||
                 root.Find("D3AfterburnerVisual") != null);
        }

        // Pure visibility decision (verifier-driven):
        // graft renderers follow Dallas ghost state;
        // stock carrier renderers under a graft never
        // show; ungrafted items follow ghost state.
        internal static bool DecideRendererVisible(
            bool isGraftRenderer, bool hasGraft,
            bool visible)
        {
            if (isGraftRenderer)
                return visible;
            if (hasGraft)
                return false;
            return visible;
        }

        // D3 $rotate seconds/rev per coverage identity
        // (tools/coverage_items_manifest.json sub0;
        // Dec 25 2026: pickup grafts had no spin driver,
        // stock rotator only -- a moved/dropped scripted
        // item read as a static placeholder).
        internal static float RotateSecondsFor(string id)
        {
            switch (id)
            {
                case "datacartridge": return 1.5f;
                case "cloak": return 2.0f;
                case "invulnerability": return 3.0f;
                case "converter": return 2.0f;
                case "fullmap": return 2.0f;
                case "chaff": return 4.0f;
                case "headlight": return 2.5f;
                case "buddyantivirus": return 8.0f;
                case "buddyassist": return 1.5f;
                case "buddycontrol": return 8.0f;
                case "buddyextinguisher": return 8.0f;
                case "buddyspeed": return 8.0f;
                case "buddywingnut": return 1.5f;
                case "invisiblepowerup": return 0f;
                default: return 2.0f;
            }
        }

        private static bool HasOtherGraft(Transform root)
        {
            return root.Find(kVisualChildName) != null ||
                   root.Find("D3GlobeVisual") != null ||
                   root.Find("D3MissileVisual") != null ||
                   root.Find("D3QuadLaserVisual") != null ||
                   root.Find("D3AfterburnerVisual") != null ||
                   root.Find("D3KeyVisual") != null;
        }

        private static void ApplyAll(string when)
        {
            try
            {
                LoadVisualAssets();
                if (Item.m_ItemList == null || s_data == null)
                    return;
                int grafted = 0;
                foreach (Item item in
                         Item.m_ItemList.ToArray())
                {
                    if (item == null || item.transform == null)
                        continue;
                    if (HasOtherGraft(item.transform))
                        continue;
                    PickupMatch.Result match = PickupMatch.Match(
                        s_data, item.transform.position,
                        PickupMatch.kGateRadius, null);
                    if (match.Record == null)
                    {
                        // Only log MISS where a coverage
                        // identity is the nearest record:
                        // displaced/ambiguous, never graft.
                        if (match.Nearest != null &&
                            DecideSpec(match.Nearest.D3Name) !=
                                null &&
                            s_itemLogged.Add(
                                item.GetInstanceID()))
                            Debug.Log(kTag + " MISS graft at " +
                                item.transform.position + " " +
                                PickupMatch.Describe(match) +
                                " (no graft, stock stands)");
                        continue;
                    }
                    Spec spec = DecideSpec(match.Record.D3Name);
                    if (spec == null)
                        continue; // other identity: never over
                    // Superlaser already wears its D3 model via
                    // LaserLookSound mesh swap; do not double.
                    if (spec.Id == "superlaser" &&
                        WearsMesh(item, "mesh_superlaser_item"))
                        continue;
                    LoadedSpec loaded;
                    if (!s_loaded.TryGetValue(spec.Id,
                            out loaded))
                    {
                        if (s_missLogged.Add(spec.Id))
                            Debug.Log(kTag + " MISS spec " +
                                spec.Id + " assets missing " +
                                "(keys " + string.Join(",",
                                    spec.Keys) +
                                "); stock stands at 1x " +
                                "(fail open)");
                        continue;
                    }
                    if (ApplyVisual(item, loaded,
                            match.Record.D3Name))
                        grafted++;
                }
                if (grafted > 0)
                    Debug.Log(kTag + " " + when + ": grafted " +
                        grafted + " D3 pickup visual(s) on " +
                        s_data.LevelTag);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " ApplyAll failed " +
                    "(fail open): " + ex.Message);
            }
        }

        // Re-assert every rescan: stock item updates /
        // unghost resurrect carrier renderers (live L3:
        // ghosted Final Cartridge/DataHolder showed 1/4
        // renderers UNGRABBABLE-VISIBLE all flight).
        private static void ReassertGraftVisibility()
        {
            if (Item.m_ItemList == null)
                return;
            foreach (Item item in Item.m_ItemList.ToArray())
            {
                if (item == null || item.transform == null ||
                    !HasAnyGraft(item.transform))
                    continue;
                D3EntityTag tag =
                    item.GetComponent<D3EntityTag>();
                bool visible = tag == null || !tag.Ghosted;
                foreach (Renderer r in item
                             .GetComponentsInChildren<Renderer>(
                                 true))
                {
                    if (r == null)
                        continue;
                    bool want = DecideRendererVisible(
                        IsUnderGraft(r.transform,
                            item.transform), true, visible);
                    if (r.enabled != want)
                        r.enabled = want;
                }
            }
        }

        private static bool WearsMesh(Item item, string meshName)
        {
            foreach (MeshFilter mf in
                     item.GetComponentsInChildren<MeshFilter>(
                         true))
                if (mf != null && mf.sharedMesh != null &&
                    mf.sharedMesh.name == meshName)
                    return true;
            return false;
        }

        private static bool ApplyVisual(Item item,
            LoadedSpec loaded, string recordName)
        {
            Transform root = item.transform;
            int hidden = 0;
            foreach (MeshRenderer mr in
                     item.GetComponentsInChildren<MeshRenderer>(
                         true))
            {
                if (mr != null && mr.enabled &&
                    !IsUnderGraft(mr.transform, root))
                {
                    mr.enabled = false;
                    hidden++;
                }
            }
            foreach (ParticleSystem ps in
                     item.GetComponentsInChildren<ParticleSystem>(
                         true))
                if (ps != null && ps.gameObject.activeSelf)
                    ps.gameObject.SetActive(false);
            GameObject visual =
                new GameObject(kVisualChildName);
            visual.layer = item.gameObject.layer;
            visual.transform.SetParent(root, false);
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            visual.transform.localScale =
                Vector3.one * PickupVisualScale.kScale;
            for (int s = 0; s < loaded.Meshes.Length; s++)
            {
                GameObject sub = new GameObject("sub" + s);
                sub.layer = item.gameObject.layer;
                sub.transform.SetParent(visual.transform, false);
                sub.AddComponent<MeshFilter>().sharedMesh =
                    loaded.Meshes[s];
                sub.AddComponent<MeshRenderer>()
                    .sharedMaterials = loaded.Materials[s];
            }
            // D3 $rotate spin (Dec 25 2026): the graft
            // spins at its D3 rate; stock whole-item
            // rotator stands down so a scripted drop
            // (cartridge at thief death) visibly animates
            // as the D3 item, not a static placeholder.
            float rotateS = RotateSecondsFor(loaded.Spec.Id);
            if (rotateS > 0f)
            {
                D3GlobeSpinner spinner =
                    visual.AddComponent<D3GlobeSpinner>();
                spinner.DegreesPerSecond =
                    D3GlobePickups.SpinDegreesPerSecond(
                        rotateS);
                item.m_rotate_speed = 0f;
            }
            Debug.Log(kTag + " grafted " + recordName + " (" +
                loaded.Spec.Id + " key=" + loaded.KeyUsed +
                ") at " + item.transform.position +
                " hiddenRenderers=" + hidden + " scale=" +
                PickupVisualScale.kScale);
            return true;
        }

        // Thief death drop graft (Dec 21 2026): wear the
        // real D3 model for the spewed generic
        // (ThiefAutoMap/HeadlightPowerup/Converter/Cloak/
        // Invulnerability/primary names, AIGame.cpp
        // SpewEverything) instead of the stock carrier.
        // Fail-open: missing spec/assets leave stock.
        internal static bool GraftDropVisual(Item item,
            string d3Name)
        {
            try
            {
                if (item == null || item.transform == null)
                    return false;
                Spec spec = DecideSpec(d3Name);
                if (spec == null)
                    return false;
                LoadVisualAssets();
                LoadedSpec loaded;
                if (!s_loaded.TryGetValue(spec.Id,
                        out loaded))
                    return false;
                return ApplyVisual(item, loaded, d3Name);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " GraftDropVisual failed " +
                    "(fail open): " + ex.Message);
                return false;
            }
        }

        internal static void Grant(Player player, Spec spec,
            D3Sidecar.PickupRecord rec)
        {
            string extra = "";
            string hudOverride = null;
            switch (spec.Grant)
            {
                case kGrantCloak:
                    player.m_timer_cloak = kCloakSeconds;
                    player.m_cloaked = true;
                    if (player.c_player_ship != null)
                        player.c_player_ship.ActivateCloak();
                    extra = "duration=" + kCloakSeconds + "s";
                    break;
                case kGrantInvuln:
                    player.m_timer_invuln = kInvulnSeconds;
                    player.m_invulnerable = true;
                    extra = "duration=" + kInvulnSeconds + "s";
                    break;
                case kGrantConverter:
                    s_hasConverter = true;
                    extra = "rate=" + kConverterRate +
                        " scale=" + kConverterScale +
                        " floor=" + kConverterFloor;
                    break;
                case kGrantFullmap:
                    s_fullmap = true;
                    extra = "revealed=" + RevealAutomap();
                    break;
                case kGrantCounter:
                {
                    // D3 partial grant at cap (multisafe.cpp):
                    // added = min(grant, cap - held); the
                    // full-cap refusal (added 0, item left)
                    // is gated in GrantWithRecord before XP.
                    int n = DecideCount(spec,
                        rec != null ? rec.D3AmmoCount : 0);
                    int cur = CounterCount(spec.Id);
                    int total = CounterGrant(cur,
                        D3Countermeasures.kCounterCap, n);
                    s_counters[spec.Id] = total;
                    extra = "count+" + (total - cur) +
                        " total=" + total + " cap=" +
                        D3Countermeasures.kCounterCap;
                    hudOverride = spec.Hud + " x" + total;
                    break;
                }
                case kGrantMission:
                    s_mission.Add(spec.Id);
                    extra = "mission inventory flag set";
                    // General Dallas feed (Dec 22 2026
                    // cartridge/thief slice): the grant
                    // bypasses the Dallas EVT_COLLIDE
                    // inv_add script, so route it through
                    // ScriptState.OnMissionItemGranted --
                    // pos-matched Dallas object name into
                    // inventory (EVT_USE armed) + acquire
                    // root fired guard-checked (goal
                    // enables). Replaces the hardcoded
                    // datacartridge -> "Original Cartridge"
                    // feed, which armed the wrong chain
                    // when the ghosted Final Cartridge was
                    // grabbed early.
                    ScriptState.OnMissionItemGranted(
                        spec.Id, spec.D3Names,
                        rec != null ? rec.Pos : Vector3.zero,
                        rec != null, "grant");
                    break;
                case kGrantBuddy:
                    s_buddy.Add(spec.Id);
                    extra = "GuideBot upgrade recorded " +
                        "(consumer named not-done)";
                    ScriptState.OnMissionItemGranted(
                        spec.Id, spec.D3Names,
                        rec != null ? rec.Pos : Vector3.zero,
                        rec != null, "buddy grant");
                    break;
                case kGrantHeadlight:
                    player.m_unlock_headlight = true;
                    extra = "headlight unlocked";
                    break;
            }
            Debug.Log(kTag + " granted " + spec.Id + " " +
                extra + " state: " + StateSummary());
            if (hudOverride != null)
                player.CallTargetAddHUDMessage(
                    player.connectionToClient,
                    hudOverride, -1, priority: false);
            else if (spec.Hud != null)
                player.CallTargetAddHUDMessage(
                    player.connectionToClient,
                    Loc.LSN(spec.Hud), -1, priority: false);
        }

        private static int RevealAutomap()
        {
            try
            {
                Automap map = GameplayManager.m_automap;
                if (map == null || map.RuntimeChunk == null)
                    return 0;
                int n = 0;
                for (int i = 0;
                     i < map.RuntimeChunk.Length; i++)
                    if (map.RuntimeChunk[i] != null &&
                        !map.RuntimeChunk[i].VisibleOnMap)
                    {
                        map.RuntimeChunk[i].VisibleOnMap = true;
                        n++;
                    }
                return n;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " automap reveal failed " +
                    "(fail open): " + ex.Message);
                return 0;
            }
        }
    }

    public class D3PickupCoverageDriver : MonoBehaviour
    {
        // FPS slice A phase offset 0.61 s (see
        // D3GlobePickupsDriver). StartLevel bound.
        private float m_nextRescan = -1f;
        private void Update()
        {
            try
            {
                if (m_nextRescan < 0f)
                    m_nextRescan = Time.time + 0.61f;
                if (Time.time >= m_nextRescan)
                {
                    m_nextRescan = Time.time + 1f;
                    D3PickupCoverage.Tick();
                }
                else
                {
                    // Converter tick is per-frame; rescan 1 s.
                    D3PickupCoverage.TickConverter();
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[D3PickupCov] driver failed: " +
                    ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(
        LevelLifecycle.PrioPostLoadPrefixPickupCoverage)]
    internal static class D3PickupCoverage_PostLoadCleanup
    {
        private static void Prefix()
        {
            try { D3PickupCoverage.PreloadVisualAssets(); }
            catch (Exception ex)
            {
                Debug.Log("[D3PickupCov] PostLoadCleanup " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(
        LevelLifecycle.PrioStartLevelPickupCoverage)]
    internal static class D3PickupCoverage_StartLevel
    {
        private static void Postfix()
        {
            try { D3PickupCoverage.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3PickupCov] StartLevel failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    // Grant intercept (D3Rapidfire structure): only coverage
    // identities with a non-stock grant; primaries/gunboy/
    // superlaser keep their existing consumers untouched.
    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    public class D3PickupCoverage_Item_OnTriggerEnter
    {
        private static readonly MethodInfo s_playItemPickupFX =
            typeof(Item).GetMethod("PlayItemPickupFX",
                BindingFlags.NonPublic |
                BindingFlags.Instance);

        static bool Prefix(Item __instance, Collider other)
        {
            try { return PrefixInner(__instance, other); }
            catch (Exception ex)
            {
                Debug.Log("[D3PickupCov] prefix failed: " +
                    ex.ToString());
                return true;
            }
        }

        static bool PrefixInner(Item __instance, Collider other)
        {
            if (__instance == null ||
                GameplayManager.IsMultiplayer)
                return true;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return true;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return true;
            // Dec 22 2026: bound instance identity first
            // (matcen-spawned / displaced items have no
            // placed record at their position).
            PickupIdentity.Bound bound =
                PickupIdentity.ForItem(__instance);
            if (bound != null && bound.Record != null)
            {
                D3PickupCoverage.Spec boundSpec =
                    D3PickupCoverage.DecideSpec(
                        bound.Record.D3Name);
                if (boundSpec != null &&
                    boundSpec.Grant !=
                        D3PickupCoverage.kGrantStock)
                    return GrantWithRecord(__instance, other,
                        boundSpec, bound.Record);
            }
            PickupMatch.Result match = PickupMatch.Match(data,
                __instance.transform.position,
                PickupMatch.kGateRadius, null);
            if (match.Record == null)
            {
                if (match.Nearest != null &&
                    D3PickupCoverage.DecideSpec(
                        match.Nearest.D3Name) != null)
                    Debug.Log("[D3PickupCov] MISS grant at " +
                        __instance.transform.position + " " +
                        PickupMatch.Describe(match) +
                        " (stock grant stands)");
                return true;
            }
            D3PickupCoverage.Spec spec =
                D3PickupCoverage.DecideSpec(
                    match.Record.D3Name);
            if (spec == null ||
                spec.Grant == D3PickupCoverage.kGrantStock)
                return true;
            return GrantWithRecord(__instance, other, spec,
                match.Record);
        }

        private static bool GrantWithRecord(Item __instance,
            Collider other, D3PickupCoverage.Spec spec,
            D3Sidecar.PickupRecord record)
        {
            // Dallas-ghosted/hidden item: not in the
            // world, grant refused, item left in place
            // (Dec 22 2026: ghosted Final Cartridge +
            // hidden DataHolder cloak were grabbed
            // invisibly at the upload nodes, poisoning
            // the whole chain). SetVisible disables the
            // trigger; this registry gate is the second
            // line if a trigger still fires.
            if (CartridgeThiefCore.GhostGrantRefused(
                    ScriptState.IsGhostedItem(__instance)))
            {
                Debug.Log("[D3PickupCov] grant REFUSED " +
                    spec.Id + " at " +
                    __instance.transform.position +
                    " (Dallas-ghosted item, not in world)");
                return false;
            }
            PickupMatch.Result match = new PickupMatch.Result();
            match.Record = record;
            D3Sidecar.SidecarData data = D3Sidecar.Get();

            // Matched coverage identity (Dec 18 2026
            // quad-fix class): PickupReach gate, never a
            // silent stock consume.
            PlayerShip component = other == null ||
                other.attachedRigidbody == null ? null
                : other.attachedRigidbody
                    .GetComponent<PlayerShip>();
            if (component == null ||
                component.c_player == null)
            {
                PickupReach.LogRefuse("[D3PickupCov]",
                    spec.Id, __instance,
                    other != null ? other.transform.position
                        : __instance.transform.position,
                    false, false, "no-player-ship");
                return false;
            }
            Player c_player = component.c_player;
            Vector3 playerPos = component.transform.position;
            float dist = Vector3.Distance(playerPos,
                __instance.transform.position);
            bool reachable = PickupReach.IsReachable(
                __instance, other);
            if (PickupReach.Decide(true, reachable,
                    component.m_dying, dist) ==
                PickupReach.kRefuseLog)
            {
                PickupReach.LogRefuse("[D3PickupCov]",
                    spec.Id, __instance, playerPos,
                    reachable, component.m_dying,
                    component.m_dying ? "dying"
                        : "unreachable-beyond-3m");
                return false; // item left, stock skipped
            }
            if (!reachable)
                PickupReach.LogBypass("[D3PickupCov]",
                    spec.Id, __instance, playerPos);

            // Countermeasure full cap (Dec 22 2026, D3
            // multisafe.cpp): added would be 0, so the
            // pickup stays in place with the full HUD text;
            // no XP/FX/stats/script-link/destroy. Partial
            // grant at cap still consumes (Grant caps it).
            if (spec.Grant ==
                    D3PickupCoverage.kGrantCounter &&
                D3PickupCoverage.CounterCount(spec.Id) >=
                    D3Countermeasures.kCounterCap)
            {
                D3PickupFull.Show(c_player,
                    D3PickupFull.CounterMessage(spec.Id));
                Debug.Log("[D3PickupCov] pickup " + spec.Id +
                    " REFUSED full cap=" +
                    D3Countermeasures.kCounterCap +
                    " (item left in place)");
                return false;
            }

            if (Robot.m_guidebot_powerup_goal == ItemType.NUM ||
                __instance.m_type ==
                    Robot.m_guidebot_powerup_goal ||
                (Robot.m_guidebot_powerup_goal ==
                    ItemType.POWERUP_ENERGY &&
                 __instance.m_type == ItemType.POWERUP_AMMO))
                Robot.m_player_picked_up_guidebot_powerup = true;

            c_player.AddXP(1);
            D3PickupCoverage.Grant(c_player, spec,
                match.Record);
            GameplayManager.AddStatsPowerup(__instance.m_type,
                __instance.m_secret);
            if (__instance.m_secret)
                c_player.AddXP(2);
            if (GameplayManager.IsMultiplayerActive)
                c_player.CallRpcPlayItemPickupFX(
                    __instance.m_type, __instance.m_super);
            else
                s_playItemPickupFX.Invoke(__instance,
                    new object[] { c_player });
            foreach (ScriptBase item in
                     __instance.triggered_on_pickup)
                item.SendMessage("ActivateScriptLink", null,
                    SendMessageOptions.DontRequireReceiver);
            if (__instance.m_spawn_point > -1 &&
                __instance.m_spawn_point <
                    Item.HasLiveItem.Length)
                Item.HasLiveItem[__instance.m_spawn_point] =
                    false;
            RobotManager.RemoveItemFromList(__instance);
            UnityEngine.Object.Destroy(__instance.c_go);
            return false;
        }
    }
}
