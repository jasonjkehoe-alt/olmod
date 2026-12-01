// verify_door_skin_hook_harness.cs -- independent runtime + reflection
// harness driving the REAL compiled GameMod.dll (built and staged) against
// the REAL Assembly-CSharp.dll from the Overload install.
//
// Usage:
//   harness.exe <GameMod.dll> <Overload_Managed_Dir> [Extra_Dep_Dir]
//
// Tests:
//   1. Reflection binding against REAL Assembly-CSharp.dll:
//      - GameMod.DoorSkinFix exists; both Harmony patch classes exist
//        (SnapshotClonesPatch Prefix + ApplyDoorSkinsPatch Postfix on
//        UserLevelLoader.PostLoadCleanup).
//      - The PostLoadCleanup target resolves, and the Prefix's injected
//        ___m_assetDatabaseAssets matches the real private field
//        Dictionary<Guid, UnityEngine.Object>.
//      - Regression: CustomMaterialCloneFix, TextureMotionManager,
//        ScreenProbePatch+StartLevelPatch, BlackSteamDoubleManager intact.
//   2. Shipped pure-method execution on the REAL compiled GameMod.dll:
//      - ParseSidecar: valid 9-entry L1 sample (CRLF), bad header, bad
//        count, malformed lines skipped, null/empty -> 0 entries; GUIDs
//        resolve to the _det_guid_bytes values for both D3 types.
//      - REAL sidecar (raw hex, no dashes) vs LOADER Guids (Nov 30
//        byte-order fix): the parsed Guids EQUAL new Guid(.sp Cmd 11
//        raw bytes) for both types, resolve against a loader-keyed
//        snapshot, and the OLD new Guid(hexString) form is proven NOT
//        equal (documents the bug).
//      - FindMatch: exact match, within 0.05 m tolerance, outside it.
//      - FindDoorRootIndex (Nov 30 ALIEN2 fix): realistic FACTORY1/ALIEN2
//        ancestor chains (lowercase runtime names, case-insensitive
//        prefix), deep walk-up past an intermediate, topmost fallback,
//        single/empty/null; plus the ALIEN2 flight regression -- the OLD
//        panel position (root + (0,-3,0)) does NOT match, the walk-up
//        root position DOES match entry 2, and the FACTORY1 fast path
//        still works.
//      - DecideRenderer: _automap skipped, null material skipped, glow
//        skipped (even when listed in the stock list), stock material
//        skinned, other material skipped.
//      - SnapshotCloneMaterials + TryResolveClone (generic, FakeMaterial).
//      - FormatSummaryLine exact output formatting.
//   3. Mock sidecar/door test (drives the pure helpers end to end):
//      - 9 fake doors at the real L1 positions; every door matches its
//        entry; clone GUIDs resolve; _automap renderers untouched; glow
//        renderers untouched; stock renderers get the clone via a
//        per-renderer sharedMaterial assignment, except the FACTORY1
//        sliding doors, whose slot-1 null is FILLED with the Covert D
//        clone and whose slot-2 stripewarning_01 hazard trim is
//        REPLACED with the clone via the slot-fill replacement map
//        (Dec 1 -- the null renders error-magenta; Dec 1 P0 -- the D3
//        door has no hazard stripes). filled_null == 4,
//        filled_stock == 4.
//      - Fail-open without the sidecar: ParseSidecar(null) -> 0 entries
//        -> zero doors processed, zero renderers touched.
//      - Position matching within tolerance: a door 0.04 m off matches,
//        0.06 m off does not.
//
// Exit code 0 on all PASS, 1 on any FAIL.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

public static class DoorSkinHookHarness
{
    private class FakeMaterial
    {
        public string name;
        public bool isMaterial;

        public FakeMaterial(string name, bool isMaterial)
        {
            this.name = name;
            this.isMaterial = isMaterial;
        }
    }

    private class FakeRenderer
    {
        public string goName;
        // Full slot array. sharedMaterial == sharedMaterials[0] (the
        // slot DecideRenderer looks at). Single-material renderers have
        // a 1-element array; multi-material renderers (FACTORY1 sliding
        // doors [metalbeam_01a, null, stripewarning_01], ALIEN2
        // trans_panels [glow, alien_door_02]) have the real slot list,
        // with null for an empty slot. wasArrayAssigned is set when the
        // whole array was replaced (the trans-panel fix path).
        public FakeMaterial[] sharedMaterials;
        public bool wasAssigned;
        public bool wasArrayAssigned;

        public FakeMaterial sharedMaterial
        {
            get { return (sharedMaterials != null && sharedMaterials.Length > 0) ? sharedMaterials[0] : null; }
            set { if (sharedMaterials != null && sharedMaterials.Length > 0) sharedMaterials[0] = value; }
        }

        public FakeRenderer(string goName, FakeMaterial sharedMaterial)
        {
            this.goName = goName;
            this.sharedMaterials = new FakeMaterial[] { sharedMaterial };
            this.wasAssigned = false;
            this.wasArrayAssigned = false;
        }

        public FakeRenderer(string goName, FakeMaterial[] sharedMaterials)
        {
            this.goName = goName;
            this.sharedMaterials = sharedMaterials;
            this.wasAssigned = false;
            this.wasArrayAssigned = false;
        }

        public string[] MaterialNames()
        {
            if (sharedMaterials == null) return new string[0];
            string[] names = new string[sharedMaterials.Length];
            for (int i = 0; i < sharedMaterials.Length; i++)
                names[i] = (sharedMaterials[i] != null) ? sharedMaterials[i].name : null;
            return names;
        }
    }

    private static Type s_vector3Type;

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

    // Real L1 sample sidecar (CRLF, exactly the pinned format). Positions
    // from the first-door build report §4 / validator log; GUIDs from
    // _det_guid_bytes("door_skin:PTMC Covert D") and ("door_skin:PTMC Covert 1").
    private const string kGuidCovertD = "f016ff75-b1b2-5090-8398-f6dabfa35150";
    private const string kGuidCovert1 = "1f3e8d03-15b4-5314-baee-2d74c773b939";

    // REAL sidecar values: raw 32-char hex (no dashes) as emitted by the
    // converter track -- the exact bytes in the staged .sp's Cmd 11
    // (verified on disk: each 16-byte sequence occurs 2x in
    // d3_sp_level01.sp, MD5 31682f33). The loader builds new Guid(byte[])
    // from those bytes; new Guid(hexString) gives a DIFFERENT Guid
    // (byte-order bug, Nov 30) -- see the real-sidecar tests in Main.
    private const string kRawHexCovertD = "75ff16f0b2b190508398f6dabfa35150";
    private const string kRawHexCovert1 = "038d3e1fb4151453baee2d74c773b939";

    private static string SampleSidecar()
    {
        string[] lines = new string[]
        {
            "DOORSKIN_DATA",
            "9",
            "444.54,51.09,530.41|PTMC Covert D|FACTORY1|" + kGuidCovertD + "|metalbeam_01,metalbeam_01a,stripewarning_01",
            "530.16,51.09,576.81|PTMC Covert D|FACTORY1|" + kGuidCovertD + "|metalbeam_01,metalbeam_01a,stripewarning_01",
            "530.11,58.43,576.79|PTMC Covert 1|ALIEN2|" + kGuidCovert1 + "|alien_door_02,alien_door_01_glow",
            "694.16,59.21,459.81|PTMC Covert 1|ALIEN2|" + kGuidCovert1 + "|alien_door_02,alien_door_01_glow",
            "694.16,59.21,442.60|PTMC Covert 1|ALIEN2|" + kGuidCovert1 + "|alien_door_02,alien_door_01_glow",
            "530.26,54.75,620.17|PTMC Covert 1|ALIEN2|" + kGuidCovert1 + "|alien_door_02,alien_door_01_glow",
            "795.78,49.04,451.17|PTMC Covert 1|ALIEN2|" + kGuidCovert1 + "|alien_door_02,alien_door_01_glow",
            "735.66,59.21,419.04|PTMC Covert 1|ALIEN2|" + kGuidCovert1 + "|alien_door_02,alien_door_01_glow",
            "735.66,59.21,483.30|PTMC Covert 1|ALIEN2|" + kGuidCovert1 + "|alien_door_02,alien_door_01_glow"
        };
        return string.Join("\r\n", lines) + "\r\n";
    }

