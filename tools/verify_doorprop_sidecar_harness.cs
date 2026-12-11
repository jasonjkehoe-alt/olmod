// Reflection harness for tools/verify_doorprop_sidecar.py
// (Universalization Phase 2b-4, Dec 11, 2026).
//
// Drives the SHIPPED D3Sidecar.Get() offline with fake level state
// (LevelInfo + LevelData segment count) and a captured log sink,
// then drives the shipped DoorPropMirror gates
// (IsPropDoor / IsCovert1PropDoor / MatchMirrorDoor) against
// whatever data Get() returned (null on refusal -- the
// feature-off path), plus the pure offset/speed/leaf helpers.
// Same one-load-context compiled-exe pattern as the 2b-1..2b-3
// harnesses.
//
// Args: <GameMod.dll> <levelName> <levelFilePath> <segmentCount>
//       <missionName|none> <gateTestsJsonPath|none>
// Gate test: {"label","x","y","z","type"} -- type may be null.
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

public static class VerifyDoorPropSidecarHarness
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
                     @"D:\phase2b4-doorprop-wt\GameMod",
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

    private static string Tok(object v)
    {
        if (v == null)
            return "<null>";
        return v.ToString().Replace(" ", "_");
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
            new string[] { "GameMod.DoorPropMirror", "kFirstDoorPos" },
            new string[] { "GameMod.DoorPropMirror", "kSecondDoorPos" },
            new string[] { "GameMod.DoorPropMirror", "kCovert1FirstDoorPos" },
            new string[] { "GameMod.DoorPropMirror", "kCovert1TypeName" },
            new string[] { "GameMod.DoorPropMirror", "kCovert1MineIndex" },
            new string[] { "GameMod.DoorPropMirror", "kTravelM" },
            new string[] { "GameMod.DoorPropMirror", "kLatchOwnTravelM" },
            new string[] { "GameMod.DoorPropMirror", "kCovert1TopTravelM" },
            new string[] { "GameMod.DoorPropMirror", "kCovert1BottomTravelM" },
            new string[] { "GameMod.DoorPropMirror", "kCovert1LeftTravelM" },
            new string[] { "GameMod.DoorPropMirror", "kCovert1RightTravelM" },
            new string[] { "GameMod.DoorPropMirror", "kMatchToleranceM" },
            new string[] { "GameMod.DoorPropMirror", "kSlideStockClipS" },
        };
        foreach (string tn in new string[]
                 {
                     "GameMod.D3Sidecar",
                     "GameMod.DoorPropMirror",
                     "GameMod.SlideDoorPropMirrorMotion",
                     "GameMod.SplitDoorPropMirrorMotion",
                     "GameMod.DoorPropMirrorMotion",
                     "GameMod.Covert1DoorPropMirrorMotion",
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

        // Pure helpers (staged signatures; absent on the live
        // control DLL, where this section prints HELPER absent).
        Type mirror = asm.GetType("GameMod.DoorPropMirror");
        MethodInfo leafOffset = mirror == null ? null
            : mirror.GetMethod("LeafOffset", Flags, null,
                new Type[] { typeof(float), typeof(float) }, null);
        if (leafOffset == null)
        {
            Console.WriteLine("HELPER absent=True");
        }
        else
        {
            Vector3 lo = (Vector3)leafOffset.Invoke(null,
                new object[] { 0.5f, 3.54f });
            Console.WriteLine("HELPER leafOffset=" + F(lo.x) + "," +
                F(lo.y) + "," + F(lo.z));
            Vector3 la = (Vector3)mirror.GetMethod("LatchOffset", Flags)
                .Invoke(null, new object[] { 0.5f, 3.97f });
            Console.WriteLine("HELPER latchOffset=" + F(la.x));
            Vector3 top = (Vector3)mirror.GetMethod("SplitTopOffset",
                Flags).Invoke(null, new object[] { 1f, 2.551f });
            Vector3 bot = (Vector3)mirror.GetMethod(
                "SplitBottomOffset", Flags).Invoke(null,
                new object[] { 1f, 1.477f });
            Vector3 left = (Vector3)mirror.GetMethod(
                "SplitLeftOffset", Flags).Invoke(null,
                new object[] { 1f, 1.603f });
            Vector3 right = (Vector3)mirror.GetMethod(
                "SplitRightOffset", Flags).Invoke(null,
                new object[] { 1f, 1.738f });
            Console.WriteLine("HELPER splitOffsets=" + F(top.y) + "," +
                F(bot.y) + "," + F(left.x) + "," + F(right.x));
            MethodInfo speed = mirror.GetMethod("SplitAnimatorSpeed",
                Flags);
            Console.WriteLine("HELPER speedOpen=" + F((float)speed
                .Invoke(null, new object[]
                    { "door_open", 1f, 0.889f, 0.644f })));
            Console.WriteLine("HELPER speedCloseRev=" + F((float)speed
                .Invoke(null, new object[]
                    { "door_close_rev", 1f, 0.889f, 0.644f })));
            Console.WriteLine("HELPER speedUnknown=" + F((float)speed
                .Invoke(null, new object[]
                    { "settled", 1.25f, 0.889f, 0.644f })));
            Console.WriteLine("HELPER speedFor=" + F((float)mirror
                .GetMethod("AnimatorSpeedFor", Flags).Invoke(null,
                    new object[] { 0.5f, 1.0f })));
            MethodInfo stateFraction = mirror.GetMethod(
                "StateFraction", Flags);
            Console.WriteLine("HELPER fractionOpenHalf=" +
                F((float)stateFraction.Invoke(null, new object[]
                    { 1, 0.375f, 0f, 0.75f, 1.0f })));
            Console.WriteLine("HELPER fractionClosingHalf=" +
                F((float)stateFraction.Invoke(null, new object[]
                    { 2, 0.5f, 1f, 0.75f, 1.0f })));
            Console.WriteLine("HELPER fractionClosed=" +
                F((float)stateFraction.Invoke(null, new object[]
                    { 0, 5f, 1f, 0.75f, 1.0f })));
            object[] splitArgs = new object[]
            {
                new List<string>
                    { "shell", "Door_2", "Door_1", "Door_4", "Door_3" },
                "Door_1", "Door_2", "Door_3", "Door_4",
                -1, -1, -1, -1,
            };
            object splitOk = mirror.GetMethod("FindSplitLeafIndices",
                Flags).Invoke(null, splitArgs);
            Console.WriteLine("HELPER splitLeaves=" + splitOk + "," +
                splitArgs[5] + "," + splitArgs[6] + "," +
                splitArgs[7] + "," + splitArgs[8]);
            object[] splitBadArgs = new object[]
            {
                new List<string> { "shell", "COB_DOOR", "covdlock" },
                "Door_1", "Door_2", "Door_3", "Door_4",
                -1, -1, -1, -1,
            };
            object splitBad = mirror.GetMethod("FindSplitLeafIndices",
                Flags).Invoke(null, splitBadArgs);
            Console.WriteLine("HELPER splitLeavesOnSlideProp=" +
                splitBad);
            Console.WriteLine("HELPER leafIndex=" + mirror.GetMethod(
                "FindLeafIndex", Flags).Invoke(null, new object[]
                {
                    new List<string>
                        { "shell", "moving_COB_DOOR", "covdlock" },
                    "COB_DOOR",
                }));
            Console.WriteLine("HELPER latchIndex=" + mirror.GetMethod(
                "FindLatchIndex", Flags).Invoke(null, new object[]
                {
                    new List<string>
                        { "shell", "COB_DOOR", "covdlock" },
                    "COVDLOCK",
                }));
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

        MethodInfo isProp = mirror == null ? null
            : mirror.GetMethod("IsPropDoor", Flags);
        MethodInfo isType = mirror == null ? null
            : mirror.GetMethod("IsCovert1PropDoor", Flags);
        MethodInfo match = mirror == null ? null
            : mirror.GetMethod("MatchMirrorDoor", Flags);
        Console.WriteLine("GATE isPropDoor=" + (isProp != null) +
            " isCovert1PropDoor=" + (isType != null) +
            " matchMirrorDoor=" + (match != null));

        if (gateTestsPath != "none" && File.Exists(gateTestsPath) &&
            isProp != null)
        {
            JArray tests = JArray.Parse(File.ReadAllText(gateTestsPath));
            foreach (JObject test in tests)
            {
                Vector3 pos = new Vector3(
                    (float)test["x"], (float)test["y"], (float)test["z"]);
                string typeName = test["type"] == null ||
                    test["type"].Type == JTokenType.Null
                    ? null : (string)test["type"];
                object gate = null;
                object typeGate = null;
                string matchKind = "<none>";
                string matchType = "<none>";
                object ambiguous = false;
                string gThrew = null;
                try
                {
                    gate = isProp.Invoke(null, new object[] { pos });
                    if (isType != null)
                        typeGate = isType.Invoke(null,
                            new object[] { typeName });
                    if (match != null)
                    {
                        object[] mArgs = new object[]
                            { data, pos, false };
                        object rec = match.Invoke(null, mArgs);
                        ambiguous = mArgs[2];
                        if (rec != null)
                        {
                            Type rt = rec.GetType();
                            matchKind = Tok(rt.GetField("MotionKind",
                                Flags).GetValue(rec));
                            matchType = Tok(rt.GetField("D3Type",
                                Flags).GetValue(rec));
                        }
                    }
                }
                catch (Exception ex) { gThrew = ex.ToString(); }
                Console.WriteLine("GATETEST " + (string)test["label"] +
                    " isProp=" + gate +
                    " typeGate=" + typeGate +
                    " matchKind=" + matchKind +
                    " matchType=" + matchType +
                    " ambiguous=" + ambiguous +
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
            System.Collections.IList doors =
                (System.Collections.IList)dt.GetField("Doors", Flags)
                    .GetValue(data);
            Console.WriteLine("DATA DoorCount=" + doors.Count);
            PropertyInfo mirrorableCount = dt.GetProperty(
                "MirrorableDoorCount", Flags);
            Console.WriteLine("DATA MirrorableDoorCount=" +
                (mirrorableCount == null ? "MISSING"
                    : mirrorableCount.GetValue(data, null).ToString()));
            foreach (object rec in doors)
            {
                Type rt = rec.GetType();
                Vector3 pos = (Vector3)rt.GetField("Pos", Flags)
                    .GetValue(rec);
                PropertyInfo isMirrorable = rt.GetProperty(
                    "IsMirrorable", Flags);
                Console.WriteLine("DOOR " + F(pos.x) + " " + F(pos.y) +
                    " " + F(pos.z) +
                    " role=" + Tok(rt.GetField("Role", Flags)
                        .GetValue(rec)) +
                    " kind=" + Tok(rt.GetField("MotionKind", Flags)
                        .GetValue(rec)) +
                    " route=" + Tok(rt.GetField("Route", Flags)
                        .GetValue(rec)) +
                    " mirror=" + (isMirrorable == null ? "MISSING"
                        : isMirrorable.GetValue(rec, null).ToString()) +
                    " type=" + Tok(rt.GetField("D3Type", Flags)
                        .GetValue(rec)) +
                    " mine=" + rt.GetField("MineIndex", Flags)
                        .GetValue(rec) +
                    " portal=" + rt.GetField("Portal", Flags)
                        .GetValue(rec) +
                    " seg=" + rt.GetField("Segnum", Flags)
                        .GetValue(rec) +
                    " travel=" + F((float)rt.GetField("TravelM",
                        Flags).GetValue(rec)) +
                    " up=" + F((float)rt.GetField("TravelUp",
                        Flags).GetValue(rec)) +
                    " down=" + F((float)rt.GetField("TravelDown",
                        Flags).GetValue(rec)) +
                    " left=" + F((float)rt.GetField("TravelLeft",
                        Flags).GetValue(rec)) +
                    " right=" + F((float)rt.GetField("TravelRight",
                        Flags).GetValue(rec)) +
                    " open=" + F((float)rt.GetField("OpenS",
                        Flags).GetValue(rec)) +
                    " close=" + F((float)rt.GetField("CloseS",
                        Flags).GetValue(rec)) +
                    " stay=" + F((float)rt.GetField("StayS",
                        Flags).GetValue(rec)) +
                    " latchTravel=" + F((float)rt.GetField(
                        "LatchTravelM", Flags).GetValue(rec)) +
                    " leaf=" + Tok(rt.GetField("LeafName", Flags)
                        .GetValue(rec)) +
                    " top=" + Tok(rt.GetField("TopLeafName", Flags)
                        .GetValue(rec)) +
                    " latch=" + Tok(rt.GetField("LatchName", Flags)
                        .GetValue(rec)));
            }
        }
        Console.WriteLine("DONE");
        return 0;
    }
}
