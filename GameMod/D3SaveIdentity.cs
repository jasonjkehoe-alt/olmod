using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using UnityEngine;

namespace GameMod
{
    // D3 save identity persistence + save-slot resolution
    // (Dec 22 2026, Jason: save mid-level, quit, Bob deploys
    // a change, load the same save at the same place with
    // his stuff).
    //
    // What stock persists: the save .dat is LZF-compressed
    // JSON {GameVersion, LevelStart, Game{...}} (SaveLoad.
    // SaveGame/LoadGame, Assembly-CSharp 1.1.1886.0). Stock
    // reads only those three root keys, so an extra root
    // object is ignored by older DLLs and by stock: a save
    // written by this build still loads without it, and a
    // save written before it loads here with world
    // derivation as the only identity source (today's
    // behaviour). No version bump, no refusal either way.
    //
    // What was lost before this file: the D3 identity layer
    // (primary/secondary identity ownership + ammo pools,
    // quad, Gunboy count, countermeasure counters,
    // afterburner collected) lived only in statics and
    // re-derived from the loaded world (placed vs present
    // pickups). That derivation cannot see identity earned
    // in an earlier level, so quit + load (mid-level or
    // between-levels) silently dropped quad/afterburner/
    // gunboy/ammo identity -- the CampaignCarry in-process
    // earmark. Jason's Dec 22 L3 dome save is the anchor:
    // quad=False, m_unlock_boost=False at every L3 entry
    // because each entry was a fresh start/load and the L3
    // quad + afterburner pickups were still uncollected.
    //
    // Fix: on every save written while a D3 sidecar is
    // bound, embed root["D3Identity"] (schema 1) with the
    // identity snapshot -- the exact CampaignCarry surface.
    // On load, stash it; after CompleteGameLoad, merge it
    // union/max over the world derivation (never a
    // downgrade, same merge as campaign carry), re-applying
    // idempotently for a short window so the D3Rebind
    // world-derived re-assert cannot wipe it, then clear.
    // Death clears any pending stash: derivation stays the
    // truth on restart, a collected item cannot resurrect.
    // Per-record degrade: a malformed identity field is
    // skipped alone and counted in the log; the save itself
    // is never refused for identity reasons.
    //
    // Save-slot resolution: stock GetSavedGames enumerates
    // *.dat in filesystem order and AddSaveToSlots lets the
    // LAST file per slot win, so stale duplicates shadow
    // the newest save (Dec 22: slot 1 held Nov 13 L1 +
    // Dec 20 L2 + Dec 22 L3 dome files; slot 0's winner
    // was an old First Strike file). The prefix below
    // keeps the newest SaveTime per slot instead. Files
    // are never deleted or moved by this hook.
    internal static class D3SaveIdentity
    {
        private const string kTag = "[D3SaveIdentity]";
        private const string kRootKey = "D3Identity";
        private const int kSchema = 1;
        private const float kApplySeconds = 15f;

        internal sealed class Identity
        {
            public string LevelTag;
            public bool[] PrimOwned;
            public int[] PrimAmmo;
            public int PrimSelected = -1;
            public bool Quad;
            public int Gunboy;
            public bool[] SecOwned;
            public int[] SecAmmo;
            public int SecSelected = -1;
            public bool Afterburner;
            public int[] Counters;
            // Mission/Dallas chain state (Dec 22 2026
            // cartridge/thief slice): mission spec ids,
            // Dallas inventory names, true flag indices,
            // fired root scripts. Absent in older saves
            // (null = derivation only, as before).
            public string[] Mission;
            public string[] DallasInventory;
            public int[] DallasFlags;
            public int[] DallasFiredRoots;
            public int SkippedFields;
        }

        private static Identity s_pending;
        private static bool s_armed;
        private static bool s_appliedOnce;
        private static float s_applyUntil;
        private static GameObject s_driver;

        // ---- Pure decisions (offline verifier driven) ----

