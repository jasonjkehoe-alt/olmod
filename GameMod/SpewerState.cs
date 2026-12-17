using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Spewer on/off consumer (Wave 2C/3, Dec 14, 2026): the
    // sidecar spewers[] section carries Dallas
    // aTurnOnSpew/aTurnOffSpew state per spewer object. This
    // consumer claims the steam carrier particle system at
    // each consumer-active spewer position, applies the
    // initial state (L1 steam: on at level start, as today;
    // L2 acid-vat spewers: off until their event), and
    // toggles emission when an on/off event is observed on
    // the same routes LevelGoals uses (trigger touch /
    // trigger-face proximity / object damage / object
    // proximity). Flame-jet spewers are census records and
    // are never claimed here -- their SCRIPT DEACTIVATE
    // wiring owns them.
    //
    // Honest limits: Dallas guards are not evaluated (same
    // limit as LevelGoals -- an event fires on its route
    // observation); save/load reapplies initial state only,
    // event toggles are not restored. Fail-open: no bound
    // sidecar / no active spewers / no carrier found leaves
    // the always-on carriers exactly as today and logs why.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelSpewerState)]
    public class GameplayManager_StartLevel_SpewerState
    {
        static void Postfix()
        {
            try { SpewerState.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[SpewerState] StartLevel postfix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(TriggerBase), "OnTrigger")]
    public class TriggerBase_OnTrigger_SpewerState
    {
        static void Prefix(TriggerBase __instance, Collider other,
            bool ___m_has_triggered)
        {
            try
            {
                SpewerState.OnTriggerPrefix(__instance, other,
                    ___m_has_triggered);
            }
            catch (Exception ex)
            {
                Debug.Log("[SpewerState] trigger prefix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    [HarmonyPriority(789)]
    public class Destroyable_ApplyDamage_SpewerState
    {
        static void Prefix(Destroyable __instance)
        {
            try { SpewerState.OnDestroyableDamage(__instance); }
            catch (Exception ex)
            {
                Debug.Log("[SpewerState] damage prefix " +
                    "failed: " + ex.ToString());
            }
        }
    }

    public static class SpewerState
    {
        private const float kTriggerRadius = 3.0f;
        private const float kObjectRadius = 2.5f;
        private const float kProximityRadius = 3.5f;
        private const float kClaimRadius = 1.5f;

        // Pure state decision (offline-verifier driven):
        // applying an event to a spewer already in that
        // state is a no-op (Dallas turn-on of a running
        // spew restarts it in D3; emission toggling here
        // is idempotent by design so repeated route
        // observations cannot flicker the carrier).
        internal static bool ShouldToggle(bool currentOn,
            bool eventOn)
        {
            return currentOn != eventOn;
        }

        private class State
        {
            public D3Sidecar.SpewerRecord Record;
            public bool On;
            public List<ParticleSystem> Carriers =
                new List<ParticleSystem>();
        }

        private static readonly List<State> s_states =
            new List<State>();
        private static GameObject s_driver;

        internal static void StartLevel()
        {
            s_states.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null || data.Spewers.Count == 0)
            {
                Debug.Log("[SpewerState] no bound sidecar " +
                    "spewers; steam carriers always-on as " +
                    "today.");
                return;
            }
            ParticleSystem[] systems =
                UnityEngine.Object.FindObjectsOfType<
                    ParticleSystem>();
            int active = 0;
            foreach (D3Sidecar.SpewerRecord rec in data.Spewers)
            {
                if (!rec.ConsumerActive)
                    continue;
                active++;
                var state = new State
                {
                    Record = rec,
                    On = rec.InitialOn,
                };
                ParticleSystem best = null;
                float bestDist = float.MaxValue;
                foreach (ParticleSystem ps in systems)
                {
                    if (ps == null)
                        continue;
                    float d = Vector3.Distance(
                        ps.transform.position, rec.Pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = ps;
                    }
                }
                if (best != null && bestDist <= kClaimRadius)
                {
                    state.Carriers.Add(best);
                    Debug.Log("[SpewerState] claimed carrier " +
                        best.gameObject.name + " for " +
                        rec.ObjectName + " at " +
                        bestDist.ToString("F2") + " m, " +
                        "initial " + (state.On ? "ON" : "OFF"));
                }
                else
                {
                    Debug.Log("[SpewerState] no carrier within " +
                        kClaimRadius + " m of " +
                        rec.ObjectName + " (nearest " +
                        (best == null ? "none"
                            : bestDist.ToString("F2") + " m") +
                        "); state tracked, nothing toggled.");
                }
                s_states.Add(state);
                Apply(state);
            }
            Debug.Log("[SpewerState] " + active + "/" +
                data.Spewers.Count +
                " spewer(s) consumer-active.");
            if (s_states.Count > 0)
            {
                s_driver = new GameObject("SpewerStateDriver");
                s_driver.AddComponent<SpewerStateDriver>();
            }
        }

        private static void Apply(State state)
        {
            foreach (ParticleSystem ps in state.Carriers)
            {
                if (ps == null)
                    continue;
                ParticleSystem.EmissionModule emission =
                    ps.emission;
                emission.enabled = state.On;
                if (state.On)
                {
                    if (!ps.isPlaying)
                        ps.Play();
                }
                else
                {
                    ps.Stop();
                    ps.Clear();
                }
            }
        }

        private static void Observe(Vector3 pos,
            string routeKind, float radius)
        {
            foreach (State state in s_states)
            {
                foreach (D3Sidecar.GoalEventRecord ev in
                        state.Record.Events)
                {
                    if (!ev.HasPos ||
                        !ev.Routes.Contains(routeKind))
                        continue;
                    float reach = routeKind ==
                        "trigger_proximity" && ev.RadiusM > 0f
                        ? ev.RadiusM : radius;
                    if (Vector3.Distance(pos, ev.Pos) > reach)
                        continue;
                    if (!ShouldToggle(state.On, ev.On))
                        continue;
                    state.On = ev.On;
                    Apply(state);
                    Debug.Log("[SpewerState] " +
                        state.Record.ObjectName + " -> " +
                        (state.On ? "ON" : "OFF") + " via " +
                        routeKind + " (script " + ev.Script +
                        " " + (ev.Name ?? "") + ")");
                }
            }
        }

        // External actor observation (Dec 17 2026 Child C):
        // the vat capsule, not the player, enters the trigger.
        internal static void ObserveExternal(Vector3 pos)
        {
            Observe(pos, "trigger_proximity", kProximityRadius);
            Observe(pos, "trigger", kTriggerRadius);
        }

        internal static void OnTriggerPrefix(
            TriggerBase instance, Collider other,
            bool hasTriggered)
        {
            if (instance == null || other == null ||
                s_states.Count == 0)
                return;
            if ((instance.m_one_time && hasTriggered) ||
                (other.gameObject.layer == 12 &&
                 !instance.m_player_weapons))
                return;
            Observe(instance.transform.position, "trigger",
                kTriggerRadius);
        }

        internal static void OnDestroyableDamage(
            Destroyable instance)
        {
            if (instance == null || s_states.Count == 0)
                return;
            Observe(instance.transform.position,
                "object_damage", kObjectRadius);
        }

        internal static void TickProximity()
        {
            if (s_states.Count == 0)
                return;
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null)
                return;
            Vector3 pos = ship.transform.position;
            Observe(pos, "object_proximity", kProximityRadius);
            Observe(pos, "trigger_proximity", kProximityRadius);
        }
    }

    public class SpewerStateDriver : MonoBehaviour
    {
        private float m_timer;

        private void Update()
        {
            try
            {
                m_timer += Time.deltaTime;
                if (m_timer < 0.25f)
                    return;
                m_timer = 0f;
                SpewerState.TickProximity();
            }
            catch (Exception ex)
            {
                Debug.Log("[SpewerState] driver failed: " +
                    ex.ToString());
                enabled = false;
            }
        }
    }
}
