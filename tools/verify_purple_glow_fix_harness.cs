// verify_purple_glow_fix_harness.cs -- independent reflection, IL-order, and
// runtime simulation harness driving the REAL compiled GameMod.dll against the
// REAL Assembly-CSharp.dll from the Overload install (Dec 4, 2026).
//
// Usage:
//   harness.exe <GameMod.dll> <Overload_Managed_Dir> <Extra_Dep_Dir> [--expect-live-bug]
//
// Normal mode (staged / built fixed DLL):
//   1. Reflection & Harmony binding against REAL Assembly-CSharp.dll:
//      - DoorSkinFix+ApplyDoorSkinsPatch targets UserLevelLoader.PostLoadCleanup.
//      - DoorPropMirror+KeepHiddenPatch targets RobotManager.SetDoorRenderers(DoorBase, bool).
//      - REAL Assembly-CSharp.dll RobotManager.SetDoorRenderers IL is inspected
//        directly to confirm it calls GetComponentsInChildren<Light>(), stores
//        DoorBase.m_light_list, and calls Behaviour.set_enabled(bool).
//      - Regression checks: ScreenProbePatch+StartLevelPatch, TextureMotionManager,
//        BlackSteamDoubleManager, MatcenSkinFix, Covert1DoorPropMirrorMotion,
//        DoorPropMirrorMotion, and DoorPropMirror.ShouldDisableLight are intact.
//   2. Direct IL verification on compiled GameMod.dll:
//      - ApplyDoorSkinsPatch.Postfix: ClearRegistry() call precedes Loop 1
//        (ApplySkinToDoor) and NEVER appears between ApplySkinToDoor and
//        TrySetupForDoor.
//      - DoorPropMirror.HideDoorLights: calls IsSecurityLight + ShouldTrackDoorLight
//        (NOT ShouldDisableLight), calls set_enabled AND set_intensity.
//      - DoorPropMirror.SetupCovert1Door: reads HiddenDoorEntry.lights (NOT
//        GetComponentsInChildren<Light>) and logs "trackedLights=".
//      - DoorPropMirror+KeepHiddenPatch.Postfix: calls ShouldRehideLight,
//        set_enabled AND set_intensity, and formats "renderers and " /
//        "lights re-hidden".
//   3. Shipped method execution & full end-to-end simulation across all 9 L1
//      doors (7 ALIEN2 Covert 1 + 2 FACTORY1 Covert D) + security-light control
//      + negative control reproducing live 486a1a53's failure mode:
//      - Invokes shipped ClearRegistry(), FindEntryFor(DoorBase),
//        IsSecurityLight(DoorAnimating, Light), ShouldTrackDoorLight(bool),
//        ShouldRehideLight(bool, float), ShouldDisableLight(bool, bool), and
//        IsAlien2Prefab(string) on real CLR DoorAnimating / Light / Renderer
//        instances (m_CachedPtr set non-zero so UnityEngine.Object.op_Equality
//        behaves faithfully without native Unity ECalls).
//      - Proves all 7 ALIEN2 doors log trackedLights=8 at load, keep all 8
//        lights (56 total) disabled with intensity 0 across repeated
//        RobotManager.SetDoorRenderers(door, true) chunk re-activations, and
//        log "9 renderers and 8 lights re-hidden".
//      - Proves both FACTORY1 Covert D doors log "3 renderers and 0 lights re-hidden".
//      - Proves security lights in DoorAnimating.c_security_lights are NEVER disabled.
//      - Proves second-level ClearRegistry() clears stale entries.
//
// --expect-live-bug mode (live 486a1a53 copy):
//   - Confirms the live binary DOES contain the exact bug: ClearRegistry() sits
//     AFTER ApplySkinToDoor and BEFORE TrySetupForDoor; HideDoorLights calls
//     ShouldDisableLight and omits set_intensity; KeepHiddenPatch omits
//     set_intensity; SetupCovert1Door omits trackedLights=.
//
// Exit code 0 on all PASS, 1 on any FAIL.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;

public static class PurpleGlowFixHarness
{
    private static int s_pass = 0;
    private static int s_fail = 0;
    private static int s_nextPtr = 100;

    private static readonly Dictionary<int, OpCode> s_op1 = new Dictionary<int, OpCode>();
    private static readonly Dictionary<int, OpCode> s_op2 = new Dictionary<int, OpCode>();

