using System;
using System.Globalization;
using System.IO;
using System.Reflection;

// Harness: Dec 22 2026 GuideBot BNode nav.
// Drives the exact built GameMod.dll pure core
// GuidebotBnodeNavCore over stdin/stdout line protocol so the
// Python verifier can run it inside a .sp collision sim at
// 50 Hz. Bad control = current live DLL dccbe5e8 (core absent):
// prints NOCORE and exits 1.
class Harness
{
    static Type core;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static float[] F(string[] p, int start, int count)
    {
        float[] a = new float[count];
        for (int i = 0; i < count; i++)
            a[i] = float.Parse(p[start + i], Inv);
        return a;
    }
    static int[] I(string[] p, int start, int count)
    {
        int[] a = new int[count];
        for (int i = 0; i < count; i++)
            a[i] = int.Parse(p[start + i], Inv);
        return a;
    }
    static bool[] B(string[] p, int start, int count)
    {
        bool[] a = new bool[count];
        for (int i = 0; i < count; i++)
            a[i] = p[start + i] == "1";
        return a;
    }
    static object Call(string name, params object[] args)
    {
        MethodInfo m = core.GetMethod(name,
            BindingFlags.Public | BindingFlags.Static);
        if (m == null)
            throw new Exception("missing core method " + name);
        return m.Invoke(null, args);
    }
    static string JoinF(float[] a)
    {
        string[] s = new string[a.Length];
        for (int i = 0; i < a.Length; i++)
            s[i] = a[i].ToString("R", Inv);
        return string.Join(" ", s);
    }

    static int Main(string[] args)
    {
        string dll = args.Length > 0 ? args[0] : "";
        string dir = Path.GetDirectoryName(Path.GetFullPath(dll));
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string p = Path.Combine(dir,
                new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(p) ? Assembly.LoadFrom(p) : null;
        };
        Assembly asm = Assembly.LoadFrom(dll);
        core = asm.GetType("GameMod.GuidebotBnodeNavCore");
        if (core == null)
        {
            Console.WriteLine("NOCORE GuidebotBnodeNavCore absent");
            return 1;
        }
        Console.WriteLine("READY");
        Console.Out.Flush();
        string line;
        while ((line = Console.ReadLine()) != null)
        {
            string[] p = line.Split(' ');
            try
            {
                if (p[0] == "QUIT") return 0;
                else if (p[0] == "PLAN")
                {
                    // PLAN n m bm bl direct
                    // then one line each: nodeXyz, rooms,
                    // edgeFrom, edgeTo, bot+target(6),
                    // entryClear, goalClear, blocked1, blocked2,
                    // bridgeFrom, bridgeTo, bridgeClear,
                    // blacklistFrom, blacklistTo
                    int n = int.Parse(p[1]);
                    int m = int.Parse(p[2]);
                    int bm = int.Parse(p[3]);
                    int bl = int.Parse(p[4]);
                    bool direct = p[5] == "1";
                    string[] l1 = Console.ReadLine().Split(' ');
                    string[] l2 = Console.ReadLine().Split(' ');
                    string[] l3 = Console.ReadLine().Split(' ');
                    string[] l4 = Console.ReadLine().Split(' ');
                    string[] l5 = Console.ReadLine().Split(' ');
                    string[] l6 = Console.ReadLine().Split(' ');
                    string[] l7 = Console.ReadLine().Split(' ');
                    string[] l8 = Console.ReadLine().Split(' ');
                    string[] l9 = Console.ReadLine().Split(' ');
                    string[] l10 = Console.ReadLine().Split(' ');
                    string[] l11 = Console.ReadLine().Split(' ');
                    string[] l12 = Console.ReadLine().Split(' ');
                    string[] l13 = Console.ReadLine().Split(' ');
                    string[] l14 = Console.ReadLine().Split(' ');
                    int[] route = (int[])Call("Plan",
                        F(l1, 0, n * 3), I(l2, 0, n),
                        I(l3, 0, m), I(l4, 0, m),
                        F(l5, 0, 3), F(l5, 3, 3), direct,
                        B(l6, 0, n), B(l7, 0, n),
                        B(l8, 0, m), B(l9, 0, m),
                        I(l10, 0, bm), I(l11, 0, bm), B(l12, 0, bm),
                        I(l13, 0, bl), I(l14, 0, bl));
                    if (route == null)
                        Console.WriteLine("NOROUTE");
                    else
                        Console.WriteLine("ROUTE " +
                            string.Join(" ", Array.ConvertAll(route,
                                delegate (int x) { return x.ToString(); })));
                }
                else if (p[0] == "AIM")
                {
                    // AIM pos3 vel3 wp3 speed throat stall
                    //     wallDist14 wallNormal42
                    float[] dest = (float[])Call("Aim",
                        F(p, 1, 3), F(p, 4, 3), F(p, 7, 3),
                        float.Parse(p[10], Inv), p[11] == "1",
                        F(p, 13, 14), F(p, 27, 42),
                        float.Parse(p[12], Inv));
                    Console.WriteLine("DEST " + JoinF(dest));
                }
                else if (p[0] == "ADVANCE")
                {
                    // ADVANCE count index pos3 routeXyz rooms
                    //         throat lookClear4
                    int count = int.Parse(p[1]);
                    int index = int.Parse(p[2]);
                    int o = 3;
                    float[] pos = F(p, o, 3); o += 3;
                    float[] route = F(p, o, count * 3); o += count * 3;
                    int[] rooms = I(p, o, count); o += count;
                    bool[] throat = B(p, o, count); o += count;
                    bool[] look = B(p, o, 4);
                    int ni = (int)Call("AdvanceIndex", pos, route,
                        rooms, throat, index, look);
                    Console.WriteLine("INDEX " + ni);
                }
                else if (p[0] == "REP")
                {
                    float[] rep = (float[])Call("SummedRepulsion",
                        F(p, 1, 14), F(p, 15, 42), 1.3f);
                    Console.WriteLine("REP " + JoinF(rep));
                }
                else if (p[0] == "STALL")
                {
                    int d = (int)Call("StallDecision",
                        float.Parse(p[1], Inv), int.Parse(p[2]));
                    Console.WriteLine("DECISION " + d);
                }
                else
                    Console.WriteLine("ERR unknown " + p[0]);
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERR " + ex.Message);
            }
            Console.Out.Flush();
        }
        return 0;
    }
}
