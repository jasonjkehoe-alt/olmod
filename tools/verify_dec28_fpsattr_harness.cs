// Dec 28 FPS attribution harness. Bad control: live
// 82CBBB8C (expect FAILS > 0).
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
    static void Main(string[] args)
    {
        Assembly a = Assembly.LoadFrom(args[0]);
        string T = "GameMod.D3FpsAttr";
        Check("toggle.0", (string)Call(a, T, "ToggleName", 0)
            == "all-on", "0");
        Check("toggle.1", (string)Call(a, T, "ToggleName", 1)
            == "log-suppress", "1");
        Check("toggle.4", (string)Call(a, T, "ToggleName", 4)
            == "all-on", "wrap");
        Check("toggle.neg", (string)Call(a, T, "ToggleName", -1)
            == "automap-marking-off", "neg");
        object v = Call(a, T, "LogSuppressed", 1);
        Check("logsupp", v is bool && (bool)v, "1");
        v = Call(a, T, "ConsumerTimingOff", 2);
        Check("consumoff", v is bool && (bool)v, "2");
        v = Call(a, T, "AutomapMarkingOff", 3);
        Check("automapoff", v is bool && (bool)v, "3");
        float[] sorted = new float[] { 1, 2, 3, 4, 100 };
        v = Call(a, T, "Percentile", sorted, 5, 0.99f);
        Check("p99", v is float && (float)v == 100f, v);
        v = Call(a, T, "Percentile", sorted, 5, 0.50f);
        Check("p50", v is float && (float)v == 3f, v);
        v = Call(a, T, "SharePct", 5.0, 20.0);
        Check("share", v is double &&
            Math.Abs((double)v - 25.0) < 0.001, v);
        v = Call(a, T, "SharePct", 5.0, 0.0);
        Check("share0", v is double && (double)v == 0, v);
        byte[] raw = File.ReadAllBytes(args[0]);
        string text = Encoding.Unicode.GetString(raw);
        Check("str.attr", text.Contains("[D3FpsAttr] level="),
            "summary");
        Check("str.toggle", text.Contains("A/B toggle"),
            "toggle log");
        Check("str.top", text.Contains("topConsumersMs:"),
            "top consumers");
        Check("str.stale", text.Contains("WARNING STALE COPY"),
            "tubefps kept");
        Console.WriteLine("FAILS: " + fails);
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}
