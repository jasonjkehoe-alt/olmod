using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Universal D3 pickup visual scale (Dec 16 2026
    // evening, Jason: "2x on all D3 pickups", one universal
    // scale value). Guns, missiles, packs, keys/passes,
    // energy/shield/ammo, quad, afterburner, secret orbs --
    // every placed Item in a bound D3 level renders its
    // visual at kScale. NOT bot/player projectiles, NOT
    // held/view weapons (those never pass through here).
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
                   name == "D3GlobeVisual";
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

        internal static void ApplyAll(string when)
        {
            try
            {
                if (GameplayManager.IsMultiplayer)
                    return;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return;
                if (data.LevelTag != s_levelTag)
                {
                    s_scaled.Clear();
                    s_levelTag = data.LevelTag;
                }
                if (Item.m_ItemList == null)
                    return;
                int scaled = 0;
                foreach (Item item in
                         Item.m_ItemList.ToArray())
                {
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

        // Fail-open size guard (Dec 16 2026 crash flight):
        // a missile item whose D3 graft is missing keeps
        // its stock vessel at stock size. Scaling the
        // ungrafted stock Falcon/Hunter carrier x2 is what
        // made the packs huge when grafting failed. Pure.
        internal static bool SkipUngraftedMissile(
            string stockItemType, bool hasGraftChild)
        {
            return !hasGraftChild &&
                   stockItemType != null &&
                   stockItemType.StartsWith("MISSILE_");
        }

        // Jason Dec 17 2026: nothing Overload should be 2x,
        // only D3 assets. Shield/energy/ammo items whose D3
        // model grafted (D3GlobePickups) scale via the graft
        // child; ungrafted ones (fallback identities like
        // Cloak/Invulnerability/buddy items, or a missing poc)
        // keep the stock globe at 1x, never 2x. Pure.
        internal static bool SkipUngraftedGlobe(
            string stockItemType, bool hasGraftChild)
        {
            return !hasGraftChild &&
                   (stockItemType == "POWERUP_SHIELD" ||
                    stockItemType == "POWERUP_ENERGY" ||
                    stockItemType == "POWERUP_AMMO");
        }

        private static bool ScaleItem(Item item)
        {
            if (SkipUngraftedMissile(item.m_type.ToString(),
                    item.transform.Find(
                        "D3MissileVisual") != null))
                return false;
            if (SkipUngraftedGlobe(item.m_type.ToString(),
                    item.transform.Find(
                        "D3GlobeVisual") != null))
                return false;
            bool any = false;
            Transform root = item.transform;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (child == null ||
                    IsExcludedChild(child.name))
                    continue;
                if (IsGraftChild(child.name))
                {
                    child.localScale =
                        Vector3.one * kScale;
                    any = true;
                    continue;
                }
                // Only renderer-bearing children are visual;
                // a child with no renderer in its subtree
                // (logic/trigger helper) stays stock.
                if (child.GetComponentInChildren<Renderer>(
                        true) == null)
                    continue;
                child.localScale = child.localScale * kScale;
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
        private float m_next;
        private void Update()
        {
            if (Time.time < m_next)
                return;
            m_next = Time.time + 1f;
            PickupVisualScale.ApplyAll("rescan");
        }
    }
}
