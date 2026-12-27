using System;
using System.Collections.Generic;
using System.Reflection;

// Harness: Dec 26 2026 slice A, DoorGraftMirror 0/6.
// Bad control = pre-fix DLL (trichord 2E7239C8 / slice6
// F08FFF82): DoorGraftMirror has no DecideMatchIndex /
// DoorRoot, and its component-position match is what failed
// every L3/L4 record in flight. Fixed DLL: root-distance
// matching picks the nearest unclaimed door inside 0.5 m,
// claimed doors are skipped, assembly-child component
// distances (>0.5 m) still fail -- proving the match input,
// not the tolerance, was the defect. FindDoorRootIndex
// (shared with DoorSkin) resolves the entity_door_* root.
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }

    static int Main(string[] args)
    {
        string dll = args.Length > 0 ? args[0] : "GameMod.dll";
        Assembly asm = Assembly.LoadFrom(dll);
        Type gm = asm.GetType("GameMod.DoorGraftMirror");
        Check("DoorGraftMirror type", gm != null);
        if (gm == null) return 1;
        MethodInfo decide = gm.GetMethod("DecideMatchIndex",
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static);
        MethodInfo root = gm.GetMethod("DoorRoot",
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static);
        Check("DecideMatchIndex exists (bad control: absent)",
            decide != null);
        Check("DoorRoot exists (bad control: absent)",
            root != null);
        if (decide == null) return 1;

        Func<float[], bool[], int> call = (d, c) =>
            (int)decide.Invoke(null,
                new object[] { d, c, 0.5f });

        // Root distances: exact sidecar pos match (DoorSkin
        // matched 25/25 at 0.05 m in the same L3 load).
        Check("root exact match",
            call(new float[] { 12.0f, 0.0f, 30.0f },
                 new bool[] { false, false, false }) == 1);
        Check("root nearest wins",
            call(new float[] { 0.4f, 0.1f },
                 new bool[] { false, false }) == 1);
        Check("claimed skipped",
            call(new float[] { 0.0f, 0.2f },
                 new bool[] { true, false }) == 1);
        Check("all claimed fails",
            call(new float[] { 0.0f },
                 new bool[] { true }) == -1);
        // Bad-control shape: assembly-child component
        // distances, all beyond tolerance (L3 0/6, L4 0/1).
        Check("component-offset distances fail (bad control)",
            call(new float[] { 1.5f, 3.0f, 2.2f },
                 new bool[] { false, false, false }) == -1);
        Check("tolerance strict",
            call(new float[] { 0.5f },
                 new bool[] { false }) == -1);
        Check("empty fails",
            call(new float[0], new bool[0]) == -1);

        Type skin = asm.GetType("GameMod.DoorSkinFix");
        MethodInfo findRoot = skin != null
            ? skin.GetMethod("FindDoorRootIndex",
                BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Static)
            : null;
        Check("FindDoorRootIndex exists", findRoot != null);
        if (findRoot != null)
        {
            var chain = new List<string> {
                "om_door_hatch_01a", "entity_door_om1",
                "chunk_12" };
            int idx = (int)findRoot.Invoke(null,
                new object[] { chain });
            Check("root is entity_door_* ancestor", idx == 1);
            var alien = new List<string> {
                "alien_door_02a", "entity_door_alien2" };
            Check("alien2 root resolves",
                (int)findRoot.Invoke(null,
                    new object[] { alien }) == 1);
        }
        Console.WriteLine("HARNESS fails=" + fails);
        return fails == 0 ? 0 : 1;
    }
}
