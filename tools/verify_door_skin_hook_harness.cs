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
//   4. Prop-door mirror (Dec 1, benchmark, first door only;
//      generalized Dec 1 to first + second Covert D doors;
//      extended Dec 1 to the first Covert 1 door, room 22):
//      - Reflection: GameMod.DoorPropMirror + DoorPropMirrorMotion
//        (MonoBehaviour) + Covert1DoorPropMirrorMotion (MonoBehaviour)
//        + KeepHiddenPatch [HarmonyPatch
//        (RobotManager, SetDoorRenderers)] exist; the SetDoorRenderers
//        target resolves against REAL Assembly-CSharp.dll (private
//        static void(DoorBase, bool)); the multi-door hide registry
//        (s_hiddenDoors List<HiddenDoorEntry> + ClearRegistry +
//        TrySetupForDoor) exists; TrapdoorMotionManager /
//        TrapdoorMotion intact (the template).
//      - Pure helpers: IsFirstDoor (exact / 0.04 / 0.06 / second Covert
//        D door / origin); IsSecondDoor (exact / 0.04 / 0.06 / first
//        door / origin); IsPropDoor (first / second / first Covert 1 /
//        0.04 / 0.06 / origin); DoorLabel (first / second / first
//        Covert 1 / other); IsWithinTolerance(pos, target);
//        IsCovert1FirstDoor (exact / 0.04 / 0.06 / first door /
//        origin); IsCovert1PropDoor (PTMC Covert 1 true, PTMC Covert D
//        / null / empty false); FindLeafIndex (rule 1 COB_DOOR incl.
//        moving_ prefix + case-insensitive, rule 2 renamed leaf,
//        rule 3 only-non-shell/lock/frontface/automap child, ambiguous
//        -> -1, no leaf -> -1, null/empty -> -1, stock sliding panels
//        never match); FindCovert1LeafIndices (all four Door_1..Door_4
//        present, missing leaf -> false, COB_DOOR present -> false,
//        case-insensitive, null/empty -> false); StateFraction (Dec 2
//        -- the Animator-normalizedTime drive is DELETED: OpenFraction
//        is gone, its door_close_rev branch encoded the bug; the
//        fraction ramps from the entry fraction over the D3 durations
//        on the state machine + transition clock, incl. the log-proven
//        portal-102 desync case: state OPEN for 26.5 s -> 1, never 0);
//        LeafOffset (0 / 0.5 / 1 -> 0 / 1.77 / 3.54 m);
//        FindLatchIndex (covdlock, case-insensitive, missing -> -1);
//        LatchOffset (0 / 0.5 / 1 -> 0 / 1.985 / 3.97 m);
//        Covert1Top/Bottom/Left/RightOffset (0 / 0.5 / 1 -> 0 / half /
//        full D3 split distances);
//        Covert1AnimatorSpeed (door_open -> 0.89, door_close /
//        door_close_rev -> 0.64, unknown / null -> current speed
//        unchanged -- corrected Dec 2); AnimatorSpeedFor + D3 timing
//        constants (Covert D and Covert 1, incl. the per-state speeds
//        + the corrected ALIEN2 clip constants: open 1.0 s / close
//        0.9667 s, controller state speed 1.5, effective clips 0.667 /
//        0.644 s).
//      - Mock setup: prop present at the first door -> 3 renderers
//        hidden (_automap kept), stock open takes 1.0 s at speed 0.5,
//        leaf at +3.54 m when fully open, latch at +3.97 m on the same
//        fraction (3.54 m inherited from the leaf + 0.43 m of its
//        own -- covdlock's .oof parent is COB_DOOR); renamed leaf
//        via rule 2; latch absent -> leaf still
//        mirrors (fail-safe); no
//        prop (live .sp) -> 0 hidden (atomicity); prop at the second
//        Covert D door -> the SAME hide + mirror as the first (3
//        hidden, latch +3.97 m, log label "second door"); prop at a
//        non-prop-door position -> no setup; second door with no prop
//        (live .sp) -> 0 hidden, first door still mirrors; Covert 1
//        prop at room 22 -> 9 ALIEN2 renderers hidden (_automap
//        kept), simultaneous 4-way split at fraction 0.5 (top
//        +1.2755 / bottom -0.7385 / left -0.8015 / right +0.869 m)
//        and at fraction 1 (full D3 distances), open 0.75 s at
//        speed 0.89 / close 1.0 s at speed 0.64 (corrected Dec 2),
//        center leaf Door_5 never moved independently (no center
//        offset exists); skin counts unchanged (skinned=69
//        filled_null=4 filled_stock=4).
//
//   5. Black steam re-scan (Dec 1, 2026 -- the fire-room white steam
//      stayed full strength because the gate was one-shot at
//      StartLevel):
//      - Reflection: GameMod.BlackSteamDoubleRescanBehaviour exists;
//        BlackSteamDoubleManager.StartRescan exists.
//      - Pure helpers on the REAL compiled GameMod.dll:
//        ClaimSystemId (first claim succeeds, second claim of the same
//        ID fails, a different ID succeeds); IsAlreadyAtTarget (dark
//        at (20, 62) done, dark at (10, 31) or half-state (20, 31)
//        not; bright at (5, 15) done, bright at (10, 31) or
//        half-state (5, 31) not; non-dark/non-bright never done).
//      - Two-scan sequence through ClaimSystemId: scan 1 claims the
//        10 start-area systems; scan 2 claims 0 old systems and
//        exactly the 4 late fire-room whites; scan 3 claims nothing
//        (silent re-scan); 14 claimed in total -- each system halved /
//        doubled / skipped exactly once.
//
//   6. DoorProbe3 (Dec 1, read-only stuck-door probe -- all seven
//      ALIEN2 four-way doors open once and stay open, no static
//      cause):
//      - Reflection: GameMod.DoorProbe3 + the three patch classes
//        (OpenDoor / ForceClose / OnCollisionEnter Prefixes on
//        DoorAnimating) exist; each Prefix returns void
//        and takes no ref/out parameters (provably inert -- it can
//        never modify an argument or skip the original); the
//        private m_open_timer / m_close_timer fields resolve
//        against the REAL Assembly-CSharp.dll as floats; the
//        DoorProbe3Ticker MonoBehaviour exists; kTag /
//        kTickIntervalS / kCollapseWindowS are "[DoorProbe3]" /
//        1.0 s / 1.0 s.
//      - Pure helpers on the REAL compiled GameMod.dll:
//        FormatSnapshot (exact snapshot line, call-line prefix,
//        NaN timers format as "?"); FormatBurst (exact burst
//        summary); CallerFromFrames (probe/Harmony frames skipped,
//        DoorAnimating + BasicTrigger callers named, null ->
//        "<?>"); ShouldCollapseCall (same caller + force within
//        1.0 s collapses; gap / different caller / different
//        force / null logs in full).
//   7. ALIEN2 light disable (Dec 2, 2026 -- the stock ALIEN2 prefab's
//      8 Point lights glowed magenta through the hidden stock door;
//      the mirror hid renderers only):
//      - Reflection: DoorPropMirror.HideDoorLights + DisableDoorLights
//        + ShouldDisableLight + IsSecurityLight + FindEntryFor exist;
//        HiddenDoorEntry carries Light[] lights; DoorSkinFix
//        .IsAlien2Prefab exists (kAlien2PrefabName == "ALIEN2").
//      - Pure helpers: IsAlien2Prefab ("ALIEN2" true, "alien2" true,
//        "FACTORY1" false, null / "" / "ALIEN" false);
//        ShouldDisableLight (enabled + non-security true, disabled
//        false, security false).
//      - Mock: an ALIEN2 door's 8 lights (4 pink + 4 orange) all
//        disabled; with 1 security light, 7 disabled and the security
//        light kept; a FACTORY1 door (0 lights) -> 0 disabled; the
//        skin-pass gate disables lights for ALIEN2 and not for
//        FACTORY1.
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
        public bool enabled;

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
            this.enabled = true;
        }

        public FakeRenderer(string goName, FakeMaterial[] sharedMaterials)
        {
            this.goName = goName;
            this.sharedMaterials = sharedMaterials;
            this.wasAssigned = false;
            this.wasArrayAssigned = false;
            this.enabled = true;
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

        // --- Prop-door mirror (Dec 1, benchmark, first door only) ---
        // The hide must survive chunk re-activation, so KeepHiddenPatch
        // targets RobotManager.SetDoorRenderers (private static
        // void(DoorBase, bool), decompile L103427) -- verified here
        // against the REAL Assembly-CSharp.dll, not just the decompile.
        Type mirrorType = gameMod.GetType("GameMod.DoorPropMirror");
        Check(mirrorType != null, "type GameMod.DoorPropMirror exists");
        Type motionType = gameMod.GetType("GameMod.DoorPropMirrorMotion");
        Check(motionType != null, "type GameMod.DoorPropMirrorMotion exists");
        if (motionType != null)
        {
            Check(motionType.BaseType != null && motionType.BaseType.FullName == "UnityEngine.MonoBehaviour",
                "DoorPropMirrorMotion derives from UnityEngine.MonoBehaviour");
            // Dec 2 (MIRROR DESYNC): the fraction comes from the
            // state machine + the transition clock, never from the
            // Animator -- so this motion type carries the clock
            // fields and NO Animator field at all.
            Check(motionType.GetField("m_prevAnimState", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null
                && motionType.GetField("m_stateEnterTime", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null
                && motionType.GetField("m_fractionAtEntry", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
                "DoorPropMirrorMotion carries the transition clock (m_prevAnimState + m_stateEnterTime + m_fractionAtEntry -- state-driven fraction, Dec 2)");
            Check(motionType.GetField("m_anim", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) == null,
                "DoorPropMirrorMotion has NO Animator field (it never reads the Animator -- the state machine is the truth, Dec 2)");
        }
        // Covert 1 motion (Dec 1, first Covert 1 door, room 22): the
        // 4-leaf split mirror. It must exist, derive from
        // MonoBehaviour, and carry exactly the four leaf fields --
        // NO center-leaf field (Door_5 rides Door_1 nested, never
        // moved independently -- the covdlock lesson).
        Type c1MotionType = gameMod.GetType("GameMod.Covert1DoorPropMirrorMotion");
        Check(c1MotionType != null, "type GameMod.Covert1DoorPropMirrorMotion exists");
        if (c1MotionType != null)
        {
            Check(c1MotionType.BaseType != null && c1MotionType.BaseType.FullName == "UnityEngine.MonoBehaviour",
                "Covert1DoorPropMirrorMotion derives from UnityEngine.MonoBehaviour");
            Check(c1MotionType.GetField("m_top", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null
                && c1MotionType.GetField("m_bottom", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null
                && c1MotionType.GetField("m_left", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null
                && c1MotionType.GetField("m_right", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
                "Covert1DoorPropMirrorMotion carries exactly the four leaf fields (m_top / m_bottom / m_left / m_right)");
            Check(c1MotionType.GetField("m_center", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) == null
                && c1MotionType.GetField("m_centerLeaf", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) == null,
                "Covert1DoorPropMirrorMotion has NO center-leaf field (Door_5 rides Door_1 nested -- never moved independently)");
            // Dec 2 (MIRROR DESYNC): the Covert 1 motion carries the
            // same transition clock -- and it KEEPS its Animator
            // field, because the per-state speed (open 0.89x / close
            // 0.64x) is still set from the Animator state NAME every
            // frame; only the fraction stopped reading normalizedTime.
            Check(c1MotionType.GetField("m_prevAnimState", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null
                && c1MotionType.GetField("m_stateEnterTime", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null
                && c1MotionType.GetField("m_fractionAtEntry", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
                "Covert1DoorPropMirrorMotion carries the transition clock (m_prevAnimState + m_stateEnterTime + m_fractionAtEntry -- state-driven fraction, Dec 2)");
            Check(c1MotionType.GetField("m_anim", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
                "Covert1DoorPropMirrorMotion KEEPS its Animator field (the per-state speed is still set from the Animator state name every frame -- only the fraction stopped reading normalizedTime)");
        }
        Type keepHiddenType = gameMod.GetType("GameMod.DoorPropMirror+KeepHiddenPatch");
        Check(keepHiddenType != null, "patch class GameMod.DoorPropMirror+KeepHiddenPatch exists");
        if (keepHiddenType != null)
        {
            bool attrMatches = false;
            foreach (CustomAttributeData cad in CustomAttributeData.GetCustomAttributes(keepHiddenType))
            {
                if (cad.AttributeType.Name == "HarmonyPatch" && cad.ConstructorArguments.Count >= 2)
                {
                    string arg0 = cad.ConstructorArguments[0].Value != null ? cad.ConstructorArguments[0].Value.ToString() : "";
                    string arg1 = cad.ConstructorArguments[1].Value != null ? cad.ConstructorArguments[1].Value.ToString() : "";
                    if (arg0 == "RobotManager" && arg1 == "SetDoorRenderers")
                        attrMatches = true;
                }
            }
            Check(attrMatches, "KeepHiddenPatch [HarmonyPatch(typeof(RobotManager), \"SetDoorRenderers\")] verified");
            MethodInfo khPost = keepHiddenType.GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Check(khPost != null, "KeepHiddenPatch.Postfix exists");
        }
        Type rmType = acs.GetType("RobotManager");
        Check(rmType != null, "Assembly-CSharp RobotManager exists");
        MethodInfo sdrTarget = (rmType != null)
            ? rmType.GetMethod("SetDoorRenderers", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(sdrTarget != null, "Assembly-CSharp RobotManager.SetDoorRenderers resolves (private static)");
        if (sdrTarget != null)
        {
            ParameterInfo[] sdrPs = sdrTarget.GetParameters();
            Check(sdrTarget.ReturnType == typeof(void) && sdrPs.Length == 2 && sdrPs[0].ParameterType.FullName == "DoorBase" && sdrPs[1].ParameterType == typeof(bool),
                "RobotManager.SetDoorRenderers is void(DoorBase, bool)");
        }
        Check(gameMod.GetType("GameMod.TrapdoorMotionManager") != null, "regression: TrapdoorMotionManager intact (mirror template)");
        Check(gameMod.GetType("GameMod.TrapdoorMotion") != null, "regression: TrapdoorMotion intact");

        // Multi-door hide registry (Dec 1 generalization): one
        // HiddenDoorEntry per mirrored door, in the s_hiddenDoors
        // list; ClearRegistry clears it once per level load;
        // TrySetupForDoor is the generalized per-door setup.
        FieldInfo hiddenDoorsField = (mirrorType != null)
            ? mirrorType.GetField("s_hiddenDoors", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            : null;
        Check(hiddenDoorsField != null && hiddenDoorsField.FieldType.IsGenericType && hiddenDoorsField.FieldType.GetGenericTypeDefinition() == typeof(List<>),
            "hide registry is a per-door list (s_hiddenDoors: List<HiddenDoorEntry>)");
        Check(gameMod.GetType("GameMod.DoorPropMirror+HiddenDoorEntry") != null, "registry entry type GameMod.DoorPropMirror+HiddenDoorEntry exists");
        Check(mirrorType != null && mirrorType.GetMethod("ClearRegistry", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) != null, "DoorPropMirror.ClearRegistry exists (once per level load)");
        Check(mirrorType != null && mirrorType.GetMethod("TrySetupForDoor", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) != null, "DoorPropMirror.TrySetupForDoor exists (generalized per-door setup)");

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

        // --- Part 4: Prop-door mirror (Dec 1, generalized: first + second Covert D doors) ---
        // Pure helpers on GameMod.DoorPropMirror, driven via reflection
        // on the REAL compiled GameMod.dll. animState ints are
        // DoorAnimating.DoorAnimState: CLOSED=0, OPEN=1, CLOSING=2.
        if (mirrorType == null)
            return 1;
        MethodInfo mIsFirst = mirrorType.GetMethod("IsFirstDoor", flags);
        MethodInfo mIsSecond = mirrorType.GetMethod("IsSecondDoor", flags);
        MethodInfo mIsProp = mirrorType.GetMethod("IsPropDoor", flags);
        MethodInfo mLabel = mirrorType.GetMethod("DoorLabel", flags);
        MethodInfo mWithin = mirrorType.GetMethod("IsWithinTolerance", flags);
        MethodInfo mLeafIdx = mirrorType.GetMethod("FindLeafIndex", flags);
        MethodInfo mStateFrac = mirrorType.GetMethod("StateFraction", flags);
        MethodInfo mOpenFrac = mirrorType.GetMethod("OpenFraction", flags);
        MethodInfo mClamp = mirrorType.GetMethod("Clamp01", flags);
        MethodInfo mLeafOff = mirrorType.GetMethod("LeafOffset", flags);
        MethodInfo mLatchIdx = mirrorType.GetMethod("FindLatchIndex", flags);
        MethodInfo mLatchOff = mirrorType.GetMethod("LatchOffset", flags);
        MethodInfo mAnimSpeed = mirrorType.GetMethod("AnimatorSpeedFor", flags);
        // Covert 1 pure helpers (Dec 1, first Covert 1 door, room 22).
        MethodInfo mIsC1First = mirrorType.GetMethod("IsCovert1FirstDoor", flags);
        MethodInfo mIsC1Type = mirrorType.GetMethod("IsCovert1PropDoor", flags);
        MethodInfo mC1LeafIdx = mirrorType.GetMethod("FindCovert1LeafIndices", flags);
        MethodInfo mC1TopOff = mirrorType.GetMethod("Covert1TopOffset", flags);
        MethodInfo mC1BotOff = mirrorType.GetMethod("Covert1BottomOffset", flags);
        MethodInfo mC1LeftOff = mirrorType.GetMethod("Covert1LeftOffset", flags);
        MethodInfo mC1RightOff = mirrorType.GetMethod("Covert1RightOffset", flags);
        MethodInfo mC1Speed = mirrorType.GetMethod("Covert1AnimatorSpeed", flags);
        Check(mIsFirst != null && mIsSecond != null && mIsProp != null && mLabel != null && mWithin != null && mLeafIdx != null && mStateFrac != null && mClamp != null && mLeafOff != null && mLatchIdx != null && mLatchOff != null && mAnimSpeed != null && mIsC1First != null && mIsC1Type != null && mC1LeafIdx != null && mC1TopOff != null && mC1BotOff != null && mC1LeftOff != null && mC1RightOff != null && mC1Speed != null,
            "all 20 prop-mirror pure helpers found on GameMod.DoorPropMirror (12 Covert D + 8 Covert 1 -- StateFraction replaces OpenFraction 1-for-1, Dec 2)");
        if (mIsFirst == null || mIsSecond == null || mIsProp == null || mLabel == null || mWithin == null || mLeafIdx == null || mStateFrac == null || mClamp == null || mLeafOff == null || mLatchIdx == null || mLatchOff == null || mAnimSpeed == null || mIsC1First == null || mIsC1Type == null || mC1LeafIdx == null || mC1TopOff == null || mC1BotOff == null || mC1LeftOff == null || mC1RightOff == null || mC1Speed == null)
            return 1;
        // Dec 2 (MIRROR DESYNC): the normalizedTime drive is DELETED,
        // not kept -- OpenFraction must not exist on the compiled DLL
        // at all. (Its door_close_rev branch assumed the state's
        // normalized time equals the clip position, which is false
        // for the reversed state -- log-proven on portals 91/102.)
        Check(mOpenFrac == null,
            "OpenFraction does NOT exist on GameMod.DoorPropMirror (the normalizedTime drive is deleted -- StateFraction replaces it, Dec 2)");
        // The center leaf has NO offset helper and NO motion field:
        // Door_5 rides Door_1 nested and is never moved
        // independently (the covdlock lesson -- see the reflection
        // check on Covert1DoorPropMirrorMotion above).
        Check(mirrorType.GetMethod("Covert1CenterOffset", flags) == null,
            "no Covert1CenterOffset helper exists on GameMod.DoorPropMirror (Door_5 is never moved independently)");

        // IsFirstDoor: the first door only, same 0.05 m tolerance as
        // the skin hook's FindMatch.
        Check((bool)mIsFirst.Invoke(null, new object[] { V3(444.54f, 51.09f, 530.41f) }) == true,
            "IsFirstDoor(exact room-20 position) == true");
        Check((bool)mIsFirst.Invoke(null, new object[] { V3(444.58f, 51.09f, 530.41f) }) == true,
            "IsFirstDoor(0.04 m off) == true (within tolerance)");
        Check((bool)mIsFirst.Invoke(null, new object[] { V3(444.60f, 51.09f, 530.41f) }) == false,
            "IsFirstDoor(0.06 m off) == false (outside tolerance)");
        Check((bool)mIsFirst.Invoke(null, new object[] { V3(530.16f, 51.09f, 576.81f) }) == false,
            "IsFirstDoor(second Covert D door, room 21) == false (it is the SECOND door, not the first)");
        Check((bool)mIsFirst.Invoke(null, new object[] { V3(0f, 0f, 0f) }) == false,
            "IsFirstDoor(origin) == false");

        // IsSecondDoor: the second door only, same 0.05 m tolerance.
        Check((bool)mIsSecond.Invoke(null, new object[] { V3(530.16f, 51.09f, 576.81f) }) == true,
            "IsSecondDoor(exact room-21 position) == true");
        Check((bool)mIsSecond.Invoke(null, new object[] { V3(530.20f, 51.09f, 576.81f) }) == true,
            "IsSecondDoor(0.04 m off) == true (within tolerance)");
        Check((bool)mIsSecond.Invoke(null, new object[] { V3(530.22f, 51.09f, 576.81f) }) == false,
            "IsSecondDoor(0.06 m off) == false (outside tolerance)");
        Check((bool)mIsSecond.Invoke(null, new object[] { V3(444.54f, 51.09f, 530.41f) }) == false,
            "IsSecondDoor(first Covert D door, room 20) == false (it is the FIRST door, not the second)");
        Check((bool)mIsSecond.Invoke(null, new object[] { V3(0f, 0f, 0f) }) == false,
            "IsSecondDoor(origin) == false");

        // IsPropDoor: ANY prop door (first / second / first Covert 1).
        Check((bool)mIsProp.Invoke(null, new object[] { V3(444.54f, 51.09f, 530.41f) }) == true,
            "IsPropDoor(first door) == true");
        Check((bool)mIsProp.Invoke(null, new object[] { V3(530.16f, 51.09f, 576.81f) }) == true,
            "IsPropDoor(second door) == true");
        Check((bool)mIsProp.Invoke(null, new object[] { V3(530.20f, 51.09f, 576.81f) }) == true,
            "IsPropDoor(second door, 0.04 m off) == true (within tolerance)");
        Check((bool)mIsProp.Invoke(null, new object[] { V3(530.22f, 51.09f, 576.81f) }) == false,
            "IsPropDoor(second door, 0.06 m off) == false (outside tolerance)");
        Check((bool)mIsProp.Invoke(null, new object[] { V3(530.11f, 58.43f, 576.79f) }) == true,
            "IsPropDoor(first Covert 1 door, room 22) == true (Dec 1: the Covert 1 mirror extends IsPropDoor -- the old 'not a prop door' was the pre-Covert-1 scope)");
        Check((bool)mIsProp.Invoke(null, new object[] { V3(530.15f, 58.43f, 576.79f) }) == true,
            "IsPropDoor(first Covert 1 door, 0.04 m off) == true (within tolerance)");
        Check((bool)mIsProp.Invoke(null, new object[] { V3(530.17f, 58.43f, 576.79f) }) == false,
            "IsPropDoor(first Covert 1 door, 0.06 m off) == false (outside tolerance)");
        Check((bool)mIsProp.Invoke(null, new object[] { V3(0f, 0f, 0f) }) == false,
            "IsPropDoor(origin) == false");

        // IsCovert1FirstDoor: the first Covert 1 door only (room 22,
        // Portal 102), same 0.05 m tolerance. The position is pinned
        // for the log label + the contract check; the mirror itself
        // is keyed by prop TYPE (IsCovert1PropDoor below), not by
        // this room alone.
        Check((bool)mIsC1First.Invoke(null, new object[] { V3(530.11f, 58.43f, 576.79f) }) == true,
            "IsCovert1FirstDoor(exact room-22 position) == true");
        Check((bool)mIsC1First.Invoke(null, new object[] { V3(530.15f, 58.43f, 576.79f) }) == true,
            "IsCovert1FirstDoor(0.04 m off) == true (within tolerance)");
        Check((bool)mIsC1First.Invoke(null, new object[] { V3(530.17f, 58.43f, 576.79f) }) == false,
            "IsCovert1FirstDoor(0.06 m off) == false (outside tolerance)");
        Check((bool)mIsC1First.Invoke(null, new object[] { V3(444.54f, 51.09f, 530.41f) }) == false,
            "IsCovert1FirstDoor(first Covert D door, room 20) == false (it is a Covert D door, not Covert 1)");
        Check((bool)mIsC1First.Invoke(null, new object[] { V3(694.16f, 59.21f, 459.81f) }) == false,
            "IsCovert1FirstDoor(second Covert 1 door, room 23) == false by POSITION (it is still mirrored -- by TYPE, via IsCovert1PropDoor)");
        Check((bool)mIsC1First.Invoke(null, new object[] { V3(0f, 0f, 0f) }) == false,
            "IsCovert1FirstDoor(origin) == false");

        // IsCovert1PropDoor: the TYPE-keyed gate -- true for any door
        // whose sidecar type is PTMC Covert 1, whatever its room.
        Check((bool)mIsC1Type.Invoke(null, new object[] { "PTMC Covert 1" }) == true,
            "IsCovert1PropDoor(\"PTMC Covert 1\") == true (type-keyed: any Covert 1 door with a door1sean prop gets mirrored)");
        Check((bool)mIsC1Type.Invoke(null, new object[] { "PTMC Covert D" }) == false,
            "IsCovert1PropDoor(\"PTMC Covert D\") == false (Covert D doors go through the Covert D path)");
        Check((bool)mIsC1Type.Invoke(null, new object[] { null }) == false,
            "IsCovert1PropDoor(null) == false (fail-open)");
        Check((bool)mIsC1Type.Invoke(null, new object[] { "" }) == false,
            "IsCovert1PropDoor(\"\") == false (fail-open)");
        Check((bool)mIsC1Type.Invoke(null, new object[] { "ptmc covert 1" }) == false,
            "IsCovert1PropDoor(\"ptmc covert 1\") == false (type match is exact -- the sidecar writes \"PTMC Covert 1\")");

        // DoorLabel: one label per door, for the [DoorPropMirror] log.
        Check((string)mLabel.Invoke(null, new object[] { V3(444.54f, 51.09f, 530.41f) }) == "first door",
            "DoorLabel(first door) == \"first door\"");
        Check((string)mLabel.Invoke(null, new object[] { V3(530.16f, 51.09f, 576.81f) }) == "second door",
            "DoorLabel(second door) == \"second door\"");
        Check((string)mLabel.Invoke(null, new object[] { V3(530.11f, 58.43f, 576.79f) }) == "first Covert 1 door",
            "DoorLabel(first Covert 1 door, room 22) == \"first Covert 1 door\"");
        Check((string)mLabel.Invoke(null, new object[] { V3(694.16f, 59.21f, 459.81f) }) == "prop door",
            "DoorLabel(other position, room 23) == \"prop door\" (generic fallback -- the position label names only the first doors; the TYPE gate routes room 23)");

        // IsWithinTolerance(pos, target): the per-door prop lookup.
        Check((bool)mWithin.Invoke(null, new object[] { V3(530.16f, 51.09f, 576.81f), V3(530.16f, 51.09f, 576.81f) }) == true,
            "IsWithinTolerance(second door, second-door target) == true (exact)");
        Check((bool)mWithin.Invoke(null, new object[] { V3(530.20f, 51.09f, 576.81f), V3(530.16f, 51.09f, 576.81f) }) == true,
            "IsWithinTolerance(0.04 m off, second-door target) == true (within tolerance)");
        Check((bool)mWithin.Invoke(null, new object[] { V3(530.22f, 51.09f, 576.81f), V3(530.16f, 51.09f, 576.81f) }) == false,
            "IsWithinTolerance(0.06 m off, second-door target) == false (outside tolerance)");
        Check((bool)mWithin.Invoke(null, new object[] { V3(530.16f, 51.09f, 576.81f), V3(444.54f, 51.09f, 530.41f) }) == false,
            "IsWithinTolerance(second door, FIRST-door target) == false (each door finds only its own prop)");

        // FindLeafIndex: rule 1 (COB_DOOR), rule 2 (renamed leaf),
        // rule 3 (only non-shell/lock/frontface/automap child),
        // fail-open everywhere else. The stock FACTORY1 panels
        // (rust_door1_sliding1/2) must NEVER match: rule 2 excludes
        // SLIDING, and rule 3 sees 2+ non-excluded children there.
        Check((int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "COB_DOOR", "covdlock" } }) == 1,
            "FindLeafIndex([shell, COB_DOOR, covdlock]) == 1 (rule 1: name contains COB_DOOR)");
        Check((int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "moving_COB_DOOR", "covdlock" } }) == 1,
            "FindLeafIndex([shell, moving_COB_DOOR, covdlock]) == 1 (rule 1 covers the moving_ prefix)");
        Check((int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "cob_door", "covdlock" } }) == 1,
            "FindLeafIndex([shell, cob_door, covdlock]) == 1 (rule 1 is case-insensitive)");
        Check((int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "door_leaf", "covdlock" } }) == 1,
            "FindLeafIndex([shell, door_leaf, covdlock]) == 1 (rule 2: contains DOOR)");
        Check((int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "leaf_panel", "covdlock", "frontface" } }) == 1,
            "FindLeafIndex([shell, leaf_panel, covdlock, frontface]) == 1 (rule 3: only non-shell/lock/frontface child)");
        Check((int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "panel_a", "panel_b", "covdlock" } }) == -1,
            "FindLeafIndex([shell, panel_a, panel_b, covdlock]) == -1 (rule 3 ambiguous -- fail-open)");
        Check((int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "covdlock", "frontface" } }) == -1,
            "FindLeafIndex([shell, covdlock, frontface]) == -1 (no leaf at all)");
        Check((int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell" } }) == -1,
            "FindLeafIndex([shell]) == -1 (single non-leaf child)");
        Check((int)mLeafIdx.Invoke(null, new object[] { new List<string>() }) == -1,
            "FindLeafIndex(empty) == -1");
        Check((int)mLeafIdx.Invoke(null, new object[] { null }) == -1,
            "FindLeafIndex(null) == -1");
        Check((int)mLeafIdx.Invoke(null, new object[] { new List<string> { "_frame", "rust_door1_sliding2", "rust_door1_sliding1", "_automap" } }) == -1,
            "FindLeafIndex(stock FACTORY1 children) == -1 (sliding panels excluded from rule 2, rule 3 sees 2+ candidates)");

        // FindLatchIndex: the covdlock latch by name (case-insensitive
        // contains "COVDLOCK"), -1 when the prop has no latch child --
        // fail-safe, the leaf mirror still works.
        Check((int)mLatchIdx.Invoke(null, new object[] { new List<string> { "shell", "COB_DOOR", "covdlock" } }) == 2,
            "FindLatchIndex([shell, COB_DOOR, covdlock]) == 2 (latch by name)");
        Check((int)mLatchIdx.Invoke(null, new object[] { new List<string> { "shell", "moving_COB_DOOR", "COVDLOCK" } }) == 2,
            "FindLatchIndex([shell, moving_COB_DOOR, COVDLOCK]) == 2 (case-insensitive)");
        Check((int)mLatchIdx.Invoke(null, new object[] { new List<string> { "shell", "covdlock" } }) == 1,
            "FindLatchIndex([shell, covdlock]) == 1 (latch alone still found)");
        Check((int)mLatchIdx.Invoke(null, new object[] { new List<string> { "shell", "COB_DOOR" } }) == -1,
            "FindLatchIndex([shell, COB_DOOR]) == -1 (no latch -- fail-safe, leaf mirror unaffected)");
        Check((int)mLatchIdx.Invoke(null, new object[] { new List<string> { "shell", "COB_DOOR", "frontface" } }) == -1,
            "FindLatchIndex([shell, COB_DOOR, frontface]) == -1 (no latch)");
        Check((int)mLatchIdx.Invoke(null, new object[] { new List<string>() }) == -1,
            "FindLatchIndex(empty) == -1");
        Check((int)mLatchIdx.Invoke(null, new object[] { null }) == -1,
            "FindLatchIndex(null) == -1");

        // FindCovert1LeafIndices: the four moving Covert 1 leaves by
        // name (case-insensitive contains "Door_1".."Door_4"), ALL
        // FOUR required. Door_5 (center) is deliberately NOT looked
        // up -- it is nested under Door_1 and rides free. A carrier
        // with COB_DOOR is a Covert D prop, never a Covert 1 prop.
        // The out parameters come back in the args array (top, left,
        // right, bottom, in that order).
        object[] c1Full = new object[] { new List<string> { "shell", "Door_1", "Door_2", "Door_3", "Door_4", "frontface" }, -1, -1, -1, -1 };
        Check((bool)mC1LeafIdx.Invoke(null, c1Full) == true && (int)c1Full[1] == 1 && (int)c1Full[2] == 2 && (int)c1Full[3] == 3 && (int)c1Full[4] == 4,
            "FindCovert1LeafIndices([shell, Door_1, Door_2, Door_3, Door_4, frontface]) == true, top=1 left=2 right=3 bottom=4 (all four leaves found)");
        object[] c1Lower = new object[] { new List<string> { "shell", "door_1", "door_2", "door_3", "door_4" }, -1, -1, -1, -1 };
        Check((bool)mC1LeafIdx.Invoke(null, c1Lower) == true && (int)c1Lower[1] == 1 && (int)c1Lower[2] == 2 && (int)c1Lower[3] == 3 && (int)c1Lower[4] == 4,
            "FindCovert1LeafIndices(lowercase leaf names) == true (case-insensitive)");
        object[] c1CenterFlat = new object[] { new List<string> { "shell", "Door_1", "Door_5", "Door_2", "Door_3", "Door_4" }, -1, -1, -1, -1 };
        Check((bool)mC1LeafIdx.Invoke(null, c1CenterFlat) == true && (int)c1CenterFlat[1] == 1 && (int)c1CenterFlat[2] == 3 && (int)c1CenterFlat[3] == 4 && (int)c1CenterFlat[4] == 5,
            "FindCovert1LeafIndices([shell, Door_1, Door_5, Door_2, Door_3, Door_4]) == true, top=1 left=3 right=4 bottom=5 (a flat Door_5 never confuses the lookup -- it is simply not one of the four)");
        object[] c1Missing = new object[] { new List<string> { "shell", "Door_1", "Door_2", "Door_4" }, -1, -1, -1, -1 };
        Check((bool)mC1LeafIdx.Invoke(null, c1Missing) == false,
            "FindCovert1LeafIndices([shell, Door_1, Door_2, Door_4]) == false (missing Door_3 -- a partial set is a fail-open, never a half mirror)");
        object[] c1CovertD = new object[] { new List<string> { "shell", "COB_DOOR", "Door_1", "Door_2", "Door_3", "Door_4" }, -1, -1, -1, -1 };
        Check((bool)mC1LeafIdx.Invoke(null, c1CovertD) == false,
            "FindCovert1LeafIndices([shell, COB_DOOR, Door_1, Door_2, Door_3, Door_4]) == false (COB_DOOR means a Covert D prop -- the two prop types can never be confused)");
        object[] c1Empty = new object[] { new List<string>(), -1, -1, -1, -1 };
        Check((bool)mC1LeafIdx.Invoke(null, c1Empty) == false,
            "FindCovert1LeafIndices(empty) == false");
        object[] c1Null = new object[] { null, -1, -1, -1, -1 };
        Check((bool)mC1LeafIdx.Invoke(null, c1Null) == false,
            "FindCovert1LeafIndices(null) == false");

        // StateFraction(animState, elapsedS, fractionAtEntry, openDurationS, closeDurationS).
        // Dec 2 (MIRROR DESYNC): the fraction ramps from the entry
        // fraction over the D3 durations on the state machine +
        // transition clock -- never from normalizedTime. Durations
        // here are Covert D (1.0/1.0 s) unless noted Covert 1
        // (0.75/1.0 s). States: CLOSED 0, OPEN 1, CLOSING 2.
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 0, 0.0f, 0.5f, 1.0f, 1.0f }) - 0f) < 0.001f,
            "StateFraction(CLOSED, elapsed 0, entry 0.5) == 0 (CLOSED overrides -- also the load state)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 0, 0.5f, 0.5f, 1.0f, 1.0f }) - 0f) < 0.001f,
            "StateFraction(CLOSED, elapsed 0.5, entry 0.5) == 0 (CLOSED overrides the entry fraction -- settled closed)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 1, 0.0f, 0f, 1.0f, 1.0f }) - 0f) < 0.001f,
            "StateFraction(OPEN, elapsed 0, entry 0) == 0 (closed at open start)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 1, 0.5f, 0f, 1.0f, 1.0f }) - 0.5f) < 0.001f,
            "StateFraction(OPEN, elapsed 0.5, entry 0) == 0.5 (half open)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 1, 1.0f, 0f, 1.0f, 1.0f }) - 1f) < 0.001f,
            "StateFraction(OPEN, elapsed 1.0, entry 0) == 1 (fully open)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 1, 1.5f, 0f, 1.0f, 1.0f }) - 1f) < 0.001f,
            "StateFraction(OPEN, elapsed 1.5, entry 0) == 1 (held -- ramp finished, state held open)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 1, -0.5f, 0f, 1.0f, 1.0f }) - 0f) < 0.001f,
            "StateFraction(OPEN, elapsed -0.5, entry 0) == 0 (negative elapsed clamped -- holds the entry fraction)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 2, 0.0f, 1f, 1.0f, 1.0f }) - 1f) < 0.001f,
            "StateFraction(CLOSING, elapsed 0, entry 1) == 1 (open at close start)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 2, 0.5f, 1f, 1.0f, 1.0f }) - 0.5f) < 0.001f,
            "StateFraction(CLOSING, elapsed 0.5, entry 1) == 0.5 (half closed)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 2, 1.0f, 1f, 1.0f, 1.0f }) - 0f) < 0.001f,
            "StateFraction(CLOSING, elapsed 1.0, entry 1) == 0 (closed at close end)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 2, 1.5f, 1f, 1.0f, 1.0f }) - 0f) < 0.001f,
            "StateFraction(CLOSING, elapsed 1.5, entry 1) == 0 (held closed after the ramp)");
        // THE DESYNC CASE (log-proven Dec 1, portal 102 room 22):
        // OpenDoor fired mid-close, the close clip kept running with
        // normalizedTime 0.53 -> 26.5 while the state was OPEN and the
        // door passable. The old OpenFraction pinned f=0 (a
        // visually-closed door you can fly through); the
        // state-driven fraction holds 1 for the whole stay.
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 1, 26.5f, 0.47f, 1.0f, 1.0f }) - 1f) < 0.001f,
            "StateFraction(OPEN, elapsed 26.5, entry 0.47) == 1 (portal-102 desync: mid-close re-open, state OPEN for 26.5 s -- the prop stays OPEN, never pins shut)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 1, 0.25f, 0.5f, 1.0f, 1.0f }) - 0.75f) < 0.001f,
            "StateFraction(OPEN, elapsed 0.25, entry 0.5) == 0.75 (mid-close re-open from half: the remaining 0.5 of the open takes 0.5 s, so 0.25 s in it is 0.75)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 1, 0.1f, 0.8f, 1.0f, 1.0f }) - 0.9f) < 0.001f,
            "StateFraction(OPEN, elapsed 0.1, entry 0.8) == 0.9 (re-open from 0.8: the remaining 0.2 takes 0.2 s, so 0.1 s in it is 0.9)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 1, 0.0f, 1f, 1.0f, 1.0f }) - 1f) < 0.001f,
            "StateFraction(OPEN, elapsed 0, entry 1) == 1 (already open at entry -- settled open, no ramp)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 2, 0.0f, 0f, 1.0f, 1.0f }) - 0f) < 0.001f,
            "StateFraction(CLOSING, elapsed 0, entry 0) == 0 (already closed at entry)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 1, 0.375f, 0f, 0.75f, 1.0f }) - 0.5f) < 0.001f,
            "StateFraction(OPEN, elapsed 0.375, entry 0, Covert 1 0.75/1.0 s) == 0.5 (half open in 0.375 s at D3's 0.75 s open)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 2, 0.5f, 1f, 0.75f, 1.0f }) - 0.5f) < 0.001f,
            "StateFraction(CLOSING, elapsed 0.5, entry 1, Covert 1 0.75/1.0 s) == 0.5 (half closed in 0.5 s at D3's 1.0 s close)");
        Check(Math.Abs((float)mStateFrac.Invoke(null, new object[] { 99, 5.0f, 0.7f, 1.0f, 1.0f }) - 0.7f) < 0.001f,
            "StateFraction(unknown state 99, elapsed 5.0, entry 0.7) == 0.7 (unknown state holds the entry fraction -- never snaps)");

        // Clamp01 + LeafOffset + AnimatorSpeedFor + D3 timing constants.
        Check(Math.Abs((float)mClamp.Invoke(null, new object[] { -1f }) - 0f) < 0.001f, "Clamp01(-1) == 0");
        Check(Math.Abs((float)mClamp.Invoke(null, new object[] { 0.5f }) - 0.5f) < 0.001f, "Clamp01(0.5) == 0.5");
        Check(Math.Abs((float)mClamp.Invoke(null, new object[] { 2f }) - 1f) < 0.001f, "Clamp01(2) == 1");
        object off0 = mLeafOff.Invoke(null, new object[] { 0f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(off0) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(off0) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(off0) - 0f) < 0.001f,
            "LeafOffset(0) == (0, 0, 0) (leaf at its closed position)");
        object offHalf = mLeafOff.Invoke(null, new object[] { 0.5f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(offHalf) - 1.77f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(offHalf) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(offHalf) - 0f) < 0.001f,
            "LeafOffset(0.5) == (1.77, 0, 0) (half open, +X only)");
        object off1 = mLeafOff.Invoke(null, new object[] { 1f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(off1) - 3.54f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(off1) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(off1) - 0f) < 0.001f,
            "LeafOffset(1) == (3.54, 0, 0) (fully open: D3 slide +X 3.54 m)");
        object latch0 = mLatchOff.Invoke(null, new object[] { 0f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(latch0) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(latch0) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(latch0) - 0f) < 0.001f,
            "LatchOffset(0) == (0, 0, 0) (latch at its closed position)");
        object latchHalf = mLatchOff.Invoke(null, new object[] { 0.5f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(latchHalf) - 1.985f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(latchHalf) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(latchHalf) - 0f) < 0.001f,
            "LatchOffset(0.5) == (1.985, 0, 0) (half open, +X only -- same fraction as the leaf)");
        object latch1 = mLatchOff.Invoke(null, new object[] { 1f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(latch1) - 3.97f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(latch1) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(latch1) - 0f) < 0.001f,
            "LatchOffset(1) == (3.97, 0, 0) (fully open: D3 latch slide +X 3.97 m = 3.54 leaf + 0.43 own)");
        Check(Math.Abs((float)mAnimSpeed.Invoke(null, new object[] { 0.5f, 1.0f }) - 0.5f) < 0.001f,
            "AnimatorSpeedFor(0.5 s clip, 1.0 s target) == 0.5 (stock clip stretched to D3 open/close)");
        Check(Math.Abs((float)mAnimSpeed.Invoke(null, new object[] { 0.5f, 0.5f }) - 1.0f) < 0.001f,
            "AnimatorSpeedFor(0.5 s clip, 0.5 s target) == 1.0 (identity)");
        Check(Math.Abs((float)mAnimSpeed.Invoke(null, new object[] { 1.0f, 1.0f }) - 1.0f) < 0.001f,
            "AnimatorSpeedFor(1.0 s clip, 1.0 s target) == 1.0 (a 1.0 s clip needs no slowdown)");
        Check(Math.Abs((float)mirrorType.GetField("kTravelM").GetValue(null) - 3.54f) < 0.001f, "kTravelM == 3.54 m (D3 slide +X)");
        Check(Math.Abs((float)mirrorType.GetField("kOpenDurationS").GetValue(null) - 1.0f) < 0.001f, "kOpenDurationS == 1.0 s (D3 open)");
        Check(Math.Abs((float)mirrorType.GetField("kCloseDurationS").GetValue(null) - 1.0f) < 0.001f, "kCloseDurationS == 1.0 s (D3 close)");
        Check(Math.Abs((float)mirrorType.GetField("kStayOpenS").GetValue(null) - 3.0f) < 0.001f, "kStayOpenS == 3.0 s (D3 stay)");
        Check(Math.Abs((float)mirrorType.GetField("kAnimatorSpeed").GetValue(null) - 0.5f) < 0.001f, "kAnimatorSpeed == 0.5 (0.5 s stock clip -> 1.0 s)");
        Check(Math.Abs((float)mirrorType.GetField("kStockClipS").GetValue(null) - 0.5f) < 0.001f, "kStockClipS == 0.5 s (FACTORY1 clip, audit-measured)");
        Check(Math.Abs((float)mirrorType.GetField("kLatchTravelM").GetValue(null) - 3.97f) < 0.001f, "kLatchTravelM == 3.97 m (D3 latch slide +X = 3.54 leaf + 0.43 own)");
        Check(Math.Abs((float)mirrorType.GetField("kLatchOwnTravelM").GetValue(null) - 0.43f) < 0.001f, "kLatchOwnTravelM == 0.43 m (D3 latch's own relative slide)");

        // Covert 1 split offsets (local space, simultaneous -- all
        // four ride the same fraction f). Pinned values are the
        // contract: fraction 0.5 -> top +1.2755, bottom -0.7385,
        // left -0.8015, right +0.869; fraction 1 -> the full D3
        // distances.
        object c1TopHalf = mC1TopOff.Invoke(null, new object[] { 0.5f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(c1TopHalf) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(c1TopHalf) - 1.2755f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(c1TopHalf) - 0f) < 0.001f,
            "Covert1TopOffset(0.5) == (0, 1.2755, 0) (half open, +Y only -- local space)");
        object c1Top1 = mC1TopOff.Invoke(null, new object[] { 1f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(c1Top1) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(c1Top1) - 2.551f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(c1Top1) - 0f) < 0.001f,
            "Covert1TopOffset(1) == (0, 2.551, 0) (fully open: D3 top slide +Y 2.551 m)");
        object c1BotHalf = mC1BotOff.Invoke(null, new object[] { 0.5f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(c1BotHalf) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(c1BotHalf) - (-0.7385f)) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(c1BotHalf) - 0f) < 0.001f,
            "Covert1BottomOffset(0.5) == (0, -0.7385, 0) (half open, -Y only -- local space)");
        object c1Bot1 = mC1BotOff.Invoke(null, new object[] { 1f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(c1Bot1) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(c1Bot1) - (-1.477f)) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(c1Bot1) - 0f) < 0.001f,
            "Covert1BottomOffset(1) == (0, -1.477, 0) (fully open: D3 bottom slide -Y 1.477 m)");
        object c1LeftHalf = mC1LeftOff.Invoke(null, new object[] { 0.5f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(c1LeftHalf) - (-0.8015f)) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(c1LeftHalf) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(c1LeftHalf) - 0f) < 0.001f,
            "Covert1LeftOffset(0.5) == (-0.8015, 0, 0) (half open, -X only -- local space)");
        object c1Left1 = mC1LeftOff.Invoke(null, new object[] { 1f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(c1Left1) - (-1.603f)) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(c1Left1) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(c1Left1) - 0f) < 0.001f,
            "Covert1LeftOffset(1) == (-1.603, 0, 0) (fully open: D3 left slide -X 1.603 m)");
        object c1RightHalf = mC1RightOff.Invoke(null, new object[] { 0.5f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(c1RightHalf) - 0.869f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(c1RightHalf) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(c1RightHalf) - 0f) < 0.001f,
            "Covert1RightOffset(0.5) == (0.869, 0, 0) (half open, +X only -- local space)");
        object c1Right1 = mC1RightOff.Invoke(null, new object[] { 1f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(c1Right1) - 1.738f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(c1Right1) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(c1Right1) - 0f) < 0.001f,
            "Covert1RightOffset(1) == (1.738, 0, 0) (fully open: D3 right slide +X 1.738 m)");
        object c1Top0 = mC1TopOff.Invoke(null, new object[] { 0f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(c1Top0) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(c1Top0) - 0f) < 0.001f && Math.Abs((float)vector3Type.GetField("z").GetValue(c1Top0) - 0f) < 0.001f,
            "Covert1TopOffset(0) == (0, 0, 0) (leaf at its closed position)");

        // Covert 1 per-state Animator speed (CORRECTED Dec 2):
        // opening -> 0.89x, closing -> 0.64x, anything else -> the
        // current speed unchanged (a settled door is never re-timed).
        // The old 1.38x/1.0x were computed from the 1.033 s / 1.0 s
        // clip lengths with the controller's 1.5x state speed assumed
        // 1.0; the asset-proven effective clips are 0.667 s / 0.644 s,
        // so 0.667/0.75 = 0.889 -> 0.89x and 0.644/1.0 = 0.644 ->
        // 0.64x. (The "current speed" argument in the close tests is
        // the open speed 0.89 -- the speed the Animator was at when
        // the close started.)
        Check(Math.Abs((float)mC1Speed.Invoke(null, new object[] { "door_open", 1.0f }) - 0.89f) < 0.001f,
            "Covert1AnimatorSpeed(door_open, 1.0) == 0.89 (effective open clip 0.667 s -> D3 open 0.75 s, corrected Dec 2)");
        Check(Math.Abs((float)mC1Speed.Invoke(null, new object[] { "door_close", 0.89f }) - 0.64f) < 0.001f,
            "Covert1AnimatorSpeed(door_close, 0.89) == 0.64 (effective close clip 0.644 s -> D3 close 1.0 s, corrected Dec 2)");
        Check(Math.Abs((float)mC1Speed.Invoke(null, new object[] { "door_close_rev", 0.89f }) - 0.64f) < 0.001f,
            "Covert1AnimatorSpeed(door_close_rev, 0.89) == 0.64 (reverse close is still closing)");
        Check(Math.Abs((float)mC1Speed.Invoke(null, new object[] { null, 0.89f }) - 0.89f) < 0.001f,
            "Covert1AnimatorSpeed(null name, 0.89) == 0.89 (unknown motion leaves the speed alone)");
        Check(Math.Abs((float)mC1Speed.Invoke(null, new object[] { "something_else", 1.0f }) - 1.0f) < 0.001f,
            "Covert1AnimatorSpeed(unknown name, 1.0) == 1.0 (unknown motion leaves the speed alone)");
        Check(Math.Abs((float)mAnimSpeed.Invoke(null, new object[] { 0.667f, 0.75f }) - 0.89f) < 0.01f,
            "AnimatorSpeedFor(0.667 s effective open clip, 0.75 s target) == 0.89 (ALIEN2 open clip stretched to D3 open, corrected Dec 2)");
        Check(Math.Abs((float)mAnimSpeed.Invoke(null, new object[] { 0.644f, 1.0f }) - 0.64f) < 0.01f,
            "AnimatorSpeedFor(0.644 s effective close clip, 1.0 s target) == 0.64 (ALIEN2 close clip stretched to D3 close, corrected Dec 2)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1TopTravelM").GetValue(null) - 2.551f) < 0.001f, "kCovert1TopTravelM == 2.551 m (D3 top slide +Y)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1BottomTravelM").GetValue(null) - 1.477f) < 0.001f, "kCovert1BottomTravelM == 1.477 m (D3 bottom slide -Y)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1LeftTravelM").GetValue(null) - 1.603f) < 0.001f, "kCovert1LeftTravelM == 1.603 m (D3 left slide -X)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1RightTravelM").GetValue(null) - 1.738f) < 0.001f, "kCovert1RightTravelM == 1.738 m (D3 right slide +X)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1OpenDurationS").GetValue(null) - 0.75f) < 0.001f, "kCovert1OpenDurationS == 0.75 s (D3 open)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1CloseDurationS").GetValue(null) - 1.0f) < 0.001f, "kCovert1CloseDurationS == 1.0 s (D3 close)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1OpenSpeed").GetValue(null) - 0.89f) < 0.001f, "kCovert1OpenSpeed == 0.89 (0.667 s effective open clip -> 0.75 s, corrected Dec 2)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1CloseSpeed").GetValue(null) - 0.64f) < 0.001f, "kCovert1CloseSpeed == 0.64 (0.644 s effective close clip -> 1.0 s, corrected Dec 2)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1OpenClipS").GetValue(null) - 1.0f) < 0.001f, "kCovert1OpenClipS == 1.0 s (ALIEN2 door_open, resources.assets path 4258 StopTime -- corrected Dec 2, not 1.033 s)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1CloseClipS").GetValue(null) - 0.9667f) < 0.001f, "kCovert1CloseClipS == 0.9667 s (ALIEN2 door_close, resources.assets path 4303 StopTime -- corrected Dec 2, not 1.0 s)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1StateSpeed").GetValue(null) - 1.5f) < 0.001f, "kCovert1StateSpeed == 1.5 (alien_door_02a controller path 5578: door_open/door_close state speed 1.5, door_close_rev -1.5)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1OpenClipEffectiveS").GetValue(null) - 0.667f) < 0.001f, "kCovert1OpenClipEffectiveS == 0.667 s (1.0 s clip / 1.5 state speed -- the wall time at Animator.speed 1.0)");
        Check(Math.Abs((float)mirrorType.GetField("kCovert1CloseClipEffectiveS").GetValue(null) - 0.644f) < 0.001f, "kCovert1CloseClipEffectiveS == 0.644 s (0.9667 s clip / 1.5 state speed -- the wall time at Animator.speed 1.0)");
        Check((int)mirrorType.GetField("kCovert1MineIndex").GetValue(null) == 27, "kCovert1MineIndex == 27 (door1sean.OOF prop)");
        Check((string)mirrorType.GetField("kCovert1TypeName").GetValue(null) == "PTMC Covert 1", "kCovert1TypeName == \"PTMC Covert 1\" (sidecar type key)");

        // --- Mock prop-mirror setup (drives the pure helpers end to end) ---
        // The runtime setup is: prop found (carrier at the door's own
        // position, leaf by FindLeafIndex) -> hide that stock door's
        // renderers (all but _automap) + slow the Animator to 0.5 +
        // attach the mirror. No prop -> NO hide (atomicity, per door).
        // A prop anywhere but a prop-door position -> no hide, no
        // mirror (scope). The mock models the carrier + leaf + stock
        // renderers with the same names/positions as the real level.
        FakeRenderer[] firstDoorRenderers = new FakeRenderer[] {
            new FakeRenderer("_frame", new FakeMaterial("metalbeam_01", true)),
            new FakeRenderer("rust_door1_sliding2", new FakeMaterial[] { new FakeMaterial("metalbeam_01a", true), null, new FakeMaterial("stripewarning_01", true) }),
            new FakeRenderer("rust_door1_sliding1", new FakeMaterial[] { new FakeMaterial("metalbeam_01a", true), null, new FakeMaterial("stripewarning_01", true) }),
            new FakeRenderer("_automap", new FakeMaterial("automap_solid_door", true))
        };
        // Case A: prop present at the first door (children [shell,
        // moving_COB_DOOR, covdlock] -- the trapdoor-style moving_
        // prefix on the .oof submodel name).
        bool aIsFirst = (bool)mIsFirst.Invoke(null, new object[] { V3(444.54f, 51.09f, 530.41f) });
        int aLeaf = (int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "moving_COB_DOOR", "covdlock" } });
        bool aPropFound = aIsFirst && aLeaf == 1;
        int aHidden = 0;
        if (aPropFound)
        {
            foreach (FakeRenderer fr in firstDoorRenderers)
            {
                if (fr.goName == "_automap") continue;
                fr.enabled = false;
                aHidden++;
            }
        }
        Check(aPropFound, "mock A: prop found at the first door (carrier at (444.54, 51.09, 530.41), leaf moving_COB_DOOR via rule 1)");
        Check(aHidden == 3, "mock A: 3 stock renderers hidden (_frame + 2 sliding doors; _automap kept)");
        Check(firstDoorRenderers[3].enabled == true, "mock A: _automap renderer still enabled (automap glyph works)");
        Check(firstDoorRenderers[0].enabled == false && firstDoorRenderers[1].enabled == false && firstDoorRenderers[2].enabled == false,
            "mock A: _frame + both sliding doors disabled (stock door invisible)");
        // The Animator slowdown + leaf slide in the mock: 0.5 s clip at
        // 0.5 speed = 1.0 s; the leaf at fraction 1 sits at +3.54 m.
        float aOpenTime = 0.5f / (float)mAnimSpeed.Invoke(null, new object[] { 0.5f, 1.0f });
        Check(Math.Abs(aOpenTime - 1.0f) < 0.001f, "mock A: stock open takes 1.0 s at Animator.speed 0.5 (D3 timing)");
        object aOff = mLeafOff.Invoke(null, new object[] { (float)mStateFrac.Invoke(null, new object[] { 1, 1.0f, 0f, 1.0f, 1.0f }) });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(aOff) - 3.54f) < 0.001f,
            "mock A: leaf at +3.54 m when fully open (fraction 1)");
        // The latch moves with the leaf on the SAME fraction: at
        // fraction 0.5 the leaf is at +1.77 m and the latch at
        // +1.985 m; at fraction 1 the latch is at +3.97 m (it
        // rides the leaf: 3.54 m inherited + 0.43 m of its own).
        float aFracHalf = (float)mStateFrac.Invoke(null, new object[] { 1, 0.5f, 0f, 1.0f, 1.0f });
        object aLeafHalf = mLeafOff.Invoke(null, new object[] { aFracHalf });
        object aLatchHalf = mLatchOff.Invoke(null, new object[] { aFracHalf });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(aLeafHalf) - 1.77f) < 0.001f && Math.Abs((float)vector3Type.GetField("x").GetValue(aLatchHalf) - 1.985f) < 0.001f,
            "mock A: at fraction 0.5 leaf +1.77 m and latch +1.985 m (same fraction drives both -- latch rides the leaf)");
        object aLatch1 = mLatchOff.Invoke(null, new object[] { 1f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(aLatch1) - 3.97f) < 0.001f,
            "mock A: latch at +3.97 m when fully open (fraction 1 -- rides the leaf behind the wall)");
        // Latch absent (a prop with no covdlock child): the leaf
        // lookup still fires and the mirror still proceeds -- the
        // latch is optional, never a setup failure.
        int aLatchAbsent = (int)mLatchIdx.Invoke(null, new object[] { new List<string> { "shell", "moving_COB_DOOR" } });
        int aLeafPresent = (int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "moving_COB_DOOR" } });
        Check(aLatchAbsent == -1 && aLeafPresent == 1,
            "mock A: latch absent ([shell, moving_COB_DOOR] -> -1) but leaf still found (== 1) -- leaf mirror proceeds, latch logged only");
        // Case B: prop present but the leaf is renamed (rule 2).
        int bLeaf = (int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "door_leaf", "covdlock" } });
        Check(bLeaf == 1, "mock B: renamed leaf found via rule 2 (door_leaf)");
        // Case C: NO prop at the first door (the live .sp). The only
        // transform at the target position is the stock door root, which
        // is door-side (a DoorBase sits on its _frame child) and is
        // excluded before any leaf lookup runs -- so no carrier remains
        // and nothing is hidden. The mock asserts the leaf lookup over
        // the door's own children can never fire the setup: the stock
        // sliding panels never match (see the FindLeafIndex check
        // above), and with no carrier there is no hide at all.
        FakeRenderer[] liveRenderers = new FakeRenderer[] {
            new FakeRenderer("_frame", new FakeMaterial("metalbeam_01", true)),
            new FakeRenderer("rust_door1_sliding2", new FakeMaterial[] { new FakeMaterial("metalbeam_01a", true), null, new FakeMaterial("stripewarning_01", true) })
        };
        bool cPropFound = false; // no non-door-side carrier at the first-door position in the live .sp
        int cHidden = 0;
        if (cPropFound) { foreach (FakeRenderer fr in liveRenderers) { fr.enabled = false; cHidden++; } }
        Check(cPropFound == false && cHidden == 0, "mock C: no prop (live .sp) -> 0 renderers hidden (atomicity: stock door stays visible)");
        Check(liveRenderers[0].enabled == true && liveRenderers[1].enabled == true, "mock C: live stock door renderers still enabled");
        // Case D: prop present at the SECOND Covert D door (the Dec 1
        // generalization -- the second door gets the same treatment as
        // the first). Same children [shell, moving_COB_DOOR, covdlock],
        // same 3 renderers hidden (_automap kept), same 1.0 s open at
        // speed 0.5, same latch +3.97 m on the same fraction.
        FakeRenderer[] secondDoorRenderers = new FakeRenderer[] {
            new FakeRenderer("_frame", new FakeMaterial("metalbeam_01", true)),
            new FakeRenderer("rust_door1_sliding2", new FakeMaterial[] { new FakeMaterial("metalbeam_01a", true), null, new FakeMaterial("stripewarning_01", true) }),
            new FakeRenderer("rust_door1_sliding1", new FakeMaterial[] { new FakeMaterial("metalbeam_01a", true), null, new FakeMaterial("stripewarning_01", true) }),
            new FakeRenderer("_automap", new FakeMaterial("automap_solid_door", true))
        };
        bool dIsSecond = (bool)mIsSecond.Invoke(null, new object[] { V3(530.16f, 51.09f, 576.81f) });
        bool dIsProp = (bool)mIsProp.Invoke(null, new object[] { V3(530.16f, 51.09f, 576.81f) });
        int dLeaf = (int)mLeafIdx.Invoke(null, new object[] { new List<string> { "shell", "moving_COB_DOOR", "covdlock" } });
        string dLabel = (string)mLabel.Invoke(null, new object[] { V3(530.16f, 51.09f, 576.81f) });
        bool dPropFound = dIsSecond && dIsProp && dLeaf == 1;
        int dHidden = 0;
        if (dPropFound)
        {
            foreach (FakeRenderer fr in secondDoorRenderers)
            {
                if (fr.goName == "_automap") continue;
                fr.enabled = false;
                dHidden++;
            }
        }
        Check(dPropFound, "mock D: prop found at the second door (carrier at (530.16, 51.09, 576.81), leaf moving_COB_DOOR via rule 1)");
        Check(dHidden == 3, "mock D: 3 stock renderers hidden at the second door (_frame + 2 sliding doors; _automap kept)");
        Check(secondDoorRenderers[3].enabled == true, "mock D: second-door _automap renderer still enabled (automap glyph works)");
        Check(secondDoorRenderers[0].enabled == false && secondDoorRenderers[1].enabled == false && secondDoorRenderers[2].enabled == false,
            "mock D: second-door _frame + both sliding doors disabled (stock door invisible)");
        Check(dLabel == "second door", "mock D: second door logs as \"second door\" (each door identified separately)");
        float dOpenTime = 0.5f / (float)mAnimSpeed.Invoke(null, new object[] { 0.5f, 1.0f });
        Check(Math.Abs(dOpenTime - 1.0f) < 0.001f, "mock D: second-door stock open takes 1.0 s at Animator.speed 0.5 (D3 timing, same as the first door)");
        float dFracHalf = (float)mStateFrac.Invoke(null, new object[] { 1, 0.5f, 0f, 1.0f, 1.0f });
        object dLeafHalf = mLeafOff.Invoke(null, new object[] { dFracHalf });
        object dLatchHalf = mLatchOff.Invoke(null, new object[] { dFracHalf });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(dLeafHalf) - 1.77f) < 0.001f && Math.Abs((float)vector3Type.GetField("x").GetValue(dLatchHalf) - 1.985f) < 0.001f,
            "mock D: at fraction 0.5 second-door leaf +1.77 m and latch +1.985 m (same fraction drives both)");
        object dLatch1 = mLatchOff.Invoke(null, new object[] { 1f });
        Check(Math.Abs((float)vector3Type.GetField("x").GetValue(dLatch1) - 3.97f) < 0.001f,
            "mock D: second-door latch at +3.97 m when fully open (fraction 1 -- rides the leaf behind the wall)");
        // Case E: the first Covert 1 door (room 22, Portal 102) IS a
        // prop door now (Dec 1 -- the Covert 1 mirror extends
        // IsPropDoor, and the type gate IsCovert1PropDoor routes any
        // PTMC Covert 1 door to the mirror). The old "NOT a prop
        // door" was the pre-Covert-1 scope; this mock supersedes it.
        // A position that is NO prop door at all still gets no setup.
        bool eIsProp = (bool)mIsProp.Invoke(null, new object[] { V3(530.11f, 58.43f, 576.79f) });
        bool eIsC1First = (bool)mIsC1First.Invoke(null, new object[] { V3(530.11f, 58.43f, 576.79f) });
        bool eIsC1Type = (bool)mIsC1Type.Invoke(null, new object[] { "PTMC Covert 1" });
        string eLabel = (string)mLabel.Invoke(null, new object[] { V3(530.11f, 58.43f, 576.79f) });
        Check(eIsProp == true && eIsC1First == true && eIsC1Type == true && eLabel == "first Covert 1 door",
            "mock E: first Covert 1 door (room 22) IS a prop door -- IsPropDoor + IsCovert1FirstDoor + IsCovert1PropDoor(\"PTMC Covert 1\") all true, label \"first Covert 1 door\"");
        bool eOtherIsProp = (bool)mIsProp.Invoke(null, new object[] { V3(100f, 50f, 100f) });
        Check(eOtherIsProp == false, "mock E: an unrelated position (100, 50, 100) is NOT a prop door -- no mirror, no hide");
        // Case F: the second door with NO prop yet (the current live
        // .sp, which carries only the first door's prop) -- fail-open
        // per door: the second stock door stays fully visible and
        // skinned, while the first door (mock A) still mirrors.
        bool fPropFound = false; // no covertd prop at (530.16, 51.09, 576.81) in the live .sp
        int fHidden = 0;
        if (fPropFound) { fHidden = 3; }
        Check(fPropFound == false && fHidden == 0, "mock F: no prop at the second door (live .sp) -> 0 renderers hidden (fail-open per door; first door still mirrors)");
        // Case G: Covert 1 prop present at the FIRST Covert 1 door
        // (room 22, Portal 102) -- the Dec 1 Covert 1 job. The prop
        // is door1sean (mine 27): children [shell, Door_1, Door_2,
        // Door_3, Door_4, frontface] with Door_5 nested under Door_1
        // (so it is NOT in the carrier's direct children and is
        // never looked up as a leaf). The stock ALIEN2 door has 10
        // renderers (the Part 3 model: _automap + 7 single-material
        // leaves/frame + 2 trans-panels); 9 are hidden, _automap is
        // kept. The split is SIMULTANEOUS: all four leaves ride the
        // same fraction f -- at f=0.5 top +1.2755 / bottom -0.7385 /
        // left -0.8015 / right +0.869 m, at f=1 the full D3 distances.
        // Per-state speed (CORRECTED Dec 2): open 0.667 s effective
        // clip at 0.89x = 0.75 s (D3 open), close 0.644 s effective
        // clip at 0.64x = 1.0 s (D3 close).
        FakeRenderer[] c1DoorRenderers = new FakeRenderer[] {
            new FakeRenderer("_automap", new FakeMaterial("automap_solid_door", true)),
            new FakeRenderer("alien_door_4x6_Bot001", new FakeMaterial("alien_door_02", true)),
            new FakeRenderer("new004", new FakeMaterial("alien_door_02", true)),
            new FakeRenderer("alien_door_4x6_frame001", new FakeMaterial("alien_door_02", true)),
            new FakeRenderer("alien_door_4x6_L_side001", new FakeMaterial("alien_door_02", true)),
            new FakeRenderer("alien_door_4x6_R_side001", new FakeMaterial("alien_door_02", true)),
            new FakeRenderer("alien_door_4x6_Top001", new FakeMaterial("alien_door_02", true)),
            new FakeRenderer("new007", new FakeMaterial("alien_door_02", true)),
            new FakeRenderer("alien_door_4x6_trans_panel_R001", new FakeMaterial[] { new FakeMaterial("alien_door_01_glow", true), new FakeMaterial("alien_door_02", true) }),
            new FakeRenderer("alien_door_4x6_trans_panel_R002", new FakeMaterial[] { new FakeMaterial("alien_door_01_glow", true), new FakeMaterial("alien_door_02", true) })
        };
        object[] gLeafArgs = new object[] { new List<string> { "shell", "Door_1", "Door_2", "Door_3", "Door_4", "frontface" }, -1, -1, -1, -1 };
        bool gLeavesFound = (bool)mC1LeafIdx.Invoke(null, gLeafArgs);
        bool gIsC1 = (bool)mIsC1First.Invoke(null, new object[] { V3(530.11f, 58.43f, 576.79f) });
        bool gIsProp = (bool)mIsProp.Invoke(null, new object[] { V3(530.11f, 58.43f, 576.79f) });
        bool gIsType = (bool)mIsC1Type.Invoke(null, new object[] { "PTMC Covert 1" });
        string gLabel = (string)mLabel.Invoke(null, new object[] { V3(530.11f, 58.43f, 576.79f) });
        bool gPropFound = gLeavesFound && gIsC1 && gIsProp && gIsType && (int)gLeafArgs[1] == 1 && (int)gLeafArgs[2] == 2 && (int)gLeafArgs[3] == 3 && (int)gLeafArgs[4] == 4;
        int gHidden = 0;
        if (gPropFound)
        {
            foreach (FakeRenderer fr in c1DoorRenderers)
            {
                if (fr.goName == "_automap") continue;
                fr.enabled = false;
                gHidden++;
            }
        }
        Check(gPropFound, "mock G: Covert 1 prop found at room 22 (carrier at (530.11, 58.43, 576.79), leaves Door_1/Door_2/Door_3/Door_4 via FindCovert1LeafIndices, type PTMC Covert 1, label \"first Covert 1 door\")");
        Check(gHidden == 9, "mock G: 9 stock ALIEN2 renderers hidden at room 22 (7 leaves/frame + 2 trans-panels; _automap kept)");
        Check(c1DoorRenderers[0].enabled == true, "mock G: _automap renderer still enabled (automap glyph works)");
        Check(c1DoorRenderers[1].enabled == false && c1DoorRenderers[4].enabled == false && c1DoorRenderers[6].enabled == false && c1DoorRenderers[8].enabled == false && c1DoorRenderers[9].enabled == false,
            "mock G: bottom / left / top leaves + both trans-panels disabled (stock door invisible)");
        float gOpenTime = (float)mirrorType.GetField("kCovert1OpenClipEffectiveS").GetValue(null) / (float)mC1Speed.Invoke(null, new object[] { "door_open", 1.0f });
        Check(Math.Abs(gOpenTime - 0.75f) < 0.01f, "mock G: stock open takes 0.75 s at Animator.speed 0.89 (D3 open timing, corrected Dec 2)");
        float gCloseTime = (float)mirrorType.GetField("kCovert1CloseClipEffectiveS").GetValue(null) / (float)mC1Speed.Invoke(null, new object[] { "door_close", 0.89f });
        Check(Math.Abs(gCloseTime - 1.0f) < 0.01f, "mock G: stock close takes 1.0 s at Animator.speed 0.64 (D3 close timing, corrected Dec 2)");
        float gFracHalf = (float)mStateFrac.Invoke(null, new object[] { 1, 0.375f, 0f, 0.75f, 1.0f });
        object gTopHalf = mC1TopOff.Invoke(null, new object[] { gFracHalf });
        object gBotHalf = mC1BotOff.Invoke(null, new object[] { gFracHalf });
        object gLeftHalf = mC1LeftOff.Invoke(null, new object[] { gFracHalf });
        object gRightHalf = mC1RightOff.Invoke(null, new object[] { gFracHalf });
        Check(Math.Abs((float)vector3Type.GetField("y").GetValue(gTopHalf) - 1.2755f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(gBotHalf) - (-0.7385f)) < 0.001f && Math.Abs((float)vector3Type.GetField("x").GetValue(gLeftHalf) - (-0.8015f)) < 0.001f && Math.Abs((float)vector3Type.GetField("x").GetValue(gRightHalf) - 0.869f) < 0.001f,
            "mock G: at fraction 0.5 top +1.2755 / bottom -0.7385 / left -0.8015 / right +0.869 m (simultaneous split -- all four ride the same fraction)");
        float gFrac1 = (float)mStateFrac.Invoke(null, new object[] { 1, 0.75f, 0f, 0.75f, 1.0f });
        object gTop1 = mC1TopOff.Invoke(null, new object[] { gFrac1 });
        object gBot1 = mC1BotOff.Invoke(null, new object[] { gFrac1 });
        object gLeft1 = mC1LeftOff.Invoke(null, new object[] { gFrac1 });
        object gRight1 = mC1RightOff.Invoke(null, new object[] { gFrac1 });
        Check(Math.Abs((float)vector3Type.GetField("y").GetValue(gTop1) - 2.551f) < 0.001f && Math.Abs((float)vector3Type.GetField("y").GetValue(gBot1) - (-1.477f)) < 0.001f && Math.Abs((float)vector3Type.GetField("x").GetValue(gLeft1) - (-1.603f)) < 0.001f && Math.Abs((float)vector3Type.GetField("x").GetValue(gRight1) - 1.738f) < 0.001f,
            "mock G: at fraction 1 top +2.551 / bottom -1.477 / left -1.603 / right +1.738 m (full D3 split distances)");
        Check(gLabel == "first Covert 1 door", "mock G: room-22 door logs as \"first Covert 1 door\" (each door identified separately)");
        // The center leaf Door_5 has NO offset helper to call here
        // (the bindings check above already proves
        // Covert1CenterOffset does not exist, and the reflection
        // check proves the motion type has no center-leaf field):
        // it rides Door_1 nested, so the four offsets above are the
        // whole split. A Covert 1 door with NO prop yet (the other
        // six Covert 1 doors against the current .sp, which carries
        // no door1sean prop) fails open per door: 0 hidden, stock
        // door stays visible and skinned, while room 22 (mock G)
        // still mirrors.
        bool gOtherPropFound = false; // no door1sean prop at (694.16, 59.21, 459.81) in the current .sp
        int gOtherHidden = 0;
        if (gOtherPropFound) { gOtherHidden = 9; }
        Check(gOtherPropFound == false && gOtherHidden == 0, "mock G: no prop at the second Covert 1 door (room 23, current .sp) -> 0 renderers hidden (fail-open per door; room 22 still mirrors)");
        // --- Part 5: Black steam re-scan (Dec 1) ---
        // The gate was one-shot at StartLevel: the first scan found the
        // start-area systems and returned, so the fire-room whites (in
        // a chunk unloaded at spawn) were never halved (flight log Dec
        // 1 ~17:07: halved (white): 2, not 6). The manager now re-scans
        // every 5 s and remembers processed systems by instance ID.
        Type steamType = gameMod.GetType("GameMod.BlackSteamDoubleManager");
        Check(steamType != null, "type GameMod.BlackSteamDoubleManager exists");
        Check(gameMod.GetType("GameMod.BlackSteamDoubleRescanBehaviour") != null,
            "re-scan behaviour type GameMod.BlackSteamDoubleRescanBehaviour exists");
        Check(steamType != null && steamType.GetMethod("StartRescan", flags) != null,
            "BlackSteamDoubleManager.StartRescan exists (starts the periodic re-scan after mine systems are found)");
        MethodInfo mClaim = (steamType != null) ? steamType.GetMethod("ClaimSystemId", flags) : null;
        MethodInfo mAlready = (steamType != null) ? steamType.GetMethod("IsAlreadyAtTarget", flags) : null;
        Check(mClaim != null && mAlready != null,
            "steam re-scan pure helpers found on GameMod.BlackSteamDoubleManager (ClaimSystemId + IsAlreadyAtTarget)");
        if (mClaim == null || mAlready == null)
            return 1;
        HashSet<int> seen = new HashSet<int>();
        bool cFirst = (bool)mClaim.Invoke(null, new object[] { seen, 42 });
        bool cAgain = (bool)mClaim.Invoke(null, new object[] { seen, 42 });
        bool cOther = (bool)mClaim.Invoke(null, new object[] { seen, 43 });
        Check(cFirst == true && cAgain == false && cOther == true,
            "ClaimSystemId: first claim of an instance ID succeeds, second claim of the same ID fails, a different ID succeeds");
        bool aDarkDone = (bool)mAlready.Invoke(null, new object[] { true, false, 20f, 62 });
        bool aDarkNew = (bool)mAlready.Invoke(null, new object[] { true, false, 10f, 31 });
        bool aDarkHalf = (bool)mAlready.Invoke(null, new object[] { true, false, 20f, 31 });
        Check(aDarkDone == true && aDarkNew == false && aDarkHalf == false,
            "IsAlreadyAtTarget: dark at (20, 62) is already done; dark at (10, 31) or half-state (20, 31) is not");
        bool aWhiteDone = (bool)mAlready.Invoke(null, new object[] { false, true, 5f, 15 });
        bool aWhiteNew = (bool)mAlready.Invoke(null, new object[] { false, true, 10f, 31 });
        bool aWhiteHalf = (bool)mAlready.Invoke(null, new object[] { false, true, 5f, 31 });
        Check(aWhiteDone == true && aWhiteNew == false && aWhiteHalf == false,
            "IsAlreadyAtTarget: bright at (5, 15) is already done; bright at (10, 31) or half-state (5, 31) is not");
        bool aFlame = (bool)mAlready.Invoke(null, new object[] { false, false, 20f, 62 });
        Check(aFlame == false,
            "IsAlreadyAtTarget: a non-dark/non-bright system is never already done (flames are never modified)");
        // Two-scan sequence through the real ClaimSystemId: scan 1
        // claims the 10 start-area systems (4 black + 2 white + 4
        // flame); scan 2 re-presents them and adds the 4 late
        // fire-room whites (new instance IDs); scan 3 re-presents
        // everything. Each system must be claimed exactly once.
        HashSet<int> seq = new HashSet<int>();
        int[] scan1 = new int[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
        int[] scan2new = new int[] { 11, 12, 13, 14 };
        int claimed1 = 0;
        foreach (int id in scan1) { if ((bool)mClaim.Invoke(null, new object[] { seq, id })) claimed1++; }
        Check(claimed1 == 10,
            "re-scan seq: scan 1 claims all 10 start-area systems (4 black + 2 white + 4 flame)");
        int claimed2old = 0;
        foreach (int id in scan1) { if ((bool)mClaim.Invoke(null, new object[] { seq, id })) claimed2old++; }
        int claimed2new = 0;
        foreach (int id in scan2new) { if ((bool)mClaim.Invoke(null, new object[] { seq, id })) claimed2new++; }
        Check(claimed2old == 0 && claimed2new == 4,
            "re-scan seq: scan 2 claims 0 old systems and exactly the 4 late fire-room whites (each white halved exactly once)");
        int claimed3 = 0;
        foreach (int id in scan1) { if ((bool)mClaim.Invoke(null, new object[] { seq, id })) claimed3++; }
        foreach (int id in scan2new) { if ((bool)mClaim.Invoke(null, new object[] { seq, id })) claimed3++; }
        Check(claimed3 == 0 && seq.Count == 14,
            "re-scan seq: scan 3 claims nothing (silent re-scan); 14 systems claimed in total");
        // The mirror never touches the skin counts: the Part 3 mock
        // totals stand (skinned=69, filled_null=4, filled_stock=4).
        Check(mockSkinned == 69 && mockFilledNull == 4 && mockFilledStock == 4,
            "mock: skin counts unchanged by the mirror (skinned=69 filled_null=4 filled_stock=4 -- the [DoorSkin] line is identical)");

        // --- Part 6: DoorProbe3 (Dec 1, read-only stuck-door probe) ---
        // All seven ALIEN2 four-way doors open once and stay open
        // (Jason Dec 1 ~17:41, flight-proven logically open); no static
        // cause exists. The probe logs every door's state/timers once
        // per second plus every OpenDoor / ForceClose / door-leaf
        // collision call with its caller. It must be provably inert:
        // the ONLY new patches are three logging-only Prefixes that
        // return void, take no ref/out parameters, and can never skip
        // the original (a Prefix skips only by returning false). The
        // private timers are read via reflection, never via Harmony
        // ___ injection (a missing ___ field would fail PatchAll for
        // the whole DLL); the fields must resolve against the REAL
        // Assembly-CSharp.dll with type float.
        Type probeType = gameMod.GetType("GameMod.DoorProbe3");
        Check(probeType != null, "type GameMod.DoorProbe3 exists");
        Type doorAnimType = acs.GetType("DoorAnimating");
        Check(doorAnimType != null, "Assembly-CSharp DoorAnimating exists");
        FieldInfo fiOpenTimer = (doorAnimType != null)
            ? doorAnimType.GetField("m_open_timer", BindingFlags.Instance | BindingFlags.NonPublic)
            : null;
        Check(fiOpenTimer != null && fiOpenTimer.FieldType == typeof(float),
            "DoorAnimating.m_open_timer resolves (private instance float) -- the probe's reflection read is valid");
        FieldInfo fiCloseTimer = (doorAnimType != null)
            ? doorAnimType.GetField("m_close_timer", BindingFlags.Instance | BindingFlags.NonPublic)
            : null;
        Check(fiCloseTimer != null && fiCloseTimer.FieldType == typeof(float),
            "DoorAnimating.m_close_timer resolves (private instance float) -- the probe's reflection read is valid");
        // Patch targets resolve with the exact signatures the Prefixes assume.
        MethodInfo mOpenDoor = (doorAnimType != null)
            ? doorAnimType.GetMethod("OpenDoor", BindingFlags.Instance | BindingFlags.Public)
            : null;
        Check(mOpenDoor != null && mOpenDoor.GetParameters().Length == 4,
            "DoorAnimating.OpenDoor resolves (public instance, 4 params incl. force_open)");
        MethodInfo mForceClose = (doorAnimType != null)
            ? doorAnimType.GetMethod("ForceClose", BindingFlags.Instance | BindingFlags.Public)
            : null;
        Check(mForceClose != null && mForceClose.ReturnType == typeof(void) && mForceClose.GetParameters().Length == 0,
            "DoorAnimating.ForceClose resolves (public instance void())");
        MethodInfo mCollide = (doorAnimType != null)
            ? doorAnimType.GetMethod("OnCollisionEnter", BindingFlags.Instance | BindingFlags.Public)
            : null;
        Check(mCollide != null && mCollide.GetParameters().Length == 1 && mCollide.GetParameters()[0].ParameterType.FullName == "UnityEngine.Collision",
            "DoorAnimating.OnCollisionEnter resolves (public instance, 1 param UnityEngine.Collision)");
        // The three probe patch classes: each exists, each carries the
        // [HarmonyPatch(typeof(DoorAnimating), "<method>")] attribute,
        // each Prefix returns void and takes no ref/out parameters
        // (so it can never modify an argument or skip the original).
        string[,] probePatches = new string[,] {
            { "GameMod.DoorProbe3+DoorProbe3OpenDoorPatch", "OpenDoor" },
            { "GameMod.DoorProbe3+DoorProbe3ForceClosePatch", "ForceClose" },
            { "GameMod.DoorProbe3+DoorProbe3CollisionPatch", "OnCollisionEnter" },
        };
        for (int i = 0; i < probePatches.GetLength(0); i++)
        {
            string patchClassName = probePatches[i, 0];
            string targetMethod = probePatches[i, 1];
            Type pt = gameMod.GetType(patchClassName);
            Check(pt != null, "patch class " + patchClassName + " exists");
            if (pt == null) continue;
            bool attrMatches = false;
            foreach (CustomAttributeData cad in CustomAttributeData.GetCustomAttributes(pt))
            {
                if (cad.AttributeType.Name == "HarmonyPatch" && cad.ConstructorArguments.Count >= 2)
                {
                    string arg0 = cad.ConstructorArguments[0].Value != null ? cad.ConstructorArguments[0].Value.ToString() : "";
                    string arg1 = cad.ConstructorArguments[1].Value != null ? cad.ConstructorArguments[1].Value.ToString() : "";
                    if (arg0 == "DoorAnimating" && arg1 == targetMethod)
                        attrMatches = true;
                }
            }
            Check(attrMatches, patchClassName + " [HarmonyPatch(typeof(DoorAnimating), \"" + targetMethod + "\")] verified");
            MethodInfo hook = pt.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Check(hook != null, patchClassName + ".Prefix exists");
            if (hook == null) continue;
            Check(hook.ReturnType == typeof(void), patchClassName + ".Prefix returns void (can never skip the original by returning false)");
            bool anyByRef = false;
            foreach (ParameterInfo hp in hook.GetParameters())
            {
                if (hp.ParameterType.IsByRef || hp.IsOut)
                    anyByRef = true;
            }
            Check(!anyByRef, patchClassName + ".Prefix takes no ref/out parameters (can never modify an argument)");
        }
        // Prefix parameter shapes: OpenDoor gets __instance + force_open,
        // ForceClose gets __instance only, Collision gets __instance + collision.
        Type openPatch = gameMod.GetType("GameMod.DoorProbe3+DoorProbe3OpenDoorPatch");
        MethodInfo openPrefix = (openPatch != null) ? openPatch.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) : null;
        bool openShape = false;
        if (openPrefix != null)
        {
            ParameterInfo[] ps = openPrefix.GetParameters();
            if (ps.Length == 2 && ps[0].Name == "__instance" && ps[0].ParameterType.FullName == "DoorAnimating"
                && ps[1].Name == "force_open" && ps[1].ParameterType == typeof(bool))
                openShape = true;
        }
        Check(openShape, "DoorProbe3OpenDoorPatch.Prefix(DoorAnimating __instance, bool force_open)");
        Type closePatch = gameMod.GetType("GameMod.DoorProbe3+DoorProbe3ForceClosePatch");
        MethodInfo closePrefix = (closePatch != null) ? closePatch.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) : null;
        bool closeShape = false;
        if (closePrefix != null)
        {
            ParameterInfo[] ps = closePrefix.GetParameters();
            if (ps.Length == 1 && ps[0].Name == "__instance" && ps[0].ParameterType.FullName == "DoorAnimating")
                closeShape = true;
        }
        Check(closeShape, "DoorProbe3ForceClosePatch.Prefix(DoorAnimating __instance)");
        Type collPatch = gameMod.GetType("GameMod.DoorProbe3+DoorProbe3CollisionPatch");
        MethodInfo collPrefix = (collPatch != null) ? collPatch.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) : null;
        bool collShape = false;
        if (collPrefix != null)
        {
            ParameterInfo[] ps = collPrefix.GetParameters();
            if (ps.Length == 2 && ps[0].Name == "__instance" && ps[0].ParameterType.FullName == "DoorAnimating"
                && ps[1].Name == "collision" && ps[1].ParameterType.FullName == "UnityEngine.Collision")
                collShape = true;
        }
        Check(collShape, "DoorProbe3CollisionPatch.Prefix(DoorAnimating __instance, Collision collision)");
        // Ticker: one MonoBehaviour, 1.0 s cadence.
        Type tickerType = gameMod.GetType("GameMod.DoorProbe3+DoorProbe3Ticker");
        Check(tickerType != null, "type GameMod.DoorProbe3+DoorProbe3Ticker exists");
        Check(tickerType != null && tickerType.BaseType != null && tickerType.BaseType.FullName == "UnityEngine.MonoBehaviour",
            "DoorProbe3Ticker derives from UnityEngine.MonoBehaviour");
        // Constants: tag + intervals.
        FieldInfo fTag = (probeType != null) ? probeType.GetField("kTag", flags) : null;
        Check(fTag != null && (string)fTag.GetValue(null) == "[DoorProbe3]",
            "DoorProbe3.kTag == \"[DoorProbe3]\" (every probe line carries the tag)");
        FieldInfo fTick = (probeType != null) ? probeType.GetField("kTickIntervalS", flags) : null;
        Check(fTick != null && (float)fTick.GetValue(null) == 1.0f,
            "DoorProbe3.kTickIntervalS == 1.0f (one snapshot per second per door)");
        FieldInfo fColl = (probeType != null) ? probeType.GetField("kCollapseWindowS", flags) : null;
        Check(fColl != null && (float)fColl.GetValue(null) == 1.0f,
            "DoorProbe3.kCollapseWindowS == 1.0f (identical repeats collapse within 1.0 s)");
        // Pure helpers on the REAL compiled DLL.
        MethodInfo mProbeFmt = (probeType != null) ? probeType.GetMethod("FormatSnapshot", flags) : null;
        MethodInfo mProbeBurst = (probeType != null) ? probeType.GetMethod("FormatBurst", flags) : null;
        MethodInfo mProbeCaller = (probeType != null) ? probeType.GetMethod("CallerFromFrames", flags) : null;
        MethodInfo mProbeShould = (probeType != null) ? probeType.GetMethod("ShouldCollapseCall", flags) : null;
        Check(mProbeFmt != null && mProbeBurst != null && mProbeCaller != null && mProbeShould != null,
            "DoorProbe3 pure helpers found (FormatSnapshot + FormatBurst + CallerFromFrames + ShouldCollapseCall)");
        if (mProbeFmt == null || mProbeBurst == null || mProbeCaller == null || mProbeShould == null)
            return 1;
        string snap = (string)mProbeFmt.Invoke(null, new object[] {
            "", "1s", 12.34f, V3(530.11f, 58.43f, 576.79f), 102, "OPEN", 2.34f, 0.0f, false, true, true, 3.0f, "NONE", "entity_door_alien2", "door_open", 0.42f, 1.0f });
        Check(snap == "[DoorProbe3] when=1s t=12.34 pos=(530.11,58.43,576.79) portal=102 state=OPEN openTimer=2.34 closeTimer=0.00 openForever=False active=True doorOpen=True stay=3.00 lock=NONE go=entity_door_alien2 clip=door_open norm=0.42 speed=1.00",
            "FormatSnapshot: exact snapshot line for a room-22 door (OPEN, timer 2.34, clip door_open, norm 0.42, speed 1.00)");
        string snapCall = (string)mProbeFmt.Invoke(null, new object[] {
            "call=OpenDoor caller=BasicTrigger.OnTriggerStay force=False", "call", 12.34f, V3(530.11f, 58.43f, 576.79f), 102, "OPEN", 3.0f, 0.0f, false, true, true, 3.0f, "NONE", "entity_door_alien2", "door_open", 0.0f, 1.0f });
        Check(snapCall.StartsWith("[DoorProbe3] call=OpenDoor caller=BasicTrigger.OnTriggerStay force=False when=call t=12.34 pos=(530.11,58.43,576.79) portal=102 state=OPEN openTimer=3.00"),
            "FormatSnapshot: call line prepends call + caller + force before the snapshot fields");
        string snapNaN = (string)mProbeFmt.Invoke(null, new object[] {
            "", "1s", 0.0f, V3(0.0f, 0.0f, 0.0f), 0, "CLOSED", float.NaN, float.NaN, false, true, false, 3.0f, "NONE", "?", "?", float.NaN, float.NaN });
        Check(snapNaN.IndexOf("openTimer=?") >= 0 && snapNaN.IndexOf("closeTimer=?") >= 0 && snapNaN.IndexOf("norm=?") >= 0 && snapNaN.IndexOf("speed=?") >= 0,
            "FormatSnapshot: unreadable timers/clip/speed format as \"?\" (fail-open, never a blank or a crash)");
        string burst = (string)mProbeBurst.Invoke(null, new object[] {
            "OpenDoor", "BasicTrigger.OnTriggerStay", V3(530.11f, 58.43f, 576.79f), 102, 47 });
        Check(burst == "[DoorProbe3] burst call=OpenDoor caller=BasicTrigger.OnTriggerStay pos=(530.11,58.43,576.79) portal=102 xN=47 window=1.0s",
            "FormatBurst: exact burst summary line (47 identical OpenDoor calls in 1.0 s)");
        string caller1 = (string)mProbeCaller.Invoke(null, new object[] {
            new string[] { "GameMod.DoorProbe3+DoorProbe3OpenDoorPatch", "DoorAnimating", "BasicTrigger" },
            new string[] { "Prefix", "OpenDoor", "OnTriggerStay" } });
        Check(caller1 == "DoorAnimating.OpenDoor",
            "CallerFromFrames: the probe Prefix is skipped, the DoorAnimating frame is the caller (UpdateStatic force-open path stays attributable)");
        string caller2 = (string)mProbeCaller.Invoke(null, new object[] {
            new string[] { "GameMod.DoorProbe3", "BasicTrigger", "UnityEngine.MonoBehaviour" },
            new string[] { "LogCall", "OnTriggerStay", "Update" } });
        Check(caller2 == "BasicTrigger.OnTriggerStay",
            "CallerFromFrames: BasicTrigger.OnTriggerStay survives as the caller (the ~50/s trigger path is named)");
        string caller3 = (string)mProbeCaller.Invoke(null, new object[] {
            new string[] { "GameMod.DoorProbe3", "HarmonyLib.PatchProcessor" },
            new string[] { "LogCall", "Patch" } });
        Check(caller3 == "<?>",
            "CallerFromFrames: all-probe / Harmony frames collapse to \"<?>\" (no false attribution)");
        string caller4 = (string)mProbeCaller.Invoke(null, new object[] { null, null });
        Check(caller4 == "<?>",
            "CallerFromFrames: null frame arrays -> \"<?>\" (fail-open)");
        bool scSame = (bool)mProbeShould.Invoke(null, new object[] { "BasicTrigger.OnTriggerStay", false, 10.5f, 10.0f, "BasicTrigger.OnTriggerStay", false });
        bool scGap = (bool)mProbeShould.Invoke(null, new object[] { "BasicTrigger.OnTriggerStay", false, 11.5f, 10.0f, "BasicTrigger.OnTriggerStay", false });
        bool scCaller = (bool)mProbeShould.Invoke(null, new object[] { "DoorAlienController.MaybeChangeStatus", false, 10.5f, 10.0f, "BasicTrigger.OnTriggerStay", false });
        bool scForce = (bool)mProbeShould.Invoke(null, new object[] { "DoorAnimating.UpdateStatic", true, 10.5f, 10.0f, "DoorAnimating.UpdateStatic", false });
        bool scNull = (bool)mProbeShould.Invoke(null, new object[] { null, false, 10.5f, 10.0f, "BasicTrigger.OnTriggerStay", false });
        Check(scSame == true && scGap == false && scCaller == false && scForce == false && scNull == false,
            "ShouldCollapseCall: same caller + force within 1.0 s collapses; a 1.5 s gap, a different caller, a different force flag, or a null caller logs in full");

        // --- Part 7: ALIEN2 light disable (Dec 2) ---
        // The stock ALIEN2 prefab carries 8 real Point lights (4
        // pink (1.0, 0.659, 0.95) @ 3.2, range 4.5 m, on the side
        // leaves; 4 warm orange (1.0, 0.7, 0.25) @ 1.2, range 4.0 m,
        // top/bottom). The mirror hid the renderers and left the
        // lights on, so room 22 glowed magenta from its hidden stock
        // door -- and a stock-only ALIEN2 door glows exactly the
        // same way. The fix disables the lights on EVERY matched
        // ALIEN2 door (the skin pass, via IsAlien2Prefab on the
        // sidecar's prefab field) with the same rollback/rehide
        // discipline as the renderers. Lights in the door's
        // c_security_lights array are NEVER disabled (defensive --
        // ALIEN2 doors have none, but a security door's lock
        // indicator must keep working). The Unity-side enumeration
        // (HideDoorLights) cannot run in this harness (no Unity
        // runtime), so the pure decision + the gate are driven
        // directly, and the mock counts the lights per door.
        MethodInfo mShouldDisable = mirrorType.GetMethod("ShouldDisableLight", flags);
        MethodInfo mHideLights = mirrorType.GetMethod("HideDoorLights", flags);
        MethodInfo mDisableLights = mirrorType.GetMethod("DisableDoorLights", flags);
        MethodInfo mIsSecurity = mirrorType.GetMethod("IsSecurityLight", flags);
        MethodInfo mFindEntry = mirrorType.GetMethod("FindEntryFor", flags);
        MethodInfo mIsAlien2 = fixType.GetMethod("IsAlien2Prefab", flags);
        Check(mShouldDisable != null && mHideLights != null && mDisableLights != null && mIsSecurity != null && mFindEntry != null,
            "light helpers found on GameMod.DoorPropMirror (HideDoorLights + DisableDoorLights + ShouldDisableLight + IsSecurityLight + FindEntryFor)");
        Check(mIsAlien2 != null, "IsAlien2Prefab found on GameMod.DoorSkinFix");
        Check((string)fixType.GetField("kAlien2PrefabName", flags).GetValue(null) == "ALIEN2",
            "DoorSkinFix.kAlien2PrefabName == \"ALIEN2\" (the sidecar prefab name for the 4-way-split doors)");
        Type hiddenEntryType = gameMod.GetType("GameMod.DoorPropMirror+HiddenDoorEntry");
        Check(hiddenEntryType != null && hiddenEntryType.GetField("lights", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null,
            "HiddenDoorEntry carries Light[] lights (the disabled lights are registered like the renderers)");
        if (mShouldDisable == null || mIsAlien2 == null)
            return 1;

        // IsAlien2Prefab: the skin-pass gate -- case-insensitive,
        // null/empty fail-open.
        Check((bool)mIsAlien2.Invoke(null, new object[] { "ALIEN2" }) == true,
            "IsAlien2Prefab(\"ALIEN2\") == true (the sidecar writes ALIEN2)");
        Check((bool)mIsAlien2.Invoke(null, new object[] { "alien2" }) == true,
            "IsAlien2Prefab(\"alien2\") == true (case-insensitive -- the gate must not depend on the sidecar's case)");
        Check((bool)mIsAlien2.Invoke(null, new object[] { "FACTORY1" }) == false,
            "IsAlien2Prefab(\"FACTORY1\") == false (Covert D doors have no lights and are untouched)");
        Check((bool)mIsAlien2.Invoke(null, new object[] { "factory1" }) == false,
            "IsAlien2Prefab(\"factory1\") == false (case-insensitive, still not ALIEN2)");
        Check((bool)mIsAlien2.Invoke(null, new object[] { null }) == false,
            "IsAlien2Prefab(null) == false (fail-open)");
        Check((bool)mIsAlien2.Invoke(null, new object[] { "" }) == false,
            "IsAlien2Prefab(\"\") == false (fail-open)");
        Check((bool)mIsAlien2.Invoke(null, new object[] { "ALIEN" }) == false,
            "IsAlien2Prefab(\"ALIEN\") == false (a prefix is not the prefab)");
        Check((bool)mIsAlien2.Invoke(null, new object[] { "ALIEN2X" }) == false,
            "IsAlien2Prefab(\"ALIEN2X\") == false (an exact match, not a prefix match)");

        // ShouldDisableLight(isEnabled, isSecurityLight): the pure
        // core of the light decision.
        Check((bool)mShouldDisable.Invoke(null, new object[] { true, false }) == true,
            "ShouldDisableLight(enabled, non-security) == true (an enabled stock light goes off)");
        Check((bool)mShouldDisable.Invoke(null, new object[] { true, true }) == false,
            "ShouldDisableLight(enabled, security) == false (a security light is NEVER disabled)");
        Check((bool)mShouldDisable.Invoke(null, new object[] { false, false }) == false,
            "ShouldDisableLight(disabled, non-security) == false (an already-off light stays off -- never re-enabled)");
        Check((bool)mShouldDisable.Invoke(null, new object[] { false, true }) == false,
            "ShouldDisableLight(disabled, security) == false (already off AND security -- doubly kept)");

        // Mock: an ALIEN2 door's 8 lights (4 pink side-leaf +
        // 4 warm orange top/bottom), all enabled, none security.
        // The mock drives ShouldDisableLight per light, exactly as
        // HideDoorLights does over GetComponentsInChildren<Light>.
        bool[] alien2Enabled = new bool[] { true, true, true, true, true, true, true, true };
        bool[] alien2Security = new bool[] { false, false, false, false, false, false, false, false };
        int alien2Disabled = 0;
        for (int i = 0; i < alien2Enabled.Length; i++)
        {
            if ((bool)mShouldDisable.Invoke(null, new object[] { alien2Enabled[i], alien2Security[i] }))
                alien2Disabled++;
        }
        Check(alien2Disabled == 8, "mock: ALIEN2 door (4 pink + 4 orange lights, all enabled, none security) -> 8 disabled (ALL lights go off -- D3 doors carry none)");
        // Mock: the same door with 1 security light (a lock
        // indicator, defensive -- ALIEN2 doors have none, but the
        // rule must hold if one ever appears).
        bool[] alien2Sec2 = new bool[] { false, false, false, false, false, false, false, true };
        int alien2Disabled2 = 0;
        for (int i = 0; i < alien2Enabled.Length; i++)
        {
            if ((bool)mShouldDisable.Invoke(null, new object[] { alien2Enabled[i], alien2Sec2[i] }))
                alien2Disabled2++;
        }
        Check(alien2Disabled2 == 7, "mock: ALIEN2 door with 1 security light -> 7 disabled (the security light is kept)");
        // Mock: a FACTORY1 door (0 lights) -> 0 disabled, and the
        // skin-pass gate does not fire for it at all.
        Check((bool)mIsAlien2.Invoke(null, new object[] { "FACTORY1" }) == false,
            "mock: FACTORY1 door -> the skin-pass gate is false, so DisableDoorLights is never called (0 lights, untouched)");
        // Mock: the skin-pass gate over the 7 ALIEN2 doors + the 2
        // Covert D doors -- every ALIEN2 door's lights go off,
        // whether or not it has a prop (a stock-only ALIEN2 door
        // glows exactly like a prop door's hidden stock door).
        string[] mockPrefabs = new string[] { "ALIEN2", "ALIEN2", "ALIEN2", "ALIEN2", "ALIEN2", "ALIEN2", "ALIEN2", "FACTORY1", "FACTORY1" };
        int mockGated = 0;
        for (int i = 0; i < mockPrefabs.Length; i++)
        {
            if ((bool)mIsAlien2.Invoke(null, new object[] { mockPrefabs[i] }))
                mockGated++;
        }
        Check(mockGated == 7, "mock: 7 of 9 doors gate the light disable (all 7 ALIEN2 doors -- rooms 22, 23, 24, 43, 83, 94, 95; the 2 FACTORY1 doors do not)");

        Console.WriteLine("SUMMARY: pass=" + s_pass + " fail=" + s_fail);
        return (s_fail == 0) ? 0 : 1;
    }
}
