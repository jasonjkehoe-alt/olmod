// Reflection harness: drives the pure collide-open decision in
// the staged DLL. Bad control (live 2E7239C8) has no such
// method -- prints MISSING and the verifier fails it.
using System;
using System.Reflection;
class Harness
{
    static int Main(string[] args)
    {
        Assembly asm = Assembly.LoadFrom(args[0]);
        Type patch = asm.GetType("GameMod.CircularDoorPatch");
        Type rx = asm.GetType("GameMod.CircularDoorHitReceiver");
        Type ctl = asm.GetType("GameMod.CircularDoorController");
        Console.WriteLine("TYPE patch=" + (patch != null)
            + " receiver=" + (rx != null)
            + " controller=" + (ctl != null));
        MethodInfo m = patch == null ? null : patch.GetMethod(
            "CollideOpenDecision",
            BindingFlags.Static | BindingFlags.NonPublic
            | BindingFlags.Public);
        MethodInfo t = ctl == null ? null : ctl.GetMethod(
            "TryCollideOpen",
            BindingFlags.Instance | BindingFlags.NonPublic
            | BindingFlags.Public);
        Console.WriteLine("METHOD decision=" + (m != null)
            + " tryCollideOpen=" + (t != null));
        if (m == null) { Console.WriteLine("MISSING"); return 2; }
        int[] layers = { 0, 8, 9, 10, 11, 12, 13, 14, 15, 17, 20, 21 };
        foreach (int layer in layers)
            foreach (bool locked in new[] { false, true })
                foreach (bool gb in new[] { false, true })
                {
                    object r = m.Invoke(null,
                        new object[] { layer, locked, gb });
                    Console.WriteLine("CASE layer=" + layer
                        + " locked=" + locked + " gb=" + gb
                        + " open=" + r);
                }
        return 0;
    }
}