        // Newest save per slot wins; ties keep the incumbent
        // (stock would have replaced it, which is how a
        // same-tick duplicate could shadow a real save).
        internal static bool ShouldReplaceSlot(
            long existingTicks, long newTicks)
        {
            return newTicks > existingTicks;
        }

        // Parse "slot;mission;level;difficulty;ticks".
        // False on any malformed name (stock then decides).
        internal static bool ParseSaveFileName(string name,
            out int slot, out long ticks)
        {
            slot = -1; ticks = 0;
            if (string.IsNullOrEmpty(name))
                return false;
            string[] parts = name.Split(';');
            if (parts.Length != 5)
                return false;
            return int.TryParse(parts[0], out slot) &&
                long.TryParse(parts[4], out ticks) &&
                slot >= 0 && ticks > 0;
        }

        // Per-record degrade: every field is read in its
        // own guard; a bad field increments SkippedFields
        // and the rest still applies. Null only when the
        // identity object itself is absent/not an object.
        internal static Identity ParseIdentity(JToken token)
        {
            JObject o = token as JObject;
            if (o == null)
                return null;
            Identity id = new Identity();
            id.LevelTag = ReadString(o, "level", id);
            id.PrimOwned = ReadBools(o, "prim_owned", id);
            id.PrimAmmo = ReadInts(o, "prim_ammo", id);
            id.PrimSelected = ReadInt(o, "prim_selected", -1, id);
            id.Quad = ReadBool(o, "quad", id);
            id.Gunboy = ReadInt(o, "gunboy", 0, id);
            id.SecOwned = ReadBools(o, "sec_owned", id);
            id.SecAmmo = ReadInts(o, "sec_ammo", id);
            id.SecSelected = ReadInt(o, "sec_selected", -1, id);
            id.Afterburner = ReadBool(o, "afterburner", id);
            id.Counters = ReadInts(o, "counters", id);
            id.Mission = ReadStrings(o, "mission", id);
            id.DallasInventory = ReadStrings(o,
                "dallas_inventory", id);
            id.DallasFlags = ReadInts(o, "dallas_flags", id);
            id.DallasFiredRoots = ReadInts(o,
                "dallas_fired_roots", id);
            return id;
        }

        private static string ReadString(JObject o,
            string key, Identity id)
        {
            try
            {
                JToken t = o[key];
                return t == null ? null : t.Value<string>();
            }
            catch (Exception) { id.SkippedFields++; return null; }
        }

        private static bool ReadBool(JObject o, string key,
            Identity id)
        {
            try
            {
                JToken t = o[key];
                return t != null && t.Value<bool>();
            }
            catch (Exception) { id.SkippedFields++; return false; }
        }

        private static int ReadInt(JObject o, string key,
            int fallback, Identity id)
        {
            try
            {
                JToken t = o[key];
                return t == null ? fallback : t.Value<int>();
            }
            catch (Exception)
            {
                id.SkippedFields++; return fallback;
            }
        }

        private static bool[] ReadBools(JObject o,
            string key, Identity id)
        {
            try
            {
                JArray a = o[key] as JArray;
                if (a == null)
                    return null;
                bool[] r = new bool[Math.Min(a.Count, 16)];
                for (int i = 0; i < r.Length; i++)
                {
                    try { r[i] = a[i].Value<bool>(); }
                    catch (Exception) { id.SkippedFields++; }
                }
                return r;
            }
            catch (Exception) { id.SkippedFields++; return null; }
        }

        private static int[] ReadInts(JObject o, string key,
            Identity id)
        {
            try
            {
                JArray a = o[key] as JArray;
                if (a == null)
                    return null;
                // 256 cap: dallas_fired_roots can carry
                // most of a level's ~90 root scripts.
                int[] r = new int[Math.Min(a.Count, 256)];
                for (int i = 0; i < r.Length; i++)
                {
                    try { r[i] = a[i].Value<int>(); }
                    catch (Exception) { id.SkippedFields++; }
                }
                return r;
            }
            catch (Exception) { id.SkippedFields++; return null; }
        }

