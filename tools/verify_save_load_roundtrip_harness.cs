using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

// Harness: Dec 22 2026 save-state v2 roundtrip suites.
// Drives shipped DLL pure cores: compat gate verdicts
// (exact / compatible / migrated / REFUSE_LOUD x3 /
// legacy / between-levels), goal observe gate, automap
// clamp, Dallas store serialize/restore roundtrip, goal
// tracker disabled/order. Bad control = live DLL
// e0f09ffb (D3SaveStateCore absent): must FAIL.
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }

    static Type core;
    static object Call(string name, params object[] args)
    {
        MethodInfo m = core.GetMethod(name,
            BindingFlags.Public | BindingFlags.Static);
        if (m == null)
        {
            Check("core method " + name, false);
            return null;
        }
        return m.Invoke(null, args);
    }

    static string Eval(string saveSp, string saveSrc,
        double saveScale, string saveManifest, int saveSeg,
        int saveChunk, bool hasState, bool between,
        bool liveValid)
    {
        object r = Call("EvaluateCompatibility",
            "d3_sp_level03", saveSp, saveSrc, saveScale,
            saveManifest, saveSeg, saveChunk, 25, 11,
            "d3_sp_level03", "aaaa1111bbbb2222",
            "cccc3333dddd4444", 0.2, "manifest-live",
            10448, 286, 25, 11,
            hasState, between, liveValid,
            liveValid ? "" : "no sidecar beside .sp");
        return r == null ? "" : (string)r;
    }

    static int Main(string[] args)
    {
        string dll = args.Length > 0 ? args[0] : "";
        string dir = Path.GetDirectoryName(
            Path.GetFullPath(dll));
        AppDomain.CurrentDomain.AssemblyResolve +=
            (s, e) =>
            {
                string p = Path.Combine(dir,
                    new AssemblyName(e.Name).Name +
                    ".dll");
                if (File.Exists(p))
                    return Assembly.LoadFrom(p);
                string managed = @"C:\Program Files (x86)" +
                    @"\Steam\steamapps\common\Overload" +
                    @"\Overload_Data\Managed\" +
                    new AssemblyName(e.Name).Name + ".dll";
                return File.Exists(managed)
                    ? Assembly.LoadFrom(managed) : null;
            };
        Assembly asm = Assembly.LoadFrom(dll);
        core = asm.GetType("GameMod.D3SaveStateCore");
        Check("D3SaveStateCore present", core != null);
        if (core == null)
        {
            Console.WriteLine("FAILS: " + fails);
            return 1;
        }

        // Suite 1: DLL swap, exact sp.
        Check("compat LOAD_EXACT",
            Eval("aaaa1111bbbb2222", "cccc3333dddd4444",
                0.2, "manifest-live", 10448, 286,
                true, false, true)
                .StartsWith("LOAD_EXACT|"));
        // Suite 2a: lighting reconvert, same topo.
        Check("compat LOAD_COMPATIBLE_EXACT_TOPO",
            Eval("ffff9999", "cccc3333dddd4444", 0.2,
                "manifest-live", 10448, 286,
                true, false, true)
                .StartsWith("LOAD_COMPATIBLE_EXACT_TOPO|"));
        // Suite 2b: geometry reconvert, same structure.
        string mig = Eval("ffff9999", "cccc3333dddd4444",
            0.2, "manifest-live", 10500, 290,
            true, false, true);
        Check("compat LOAD_MIGRATED",
            mig.StartsWith("LOAD_MIGRATED|") &&
            mig.Contains("10448") || mig.Contains("10500"));
        // Suite 3a: source changed.
        string r1 = Eval("ffff9999", "9999eeee", 0.2,
            "manifest-live", 10448, 286, true, false, true);
        Check("compat REFUSE source",
            r1.StartsWith("REFUSE_LOUD|") &&
            r1.Contains("source_d3l_sha256"));
        // Suite 3b: manifest changed (doors/goals diff).
        string r2 = Eval("ffff9999", "cccc3333dddd4444",
            0.2, "manifest-other", 10448, 286,
            true, false, true);
        Check("compat REFUSE manifest names counts",
            r2.StartsWith("REFUSE_LOUD|") &&
            r2.Contains("compat_manifest") &&
            r2.Contains("doors 25->25"));
        // Suite 3c: sidecar missing/mismatched.
        string r3 = Eval("aaaa1111bbbb2222",
            "cccc3333dddd4444", 0.2, "manifest-live",
            10448, 286, true, false, false);
        Check("compat REFUSE sidecar",
            r3.StartsWith("REFUSE_LOUD|") &&
            r3.Contains("sidecar"));
        // Scale change refuses.
        Check("compat REFUSE scale",
            Eval("ffff9999", "cccc3333dddd4444", 0.25,
                "manifest-live", 10448, 286,
                true, false, true)
                .StartsWith("REFUSE_LOUD|"));
        // Legacy + between-levels.
        Check("compat LOAD_LEGACY",
            Eval("", "", 0, "", -1, -1,
                false, false, true)
                .StartsWith("LOAD_LEGACY|"));
        Check("compat LOAD_BETWEEN_LEVELS",
            Eval("ffff9999", "9999eeee", 0.25, "other",
                1, 1, true, true, false)
                .StartsWith("LOAD_BETWEEN_LEVELS|"));

        // Goal observe gate (G8 shape).
        Check("goal disabled proximity refused",
            !(bool)Call("GoalObserveAllowed", false,
                false, new int[] { 9 },
                new bool[] { true }));
        Check("goal guard flag false deferred",
            !(bool)Call("GoalObserveAllowed", true,
                false, new int[] { 9 },
                new bool[] { false }));
        Check("goal enabled+flag true allowed",
            (bool)Call("GoalObserveAllowed", true,
                false, new int[] { 9 },
                new bool[] { true }));
        Check("goal completed refused",
            !(bool)Call("GoalObserveAllowed", true,
                true, new int[0], new bool[0]));
        Check("automap clamp to live",
            (int)Call("AutomapClampLength", 200, 286)
                == 286 &&
            (int)Call("AutomapClampLength", 400, 286)
                == 286);

        // Dallas store roundtrip via reflection.
        Type coreType = asm.GetType(
            "GameMod.ScriptStateCore");
        Check("ScriptStateCore present", coreType != null);
        if (coreType != null)
        {
            Type storeType = coreType.GetNestedType(
                "Store");
            object store = Activator.CreateInstance(
                storeType);
            SetDict(store, "Vars", 5, 3.5f);
            SetDict(store, "Flags", 9, true);
            SetDict(store, "Flags", 0, false);
            SetDict(store, "ObjectStates",
                "Final Cartridge", "ghost:1");
            SetDict(store, "DoorLocked", "RadioDoor",
                false);
            SetDict(store, "AnimFrames", "67.3,20.0,190.0",
                1f);
            SetDict(store, "SavedHandles", 0,
                "Thief Carrier");
            SetDict(store, "ScriptFires", 28, 1);
            SetDict(store, "ArmedTimers", 8, 123.5f);
            IList inv = (IList)storeType.GetField(
                "Inventory").GetValue(store);
            inv.Add("Original Cartridge");
            object goalsDone = storeType.GetField(
                "GoalsCompleted").GetValue(store);
            goalsDone.GetType().GetMethod("Add")
                .Invoke(goalsDone,
                    new object[] {
                        "Acquire the Data Cartridge" });
            storeType.GetField("MusicRegion")
                .SetValue(store, 1);
            storeType.GetField("EndLevelFired")
                .SetValue(store, false);
            MethodInfo ser = coreType.GetMethod(
                "Serialize",
                BindingFlags.Public |
                BindingFlags.Static);
            MethodInfo res = coreType.GetMethod(
                "Restore",
                BindingFlags.Public |
                BindingFlags.Static);
            string text = (string)ser.Invoke(null,
                new object[] { store });
            object back = res.Invoke(null,
                new object[] { text });
            Check("store roundtrip var",
                DictVal(back, "Vars", 5) != null &&
                Math.Abs((float)DictVal(back, "Vars", 5)
                    - 3.5f) < 0.001f);
            Check("store roundtrip flag9 true flag0 false",
                (bool)DictVal(back, "Flags", 9) &&
                !(bool)DictVal(back, "Flags", 0));
            Check("store roundtrip obj name with spaces",
                (string)DictVal(back, "ObjectStates",
                    "Final Cartridge") == "ghost:1");
            Check("store roundtrip door unlocked",
                !(bool)DictVal(back, "DoorLocked",
                    "RadioDoor"));
            Check("store roundtrip inventory",
                ((IList)storeType.GetField("Inventory")
                    .GetValue(back)).Count == 1);
            Check("store roundtrip saved handle spaces",
                (string)DictVal(back, "SavedHandles", 0)
                    == "Thief Carrier");
            Check("store roundtrip timer",
                Math.Abs((float)DictVal(back,
                    "ArmedTimers", 8) - 123.5f) < 0.01f);
            Check("store roundtrip music",
                (int)storeType.GetField("MusicRegion")
                    .GetValue(back) == 1);
        }

        // Goal tracker disabled/order.
        Type gt = asm.GetType("GameMod.GoalTracker");
        Check("GoalTracker present", gt != null);
        if (gt != null)
        {
            Type trackerType = gt.GetNestedType("Tracker");
            Type stateType = gt.GetNestedType("GoalState");
            object tracker = Activator.CreateInstance(
                trackerType);
            IList goals = (IList)trackerType.GetField(
                "Goals").GetValue(tracker);
            object g8 = Activator.CreateInstance(stateType);
            stateType.GetField("Index").SetValue(g8, 8);
            stateType.GetField("Enabled")
                .SetValue(g8, false);
            stateType.GetField("ConsumerActive")
                .SetValue(g8, true);
            goals.Add(g8);
            object g7 = Activator.CreateInstance(stateType);
            stateType.GetField("Index").SetValue(g7, 7);
            stateType.GetField("Enabled")
                .SetValue(g7, true);
            stateType.GetField("ConsumerActive")
                .SetValue(g7, true);
            goals.Add(g7);
            MethodInfo fire = trackerType.GetMethod(
                "FireEvent");
            Check("tracker disabled G8 proximity no-fire",
                !(bool)fire.Invoke(tracker,
                    new object[] { 8, "429.4,-15.9,763.5" }));
            Check("tracker enabled G7 fires",
                (bool)fire.Invoke(tracker,
                    new object[] { 7, "370.4,-14.6,770.3" }));
            MethodInfo force = trackerType.GetMethod(
                "ForceComplete");
            Check("tracker Dallas force completes G8",
                (bool)force.Invoke(tracker,
                    new object[] { 8 }));
            IList order = (IList)trackerType.GetField(
                "CompletionOrder").GetValue(tracker);
            Check("tracker completion order 7,8",
                order.Count == 2 &&
                (int)order[0] == 7 && (int)order[1] == 8);
        }

        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }

    static void SetDict(object store, string field,
        object key, object value)
    {
        IDictionary d = (IDictionary)store.GetType()
            .GetField(field).GetValue(store);
        d[key] = value;
    }

    static object DictVal(object store, string field,
        object key)
    {
        IDictionary d = (IDictionary)store.GetType()
            .GetField(field).GetValue(store);
        return d.Contains(key) ? d[key] : null;
    }
}
