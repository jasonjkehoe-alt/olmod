using System;
using System.IO;
using System.Reflection;

// Harness: Dec 22 2026 cartridge/thief chain slice.
// Drives the exact built GameMod.dll pure core
// CartridgeThiefCore through the full chain
// acquire -> place -> switch -> steal -> kill ->
// reacquire, including Jason's Dec 22 out-of-order
// failures: ghosted Final Cartridge grabbed early,
// Place before Acquire, switch before place-flag,
// ghosted thief stealing, non-physical Final drop.
// Bad control = live DLL 74d2277c (core absent): FAIL.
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
    static bool B(string name, params object[] args)
    {
        object r = Call(name, args);
        return r != null && (bool)r;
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
                return File.Exists(p)
                    ? Assembly.LoadFrom(p) : null;
            };
        Assembly asm = Assembly.LoadFrom(dll);
        core = asm.GetType("GameMod.CartridgeThiefCore");
        Check("core type present", core != null);
        if (core == null)
        {
            Console.WriteLine("FAILS: " + fails);
            return 1;
        }

        // Name matching census shapes.
        Check("normalize Data Cartridge",
            (string)Call("NormalizeName",
                "Data Cartridge") == "datacartridge");
        Check("normalize Builders' Icon",
            (string)Call("NormalizeName",
                "Builders' Icon") == "buildersicon");
        Check("mission match datacartridge",
            B("MissionNameMatches", "datacartridge",
                new string[] { "Data Cartridge" },
                "Data Cartridge"));
        Check("mission match seismic",
            B("MissionNameMatches", "seismicdisruptor",
                new string[] { "Seismic Disruptor" },
                "Seismic Disruptor"));
        Check("mission no-match rg vs cartridge",
            !B("MissionNameMatches", "rgcartridge",
                new string[] { "Rgcartridge" },
                "Data Cartridge"));
        Check("mission no-match null gname",
            !B("MissionNameMatches", "datacartridge",
                new string[] { "Data Cartridge" }, null));

        // Pos choice: Original grant pos picks Original
        // (index 1), Final pos picks Final (index 0) --
        // sidecar order lists Final first.
        Check("choose Original by pos",
            (int)Call("ChooseNearestIndex",
                new float[] { 149.0f, 0.5f }) == 1);
        Check("choose Final by pos",
            (int)Call("ChooseNearestIndex",
                new float[] { 0.4f, 149.0f }) == 0);
        Check("choose none",
            (int)Call("ChooseNearestIndex",
                new float[0]) == -1);

        // Retry policy.
        foreach (string op in new string[] {
                "ghost", "hide", "cloak", "uncloak",
                "clipboard_move", "clipboard_store" })
            Check("retry keeps trying " + op,
                B("PhysicalRetryKeepsTrying", op));
        Check("retry fail-open door_lock",
            !B("PhysicalRetryKeepsTrying", "door_lock"));

        // ---- Full chain sim ----
        bool ghostedFinal = true;
        bool inInventory = false;
        bool placedFlag = false;
        bool thiefVisible = false;
        bool thiefColliders = false;
        bool thiefDead = false;

        // Early grab attempt at upload nodes: refused.
        Check("chain: ghosted Final grab refused",
            B("GhostGrantRefused", ghostedFinal));
        Check("chain: place before acquire no",
            !B("PlaceFires", inInventory, 2.0f, 30.0f));
        Check("chain: switch before place no",
            !B("SwitchFires", placedFlag));
        Check("chain: ghosted thief cannot steal",
            !B("ThiefCanSteal", thiefVisible,
                thiefColliders));

        // Acquire Original (carrier dead, unghosted):
        // grant feeds Dallas inventory, Place enables.
        Check("chain: unghosted Original grab allowed",
            !B("GhostGrantRefused", false));
        inInventory = true;
        Check("chain: place far from holder no",
            !B("PlaceFires", inInventory, 120.0f, 30.0f));
        Check("chain: place at holder fires",
            B("PlaceFires", inInventory, 2.0f, 30.0f));
        placedFlag = true;
        ghostedFinal = false; // script 48 ghost 0
        Check("chain: switch after place fires",
            B("SwitchFires", placedFlag));

        // Intro: cloak+ghost0+move, then uncloak:
        // renderers/colliders ON, steal allowed, Final
        // ghosts (stolen).
        thiefVisible = true;
        thiefColliders = true;
        ghostedFinal = true; // script 91 ghost 1
        Check("chain: uncloaked thief can steal",
            B("ThiefCanSteal", thiefVisible,
                thiefColliders));
        Check("chain: reacquire before kill no",
            !B("ReacquireFires", thiefDead, placedFlag));
        Check("chain: ghosted Final grab refused again",
            B("GhostGrantRefused", ghostedFinal));

        // Kill: Final drops physical at death pos.
        thiefDead = true;
        ghostedFinal = false; // script 87 ghost 0
        Check("chain: Final drop physical",
            B("DropIsPhysical", true, 4, 1));
        Check("chain: Final drop invisible not physical",
            !B("DropIsPhysical", true, 0, 1));
        Check("chain: Final drop trigger-off not physical",
            !B("DropIsPhysical", true, 4, 0));
        Check("chain: Final drop missing not physical",
            !B("DropIsPhysical", false, 4, 1));
        Check("chain: reacquire after kill fires",
            B("ReacquireFires", thiefDead, placedFlag));
        Check("chain: reacquire grab allowed",
            !B("GhostGrantRefused", ghostedFinal));

        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
