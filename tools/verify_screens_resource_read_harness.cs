// Runtime read harness for the screens frame-resource fix (Nov 28, 2026).
// Loads the real built GameMod.dll, opens each embedded frame PNG via
// GetManifestResourceStream, and reads it with the EXACT loop shipped in
// GameMod/TextureMotionManager.cs LoadFrameTexture (fixed mode) -- plus a
// buggy mode that runs the OLD loop (no 'read += n') as a control: the
// control must reproduce the flight log's short read (0/N), proving this
// harness can see the bug it is meant to catch.
// Usage: harness.exe <dll-path> <out-dir> <fixed|buggy>
// Prints one line per frame:
//   FRAME <resName> length=<L> read=<R> md5=<md5 of the first R bytes>
// Exit 0 on completion (the verifier judges the read counts); exit 2 if
// a resource is missing; exit 1 on any other failure.
using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

public static class ResourceReadHarness
{
    private static readonly string[] Frames = new string[]
    {
        "datapani_frame1", "datapani_frame2", "datapani_frame3",
        "pillar_frame1", "pillar_frame2", "pillar_frame3", "pillar_frame4",
        "pillar_frame5", "pillar_frame6", "pillar_frame7"
    };

    // Mirror of the shipped read loop (fixed). Keep in sync with
    // TextureMotionManager.cs -- the verifier compares the text.
    private static int ReadAll(Stream stream, byte[] bytes)
    {
        int read = 0;
        // BEGIN RUNTIME-READ LOOP (mirrored verbatim in GameMod/TextureMotionManager.cs -- keep in sync; the verifier checks)
        if (stream.CanSeek && stream.Position != 0)
            stream.Position = 0;
        while (read < bytes.Length)
        {
            int n = stream.Read(bytes, read, bytes.Length - read);
            if (n <= 0)
                break;
            read += n;
        }
        // END RUNTIME-READ LOOP
        return read;
    }

    // The OLD loop (Nov 28 flight bug): no 'read += n', so read stays 0
    // and every frame fails with a spurious short read (0/N).
    private static int ReadAllBuggy(Stream stream, byte[] bytes)
    {
        int read = 0;
        while (read < bytes.Length)
        {
            int n = stream.Read(bytes, read, bytes.Length - read);
            if (n <= 0)
                break;
        }
        return read;
    }

    private static string Md5(byte[] bytes, int count)
    {
        using (MD5 md5 = MD5CryptoServiceProvider.Create())
        {
            byte[] hash = md5.ComputeHash(bytes, 0, count);
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }
    }

    public static int Main(string[] args)
    {
        if (args.Length != 3)
        {
            Console.Error.WriteLine("usage: harness.exe <dll-path> <out-dir> <fixed|buggy>");
            return 2;
        }
        string dllPath = args[0];
        string outDir = args[1];
        bool fixedMode = args[2] == "fixed";
        if (!fixedMode && args[2] != "buggy")
        {
            Console.Error.WriteLine("mode must be fixed or buggy");
            return 2;
        }
        try
        {
            Directory.CreateDirectory(outDir);
            Assembly asm = Assembly.LoadFrom(dllPath);
            foreach (string frame in Frames)
            {
                string resName = "GameMod.Resources." + frame + ".png";
                using (Stream stream = asm.GetManifestResourceStream(resName))
                {
                    if (stream == null)
                    {
                        Console.WriteLine("RESOURCE_MISSING " + resName);
                        return 2;
                    }
                    byte[] bytes = new byte[stream.Length];
                    int read = fixedMode ? ReadAll(stream, bytes)
                                         : ReadAllBuggy(stream, bytes);
                    string outPath = Path.Combine(outDir, frame + ".png");
                    using (FileStream fs = new FileStream(outPath, FileMode.Create, FileAccess.Write))
                    {
                        fs.Write(bytes, 0, read);
                    }
                    Console.WriteLine("FRAME " + resName + " length=" + stream.Length + " read=" + read + " md5=" + Md5(bytes, read));
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("HARNESS ERROR: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }
}
