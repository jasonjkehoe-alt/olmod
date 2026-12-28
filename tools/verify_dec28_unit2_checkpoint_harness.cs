using System;
using System.Reflection;

// Dec 28 2026 unit2 checkpoint harness (S3-S5).
// Drives exact DLL pure decisions + consumer
// presence. Bad control = live A94BCCEC (no S3-S5
// sections, gate can REFUSE_LOUD) must FAIL;
// staged must PASS. Engine checkpoint proof
// (scratch profile load/re-save/reload + log
// [D3Reconcile] section lines) is the flight
// brief in dec28-unit2-saveload-s345.md; this
// harness is the offline gate for it.
class Harness
{
    static int fails;
    static BindingFlags bf = BindingFlags.Static |
        BindingFlags.NonPublic | BindingFlags.Public |
        BindingFlags.Instance;
    static Assembly asm;
    static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") +
            name);
        if (!cond) fails++;
    }
    static Type T(string n)
    {
        Type t = asm.GetType("GameMod." + n);
        Check(n + " present", t != null);
        return t;
    }
    static MethodInfo M(Type t, string n)
    {
        if (t == null) return null;
        MethodInfo m = t.GetMethod(n, bf);
        Check(t.Name + "." + n + " present", m != null);
        return m;
    }
    static object Call(MethodInfo m, params object[] a)
    {
        return m == null ? null : m.Invoke(null, a);
    }
    static int Main(string[] args)
    {
        asm = Assembly.LoadFrom(args[0]);
        Type core = T("D3SaveSectionsCore");
        if (core != null)
        {
            MethodInfo rel = M(core, "RelRemain");
            Check("rel sentinel -1",
                (float)Call(rel, -1f, 100f) == -1f);
            Check("rel clamp 0",
                (float)Call(rel, 90f, 100f) == 0f);
            Check("rel 12.5",
                (float)Call(rel, 112.5f, 100f) == 12.5f);
            MethodInfo abs = M(core, "AbsFromRemain");
            Check("abs sentinel",
                (float)Call(abs, -1f, 100f) == -1f);
            Check("abs roundtrip",
                (float)Call(abs, 12.5f, 100f) == 112.5f);
            MethodInfo cap = M(core, "CapDone");
            // S3 checkpoint: Produced=cap-1, one more
            // spawn, cap holds across reload.
            Check("cap-1 not done",
                !(bool)Call(cap, 4, 0, 5));
            Check("cap reached done (no re-farm)",
                (bool)Call(cap, 5, 0, 5));
            Check("cap stock+powerup",
                (bool)Call(cap, 2, 3, 5));
            Check("cap 0 = uncapped",
                !(bool)Call(cap, 99, 99, 0));
            MethodInfo clamp = M(core, "ClampFrac");
            Check("frac clamp hi",
                (float)Call(clamp, 1.7f) == 1f);
            Check("frac NaN 0",
                (float)Call(clamp, float.NaN) == 0f);
            MethodInfo ds = M(core, "DoorStateFor");
            Check("door state keep",
                (int)Call(ds, 0.5f, 3) == 3);
            Check("door state derive open",
                (int)Call(ds, 1f, 9) == 2);
            Check("door state derive closed",
                (int)Call(ds, 0f, -1) == 0);
            MethodInfo pk = M(core, "PhaseKnown");
            Check("phase known",
                (bool)Call(pk, "Carry",
                    "Idle,Carry,Dropping"));
            Check("phase unknown rejected",
                !(bool)Call(pk, "Bogus",
                    "Idle,Carry,Dropping"));
            MethodInfo ck = M(core, "CommandKnown");
            Check("command F4 1..8",
                (bool)Call(ck, 1) && (bool)Call(ck, 8));
            Check("command wheel 101..104",
                (bool)Call(ck, 104));
            Check("command 9 rejected",
                !(bool)Call(ck, 9));
            MethodInfo enc = M(core, "LootEncode");
            MethodInfo dec = M(core, "LootDecodeOk");
            string s = (string)Call(enc, 1, 13, 7,
                2.5f, "Homing");
            object[] a = new object[] { s, 0, 0, 0 };
            bool ok = dec != null &&
                (bool)dec.Invoke(null, a);
            Check("loot roundtrip kind/id/amount",
                ok && (int)a[1] == 1 &&
                (int)a[2] == 13 && (int)a[3] == 7);
            object[] b = new object[] { "x,y", 0, 0, 0 };
            Check("loot bad rejected",
                dec != null &&
                !(bool)dec.Invoke(null, b));
            MethodInfo sv = M(core, "SectionVerdict");
            Check("missing section degraded not refuse",
                ((string)Call(sv, false, 0, 0))
                    .Contains("degraded=1"));
            Check("section verdict counts",
                (string)Call(sv, true, 3, 1) ==
                    "restored=3 degraded=1");
            MethodInfo key = M(core, "Key");
            Check("key stable",
                (string)Call(key, "Matcen1", 1.04f,
                    2f, 3f) ==
                (string)Call(key, "Matcen1", 1.01f,
                    2f, 3f));
        }
        // Soft-compat gate: never REFUSE (Slot 1).
        Type sc = T("D3SaveStateCore");
        if (sc != null)
        {
            MethodInfo ev = M(sc, "EvaluateCompatibility");
            if (ev != null)
            {
                string[][] cases = new string[][] {
                    // name, saveLevel, saveSp, saveSrc,
                    // saveScale, saveManifest, liveValid
                    new string[] { "exact", "d3_sp_level03",
                        "aa", "src", "0.2", "man", "1" },
                    new string[] { "legacy", "", "", "",
                        "0", "", "1" },
                    new string[] { "manifest", "d3_sp_level03",
                        "bb", "src", "0.2", "other", "1" },
                    new string[] { "source", "d3_sp_level03",
                        "bb", "other", "0.2", "man", "1" },
                    new string[] { "scale", "d3_sp_level03",
                        "bb", "src", "0.25", "man", "1" },
                    new string[] { "level", "d3_sp_level99",
                        "bb", "src", "0.2", "man", "1" },
                    new string[] { "sidecar-invalid",
                        "d3_sp_level03", "bb", "src",
                        "0.2", "man", "0" },
                };
                foreach (string[] c in cases)
                {
                    bool hasState = c[0] != "legacy";
                    string v = (string)ev.Invoke(null,
                        new object[] {
                            c[1], c[2], c[3],
                            double.Parse(c[4]), c[5],
                            100, 10, 5, 6,
                            "d3_sp_level03", "aa", "src",
                            0.2, "man", 100, 10, 5, 6,
                            hasState, false,
                            c[6] == "1", "test" });
                    Check("gate never refuse: " + c[0] +
                        " -> " + v.Split('|')[0],
                        !v.StartsWith("REFUSE"));
                }
            }
        }
        // Consumer sections present.
        string[] consumers = new string[] {
            "MatcenProduction", "MatcenD3Consumer",
            "ThiefSteal", "CircularDoorPatch",
            "ForcefieldGates", "RescueChain",
            "VatChain", "LightningChain",
            "GlassGuard" };
        foreach (string n in consumers)
        {
            Type t = T(n);
            M(t, "SnapshotJson");
            M(t, "RestoreJson");
        }
        Type gb = T("GuideBotCommands");
        M(gb, "RestoreCommand");
        M(gb, "ResetForLevel");
        Check("GuideBotCommands.LastCommand present",
            gb != null && gb.GetProperty("LastCommand",
                bf) != null);
        Type ss = T("D3SaveState");
        M(ss, "ApplySections");
        Console.WriteLine("FAILS: " + fails);
        return fails == 0 ? 0 : 1;
    }
}
