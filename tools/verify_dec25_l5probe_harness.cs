using System;
using System.IO;
using System.Reflection;

// Dec 25 2026 L5 probe harness: drives shipped pure
// decisions by reflection. Bad control = Leap0 staged
// DLL (no probe) must FAIL the probe checks.
class V
{
    static int fails = 0;
    static void Check(bool ok, string name)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
        if (!ok) fails++;
    }
    static Assembly Resolve(object s, ResolveEventArgs e)
    {
        string n = new AssemblyName(e.Name).Name;
        string[] dirs = {
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14" };
        foreach (string d in dirs)
        {
            string p = Path.Combine(d, n + ".dll");
            if (File.Exists(p)) return Assembly.LoadFrom(p);
        }
        return null;
    }
    static object Call(Type t, string name, params object[] args)
    {
        MethodInfo m = t.GetMethod(name,
            BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic);
        if (m == null) return null;
        return m.Invoke(null, args);
    }
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Assembly.LoadFrom(@"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed\Assembly-CSharp.dll");
        Assembly gm = Assembly.LoadFrom(args[0]);
        Type t = gm.GetType("GameMod.ScriptState");
        Check(t != null, "ScriptState type present");
        if (t == null) { Console.WriteLine("FAILS " + fails); return 1; }
        object r;
        r = Call(t, "ProbeEnabledDecision", true, null);
        Check(r is bool && (bool)r, "probe arg -d3probe enables");
        r = Call(t, "ProbeEnabledDecision", false, "1");
        Check(r is bool && (bool)r, "probe env D3PROBE=1 enables");
        r = Call(t, "ProbeEnabledDecision", false, "true");
        Check(r is bool && (bool)r, "probe env D3PROBE=true enables");
        r = Call(t, "ProbeEnabledDecision", false, null);
        Check(r is bool && !(bool)r, "probe off by default");
        r = Call(t, "ProbeEnabledDecision", false, "0");
        Check(r is bool && !(bool)r, "probe env 0 stays off");
        r = Call(t, "D3ProbeEnabled");
        Check(r is bool, "D3ProbeEnabled callable");
        // Control: round-2 objective decisions unchanged.
        r = Call(t, "ObjectiveIsStuck", 0.5f, 5f, 50f);
        Check(r is bool && (bool)r, "control ObjectiveIsStuck wedged");
        r = Call(t, "ObjectiveIsStuck", 0.5f, 5f, 3f);
        Check(r is bool && !(bool)r, "control ObjectiveIsStuck near dest blind (known)");
        r = Call(t, "ObjectiveDamageDue", true, true, 10f, 5f);
        Check(r is bool && (bool)r, "control ObjectiveDamageDue");
        Console.WriteLine("L5PROBE HARNESS FAILS " + fails);
        return fails == 0 ? 0 : 1;
    }
}
