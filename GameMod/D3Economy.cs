using System;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 energy / afterburner economy (Dec 26 2026
    // engine-fix slice 3, ranked modifiers #2/#6).
    //
    // D3 truth (Descent3-src): no passive energy regen
    // anywhere -- energy comes from pickups, energy
    // centers and the converter economy only. The
    // afterburner is a 5 s tank (player.h AFTERBURN_TIME
    // 5.0): burning drains 1 tank-s/s at forward thrust
    // x1.6 with a punch scalar on top (object.cpp
    // DoPlayerAfterburnControl: x1.8 while the tank is
    // above 90%, ramping 1.0->1.8 across 80-90%, x1.0
    // below); recharge runs only while the burn key is
    // released, at 2 tank-s/s with the Afterburner item
    // in inventory (1/s without), and every tank-second
    // of recharge costs 1 energy, gated on energy > 5.
    // A full refill therefore costs 5 energy and takes
    // 2.5 s: sustained duty 5/(5+2.5) = 67%. There is
    // no overheat lockout: a partial tank can burn the
    // moment any charge exists, and holding the key on
    // an empty tank blocks recharge until release.
    // The energy->shields converter (Player.cpp
    // DoEnergyToShields, CONVERTER_RATE 20/s,
    // CONVERTER_SCALE 2 energy -> 1 shield, floor
    // INITIAL_ENERGY 100, shields cap 200) is already
    // consumed by D3PickupCoverage (auto-convert, the
    // named no-spare-binding deviation); this slice
    // does not touch it, it makes the energy it spends
    // finite by removing the stock refills around it.
    //
    // Stock Overload delivered instead: boost heat
    // 0..5 s at +1/s burning, decay 0.8/s released
    // (sustained feather duty ~44%), a 5 s overheat
    // lockout after a full burn, boost speed 1.6 flat
    // (1.75 with the speed upgrade), and UseEnergy
    // 0.5/s while boosting -- energy paid during the
    // burn, none during recharge, the inverse of D3.
    // Energy pickups also relieve heat/overheat by
    // 0.5 per AddEnergy call. On passive regen the
    // census was wrong in mechanism: the decompile has
    // no passive energy regen consumer (BonusStat.
    // ENERGY_REGENERATION is an enum with no SP
    // consumer; PlayerWeapons' "energy regens" comment
    // was lore). The real stock refills are the
    // energy-center TriggerEnergy volume
    // (AddEnergyDefault 15/s to 100 -- D3 has energy
    // centers too, kept) and the alien
    // AlienTriggerEnergyWeak volume (AddWeakEnergy
    // 15/s to 10 -- no D3 equivalent, blocked below
    // on D3 levels so a stray alien carrier volume
    // can never act as a regen floor).
    //
    // Consumer, D3 sidecar-bound SP only
    // (D3UpgradeScreen.IsD3Level, the trichord gate;
    // vanilla/MP/CM stock untouched): own the tank
    // here and drive the stock fields as gate+display
    // around PlayerShip.FixedUpdateProcessControls-
    // Internal. Prefix zeroes heat (stock can never
    // reach the overheat trigger or its sound) and
    // sets the overheat timer only as the empty-tank
    // gate stock already checks; postfix refunds the
    // stock 0.5/s burn drain exactly (energy restored
    // to its pre-tick value -- nothing else inside
    // that method spends energy), steps the D3 tank
    // (burn / recharge-costs-energy), and writes heat
    // = 5 - tank so the D3 HUD burn gauge
    // (D3Hud.BurnCharge, 100 - heat/5) reads tank %.
    // Punch is applied by D3Trichord's desired move
    // magnitude (boost forward unit 1.6 x punch), so
    // diagonal stacking and the punch compose.
    // Tank state: full on a fresh level start
    // (InitPlayerNewShip), derived from serialized
    // boost_heat on save/checkpoint/carry Deserialize
    // (tank = 5 - heat; old stock-heat saves migrate
    // approximately, named). Overdrive cheat keeps a
    // full tank; the charge-attack boost neither
    // burns nor recharges. Levels with no afterburner
    // pickup record keep stock unlock (Afterburner-
    // Pickup) and get the same tank at the with-item
    // 2/s recharge -- the granted/carried model Jason
    // settled, not D3's 1/s no-item rate (named).
    internal static class D3Economy
    {
        private const string kTag = "[D3Economy]";

        internal const float kTankSeconds = 5f;
        internal const float kRechargePerS = 2f;
        // Energy paid per tank-second recharged
        // (object.cpp: energy -= useage).
        internal const float kEnergyPerTankS = 1f;
        internal const float kRechargeMinEnergy = 5f;
        internal const float kBoostForward = 1.6f;
        internal const float kPunchMax = 1.8f;
        // Stock boost energy drain refunded per second
        // (FixedUpdateProcessControlsInternal UseEnergy
        // FRAMETIME_FIXED * 0.5, upgrade-scaled).
        internal const float kStockBoostEnergyPerS = 0.5f;

        private static float s_tank = kTankSeconds;
        private static string s_levelTag;
        private static bool s_tankFromSave;
        private static float s_energyBeforeTick;
        private static bool s_loggedLevel;
        private static bool s_loggedEmpty;
        private static bool s_loggedNoEnergy;
        // Dec 29 2026 (Jason L6): depletion alarm latch.
        // Stock hud_notify_ab_ready fired every fixed
        // tick: BeforeControls re-armed the empty-tank
        // gate timer at 0.001 s and stock decremented
        // it through zero (dt x energy>0?1:0.5, Player-
        // Ship.cs:3531-3535) playing the ready alarm,
        // forever while the tank could not refill
        // (energy <= 5 gate, esp. energy = 0). Fix:
        // gate timer = full 5 s overheat span (never
        // crosses zero inside one tick), one depletion
        // alarm on the tank->empty edge, re-arm only
        // after refill resumes (tank > 0.5 s).
        private static bool s_depletionAlarmed;

        // Pure (verifier): empty-tank stock gate timer.
        internal static float EmptyGateTimer()
        {
            return kTankSeconds;
        }

        // Pure (verifier): stock ready-alarm crossings
        // over N ticks when the gate timer is re-armed
        // to gateTimer every tick and stock decrements
        // dt*(energy>0?1:0.5) (PlayerShip.cs:3531).
        internal static int StockReadyAlarmCrossings(
            float gateTimer, float dt, float energy,
            int ticks)
        {
            int crossings = 0;
            for (int i = 0; i < ticks; i++)
            {
                float timer = gateTimer -
                    dt * (energy > 0f ? 1f : 0.5f);
                if (gateTimer > 0f && timer <= 0f)
                    crossings++;
            }
            return crossings;
        }

        // Pure (verifier): alarm only on depletion
        // edge; suppressed while empty (any energy,
        // incl. 0); re-arms when refill resumes.
        internal static bool DepletionAlarmDecision(
            float prevTank, float newTank, bool alarmed)
        {
            return !alarmed && prevTank > 0.001f &&
                   newTank <= 0.001f;
        }
        internal static bool DepletionAlarmRearm(
            float tank)
        {
            return tank > 0.5f;
        }

        internal static float Tank { get { return s_tank; } }

        // Pure (verifier): D3 punch scalar from tank
        // seconds left (object.cpp DoPlayerAfterburn-
        // Control, verbatim thresholds).
        internal static float PunchScalar(float tank)
        {
            if (tank > kTankSeconds * 0.90f)
                return kPunchMax;
            if (tank > kTankSeconds * 0.80f)
            {
                float norm = (tank - kTankSeconds * 0.80f) /
                             (kTankSeconds * 0.1f);
                return 1f + norm * 0.8f;
            }
            return 1f;
        }

        internal static float PunchScalarCurrent()
        {
            return PunchScalar(s_tank);
        }

        // Pure (verifier): one tank step. Burn only
        // while actually boosting with the key held;
        // recharge only released and not boosting
        // (charge-attack), gated energy > 5, costing
        // 1 energy per tank-second. Holding the key on
        // an empty tank recharges nothing (D3 truth).
        internal static void Step(float tank, float energy,
            bool pressed, bool boosting, float dt,
            out float newTank, out float newEnergy)
        {
            newTank = tank;
            newEnergy = energy;
            if (dt <= 0f)
                return;
            if (boosting && pressed)
            {
                newTank = Math.Max(0f, tank - dt);
                return;
            }
            if (!pressed && !boosting &&
                tank < kTankSeconds &&
                energy > kRechargeMinEnergy)
            {
                float use = Math.Min(kRechargePerS * dt,
                                     kTankSeconds - tank);
                newTank = tank + use;
                newEnergy = energy - use * kEnergyPerTankS;
            }
        }

        // Pure (verifier): stock heat display for a
        // tank, and the save-migration inverse.
        internal static float HeatForTank(float tank)
        {
            float t = tank;
            if (t < 0f) t = 0f;
            if (t > kTankSeconds) t = kTankSeconds;
            return kTankSeconds - t;
        }

        internal static float TankForHeat(float heat)
        {
            float h = heat;
            if (h < 0f) h = 0f;
            if (h > kTankSeconds) h = kTankSeconds;
            return kTankSeconds - h;
        }

        // Pure (verifier): sustained duty of a full
        // burn + full recharge cycle.
        internal static float DutyCycle()
        {
            float recharge = kTankSeconds / kRechargePerS;
            return kTankSeconds / (kTankSeconds + recharge);
        }

        private static bool Active(PlayerShip ship)
        {
            return ship != null && ship.c_player != null &&
                   ship.c_player == GameManager.m_local_player &&
                   D3UpgradeScreen.IsD3Level();
        }

        private static void EnsureLevel()
        {
            string level = null;
            try
            {
                level = GameplayManager.Level != null
                    ? GameplayManager.Level.FileName : null;
            }
            catch (Exception) { }
            if (level != null && level != s_levelTag)
            {
                s_levelTag = level;
                s_loggedLevel = false;
                s_loggedEmpty = false;
                s_loggedNoEnergy = false;
                if (!s_tankFromSave)
                    s_tank = kTankSeconds;
                s_tankFromSave = false;
            }
        }

        internal static void BeforeControls(PlayerShip ship)
        {
            try
            {
                if (!Active(ship))
                    return;
                EnsureLevel();
                s_energyBeforeTick =
                    (float)ship.c_player.m_energy;
                // Heat is display only here; zeroing it
                // pre-tick means stock heat can never
                // reach the overheat trigger/sound. The
                // overheat timer is the empty-tank gate
                // stock already checks before boosting.
                ship.m_boost_heat = 0f;
                ship.m_boost_overheat_timer =
                    s_tank > 0.001f ? 0f : EmptyGateTimer();
                if (!s_loggedLevel)
                {
                    s_loggedLevel = true;
                    Debug.Log(kTag + " D3 tank economy active" +
                        " on " + s_levelTag + " tank=" +
                        s_tank.ToString("F2") +
                        "s duty=" + DutyCycle().ToString("F3") +
                        " recharge=" + kRechargePerS +
                        "/s cost=" + kEnergyPerTankS +
                        " energy/tank-s gate>" +
                        kRechargeMinEnergy);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " before-controls failed" +
                    " (fail open to stock boost): " +
                    ex.Message);
            }
        }

        internal static void AfterControls(PlayerShip ship)
        {
            try
            {
                if (!Active(ship))
                    return;
                Player player = ship.c_player;
                float dt = RUtility.FRAMETIME_FIXED;
                bool pressed =
                    player.IsPressed(CCInput.USE_BOOST);
                bool boosting = ship.m_boosting;
                float energy = (float)player.m_energy;
                if (boosting && pressed)
                {
                    // Refund the stock burn drain exactly:
                    // D3 pays energy on recharge, never
                    // during the burn. Nothing else in
                    // the stock method spends energy.
                    energy = s_energyBeforeTick;
                }
                if (player.m_overdrive)
                {
                    s_tank = kTankSeconds;
                }
                else
                {
                    float newTank, newEnergy;
                    Step(s_tank, energy, pressed, boosting,
                         dt, out newTank, out newEnergy);
                    if (!pressed && !boosting &&
                        s_tank < kTankSeconds &&
                        energy <= kRechargeMinEnergy &&
                        !s_loggedNoEnergy)
                    {
                        s_loggedNoEnergy = true;
                        Debug.Log(kTag + " recharge blocked:" +
                            " energy " + energy.ToString("F1") +
                            " <= " + kRechargeMinEnergy +
                            " (D3 gate), tank=" +
                            s_tank.ToString("F2"));
                    }
                    if (DepletionAlarmDecision(
                            s_tank, newTank,
                            s_depletionAlarmed))
                    {
                        s_depletionAlarmed = true;
                        try
                        {
                            SFXCueManager
                                .PlayRawSoundEffect2D(
                                SoundEffect
                                    .hud_notify_ab_overheat,
                                0.35f);
                        }
                        catch (Exception) { }
                        Debug.Log(kTag + " tank depleted" +
                            " (one alarm; suppressed" +
                            " until refill, energy=" +
                            energy.ToString("F1") + ")");
                    }
                    s_tank = newTank;
                    energy = newEnergy;
                    if (DepletionAlarmRearm(s_tank))
                        s_depletionAlarmed = false;
                }
                if (s_tank <= 0.001f && pressed &&
                    !s_loggedEmpty)
                {
                    s_loggedEmpty = true;
                    Debug.Log(kTag + " tank empty; release" +
                        " boost to recharge (energy=" +
                        energy.ToString("F1") + ")");
                }
                if (s_tank > 0.5f)
                    s_loggedEmpty = false;
                player.m_energy = energy;
                ship.m_boost_heat = HeatForTank(s_tank);
                ship.m_boost_overheat_timer = 0f;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " after-controls failed" +
                    " (fail open to stock boost): " +
                    ex.Message);
            }
        }

        internal static void OnDeserialize(Player player)
        {
            try
            {
                if (player == null ||
                    player != GameManager.m_local_player ||
                    player.c_player_ship == null ||
                    !D3UpgradeScreen.IsD3Level())
                    return;
                s_tank = TankForHeat(
                    player.c_player_ship.m_boost_heat);
                s_tankFromSave = true;
                Debug.Log(kTag + " tank from save heat=" +
                    player.c_player_ship.m_boost_heat
                        .ToString("F2") + " tank=" +
                    s_tank.ToString("F2"));
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " deserialize failed" +
                    " (tank stands): " + ex.Message);
            }
        }

        // No-regen guard decision (pure, verifier):
        // the alien weak-energy volume refill is
        // blocked on D3 levels; energy centers
        // (AddEnergyDefault) are D3 and stand.
        internal static bool BlockWeakEnergyRefill(
            bool isD3Level)
        {
            return isD3Level;
        }
    }

    [HarmonyPatch(typeof(PlayerShip),
        "FixedUpdateProcessControlsInternal")]
    internal class D3Economy_PlayerShip_Controls
    {
        static void Prefix(PlayerShip __instance)
        {
            D3Economy.BeforeControls(__instance);
        }

        static void Postfix(PlayerShip __instance)
        {
            D3Economy.AfterControls(__instance);
        }
    }

    // boost_heat restores in PlayerShip.Deserialize
    // (protected override), not Player.Deserialize.
    [HarmonyPatch(typeof(PlayerShip), "Deserialize")]
    internal class D3Economy_PlayerShip_Deserialize
    {
        static void Postfix(PlayerShip __instance)
        {
            if (__instance != null)
                D3Economy.OnDeserialize(__instance.c_player);
        }
    }

    [HarmonyPatch(typeof(Player), "AddWeakEnergy")]
    internal class D3Economy_Player_AddWeakEnergy
    {
        static bool Prefix()
        {
            try
            {
                return !D3Economy.BlockWeakEnergyRefill(
                    D3UpgradeScreen.IsD3Level());
            }
            catch (Exception)
            {
                return true; // fail open to stock
            }
        }
    }
}
