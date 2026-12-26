using System;
using System.IO;
using System.Reflection;

// Dec 25 2026 L5 fix harness: drives shipped pure
// decisions by reflection. Bad control = instrumented
// probe DLL 9BE98ED8 (unfixed) must FAIL fix checks;
// fixed candidate must PASS all. L6 Nomad second case
// is the synthetic infinite-edge detour/unreachable
// route below plus offline nav oracle in the report.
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
    static bool B(object r) { return r is bool && (bool)r; }
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Assembly.LoadFrom(@"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed\Assembly-CSharp.dll");
        Assembly gm = Assembly.LoadFrom(args[0]);
        Type t = gm.GetType("GameMod.ScriptState");
        Check(t != null, "ScriptState type present");
        if (t == null) { Console.WriteLine("FAILS " + fails); return 1; }
        // Displacement stuck: wedged 3.9m from dest fires.
        Check(B(Call(t, "ObjectiveIsStuck", 0.5f, 5f, 3.9f)),
            "stuck displacement close-dest fires (was blind)");
        Check(!B(Call(t, "ObjectiveIsStuck", 0.5f, 5f, 0.5f)),
            "stuck arrival destDist<=1 not stuck");
        Check(!B(Call(t, "ObjectiveIsStuck", 5f, 5f, 50f)),
            "stuck moving bot not stuck");
        // Passability infinite.
        object c;
        c = Call(t, "ObjectiveEdgeCost", 10f, true, false, false, false, false);
        Check(c is float && float.IsInfinity((float)c), "learned-blocked edge infinite");
        c = Call(t, "ObjectiveEdgeCost", 10f, false, true, false, false, false);
        Check(c is float && float.IsInfinity((float)c), "locked-door edge infinite");
        c = Call(t, "ObjectiveEdgeCost", 10f, false, false, true, false, false);
        Check(c is float && float.IsInfinity((float)c), "forcefield edge infinite");
        c = Call(t, "ObjectiveEdgeCost", 10f, false, false, false, true, false);
        Check(c is float && float.IsInfinity((float)c), "glass edge infinite");
        c = Call(t, "ObjectiveEdgeCost", 10f, false, false, false, false, true);
        Check(c is float && (float)c == 15f, "closed unlocked door passable +5");
        Check(!B(Call(t, "ObjectiveEdgePassable", false, true, false, false)),
            "locked door impassable");
        // Segment route: infinite edge detoured, all-infinite unreachable.
        int[][] adj = new int[][] {
            new int[]{1,2}, new int[]{0,3}, new int[]{0,3}, new int[]{1,2} };
        float[][] costs = new float[][] {
            new float[]{float.PositiveInfinity, 5f},
            new float[]{float.PositiveInfinity, 5f},
            new float[]{5f, 5f},
            new float[]{5f, 5f} };
        object route = Call(t, "ObjectiveSegmentRoute", adj, costs, 0, 3);
        int[] chain = route as int[];
        Check(chain != null && chain.Length == 3 && chain[1] == 2,
            "route detours infinite edge (L6 second-case shape)");
        float[][] blocked = new float[][] {
            new float[]{float.PositiveInfinity, float.PositiveInfinity},
            new float[]{float.PositiveInfinity, 5f},
            new float[]{float.PositiveInfinity, 5f},
            new float[]{5f, 5f} };
        Check(Call(t, "ObjectiveSegmentRoute", adj, blocked, 0, 3) == null,
            "all-blocked route unreachable null (hold, not drive-in)");
        // Waypoint plane advance.
        Check(B(Call(t, "ObjectiveWaypointReached", 6f, true)),
            "waypoint passed-plane reached at 6m");
        Check(!B(Call(t, "ObjectiveWaypointReached", 6f, false)),
            "waypoint 6m not reached");
        // Escape ladder reachable rungs.
        Check(Call(t, "ObjectiveEscapeLevel", 1) is int && (int)Call(t, "ObjectiveEscapeLevel", 1) == 1, "escape rung1 block+replan");
        Check(Call(t, "ObjectiveEscapeLevel", 2) is int && (int)Call(t, "ObjectiveEscapeLevel", 2) == 2, "escape rung2 retreat");
        Check(Call(t, "ObjectiveEscapeLevel", 3) is int && (int)Call(t, "ObjectiveEscapeLevel", 3) == 3, "escape rung3 advance");
        Check(Call(t, "ObjectiveEscapeLevel", 4) is int && (int)Call(t, "ObjectiveEscapeLevel", 4) == 4, "escape rung4 nudge reachable");
        Check(Call(t, "ObjectiveEscapeLevel", 9) is int && (int)Call(t, "ObjectiveEscapeLevel", 9) == 4, "escape rung capped 4");
        // Placed wake: inactive stinger in range+LOS wakes.
        Check(B(Call(t, "PlacedWakeShouldHeal",
            true, false, true, false, false, false, 6.2f, 60f, true, 0f)),
            "placed wake inactive COWARD 6.2m LOS wakes");
        Check(!B(Call(t, "PlacedWakeShouldHeal",
            true, false, true, false, false, false, 6.2f, 60f, false, 0f)),
            "placed wake no LOS stays");
        Check(!B(Call(t, "PlacedWakeShouldHeal",
            true, true, true, false, true, false, 6.2f, 60f, true, 0f)),
            "objective bot not placed-woken");
        // Probe + damage controls still hold.
        Check(B(Call(t, "ProbeEnabledDecision", true, null)), "probe arg enables");
        Check(B(Call(t, "ObjectiveDamageDue", true, true, 10f, 5f)), "damage due");
        Check(B(Call(t, "ObjectiveQueueBlocked", 3f, 0.9f)), "queue blocked ahead");
        Check(!B(Call(t, "ObjectiveQueueBlocked", 3f, 0.1f)), "queue side bot not blocked");
        Check(B(Call(t, "ObjectiveQueueExempts", 4f)), "queue exemption under cap");
        Check(!B(Call(t, "ObjectiveQueueExempts", 166f)), "queue exemption capped (iter2 R4 wedge)");
        Check(B(Call(t, "ObjectiveInAttackRange", 7f)), "attack range 8m surface");
        Check(!B(Call(t, "ObjectiveInAttackRange", 9f)), "attack range beyond 8m");
        Console.WriteLine("L5FIX HARNESS FAILS " + fails);
        return fails == 0 ? 0 : 1;
    }
}
