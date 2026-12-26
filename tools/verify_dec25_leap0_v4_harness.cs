using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

// Dec 25 Leap 0 V4: Harmony/lifecycle ordering audit by
// reflection on the shipped GameMod.dll (audit section 5.3
// V4). FAIL = a HarmonyPatch target that does not resolve
// on the real Assembly-CSharp type. WARN (named, counted,
// not fatal tonight) = a lifecycle stacked patch
// (GameplayManager.StartLevel /
// UserLevelLoader.PostLoadCleanup) with no explicit
// HarmonyPriority and no HarmonyBefore/After -- its order
// is reflection-enumeration luck. The one documented
// exception is GuidebotSteering.StartLevelPatch (default
// 400 by design, LevelLifecycle.cs header). Prints the
// full stacked-method priority contract list.
class V
{
    static Assembly Resolve(object s, ResolveEventArgs e)
    {
        string n = new AssemblyName(e.Name).Name;
        string[] dirs = {
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14",
            @"D:\dec25-leap0-olmod-wt\GameMod",
            @"D:\dec25-leap0-staged" };
        foreach (string d in dirs)
        {
            string p = Path.Combine(d, n + ".dll");
            if (File.Exists(p)) return Assembly.LoadFrom(p);
        }
        return null;
    }
    class Patch
    {
        public string Cls, Target, Method, Kinds;
        public int? Prio;
        public bool Ordered;
    }
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Assembly.LoadFrom(
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed\Assembly-CSharp.dll");
        Assembly gm = Assembly.LoadFrom(args[0]);
        var patches = new List<Patch>();
        int fails = 0, warns = 0;
        foreach (Type t in gm.GetTypes())
        {
            int? prio = null;
            bool ordered = false;
            string target = null, method = null;
            foreach (CustomAttributeData a in
                     t.GetCustomAttributesData())
            {
                if (a.AttributeType.Name == "HarmonyPriority" &&
                    a.ConstructorArguments.Count >= 1)
                {
                    prio = Convert.ToInt32(
                        a.ConstructorArguments[0].Value);
                    ordered = true;
                }
                if (a.AttributeType.Name == "HarmonyBefore" ||
                    a.AttributeType.Name == "HarmonyAfter")
                    ordered = true;
                if (a.AttributeType.Name != "HarmonyPatch" ||
                    a.ConstructorArguments.Count < 2)
                    continue;
                Type tt = a.ConstructorArguments[0].Value as Type;
                string mm = a.ConstructorArguments[1].Value
                    as string;
                if (tt == null || mm == null) continue;
                if (a.ConstructorArguments.Count >= 3)
                {
                    string mt = a.ConstructorArguments[2]
                        .Value.ToString();
                    if (mt == "Getter" || mt == "1")
                        mm = "get_" + mm;
                    else if (mt == "Setter" || mt == "2")
                        mm = "set_" + mm;
                    else if (mt == "Constructor" || mt == "3")
                        mm = ".ctor";
                }
                target = tt.FullName;
                method = mm;
                bool ok = false;
                for (Type c = tt; c != null && !ok; c = c.BaseType)
                    ok = c.GetMethods(
                        BindingFlags.Public |
                        BindingFlags.NonPublic |
                        BindingFlags.Instance |
                        BindingFlags.Static |
                        BindingFlags.DeclaredOnly)
                        .Any(m => m.Name == mm) ||
                        c.GetConstructors(
                        BindingFlags.Public |
                        BindingFlags.NonPublic |
                        BindingFlags.Instance |
                        BindingFlags.Static)
                        .Any(m => m.Name == mm);
                if (!ok)
                {
                    fails++;
                    Console.WriteLine("UNRESOLVED " + t.FullName +
                        " -> " + target + "." + method);
                }
            }
            if (target == null) continue;
            var kinds = new List<string>();
            foreach (string k in new[] { "Prefix", "Postfix",
                     "Finalizer", "Transpiler" })
                if (t.GetMethods(BindingFlags.Public |
                        BindingFlags.NonPublic |
                        BindingFlags.Static |
                        BindingFlags.DeclaredOnly)
                    .Any(m => m.Name == k))
                    kinds.Add(k);
            patches.Add(new Patch {
                Cls = t.FullName, Target = target,
                Method = method, Prio = prio,
                Ordered = ordered,
                Kinds = string.Join("+", kinds.ToArray()) });
        }
        var groups = patches
            .GroupBy(p => p.Target + "." + p.Method)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key);
        int stacked = 0;
        foreach (var g in groups)
        {
            if (g.Count() < 2) continue;
            stacked++;
            Console.WriteLine("STACKED " + g.Key + " x" +
                g.Count());
            foreach (Patch p in g.OrderByDescending(
                         x => x.Prio ?? 400)
                         .ThenBy(x => x.Cls))
                Console.WriteLine("  prio " +
                    (p.Prio.HasValue
                        ? p.Prio.Value.ToString()
                        : "400*default") +
                    " " + p.Kinds + " " + p.Cls);
        }
        foreach (Patch p in patches)
        {
            bool lifecycle =
                p.Method == "StartLevel" ||
                p.Method == "PostLoadCleanup";
            bool documentedDefault =
                p.Cls.EndsWith("GuidebotSteering+StartLevelPatch");
            if (lifecycle && !p.Ordered && !documentedDefault)
            {
                warns++;
                Console.WriteLine("WARN lifecycle patch " +
                    "without explicit priority: " + p.Cls +
                    " -> " + p.Target + "." + p.Method);
            }
        }
        Console.WriteLine("V4 PATCH CLASSES " + patches.Count +
            " STACKED METHODS " + stacked +
            " FAILS " + fails + " WARNS " + warns);
        return fails == 0 ? 0 : 1;
    }
}
