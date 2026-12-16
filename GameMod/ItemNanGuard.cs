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
    //
    // Dec 16 2026 evening (Supply Hangar FPS flip, probe-
    // proven 8 ms -> 85 ms sustained): disabling colliders
    // was not enough -- the NaN transform, renderer and
    // rigidbody stayed live and the frame cost stayed.
    // Control: earlier moving_sm-only NaN bursts ran at
    // full speed, so log spam alone is not the cost; the
    // hangar flip coincided with NaN energy/shield ITEMS
    // (incl. a parent=null respawn/drop Clone) plus
    // moving_sm10. The guard now fully neutralizes a
    // non-finite object: restore a finite position when
    // one is known (last good / sidecar-free fallback:
    // park far below the level), disable renderers,
    // colliders, particles and rigidbody simulation, and
    // deactivate the GameObject when position itself is
    // non-finite (a NaN transform can never be picked up,
    // rendered or collided with sanely). It also scans
    // beyond Items: moving_sm* keyframe submodels cached
    // at StartLevel (the other NaN source in every burst).
    // Root cause of the NaN itself (chunk activation vs
    // respawn clone vs keyframe pose) is NOT proven --
    // named not-done; the probe now logs NaN + chunk
    // counts so the next flight can pin it.
    internal static class ItemNanGuard
    {
        private const string kTag = "[D3ItemNanGuard]";
        private static readonly HashSet<int> s_seen =
            new HashSet<int>();
        private static readonly Dictionary<int, Vector3>
            s_lastGood = new Dictionary<int, Vector3>();
        private static readonly List<Transform> s_movingSm =
            new List<Transform>();
        private static GameObject s_driver;
        // Probe-visible counters (D3FpsProbe).
        internal static int s_nanItems;
        internal static int s_nanMoving;
        internal static int s_neutralized;

        private static bool Finite(Vector3 v)
        {
            return !(float.IsNaN(v.x) || float.IsInfinity(v.x)
                || float.IsNaN(v.y) || float.IsInfinity(v.y)
                || float.IsNaN(v.z) || float.IsInfinity(v.z));
        }

        // Pure decision (offline-verifier driven): what to
        // do with a transform reading.
        internal enum Verdict { Ok, RepairScale, Neutralize }
        internal static Verdict Decide(bool badPos,
            bool badScale)
        {
            if (badPos)
                return Verdict.Neutralize;
            if (badScale)
                return Verdict.RepairScale;
            return Verdict.Ok;
        }

        private static void Neutralize(GameObject go,
            string what)
        {
            foreach (Renderer r in
                     go.GetComponentsInChildren<Renderer>(true))
                if (r != null)
                    r.enabled = false;
            foreach (Collider c in
                     go.GetComponentsInChildren<Collider>(true))
                if (c != null)
                    c.enabled = false;
            foreach (ParticleSystem ps in
                     go.GetComponentsInChildren<
                         ParticleSystem>(true))
                if (ps != null)
                    ps.Stop();
            Rigidbody rb = go.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.isKinematic = true;
                rb.detectCollisions = false;
            }
            go.SetActive(false);
            s_neutralized++;
            Debug.Log(kTag + " neutralized " + what +
                " (renderers/colliders/particles off, " +
                "rigidbody parked, GameObject inactive)");
        }

        internal static void CacheMovingSm()
        {
            s_movingSm.Clear();
            foreach (Transform t in
                     UnityEngine.Object
                         .FindObjectsOfType<Transform>())
            {
                if (t != null &&
                    t.name.StartsWith("moving_sm"))
                    s_movingSm.Add(t);
            }
            Debug.Log(kTag + " cached " + s_movingSm.Count +
                " moving_sm transform(s) for NaN scan");
        }

        internal static void Scan()
        {
            s_nanItems = 0;
            s_nanMoving = 0;
            // Track D (Dec 16 2026): stock Item.m_ItemList is
            // the live item registry (Item.Awake adds, destroy
            // removes). Iterating it replaces a 1/s
            // FindObjectsOfType<Item> full-scene scan in a
            // 63k-object level, and also covers items in
            // inactive chunks before they activate. Snapshot
            // first: repairing colliders must never mutate the
            // list mid-iteration.
            if (Item.m_ItemList != null)
            {
                Item[] items = Item.m_ItemList.ToArray();
                foreach (Item item in items)
                {
                    if (item == null) continue;
                    Transform t = item.transform;
                    if (t == null) continue;
                    Vector3 pos = t.position;
                    Vector3 scale = t.localScale;
                    Vector3 lossy = t.lossyScale;
                    bool badPos = !Finite(pos);
                    bool badScale = !Finite(scale) ||
                        !Finite(lossy) || scale.x == 0f ||
                        scale.y == 0f || scale.z == 0f;
                    int id = item.GetInstanceID();
                    if (!badPos)
                        s_lastGood[id] = pos;
                    Verdict verdict = Decide(
                        badPos || !Finite(lossy), badScale);
                    if (verdict == Verdict.Ok)
                        continue;
                    if (badPos)
                        s_nanItems++;
                    if (s_seen.Add(id))
                        Debug.Log(kTag + " bad item type=" +
                            item.m_type + " name=" + item.name +
                            " pos=" + pos + " localScale=" +
                            scale + " lossyScale=" + lossy +
                            " parent=" + (t.parent == null
                                ? "null" : t.parent.name) +
                            " verdict=" + verdict);
                    if (verdict == Verdict.Neutralize)
                    {
                        // Restore a finite position first so
                        // deactivation is not the only thing
                        // between the level and a NaN
                        // transform in any later scan.
                        Vector3 good;
                        if (s_lastGood.TryGetValue(id,
                                out good))
                            t.position = good;
                        Neutralize(item.gameObject,
                            "item " + item.m_type + " " +
                            item.name);
                        continue;
                    }
                    if (badScale && Finite(scale))
                        t.localScale = new Vector3(
                            scale.x == 0f ? 1f : scale.x,
                            scale.y == 0f ? 1f : scale.y,
                            scale.z == 0f ? 1f : scale.z);
                    else if (badScale)
                        t.localScale = Vector3.one;
                }
            }
            // moving_sm* keyframe submodels: a NaN pose here
            // poisons the same physics/culling paths. The
            // carrier root stays; only the bad submodel is
            // neutralized.
            for (int i = s_movingSm.Count - 1; i >= 0; i--)
            {
                Transform t = s_movingSm[i];
                if (t == null)
                {
                    s_movingSm.RemoveAt(i);
                    continue;
                }
                if (Finite(t.position) &&
                    Finite(t.lossyScale))
                    continue;
                s_nanMoving++;
                int id = t.GetInstanceID();
                if (s_seen.Add(id))
                    Debug.Log(kTag + " bad " + t.name +
                        " pos=" + t.position +
                        " lossyScale=" + t.lossyScale +
                        " parent=" + (t.parent == null
                            ? "null" : t.parent.name));
                Neutralize(t.gameObject, t.name);
                s_movingSm.RemoveAt(i);
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        private static class StartLevelPatch
        {
            [HarmonyPriority(LevelLifecycle.PrioStartLevelItemNanGuard)]
            private static void Postfix()
            {
                s_seen.Clear();
                s_lastGood.Clear();
                s_neutralized = 0;
                if (s_driver == null)
                {
                    s_driver = new GameObject("D3ItemNanGuardDriver");
                    Object.DontDestroyOnLoad(s_driver);
                    s_driver.AddComponent<ItemNanGuardDriver>();
                }
                CacheMovingSm();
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
