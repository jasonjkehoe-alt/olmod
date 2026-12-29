// Dec 29 2026 weapon-template harness. Loads GameMod.dll
// (arg 1) by reflection only (no Unity runtime): pure banner /
// label decisions + patch-shape reflection (method-level
// HarmonyPriority on PocEnsure 985 / D3Rebind 990, banner
// postfix types, rerun + latch-clear entry points).
// Bad control (live 1DA299DD): banner/label types missing,
// priorities class-level only -> FAILs expected.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

internal static class Program
{
    private static int s_fails;
    private static Assembly s_asm;

    private static void Eq(string name, object got, object want)
    {
        bool ok = (got == null && want == null) ||
            (got != null && got.Equals(want));
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name +
            " got=" + (got ?? "null") + " want=" +
            (want ?? "null"));
        if (!ok) s_fails++;
    }

    private static string S(object o)
    {
        return o == null ? "" : o.ToString();
    }

    private static Type T(string fullName)
    {
        Type t = s_asm.GetType(fullName);
        if (t == null)
        {
            Console.WriteLine("FAIL type missing " + fullName);
            s_fails++;
        }
        return t;
    }

    private static object Call(Type t, string method,
        params object[] args)
    {
        if (t == null) return null;
        MethodInfo m = null;
        foreach (MethodInfo cand in t.GetMethods(
            BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic))
            if (cand.Name == method &&
                cand.GetParameters().Length == args.Length)
                m = cand;
        if (m == null)
        {
            Console.WriteLine("FAIL method missing " +
                t.Name + "." + method + "/" + args.Length);
            s_fails++;
            return null;
        }
        return m.Invoke(null, args);
    }

    private static int MethodPriority(Type t, string method)
    {
        // CustomAttributeData reads metadata without
        // instantiating the attribute (Harmony assembly
        // need not load in the harness).
        if (t == null) return int.MinValue;
        foreach (MethodInfo cand in t.GetMethods(
            BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic))
        {
            if (cand.Name != method) continue;
            foreach (CustomAttributeData data in
                CustomAttributeData.GetCustomAttributes(cand))
            {
                if (data.AttributeType.Name != "HarmonyPriority")
                    continue;
                if (data.ConstructorArguments.Count > 0)
                    return (int)data.ConstructorArguments[0]
                        .Value;
            }
        }
        return int.MinValue;
    }

    private static bool HasMethod(Type t, string method)
    {
        if (t == null) return false;
        foreach (MethodInfo cand in t.GetMethods(
            BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic))
            if (cand.Name == method) return true;
        return false;
    }

    private static int Main(string[] args)
    {
        string dll = args.Length > 0 ? args[0] : "GameMod.dll";
        // Resolve GameMod dependencies from the game folder
        // the same way earlier harnesses did: load by path,
        // dependencies resolved lazily (pure calls only).
        string dir = Path.GetDirectoryName(
            Path.GetFullPath(dll));
        AppDomain.CurrentDomain.AssemblyResolve +=
            delegate(object sender, ResolveEventArgs e)
            {
                string name = new AssemblyName(e.Name).Name +
                    ".dll";
                string[] probes =
                {
                    Path.Combine(dir, name),
                    @"C:\Program Files (x86)\Steam\steamapps\" +
                        @"common\Overload\Overload_Data\Managed\" +
                        name,
                    @"C:\Program Files (x86)\Steam\steamapps\" +
                        @"common\Overload\olmod-0.5.14\" + name,
                };
                foreach (string p in probes)
                    if (File.Exists(p))
                        return Assembly.LoadFrom(p);
                return null;
            };
        s_asm = Assembly.LoadFrom(Path.GetFullPath(dll));

        Type pw = T("GameMod.PlayerWeapons");
        Type ps = T("GameMod.PlayerSecondaries");
        Type labels = T("GameMod.D3MuseumLabels");
        Type poc = T("GameMod.PocPreload");
        Type pocPatch = T(
            "GameMod.UserLevelLoader_PostLoadCleanup_PocEnsure");
        Type rebind = T("GameMod.D3Rebind");
        Type rebindPatch = null;
        if (rebind != null)
            foreach (Type nested in rebind.GetNestedTypes(
                BindingFlags.Public | BindingFlags.NonPublic))
                if (nested.Name == "PostLoadCleanupPrefix")
                    rebindPatch = nested;
        if (rebindPatch == null)
        {
            Console.WriteLine(
                "FAIL type missing D3Rebind+PostLoadCleanupPrefix");
            s_fails++;
        }

        // --- method-level priorities (the ordering fix) ---
        Eq("PocEnsure Prefix method priority 985",
            MethodPriority(pocPatch, "Prefix"), 985);
        Eq("D3Rebind Prefix method priority 990",
            MethodPriority(rebindPatch, "Prefix"), 990);
        Eq("rerun entry exists",
            HasMethod(poc, "RerunPreloadsAfterExplicitPocLoad"),
            true);
        Eq("PlayerWeapons.ClearMissLatches",
            HasMethod(pw, "ClearMissLatches"), true);
        Eq("PlayerSecondaries.ClearMissLatches",
            HasMethod(ps, "ClearMissLatches"), true);
        Type ss = T("GameMod.ScriptSounds");
        Eq("ScriptSounds.ClearMissLatches",
            HasMethod(ss, "ClearMissLatches"), true);

        // --- banner postfix patch types exist ---
        T("GameMod.PlayerWeapons_WeaponSelectFX");
        T("GameMod.PlayerSecondaries_MissileSelectFX");

        // --- all 10 primary banners (identity, not carrier) ---
        string[] primaries =
        {
            "Laser", "Vauss", "Microwave", "Plasma", "Fusion",
            "Super Laser", "MassDriver", "Napalm", "EMD",
            "Omega",
        };
        foreach (string name in primaries)
            Eq("primary banner " + name,
                Call(pw, "SelectedBanner", name, false),
                name.ToUpperInvariant() + " SELECTED");
        Eq("quad laser banner",
            Call(pw, "SelectedBanner", "Laser", true),
            "LASER QUAD SELECTED");
        Eq("quad super laser banner",
            Call(pw, "SelectedBanner", "Super Laser", true),
            "SUPER LASER QUAD SELECTED");
        Eq("primary banner null",
            Call(pw, "SelectedBanner", null, false), null);

        // --- all 10 secondary banners ---
        string[] secondaries =
        {
            "Concussion", "Homing", "Impact Mortar", "Smart",
            "Mega", "Frag", "Guided", "Napalm Rocket",
            "Cyclone", "Black Shark",
        };
        foreach (string name in secondaries)
            Eq("secondary banner " + name,
                Call(ps, "SelectedBanner", name),
                name.ToUpperInvariant() + " SELECTED");
        Eq("secondary banner empty",
            Call(ps, "SelectedBanner", ""), null);

        // --- Cyclone relabel guard + carrier-name leaks ---
        object plasma = Call(pw, "SelectedBanner",
            "Plasma", false);
        object cyclone = Call(ps, "SelectedBanner", "Cyclone");
        Eq("Plasma is not CYCLONE SELECTED",
            plasma != null &&
            S(plasma) != "CYCLONE SELECTED", true);
        Eq("Cyclone secondary owns CYCLONE SELECTED",
            cyclone, "CYCLONE SELECTED");
        Eq("Vauss is not DRILLER",
            S(Call(pw, "SelectedBanner", "Vauss", false)).Contains("DRILLER"), false);
        Eq("EMD is not CRUSHER",
            S(Call(pw, "SelectedBanner", "EMD", false)).Contains("CRUSHER"), false);
        Eq("Smart is not NOVA",
            S(Call(ps, "SelectedBanner", "Smart")).Contains("NOVA"), false);
        Eq("Guided is not HUNTER",
            S(Call(ps, "SelectedBanner", "Guided")).Contains("HUNTER"), false);
        Eq("Homing banner distinct from Guided",
            S(Call(ps, "SelectedBanner", "Homing")) !=
            S(Call(ps, "SelectedBanner", "Guided")),
            true);

        // --- museum labels: gate ---
        Eq("labels bound+flag+SP",
            Call(labels, "LabelsEnabled", true, true, false),
            true);
        Eq("labels no flag",
            Call(labels, "LabelsEnabled", true, false, false),
            false);
        Eq("labels MP",
            Call(labels, "LabelsEnabled", true, true, true),
            false);
        Eq("labels unbound",
            Call(labels, "LabelsEnabled", false, true, false),
            false);

        // --- museum labels: dedup keys ---
        object pairA = Call(labels, "LabelKey",
            "player_gun", 3, -1, "Plasmacannon");
        object pairB = Call(labels, "LabelKey",
            "player_gun", 3, -1, "Plasmacannon");
        Eq("pair dedups to one key", pairA, pairB);
        Eq("pack != single key",
            S(Call(labels, "LabelKey", "player_secondary", -1,
                0, "4packConc")) !=
            S(Call(labels, "LabelKey", "player_secondary", -1,
                0, "Concussion")), true);
        Eq("vauss gun != vauss clip key",
            S(Call(labels, "LabelKey", "player_gun", 1, -1,
                "Vauss")) !=
            S(Call(labels, "LabelKey", "player_ammo", 1, -1,
                "Vaussclip")), true);

        // --- museum labels: text ---
        Eq("label Plasma not Plasmacannon",
            Call(labels, "LabelText", "player_gun",
                "Plasmacannon", "Plasma", null), "Plasma");
        Eq("label EMD not EMDlauncher",
            Call(labels, "LabelText", "player_gun",
                "EMDlauncher", "EMD", null), "EMD");
        Eq("label Super Laser",
            Call(labels, "LabelText", "super_laser",
                "SuperLaser", "Super Laser", null),
            "Super Laser");
        Eq("label Impact Mortar",
            Call(labels, "LabelText", "player_secondary",
                "Mortar", null, "Impact Mortar"),
            "Impact Mortar");
        Eq("label Napalm Rocket",
            Call(labels, "LabelText", "player_secondary",
                "Napalmrocket", null, "Napalm Rocket"),
            "Napalm Rocket");
        Eq("label Black Shark",
            Call(labels, "LabelText", "player_secondary",
                "Blackshark", null, "Black Shark"),
            "Black Shark");
        Eq("label pack keeps D3 name",
            Call(labels, "LabelText", "player_secondary",
                "4packConc", null, "Concussion"), "4packConc");
        Eq("label powerup D3 name",
            Call(labels, "LabelText", "pickup", "Energy",
                null, null), "Energy");

        // --- museum labels: fade/font pure bounds ---
        Eq("alpha near", Call(labels, "LabelAlpha", 5f), 1f);
        Eq("alpha far", Call(labels, "LabelAlpha", 100f), 0f);
        object mid = Call(labels, "LabelAlpha", 48f);
        Eq("alpha mid in (0,1)",
            mid != null && (float)mid > 0f && (float)mid < 1f,
            true);
        Eq("font close", Call(labels, "LabelFontSize", 4f), 17);
        Eq("font far", Call(labels, "LabelFontSize", 40f), 13);

        // --- poc decision still museum/campaign/unbound ---
        Eq("poc decision museum",
            Call(poc, "PocBundleDecision", true, false),
            "load");
        Eq("poc decision campaign",
            Call(poc, "PocBundleDecision", true, true),
            "skip-already-loaded");
        Eq("poc decision unbound",
            Call(poc, "PocBundleDecision", false, false),
            "skip-unbound");

        Console.WriteLine("FAILS " + s_fails);
        return s_fails == 0 ? 0 : 1;
    }
}
