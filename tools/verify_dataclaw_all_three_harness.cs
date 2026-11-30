// Runtime harness for the DataClaw all-three animation job (Nov 29, 2026).
// Loads the REAL built GameMod.dll and reads the SHIPPED DataClawMotion
// Primary + Secondary (Left/Right) keyframe tables and the three
// trigger-gate constants via reflection, runs the SHIPPED
// FrameCycle.ComputeFrameIndex for the matcen/pillar/datapani
// regression cases, and reads the SHIPPED GuidebotSteering chute
// waypoints. The values printed are the shipped values, not a copy.
//
// The DataClawMotion / GuidebotSteering types are UnityEngine types
// (MonoBehaviour, Vector3), so the harness resolves their assemblies
// from the GameMod build output dir (bin\Release) and the game's
// Managed folder via AssemblyResolve. No Unity runtime is ever started
// (only static field reads + one pure static method call).
//
// Usage: harness.exe <dll-path>
// Prints:
//   ROT times=<csv> angles=<csv>
//   DY times=<csv> values=<csv>
//   DURATION <v>
//   ROT2 times=<csv> angles=<csv>
//   DY2 times=<csv> values=<csv>
//   DURATION2 <v>
//   GATE primary=<x,y,z> left=<x,y,z> right=<x,y,z>
//        gate_radius=<r> claw_radius=<r>
//   FRAMECYCLE <name> N=<n> pingpong=<0|1> duration=<d>
//        transitions=<k> max_step=<m> seq=<csv indices incl. initial 0>
//   CHUTE count=<n> waypoints=<x,y,z;...>
// Exit 0 on completion; exit 2 if a type/field/method is missing;
// exit 1 on any other failure.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

public static class DataClawAllThreeHarness
{
    private static readonly string[] s_resolveDirs = new string[]
    {
        // The all-three job builds in its own worktree; the main repo
        // build dir is the fallback (identical assemblies otherwise).
        @"D:\dataclaw-all3-wt\GameMod\bin\Release",
        @"C:\Users\admin\olmod\GameMod\bin\Release",
        @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
    };

    private static Assembly Resolve(object sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name + ".dll";
        foreach (string dir in s_resolveDirs)
        {
            string path = Path.Combine(dir, name);
            if (File.Exists(path))
            {
                try { return Assembly.LoadFrom(path); } catch { }
            }
        }
        // Also try the target DLL's own directory.
        return null;
    }

