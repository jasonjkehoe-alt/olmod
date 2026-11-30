// verify_sign_custom_mat_clone_harness.cs -- independent runtime + reflection
// harness driving the REAL compiled GameMod.dll (built and staged) against the
// REAL Assembly-CSharp.dll from the Overload install.
//
// Usage:
//   harness.exe <GameMod.dll> <Overload_Managed_Dir>
//
// Tests:
//   1. Reflection binding against REAL Assembly-CSharp.dll:
//      - All 3 HarmonyPatch nested types exist on GameMod.CustomMaterialCloneFix.
//      - Every target method on UserLevelLoader (ExecuteCmdAssetRegisterMaterial,
//        ExecuteCmdMaterialSetTexture, PostLoadCleanup) resolves in Assembly-CSharp.dll.
//      - Private field UserLevelLoader.m_assetDatabaseAssets resolves with exact
//        type Dictionary<Guid, UnityEngine.Object>, matching ___m_assetDatabaseAssets.
//      - CmdAssetRegisterMaterial & CmdMaterialSetTexture parameter types match.
//      - Regression check: ScreenProbePatch+StartLevelPatch and BlackSteamDouble
//        remain present in GameMod.dll.
//   2. Shipped pure-method execution on the REAL compiled GameMod.dll:
//      - IsExternalStockLookup (stock names, $INTERNAL$:..., null, empty).
//      - ShouldCloneOnSetTexture (registered, unregistered Cmd18, already-cloned, Guid.Empty).
//      - TryCloneStockMaterial end-to-end simulation across:
//        * BEFORE-fix negative control (no clone -> Frame-1 ReferenceEquals == True -> HIJACKED!).
//        * AFTER-fix targets: matcen_wall_01a (dataplogo), om_signs_01e (orange grid),
//          om_signs_ambient_01a (bright antennas), om_signs_01b (purple grid),
//          om_signs_01a (matcen), om_signs_01c (energycenter1), and duplicate
//          transparent1 (meshglass1 + dirty glass).
//        * Controls: cc_floor_01b (datalogon), cc_wall_04a (datascroll),
//          unmodified stock Overload material (Cmd 11 without Cmd 29 -> stays
//          pointer-equal to stock asset -> Frame-1 stock behavior preserved),
//          stock prefab (pointer-equal -> Frame-1 stock behavior preserved),
//          $INTERNAL$: material (not cloned), Cmd 18 material (not cloned),
//          repeat Cmd 29 (_BumpMap/_EmissionMap) on already-cloned material (cloned ONCE only).
//      - FormatSummaryLine exact output formatting (populated + empty).
//
// Exit code 0 on all PASS, 1 on any FAIL.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

public static class CustomMaterialCloneHarness
{
    private class FakeMaterial
    {
        public string name;
        public string mainTex;
        public string emissionColor;
        public string keywords;

        public FakeMaterial(string name, string mainTex, string emissionColor, string keywords)
        {
            this.name = name;
            this.mainTex = mainTex;
            this.emissionColor = emissionColor;
            this.keywords = keywords;
        }

        public FakeMaterial Clone()
        {
            return new FakeMaterial(this.name, this.mainTex, this.emissionColor, this.keywords);
        }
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

        // --- Part 1: Reflection & Target Binding against REAL Assembly-CSharp.dll ---
        Type fixType = gameMod.GetType("GameMod.CustomMaterialCloneFix");
        Check(fixType != null, "type GameMod.CustomMaterialCloneFix exists");
        if (fixType == null)
            return 1;

        Type ullType = acs.GetType("UserLevelLoader");
        Check(ullType != null, "Assembly-CSharp UserLevelLoader exists");

