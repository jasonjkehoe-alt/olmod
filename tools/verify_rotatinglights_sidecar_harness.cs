// Reflection harness for tools/verify_rotatinglights_sidecar.py
// (Universalization Phase 2b-7, Dec 11, 2026).
// Drives shipped D3Sidecar.Get() offline with fake level state and
// captured logs, then shipped RotatingLight.ClassifyOutdoor against
// the returned data (null on refusal = feature off), plus the
// LoginAlarm interface surface RotatingLights rides.
// Args: <GameMod.dll> <levelName> <levelFilePath> <segmentCount>
//       <missionName|none> <gateTestsJsonPath|none>
// Gate test: {"label","x","y","z","sizes":[[sx,sy,sz],...]} where
// sizes are the AABB sizes of segments containing the position.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using Newtonsoft.Json.Linq;
using Overload;
using UnityEngine;

public static class VerifyRotatingLightsSidecarHarness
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
                 { "GameMod.D3Sidecar", "GameMod.RotatingLight",
                   "GameMod.GameplayManager_StartLevel_RotatingLights",
                   "GameMod.LoginAlarmState", "GameMod.LoginAlarmAudio" })
        {
            Type t = asm.GetType(tn);
            Console.WriteLine("TYPE " + tn + " present=" + (t != null));
        }
        Type rotating = asm.GetType("GameMod.RotatingLight");
        if (rotating != null)
        {
            foreach (string fn in new string[]
                     { "kOutdoorMaxX", "kDegreesPerSecond",
                       "kLightRange", "kLightSpotAngle",
                       "kLightIntensity" })
            {
                FieldInfo f = rotating.GetField(fn, Flags);
                Console.WriteLine("FIELD Rotating " + fn +
                    " present=" + (f != null) +
                    (f != null && f.IsLiteral
                        ? " value=" + Convert.ToString(
                            f.GetRawConstantValue(),
                            CultureInfo.InvariantCulture) : ""));
            }
            foreach (string mn in new string[]
                     { "ClassifyOutdoor", "ContainingSegmentSizes",
                       "IsOutdoorAt", "LensShouldBeRed", "Start",
                       "Update" })
            {
                Console.WriteLine("METHOD Rotating " + mn +
                    " present=" +
                    (rotating.GetMethod(mn, Flags) != null));
            }
            // Lens truth table (pure): red exactly when indoor alarm
            // light is on; outdoor never; non-login indoor always.
            MethodInfo lens = rotating.GetMethod(
                "LensShouldBeRed", Flags);
            if (lens != null)
            {
                foreach (bool outdoor in new bool[] { false, true })
                foreach (bool login in new bool[] { false, true })
                foreach (bool alarm in new bool[] { false, true })
                {
                    object red = lens.Invoke(null, new object[]
                        { outdoor, login, alarm });
                    Console.WriteLine("LENS outdoor=" + outdoor +
                        " login=" + login + " alarm=" + alarm +
                        " red=" + red);
                }
            }
        }
        // LoginAlarm interface RotatingLights rides: must stay intact.
        Type alarmState = asm.GetType("GameMod.LoginAlarmState");
        if (alarmState != null)
        {
            foreach (string pn in new string[] { "LoginLevel", "AlarmOn" })
            {
                Console.WriteLine("PROP LoginAlarmState " + pn +
                    " present=" +
                    (alarmState.GetProperty(pn, Flags) != null));
            }
            MethodInfo pulse = alarmState.GetMethod(
                "PulseTriangle", Flags);
            Console.WriteLine("METHOD LoginAlarmState PulseTriangle" +
                " present=" + (pulse != null));
            if (pulse != null)
            {
                foreach (float t in new float[]
                         { 0f, 0.5f, 1f, 1.5f, 2f })
                {
                    object v = pulse.Invoke(null,
                        new object[] { t });
                    Console.WriteLine("PULSE t=" + F(t) + " v=" +
                        F(Convert.ToSingle(v,
                            CultureInfo.InvariantCulture)));
                }
            }
        }
        Type alarmAudio = asm.GetType("GameMod.LoginAlarmAudio");
        if (alarmAudio != null)
        {
            Console.WriteLine("METHOD LoginAlarmAudio StartSirenOn" +
                " present=" +
                (alarmAudio.GetMethod("StartSirenOn", Flags) != null));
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

        MethodInfo gate = rotating == null ? null
            : rotating.GetMethod("ClassifyOutdoor", Flags);
        Console.WriteLine("GATE classifyOutdoor=" + (gate != null));
        if (gateTestsPath != "none" && File.Exists(gateTestsPath))
        {
            JArray tests = JArray.Parse(File.ReadAllText(gateTestsPath));
            foreach (JObject test in tests)
            {
                Vector3 pos = new Vector3(
                    (float)test["x"], (float)test["y"], (float)test["z"]);
                List<Vector3> sizes = new List<Vector3>();
                JArray sizeArray = test["sizes"] as JArray;
                if (sizeArray != null)
                {
                    foreach (JArray s in sizeArray)
                        sizes.Add(new Vector3((float)s[0],
                            (float)s[1], (float)s[2]));
                }
                object result = false;
                string gThrew = null;
                try
                {
                    if (gate != null)
                        result = gate.Invoke(null, new object[]
                            { data, pos, sizes.ToArray() });
                }
                catch (Exception ex) { gThrew = ex.ToString(); }
                Console.WriteLine("GATETEST " + (string)test["label"] +
                    " outdoor=" + result +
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
            FieldInfo boundsField =
                dt.GetField("TerrainBounds", Flags);
            if (boundsField == null)
            {
                Console.WriteLine("DATA TerrainBounds=MISSING");
            }
            else
            {
                object bounds = boundsField.GetValue(data);
                if (bounds == null)
                {
                    Console.WriteLine("DATA TerrainBounds=null");
                }
                else
                {
                    Type bt = bounds.GetType();
                    Vector3 mn = (Vector3)bt.GetField("Min", Flags)
                        .GetValue(bounds);
                    Vector3 mx = (Vector3)bt.GetField("Max", Flags)
                        .GetValue(bounds);
                    Console.WriteLine("BOUNDS " + F(mn.x) + " " +
                        F(mn.y) + " " + F(mn.z) + " " + F(mx.x) +
                        " " + F(mx.y) + " " + F(mx.z) +
                        " cubes=" + bt.GetField(
                            "TerrainCubeCount", Flags).GetValue(bounds));
                }
            }
        }
        Console.WriteLine("DONE");
        return 0;
    }
}
