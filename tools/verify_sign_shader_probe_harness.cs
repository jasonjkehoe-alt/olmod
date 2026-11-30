// verify_sign_shader_probe_harness.cs -- drives the SHIPPED
// ScreenProbePatch SignShader code from the real built/staged
// GameMod.dll (no Unity engine needed: only the probe's pure
// static methods are invoked, and only metadata is inspected for
// the hook).
//
// Usage: harness.exe <GameMod.dll> <cases.txt>
// Cases file: one case per line, pipe-separated, first field is the
// case type:
//   K|<keywords|null|empty>|<expected>   ShaderKeywordsString
//       ("null" = null array, "empty" = zero-length array,
//       otherwise a comma-joined keyword list)
//   G|<x>|<y>|<expected>                 FmtVec2
//   S|<when>|<obj>|<slot>|<mat>|<tex>|<shader>|<keywords>|<rq>
//     |<mode>|<zwrite>|<scale>|<offset>|<color>|<emColor>
//                                         FormatSignShaderLine
//   T|<when>|<mat>|<tex>|<shader>|<keywords>|<rq>|<mode>
//     |<zwrite>|<scale>|<offset>|<color>|<emColor>|<objects>
//                                         FormatSignShaderMatLine
//   M|<matName>|<texName>|<expectedBool>  IsScreenMaterial
// Output lines (stdout):
//   HOOK patchType=found|missing postfix=found|missing
//   HOOK attrData=<...>|unreadable
//   KW <spec> => <result>
//   VEC2 <x>|<y> => <result>
//   LINE <assembled [SignShader] SHADER line>
//   MATLINE <assembled [SignShader] MAT line>
//   MATCH <mat>|<tex> => True|False
// Exit code 0 on success, 1 on any load/invoke failure.
using System;
using System.Globalization;
using System.IO;
using System.Reflection;

public static class SignShaderProbeHarness
{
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
        // The hook: the nested HarmonyPatch type + its Postfix method
        // must exist in the COMPILED dll (the attribute itself is
        // checked from source + dll strings by the verifier; the
        // flight log is the final proof the postfix fires).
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
        MethodInfo keywords = probe.GetMethod("ShaderKeywordsString",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo vec2 = probe.GetMethod("FmtVec2",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo format = probe.GetMethod("FormatSignShaderLine",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo formatMat = probe.GetMethod("FormatSignShaderMatLine",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo isScreen = probe.GetMethod("IsScreenMaterial",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (keywords == null || vec2 == null || format == null
            || formatMat == null || isScreen == null)
        {
            Console.WriteLine("METHODS FAILED: ShaderKeywordsString=" + (keywords != null)
                + " FmtVec2=" + (vec2 != null)
                + " FormatSignShaderLine=" + (format != null)
                + " FormatSignShaderMatLine=" + (formatMat != null)
                + " IsScreenMaterial=" + (isScreen != null));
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
                if (p[0] == "K" && p.Length == 3)
                {
                    string[] kw = null;
                    if (p[1] == "null")
                        kw = null;
                    else if (p[1] == "empty")
                        kw = new string[0];
                    else
                        kw = p[1].Split(',');
                    string r = (string)keywords.Invoke(null, new object[] { kw });
                    Console.WriteLine("KW " + p[1] + " => " + r);
                }
                else if (p[0] == "G" && p.Length == 4)
                {
                    float x = float.Parse(p[1], CultureInfo.InvariantCulture);
                    float y = float.Parse(p[2], CultureInfo.InvariantCulture);
                    string r = (string)vec2.Invoke(null, new object[] { x, y });
                    Console.WriteLine("VEC2 " + p[1] + "|" + p[2] + " => " + r);
                }
                else if (p[0] == "S" && p.Length == 15)
                {
                    string r = (string)format.Invoke(null, new object[] {
                        p[1], p[2], int.Parse(p[3]), p[4], p[5], p[6], p[7], p[8],
                        p[9], p[10], p[11], p[12], p[13], p[14] });
                    Console.WriteLine("LINE " + r);
                }
                else if (p[0] == "T" && p.Length == 14)
                {
                    string r = (string)formatMat.Invoke(null, new object[] {
                        p[1], p[2], p[3], p[4], p[5], p[6], p[7], p[8],
                        p[9], p[10], p[11], p[12], int.Parse(p[13]) });
                    Console.WriteLine("MATLINE " + r);
                }
                else if (p[0] == "M" && p.Length == 4)
                {
                    bool r = (bool)isScreen.Invoke(null, new object[] { p[1], p[2] });
                    Console.WriteLine("MATCH " + p[1] + "|" + p[2] + " => " + r);
                }
                else
                {
                    Console.WriteLine("CASE SKIPPED (bad shape): " + raw);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("CASE FAILED: " + raw + " : " + ex.Message);
                return 1;
            }
        }
        return 0;
    }
}
