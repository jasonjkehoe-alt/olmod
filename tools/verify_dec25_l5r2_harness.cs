using System;
using System.IO;
using System.Reflection;

// Dec 25 L5 reactors round 2 harness: drives the shipped
// pure objective decisions in GameMod.dll by reflection.
// Bad control = live DLL D7E171C4 (af6a163): the round-2
// pure methods and patches do not exist there, and the
// log-state sim in the python verifier reproduces
// sit/hum + reactors at 100%.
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
            @"D:\dec25-l5r2-olmod-wt\GameMod",
            @"D:\dec25-l5r2-olmod-wt\GameMod\bin\Release" };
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
    static bool CallBool(string type, string method,
        params object[] args)
    {
        object v = Call(type, method, args);
        return v is bool && (bool)v;
    }
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Assembly.LoadFrom(
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed\Assembly-CSharp.dll");
        gm = Assembly.LoadFrom(args[0]);
        string ss = "GameMod.ScriptState";
        string mc = "GameMod.MatcenD3Consumer";

        // Activation invariants (Matcen34 inactive trap).
        Check("revive inactive objective bot",
            CallBool(ss, "ObjectiveShouldRevive",
                false, true, false));
        Check("no revive active bot",
            !CallBool(ss, "ObjectiveShouldRevive",
                true, true, false));
        Check("no revive ghosted bot",
            !CallBool(ss, "ObjectiveShouldRevive",
                false, true, true));
        Check("no revive dead bot",
            !CallBool(ss, "ObjectiveShouldRevive",
                false, false, false));
        object mt = Call(ss, "ObjectiveMoveTimer", -1f);
        Check("move_timer refreshed from expired",
            mt is float && (float)mt >= 5f);
        mt = Call(ss, "ObjectiveMoveTimer", 4f);
        Check("move_timer kept when healthy",
            mt is float && (float)mt == 4f);

        // Relevance / activation patches exist.
        Check("RobotInRelevantSegment exempt patch",
            gm.GetType("GameMod.RobotManager_Relevant_" +
                "ObjectiveExempt") != null);
        Check("ActivateRobot force patch",
            gm.GetType("GameMod.RobotManager_Activate_" +
                "ObjectiveForce") != null);

        // Nearest-segment fallback (outside spawn).
        object ns = Call(ss, "ObjectiveNearestSegment",
            new float[] { 100f, 4f, 50f });
        Check("nearest segment fallback picks closest",
            ns is int && (int)ns == 1);
        ns = Call(ss, "ObjectiveNearestSegment",
            new float[0]);
        Check("nearest segment empty = -1",
            ns is int && (int)ns == -1);

        // Stuck decision: replan, never skip-through-wall.
        Check("stuck when still 4s far from dest",
            CallBool(ss, "ObjectiveIsStuck",
                0.2f, 4f, 30f));
        Check("not stuck when moving",
            !CallBool(ss, "ObjectiveIsStuck",
                5f, 4f, 30f));
        Check("not stuck at dest",
            !CallBool(ss, "ObjectiveIsStuck",
                0.2f, 4f, 2f));

        // Backoff: continuation spam bounded.
        object bo = Call(ss, "ObjectivePlanBackoff", 1);
        Check("plan backoff grows",
            bo is float && (float)bo >= 2f);
        bo = Call(ss, "ObjectivePlanBackoff", 20);
        Check("plan backoff capped 30s",
            bo is float && (float)bo == 30f);

        // Synthetic two-reactor / two-matcen segment
        // graph (second case): matcen A seg0 -> reactor
        // X seg3 via door portal (penalty), matcen B
        // seg4 -> reactor Y seg3 cross-wired, locked
        // shortcut seg0->seg3 must lose to open route.
        // Graph: 0-1-2-3, 0-3 locked shortcut,
        // 4-2-3, 4-5 dead end.
        int[][] adj = new int[][] {
            new int[] { 1, 3 },
            new int[] { 0, 2 },
            new int[] { 1, 3, 4 },
            new int[] { 2, 0 },
            new int[] { 2, 5 },
            new int[] { 4 } };
        float[][] costs = new float[][] {
            new float[] { 10f, 505f },
            new float[] { 10f, 10f },
            new float[] { 10f, 10f, 10f },
            new float[] { 10f, 505f },
            new float[] { 10f, 10f },
            new float[] { 10f } };
        object route = Call(ss, "ObjectiveSegmentRoute",
            adj, costs, 0, 3);
        int[] chain = route as int[];
        Check("route A avoids locked shortcut",
            chain != null && chain.Length == 4 &&
            chain[0] == 0 && chain[3] == 3);
        route = Call(ss, "ObjectiveSegmentRoute",
            adj, costs, 4, 3);
        chain = route as int[];
        Check("route B cross-wired reaches reactor",
            chain != null && chain.Length == 3 &&
            chain[0] == 4 && chain[2] == 3);
        // Blocked portal: penalize 1-2, route must use
        // the locked shortcut rather than fail.
        costs[1][1] = 1010f; costs[2][0] = 1010f;
        route = Call(ss, "ObjectiveSegmentRoute",
            adj, costs, 0, 3);
        chain = route as int[];
        Check("blocked portal reroutes, never no-route",
            chain != null && chain.Length == 2);
        route = Call(ss, "ObjectiveSegmentRoute",
            adj, costs, 0, 99);
        Check("invalid segment = null route",
            route == null);

        // Placed wake heal (room1 stingers).
        Check("placed COWARD sit wakes on player LOS",
            CallBool(ss, "PlacedWakeShouldHeal",
                true, true, true, false, false, false,
                9.7f, 60f, true, 0f));
        Check("placed ghosted never wakes",
            !CallBool(ss, "PlacedWakeShouldHeal",
                true, true, true, true, false, false,
                9.7f, 60f, true, 0f));
        Check("placed powered-off never wakes",
            !CallBool(ss, "PlacedWakeShouldHeal",
                true, true, true, false, false, false,
                9.7f, 0f, true, 0f));
        Check("objective bot not wake-healed",
            !CallBool(ss, "PlacedWakeShouldHeal",
                true, true, true, false, true, false,
                9.7f, 60f, true, 0f));
        Check("moving COWARD keeps stock flee",
            !CallBool(ss, "PlacedWakeShouldHeal",
                true, true, true, false, false, false,
                9.7f, 60f, true, 3f));
        Check("no LOS no wake",
            !CallBool(ss, "PlacedWakeShouldHeal",
                true, true, true, false, false, false,
                9.7f, 60f, false, 0f));

        // Cap accounting: frozen excluded, bounded.
        Check("cap full of frozen allows spawn",
            CallBool(mc, "AliveCapAllowsSpawn",
                8, 8, 8f));
        Check("cap full alive no frozen blocks",
            !CallBool(mc, "AliveCapAllowsSpawn",
                8, 0, 8f));
        Check("cap overproduction bounded",
            !CallBool(mc, "AliveCapAllowsSpawn",
                12, 12, 8f));
        object eff = Call(mc, "EffectiveAlive", 8, 3);
        Check("effective alive excludes frozen",
            eff is int && (int)eff == 5);

        // Attack/damage gates unchanged from round 1.
        Check("surface attack range",
            CallBool(ss, "ObjectiveInAttackRange", 3.9f) &&
            !CallBool(ss, "ObjectiveInAttackRange", 4.1f));
        object amt = Call(ss, "ObjectiveDamageAmount",
            26.1538f);
        Check("objective damage amount",
            amt is float &&
            Math.Abs((float)amt - 31.38456f) < 0.01f);

        Console.WriteLine("L5R2 HARNESS FAILS " + fails);
        return fails == 0 ? 0 : 1;
    }
}