    // The REAL sidecar from the converter track
    // (D:\descent3-overload-converter\level-history\2026-11-30_door-skin-hook-staged\d3_sp_level01-doorskin.txt),
    // verbatim: same 9 positions/stocks as the sample, but the GUID
    // fields are the RAW hex (no dashes), not the dashed .NET form.
    // Embedded here (not read from disk) because the verifier overwrites
    // the staging copy with the dashed sample in its section 5.
    private static string RealSidecar()
    {
        string[] lines = new string[]
        {
            "DOORSKIN_DATA",
            "9",
            "444.54,51.09,530.41|PTMC Covert D|FACTORY1|" + kRawHexCovertD + "|metalbeam_01,metalbeam_01a,stripewarning_01",
            "530.16,51.09,576.81|PTMC Covert D|FACTORY1|" + kRawHexCovertD + "|metalbeam_01,metalbeam_01a,stripewarning_01",
            "530.11,58.43,576.79|PTMC Covert 1|ALIEN2|" + kRawHexCovert1 + "|alien_door_02,alien_door_01_glow",
            "694.16,59.21,459.81|PTMC Covert 1|ALIEN2|" + kRawHexCovert1 + "|alien_door_02,alien_door_01_glow",
            "694.16,59.21,442.60|PTMC Covert 1|ALIEN2|" + kRawHexCovert1 + "|alien_door_02,alien_door_01_glow",
            "530.26,54.75,620.17|PTMC Covert 1|ALIEN2|" + kRawHexCovert1 + "|alien_door_02,alien_door_01_glow",
            "795.78,49.04,451.17|PTMC Covert 1|ALIEN2|" + kRawHexCovert1 + "|alien_door_02,alien_door_01_glow",
            "735.66,59.21,419.04|PTMC Covert 1|ALIEN2|" + kRawHexCovert1 + "|alien_door_02,alien_door_01_glow",
            "735.66,59.21,483.30|PTMC Covert 1|ALIEN2|" + kRawHexCovert1 + "|alien_door_02,alien_door_01_glow"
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
        Type vector3Type = unityEngine.GetType("UnityEngine.Vector3");
        s_vector3Type = vector3Type;

        // --- Part 1: Reflection & Target Binding against REAL Assembly-CSharp.dll ---
        Type fixType = gameMod.GetType("GameMod.DoorSkinFix");
        Check(fixType != null, "type GameMod.DoorSkinFix exists");
        if (fixType == null)
            return 1;

        Type ullType = acs.GetType("UserLevelLoader");
        Check(ullType != null, "Assembly-CSharp UserLevelLoader exists");
        MethodInfo targetPostLoad = (ullType != null)
            ? ullType.GetMethod("PostLoadCleanup", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(targetPostLoad != null, "Assembly-CSharp UserLevelLoader.PostLoadCleanup resolves");
        Check(targetPostLoad != null && targetPostLoad.ReturnType == typeof(void) && targetPostLoad.GetParameters().Length == 0,
            "UserLevelLoader.PostLoadCleanup is void() (private, no args)");

        string[,] patches = new string[,] {
            { "GameMod.DoorSkinFix+SnapshotClonesPatch", "Prefix" },
            { "GameMod.DoorSkinFix+ApplyDoorSkinsPatch", "Postfix" },
        };
        for (int i = 0; i < patches.GetLength(0); i++)
        {
            string patchClassName = patches[i, 0];
            string hookMethodName = patches[i, 1];
            Type pt = gameMod.GetType(patchClassName);
            Check(pt != null, "patch class " + patchClassName + " exists");
            if (pt == null) continue;
            MethodInfo hook = pt.GetMethod(hookMethodName, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Check(hook != null, patchClassName + "." + hookMethodName + " exists");
            bool attrMatches = false;
            foreach (CustomAttributeData cad in CustomAttributeData.GetCustomAttributes(pt))
            {
                if (cad.AttributeType.Name == "HarmonyPatch" && cad.ConstructorArguments.Count >= 2)
                {
                    string arg0 = cad.ConstructorArguments[0].Value != null ? cad.ConstructorArguments[0].Value.ToString() : "";
                    string arg1 = cad.ConstructorArguments[1].Value != null ? cad.ConstructorArguments[1].Value.ToString() : "";
                    if (arg0 == "UserLevelLoader" && arg1 == "PostLoadCleanup")
                        attrMatches = true;
                }
            }
            Check(attrMatches, patchClassName + " [HarmonyPatch(typeof(UserLevelLoader), \"PostLoadCleanup\")] verified");
            if (hook != null)
            {
                foreach (ParameterInfo hp in hook.GetParameters())
                {
                    if (hp.Name == "__instance")
                    {
                        Check(hp.ParameterType.FullName == "UserLevelLoader",
                            patchClassName + "." + hookMethodName + " __instance type == UserLevelLoader");
                    }
                    else if (hp.Name.StartsWith("___"))
                    {
                        string fieldName = hp.Name.Substring(3);
                        FieldInfo fi = ullType.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        Check(fi != null && fi.FieldType.FullName == hp.ParameterType.FullName,
                            patchClassName + "." + hookMethodName + " injected field " + fieldName + " matches UserLevelLoader." + fieldName + " (" + (fi != null ? fi.FieldType.FullName : "MISSING") + ")");
                    }
                }
            }
        }

        // The Prefix MUST inject ___m_assetDatabaseAssets: the Postfix alone
        // could never read the clone, because PostLoadCleanup's body clears
        // that dictionary (decompile L152769) before any Postfix runs.
        Type snapPatch = gameMod.GetType("GameMod.DoorSkinFix+SnapshotClonesPatch");
        MethodInfo snapPrefix = (snapPatch != null)
            ? snapPatch.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        bool snapInjectsAssets = false;
        if (snapPrefix != null)
        {
            foreach (ParameterInfo hp in snapPrefix.GetParameters())
            {
                if (hp.Name == "___m_assetDatabaseAssets")
                    snapInjectsAssets = true;
            }
        }
        Check(snapInjectsAssets, "SnapshotClonesPatch.Prefix injects ___m_assetDatabaseAssets (clone snapshot before the clear)");

        // Regression checks on existing fixes in GameMod.dll
        Check(gameMod.GetType("GameMod.CustomMaterialCloneFix") != null, "regression: CustomMaterialCloneFix intact");
        Check(gameMod.GetType("GameMod.TextureMotionManager") != null, "regression: TextureMotionManager intact");
        Check(gameMod.GetType("GameMod.ScreenProbePatch+StartLevelPatch") != null, "regression: ScreenProbePatch+StartLevelPatch intact");
        Check(gameMod.GetType("GameMod.BlackSteamDoubleManager") != null, "regression: BlackSteamDoubleManager intact");

        // --- Part 2: Invoke shipped pure static methods from REAL GameMod.dll ---
        BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        MethodInfo mParse = fixType.GetMethod("ParseSidecar", flags);
        MethodInfo mFind = fixType.GetMethod("FindMatch", flags);
        MethodInfo mRoot = fixType.GetMethod("FindDoorRootIndex", flags);
        MethodInfo mDecide = fixType.GetMethod("DecideRenderer", flags);
        MethodInfo mGlowSkin = fixType.GetMethod("ShouldSkinGlowRenderer", flags);
        MethodInfo mFallback = fixType.GetMethod("IsFallbackCloneDesc", flags);
        MethodInfo mNullFill = fixType.GetMethod("ShouldFillSlots", flags);
        MethodInfo mNullFillMap = fixType.GetMethod("BuildSlotFillReplacement", flags);
        MethodInfo mTryResolveGeneric = fixType.GetMethod("TryResolveClone", flags);
        MethodInfo mSnapshotGeneric = fixType.GetMethod("SnapshotCloneMaterials", flags);
        MethodInfo mFmt = fixType.GetMethod("FormatSummaryLine", flags);
        Check(mParse != null && mFind != null && mRoot != null && mDecide != null && mGlowSkin != null && mFallback != null && mNullFill != null && mNullFillMap != null && mTryResolveGeneric != null && mSnapshotGeneric != null && mFmt != null,
            "all 11 pure helpers found on GameMod.DoorSkinFix");
        if (mParse == null || mFind == null || mRoot == null || mDecide == null || mGlowSkin == null || mFallback == null || mNullFill == null || mNullFillMap == null || mTryResolveGeneric == null || mSnapshotGeneric == null || mFmt == null)
            return 1;

        MethodInfo mTryResolve = mTryResolveGeneric.MakeGenericMethod(typeof(FakeMaterial));
        MethodInfo mSnapshot = mSnapshotGeneric.MakeGenericMethod(typeof(FakeMaterial), typeof(FakeMaterial));
        Func<FakeMaterial, FakeMaterial> asFakeMat = delegate(FakeMaterial o) { return (o != null && o.isMaterial) ? o : null; };

        // ParseSidecar: valid 9-entry sample
        IList entries = (IList)mParse.Invoke(null, new object[] { SampleSidecar() });
        Check(entries != null && entries.Count == 9, "ParseSidecar(valid L1 sample) == 9 entries");
        Guid gD = new Guid(kGuidCovertD);
        Guid g1 = new Guid(kGuidCovert1);
        int covertDCount = 0, covert1Count = 0;
        bool guidsOk = true;
        bool stocksOk = true;
        bool positionsOk = true;
        float[,] expectedPos = new float[,] {
            { 444.54f, 51.09f, 530.41f }, { 530.16f, 51.09f, 576.81f },
            { 530.11f, 58.43f, 576.79f }, { 694.16f, 59.21f, 459.81f },
            { 694.16f, 59.21f, 442.60f }, { 530.26f, 54.75f, 620.17f },
            { 795.78f, 49.04f, 451.17f }, { 735.66f, 59.21f, 419.04f },
            { 735.66f, 59.21f, 483.30f }
        };
        if (entries != null)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                object e = entries[i];
                Type et = e.GetType();
                Guid cg = (Guid)et.GetField("cloneGuid").GetValue(e);
                string dt = (string)et.GetField("d3Type").GetValue(e);
                string pf = (string)et.GetField("prefab").GetValue(e);
                IList stocks = (IList)et.GetField("stockMaterials").GetValue(e);
                object pos = et.GetField("position").GetValue(e);
                float px = (float)vector3Type.GetField("x").GetValue(pos);
                float py = (float)vector3Type.GetField("y").GetValue(pos);
                float pz = (float)vector3Type.GetField("z").GetValue(pos);
                if (dt == "PTMC Covert D")
                {
                    covertDCount++;
                    if (cg != gD || pf != "FACTORY1") guidsOk = false;
                    if (stocks.Count != 3 || (string)stocks[0] != "metalbeam_01" || (string)stocks[1] != "metalbeam_01a" || (string)stocks[2] != "stripewarning_01") stocksOk = false;
                }
                else if (dt == "PTMC Covert 1")
                {
                    covert1Count++;
                    if (cg != g1 || pf != "ALIEN2") guidsOk = false;
                    if (stocks.Count != 2 || (string)stocks[0] != "alien_door_02" || (string)stocks[1] != "alien_door_01_glow") stocksOk = false;
                }
                else
                {
                    guidsOk = false;
                }
                if (Math.Abs(px - expectedPos[i, 0]) > 0.001f || Math.Abs(py - expectedPos[i, 1]) > 0.001f || Math.Abs(pz - expectedPos[i, 2]) > 0.001f)
                    positionsOk = false;
            }
        }
        Check(covertDCount == 2 && covert1Count == 7, "sample: 2x Covert D + 7x Covert 1");
        Check(guidsOk, "sample: clone GUIDs resolve to _det_guid_bytes values (both types), prefabs FACTORY1/ALIEN2");
        Check(stocksOk, "sample: stock lists in table order (Covert D 3, Covert 1 2 incl. glow)");
        Check(positionsOk, "sample: all 9 positions parse exactly");

        // ParseSidecar: failure modes
        Check(((IList)mParse.Invoke(null, new object[] { null })).Count == 0, "ParseSidecar(null) == 0 entries (fail-open)");
        Check(((IList)mParse.Invoke(null, new object[] { "" })).Count == 0, "ParseSidecar('') == 0 entries");
        Check(((IList)mParse.Invoke(null, new object[] { "WRONG_HEADER\r\n9\r\n444.54,51.09,530.41|PTMC Covert D|FACTORY1|" + kGuidCovertD + "|metalbeam_01\r\n" })).Count == 0,
            "ParseSidecar(bad header) == 0 entries");
        Check(((IList)mParse.Invoke(null, new object[] { "DOORSKIN_DATA\r\nnotanumber\r\n444.54,51.09,530.41|PTMC Covert D|FACTORY1|" + kGuidCovertD + "|metalbeam_01\r\n" })).Count == 0,
            "ParseSidecar(bad count) == 0 entries");
        Check(((IList)mParse.Invoke(null, new object[] { "DOORSKIN_DATA\r\n3\r\n444.54,51.09,530.41|PTMC Covert D|FACTORY1|" + kGuidCovertD + "|metalbeam_01\r\nMALFORMED LINE\r\n530.16,51.09,576.81|PTMC Covert D|FACTORY1|not-a-guid|metalbeam_01\r\n" })).Count == 1,
            "ParseSidecar(malformed lines skipped, 1 valid kept)");
        Check(((IList)mParse.Invoke(null, new object[] { "DOORSKIN_DATA\n2\n444.54,51.09,530.41|PTMC Covert D|FACTORY1|" + kGuidCovertD + "|metalbeam_01\n530.16,51.09,576.81|PTMC Covert D|FACTORY1|" + kGuidCovertD + "|metalbeam_01\n" })).Count == 2,
            "ParseSidecar(LF-only line endings) == 2 entries");

        // --- REAL sidecar (raw hex) vs LOADER Guids: the Nov 30 byte-order bug ---
        // The real converter sidecar carries the GUID as 32 raw hex chars
        // (the _det_guid_bytes as hex, no dashes) -- the exact bytes in the
        // staged .sp's Cmd 11. The loader builds new Guid(byte[]) from
        // those bytes. The OLD ParseSidecar did new Guid(hexString), which
        // yields a DIFFERENT Guid, so TryResolveClone failed for all 9
        // doors and no skin would apply. These tests prove the fix end to
        // end against the REAL values (18 checks).
        MethodInfo mTryParseGuid = fixType.GetMethod("TryParseGuidBytes", flags);
        Check(mTryParseGuid != null, "TryParseGuidBytes helper exists on GameMod.DoorSkinFix");
        Guid loaderD = new Guid(HexToBytes(kRawHexCovertD));
        Guid loader1 = new Guid(HexToBytes(kRawHexCovert1));
        Check(loaderD == gD, "loader Guid from raw .sp bytes (Covert D) == f016ff75-b1b2-5090-8398-f6dabfa35150");
        Check(loader1 == g1, "loader Guid from raw .sp bytes (Covert 1) == 1f3e8d03-15b4-5314-baee-2d74c773b939");
        Check(new Guid(kRawHexCovertD) != loaderD, "OLD string-parse new Guid(rawHex) != loader Guid (Covert D) -- documents the bug");
        Check(new Guid(kRawHexCovert1) != loader1, "OLD string-parse new Guid(rawHex) != loader Guid (Covert 1) -- documents the bug");
        if (mTryParseGuid != null)
        {
            object[] tpD = new object[] { kRawHexCovertD, null };
            Check((bool)mTryParseGuid.Invoke(null, tpD) == true && (Guid)tpD[1] == loaderD,
                "TryParseGuidBytes(raw hex Covert D) == loader Guid");
            object[] tp1 = new object[] { kRawHexCovert1, null };
            Check((bool)mTryParseGuid.Invoke(null, tp1) == true && (Guid)tp1[1] == loader1,
                "TryParseGuidBytes(raw hex Covert 1) == loader Guid");
            object[] tpDashed = new object[] { kGuidCovertD, null };
            Check((bool)mTryParseGuid.Invoke(null, tpDashed) == true && (Guid)tpDashed[1] == gD,
                "TryParseGuidBytes(dashed .NET form) == same Guid (backward compat)");
            object[] tpBad = new object[] { "75ff16f0b2b190508398f6dabfa3515Z", null };
            Check((bool)mTryParseGuid.Invoke(null, tpBad) == false,
                "TryParseGuidBytes(bad hex digit) == false (fail-open)");
            object[] tpShort = new object[] { "75ff16f0", null };
            Check((bool)mTryParseGuid.Invoke(null, tpShort) == false,
                "TryParseGuidBytes(short string) == false (fail-open)");
            object[] tpNull = new object[] { null, null };
            Check((bool)mTryParseGuid.Invoke(null, tpNull) == false,
                "TryParseGuidBytes(null) == false (fail-open)");
        }
        IList realEntries = (IList)mParse.Invoke(null, new object[] { RealSidecar() });
        Check(realEntries != null && realEntries.Count == 9, "ParseSidecar(REAL sidecar, raw hex) == 9 entries");
        Guid realD = Guid.Empty, real1 = Guid.Empty;
        bool realPositionsOk = true;
        if (realEntries != null)
        {
            for (int i = 0; i < realEntries.Count; i++)
            {
                object e = realEntries[i];
                Type et = e.GetType();
                Guid cg = (Guid)et.GetField("cloneGuid").GetValue(e);
                string dt = (string)et.GetField("d3Type").GetValue(e);
                object pos = et.GetField("position").GetValue(e);
                float px = (float)vector3Type.GetField("x").GetValue(pos);
                float py = (float)vector3Type.GetField("y").GetValue(pos);
                float pz = (float)vector3Type.GetField("z").GetValue(pos);
                if (dt == "PTMC Covert D") realD = cg;
                else if (dt == "PTMC Covert 1") real1 = cg;
                if (Math.Abs(px - expectedPos[i, 0]) > 0.001f || Math.Abs(py - expectedPos[i, 1]) > 0.001f || Math.Abs(pz - expectedPos[i, 2]) > 0.001f)
                    realPositionsOk = false;
            }
        }
        Check(realD == loaderD, "REAL sidecar: parsed Covert D Guid EQUALS loader Guid (new Guid(.sp bytes))");
        Check(real1 == loader1, "REAL sidecar: parsed Covert 1 Guid EQUALS loader Guid (new Guid(.sp bytes))");
        Check(realPositionsOk, "REAL sidecar: all 9 positions parse exactly");
        Dictionary<Guid, FakeMaterial> loaderSnapshot = new Dictionary<Guid, FakeMaterial>();
        loaderSnapshot[loaderD] = new FakeMaterial("metalbeam_01", true);
        loaderSnapshot[loader1] = new FakeMaterial("alien_door_02", true);
        object[] rrD = new object[] { realD, loaderSnapshot, null };
        Check((bool)mTryResolve.Invoke(null, rrD) == true && ((FakeMaterial)rrD[2]).name == "metalbeam_01",
            "TryResolveClone(parsed REAL Covert D Guid, loader-keyed snapshot) resolves -- skin would apply");
        object[] rr1 = new object[] { real1, loaderSnapshot, null };
        Check((bool)mTryResolve.Invoke(null, rr1) == true && ((FakeMaterial)rr1[2]).name == "alien_door_02",
            "TryResolveClone(parsed REAL Covert 1 Guid, loader-keyed snapshot) resolves -- skin would apply");
        Check(((IList)mParse.Invoke(null, new object[] { "DOORSKIN_DATA\r\n2\r\n444.54,51.09,530.41|PTMC Covert D|FACTORY1|75ff16f0b2b190508398f6dabfa3515Z|metalbeam_01\r\n530.16,51.09,576.81|PTMC Covert D|FACTORY1|" + kRawHexCovertD + "|metalbeam_01\r\n" })).Count == 1,
            "ParseSidecar(raw-hex bad digit line skipped, 1 valid kept)");

        // FindMatch: tolerance behavior on the real parsed entries
        Check((int)mFind.Invoke(null, new object[] { V3(444.54f, 51.09f, 530.41f), entries, 0.05f }) == 0,
            "FindMatch(exact room-20 position) == entry 0");
        Check((int)mFind.Invoke(null, new object[] { V3(444.58f, 51.09f, 530.41f), entries, 0.05f }) == 0,
            "FindMatch(0.04 m off) == entry 0 (within tolerance)");
        Check((int)mFind.Invoke(null, new object[] { V3(444.60f, 51.09f, 530.41f), entries, 0.05f }) == -1,
            "FindMatch(0.06 m off) == -1 (outside tolerance)");
        Check((int)mFind.Invoke(null, new object[] { V3(0f, 0f, 0f), entries, 0.05f }) == -1,
            "FindMatch(origin) == -1 (no door there)");
        Check((int)mFind.Invoke(null, new object[] { V3(795.78f, 49.04f, 451.17f), entries, 0.05f }) == 6,
            "FindMatch(SRAD door) == entry 6");

        // --- FindDoorRootIndex: the Nov 30 ALIEN2 flight bug ---
        // Realistic hierarchies from UnityPy on resources.assets:
        //   FACTORY1: _frame (local 0,0,0) is a direct child of entity_door_factory1.
        //   ALIEN2: alien_door_02a (local 0,-3,0) is a direct child of entity_door_alien2.
        // Runtime GO names are LOWERCASE (decompile: 0 occurrences of
        // "entity_DOOR", 42 of "entity_door"). The old code required an
        // Ordinal (case-sensitive) "entity_DOOR_" prefix on a single parent
        // hop, so it never matched and fell back to the panel position.
        Check((int)mRoot.Invoke(null, new object[] { new List<string> { "_frame", "entity_door_factory1" } }) == 1,
            "FindDoorRootIndex(FACTORY1 [_frame, entity_door_factory1]) == 1 (root, lowercase match)");
        Check((int)mRoot.Invoke(null, new object[] { new List<string> { "alien_door_02a", "entity_door_alien2" } }) == 1,
            "FindDoorRootIndex(ALIEN2 [alien_door_02a, entity_door_alien2]) == 1 (root, lowercase match)");
        Check((int)mRoot.Invoke(null, new object[] { new List<string> { "_frame", "entity_DOOR_FACTORY1" } }) == 1,
            "FindDoorRootIndex(uppercase [_frame, entity_DOOR_FACTORY1]) == 1 (case-insensitive)");
        Check((int)mRoot.Invoke(null, new object[] { new List<string> { "leaf", "assembly", "entity_door_alien2" } }) == 2,
            "FindDoorRootIndex(deep [leaf, assembly, entity_door_alien2]) == 2 (walk-up past intermediate)");
        Check((int)mRoot.Invoke(null, new object[] { new List<string> { "leaf", "assembly", "something_else" } }) == 2,
            "FindDoorRootIndex(no prefix match) == 2 (topmost ancestor fallback)");
        Check((int)mRoot.Invoke(null, new object[] { new List<string> { "alien_door_02a" } }) == 0,
            "FindDoorRootIndex(single GO) == 0 (itself)");
        Check((int)mRoot.Invoke(null, new object[] { new List<string>() }) == -1,
            "FindDoorRootIndex(empty) == -1");
        Check((int)mRoot.Invoke(null, new object[] { null }) == -1,
            "FindDoorRootIndex(null) == -1");

        // --- ALIEN2 root-finding end to end (the flight regression) ---
        // Covert 1 door at (530.11, 58.43, 576.79) == sidecar entry 2.
        // OLD code: matchPos = alien_door_02a world position = root + (0,-3,0)
        //   = (530.11, 55.43, 576.79) -> 3.0 m off -> NO match (flight: unmatched).
        // NEW code: walk-up finds the root at chain index 1 -> matchPos = root
        //   position -> matches entry 2 within 0.05 m.
        object alienRootPos = V3(530.11f, 58.43f, 576.79f);
        object alienPanelPos = V3(530.11f, 55.43f, 576.79f); // root + (0,-3,0): the old fallback
        Check((int)mFind.Invoke(null, new object[] { alienPanelPos, entries, 0.05f }) == -1,
            "ALIEN2 regression: OLD panel position (root + (0,-3,0)) does NOT match -- documents the flight bug");
        List<string> alienChain = new List<string> { "alien_door_02a", "entity_door_alien2" };
        int alienRootIdx = (int)mRoot.Invoke(null, new object[] { alienChain });
        Check(alienRootIdx == 1, "ALIEN2 regression: walk-up finds the root at chain index 1");
        Check((int)mFind.Invoke(null, new object[] { alienRootPos, entries, 0.05f }) == 2,
            "ALIEN2 regression: ROOT position matches sidecar entry 2 (Covert 1 door)");
        // FACTORY1 fast path still works: _frame local (0,0,0) so panel == root,
        // and the walk-up finds the root at index 1 as well.
        List<string> factoryChain = new List<string> { "_frame", "entity_door_factory1" };
        Check((int)mRoot.Invoke(null, new object[] { factoryChain }) == 1,
            "FACTORY1 fast path: walk-up finds the root at chain index 1");
        Check((int)mFind.Invoke(null, new object[] { V3(444.54f, 51.09f, 530.41f), entries, 0.05f }) == 0,
            "FACTORY1 fast path: room-20 root position still matches entry 0");

        // DecideRenderer cases (Skin=0, SkipAutomap=1, SkipNullMaterial=2, SkipGlow=3, SkipNotStock=4)
        List<string> stocksD = new List<string> { "metalbeam_01", "metalbeam_01a", "stripewarning_01" };
        List<string> stocks1 = new List<string> { "alien_door_02", "alien_door_01_glow" };
        Check((int)mDecide.Invoke(null, new object[] { "_frame", "metalbeam_01", stocksD }) == 0, "DecideRenderer(_frame, metalbeam_01) == Skin");
        Check((int)mDecide.Invoke(null, new object[] { "panel", "metalbeam_01a", stocksD }) == 0, "DecideRenderer(panel, metalbeam_01a) == Skin");
        Check((int)mDecide.Invoke(null, new object[] { "panel", "stripewarning_01", stocksD }) == 0, "DecideRenderer(panel, stripewarning_01) == Skin");
        Check((int)mDecide.Invoke(null, new object[] { "_automap", "alien_door_02", stocks1 }) == 1, "DecideRenderer(_automap, alien_door_02) == SkipAutomap");
        Check((int)mDecide.Invoke(null, new object[] { "_automap", "_glow_bright1", stocks1 }) == 1, "DecideRenderer(_automap, _glow_bright1) == SkipAutomap");
        Check((int)mDecide.Invoke(null, new object[] { "panel", null, stocksD }) == 2, "DecideRenderer(panel, null material) == SkipNullMaterial (factory1 null slot)");
        Check((int)mDecide.Invoke(null, new object[] { "panel", "alien_door_01_glow", stocks1 }) == 3, "DecideRenderer(panel, alien_door_01_glow) == SkipGlow");
        Check((int)mDecide.Invoke(null, new object[] { "panel", "alien_door_01_glow", new List<string> { "alien_door_01_glow" } }) == 3,
            "DecideRenderer(glow) == SkipGlow EVEN WHEN the sidecar lists it as stock (precedence)");
        Check((int)mDecide.Invoke(null, new object[] { "panel", "mat_om_door_hatch_01", stocksD }) == 4, "DecideRenderer(panel, unrelated stock) == SkipNotStock");
        Check((int)mDecide.Invoke(null, new object[] { "panel", "metalbeam_01", null }) == 4, "DecideRenderer(null stock list) == SkipNotStock");

        // ShouldSkinGlowRenderer (trans-panel fix): slot 0 must be glow AND
        // a later slot must hold a stock material. The ALIEN2 trans_panel
        // is [alien_door_01_glow, alien_door_02] -> true; a pure-glow
        // renderer (glow only, no stock slot) -> false (still skipped);
        // a non-glow multi-material renderer -> false.
        Check((bool)mGlowSkin.Invoke(null, new object[] { new string[] { "alien_door_01_glow", "alien_door_02" }, stocks1 }) == true,
            "ShouldSkinGlowRenderer([glow, alien_door_02]) == true (trans-panel: stock slot present)");
        Check((bool)mGlowSkin.Invoke(null, new object[] { new string[] { "alien_door_01_glow" }, stocks1 }) == false,
            "ShouldSkinGlowRenderer([glow]) == false (pure glow, no stock slot -- still skipped)");
        Check((bool)mGlowSkin.Invoke(null, new object[] { new string[] { "alien_door_01_glow", "mat_om_door_hatch_01" }, stocks1 }) == false,
            "ShouldSkinGlowRenderer([glow, unrelated]) == false (later slot not stock)");
        Check((bool)mGlowSkin.Invoke(null, new object[] { new string[] { "alien_door_02", "alien_door_01_glow" }, stocks1 }) == false,
            "ShouldSkinGlowRenderer([alien_door_02, glow]) == false (slot 0 is not glow)");
        Check((bool)mGlowSkin.Invoke(null, new object[] { new string[] { "alien_door_01_glow", null, "alien_door_02" }, stocks1 }) == true,
            "ShouldSkinGlowRenderer([glow, null, alien_door_02]) == true (null slot skipped, stock slot found)");
        Check((bool)mGlowSkin.Invoke(null, new object[] { null, stocks1 }) == false,
            "ShouldSkinGlowRenderer(null) == false");
        Check((bool)mGlowSkin.Invoke(null, new object[] { new string[] { "alien_door_01_glow", "alien_door_02" }, null }) == false,
            "ShouldSkinGlowRenderer(null stock list) == false");

        // IsFallbackCloneDesc (real-clone fix): a Cmd 11 fallback clone is
        // exactly Diffuse shader + green (0,1,0). True only when BOTH hold.
        // The live Covert 1 clone is "Legacy Shaders/Diffuse" + (0,1,0).
        Check((bool)mFallback.Invoke(null, new object[] { "Legacy Shaders/Diffuse", 0f, 1f, 0f }) == true,
            "IsFallbackCloneDesc(Legacy Shaders/Diffuse, green) == true (the live Covert 1 fallback)");
        Check((bool)mFallback.Invoke(null, new object[] { "Diffuse", 0f, 1f, 0f }) == true,
            "IsFallbackCloneDesc(Diffuse, green) == true (bare shader name)");
        Check((bool)mFallback.Invoke(null, new object[] { "Legacy Shaders/Diffuse", 1f, 1f, 1f }) == false,
            "IsFallbackCloneDesc(Diffuse, white) == false (Diffuse but not green)");
        Check((bool)mFallback.Invoke(null, new object[] { "Standard", 0f, 1f, 0f }) == false,
            "IsFallbackCloneDesc(Standard, green) == false (green but Standard -- a real clone tinted green)");
        Check((bool)mFallback.Invoke(null, new object[] { "Standard", 1f, 1f, 1f }) == false,
            "IsFallbackCloneDesc(Standard, white) == false (a real clone, e.g. Covert D metalbeam_01)");
        Check((bool)mFallback.Invoke(null, new object[] { null, 0f, 1f, 0f }) == false,
            "IsFallbackCloneDesc(null shader, green) == false");
        Check((bool)mFallback.Invoke(null, new object[] { "", 0f, 1f, 0f }) == false,
            "IsFallbackCloneDesc(empty shader, green) == false");
        Check((bool)mFallback.Invoke(null, new object[] { "Legacy Shaders/Diffuse", 0f, 0.5f, 0f }) == false,
            "IsFallbackCloneDesc(Diffuse, half-green) == false (green channel must be ~1)");

        // ShouldFillSlots + BuildSlotFillReplacement (slot fill fix,
        // Dec 1 null-fill, extended Dec 1 P0): the FACTORY1 sliding
        // doors are [metalbeam_01a, null, stripewarning_01] -- slot 1
        // is null in the stock prefab and renders error-magenta, slot 2
        // is the stripewarning_01 hazard trim. A skinned renderer with
        // a null slot gets the null filled with the clone; a later slot
        // whose material is in the entry's stock list ALSO gets the
        // clone (Dec 1 P0 -- the D3 door has no hazard stripes, and the
        // sidecar already lists stripewarning_01 in the Covert D stock
        // list, so no converter change). Slot 0 (the decided stock
        // slot) is replaced, every other non-null non-stock slot is
        // preserved. The stock list drives it: with no stock list the
        // stripe slot is NOT replaced.
        Check((bool)mNullFill.Invoke(null, new object[] { new string[] { "metalbeam_01a", null, "stripewarning_01" }, stocksD }) == true,
            "ShouldFillSlots([metalbeam_01a, null, stripewarning_01], stocksD) == true (FACTORY1 sliding door)");
        Check((bool)mNullFill.Invoke(null, new object[] { new string[] { "metalbeam_01a", "stripewarning_01" }, stocksD }) == true,
            "ShouldFillSlots([metalbeam_01a, stripewarning_01], stocksD) == true (stripe-only, P0 -- stock-listed later slot)");
        Check((bool)mNullFill.Invoke(null, new object[] { new string[] { "metalbeam_01a", "stripewarning_01" }, null }) == false,
            "ShouldFillSlots([metalbeam_01a, stripewarning_01], null stock list) == false (the stock list drives the stripe replacement)");
        Check((bool)mNullFill.Invoke(null, new object[] { new string[] { "metalbeam_01a", "mat_om_door_hatch_01" }, stocksD }) == false,
            "ShouldFillSlots([metalbeam_01a, unrelated], stocksD) == false (later slot not stock, no null)");
        Check((bool)mNullFill.Invoke(null, new object[] { new string[] { "metalbeam_01" }, stocksD }) == false,
            "ShouldFillSlots([metalbeam_01], stocksD) == false (single slot, no null)");
        Check((bool)mNullFill.Invoke(null, new object[] { null, stocksD }) == false,
            "ShouldFillSlots(null, stocksD) == false");
        Check((bool)mNullFill.Invoke(null, new object[] { new string[] { null }, stocksD }) == false,
            "ShouldFillSlots([null], stocksD) == false (single null slot, length < 2)");
        bool[] fillMap = (bool[])mNullFillMap.Invoke(null, new object[] { new string[] { "metalbeam_01a", null, "stripewarning_01" }, stocksD });
        Check(fillMap != null && fillMap.Length == 3 && fillMap[0] == true && fillMap[1] == true && fillMap[2] == true,
            "BuildSlotFillReplacement([metalbeam_01a, null, stripewarning_01], stocksD) == [true, true, true] (slot 0 + null filled + hazard trim replaced with the clone)");
        bool[] stripeMap = (bool[])mNullFillMap.Invoke(null, new object[] { new string[] { "metalbeam_01a", "stripewarning_01" }, stocksD });
        Check(stripeMap != null && stripeMap.Length == 2 && stripeMap[0] == true && stripeMap[1] == true,
            "BuildSlotFillReplacement([metalbeam_01a, stripewarning_01], stocksD) == [true, true] (stripe-only still fills)");
        Check((bool[])mNullFillMap.Invoke(null, new object[] { new string[] { "metalbeam_01a", "mat_om_door_hatch_01" }, stocksD }) == null,
            "BuildSlotFillReplacement([metalbeam_01a, unrelated], stocksD) == null (nothing to fill -- unrelated slot preserved)");
        Check((bool[])mNullFillMap.Invoke(null, new object[] { null, stocksD }) == null,
            "BuildSlotFillReplacement(null, stocksD) == null");

        // SnapshotCloneMaterials + TryResolveClone (generic, FakeMaterial)
        Dictionary<Guid, FakeMaterial> assets = new Dictionary<Guid, FakeMaterial>();
        assets[gD] = new FakeMaterial("metalbeam_01", true);
        assets[g1] = new FakeMaterial("alien_door_02", true);
        assets[Guid.NewGuid()] = new FakeMaterial("covertd_tex", false); // texture, not a Material
        Dictionary<Guid, FakeMaterial> snapshot = new Dictionary<Guid, FakeMaterial>();
        int snapCount = (int)mSnapshot.Invoke(null, new object[] { assets, asFakeMat, snapshot });
        Check(snapCount == 2 && snapshot.Count == 2, "SnapshotCloneMaterials copies only Materials (2 of 3 entries)");
        Check(snapshot.ContainsKey(gD) && snapshot.ContainsKey(g1), "snapshot holds both door-skin clone GUIDs");
        object[] resolveArgs = new object[] { gD, snapshot, null };
        Check((bool)mTryResolve.Invoke(null, resolveArgs) == true && ((FakeMaterial)resolveArgs[2]).name == "metalbeam_01",
            "TryResolveClone(Covert D GUID) returns the clone");
        object[] resolveArgs2 = new object[] { Guid.NewGuid(), snapshot, null };
        Check((bool)mTryResolve.Invoke(null, resolveArgs2) == false && resolveArgs2[2] == null,
            "TryResolveClone(unknown GUID) == false (fail-open)");
        object[] resolveArgs3 = new object[] { Guid.Empty, snapshot, null };
        Check((bool)mTryResolve.Invoke(null, resolveArgs3) == false, "TryResolveClone(Guid.Empty) == false");

        // FormatSummaryLine exact output
        Type countsType = gameMod.GetType("GameMod.DoorSkinFix+SkinCounts");
        object counts = Activator.CreateInstance(countsType, new object[] { 10 });
        countsType.GetField("doorsMatched").SetValue(counts, 9);
        countsType.GetField("doorsUnmatched").SetValue(counts, 1);
        countsType.GetField("doorsMissingClone").SetValue(counts, 0);
        countsType.GetField("renderersSkinned").SetValue(counts, 69);
        countsType.GetField("filledNull").SetValue(counts, 4);
        countsType.GetField("filledStock").SetValue(counts, 4);
        countsType.GetField("skippedAutomap").SetValue(counts, 9);
        countsType.GetField("skippedNull").SetValue(counts, 0);
        countsType.GetField("skippedGlow").SetValue(counts, 0);
        countsType.GetField("skippedNotStock").SetValue(counts, 0);
        countsType.GetField("typesApplied").SetValue(counts, new List<string> { "PTMC Covert D", "PTMC Covert 1" });
        string line = (string)mFmt.Invoke(null, new object[] { counts });
        string expected = "[DoorSkin] doors=10 matched=9 unmatched=1 missing_clone=0 skinned=69 filled_null=4 filled_stock=4 skipped_automap=9 skipped_null=0 skipped_glow=0 skipped_other=0 types=[PTMC Covert D, PTMC Covert 1]";
        Check(line == expected, "FormatSummaryLine exact match");

        // --- Part 3: Mock sidecar/door test ---
        // Fake doors: (root position, D3 type, renderers). Renderer model
        // = the REAL prefab (UnityPy on resources.assets, Nov 30):
        // FACTORY1 root: _frame [metalbeam_01], 2 sliding doors
        // [metalbeam_01a, null, stripewarning_01] (the null is slot 1,
        // never sharedMaterial), _automap. ALIEN2 root: _automap, 7
        // single-material alien_door_02 leaves, 2 trans_panels
        // [alien_door_01_glow, alien_door_02]. The OLD mock flattened
        // multi-material renderers into separate single-material fakes
        // (9 alien_door_02 + a phantom panel_null per door), which
        // overcounted skinned (69 via the wrong path) and null (2).
        // The trans-panel fix re-skins the 14 trans_panels, so the
        // CORRECT expected line is skinned=69, automap=9, null=0,
        // glow=0, other=0 -- the same skinned total, now via the real
        // renderer model instead of phantom renderers. The null-fill
        // fix (Dec 1) fills the 4 FACTORY1 sliding-door null slots
        // with the Covert D clone, so filled_null=4 as well. The P0
        // stripe fix (Dec 1) replaces the 4 slot-2 stripewarning_01
        // hazard trims with the Covert D clone as well, so
        // filled_stock=4 and every sliding-panel slot holds the clone.
        FakeMaterial cloneD = new FakeMaterial("metalbeam_01", true);
        FakeMaterial clone1 = new FakeMaterial("alien_door_02", true);
        Dictionary<Guid, FakeMaterial> mockSnapshot = new Dictionary<Guid, FakeMaterial>();
        mockSnapshot[gD] = cloneD;
        mockSnapshot[g1] = clone1;

        int mockDoors = 0, mockMatched = 0, mockSkinned = 0, mockFilledNull = 0, mockFilledStock = 0, mockAuto = 0, mockNull = 0, mockGlow = 0, mockOther = 0;
        List<FakeRenderer> allRenderers = new List<FakeRenderer>();
        float[,] doorPos = new float[,] {
            { 444.54f, 51.09f, 530.41f }, { 530.16f, 51.09f, 576.81f },
            { 530.11f, 58.43f, 576.79f }, { 694.16f, 59.21f, 459.81f },
            { 694.16f, 59.21f, 442.60f }, { 530.26f, 54.75f, 620.17f },
            { 795.78f, 49.04f, 451.17f }, { 735.66f, 59.21f, 419.04f },
            { 735.66f, 59.21f, 483.30f }
        };
        for (int di = 0; di < 9; di++)
        {
            mockDoors++;
            int mi = (int)mFind.Invoke(null, new object[] { V3(doorPos[di, 0], doorPos[di, 1], doorPos[di, 2]), entries, 0.05f });
            Check(mi == di, "mock door " + di + " matches sidecar entry " + di);
            if (mi < 0) continue;
            mockMatched++;
            object e = entries[mi];
            Type et = e.GetType();
            Guid cg = (Guid)et.GetField("cloneGuid").GetValue(e);
            IList stocks = (IList)et.GetField("stockMaterials").GetValue(e);
            List<string> stockList = new List<string>();
            foreach (string s in stocks) stockList.Add(s);
            object[] ra = new object[] { cg, mockSnapshot, null };
            Check((bool)mTryResolve.Invoke(null, ra) == true, "mock door " + di + " clone GUID resolves");
            FakeMaterial clone = (FakeMaterial)ra[2];

            List<FakeRenderer> renderers = new List<FakeRenderer>();
            if (di < 2)
            {
                renderers.Add(new FakeRenderer("_frame", new FakeMaterial("metalbeam_01", true)));
                renderers.Add(new FakeRenderer("rust_door1_sliding2", new FakeMaterial[] { new FakeMaterial("metalbeam_01a", true), null, new FakeMaterial("stripewarning_01", true) }));
                renderers.Add(new FakeRenderer("rust_door1_sliding1", new FakeMaterial[] { new FakeMaterial("metalbeam_01a", true), null, new FakeMaterial("stripewarning_01", true) }));
                renderers.Add(new FakeRenderer("_automap", new FakeMaterial("automap_solid_door", true)));
            }
            else
            {
                renderers.Add(new FakeRenderer("_automap", new FakeMaterial("automap_solid_door", true)));
                renderers.Add(new FakeRenderer("alien_door_4x6_Bot001", new FakeMaterial("alien_door_02", true)));
                renderers.Add(new FakeRenderer("new004", new FakeMaterial("alien_door_02", true)));
                renderers.Add(new FakeRenderer("alien_door_4x6_frame001", new FakeMaterial("alien_door_02", true)));
                renderers.Add(new FakeRenderer("alien_door_4x6_L_side001", new FakeMaterial("alien_door_02", true)));
                renderers.Add(new FakeRenderer("alien_door_4x6_R_side001", new FakeMaterial("alien_door_02", true)));
                renderers.Add(new FakeRenderer("alien_door_4x6_Top001", new FakeMaterial("alien_door_02", true)));
                renderers.Add(new FakeRenderer("new007", new FakeMaterial("alien_door_02", true)));
                renderers.Add(new FakeRenderer("alien_door_4x6_trans_panel_R001", new FakeMaterial[] { new FakeMaterial("alien_door_01_glow", true), new FakeMaterial("alien_door_02", true) }));
                renderers.Add(new FakeRenderer("alien_door_4x6_trans_panel_R002", new FakeMaterial[] { new FakeMaterial("alien_door_01_glow", true), new FakeMaterial("alien_door_02", true) }));
            }
            foreach (FakeRenderer fr in renderers)
            {
                allRenderers.Add(fr);
                string matName = (fr.sharedMaterial != null) ? fr.sharedMaterial.name : null;
                int dec = (int)mDecide.Invoke(null, new object[] { fr.goName, matName, stockList });
                if (dec == 0)
                {
                    // Slot-fill fix (Dec 1 null-fill, Dec 1 P0 stripe):
                    // a skinned renderer with a null slot gets the
                    // null(s) filled with the clone, and a later
                    // stock-listed slot (the stripewarning_01 hazard
                    // trim) gets the clone too, via the replacement
                    // map (slot 0 + nulls + stock-listed slots, other
                    // slots preserved). Otherwise the single-slot
                    // sharedMaterial assignment, as before.
                    bool[] mockFillMap = (bool[])mNullFillMap.Invoke(null, new object[] { fr.MaterialNames(), stockList });
                    if (mockFillMap != null)
                    {
                        for (int si = 0; si < fr.sharedMaterials.Length; si++)
                        {
                            if (mockFillMap[si])
                            {
                                if (fr.sharedMaterials[si] == null) mockFilledNull++;
                                else if (si > 0) mockFilledStock++;
                                fr.sharedMaterials[si] = clone;
                            }
                        }
                        fr.wasArrayAssigned = true;
                        mockSkinned++;
                    }
                    else
                    {
                        fr.sharedMaterial = clone;
                        fr.wasAssigned = true;
                        mockSkinned++;
                    }
                }
                else if (dec == 1) mockAuto++;
                else if (dec == 2) mockNull++;
                else if (dec == 3)
                {
                    // Trans-panel fix: a glow renderer with a stock slot
                    // gets its whole array replaced with the clone.
                    bool skinGlow = (bool)mGlowSkin.Invoke(null, new object[] { fr.MaterialNames(), stockList });
                    if (skinGlow)
                    {
                        for (int si = 0; si < fr.sharedMaterials.Length; si++)
                            if (fr.sharedMaterials[si] != null) fr.sharedMaterials[si] = clone;
                        fr.wasArrayAssigned = true;
                        mockSkinned++;
                    }
                    else mockGlow++;
                }
                else mockOther++;
            }
        }
        Check(mockDoors == 9 && mockMatched == 9, "mock: all 9 doors matched (2 Covert D + 7 Covert 1)");
        // 2 factory1 doors x 3 stock renderers + 7 alien2 doors x (7 leaves + 2 trans-panels)
        Check(mockSkinned == 2 * 3 + 7 * 9, "mock: skinned == 69 renderers (6 factory1 + 63 alien2, incl. 14 trans-panels)");
        Check(mockFilledNull == 4, "mock: filled_null == 4 (4 FACTORY1 sliding doors x 1 null slot each, filled with the Covert D clone)");
        Check(mockFilledStock == 4, "mock: filled_stock == 4 (4 FACTORY1 sliding doors x 1 stripewarning_01 slot each, replaced with the Covert D clone)");
        Check(mockAuto == 9, "mock: _automap skipped on all 9 doors (untouched)");
        Check(mockNull == 0, "mock: no null sharedMaterial (factory1 null is slot 1, never the sharedMaterial)");
        Check(mockGlow == 0, "mock: no glow renderer left skipped (all 14 trans-panels re-skinned with the clone)");
        Check(mockOther == 0, "mock: no other skips");

        bool automapUntouched = true, factorySlotsFilled = true, transPanelsSkinned = true, skinnedAreClones = true;
        int transPanelCount = 0;
        foreach (FakeRenderer fr in allRenderers)
        {
            if (fr.goName == "_automap" && (fr.wasAssigned || fr.wasArrayAssigned)) automapUntouched = false;
            if (fr.goName.StartsWith("rust_door1_sliding"))
            {
                // Slot-fill fix (Dec 1 null-fill + Dec 1 P0 stripe):
                // array-written; slot 0 + the slot-1 null filled with
                // the Covert D clone; slot 2 (stripewarning_01 hazard
                // trim) REPLACED with the Covert D clone -- all three
                // slots hold the clone, no stripes left.
                if (!fr.wasArrayAssigned || fr.wasAssigned) factorySlotsFilled = false;
                if (fr.sharedMaterials == null || fr.sharedMaterials.Length != 3) factorySlotsFilled = false;
                else
                {
                    if (!ReferenceEquals(fr.sharedMaterials[0], cloneD)) factorySlotsFilled = false;
                    if (!ReferenceEquals(fr.sharedMaterials[1], cloneD)) factorySlotsFilled = false;
                    if (!ReferenceEquals(fr.sharedMaterials[2], cloneD)) factorySlotsFilled = false;
                }
            }
            if (fr.goName.StartsWith("alien_door_4x6_trans_panel_"))
            {
                transPanelCount++;
                if (!fr.wasArrayAssigned) transPanelsSkinned = false;
                if (fr.sharedMaterials == null) transPanelsSkinned = false;
                else
                {
                    foreach (FakeMaterial m in fr.sharedMaterials)
                    {
                        if (m == null || !ReferenceEquals(m, clone1)) transPanelsSkinned = false;
                    }
                }
            }
            if (fr.wasAssigned && !(ReferenceEquals(fr.sharedMaterial, cloneD) || ReferenceEquals(fr.sharedMaterial, clone1))) skinnedAreClones = false;
            if (fr.wasArrayAssigned)
            {
                if (fr.goName.StartsWith("alien_door_4x6_trans_panel_"))
                {
                    foreach (FakeMaterial m in fr.sharedMaterials)
                    {
                        if (m != null && !ReferenceEquals(m, clone1)) skinnedAreClones = false;
                    }
                }
                else if (fr.goName.StartsWith("rust_door1_sliding"))
                {
                    // All 3 slots are the Covert D clone (slot 2 stripe
                    // replaced, Dec 1 P0 -- no hazard trim left).
                    if (fr.sharedMaterials == null || fr.sharedMaterials.Length != 3) skinnedAreClones = false;
                    else
                    {
                        if (!ReferenceEquals(fr.sharedMaterials[0], cloneD)) skinnedAreClones = false;
                        if (!ReferenceEquals(fr.sharedMaterials[1], cloneD)) skinnedAreClones = false;
                        if (!ReferenceEquals(fr.sharedMaterials[2], cloneD)) skinnedAreClones = false;
                    }
                }
                else
                {
                    skinnedAreClones = false; // no other renderer should be array-assigned
                }
            }
        }
        Check(automapUntouched, "mock: every _automap renderer still holds its stock material (never assigned)");
        Check(factorySlotsFilled, "mock: factory1 sliding doors array-written; slot-1 null FILLED with the Covert D clone, slot-2 hazard trim REPLACED with the Covert D clone (all 3 slots clone)");
        Check(transPanelCount == 14 && transPanelsSkinned, "mock: all 14 trans-panels array-assigned, every slot holds the Covert 1 clone");
        Check(skinnedAreClones, "mock: every skinned renderer holds exactly its type clone (ReferenceEquals)");

        // Fail-open without the sidecar: 0 entries -> 0 doors processed.
        IList noEntries = (IList)mParse.Invoke(null, new object[] { null });
        int processedWithoutSidecar = 0;
        if (noEntries.Count > 0)
        {
            for (int di = 0; di < 9; di++)
            {
                if ((int)mFind.Invoke(null, new object[] { V3(doorPos[di, 0], doorPos[di, 1], doorPos[di, 2]), noEntries, 0.05f }) >= 0)
                    processedWithoutSidecar++;
            }
        }
        Check(noEntries.Count == 0 && processedWithoutSidecar == 0,
            "fail-open without sidecar: 0 entries -> 0 doors processed, 0 renderers touched");

        // Tolerance edge in the mock: 0.04 m off matches, 0.06 m off does not.
        Check((int)mFind.Invoke(null, new object[] { V3(444.54f, 51.13f, 530.41f), entries, 0.05f }) == 0,
            "mock tolerance: door 0.04 m off in Y still matches entry 0");
        Check((int)mFind.Invoke(null, new object[] { V3(444.54f, 51.15f, 530.41f), entries, 0.05f }) == -1,
            "mock tolerance: door 0.06 m off in Y does not match");

        Console.WriteLine("SUMMARY: pass=" + s_pass + " fail=" + s_fail);
        return (s_fail == 0) ? 0 : 1;
    }
}
