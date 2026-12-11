// Reflection harness for tools/verify_relentless_sidecar.py
// (Universalization Phase 2b-6, Dec 11, 2026).
// Drives shipped D3Sidecar.Get() offline with fake level state and
// captured logs, then shipped RelentlessGoblin.MatchRelentlessSpawn
// against returned data (null on refusal = feature off).
// Args: <GameMod.dll> <levelName> <levelFilePath> <segmentCount>
//       <missionName|none> <gateTestsJsonPath|none>
// Gate test: {"label","x","y","z","enemy_type"}.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using Newtonsoft.Json.Linq;
using Overload;
using UnityEngine;

public static class VerifyRelentlessSidecarHarness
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
                 { s_dllDir, @"D:\phase2b4-doorprop-wt\GameMod",
                   @"C:\Users\admin\olmod\GameMod", Managed })
        {
            if (string.IsNullOrEmpty(dir)) continue;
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

    private static string Tok(object v)
    {
        return v == null ? "<null>" : v.ToString().Replace(" ", "_");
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

        foreach (string tn in new string[]
                 { "GameMod.D3Sidecar",
                   "GameMod.Robot_set_AI_mode_RelentlessGoblin" })
        {
            Type t = asm.GetType(tn);
            Console.WriteLine("TYPE " + tn + " present=" + (t != null));
        }
        Type relentless = asm.GetType(
            "GameMod.Robot_set_AI_mode_RelentlessGoblin");
        if (relentless != null)
        {
            foreach (string fn in new string[]
                     { "kFirstGoblinSpawn", "s_firstGoblin",
                       "kMatchTolerance", "kRedirectPathfindTimer",
                       "s_relentlessRobots" })
            {
                FieldInfo f = relentless.GetField(fn, Flags);
                Console.WriteLine("FIELD Relentless " + fn +
                    " present=" + (f != null) +
                    (f != null && f.IsLiteral
                        ? " value=" + f.GetRawConstantValue() : ""));
            }
            foreach (string mn in new string[]
                     { "Prefix", "PrefixInner", "MatchRelentlessSpawn",
                       "HasSeenPlayer" })
            {
                Console.WriteLine("METHOD Relentless " + mn +
                    " present=" +
                    (relentless.GetMethod(mn, Flags) != null));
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

        MethodInfo gate = relentless == null ? null
            : relentless.GetMethod("MatchRelentlessSpawn", Flags);
        Console.WriteLine("GATE matchRelentlessSpawn=" + (gate != null));
        if (gateTestsPath != "none" && File.Exists(gateTestsPath))
        {
            JArray tests = JArray.Parse(File.ReadAllText(gateTestsPath));
            foreach (JObject test in tests)
            {
                Vector3 pos = new Vector3(
                    (float)test["x"], (float)test["y"], (float)test["z"]);
                string enemy = (string)test["enemy_type"];
                object rec = null;
                object[] invokeArgs = new object[]
                    { data, pos, enemy, false };
                string gThrew = null;
                try
                {
                    if (gate != null)
                        rec = gate.Invoke(null, invokeArgs);
                }
                catch (Exception ex) { gThrew = ex.ToString(); }
                string name = "<null>";
                if (rec != null)
                    name = Tok(rec.GetType().GetField("Name", Flags)
                        .GetValue(rec));
                Console.WriteLine("GATETEST " + (string)test["label"] +
                    " match=" + (rec != null) +
                    " name=" + name +
                    " ambiguous=" + invokeArgs[3] +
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
            FieldInfo spawnsField =
                dt.GetField("RelentlessSpawns", Flags);
            if (spawnsField == null)
            {
                Console.WriteLine("DATA RelentlessCount=MISSING");
            }
            else
            {
                System.Collections.IList spawns =
                    (System.Collections.IList)spawnsField.GetValue(data);
                Console.WriteLine("DATA RelentlessCount=" + spawns.Count);
                foreach (object rec in spawns)
                {
                    Type rt = rec.GetType();
                    Vector3 pos = (Vector3)rt.GetField("Pos", Flags)
                        .GetValue(rec);
                    Console.WriteLine("SPAWN " + F(pos.x) + " " +
                        F(pos.y) + " " + F(pos.z) +
                        " name=" + Tok(rt.GetField("Name", Flags)
                            .GetValue(rec)) +
                        " seg=" + rt.GetField("Segnum", Flags)
                            .GetValue(rec) +
                        " enemy=" + Tok(rt.GetField("EnemyType", Flags)
                            .GetValue(rec)) +
                        " d3=" + rt.GetField("D3Index", Flags)
                            .GetValue(rec));
                }
            }
        }
        Console.WriteLine("DONE");
        return 0;
    }
}
