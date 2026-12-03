// verify_matcen_d3bots_harness.cs -- independent runtime + reflection
// harness driving the REAL compiled GameMod.dll (staged build) against
// the REAL Assembly-CSharp.dll from the Overload install.
//
// Usage:
//   harness.exe <GameMod.dll> <Overload_Managed_Dir> [Extra_Dep_Dir]
//
// Tests:
//   1. Reflection binding against REAL Assembly-CSharp.dll:
//      - GameMod.MatcenD3BotFix exists; all 3 Harmony patch classes exist
//        (SnapshotPrefabsPatch Prefix + LoadSidecarPatch2 Postfix on
//        UserLevelLoader.PostLoadCleanup; SpawnRobotFromMatcenPatch
//        Postfix on Robot.SpawnRobotFromMatcen).
//      - The PostLoadCleanup target resolves (void, no args) and the
//        Prefix's injected ___m_assetDatabaseAssets matches the real
//        private field Dictionary<Guid, UnityEngine.Object>.
//      - The SpawnRobotFromMatcen target resolves with the exact
//        signature (Vector3, Quaternion, int, int, RobotMatcen) -> void.
//      - HarmonyPatch attributes point at the right declaring types /
//        method names; HarmonyAfter on the spawn patch orders it AFTER
//        GameMod.MatcenSkinFix+SpawnRobotFromMatcenPatch (v1 skin first).
//      - Regression: v1 MatcenSkinFix patch classes + DisableMatcenLights
//        still present (the graft must not disturb the skin hook).
//   2. Shipped pure-method execution on the REAL compiled GameMod.dll:
//      - PrefabNameFor(RECOILB) -> "entity_enemy_RECOILB".
//      - IsFxName: fx_ names true; body names / "" / null false.
//      - ShouldHideBody: renderer + non-fx name true; fx name or no
//        renderer false.
//      - ShouldHideFx: fx_ name + renderer or light true; fx_ name with
//        neither false; non-fx name false.
//      - MaterialsMatchMesh: wrong count / null array / null slot /
//        0 submeshes false; 9 uninitialized Materials false too
//        (Unity fake-null -- the null-guard fires; the TRUE case with
//        9 real poc materials is flight-proven, see the note in Part 2).
//   3. Fail-open without a level load: s_entries and s_prefabSnapshot
//      both start empty (the hook is inert until a sidecar loads).
//
// Compile (on DarkCort):
//   "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
//     /nologo /out:D:\temp\verify_matcen_d3bots_harness.exe
//     D:\matcen-d3bots-olmod-wt\tools\verify_matcen_d3bots_harness.cs
// Run:
//   D:\temp\verify_matcen_d3bots_harness.exe
//     D:\matcen-d3bots-olmod-wt\GameMod\bin\Release\GameMod.dll
//     "C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
//     D:\matcen-d3bots-olmod-wt\GameMod\bin\Release

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;

public static class VerifyMatcenD3BotsHarness
{
    private static int s_pass = 0;
    private static int s_fail = 0;

    private static void Check(bool ok, string label)
    {
        if (ok) { s_pass++; Console.WriteLine("  [PASS] " + label); }
        else { s_fail++; Console.WriteLine("  [FAIL] " + label); }
    }

    private static object CallStatic(Type t, string name, params object[] args)
    {
        MethodInfo m = t.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (m == null)
            throw new Exception("method not found: " + t.FullName + "." + name);
        return m.Invoke(null, args);
    }

