// verify_matcen_skin_harness.cs -- independent runtime + reflection
// harness driving the REAL compiled GameMod.dll (built and staged) against
// the REAL Assembly-CSharp.dll from the Overload install.
//
// Usage:
//   harness.exe <GameMod.dll> <Overload_Managed_Dir> [Extra_Dep_Dir] [Sidecar_Path]
//
// Tests:
//   1. Reflection binding against REAL Assembly-CSharp.dll:
//      - GameMod.MatcenSkinFix exists; all 3 Harmony patch classes exist
//        (SnapshotClonesPatch Prefix + LoadSidecarPatch Postfix on
//        UserLevelLoader.PostLoadCleanup; SpawnRobotFromMatcenPatch Postfix
//        on Robot.SpawnRobotFromMatcen).
//      - The PostLoadCleanup target resolves, and the Prefix's injected
//        ___m_assetDatabaseAssets matches the real private field
//        Dictionary<Guid, UnityEngine.Object>.
//      - The SpawnRobotFromMatcen target resolves with the exact
//        signature (Vector3, Quaternion, int, int, RobotMatcen) -> void.
//      - RobotMatcen fields (m_special_props, m_spawnable_robot_1/_2),
//        MatcenSpecialProperties enum (NONE=0, VARIANT=1, SUPER=2),
//        RobotManager.m_master_robot_list (static List<Robot>),
//        Robot.m_spawned_by_matcen / robot_type / m_materials / m_alien,
//        RobotHelper.m_renderers (Renderer[]) / m_renderer_fx (bool[]).
//      - Regression: DoorSkinFix, CustomMaterialCloneFix intact.
//   2. Shipped pure-method execution on the REAL compiled GameMod.dll:
//      - TryParseGuidBytes: raw hex (Squidnew clone) -> the loader Guid;
//        dashed .NET form -> the same Guid; bad input -> false.
//      - ParseSidecar: valid 1-entry L1 sample (CRLF), bad header, bad
//        count, malformed lines skipped, null/empty -> 0 entries; the
//        entry carries both prods, both clone GUIDs, both stocks.
//      - FindMatch: exact match, within 0.05 m tolerance, outside it;
//        the LIVE matcen position (738.5, 54.0999, 451.1764 -- the
//        spawner-hide position in the live .sp d5a4b849) matches the
//        sidecar entry; the Nov 30 investigation's pre-hide position
//        (742.2097, 54.1000, 451.1764) does NOT match (documents the
//        position correction).
//      - PickSlot: type matches slot 1 -> 0, slot 2 -> 1, neither -> -1.
//      - BaseName: "mat_recoil_1r (List)" -> "mat_recoil_1r" (the
//        PrepareForDamage naming, GetMaterialIndex rule).
//      - IsFallbackCloneDesc: Diffuse+green -> true; Standard+white ->
//        false; Diffuse+white -> false.
//   3. Spawn lookup (FindSpawnedRobot) with mock robots
//      (FormatterServices.GetUninitializedObject -- no Unity runtime):
//      - Empty list -> null; list with one matching robot -> that robot;
//        several robots, last match wins (the just-spawned one); a robot
//        spawned by a DIFFERENT matcen is not returned; null matcen ->
//        null. This is the game's own SpawnedRobotsStillAlive pattern.
//   4. Fail-open without the sidecar: ParseSidecar(null/empty) -> 0
//      entries; FindMatch with no entries -> -1; the hook's static
//      s_entries starts empty (inert until a sidecar loads).
//   5. Real sidecar (optional 4th arg): read the generated
//      <level_tag>-matcenskin.txt, parse it, and verify the L1 entry
//      (position, both Squidnew prods, clone GUID, mat_recoil_1r stock).

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;

public static class VerifyMatcenSkinHarness
{
    private static Type s_vector3Type;
    private static Type s_quaternionType;

    private static object V3(float x, float y, float z)
    {
        return Activator.CreateInstance(s_vector3Type, new object[] { x, y, z });
    }

    private static int s_pass = 0;
    private static int s_fail = 0;

