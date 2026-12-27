// Dec 26 2026 engine-fix slice4 harness: drives pure
// turn/audio decisions in a GameMod.dll by reflection.
// Bad controls (slice3 9DF831ED, live 2E7239C8) lack
// D3BotTurn/D3AudioFalloff and print MISSING lines the
// verifier counts as failures. ASCII only.
using System;
using System.Globalization;
using System.Reflection;

internal static class Slice4Harness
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
        Type turn = T("D3BotTurn");
        Type audio = T("D3AudioFalloff");
        Type econ = T("D3Economy");
        Type diff = T("D3Difficulty");
        if (turn == null) Console.WriteLine("MISSING D3BotTurn");
        if (audio == null)
            Console.WriteLine("MISSING D3AudioFalloff");
        // Prior slices preserved (slice3 economy/accuracy).
        Console.WriteLine("PRIOR econ=" + (econ != null) +
            " spread=" + F(Call(diff,
                "FiringSpreadHalfConeDeg", 0f, false, 0)) +
            " lead=" + F(Call(diff, "LeadFieldScale",
                0.72f, false, 1)));

        // Rates: squid 13000, median-mobile 16500,
        // stinger 18000, boss 36000, jugg 800, turret 0;
        // walker scrubber 14000 movement 3.
        foreach (float raw in new float[] {
                     800f, 13000f, 16500f, 18000f,
                     36000f, 0f })
        {
            string line = "RATE raw=" + F(raw);
            for (int d = 0; d <= 5; d++)
                line += " d" + d + "=" + F(Call(turn,
                    "TurnRateDegPerSec", raw,
                    (int?)1, d));
            Console.WriteLine(line);
        }
        Console.WriteLine("WALKER raw=14000" +
            " d0=" + F(Call(turn, "TurnRateDegPerSec",
                14000f, (int?)3, 0)) +
            " d4=" + F(Call(turn, "TurnRateDegPerSec",
                14000f, (int?)3, 4)) +
            " flyerD0=" + F(Call(turn,
                "TurnRateDegPerSec", 14000f, (int?)1, 0)));

        // Constant-rate sim: 90 deg goal, median rate
        // Hotshot, dt 1/60; angle remaining + delivered
        // angular velocity per step (must stay = rate
        // until deadband, never decay).
        {
            float rate = Fn(Call(turn,
                "TurnRateDegPerSec", 16500f, (int?)1, 2));
            float angle = 90f, dt = 1f / 60f, t = 0f;
            float minVel = 1e9f, maxVel = 0f;
            int steps = 0;
            while (angle > 1f && steps < 10000)
            {
                float step = Fn(Call(turn, "StepDeg",
                    angle, rate, dt, 1f));
                if (step <= 0f) break;
                float vel = step / dt;
                if (angle - step > 1f)
                {
                    if (vel < minVel) minVel = vel;
                    if (vel > maxVel) maxVel = vel;
                }
                angle -= step; t += dt; steps++;
            }
            Console.WriteLine("SIM name=turn90" +
                " rate=" + F(rate) + " time=" + F(t) +
                " angleLeft=" + F(angle) +
                " minVel=" + F(minVel) +
                " maxVel=" + F(maxVel) +
                " lag=" + F(Call(turn, "AimLagSeconds",
                    90f, rate, 1f)));
        }
        // Deadband + snap + stock oracle.
        Console.WriteLine("STEP inDeadband=" + F(Call(turn,
                "StepDeg", 0.9f, 90.6f, 1f / 60f, 1f)) +
            " bigDeadband=" + F(Call(turn, "StepDeg",
                4.9f, 90.6f, 1f / 60f,
                Fn(Call(turn, "DeadbandDeg", 40f)))) +
            " snap=" + F(Call(turn, "StepDeg",
                1.2f, 90.6f, 1f / 60f, 1f)) +
            " stock10=" + F(Call(turn, "StockStepDeg",
                10f, 3f, 1f / 60f)) +
            " stock90=" + F(Call(turn, "StockStepDeg",
                90f, 3f, 1f / 60f)) +
            " stock1=" + F(Call(turn, "StockStepDeg",
                1f, 3f, 1f / 60f)));
        // Stock settle sim (bad-control shape): time
        // 90 -> 1 deg at aim_str 3, dt 1/60.
        {
            float angle = 90f, dt = 1f / 60f, t = 0f;
            int steps = 0;
            while (angle > 1f && steps < 100000)
            {
                float step = Fn(Call(turn, "StockStepDeg",
                    angle, 3f, dt));
                if (step <= 0f) break;
                angle -= step; t += dt; steps++;
            }
            Console.WriteLine("SIM name=stock90" +
                " time=" + F(t) +
                " angleLeft=" + F(angle));
        }
        // Drive decision matrix.
        Console.WriteLine("DRIVE d3=" + F(Call(turn,
                "ShouldDrive", true, true, false, 90f)) +
            " turret=" + F(Call(turn, "ShouldDrive",
                true, true, false, 0f)) +
            " guide=" + F(Call(turn, "ShouldDrive",
                true, true, true, 90f)) +
            " vanilla=" + F(Call(turn, "ShouldDrive",
                false, true, false, 90f)) +
            " unlatched=" + F(Call(turn, "ShouldDrive",
                true, false, false, 90f)));

        // Audio gains: census page min2/max51.2 and
        // median page min2/max51.2, door-ish min0.4/
        // max30, explode min30/max60.
        foreach (float[] page in new float[][] {
                     new float[] { 2f, 51.2f },
                     new float[] { 0.4f, 30f },
                     new float[] { 30f, 60f },
                     new float[] { 0f, 150f } })
        {
            foreach (float dist in new float[] {
                         0f, 1f, 2f, 5f, 10f, 25f,
                         40f, 51.2f, 60f, 100f, 150f })
            {
                Console.WriteLine("GAIN min=" +
                    F(page[0]) + " max=" + F(page[1]) +
                    " dist=" + F(dist) +
                    " linear=" + F(Call(audio,
                        "LinearGain", dist, page[0],
                        page[1])) +
                    " log=" + F(Call(audio, "LogGain",
                        dist, page[0], page[1])));
            }
        }
        Console.WriteLine("AUDIOMISC minExact=" +
            F(Call(audio, "SourceMinDistM", 0.4f, 30f)) +
            " minCap=" + F(Call(audio,
                "SourceMinDistM", 80f, 51.2f)) +
            " swapPos=" + F(Call(audio, "ShouldSwap",
                1f, true)) +
            " swap2d=" + F(Call(audio, "ShouldSwap",
                0f, true)) +
            " swapNoPage=" + F(Call(audio, "ShouldSwap",
                1f, false)));
        return 0;
    }
}
