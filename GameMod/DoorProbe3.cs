// DEBUG BUILD ONLY (Phase 3, Jason Dec 10 decision): diagnostic
// probe -- compiled only in the Debug configuration, absent
// from the shipped Release DLL. See LevelLifecycle.cs.
#if DEBUG
// DoorProbe3.cs -- read-only runtime diagnostic for the stuck-open
// four-way (ALIEN2) doors (Dec 1, 2026).
//
// Background: all seven ALIEN2 four-way doors in L1 open once and
// stay open (Jason Dec 1 ~17:41, flight-proven: he can fly through
// them, so they are stuck LOGICALLY OPEN -- a state/timer fault, not
// a visual-only fault). The FireDoor closes via its lock script (a
// forced close works); the FACTORY1 doors close normally in the same
// flight. No static cause exists on disk or in the log: the .sp door
// data is field-for-field identical since Nov 30, today's DLL diff
// touches nothing on a plain door, the mirror reaches only the 3 prop
// doors (log-proven), no script targets a plain door. See
// alien2-all-doors-stuck-2026-12-01.md (investigation #2).
//
// Stock close chain (decompile, DoorAnimating.UpdateStatic): every
// frame, gated by m_active; if MustEscape || OpenForever, force-open
// and hold m_open_timer at 5 s; otherwise the timer counts down and
// OPEN -> door_close -> CLOSING (1.0 s) -> CLOSED. The timer can be
// reset only by OpenDoor (player trigger layer 9 via
// BasicTrigger.OnTriggerStay, collision via CanObjectOpenDoor, the
// UpdateStatic force-open path, DoorAlienController, scripts) or held
// by OpenForever / MustEscape. This probe logs, for EVERY door, the
// full runtime state once per second plus every OpenDoor / ForceClose
// / door-leaf collision call with its caller -- one flight names
// which of those is actually holding the doors open.
//
// Reading the verdict (for the report, not the code):
// - A plain door's state stays OPEN with openTimer pinned at 5.00
//   and openForever=True: something set OpenForever at runtime --
//   the call lines name who (expect DoorAnimating.UpdateStatic
//   force=True after a ScriptDoorOpen, or DoorAlienController).
// - state stays OPEN with openTimer resetting to 3.00 again and
//   again AFTER the player is 6+ m clear: something keeps calling
//   OpenDoor -- the caller column names it (BasicTrigger =
//   the player is still inside the trigger volume; a collision
//   caller = a robot/projectile/GuideBot on the leaf).
// - state goes CLOSED while the leaves stay visibly open: visual /
//   Animator fault -- the clip/norm/speed columns show whether the
//   door_close clip ever plays.
// - state stays OPEN, openTimer counts down to 0.00 and STAYS there
//   without the close ever starting: UpdateStatic is not running
//   the close branch (active=False, or the branch is not reached).
//
// READ-ONLY, by construction:
// - The only new Harmony patches are three logging-only Prefixes
//   (OpenDoor, ForceClose, OnCollisionEnter). Each returns void, takes
//   NO ref/out parameters, never assigns a field, never calls the
//   original method itself, and can never skip it (a Prefix can only
//   skip the original by returning false -- these return void).
// - Private timers (m_open_timer / m_close_timer) are read via cached
//   reflection (FieldInfo), never via Harmony ___ injection: a missing
//   ___ field would fail PatchAll and take down the skin/mirror
//   patches with it; a missing reflection field fails open per door
//   (logged as "?").
// - No anim.speed write, no ForceClose/OpenDoor CALL, no
//   renderer.enabled / sharedMaterial write, no SetActive, no
//   material/texture/shader touch anywhere in this file. The probe
//   reads shared state only (positions, public fields, Animator
//   clip info) and writes Debug.Log lines.
// - Log volume: ~10 snapshot lines/second for the whole level, plus
//   one line per door call. BasicTrigger.OnTriggerStay calls OpenDoor
//   EVERY physics frame while the player stands in a doorway
//   (~50/s), so identical repeats from the same caller within 1.0 s
//   are collapsed into one burst summary line with the exact count
//   ("xN=47 in 1.0s") -- every call is counted, none is hidden.
//   Fail-open throughout: any failure is logged and the level loads
//   and plays unchanged.

