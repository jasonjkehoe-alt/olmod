using System;
using System.Reflection;

// Harness: Dec 22 2026 save-compat (Jason L3 dome save).
// Drives the exact built GameMod.dll D3SaveIdentity pure
// decisions: slot newest-wins, filename parse, identity
// per-record degrade. Bad control = live DLL 330ece86
// (D3SaveIdentity absent -> FAIL).
class Harness
{
    static int fails;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) fails++;
    }

    static int Main(string[] args)
    {
        string dll = args[0];
        string newton = args[1];
        Assembly.LoadFrom(newton);
        Assembly asm = Assembly.LoadFrom(dll);
        Type t = asm.GetType("GameMod.D3SaveIdentity");
        Check("D3SaveIdentity present", t != null);
        if (t == null)
        {
            Console.WriteLine("FAILS: " + fails);
            return 1;
        }
        MethodInfo replace = t.GetMethod("ShouldReplaceSlot",
            BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo parseName = t.GetMethod(
            "ParseSaveFileName",
            BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo parseId = t.GetMethod("ParseIdentity",
            BindingFlags.Static | BindingFlags.NonPublic);
        Check("pure methods present",
            replace != null && parseName != null &&
            parseId != null);

        // Jason's real slot-1 files: Nov 13 L1 must not
        // shadow Dec 22 L3 dome; enumeration order either
        // way, newest ticks wins.
        long dome = 639335636452568249L;
        long nov13 = 639301612853455469L;
        Check("newer replaces older",
            (bool)replace.Invoke(null,
                new object[] { nov13, dome }));
        Check("older does not replace newer",
            !(bool)replace.Invoke(null,
                new object[] { dome, nov13 }));
        Check("tie keeps incumbent",
            !(bool)replace.Invoke(null,
                new object[] { dome, dome }));

        object[] pa = new object[] {
            "1;d3_campaign;d3_sp_level03;0;" + dome, 0, 0L };
        bool ok = (bool)parseName.Invoke(null, pa);
        Check("parse dome filename",
            ok && (int)pa[1] == 1 && (long)pa[2] == dome);
        object[] pb = new object[] { "secret", 0, 0L };
        Check("parse rejects secret.dat",
            !(bool)parseName.Invoke(null, pb));
        object[] pc = new object[] { "x;y;z", 0, 0L };
        Check("parse rejects malformed",
            !(bool)parseName.Invoke(null, pc));

        // Identity parse: good record.
        Assembly nj = Assembly.LoadFrom(newton);
        Type jobjT = nj.GetType("Newtonsoft.Json.Linq.JObject");
        MethodInfo jparse = jobjT.GetMethod("Parse",
            new Type[] { typeof(string) });
        object good = jparse.Invoke(null, new object[] {
            "{\"level\":\"d3_sp_level03\",\"quad\":true," +
            "\"afterburner\":true,\"gunboy\":2," +
            "\"prim_owned\":[true,false,true]," +
            "\"prim_ammo\":[0,0,50],\"prim_selected\":2," +
            "\"sec_owned\":[true],\"sec_ammo\":[4]," +
            "\"sec_selected\":0,\"counters\":[1,2,3,4]}" });
        object id = parseId.Invoke(null,
            new object[] { good });
        Check("identity parses", id != null);
        Type idT = id.GetType();
        Check("identity quad+afterburner",
            (bool)idT.GetField("Quad").GetValue(id) &&
            (bool)idT.GetField("Afterburner").GetValue(id));
        Check("identity gunboy+selected",
            (int)idT.GetField("Gunboy").GetValue(id) == 2 &&
            (int)idT.GetField("PrimSelected").GetValue(id)
                == 2);
        Check("identity no skipped fields",
            (int)idT.GetField("SkippedFields").GetValue(id)
                == 0);

        // Per-record degrade: bad fields skipped alone,
        // good fields still apply, never null/refused.
        object bad = jparse.Invoke(null, new object[] {
            "{\"level\":\"d3_sp_level03\",\"quad\":\"yes\"," +
            "\"afterburner\":true,\"gunboy\":\"many\"," +
            "\"prim_owned\":[true,\"x\",true]," +
            "\"prim_ammo\":\"lots\"}" });
        object id2 = parseId.Invoke(null,
            new object[] { bad });
        Check("malformed identity still parses", id2 != null);
        Check("good field survives bad neighbours",
            (bool)idT.GetField("Afterburner").GetValue(id2));
        Check("bad fields counted skipped",
            (int)idT.GetField("SkippedFields").GetValue(id2)
                >= 3);
        bool[] po = (bool[])idT.GetField("PrimOwned")
            .GetValue(id2);
        Check("bad array element skipped alone",
            po != null && po.Length == 3 && po[0] && po[2]);

        // Absent identity (pre-fix save): null, derivation
        // only -- not a refusal.
        object id3 = parseId.Invoke(null,
            new object[] { null });
        Check("absent identity -> null (derivation only)",
            id3 == null);

        // d3boost grant surface exists.
        Type ab = asm.GetType("GameMod.AfterburnerPickup");
        Check("d3boost DevGrantCommand present",
            ab != null && ab.GetMethod("DevGrantCommand",
                BindingFlags.Static |
                BindingFlags.NonPublic) != null);

        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