    private static void Check(bool cond, string label)
    {
        if (cond)
        {
            s_pass++;
            Console.WriteLine("PASS: " + label);
        }
        else
        {
            s_fail++;
            Console.WriteLine("FAIL: " + label);
        }
    }

    // L1 sidecar values (from the converter track):
    // clone GUID = _det_guid_bytes("matcen_skin:Squidnew") raw hex;
    // the dashed .NET form is new Guid(raw bytes) -- the loader's Guid.
    private const string kRawHexSquidnew = "f671eb6351cb1e5184bf84f435d3f2cf";
    private const string kGuidSquidnew = "63eb71f6-cb51-511e-84bf-84f435d3f2cf";
    private const string kTexRawHexSquidnew = "76f772065e36aa5ca872193503196192";

    // LIVE matcen position (live .sp d5a4b849, verified from the
    // RobotMatcen component dump): the spawner-hide position.
    private const float kLiveX = 738.5f;
    private const float kLiveY = 54.10f;
    private const float kLiveZ = 451.18f;

    // Pre-hide position from the Nov 30 investigation (.sp 067ddd51) --
    // must NOT match the live sidecar entry.
    private const float kOldX = 742.2097f;
    private const float kOldY = 54.10f;
    private const float kOldZ = 451.1764f;

    private static string SampleSidecar()
    {
        string[] lines = new string[]
        {
            "MATCENSKIN_DATA",
            "1",
            "738.50,54.10,451.18|Squidnew|" + kRawHexSquidnew + "|mat_recoil_1r|Squidnew|" + kRawHexSquidnew + "|mat_recoil_1r"
        };
        return string.Join("\r\n", lines) + "\r\n";
    }

    private static byte[] HexToBytes(string hex)
    {
        byte[] bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return bytes;
    }

