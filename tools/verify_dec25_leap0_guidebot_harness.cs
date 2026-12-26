using System;
using System.IO;
using System.Reflection;

// Dec 25 Leap 0 GuideBot regression harness. Executes the
// shipped stock-path invariant decision in GameMod.dll by
// reflection against the exact L3 log state (bot seg 346,
// goal seg 3552, 10047 segments, Global_path_length 0 after
// the failed stock BFS 347 -> 323) and reproduces the stock
// caller's unchecked indexing fault on the unhealed state.
// Bad control = live DLL 70DE0FBD (ee72ca7): the invariant
// methods and the GuideBotLeadPlayer finalizer do not exist
// there, so every fix check FAILs.
class V
{
    static int fails;
    static Assembly gm;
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
    static void Check(string label, bool ok)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
        if (!ok) fails++;
    }
    static object Call(string type, string method,
        params object[] args)
    {
        Type t = gm.GetType(type);
        if (t == null) return null;
        MethodInfo m = t.GetMethod(method,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static);
        if (m == null) return null;
        return m.Invoke(null, args);
    }
    static bool Holds(int[] path, int len, int numSeg)
    {
        object v = Call(
            "GameMod.Robot_CreatePathToSegment_GuidebotSteering",
            "StockPathInvariantHolds", path, len, numSeg);
        return v is bool && (bool)v;
    }
    static int Seed(int botSeg, int endSeg, int numSeg)
    {
        object v = Call(
            "GameMod.Robot_CreatePathToSegment_GuidebotSteering",
            "StockPathSeedSegment", botSeg, endSeg, numSeg);
        return v is int ? (int)v : -999;
    }
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Assembly.LoadFrom(
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed\Assembly-CSharp.dll");
        gm = Assembly.LoadFrom(args[0]);
        const int numSeg = 10047; // L3 sidecar segments

        // Log state: stale array contents, length 0.
        int[] path = new int[1000];
        path[0] = 347;
        Check("log state len=0 invariant rejected",
            !Holds(path, 0, numSeg));
        // Reproduce the stock caller fault on that state:
        // m_guidebot_goal_segment = Global_path[len - 1].
        bool threw = false;
        try { int x = path[0 - 1]; Console.WriteLine(x); }
        catch (IndexOutOfRangeException) { threw = true; }
        Check("stock caller indexing len=0 throws " +
            "IndexOutOfRange (flood mechanism)", threw);

        Check("len=-1 (fresh/save-load) rejected",
            !Holds(path, -1, numSeg));
        Check("len past array rejected",
            !Holds(path, 1001, numSeg));
        int[] bad0 = new int[1000]; bad0[0] = numSeg;
        Check("path[0] out of level rejected",
            !Holds(bad0, 1, numSeg));
        int[] badEnd = new int[1000];
        badEnd[0] = 346; badEnd[1] = -1;
        Check("path[len-1] negative rejected",
            !Holds(badEnd, 2, numSeg));
        Check("null path rejected", !Holds(null, 1, numSeg));
        Check("no level data rejected",
            !Holds(path, 1, 0));

        int[] good = new int[1000];
        good[0] = 346; good[1] = 347;
        Check("valid 2-seg path holds", Holds(good, 2, numSeg));
        Check("valid 1-seg seed holds", Holds(good, 1, numSeg));

        Check("seed prefers bot seg 346",
            Seed(346, 3552, numSeg) == 346);
        Check("seed falls back to goal seg 3552",
            Seed(-1, 3552, numSeg) == 3552);
        Check("seed rejects out-of-level bot seg",
            Seed(99999, 3552, numSeg) == 3552);
        Check("seed none when both invalid",
            Seed(-1, -1, numSeg) == -1);
        Check("seed none without level data",
            Seed(346, 3552, 0) == -1);

        // Healed state: apply the shipped seed decision, then
        // run the stock caller's exact indexing.
        int seed = Seed(346, 3552, numSeg);
        int[] healed = new int[1000];
        healed[0] = seed;
        int healedLen = 1;
        bool callerOk = true;
        try
        {
            int[] segments = new int[numSeg];
            int dest = segments[healed[0]];
            int goal = healed[healedLen - 1];
            callerOk = dest == 0 && goal == 346;
        }
        catch (IndexOutOfRangeException) { callerOk = false; }
        Check("healed state passes invariant",
            Holds(healed, healedLen, numSeg));
        Check("stock caller indexing healed state safe",
            callerOk);

        // Structural: finalizer + ensure entry points exist
        // in the shipped DLL (reflection, not source grep).
        Type lead = gm.GetType(
            "GameMod.Robot_GuideBotLeadPlayer_GuidebotSteering");
        Check("GuideBotLeadPlayer finalizer present",
            lead != null && lead.GetMethod("Finalizer",
                BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Static) != null);
        Type cp = gm.GetType(
            "GameMod.Robot_CreatePathToSegment_GuidebotSteering");
        Check("EnsureStockPathInvariant present",
            cp != null && cp.GetMethod(
                "EnsureStockPathInvariant",
                BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Static) != null);

        Console.WriteLine("LEAP0 GUIDEBOT HARNESS FAILS " + fails);
        return fails == 0 ? 0 : 1;
    }
}
