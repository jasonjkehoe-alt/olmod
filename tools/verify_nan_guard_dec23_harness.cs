// Reflection harness for tools/verify_nan_guard_dec23.py
// (Dec 23, 2026 L2 NaN crash). Drives the SHIPPED pure
// decisions: ItemNanGuard.FiniteQuat / ScaleClass /
// DecideTransform / DecidePlayerRestore and
// LevelSessionCore.ShouldSelfHeal / ShouldTick, plus a
// LevelSessionCore Begin/End sequence simulating
// pause-menu End + resume self-heal. On a pre-fix DLL
// the new methods do not exist: METHODS present=False
// (the bad control).
using System;
using System.IO;
using System.Reflection;
using UnityEngine;

public static class VerifyNanGuardDec23Harness
{
    private const string Managed =
        @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed";
    private const BindingFlags Flags =
        BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Static | BindingFlags.Instance;

    private static string s_dllDir;

    private static Assembly Resolve(object sender,
        ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name +
            ".dll";
        foreach (string dir in new string[]
                 {
                     s_dllDir,
                     @"C:\Users\admin\olmod\GameMod",
                     Managed,
                 })
        {
            if (string.IsNullOrEmpty(dir))
                continue;
            string path = Path.Combine(dir, name);
            if (File.Exists(path))
            {
                try { return Assembly.LoadFrom(path); }
                catch { }
            }
        }
        return null;
    }

    public static int Main(string[] args)
    {
        s_dllDir = Path.GetDirectoryName(args[0]);
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        return Run(args);
    }

    private static object Call(MethodInfo m,
        params object[] a)
    {
        return m.Invoke(null, a);
    }

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions
            .NoInlining)]
    private static int Run(string[] args)
    {
        Assembly asm = Assembly.LoadFrom(args[0]);
        Type guard = asm.GetType("GameMod.ItemNanGuard");
        Type core = asm.GetType("GameMod.LevelSessionCore");
        MethodInfo finiteQuat = guard == null ? null
            : guard.GetMethod("FiniteQuat", Flags);
        MethodInfo scaleClass = guard == null ? null
            : guard.GetMethod("ScaleClass", Flags);
        MethodInfo decideT = guard == null ? null
            : guard.GetMethod("DecideTransform", Flags);
        MethodInfo decideP = guard == null ? null
            : guard.GetMethod("DecidePlayerRestore", Flags);
        MethodInfo selfHeal = core == null ? null
            : core.GetMethod("ShouldSelfHeal", Flags);
        bool present = finiteQuat != null &&
            scaleClass != null && decideT != null &&
            decideP != null && selfHeal != null;
        Console.WriteLine("METHODS present=" + present +
            " finiteQuat=" + (finiteQuat != null) +
            " scaleClass=" + (scaleClass != null) +
            " decideTransform=" + (decideT != null) +
            " decidePlayerRestore=" + (decideP != null) +
            " shouldSelfHeal=" + (selfHeal != null));
        if (!present)
        {
            Console.WriteLine("DONE");
            return 0;
        }

        float nan = float.NaN;
        float inf = float.PositiveInfinity;
        // Quaternion cases: control identity / unit axis,
        // poison NaN / zero / scaled.
        Console.WriteLine("CASE quat_identity ok=" +
            Call(finiteQuat, Quaternion.identity));
        Console.WriteLine("CASE quat_unit ok=" +
            Call(finiteQuat,
                new Quaternion(0f, 0.7071068f, 0f,
                    0.7071068f)));
        Console.WriteLine("CASE quat_nan ok=" +
            Call(finiteQuat,
                new Quaternion(nan, 0f, 0f, 1f)));
        Console.WriteLine("CASE quat_zero ok=" +
            Call(finiteQuat,
                new Quaternion(0f, 0f, 0f, 0f)));
        Console.WriteLine("CASE quat_scaled ok=" +
            Call(finiteQuat,
                new Quaternion(0f, 0f, 0f, 3f)));
        // Scale cases: control positive (door slab size,
        // claw carrier 1), poison NaN/Inf, negative box
        // scale (Dec 23 moving_sm0/2/3/5 warnings), zero.
        Console.WriteLine("CASE scale_control class=" +
            Call(scaleClass, new Vector3(15.24f, 4.06f,
                15.24f)));
        Console.WriteLine("CASE scale_one class=" +
            Call(scaleClass, Vector3.one));
        Console.WriteLine("CASE scale_nan class=" +
            Call(scaleClass, new Vector3(nan, 1f, 1f)));
        Console.WriteLine("CASE scale_inf class=" +
            Call(scaleClass, new Vector3(1f, inf, 1f)));
        Console.WriteLine("CASE scale_negative class=" +
            Call(scaleClass, new Vector3(-1f, 1f, 1f)));
        Console.WriteLine("CASE scale_zero class=" +
            Call(scaleClass, new Vector3(1f, 0f, 1f)));
        // Transform verdicts.
        Console.WriteLine("CASE xform_control verdict=" +
            Call(decideT, false, false, 0));
        Console.WriteLine("CASE xform_nanpos verdict=" +
            Call(decideT, true, false, 0));
        Console.WriteLine("CASE xform_nanrot verdict=" +
            Call(decideT, false, true, 0));
        Console.WriteLine("CASE xform_nanscale verdict=" +
            Call(decideT, false, false, 1));
        Console.WriteLine("CASE xform_negscale verdict=" +
            Call(decideT, false, false, 2));
        // Player restore verdicts.
        Console.WriteLine("CASE player_control action=" +
            Call(decideP, false, false, false, false,
                true));
        Console.WriteLine("CASE player_nanpos action=" +
            Call(decideP, true, false, false, true, true));
        Console.WriteLine("CASE player_nanrot action=" +
            Call(decideP, false, true, false, false,
                true));
        Console.WriteLine("CASE player_nogood action=" +
            Call(decideP, true, true, true, true, false));
        // Self-heal decision table.
        Console.WriteLine("CASE heal_pause_resume heal=" +
            Call(selfHeal, false, true));
        Console.WriteLine("CASE heal_active heal=" +
            Call(selfHeal, true, true));
        Console.WriteLine("CASE heal_menu heal=" +
            Call(selfHeal, false, false));
        // Session sequence sim on the shipped core:
        // Begin (level load) -> End (pause SwitchToMenu,
        // the Dec 23 bug) -> gameplay resumes: old gate
        // ShouldTick=false (guard dead); self-heal
        // decision true -> Begin -> ShouldTick=true.
        MethodInfo reset = core.GetMethod("ResetForTest",
            Flags);
        MethodInfo begin = core.GetMethod("Begin", Flags);
        MethodInfo end = core.GetMethod("End", Flags);
        MethodInfo shouldTick = core.GetMethod(
            "ShouldTick", Flags);
        PropertyInfo active = core.GetProperty("Active",
            Flags);
        Call(reset);
        Call(begin);
        Console.WriteLine("CASE seq_loaded tick=" +
            Call(shouldTick, true));
        Call(end);
        Console.WriteLine("CASE seq_paused_end tick=" +
            Call(shouldTick, true) + " heal=" +
            Call(selfHeal, active.GetValue(null, null),
                true));
        Call(begin); // self-heal re-begin
        Console.WriteLine("CASE seq_resumed tick=" +
            Call(shouldTick, true));
        Call(end);
        Console.WriteLine("CASE seq_menu tick=" +
            Call(shouldTick, false) + " heal=" +
            Call(selfHeal, active.GetValue(null, null),
                false));
        Console.WriteLine("DONE");
        return 0;
    }
}
