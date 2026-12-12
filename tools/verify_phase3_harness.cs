// Reflection harness for tools/verify_phase3_lifecycle.py
// (Universalization Phase 3, Dec 11, 2026).
//
// Drives the SHIPPED LaserLookSound.LifecycleDecision pure helper:
// the full 16-combination truth table plus realistic level-load
// sequences simulated through the shipped decision (state updated
// exactly as OnLevelLoad updates it: apply -> known/D3, restore ->
// known/stock, no-op -> unchanged). One process per DLL.
//
// Args: <GameMod.dll>
// Prints DECISION / SEQ lines the Python verifier asserts on.
using System;
using System.IO;
using System.Reflection;

public static class VerifyPhase3Harness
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
                     @"D:\phase3-lifecycle-wt\GameMod",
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

    private static MethodInfo s_decision;

    private static int Decide(bool known, bool d3Applied, bool isD3,
        bool authoritative)
    {
        return (int)s_decision.Invoke(null,
            new object[] { known, d3Applied, isD3, authoritative });
    }

    // Simulate OnLevelLoad's state update for one load event.
    private static int Step(ref bool known, ref bool d3Applied,
        bool isD3, bool authoritative)
    {
        int d = Decide(known, d3Applied, isD3, authoritative);
        if (d > 0) { known = true; d3Applied = true; }
        else if (d < 0) { known = true; d3Applied = false; }
        return d;
    }

    public static int Main(string[] args)
    {
        s_dllDir = Path.GetDirectoryName(args[0]);
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        try
        {
            Assembly asm = Assembly.LoadFrom(args[0]);
            Type laser = asm.GetType("GameMod.LaserLookSound");
            Console.WriteLine("TYPE LaserLookSound " + (laser != null));
            if (laser == null)
                return 2;
            s_decision = laser.GetMethod("LifecycleDecision",
                BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Static);
            Console.WriteLine("METHOD LifecycleDecision " +
                (s_decision != null));
            if (s_decision == null)
                return 3;

            foreach (bool known in new[] { false, true })
            foreach (bool applied in new[] { false, true })
            foreach (bool isD3 in new[] { false, true })
            foreach (bool auth in new[] { false, true })
            {
                Console.WriteLine("DECISION known=" + known +
                    " applied=" + applied + " isD3=" + isD3 +
                    " auth=" + auth + " -> " +
                    Decide(known, applied, isD3, auth));
            }

            // Sequence 1: stock level first (StartLevel only).
            bool k = false, a = false;
            Console.WriteLine("SEQ stock_first " +
                Step(ref k, ref a, false, false) + " known=" + k +
                " applied=" + a);
            // Sequence 2: D3 add-on load (PostLoadCleanup
            // authoritative, then StartLevel re-check), respawn
            // (StartLevel again), then STOCK level (StartLevel
            // only -- the audit section 4 bug case), then stock
            // again, then back to D3.
            k = false; a = false;
            Console.WriteLine("SEQ d3_postload " +
                Step(ref k, ref a, true, true));
            Console.WriteLine("SEQ d3_startlevel " +
                Step(ref k, ref a, true, false));
            Console.WriteLine("SEQ d3_respawn " +
                Step(ref k, ref a, true, false));
            Console.WriteLine("SEQ stock_after_d3 " +
                Step(ref k, ref a, false, false) + " applied=" + a);
            Console.WriteLine("SEQ stock_again " +
                Step(ref k, ref a, false, false));
            Console.WriteLine("SEQ d3_again_postload " +
                Step(ref k, ref a, true, true));
            Console.WriteLine("SEQ d3_again_startlevel " +
                Step(ref k, ref a, true, false));
            // Sequence 3: loader-timing transient -- PostLoadCleanup
            // sees isD3=false (geometry not ready), StartLevel sees
            // the bound sidecar and must apply.
            k = true; a = false;
            Console.WriteLine("SEQ transient_postload " +
                Step(ref k, ref a, false, true));
            Console.WriteLine("SEQ transient_startlevel " +
                Step(ref k, ref a, true, false) + " applied=" + a);
            // Sequence 4: non-D3 add-on after D3 (PostLoadCleanup
            // authoritative restore, StartLevel no-op).
            k = true; a = true;
            Console.WriteLine("SEQ nond3_addon_postload " +
                Step(ref k, ref a, false, true));
            Console.WriteLine("SEQ nond3_addon_startlevel " +
                Step(ref k, ref a, false, false));
            Console.WriteLine("THREW False");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("THREW True " + ex);
            return 1;
        }
    }
}