    private static string Fmt(float[] a)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < a.Length; i++)
        {
            if (i > 0) sb.Append(",");
            sb.Append(a[i].ToString("F4"));
        }
        return sb.ToString();
    }

    private static string FmtVec(object v)
    {
        // v is a UnityEngine.Vector3 (loaded via reflection): read x/y/z.
        Type t = v.GetType();
        float x = (float)t.GetField("x").GetValue(v);
        float y = (float)t.GetField("y").GetValue(v);
        float z = (float)t.GetField("z").GetValue(v);
        return x.ToString("F4") + "," + y.ToString("F4") + "," + z.ToString("F4");
    }

    private static FieldInfo NeedField(Type t, string name)
    {
        FieldInfo f = t.GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance);
        if (f == null)
        {
            Console.WriteLine("MISSING field " + t.FullName + "." + name);
            Environment.Exit(2);
        }
        return f;
    }

    private static Type NeedType(Assembly asm, string name)
    {
        Type t = asm.GetType(name);
        if (t == null)
        {
            Console.WriteLine("MISSING type " + name);
            Environment.Exit(2);
        }
        return t;
    }

    private static MethodInfo s_compute;

    private static int Fi(float t, float interval, int count, bool pingPong)
    {
        return (int)s_compute.Invoke(null, new object[] { t, interval, count, pingPong });
    }

    private static void RunFrameCycleCase(string name, int count, bool pingPong, float duration)
    {
        const float interval = 0.07f;
        List<int> seq = new List<int>();
        List<int> times = new List<int>();
        int prev = Fi(0f, interval, count, pingPong);
        seq.Add(prev);
        int prevT = 0;
        int maxStep = 0;
        int totalMs = (int)(duration * 1000f);
        for (int ms = 1; ms <= totalMs; ms++)
        {
            float t = ms * 0.001f;
            int fi = Fi(t, interval, count, pingPong);
            if (fi != prev)
            {
                int step = Math.Abs(fi - prev);
                if (step > maxStep) maxStep = step;
                times.Add(ms);
                seq.Add(fi);
                prev = fi;
                prevT = ms;
            }
        }
        Console.WriteLine("FRAMECYCLE " + name + " N=" + count + " pingpong=" + (pingPong ? 1 : 0) +
            " duration=" + duration.ToString("F2") +
            " transitions=" + times.Count + " max_step=" + maxStep +
            " seq=" + string.Join(",", seq.ConvertAll(delegate (int v) { return v.ToString(); }).ToArray()));
    }

    public static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.WriteLine("usage: harness.exe <dll-path>");
            return 1;
        }
        AppDomain.CurrentDomain.AssemblyResolve += new ResolveEventHandler(Resolve);
        Assembly asm;
        try
        {
            asm = Assembly.LoadFrom(args[0]);
        }
        catch (Exception ex)
        {
            Console.WriteLine("LOAD FAILED: " + ex.ToString());
            return 1;
        }

        // --- DataClawMotion tables ---
        Type claw = NeedType(asm, "GameMod.DataClawMotion");
        float[] rotTimes = (float[])NeedField(claw, "kRotTimes").GetValue(null);
        float[] rotAngles = (float[])NeedField(claw, "kRotAngles").GetValue(null);
        float[] dyTimes = (float[])NeedField(claw, "kDyTimes").GetValue(null);
        float[] dyValues = (float[])NeedField(claw, "kDyValues").GetValue(null);
        float duration = (float)NeedField(claw, "kDuration").GetValue(null);
        Console.WriteLine("ROT times=" + Fmt(rotTimes) + " angles=" + Fmt(rotAngles));
        Console.WriteLine("DY times=" + Fmt(dyTimes) + " values=" + Fmt(dyValues));
        Console.WriteLine("DURATION " + duration.ToString("F4"));

        // --- DataClawMotion Secondary (Left/Right) tables ---
        float[] secRotTimes = (float[])NeedField(claw, "kSecRotTimes").GetValue(null);
        float[] secRotAngles = (float[])NeedField(claw, "kSecRotAngles").GetValue(null);
        float[] secDyTimes = (float[])NeedField(claw, "kSecDyTimes").GetValue(null);
        float[] secDyValues = (float[])NeedField(claw, "kSecDyValues").GetValue(null);
        float secDuration = (float)NeedField(claw, "kSecDuration").GetValue(null);
        Console.WriteLine("ROT2 times=" + Fmt(secRotTimes) + " angles=" + Fmt(secRotAngles));
        Console.WriteLine("DY2 times=" + Fmt(secDyTimes) + " values=" + Fmt(secDyValues));
        Console.WriteLine("DURATION2 " + secDuration.ToString("F4"));

        // --- Trigger gate constants (three consoles, one shared radius) ---
        Type trig = NeedType(asm, "GameMod.TriggerBase_OnTrigger_DataClawMotion");
        object primary = NeedField(trig, "kPrimaryConsolePos").GetValue(null);
        object left = NeedField(trig, "kLeftConsolePos").GetValue(null);
        object right = NeedField(trig, "kRightConsolePos").GetValue(null);
        float gateR = (float)NeedField(trig, "kGateRadius").GetValue(null);
        float clawR = (float)NeedField(trig, "kClawSearchRadius").GetValue(null);
        Console.WriteLine("GATE primary=" + FmtVec(primary) +
            " left=" + FmtVec(left) + " right=" + FmtVec(right) +
            " gate_radius=" + gateR.ToString("F4") +
            " claw_radius=" + clawR.ToString("F4"));

        // --- FrameCycle regressions (matcen ping-pong, pillar, datapani) ---
        Type fc = NeedType(asm, "GameMod.FrameCycle");
        s_compute = fc.GetMethod("ComputeFrameIndex", BindingFlags.Public | BindingFlags.Static);
        if (s_compute == null)
        {
            Console.WriteLine("MISSING method GameMod.FrameCycle.ComputeFrameIndex");
            return 2;
        }
        RunFrameCycleCase("matcen", 24, true, 3.43f);
        RunFrameCycleCase("pillar", 8, false, 2.0f);
        RunFrameCycleCase("datapani", 4, false, 2.0f);

        // --- Guidebot seg-8 chute waypoints ---
        // (kChuteWaypoints lives in Robot_DoPathfindMovement_GuidebotSteering,
        // the class in GuidebotSteering.cs that owns the chute.)
        Type gb = NeedType(asm, "GameMod.Robot_DoPathfindMovement_GuidebotSteering");
        Array chute = (Array)NeedField(gb, "kChuteWaypoints").GetValue(null);
        List<string> wps = new List<string>();
        foreach (object v in chute)
            wps.Add(FmtVec(v));
        Console.WriteLine("CHUTE count=" + chute.Length + " waypoints=" + string.Join(";", wps.ToArray()));

        return 0;
    }
}
