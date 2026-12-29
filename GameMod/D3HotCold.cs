using System;

namespace GameMod
{
    // Dec 29 2026 Bundle B (clean-room spec): hot/cold
    // scan separation. Whole-table per-tick scans
    // (EntityDistanceGate entries+renderer states,
    // LightBudget entries; Room79 class) become a
    // compact hot index walked in bounded chunks per
    // frame; cold full records are touched only for
    // entries in the current chunk. Full cycle is
    // bounded: ceil(n/chunk) frames.
    public static class D3HotCold
    {
        public const int kEntityChunk = 128;
        public const int kLightChunk = 256;

        internal static long s_entityScanned;
        internal static long s_lightScanned;
        internal static int s_entityMaxChunk;
        internal static int s_lightMaxChunk;
        internal static int s_entityTotal;
        internal static int s_lightTotal;

        // Pure decisions (harness).
        public static int ChunkCount(int n, int chunk)
        {
            if (n <= 0) return 0;
            if (chunk <= 0) return int.MaxValue;
            return (n + chunk - 1) / chunk;
        }
        // Bounded iff per-frame scan << table and cycle
        // completes in a small frame bound.
        public static bool ScanBounded(int n, int chunk)
        {
            return chunk > 0 && chunk < n &&
                ChunkCount(n, chunk) <= 64;
        }
        public static int CycleFrames(int n, int chunk)
        { return ChunkCount(n, chunk); }

        internal static void NoteEntityChunk(int scanned,
            int total)
        {
            s_entityScanned += scanned;
            s_entityTotal = total;
            if (scanned > s_entityMaxChunk)
                s_entityMaxChunk = scanned;
        }
        internal static void NoteLightChunk(int scanned,
            int total)
        {
            s_lightScanned += scanned;
            s_lightTotal = total;
            if (scanned > s_lightMaxChunk)
                s_lightMaxChunk = scanned;
        }
        internal static string SummaryString()
        {
            return " hotcold[entity " + s_entityMaxChunk +
                "/" + s_entityTotal + " perF cycleF=" +
                CycleFrames(s_entityTotal, kEntityChunk) +
                " light " + s_lightMaxChunk + "/" +
                s_lightTotal + " perF cycleF=" +
                CycleFrames(s_lightTotal, kLightChunk) +
                "]";
        }
    }
}
