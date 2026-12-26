using System;
using System.Globalization;
using System.Reflection;

// Reflection harness for verify_dec26_trichord.py.
// Loads a GameMod.dll by path and prints pure-function
// results; missing types print MISSING (bad control).
internal static class Harness
{
    private static string F(object v)
    {
        return Convert.ToDouble(v).ToString("R",
            CultureInfo.InvariantCulture);
    }

    private static object Call(Type t, string name,
        params object[] args)
    {
        MethodInfo m = t.GetMethod(name,
            BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic);
        if (m == null)
            throw new MissingMethodException(t.FullName,
                name);
        return m.Invoke(null, args);
    }

    private static void Case(Type tri, string label,
        float x, float y, float z, bool boosting,
        float boostSpeed, int opt)
    {
        object stock = Call(tri, "StockMoveMag", x, y, z,
            boosting, boostSpeed, opt);
        object desired = Call(tri, "DesiredMoveMag", x, y,
            z, boosting, boostSpeed);
        object scale = Call(tri, "ThrustScale", x, y, z,
            boosting, boostSpeed, opt);
        object stockV = Call(tri, "TerminalSpeed", stock,
            27f);
        object desiredV = Call(tri, "TerminalSpeed",
            desired, 27f);
        Console.WriteLine("CASE " + label +
            " stockMag=" + F(stock) +
            " desiredMag=" + F(desired) +
            " scale=" + F(scale) +
            " stockV=" + F(stockV) +
            " desiredV=" + F(desiredV));
    }

    public static int Main(string[] args)
    {
        Assembly asm = Assembly.LoadFrom(args[0]);
        Type tri = asm.GetType("GameMod.D3Trichord");
        Type music = asm.GetType("GameMod.D3Music");
        Type guard = asm.GetType(
            "GameMod.D3OutsideWorldGuard");
        Console.WriteLine("TYPE D3Trichord=" +
            (tri != null) + " D3Music=" + (music != null) +
            " D3OutsideWorldGuard=" + (guard != null));
        if (tri == null)
        {
            Console.WriteLine("MISSING D3Trichord");
            return 2;
        }
        // Cruise axis combos, trichord setting 1.
        Case(tri, "cruise1fwd", 0f, 0f, 1f, false, 1.6f, 1);
        Case(tri, "cruise1slide", 1f, 0f, 0f, false, 1.6f, 1);
        Case(tri, "cruise1rev", 0f, 0f, -1f, false, 1.6f, 1);
        Case(tri, "cruise2fwdslide", 1f, 0f, 1f, false, 1.6f, 1);
        Case(tri, "cruise2slides", 1f, 1f, 0f, false, 1.6f, 1);
        Case(tri, "cruise3", 1f, 1f, 1f, false, 1.6f, 1);
        Case(tri, "cruise3neg", -1f, -1f, -1f, false, 1.6f, 1);
        Case(tri, "cruisePartial", 0.5f, 0.5f, 0.5f, false, 1.6f, 1);
        Case(tri, "cruiseNone", 0f, 0f, 0f, false, 1.6f, 1);
        // Setting 3 (Jason trichord setting class): single
        // cruise normalized to kept 14.2, diagonal sqrt3.
        Case(tri, "cruise1fwdTc3", 0f, 0f, 1f, false, 1.6f, 3);
        Case(tri, "cruise3Tc3", 1f, 1f, 1f, false, 1.6f, 3);
        Case(tri, "cruise3Tc2", 1f, 1f, 1f, false, 1.6f, 2);
        // Boost combos.
        Case(tri, "boost1", 0f, 0f, 1f, true, 1.6f, 1);
        Case(tri, "boost2", 1f, 0f, 1f, true, 1.6f, 1);
        Case(tri, "boost3", 1f, 1f, 1f, true, 1.6f, 1);
        Case(tri, "boost3upg", 1f, 1f, 1f, true, 1.75f, 1);
        if (music != null)
        {
            foreach (int pct in new int[] { 0, 5, 23, 70, 100, 140 })
            {
                try
                {
                    object v = Call(music,
                        "MusicVolumeFromPercent", pct);
                    Console.WriteLine("VOLUME pct=" + pct +
                        " v=" + F(v));
                }
                catch (Exception ex)
                {
                    Console.WriteLine("VOLUME pct=" + pct +
                        " MISSING " + ex.GetType().Name);
                }
            }
            FieldInfo los = music.GetField("kLosMask",
                BindingFlags.Static | BindingFlags.Public |
                BindingFlags.NonPublic);
            Console.WriteLine("LOSMASK " +
                (los != null
                    ? los.GetValue(null).ToString()
                    : "MISSING"));
        }
        if (guard != null)
        {
            bool[][] rows = new bool[][]
            {
                new bool[] { true, false },
                new bool[] { true, true },
                new bool[] { false, false },
            };
            int[] segs = new int[] { -1, -1, -1 };
            for (int i = 0; i < rows.Length; i++)
            {
                object v = Call(guard, "ShouldIntercept",
                    rows[i][0], rows[i][1], segs[i]);
                Console.WriteLine("GUARD d3=" + rows[i][0] +
                    " believed=" + rows[i][1] +
                    " seg=" + segs[i] + " intercept=" + v);
            }
            object v2 = Call(guard, "ShouldIntercept",
                true, false, 12);
            Console.WriteLine("GUARD d3=True believed=False" +
                " seg=12 intercept=" + v2);
        }
        else
        {
            Console.WriteLine("MISSING D3OutsideWorldGuard");
        }
        return 0;
    }
}
