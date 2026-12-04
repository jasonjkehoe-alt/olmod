// verify_fire_room_harness.cs -- drive the REAL compiled GameMod.dll's
// FireDamagePatch zone math (ComputeZone / IsInZone / IsInColumn) with the
// jet positions from the live .sp. Proves the shipped zone geometry: the
// centroid + radius covering the outermost jet + margin, the midpoints
// between jets now HOT (the old per-jet gap is closed), and the
// inside/outside/above/below boundaries.
//
// Usage:
//   harness.exe <GameMod.dll> <Overload_Managed_Dir> <Extra_Dep_Dir> "<x,y,z;x,y,z;...>"
// Compile: csc /nologo /reference:<Managed>\UnityEngine.CoreModule.dll /out:harness.exe verify_fire_room_harness.cs
// Exit 0 iff every case passes. Prints SUMMARY: pass=N fail=M.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

public static class FireRoomHarness
{
    static int s_pass = 0;
    static int s_fail = 0;

    static void Check(bool ok, string label)
    {
        if (ok) { s_pass++; Console.WriteLine("  [PASS] " + label); }
        else { s_fail++; Console.WriteLine("  [FAIL] " + label); }
    }

    static bool Near(float a, float b, float tol) { return Math.Abs(a - b) <= tol; }

