// Dec 28 tubefps cycle harness: automap centre +
// stale-copy guard pure decisions + consumer strings.
// Bad control: live Wave1 FE81AA1B (expect FAILS > 0).
using System;
using System.IO;
using System.Reflection;
using System.Text;

class Harness
{
    static int fails;
    static void Check(string name, bool ok, object detail)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name +
            " " + detail);
        if (!ok) fails++;
    }
    static object Call(Assembly a, string type,
        string method, params object[] args)
    {
        Type t = a.GetType(type);
        if (t == null) return null;
        MethodInfo m = t.GetMethod(method,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static);
        if (m == null) return null;
        try { return m.Invoke(null, args); }
        catch (Exception ex)
        {
            Console.WriteLine("CALLFAIL " + type + "." +
                method + " " + ex.InnerException);
            return null;
        }
    }
    static bool IsTrue(object v) { return v is bool && (bool)v; }
    static bool IsFalse(object v) { return v is bool && !(bool)v; }

    static void Main(string[] args)
    {
        string path = args[0];
        Assembly a = Assembly.LoadFrom(path);
        // Stale-copy decision: differing hashes = stale.
        Check("stale.diff", IsTrue(Call(a, "GameMod.D3Sidecar",
            "IsStaleCopy", "0933702D", "24AF8C1A")), "L6 pair");
        Check("stale.same", IsFalse(Call(a, "GameMod.D3Sidecar",
            "IsStaleCopy", "0933702D", "0933702d")), "case");
        Check("stale.null", IsFalse(Call(a, "GameMod.D3Sidecar",
            "IsStaleCopy", "0933702D", null)), "null");
        Check("stale.empty", IsFalse(Call(a, "GameMod.D3Sidecar",
            "IsStaleCopy", "", "24AF8C1A")), "empty");
        // Automap centre usability.
        Check("center.ok", IsTrue(Call(a,
            "GameMod.AutomapExplored", "IsUsableCenter",
            1f, 2f, 3f)), "finite");
        Check("center.nan", IsFalse(Call(a,
            "GameMod.AutomapExplored", "IsUsableCenter",
            float.NaN, 0f, 0f)), "nan");
        Check("center.inf", IsFalse(Call(a,
            "GameMod.AutomapExplored", "IsUsableCenter",
            0f, float.PositiveInfinity, 0f)), "inf");
        // Wave1 decisions still present (no regression).
        Check("automap.shouldmark", IsTrue(Call(a,
            "GameMod.AutomapExplored", "ShouldMark",
            10f, false)), "10m");
        // Consumer strings in the binary (UTF-16LE).
        byte[] raw = File.ReadAllBytes(path);
        string text = Encoding.Unicode.GetString(raw);
        Check("str.stale", text.Contains("WARNING STALE COPY"),
            "guard log");
        Check("str.energy", text.Contains(", energy_centers "),
            "sidecar log count");
        Check("str.wind", text.Contains("room wind force active"),
            "wave1 wind kept");
        Check("str.no-inert", !text.Contains(
            "chunk centre field not found"),
            "inert warning gone");
        Console.WriteLine("FAILS: " + fails);
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}
