// Reflection harness for tools/verify_trapdoor_sidecar.py
// (Universalization Phase 2b-3, Dec 11, 2026).
//
// Drives the SHIPPED D3Sidecar.Get() offline with fake level state
// (LevelInfo + LevelData segment count) and a captured log sink,
// then drives the shipped TrapdoorMotion gate
// (TrapdoorMotionManager.IsTrapdoorPit) against whatever data
// Get() returned (null on refusal -- the feature-off path). Same
// one-load-context compiled-exe pattern as the 2b-1/2b-2
// harnesses (see their headers for the traps).
//
// Args: <GameMod.dll> <levelName> <levelFilePath> <segmentCount>
//       <missionName|none> <gateTestsJsonPath|none>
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

public static class VerifyTrapdoorSidecarHarness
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

    private static string F(float v)
    {
        return v.ToString("R", CultureInfo.InvariantCulture);
    }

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
        string gateTestsPath = args[5];

        Assembly asm = Assembly.LoadFrom(dll);

        string[][] fieldChecks = new string[][]
        {
            new string[] { "GameMod.TrapdoorMotionManager", "kStartPitPos" },
            new string[] { "GameMod.TrapdoorMotionManager", "kKeyPitPos" },
            new string[] { "GameMod.TrapdoorMotionManager", "kTowerPitPos" },
        };
        foreach (string tn in new string[]
                 {
                     "GameMod.D3Sidecar",
                     "GameMod.TrapdoorMotionManager",
                     "GameMod.TrapdoorCycle",
                     "GameMod.LaserLookSound",
                 })
        {
            Type t = asm.GetType(tn);
            Console.WriteLine("TYPE " + tn + " present=" + (t != null));
        }
        foreach (string[] fc in fieldChecks)
        {
            Type t = asm.GetType(fc[0]);
            FieldInfo f = t == null ? null : t.GetField(fc[1], Flags);
            Console.WriteLine("FIELD " + fc[0] + " " + fc[1] +
                " present=" + (f != null));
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
        // TrapdoorCycle keyframe tables read back (2c model data).
        Type cycle = asm.GetType("GameMod.TrapdoorCycle");
        if (cycle != null)
        {
            foreach (string fn in new string[]
                     { "kTimes", "kSm2Angles", "kSm3Angles" })
            {
                FieldInfo f = cycle.GetField(fn, Flags);
                float[] vals = f == null ? null
                    : (float[])f.GetValue(null);
                Console.WriteLine("KEYFRAMES " + fn + " " +
                    (vals == null ? "MISSING"
                        : string.Join(",", Array.ConvertAll(vals,
                            delegate(float v) { return F(v); }))));
            }
        }

        Type sidecarType = asm.GetType("GameMod.D3Sidecar");
        if (sidecarType == null)
        {
            Console.WriteLine("RESULT no-loader-type");
            Console.WriteLine("DONE");
            return 0;
        }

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
        Console.WriteLine("FAKE SegmentsLength=" +
            GameManager.m_level_data.Segments.Length);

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

        Type manager = asm.GetType("GameMod.TrapdoorMotionManager");
        MethodInfo isPit = manager == null ? null
            : manager.GetMethod("IsTrapdoorPit", Flags);
        Console.WriteLine("GATE isTrapdoorPit=" + (isPit != null));

        if (gateTestsPath != "none" && File.Exists(gateTestsPath) &&
            isPit != null)
        {
            JArray tests = JArray.Parse(File.ReadAllText(gateTestsPath));
            foreach (JObject test in tests)
            {
                Vector3 pos = new Vector3(
                    (float)test["x"], (float)test["y"], (float)test["z"]);
                object gate = null;
                string gThrew = null;
                try
                {
                    gate = isPit.Invoke(null, new object[] { data, pos });
                }
                catch (Exception ex) { gThrew = ex.ToString(); }
                Console.WriteLine("GATETEST " + (string)test["label"] +
                    " isPit=" + gate +
                    " threw=" + (gThrew != null));
                if (gThrew != null)
                    Console.WriteLine("GATETEST_DETAIL " + gThrew);
            }
        }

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
            System.Collections.IList pits =
                (System.Collections.IList)dt.GetField("Pits", Flags)
                    .GetValue(data);
            Console.WriteLine("DATA PitCount=" + pits.Count);
            foreach (object rec in pits)
            {
                Type rt = rec.GetType();
                Vector3 pos = (Vector3)rt.GetField("Pos", Flags)
                    .GetValue(rec);
                Console.WriteLine("PIT " + F(pos.x) + " " + F(pos.y) +
                    " " + F(pos.z) +
                    " seg=" + rt.GetField("Segnum", Flags).GetValue(rec) +
                    " mine=" + rt.GetField("MineIndex", Flags)
                        .GetValue(rec) +
                    " d3type=" +
                    (rt.GetField("D3Type", Flags).GetValue(rec)
                        ?? "<null>"));
            }
        }
        Console.WriteLine("DONE");
        return 0;
    }
}
