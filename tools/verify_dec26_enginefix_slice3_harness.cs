// Dec 26 2026 engine-fix slice3 harness: drives pure
// economy / accuracy decisions in a GameMod.dll by
// reflection. Bad controls (slice2 A871428D, live
// 2E7239C8) lack D3Economy and the spread/lead
// scaling and print MISSING lines the verifier counts
// as failures. ASCII only.
using System;
using System.Globalization;
using System.Reflection;

internal static class Slice3Harness
{
    private static Assembly s_asm;

    private static Type T(string name)
    {
        return s_asm.GetType("GameMod." + name);
    }

    private static object Call(Type t, string name,
        params object[] args)
    {
        if (t == null) return null;
        MethodInfo m = t.GetMethod(name,
            BindingFlags.Static | BindingFlags.NonPublic |
            BindingFlags.Public);
        if (m == null) return null;
        return m.Invoke(null, args);
    }

    private static string F(object v)
    {
        if (v == null) return "null";
        if (v is float)
            return ((float)v).ToString("F4",
                CultureInfo.InvariantCulture);
        if (v is double)
            return ((double)v).ToString("F4",
                CultureInfo.InvariantCulture);
        return v.ToString();
    }

    private static bool Step(Type econ, float tank,
        float energy, bool pressed, bool boosting,
        float dt, out float newTank, out float newEnergy)
    {
        newTank = tank; newEnergy = energy;
        if (econ == null) return false;
        MethodInfo m = econ.GetMethod("Step",
            BindingFlags.Static | BindingFlags.NonPublic |
            BindingFlags.Public);
        if (m == null) return false;
        object[] args = new object[] { tank, energy,
            pressed, boosting, dt, 0f, 0f };
        m.Invoke(null, args);
        newTank = (float)args[5];
        newEnergy = (float)args[6];
        return true;
    }