using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace GameMod
{
    public static class DoorProbe3
    {
        public const string kTag = "[DoorProbe3]";
        public const float kTickIntervalS = 1.0f;
        public const float kCollapseWindowS = 1.0f;

        private static GameObject s_tickerHost;
        private static float s_levelStartTime;
        private static FieldInfo s_openTimerField;
        private static FieldInfo s_closeTimerField;
        private static Dictionary<int, BurstState> s_bursts = new Dictionary<int, BurstState>();

        // One burst-collapse record per door (keyed by instance ID):
        // the last call logged in full for that door, and how many
        // identical repeats have been collapsed since.
        private class BurstState
        {
            public string callName;
            public string caller;
            public bool forceOpen;
            public float lastLoggedAt;
            public int suppressed;
            public Vector3 pos;
            public int portal;
        }

        private static string F(Vector3 v)
        {
            return v.x.ToString("F2") + "," + v.y.ToString("F2") + "," + v.z.ToString("F2");
        }

        private static string F2(float v)
        {
            return float.IsNaN(v) ? "?" : v.ToString("F2");
        }

        private static float T()
        {
            return Mathf.Max(0f, Time.time - s_levelStartTime);
        }

        // ---- private-field reads (cached reflection, fail-open) ----
        // m_open_timer / m_close_timer are private on DoorAnimating
        // (decompile L45229+). Reflection -- not Harmony ___ injection
        // (see the header): a missing field logs "?" instead of
        // failing PatchAll for the whole DLL.
        private static FieldInfo TimerField(string name)
        {
            try
            {
                if (name == "m_open_timer")
                {
                    if (s_openTimerField == null)
                        s_openTimerField = typeof(DoorAnimating).GetField("m_open_timer", BindingFlags.NonPublic | BindingFlags.Instance);
                    return s_openTimerField;
                }
                if (name == "m_close_timer")
                {
                    if (s_closeTimerField == null)
                        s_closeTimerField = typeof(DoorAnimating).GetField("m_close_timer", BindingFlags.NonPublic | BindingFlags.Instance);
                    return s_closeTimerField;
                }
            }
            catch
            {
            }
            return null;
        }

        private static float ReadTimer(DoorAnimating door, string name)
        {
            try
            {
                FieldInfo fi = TimerField(name);
                if (fi == null || door == null)
                    return float.NaN;
                object v = fi.GetValue(door);
                if (v is float)
                    return (float)v;
            }
            catch
            {
            }
            return float.NaN;
        }

        // ---- pure helpers (harness-tested, no Unity state) ----

        // One snapshot line. `extra` is "" for the periodic/load
        // snapshots, or "call=OpenDoor caller=X force=Y" / "call=Collision
        // collider=Z layer=N relVel=V" for call lines. Floats format as
        // "?" when NaN (field unreadable).
        public static string FormatSnapshot(string extra, string when, float t, Vector3 pos, int portal, string state, float openTimer, float closeTimer, bool openForever, bool active, bool doorOpen, float stay, string lockType, string goName, string clip, float normTime, float speed)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(kTag);
            if (!string.IsNullOrEmpty(extra))
                sb.Append(" ").Append(extra);
            sb.Append(" when=").Append(when);
            sb.Append(" t=").Append(t.ToString("F2"));
            sb.Append(" pos=(").Append(F(pos)).Append(")");
            sb.Append(" portal=").Append(portal);
            sb.Append(" state=").Append(state);
            sb.Append(" openTimer=").Append(F2(openTimer));
            sb.Append(" closeTimer=").Append(F2(closeTimer));
            sb.Append(" openForever=").Append(openForever ? "True" : "False");
            sb.Append(" active=").Append(active ? "True" : "False");
            sb.Append(" doorOpen=").Append(doorOpen ? "True" : "False");
            sb.Append(" stay=").Append(F2(stay));
            sb.Append(" lock=").Append(lockType);
            sb.Append(" go=").Append(goName);
            sb.Append(" clip=").Append(clip);
            sb.Append(" norm=").Append(F2(normTime));
            sb.Append(" speed=").Append(F2(speed));
            return sb.ToString();
        }

        // Burst summary line (one per door per tick at most).
        public static string FormatBurst(string callName, string caller, Vector3 pos, int portal, int totalCalls)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(kTag).Append(" burst");
            sb.Append(" call=").Append(callName);
            sb.Append(" caller=").Append(caller);
            sb.Append(" pos=(").Append(F(pos)).Append(")");
            sb.Append(" portal=").Append(portal);
            sb.Append(" xN=").Append(totalCalls);
            sb.Append(" window=").Append(kCollapseWindowS.ToString("F1")).Append("s");
            return sb.ToString();
        }

        // Frame filter for caller attribution: skip the probe's own
        // frames, Harmony internals, diagnostics internals, Unity
        // internals, and frames with no declaring type (Harmony's
        // generated dynamic method). The first surviving frame is the
        // caller. DoorAnimating itself is NOT skipped: UpdateStatic
        // (force-open path) and OnCollisionEnter (collision path) are
        // meaningful callers.
        private static bool IsProbeFrame(string typeName, string methodName)
        {
            if (string.IsNullOrEmpty(typeName))
                return true;
            if (typeName.StartsWith("GameMod.DoorProbe3"))
                return true;
            if (typeName.StartsWith("HarmonyLib"))
                return true;
            if (typeName.StartsWith("System.Diagnostics"))
                return true;
            if (typeName.StartsWith("UnityEngine"))
                return true;
            return false;
        }

        // Pure core of caller attribution, over parallel type/method
        // name arrays (innermost frame first). Returns "Type.Method"
        // of the first non-probe frame, or "<?>" if none survives.
        public static string CallerFromFrames(string[] typeNames, string[] methodNames)
        {
            if (typeNames == null || methodNames == null)
                return "<?>";
            int n = Math.Min(typeNames.Length, methodNames.Length);
            for (int i = 0; i < n; i++)
            {
                string tn = typeNames[i] ?? "";
                string mn = methodNames[i] ?? "";
                if (IsProbeFrame(tn, mn))
                    continue;
                if (tn.Length == 0)
                    continue;
                return tn + "." + mn;
            }
            return "<?>";
        }

        // Walk the real call stack and name the first frame outside
        // the probe / Harmony / Unity internals. Fully qualified
        // System.Diagnostics types (no using directive: `Debug` must
        // stay unambiguous with UnityEngine.Debug).
        public static string DescribeCaller()
        {
            try
            {
                System.Diagnostics.StackTrace st = new System.Diagnostics.StackTrace();
                int count = st.FrameCount;
                string[] types = new string[count];
                string[] methods = new string[count];
                for (int i = 0; i < count; i++)
                {
                    System.Diagnostics.StackFrame frame = st.GetFrame(i);
                    if (frame == null)
                    {
                        types[i] = "";
                        methods[i] = "";
                        continue;
                    }
                    MethodBase m = frame.GetMethod();
                    if (m == null || m.DeclaringType == null)
                    {
                        types[i] = "";
                        methods[i] = "";
                        continue;
                    }
                    types[i] = m.DeclaringType.FullName;
                    methods[i] = m.Name;
                }
                return CallerFromFrames(types, methods);
            }
            catch
            {
                return "<?>";
            }
        }

        // Collapse rule (pure): an identical call from the same caller
        // collapses iff it arrives within kCollapseWindowS of the last
        // call logged in full for that door. A different caller, a
        // different force flag, or a gap past the window logs in full.
        public static bool ShouldCollapseCall(string caller, bool forceOpen, float now, float lastLoggedAt, string lastCaller, bool lastForceOpen)
        {
            if (caller == null || lastCaller == null)
                return false;
            if (!string.Equals(caller, lastCaller))
                return false;
            if (forceOpen != lastForceOpen)
                return false;
            return (now - lastLoggedAt) < kCollapseWindowS;
        }

        // ---- snapshot plumbing (reads only) ----

        private static string BuildSnapshotLine(string extra, string when, DoorAnimating door)
        {
            Vector3 pos = door.transform.position;
            int portal = door.Portal;
            string state = door.m_anim_state.ToString();
            float openTimer = ReadTimer(door, "m_open_timer");
            float closeTimer = ReadTimer(door, "m_close_timer");
            bool openForever = door.OpenForever;
            bool active = door.m_active;
            bool doorOpen = door.m_door_open;
            float stay = door.m_door_stay_open_time;
            string lockType = door.LockType.ToString();
            string goName = (door.gameObject != null) ? door.gameObject.name : "<?>";
            string clip = "none";
            float normTime = float.NaN;
            float speed = float.NaN;
            try
            {
                Animator anim = door.GetComponent<Animator>();
                if (anim != null)
                {
                    speed = anim.speed;
                    try
                    {
                        AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(0);
                        normTime = info.normalizedTime;
                    }
                    catch
                    {
                    }
                    try
                    {
                        AnimatorClipInfo[] clips = anim.GetCurrentAnimatorClipInfo(0);
                        if (clips != null && clips.Length > 0 && clips[0].clip != null)
                            clip = clips[0].clip.name;
                        else
                            clip = "?";
                    }
                    catch
                    {
                        clip = "?";
                    }
                }
            }
            catch
            {
            }
            return FormatSnapshot(extra, when, T(), pos, portal, state, openTimer, closeTimer, openForever, active, doorOpen, stay, lockType, goName, clip, normTime, speed);
        }

        // Snapshot every door in the level, one line each, plus a
        // summary count. Non-animating DoorBases (e.g. the exit) get a
        // short line -- they have no open/close state to log.
        public static void LogAllDoors(string when)
        {
            try
            {
                if (when == "load")
                    s_levelStartTime = Time.time;
                DoorBase[] doors = UnityEngine.Object.FindObjectsOfType<DoorBase>();
                if (doors == null || doors.Length == 0)
                {
                    Debug.Log(kTag + " when=" + when + " no doors found");
                    return;
                }
                int animCount = 0;
                foreach (DoorBase door in doors)
                {
                    if (door == null || door.transform == null)
                        continue;
                    DoorAnimating anim = door as DoorAnimating;
                    if (anim != null)
                    {
                        animCount++;
                        Debug.Log(BuildSnapshotLine("", when, anim));
                    }
                    else
                    {
                        Debug.Log(kTag + " when=" + when + " t=" + T().ToString("F2") + " pos=(" + F(door.transform.position) + ") portal=" + door.Portal + " kind=" + door.GetType().Name + " (no animator -- no state)");
                    }
                }
                Debug.Log(kTag + " when=" + when + " summary doors=" + doors.Length + " animating=" + animCount);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " when=" + when + " failed (fail open): " + ex.Message);
            }
        }

        // Flush pending burst summaries (one line per door with
        // collapsed repeats). Called by the ticker each tick, and
        // before a new full call line for the same door.
        public static void FlushBursts()
        {
            try
            {
                if (s_bursts == null || s_bursts.Count == 0)
                    return;
                List<int> ids = new List<int>(s_bursts.Keys);
                foreach (int id in ids)
                {
                    BurstState st;
                    if (!s_bursts.TryGetValue(id, out st) || st == null)
                        continue;
                    if (st.suppressed > 0)
                    {
                        Debug.Log(FormatBurst(st.callName, st.caller, st.pos, st.portal, st.suppressed + 1));
                        st.suppressed = 0;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " FlushBursts failed (fail open): " + ex.Message);
            }
        }

        private static void FlushBurstFor(int id)
        {
            try
            {
                BurstState st;
                if (s_bursts == null || !s_bursts.TryGetValue(id, out st) || st == null)
                    return;
                if (st.suppressed > 0)
                {
                    Debug.Log(FormatBurst(st.callName, st.caller, st.pos, st.portal, st.suppressed + 1));
                    st.suppressed = 0;
                }
            }
            catch
            {
            }
        }

        // Shared call-log path for the OpenDoor / ForceClose Prefixes:
        // collapse identical repeats within the window, otherwise log
        // the full snapshot line (with the call + caller prepended)
        // and record the burst state.
        private static void LogCallInternal(DoorAnimating door, string callName, string caller, bool forceOpen)
        {
            try
            {
                if (door == null || door.transform == null)
                    return;
                int id = door.GetInstanceID();
                float now = Time.time;
                BurstState st;
                if (s_bursts != null && s_bursts.TryGetValue(id, out st) && st != null
                    && st.callName == callName
                    && ShouldCollapseCall(caller, forceOpen, now, st.lastLoggedAt, st.caller, st.forceOpen))
                {
                    st.suppressed++;
                    return;
                }
                FlushBurstFor(id);
                string extra = "call=" + callName + " caller=" + caller + " force=" + (forceOpen ? "True" : "False");
                Debug.Log(BuildSnapshotLine(extra, "call", door));
                if (s_bursts == null)
                    s_bursts = new Dictionary<int, BurstState>();
                BurstState ns = new BurstState();
                ns.callName = callName;
                ns.caller = caller;
                ns.forceOpen = forceOpen;
                ns.lastLoggedAt = now;
                ns.suppressed = 0;
                ns.pos = door.transform.position;
                ns.portal = door.Portal;
                s_bursts[id] = ns;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LogCall failed (fail open): " + ex.Message);
            }
        }

        // Called from the OpenDoor / ForceClose Prefixes (pre-call
        // state: the timers still hold their pre-call values).
        public static void LogCall(DoorAnimating door, string callName, bool forceOpen)
        {
            try
            {
                string caller = DescribeCaller();
                LogCallInternal(door, callName, caller, forceOpen);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LogCall failed (fail open): " + ex.Message);
            }
        }

        // Called from the OnCollisionEnter Prefix: the colliding
        // object's name + layer are the caller -- this is the only
        // place that evidence exists (OpenDoor never receives it).
        public static void LogCollision(DoorAnimating door, Collision collision)
        {
            try
            {
                if (door == null || door.transform == null || collision == null || collision.collider == null)
                    return;
                GameObject go = collision.collider.gameObject;
                string name = (go != null) ? go.name : "<?>";
                int layer = (go != null) ? go.layer : -1;
                float relVel = collision.relativeVelocity.magnitude;
                string caller = name + "#" + layer;
                int id = door.GetInstanceID();
                float now = Time.time;
                BurstState st;
                if (s_bursts != null && s_bursts.TryGetValue(id, out st) && st != null
                    && st.callName == "Collision"
                    && ShouldCollapseCall(caller, false, now, st.lastLoggedAt, st.caller, st.forceOpen))
                {
                    st.suppressed++;
                    return;
                }
                FlushBurstFor(id);
                string extra = "call=Collision collider=" + name + " layer=" + layer + " relVel=" + relVel.ToString("F2");
                Debug.Log(BuildSnapshotLine(extra, "call", door));
                if (s_bursts == null)
                    s_bursts = new Dictionary<int, BurstState>();
                BurstState ns = new BurstState();
                ns.callName = "Collision";
                ns.caller = caller;
                ns.forceOpen = false;
                ns.lastLoggedAt = now;
                ns.suppressed = 0;
                ns.pos = door.transform.position;
                ns.portal = door.Portal;
                s_bursts[id] = ns;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LogCollision failed (fail open): " + ex.Message);
            }
        }

        // Arm the 1.0 s ticker. Called from the DoorSkin Postfix after
        // the load snapshot (same place DoorProbe / DoorProbe2 arm).
        // Destroys any previous host first: one ticker per level load.
        public static void Arm()
        {
            try
            {
                if (s_bursts != null)
                    s_bursts.Clear();
                s_levelStartTime = Time.time;
                if (s_tickerHost != null)
                {
                    try { GameObject.Destroy(s_tickerHost); }
                    catch { }
                    s_tickerHost = null;
                }
                s_tickerHost = new GameObject("DoorProbe3Ticker");
                DoorProbe3Ticker ticker = s_tickerHost.AddComponent<DoorProbe3Ticker>();
                ticker.Arm();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " arm failed (fail open): " + ex.Message);
            }
        }

        // ---- Harmony patches (logging ONLY -- see the header) ----

        [HarmonyPatch(typeof(DoorAnimating), "OpenDoor")]
        public static class DoorProbe3OpenDoorPatch
        {
            private static void Prefix(DoorAnimating __instance, bool force_open)
            {
                try
                {
                    if (__instance == null)
                        return;
                    DoorProbe3.LogCall(__instance, "OpenDoor", force_open);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " OpenDoor prefix failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(DoorAnimating), "ForceClose")]
        public static class DoorProbe3ForceClosePatch
        {
            private static void Prefix(DoorAnimating __instance)
            {
                try
                {
                    if (__instance == null)
                        return;
                    DoorProbe3.LogCall(__instance, "ForceClose", false);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " ForceClose prefix failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(DoorAnimating), "OnCollisionEnter")]
        public static class DoorProbe3CollisionPatch
        {
            private static void Prefix(DoorAnimating __instance, Collision collision)
            {
                try
                {
                    if (__instance == null || collision == null)
                        return;
                    DoorProbe3.LogCollision(__instance, collision);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " Collision prefix failed (fail open): " + ex.Message);
                }
            }
        }

        // The 1.0 s ticker. A plain MonoBehaviour on a host GameObject
        // created per level load (mirrors DoorProbeResampler, but
        // periodic instead of one-shot). Each tick flushes pending
        // burst summaries, then snapshots every door. Never throws
        // out of Update: any failure is logged and the ticker keeps
        // its cadence (a failed tick does not disarm it -- the next
        // tick retries).
        public class DoorProbe3Ticker : MonoBehaviour
        {
            private float m_lastTick;

            public void Arm()
            {
                m_lastTick = Time.time;
            }

            private void Update()
            {
                try
                {
                    if (Time.time - m_lastTick >= DoorProbe3.kTickIntervalS)
                    {
                        m_lastTick = Time.time;
                        DoorProbe3.FlushBursts();
                        DoorProbe3.LogAllDoors("1s");
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " ticker failed (fail open): " + ex.ToString());
                }
            }
        }
    }
}
#endif // DEBUG
