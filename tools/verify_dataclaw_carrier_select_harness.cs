// Reflection harness for tools/verify_dataclaw_carrier_select.py
// (Dec 23, 2026 L1 tower-room DataClaw carrier bug).
//
// Drives the SHIPPED pure selectors in
// TriggerBase_OnTrigger_DataClawMotion -- SelectClawRecord
// (console -> nearest sidecar claws[] record) and
// SelectCarrierIndex (moving_sm0 candidate positions -> the one
// sitting on the paired record) -- with test vectors from JSON.
// No fake level state: both selectors are pure functions of
// sidecar data + positions, exactly as shipped.
//
// Args: <GameMod.dll> <testsJsonPath>
// Tests: [{label, console:[x,y,z], claws:[[x,y,z],...]|null,
//          carriers:[[x,y,z],...]}]
// claws null = no bound sidecar (data null).
// Prints METHODS / CASE lines the Python verifier asserts on.
// On a pre-fix DLL the selectors do not exist: METHODS
// present=False (the bad control).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

public static class VerifyDataClawCarrierSelectHarness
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

    private static Vector3 Vec(JToken tok)
    {
        JArray a = (JArray)tok;
        return new Vector3((float)a[0], (float)a[1], (float)a[2]);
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
        Assembly asm = Assembly.LoadFrom(args[0]);
        Type trig = asm.GetType(
            "GameMod.TriggerBase_OnTrigger_DataClawMotion");
        MethodInfo selectClaw = trig == null ? null
            : trig.GetMethod("SelectClawRecord", Flags);
        MethodInfo selectCarrier = trig == null ? null
            : trig.GetMethod("SelectCarrierIndex", Flags);
        Console.WriteLine("METHODS present=" +
            (selectClaw != null && selectCarrier != null) +
            " selectClawRecord=" + (selectClaw != null) +
            " selectCarrierIndex=" + (selectCarrier != null));
        if (selectClaw == null || selectCarrier == null)
        {
            Console.WriteLine("DONE");
            return 0;
        }
        foreach (string fn in new string[]
                 { "kClawSearchRadius", "kCarrierTolerance" })
        {
            FieldInfo f = trig.GetField(fn, Flags);
            Console.WriteLine("CONST " + fn + " " +
                (f == null ? "MISSING"
                           : ((float)f.GetRawConstantValue())
                               .ToString(
                                   System.Globalization
                                       .CultureInfo
                                       .InvariantCulture)));
        }

        Type dataType = asm.GetType("GameMod.D3Sidecar+SidecarData");
        Type clawType = asm.GetType("GameMod.D3Sidecar+ClawRecord");
        JArray tests = JArray.Parse(File.ReadAllText(args[1]));
        foreach (JObject test in tests)
        {
            string label = (string)test["label"];
            Vector3 consolePos = Vec(test["console"]);
            object data = null;
            List<Vector3> clawPositions = new List<Vector3>();
            if (test["claws"].Type != JTokenType.Null)
            {
                data = Activator.CreateInstance(dataType, true);
                IList claws = (IList)dataType
                    .GetField("Claws", Flags).GetValue(data);
                foreach (JToken c in (JArray)test["claws"])
                {
                    Vector3 pos = Vec(c);
                    clawPositions.Add(pos);
                    object rec = Activator.CreateInstance(
                        clawType, true);
                    clawType.GetField("Pos", Flags)
                        .SetValue(rec, pos);
                    clawType.GetField("Name", Flags)
                        .SetValue(rec, label);
                    claws.Add(rec);
                }
            }
            List<Vector3> carriers = new List<Vector3>();
            foreach (JToken c in (JArray)test["carriers"])
                carriers.Add(Vec(c));

            object[] clawArgs = new object[]
                { data, consolePos, false };
            object clawIndex = selectClaw.Invoke(null, clawArgs);
            int carrierIndex = -2; // not called (no paired record)
            if ((int)clawIndex >= 0)
            {
                carrierIndex = (int)selectCarrier.Invoke(null,
                    new object[]
                    {
                        carriers.ToArray(),
                        clawPositions[(int)clawIndex],
                    });
            }
            Console.WriteLine("CASE " + label +
                " clawIndex=" + clawIndex +
                " ambiguous=" + clawArgs[2] +
                " carrierIndex=" + carrierIndex);
        }
        Console.WriteLine("DONE");
        return 0;
    }
}
