// Reflection harness for tools/verify_dataclaw_generic_console.py
// (Universal A6, Dec 11, 2026).
//
// Drives the SHIPPED D3Sidecar.Get() offline with fake level state
// (LevelInfo + LevelData segment count) and a captured log sink,
// then drives the shipped DataClawMotion VariantForConsole gate
// against whatever data Get() returned (null on refusal -- the
// feature-off path). Same one-load-context compiled-exe pattern as
// the Phase 2b-2 dataclaw/loginalarm harness.
//
// Args: <GameMod.dll> <levelName> <levelFilePath> <segmentCount>
//       <gateTestsJsonPath|none>
// Prints KEY=value lines the Python verifier asserts on. One case
// per process invocation (loader statics start fresh).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using Newtonsoft.Json.Linq;
using Overload;
using UnityEngine;

public static class VerifyDataClawGenericConsoleHarness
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
                 {
                     s_dllDir,
                     @"C:\Users\admin\olmod\GameMod",
                     Managed,
                 })
        {
            if (string.IsNullOrEmpty(dir))
                continue;
            string path = Path.Combine(dir, name);
            if (File.Exists(path))
            {
                try { return Assembly.LoadFrom(path); } catch { }
            }
        }
        return null;
    }

    private static void SetProp(object obj, string name, object value)
    {
        obj.GetType().GetProperty(name, Flags).SetValue(obj, value, null);
    }

    private static string F(float v)
    {
        return v.ToString("R", CultureInfo.InvariantCulture);
    }

    // Thin Main: register AssemblyResolve before any method that
    // references game types is JIT-compiled.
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
        string dll = args[0];
        string levelName = args[1];
        string levelPath = args[2];
        int segmentCount = int.Parse(args[3]);
        string gateTestsPath = args[4];

        Assembly asm = Assembly.LoadFrom(dll);

        Type clawTrig = asm.GetType(
            "GameMod.TriggerBase_OnTrigger_DataClawMotion");
        Type clawMotion = asm.GetType("GameMod.DataClawMotion");
        Type sidecarType = asm.GetType("GameMod.D3Sidecar");
        Console.WriteLine("TYPE clawTrig present=" + (clawTrig != null));
        Console.WriteLine("TYPE clawMotion present=" +
            (clawMotion != null));
        Console.WriteLine("TYPE sidecar present=" +
            (sidecarType != null));
        // Track durations + gate radii read back from the shipped DLL:
        // variant 3 must ride the 16 s secondary track, never the
        // 22 s Primary replay.
        if (clawMotion != null)
        {
            foreach (string fn in new string[]
                     { "kDuration", "kSecDuration" })
            {
                FieldInfo f = clawMotion.GetField(fn, Flags);
                Console.WriteLine("CONST " + fn + " " +
                    (f == null ? "MISSING"
                               : F((float)f.GetRawConstantValue())));
            }
        }
        if (clawTrig != null)
        {
            foreach (string fn in new string[]
                     { "kGateRadius", "kClawSearchRadius" })
            {
                FieldInfo f = clawTrig.GetField(fn, Flags);
                Console.WriteLine("CONST " + fn + " " +
                    (f == null ? "MISSING"
                               : F((float)f.GetRawConstantValue())));
            }
        }
        if (sidecarType == null || clawTrig == null)
        {
            Console.WriteLine("RESULT missing-type");
            Console.WriteLine("DONE");
            return 0;
        }

        // Fake level state (same construction as the 2b-2 harness).
        System.Runtime.CompilerServices.RuntimeHelpers
            .RunClassConstructor(typeof(GameManager).TypeHandle);
        System.Runtime.CompilerServices.RuntimeHelpers
            .RunClassConstructor(typeof(GameplayManager).TypeHandle);

        LevelInfo levelInfo = (LevelInfo)FormatterServices
            .GetUninitializedObject(typeof(LevelInfo));
        SetProp(levelInfo, "FileName", levelName);
        SetProp(levelInfo, "FilePath", levelPath);
        SetProp(levelInfo, "ZipPath", null);
        SetProp(levelInfo, "IsAddOn", true);
        typeof(GameplayManager).GetField("m_level_info", Flags)
            .SetValue(null, levelInfo);

        LevelData levelData = (LevelData)FormatterServices
            .GetUninitializedObject(typeof(LevelData));
        FieldInfo geometryField =
            typeof(LevelData).GetField("m_geometry", Flags);
        object geometry = FormatterServices
            .GetUninitializedObject(geometryField.FieldType);
        FieldInfo segMember =
            geometryField.FieldType.GetField("Segments", Flags);
        Array segArray = Array.CreateInstance(
            segMember.FieldType.GetElementType(), segmentCount);
        segMember.SetValue(geometry, segArray);
        geometryField.SetValue(levelData, geometry);
        FieldInfo numSegField =
            typeof(LevelData).GetField("NumSegments", Flags);
        if (numSegField != null)
            numSegField.SetValue(levelData, segmentCount);
        FieldInfo cachedPtr = typeof(UnityEngine.Object)
            .GetField("m_CachedPtr", Flags);
        if (cachedPtr != null)
            cachedPtr.SetValue(levelData, new IntPtr(1));
        GameManager.m_level_data = levelData;
        Console.WriteLine("FAKE SegmentCount=" + segmentCount);

        List<string> logs = new List<string>();
        Action<string> sink = delegate(string m) { logs.Add(m); };
        sidecarType.GetField("LogSink", Flags).SetValue(null, sink);

        MethodInfo get = sidecarType.GetMethod("Get", Flags);
        object data = null;
        object data2 = null;
        string threw = null;
        try { data = get.Invoke(null, null); }
        catch (Exception ex) { threw = ex.ToString(); }
        try { data2 = get.Invoke(null, null); }
        catch (Exception ex) { threw = ex.ToString(); }

        Console.WriteLine("THREW " + (threw != null));
        if (threw != null)
            Console.WriteLine("THREW_DETAIL " + threw);
        Console.WriteLine("RESULT null=" + (data == null) +
            " secondNull=" + (data2 == null) +
            " sameObject=" + object.ReferenceEquals(data, data2));

        MethodInfo variantFor =
            clawTrig.GetMethod("VariantForConsole", Flags);
        Console.WriteLine("GATE variantForConsole=" +
            (variantFor != null));

        if (gateTestsPath != "none" && File.Exists(gateTestsPath) &&
            variantFor != null)
        {
            JArray tests = JArray.Parse(File.ReadAllText(gateTestsPath));
            foreach (JObject test in tests)
            {
                Vector3 pos = new Vector3(
                    (float)test["x"], (float)test["y"], (float)test["z"]);
                object[] vArgs = new object[] { data, pos, false };
                object variant = null;
                string vThrew = null;
                try { variant = variantFor.Invoke(null, vArgs); }
                catch (Exception ex) { vThrew = ex.ToString(); }
                Console.WriteLine("GATETEST " + (string)test["label"] +
                    " variant=" + variant +
                    " ambiguous=" + vArgs[2] +
                    " threw=" + (vThrew != null));
                if (vThrew != null)
                    Console.WriteLine("GATETEST_DETAIL " + vThrew);
            }
        }

        foreach (string line in logs)
            Console.WriteLine("LOG " + line);
        Console.WriteLine("LOGCOUNT " + logs.Count);

        if (data != null)
        {
            Type dt = data.GetType();
            System.Collections.IList consoles =
                (System.Collections.IList)dt.GetField("Consoles", Flags)
                    .GetValue(data);
            Console.WriteLine("DATA ConsoleCount=" + consoles.Count);
            foreach (object rec in consoles)
            {
                Type rt = rec.GetType();
                Vector3 pos = (Vector3)rt.GetField("Pos", Flags)
                    .GetValue(rec);
                Console.WriteLine("CONSOLE " +
                    rt.GetField("Role", Flags).GetValue(rec) + " " +
                    (rt.GetField("Name", Flags).GetValue(rec) ?? "<null>") +
                    " " + F(pos.x) + " " + F(pos.y) + " " + F(pos.z));
            }
            System.Collections.IList claws =
                (System.Collections.IList)dt.GetField("Claws", Flags)
                    .GetValue(data);
            Console.WriteLine("DATA ClawCount=" + claws.Count);
            foreach (object rec in claws)
            {
                Type rt = rec.GetType();
                Vector3 pos = (Vector3)rt.GetField("Pos", Flags)
                    .GetValue(rec);
                Console.WriteLine("CLAW " +
                    (rt.GetField("Name", Flags).GetValue(rec) ?? "<null>") +
                    " " + F(pos.x) + " " + F(pos.y) + " " + F(pos.z));
            }
        }
        Console.WriteLine("DONE");
        return 0;
    }
}
