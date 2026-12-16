using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Dec 15 2026 L2 flight: 273,762 Infinity/NaN collider
    // warnings (entity_item_falcon/shields/energy), fps tank
    // from first door. Exact instances unidentifiable from
    // warning path. Guard scans Items 1/s, logs each bad
    // instance once (type/pos/scale), repairs scale, and
    // disables colliders on non-finite position so warning
    // spam stops. Loud, never silent.
    internal static class ItemNanGuard
    {
        private const string kTag = "[D3ItemNanGuard]";
        private static readonly HashSet<int> s_seen =
            new HashSet<int>();
        private static GameObject s_driver;

        private static bool Finite(Vector3 v)
        {
            return !(float.IsNaN(v.x) || float.IsInfinity(v.x)
                || float.IsNaN(v.y) || float.IsInfinity(v.y)
                || float.IsNaN(v.z) || float.IsInfinity(v.z));
        }

        internal static void Scan()
        {
            // Track D (Dec 16 2026): stock Item.m_ItemList is
            // the live item registry (Item.Awake adds, destroy
            // removes). Iterating it replaces a 1/s
            // FindObjectsOfType<Item> full-scene scan in a
            // 63k-object level, and also covers items in
            // inactive chunks before they activate. Snapshot
            // first: repairing colliders must never mutate the
            // list mid-iteration.
            if (Item.m_ItemList == null) return;
            Item[] items = Item.m_ItemList.ToArray();
            foreach (Item item in items)
            {
                if (item == null) continue;
                Transform t = item.transform;
                Vector3 pos = t.position;
                Vector3 scale = t.localScale;
                Vector3 lossy = t.lossyScale;
                bool badPos = !Finite(pos);
                bool badScale = !Finite(scale) || !Finite(lossy)
                    || scale.x == 0f || scale.y == 0f
                    || scale.z == 0f;
                if (!badPos && !badScale) continue;
                int id = item.GetInstanceID();
                if (s_seen.Add(id))
                    Debug.Log(kTag + " bad item type=" + item.m_type
                        + " name=" + item.name + " pos=" + pos
                        + " localScale=" + scale
                        + " lossyScale=" + lossy
                        + " parent=" + (t.parent == null
                            ? "null" : t.parent.name));
                if (badScale && Finite(scale))
                    t.localScale = new Vector3(
                        scale.x == 0f ? 1f : scale.x,
                        scale.y == 0f ? 1f : scale.y,
                        scale.z == 0f ? 1f : scale.z);
                else if (badScale)
                    t.localScale = Vector3.one;
                if (badPos || !Finite(t.lossyScale))
                {
                    foreach (Collider c in
                        item.GetComponentsInChildren<Collider>(true))
                        c.enabled = false;
                    if (item.c_rigidbody != null)
                        item.c_rigidbody.isKinematic = true;
                }
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        private static class StartLevelPatch
        {
            [HarmonyPriority(LevelLifecycle.PrioStartLevelItemNanGuard)]
            private static void Postfix()
            {
                s_seen.Clear();
                if (s_driver == null)
                {
                    s_driver = new GameObject("D3ItemNanGuardDriver");
                    Object.DontDestroyOnLoad(s_driver);
                    s_driver.AddComponent<ItemNanGuardDriver>();
                }
                Scan();
            }
        }
    }

    public class ItemNanGuardDriver : MonoBehaviour
    {
        private float m_next;
        private void Update()
        {
            if (Time.time < m_next) return;
            m_next = Time.time + 1f;
            ItemNanGuard.Scan();
        }
    }
}