    static int Main(string[] args)
    {
        if (args.Length < 4)
        {
            Console.WriteLine("usage: harness.exe <GameMod.dll> <Overload_Managed_Dir> <Extra_Dep_Dir> \"<x,y,z;x,y,z;...>\"");
            return 1;
        }
        string dllPath = Path.GetFullPath(args[0]);
        string managedDir = Path.GetFullPath(args[1]);
        string extraDir = Path.GetFullPath(args[2]);
        string dllDir = Path.GetDirectoryName(dllPath);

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
        Type fd = gameMod.GetType("GameMod.FireDamagePatch");
        if (fd == null) { Console.WriteLine("[FAIL] GameMod.FireDamagePatch missing"); return 1; }

        // --- consts off the built DLL (never hardcoded) ---
        float zoneMargin = (float)fd.GetField("kZoneMargin").GetRawConstantValue();
        float height = (float)fd.GetField("kDamageHeight").GetRawConstantValue();
        float dmg = (float)fd.GetField("kDamagePerTick").GetRawConstantValue();
        float tick = (float)fd.GetField("kTickInterval").GetRawConstantValue();
        int idx = (int)fd.GetField("kFlamePropIndex").GetRawConstantValue();
        Console.WriteLine("consts from DLL: index=" + idx + " height=" + height + " dmg/tick=" + dmg + " tick=" + tick + "s margin=" + zoneMargin);
        Check(idx == 3, "kFlamePropIndex == 3");
        Check(Near(height, 12f, 0.001f), "kDamageHeight == 12.0");
        Check(Near(dmg, 6f, 0.001f), "kDamagePerTick == 6.0 (Jason 3x tuning)");
        Check(Near(tick, 0.5f, 0.001f), "kTickInterval == 0.5");
        Check(Near(zoneMargin, 2f, 0.001f), "kZoneMargin == 2.0");
        Check(fd.GetField("kDamageRadius") == null, "kDamageRadius GONE (per-jet columns superseded)");

        MethodInfo computeZone = fd.GetMethod("ComputeZone");
        MethodInfo isInZone = fd.GetMethod("IsInZone");
        MethodInfo isInColumn = fd.GetMethod("IsInColumn");
        Check(computeZone != null, "ComputeZone present");
        Check(isInZone != null, "IsInZone present");
        Check(isInColumn != null, "IsInColumn present");
        if (computeZone == null || isInZone == null || isInColumn == null)
        {
            Console.WriteLine("SUMMARY: pass=" + s_pass + " fail=" + s_fail);
            return 1;
        }

        // --- jets from the args (live .sp, never hardcoded) ---
        List<Vector3> jets = new List<Vector3>();
        foreach (string part in args[3].Split(';'))
        {
            string[] c = part.Split(',');
            jets.Add(new Vector3(float.Parse(c[0]), float.Parse(c[1]), float.Parse(c[2])));
        }
        Console.WriteLine("jets: " + jets.Count);
        for (int i = 0; i < jets.Count; i++)
            Console.WriteLine("  jet" + i + " " + jets[i]);
        Check(jets.Count == 4, "exactly 4 flame jets");

        // --- ComputeZone on the shipped code ---
        object[] czArgs = new object[] { jets, null, null };
        bool ok = (bool)computeZone.Invoke(null, czArgs);
        Vector3 center = (Vector3)czArgs[1];
        float radius = (float)czArgs[2];
        Check(ok, "ComputeZone returns true for 4 jets");
        Console.WriteLine("zone center=(" + center.x.ToString("F3") + ", " + center.y.ToString("F3") + ", " + center.z.ToString("F3") + ") radius=" + radius.ToString("F3"));

        // Independent expectations (computed here from the same jets):
        float sx = 0, sy = 0, sz = 0;
        foreach (Vector3 j in jets) { sx += j.x; sy += j.y; sz += j.z; }
        Vector3 expectCenter = new Vector3(sx / jets.Count, sy / jets.Count, sz / jets.Count);
        float maxDist = 0;
        foreach (Vector3 j in jets)
        {
            float dx = j.x - expectCenter.x, dz = j.z - expectCenter.z;
            float d = (float)Math.Sqrt(dx * dx + dz * dz);
            if (d > maxDist) maxDist = d;
        }
        float expectRadius = maxDist + zoneMargin;
        Console.WriteLine("expected center=" + expectCenter + " maxJetDist=" + maxDist.ToString("F3") + " radius=" + expectRadius.ToString("F3"));
        Check(Near(center.x, expectCenter.x, 0.01f) && Near(center.y, expectCenter.y, 0.01f) && Near(center.z, expectCenter.z, 0.01f),
            "zone center == jet centroid");
        Check(Near(radius, expectRadius, 0.01f), "zone radius == maxJetDist + margin");

        // --- IsInZone cases on the shipped code ---
        Func<Vector3, bool> inZone = delegate(Vector3 p)
        {
            return (bool)isInZone.Invoke(null, new object[] { p, center, radius, height });
        };
        float midY = center.y + 6.0f;
        Check(inZone(new Vector3(center.x, midY, center.z)), "zone centre mid-height: HOT");
        for (int i = 0; i < jets.Count; i++)
        {
            Vector3 j = jets[i];
            Check(inZone(new Vector3(j.x, midY, j.z)), "jet" + i + " centre mid-height: HOT");
            Check(inZone(new Vector3(j.x, j.y, j.z)), "jet" + i + " centre at base: HOT");
            Check(!inZone(new Vector3(j.x, j.y - 0.1f, j.z)), "jet" + i + " 0.1m below base: cold");
            Check(inZone(new Vector3(j.x, j.y + 11.9f, j.z)), "jet" + i + " base+11.9m: HOT");
            Check(!inZone(new Vector3(j.x, j.y + 12.1f, j.z)), "jet" + i + " base+12.1m (above zone): cold");
        }
        // The old gap is closed: midpoints between jets are HOT now.
        for (int a = 0; a < jets.Count; a++)
        {
            for (int b = a + 1; b < jets.Count; b++)
            {
                Vector3 mid = new Vector3((jets[a].x + jets[b].x) / 2, midY, (jets[a].z + jets[b].z) / 2);
                Check(inZone(mid), "midpoint jets " + a + "-" + b + ": HOT (gap closed)");
            }
        }
        // Boundary bracket: just inside / just outside the zone radius.
        Check(inZone(new Vector3(center.x + radius - 0.01f, midY, center.z)), "radius-0.01 inside: HOT");
        Check(!inZone(new Vector3(center.x + radius + 0.01f, midY, center.z)), "radius+0.01 outside: cold");
        Check(!inZone(new Vector3(center.x, midY, center.z + radius + 0.01f)), "radius+0.01 in +Z: cold");
        // Far away / elsewhere.
        Check(!inZone(new Vector3(530f, 50f, 600f)), "room centre far from jets (530,50,600): cold");
        Check(!inZone(new Vector3(530f, 44f, 637f)), "below jets (530,44,637): cold");
        // IsInColumn agrees with IsInZone on the zone center (the zone IS one column).
        Check((bool)isInColumn.Invoke(null, new object[] { new Vector3(center.x, midY, center.z), center, radius, height }),
            "IsInColumn(centre, zone) agrees with IsInZone");
        Check(!(bool)isInColumn.Invoke(null, new object[] { new Vector3(center.x + radius + 0.5f, midY, center.z), center, radius, height }),
            "IsInColumn(outside, zone) agrees with IsInZone");
        // Degenerate: ComputeZone with no bases returns false.
        object[] emptyArgs = new object[] { new List<Vector3>(), null, null };
        bool emptyOk = (bool)computeZone.Invoke(null, emptyArgs);
        Check(!emptyOk, "ComputeZone([]) returns false");
        // Single jet: center == that jet, radius == margin.
        List<Vector3> one = new List<Vector3>();
        one.Add(jets[0]);
        object[] oneArgs = new object[] { one, null, null };
        bool oneOk = (bool)computeZone.Invoke(null, oneArgs);
        Vector3 oneCenter = (Vector3)oneArgs[1];
        float oneRadius = (float)oneArgs[2];
        Check(oneOk && Near(oneCenter.x, jets[0].x, 0.01f) && Near(oneCenter.z, jets[0].z, 0.01f) && Near(oneRadius, zoneMargin, 0.01f),
            "ComputeZone([jet0]): center==jet0, radius==margin");

        Console.WriteLine("SUMMARY: pass=" + s_pass + " fail=" + s_fail);
        return s_fail == 0 ? 0 : 1;
    }
}