    public static int Main(string[] args)
    {
        s_asm = Assembly.LoadFrom(args[0]);
        Type econ = T("D3Economy");
        Type diff = T("D3Difficulty");
        Type trichord = T("D3Trichord");
        Type pickup = T("D3PickupCoverage");
        if (econ == null)
            Console.WriteLine("MISSING D3Economy");
        if (diff == null ||
            diff.GetMethod("FiringSpreadHalfConeDeg",
                BindingFlags.Static |
                BindingFlags.NonPublic |
                BindingFlags.Public) == null)
            Console.WriteLine("MISSING spread-scaling");
        if (diff == null ||
            diff.GetMethod("LeadFieldScale",
                BindingFlags.Static |
                BindingFlags.NonPublic |
                BindingFlags.Public) == null)
            Console.WriteLine("MISSING lead-scaling");

        // Punch + duty + heat/tank + no-regen guard.
        foreach (float tank in new float[] {
                     5f, 4.75f, 4.5f, 4.25f, 4f, 2f, 0f })
            Console.WriteLine("PUNCH tank=" + F(tank) +
                " scalar=" + F(Call(econ, "PunchScalar",
                    tank)));
        Console.WriteLine("DUTY cycle=" +
            F(Call(econ, "DutyCycle")));
        Console.WriteLine("HEAT tank2=" +
            F(Call(econ, "HeatForTank", 2f)) +
            " tankForHeat3=" +
            F(Call(econ, "TankForHeat", 3f)) +
            " blockWeakD3=" +
            F(Call(econ, "BlockWeakEnergyRefill", true)) +
            " blockWeakVanilla=" +
            F(Call(econ, "BlockWeakEnergyRefill", false)));

        // Tank cycle sim: burn full, release to full,
        // repeat; duty + energy per cycle delivered.
        {
            float tank = 5f, energy = 100f, dt = 0.01f;
            float burnT = 0f, rechargeT = 0f;
            float energy0 = energy;
            for (int cycle = 0; cycle < 10; cycle++)
            {
                while (tank > 0.001f)
                {
                    float nt, ne;
                    if (!Step(econ, tank, energy, true,
                              true, dt, out nt, out ne))
                        break;
                    tank = nt; energy = ne; burnT += dt;
                }
                while (tank < 4.999f)
                {
                    float nt, ne;
                    if (!Step(econ, tank, energy, false,
                              false, dt, out nt, out ne))
                        break;
                    tank = nt; energy = ne;
                    rechargeT += dt;
                }
            }
            float duty = burnT / (burnT + rechargeT);
            Console.WriteLine("SIM name=tank-cycle" +
                " burn=" + F(burnT) +
                " recharge=" + F(rechargeT) +
                " duty=" + F(duty) +
                " energySpent=" + F(energy0 - energy) +
                " tank=" + F(tank));
        }
        // Held-empty: no recharge while key held.
        {
            float tank = 0f, energy = 100f, dt = 0.01f;
            for (int i = 0; i < 500; i++)
            {
                float nt, ne;
                Step(econ, tank, energy, true, false, dt,
                     out nt, out ne);
                tank = nt; energy = ne;
            }
            Console.WriteLine("SIM name=held-empty" +
                " tank=" + F(tank) +
                " energy=" + F(energy));
        }
        // Energy gate: <=5 no recharge; just above
        // recharges only until the gate closes.
        foreach (float e0 in new float[] { 5f, 5.5f, 100f })
        {
            float tank = 0f, energy = e0, dt = 0.01f;
            for (int i = 0; i < 500; i++)
            {
                float nt, ne;
                Step(econ, tank, energy, false, false, dt,
                     out nt, out ne);
                tank = nt; energy = ne;
            }
            Console.WriteLine("SIM name=energy-gate" +
                " e0=" + F(e0) + " tank=" + F(tank) +
                " energy=" + F(energy));
        }
        // Partial tank burns immediately (no lockout):
        // 1 s tank, press, boosting from tick one.
        {
            float nt, ne;
            Step(econ, 1f, 100f, true, true, 0.5f,
                 out nt, out ne);
            Console.WriteLine("SIM name=partial-burn" +
                " tank=" + F(nt) + " energy=" + F(ne));
        }
        // Converter pure math (existing consumer):
        // 20 energy/s, 2:1, floor 100, cap 200.
        foreach (float[] c in new float[][] {
                     new float[] { 150f, 100f, 1f },
                     new float[] { 100f, 100f, 1f },
                     new float[] { 150f, 200f, 1f },
                     new float[] { 101f, 199f, 1f } })
            Console.WriteLine("CONVERTER energy=" + F(c[0]) +
                " shields=" + F(c[1]) +
                " spent=" + F(Call(pickup,
                    "ConverterEnergySpent",
                    c[0], c[1], c[2])));

        // Spread half-cone per tier: median bot (frac
        // 0), squid 0.02, tailbot 0.4, rebel frac 0.
        foreach (int d in new int[] { 0, 1, 2, 3, 4, 5 })
        {
            Console.WriteLine("SPREAD diff=" + d +
                " median=" + F(Call(diff,
                    "FiringSpreadHalfConeDeg",
                    0f, false, d)) +
                " squid=" + F(Call(diff,
                    "FiringSpreadHalfConeDeg",
                    0.02f, false, d)) +
                " tailbot=" + F(Call(diff,
                    "FiringSpreadHalfConeDeg",
                    0.4f, false, d)) +
                " rebel=" + F(Call(diff,
                    "FiringSpreadHalfConeDeg",
                    0f, true, d)) +
                " units=" + F(Call(diff,
                    "FireSpreadUnits", d)));
        }
        // Lead field per tier: median 0.72, zero, rebel.
        foreach (int d in new int[] { 0, 1, 2, 3, 4, 5 })
        {
            Console.WriteLine("LEAD diff=" + d +
                " median=" + F(Call(diff, "LeadFieldScale",
                    0.72f, false, d)) +
                " zero=" + F(Call(diff, "LeadFieldScale",
                    0f, false, d)) +
                " rebel=" + F(Call(diff, "LeadFieldScale",
                    0.72f, true, d)));
        }
        Console.WriteLine("REBEL seekerFlags=" +
            F(Call(diff, "IsRebelTeam", 0x10000)) +
            " ptmc=" + F(Call(diff, "IsRebelTeam", 0)) +
            " neutral=" +
            F(Call(diff, "IsRebelTeam", 0x30000)));

        // Boost delivered speed: trichord desired mag
        // at 1.6 x punch, terminal at slide force 27.
        foreach (float tank in new float[] { 5f, 2f })
        {
            object punch = Call(econ, "PunchScalar", tank);
            float boost = punch == null ? 1.6f
                : 1.6f * (float)punch;
            object mag = Call(trichord, "DesiredMoveMag",
                0f, 0f, 1f, true, boost);
            object speed = mag == null ? null
                : Call(trichord, "TerminalSpeed",
                    (float)mag, 27f);
            Console.WriteLine("BOOST tank=" + F(tank) +
                " unit=" + F(boost) +
                " speed=" + F(speed));
        }
        return 0;
    }
}
