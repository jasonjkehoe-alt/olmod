using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 museum pickup labels (Dec 29 2026, weapon museum).
    //
    // The museum lays out every D3 identity as a PAIR of
    // respawning pickups; the briefing listed the rows but
    // nothing in-world named them (museum earmark 2: no
    // in-world text labels). This consumer draws one
    // screen-space label per identity above its pair.
    //
    // Gate (all must hold, fail-open to no labels):
    //   - bound D3 sidecar with the opt-in root flag
    //     "museum_labels": true (D3Sidecar.MuseumLabels;
    //     campaign sidecars carry no flag, so campaign
    //     levels never label -- this is a museum/showroom
    //     aid, not a gameplay HUD),
    //   - single player (MP untouched),
    //   - labels built from that sidecar's pickups[].
    // Dedup: museum pairs (and any duplicate placements of
    // one identity) collapse to ONE label at the pair
    // midpoint, keyed by role + weapon/secondary index +
    // D3 name (packs keep their own label: 4packConc is
    // not Concussion). 78 museum pickups -> 39 labels.
    // Text: player_gun/super_laser wear the player_weapons
    // identity name (Plasma, not Plasmacannon; EMD, not
    // EMDlauncher), player_secondary the player_secondaries
    // name (Impact Mortar, Napalm Rocket, Black Shark),
    // everything else its D3 object name (Vauss clip,
    // Energy, QuadLaser...).
    //
    // Honest limits (named): screen-space OnGUI, so labels
    // show through geometry (single-room museum: intended;
    // a multi-room opt-in level would see through walls),
    // no occlusion raycast, default GUI font (not the D3
    // HUD font), distance fade only. Not flight-proven
    // until Jason flies the museum.
    internal static class D3MuseumLabels
    {
        private const string kTag = "[D3MuseumLabels]";
        // Label anchor height above the pickup pair (m).
        internal const float kLabelHeightM = 1.1f;
        // Full alpha inside kFadeNearM, gone at kFadeFarM.
        internal const float kFadeNearM = 34f;
        internal const float kFadeFarM = 62f;

        private class Label
        {
            public string Text;
            public Vector3 Pos; // pair midpoint
            public int Count;   // placements deduped
        }

        private static readonly List<Label> s_labels =
            new List<Label>();
        private static GameObject s_driver;
        private static GUIStyle s_style;
        private static GUIStyle s_shadowStyle;

        // ---- pure decisions (offline-verifier driven) ----

        internal static bool LabelsEnabled(bool sidecarBound,
            bool optInFlag, bool isMultiplayer)
        {
            return sidecarBound && optInFlag && !isMultiplayer;
        }

        // Dedup identity: role + indices + D3 name. Packs
        // share the secondary index with the single, so the
        // D3 name is part of the key (4packConc !=
        // Concussion); Vauss gun != Vauss clip likewise.
        internal static string LabelKey(string role,
            int playerWeaponIndex, int playerSecondaryIndex,
            string d3Name)
        {
            return (role ?? "") + "|" + playerWeaponIndex +
                "|" + playerSecondaryIndex + "|" +
                (d3Name ?? "").ToLowerInvariant();
        }

        internal static string LabelText(string role,
            string d3Name, string weaponName,
            string secondaryName)
        {
            if ((role == "player_gun" ||
                 role == "super_laser") &&
                !string.IsNullOrEmpty(weaponName))
                return weaponName;
            if (role == "player_secondary" &&
                !string.IsNullOrEmpty(secondaryName) &&
                !(d3Name != null && d3Name.StartsWith(
                    "4pack", StringComparison.OrdinalIgnoreCase)))
                return secondaryName;
            return d3Name;
        }

        internal static float LabelAlpha(float distanceM)
        {
            if (distanceM <= kFadeNearM)
                return 1f;
            if (distanceM >= kFadeFarM)
                return 0f;
            return 1f - (distanceM - kFadeNearM) /
                (kFadeFarM - kFadeNearM);
        }

        internal static int LabelFontSize(float distanceM)
        {
            // Readable across the museum rows, not billboard
            // huge up close.
            if (distanceM < 8f)
                return 17;
            if (distanceM < 20f)
                return 15;
            return 13;
        }

        // ---- lifecycle ----

        internal static void StartLevel()
        {
            s_labels.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            bool enabled = LabelsEnabled(data != null,
                data != null && data.MuseumLabels,
                GameplayManager.IsMultiplayer);
            if (!enabled)
                return; // campaign/stock/MP: no labels, ever
            var byKey = new Dictionary<string, Label>();
            foreach (D3Sidecar.PickupRecord rec in data.Pickups)
            {
                if (rec == null ||
                    string.IsNullOrEmpty(rec.D3Name))
                    continue;
                string weaponName = null;
                string secondaryName = null;
                foreach (var w in data.PlayerWeapons)
                    if (w.Index == rec.PlayerWeaponIndex)
                        weaponName = w.Name;
                foreach (var sec in data.PlayerSecondaries)
                    if (sec.Index == rec.PlayerSecondaryIndex)
                        secondaryName = sec.Name;
                string text = LabelText(rec.Role, rec.D3Name,
                    weaponName, secondaryName);
                if (string.IsNullOrEmpty(text))
                    continue;
                string key = LabelKey(rec.Role,
                    rec.PlayerWeaponIndex,
                    rec.PlayerSecondaryIndex, rec.D3Name);
                Label label;
                if (byKey.TryGetValue(key, out label))
                {
                    // Pair midpoint: running average.
                    label.Pos = (label.Pos * label.Count +
                        rec.Pos) / (label.Count + 1);
                    label.Count++;
                }
                else
                {
                    label = new Label
                    {
                        Text = text,
                        Pos = rec.Pos,
                        Count = 1,
                    };
                    byKey[key] = label;
                    s_labels.Add(label);
                }
            }
            if (s_labels.Count == 0)
                return;
            s_driver = new GameObject("D3MuseumLabelsDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<D3MuseumLabelsDriver>();
            Debug.Log(kTag + " labels on for " + data.LevelTag +
                ": " + s_labels.Count + " identities deduped " +
                "from " + data.Pickups.Count + " pickups " +
                "(sidecar museum_labels opt-in)");
        }

        internal static void Draw()
        {
            if (s_labels.Count == 0)
                return;
            if (Event.current == null ||
                Event.current.type != EventType.Repaint)
                return;
            Camera cam = Camera.main;
            if (cam == null)
                return;
            Player player = GameManager.m_local_player;
            if (player == null || player.c_player_ship == null)
                return;
            if (s_style == null)
            {
                s_style = new GUIStyle(GUI.skin.label);
                s_style.alignment = TextAnchor.MiddleCenter;
                s_shadowStyle = new GUIStyle(GUI.skin.label);
                s_shadowStyle.alignment =
                    TextAnchor.MiddleCenter;
            }
            Vector3 camPos = cam.transform.position;
            foreach (Label label in s_labels)
            {
                Vector3 anchor = label.Pos +
                    Vector3.up * kLabelHeightM;
                float dist = Vector3.Distance(camPos, anchor);
                float alpha = LabelAlpha(dist);
                if (alpha <= 0.01f)
                    continue;
                Vector3 screen =
                    cam.WorldToScreenPoint(anchor);
                if (screen.z <= 0f)
                    continue; // behind camera
                float x = screen.x;
                float y = Screen.height - screen.y;
                if (x < -120f || x > Screen.width + 120f ||
                    y < -40f || y > Screen.height + 40f)
                    continue;
                int fontSize = LabelFontSize(dist);
                s_style.fontSize = fontSize;
                s_shadowStyle.fontSize = fontSize;
                s_style.normal.textColor =
                    new Color(1f, 0.92f, 0.55f, alpha);
                s_shadowStyle.normal.textColor =
                    new Color(0f, 0f, 0f, alpha * 0.85f);
                var rect = new Rect(x - 120f, y - 14f,
                    240f, 28f);
                GUI.Label(new Rect(rect.x + 1f, rect.y + 1f,
                    rect.width, rect.height), label.Text,
                    s_shadowStyle);
                GUI.Label(rect, label.Text, s_style);
            }
        }
    }

    public class D3MuseumLabelsDriver : MonoBehaviour
    {
        private void OnGUI()
        {
            try { D3MuseumLabels.Draw(); }
            catch (Exception ex)
            {
                Debug.Log("[D3MuseumLabels] draw failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    internal static class D3MuseumLabels_StartLevel
    {
        // Method-level priority (class-level is ignored by
        // the shipped Harmony, Dec 29 museum log). 700 =
        // after the D3 consumers, before GuideBot default
        // 400; labels depend on nothing but the bound
        // sidecar, so exact slot is not load-bearing.
        [HarmonyPriority(700)]
        private static void Postfix()
        {
            try { D3MuseumLabels.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3MuseumLabels] StartLevel " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }
}
