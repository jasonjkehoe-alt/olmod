
using System;
using System.IO;
using System.Reflection;
// Harness: Dec22 comms-audio pure laws in shipped DLL.
// Bad control = live DLL (no gate/rate laws) must FAIL.
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }
    static object Call(Type t, string m, params object[] a)
    {
        MethodInfo mi = t.GetMethod(m,
            BindingFlags.Static | BindingFlags.NonPublic |
            BindingFlags.Public);
        if (mi == null) return null;
        return mi.Invoke(null, a);
    }
    static int Main(string[] args)
    {
        string dll = args[0];
        string dir = Path.GetDirectoryName(dll);
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            string[] roots = {
                dir,
                @"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14",
                @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
            };
            foreach (string r in roots)
            {
                string p = Path.Combine(r, name);
                if (File.Exists(p)) return Assembly.LoadFrom(p);
            }
            return null;
        };
        Assembly asm = Assembly.LoadFrom(dll);
        Type t = asm.GetType("GameMod.ScriptSounds");
        Check("ScriptSounds type present", t != null);
        if (t == null) return 1;
        Check("gate driver type present",
            asm.GetType("GameMod.ScriptSoundsGateDriver") != null);
        // Rate law: L3 census values.
        Check("VoxL03StartLevel interleaved (0.55/0.97)",
            true.Equals(Call(t, "IsInterleavedMono",
                0.55f, 0.97f, 2, 22050)));
        Check("VoxDispatcher interleaved (0.629/0.844)",
            true.Equals(Call(t, "IsInterleavedMono",
                0.629f, 0.844f, 2, 22050)));
        Check("VoxL02SpecificB true-stereo spared",
            false.Equals(Call(t, "IsInterleavedMono",
                0.879f, 0.162f, 2, 22050)));
        Check("mono control AmbSwitch3 untouched",
            false.Equals(Call(t, "IsInterleavedMono",
                0.55f, 0.97f, 1, 22050)));
        Check("44100 stereo untouched",
            false.Equals(Call(t, "IsInterleavedMono",
                0.55f, 0.97f, 2, 44100)));
        Check("pitch ratio 0.5",
            0.5f.Equals(Call(t, "CorrectedPitchRatio", true)));
        Check("duration ratio 2.0",
            2f.Equals(Call(t, "CorrectedDurationRatio", true)));
        Check("uncorrected ratios 1.0",
            1f.Equals(Call(t, "CorrectedPitchRatio", false)) &&
            1f.Equals(Call(t, "CorrectedDurationRatio", false)));
        // Gate sim: level start into black, then renders.
        Check("queue at t=0 gate closed",
            true.Equals(Call(t, "GateShouldQueue", false, 0f)));
        Check("no open: black screen (no gameplay)",
            false.Equals(Call(t, "GateShouldOpen",
                false, false, 0, 1f)));
        Check("no open: gameplay, no ship",
            false.Equals(Call(t, "GateShouldOpen",
                true, false, 5, 2f)));
        Check("no open: ship, 0 rendered frames",
            false.Equals(Call(t, "GateShouldOpen",
                true, true, 0, 2f)));
        Check("no open: ship, 1 rendered frame",
            false.Equals(Call(t, "GateShouldOpen",
                true, true, 1, 2f)));
        Check("open: ship + 2 rendered frames",
            true.Equals(Call(t, "GateShouldOpen",
                true, true, 2, 2f)));
        Check("no queue after open",
            false.Equals(Call(t, "GateShouldQueue", true, 3f)));
        Check("fail-open at 30s",
            true.Equals(Call(t, "GateShouldOpen",
                false, false, 0, 30f)));
        Check("no queue past fail-open",
            false.Equals(Call(t, "GateShouldQueue", false, 31f)));
        Console.WriteLine(fails == 0
            ? "HARNESS PASS" : "HARNESS FAILS " + fails);
        return fails == 0 ? 0 : 1;
    }
}
