using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Targeted D3 matcen consumer (Dec 17 2026, Jason prison
    // flight: "supposed to push bots?"). The ghost fix keeps
    // the stock RobotMatcen as spawn engine; this consumer
    // enforces the D3 MTCN fields the stock engine cannot
    // express, from the sidecar matcens[] record matched by
    // position (same 1.0 m match as MatcenGhostFix):
    //
    //   max_prod      total-ever production cap. Stock spawns
    //                 forever; D3 checkpoint matcens cap at 2.
    //                 Enforced in a SpawnRobot prefix against
    //                 m_total_spawns (block + log once).
    //   per-type max  prod_1_max + prod_2_max bound the alive
    //                 count: m_matcen_max_robots_alive is
    //                 lowered to that sum when it is tighter
    //                 than the converter's max_alive_children
    //                 value already in the .sp. (Per-slot
    //                 identity is not observable at spawn
    //                 time -- the graft postfix assigns D3
    //                 identity after -- so the sum is the
    //                 honest targeted bound; named limit.)
    //   spawn timing  m_matcen_spawn_wait (editor enum floor
    //                 3 s) is set directly to the D3 cycle:
    //                 mean prod time + postprod_time, clamped
    //                 [0.5, 10]. L2 checkpoint RAS 2+1=3.0
    //                 (unchanged), MinimumLevel mean(2,1)+1
    //                 =2.5, LowerInnerTower mean(1,2)+1=2.5.
    //                 preprod_time (first-production delay)
    //                 has no stock field -- named not-done.
    //   damage+push   D3 matcen.cpp MATCEN_DAMAGE_PER_SECOND
    //                 20 within MATCEN_DAMAGE_DIST 10 D3
    //                 units while producing. Converted scale
    //                 is 0.20, so the radius is 2.0 m. A
    //                 0.25 s driver applies 5 damage (GENERIC,
    //                 FireDamage pattern) plus an outward
    //                 push while the matcen is activated, not
    //                 capped out, and the player is inside
    //                 the stock 50 m production gate. Push
    //                 strength is a named tuning value (D3
    //                 impulse constant not carried in MTCN):
    //                 kPushAccel, Jason judges in flight.
    //
    // Universal + fail-open: no sidecar / no matched record /
    // malformed field = stock behaviour for that matcen.
    // Multiplayer untouched. Every spawn logs name/total/
    // alive/caps so the next flight proves production (stock
    // spawn was silent -- Dec 17 Child A open item).
    internal static class MatcenD3Consumer
    {
        internal const string kTag = "[MatcenD3]";
        internal const float kDamagePerSecond = 20f;
        internal const float kDamageRadiusM = 2.0f; // 10 D3 units x 0.20
        internal const float kPushAccel = 6f; // m/s^2, tuning
        internal const float kTickSeconds = 0.25f;
        internal const float kStockGateM = 50f;

        // Pure: total-ever cap reached? maxProd <= 0 = none.
        internal static bool TotalCapReached(int totalSpawns,
            int maxProd)
        {
            return maxProd > 0 && totalSpawns >= maxProd;
        }

        // Pure: alive cap from per-type maxima. Returns -1
        // when neither type carries a cap (leave stock).
        internal static int PerTypeAliveCap(int prod1Max,
            int prod2Max)
        {
            if (prod1Max <= 0 && prod2Max <= 0)
                return -1;
            return Math.Max(0, prod1Max) +
                   Math.Max(0, prod2Max);
        }

        // Pure (verifier): alive-cap accounting with
        // frozen objective bots excluded (Dec 25 round
        // 2: frozen bots filled caps 8/8, 8/8, 7/7 and
        // production stalled). Revive is primary in the
        // objective driver; exclusion is the backstop,
        // bounded so a permanently frozen stream cannot
        // overproduce without limit: total alive may
        // exceed cap by at most 4.
        internal static int EffectiveAlive(int alive,
            int frozen)
        {
            int eff = alive - Math.Max(0, frozen);
            return eff < 0 ? 0 : eff;
        }
        internal static bool AliveCapAllowsSpawn(
            int alive, int frozen, float cap)
        {
            if (cap <= 0f) return true;
            if (alive < cap) return true;
            return frozen > 0 &&
                EffectiveAlive(alive, frozen) < cap &&
                alive < cap + 4f;
        }

        // Pure: D3 production cycle seconds. 0 = no data
        // (leave stock spawn_wait).
        internal static float SpawnInterval(float prod1Time,
            float prod2Time, float postprodTime)
        {
            float mean;
            if (prod1Time > 0f && prod2Time > 0f)
                mean = (prod1Time + prod2Time) * 0.5f;
            else if (prod1Time > 0f)
                mean = prod1Time;
            else if (prod2Time > 0f)
                mean = prod2Time;
            else
                return 0f;
            // Dec 29 2026 audit: the [0.5, 10] clamp
            // was invented -- D3 matcen cycle is
            // prod_time wait + preprod + postprod
            // (matcen.cpp:1120, 1367-1374) with no
            // cap. Census: 13 of 85 matcens have a
            // D3 cycle over 10 s (up to 601 s, Bay 36
            // Supertrooper) and produced up to 60x
            // too often. No clamp; preprod is added
            // by the script-spawn path.
            return mean + Math.Max(0f, postprodTime);
        }

        // Pure: is the matcen producing (damage/push live)?
        internal static bool IsProducing(bool activated,
            int totalSpawns, int maxProd, float playerDistM)
        {
            return activated &&
                   !TotalCapReached(totalSpawns, maxProd) &&
                   playerDistM >= 0f &&
                   playerDistM < kStockGateM;
        }

        // Script-spawn wait: the D3 cycle as set on
        // the matcen, no invented floor (Dec 29
        // audit); a missing/nonpositive wait falls
        // back to 0.5 s so a malformed record can
        // never spin-spawn. Pure.
        internal static float ScriptWait(float wait)
        {
            return wait > 0f ? wait : 0.5f;
        }

        // Pure (verifier) Dec 29 boss-end: Harmony
        // postfix runs even when the prefix blocked the
        // spawn at max_prod -- the boss-room matcens
        // logged "spawned #4 alive=0" every stock retry
        // (thousands of lines, log/FPS flood). A spawn
        // counts/logs only when the total advanced.
        internal static bool SpawnCounted(int totalSpawns,
            int lastCountedTotal)
        {
            return totalSpawns > lastCountedTotal;
        }

        private class Bound
        {
            public RobotMatcen Matcen;
            public D3Sidecar.MatcenRecord Record;
            public bool CapLogged;
            // Dec 24 L5: script-controlled production.
            public bool ScriptControlled;
            public bool ProdFailLogged;
            public float NextScriptSpawnAt;
            public float LastSpawnAt = -1f;
            public int LastCountedTotal;
        }
        // Recorded script state by levelTag|name: Dallas
        // level_start toggles fire (ScriptState prio 822)
        // before binding (816); recording + reapply on
        // bind + retry-unbound fixes the dropped ON
        // (23 toggles campaign-wide).
        private static readonly Dictionary<string, bool>
            s_recorded = new Dictionary<string, bool>();
        private static string RecordKey(string name)
        {
            string tag = null;
            try
            {
                D3Sidecar.SidecarData d = D3Sidecar.Get();
                if (d != null) tag = d.LevelTag;
            }
            catch (Exception) { }
            return (tag ?? "?") + "|" + (name ?? "?");
        }
        // Pure (verifier): retry only when the name is an
        // emitted robot matcen not yet bound. Vehicle /
        // unemitted / unknown names count done (no wedge).
        internal static bool ShouldRetryUnbound(string name,
            bool isEmittedRecord, bool isVehicleMatcen)
        {
            return name != null && isEmittedRecord &&
                   !isVehicleMatcen;
        }
        // Dec 26 recorded clear: called by
        // ScriptState.StartLevel before roots fire /
        // restore reapplies, so a previous instance's
        // ON/OFF never leaks into fresh/earlier load.
        internal static void ClearRecordedStates()
        {
            if (s_recorded.Count > 0)
                Debug.Log(kTag + " recorded matcen states" +
                    " cleared (" + s_recorded.Count +
                    ") at level start.");
            s_recorded.Clear();
        }
        internal static bool IsEmittedMatcenName(string name)
        {
            try
            {
                D3Sidecar.SidecarData d = D3Sidecar.Get();
                if (d == null || name == null) return false;
                foreach (D3Sidecar.MatcenRecord r in d.Matcens)
                    if (r.Name == name) return true;
            }
            catch (Exception) { }
            return false;
        }

        private static readonly List<Bound> s_bounds =
            new List<Bound>();
        // m_total_spawns / SpawnedRobotsStillAlive are
        // private in the stock assembly (reflection-proven
        // Dec 17 2026); cached AccessTools handles, fail-open
        // to 0/-1 when unavailable.
        private static readonly System.Reflection.FieldInfo
            s_totalSpawnsField = AccessTools.Field(
                typeof(RobotMatcen), "m_total_spawns");
        private static readonly System.Reflection.MethodInfo
            s_aliveMethod = AccessTools.Method(
                typeof(RobotMatcen), "SpawnedRobotsStillAlive");

        internal static int TotalSpawns(RobotMatcen m)
        {
            try
            {
                if (s_totalSpawnsField == null)
                    return 0;
                return (int)s_totalSpawnsField.GetValue(m);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " TotalSpawns failed " +
                    "(fail open): " + ex.Message);
                return 0;
            }
        }

        internal static int AliveCount(RobotMatcen m)
        {
            try
            {
                if (s_aliveMethod == null)
                    return -1;
                return (int)s_aliveMethod.Invoke(m, null);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " AliveCount failed " +
                    "(fail open): " + ex.Message);
                return -1;
            }
        }
        private static GameObject s_driver;

        private static D3Sidecar.MatcenRecord RecordFor(
            Vector3 pos, List<D3Sidecar.MatcenRecord> records)
        {
            D3Sidecar.MatcenRecord best = null;
            float bestDist = MatcenGhostFix.kMatchToleranceM;
            if (records == null)
                return null;
            foreach (D3Sidecar.MatcenRecord rec in records)
            {
                if (rec == null)
                    continue;
                float d = Vector3.Distance(pos, rec.Pos);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = rec;
                }
            }
            return best;
        }

        // Dallas aMatcenSetState / aMatcenSetEnableState:
        // toggle bound RobotMatcen by name/pos. Dec 24
        // flight fix: emitted-but-unbound returns FALSE
        // (ScriptState retry queue reapplies after bind)
        // and the state is recorded for bind/save-load
        // reapply. Vehicle/unemitted counts done.
        internal static bool SetScriptState(string name,
            Vector3 pos, bool hasPos, bool on)
        {
            if (name != null)
                s_recorded[RecordKey(name)] = on;
            Bound best = null;
            float bestDist = float.MaxValue;
            foreach (Bound b in s_bounds)
            {
                if (b.Record != null && name != null &&
                    b.Record.Name == name)
                {
                    best = b;
                    break;
                }
                if (hasPos && b.Matcen != null)
                {
                    float d = Vector3.Distance(
                        b.Matcen.transform.position, pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = b;
                    }
                }
            }
            if (best == null || best.Matcen == null ||
                (hasPos && bestDist > 2.0f &&
                 (best.Record == null ||
                  best.Record.Name != name)))
            {
                bool retry = ShouldRetryUnbound(name,
                    IsEmittedMatcenName(name),
                    D3Vehicles.IsVehicleMatcen(name));
                Debug.Log(kTag + " script matcen " + name +
                    " -> " + (on ? "ON" : "OFF") +
                    (retry
                        ? ": emitted but unbound; recorded, " +
                          "retry after bind."
                        : ": no bound RobotMatcen (vehicle/" +
                          "unemitted); recorded only."));
                return !retry;
            }
            best.Matcen.m_matcen_activated = on;
            best.ScriptControlled = true;
            if (on && best.NextScriptSpawnAt <= 0f)
                best.NextScriptSpawnAt = Time.time +
                    best.Record.PreprodTime +
                    ScriptWait(
                        best.Matcen.m_matcen_spawn_wait);
            Debug.Log(kTag + " script matcen " +
                (best.Record != null ? best.Record.Name : name) +
                " -> " + (on ? "ON" : "OFF") + ".");
            return true;
        }

        private static Bound BoundFor(RobotMatcen matcen)
        {
            foreach (Bound b in s_bounds)
                if (b.Matcen == matcen)
                    return b;
            return null;
        }


        // ---- Dec 28 unit2 S3: bound matcen counters --
        // Stock m_total_spawns is the enemy re-farm
        // counter; script cadence + activation ride
        // along. Identity = name|pos.
        private static string BoundKey(Bound b)
        {
            return D3SaveSectionsCore.Key(b.Record.Name,
                b.Record.Pos.x, b.Record.Pos.y,
                b.Record.Pos.z);
        }
        internal static JObject SnapshotJson()
        {
            try
            {
                if (s_bounds.Count == 0) return null;
                var o = new JObject();
                var arr = new JArray();
                foreach (Bound b in s_bounds)
                {
                    if (b.Record == null ||
                        b.Matcen == null)
                        continue;
                    var e = new JObject();
                    e["key"] = BoundKey(b);
                    e["name"] = b.Record.Name;
                    e["total_spawns"] =
                        TotalSpawns(b.Matcen);
                    e["activated"] =
                        b.Matcen.m_matcen_activated;
                    e["script_controlled"] =
                        b.ScriptControlled;
                    e["next_rem_s"] =
                        D3SaveSectionsCore.RelRemain(
                            b.NextScriptSpawnAt,
                            Time.time);
                    e["cap_logged"] = b.CapLogged;
                    arr.Add(e);
                }
                o["bounds"] = arr;
                return o;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " snapshot failed " +
                    "(fail open): " + ex.Message);
                return null;
            }
        }
        internal static void RestoreJson(JObject o,
            out int restored, out int degraded)
        {
            restored = 0; degraded = 0;
            if (o == null) { degraded = 1; return; }
            try
            {
                var arr = o["bounds"] as JArray;
                if (arr == null) return;
                foreach (JToken tok in arr)
                {
                    JObject e = tok as JObject;
                    if (e == null) { degraded++; continue; }
                    string key = (string)e["key"];
                    Bound b = null;
                    foreach (Bound cand in s_bounds)
                        if (cand.Record != null &&
                            BoundKey(cand) == key)
                            b = cand;
                    if (b == null || b.Matcen == null)
                    {
                        degraded++;
                        continue;
                    }
                    int total = e["total_spawns"] == null
                        ? 0
                        : e["total_spawns"].Value<int>();
                    try
                    {
                        if (s_totalSpawnsField != null)
                            s_totalSpawnsField.SetValue(
                                b.Matcen, total);
                    }
                    catch (Exception) { degraded++; }
                    if (e["activated"] != null)
                        b.Matcen.m_matcen_activated =
                            e["activated"].Value<bool>();
                    b.ScriptControlled =
                        e["script_controlled"] != null &&
                        e["script_controlled"]
                            .Value<bool>();
                    float rem = e["next_rem_s"] == null
                        ? -1f
                        : e["next_rem_s"].Value<float>();
                    b.NextScriptSpawnAt =
                        D3SaveSectionsCore.AbsFromRemain(
                            rem, Time.time);
                    b.CapLogged = e["cap_logged"] != null &&
                        e["cap_logged"].Value<bool>();
                    restored++;
                    Debug.Log(kTag + " [D3Reconcile] " +
                        "bound " + key +
                        " total_spawns=" + total +
                        " activated=" +
                        b.Matcen.m_matcen_activated +
                        " script=" + b.ScriptControlled);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " restore failed " +
                    "(fail open): " + ex.Message);
                degraded++;
            }
        }

        internal static void StartLevel()
        {
            s_bounds.Clear();
            try
            {
                D3Sidecar.SidecarData cur = D3Sidecar.Get();
                string prefix = (cur != null
                    ? cur.LevelTag : "?") + "|";
                var stale = new List<string>();
                foreach (string k in s_recorded.Keys)
                    if (!k.StartsWith(prefix))
                        stale.Add(k);
                foreach (string k in stale)
                    s_recorded.Remove(k);
            }
            catch (Exception) { }
            if (GameplayManager.IsMultiplayer)
                return;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return;
            // Dec 21 2026: non-emitting MTCN matcens
            // (powerup/vehicle/TNT/empty/origin) are carried
            // in the sidecar and logged here so the gap is
            // visible in every flight log; the powerup/
            // vehicle spawner is the named next slice. They
            // are never bound to a stock RobotMatcen.
            if (data.MatcensUnemitted != null &&
                data.MatcensUnemitted.Count > 0)
            {
                foreach (D3Sidecar.MatcenRecord u in
                    data.MatcensUnemitted)
                    Debug.Log(kTag + " unemitted " +
                        (u.Name ?? "?") + " reason=" +
                        (u.EmitReason ?? "?") + " prods=[" +
                        string.Join(",", u.Prods.ToArray()) +
                        "] at " + u.Pos);
                Debug.Log(kTag + " unemitted matcens=" +
                    data.MatcensUnemitted.Count +
                    " (powerup slots produce via " +
                    "MatcenProduction; vehicle/empty/origin " +
                    "carried, no spawner yet)");
            }
            RobotMatcen[] matcens =
                UnityEngine.Object.FindObjectsOfType<RobotMatcen>();
            if (matcens == null)
                matcens = new RobotMatcen[0];
            if (data.Matcens == null)
                data.Matcens =
                    new List<D3Sidecar.MatcenRecord>();
            foreach (RobotMatcen m in matcens)
            {
                try
                {
                    if (m == null || m.transform == null)
                        continue;
                    D3Sidecar.MatcenRecord rec = RecordFor(
                        m.transform.position, data.Matcens);
                    if (rec == null)
                        continue;
                    float interval = SpawnInterval(rec.Prod1Time,
                        rec.Prod2Time, rec.PostprodTime);
                    float oldWait = m.m_matcen_spawn_wait;
                    if (interval > 0f)
                        m.m_matcen_spawn_wait = interval;
                    int perTypeCap = PerTypeAliveCap(
                        rec.Prod1Max, rec.Prod2Max);
                    float oldAlive = m.m_matcen_max_robots_alive;
                    if (perTypeCap > 0 &&
                        (oldAlive <= 0f || perTypeCap < oldAlive))
                        m.m_matcen_max_robots_alive = perTypeCap;
                    var bound = new Bound
                    {
                        Matcen = m,
                        Record = rec,
                    };
                    bool recordedOn;
                    if (rec.Name != null &&
                        s_recorded.TryGetValue(
                            RecordKey(rec.Name),
                            out recordedOn))
                    {
                        m.m_matcen_activated = recordedOn;
                        bound.ScriptControlled = true;
                        bound.NextScriptSpawnAt = Time.time +
                            rec.PreprodTime +
                            ScriptWait(
                                m.m_matcen_spawn_wait);
                        Debug.Log(kTag + " reapplied " +
                            "recorded script state " +
                            rec.Name + " -> " +
                            (recordedOn ? "ON" : "OFF") +
                            " on bind.");
                    }
                    s_bounds.Add(bound);
                    Debug.Log(kTag + " bound " +
                        (rec.Name ?? "?") + " max_prod=" +
                        rec.MaxProd + " perTypeCap=" +
                        perTypeCap + " aliveCap " + oldAlive +
                        "->" + m.m_matcen_max_robots_alive +
                        " spawn_wait " + oldWait + "->" +
                        m.m_matcen_spawn_wait +
                        " preprod=" + rec.PreprodTime +
                        " (preprod not enforced, named)");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " bind failed (fail open): " +
                        ex.Message);
                }
            }
            Debug.Log(kTag + " bound " + s_bounds.Count +
                " of " + matcens.Length + " matcen(s), sidecar" +
                " records=" + data.Matcens.Count);
            // Dec 22 2026: powerup producers + >2-slot enemy
            // rotation register from the same records.
            var boundPairs = new List<KeyValuePair<
                D3Sidecar.MatcenRecord, RobotMatcen>>();
            foreach (Bound b in s_bounds)
                boundPairs.Add(new KeyValuePair<
                    D3Sidecar.MatcenRecord, RobotMatcen>(
                    b.Record, b.Matcen));
            MatcenProduction.StartLevel(data, boundPairs);
            if ((s_bounds.Count > 0 ||
                 MatcenProduction.HasWork) &&
                s_driver == null)
            {
                s_driver = new GameObject("MatcenD3Driver");
                UnityEngine.Object.DontDestroyOnLoad(s_driver);
                s_driver.AddComponent<MatcenD3Driver>();
            }
        }

        // Save-load reapply (ScriptState restore calls
        // this via its recorded matcen states too).
        internal static void ReapplyRecordedStates()
        {
            foreach (Bound b in s_bounds)
            {
                bool on;
                if (b.Record != null &&
                    b.Record.Name != null &&
                    s_recorded.TryGetValue(
                        RecordKey(b.Record.Name), out on))
                {
                    b.Matcen.m_matcen_activated = on;
                    b.ScriptControlled = true;
                    Debug.Log(kTag + " reapplied recorded " +
                        "script state " + b.Record.Name +
                        " -> " + (on ? "ON" : "OFF") +
                        " (save-load).");
                }
            }
        }

        internal static void Tick()
        {
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null || ship.transform == null)
                return;
            Vector3 playerPos = ship.transform.position;
            MatcenProduction.Tick(playerPos);
            // Script-controlled production gate override
            // (Dec 24 L5 Layer 2): stock 50 m gate means
            // defending a reactor never triggers its
            // attackers (matcens 67-360 m from reactors).
            // Dallas design produces independent of player
            // proximity: own tick calls SpawnRobot when
            // beyond the stock gate, respecting spawn_wait,
            // alive cap and max_prod. Within 50 m stock
            // owns production (no double spawn).
            int budgetUsed = 0;
            foreach (Bound b in s_bounds)
            {
                try
                {
                    if (!b.ScriptControlled ||
                        b.Matcen == null ||
                        !b.Matcen.m_matcen_activated)
                        continue;
                    float distP = Vector3.Distance(
                        playerPos, b.Record.Pos);
                    if (distP < kStockGateM)
                        continue;
                    float wait = ScriptWait(
                        b.Matcen.m_matcen_spawn_wait);
                    if (b.NextScriptSpawnAt <= 0f)
                        b.NextScriptSpawnAt = Time.time +
                            b.Record.PreprodTime + wait;
                    if (Time.time < b.NextScriptSpawnAt)
                        continue;
                    // Bundle A matcen budget: cap spawn
                    // reconsiderations per tick; deferred
                    // matcens keep NextScriptSpawnAt due
                    // and retry next tick (bounded).
                    if (budgetUsed >= D3FrameBudget
                            .BudgetFor(D3FrameBudget
                                .kMatcen)
                        && D3FrameBudget.Enabled)
                    {
                        D3FrameBudget.TryAcquire(
                            D3FrameBudget.kMatcen);
                        continue;
                    }
                    budgetUsed++;
                    D3FrameBudget.TryAcquire(
                        D3FrameBudget.kMatcen);
                    if (TotalCapReached(
                            TotalSpawns(b.Matcen),
                            b.Record.MaxProd))
                        continue;
                    int alive = AliveCount(b.Matcen);
                    float cap =
                        b.Matcen.m_matcen_max_robots_alive;
                    int frozen = ScriptState
                        .FrozenObjectiveCountFor(b.Matcen);
                    if (!AliveCapAllowsSpawn(alive,
                            frozen, cap))
                    {
                        b.NextScriptSpawnAt =
                            Time.time + 1f;
                        continue;
                    }
                    if (frozen > 0 && alive >= cap)
                        Debug.Log(kTag + " cap accounting " +
                            b.Record.Name + " alive=" +
                            alive + " frozenObjective=" +
                            frozen + " effective=" +
                            EffectiveAlive(alive, frozen) +
                            " cap=" + cap +
                            " (frozen excluded, bounded).");
                    Debug.Log(kTag + " script-controlled " +
                        "production " + b.Record.Name +
                        " player " + distP.ToString("F0") +
                        "m beyond stock gate; spawning.");
                    // Dec 24 L5 flight: SpawnRobot is
                    // private SpawnRobot(Vector3,
                    // Quaternion) -- invoking with null
                    // args threw "parameters do not
                    // match signature" 386x and beyond-
                    // gate production never spawned.
                    // Pass the stock spawn pos/rot
                    // (MatcenFrame's own call shape).
                    typeof(RobotMatcen).GetMethod(
                        "SpawnRobot",
                        System.Reflection.BindingFlags
                            .Instance |
                        System.Reflection.BindingFlags
                            .Public |
                        System.Reflection.BindingFlags
                            .NonPublic).Invoke(b.Matcen,
                                new object[] {
                                    b.Matcen.m_spawn_pos,
                                    b.Matcen.m_spawn_rot });
                    b.NextScriptSpawnAt = Time.time + wait;
                }
                catch (Exception ex)
                {
                    if (!b.ProdFailLogged)
                    {
                        b.ProdFailLogged = true;
                        Debug.Log(kTag + " script " +
                            "production failed (fail " +
                            "open, logged once per " +
                            "matcen): " + ex.Message);
                    }
                    b.NextScriptSpawnAt = Time.time + 5f;
                }
            }
            foreach (Bound b in s_bounds)
            {
                try
                {
                    if (b.Matcen == null ||
                        b.Matcen.transform == null)
                        continue;
                    Vector3 centre = b.Record.Pos;
                    float dist = Vector3.Distance(
                        playerPos, centre);
                    if (!IsProducing(
                            b.Matcen.m_matcen_activated,
                            TotalSpawns(b.Matcen),
                            b.Record.MaxProd, dist))
                        continue;
                    if (dist > kDamageRadiusM)
                        continue;
                    var di = new DamageInfo
                    {
                        damage = kDamagePerSecond *
                                 kTickSeconds,
                        owner = b.Matcen.gameObject,
                        pos = centre,
                        type = DamageType.GENERIC,
                        weapon = ProjPrefab.none
                    };
                    ship.ApplyDamage(di);
                    if (ship.c_rigidbody != null)
                    {
                        Vector3 away = playerPos - centre;
                        if (away.sqrMagnitude < 0.0001f)
                            away = Vector3.up;
                        ship.c_rigidbody.velocity +=
                            away.normalized * kPushAccel *
                            kTickSeconds;
                    }
                    Debug.Log(kTag + " " +
                        (b.Record.Name ?? "?") +
                        " producing: player at " +
                        dist.ToString("F2") + "m, " +
                        (kDamagePerSecond * kTickSeconds) +
                        " dmg + push");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " tick failed (fail open): " +
                        ex.Message);
                }
            }
        }

        // Total-ever cap enforcement + spawn logging. Prefix
        // returning false skips the stock spawn; MatcenFrame
        // will retry on its timer, and the cap log fires once
        // per matcen per level.
        [HarmonyPatch(typeof(RobotMatcen), "SpawnRobot")]
        internal static class SpawnRobotPatch
        {
            private static bool Prefix(RobotMatcen __instance)
            {
                try
                {
                    Bound b = BoundFor(__instance);
                    if (b == null)
                        return true;
                    MatcenProduction.BeforeEnemySpawn(
                        __instance);
                    if (TotalCapReached(
                            TotalSpawns(__instance),
                            b.Record.MaxProd))
                    {
                        if (!b.CapLogged)
                        {
                            b.CapLogged = true;
                            Debug.Log(kTag + " " +
                                (b.Record.Name ?? "?") +
                                " max_prod cap reached (" +
                                TotalSpawns(__instance) +
                                "/" + b.Record.MaxProd +
                                ") -- production done (D3)");
                        }
                        MatcenProduction.ClearRotation();
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " spawn gate failed " +
                        "(fail open): " + ex.Message);
                }
                return true;
            }

            private static void Postfix(RobotMatcen __instance)
            {
                MatcenProduction.AfterEnemySpawn(__instance);
                try
                {
                    Bound b = BoundFor(__instance);
                    if (b == null)
                        return;
                    if (!SpawnCounted(
                            TotalSpawns(__instance),
                            b.LastCountedTotal))
                        return;
                    b.LastCountedTotal =
                        TotalSpawns(__instance);
                    b.LastSpawnAt = Time.time;
                    float waitS = ScriptWait(
                        __instance.m_matcen_spawn_wait);
                    if (b.NextScriptSpawnAt <
                        Time.time + waitS)
                        b.NextScriptSpawnAt =
                            Time.time + waitS;
                    Debug.Log(kTag + " " +
                        (b.Record.Name ?? "?") + " spawned #" +
                        TotalSpawns(__instance) +
                        " alive=" +
                        AliveCount(__instance) +
                        " max_prod=" + b.Record.MaxProd +
                        " aliveCap=" +
                        __instance.m_matcen_max_robots_alive);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " spawn log failed " +
                        "(fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(816)]
        internal static class StartLevelPatch
        {
            private static void Postfix()
            {
                try { StartLevel(); }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " StartLevel failed " +
                        "(fail open): " + ex.Message);
                }
            }
        }
    }

    public class MatcenD3Driver : MonoBehaviour
    {
        private float m_next;
        private void Update()
        {
            if (Time.time < m_next)
                return;
            m_next = Time.time + MatcenD3Consumer.kTickSeconds;
            try { MatcenD3Consumer.Tick(); }
            catch (Exception ex)
            {
                Debug.Log("[MatcenD3] driver failed: " +
                    ex.Message);
            }
        }
    }
}
