// verify_screens_runtime_probe_harness.cs -- drives the SHIPPED
// ScreenProbePatch code from the real built/staged GameMod.dll (no
// Unity engine needed: only the probe's pure static methods are
// invoked, and only metadata is inspected for the hook).
//
// Usage: harness.exe <GameMod.dll> <cases.txt>
// Cases file: one case per line, pipe-separated, first field is the
// case type:
//   M|<matName>|<texName>|<expectedBool>   IsScreenMaterial
//   E|<matName>|<texName>|<expectedTex>    ExpectedTexture
//   V|<texName>|<expectedTex>|<verdict>    DecisiveReading
//   F|<obj>|<slot>|<mat>|<shader>|<tex>|<emMap>|<color>|<emColor>
//     |<rq>|<active>|<enabled>|<visible>|<emission>|<texSize>
//     |<parentChain>|<expectedTex>|<verdict>   FormatScreenLine
// Output lines (stdout):
//   HOOK patchType=found|missing postfix=found|missing
//   HOOK attrData=<...>|unreadable
//   MATCH <mat>|<tex> => True|False
//   EXPECTED <mat>|<tex> => <expected>
//   VERDICT <tex>|<expected> => <verdict>
//   LINE <assembled [SCREEN PROBE] line>
// Exit code 0 on success, 1 on any load/invoke failure.
using System;
using System.IO;
using System.Reflection;

public static class ProbeHarness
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
        MethodInfo isScreen = probe.GetMethod("IsScreenMaterial",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo expectedTex = probe.GetMethod("ExpectedTexture",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo decisive = probe.GetMethod("DecisiveReading",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo format = probe.GetMethod("FormatScreenLine",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (isScreen == null || expectedTex == null || decisive == null || format == null)
        {
            Console.WriteLine("METHODS FAILED: IsScreenMaterial=" + (isScreen != null)
                + " ExpectedTexture=" + (expectedTex != null)
                + " DecisiveReading=" + (decisive != null)
                + " FormatScreenLine=" + (format != null));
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
                if (p[0] == "M" && p.Length == 4)
                {
                    bool r = (bool)isScreen.Invoke(null, new object[] { p[1], p[2] });
                    Console.WriteLine("MATCH " + p[1] + "|" + p[2] + " => " + r);
                }
                else if (p[0] == "E" && p.Length == 4)
                {
                    string r = (string)expectedTex.Invoke(null, new object[] { p[1], p[2] });
                    Console.WriteLine("EXPECTED " + p[1] + "|" + p[2] + " => " + r);
                }
                else if (p[0] == "V" && p.Length == 4)
                {
                    string r = (string)decisive.Invoke(null, new object[] { p[1], p[2] });
                    Console.WriteLine("VERDICT " + p[1] + "|" + p[2] + " => " + r);
                }
                else if (p[0] == "F" && p.Length == 18)
                {
                    string r = (string)format.Invoke(null, new object[] {
                        p[1], int.Parse(p[2]), p[3], p[4], p[5], p[6], p[7], p[8], p[9],
                        bool.Parse(p[10]), bool.Parse(p[11]), bool.Parse(p[12]), bool.Parse(p[13]),
                        p[14], p[15], p[16], p[17] });
                    Console.WriteLine("LINE " + r);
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
