// Reflection harness for tools/verify_circular_door_surface_trigger.py
// (Dec 21 2026 L2 iris underneath would not open).
//
// Drives the SHIPPED CircularDoorController proximity decision
// (private NearDoor / ShouldOpen) offline: the controller is
// created uninitialized (no Unity scene), its geometry fields are
// set exactly as InitCommon sets them from the sidecar record,
// and approach positions are fed in. Args: <GameMod.dll>
// Prints CASE lines the Python verifier asserts on.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using UnityEngine;

public static class VerifyCircularDoorSurfaceTriggerHarness
{
    private const string Managed =
        @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed";
    private const BindingFlags Flags =
        BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Static | BindingFlags.Instance;
    private static string s_dllDir;

    private static Assembly Resolve(object sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name + ".dll";
        foreach (string dir in new string[]
                 { s_dllDir, @"C:\Users\admin\olmod\GameMod", Managed })
        {
            if (string.IsNullOrEmpty(dir)) continue;
            string path = Path.Combine(dir, name);
            if (File.Exists(path))
            {
                try { return Assembly.LoadFrom(path); } catch { }
            }
        }
        return null;
    }

    private static void SetField(object obj, string name, object value)
    {
        FieldInfo f = obj.GetType().GetField(name, Flags);
        if (f != null) f.SetValue(obj, value);
    }

    private static object MakeController(Assembly asm, Vector3 centre,
        Vector3 normal, float diameter, float thickness, bool locked)
    {
        Type t = asm.GetType("GameMod.CircularDoorController");
        object ctl = FormatterServices.GetUninitializedObject(t);
        SetField(ctl, "m_closedPos", centre);
        SetField(ctl, "m_normal", normal.normalized);
        SetField(ctl, "m_diameter", diameter);
        SetField(ctl, "m_iris", true);
        SetField(ctl, "m_halfThick", thickness * 0.5f);
        SetField(ctl, "m_gbIgnore", false);
        SetField(ctl, "<Locked>k__BackingField", locked);
        return ctl;
    }

    private static bool Near(object ctl, Vector3 pos)
    {
        MethodInfo m = ctl.GetType().GetMethod("NearDoor", Flags);
        return (bool)m.Invoke(ctl, new object[] { pos, 3.0f, 1.5f });
    }

    private static bool ShouldOpen(object ctl, Vector3 pos)
    {
        MethodInfo m = ctl.GetType().GetMethod("ShouldOpen", Flags);
        return (bool)m.Invoke(ctl, new object[] { pos });
    }

    private static void Case(string name, object ctl, Vector3 pos)
    {
        string should;
        try { should = ShouldOpen(ctl, pos).ToString(); }
        catch (Exception ex)
        {
            Exception inner = ex.InnerException ?? ex;
            should = "EXC:" + inner.GetType().Name;
        }
        Console.WriteLine("CASE " + name
            + " near=" + Near(ctl, pos)
            + " shouldOpen=" + should);
    }

    public static int Main(string[] args)
    {
        s_dllDir = Path.GetDirectoryName(args[0]);
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        return Run(args);
    }

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        Assembly asm = Assembly.LoadFrom(args[0]);
        Type ctlType = asm.GetType("GameMod.CircularDoorController");
        Console.WriteLine("TYPE CircularDoorController present="
            + (ctlType != null));
        Console.WriteLine("FIELD m_halfThick present="
            + (ctlType.GetField("m_halfThick", Flags) != null));

        // L2 DockingDoor TransferDoor: centre/normal/diameter/
        // thickness from the live sidecar circular_doors record.
        Vector3 centre = new Vector3(525.0898f, 50.5273f, 718.8031f);
        float halfThick = 4.064f * 0.5f;
        float shipRadius = 1.0f;
        // Ship centre at contact with the closed fill face,
        // fresh entry from below and from above.
        Vector3 belowContact = centre + new Vector3(0f,
            -(halfThick + shipRadius), 0f);
        Vector3 aboveContact = centre + new Vector3(0f,
            halfThick + shipRadius, 0f);
        // 0.5 m of air between ship hull and door face.
        Vector3 belowApproach = centre + new Vector3(0f,
            -(halfThick + shipRadius + 0.5f), 0f);
        // Far below: must not trigger.
        Vector3 belowFar = centre + new Vector3(0f, -12f, 0f);
        // Beside the shaft at face height, radial beyond disc+1.5.
        Vector3 beside = centre + new Vector3(10f,
            -(halfThick + shipRadius), 0f);

        object unlocked = MakeController(asm, centre, Vector3.up,
            15.24f, 4.064f, false);
        Case("l2_below_contact_unlocked", unlocked, belowContact);
        Case("l2_above_contact_unlocked", unlocked, aboveContact);
        Case("l2_below_approach_unlocked", unlocked, belowApproach);
        Case("l2_below_far_unlocked", unlocked, belowFar);
        Case("l2_beside_unlocked", unlocked, beside);

        object locked = MakeController(asm, centre, Vector3.up,
            15.24f, 4.064f, true);
        Case("l2_below_contact_locked", locked, belowContact);
        Case("l2_above_contact_locked", locked, aboveContact);

        // Second case A: thin vertical slab (legacy sectors,
        // 0.25 m) -- trigger feel unchanged.
        object thin = MakeController(asm, Vector3.zero,
            new Vector3(1f, 0f, 0f), 7.33f, 0.25f, false);
        Case("thin_contact_unlocked", thin,
            new Vector3(-(0.125f + shipRadius), 0f, 0f));
        Case("thin_far_unlocked", thin, new Vector3(-6f, 0f, 0f));

        // Second case B: thick VERTICAL model door (same
        // thickness, different orientation/level) -- the rule
        // is universal, not an L2 hatch special case.
        object thickVertical = MakeController(asm, Vector3.zero,
            new Vector3(0f, 0f, 1f), 10f, 4.064f, false);
        Case("thick_vertical_contact_unlocked", thickVertical,
            new Vector3(0f, 0f, -(halfThick + shipRadius)));
        Case("thick_vertical_far_unlocked", thickVertical,
            new Vector3(0f, 0f, -12f));
        return 0;
    }
}
