using System;
using System.Globalization;
using System.Reflection;
// Dec 26 2026 objective-speed harness: dumps pure
// D3Difficulty.ObjectivePathSpeed for raw speeds 8 (Squid
// max_vel 40 x 0.20) and 6 (second type, max_vel 30 x
// 0.20) per tier 0..5, plus ScriptState.ObjectiveSpeedMps
// fallback behaviour. Missing methods print MISSING so
// the bad-control (live e6043655) fails assertions, not
// the harness. ASCII only.
class Harness
{
    static string F(object o)
    {
        return Convert.ToDouble(o).ToString("R",
            CultureInfo.InvariantCulture);
    }
    static MethodInfo M(Type t, string n, Type[] sig)
    {
        return t == null ? null : t.GetMethod(n,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static, null, sig, null);
    }
    static int Main(string[] args)
    {
        Assembly a = Assembly.LoadFrom(args[0]);
        Type diff = a.GetType("GameMod.D3Difficulty");
        Type ss = a.GetType("GameMod.ScriptState");
        MethodInfo ops = M(diff, "ObjectivePathSpeed",
            new Type[] { typeof(float), typeof(int) });
        MethodInfo osm = M(ss, "ObjectiveSpeedMps",
            new Type[] { typeof(float) });
        Console.WriteLine("HAS ObjectivePathSpeed=" +
            (ops != null) + " ObjectiveSpeedMpsFloat=" +
            (osm != null));
        for (int d = 0; d <= 5; d++)
        {
            Console.Write("TIER " + d);
            if (ops != null)
            {
                Console.Write(" Squid8=" + F(ops.Invoke(null,
                    new object[] { 8f, d })));
                Console.Write(" Type6=" + F(ops.Invoke(null,
                    new object[] { 6f, d })));
                Console.Write(" Zero=" + F(ops.Invoke(null,
                    new object[] { 0f, d })));
            }
            else Console.Write(" Squid8=MISSING Type6=MISSING Zero=MISSING");
            Console.WriteLine();
        }
        if (osm != null)
        {
            Console.WriteLine("FALLBACK net5.6=" + F(osm.Invoke(null,
                new object[] { 5.6f })) + " net0=" + F(osm.Invoke(null,
                new object[] { 0f })) + " netNeg=" + F(osm.Invoke(null,
                new object[] { -1f })));
        }
        else Console.WriteLine("FALLBACK MISSING");
        return 0;
    }
}
