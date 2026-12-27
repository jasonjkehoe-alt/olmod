// Dec 26 2026 engine-fix slice5 harness: drives pure
// outdoor/guidebot decisions in a GameMod.dll by
// reflection. Bad controls (slice4 AC00518F, live
// 2E7239C8) lack D3GuideBotSpeed and the outdoor
// trichord decisions, printing MISSING lines the
// verifier counts as failures. ASCII only.
using System;
using System.Globalization;
using System.Reflection;

internal static class Slice5Harness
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
    private static float Fn(object v)
    {
        return v == null ? float.NaN : (float)v;
    }

    public static int Main(string[] args)
    {
        s_asm = Assembly.LoadFrom(args[0]);
        Type tri = T("D3Trichord");
        Type gb = T("D3GuideBotSpeed");
        Type turn = T("D3BotTurn");
        Type audio = T("D3AudioFalloff");
        if (gb == null) Console.WriteLine("MISSING D3GuideBotSpeed");
        if (Call(tri, "OutdoorScalar", true) == null)
            Console.WriteLine("MISSING outdoor trichord");
        // Prior slices preserved (slice4 turn/audio).
        Console.WriteLine("PRIOR turn=" + F(Call(turn,
                "TurnRateDegPerSec", 16500f, (int?)1, 2)) +
            " gain=" + F(Call(audio, "LinearGain",
                10f, 2f, 51.2f)));

        // Outdoor classification matrix: bounds present/
        // inside, containing/terrain counts. Overlap
        // (terrain+indoor) and no-segment are indoor.
        Console.WriteLine("CLASSIFY" +
            " terrainOnly=" + F(Call(tri, "IsOutdoorPure",
                true, true, 1, 1)) +
            " overlap=" + F(Call(tri, "IsOutdoorPure",
                true, true, 2, 1)) +
            " indoorOnly=" + F(Call(tri, "IsOutdoorPure",
                true, true, 1, 0)) +
            " noSeg=" + F(Call(tri, "IsOutdoorPure",
                true, true, 0, 0)) +
            " outsideBounds=" + F(Call(tri, "IsOutdoorPure",
                true, false, 1, 1)) +
            " noTerrain=" + F(Call(tri, "IsOutdoorPure",
                false, false, 1, 1)) +
            " scalarOut=" + F(Call(tri, "OutdoorScalar", true)) +
            " scalarIn=" + F(Call(tri, "OutdoorScalar", false)));

        // Ship delivered speeds: trichord DesiredMoveMag
        // composed with outdoor scalar, slide force 27.
        // Cases: cruise 1/2/3 axis, boost 1-axis (boost
        // speed 1.6, no punch), trichord boost.
        object[][] cases = new object[][] {
            new object[] { "cruise1", 0f, 0f, 1f, false },
            new object[] { "cruise2", 1f, 0f, 1f, false },
            new object[] { "cruise3", 1f, 1f, 1f, false },
            new object[] { "boost1", 0f, 0f, 1f, true },
            new object[] { "boost3", 1f, 1f, 1f, true },
            new object[] { "slide1", 1f, 0f, 0f, false },
            new object[] { "back1", 0f, 0f, -1f, false },
            new object[] { "half", 0.5f, 0f, 0.5f, false },
        };
        foreach (object[] c in cases)
        {
            float mag = Fn(Call(tri, "DesiredMoveMag",
                (float)c[1], (float)c[2], (float)c[3],
                (bool)c[4], 1.6f));
            Console.WriteLine("SHIP name=" + c[0] +
                " mag=" + F(mag) +
                " indoor=" + F(Call(tri, "ShipTerminalSpeed",
                    mag, 27f, false)) +
                " outdoor=" + F(Call(tri, "ShipTerminalSpeed",
                    mag, 27f, true)));
        }
        // Indoor unchanged control: thrust scale single
        // axis cruise/boost is 1.0 (trichord preserved).
        Console.WriteLine("INDOOR cruiseScale=" + F(Call(tri,
                "ThrustScale", 0f, 0f, 1f, false, 1.6f, 1)) +
            " boostScale=" + F(Call(tri, "ThrustScale",
                0f, 0f, 1f, true, 1.6f, 1)));

        // GuideBot delivered table: mode 0 lead, 1
        // follow, 2 wander; player distance sweep.
        foreach (int mode in new int[] { 0, 1, 2 })
        {
            foreach (float d in new float[] {
                         0f, 2f, 5f, 10f, 20f, 40f })
            {
                Console.WriteLine("GB mode=" + mode +
                    " dist=" + F(d) +
                    " stock=" + F(Call(gb, "StockTerminal",
                        mode == 1, d)) +
                    " desired=" + F(Call(gb,
                        "DesiredTerminal", mode, d)) +
                    " delivered=" + F(Call(gb,
                        "DeliveredTerminal", mode, d)) +
                    " corrective=" + F(Call(gb,
                        "CorrectiveAccel", mode, d)));
            }
        }
        // Terminal-approach sims: v' = accel - drag*v,
        // dt 1/60, 5 s, from rest. Lead behind player
        // (dist 40) stock vs delivered; follow far.
        foreach (object[] c in new object[][] {
                     new object[] { "leadBehind", 0, 40f },
                     new object[] { "leadClose", 0, 0f },
                     new object[] { "followFar", 1, 40f },
                     new object[] { "followNear", 1, 5f } })
        {
            int mode = (int)c[1];
            float d = (float)c[2];
            float stockAccel = Fn(Call(gb, "StockTerminal",
                mode == 1, d)) * 1.5f;
            float delAccel = stockAccel + Fn(Call(gb,
                "CorrectiveAccel", mode, d));
            float vStock = 0f, vDel = 0f, dt = 1f / 60f;
            for (int i = 0; i < 300; i++)
            {
                vStock += (stockAccel - 1.5f * vStock) * dt;
                vDel += (delAccel - 1.5f * vDel) * dt;
            }
            Console.WriteLine("GBSIM name=" + c[0] +
                " stockV=" + F(vStock) +
                " deliveredV=" + F(vDel));
        }
        // Drive matrix + energy refund arithmetic.
        Console.WriteLine("GBMISC driveD3=" + F(Call(gb,
                "ShouldDrive", true, true)) +
            " driveVanilla=" + F(Call(gb, "ShouldDrive",
                false, true)) +
            " driveBot=" + F(Call(gb, "ShouldDrive",
                true, false)) +
            " refund=" + F(Call(gb, "EnergyRefund",
                0.5f, 1f / 60f)) +
            " refundZero=" + F(Call(gb, "EnergyRefund",
                0f, 1f / 60f)));
        return 0;
    }
}
