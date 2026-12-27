// Slice C DLL harness: pure Priest transition + anim guard
// + gravity helpers via reflection on the staged GameMod.dll.
using System;
using System.Reflection;

class Harness
{
    static int fails = 0;
    static void Check(string name, bool cond, string detail)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name +
            " " + detail);
        if (!cond) fails++;
    }

    static string Transition(MethodInfo m, int[][] path,
        ref int node, ref int goofed, ref int completed,
        bool atSafe, int x, int y, bool wasSafe,
        int curX, int curY)
    {
        object[] args = { path, node, goofed, completed,
            atSafe, x, y, wasSafe, curX, curY };
        string r = (string)m.Invoke(null, args);
        node = (int)args[1]; goofed = (int)args[2];
        completed = (int)args[3];
        return r;
    }

    static int Main(string[] argv)
    {
        Assembly asm = Assembly.LoadFrom(argv[0]);
        Type priest = asm.GetType("GameMod.PriestPuzzle");
        Type reactors = asm.GetType("GameMod.D3Reactors");
        Check("types present", priest != null &&
            reactors != null, "");
        MethodInfo trans = priest.GetMethod("Transition",
            BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo nextGuard = reactors.GetMethod(
            "NextAnimGuard",
            BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo gravity = reactors.GetMethod(
            "GravityStep",
            BindingFlags.Static | BindingFlags.NonPublic);
        Check("methods present", trans != null &&
            nextGuard != null && gravity != null, "");

        int[][] path = {
            new[]{2,4}, new[]{2,3}, new[]{3,3}, new[]{4,3},
            new[]{4,2}, new[]{4,1}, new[]{3,1}, new[]{3,0},
            new[]{2,0}, new[]{1,0}, new[]{1,1}, new[]{1,2},
            new[]{2,2}, new[]{3,2}, new[]{3,1}, new[]{3,0},
            new[]{4,0} };
        int node = -1, goofed = 0, completed = 0;
        string a = Transition(trans, path, ref node,
            ref goofed, ref completed, false, 2, 4, true,
            -9, -9);
        Check("safe->first enter-first node0",
            a == "enter-first" && node == 0, a + " " + node);
        int curX = 2, curY = 4;
        for (int i = 1; i < path.Length; i++)
        {
            a = Transition(trans, path, ref node,
                ref goofed, ref completed, false,
                path[i][0], path[i][1], false, curX, curY);
            curX = path[i][0]; curY = path[i][1];
        }
        Check("correct path solves node16",
            a == "solve" && node == 16 && completed == 1,
            a + " node=" + node);
        // Bad control: wrong neighbour goofs, safe resets.
        node = -1; goofed = 0; completed = 0;
        Transition(trans, path, ref node, ref goofed,
            ref completed, false, 2, 4, true, -9, -9);
        a = Transition(trans, path, ref node, ref goofed,
            ref completed, false, 1, 4, false, 2, 4);
        Check("bad room goofs", a == "bad" && node == -1 &&
            goofed == 1, a);
        a = Transition(trans, path, ref node, ref goofed,
            ref completed, true, -9, -9, false, 1, 4);
        Check("safe resets goof", a == "reset" &&
            goofed == 0, a);
        // Buffer room no-op (non-neighbour).
        node = 0; goofed = 0; completed = 0;
        a = Transition(trans, path, ref node, ref goofed,
            ref completed, false, 0, 0, false, 2, 4);
        Check("buffer noop", a == "noop-buffer" && node == 0,
            a);

        float[] guards = { 210f, 350f };
        float g1 = (float)nextGuard.Invoke(null,
            new object[] { guards, 126f });
        float g2 = (float)nextGuard.Invoke(null,
            new object[] { guards, 211f });
        float g3 = (float)nextGuard.Invoke(null,
            new object[] { guards, 350f });
        Check("anim guards 126->210->350->none",
            g1 == 210f && g2 == 350f && g3 == -1f,
            g1 + "," + g2 + "," + g3);
        float v = 0f;
        for (int i = 0; i < 10; i++)
            v = (float)gravity.Invoke(null,
                new object[] { v, 0.1f });
        Check("gravity 1s -> -9.8", Math.Abs(v + 9.8f) < 0.01,
            v.ToString());
        Console.WriteLine(fails == 0 ? "VERDICT PASS"
            : "VERDICT FAIL " + fails);
        return fails == 0 ? 0 : 1;
    }
}
