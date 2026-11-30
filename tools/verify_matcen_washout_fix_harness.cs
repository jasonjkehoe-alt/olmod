// Harness for the matcen wash-out fix verifier.
//
// Calls the SHIPPED GameMod.GlowColorMath.HueMatchedGlowColor
// (a pure static method: float[] from 3 floats, no Unity types) via
// reflection against a real built GameMod.dll, so the verifier can
// compare the DLL's actual output against an independently computed
// expectation. Prints one GLOW line per case; exit 0 on completion,
// exit 2 if the type/method is missing, exit 1 on any other failure.
//
// No UnityEngine references — GlowColorMath is Unity-free by design
// (kGlowPeak is a plain float const, no Unity static fields), so no
// Unity assembly is ever loaded. That is the whole point of the
// helper class: a call on TextureMotionManager would run its type
// initializer, which constructs UnityEngine.Color fields.
//
// Usage: harness.exe <GameMod.dll> <label:r,g,b> [<label:r,g,b> ...]
//   label  texture name (or "control-black" / "control-red" / ...)
//   r,g,b  the texture mean colour, 0-1 per channel
// Output per case:
//   GLOW <label> mean=(r,g,b) glow=(r,g,b) peak=<max channel>
using System;
using System.IO;
using System.Reflection;

public class VerifyMatcenWashoutFixHarness
{
    public static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: harness.exe <GameMod.dll> <label:r,g,b> [<label:r,g,b> ...]");
            return 1;
        }
        string dllPath = args[0];
        if (!File.Exists(dllPath))
        {
            Console.Error.WriteLine("DLL not found: " + dllPath);
            return 1;
        }
        Assembly asm;
        try { asm = Assembly.LoadFrom(dllPath); }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Assembly.LoadFrom failed: " + ex.Message);
            return 1;
        }
        Type t = asm.GetType("GameMod.GlowColorMath");
        if (t == null)
        {
            Console.Error.WriteLine("MISSING: GameMod.GlowColorMath");
            return 2;
        }
        MethodInfo m = t.GetMethod("HueMatchedGlowColor");
        if (m == null)
        {
            Console.Error.WriteLine("MISSING: GlowColorMath.HueMatchedGlowColor");
            return 2;
        }
        if (!m.IsStatic || !m.IsPublic)
        {
            Console.Error.WriteLine("HueMatchedGlowColor is not public static");
            return 2;
        }
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            int colon = arg.IndexOf(':');
            if (colon < 0) { Console.Error.WriteLine("bad case: " + arg); return 1; }
            string label = arg.Substring(0, colon);
            string[] parts = arg.Substring(colon + 1).Split(',');
            if (parts.Length != 3) { Console.Error.WriteLine("bad case: " + arg); return 1; }
            float r, g, b;
            if (!float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out r) ||
                !float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out g) ||
                !float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out b))
            { Console.Error.WriteLine("bad numbers: " + arg); return 1; }
            object result;
            try { result = m.Invoke(null, new object[] { r, g, b }); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("HueMatchedGlowColor threw: " + ex.Message);
                return 1;
            }
            float[] glow = result as float[];
            if (glow == null || glow.Length != 3)
            {
                Console.Error.WriteLine("HueMatchedGlowColor returned non-float[3]");
                return 1;
            }
            float peak = Math.Max(glow[0], Math.Max(glow[1], glow[2]));
            Console.WriteLine("GLOW {0} mean=({1:R},{2:R},{3:R}) glow=({4:R},{5:R},{6:R}) peak={7:R}",
                label, r, g, b, glow[0], glow[1], glow[2], peak);
        }
        return 0;
    }
}
