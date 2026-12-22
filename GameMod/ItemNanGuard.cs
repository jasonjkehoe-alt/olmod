using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Dec 15 2026 L2 flight: 273,762 Infinity/NaN collider
    // warnings (entity_item_falcon/shields/energy), fps tank
    // from first door. Guard scans Items, logs each bad
    // instance once, disables colliders on non-finite
    // position. Loud, never silent.
    //
    // Dec 16 2026 evening: fully neutralize non-finite
    // objects (renderers/colliders/particles off, rigidbody
    // parked, GameObject inactive) and scan moving_sm*
    // keyframe submodels cached at StartLevel.
    //
    // Dec 16 2026 crash flight (L2 outside, FPS to ~4 then
    // native AV in Camera.RaycastTry via SendMouseEvents):
    // the 1/s scan was too slow and too narrow. NaN bot
    // hierarchies (moving_sm parent=body), NaN hunter/
    // falcon items and finally a NaN player-ship collider
    // reached physics and the mouse raycast between scans;
    // 217 neutralizations and 613 guard log lines in ~10 s
    // fed the FPS collapse. Firewall now:
    //   - scan every frame (localPosition for the 1469
    //     moving_sm transforms, world pos for items,
    //     robots and the player ship);
    //   - robots and the player ship are scanned too: a
    //     non-finite transform/velocity is restored to the
    //     last good position with velocity zeroed, so NaN
    //     can never reach the camera or mouse raycast;
    //   - moving_sm submodels are parked at last-good
    //     local position with colliders off, NOT
    //     deactivated (deactivating bot hierarchy children
    //     fights the keyframe driver and chunk manager,
    //     which re-enabled them anyway);
    //   - items restore last-good or park far below the
    //     level, velocity zeroed, then deactivate;
    //   - each instance logs and counts once; repeat
    //     re-disable (chunk reactivation) is silent.
    // Root cause of the first NaN (bot death debris vs
    // chunk activation vs keyframe pose) is NOT proven --
    // named not-done; first-bad log lines carry the path.
    //
    // Dec 17 2026 evening: DisableColliders on a robot /
    // moving_sm was permanent -- nothing re-enabled them
    // when the transform recovered finite, so a restored
    // bot stayed visible but unhittable (Jason L2 flight
    // 14:37-15:20 CT: 3 bad BLADESA robots, 33 bad
    // moving_sm, colliders off each time). The guard now
    // records exactly the colliders it switched off (only
    // ones that were on) per instance and restores them
    // on the first finite scan, logging the restore.
    // Colliders that were already off (dead, relevance,
    // stock) are never touched.
    //
    // Dec 21 2026: bound identity pickups (PickupIdentity)
    // and thief loot are repaired to their placed/drop
    // position instead of neutralized -- the neutralize
    // verdict deactivated the L2 afterburner + a quad
    // carrier for a whole level.
    //
    // Dec 21 2026 L2 flight (Jason: bots stuck to wall
    // doing nothing, cavern / medium prison / long tower,
    // periodically around): the Dec 18 latch-once park
    // left 13 visible statues in one flight (6 Scrubber
    // RECOILA + 7 Tubbs BLADESA, probe unhittableVisible
    // 0 -> 3 -> 13, colliders 0/2, vel 0, at D3
    // placements). Park-forever traded the crash for
    // stuck bots. Robots now get bounded recovery:
    // quarantine at last-good (AI/physics/colliders off,
    // movement drivers gated), retry after a backoff
    // (2/4/8 s) only on 30 consecutive finite scans, max
    // 3 strikes; a 4th strike (or NaN at spawn with no
    // last-good) neutralizes hidden + inactive like an
    // item -- never a visible statue, never the Dec 18
    // restore-every-frame loop (recovery is rate-limited
    // and strike-capped). Root NaN source still unproven
    // (batches hit distant Scrubber/Tubbs + items in one
    // frame; RobotDamage push firewall already stands)
    // -- named open, recovery is containment, not a
    // claim the NaN is gone.
    internal static class ItemNanGuard
    {
        private const string kTag = "[D3ItemNanGuard]";
        private static readonly HashSet<int> s_seen =
            new HashSet<int>();
        // Dec 18 crash: latch-once parked robots/moving_sm.
        // Restoring colliders on the first finite frame
        // looped 77,583x when AI re-NaNed velocity each
        // frame -> Physics.Simulate AV. Parked = never
        // restored, never re-logged this level.
        private static readonly HashSet<int> s_parked =
            new HashSet<int>();
        // Dec 21 bounded robot recovery state.
        internal const int kMaxStrikes = 3;
        internal const int kFiniteStreakNeeded = 30;
        private sealed class Recovery
        {
            public int Strikes;
            public bool Quarantined;
            public float RetryAt;
            public int FiniteStreak;
            public bool WasKinematic;
            public bool WasDetect;
            public Vector3 QuarantinePos;
        }
        private static readonly Dictionary<int, Recovery>
            s_recovery = new Dictionary<int, Recovery>();
        private static readonly HashSet<int> s_dead =
            new HashSet<int>();

        internal static bool IsQuarantined(int robotId)
        {
            Recovery r;
            return s_dead.Contains(robotId) ||
                (s_recovery.TryGetValue(robotId, out r) &&
                 r.Quarantined);
        }

        // Pure decision (offline-verifier driven).
        // action: 0 none, 1 quarantine, 2 recover,
        // 3 neutralize (hide), 4 failed-retry strike.
        internal static int DecideRecovery(bool finite,
            bool hasLastGood, bool quarantined, int strikes,
            float now, float retryAt, int finiteStreak)
        {
            if (!finite)
            {
                if (!hasLastGood)
                    return 3;
                if (!quarantined)
                    return strikes + 1 > kMaxStrikes
                        ? 3 : 1;
                if (now > retryAt + 5f && finiteStreak == 0)
                    return strikes + 1 > kMaxStrikes
                        ? 3 : 4;
                return 0;
            }
            if (quarantined && now >= retryAt &&
                finiteStreak + 1 >= kFiniteStreakNeeded)
                return 2;
            return 0;
        }

        internal static float RetryDelayS(int strikes)
        {
            int shift = strikes < 1 ? 1
                : (strikes > 3 ? 3 : strikes);
            return (float)(1 << shift); // 2, 4, 8 s
        }
        private static readonly Dictionary<int, Vector3>
            s_lastGood = new Dictionary<int, Vector3>();
        private static readonly Dictionary<int, Vector3>
            s_lastGoodLocal = new Dictionary<int, Vector3>();
        private static readonly List<Transform> s_movingSm =
            new List<Transform>();
        private static readonly List<Robot> s_robots =
            new List<Robot>();
        // Colliders this guard switched off, per owner
        // instance id, restored on recovery (see header).
        private static readonly Dictionary<int,
            List<Collider>> s_disabled =
            new Dictionary<int, List<Collider>>();
        private static GameObject s_driver;
        private static float s_nextRobotRefresh;
        private static Vector3 s_playerLastGood;
        private static bool s_playerHasGood;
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

        private static void ZeroVelocity(GameObject go)
        {
            foreach (Rigidbody rb in
                     go.GetComponentsInChildren<Rigidbody>(
                         true))
            {
                if (rb == null)
                    continue;
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
        }

        private static void DisableColliders(GameObject go)
        {
            foreach (Collider c in
                     go.GetComponentsInChildren<Collider>(true))
                if (c != null)
                    c.enabled = false;
        }

        // Robot/moving_sm variant: record what we switch
        // off so recovery can restore exactly that set.
        private static void DisableCollidersTracked(
            int ownerId, GameObject go)
        {
            List<Collider> list;
            if (!s_disabled.TryGetValue(ownerId, out list))
            {
                list = new List<Collider>();
                s_disabled[ownerId] = list;
            }
            foreach (Collider c in
                     go.GetComponentsInChildren<Collider>(true))
            {
                if (c == null || !c.enabled)
                    continue;
                c.enabled = false;
                if (!list.Contains(c))
                    list.Add(c);
            }
        }

        private static void RestoreColliders(
            int ownerId, string what)
        {
            List<Collider> list;
            if (!s_disabled.TryGetValue(ownerId, out list))
                return;
            s_disabled.Remove(ownerId);
            int restored = 0;
            foreach (Collider c in list)
            {
                if (c == null)
                    continue;
                c.enabled = true;
                restored++;
            }
            if (restored > 0)
                Debug.Log(kTag + " restored " + restored +
                    " collider(s) on recovered " + what);
        }

        // Item neutralize: renderers/colliders/particles
        // off, rigidbody parked, GameObject inactive.
        // Logs/counts once per instance.
        private static void NeutralizeItem(Item item)
        {
            GameObject go = item.gameObject;
            foreach (Renderer r in
                     go.GetComponentsInChildren<Renderer>(true))
                if (r != null)
                    r.enabled = false;
            DisableColliders(go);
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
            ZeroVelocity(go);
            go.SetActive(false);
            if (s_seen.Add(item.GetInstanceID()))
            {
                s_neutralized++;
                Debug.Log(kTag + " neutralized item " +
                    item.m_type + " " + item.name +
                    " (parked finite, colliders off, " +
                    "GameObject inactive)");
            }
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

        private static void RefreshRobots()
        {
            s_robots.Clear();
            foreach (Robot r in
                     UnityEngine.Object
                         .FindObjectsOfType<Robot>())
                if (r != null)
                    s_robots.Add(r);
        }

        // Player firewall: the crash stack was the camera
        // mouse raycast with a NaN ship collider. Restore
        // last-good and zero velocity the same frame.
        private static void ScanPlayer()
        {
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null || ship.transform == null)
                return;
            Vector3 pos = ship.transform.position;
            Rigidbody rb = ship.c_rigidbody;
            bool badVel = rb != null &&
                (!Finite(rb.velocity) ||
                 !Finite(rb.angularVelocity));
            if (Finite(pos) && !badVel)
            {
                s_playerLastGood = pos;
                s_playerHasGood = true;
                return;
            }
            if (s_playerHasGood)
                ship.transform.position = s_playerLastGood;
            if (rb != null)
            {
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            s_neutralized++;
            Debug.Log(kTag + " PLAYER ship non-finite pos=" +
                pos + " badVel=" + badVel +
                "; restored last-good " +
                (s_playerHasGood
                    ? s_playerLastGood.ToString()
                    : "none") + ", velocity zeroed");
        }

        private static void NeutralizeRobot(Robot robot,
            int id, string why)
        {
            s_dead.Add(id);
            Recovery rec;
            if (s_recovery.TryGetValue(id, out rec))
                rec.Quarantined = false;
            GameObject go = robot.gameObject;
            foreach (Renderer r in
                     go.GetComponentsInChildren<Renderer>(true))
                if (r != null)
                    r.enabled = false;
            DisableColliders(go);
            robot.enabled = false;
            Rigidbody rb = robot.c_rigidbody;
            if (rb != null)
            {
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                rb.isKinematic = true;
                rb.detectCollisions = false;
            }
            go.SetActive(false);
            s_neutralized++;
            Debug.Log(kTag + " NEUTRALIZED robot type=" +
                robot.robot_type + " (" + why +
                "; hidden + inactive, no visible statue)");
        }

        private static void ScanRobots()
        {
            if (Time.time >= s_nextRobotRefresh)
            {
                s_nextRobotRefresh = Time.time + 1f;
                RefreshRobots();
            }
            for (int i = s_robots.Count - 1; i >= 0; i--)
            {
                Robot robot = s_robots[i];
                if (robot == null || robot.transform == null)
                {
                    s_robots.RemoveAt(i);
                    continue;
                }
                Transform t = robot.transform;
                Vector3 pos = t.position;
                Rigidbody rb = robot.c_rigidbody;
                bool badVel = rb != null &&
                    (!Finite(rb.velocity) ||
                     !Finite(rb.angularVelocity));
                int id = robot.GetInstanceID();
                if (s_dead.Contains(id))
                    continue;
                Recovery rec;
                bool hasRec = s_recovery.TryGetValue(
                    id, out rec);
                bool quarantined = hasRec && rec.Quarantined;
                Vector3 good;
                bool hasGood = s_lastGood.TryGetValue(
                    id, out good);
                bool finite = Finite(pos) && !badVel;
                int action = DecideRecovery(finite, hasGood,
                    quarantined,
                    hasRec ? rec.Strikes : 0,
                    Time.time,
                    hasRec ? rec.RetryAt : 0f,
                    hasRec ? rec.FiniteStreak : 0);
                if (finite)
                {
                    if (!quarantined)
                    {
                        s_lastGood[id] = pos;
                        RestoreColliders(id,
                            "robot type=" + robot.robot_type);
                        continue;
                    }
                    // Quarantined but finite: hold position,
                    // count the streak, recover when due.
                    t.position = rec.QuarantinePos;
                    if (rb != null)
                    {
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                    }
                    if (Time.time >= rec.RetryAt)
                        rec.FiniteStreak++;
                    if (action == 2)
                    {
                        rec.Quarantined = false;
                        rec.FiniteStreak = 0;
                        s_lastGood[id] = rec.QuarantinePos;
                        robot.enabled = true;
                        if (rb != null)
                        {
                            rb.isKinematic = rec.WasKinematic;
                            rb.detectCollisions = rec.WasDetect;
                            rb.velocity = Vector3.zero;
                            rb.angularVelocity = Vector3.zero;
                        }
                        RestoreColliders(id,
                            "robot type=" + robot.robot_type);
                        Debug.Log(kTag + " RECOVERED robot" +
                            " type=" + robot.robot_type +
                            " at " + rec.QuarantinePos +
                            " after strike " + rec.Strikes +
                            "/" + kMaxStrikes +
                            " (AI/physics/colliders on)");
                    }
                    continue;
                }
                // Non-finite.
                if (action == 3)
                {
                    NeutralizeRobot(robot, id,
                        hasGood
                            ? "strike " +
                              ((hasRec ? rec.Strikes : 0) + 1) +
                              " exceeds max " + kMaxStrikes
                            : "NaN at spawn, no last-good");
                    continue;
                }
                if (action == 1 || action == 4)
                {
                    if (!hasRec)
                    {
                        rec = new Recovery();
                        s_recovery[id] = rec;
                    }
                    if (!rec.Quarantined && rb != null)
                    {
                        rec.WasKinematic = rb.isKinematic;
                        rec.WasDetect = rb.detectCollisions;
                    }
                    rec.Strikes++;
                    rec.Quarantined = true;
                    rec.FiniteStreak = 0;
                    rec.RetryAt = Time.time +
                        RetryDelayS(rec.Strikes);
                    rec.QuarantinePos = good;
                    t.position = good;
                    if (rb != null)
                    {
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                        rb.isKinematic = true;
                        rb.detectCollisions = false;
                    }
                    DisableCollidersTracked(id,
                        robot.gameObject);
                    robot.enabled = false;
                    s_neutralized++;
                    Debug.Log(kTag + " QUARANTINED robot" +
                        " type=" + robot.robot_type +
                        " pos=" + pos + " badVel=" + badVel +
                        " strike " + rec.Strikes + "/" +
                        kMaxStrikes + " at last-good " +
                        good + ", retry in " +
                        RetryDelayS(rec.Strikes) + "s");
                    continue;
                }
                // Quarantined, still bad, retry not due:
                // silent pin, no log/restore loop.
                if (quarantined)
                {
                    rec.FiniteStreak = 0;
                    t.position = rec.QuarantinePos;
                    if (rb != null)
                    {
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                    }
                }
            }
        }

        internal static void Scan()
        {
            if (!LevelSession.InGameplay())
                return;
            ScanPlayer();
            ScanRobots();
            s_nanItems = 0;
            s_nanMoving = 0;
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
                    bool badPos = !Finite(pos);
                    bool badScale = !Finite(scale) ||
                        scale.x == 0f || scale.y == 0f ||
                        scale.z == 0f;
                    int id = item.GetInstanceID();
                    if (!badPos)
                        s_lastGood[id] = pos;
                    Verdict verdict = Decide(badPos, badScale);
                    if (verdict == Verdict.Ok)
                        continue;
                    if (badPos)
                        s_nanItems++;
                    if (verdict == Verdict.Neutralize)
                    {
                        // Bound identity pickup / thief
                        // loot (Dec 21 2026): REPAIR to
                        // the placed/drop position, never
                        // neutralize. The old verdict
                        // deactivated the L2 afterburner
                        // carrier and a quad carrier for
                        // the whole level (Jason: boost
                        // missing, quad unfindable).
                        // Identity items are D3 powerups;
                        // losing one to a physics NaN is
                        // a soft-lock class, repairing it
                        // is free. Log once per instance.
                        PickupIdentity.Bound bound =
                            PickupIdentity.ForItem(item);
                        if (PickupIdentity.DecideNanItem(
                                badPos, bound != null) == 1)
                        {
                            t.position = bound.PlacedPos;
                            ZeroVelocity(item.gameObject);
                            Rigidbody brb = item.gameObject
                                .GetComponent<Rigidbody>();
                            if (brb != null)
                            {
                                brb.isKinematic = false;
                                brb.detectCollisions = true;
                            }
                            if (!item.gameObject.activeSelf)
                                item.gameObject
                                    .SetActive(true);
                            s_lastGood[id] =
                                bound.PlacedPos;
                            PickupIdentity.NoteRepair();
                            if (s_seen.Add(id))
                                Debug.Log(kTag +
                                    " repaired identity " +
                                    "item role=" + bound.Role +
                                    " type=" + item.m_type +
                                    " to placed pos " +
                                    bound.PlacedPos +
                                    " (NaN guard; NOT " +
                                    "neutralized)");
                            continue;
                        }
                        Vector3 good;
                        t.position =
                            s_lastGood.TryGetValue(id,
                                out good)
                                ? good
                                : new Vector3(0f, -10000f,
                                    0f);
                        NeutralizeItem(item);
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
            // moving_sm* keyframe submodels: localPosition
            // is the cheap per-frame check; a NaN parent bot
            // root is caught by ScanRobots, a NaN pose or
            // detached debris part (parent=null, local ==
            // world) is caught here. Park at last-good
            // local, colliders off, hierarchy stays active.
            for (int i = s_movingSm.Count - 1; i >= 0; i--)
            {
                Transform t = s_movingSm[i];
                if (t == null)
                {
                    s_movingSm.RemoveAt(i);
                    continue;
                }
                Vector3 local = t.localPosition;
                int id = t.GetInstanceID();
                if (Finite(local))
                {
                    if (!s_parked.Contains(id))
                    {
                        s_lastGoodLocal[id] = local;
                        RestoreColliders(id, t.name);
                    }
                    continue;
                }
                if (s_parked.Contains(id))
                {
                    Vector3 pl;
                    t.localPosition =
                        s_lastGoodLocal.TryGetValue(id,
                            out pl) ? pl
                            : new Vector3(0f, -10000f, 0f);
                    continue;
                }
                s_parked.Add(id);
                s_nanMoving++;
                Vector3 goodLocal;
                t.localPosition =
                    s_lastGoodLocal.TryGetValue(id,
                        out goodLocal)
                        ? goodLocal
                        : new Vector3(0f, -10000f, 0f);
                ZeroVelocity(t.gameObject);
                DisableCollidersTracked(id, t.gameObject);
                if (s_seen.Add(id))
                {
                    s_neutralized++;
                    Debug.Log(kTag + " bad " + t.name +
                        " localPos=" + local +
                        " parent=" + (t.parent == null
                            ? "null" : t.parent.name) +
                        "; parked last-good local, " +
                        "colliders off");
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
                s_parked.Clear();
                s_recovery.Clear();
                s_dead.Clear();
                s_disabled.Clear();
                s_lastGood.Clear();
                s_lastGoodLocal.Clear();
                s_neutralized = 0;
                s_playerHasGood = false;
                s_nextRobotRefresh = 0f;
                if (s_driver == null)
                {
                    s_driver = new GameObject("D3ItemNanGuardDriver");
                    Object.DontDestroyOnLoad(s_driver);
                    s_driver.AddComponent<ItemNanGuardDriver>();
                }
                CacheMovingSm();
                RefreshRobots();
                Scan();
            }
        }
    }

    public class ItemNanGuardDriver : MonoBehaviour
    {
        // Every frame, before physics/mouse events consume
        // a NaN transform. The scan is position checks only
        // on the happy path.
        private void Update()
        {
            ItemNanGuard.Scan();
        }

        private void FixedUpdate()
        {
            ItemNanGuard.Scan();
        }
    }
}