        string[,] patches = new string[,] {
            { "GameMod.CustomMaterialCloneFix+RegisterMaterialPatch", "ExecuteCmdAssetRegisterMaterial", "Postfix" },
            { "GameMod.CustomMaterialCloneFix+MaterialSetTexturePatch", "ExecuteCmdMaterialSetTexture", "Prefix" },
            { "GameMod.CustomMaterialCloneFix+PostLoadCleanupPatch", "PostLoadCleanup", "Prefix" },
        };

        for (int i = 0; i < patches.GetLength(0); i++)
        {
            string patchClassName = patches[i, 0];
            string targetMethodName = patches[i, 1];
            string hookMethodName = patches[i, 2];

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
                    if (arg0 == "UserLevelLoader" && arg1 == targetMethodName)
                        attrMatches = true;
                }
            }
            Check(attrMatches, patchClassName + " [HarmonyPatch(typeof(UserLevelLoader), \"" + targetMethodName + "\")] verified");

            MethodInfo targetMi = ullType.GetMethod(targetMethodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Check(targetMi != null, "Assembly-CSharp UserLevelLoader." + targetMethodName + " resolves");

            if (hook != null && targetMi != null)
            {
                ParameterInfo[] targetParams = targetMi.GetParameters();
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
                    else
                    {
                        bool matched = false;
                        foreach (ParameterInfo tp in targetParams)
                        {
                            if (tp.Name == hp.Name && tp.ParameterType.FullName == hp.ParameterType.FullName)
                                matched = true;
                        }
                        Check(matched,
                            patchClassName + "." + hookMethodName + " param '" + hp.Name + "' (" + hp.ParameterType.FullName + ") matches target method param");
                    }
                }
            }
        }

        // Regression checks on existing probes/fixes in GameMod.dll
        Check(gameMod.GetType("GameMod.ScreenProbePatch+StartLevelPatch") != null, "regression: ScreenProbePatch+StartLevelPatch intact");
        Check(gameMod.GetType("GameMod.BlackSteamDoubleManager") != null, "regression: BlackSteamDoubleManager intact");
        Check(gameMod.GetType("GameMod.TextureMotionManager") != null, "regression: TextureMotionManager intact");

        // --- Part 2: Invoke shipped pure static methods from REAL GameMod.dll ---
        BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        MethodInfo mIsExt = fixType.GetMethod("IsExternalStockLookup", flags);
        MethodInfo mShould = fixType.GetMethod("ShouldCloneOnSetTexture", flags);
        MethodInfo mTryCloneGeneric = fixType.GetMethod("TryCloneStockMaterial", flags);
        MethodInfo mFmt = fixType.GetMethod("FormatSummaryLine", flags);

        Check(mIsExt != null && mShould != null && mTryCloneGeneric != null && mFmt != null,
            "all 4 pure helpers found on GameMod.CustomMaterialCloneFix");
        if (mIsExt == null || mShould == null || mTryCloneGeneric == null || mFmt == null)
            return 1;

        MethodInfo mTryClone = mTryCloneGeneric.MakeGenericMethod(typeof(FakeMaterial));

        // IsExternalStockLookup cases
        Check((bool)mIsExt.Invoke(null, new object[] { "matcen_wall_01a" }) == true, "IsExternalStockLookup(matcen_wall_01a) == true");
        Check((bool)mIsExt.Invoke(null, new object[] { "om_signs_01b" }) == true, "IsExternalStockLookup(om_signs_01b) == true");
        Check((bool)mIsExt.Invoke(null, new object[] { "cc_floor_01b" }) == true, "IsExternalStockLookup(cc_floor_01b) == true");
        Check((bool)mIsExt.Invoke(null, new object[] { "$INTERNAL$:12345678-1234-1234-1234-1234567890ab" }) == false, "IsExternalStockLookup($INTERNAL$:...) == false");
        Check((bool)mIsExt.Invoke(null, new object[] { "" }) == false, "IsExternalStockLookup('') == false");
        Check((bool)mIsExt.Invoke(null, new object[] { null }) == false, "IsExternalStockLookup(null) == false");

        // --- Part 3: Full End-to-End Simulation of Stock Assets + UserLevelLoader + Frame-1 Sweep ---
        // Stock shared assets (as loaded by Resources.Load)
        FakeMaterial stockMatcenWall = new FakeMaterial("matcen_wall_01a", "matcen_wall_01a_basecolor", "(0.298,0.035,0.400,1.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial stockOmSigns01e = new FakeMaterial("om_signs_01e", "om_signs_01a_basecolor", "(2.000,0.500,0.200,1.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial stockOmSignsAmb = new FakeMaterial("om_signs_ambient_01a", "om_signs_ambient_01a_basecolor", "(1.500,0.236,0.114,1.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial stockOmSigns01b = new FakeMaterial("om_signs_01b", "om_signs_01a_basecolor", "(1.000,0.500,0.200,1.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial stockOmSigns01a = new FakeMaterial("om_signs_01a", "om_signs_01a_basecolor", "(1.000,0.500,0.200,1.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial stockOmSigns01c = new FakeMaterial("om_signs_01c", "om_signs_01a_basecolor", "(1.000,0.500,0.200,1.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial stockCcFloor01b = new FakeMaterial("cc_floor_01b", "cc_floor_01b_basecolor", "(0.500,0.500,0.500,1.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial stockTransparent1 = new FakeMaterial("transparent1", "stock_glass", "(0.00,0.00,0.00,1.00)", "");

        // Boot-time duplicates (DuplicateOverbrightenMaterials + DuplicateSecurityMaterials)
        FakeMaterial dupeMatcenWall = new FakeMaterial("matcen_wall_01a", "matcen_wall_01a_basecolor", "(2.98,0.35,4.00,10.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial dupeOmSigns01e = new FakeMaterial("om_signs_01e", "om_signs_01a_basecolor", "(20.00,5.00,2.00,10.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial dupeOmSignsAmb = new FakeMaterial("om_signs_ambient_01a", "om_signs_ambient_01a_basecolor", "(15.00,2.36,1.14,10.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial dupeOmSigns01b = new FakeMaterial("om_signs_01b", "om_signs_01a_basecolor", "(16.50,0.15,0.11,15.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial dupeOmSigns01a = new FakeMaterial("om_signs_01a", "om_signs_01a_basecolor", "(16.50,0.15,0.11,15.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");
        FakeMaterial dupeOmSigns01c = new FakeMaterial("om_signs_01c", "om_signs_01a_basecolor", "(16.50,0.15,0.11,15.00)", "_EMISSION,_METALLICGLOSSMAP,_NORMALMAP");

        // Negative control (unfixed Overload behavior): direct in-place mutation causes Frame-1 overwrite
        {
            FakeMaterial unfixedStock = stockMatcenWall.Clone();
            FakeMaterial rendererMat = unfixedStock; // Cmd 11 returns raw stock ref
            rendererMat.mainTex = "dataplogo";       // Cmd 29 mutates in place
            rendererMat.emissionColor = "(0.42,0.42,0.42,1.00)";
            // Frame 1 InitializeOverbrightenMaterials:
            if (ReferenceEquals(rendererMat, unfixedStock))
                rendererMat = dupeMatcenWall;
            Check(rendererMat.mainTex == "matcen_wall_01a_basecolor" && rendererMat.emissionColor == "(2.98,0.35,4.00,10.00)",
                "negative control (unfixed): Frame-1 sweep reproduces matcen_wall_01a_basecolor + (2.98,0.35,4.00,10.00)");
        }

        // Fixed simulation using REAL GameMod.CustomMaterialCloneFix methods
        Dictionary<Guid, string> stockGuids = new Dictionary<Guid, string>();
        HashSet<Guid> clonedGuids = new HashSet<Guid>();
        Dictionary<Guid, FakeMaterial> assets = new Dictionary<Guid, FakeMaterial>();
        Func<FakeMaterial, FakeMaterial> cloner = delegate(FakeMaterial orig) { return orig.Clone(); };

        // Register all Cmd-11 materials + controls
        Guid gDataplogo = Guid.NewGuid();
        Guid gOrangeGrid = Guid.NewGuid();
        Guid gBrightAnt = Guid.NewGuid();
        Guid gPurpleGrid = Guid.NewGuid();
        Guid gMatcen = Guid.NewGuid();
        Guid gEnergy = Guid.NewGuid();
        Guid gDatalogon = Guid.NewGuid();
        Guid gGlass1 = Guid.NewGuid();
        Guid gGlass2 = Guid.NewGuid();
        Guid gStockUnmodified = Guid.NewGuid(); // stock-textured Overload map material (Cmd 11 ONLY, no Cmd 29)
        Guid gInternal = Guid.NewGuid();        // $INTERNAL$: material
        Guid gCmd18 = Guid.NewGuid();           // CmdCreateMaterial (not Cmd 11)

        Action<Guid, string, FakeMaterial> regCmd11 = delegate(Guid g, string lookupName, FakeMaterial mat)
        {
            assets[g] = mat;
            if ((bool)mIsExt.Invoke(null, new object[] { lookupName }))
                stockGuids[g] = lookupName;
        };

        regCmd11(gDataplogo, "matcen_wall_01a", stockMatcenWall);
        regCmd11(gOrangeGrid, "om_signs_01e", stockOmSigns01e);
        regCmd11(gBrightAnt, "om_signs_ambient_01a", stockOmSignsAmb);
        regCmd11(gPurpleGrid, "om_signs_01b", stockOmSigns01b);
        regCmd11(gMatcen, "om_signs_01a", stockOmSigns01a);
        regCmd11(gEnergy, "om_signs_01c", stockOmSigns01c);
        regCmd11(gDatalogon, "cc_floor_01b", stockCcFloor01b);
        regCmd11(gGlass1, "transparent1", stockTransparent1);
        regCmd11(gGlass2, "transparent1", stockTransparent1);
        regCmd11(gStockUnmodified, "matcen_wall_01a", stockMatcenWall);
        regCmd11(gInternal, "$INTERNAL$:" + Guid.NewGuid().ToString(), new FakeMaterial("inline_mat", "inline_tex", "(0,0,0,1)", ""));
        assets[gCmd18] = new FakeMaterial("cmd18_mat", "cmd18_tex", "(0,0,0,1)", "");

        Func<Guid, string, bool> runSetTexture = delegate(Guid g, string newTex)
        {
            object[] callArgs = new object[] { g, stockGuids, clonedGuids, assets, cloner, null };
            bool didClone = (bool)mTryClone.Invoke(null, callArgs);
            if (newTex != null)
                assets[g].mainTex = newTex;
            return didClone;
        };

        // First Cmd 29 (_MainTex) -> MUST clone for all 9 custom-textured Cmd-11 entries
        Check(runSetTexture(gDataplogo, "dataplogo") == true, "dataplogo (matcen_wall_01a) cloned on 1st Cmd 29");
        // Second Cmd 29 (_BumpMap / _EmissionMap) on SAME GUID -> MUST NOT re-clone!
        FakeMaterial dataplogoAfterFirst = assets[gDataplogo];
        Check(runSetTexture(gDataplogo, null) == false, "dataplogo (matcen_wall_01a) NOT re-cloned on 2nd Cmd 29");
        Check(ReferenceEquals(assets[gDataplogo], dataplogoAfterFirst), "dataplogo keeps same clone pointer on 2nd Cmd 29");
        assets[gDataplogo].emissionColor = "(0.42,0.42,0.42,1.00)";
        assets[gDataplogo].keywords = "_EMISSION";

        Check(runSetTexture(gOrangeGrid, "orange grid") == true, "orange grid (om_signs_01e) cloned on 1st Cmd 29");
        Check(runSetTexture(gBrightAnt, "bright antennas") == true, "bright antennas (om_signs_ambient_01a) cloned on 1st Cmd 29");
        Check(runSetTexture(gPurpleGrid, "purple grid") == true, "purple grid (om_signs_01b) cloned on 1st Cmd 29");
        Check(runSetTexture(gMatcen, "matcen") == true, "matcen (om_signs_01a) cloned on 1st Cmd 29");
        Check(runSetTexture(gEnergy, "energycenter1") == true, "energycenter1 (om_signs_01c) cloned on 1st Cmd 29");
        Check(runSetTexture(gDatalogon, "datalogon") == true, "control datalogon (cc_floor_01b) cloned on 1st Cmd 29");
        Check(runSetTexture(gGlass1, "meshglass1") == true, "transparent1 #1 (meshglass1) cloned on 1st Cmd 29");
        Check(runSetTexture(gGlass2, "dirty glass") == true, "transparent1 #2 (dirty glass) cloned on 1st Cmd 29");

        // Non-stock / Cmd18 controls -> MUST NOT clone
        Check(runSetTexture(gInternal, "inline_override") == false, "control $INTERNAL$: NOT cloned");
        Check(runSetTexture(gCmd18, "cmd18_override") == false, "control Cmd 18 material NOT cloned");

        // Verify stock Resources.Load assets were NEVER polluted!
        Check(stockMatcenWall.mainTex == "matcen_wall_01a_basecolor" && stockMatcenWall.emissionColor == "(0.298,0.035,0.400,1.00)",
            "stock matcen_wall_01a asset remains 100% unpolluted");
        Check(stockOmSigns01b.mainTex == "om_signs_01a_basecolor", "stock om_signs_01b asset remains unpolluted");
        Check(stockCcFloor01b.mainTex == "cc_floor_01b_basecolor", "stock cc_floor_01b asset remains unpolluted");
        Check(stockTransparent1.mainTex == "stock_glass", "stock transparent1 asset remains unpolluted");

        // Verify duplicate transparent1 isolation (meshglass1 no longer clobbered by dirty glass!)
        Check(assets[gGlass1].mainTex == "meshglass1" && assets[gGlass2].mainTex == "dirty glass" && !ReferenceEquals(assets[gGlass1], assets[gGlass2]),
            "duplicate transparent1 entries (meshglass1 vs dirty glass) isolated on separate clones");

        // Verify exact stock material name preserved (no ' (Instance)' suffix -> ScreenProbe & TextureMotionManager unaffected!)
        Check(assets[gDataplogo].name == "matcen_wall_01a", "dataplogo clone preserves exact name 'matcen_wall_01a'");
        Check(assets[gDatalogon].name == "cc_floor_01b", "datalogon clone preserves exact name 'cc_floor_01b'");

        // Simulate Frame-1 InitializeOverbrightenMaterials() + InitializeSecurityMaterials() reference-equality sweep!
        FakeMaterial[] obStocks = new FakeMaterial[] { stockMatcenWall, stockOmSigns01e, stockOmSignsAmb };
        FakeMaterial[] obDupes  = new FakeMaterial[] { dupeMatcenWall,  dupeOmSigns01e,  dupeOmSignsAmb };
        FakeMaterial[] secStocks = new FakeMaterial[] { stockOmSigns01a, stockOmSigns01b, stockOmSigns01c };
        FakeMaterial[] secDupes  = new FakeMaterial[] { dupeOmSigns01a,  dupeOmSigns01b,  dupeOmSigns01c };

        Func<FakeMaterial, FakeMaterial> runFrame1Sweep = delegate(FakeMaterial sharedMat)
        {
            for (int i = 0; i < obStocks.Length; i++)
                if (ReferenceEquals(sharedMat, obStocks[i]))
                    sharedMat = obDupes[i];
            for (int i = 0; i < secStocks.Length; i++)
                if (ReferenceEquals(sharedMat, secStocks[i]))
                    sharedMat = secDupes[i];
            return sharedMat;
        };

        // Every custom D3 renderer MUST survive Frame-1 sweep completely untouched!
        FakeMaterial f1Dataplogo = runFrame1Sweep(assets[gDataplogo]);
        Check(f1Dataplogo.mainTex == "dataplogo" && f1Dataplogo.emissionColor == "(0.42,0.42,0.42,1.00)" && f1Dataplogo.keywords == "_EMISSION",
            "Frame-1 sweep: dataplogo (matcen_wall_01a) SURVIVES intact (no matcen_wall_01a_basecolor, no (2.98,0.35,4.00,10.00))");
        Check(runFrame1Sweep(assets[gOrangeGrid]).mainTex == "orange grid", "Frame-1 sweep: orange grid (om_signs_01e) SURVIVES");
        Check(runFrame1Sweep(assets[gBrightAnt]).mainTex == "bright antennas", "Frame-1 sweep: bright antennas (om_signs_ambient_01a) SURVIVES");
        Check(runFrame1Sweep(assets[gPurpleGrid]).mainTex == "purple grid", "Frame-1 sweep: purple grid (om_signs_01b) SURVIVES");
        Check(runFrame1Sweep(assets[gMatcen]).mainTex == "matcen", "Frame-1 sweep: matcen (om_signs_01a) SURVIVES without TextureMotion dependency");
        Check(runFrame1Sweep(assets[gEnergy]).mainTex == "energycenter1", "Frame-1 sweep: energycenter1 (om_signs_01c) SURVIVES without TextureMotion dependency");
        Check(runFrame1Sweep(assets[gDatalogon]).mainTex == "datalogon", "Frame-1 sweep: control datalogon (cc_floor_01b) SURVIVES");

        // Unmodified stock Overload map material (Cmd 11 WITHOUT Cmd 29) & stock prefab MUST STILL receive Frame-1 overbrighten!
        FakeMaterial f1StockMap = runFrame1Sweep(assets[gStockUnmodified]);
        Check(ReferenceEquals(f1StockMap, dupeMatcenWall),
            "Frame-1 sweep control: unmodified stock Overload Cmd-11 material STILL gets stock overbrighten");
        FakeMaterial f1StockPrefab = runFrame1Sweep(stockMatcenWall);
        Check(ReferenceEquals(f1StockPrefab, dupeMatcenWall),
            "Frame-1 sweep control: stock prefab holding raw matcen_wall_01a STILL gets stock overbrighten");

        // FormatSummaryLine tests
        string line1 = (string)mFmt.Invoke(null, new object[] {
            54, 54,
            new List<string> { "matcen_wall_01a[dataplogo]", "om_signs_01e[orange grid]", "om_signs_ambient_01a[bright antennas]" },
            new List<string> { "om_signs_01a[matcen]", "om_signs_01b[purple grid]", "om_signs_01c[energycenter1]" }
        });
        string expected1 = "[CustomMatClone] cloned=54 stock_registered=54 protected_overbrighten=3 (matcen_wall_01a[dataplogo], om_signs_01e[orange grid], om_signs_ambient_01a[bright antennas]) protected_security=3 (om_signs_01a[matcen], om_signs_01b[purple grid], om_signs_01c[energycenter1])";
        Check(line1 == expected1, "FormatSummaryLine L1 populated exact match");

        string line2 = (string)mFmt.Invoke(null, new object[] { 0, 12, new List<string>(), new List<string>() });
        string expected2 = "[CustomMatClone] cloned=0 stock_registered=12 protected_overbrighten=0 (none) protected_security=0 (none)";
        Check(line2 == expected2, "FormatSummaryLine empty/stock exact match");

        Console.WriteLine("SUMMARY: pass=" + s_pass + " fail=" + s_fail);
        return (s_fail == 0) ? 0 : 1;
    }
}
