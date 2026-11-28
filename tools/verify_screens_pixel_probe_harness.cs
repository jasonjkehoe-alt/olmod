// verify_screens_pixel_probe_harness.cs -- drives the SHIPPED
// ScreenProbePatch pixel code from the real built/staged GameMod.dll
// (no Unity engine needed: only the probe's pure static pixel
// methods are invoked, plus ReadTexturePixels(null) for the
// fail-open path, and only metadata is inspected for the hook and
// the resampler type).
//
// Usage: harness.exe <GameMod.dll> <cases.txt>
// Cases file: one case per line, pipe-separated, first field is the
// case type:
//   V2|<meanR>|<meanG>|<meanB>|<expected>   PixelVerdict
//   P|<base64 rgba bytes>|<w>|<h>|<readable>|<path>   AnalyzePixels
//   S|<base64 rgba bytes>|<w>|<h>   SamplesString
//   H|<base64 bytes>   Md5Hex
//   F2|<obj>|<mat>|<tex>|<size>|<readable>|<path>|<mean>|<md5>
//      |<samples with ';' as the pixel separator>|<verdict>
//      FormatPixelLine (the harness converts ';' to '|' in the
//      samples field before invoking -- '|' cannot appear in a
//      pipe-delimited case line)
//   M2|<mat>|<tex>|<objects>|<agree>|<md5>   FormatPixelMatLine
//   R|<mat>|<tex>|<size>|<readable>|<path>|<mean>|<md5>
//     |<samples with ';'>|<verdict>|<changed>   FormatResampleLine
// (No N case: ReadTexturePixels cannot be invoked outside the
// engine at all -- its body calls Unity ECalls (GetPixels32 /
// Graphics.Blit / ReadPixels), and the runtime refuses to JIT a
// method containing ECall references unless the caller is a Unity
// system module ("ECall methods must be packaged into a system
// module"). The harness therefore checks the method's PRESENCE
// only (READTEX line, no invocation). The blit fallback's SUCCESS
// is proven only by the flight log (a path=blit line with real
// pixels); the null fail-open is proven by code inspection (the
// null check precedes any Unity call in ReadTexturePixels).)
// Doubles in V2 cases are parsed with InvariantCulture.
// Output lines (stdout):
//   HOOK patchType=found|missing postfix=found|missing
//   HOOK attrData=<...>|unreadable
//   RESAMPLER type=found|missing update=found|missing
//   READTEX method=found|missing
//   VERDICT2 <meanR>|<meanG>|<meanB> => <verdict>
//   PIXELS ok=<bool> readable=<bool> path=<path> w=<w> h=<h>
//     md5=<hex> mean=<mean> samples=<samples> verdict=<verdict>
//   SAMPLES <samples string>
//   MD5 <hex>
//   LINE2 <assembled [PIXEL PROBE] PIXELS line>
//   MATLINE <assembled [PIXEL PROBE] MAT line>
//   RESAMPLELINE <assembled [PIXEL PROBE] RESAMPLE line>
// Exit code 0 on success, 1 on any load/invoke failure.
using System;
using System.Globalization;
using System.IO;
using System.Reflection;

public static class PixelProbeHarness
{
    private static string GetField(object obj, string name)
    {
        if (obj == null)
            return "?";
        FieldInfo f = obj.GetType().GetField(name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null)
            return "?";
        object v = f.GetValue(obj);
        if (v == null)
            return "null";
        return v.ToString();
    }

