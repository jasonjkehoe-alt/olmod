// Reflection harness for tools/verify_swatter_sidecar.py
// (Universalization Phase 2b-1, Dec 11, 2026).
//
// Drives the SHIPPED D3Sidecar.Get() offline with fake level state
// (LevelInfo + LevelData segment count) and a captured log sink,
// because UnityEngine.Debug.Log cannot run outside the game. A
// compiled exe (not PowerShell) so every assembly loads in one
// context: diagnosed Dec 11, the PS harness saw a duplicated
// Assembly-CSharp load context where reflection-set static state
// was invisible to compiled reads.
//
// Args: <GameMod.dll> <levelName> <levelFilePath> <segmentCount>
//       <missionName|none> <matchTestsJsonPath|none>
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

public static class VerifySwatterSidecarHarness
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
        // The GameMod build output dir carries copy-local
        // reference DLLs (Assembly-CSharp.dll etc.) and GameMod's
        // own references probe its directory first, so the harness
        // must bind to those same copies or static state splits
        // across two GameManager types (diagnosed Dec 11:
        // harness-set m_level_data invisible to the loader, in
        // both directions). Managed is the fallback (live DLL dir
        // has no copies). Do NOT preload Managed assemblies: that
        // reintroduces the second copy.
        foreach (string dir in new string[]
                 {
                     s_dllDir,
                     @"D:\phase2b1-swatter-wt\GameMod",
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
        string missionName = args[4];
        string matchTestsPath = args[5];

        Assembly asm = Assembly.LoadFrom(dll);

        // Static type/field inventory (literals-gone + laser slots).
        foreach (string tn in new string[]
                 {
                     "GameMod.D3Sidecar", "GameMod.SwatterAim",
                     "GameMod.RobotManager_ReadPresetData_SwatterHp",
                     "GameMod.LaserLookSound",
                 })
        {
            Type t = asm.GetType(tn);
            Console.WriteLine("TYPE " + tn + " present=" + (t != null));
            if (t != null)
            {
                FieldInfo f = t.GetField("kSwatterPositions", Flags);
                Console.WriteLine("FIELD " + tn +
                    " kSwatterPositions present=" + (f != null));
            }
        }
        Type laser = asm.GetType("GameMod.LaserLookSound");
        if (laser != null)
        {
            foreach (string fn in new string[]
                     {
                         "kSlotHigh1", "kSlotHigh2", "kSlotHigh3",
                         "kSlotLow1", "kSlotLow2", "kSlotLow3", "kSlotMid",
                     })
            {
                FieldInfo f = laser.GetField(fn, Flags);
                Console.WriteLine("SLOT " + fn + " " +
                    (f == null ? "MISSING"
                               : f.GetRawConstantValue().ToString()));
            }
        }

        Type sidecarType = asm.GetType("GameMod.D3Sidecar");
        if (sidecarType == null)
        {
            Console.WriteLine("RESULT no-loader-type");
            Console.WriteLine("DONE");
            return 0;
        }

        // Fake level state. Static constructors first, so compiled
        // field access in the loader cannot wipe the fake state.
        System.Runtime.CompilerServices.RuntimeHelpers
            .RunClassConstructor(typeof(GameManager).TypeHandle);
        System.Runtime.CompilerServices.RuntimeHelpers
            .RunClassConstructor(typeof(GameplayManager).TypeHandle);

        // LevelInfo/Mission properties have private setters; set
        // them through reflection (the fake state is the point).
        LevelInfo levelInfo = (LevelInfo)FormatterServices
            .GetUninitializedObject(typeof(LevelInfo));
        SetProp(levelInfo, "FileName", levelName);
        SetProp(levelInfo, "FilePath", levelPath);
        SetProp(levelInfo, "ZipPath", null);
        SetProp(levelInfo, "IsAddOn", true);
        if (missionName != "none")
        {
            Mission mission = (Mission)FormatterServices
                .GetUninitializedObject(typeof(Mission));
            SetProp(mission, "FileName", missionName);
            SetProp(levelInfo, "Mission", mission);
        }
        typeof(GameplayManager).GetField("m_level_info", Flags)
            .SetValue(null, levelInfo);
        Console.WriteLine("FAKE IsMultiplayer=" +
            GameplayManager.IsMultiplayer);
        Console.WriteLine("FAKE LevelFileName=" +
            GameplayManager.Level.FileName);

        // LevelData with a Segments array of the requested length
        // (elements stay null; the loader only reads Length).
        // LevelData.Segments is a get-only property delegating to
        // m_geometry (LevelGeometry).Segments, a plain field.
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
        // LevelData is a UnityEngine.Object: an uninitialized
        // shell compares == null through Unity's overloaded
        // equality (fake null, no native counterpart), which the
        // loader correctly treats as "geometry not ready". Give
        // the shell a nonzero cached native pointer so it reads
        // as a live object, as it would in game.
        FieldInfo cachedPtr = typeof(UnityEngine.Object)
            .GetField("m_CachedPtr", Flags);
        if (cachedPtr != null)
            cachedPtr.SetValue(levelData, new IntPtr(1));
        GameManager.m_level_data = levelData;
        Console.WriteLine("FAKE SegmentCount=" + segmentCount);
        Console.WriteLine("FAKE SegmentsLength=" +
            GameManager.m_level_data.Segments.Length);

        // Captured log sink.
        List<string> logs = new List<string>();
        Action<string> sink = delegate(string m) { logs.Add(m); };
        sidecarType.GetField("LogSink", Flags).SetValue(null, sink);

        MethodInfo get = sidecarType.GetMethod("Get", Flags);
        object data = null;
        object data2 = null;
        string threw = null;
        try { data = get.Invoke(null, null); }
        catch (Exception ex) { threw = ex.ToString(); }
        // Second call: cached result, no second log line.
        try { data2 = get.Invoke(null, null); }
        catch (Exception ex) { threw = ex.ToString(); }

        Console.WriteLine("THREW " + (threw != null));
        if (threw != null)
            Console.WriteLine("THREW_DETAIL " + threw);
        Console.WriteLine("RESULT null=" + (data == null) +
            " secondNull=" + (data2 == null) +
            " sameObject=" + object.ReferenceEquals(data, data2));
        foreach (string line in logs)
            Console.WriteLine("LOG " + line);
        Console.WriteLine("LOGCOUNT " + logs.Count);

        if (data != null)
        {
            Type dt = data.GetType();
            Console.WriteLine("DATA LevelTag=" +
                dt.GetField("LevelTag", Flags).GetValue(data));
            Console.WriteLine("DATA SegmentCount=" +
                dt.GetField("SegmentCount", Flags).GetValue(data));
            Console.WriteLine("DATA SpHashVerified=" +
                dt.GetField("SpHashVerified", Flags).GetValue(data));
            System.Collections.IList swatters =
                (System.Collections.IList)dt.GetField("Swatters", Flags)
                    .GetValue(data);
            Console.WriteLine("DATA SwatterCount=" + swatters.Count);
            foreach (object rec in swatters)
            {
                Type rt = rec.GetType();
                Vector3 pos = (Vector3)rt.GetField("Pos", Flags)
                    .GetValue(rec);
                Console.WriteLine("SWATTER " +
                    pos.x.ToString("R", CultureInfo.InvariantCulture) +
                    " " +
                    pos.y.ToString("R", CultureInfo.InvariantCulture) +
                    " " +
                    pos.z.ToString("R", CultureInfo.InvariantCulture) +
                    " " + rt.GetField("EnemyType", Flags).GetValue(rec) +
                    " seg=" + rt.GetField("Segnum", Flags).GetValue(rec));
            }
            if (matchTestsPath != "none" && File.Exists(matchTestsPath))
            {
                JArray tests = JArray.Parse(
                    File.ReadAllText(matchTestsPath));
                MethodInfo match = dt.GetMethod("MatchesSwatter", Flags);
                foreach (JObject test in tests)
                {
                    Vector3 pos = new Vector3(
                        (float)test["x"], (float)test["y"],
                        (float)test["z"]);
                    object[] callArgs = new object[]
                    {
                        pos, (string)test["type"], (float)test["tol"],
                        false,
                    };
                    object result = match.Invoke(data, callArgs);
                    Console.WriteLine("MATCH " + (string)test["label"] +
                        " result=" + result +
                        " ambiguous=" + callArgs[3]);
                }
            }
        }
        Console.WriteLine("DONE");
        return 0;
    }
}
