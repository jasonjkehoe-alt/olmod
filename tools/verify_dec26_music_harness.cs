using System;
using System.IO;
using System.Reflection;

// Harness: Dec 26 2026 two-track music. Drives shipped DLL
// pure laws (D3Music.NextCombat hysteresis, CrossfadeGains,
// DuckedGain) + ScriptStateCore store music serialize/restore
// roundtrip (region + combat, old-save soft-compat).
// Bad control = live CED DLL 77bae218 (no D3Music type,
// MusicCombat field absent): must FAIL.
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }

    static Assembly asm;
    static object CallStatic(Type t, string name,
        params object[] args)
    {
        MethodInfo m = t.GetMethod(name,
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static);
        if (m == null)
        {
            Check("method " + t.Name + "." + name, false);
            return null;
        }
        return m.Invoke(null, args);
    }

    static int Main(string[] args)
    {
        string dll = args[0];
        string dir = Path.GetDirectoryName(
            Path.GetFullPath(dll));
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string name = new AssemblyName(e.Name).Name;
            string p = Path.Combine(dir, name + ".dll");
            if (File.Exists(p)) return Assembly.LoadFrom(p);
            string managed = @"C:\Program Files (x86)\Steam" +
                @"\steamapps\common\Overload\Overload_Data" +
                @"\Managed\" + name + ".dll";
            return File.Exists(managed)
                ? Assembly.LoadFrom(managed) : null;
        };
        asm = Assembly.LoadFrom(dll);
        Type music = asm.GetType("GameMod.D3Music");
        Check("D3Music type present", music != null);
        if (music != null)
        {
            // Hysteresis: brief engagement no enter; sustained
            // enter; brief peace no exit; peace timer exit.
            Check("no enter brief",
                !(bool)CallStatic(music, "NextCombat",
                    false, 0.5f, 0f, 0.75f, 8f));
            Check("enter sustained",
                (bool)CallStatic(music, "NextCombat",
                    false, 0.75f, 0f, 0.75f, 8f));
            Check("no exit brief peace",
                (bool)CallStatic(music, "NextCombat",
                    true, 0f, 7.9f, 0.75f, 8f));
            Check("exit peace timer",
                !(bool)CallStatic(music, "NextCombat",
                    true, 0f, 8f, 0.75f, 8f));
            // Crossfade equal-power midpoint.
            MethodInfo xf = music.GetMethod("CrossfadeGains",
                BindingFlags.NonPublic | BindingFlags.Static);
            object[] xargs = new object[] { 0.5f, 0f, 0f };
            xf.Invoke(null, xargs);
            float og = (float)xargs[1], ig = (float)xargs[2];
            Check("crossfade midpoint equal power",
                Math.Abs(og - 0.7071f) < 0.001f &&
                Math.Abs(ig - 0.7071f) < 0.001f);
            Check("duck gain",
                Math.Abs((float)CallStatic(music,
                    "DuckedGain", 0.8f, true, 0.35f) -
                    0.28f) < 0.0001f);
            Check("no duck gain",
                Math.Abs((float)CallStatic(music,
                    "DuckedGain", 0.8f, false, 0.35f) -
                    0.8f) < 0.0001f);
        }
        // Store roundtrip region+combat + old-save compat.
        Type core = asm.GetType("GameMod.ScriptStateCore");
        Type storeT = core.GetNestedType("Store");
        object store = Activator.CreateInstance(storeT);
        FieldInfo regionF = storeT.GetField("MusicRegion");
        FieldInfo combatF = storeT.GetField("MusicCombat");
        Check("MusicCombat field present", combatF != null);
        if (combatF != null)
        {
            regionF.SetValue(store, 3);
            combatF.SetValue(store, true);
            string text = (string)CallStatic(core,
                "Serialize", store, 0f);
            Check("serialize music line",
                text.Contains("music 3 1"));
            object back = CallStatic(core, "Restore", text);
            Check("restore region",
                (int)regionF.GetValue(back) == 3);
            Check("restore combat",
                (bool)combatF.GetValue(back));
            object old = CallStatic(core, "Restore",
                "music 2\n");
            Check("old save region-only compat",
                (int)regionF.GetValue(old) == 2 &&
                !(bool)combatF.GetValue(old));
        }
        Console.WriteLine(fails == 0
            ? "HARNESS PASS fails=0"
            : "HARNESS FAIL fails=" + fails);
        return fails == 0 ? 0 : 1;
    }
}