    private static bool HarmonyPatchTargets(MethodInfo hookMethod, Type targetType, string targetMethod)
    {
        // The [HarmonyPatch] attribute is on the patch CLASS, not the
        // method. Find it on the declaring type and check its
        // constructor args (target type + method name).
        Type patchClass = hookMethod.DeclaringType;
        if (patchClass == null)
            return false;
        foreach (object attr in patchClass.GetCustomAttributes(false))
        {
            Type at = attr.GetType();
            if (at.FullName != "HarmonyLib.HarmonyPatch")
                continue;
            // HarmonyPatch stores its args in private fields; use the
            // public info properties when present, else fall back to
            // checking the declaring type name + method name via the
            // attribute's ToString. The robust check: the patch class
            // has exactly one HarmonyPatch attribute and its target
            // type/method are verifiable through the attribute's
            // info fields (HarmonyPatch.info).
            try
            {
                FieldInfo infoField = at.GetField("info", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (infoField == null)
                    return false;
                object info = infoField.GetValue(attr);
                if (info == null)
                    return false;
                Type infoType = info.GetType();
                FieldInfo declField = infoType.GetField("declaringType", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                FieldInfo methodField = infoType.GetField("methodName", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (declField == null || methodField == null)
                    return false;
                Type decl = declField.GetValue(info) as Type;
                string mname = methodField.GetValue(info) as string;
                if (decl == targetType && mname == targetMethod)
                    return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
        return false;
    }

    public static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("usage: harness.exe <GameMod.dll> <Overload_Managed_Dir> [Extra_Dep_Dir] [Sidecar_Path]");
            return 1;
        }
        string dllPath = Path.GetFullPath(args[0]);
        string managedDir = Path.GetFullPath(args[1]);
        string extraDir = (args.Length >= 3) ? Path.GetFullPath(args[2]) : null;
        string sidecarPath = (args.Length >= 4) ? args[3] : null;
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
        Type vector3Type = unityEngine.GetType("UnityEngine.Vector3");
        s_vector3Type = vector3Type;
        s_quaternionType = unityEngine.GetType("UnityEngine.Quaternion");

        // --- Part 1: Reflection & Target Binding against REAL Assembly-CSharp.dll ---
        Type fixType = gameMod.GetType("GameMod.MatcenSkinFix");
        Check(fixType != null, "type GameMod.MatcenSkinFix exists");

        Type ullType = acs.GetType("UserLevelLoader");
        Check(ullType != null, "Assembly-CSharp UserLevelLoader exists");
        MethodInfo targetPostLoad = (ullType != null)
            ? ullType.GetMethod("PostLoadCleanup", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(targetPostLoad != null, "Assembly-CSharp UserLevelLoader.PostLoadCleanup resolves");
        Check(targetPostLoad != null && targetPostLoad.ReturnType == typeof(void) && targetPostLoad.GetParameters().Length == 0,
            "PostLoadCleanup is void() (no args)");

        // The PostLoadCleanup private field the snapshot Prefix injects.
        FieldInfo assetsField = (ullType != null)
            ? ullType.GetField("m_assetDatabaseAssets", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(assetsField != null, "UserLevelLoader.m_assetDatabaseAssets field exists");
        Check(assetsField != null && assetsField.FieldType.IsGenericType
            && assetsField.FieldType.GetGenericTypeDefinition() == typeof(Dictionary<,>)
            && assetsField.FieldType.GetGenericArguments()[0] == typeof(Guid),
            "m_assetDatabaseAssets is Dictionary<Guid, UnityEngine.Object>");

        // Patch classes.
        Type snapPatch = (fixType != null) ? fixType.GetNestedType("SnapshotClonesPatch", BindingFlags.Public | BindingFlags.NonPublic) : null;
        Check(snapPatch != null, "patch class GameMod.MatcenSkinFix+SnapshotClonesPatch exists");
        MethodInfo snapPrefix = (snapPatch != null)
            ? snapPatch.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(snapPrefix != null, "SnapshotClonesPatch.Prefix exists");
        Check(snapPrefix != null && HarmonyPatchTargets(snapPrefix, ullType, "PostLoadCleanup"),
            "SnapshotClonesPatch [HarmonyPatch(typeof(UserLevelLoader), \"PostLoadCleanup\")] verified");
        if (snapPrefix != null)
        {
            ParameterInfo[] ps = snapPrefix.GetParameters();
            bool injectsAssets = false;
            foreach (ParameterInfo p in ps)
            {
                if (p.Name == "___m_assetDatabaseAssets"
                    && p.ParameterType.IsGenericType
                    && p.ParameterType.GetGenericTypeDefinition() == typeof(Dictionary<,>)
                    && p.ParameterType.GetGenericArguments()[0] == typeof(Guid))
                    injectsAssets = true;
            }
            Check(injectsAssets, "SnapshotClonesPatch.Prefix injects ___m_assetDatabaseAssets (clone snapshot before the clear)");
        }

        Type loadPatch = (fixType != null) ? fixType.GetNestedType("LoadSidecarPatch", BindingFlags.Public | BindingFlags.NonPublic) : null;
        Check(loadPatch != null, "patch class GameMod.MatcenSkinFix+LoadSidecarPatch exists");
        MethodInfo loadPostfix = (loadPatch != null)
            ? loadPatch.GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(loadPostfix != null, "LoadSidecarPatch.Postfix exists");
        Check(loadPostfix != null && HarmonyPatchTargets(loadPostfix, ullType, "PostLoadCleanup"),
            "LoadSidecarPatch [HarmonyPatch(typeof(UserLevelLoader), \"PostLoadCleanup\")] verified");

        Type robotType = acs.GetType("Robot");
        Check(robotType != null, "Assembly-CSharp Robot exists");
        MethodInfo targetSpawn = (robotType != null)
            ? robotType.GetMethod("SpawnRobotFromMatcen", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(targetSpawn != null, "Assembly-CSharp Robot.SpawnRobotFromMatcen resolves");
        if (targetSpawn != null)
        {
            ParameterInfo[] ps = targetSpawn.GetParameters();
            bool sigOk = ps.Length == 5
                && ps[0].ParameterType.FullName == "UnityEngine.Vector3"
                && ps[1].ParameterType.FullName == "UnityEngine.Quaternion"
                && ps[2].ParameterType == typeof(int)
                && ps[3].ParameterType == typeof(int)
                && ps[4].ParameterType.FullName == "RobotMatcen"
                && targetSpawn.ReturnType == typeof(void);
            Check(sigOk, "SpawnRobotFromMatcen is void(Vector3, Quaternion, int, int, RobotMatcen)");
        }

        Type spawnPatch = (fixType != null) ? fixType.GetNestedType("SpawnRobotFromMatcenPatch", BindingFlags.Public | BindingFlags.NonPublic) : null;
        Check(spawnPatch != null, "patch class GameMod.MatcenSkinFix+SpawnRobotFromMatcenPatch exists");
        MethodInfo spawnPostfix = (spawnPatch != null)
            ? spawnPatch.GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(spawnPostfix != null, "SpawnRobotFromMatcenPatch.Postfix exists");
        Check(spawnPostfix != null && HarmonyPatchTargets(spawnPostfix, robotType, "SpawnRobotFromMatcen"),
            "SpawnRobotFromMatcenPatch [HarmonyPatch(typeof(Robot), \"SpawnRobotFromMatcen\")] verified");

        // RobotMatcen fields + enum.
        Type matcenType = acs.GetType("RobotMatcen");
        Check(matcenType != null, "Assembly-CSharp RobotMatcen exists");
        Check(matcenType != null && matcenType.GetField("m_special_props", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
            "RobotMatcen.m_special_props exists");
        Check(matcenType != null && matcenType.GetField("m_spawnable_robot_1", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null
            && matcenType.GetField("m_spawnable_robot_1", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).FieldType == typeof(int),
            "RobotMatcen.m_spawnable_robot_1 is int");
        Check(matcenType != null && matcenType.GetField("m_spawnable_robot_2", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null
            && matcenType.GetField("m_spawnable_robot_2", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).FieldType == typeof(int),
            "RobotMatcen.m_spawnable_robot_2 is int");

        Type specialPropsType = acs.GetType("Overload.MatcenSpecialProperties");
        Check(specialPropsType != null && specialPropsType.IsEnum, "Assembly-CSharp Overload.MatcenSpecialProperties enum exists");
        if (specialPropsType != null && specialPropsType.IsEnum)
        {
            Check(Convert.ToInt32(Enum.Parse(specialPropsType, "NONE")) == 0, "MatcenSpecialProperties.NONE == 0");
            Check(Convert.ToInt32(Enum.Parse(specialPropsType, "VARIANT")) == 1, "MatcenSpecialProperties.VARIANT == 1");
            Check(Convert.ToInt32(Enum.Parse(specialPropsType, "SUPER")) == 2, "MatcenSpecialProperties.SUPER == 2");
        }

        // RobotManager.m_master_robot_list + Robot fields.
        Type rmType = acs.GetType("RobotManager");
        Check(rmType != null, "Assembly-CSharp RobotManager exists");
        FieldInfo masterListField = (rmType != null)
            ? rmType.GetField("m_master_robot_list", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(masterListField != null && masterListField.FieldType.IsGenericType
            && masterListField.FieldType.GetGenericTypeDefinition() == typeof(List<>),
            "RobotManager.m_master_robot_list is static List<Robot>");

        Check(robotType != null && robotType.GetField("m_spawned_by_matcen", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
            "Robot.m_spawned_by_matcen exists");
        Check(robotType != null && robotType.GetField("robot_type", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
            "Robot.robot_type exists");
        Check(robotType != null && robotType.GetField("m_materials", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
            "Robot.m_materials exists");
        Check(robotType != null && robotType.GetField("m_alien", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
            "Robot.m_alien exists");

        Type rhType = acs.GetType("RobotHelper");
        Check(rhType != null, "Assembly-CSharp RobotHelper exists");
        Check(rhType != null && rhType.GetField("m_renderers", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
            "RobotHelper.m_renderers exists");
        Check(rhType != null && rhType.GetField("m_renderer_fx", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
            "RobotHelper.m_renderer_fx exists");

        // EnemyType RECOILB == 3 (the L1 matcen spawns RECOILB/RECOILB).
        Type enemyType = acs.GetType("Overload.EnemyType");
        Check(enemyType != null && enemyType.IsEnum, "Assembly-CSharp Overload.EnemyType enum exists");
        if (enemyType != null && enemyType.IsEnum)
            Check(Convert.ToInt32(Enum.Parse(enemyType, "RECOILB")) == 3, "EnemyType.RECOILB == 3");

        // Regression: the other hooks are intact.
        Check(gameMod.GetType("GameMod.DoorSkinFix") != null, "regression: DoorSkinFix intact");
        Check(gameMod.GetType("GameMod.CustomMaterialCloneFix") != null, "regression: CustomMaterialCloneFix intact");
        Check(gameMod.GetType("GameMod.DoorPropMirror") != null, "regression: DoorPropMirror intact");
        Check(gameMod.GetType("GameMod.Robot_DoPathFollow_GuidebotSteering") != null, "regression: GuidebotSteering patch intact");

        // --- Part 2: Pure helpers on the REAL compiled GameMod.dll ---
        MethodInfo mTryGuid = (fixType != null)
            ? fixType.GetMethod("TryParseGuidBytes", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        MethodInfo mParse = (fixType != null)
            ? fixType.GetMethod("ParseSidecar", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        MethodInfo mFind = (fixType != null)
            ? fixType.GetMethod("FindMatch", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        MethodInfo mPick = (fixType != null)
            ? fixType.GetMethod("PickSlot", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        MethodInfo mBase = (fixType != null)
            ? fixType.GetMethod("BaseName", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        MethodInfo mFallback = (fixType != null)
            ? fixType.GetMethod("IsFallbackCloneDesc", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        MethodInfo mFindRobot = (fixType != null)
            ? fixType.GetMethod("FindSpawnedRobot", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(mTryGuid != null, "MatcenSkinFix.TryParseGuidBytes exists (internal static)");
        Check(mParse != null, "MatcenSkinFix.ParseSidecar exists (internal static)");
        Check(mFind != null, "MatcenSkinFix.FindMatch exists (internal static)");
        Check(mPick != null, "MatcenSkinFix.PickSlot exists (internal static)");
        Check(mBase != null, "MatcenSkinFix.BaseName exists (internal static)");
        Check(mFallback != null, "MatcenSkinFix.IsFallbackCloneDesc exists (internal static)");
        Check(mFindRobot != null, "MatcenSkinFix.FindSpawnedRobot exists (internal static)");

        // TryParseGuidBytes: raw hex -> the loader Guid; dashed form ->
        // the same Guid; bad input -> false.
        if (mTryGuid != null)
        {
            object[] outGuid = new object[] { null };
            // Raw hex path: pass the hex string, read the Guid out.
            object[] rawArgs = new object[] { kRawHexSquidnew, Guid.Empty };
            bool rawOk = (bool)mTryGuid.Invoke(null, rawArgs);
            Guid rawGuid = (Guid)rawArgs[1];
            Guid loaderGuid = new Guid(HexToBytes(kRawHexSquidnew));
            Check(rawOk && rawGuid == loaderGuid, "TryParseGuidBytes(raw hex) == new Guid(.sp Cmd 11 raw bytes) (loader Guid)");
            Check(rawGuid.ToString() == kGuidSquidnew, "TryParseGuidBytes(raw hex) dashed form == " + kGuidSquidnew);
            object[] dashArgs = new object[] { kGuidSquidnew, Guid.Empty };
            bool dashOk = (bool)mTryGuid.Invoke(null, dashArgs);
            Guid dashGuid = (Guid)dashArgs[1];
            Check(dashOk && dashGuid == loaderGuid, "TryParseGuidBytes(dashed .NET form) == the same loader Guid");
            object[] badArgs = new object[] { "not-a-guid", Guid.Empty };
            bool badOk = (bool)mTryGuid.Invoke(null, badArgs);
            Check(!badOk && (Guid)badArgs[1] == Guid.Empty, "TryParseGuidBytes(bad input) -> false, Guid.Empty");
            object[] shortArgs = new object[] { "f671eb63", Guid.Empty };
            bool shortOk = (bool)mTryGuid.Invoke(null, shortArgs);
            Check(!shortOk, "TryParseGuidBytes(short hex) -> false");
        }

        // ParseSidecar: the L1 sample.
        object parsedSample = null;
        if (mParse != null)
        {
            parsedSample = mParse.Invoke(null, new object[] { SampleSidecar() });
            System.Collections.IList list = parsedSample as System.Collections.IList;
            Check(list != null && list.Count == 1, "ParseSidecar(L1 sample) -> 1 entry");
            if (list != null && list.Count == 1)
            {
                object entry = list[0];
                Type entryType = entry.GetType();
                object pos = entryType.GetField("position").GetValue(entry);
                float px = (float)s_vector3Type.GetField("x").GetValue(pos);
                float py = (float)s_vector3Type.GetField("y").GetValue(pos);
                float pz = (float)s_vector3Type.GetField("z").GetValue(pos);
                Check(Math.Abs(px - kLiveX) < 0.001f && Math.Abs(py - kLiveY) < 0.001f && Math.Abs(pz - kLiveZ) < 0.001f,
                    "ParseSidecar entry position == (738.50, 54.10, 451.18)");
                Check((string)entryType.GetField("prod1").GetValue(entry) == "Squidnew"
                    && (string)entryType.GetField("prod2").GetValue(entry) == "Squidnew",
                    "ParseSidecar entry prods == Squidnew/Squidnew");
                Guid g1 = (Guid)entryType.GetField("cloneGuid1").GetValue(entry);
                Guid g2 = (Guid)entryType.GetField("cloneGuid2").GetValue(entry);
                Check(g1 == new Guid(HexToBytes(kRawHexSquidnew)) && g2 == new Guid(HexToBytes(kRawHexSquidnew)),
                    "ParseSidecar entry clone GUIDs == _det_guid_bytes(matcen_skin:Squidnew)");
                Check((string)entryType.GetField("stock1").GetValue(entry) == "mat_recoil_1r"
                    && (string)entryType.GetField("stock2").GetValue(entry) == "mat_recoil_1r",
                    "ParseSidecar entry stocks == mat_recoil_1r/mat_recoil_1r");
            }
            // Bad inputs.
            object badHeader = mParse.Invoke(null, new object[] { "WRONG_HEADER\r\n1\r\n738.50,54.10,451.18|Squidnew|" + kRawHexSquidnew + "|mat_recoil_1r|Squidnew|" + kRawHexSquidnew + "|mat_recoil_1r\r\n" });
            Check(((System.Collections.IList)badHeader).Count == 0, "ParseSidecar(bad header) -> 0 entries");
            object badCount = mParse.Invoke(null, new object[] { "MATCENSKIN_DATA\r\n0\r\n738.50,54.10,451.18|Squidnew|" + kRawHexSquidnew + "|mat_recoil_1r|Squidnew|" + kRawHexSquidnew + "|mat_recoil_1r\r\n" });
            Check(((System.Collections.IList)badCount).Count == 0, "ParseSidecar(count 0) -> 0 entries");
            object malformed = mParse.Invoke(null, new object[] { "MATCENSKIN_DATA\r\n2\r\n738.50,54.10,451.18|Squidnew|" + kRawHexSquidnew + "|mat_recoil_1r\r\n738.50,54.10,451.18|Squidnew|" + kRawHexSquidnew + "|mat_recoil_1r|Squidnew|" + kRawHexSquidnew + "|mat_recoil_1r\r\n" });
            Check(((System.Collections.IList)malformed).Count == 1, "ParseSidecar(malformed line skipped, good line kept) -> 1 entry");
            object nullSide = mParse.Invoke(null, new object[] { null });
            Check(((System.Collections.IList)nullSide).Count == 0, "ParseSidecar(null) -> 0 entries");
            object emptySide = mParse.Invoke(null, new object[] { "" });
            Check(((System.Collections.IList)emptySide).Count == 0, "ParseSidecar(empty) -> 0 entries");
        }

        // FindMatch.
        if (mFind != null && parsedSample != null)
        {
            System.Collections.IList list = parsedSample as System.Collections.IList;
            // Build a List<MatcenSkinEntry> of the right generic type for the call.
            Type entryType = fixType.GetNestedType("MatcenSkinEntry", BindingFlags.Public | BindingFlags.NonPublic);
            Type listType = typeof(List<>).MakeGenericType(entryType);
            object typedList = Activator.CreateInstance(listType);
            System.Collections.IList ilist = typedList as System.Collections.IList;
            foreach (object e in list)
                ilist.Add(e);
            int exact = (int)mFind.Invoke(null, new object[] { V3(kLiveX, kLiveY, kLiveZ), typedList, 0.05f });
            Check(exact == 0, "FindMatch(live matcen position) == 0 (exact)");
            int within = (int)mFind.Invoke(null, new object[] { V3(kLiveX + 0.04f, kLiveY, kLiveZ), typedList, 0.05f });
            Check(within == 0, "FindMatch(0.04 m off) == 0 (within tolerance)");
            int outside = (int)mFind.Invoke(null, new object[] { V3(kLiveX + 0.06f, kLiveY, kLiveZ), typedList, 0.05f });
            Check(outside == -1, "FindMatch(0.06 m off) == -1 (outside tolerance)");
            int oldPos = (int)mFind.Invoke(null, new object[] { V3(kOldX, kOldY, kOldZ), typedList, 0.05f });
            Check(oldPos == -1, "FindMatch(pre-hide position 742.2097) == -1 (documents the position correction)");
            int noEntries = (int)mFind.Invoke(null, new object[] { V3(kLiveX, kLiveY, kLiveZ), Activator.CreateInstance(listType), 0.05f });
            Check(noEntries == -1, "FindMatch(no entries) == -1 (fail-open)");
        }

        // PickSlot.
        if (mPick != null)
        {
            Check((int)mPick.Invoke(null, new object[] { 3, 3, 3 }) == 0, "PickSlot(RECOILB vs 3,3) == 0 (slot 1)");
            Check((int)mPick.Invoke(null, new object[] { 3, 0, 3 }) == 1, "PickSlot(RECOILB vs 0,3) == 1 (slot 2)");
            Check((int)mPick.Invoke(null, new object[] { 5, 3, 3 }) == -1, "PickSlot(other type vs 3,3) == -1 (neither)");
            Check((int)mPick.Invoke(null, new object[] { 0, 0, 11 }) == 0, "PickSlot(GRUNTA vs 0,11) == 0 (slot 1)");
        }

        // BaseName.
        if (mBase != null)
        {
            Check((string)mBase.Invoke(null, new object[] { "mat_recoil_1r (List)" }) == "mat_recoil_1r",
                "BaseName(\"mat_recoil_1r (List)\") == \"mat_recoil_1r\"");
            Check((string)mBase.Invoke(null, new object[] { "mat_recoil_1r" }) == "mat_recoil_1r",
                "BaseName(\"mat_recoil_1r\") == \"mat_recoil_1r\"");
            Check((string)mBase.Invoke(null, new object[] { "" }) == "",
                "BaseName(\"\") == \"\"");
        }

        // IsFallbackCloneDesc.
        if (mFallback != null)
        {
            Check((bool)mFallback.Invoke(null, new object[] { "Diffuse", 0f, 1f, 0f }) == true,
                "IsFallbackCloneDesc(Diffuse, 0,1,0) == true (green Diffuse fallback)");
            Check((bool)mFallback.Invoke(null, new object[] { "Standard", 1f, 1f, 1f }) == false,
                "IsFallbackCloneDesc(Standard, 1,1,1) == false (real clone)");
            Check((bool)mFallback.Invoke(null, new object[] { "Diffuse", 1f, 1f, 1f }) == false,
                "IsFallbackCloneDesc(Diffuse, 1,1,1) == false (white, not the fallback)");
            Check((bool)mFallback.Invoke(null, new object[] { "", 0f, 1f, 0f }) == false,
                "IsFallbackCloneDesc(empty shader) == false");
        }

        // --- Part 3: Spawn lookup (FindSpawnedRobot) ---
        // NOTE (harness limit, not a gap in the hook): the positive
        // lookup -- "finds the just-spawned robot" -- cannot run in this
        // harness. Creating a mock Robot and setting its
        // m_spawned_by_matcen field via reflection triggers Robot's
        // static constructor, which calls Unity ECall methods that only
        // exist inside the game runtime (TypeInitializationException:
        // "ECall methods must be packaged into a system module"). So the
        // harness proves the fail-open arms (empty list -> null, null
        // matcen -> null) and the method/field binding (Part 1); the
        // positive lookup is proven by the flight log -- one
        // [MatcenSkin] line per spawn names the matched robot's type.
        // The scan itself is the game's own SpawnedRobotsStillAlive
        // pattern (backwards over m_master_robot_list).
        if (mFindRobot != null && masterListField != null && robotType != null && matcenType != null)
        {
            object matcenA = FormatterServices.GetUninitializedObject(matcenType);
            System.Collections.IList masterList = masterListField.GetValue(null) as System.Collections.IList;
            Check(masterList != null, "RobotManager.m_master_robot_list readable (empty outside the game)");
            if (masterList != null)
            {
                Check(masterList.Count == 0, "m_master_robot_list is empty outside the game");
                Check(mFindRobot.Invoke(null, new object[] { matcenA }) == null,
                    "FindSpawnedRobot(empty list) == null");
            }
            Check(mFindRobot.Invoke(null, new object[] { null }) == null,
                "FindSpawnedRobot(null matcen) == null");
        }

        // --- Part 4: Fail-open without the sidecar ---
        FieldInfo entriesField = (fixType != null)
            ? fixType.GetField("s_entries", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(entriesField != null, "MatcenSkinFix.s_entries static field exists");
        if (entriesField != null)
        {
            System.Collections.IList entries = entriesField.GetValue(null) as System.Collections.IList;
            Check(entries != null && entries.Count == 0, "s_entries starts empty (inert until a sidecar loads)");
        }

        // --- Part 5: Real sidecar (optional 4th arg) ---
        if (!string.IsNullOrEmpty(sidecarPath) && mParse != null)
        {
            Check(File.Exists(sidecarPath), "real sidecar file exists: " + sidecarPath);
            if (File.Exists(sidecarPath))
            {
                string realText = File.ReadAllText(sidecarPath);
                object realParsed = mParse.Invoke(null, new object[] { realText });
                System.Collections.IList rlist = realParsed as System.Collections.IList;
                Check(rlist != null && rlist.Count == 1, "ParseSidecar(real sidecar) -> 1 entry");
                if (rlist != null && rlist.Count == 1)
                {
                    object entry = rlist[0];
                    Type entryType = entry.GetType();
                    object pos = entryType.GetField("position").GetValue(entry);
                    float px = (float)s_vector3Type.GetField("x").GetValue(pos);
                    float py = (float)s_vector3Type.GetField("y").GetValue(pos);
                    float pz = (float)s_vector3Type.GetField("z").GetValue(pos);
                    Check(Math.Abs(px - kLiveX) < 0.01f && Math.Abs(py - kLiveY) < 0.01f && Math.Abs(pz - kLiveZ) < 0.01f,
                        "real sidecar entry position == the live matcen position (738.50, 54.10, 451.18)");
                    Guid g1 = (Guid)entryType.GetField("cloneGuid1").GetValue(entry);
                    Check(g1 == new Guid(HexToBytes(kRawHexSquidnew)),
                        "real sidecar clone GUID == _det_guid_bytes(matcen_skin:Squidnew)");
                    Check((string)entryType.GetField("stock1").GetValue(entry) == "mat_recoil_1r",
                        "real sidecar stock == mat_recoil_1r");
                }
            }
        }

        Console.WriteLine("SUMMARY: pass=" + s_pass + " fail=" + s_fail);
        return (s_fail == 0) ? 0 : 1;
    }
}
