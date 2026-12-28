using Overload;
using UnityEngine;

namespace GameMod
{
    // Dec 27 2026 FPS slice B (ranked 4, general):
    // distance-gate particle EMISSION for the always-on
    // ambient classes -- fog carriers (StaticFog/RoomFog),
    // spewer carriers and spewer hero billboards
    // (SpewerState). Audit evidence: L2 188 fog systems,
    // L3 164, L6 80, never off; fire spewers stack
    // 80-165 transparent layers per vent at any distance.
    //
    // Contract (compose, never overwrite):
    //   effective emission = scripted state AND gate-near.
    // The scripted consumers keep owning rate/cap/colour
    // (fog density, scripted clear, aRoomFogSetState) and
    // on/off (aTurnOnSpew/aTurnOffSpew, spew_life expiry);
    // the gate only owns emission.enabled + Play/Stop/
    // Clear on the carrier and the hero spawn switch.
    // A scripted change while gated far is recorded by
    // the consumer exactly as today and takes visible
    // effect on resume; a gate resume while scripted
    // off/clear emits nothing. Fire damage gating reads
    // scripted state, never this gate.
    //
    // Hysteresis: gate off beyond 120 m, resume inside
    // 80 m, previous state held in between, so boundary
    // oscillation cannot flicker emission. Inside 80 m
    // the look is byte-identical to ungated (same rate,
    // cap, colour, alpha); beyond 120 m the chunk cull
    // (140 m) has nearly taken the room geometry anyway.
    // Resume rebuilds over particle life (fog) / hero
    // interval, a soft fade-in, not a pop.
    //
    // No relevance/oracle change: entities, chunks,
    // lights and AI are untouched (Dec 19 lesson).
    // Fail-open: no player ship = gate-near, exactly
    // today's always-on behaviour. Evaluation rides the
    // consumers' existing periodic ticks (4 Hz), never
    // per frame, and only flips touch native state.
    public static class ParticleDistanceGate
    {
        public const float OffRadiusM = 120f;
        public const float ResumeRadiusM = 80f;
        public const float TickIntervalS = 0.25f;

        // Pure hysteresis decision (verifier-driven):
        // wasNear held in the 80-120 m band.
        public static bool DecideParticleGate(
            bool wasNear, float distSq)
        {
            if (distSq > OffRadiusM * OffRadiusM)
                return false;
            if (distSq < ResumeRadiusM * ResumeRadiusM)
                return true;
            return wasNear;
        }

        // Pure compose decision (verifier-driven):
        // scripted on/clear AND gate-near, nothing else.
        public static bool ComposeParticleEmission(
            bool scriptedOn, bool gateNear)
        {
            return scriptedOn && gateNear;
        }

        // Player position for gate ticks; false = no
        // ship yet, caller fails open (gate-near).
        public static bool TryGetPlayerPos(
            out Vector3 pos)
        {
            pos = Vector3.zero;
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null)
                return false;
            pos = ship.transform.position;
            return true;
        }

        // Gate decision for one emitter position against
        // a known player position (squared, no sqrt).
        public static bool DecideForPos(bool wasNear,
            Vector3 emitterPos, Vector3 playerPos)
        {
            return DecideParticleGate(wasNear,
                (emitterPos - playerPos).sqrMagnitude);
        }

        // Claim/start-time decision: fail-open near when
        // there is no player ship yet; the first periodic
        // tick re-decides with the real position.
        public static bool DecideAtClaim(Vector3 emitterPos)
        {
            Vector3 playerPos;
            if (!TryGetPlayerPos(out playerPos))
                return true;
            return DecideForPos(true, emitterPos, playerPos);
        }

        // Apply the gate-owned carrier state. Near:
        // emission on + Play (scripted rate/cap/colour
        // already set by the consumer; rate 0 scripted
        // clear still emits nothing). Far: emission off
        // + Stop + Clear, so alive particles stop paying
        // sim/fill immediately and [D3Fps]
        // particleSystems/particles visibly drop.
        public static void ApplyCarrierGate(
            ParticleSystem ps, bool gateNear)
        {
            if (ps == null)
                return;
            ParticleSystem.EmissionModule emission =
                ps.emission;
            emission.enabled = gateNear;
            if (gateNear)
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
}
