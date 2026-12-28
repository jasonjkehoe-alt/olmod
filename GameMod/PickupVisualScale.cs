using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Universal D3 pickup visual scale (Dec 16 2026
    // evening, Jason: "2x on all D3 pickups", one universal
    // scale value; Dec 17 2026 class table below). NOT
    // bot/player projectiles, NOT held/view weapons (those
    // never pass through here).
    //
    // Scale table by class (Dec 17 2026, Jason: keys way too
    // big at 2x, keys back to original 1x; other D3 pickups
    // stay 2x; nothing Overload twice as big, only D3
    // assets). DecideScale is the one table:
    //   KEY_SECURITY (keys/passes)      1x, always
    //   D3 graft child present          graft 2x (afterburner,
    //                                   quad, missile, globe
    //                                   incl. Rapidfire)
    //   ungrafted graft-class carrier   stock 1x (MISSILE_*,
    //     (stock Overload model)        POWERUP_SHIELD/ENERGY/
    //                                   AMMO, TEMP_* temp
    //                                   powerups)
    //   everything else (D3 guns,       2x, unchanged
    //     super laser, upgrade/secret
    //     globes)
    //
    // Visual-only, trigger untouched (named choice): stock
    // item prefabs keep the mesh on a direct child separate
    // from _trigger / _level_collider / light children
    // (resources.assets inventory Dec 16), so scaling the
    // renderer-bearing children scales what Jason sees
    // while pickup radius, level collision, light and
    // grant logic stay stock-exact. A bigger trigger would
    // change grant feel; he asked for bigger pickups, not
    // easier ones.
    //
    // D3 graft children (afterburner twin-tube, quad,
    // missile item/pack) are normalized to exactly kScale
    // instead of multiplied: the afterburner was already
    // 2x (Dec 14 precedent) and must not become 4x. Stock
    // children multiply their authored scale by kScale
    // once, baseline-captured per instance so re-apply
    // (chunk reactivation, StartLevel re-entry) never
    // compounds. Items spawned later (respawn/drop clones)
    // are caught by the 1 s rescan while the level is bound.
    internal static class PickupVisualScale
    {
        private const string kTag = "[D3PickupScale]";
        // THE universal pickup visual scale. Every pickup
        // visual consumer reads this one value.
        internal const float kScale = 2.0f;

        private static readonly HashSet<int> s_scaled =
            new HashSet<int>();
        // KEY_SECURITY scale decision log once per item per
        // level (Dec 17 2026: keys 1x proven by code+data,
        // close it by log as well as Jason's eye).
        private static readonly HashSet<int> s_keyLogged =
            new HashSet<int>();
        private static GameObject s_driver;
        private static string s_levelTag;

        // Graft child names owned by other consumers; their
        // scale is set to kScale exactly (normalize, never
        // multiply). Pure decision, verifier-driven.
        internal static bool IsGraftChild(string name)
        {
            return name == "D3AfterburnerVisual" ||
                   name == "D3QuadLaserVisual" ||
                   name == "D3MissileVisual" ||
                   name == "D3GlobeVisual" ||
                   name == "D3KeyVisual" ||
                   name == "D3PickupVisual";
        }

        // Children that must never scale: trigger, level
        // collider, lights, automap marker, flare. Pure.
        internal static bool IsExcludedChild(string name)
        {
            return name == "_trigger" ||
                   name == "_level_collider" ||
                   name == "_automap" ||
                   name == "_flare" ||
                   name.StartsWith("_light") ||
                   name.StartsWith("_self_light") ||
                   name.StartsWith("_particles");
        }

        internal static void SessionReset()
        {
            s_scaled.Clear();
            s_keyLogged.Clear();
            s_levelTag = null;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
        }

        internal static void ApplyAll(string when)
        {
            try
            {
                // Rescans do no menu work (Dec 22 session
                // leak); startlevel/rebind binds ungated.
                if (when == "rescan" &&
                    !LevelSession.InGameplay())
                    return;
                if (GameplayManager.IsMultiplayer)
                    return;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return;
                if (data.LevelTag != s_levelTag)
                {
                    s_scaled.Clear();
                    s_keyLogged.Clear();
                    s_levelTag = data.LevelTag;
                }
                if (Item.m_ItemList == null)
                    return;
                int scaled = 0;
                for (int ii = 0;
                     ii < Item.m_ItemList.Count; ii++)
                {
                    Item item = Item.m_ItemList[ii];
                    if (item == null ||
                        item.transform == null)
                        continue;
                    if (!s_scaled.Add(item.GetInstanceID()))
                        continue;
                    if (ScaleItem(item))
                        scaled++;
                }
                if (scaled > 0)
                    Debug.Log(kTag + " " + when + ": scaled " +
                        scaled + " pickup visual(s) x" +
                        kScale + " on " + data.LevelTag);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " " + when +
                    " failed (fail open): " + ex.ToString());
            }
        }

        // THE universal pickup scale table by class (Dec 17
        // 2026; see header). Pure decision, verifier-driven.
        // Returns the visual scale for an item: kScale (2x)
        // or 1f. A graft child, when present, is normalized
        // to the returned scale by ScaleItem.
        internal static float DecideScale(string stockItemType,
            bool hasGraftChild)
        {
            // Keys/passes: original size, graft or not (the
            // D3 keycard graft, when it lands, also rides 1x).
            if (stockItemType == "KEY_SECURITY")
                return 1f;
            if (hasGraftChild)
                return kScale;
            // Ungrafted stock Overload carriers of graft
            // classes never render 2x (Dec 16 crash flight:
            // ungrafted Falcon/Hunter packs huge; Dec 17
            // globe rule: fallback identities like Cloak/
            // Invulnerability/buddy items on POWERUP_* globes
            // and stock TEMP_* powerups like Overdrive stay
            // 1x until their D3 model grafts).
            if (stockItemType != null &&
                (stockItemType.StartsWith("MISSILE_") ||
                 stockItemType.StartsWith("TEMP_") ||
                 stockItemType == "POWERUP_SHIELD" ||
                 stockItemType == "POWERUP_ENERGY" ||
                 stockItemType == "POWERUP_AMMO"))
                return 1f;
            return kScale;
        }

        // Back-compat wrappers (globes verifier): ungrafted
        // missile/globe carriers are the 1x rows above.
        internal static bool SkipUngraftedMissile(
            string stockItemType, bool hasGraftChild)
        {
            return !hasGraftChild &&
                   stockItemType != null &&
                   stockItemType.StartsWith("MISSILE_");
        }

        internal static bool SkipUngraftedGlobe(
            string stockItemType, bool hasGraftChild)
        {
            return !hasGraftChild &&
                   (stockItemType == "POWERUP_SHIELD" ||
                    stockItemType == "POWERUP_ENERGY" ||
                    stockItemType == "POWERUP_AMMO");
        }

        private static bool HasGraftChild(Transform root)
        {
            for (int i = 0; i < root.childCount; i++)
                if (IsGraftChild(root.GetChild(i).name))
                    return true;
            return false;
        }

        private static bool ScaleItem(Item item)
        {
            Transform root = item.transform;
            bool hasGraft = HasGraftChild(root);
            float scale = DecideScale(item.m_type.ToString(),
                hasGraft);
            if (item.m_type.ToString() == "KEY_SECURITY" &&
                s_keyLogged.Add(item.GetInstanceID()))
                Debug.Log(kTag + " KEY_SECURITY decision at " +
                    root.position + " scale=" + scale +
                    " hasGraft=" + hasGraft);
            if (scale == 1f && !hasGraft)
                return false;
            // scale 1x with a graft (keys): fall through so
            // the graft child is normalized to 1x, stock
            // children multiply by 1 (no-op).
            bool any = false;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (child == null ||
                    IsExcludedChild(child.name))
                    continue;
                if (IsGraftChild(child.name))
                {
                    child.localScale =
                        Vector3.one * scale;
                    any = true;
                    continue;
                }
                // Only renderer-bearing children are visual;
                // a child with no renderer in its subtree
                // (logic/trigger helper) stays stock.
                if (child.GetComponentInChildren<Renderer>(
                        true) == null)
                    continue;
                child.localScale = child.localScale * scale;
                any = true;
            }
            return any;
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(
            LevelLifecycle.PrioStartLevelItemNanGuard)]
        internal static class StartLevelPatch
        {
            private static void Postfix()
            {
                ApplyAll("startlevel");
                if (s_driver == null)
                {
                    s_driver = new GameObject(
                        "D3PickupScaleDriver");
                    UnityEngine.Object.DontDestroyOnLoad(
                        s_driver);
                    s_driver.AddComponent<
                        PickupVisualScaleDriver>();
                }
            }
        }
    }

    public class PickupVisualScaleDriver : MonoBehaviour
    {
        // FPS slice A phase offset 0.83 s (see
        // D3GlobePickupsDriver). StartLevel applied.
        private float m_next = -1f;
        private void Update()
        {
            if (m_next < 0f)
                m_next = Time.time + 0.83f;
            if (Time.time < m_next)
                return;
            m_next = Time.time + 1f;
            PickupVisualScale.ApplyAll("rescan");
        }
    }
}
