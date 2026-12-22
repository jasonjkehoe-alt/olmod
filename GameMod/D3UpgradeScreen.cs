using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace GameMod
{
    // Remove the stock end-of-level upgrade screen on D3
    // sidecar-bound single-player levels (Dec 22 2026, Jason go).
    // Stock / multiplayer / challenge levels are untouched:
    // CM_UPGRADES is a different MenuState and is never
    // redirected, and every hook gates on the D3 sidecar pair.
    //
    // Stock flow (decompile-verified, Assembly-CSharp
    // 1.1.1886.0, ilspycmd on the real DLL):
    // - EscapeLevel grants +1 upgrade point (+1 super on NGP),
    //   then DEBRIEF -> LEVEL_RESULTS. LevelResults CONTINUE
    //   calls AdvanceLevel (serializes the player, points
    //   included, into m_player_data_advance_level; sets the
    //   pending next level) then GoToNextBriefing, whose state
    //   machine routes ENTITY_BRIEFING -> UPGRADE_MENU unless
    //   challenge mode or LevelNum == 0, then UPGRADE_MENU ->
    //   LEVEL_BRIEFING (or PLAY_GAME when the level has no
    //   description). UpgradeUpdate CONTINUE re-serializes the
    //   player and calls GoToNextBriefing again.
    // - Item UPGRADE_L1/L2 pickup and the cryotube bonus call
    //   Player.AddUpgradePoint. InitializeForNewGame seeds
    //   points from the mission loadout; Serialize/Deserialize
    //   carry upgrade_points1/2 through saves, checkpoints,
    //   secret return and the advance-level carry.
    //
    // D3 has no upgrade points and no between-levels shop:
    // progression is the in-level powerups themselves. Points
    // are therefore suppressed (zeroed, logged), not converted
    // -- there is no D3 currency to convert them into, and
    // inventing one (XP/score) would be scaffold. Bought stock
    // upgrade levels in an old save are left alone; with the
    // screen gone they can no longer be bought on a D3 level.
    //
    // Gate: "sidecar-bound" before the next level's geometry
    // loads cannot use D3Sidecar.Get() (segment count is the
    // previous level's; it defers). The pre-bind gate is the
    // bound pair itself, checked exactly as the loader checks
    // it minus geometry: add-on SP level, "<level>-sidecar.json"
    // beside the .sp, format D3SIDECAR, schema 1, level_tag ==
    // level file name, sp_file == "<level>.sp", and sp_sha256
    // == SHA-256 of that .sp. A level whose pair fails any of
    // that is not a D3-converted level (or the deploy is
    // incomplete) and keeps the stock screen -- fail-open to
    // stock, never a hang: the redirect target is the exact
    // state stock would reach after the upgrade screen
    // (LEVEL_BRIEFING with a description, else PLAY_GAME), and
    // the redirect performs UpgradeUpdate CONTINUE's exit work
    // (UpdateUpgrades + serialize advance data) with points
    // zeroed first, so campaign carry is unchanged apart from
    // the points.
    //
    // Secret orbs: the converter used to invent a secret-flagged
    // UPGRADE_L1 globe in each L1 trapdoor pit (no D3 object;
    // census Dec 22: live L1-L10 UPGRADE_L1 = 47 real D3
    // carriers -- 14 Afterburner + 33 GunboyPowerup -- plus
    // those 3 inventions; all-15 D3 source = 22 Afterburner +
    // 52 Gunboy, 0 upgrade globes). The converter no longer
    // emits the orb; it secret-flags the lowest real D3 pit
    // powerup instead, preserving the secret tally with exact
    // D3 art. For the currently deployed .sp (which still
    // contains the orbs), StartLevel destroys each
    // identity_via=secret_orb item and secret-flags the
    // nearest real pickup record's item. After a reconvert
    // there are no secret_orb records and this is a no-op.
    // Shield/energy/ammo globes are never touched.
    internal static class D3UpgradeScreen
    {
        private const string kTag = "[D3UpgradeScreen]";
        private const float kRetrySeconds = 15f;
        internal const float kSecretMatchRadius = 2.0f;

        private static readonly Dictionary<string, bool>
            s_pairCache = new Dictionary<string, bool>();
        private static string s_boundTag;
        private static GameObject s_driver;
        private static float s_retryUntil;
        private static string s_doneTag;

        // ---- Pure decisions (offline verifier driven) ----

        // MenuState values are passed as ints so the harness can
        // drive this without loading Unity types:
        // UPGRADE_MENU=39, CM_UPGRADES=38, LEVEL_BRIEFING=34,
        // PLAY_GAME=45 (MenuState enum, real DLL).
        internal const int kMenuCmUpgrades = 38;
        internal const int kMenuUpgradeMenu = 39;
        internal const int kMenuLevelBriefing = 34;
        internal const int kMenuPlayGame = 45;

        internal static bool ShouldSkipUpgrade(bool isD3,
            bool isMultiplayer, bool isChallenge, int targetMenu)
        {
            return isD3 && !isMultiplayer && !isChallenge &&
                targetMenu == kMenuUpgradeMenu;
        }

        // The state stock reaches after UPGRADE_MENU CONTINUE
        // (GoToNextBriefing UPGRADE_MENU case, alien path
        // excluded: D3 scene names never set the alien flag).
        internal static int NextMenuAfterUpgrade(
            bool hasLevelDescription)
        {
            return hasLevelDescription
                ? kMenuLevelBriefing : kMenuPlayGame;
        }

        internal static bool ShouldSuppressPoints(bool isD3,
            bool isMultiplayer, bool isChallenge)
        {
            return isD3 && !isMultiplayer && !isChallenge;
        }

        // Points after suppression: always zero on a D3 level,
        // unchanged elsewhere (stock/MP/CM control).
        internal static int SuppressedPoints(bool suppress,
            int points)
        {
            return suppress ? 0 : points;
        }

        internal static bool IsSecretOrb(string identityVia,
            string itemType, string role)
        {
            return identityVia == "secret_orb" &&
                itemType == "UPGRADE_L1" && role == "pickup";
        }

        // A replacement secret carrier must be a real D3 pickup
        // (identity present, not an upgrade carrier, not the
        // orb itself) within the match radius.
        internal static bool IsSecretReplacement(
            string identityVia, string itemType, string role,
            float distance)
        {
            return identityVia != "secret_orb" &&
                itemType != "UPGRADE_L1" &&
                itemType != "UPGRADE_L2" &&
                role != "afterburner" && role != "gunboy" &&
                distance >= 0f && distance <= kSecretMatchRadius;
        }

        // Campaign/save/death transition table, mirrored for
        // the verifier: points entering a D3 level by any path
        // (loadout seed, save deserialize, advance carry,
        // checkpoint restart, escape grant, orb pickup) leave
        // as zero; the same paths on stock/MP/CM keep them.
        internal static int PointsAfterTransition(bool isD3,
            bool isMultiplayer, bool isChallenge, int points,
            int granted)
        {
            int total = points + granted;
            return ShouldSuppressPoints(isD3, isMultiplayer,
                isChallenge) ? 0 : total;
        }

        // ---- Gate ----

        internal static bool IsD3Level()
        {
            LevelInfo level = null;
            try { level = GameplayManager.Level; }
            catch (Exception) { }
            return IsD3Level(level);
        }

        internal static bool IsD3Level(LevelInfo level)
        {
            try
            {
                if (level == null)
                    return false;
                if (GameplayManager.IsMultiplayer ||
                    GameplayManager.IsChallengeMode)
                    return false;
                if (!level.IsAddOn)
                    return false;
                if (s_boundTag != null &&
                    s_boundTag == level.FileName)
                    return true;
                return SidecarPairBound(level);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " gate failed open to stock: " +
                    ex.Message);
                return false;
            }
        }

        private static bool SidecarPairBound(LevelInfo level)
        {
            string levelName = level.FileName;
            string levelPath = level.FilePath;
            if (string.IsNullOrEmpty(levelName) ||
                string.IsNullOrEmpty(levelPath))
                return false;
            string key = levelName + "|" + levelPath;
            bool cached;
            if (s_pairCache.TryGetValue(key, out cached))
                return cached;
            bool bound = CheckSidecarPair(levelName, levelPath);
            s_pairCache[key] = bound;
            Debug.Log(kTag + " sidecar pair " + levelName +
                " bound=" + bound);
            return bound;
        }

        private static bool CheckSidecarPair(string levelName,
            string levelPath)
        {
            string levelDir = Path.GetDirectoryName(levelPath);
            if (string.IsNullOrEmpty(levelDir))
                return false;
            string sidecarPath = Path.Combine(levelDir,
                levelName + "-sidecar.json");
            string spPath = levelPath.EndsWith(".sp",
                StringComparison.OrdinalIgnoreCase) &&
                File.Exists(levelPath)
                ? levelPath
                : Path.Combine(levelDir, levelName + ".sp");
            if (!File.Exists(sidecarPath) ||
                !File.Exists(spPath))
                return false;
            JObject root = JObject.Parse(
                File.ReadAllText(sidecarPath));
            if ((string)root["format"] != "D3SIDECAR")
                return false;
            if ((int?)root["schema_version"] != 1)
                return false;
            if ((string)root["level_tag"] != levelName)
                return false;
            if ((string)root["sp_file"] != levelName + ".sp")
                return false;
            string want = (string)root["sp_sha256"];
            if (string.IsNullOrEmpty(want))
                return false;
            return string.Equals(want, Sha256HexOfFile(spPath),
                StringComparison.OrdinalIgnoreCase);
        }

        private static string Sha256HexOfFile(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(fs);
                char[] chars = new char[hash.Length * 2];
                const string hex = "0123456789abcdef";
                for (int i = 0; i < hash.Length; i++)
                {
                    chars[i * 2] = hex[hash[i] >> 4];
                    chars[i * 2 + 1] = hex[hash[i] & 0xF];
                }
                return new string(chars);
            }
        }

        // ---- Points ----

        internal static void ZeroPoints(string why)
        {
            try
            {
                Player p = GameManager.m_local_player;
                if (p == null)
                    return;
                int p1 = p.m_upgrade_points1;
                int p2 = p.m_upgrade_points2;
                if (p1 == 0 && p2 == 0)
                    return;
                p.Networkm_upgrade_points1 = 0;
                p.Networkm_upgrade_points2 = 0;
                Debug.Log(kTag + " suppressed upgrade points " +
                    p1 + "/" + p2 + " -> 0 (" + why + ")");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " zero points failed: " +
                    ex.Message);
            }
        }

        // ---- Menu redirect ----

        internal static bool TryRedirectUpgradeMenu(
            ref MenuState newState)
        {
            try
            {
                if (!ShouldSkipUpgrade(IsD3Level(),
                        GameplayManager.IsMultiplayer,
                        GameplayManager.IsChallengeMode,
                        (int)newState))
                    return false;
                LevelInfo level = GameplayManager.Level;
                bool hasDesc = level != null &&
                    level.LevelDescription != null;
                MenuState target = (MenuState)
                    NextMenuAfterUpgrade(hasDesc);
                ZeroPoints("upgrade screen skipped");
                // UpgradeUpdate CONTINUE exit work, so the
                // advance-level carry serializes exactly as
                // stock (minus the points).
                Player p = GameManager.m_local_player;
                if (p != null)
                {
                    p.UpdateUpgrades();
                    GameplayManager.m_player_data_advance_level =
                        p.Serialize();
                }
                Debug.Log(kTag + " upgrade screen skipped for " +
                    (level == null ? "?" : level.FileName) +
                    " -> " + target);
                newState = target;
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " redirect failed open to " +
                    "stock upgrade screen: " + ex);
                return false;
            }
        }

        // ---- Secret orbs (legacy deployed .sp) ----

        // Returns true when settled (bound sidecar processed,
        // or no D3 sidecar for this level); false to retry
        // while the sidecar bind is deferred.
        internal static bool ProcessStartLevel(string why)
        {
            try
            {
                if (GameplayManager.IsMultiplayer ||
                    GameplayManager.IsChallengeMode)
                    return true;
                LevelInfo level = GameplayManager.Level;
                if (level == null || !level.IsAddOn)
                    return true;
                if (!IsD3Level(level))
                    return true;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return false; // deferred bind; retry
                s_boundTag = data.LevelTag;
                ZeroPoints("StartLevel " + why);
                if (s_doneTag == data.LevelTag)
                    return true;
                s_doneTag = data.LevelTag;
                RemoveSecretOrbs(data);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " StartLevel failed: " + ex);
                return true;
            }
        }

        private static void RemoveSecretOrbs(
            D3Sidecar.SidecarData data)
        {
            List<D3Sidecar.PickupRecord> orbs =
                new List<D3Sidecar.PickupRecord>();
            foreach (D3Sidecar.PickupRecord rec in data.Pickups)
            {
                if (IsSecretOrb(rec.IdentityVia, rec.ItemType,
                        rec.Role))
                    orbs.Add(rec);
            }
            if (orbs.Count == 0)
            {
                Debug.Log(kTag + " no secret orbs in " +
                    data.LevelTag + " (real D3 carriers only)");
                return;
            }
            Item[] items = Item.m_ItemList == null
                ? new Item[0] : Item.m_ItemList.ToArray();
            int removed = 0;
            int flagged = 0;
            foreach (D3Sidecar.PickupRecord orb in orbs)
            {
                Item orbItem = NearestItem(items, orb.Pos,
                    ItemType.UPGRADE_L1, kSecretMatchRadius);
                if (orbItem != null)
                {
                    Debug.Log(kTag + " removing invented secret " +
                        "orb at " + orb.Pos + " in " +
                        data.LevelTag);
                    if (orbItem.c_go != null)
                        UnityEngine.Object.Destroy(orbItem.c_go);
                    else
                        UnityEngine.Object.Destroy(
                            orbItem.gameObject);
                    removed++;
                }
                // Secret tally moves to the nearest real D3
                // pickup record (exact D3 art, already placed
                // in the pit by D3).
                D3Sidecar.PickupRecord best = null;
                float bestDist = float.MaxValue;
                foreach (D3Sidecar.PickupRecord rec in
                    data.Pickups)
                {
                    float dist = Vector3.Distance(rec.Pos,
                        orb.Pos);
                    if (dist < bestDist &&
                        IsSecretReplacement(rec.IdentityVia,
                            rec.ItemType, rec.Role, dist))
                    {
                        best = rec;
                        bestDist = dist;
                    }
                }
                if (best != null)
                {
                    Item real = NearestItem(items, best.Pos,
                        null, kSecretMatchRadius);
                    if (real != null && !real.m_secret)
                    {
                        real.m_secret = true;
                        flagged++;
                        Debug.Log(kTag + " secret flag -> real " +
                            "D3 pickup " + (best.D3Name ?? "?") +
                            " (" + best.ItemType + ") at " +
                            best.Pos + " dist " +
                            bestDist.ToString("0.00"));
                    }
                }
            }
            Debug.Log(kTag + " secret orbs removed " + removed +
                "/" + orbs.Count + ", real pickups flagged " +
                flagged + " in " + data.LevelTag);
        }

        private static Item NearestItem(Item[] items, Vector3 pos,
            ItemType? type, float radius)
        {
            Item best = null;
            float bestDist = radius;
            foreach (Item item in items)
            {
                if (item == null)
                    continue;
                if (type.HasValue && item.m_type != type.Value)
                    continue;
                float dist = Vector3.Distance(
                    item.transform.position, pos);
                if (dist <= bestDist)
                {
                    best = item;
                    bestDist = dist;
                }
            }
            return best;
        }

        internal static void StartLevel()
        {
            if (ProcessStartLevel("StartLevel"))
                return;
            s_retryUntil = Time.time + kRetrySeconds;
            if (s_driver != null)
                UnityEngine.Object.Destroy(s_driver);
            s_driver = new GameObject("D3UpgradeScreenDriver");
            s_driver.AddComponent<D3UpgradeScreenDriver>();
        }

        internal static void Tick()
        {
            if (Time.time > s_retryUntil)
            {
                Debug.Log(kTag + " StartLevel retry gave up; " +
                    "secret orbs (if any) stand this load");
                StopDriver();
                return;
            }
            if (ProcessStartLevel("retry"))
                StopDriver();
        }

        private static void StopDriver()
        {
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
        }
    }

    public class D3UpgradeScreenDriver : MonoBehaviour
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
                D3UpgradeScreen.Tick();
            }
            catch (Exception ex)
            {
                Debug.Log("[D3UpgradeScreen] driver failed: " +
                    ex);
                enabled = false;
            }
        }
    }

    [HarmonyPatch(typeof(MenuManager), "ChangeMenuState")]
    internal static class D3UpgradeScreen_ChangeMenuState
    {
        static void Prefix(ref MenuState new_state)
        {
            D3UpgradeScreen.TryRedirectUpgradeMenu(
                ref new_state);
        }
    }

    [HarmonyPatch(typeof(Player), "AddUpgradePoint")]
    internal static class D3UpgradeScreen_AddUpgradePoint
    {
        static bool Prefix(bool super)
        {
            if (!D3UpgradeScreen.ShouldSuppressPoints(
                    D3UpgradeScreen.IsD3Level(),
                    GameplayManager.IsMultiplayer,
                    GameplayManager.IsChallengeMode))
                return true;
            Debug.Log("[D3UpgradeScreen] suppressed " +
                (super ? "super " : "") +
                "upgrade point grant on D3 level");
            return false;
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "EscapeLevel")]
    internal static class D3UpgradeScreen_EscapeLevel
    {
        static void Postfix()
        {
            if (D3UpgradeScreen.IsD3Level())
                D3UpgradeScreen.ZeroPoints(
                    "EscapeLevel grant");
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "AdvanceLevel")]
    internal static class D3UpgradeScreen_AdvanceLevel
    {
        static void Prefix()
        {
            if (D3UpgradeScreen.IsD3Level())
                D3UpgradeScreen.ZeroPoints(
                    "AdvanceLevel carry");
        }
    }

    [HarmonyPatch(typeof(Player), "InitializeForNewGame")]
    internal static class D3UpgradeScreen_InitializeForNewGame
    {
        static void Postfix(LevelInfo start_level)
        {
            if (D3UpgradeScreen.IsD3Level(start_level))
                D3UpgradeScreen.ZeroPoints(
                    "InitializeForNewGame loadout seed");
        }
    }

    [HarmonyPatch(typeof(Player), "Deserialize")]
    internal static class D3UpgradeScreen_Deserialize
    {
        static void Postfix()
        {
            if (D3UpgradeScreen.IsD3Level())
                D3UpgradeScreen.ZeroPoints(
                    "Deserialize save/carry/checkpoint");
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(690)]
    internal static class D3UpgradeScreen_StartLevel
    {
        static void Postfix()
        {
            try { D3UpgradeScreen.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3UpgradeScreen] StartLevel " +
                    "failed: " + ex);
            }
        }
    }
}