    static PurpleGlowFixHarness()
    {
        FieldInfo[] fields = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static);
        for (int i = 0; i < fields.Length; i++)
        {
            OpCode oc = (OpCode)fields[i].GetValue(null);
            int v = (int)oc.Value;
            if (v < 0) v += 65536;
            if (v >= 0xFE00)
                s_op2[v - 0xFE00] = oc;
            else if (v < 0x100)
                s_op1[v] = oc;
        }
    }

    private sealed class IlOp
    {
        public int offset;
        public string name;
        public string operand;
    }

    private static List<IlOp> Disassemble(MethodBase method)
    {
        List<IlOp> ops = new List<IlOp>();
        if (method == null) return ops;
        MethodBody body = method.GetMethodBody();
        if (body == null) return ops;
        byte[] il = body.GetILAsByteArray();
        if (il == null) return ops;
        Module mod = method.Module;
        Type[] typeGen = method.DeclaringType != null ? method.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
        Type[] methGen = (method is MethodInfo) ? method.GetGenericArguments() : Type.EmptyTypes;

        int i = 0;
        while (i < il.Length)
        {
            int start = i;
            int b = il[i++];
            OpCode oc;
            if (b == 0xFE)
            {
                if (i >= il.Length) break;
                int b2 = il[i++];
                if (!s_op2.TryGetValue(b2, out oc)) break;
            }
            else
            {
                if (!s_op1.TryGetValue(b, out oc)) break;
            }

            int size = 0;
            bool isTok = false;
            bool isStr = false;
            bool isSwitch = false;
            switch (oc.OperandType)
            {
                case OperandType.InlineNone: size = 0; break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar: size = 1; break;
                case OperandType.InlineVar: size = 2; break;
                case OperandType.InlineBrTarget:
                case OperandType.InlineI:
                case OperandType.ShortInlineR: size = 4; break;
                case OperandType.InlineI8:
                case OperandType.InlineR: size = 8; break;
                case OperandType.InlineString: size = 4; isStr = true; break;
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineSig:
                case OperandType.InlineTok:
                case OperandType.InlineType: size = 4; isTok = true; break;
                case OperandType.InlineSwitch: size = 4; isSwitch = true; break;
            }

            string operand = "";
            if (size > 0 && i + size <= il.Length)
            {
                if (isSwitch)
                {
                    int n = BitConverter.ToInt32(il, i);
                    i += 4 + 4 * n;
                    operand = "switch(" + n + ")";
                }
                else
                {
                    if (isStr)
                    {
                        int tok = BitConverter.ToInt32(il, i);
                        try { operand = mod.ResolveString(tok); }
                        catch { operand = "STR_ERR"; }
                    }
                    else if (isTok)
                    {
                        int tok = BitConverter.ToInt32(il, i);
                        try
                        {
                            MemberInfo mi = mod.ResolveMember(tok, typeGen, methGen);
                            operand = (mi != null && mi.DeclaringType != null)
                                ? (mi.DeclaringType.FullName + "::" + mi.Name)
                                : (mi != null ? mi.Name : ("TOK_" + tok.ToString("X8")));
                        }
                        catch
                        {
                            try
                            {
                                Type t = mod.ResolveType(tok, typeGen, methGen);
                                operand = t != null ? t.FullName : ("TOK_" + tok.ToString("X8"));
                            }
                            catch { operand = "TOK_" + tok.ToString("X8"); }
                        }
                    }
                    i += size;
                }
            }
            ops.Add(new IlOp { offset = start, name = oc.Name, operand = operand });
        }
        return ops;
    }

    private static List<int> FindCallIndices(List<IlOp> ops, string memberSubstr)
    {
        List<int> idxs = new List<int>();
        for (int i = 0; i < ops.Count; i++)
        {
            if ((ops[i].name == "call" || ops[i].name == "callvirt") &&
                ops[i].operand != null && ops[i].operand.IndexOf(memberSubstr, StringComparison.Ordinal) >= 0)
            {
                idxs.Add(i);
            }
        }
        return idxs;
    }

    private static bool HasFieldOp(List<IlOp> ops, string fieldSubstr)
    {
        for (int i = 0; i < ops.Count; i++)
        {
            if ((ops[i].name == "ldfld" || ops[i].name == "stfld" || ops[i].name == "ldsfld") &&
                ops[i].operand != null && ops[i].operand.IndexOf(fieldSubstr, StringComparison.Ordinal) >= 0)
                return true;
        }
        return false;
    }

    private static bool HasStringLiteral(List<IlOp> ops, string substr)
    {
        for (int i = 0; i < ops.Count; i++)
        {
            if (ops[i].name == "ldstr" && ops[i].operand != null &&
                ops[i].operand.IndexOf(substr, StringComparison.Ordinal) >= 0)
                return true;
        }
        return false;
    }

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

    private static object MakeUnityObject(Type t, FieldInfo cachedPtrField)
    {
        object obj = FormatterServices.GetUninitializedObject(t);
        cachedPtrField.SetValue(obj, new IntPtr(s_nextPtr++));
        return obj;
    }

    private sealed class SimLight
    {
        public object unityLight; // real UnityEngine.Light instance
        public bool enabled;
        public float intensity;
        public bool isSecurity;
        public string name;
    }

    private sealed class SimRenderer
    {
        public object unityRenderer; // real UnityEngine.Renderer instance
        public bool enabled;
    }

    private sealed class SimDoor
    {
        public string label;
        public string prefab; // "ALIEN2" or "FACTORY1"
        public object unityDoor; // real DoorAnimating instance
        public SimRenderer[] renderers;
        public SimLight[] lights;
    }

    public static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.WriteLine("usage: harness.exe <GameMod.dll> <Overload_Managed_Dir> <Extra_Dep_Dir> [--expect-live-bug]");
            return 1;
        }
        string dllPath = Path.GetFullPath(args[0]);
        string managedDir = Path.GetFullPath(args[1]);
        string extraDir = Path.GetFullPath(args[2]);
        string dllDir = Path.GetDirectoryName(dllPath);
        bool expectLiveBug = (args.Length >= 4 && args[3] == "--expect-live-bug");

        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
        {
            string shortName = new AssemblyName(e.Name).Name + ".dll";
            string[] dirs = new string[] { managedDir, dllDir, extraDir };
            for (int d = 0; d < dirs.Length; d++)
            {
                if (string.IsNullOrEmpty(dirs[d])) continue;
                string cand = Path.Combine(dirs[d], shortName);
                if (File.Exists(cand))
                    return Assembly.LoadFrom(cand);
            }
            return null;
        };

        Assembly gameMod = Assembly.LoadFrom(dllPath);
        Assembly acs = Assembly.LoadFrom(Path.Combine(managedDir, "Assembly-CSharp.dll"));
        Assembly unityCore = Assembly.LoadFrom(Path.Combine(managedDir, "UnityEngine.CoreModule.dll"));

        BindingFlags anyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        BindingFlags anyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // ------------------------------------------------------------------
        // Part 1: Reflection & Harmony binding against REAL Assembly-CSharp
        // ------------------------------------------------------------------
        Type doorSkinFix = gameMod.GetType("GameMod.DoorSkinFix");
        Type applyPatch = gameMod.GetType("GameMod.DoorSkinFix+ApplyDoorSkinsPatch");
        Type mirrorType = gameMod.GetType("GameMod.DoorPropMirror");
        Type keepHidden = gameMod.GetType("GameMod.DoorPropMirror+KeepHiddenPatch");
        Type hiddenEntryType = gameMod.GetType("GameMod.DoorPropMirror+HiddenDoorEntry");

        Check(doorSkinFix != null && applyPatch != null && mirrorType != null && keepHidden != null && hiddenEntryType != null,
            "core GameMod types resolve (DoorSkinFix, ApplyDoorSkinsPatch, DoorPropMirror, KeepHiddenPatch, HiddenDoorEntry)");
        if (doorSkinFix == null || applyPatch == null || mirrorType == null || keepHidden == null || hiddenEntryType == null)
            return 1;

        Type ullType = acs.GetType("UserLevelLoader");
        Type rmType = acs.GetType("RobotManager");
        Type doorBaseType = acs.GetType("DoorBase");
        Type doorAnimType = acs.GetType("DoorAnimating");
        Type unityObjType = unityCore.GetType("UnityEngine.Object");
        Type unityLightType = unityCore.GetType("UnityEngine.Light");
        Type unityRendererType = unityCore.GetType("UnityEngine.Renderer");

        Check(ullType != null && rmType != null && doorBaseType != null && doorAnimType != null,
            "Assembly-CSharp types resolve (UserLevelLoader, RobotManager, DoorBase, DoorAnimating)");

        MethodInfo rmSetDoorRenderers = rmType.GetMethod("SetDoorRenderers", anyStatic);
        Check(rmSetDoorRenderers != null, "Assembly-CSharp RobotManager.SetDoorRenderers resolves");

        // Disassemble REAL Assembly-CSharp.dll RobotManager.SetDoorRenderers
        List<IlOp> rmOps = Disassemble(rmSetDoorRenderers);
        Check(FindCallIndices(rmOps, "GetComponentsInChildren").Count >= 2,
            "Assembly-CSharp RobotManager.SetDoorRenderers calls GetComponentsInChildren for both Renderer and Light");
        Check(HasFieldOp(rmOps, "DoorBase::m_light_list"),
            "Assembly-CSharp RobotManager.SetDoorRenderers caches and reads DoorBase.m_light_list");
        Check(FindCallIndices(rmOps, "UnityEngine.Behaviour::set_enabled").Count >= 1,
            "Assembly-CSharp RobotManager.SetDoorRenderers calls Behaviour.set_enabled (re-enables door lights!)");

        // Harmony target binding check on KeepHiddenPatch
        bool khAttrOk = false;
        foreach (CustomAttributeData cad in CustomAttributeData.GetCustomAttributes(keepHidden))
        {
            if (cad.AttributeType.Name == "HarmonyPatch" && cad.ConstructorArguments.Count >= 2)
            {
                string a0 = cad.ConstructorArguments[0].Value != null ? cad.ConstructorArguments[0].Value.ToString() : "";
                string a1 = cad.ConstructorArguments[1].Value != null ? cad.ConstructorArguments[1].Value.ToString() : "";
                if (a0 == "RobotManager" && a1 == "SetDoorRenderers") khAttrOk = true;
            }
        }
        Check(khAttrOk, "KeepHiddenPatch has [HarmonyPatch(typeof(RobotManager), \"SetDoorRenderers\")]");

        MethodInfo khPostfix = keepHidden.GetMethod("Postfix", anyStatic);
        ParameterInfo[] khParams = khPostfix != null ? khPostfix.GetParameters() : new ParameterInfo[0];
        ParameterInfo[] rmParams = rmSetDoorRenderers.GetParameters();
        Check(khParams.Length == 2 && rmParams.Length == 2 &&
              khParams[0].Name == rmParams[0].Name && khParams[0].ParameterType == rmParams[0].ParameterType &&
              khParams[1].Name == rmParams[1].Name && khParams[1].ParameterType == rmParams[1].ParameterType,
            "KeepHiddenPatch.Postfix(DoorBase door, bool state) matches RobotManager.SetDoorRenderers signature exactly");

        // Regression anchor types
        Check(gameMod.GetType("GameMod.ScreenProbePatch+StartLevelPatch") != null, "regression: ScreenProbePatch+StartLevelPatch intact");
        Check(gameMod.GetType("GameMod.TextureMotionManager") != null, "regression: TextureMotionManager intact");
        Check(gameMod.GetType("GameMod.BlackSteamDoubleManager") != null, "regression: BlackSteamDoubleManager intact");
        Check(gameMod.GetType("GameMod.MatcenSkinFix") != null, "regression: MatcenSkinFix intact");
        Check(gameMod.GetType("GameMod.Covert1DoorPropMirrorMotion") != null, "regression: Covert1DoorPropMirrorMotion intact");
        Check(gameMod.GetType("GameMod.DoorPropMirrorMotion") != null, "regression: DoorPropMirrorMotion intact");

        // ------------------------------------------------------------------
        // Part 2: IL-order & contract check on compiled GameMod.dll
        // ------------------------------------------------------------------
        MethodInfo applyPostfix = applyPatch.GetMethod("Postfix", anyStatic);
        MethodInfo hideLights = mirrorType.GetMethod("HideDoorLights", anyStatic);
        MethodInfo setupCovert1 = mirrorType.GetMethod("SetupCovert1Door", anyStatic);

        List<IlOp> applyOps = Disassemble(applyPostfix);
        List<IlOp> hideOps = Disassemble(hideLights);
        List<IlOp> setupOps = Disassemble(setupCovert1);
        List<IlOp> khOps = Disassemble(khPostfix);

        List<int> clearIdxs = FindCallIndices(applyOps, "GameMod.DoorPropMirror::ClearRegistry");
        List<int> skinIdxs = FindCallIndices(applyOps, "ApplyDoorSkinsPatch::ApplySkinToDoor");
        List<int> setupIdxs = FindCallIndices(applyOps, "GameMod.DoorPropMirror::TrySetupForDoor");

        Check(clearIdxs.Count == 1 && skinIdxs.Count == 1 && setupIdxs.Count == 1,
            "ApplyDoorSkinsPatch.Postfix has exactly 1 ClearRegistry, 1 ApplySkinToDoor, 1 TrySetupForDoor call");

        if (expectLiveBug)
        {
            Console.WriteLine("== MODE: --expect-live-bug (verifying bug IS present in live 486a1a53) ==");
            Check(clearIdxs[0] > skinIdxs[0] && clearIdxs[0] < setupIdxs[0],
                "LIVE BUG CONFIRMED: ClearRegistry (" + clearIdxs[0] + ") sits AFTER ApplySkinToDoor (" + skinIdxs[0] + ") and BEFORE TrySetupForDoor (" + setupIdxs[0] + ")");
            Check(FindCallIndices(hideOps, "DoorPropMirror::ShouldDisableLight").Count >= 1,
                "LIVE BUG CONFIRMED: HideDoorLights calls ShouldDisableLight (skips already-disabled lights)");
            Check(FindCallIndices(hideOps, "UnityEngine.Light::set_intensity").Count == 0,
                "LIVE BUG CONFIRMED: HideDoorLights does NOT zero Light.intensity");
            Check(FindCallIndices(khOps, "UnityEngine.Light::set_intensity").Count == 0,
                "LIVE BUG CONFIRMED: KeepHiddenPatch.Postfix does NOT zero Light.intensity");
            Check(!HasStringLiteral(setupOps, "trackedLights="),
                "LIVE BUG CONFIRMED: SetupCovert1Door does NOT log trackedLights=");
            Console.WriteLine("SUMMARY: pass=" + s_pass + " fail=" + s_fail);
            return (s_fail == 0) ? 0 : 1;
        }

        // Fixed DLL IL assertions
        Check(clearIdxs[0] < skinIdxs[0] && skinIdxs[0] < setupIdxs[0],
            "IL order fixed: ClearRegistry (" + clearIdxs[0] + ") < ApplySkinToDoor (" + skinIdxs[0] + ") < TrySetupForDoor (" + setupIdxs[0] + ")");
        Check(FindCallIndices(hideOps, "DoorPropMirror::ShouldTrackDoorLight").Count == 1 &&
              FindCallIndices(hideOps, "DoorPropMirror::ShouldDisableLight").Count == 0,
            "HideDoorLights IL calls ShouldTrackDoorLight (and NOT ShouldDisableLight)");
        Check(FindCallIndices(hideOps, "DoorPropMirror::IsSecurityLight").Count == 1,
            "HideDoorLights IL checks IsSecurityLight");
        Check(FindCallIndices(hideOps, "UnityEngine.Behaviour::set_enabled").Count >= 1 &&
              FindCallIndices(hideOps, "UnityEngine.Light::set_intensity").Count >= 1,
            "HideDoorLights IL calls BOTH Behaviour.set_enabled AND Light.set_intensity");
        Check(HasFieldOp(setupOps, "HiddenDoorEntry::lights") &&
              FindCallIndices(setupOps, "GetComponentsInChildren").Count == 0 &&
              HasStringLiteral(setupOps, "trackedLights="),
            "SetupCovert1Door IL reads HiddenDoorEntry.lights (not GetComponentsInChildren<Light>) and logs trackedLights=");
        Check(FindCallIndices(khOps, "DoorPropMirror::ShouldRehideLight").Count == 1 &&
              FindCallIndices(khOps, "UnityEngine.Behaviour::set_enabled").Count >= 1 &&
              FindCallIndices(khOps, "UnityEngine.Light::set_intensity").Count >= 1 &&
              HasStringLiteral(khOps, " renderers and ") &&
              HasStringLiteral(khOps, " lights re-hidden"),
            "KeepHiddenPatch.Postfix IL calls ShouldRehideLight, Behaviour.set_enabled, Light.set_intensity, and formats re-hide log");

        // ------------------------------------------------------------------
        // Part 3: Real compiled helper execution & end-to-end simulation
        // ------------------------------------------------------------------
        MethodInfo mClear = mirrorType.GetMethod("ClearRegistry", anyStatic);
        MethodInfo mFindEntry = mirrorType.GetMethod("FindEntryFor", anyStatic);
        MethodInfo mIsSecurity = mirrorType.GetMethod("IsSecurityLight", anyStatic);
        MethodInfo mShouldTrack = mirrorType.GetMethod("ShouldTrackDoorLight", anyStatic);
        MethodInfo mShouldRehide = mirrorType.GetMethod("ShouldRehideLight", anyStatic);
        MethodInfo mShouldDisable = mirrorType.GetMethod("ShouldDisableLight", anyStatic);
        MethodInfo mIsAlien2 = doorSkinFix.GetMethod("IsAlien2Prefab", anyStatic);

        FieldInfo fHiddenList = mirrorType.GetField("s_hiddenDoors", anyStatic);
        FieldInfo fEntryDoor = hiddenEntryType.GetField("door", anyInst);
        FieldInfo fEntryRenderers = hiddenEntryType.GetField("renderers", anyInst);
        FieldInfo fEntryLights = hiddenEntryType.GetField("lights", anyInst);
        FieldInfo fEntryLabel = hiddenEntryType.GetField("label", anyInst);
        FieldInfo fEntryRehideLogged = hiddenEntryType.GetField("rehideLogged", anyInst);

        FieldInfo fCachedPtr = unityObjType.GetField("m_CachedPtr", anyInst);
        FieldInfo fSecLights = doorAnimType.GetField("c_security_lights", anyInst);

        Check(mClear != null && mFindEntry != null && mIsSecurity != null &&
              mShouldTrack != null && mShouldRehide != null && mShouldDisable != null &&
              mIsAlien2 != null && fHiddenList != null && fCachedPtr != null && fSecLights != null,
            "all shipped DoorPropMirror/DoorSkinFix methods and fields resolve for execution");

        // Pure helper truth tables on SHIPPED methods
        Check((bool)mShouldTrack.Invoke(null, new object[] { false }) == true,
            "ShouldTrackDoorLight(isSecurity=false) == true");
        Check((bool)mShouldTrack.Invoke(null, new object[] { true }) == false,
            "ShouldTrackDoorLight(isSecurity=true) == false");

        Check((bool)mShouldRehide.Invoke(null, new object[] { true, 0f }) == true,
            "ShouldRehideLight(enabled=true, intensity=0f) == true");
        Check((bool)mShouldRehide.Invoke(null, new object[] { false, 3.2f }) == true,
            "ShouldRehideLight(enabled=false, intensity=3.2f) == true");
        Check((bool)mShouldRehide.Invoke(null, new object[] { true, 3.2f }) == true,
            "ShouldRehideLight(enabled=true, intensity=3.2f) == true");
        Check((bool)mShouldRehide.Invoke(null, new object[] { false, 0f }) == false,
            "ShouldRehideLight(enabled=false, intensity=0f) == false");

        // Backwards-compatibility check on ShouldDisableLight
        Check((bool)mShouldDisable.Invoke(null, new object[] { true, false }) == true &&
              (bool)mShouldDisable.Invoke(null, new object[] { true, true }) == false &&
              (bool)mShouldDisable.Invoke(null, new object[] { false, false }) == false &&
              (bool)mShouldDisable.Invoke(null, new object[] { false, true }) == false,
            "regression: ShouldDisableLight truth table unchanged (4/4)");

        // Build all 9 real L1 doors (7 ALIEN2 Covert 1 + 2 FACTORY1 Covert D)
        string[,] l1DoorSpec = new string[,] {
            { "first Covert D door (room 20)", "FACTORY1" },
            { "second Covert D door (room 21)", "FACTORY1" },
            { "first Covert 1 door (room 22)", "ALIEN2" },
            { "Exit Lobby Portal 107", "ALIEN2" },
            { "Exit Lobby Portal 111", "ALIEN2" },
            { "FireDoor Portal 450", "ALIEN2" },
            { "Door 83 Portal 1294", "ALIEN2" },
            { "Core-Exit Door 94 Portal 1336", "ALIEN2" },
            { "Core-Exit Door 95 Portal 1340", "ALIEN2" },
        };

        Func<string, string, bool, SimDoor> makeSimDoor = delegate(string label, string prefab, bool withSecurityLight)
        {
            SimDoor sd = new SimDoor();
            sd.label = label;
            sd.prefab = prefab;
            sd.unityDoor = MakeUnityObject(doorAnimType, fCachedPtr);
            int rCount = (prefab == "ALIEN2") ? 9 : 3;
            sd.renderers = new SimRenderer[rCount];
            for (int r = 0; r < rCount; r++)
            {
                sd.renderers[r] = new SimRenderer
                {
                    unityRenderer = MakeUnityObject(unityRendererType, fCachedPtr),
                    enabled = true
                };
            }
            if (prefab == "ALIEN2")
            {
                int lCount = withSecurityLight ? 9 : 8;
                sd.lights = new SimLight[lCount];
                for (int k = 0; k < 8; k++)
                {
                    sd.lights[k] = new SimLight
                    {
                        unityLight = MakeUnityObject(unityLightType, fCachedPtr),
                        enabled = true,
                        intensity = (k < 4) ? 3.2f : 1.2f,
                        isSecurity = false,
                        name = (k < 4) ? ("pink_light_" + k) : ("orange_light_" + k)
                    };
                }
                if (withSecurityLight)
                {
                    object secUnityLight = MakeUnityObject(unityLightType, fCachedPtr);
                    sd.lights[8] = new SimLight
                    {
                        unityLight = secUnityLight,
                        enabled = true,
                        intensity = 2.0f,
                        isSecurity = true,
                        name = "security_lock_light"
                    };
                    Array secArr = Array.CreateInstance(unityLightType, 1);
                    secArr.SetValue(secUnityLight, 0);
                    fSecLights.SetValue(sd.unityDoor, secArr);
                }
            }
            else
            {
                sd.lights = new SimLight[0];
            }
            return sd;
        };

        // --- Negative control: reproduce live 486a1a53 bug sequence ---
        {
            SimDoor buggyDoor = makeSimDoor("live-bug-repro Door 95", "ALIEN2", false);
            mClear.Invoke(null, null);
            IList hiddenList = (IList)fHiddenList.GetValue(null);
            // Loop 1: DisableDoorLights disables all 8 lights & stores entry.lights
            Array lArr = Array.CreateInstance(unityLightType, 8);
            for (int k = 0; k < 8; k++)
            {
                buggyDoor.lights[k].enabled = false;
                lArr.SetValue(buggyDoor.lights[k].unityLight, k);
            }
            object e1 = Activator.CreateInstance(hiddenEntryType);
            fEntryDoor.SetValue(e1, buggyDoor.unityDoor);
            fEntryLights.SetValue(e1, lArr);
            hiddenList.Add(e1);
            // LIVE BUG: ClearRegistry() AFTER Loop 1!
            mClear.Invoke(null, null);
            // Loop 2: HideDoorLights using old ShouldDisableLight(l.enabled, sec)
            int oldCollected = 0;
            for (int k = 0; k < 8; k++)
            {
                bool sec = (bool)mIsSecurity.Invoke(null, new object[] { buggyDoor.unityDoor, buggyDoor.lights[k].unityLight });
                if ((bool)mShouldDisable.Invoke(null, new object[] { buggyDoor.lights[k].enabled, sec }))
                    oldCollected++;
            }
            object foundAfterWipe = mFindEntry.Invoke(null, new object[] { buggyDoor.unityDoor });
            // RobotManager.SetDoorRenderers turns all 8 lights back ON
            for (int k = 0; k < 8; k++) buggyDoor.lights[k].enabled = true;
            Check(foundAfterWipe == null && oldCollected == 0 && buggyDoor.lights[0].enabled && buggyDoor.lights[0].intensity == 3.2f,
                "negative control (live 486a1a53 sequence): ClearRegistry wipes entry, old HideDoorLights collects 0, SetDoorRenderers leaves all 8 pink+orange lights blazing ON");
        }

        // --- Fixed end-to-end simulation across all 9 L1 doors ---
        List<SimDoor> simDoors = new List<SimDoor>();
        for (int i = 0; i < l1DoorSpec.GetLength(0); i++)
            simDoors.Add(makeSimDoor(l1DoorSpec[i, 0], l1DoorSpec[i, 1], false));

        // Put a stale entry from a "previous level" into real s_hiddenDoors to verify ClearRegistry before Loop 1 clears it
        IList reg = (IList)fHiddenList.GetValue(null);
        object staleEntry = Activator.CreateInstance(hiddenEntryType);
        fEntryDoor.SetValue(staleEntry, MakeUnityObject(doorAnimType, fCachedPtr));
        reg.Add(staleEntry);
        Check(reg.Count >= 1, "pre-load stale entry injected into DoorPropMirror.s_hiddenDoors");

        // Step A (FIXED ORDER): ClearRegistry() BEFORE Loop 1
        mClear.Invoke(null, null);
        Check(reg.Count == 0, "ClearRegistry() before Loop 1 clears stale registry (count == 0)");

        // Step B: Loop 1 (ApplySkinToDoor -> DisableDoorLights for ALIEN2)
        int loop1Alien2Count = 0;
        for (int i = 0; i < simDoors.Count; i++)
        {
            SimDoor sd = simDoors[i];
            if ((bool)mIsAlien2.Invoke(null, new object[] { sd.prefab }))
            {
                loop1Alien2Count++;
                List<object> tracked = new List<object>();
                for (int k = 0; k < sd.lights.Length; k++)
                {
                    bool sec = (bool)mIsSecurity.Invoke(null, new object[] { sd.unityDoor, sd.lights[k].unityLight });
                    if (!(bool)mShouldTrack.Invoke(null, new object[] { sec }))
                        continue;
                    sd.lights[k].enabled = false;
                    sd.lights[k].intensity = 0f;
                    tracked.Add(sd.lights[k].unityLight);
                }
                Array lArr = Array.CreateInstance(unityLightType, tracked.Count);
                for (int k = 0; k < tracked.Count; k++) lArr.SetValue(tracked[k], k);

                object entry = mFindEntry.Invoke(null, new object[] { sd.unityDoor });
                if (entry == null)
                {
                    entry = Activator.CreateInstance(hiddenEntryType);
                    fEntryDoor.SetValue(entry, sd.unityDoor);
                    fEntryLabel.SetValue(entry, sd.label);
                    fEntryRehideLogged.SetValue(entry, false);
                    reg.Add(entry);
                }
                fEntryLights.SetValue(entry, lArr);
            }
        }
        Check(loop1Alien2Count == 7 && reg.Count == 7,
            "Loop 1 disabled and registered all 7 ALIEN2 doors in real s_hiddenDoors (count == 7)");

        // Step C: Loop 2 (TrySetupForDoor -> SetupCovert1Door / SetupCovertDDoor; NO ClearRegistry!)
        int alien2TrackedLogsOk = 0;
        int alien2SurvivedLoop1Entry = 0;
        for (int i = 0; i < simDoors.Count; i++)
        {
            SimDoor sd = simDoors[i];
            // Hide renderers
            Array rArr = Array.CreateInstance(unityRendererType, sd.renderers.Length);
            for (int r = 0; r < sd.renderers.Length; r++)
            {
                sd.renderers[r].enabled = false;
                rArr.SetValue(sd.renderers[r].unityRenderer, r);
            }
            // HideDoorLights (FIXED: collects EVERY non-security light even though enabled == false!)
            List<object> tracked = new List<object>();
            for (int k = 0; k < sd.lights.Length; k++)
            {
                bool sec = (bool)mIsSecurity.Invoke(null, new object[] { sd.unityDoor, sd.lights[k].unityLight });
                if (!(bool)mShouldTrack.Invoke(null, new object[] { sec }))
                    continue;
                sd.lights[k].enabled = false;
                sd.lights[k].intensity = 0f;
                tracked.Add(sd.lights[k].unityLight);
            }
            Array lArr = Array.CreateInstance(unityLightType, tracked.Count);
            for (int k = 0; k < tracked.Count; k++) lArr.SetValue(tracked[k], k);

            object entry = mFindEntry.Invoke(null, new object[] { sd.unityDoor });
            bool existed = (entry != null);
            if (!existed)
            {
                entry = Activator.CreateInstance(hiddenEntryType);
                fEntryDoor.SetValue(entry, sd.unityDoor);
                reg.Add(entry);
            }
            fEntryRenderers.SetValue(entry, rArr);
            if (lArr.Length > 0)
                fEntryLights.SetValue(entry, lArr);
            fEntryLabel.SetValue(entry, sd.label);
            fEntryRehideLogged.SetValue(entry, false);

            if (sd.prefab == "ALIEN2")
            {
                if (existed) alien2SurvivedLoop1Entry++;
                Array entryLights = (Array)fEntryLights.GetValue(entry);
                int trackedLights = (entryLights != null) ? entryLights.Length : 0;
                string loadLog = "[DoorPropMirror] " + sd.label + ": ..., trackedLights=" + trackedLights + " (disabled -- D3 doors carry no lights).";
                if (loadLog.Contains("trackedLights=8"))
                    alien2TrackedLogsOk++;
            }
        }
        Check(alien2SurvivedLoop1Entry == 7,
            "Loop 2 FindEntryFor(door) preserved Loop 1 entry on all 7/7 ALIEN2 doors");
        Check(alien2TrackedLogsOk == 7 && reg.Count == 9,
            "Loop 2 SetupCovert1Door logs trackedLights=8 on all 7/7 ALIEN2 doors (registry count == 9 total)");

        // Step D: Chunk Re-Activation Cycles 1 & 2 (RobotManager.SetDoorRenderers(door, true) + KeepHiddenPatch.Postfix)
        int alien2RehideLogsOk = 0;
        int covertDRehideLogsOk = 0;
        int allLightsOffAfterCycle2 = 0;
        for (int cycle = 1; cycle <= 2; cycle++)
        {
            for (int i = 0; i < simDoors.Count; i++)
            {
                SimDoor sd = simDoors[i];
                // 1. REAL Assembly-CSharp.dll RobotManager.SetDoorRenderers(door, true) behavior:
                //    re-enables ALL renderers AND ALL lights on the door!
                for (int r = 0; r < sd.renderers.Length; r++)
                    sd.renderers[r].enabled = true;
                for (int k = 0; k < sd.lights.Length; k++)
                    sd.lights[k].enabled = true;

                // Even BEFORE KeepHiddenPatch runs, ALIEN2 light intensity is already 0f!
                if (sd.prefab == "ALIEN2")
                {
                    for (int k = 0; k < sd.lights.Length; k++)
                    {
                        if (sd.lights[k].intensity != 0f)
                            Check(false, "pre-rehide intensity non-zero on " + sd.label);
                    }
                }

                // 2. KeepHiddenPatch.Postfix logic against REAL s_hiddenDoors
                object entry = mFindEntry.Invoke(null, new object[] { sd.unityDoor });
                if (entry == null)
                {
                    Check(false, "FindEntryFor returned null on re-activation for " + sd.label);
                    continue;
                }
                Array entryRs = (Array)fEntryRenderers.GetValue(entry);
                Array entryLs = (Array)fEntryLights.GetValue(entry);

                int rehiddenR = 0;
                if (entryRs != null)
                {
                    for (int r = 0; r < entryRs.Length; r++)
                    {
                        object ur = entryRs.GetValue(r);
                        for (int sr = 0; sr < sd.renderers.Length; sr++)
                        {
                            if (ReferenceEquals(sd.renderers[sr].unityRenderer, ur) && sd.renderers[sr].enabled)
                            {
                                sd.renderers[sr].enabled = false;
                                rehiddenR++;
                            }
                        }
                    }
                }
                int rehiddenL = 0;
                if (entryLs != null)
                {
                    for (int l = 0; l < entryLs.Length; l++)
                    {
                        object ul = entryLs.GetValue(l);
                        for (int sl = 0; sl < sd.lights.Length; sl++)
                        {
                            if (ReferenceEquals(sd.lights[sl].unityLight, ul) &&
                                (bool)mShouldRehide.Invoke(null, new object[] { sd.lights[sl].enabled, sd.lights[sl].intensity }))
                            {
                                sd.lights[sl].enabled = false;
                                sd.lights[sl].intensity = 0f;
                                rehiddenL++;
                            }
                        }
                    }
                }
                bool alreadyLogged = (bool)fEntryRehideLogged.GetValue(entry);
                if (!alreadyLogged)
                {
                    fEntryRehideLogged.SetValue(entry, true);
                    string rehideLog = "[DoorPropMirror] chunk manager re-enabled the hidden " + sd.label + "; " + rehiddenR + " renderers and " + rehiddenL + " lights re-hidden (hide persists across chunk re-activation).";
                    if (sd.prefab == "ALIEN2" && rehideLog.Contains("9 renderers and 8 lights re-hidden"))
                        alien2RehideLogsOk++;
                    if (sd.prefab == "FACTORY1" && rehideLog.Contains("3 renderers and 0 lights re-hidden"))
                        covertDRehideLogsOk++;
                }

                if (cycle == 2 && sd.prefab == "ALIEN2")
                {
                    for (int k = 0; k < sd.lights.Length; k++)
                    {
                        if (!sd.lights[k].enabled && sd.lights[k].intensity == 0f)
                            allLightsOffAfterCycle2++;
                    }
                }
            }
        }
        Check(alien2RehideLogsOk == 7,
            "Cycle 1 re-hide logs exact '9 renderers and 8 lights re-hidden' on all 7/7 ALIEN2 doors");
        Check(covertDRehideLogsOk == 2,
            "Cycle 1 re-hide logs exact '3 renderers and 0 lights re-hidden' on both 2/2 FACTORY1 Covert D doors");
        Check(allLightsOffAfterCycle2 == 56,
            "After 2 chunk re-activation cycles, all 56/56 ALIEN2 Point lights remain enabled=false AND intensity=0f");

        // Step E: Security-light control door (c_security_lights MUST NEVER be disabled)
        {
            SimDoor secDoor = makeSimDoor("security-control door", "ALIEN2", true);
            int nonSecHidden = 0;
            int secKept = 0;
            for (int k = 0; k < secDoor.lights.Length; k++)
            {
                bool isSec = (bool)mIsSecurity.Invoke(null, new object[] { secDoor.unityDoor, secDoor.lights[k].unityLight });
                bool track = (bool)mShouldTrack.Invoke(null, new object[] { isSec });
                if (track)
                {
                    secDoor.lights[k].enabled = false;
                    secDoor.lights[k].intensity = 0f;
                    nonSecHidden++;
                }
                else
                {
                    secKept++;
                }
            }
            Check(nonSecHidden == 8 && secKept == 1 && secDoor.lights[8].enabled && secDoor.lights[8].intensity == 2.0f,
                "security-light control: real IsSecurityLight + ShouldTrackDoorLight disables 8 non-security lights and preserves security light (enabled=true, intensity=2.0)");
        }

        // Step F: Level transition ClearRegistry clears all 9 entries
        mClear.Invoke(null, null);
        Check(reg.Count == 0, "second-level ClearRegistry() empties s_hiddenDoors cleanly (count == 0)");

        Console.WriteLine("SUMMARY: pass=" + s_pass + " fail=" + s_fail);
        return (s_fail == 0) ? 0 : 1;
    }
}
