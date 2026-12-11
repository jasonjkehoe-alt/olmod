// Reflection harness for tools/verify_dataclaw_loginalarm_sidecar.py
// (Universalization Phase 2b-2, Dec 11, 2026).
//
// Drives the SHIPPED D3Sidecar.Get() offline with fake level state
// (LevelInfo + LevelData segment count) and a captured log sink,
// then drives the shipped consumer gates (DataClawMotion
// VariantForConsole, LoginAlarmState.IsAlarmConsole, and -- when
// the sidecar is refused -- LoginAlarmState.TryResolve/LoginLevel/
// AlarmOn feature-off state) against whatever data Get() returned.
// Same one-load-context compiled-exe pattern as the 2b-1 Swatter
// harness (see its header for the traps).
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

public static class VerifyDataClawLoginAlarmSidecarHarness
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
        // Bind to the same reference copies GameMod probes (see the
        // 2b-1 harness header); Managed is the fallback only.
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
        string gateTestsPath = args[5];

        Assembly asm = Assembly.LoadFrom(dll);

        // Static type/field inventory (literals-gone + laser slots).
        string[][] fieldChecks = new string[][]
        {
            new string[] { "GameMod.TriggerBase_OnTrigger_DataClawMotion",
                           "kPrimaryConsolePos" },
            new string[] { "GameMod.TriggerBase_OnTrigger_DataClawMotion",
                           "kLeftConsolePos" },
            new string[] { "GameMod.TriggerBase_OnTrigger_DataClawMotion",
                           "kRightConsolePos" },
            new string[] { "GameMod.LoginAlarmState",
                           "kPrimaryConsolePos" },
            new string[] { "GameMod.LoginAlarmAudio", "kSirenFile" },
            new string[] { "GameMod.LoginAlarmAudio", "kVoiceFile" },
        };
        foreach (string tn in new string[]
                 {
                     "GameMod.D3Sidecar",
                     "GameMod.TriggerBase_OnTrigger_DataClawMotion",
                     "GameMod.LoginAlarmState",
                     "GameMod.LoginAlarmAudio",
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

        Type sidecarType = asm.GetType("GameMod.D3Sidecar");
        if (sidecarType == null)
        {
            Console.WriteLine("RESULT no-loader-type");
            Console.WriteLine("DONE");
            return 0;
        }

        // Fake level state (same construction as the 2b-1 harness).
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

        // Consumer gates, driven with whatever Get() returned
        // (null on refusal -- the feature-off path).
        Type clawTrig = asm.GetType(
            "GameMod.TriggerBase_OnTrigger_DataClawMotion");
        MethodInfo variantFor = clawTrig == null ? null
            : clawTrig.GetMethod("VariantForConsole", Flags);
        Type alarmState = asm.GetType("GameMod.LoginAlarmState");
        MethodInfo isAlarmConsole = alarmState == null ? null
            : alarmState.GetMethod("IsAlarmConsole", Flags);
        Console.WriteLine("GATE variantForConsole=" +
            (variantFor != null) + " isAlarmConsole=" +
            (isAlarmConsole != null));

        if (gateTestsPath != "none" && File.Exists(gateTestsPath) &&
            variantFor != null && isAlarmConsole != null)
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
                object alarmGate = null;
                try
                {
                    alarmGate = isAlarmConsole.Invoke(
                        null, new object[] { data, pos });
                }
                catch (Exception ex) { vThrew = ex.ToString(); }
                Console.WriteLine("GATETEST " + (string)test["label"] +
                    " variant=" + variant +
                    " ambiguous=" + vArgs[2] +
                    " alarmGate=" + alarmGate +
                    " threw=" + (vThrew != null));
                if (vThrew != null)
                    Console.WriteLine("GATETEST_DETAIL " + vThrew);
            }
        }

        // LoginAlarm feature-off state: only driven when the
        // sidecar was refused/absent (with data present TryResolve
        // would load audio clips through WWW, which needs the
        // game). Reset + forced resolve + read the RotatingLights
        // interface (LoginLevel / AlarmOn) exactly as game code
        // reads it.
        if (data == null && alarmState != null)
        {
            string cThrew = null;
            object loginLevel = null;
            object alarmOn = null;
            try
            {
                alarmState.GetMethod("ResetForLevel", Flags)
                    .Invoke(null, null);
                alarmState.GetMethod("TryResolve", Flags)
                    .Invoke(null, new object[] { true });
                loginLevel = alarmState.GetProperty("LoginLevel", Flags)
                    .GetValue(null, null);
                alarmOn = alarmState.GetProperty("AlarmOn", Flags)
                    .GetValue(null, null);
            }
            catch (Exception ex) { cThrew = ex.ToString(); }
            Console.WriteLine("CONSUMER loginLevel=" + loginLevel +
                " alarmOn=" + alarmOn + " threw=" + (cThrew != null));
            if (cThrew != null)
                Console.WriteLine("CONSUMER_DETAIL " + cThrew);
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
                    " " + F(pos.x) + " " + F(pos.y) + " " + F(pos.z) +
                    " seg=" + rt.GetField("Segnum", Flags).GetValue(rec) +
                    " mine=" + rt.GetField("MineIndex", Flags)
                        .GetValue(rec));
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
                    " " + F(pos.x) + " " + F(pos.y) + " " + F(pos.z) +
                    " seg=" + rt.GetField("Segnum", Flags).GetValue(rec) +
                    " mine=" + rt.GetField("MineIndex", Flags)
                        .GetValue(rec));
            }
            object alarm = dt.GetField("Alarm", Flags).GetValue(data);
            Console.WriteLine("DATA AlarmPresent=" + (alarm != null));
            if (alarm != null)
            {
                Type at = alarm.GetType();
                Vector3 cpos = (Vector3)at.GetField("ConsolePos", Flags)
                    .GetValue(alarm);
                object console = at.GetField("Console", Flags)
                    .GetValue(alarm);
                Type ct = console.GetType();
                Vector3 rpos = (Vector3)ct.GetField("Pos", Flags)
                    .GetValue(console);
                Console.WriteLine("ALARM consoleName=" +
                    (at.GetField("ConsoleName", Flags).GetValue(alarm)
                        ?? "<null>") +
                    " consolePos=" + F(cpos.x) + "," + F(cpos.y) + "," +
                    F(cpos.z) +
                    " resolvedRole=" +
                    ct.GetField("Role", Flags).GetValue(console) +
                    " resolvedName=" +
                    (ct.GetField("Name", Flags).GetValue(console)
                        ?? "<null>") +
                    " resolvedPos=" + F(rpos.x) + "," + F(rpos.y) + "," +
                    F(rpos.z) +
                    " siren=" + at.GetField("SirenFile", Flags)
                        .GetValue(alarm) +
                    " voice=" + at.GetField("VoiceFile", Flags)
                        .GetValue(alarm));
            }
        }
        Console.WriteLine("DONE");
        return 0;
    }
}