    // Read the HarmonyPatch attribute's target (declaring type full name
    // + method name) off a patch class. Harmony stores it in the
    // attribute's `info` HarmonyMethod object.
    private static bool HarmonyPatchTargets(Type patchClass, string wantDeclaring, string wantMethod)
    {
        foreach (Attribute at in patchClass.GetCustomAttributes(false))
        {
            if (at.GetType().Name != "HarmonyPatch")
                continue;
            FieldInfo infoField = at.GetType().GetField("info", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (infoField == null)
                return false;
            object info = infoField.GetValue(at);
            if (info == null)
                return false;
            Type infoType = info.GetType();
            FieldInfo declField = infoType.GetField("declaringType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo nameField = infoType.GetField("methodName", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (declField == null || nameField == null)
                return false;
            Type decl = declField.GetValue(info) as Type;
            string mname = nameField.GetValue(info) as string;
            return decl != null && decl.FullName == wantDeclaring && mname == wantMethod;
        }
        return false;
    }

    public static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("usage: harness.exe <GameMod.dll> <Overload_Managed_Dir> [Extra_Dep_Dir]");
            return 1;
        }
        string dllPath = Path.GetFullPath(args[0]);
        string managedDir = Path.GetFullPath(args[1]);
        string extraDir = (args.Length >= 3) ? Path.GetFullPath(args[2]) : null;
        string dllDir = Path.GetDirectoryName(dllPath);

        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
        {
            string shortName = new AssemblyName(e.Name).Name + ".dll";
            string[] dirs = new string[] { managedDir, dllDir, extraDir };
            for (int d = 0; d < dirs.Length; d++)
            {
                if (string.IsNullOrEmpty(dirs[d]))
                    continue;
                string cand = Path.Combine(dirs[d], shortName);
                if (File.Exists(cand))
                    return Assembly.LoadFrom(cand);
            }
            return null;
        };

        Assembly gameMod = Assembly.LoadFrom(dllPath);
        Assembly acs = Assembly.LoadFrom(Path.Combine(managedDir, "Assembly-CSharp.dll"));
        Assembly unityEngine = Assembly.LoadFrom(Path.Combine(managedDir, "UnityEngine.dll"));

        // --- Part 1: Reflection & Target Binding ---
        Console.WriteLine("== Part 1: reflection binding ==");
        Type fixType = gameMod.GetType("GameMod.MatcenD3BotFix");
        Check(fixType != null, "type GameMod.MatcenD3BotFix exists");

        Type ullType = acs.GetType("UserLevelLoader");
        Check(ullType != null, "Assembly-CSharp UserLevelLoader exists");
        MethodInfo targetPostLoad = (ullType != null)
            ? ullType.GetMethod("PostLoadCleanup", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(targetPostLoad != null, "Assembly-CSharp UserLevelLoader.PostLoadCleanup resolves");
        Check(targetPostLoad != null && targetPostLoad.ReturnType == typeof(void) && targetPostLoad.GetParameters().Length == 0,
            "PostLoadCleanup is void() (no args)");
        FieldInfo assetsField = (ullType != null)
            ? ullType.GetField("m_assetDatabaseAssets", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(assetsField != null, "UserLevelLoader.m_assetDatabaseAssets field exists");
        Check(assetsField != null && assetsField.FieldType.IsGenericType
            && assetsField.FieldType.GetGenericTypeDefinition() == typeof(Dictionary<,>)
            && assetsField.FieldType.GetGenericArguments()[0] == typeof(Guid),
            "m_assetDatabaseAssets is Dictionary<Guid, UnityEngine.Object>");

        Type robotType = acs.GetType("Robot");
        Check(robotType != null, "Assembly-CSharp Robot exists");
        MethodInfo targetSpawn = null;
        if (robotType != null)
        {
            foreach (MethodInfo m in robotType.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (m.Name == "SpawnRobotFromMatcen")
                    targetSpawn = m;
            }
        }
        Check(targetSpawn != null, "Assembly-CSharp Robot.SpawnRobotFromMatcen resolves");
        bool spawnSigOk = false;
        if (targetSpawn != null)
        {
            ParameterInfo[] ps = targetSpawn.GetParameters();
            spawnSigOk = targetSpawn.ReturnType == typeof(void) && ps.Length == 5
                && ps[0].ParameterType.FullName == "UnityEngine.Vector3"
                && ps[1].ParameterType.FullName == "UnityEngine.Quaternion"
                && ps[2].ParameterType == typeof(int)
                && ps[3].ParameterType == typeof(int)
                && ps[4].ParameterType.FullName == "RobotMatcen";
        }
        Check(spawnSigOk, "SpawnRobotFromMatcen is void(Vector3, Quaternion, int, int, RobotMatcen)");

        Type snapPatch = (fixType != null) ? fixType.GetNestedType("SnapshotPrefabsPatch", BindingFlags.Public | BindingFlags.NonPublic) : null;
        Check(snapPatch != null, "patch class GameMod.MatcenD3BotFix+SnapshotPrefabsPatch exists");
        MethodInfo snapPrefix = (snapPatch != null)
            ? snapPatch.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(snapPrefix != null, "SnapshotPrefabsPatch.Prefix exists");
        Check(snapPrefix != null && snapPrefix.GetParameters().Length == 2
            && snapPrefix.GetParameters()[1].ParameterType.IsGenericType
            && snapPrefix.GetParameters()[1].ParameterType.GetGenericArguments()[0] == typeof(Guid),
            "SnapshotPrefabsPatch.Prefix injects Dictionary<Guid, Object> as 2nd arg");
        Check(snapPatch != null && HarmonyPatchTargets(snapPatch, "UserLevelLoader", "PostLoadCleanup"),
            "SnapshotPrefabsPatch targets UserLevelLoader.PostLoadCleanup");

        Type loadPatch = (fixType != null) ? fixType.GetNestedType("LoadSidecarPatch2", BindingFlags.Public | BindingFlags.NonPublic) : null;
        Check(loadPatch != null, "patch class GameMod.MatcenD3BotFix+LoadSidecarPatch2 exists");
        Check(loadPatch != null && HarmonyPatchTargets(loadPatch, "UserLevelLoader", "PostLoadCleanup"),
            "LoadSidecarPatch2 targets UserLevelLoader.PostLoadCleanup");

        Type spawnPatch = (fixType != null) ? fixType.GetNestedType("SpawnRobotFromMatcenPatch", BindingFlags.Public | BindingFlags.NonPublic) : null;
        Check(spawnPatch != null, "patch class GameMod.MatcenD3BotFix+SpawnRobotFromMatcenPatch exists");
        MethodInfo spawnPostfix = (spawnPatch != null)
            ? spawnPatch.GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(spawnPostfix != null, "SpawnRobotFromMatcenPatch.Postfix exists");
        Check(spawnPatch != null && HarmonyPatchTargets(spawnPatch, "Robot", "SpawnRobotFromMatcen"),
            "SpawnRobotFromMatcenPatch targets Robot.SpawnRobotFromMatcen");

        // HarmonyAfter: my spawn patch runs after the v1 skin patch.
        bool afterOk = false;
        if (spawnPatch != null)
        {
            foreach (Attribute at in spawnPatch.GetCustomAttributes(false))
            {
                if (at.GetType().Name != "HarmonyAfter" && at.GetType().Name != "HarmonyAfterAttribute")
                    continue;
                FieldInfo infoField = at.GetType().GetField("info", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (infoField == null)
                    continue;
                object info = infoField.GetValue(at);
                if (info == null)
                    continue;
                FieldInfo afterField = info.GetType().GetField("after", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (afterField == null)
                    continue;
                string[] after = afterField.GetValue(info) as string[];
                if (after != null)
                {
                    foreach (string s in after)
                    {
                        if (s == "GameMod.MatcenSkinFix+SpawnRobotFromMatcenPatch")
                            afterOk = true;
                    }
                }
            }
        }
        Check(afterOk, "HarmonyAfter orders spawn patch AFTER MatcenSkinFix+SpawnRobotFromMatcenPatch");

        // Regression: v1 patch classes + Rank 3 method still present.
        Type v1Type = gameMod.GetType("GameMod.MatcenSkinFix");
        Check(v1Type != null, "regression: GameMod.MatcenSkinFix still exists");
        Check(v1Type != null && v1Type.GetNestedType("SpawnRobotFromMatcenPatch", BindingFlags.Public | BindingFlags.NonPublic) != null,
            "regression: v1 SpawnRobotFromMatcenPatch still exists");
        Check(v1Type != null && v1Type.GetNestedType("SnapshotClonesPatch", BindingFlags.Public | BindingFlags.NonPublic) != null,
            "regression: v1 SnapshotClonesPatch still exists");
        Check(v1Type != null && v1Type.GetNestedType("LoadSidecarPatch", BindingFlags.Public | BindingFlags.NonPublic) != null,
            "regression: v1 LoadSidecarPatch still exists");
        Check(v1Type != null && v1Type.GetMethod("DisableMatcenLights", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) != null,
            "regression: v1 DisableMatcenLights still exists");

        // --- Part 2: Pure helpers on the REAL compiled DLL ---
        Console.WriteLine("== Part 2: pure helpers ==");
        Type enemyTypeEnum = acs.GetType("EnemyType") ?? acs.GetType("Overload.EnemyType");
        Check(enemyTypeEnum != null, "Assembly-CSharp EnemyType enum resolves");
        object recoilb = null;
        if (enemyTypeEnum != null)
        {
            try { recoilb = Enum.Parse(enemyTypeEnum, "RECOILB"); } catch { recoilb = null; }
        }
        Check(recoilb != null, "EnemyType.RECOILB parses");
        if (fixType != null && recoilb != null)
        {
            object name = CallStatic(fixType, "PrefabNameFor", recoilb);
            Check((string)name == "entity_enemy_RECOILB", "PrefabNameFor(RECOILB) == entity_enemy_RECOILB (got " + name + ")");
        }
        if (fixType != null)
        {
            Check((bool)CallStatic(fixType, "IsFxName", "fx_thruster_Recoil_1L"), "IsFxName(fx_thruster_Recoil_1L) == true");
            Check((bool)CallStatic(fixType, "IsFxName", "fx_headlight1"), "IsFxName(fx_headlight1) == true");
            Check((bool)CallStatic(fixType, "IsFxName", "fx_"), "IsFxName(fx_) == true");
            Check(!(bool)CallStatic(fixType, "IsFxName", "core"), "IsFxName(core) == false");
            Check(!(bool)CallStatic(fixType, "IsFxName", "bot_Recoil_B"), "IsFxName(bot_Recoil_B) == false");
            Check(!(bool)CallStatic(fixType, "IsFxName", ""), "IsFxName(\"\") == false");
            Check(!(bool)CallStatic(fixType, "IsFxName", (object)null), "IsFxName(null) == false");

            Check((bool)CallStatic(fixType, "ShouldHideBody", "core", true), "ShouldHideBody(core, renderer) == true");
            Check((bool)CallStatic(fixType, "ShouldHideBody", "armL", true), "ShouldHideBody(armL, renderer) == true");
            Check(!(bool)CallStatic(fixType, "ShouldHideBody", "fx_thruster_Recoil_1L", true), "ShouldHideBody(fx_thruster, renderer) == false");
            Check(!(bool)CallStatic(fixType, "ShouldHideBody", "core", false), "ShouldHideBody(core, no renderer) == false");
            Check(!(bool)CallStatic(fixType, "ShouldHideBody", "fx_headlight1", false), "ShouldHideBody(fx_headlight, no renderer) == false");

            Check((bool)CallStatic(fixType, "ShouldHideFx", "fx_thruster_Recoil_1L", true, false), "ShouldHideFx(fx_thruster, renderer) == true");
            Check((bool)CallStatic(fixType, "ShouldHideFx", "fx_headlight1", false, true), "ShouldHideFx(fx_headlight, light) == true");
            Check(!(bool)CallStatic(fixType, "ShouldHideFx", "fx_proflare1", false, false), "ShouldHideFx(fx_proflare, neither) == false");
            Check(!(bool)CallStatic(fixType, "ShouldHideFx", "core", true, false), "ShouldHideFx(core, renderer) == false");
            Check(!(bool)CallStatic(fixType, "ShouldHideFx", "fx_thruster_Recoil_1L", false, false), "ShouldHideFx(fx_thruster, neither) == false");

            Type matType = unityEngine.GetType("UnityEngine.Material");
            Check(matType != null, "UnityEngine.Material resolves");
            if (matType != null)
            {
                object[] nine = new object[9];
                for (int i = 0; i < 9; i++)
                    nine[i] = FormatterServices.GetUninitializedObject(matType);
                Array nineMats = Array.CreateInstance(matType, 9);
                for (int i = 0; i < 9; i++)
                    nineMats.SetValue(nine[i], i);
                // NOTE: the TRUE case (9 real poc materials) cannot be
                // executed outside the Unity player: a Material created
                // via FormatterServices has no native object, and
                // UnityEngine.Object's == treats it as null (fake-null),
                // so the method CORRECTLY refuses it. That is the
                // null-guard working, not a defect -- in the game the
                // materials are real bundle assets (V7 proves 9 exist),
                // and the flight log's d3mesh=1 line only prints when
                // this method returned true. Here we assert the guard
                // fires on the fake-null array.
                Check(!(bool)CallStatic(fixType, "MaterialsMatchMesh", 9, nineMats), "MaterialsMatchMesh(9, 9 uninitialized) == false (Unity fake-null: guard fires)");
                Array eightMats = Array.CreateInstance(matType, 8);
                for (int i = 0; i < 8; i++)
                    eightMats.SetValue(nine[i], i);
                Check(!(bool)CallStatic(fixType, "MaterialsMatchMesh", 9, eightMats), "MaterialsMatchMesh(9, 8 mats) == false");
                Check(!(bool)CallStatic(fixType, "MaterialsMatchMesh", 9, null), "MaterialsMatchMesh(9, null) == false");
                Array emptyMats = Array.CreateInstance(matType, 0);
                Check(!(bool)CallStatic(fixType, "MaterialsMatchMesh", 0, emptyMats), "MaterialsMatchMesh(0, empty) == false");
                Array oneNull = Array.CreateInstance(matType, 9);
                for (int i = 0; i < 9; i++)
                    oneNull.SetValue(nine[i], i);
                oneNull.SetValue(null, 4);
                Check(!(bool)CallStatic(fixType, "MaterialsMatchMesh", 9, oneNull), "MaterialsMatchMesh(9, one null slot) == false");
                Array tenMats = Array.CreateInstance(matType, 10);
                for (int i = 0; i < 9; i++)
                    tenMats.SetValue(nine[i], i);
                tenMats.SetValue(nine[0], 9);
                Check(!(bool)CallStatic(fixType, "MaterialsMatchMesh", 9, tenMats), "MaterialsMatchMesh(9, 10 mats) == false");
            }
        }

        // --- Part 3: Fail-open without a level load ---
        Console.WriteLine("== Part 3: fail-open statics ==");
        if (fixType != null)
        {
            FieldInfo entriesField = fixType.GetField("s_entries", BindingFlags.Static | BindingFlags.NonPublic);
            Check(entriesField != null, "MatcenD3BotFix.s_entries field exists");
            if (entriesField != null)
            {
                ICollection entries = entriesField.GetValue(null) as ICollection;
                Check(entries != null && entries.Count == 0, "s_entries starts empty (inert until a sidecar loads)");
            }
            FieldInfo snapField = fixType.GetField("s_prefabSnapshot", BindingFlags.Static | BindingFlags.NonPublic);
            Check(snapField != null, "MatcenD3BotFix.s_prefabSnapshot field exists");
            if (snapField != null)
            {
                ICollection snap = snapField.GetValue(null) as ICollection;
                Check(snap != null && snap.Count == 0, "s_prefabSnapshot starts empty (inert until a level loads)");
            }
        }

        Console.WriteLine("== HARNESS: " + (s_fail == 0 ? "PASS" : "FAIL") + " (" + s_pass + "/" + (s_pass + s_fail) + " checks) ==");
        return (s_fail == 0) ? 0 : 1;
    }
}
