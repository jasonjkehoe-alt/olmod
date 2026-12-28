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
    //
    // Dec 23 2026 L2 crash (07:51 CT, UnityPlayer AV in
    // Camera.RaycastTry via SendMouseEvents, same site as
    // Dec 16): the guard never fired after the pause
    // menu -- SwitchToMenu ended the LevelSession
    // (gen=2, log line 91725) and resume never re-began
    // it, so Scan() returned at the InGameplay gate for
    // the rest of L2. First Infinity/NaN collider line
    // 94085 (detached moving_sm10) after resume, 71,812
    // such lines total, hunter item colliders poisoned
    // at the tower door, player root NaN at frame 277997
    // (line 388515) with zero PLAYER restore lines, then
    // the AV. Fixes, all general:
    //   - LevelSession: pause no longer ends the session
    //     + GAMEPLAY self-heal re-begin (see there).
    //   - Full transform check everywhere: position AND
    //     rotation (finite, sane norm) AND scale (finite;
    //     negative/zero BoxCollider scale disables the
    //     collider, visual kept). The old localPosition-
    //     only moving_sm check passed scale/rotation
    //     poison straight into the collider matrix.
    //   - moving_sm cache refreshes (2 s) so matcen /
    //     death-debris carriers spawned after StartLevel
    //     join the scan; 1 s all-collider sweep disables
    //     any enabled collider whose world matrix is
    //     non-finite (door slab, item, debris, ship
    //     child -- carrier-agnostic), re-enables on
    //     recovery, logs each instance once.
    //   - Player/robot/item repair restores rotation and
    //     scale too, not just position; player children
    //     (camera/mesh collider) checked and restored to
    //     last-good local; player log throttled 1/s.
    //   - Driver runs first (execution order -32000) and
    //     re-checks player/robots in LateUpdate, so a
    //     NaN created by physics is cleaned before the
    //     next frame's mouse raycast / render.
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
        private static readonly Dictionary<int, Quaternion>
            s_lastGoodRot =
                new Dictionary<int, Quaternion>();
        private static readonly Dictionary<int, Vector3>
            s_lastGoodScale =
                new Dictionary<int, Vector3>();
        private static readonly Dictionary<int, Quaternion>
            s_lastGoodLocalRot =
                new Dictionary<int, Quaternion>();
        private static readonly Dictionary<int, Vector3>
            s_lastGoodLocalScale =
                new Dictionary<int, Vector3>();
        private static readonly HashSet<int> s_knownMoving =
            new HashSet<int>();
        private static readonly HashSet<int>
            s_sweepDisabled = new HashSet<int>();
        private static readonly HashSet<int> s_sweepSeen =
            new HashSet<int>();
        private static float s_nextSweep;
        private static float s_nextRefresh;
        private static float s_refreshLogNext;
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
        private static Quaternion s_playerLastGoodRot =
            Quaternion.identity;
        private static Vector3 s_playerLastGoodScale =
            Vector3.one;
        private static bool s_playerHasGood;
        private static float s_playerLogNext;
        private static int s_playerSuppressed;
        // FPS slice A (Dec 27 2026, ranked 3): full
        // Scan ran in BOTH Update and FixedUpdate
        // (2x/frame: item ToArray + scan, moving_sm
        // scan of up to 2,772 transforms), and the
        // 1 s/2 s whole-scene refreshes all fired on
        // the same phase. Now: full Scan at most once
        // per rendered frame (first of Update/
        // FixedUpdate wins; LateUpdate ScanActors
        // still cleans player/robots post-physics
        // every frame), moving_sm scanned in rotating
        // quarter slices (full coverage every 4 frames;
        // parked transforms still re-pinned EVERY
        // frame via s_parkedList), item list iterated
        // in place (no ToArray alloc), and periodic
        // refreshes phase-offset from each other and
        // from the 1 s pickup rescans. A NaN created
        // mid-frame in an item/moving_sm is caught
        // next frame instead of same-frame FixedUpdate
        // (player/robot path unchanged).
        private static int s_lastScanFrame = -1;
        private static int s_movingSlice;
        private static readonly List<Transform>
            s_parkedList = new List<Transform>();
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

        // Pure (offline-verifier driven): rotation is usable
        // only finite with a sane norm -- a zero or scaled
        // quaternion poisons the collider matrix exactly
        // like a NaN position.
        internal static bool FiniteQuat(Quaternion q)
        {
            if (float.IsNaN(q.x) || float.IsInfinity(q.x) ||
                float.IsNaN(q.y) || float.IsInfinity(q.y) ||
                float.IsNaN(q.z) || float.IsInfinity(q.z) ||
                float.IsNaN(q.w) || float.IsInfinity(q.w))
                return false;
            float n = q.x * q.x + q.y * q.y +
                q.z * q.z + q.w * q.w;
            return n > 0.5f && n < 2f;
        }

        // Pure: scale class. 0 ok (finite, all > 0),
        // 1 non-finite, 2 finite but negative/zero axis
        // (mirrored/degenerate: visual may be intended,
        // BoxCollider geometry is not -- Unity forces the
        // size positive and warns; disable the collider).
        internal static int ScaleClass(Vector3 v)
        {
            if (!Finite(v))
                return 1;
            if (v.x <= 0f || v.y <= 0f || v.z <= 0f)
                return 2;
            return 0;
        }

        // Pure: transform verdict. 0 ok, 1 park/restore
        // (non-finite pos/rot/scale), 2 colliders-off only
        // (negative/zero scale, transform itself finite).
        internal static int DecideTransform(bool badPos,
            bool badRot, int scaleClass)
        {
            if (badPos || badRot || scaleClass == 1)
                return 1;
            if (scaleClass == 2)
                return 2;
            return 0;
        }

        // Pure: player restore verdict. 0 none,
        // 1 restore last-good pos/rot/scale + zero vel,
        // 2 no last-good: zero vel + identity rot/scale.
        internal static int DecidePlayerRestore(bool badPos,
            bool badRot, bool badScale, bool badVel,
            bool hasGood)
        {
            if (!badPos && !badRot && !badScale && !badVel)
                return 0;
            return hasGood ? 1 : 2;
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
            s_knownMoving.Clear();
            foreach (Transform t in
                     UnityEngine.Object
                         .FindObjectsOfType<Transform>())
            {
                if (t != null &&
                    t.name.StartsWith("moving_sm"))
                {
                    s_movingSm.Add(t);
                    s_knownMoving.Add(t.GetInstanceID());
                }
            }
            Debug.Log(kTag + " cached " + s_movingSm.Count +
                " moving_sm transform(s) for NaN scan");
        }

        // Carriers spawned after StartLevel (matcen bots,
        // death debris clones) were never scanned -- the
        // Dec 23 poisoned moving_sm10 was a detached root
        // the StartLevel cache did not own. Merge new
        // moving_sm transforms in periodically.
        private static void RefreshMovingSm()
        {
            int added = 0;
            foreach (Transform t in
                     UnityEngine.Object
                         .FindObjectsOfType<Transform>())
            {
                if (t == null ||
                    !t.name.StartsWith("moving_sm"))
                    continue;
                if (s_knownMoving.Add(t.GetInstanceID()))
                {
                    s_movingSm.Add(t);
                    added++;
                }
            }
            if (added > 0 && Time.time >= s_refreshLogNext)
            {
                s_refreshLogNext = Time.time + 30f;
                Debug.Log(kTag + " cache refresh: +" + added +
                    " new moving_sm transform(s), now " +
                    s_movingSm.Count +
                    " (spawned carriers join NaN scan)");
            }
        }

        private static string HierarchyPath(Transform t)
        {
            string path = t.name;
            Transform p = t.parent;
            int depth = 0;
            while (p != null && depth < 6)
            {
                path = p.name + "/" + path;
                p = p.parent;
                depth++;
            }
            return path;
        }

        // Carrier-agnostic collider firewall (1 s): any
        // ENABLED collider whose world transform matrix is
        // non-finite -- or a BoxCollider on negative/zero
        // lossy scale or bad size -- is disabled before it
        // can spam the log (71,812 lines Dec 23) or push
        // NaN into a physics contact. Re-enabled when the
        // transform reads clean again. Each instance logs
        // once. Door slabs, items, debris, ship children:
        // no carrier type is exempt.
        private static void SweepColliders()
        {
            Collider[] all = UnityEngine.Object
                .FindObjectsOfType<Collider>();
            if (all == null)
                return;
            foreach (Collider c in all)
            {
                if (c == null || c.transform == null)
                    continue;
                int id = c.GetInstanceID();
                Transform t = c.transform;
                bool bad = !Finite(t.position) ||
                    !FiniteQuat(t.rotation) ||
                    ScaleClass(t.lossyScale) == 1;
                if (!bad && c is BoxCollider)
                {
                    BoxCollider bc = (BoxCollider)c;
                    bad = ScaleClass(t.lossyScale) == 2 ||
                        ScaleClass(bc.size) != 0;
                }
                if (!bad)
                {
                    if (s_sweepDisabled.Remove(id) &&
                        !c.enabled)
                    {
                        c.enabled = true;
                        Debug.Log(kTag +
                            " sweep re-enabled recovered" +
                            " collider " + HierarchyPath(t));
                    }
                    continue;
                }
                if (!c.enabled)
                    continue;
                c.enabled = false;
                s_sweepDisabled.Add(id);
                s_neutralized++;
                if (s_sweepSeen.Add(id))
                    Debug.Log(kTag +
                        " sweep DISABLED poisoned collider" +
                        " " + HierarchyPath(t) +
                        " pos=" + t.position +
                        " lossyScale=" + t.lossyScale +
                        " (non-finite matrix or negative" +
                        " box scale; re-enabled on" +
                        " recovery)");
            }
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
        // last-good pos/rot/scale and zero velocity the
        // same frame; children (camera controller, mesh
        // collider) restored to last-good local so a
        // poisoned child cannot keep the matrix NaN under
        // a clean root. Log throttled 1/s with a
        // suppressed count (the old code logged and
        // counted every frame).
        private static void ScanPlayer()
        {
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null || ship.transform == null)
                return;
            Transform t = ship.transform;
            Vector3 pos = t.position;
            Quaternion rot = t.rotation;
            Vector3 scale = t.localScale;
            Rigidbody rb = ship.c_rigidbody;
            bool badVel = rb != null &&
                (!Finite(rb.velocity) ||
                 !Finite(rb.angularVelocity));
            bool badPos = !Finite(pos);
            bool badRot = !FiniteQuat(rot);
            bool badScale = ScaleClass(scale) != 0;
            int action = DecidePlayerRestore(badPos, badRot,
                badScale, badVel, s_playerHasGood);
            if (action == 0)
            {
                s_playerLastGood = pos;
                s_playerLastGoodRot = rot;
                s_playerLastGoodScale = scale;
                s_playerHasGood = true;
            }
            else
            {
                if (action == 1)
                {
                    t.position = s_playerLastGood;
                    t.rotation = s_playerLastGoodRot;
                    t.localScale = s_playerLastGoodScale;
                }
                else
                {
                    if (!badPos)
                        s_playerLastGood = pos;
                    t.rotation = Quaternion.identity;
                    t.localScale = Vector3.one;
                }
                if (rb != null)
                {
                    rb.velocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
                if (Time.time >= s_playerLogNext)
                {
                    s_playerLogNext = Time.time + 1f;
                    s_neutralized++;
                    Debug.Log(kTag +
                        " PLAYER ship non-finite pos=" + pos +
                        " badRot=" + badRot +
                        " badScale=" + badScale +
                        " badVel=" + badVel +
                        "; restored last-good " +
                        (s_playerHasGood
                            ? s_playerLastGood.ToString()
                            : "none") +
                        ", velocity zeroed" +
                        (s_playerSuppressed > 0
                            ? " (+" + s_playerSuppressed +
                              " suppressed)"
                            : ""));
                    s_playerSuppressed = 0;
                }
                else
                    s_playerSuppressed++;
            }
            // Children: local transform poison under a
            // clean root (the _cam_controller /
            // _ship_mesh_collider path in the crash log).
            foreach (Transform child in
                     ship.GetComponentsInChildren<Transform>(
                         true))
            {
                if (child == null || child == t)
                    continue;
                int cid = child.GetInstanceID();
                Vector3 lp = child.localPosition;
                Quaternion lr = child.localRotation;
                Vector3 ls = child.localScale;
                int verdict = DecideTransform(!Finite(lp),
                    !FiniteQuat(lr), ScaleClass(ls));
                if (verdict == 0)
                {
                    s_lastGoodLocal[cid] = lp;
                    s_lastGoodLocalRot[cid] = lr;
                    s_lastGoodLocalScale[cid] = ls;
                    continue;
                }
                if (verdict == 2)
                {
                    // Mirrored/degenerate child scale:
                    // colliders off, visual kept.
                    DisableCollidersTracked(cid,
                        child.gameObject);
                    continue;
                }
                Vector3 glp;
                Quaternion glr;
                Vector3 gls;
                child.localPosition =
                    s_lastGoodLocal.TryGetValue(cid, out glp)
                        ? glp : Vector3.zero;
                child.localRotation =
                    s_lastGoodLocalRot.TryGetValue(cid,
                        out glr)
                        ? glr : Quaternion.identity;
                child.localScale =
                    s_lastGoodLocalScale.TryGetValue(cid,
                        out gls)
                        ? gls : Vector3.one;
                DisableCollidersTracked(cid,
                    child.gameObject);
                if (s_seen.Add(cid))
                {
                    s_neutralized++;
                    Debug.Log(kTag +
                        " PLAYER child poisoned " +
                        HierarchyPath(child) +
                        " localPos=" + lp +
                        "; restored last-good local," +
                        " colliders off");
                }
            }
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
                bool finite = Finite(pos) && !badVel &&
                    FiniteQuat(t.rotation) &&
                    ScaleClass(t.localScale) == 0;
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
                        s_lastGoodRot[id] = t.rotation;
                        s_lastGoodScale[id] = t.localScale;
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
                    Quaternion groot;
                    Vector3 gscale;
                    t.rotation = s_lastGoodRot.TryGetValue(
                        id, out groot)
                        ? groot : Quaternion.identity;
                    t.localScale =
                        s_lastGoodScale.TryGetValue(id,
                            out gscale)
                            ? gscale : Vector3.one;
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
                    Quaternion qrot;
                    Vector3 qscale;
                    if (s_lastGoodRot.TryGetValue(id,
                            out qrot))
                        t.rotation = qrot;
                    if (s_lastGoodScale.TryGetValue(id,
                            out qscale))
                        t.localScale = qscale;
                    if (rb != null)
                    {
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                    }
                }
            }
        }

        // Player/robots only, for LateUpdate: clean a
        // physics-created NaN before render / next frame
        // mouse raycast without re-running the full scan.
        internal static void ScanActors()
        {
            if (!LevelSession.InGameplay())
                return;
            ScanPlayer();
            ScanRobots();
        }

        internal static void Scan()
        {
            if (!LevelSession.InGameplay())
                return;
            if (s_lastScanFrame == Time.frameCount)
                return;
            s_lastScanFrame = Time.frameCount;
            ScanPlayer();
            ScanRobots();
            if (Time.time >= s_nextSweep)
            {
                s_nextSweep = Time.time + 1f;
                SweepColliders();
            }
            if (Time.time >= s_nextRefresh)
            {
                s_nextRefresh = Time.time + 2f;
                RefreshMovingSm();
            }
            s_nanItems = 0;
            s_nanMoving = 0;
            if (Item.m_ItemList != null)
            {
                // In-place index loop (no ToArray alloc
                // per scan). Neutralize/repair do not
                // remove from m_ItemList; the count is
                // re-read each step so a shrink cannot
                // overrun.
                for (int ii = 0;
                     ii < Item.m_ItemList.Count; ii++)
                {
                    Item item = Item.m_ItemList[ii];
                    if (item == null) continue;
                    Transform t = item.transform;
                    if (t == null) continue;
                    Vector3 pos = t.position;
                    Vector3 scale = t.localScale;
                    bool badPos = !Finite(pos);
                    bool badRot = !FiniteQuat(t.rotation);
                    bool badScale = ScaleClass(scale) != 0 ||
                        ScaleClass(t.lossyScale) == 1;
                    int id = item.GetInstanceID();
                    if (!badPos && !badRot && !badScale)
                    {
                        s_lastGood[id] = pos;
                        s_lastGoodRot[id] = t.rotation;
                        s_lastGoodScale[id] = scale;
                    }
                    else if (badRot || badScale)
                        badPos = true;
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
                            Quaternion irot;
                            Vector3 iscale;
                            t.rotation =
                                s_lastGoodRot.TryGetValue(
                                    id, out irot)
                                    ? irot
                                    : Quaternion.identity;
                            t.localScale =
                                s_lastGoodScale.TryGetValue(
                                    id, out iscale)
                                    ? iscale : Vector3.one;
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
                        Quaternion nrot;
                        Vector3 nscale;
                        t.rotation =
                            s_lastGoodRot.TryGetValue(id,
                                out nrot)
                                ? nrot : Quaternion.identity;
                        t.localScale =
                            s_lastGoodScale.TryGetValue(id,
                                out nscale)
                                ? nscale : Vector3.one;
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
            // moving_sm* keyframe submodels: local pos/rot/
            // scale is the cheap per-frame check (world
            // matrix poison under a carrier parent is the
            // collider sweep's job). Non-finite -> park at
            // last-good local pos/rot/scale, colliders off,
            // re-pinned every scan so an animation driver
            // cannot re-poison the matrix. Negative/zero
            // scale alone -> BoxColliders off, visual and
            // animation kept, colliders restored when the
            // scale reads positive again.
            // Rotating quarter slice + parked re-pin.
            // Slice bounds are computed on the count at
            // scan start; null removal inside the slice
            // only shrinks indices above the cursor
            // (iterating downwards), so coverage stays
            // exact over 4 frames.
            int sliceCount = s_movingSm.Count;
            int sliceSize = (sliceCount + 3) / 4;
            int sliceLo = s_movingSlice * sliceSize;
            int sliceHi = System.Math.Min(sliceCount,
                sliceLo + sliceSize);
            s_movingSlice = (s_movingSlice + 1) & 3;
            for (int pass = 0; pass < 2; pass++)
            {
              int lo = pass == 0 ? sliceLo : 0;
              int hi = pass == 0
                  ? sliceHi : s_parkedList.Count;
              for (int i = hi - 1; i >= lo; i--)
              {
                Transform t = pass == 0
                    ? s_movingSm[i] : s_parkedList[i];
                if (pass == 1 && t != null &&
                    !s_parked.Contains(
                        t.GetInstanceID()))
                {
                    s_parkedList.RemoveAt(i);
                    continue;
                }
                if (t == null)
                {
                    if (pass == 0)
                        s_movingSm.RemoveAt(i);
                    else
                        s_parkedList.RemoveAt(i);
                    continue;
                }
                Vector3 local = t.localPosition;
                Quaternion lrot = t.localRotation;
                Vector3 lscale = t.localScale;
                int id = t.GetInstanceID();
                int verdict = DecideTransform(
                    !Finite(local), !FiniteQuat(lrot),
                    ScaleClass(lscale));
                if (verdict == 0)
                {
                    if (!s_parked.Contains(id))
                    {
                        s_lastGoodLocal[id] = local;
                        s_lastGoodLocalRot[id] = lrot;
                        s_lastGoodLocalScale[id] = lscale;
                        RestoreColliders(id, t.name);
                    }
                    continue;
                }
                if (verdict == 2 && !s_parked.Contains(id))
                {
                    DisableCollidersTracked(id,
                        t.gameObject);
                    if (s_seen.Add(id))
                    {
                        s_neutralized++;
                        Debug.Log(kTag + " " + t.name +
                            " negative/zero localScale=" +
                            lscale + " parent=" +
                            (t.parent == null
                                ? "null" : t.parent.name) +
                            "; BoxColliders off, visual" +
                            " kept");
                    }
                    continue;
                }
                bool firstPark = s_parked.Add(id);
                if (firstPark)
                {
                    s_nanMoving++;
                    s_parkedList.Add(t);
                }
                Vector3 goodLocal;
                Quaternion goodRot;
                Vector3 goodScale;
                t.localPosition =
                    s_lastGoodLocal.TryGetValue(id,
                        out goodLocal)
                        ? goodLocal
                        : new Vector3(0f, -10000f, 0f);
                t.localRotation =
                    s_lastGoodLocalRot.TryGetValue(id,
                        out goodRot)
                        ? goodRot : Quaternion.identity;
                t.localScale =
                    s_lastGoodLocalScale.TryGetValue(id,
                        out goodScale)
                        ? goodScale : Vector3.one;
                if (firstPark)
                {
                    ZeroVelocity(t.gameObject);
                    DisableCollidersTracked(id,
                        t.gameObject);
                    if (s_seen.Add(id))
                    {
                        s_neutralized++;
                        Debug.Log(kTag + " bad " + t.name +
                            " localPos=" + local +
                            " localScale=" + lscale +
                            " parent=" + (t.parent == null
                                ? "null" : t.parent.name) +
                            "; parked last-good local" +
                            " pos/rot/scale, colliders" +
                            " off");
                    }
                }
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
                s_lastGoodRot.Clear();
                s_lastGoodScale.Clear();
                s_lastGoodLocalRot.Clear();
                s_lastGoodLocalScale.Clear();
                s_sweepDisabled.Clear();
                s_sweepSeen.Clear();
                s_neutralized = 0;
                s_playerHasGood = false;
                s_playerSuppressed = 0;
                // Phase-offset periodic refreshes
                // (FPS slice A). CacheMovingSm +
                // RefreshRobots run below at StartLevel,
                // so delaying their first periodic
                // refresh is safe. Sweep stays immediate
                // (collider firewall at load), then 1 s.
                s_nextRobotRefresh = Time.time + 0.53f;
                s_nextSweep = 0f;
                s_nextRefresh = Time.time + 0.71f;
                s_lastScanFrame = -1;
                s_movingSlice = 0;
                s_parkedList.Clear();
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

    // Run before every other script's Update/FixedUpdate
    // (default order was undefined: stock scripts could
    // consume a NaN transform before the guard scanned).
    [DefaultExecutionOrder(-32000)]
    public class ItemNanGuardDriver : MonoBehaviour
    {
        private void Update()
        {
            ItemNanGuard.Scan();
        }

        private void FixedUpdate()
        {
            ItemNanGuard.Scan();
        }

        // Physics can create the NaN after FixedUpdate;
        // clean player/robots before render and the next
        // frame's SendMouseEvents raycast (the Dec 23 AV
        // site).
        private void LateUpdate()
        {
            ItemNanGuard.ScanActors();
        }
    }
}
