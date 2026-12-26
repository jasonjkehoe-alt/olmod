using System;
using System.Collections;
using System.IO;
using System.Reflection;

// Dec 26 2026 OOW + save-heals harness: drives shipped
// pure decisions by reflection. Bad control = live DLL
// 0B4C744E (c9612df) must FAIL the new checks; staged
// candidate must PASS all.
class V
{
    static int fails = 0;
    static void Check(bool ok, string name)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
        if (!ok) fails++;
    }
    static Assembly Resolve(object s, ResolveEventArgs e)
    {
        string n = new AssemblyName(e.Name).Name;
        string[] dirs = {
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
            @"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14" };
        foreach (string d in dirs)
        {
            string p = Path.Combine(d, n + ".dll");
            if (File.Exists(p)) return Assembly.LoadFrom(p);
        }
        return null;
    }
    static object Call(Type t, string name, params object[] args)
    {
        if (t == null) return null;
        MethodInfo m = t.GetMethod(name,
            BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic);
        if (m == null) return null;
        try { return m.Invoke(null, args); }
        catch (Exception ex)
        {
            Console.WriteLine("EXC " + name + " " +
                ex.GetBaseException().Message);
            return null;
        }
    }
    static bool B(object r) { return r is bool && (bool)r; }
    static int I(object r) { return r is int ? (int)r : -999; }
    static float F(object r)
    { return r is float ? (float)r : -999f; }

    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Assembly.LoadFrom(@"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed\Assembly-CSharp.dll");
        Assembly gm = Assembly.LoadFrom(args[0]);
        Type ss = gm.GetType("GameMod.ScriptState");
        Type core = gm.GetType("GameMod.ScriptStateCore");
        Type ff = gm.GetType("GameMod.ForcefieldGates");
        Type rx = gm.GetType("GameMod.D3Reactors");
        Type veh = gm.GetType("GameMod.D3Vehicles");
        Type gb = gm.GetType("GameMod.GuidebotGoalRouter");
        Check(ss != null && core != null && ff != null &&
              rx != null && veh != null && gb != null,
              "types present");
        if (ss == null) { Console.WriteLine("FAILS " + fails); return 1; }

        // OOW A pending-objective exemption.
        Check(B(Call(ss, "PendingObjectiveExempt",
            false, true, true, false, false, 1f)),
            "A young matcen objective-level exempt");
        Check(!B(Call(ss, "PendingObjectiveExempt",
            false, false, true, false, false, 1f)),
            "A placed bot not exempt");
        Check(!B(Call(ss, "PendingObjectiveExempt",
            false, true, true, false, false, 20f)),
            "A old bot past age cap not exempt");
        Check(!B(Call(ss, "PendingObjectiveExempt",
            false, true, false, false, false, 1f)),
            "A non-objective level not exempt");
        Check(!B(Call(ss, "PendingObjectiveExempt",
            false, true, true, true, false, 1f)),
            "A done bot not exempt");
        Check(!B(Call(ss, "PendingObjectiveExempt",
            false, true, true, false, true, 1f)),
            "A ghosted bot not exempt");
        Check(B(Call(ss, "PendingObjectiveExempt",
            true, false, false, false, false, 99f)),
            "A assigned bot exempt (existing)");
        // OOW D orphan adoption.
        Check(B(Call(ss, "OrphanAdoptDue", true, 0.1f, 0f)),
            "D outside orphan adopts immediately");
        Check(!B(Call(ss, "OrphanAdoptDue", false, 1f, 1f)),
            "D inside young orphan waits age gate");
        Check(B(Call(ss, "OrphanAdoptDue", false, 3f, 1f)),
            "D inside old orphan adopts on scan");
        Check(!B(Call(ss, "OrphanAdoptDue", false, 3f, 0f)),
            "D inside orphan waits scan interval");
        // OOW B validated heal kind.
        Check(I(Call(ss, "OutsideHealKind", true, true)) == 1,
            "B inside nav node preferred");
        Check(I(Call(ss, "OutsideHealKind", true, false)) == 2,
            "B segment centre fallback");
        Check(I(Call(ss, "OutsideHealKind", false, true)) == 0,
            "B inside bot no heal");
        // Orphan vehicle pending purge.
        Check(B(Call(ss, "OrphanVehiclePending",
            true, false, false, "ai_follow_path_simple")),
            "S2 orphan follow pending purged");
        Check(!B(Call(ss, "OrphanVehiclePending",
            true, true, false, "ai_follow_path_simple")),
            "S2 bound slot pending kept");
        Check(!B(Call(ss, "OrphanVehiclePending",
            true, false, true, "ghost")),
            "S2 template slot pending kept");
        Check(!B(Call(ss, "OrphanVehiclePending",
            false, false, false, "delete")),
            "S2 non-saved-handle pending kept");

        // S1 forcefield initial_down.
        Check(I(Call(ff, "InitialDownAction",
            false, false, false)) == 0,
            "S1 ff fresh initial_down down");
        Check(I(Call(ff, "InitialDownAction",
            true, false, false)) == 2,
            "S1 ff v2 restore not stomped");
        Check(I(Call(ff, "InitialDownAction",
            true, true, true)) == 1,
            "S1 ff recorded up wins");
        Check(I(Call(ff, "InitialDownAction",
            false, true, false)) == 0,
            "S1 ff recorded down wins");
        object key = Call(ff, "GateKey", "AcidVat", 3,
            1.04f, 2.0f, -3.06f);
        Check(key as string == "AcidVat|3|1.0,2.0,-3.1",
            "S1 ff gate key stable: " + key);
        // S1 reactor destroyed solid.
        Check(B(Call(rx, "ReactorSolid", 100f)),
            "S1 reactor alive solid");
        Check(!B(Call(rx, "ReactorSolid", 0f)),
            "S1 reactor destroyed non-solid");
        Check(!B(Call(rx, "ReactorSolid", -5f)),
            "S1 reactor negative non-solid");
        // S1 guidebot phase.
        Check(B(Call(gb, "GuidebotRestorePhaseApplies",
            "Waiting", 4, 4)),
            "S1 guidebot Waiting same goal applies");
        Check(!B(Call(gb, "GuidebotRestorePhaseApplies",
            "Waiting", 4, 5)),
            "S1 guidebot Waiting wrong goal dropped");
        Check(B(Call(gb, "GuidebotRestorePhaseApplies",
            "Arrived", -1, 7)),
            "S1 guidebot legacy no-goal applies");
        Check(!B(Call(gb, "GuidebotRestorePhaseApplies",
            "Leading", 4, 4)),
            "S1 guidebot Leading not restored");
        Check(!B(Call(gb, "GuidebotRestorePhaseApplies",
            "Idle", -1, 0)),
            "S1 guidebot Idle not restored");

        // S2 vehicle pure decisions.
        Check(I(Call(veh, "VehicleRestorePhase", 7)) == 2,
            "S2 phase clamp high");
        Check(I(Call(veh, "VehicleRestorePhase", -1)) == 0,
            "S2 phase clamp low");
        Check(F(Call(veh, "VehicleRemainS", -3f)) == 0f,
            "S2 remain negative due now");
        Check(F(Call(veh, "VehicleRemainS", 99999f)) == 3600f,
            "S2 remain clamp");
        Check(B(Call(veh, "VehicleSlotBindingValid", 1, 3)),
            "S2 slot binding valid");
        Check(!B(Call(veh, "VehicleSlotBindingValid", 3, 3)),
            "S2 slot binding out of range");
        Check(I(Call(veh, "SpawnerAliveReconcile", 5, 2)) == 2,
            "S2 alive = rebuilt live truth");
        Check(veh.GetMethod("SnapshotJson",
            BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic) != null,
            "S2 SnapshotJson present");
        Check(veh.GetMethod("RestoreJson",
            BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic) != null,
            "S2 RestoreJson present");

        // Store roundtrip: spew + ffgate lines survive
        // Serialize -> Restore (executed compiled code).
        try
        {
            Type storeT = core.GetNestedType("Store",
                BindingFlags.Public | BindingFlags.NonPublic);
            object store = Activator.CreateInstance(storeT);
            IDictionary spew = (IDictionary)storeT
                .GetField("SpewStates").GetValue(store);
            spew["FlameJet1"] = false;
            FieldInfo ffField = storeT.GetField(
                "ForcefieldStates");
            Check(ffField != null,
                "S1 store ForcefieldStates field present");
            if (ffField != null)
            {
                IDictionary ffd = (IDictionary)
                    ffField.GetValue(store);
                ffd["AcidVat|3|1.0,2.0,-3.1"] = "1,1";
            }
            string text = (string)Call(core, "Serialize",
                store, 0f);
            Check(text != null &&
                  text.Contains("spewstate FlameJet1 0"),
                "S1 spewstate serialized");
            Check(text != null &&
                  text.Contains("ffgate AcidVat|3|1.0,2.0,-3.1 1,1"),
                "S1 ffgate serialized");
            object restored = Call(core, "Restore", text);
            IDictionary spew2 = (IDictionary)storeT
                .GetField("SpewStates").GetValue(restored);
            Check(spew2.Contains("FlameJet1") &&
                  !(bool)spew2["FlameJet1"],
                "S1 spewstate restored off");
            if (ffField != null)
            {
                IDictionary ffd2 = (IDictionary)
                    ffField.GetValue(restored);
                Check(ffd2.Contains("AcidVat|3|1.0,2.0,-3.1") &&
                      (string)ffd2["AcidVat|3|1.0,2.0,-3.1"] == "1,1",
                    "S1 ffgate restored up,done");
            }
            // Unknown-line tolerance (old DLL loads new
            // store_text): restore with a future line.
            object r3 = Call(core, "Restore",
                text + "\nfutureline xyz 1\n");
            Check(r3 != null,
                "compat unknown store line ignored");
        }
        catch (Exception ex)
        {
            Check(false, "store roundtrip exc " +
                ex.GetBaseException().Message);
        }

        Console.WriteLine("FAILS " + fails);
        return fails == 0 ? 0 : 1;
    }
}
