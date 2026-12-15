using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Thiefbot steal mechanic (bot completion, Dec 15 2026,
    // Jason go). D3 rules verified from source + the Osiris
    // script module AIGame.dll disassembly (the steal logic
    // is script, not engine):
    //
    // Normal Thief (AIGame steal fn 0x1000b3e0, collide
    // event 0x17): TWO steal attempts per bump. Pass 1 uses
    // probability column f1; pass 2 uses f2 if pass 1
    // succeeded, else f3. Random entry order, each of the
    // 27 table entries tried once per pass, first success
    // stops the pass. Table (id, type, f1/f2/f3):
    //   primaries 0-9:        0.7 / 0.5 / 0.7
    //   secondaries 10-19:    0.5..0.9 / 0 / same as f1
    //   items: automap .2/.2/.2, headlight 0/.2/.2,
    //     converter .8/.4/.8, cloak/invuln/quad/rapid
    //     1.0/.6/1.0
    // Capacity 25 weapon entries + 10 item entries.
    // Secondary steal only when ammo > 1; amount
    // min(ammo, floor(rand * cap + 1)),
    // cap = (id > 14 ? 19-id : 14-id) * 0.4 + 1.
    // Laugh RbtThiefLaugh / RbtThiefHehHehHeh (rand%50),
    // grab RbtThiefGrab, death RbtThiefDeath.
    //
    // Superthief (fn ~0x10001d8b, table 0x10029530):
    // weapons+secondaries only, NO items; per-weapon
    // probability (Laser .25, Vauss .1, Microwave .1,
    // Plasma .15, Fusion .3, Super Laser .25, Mass Driver
    // .5, Napalm .5, EMD .2, Omega .5, secondaries .2);
    // it USES the stolen weapon.
    //
    // Overload mapping (named deviations): primaries via
    // PlayerWeapons thief API (Laser/last-gun refused --
    // soft-lock guard); quad item via s_quad; cloak/invuln/
    // rapid/automap/headlight/converter have no persistent
    // Overload inventory state to steal, so those entries
    // are inert (probability mass stays, entry never
    // succeeds); secondaries steal missile ammo via
    // reflection on the player missile-ammo array when
    // present. Death drops everything stolen as pickups at
    // the death position (primary carrier items + quad/
    // ammo), scatter ring. Bump = thief within 2.2 m of the
    // player ship with a 1.5 s re-arm (D3 collide events
    // refire on contact; the re-arm stops a parked thief
    // draining the player every frame -- flee behaviour is
    // stock CLAWBOTB AI here, named).
    //
    // Identity: BotWeapons latch (Thiefbot/superthief
    // gnames only). Fail-open everywhere.
    internal static class ThiefSteal
    {
        internal const string kTag = "[D3Thief]";

        // Pure probability table (offline-verifier driven).
        // kind: 0 primary, 1 secondary, 2 item.
        internal struct Entry
        {
            public int Id;
            public int Kind;
            public float F1, F2, F3;
        }

        internal static readonly Entry[] kTable = BuildTable();

        private static Entry[] BuildTable()
        {
            var list = new List<Entry>();
            for (int i = 0; i < 10; i++)
                list.Add(new Entry { Id = i, Kind = 0,
                    F1 = 0.7f, F2 = 0.5f, F3 = 0.7f });
            float[] sec = { 0.5f, 0.6f, 0.7f, 0.8f, 0.9f,
                            0.5f, 0.6f, 0.7f, 0.8f, 0.9f };
            for (int i = 0; i < 10; i++)
                list.Add(new Entry { Id = 10 + i, Kind = 1,
                    F1 = sec[i], F2 = 0f, F3 = sec[i] });
            // items: 1 automap, 2 headlight, 3 converter,
            // 4 cloak, 5 invuln, 6 quad, 7 rapid
            list.Add(new Entry { Id = 1, Kind = 2,
                F1 = 0.2f, F2 = 0.2f, F3 = 0.2f });
            list.Add(new Entry { Id = 2, Kind = 2,
                F1 = 0f, F2 = 0.2f, F3 = 0.2f });
            list.Add(new Entry { Id = 3, Kind = 2,
                F1 = 0.8f, F2 = 0.4f, F3 = 0.8f });
            for (int i = 4; i <= 7; i++)
                list.Add(new Entry { Id = i, Kind = 2,
                    F1 = 1.0f, F2 = 0.6f, F3 = 1.0f });
            return list.ToArray();
        }

        internal static float SuperProb(int primaryIndex)
        {
            float[] p = { 0.25f, 0.1f, 0.1f, 0.15f, 0.3f,
                          0.25f, 0.5f, 0.5f, 0.2f, 0.5f };
            return primaryIndex >= 0 && primaryIndex <= 9
                ? p[primaryIndex] : 0.2f;
        }

        internal static int SecondaryAmount(int id, int ammo,
            float rand01)
        {
            if (ammo <= 1)
                return 0;
            float cap = (id > 14 ? 19 - id : 14 - id) * 0.4f + 1f;
            int amount = (int)Math.Floor(rand01 * cap + 1f);
            return Math.Min(ammo, Math.Max(1, amount));
        }

        private class Stolen
        {
            public int Primary = -1;
            public int PrimaryAmmo;
            public bool Quad;
            public int SecondaryId = -1;
            public int SecondaryAmmo;
        }

        private class ThiefState
        {
            public Robot Robot;
            public bool Super;
            public float RearmAt;
            public readonly List<Stolen> Loot =
                new List<Stolen>();
        }

        private static readonly Dictionary<int, ThiefState>
            s_thieves = new Dictionary<int, ThiefState>();
        private static readonly Dictionary<string, AudioClip>
            s_clips = new Dictionary<string, AudioClip>();
        private static GameObject s_ticker;

        internal static void OnLatched(Robot robot, string gname)
        {
            try
            {
                bool isThief = gname == "Thiefbot";
                bool isSuper = gname == "superthief";
                if (!isThief && !isSuper)
                    return;
                int id = robot.GetInstanceID();
                if (!s_thieves.ContainsKey(id))
                {
                    s_thieves[id] = new ThiefState
                    {
                        Robot = robot,
                        Super = isSuper,
                        RearmAt = 0f,
                    };
                    Debug.Log(kTag + " tracking " + gname
                        + " (steal on bump, drop on death)");
                }
                EnsureTicker();
                LoadClips();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " OnLatched failed (fail open): "
                    + ex.Message);
            }
        }

        internal static void ClearAll(string why)
        {
            s_thieves.Clear();
        }

        private static void EnsureTicker()
        {
            if (s_ticker != null)
                return;
            s_ticker = new GameObject("D3ThiefTicker");
            UnityEngine.Object.DontDestroyOnLoad(s_ticker);
            s_ticker.AddComponent<ThiefTicker>();
        }

        private static void LoadClips()
        {
            foreach (string name in new[]
                { "RbtThiefLaugh", "RbtThiefHehHehHeh",
                  "RbtThiefGrab", "RbtThiefOveracting" })
            {
                if (s_clips.ContainsKey(name))
                    continue;
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    AudioClip clip =
                        bundle.LoadAsset<AudioClip>(name);
                    if (clip != null)
                    {
                        s_clips[name] = clip;
                        break;
                    }
                }
            }
        }

        private static void PlayAt(string name, Vector3 pos)
        {
            AudioClip clip;
            if (s_clips.TryGetValue(name, out clip) && clip != null)
                AudioSource.PlayClipAtPoint(clip, pos);
        }

        internal static void Tick()
        {
            if (s_thieves.Count == 0)
                return;
            Player player = GameManager.m_local_player;
            if (player == null || player.c_player_ship == null)
                return;
            Vector3 playerPos =
                player.c_player_ship.transform.position;
            var dead = new List<int>();
            foreach (KeyValuePair<int, ThiefState> kv in s_thieves)
            {
                ThiefState state = kv.Value;
                Robot robot = state.Robot;
                if (robot == null)
                {
                    dead.Add(kv.Key);
                    continue;
                }
                if (robot.m_dying)
                {
                    DropLoot(state, robot.transform.position);
                    dead.Add(kv.Key);
                    continue;
                }
                float dist = Vector3.Distance(
                    robot.transform.position, playerPos);
                if (dist <= 2.2f && Time.time >= state.RearmAt)
                {
                    state.RearmAt = Time.time + 1.5f;
                    Bump(state);
                }
            }
            foreach (int id in dead)
                s_thieves.Remove(id);
        }

        private static void Bump(ThiefState state)
        {
            try
            {
                PlayAt("RbtThiefGrab",
                    state.Robot.transform.position);
                bool first = StealPass(state, 1, false);
                bool second = StealPass(state, 2, first);
                if (first || second)
                {
                    string laugh = UnityEngine.Random.Range(0, 50)
                        == 0 ? "RbtThiefHehHehHeh"
                             : "RbtThiefLaugh";
                    PlayAt(laugh, state.Robot.transform.position);
                }
                else
                {
                    Debug.Log(kTag + " bump: not taking anything");
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " Bump failed (fail open): "
                    + ex.Message);
            }
        }

        private static bool StealPass(ThiefState state, int pass,
            bool firstSucceeded)
        {
            int weaponLoot = 0, itemLoot = 0;
            foreach (Stolen s in state.Loot)
            {
                if (s.Quad) itemLoot++;
                else weaponLoot++;
            }
            if (weaponLoot >= 25 && itemLoot >= 10)
                return false;
            var order = new List<Entry>(kTable);
            // Fisher-Yates, D3 random entry order.
            for (int i = order.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                Entry tmp = order[i];
                order[i] = order[j];
                order[j] = tmp;
            }
            foreach (Entry e in order)
            {
                if (state.Super && e.Kind == 2)
                    continue; // superthief: no items
                float prob;
                if (state.Super)
                    prob = e.Kind == 0
                        ? SuperProb(e.Id) : 0.2f;
                else
                    prob = pass == 1 ? e.F1
                        : (firstSucceeded ? e.F2 : e.F3);
                if (prob <= 0f
                    || UnityEngine.Random.value >= prob)
                    continue;
                if (TrySteal(state, e))
                    return true;
            }
            return false;
        }

        private static bool TrySteal(ThiefState state, Entry e)
        {
            if (e.Kind == 0)
            {
                int ammo;
                if (!PlayerWeapons.ThiefStealPrimary(e.Id, out ammo))
                    return false;
                state.Loot.Add(new Stolen
                {
                    Primary = e.Id,
                    PrimaryAmmo = ammo,
                });
                Debug.Log(kTag + " taking "
                    + PlayerWeapons.ThiefPrimaryName(e.Id));
                return true;
            }
            if (e.Kind == 2)
            {
                // Only quad has persistent Overload state.
                if (e.Id == 6 && PlayerWeapons.ThiefStealQuad())
                {
                    state.Loot.Add(new Stolen { Quad = true });
                    Debug.Log(kTag + " taking quadfire");
                    return true;
                }
                return false;
            }
            // Secondary: missile ammo via reflection.
            int taken = StealMissileAmmo(e.Id - 10);
            if (taken <= 0)
                return false;
            state.Loot.Add(new Stolen
            {
                SecondaryId = e.Id,
                SecondaryAmmo = taken,
            });
            Debug.Log(kTag + " taking secondary " + e.Id
                + " ammo=" + taken);
            return true;
        }

        private static int StealMissileAmmo(int slot)
        {
            try
            {
                Player player = GameManager.m_local_player;
                if (player == null)
                    return 0;
                foreach (string field in new[]
                    { "m_missile_ammo", "m_missiles",
                      "missile_ammo" })
                {
                    var fi = player.GetType().GetField(field,
                        System.Reflection.BindingFlags.Public
                        | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance);
                    if (fi == null)
                        continue;
                    Array arr = fi.GetValue(player) as Array;
                    if (arr == null || slot >= arr.Length)
                        continue;
                    int ammo = Convert.ToInt32(arr.GetValue(slot));
                    int amount = SecondaryAmount(slot + 10, ammo,
                        UnityEngine.Random.value);
                    if (amount <= 0)
                        return 0;
                    arr.SetValue(ammo - amount, slot);
                    return amount;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " missile steal failed "
                    + "(fail open): " + ex.Message);
            }
            return 0;
        }

        private static void ReturnMissileAmmo(int slot, int amount)
        {
            try
            {
                Player player = GameManager.m_local_player;
                if (player == null)
                    return;
                foreach (string field in new[]
                    { "m_missile_ammo", "m_missiles",
                      "missile_ammo" })
                {
                    var fi = player.GetType().GetField(field,
                        System.Reflection.BindingFlags.Public
                        | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance);
                    if (fi == null)
                        continue;
                    Array arr = fi.GetValue(player) as Array;
                    if (arr == null || slot >= arr.Length)
                        continue;
                    int ammo = Convert.ToInt32(arr.GetValue(slot));
                    arr.SetValue(ammo + amount, slot);
                    return;
                }
            }
            catch { }
        }

        // Death: explode (stock) and drop everything stolen
        // as pickups in a scatter ring; direct-return as the
        // fallback when a pickup prefab cannot spawn.
        private static void DropLoot(ThiefState state, Vector3 pos)
        {
            PlayAt("RbtThiefOveracting", pos);
            if (state.Loot.Count == 0)
            {
                Debug.Log(kTag + " thief died with no loot");
                return;
            }
            Debug.Log(kTag + " thief died, dropping "
                + state.Loot.Count + " stolen item(s)");
            int i = 0;
            foreach (Stolen s in state.Loot)
            {
                float angle = i * 2.399963f; // golden angle
                Vector3 dropPos = pos + new Vector3(
                    Mathf.Cos(angle) * 1.2f, 0.3f,
                    Mathf.Sin(angle) * 1.2f);
                i++;
                bool spawned = false;
                if (s.Quad)
                    spawned = SpawnItem(
                        ItemPrefab.entity_item_rapid, dropPos);
                else if (s.Primary >= 0)
                    spawned = SpawnPrimaryItem(s.Primary, dropPos);
                else if (s.SecondaryId >= 0)
                {
                    ReturnMissileAmmo(s.SecondaryId - 10,
                        s.SecondaryAmmo);
                    spawned = true; // ammo returned directly
                }
                if (!spawned)
                {
                    // Fallback: hand it straight back rather
                    // than losing the player's gear.
                    if (s.Quad)
                        PlayerWeapons.ThiefReturnQuad();
                    else if (s.Primary >= 0)
                        PlayerWeapons.ThiefReturnPrimary(
                            s.Primary, s.PrimaryAmmo);
                }
            }
            state.Loot.Clear();
        }

        private static bool SpawnItem(ItemPrefab prefab, Vector3 pos)
        {
            try
            {
                GameObject go = PrefabManager.item_prefabs[
                    (int)prefab];
                if (go == null)
                    return false;
                UnityEngine.Object.Instantiate(go, pos,
                    Quaternion.identity);
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " SpawnItem failed: "
                    + ex.Message);
                return false;
            }
        }

        private static bool SpawnPrimaryItem(int index, Vector3 pos)
        {
            // Carrier item per D3 primary index (stock
            // Overload weapon items; pickup re-grants the D3
            // identity through PlayerWeapons.MatchPickup).
            ItemPrefab[] items =
            {
                ItemPrefab.entity_item_impulse,
                ItemPrefab.entity_item_cyclone,
                ItemPrefab.entity_item_reflex,
                ItemPrefab.entity_item_crusher,
                ItemPrefab.entity_item_driller,
                ItemPrefab.entity_item_impulse,
                ItemPrefab.entity_item_lancer,
                ItemPrefab.entity_item_flak,
                ItemPrefab.entity_item_thunderbolt,
                ItemPrefab.entity_item_reflex,
            };
            return SpawnItem(items[index], pos);
        }
    }

    public class ThiefTicker : MonoBehaviour
    {
        private void Update()
        {
            try { ThiefSteal.Tick(); }
            catch (Exception ex)
            {
                Debug.Log(ThiefSteal.kTag + " tick failed "
                    + "(fail open): " + ex.Message);
            }
        }
    }
}