        private static string[] ReadStrings(JObject o,
            string key, Identity id)
        {
            try
            {
                JArray a = o[key] as JArray;
                if (a == null)
                    return null;
                var r = new System.Collections.Generic
                    .List<string>();
                for (int i = 0; i < a.Count && i < 64; i++)
                {
                    try
                    {
                        string v = a[i].Value<string>();
                        if (!string.IsNullOrEmpty(v))
                            r.Add(v);
                    }
                    catch (Exception) { id.SkippedFields++; }
                }
                return r.ToArray();
            }
            catch (Exception) { id.SkippedFields++; return null; }
        }

        // ---- Save: embed identity ----

        // Returns the json to write (unchanged on any
        // failure: identity must never break a save).
        internal static string EmbedIdentity(string jsonText)
        {
            try
            {
                if (GameplayManager.IsMultiplayer)
                    return jsonText;
                if (D3Sidecar.Get() == null)
                    return jsonText;
                JObject root = JObject.Parse(jsonText);
                bool[] po; int[] pa; int psel; bool quad;
                int gunboy;
                PlayerWeapons.CampaignSnapshot(out po, out pa,
                    out psel, out quad, out gunboy);
                bool[] so; int[] sa; int ssel;
                PlayerSecondaries.CampaignSnapshot(out so,
                    out sa, out ssel);
                JObject id = new JObject();
                id["schema"] = kSchema;
                id["level"] = GameplayManager.Level == null
                    ? "" : GameplayManager.Level.FileName;
                id["prim_owned"] = new JArray(po);
                id["prim_ammo"] = new JArray(pa);
                id["prim_selected"] = psel;
                id["quad"] = quad;
                id["gunboy"] = gunboy;
                id["sec_owned"] = new JArray(so);
                id["sec_ammo"] = new JArray(sa);
                id["sec_selected"] = ssel;
                id["afterburner"] =
                    AfterburnerPickup.CampaignCollected;
                id["counters"] = new JArray(
                    D3PickupCoverage
                        .CampaignSnapshotCounters());
                // Mission/Dallas chain state (Dec 22 2026
                // cartridge/thief slice): restored
                // inventory re-arms EVT_USE, restored
                // flags keep switch guards true, fired
                // roots never re-fire. Older DLLs ignore
                // the fields.
                id["mission"] = new JArray(
                    D3PickupCoverage.MissionSnapshot());
                string[] dallasInv; int[] dallasFlags;
                int[] dallasRoots;
                ScriptState.PersistSnapshot(out dallasInv,
                    out dallasFlags, out dallasRoots);
                id["dallas_inventory"] =
                    new JArray(dallasInv);
                id["dallas_flags"] = new JArray(dallasFlags);
                id["dallas_fired_roots"] =
                    new JArray(dallasRoots);
                // Robot identity (D3SaveRobotIdentity):
                // gname is not in stock Game.Robots, so
                // embed it; older DLLs ignore the field.
                id["robots"] =
                    D3SaveRobotIdentity.SnapshotJson();
                root[kRootKey] = id;
                Debug.Log(kTag + " embedded identity level=" +
                    id["level"] + " quad=" + quad +
                    " afterburner=" + id["afterburner"] +
                    " gunboy=" + gunboy);
                return root.ToString(
                    Newtonsoft.Json.Formatting.None);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " embed failed (save " +
                    "unchanged): " + ex.Message);
                return jsonText;
            }
        }

        // ---- Load: stash, then merge over derivation ----

