// Reflection harness for tools/verify_console_buildoverlay_nre.py
// (Wave 1D, Dec 13, 2026). Drives the SHIPPED D3Sidecar.Get()
// offline with fake level state (same pattern as the dataclaw
// harness), prints every scripted_lighting record as the shipped
// parser produced it, then drives the shipped pure selection /
// geometry / schedule helpers in FaceSwapScheduleMath when the
// DLL has them (live pre-fix DLL: MISSING -- the control).
// BuildOverlay itself is NOT called offline: it logs via
// UnityEngine.Debug.Log and touches Shader/Renderer icalls,
// which throw SecurityException outside the player (probed).
// Args: <GameMod.dll> <levelName> <levelFilePath> <segmentCount>
using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using Overload;
using UnityEngine;

public static class VerifyConsoleBuildOverlayNreHarness
{
    private const string Managed =
        @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed";
    private const BindingFlags Flags =
        BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Static | BindingFlags.Instance;
    private static string s_dllDir;

    private static Assembly Resolve(object sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name + ".dll";
        foreach (string dir in new string[] { s_dllDir,
                     @"C:\Users\admin\olmod\GameMod", Managed })
        {
            if (string.IsNullOrEmpty(dir)) continue;
            string path = Path.Combine(dir, name);
            if (File.Exists(path))
            {
                try { return Assembly.LoadFrom(path); } catch { }
            }
        }
        return null;
    }

    private static void SetProp(object obj, string name, object value)
    {
        obj.GetType().GetProperty(name, Flags).SetValue(obj, value, null);
    }

    private static object Get(object obj, string name)
    {
        FieldInfo f = obj.GetType().GetField(name, Flags);
        return f == null ? null : f.GetValue(obj);
    }

    private static string S(object v)
    {
        return v == null ? "<null>" : v.ToString();
    }

    public static int Main(string[] args)
    {
        s_dllDir = Path.GetDirectoryName(args[0]);
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        return Run(args);
    }

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        string dll = args[0];
        Assembly asm = Assembly.LoadFrom(dll);
        Type sidecarType = asm.GetType("GameMod.D3Sidecar");
        Type mathType = asm.GetType("GameMod.FaceSwapScheduleMath");
        Console.WriteLine("TYPE sidecar=" + (sidecarType != null) +
            " math=" + (mathType != null));
        MethodInfo isRec = mathType == null ? null :
            mathType.GetMethod("IsFaceSwapConsumerRecord", Flags);
        MethodInfo hasGeo = mathType == null ? null :
            mathType.GetMethod("HasOverlayGeometry", Flags);
        Console.WriteLine("HELPER IsFaceSwapConsumerRecord=" +
            (isRec != null) + " HasOverlayGeometry=" + (hasGeo != null));

        // Synthetic selector/geometry cases (shipped pure code).
        if (isRec != null)
        {
            object[][] cases = new object[][] {
                new object[] { "room_fog", true },
                new object[] { "face_texture_swap", true },
                new object[] { "face_texture_swap", false },
                new object[] { "future_kind", true },
                new object[] { null, true },
                new object[] { "", true },
                new object[] { "placed_object_light", true },
            };
            foreach (object[] c in cases)
                Console.WriteLine("SEL kind=" + S(c[0]) + " active=" +
                    c[1] + " -> " + isRec.Invoke(null, c));
        }
        if (hasGeo != null)
        {
            object[][] cases = new object[][] {
                new object[] { 4, 4, 5, 1f },
                new object[] { -1, -1, 0, 0f },
                new object[] { 2, 2, 1, 1f },
                new object[] { 4, 3, 1, 1f },
                new object[] { 4, 4, 0, 1f },
                new object[] { 4, 4, 1, 0f },
                new object[] { 3, 3, 1, 0.5f },
            };
            foreach (object[] c in cases)
                Console.WriteLine("GEO v=" + c[0] + " u=" + c[1] +
                    " s=" + c[2] + " n=" + c[3] + " -> " +
                    hasGeo.Invoke(null, c));
        }
        // Schedule math regression (console stage timing/scroll).
        if (mathType != null)
        {
            MethodInfo stageAt = mathType.GetMethod("StageIndexAt", Flags);
            MethodInfo scroll = mathType.GetMethod("ScrollOffset", Flags);
            float[] at = new float[] { 0f, 6f, 12f, 18f, 22f };
            foreach (float t in new float[] { -1f, 0f, 5.9f, 6f, 21f, 22f, 100f })
                Console.WriteLine("STAGE t=" + t.ToString(CultureInfo.InvariantCulture) +
                    " -> " + stageAt.Invoke(null, new object[] { at, t }));
            Console.WriteLine("SCROLL slideV1 speed1 t0.25 -> " +
                ((float)scroll.Invoke(null, new object[] { 0f, 1f, 0.25f })).ToString("R", CultureInfo.InvariantCulture) +
                "," + ((float)scroll.Invoke(null, new object[] { 1f, 1f, 0.25f })).ToString("R", CultureInfo.InvariantCulture));
            Console.WriteLine("SCROLL wrap t1.25 -> " +
                ((float)scroll.Invoke(null, new object[] { 1f, 1f, 1.25f })).ToString("R", CultureInfo.InvariantCulture));
        }