    public static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("usage: harness.exe <GameMod.dll> <cases.txt>");
            return 1;
        }
        string dllPath = args[0];
        string casesPath = args[1];
        Assembly asm;
        try
        {
            asm = Assembly.LoadFrom(dllPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine("LOAD FAILED: " + ex.Message);
            return 1;
        }
        Type probe = asm.GetType("GameMod.ScreenProbePatch");
        if (probe == null)
        {
            Console.WriteLine("HOOK patchType=missing postfix=missing");
            Console.WriteLine("TYPE FAILED: GameMod.ScreenProbePatch not found in " + dllPath);
            return 1;
        }
        Type patch = asm.GetType("GameMod.ScreenProbePatch+StartLevelPatch");
        string patchFound = (patch != null) ? "found" : "missing";
        string postfixFound = "missing";
        if (patch != null)
        {
            MethodInfo postfix = patch.GetMethod("Postfix",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (postfix != null)
                postfixFound = "found";
        }
        Console.WriteLine("HOOK patchType=" + patchFound + " postfix=" + postfixFound);
        if (patch != null)
        {
            try
            {
                string attrSummary = "";
                foreach (CustomAttributeData cad in CustomAttributeData.GetCustomAttributes(patch))
                {
                    string one = cad.AttributeType.FullName + "(";
                    bool first = true;
                    foreach (CustomAttributeTypedArgument a in cad.ConstructorArguments)
                    {
                        if (!first)
                            one += ",";
                        first = false;
                        object v = null;
                        try { v = a.Value; } catch (Exception) { v = null; }
                        one += (v != null) ? v.ToString() : "?";
                    }
                    one += ")";
                    attrSummary += one + ";";
                }
                Console.WriteLine("HOOK attrData=" + attrSummary);
            }
            catch (Exception ex)
            {
                Console.WriteLine("HOOK attrData=unreadable (" + ex.GetType().Name + ")");
            }
        }
        Type resampler = asm.GetType("GameMod.PixelProbeResampler");
        string resamplerFound = (resampler != null) ? "found" : "missing";
        string updateFound = "missing";
        if (resampler != null)
        {
            MethodInfo update = resampler.GetMethod("Update",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (update != null)
                updateFound = "found";
        }
        Console.WriteLine("RESAMPLER type=" + resamplerFound + " update=" + updateFound);
        MethodInfo verdict = probe.GetMethod("PixelVerdict",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo analyze = probe.GetMethod("AnalyzePixels",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo samples = probe.GetMethod("SamplesString",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo md5hex = probe.GetMethod("Md5Hex",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo formatPixel = probe.GetMethod("FormatPixelLine",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo formatMat = probe.GetMethod("FormatPixelMatLine",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo formatResample = probe.GetMethod("FormatResampleLine",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        // ReadTexturePixels is presence-checked ONLY (never invoked):
        // its body calls Unity ECalls (GetPixels32 / Graphics.Blit /
        // ReadPixels), and the runtime refuses to JIT a method
        // containing ECall references outside a Unity system module
        // ("ECall methods must be packaged into a system module").
        // Invoking it here throws SecurityException at JIT time even
        // for a null argument, before any of its code runs. The
        // method's presence in the DLL is the most the harness can
        // prove; the blit fallback's success is flight-proven.
        MethodInfo readTex = probe.GetMethod("ReadTexturePixels",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Console.WriteLine("READTEX method=" + ((readTex != null) ? "found" : "missing"));
        if (verdict == null || analyze == null || samples == null || md5hex == null
            || formatPixel == null || formatMat == null || formatResample == null
            || readTex == null)
        {
            Console.WriteLine("METHODS FAILED: PixelVerdict=" + (verdict != null)
                + " AnalyzePixels=" + (analyze != null)
                + " SamplesString=" + (samples != null)
                + " Md5Hex=" + (md5hex != null)
                + " FormatPixelLine=" + (formatPixel != null)
                + " FormatPixelMatLine=" + (formatMat != null)
                + " FormatResampleLine=" + (formatResample != null)
                + " ReadTexturePixels=" + (readTex != null));
            return 1;
        }
        string[] lines;
        try
        {
            lines = File.ReadAllLines(casesPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine("CASES FAILED: " + ex.Message);
            return 1;
        }
        foreach (string raw in lines)
        {
            if (raw.Length == 0 || raw[0] == '#')
                continue;
            string[] p = raw.Split('|');
            try
            {
                if (p[0] == "V2" && p.Length == 5)
                {
                    double mr = double.Parse(p[1], CultureInfo.InvariantCulture);
                    double mg = double.Parse(p[2], CultureInfo.InvariantCulture);
                    double mb = double.Parse(p[3], CultureInfo.InvariantCulture);
                    string r = (string)verdict.Invoke(null, new object[] { mr, mg, mb });
                    Console.WriteLine("VERDICT2 " + p[1] + "|" + p[2] + "|" + p[3] + " => " + r);
                }
                else if (p[0] == "P" && p.Length == 6)
                {
                    byte[] bytes = Convert.FromBase64String(p[1]);
                    int w = int.Parse(p[2]);
                    int h = int.Parse(p[3]);
                    bool readable = bool.Parse(p[4]);
                    object r = analyze.Invoke(null, new object[] { bytes, w, h, readable, p[5] });
                    Console.WriteLine("PIXELS ok=" + GetField(r, "ok")
                        + " readable=" + GetField(r, "readable")
                        + " path=" + GetField(r, "path")
                        + " w=" + GetField(r, "width")
                        + " h=" + GetField(r, "height")
                        + " md5=" + GetField(r, "md5")
                        + " mean=" + GetField(r, "mean")
                        + " samples=" + GetField(r, "samples")
                        + " verdict=" + GetField(r, "verdict"));
                }
                else if (p[0] == "S" && p.Length == 4)
                {
                    byte[] bytes = Convert.FromBase64String(p[1]);
                    int w = int.Parse(p[2]);
                    int h = int.Parse(p[3]);
                    string r = (string)samples.Invoke(null, new object[] { bytes, w, h });
                    Console.WriteLine("SAMPLES " + r);
                }
                else if (p[0] == "H" && p.Length == 2)
                {
                    byte[] bytes = Convert.FromBase64String(p[1]);
                    string r = (string)md5hex.Invoke(null, new object[] { bytes });
                    Console.WriteLine("MD5 " + r);
                }
                else if (p[0] == "F2" && p.Length == 11)
                {
                    string smp = p[9].Replace(';', '|');
                    string r = (string)formatPixel.Invoke(null, new object[] {
                        p[1], p[2], p[3], p[4], bool.Parse(p[5]), p[6], p[7], p[8], smp, p[10] });
                    Console.WriteLine("LINE2 " + r);
                }
                else if (p[0] == "M2" && p.Length == 6)
                {
                    string r = (string)formatMat.Invoke(null, new object[] {
                        p[1], p[2], int.Parse(p[3]), bool.Parse(p[4]), p[5] });
                    Console.WriteLine("MATLINE " + r);
                }
                else if (p[0] == "R" && p.Length == 11)
                {
                    string smp = p[8].Replace(';', '|');
                    string r = (string)formatResample.Invoke(null, new object[] {
                        p[1], p[2], p[3], bool.Parse(p[4]), p[5], p[6], p[7],
                        smp, p[9], bool.Parse(p[10]) });
                    Console.WriteLine("RESAMPLELINE " + r);
                }
                else
                {
                    Console.WriteLine("CASE SKIPPED (bad shape): " + raw);
                }
            }
            catch (Exception ex)
            {
                string msg = ex.Message;
                Exception inner = ex.InnerException;
                while (inner != null)
                {
                    msg += " | INNER " + inner.GetType().FullName + ": " + inner.Message;
                    inner = inner.InnerException;
                }
                Console.WriteLine("CASE FAILED: " + raw + " : " + msg);
                return 1;
            }
        }
        return 0;
    }
}
