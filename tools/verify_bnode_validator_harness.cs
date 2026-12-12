// Reflection harness for tools/verify_bnode_validator_relaxation.py
// (Universal J-C2 bnode validator relaxation, Dec 11, 2026).
//
// Drives the SHIPPED GuidebotBnodes.ParseBnodes(text, level) in the
// given GameMod.dll over a list of bnodes JSON files (live file +
// verifier-generated mutations). One process per DLL, so the live
// DLL serves as the failing control and the staged DLL as the fix.
//
// Args: <GameMod.dll> <name1> <path1> [<name2> <path2> ...]
// Prints one RESULT line per file:
//   RESULT <name> ACCEPT nodes=N edges=E chains=C handoffs=H checksum=XXXXXXXX
//   RESULT <name> REJECT
//   RESULT <name> EXCEPTION <type>
// The checksum is FNV-1a over sorted node keys+positions, chain
// names+costs+node keys, and handoff name/indoor/outdoor keys, so
// "live file loads identically" is a byte-level graph comparison,
// not just equal counts.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

public static class VerifyBnodeValidatorHarness
{
    private const string Managed =
        @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed";
    private static string s_dllDir;

    private static Assembly Resolve(object sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name + ".dll";
        foreach (string dir in new string[]
                 {
                     s_dllDir,
                     @"D:\jc2-bnode-validator-wt\GameMod",
                     @"C:\Users\admin\olmod\GameMod",
                     Managed,
                 })
        {
            if (string.IsNullOrEmpty(dir))
                continue;
            string path = Path.Combine(dir, name);
            if (File.Exists(path))
            {
                try { return Assembly.LoadFrom(path); } catch { }
            }
        }
        return null;
    }

    private static object Field(object obj, string name)
    {
        return obj.GetType().GetField(name,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance).GetValue(obj);
    }

    private static string Fmt(object v)
    {
        return Convert.ToSingle(v).ToString("R", CultureInfo.InvariantCulture);
    }

    private static string Checksum(object graph)
    {
        var sb = new StringBuilder();
        IDictionary nodes = (IDictionary)Field(graph, "Nodes");
        var nodeKeys = new List<string>();
        foreach (object k in nodes.Keys) nodeKeys.Add((string)k);
        nodeKeys.Sort();
        foreach (string k in nodeKeys)
        {
            object p = nodes[k];
            sb.Append(k).Append('=')
              .Append(Fmt(Field(p, "x"))).Append(',')
              .Append(Fmt(Field(p, "y"))).Append(',')
              .Append(Fmt(Field(p, "z"))).Append(';');
        }
        IDictionary edges = (IDictionary)Field(graph, "Edges");
        var edgeKeys = new List<string>();
        foreach (object k in edges.Keys) edgeKeys.Add((string)k);
        edgeKeys.Sort();
        foreach (string k in edgeKeys)
        {
            sb.Append(k).Append('>');
            foreach (object e in (IEnumerable)edges[k])
                sb.Append(Field(e, "To")).Append(':')
                  .Append(Field(e, "Cost")).Append(',');
            sb.Append(';');
        }
        IDictionary chainKeys = (IDictionary)Field(graph, "ChainNodeKeys");
        IDictionary chainCosts = (IDictionary)Field(graph, "ChainCosts");
        var chainNames = new List<string>();
        foreach (object k in chainKeys.Keys) chainNames.Add((string)k);
        chainNames.Sort();
        foreach (string k in chainNames)
        {
            sb.Append("chain:").Append(k).Append(':')
              .Append(chainCosts[k]).Append(':');
            foreach (object n in (IEnumerable)chainKeys[k])
                sb.Append(n).Append(',');
            sb.Append(';');
        }
        foreach (object h in (IEnumerable)Field(graph, "Handoffs"))
            sb.Append("handoff:").Append(Field(h, "Name")).Append(':')
              .Append(Field(h, "IndoorKey")).Append(':')
              .Append(Field(h, "OutdoorKey")).Append(';');
        uint hash = 2166136261u;
        foreach (char c in sb.ToString())
        {
            hash ^= c;
            hash *= 16777619u;
        }
        return hash.ToString("x8");
    }

    public static int Main(string[] args)
    {
        s_dllDir = Path.GetDirectoryName(Path.GetFullPath(args[0]));
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Assembly asm = Assembly.LoadFrom(args[0]);
        Type t = asm.GetType("GameMod.GuidebotBnodes");
        Console.WriteLine("TYPE GuidebotBnodes " + (t != null));
        if (t == null)
            return 2;
        MethodInfo parse = t.GetMethod("ParseBnodes",
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static);
        Console.WriteLine("METHOD ParseBnodes " + (parse != null));
        if (parse == null)
            return 3;
        for (int i = 1; i + 1 < args.Length; i += 2)
        {
            string name = args[i];
            string text = File.ReadAllText(args[i + 1]);
            try
            {
                object graph = parse.Invoke(null,
                    new object[] { text, "d3_sp_level01" });
                if (graph == null)
                {
                    Console.WriteLine("RESULT " + name + " REJECT");
                }
                else
                {
                    Console.WriteLine("RESULT " + name + " ACCEPT" +
                        " nodes=" + Field(graph, "TotalNodes") +
                        " edges=" + Field(graph, "TotalEdges") +
                        " chains=" + ((IDictionary)Field(graph, "Chains")).Count +
                        " handoffs=" + ((ICollection)Field(graph, "Handoffs")).Count +
                        " checksum=" + Checksum(graph));
                }
            }
            catch (TargetInvocationException ex)
            {
                Exception inner = ex.InnerException ?? ex;
                // Every ParseBnodes reject path calls Debug.Log
                // (verifier asserts this statically) before
                // returning null. Debug.Log is a Unity internal
                // call: in-game it writes the reason to the log;
                // in this harness it throws SecurityException.
                // That exception therefore means "rejected with a
                // logged reason", distinct from a parse exception.
                if (inner is System.Security.SecurityException)
                    Console.WriteLine("RESULT " + name +
                        " REJECT log-threw-outside-unity");
                else
                    Console.WriteLine("RESULT " + name + " EXCEPTION " +
                        inner.GetType().Name);
            }
        }
        return 0;
    }
}
