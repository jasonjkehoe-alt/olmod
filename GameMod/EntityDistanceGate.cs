using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Dec 27 2026 FPS slice C (ranked 2, general):
    // entity sleep tier, RENDERERS ONLY. Audit evidence:
    // RenderAll (Dec 19 split oracle) keeps every robot /
    // door / prop relevant always, so ~1,400 bot
    // renderers on L2 and every prop/door/forcefield/
    // glass renderer submit through walls at any
    // distance; chunk geometry already culls at 140 m.
    // This gate toggles renderer.enabled by BOUNDS
    // distance: on <=160 m, off >=185 m, previous state
    // held in between (hysteresis, no boundary flicker).
    // Beyond chunk range, so geometry pops first and
    // entities never float alone (the Dec 19 inverse).
    //
    // Compose, never overwrite (base-visible contract):
    //   effective renderer.enabled = base AND gate-near.
    // Base is what every other writer wants: ScriptState
    // visible/ghost/cloak, graft-vs-carrier hiding,
    // GlassGuard broken/hidden panes, D3Reactors hidden/
    // destroyed buildings, stock SetDoorRenderers +
    // DoorPropMirror keep-hidden. While near, base is
    // re-observed every tick, so any writer's change is
    // captured exactly. While far, an external writer
    // turning a renderer ON (unghost, revive, stock door
    // re-enable) is captured as base=true on the next
    // tick and gated back off; writers that turn a
    // renderer OFF while far notify through
    // NotifyRendererBase (ScriptState.SetVisible,
    // GlassGuard break/hide, D3Reactors hidden/destroyed)
    // so approach can never resurrect a ghosted/broken/
    // hidden entity. The gate only ever re-enables a
    // renderer it turned off itself with base still true.
    //
    // Relevance / AI activation is UNTOUCHED (Dec 19
    // lesson): no oracle, SetActive, collider, AI_mode
    // or component change. Distant per-bot component /
    // AI tick reduction is NOT done here: wake on
    // damage/hearing/script is not provable for stock
    // AI + Evader/SurfaceWalker/keyframe components
    // without an engine bad-control, so that stagger is
    // a named earmark (report), not a silent risk.
    //
    // Scope: D3 sidecar levels only (RenderAllActive);
    // stock/MP levels untouched. Roots: Robot (GuideBot
    // exempt), DoorBase, Forcefield, PropGeneric (glass
    // panes are props). Items excluded (stock 45 m item
    // relevance already culls them). Chunk sm_* geometry
    // is not under these roots and stays ActivateChunks'
    // alone; moving_sm under an entity root is entity
    // geometry and gates with its root. Line/Trail
    // renderers excluded (beams/trails own their state).
    // Roots whose bounds radius exceeds 75 m are exempt
    // (building-scale props; named, counted in the log).
    // Registry refresh rotates one root type per second
    // (each type every 4 s) so matcen/script spawns join
    // fail-open (visible until registered). Fail-open:
    // no player ship restores everything gated.
    public static class EntityDistanceGate
    {
        public const float OnRadiusM = 160f;
        public const float OffRadiusM = 185f;
        public const float TickIntervalS = 0.25f;
        public const float MaxGateRadiusM = 75f;
        private const string kTag = "[EntityGate]";

        // Pure hysteresis decision (verifier-driven):
        // bounds distance, wasNear held in the band.
        public static bool DecideEntityGate(
            bool wasNear, float boundsDistM)
        {
            if (boundsDistM >= OffRadiusM)
                return false;
            if (boundsDistM <= OnRadiusM)
                return true;
            return wasNear;
        }

        // Pure bounds distance (verifier-driven):
        // centre distance minus bounds radius, floored.
        public static float BoundsDistance(
            float centreDistM, float radiusM)
        {
            float d = centreDistM - radiusM;
            return d > 0f ? d : 0f;
        }

        // Pure compose decision (verifier-driven).
        public static bool ComposeRendererEnabled(
            bool baseEnabled, bool gateNear)
        {
            return baseEnabled && gateNear;
        }

        private class RendererState
        {
            public Renderer R;
            public bool Base;
            public bool GatedOff;
            public Entry Owner;
        }

        private class Entry
        {
            public Transform Root;
            public float Radius;
            public bool Near = true;
            public string Kind;
            public readonly List<RendererState> States =
                new List<RendererState>();
        }

        private static readonly Dictionary<int, Entry>
            s_entries = new Dictionary<int, Entry>();
        private static readonly Dictionary<int, RendererState>
            s_byRenderer =
                new Dictionary<int, RendererState>();
        private static GameObject s_driver;
        private static int s_refreshPhase;
        private static bool s_active;
        // Bundle B hot index: compact id list + cursor;
        // cold Entry/States touched only in-chunk.
        private static readonly List<int> s_hotIds =
            new List<int>();
        private static int s_hotCursor;

        internal static void StartLevel()
        {
            s_entries.Clear();
            s_byRenderer.Clear();
            s_refreshPhase = 0;
            s_active = SparseSegmentVisibility
                .RenderAllActive();
            if (!s_active)
            {
                Debug.Log(kTag + " no D3 sidecar; entity " +
                    "gate OFF (stock relevance stands).");
                return;
            }
            int robots = RegisterRobots();
            int doors = RegisterDoors();
            int fields = RegisterForcefields();
            int props = RegisterProps();
            int renderers = s_byRenderer.Count;
            Debug.Log(kTag + " registered robots=" + robots +
                " doors=" + doors + " forcefields=" + fields +
                " props=" + props + " renderers=" + renderers +
                " (on<=" + OnRadiusM + "m off>=" +
                OffRadiusM + "m bounds, relevance/AI " +
                "untouched).");
            EnsureDriver();
            Tick();
        }

        private static void EnsureDriver()
        {
            if (s_driver != null)
                return;
            s_driver = new GameObject("EntityGateDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<EntityGateDriver>();
        }

        private static int RegisterRobots()
        {
            int n = 0;
            foreach (Robot robot in UnityEngine.Object
                         .FindObjectsOfType<Robot>())
            {
                if (robot == null || robot.m_is_guide_bot)
                    continue;
                if (RegisterRoot(robot.transform, "robot"))
                    n++;
            }
            return n;
        }

        private static int RegisterDoors()
        {
            int n = 0;
            foreach (DoorBase door in UnityEngine.Object
                         .FindObjectsOfType<DoorBase>())
            {
                if (door == null)
                    continue;
                if (RegisterRoot(door.transform, "door"))
                    n++;
            }
            return n;
        }

        private static int RegisterForcefields()
        {
            int n = 0;
            foreach (Forcefield ff in UnityEngine.Object
                         .FindObjectsOfType<Forcefield>())
            {
                if (ff == null)
                    continue;
                if (RegisterRoot(ff.transform, "forcefield"))
                    n++;
            }
            return n;
        }

        private static int RegisterProps()
        {
            int n = 0;
            foreach (PropGeneric prop in UnityEngine.Object
                         .FindObjectsOfType<PropGeneric>())
            {
                if (prop == null)
                    continue;
                if (RegisterRoot(prop.transform, "prop"))
                    n++;
            }
            return n;
        }

        // Register one root's renderers. A renderer is
        // owned by the first root that claims it, so a
        // prop nested under a door/robot is never
        // double-gated. Returns false when the root is
        // already known, exempt, or owns no renderer.
        private static bool RegisterRoot(
            Transform root, string kind)
        {
            if (root == null)
                return false;
            int id = root.GetInstanceID();
            if (s_entries.ContainsKey(id))
                return false;
            Renderer[] renderers = root
                .GetComponentsInChildren<Renderer>(true);
            if (renderers == null || renderers.Length == 0)
                return false;
            var entry = new Entry
            {
                Root = root,
                Kind = kind,
                Near = true,
            };
            float radius = 0f;
            Vector3 rootPos = root.position;
            foreach (Renderer r in renderers)
            {
                if (r == null)
                    continue;
                if (r is LineRenderer ||
                    r is TrailRenderer)
                    continue;
                int rid = r.GetInstanceID();
                if (s_byRenderer.ContainsKey(rid))
                    continue;
                Bounds b = r.bounds;
                float d = Vector3.Distance(rootPos, b.center) +
                    b.extents.magnitude;
                if (d > radius)
                    radius = d;
                var state = new RendererState
                {
                    R = r,
                    Base = r.enabled,
                    GatedOff = false,
                    Owner = entry,
                };
                entry.States.Add(state);
                s_byRenderer[rid] = state;
            }
            if (entry.States.Count == 0)
                return false;
            entry.Radius = radius;
            if (radius > MaxGateRadiusM)
            {
                // Building-scale root: exempt, never
                // gated (named). Release renderer claims
                // so a nested smaller root can own them.
                foreach (RendererState st in entry.States)
                    s_byRenderer.Remove(
                        st.R.GetInstanceID());
                LightBudget.RegisterRootLights(root);
                return false;
            }
            s_entries[id] = entry;
            // Dec 27 overnight FPS: spawned entity
            // lights join the light budget here (no
            // scene scan); StartLevel roots are caught
            // by LightBudget's own scan (it starts
            // after EntityGate, s_active still false).
            LightBudget.RegisterRootLights(root);
            return true;
        }

        // A writer that turns a renderer off (or on)
        // while its entity may be gated far records the
        // base here, synchronously. If the entity is far
        // and base is true, the renderer is gated back
        // off in the same call -- no flash frame.
        internal static void NotifyRendererBase(
            Renderer r, bool baseEnabled)
        {
            if (r == null || !s_active)
                return;
            RendererState st;
            if (!s_byRenderer.TryGetValue(
                    r.GetInstanceID(), out st))
                return;
            st.Base = baseEnabled;
            if (!baseEnabled)
            {
                st.GatedOff = false;
                return;
            }
            if (st.Owner != null && !st.Owner.Near &&
                r.enabled)
            {
                r.enabled = false;
                st.GatedOff = true;
            }
        }

        // True when the gate (not any base writer) is
        // holding this renderer off. Re-assert writers
        // (GlassGuard.AssertPane) consult this so they
        // never fight the gate or log a false repair.
        internal static bool IsRendererGatedOff(Renderer r)
        {
            if (r == null || !s_active)
                return false;
            RendererState st;
            return s_byRenderer.TryGetValue(
                       r.GetInstanceID(), out st) &&
                   st.GatedOff && st.Base;
        }

        internal static void Tick()
        { TickChunk(int.MaxValue); }

        internal static void TickChunk(int maxEntries)
        {
            if (!s_active)
                return;
            Vector3 playerPos;
            bool havePlayer = ParticleDistanceGate
                .TryGetPlayerPos(out playerPos);
            int flippedOff = 0, flippedOn = 0;
            int nearEntities = 0, gatedRenderers = 0;
            var dead = new List<int>();
            // Hot index rebuild only when size changes.
            if (s_hotIds.Count != s_entries.Count)
            {
                s_hotIds.Clear();
                foreach (int id in s_entries.Keys)
                    s_hotIds.Add(id);
                s_hotCursor = 0;
            }
            int total = s_hotIds.Count;
            int scan = Math.Min(maxEntries, total);
            if (maxEntries < int.MaxValue)
                D3HotCold.NoteEntityChunk(scan, total);
            for (int n = 0; n < scan; n++)
            {
                int id = s_hotIds[
                    (s_hotCursor + n) % total];
                Entry e;
                if (!s_entries.TryGetValue(id, out e))
                    continue;
                var kv = new KeyValuePair<int, Entry>(
                    id, e);
                if (e.Root == null)
                {
                    dead.Add(kv.Key);
                    continue;
                }
                bool near = true;
                if (havePlayer)
                {
                    float centreDist = Vector3.Distance(
                        e.Root.position, playerPos);
                    near = DecideEntityGate(e.Near,
                        BoundsDistance(centreDist, e.Radius));
                }
                if (near != e.Near)
                {
                    if (near) flippedOn++;
                    else flippedOff++;
                    e.Near = near;
                }
                if (near)
                    nearEntities++;
                foreach (RendererState st in e.States)
                {
                    if (st.R == null)
                        continue;
                    if (near)
                    {
                        if (st.GatedOff)
                        {
                            if (st.Base && !st.R.enabled)
                                st.R.enabled = true;
                            st.GatedOff = false;
                        }
                        // Re-observe base while near: every
                        // other writer's state is captured
                        // exactly (ghost, carrier-hide,
                        // keep-hidden, broken pane).
                        st.Base = st.R.enabled;
                    }
                    else
                    {
                        if (st.R.enabled)
                        {
                            // External writer turned it on
                            // while far (unghost/revive/
                            // stock re-enable): base true,
                            // gate it back off.
                            st.Base = true;
                            st.R.enabled = false;
                            st.GatedOff = true;
                        }
                        else if (!st.GatedOff)
                        {
                            st.Base = false;
                        }
                        if (st.GatedOff && st.Base)
                            gatedRenderers++;
                    }
                }
            }
            if (total > 0)
                s_hotCursor = (s_hotCursor + scan) % total;
            foreach (int id in dead)
            {
                Entry e = s_entries[id];
                foreach (RendererState st in e.States)
                    if (st.R != null)
                        s_byRenderer.Remove(
                            st.R.GetInstanceID());
                s_entries.Remove(id);
            }
            if (flippedOff > 0 || flippedOn > 0)
                Debug.Log(kTag + " gate: " + flippedOff +
                    " gated off, " + flippedOn + " resumed, " +
                    "near(chunk) " + nearEntities + "/" +
                    s_entries.Count + " entities, " +
                    gatedRenderers + " renderers held off " +
                    "(on<=" + OnRadiusM + "m off>=" +
                    OffRadiusM + "m bounds).");
        }

        // Rotating registry refresh: one root type per
        // second, each type every 4 s. New spawns are
        // visible (fail-open) until registered.
        internal static void RefreshSlice()
        {
            if (!s_active)
                return;
            int added = 0;
            switch (s_refreshPhase % 4)
            {
                case 0: added = RegisterRobots(); break;
                case 1: added = RegisterProps(); break;
                case 2: added = RegisterDoors(); break;
                default: added = RegisterForcefields(); break;
            }
            s_refreshPhase++;
            if (added > 0)
                Debug.Log(kTag + " registry refresh +" +
                    added + " entit(ies), " +
                    s_entries.Count + " total, " +
                    s_byRenderer.Count + " renderers.");
        }
    }

    public class EntityGateDriver : MonoBehaviour
    {
        private float m_nextTick;
        private float m_nextRefresh;

        void Update()
        {
            try
            {
                if (!LevelSession.InGameplay())
                    return;
                float now = Time.time;
                // Bundle B: bounded chunk per frame
                // instead of whole-table scan at 4 Hz;
                // full cycle ceil(n/chunk) frames.
                EntityDistanceGate.TickChunk(
                    D3HotCold.kEntityChunk);
                LightBudget.TickChunk(
                    D3HotCold.kLightChunk);
                if (now >= m_nextTick)
                    m_nextTick = now +
                        EntityDistanceGate.TickIntervalS;
                if (now >= m_nextRefresh)
                {
                    m_nextRefresh = now + 1f;
                    EntityDistanceGate.RefreshSlice();
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[EntityGate] driver failed " +
                    "(fail open): " + ex.Message);
                enabled = false;
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelEntityGate)]
    public class GameplayManager_StartLevel_EntityGate
    {
        static void Postfix()
        {
            try
            {
                EntityDistanceGate.StartLevel();
                LightBudget.StartLevel();
            }
            catch (Exception ex)
            {
                Debug.Log("[EntityGate] StartLevel " +
                    "failed (fail open): " + ex.ToString());
            }
        }
    }
}