        // Fake level state -> shipped parser on the real live pair.
        System.Runtime.CompilerServices.RuntimeHelpers
            .RunClassConstructor(typeof(GameManager).TypeHandle);
        System.Runtime.CompilerServices.RuntimeHelpers
            .RunClassConstructor(typeof(GameplayManager).TypeHandle);
        LevelInfo levelInfo = (LevelInfo)FormatterServices
            .GetUninitializedObject(typeof(LevelInfo));
        SetProp(levelInfo, "FileName", args[1]);
        SetProp(levelInfo, "FilePath", args[2]);
        SetProp(levelInfo, "ZipPath", null);
        SetProp(levelInfo, "IsAddOn", true);
        typeof(GameplayManager).GetField("m_level_info", Flags)
            .SetValue(null, levelInfo);
        int segmentCount = int.Parse(args[3]);
        LevelData levelData = (LevelData)FormatterServices
            .GetUninitializedObject(typeof(LevelData));
        FieldInfo geometryField = typeof(LevelData).GetField("m_geometry", Flags);
        object geometry = FormatterServices
            .GetUninitializedObject(geometryField.FieldType);
        FieldInfo segMember = geometryField.FieldType.GetField("Segments", Flags);
        segMember.SetValue(geometry, Array.CreateInstance(
            segMember.FieldType.GetElementType(), segmentCount));
        geometryField.SetValue(levelData, geometry);
        FieldInfo numSegField = typeof(LevelData).GetField("NumSegments", Flags);
        if (numSegField != null) numSegField.SetValue(levelData, segmentCount);
        FieldInfo cachedPtr = typeof(UnityEngine.Object).GetField("m_CachedPtr", Flags);
        if (cachedPtr != null) cachedPtr.SetValue(levelData, new IntPtr(1));
        GameManager.m_level_data = levelData;

        System.Collections.Generic.List<string> logs =
            new System.Collections.Generic.List<string>();
        Action<string> sink = delegate(string m) { logs.Add(m); };
        FieldInfo sinkField = sidecarType.GetField("LogSink", Flags);
        if (sinkField != null) sinkField.SetValue(null, sink);

        object data = null; string threw = null;
        try { data = sidecarType.GetMethod("Get", Flags).Invoke(null, null); }
        catch (Exception ex) { threw = ex.ToString(); }
        Console.WriteLine("THREW " + (threw != null));
        if (threw != null) Console.WriteLine("THREW_DETAIL " + threw);
        Console.WriteLine("DATA null=" + (data == null));
        if (data == null) { Console.WriteLine("DONE"); return 0; }

        foreach (string listName in new string[] {
                     "Consoles", "Claws", "ScriptedLighting" })
        {
            IList list = Get(data, listName) as IList;
            Console.WriteLine("COUNT " + listName + "=" +
                (list == null ? -1 : list.Count));
        }
        IList recs = Get(data, "ScriptedLighting") as IList;
        for (int i = 0; i < recs.Count; i++)
        {
            object rec = recs[i];
            Array verts = Get(rec, "FaceVerts") as Array;
            Array uvs = Get(rec, "FaceUvs") as Array;
            IList stages = Get(rec, "Stages") as IList;
            IList fogStages = Get(rec, "FogStages") as IList;
            IList fogRooms = Get(rec, "FogRooms") as IList;
            Vector3 normal = (Vector3)Get(rec, "FaceNormal");
            string stageLabels = "";
            if (stages != null)
                foreach (object st in stages)
                    stageLabels += ((float)Get(st, "AtS")).ToString(
                        CultureInfo.InvariantCulture) + "s:" +
                        S(Get(st, "Texture")) + ",";
            Console.WriteLine("REC " + i +
                " kind=" + S(Get(rec, "Kind")) +
                " active=" + S(Get(rec, "ConsumerActive")) +
                " trigger=" + S(Get(rec, "TriggerName")) +
                " room=" + S(Get(rec, "RoomNum")) +
                " face=" + S(Get(rec, "Face")) +
                " initial=" + S(Get(rec, "InitialTexture")) +
                " verts=" + (verts == null ? -1 : verts.Length) +
                " uvs=" + (uvs == null ? -1 : uvs.Length) +
                " stages=" + (stages == null ? -1 : stages.Count) +
                " fogStages=" + (fogStages == null ? -1 : fogStages.Count) +
                " fogRooms=" + (fogRooms == null ? -1 : fogRooms.Count) +
                " normalSqr=" + normal.sqrMagnitude.ToString(
                    "R", CultureInfo.InvariantCulture) +
                " stageLabels=" + stageLabels);
            if (isRec != null)
                Console.WriteLine("RECSEL " + i + " -> " + isRec.Invoke(
                    null, new object[] { Get(rec, "Kind"),
                                          Get(rec, "ConsumerActive") }));
            if (hasGeo != null)
                Console.WriteLine("RECGEO " + i + " -> " + hasGeo.Invoke(
                    null, new object[] {
                        verts == null ? -1 : verts.Length,
                        uvs == null ? -1 : uvs.Length,
                        stages == null ? -1 : stages.Count,
                        normal.sqrMagnitude }));
        }
        Console.WriteLine("DONE");
        return 0;
    }
}