        internal static void StashFromSaveText(string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text))
                    return;
                JObject root = JObject.Parse(text);
                Identity id = ParseIdentity(root[kRootKey]);
                if (id == null)
                {
                    // Pre-identity save: derivation only,
                    // exactly today's behaviour.
                    s_pending = null;
                    return;
                }
                s_pending = id;
                s_armed = false;
                s_appliedOnce = false;
                Debug.Log(kTag + " stashed identity level=" +
                    id.LevelTag + " quad=" + id.Quad +
                    " afterburner=" + id.Afterburner +
                    " gunboy=" + id.Gunboy +
                    " skippedFields=" + id.SkippedFields);
            }
            catch (Exception ex)
            {
                s_pending = null;
                Debug.Log(kTag + " stash failed (derivation " +
                    "only): " + ex.Message);
            }
        }

        internal static void Arm(string why)
        {
            if (s_pending == null)
                return;
            s_armed = true;
            s_applyUntil = Time.time + kApplySeconds;
            if (s_driver == null)
            {
                s_driver = new GameObject(
                    "D3SaveIdentityDriver");
                UnityEngine.Object.DontDestroyOnLoad(
                    s_driver);
                s_driver.AddComponent<
                    D3SaveIdentityDriver>();
            }
            Debug.Log(kTag + " armed (" + why + ") level=" +
                s_pending.LevelTag);
            Tick();
        }

        internal static void ClearPending(string why)
        {
            if (s_pending != null)
                Debug.Log(kTag + " pending identity " +
                    "cleared (" + why + ") level=" +
                    s_pending.LevelTag);
            s_pending = null;
            s_armed = false;
            s_appliedOnce = false;
        }

        internal static void Tick()
        {
            if (s_pending == null || !s_armed)
                return;
            if (Time.time > s_applyUntil)
            {
                Debug.Log(kTag + " apply window over " +
                    "level=" + s_pending.LevelTag +
                    " appliedOnce=" + s_appliedOnce +
                    "; pending cleared.");
                ClearPending("window over");
                return;
            }
            if (GameplayManager.IsMultiplayer)
            {
                ClearPending("multiplayer");
                return;
            }
            string tag = null;
            try
            {
                tag = GameplayManager.Level == null ? null
                    : GameplayManager.Level.FileName;
            }
            catch (Exception) { }
            if (tag == null || D3Sidecar.Get() == null)
                return; // not bound yet; retry in window
            if (!string.IsNullOrEmpty(s_pending.LevelTag) &&
                s_pending.LevelTag != tag)
            {
                // Between-levels identity names the next
                // level; a different level means this stash
                // is not for here. Keep it only while the
                // briefing transition is still ahead: the
                // window bounds the wait either way.
                return;
            }
            Identity id = s_pending;
            // Selected only on the first apply so the
            // idempotent re-applies cannot fight a weapon
            // switch the player makes inside the window.
            bool primOk = PlayerWeapons.CampaignRestore(
                id.PrimOwned, id.PrimAmmo,
                s_appliedOnce ? -1 : id.PrimSelected,
                id.Quad, id.Gunboy);
            bool secOk = PlayerSecondaries.CampaignRestore(
                id.SecOwned, id.SecAmmo,
                s_appliedOnce ? -1 : id.SecSelected);
            bool abOk = AfterburnerPickup.CampaignRestore(
                id.Afterburner);
            if (primOk && secOk)
            {
                if (!s_appliedOnce)
                {
                    string counters = D3PickupCoverage
                        .CampaignRestoreCounters(id.Counters);
                    // Dallas state first (fired roots +
                    // flags), then mission ids: restored
                    // inventory arms EVT_USE exactly as
                    // an in-session grant does. Save-state
                    // v2 exact restore supersedes this
                    // partial restore when present.
                    if (!D3SaveState.HasPendingRestore(tag))
                        ScriptState.RestorePersisted(
                            id.DallasInventory,
                            id.DallasFlags,
                            id.DallasFiredRoots);
                    string mission = D3PickupCoverage
                        .MissionRestore(id.Mission);
                    if (!string.IsNullOrEmpty(mission))
                        Debug.Log(kTag +
                            " mission restored [" + mission +
                            "]");
                    Debug.Log(kTag + " identity restored " +
                        "level=" + tag + " quad=" + id.Quad +
                        " afterburner=" + id.Afterburner +
                        " (applied=" + abOk + ") gunboy=" +
                        id.Gunboy + " counters=[" + counters +
                        "] skippedFields=" +
                        id.SkippedFields);
                }
                s_appliedOnce = true;
            }
        }
    }

    public class D3SaveIdentityDriver : MonoBehaviour
    {
        private float m_timer;
        private void Update()
        {
            try
            {
                m_timer += Time.deltaTime;
                if (m_timer < 0.25f)
                    return;
                m_timer = 0f;
                D3SaveIdentity.Tick();
            }
            catch (Exception ex)
            {
                Debug.Log("[D3SaveIdentity] driver " +
                    "failed: " + ex);
                enabled = false;
            }
        }
    }

    // Embed on write. WriteSaveData is the single funnel
    // for slot saves, checkpoints and between-levels saves.
    [HarmonyPatch(typeof(SaveLoad), "WriteSaveData")]
    internal static class D3SaveIdentity_WriteSaveData
    {
        private static void Prefix(string filename,
            ref string json_text)
        {
            json_text =
                D3SaveIdentity.EmbedIdentity(json_text);
        }
    }

    // Stash on read. LoadSaveData is the single funnel
    // for slot loads (secret.dat never carries identity).
    [HarmonyPatch(typeof(SaveLoad), "LoadSaveData")]
    internal static class D3SaveIdentity_LoadSaveData
    {
        private static void Postfix(string __result)
        {
            D3SaveIdentity.StashFromSaveText(__result);
        }
    }

    // Deserialize done: arm the merge. Runs alongside the
    // D3Rebind re-assert; the idempotent window outlasts it.
    [HarmonyPatch(typeof(SaveLoad), "CompleteGameLoad")]
    internal static class D3SaveIdentity_CompleteGameLoad
    {
        private static void Postfix()
        {
            try { D3SaveIdentity.Arm("CompleteGameLoad"); }
            catch (Exception ex)
            {
                Debug.Log("[D3SaveIdentity] arm failed: " +
                    ex.Message);
            }
        }
    }

    // Between-levels load: CompleteGameLoad may precede
    // the briefing, so StartLevel re-arms a pending stash
    // for its level (window restarts at play).
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(690)]
    internal static class D3SaveIdentity_StartLevel
    {
        private static void Postfix()
        {
            try { D3SaveIdentity.Arm("StartLevel"); }
            catch (Exception) { }
        }
    }

    // Death: pending identity must not resurrect loadout
    // into the restart; world derivation is the truth.
    [HarmonyPatch(typeof(GameplayManager), "PlayerHasDied")]
    internal static class D3SaveIdentity_PlayerHasDied
    {
        private static void Postfix()
        {
            D3SaveIdentity.ClearPending("death");
        }
    }

    // Newest save per slot wins (see header). Prefix:
    // skip stock AddSaveToSlots when the incumbent slot
    // entry is newer than the file being added.
    [HarmonyPatch(typeof(SaveLoad), "AddSaveToSlots")]
    internal static class D3SaveIdentity_AddSaveToSlots
    {
        private static bool Prefix(string filename)
        {
            try
            {
                int slot; long ticks;
                if (!D3SaveIdentity.ParseSaveFileName(
                        filename, out slot, out ticks))
                    return true;
                if (slot >= SaveLoad.SaveSlots.Length)
                    return true;
                SaveLoad.SavedGame existing =
                    SaveLoad.SaveSlots[slot];
                if (existing == null)
                    return true;
                if (D3SaveIdentity.ShouldReplaceSlot(
                        existing.SaveTime.Ticks, ticks))
                    return true;
                Debug.Log("[D3SaveIdentity] slot " + slot +
                    ": keeping newer save " +
                    existing.FileNameBase + " over stale " +
                    filename);
                return false;
            }
            catch (Exception)
            {
                return true; // stock behaviour on any doubt
            }
        }
    }
}
