using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace GameMod
{
    // Matcen skin hook (Dec 2, 2026 -- matcen skinned-spawn, DLL track; see
    // docs/reports/matcen-skin-v1-2026-12-02.md and the Nov 30 investigation
    // ~/workspace/flight-video/matcen-skin-investigation-2026-11-30.md).
    //
    // Why a DLL hook at all: the matcen spawns game prefabs via
    // Resources.Load("entity_enemy_" + enemyType) -- the stock prefab, not
    // the poc bundle -- and the .sp cannot intercept Resources.Load. The
    // DLL hook AFTER spawn is the only mechanism. Spawned bots currently
    // look stock -- expected, not a bug.
    //
    // How it works:
    //   - The converter emits, per D3 prod type a level's matcens can
    //     spawn, Cmd 11 (register the base stock material, e.g.
    //     mat_recoil_1r, under a deterministic GUID from
    //     _det_guid_bytes("matcen_skin:<D3 prod>")) + Cmd 33 (embed the
    //     D3 texture) + Cmd 29 (_MainTex). Under the LIVE sign fix
    //     (CustomMaterialCloneFix.cs), the first Cmd 29 clones the stock
    //     material into m_assetDatabaseAssets[guid] -- a detached per-type
    //     clone this hook assigns to the spawned robot's renderers. This
    //     hook builds NO materials itself -- EXCEPT the real-clone fix
    //     (same as DoorSkinFix.BuildRealCloneFromStock): when Cmd 11 falls
    //     back to a green Diffuse material (the base stock name is not in
    //     ResourceDatabase.m_materials), the hook builds a real
    //     robot-shader copy from the stock material on the spawned robot
    //     itself and uses it instead.
    //   - The converter also emits <level_tag>-matcenskin.txt (CRLF, loose
    //     next to the .sp and packed in the mission zip): header
    //     MATCENSKIN_DATA, count, then one line per matcen:
    //       x,y,z|prod1|clone1hex|stock1|prod2|clone2hex|stock2
    //     (L1: 1 line -- RECOILB/RECOILB, both Squidnew, at the LIVE
    //     matcen position 738.50,54.10,451.18 -- the spawner-hide
    //     position, verified from the live .sp d5a4b849; the Nov 30
    //     investigation's 742.2097 was the PRE-hide .sp 067ddd51.)
    //     The clone GUID hex is _det_guid_bytes("matcen_skin:<D3 prod>")
    //     (lowercase hex, no dashes) -- the sidecar carries it so this
    //     hook does NOT replicate the converter's UUIDv5 derivation.
    //     The stock is the prod's base stock (mat_recoil_1r for
    //     Squidnew/RECOILB) for the real-clone fallback.
    //   - This hook reads the sidecar via Mission.LoadAddonData -- the
    //     exact DataReader.GetTextureMotionData precedent (PresetData.cs):
    //     full-path tries (loose case -> FindAddonFile reads the loose
    //     file next to the .sp when ZipPath == null) plus bare-filename
    //     tries (zip case: Mission.LoadAddonData does an exact-name zip
    //     lookup, so a full Windows path never matches a bare zip entry).
    //     Loaded ONCE per level load (PostLoadCleanup Postfix) into a
    //     dictionary; per spawn = one dict lookup + one material
    //     assignment, no file I/O.
    //
    // When (timing -- VERIFIED from Assembly-CSharp.decompiled.cs):
    //   - Robot.SpawnRobotFromMatcen (L97150) runs AFTER every mutation:
    //     SpawnNewRobotNoParent -> Start() -> PrepareForDamage populates
    //     m_materials, then the SUPER/VARIANT/MaybeReplaceShader branch.
    //     The Postfix on it is the ONLY candidate that runs after all
    //     branches. A Postfix on SpawnNewRobotNoParent runs BEFORE the
    //     super/variant branch (MakeRobotSuper would wipe the skin via
    //     m_materials.Clear() + ChangeMaterial) and is not matcen-only.
    //   - The spawned robot is found by scanning
    //     RobotManager.m_master_robot_list BACKWARDS for the last robot
    //     with m_spawned_by_matcen == matcen -- the game's own
    //     SpawnedRobotsStillAlive pattern (L105422). Safe because the
    //     Postfix runs synchronously on the same frame, single-threaded:
    //     nothing else can spawn between the Instantiate and the Postfix.
    //   - The slot (1 vs 2) is resolved from the spawned robot's actual
    //     robot_type vs the matcen's m_spawnable_robot_1/_2 (int
    //     EnemyType values) -- not the random draw.
    //
    // DESIGN DEVIATION FROM THE PINNED SPEC (forced by the decompile):
    //   The spec says the Postfix should read the clone from the injected
    //   ___m_assetDatabaseAssets. That cannot work: PostLoadCleanup's body
    //   calls ClearAllInternalBookkeeping() (L152766), which does
    //   m_assetDatabaseAssets.Clear() (L152769) -- so by the time ANY
    //   Postfix runs, the injected dictionary is EMPTY. The fix, kept as
    //   small as possible (same as DoorSkinFix): a Prefix on the SAME
    //   method snapshots the Material entries out of
    //   ___m_assetDatabaseAssets into a static dictionary BEFORE the
    //   original body clears it. DIFFERENCE from DoorSkinFix: the door
    //   hook clears its snapshot in the Postfix finally (done at load);
    //   the matcen hook KEEPS its snapshot for the level's lifetime
    //   (spawns happen over the whole level) and re-populates it fresh
    //   on each level load (the Prefix clears + re-snapshots).
    //
    // Scope v1: m_special_props == NONE only. SUPER/VARIANT spawns are
    //   left stock (log a line). L1/L2 have no SUPER/VARIANT matcens.
    //   Decisions owed by Jason (do NOT block v1): (a) SUPER/VARIANT
    //   follow-up -- skin supers as their D3 bot or leave stock-super?
    //   (b) reduced-shaders handling. v1 re-applies the current shader
    //   choice (simple vs normal) to its clones, per the investigation's
    //   scoped rule (same as MaybeReplaceShader L90298: simple shader
    //   when MenuManager.gfx_shaders_simpler == 1, skipping names
    //   starting with "fi").
    //
    // Safety (fail-open everywhere):
    //   - No sidecar / unreadable / bad header / 0 entries -> do NOTHING
    //     (stock spawns, one log line). Stock levels and stock-textured
    //     community maps never ship a matcenskin sidecar -> untouched.
    //   - A matcen whose position matches no sidecar entry within
    //     0.05 m is skipped + counted, never skinned.
    //   - A spawn whose clone GUID is missing from the snapshot is
    //     skipped + counted, never skinned.
    //   - Per spawn: only NON-fx renderers are touched (RobotHelper
    //     m_renderer_fx, the same arrays the game's own ChangeMaterial
    //     L99101 uses); fx renderers (thruster glow) are never touched.
    //   - m_materials is updated to the D3 clones (same count/order as
    //     the renderers it replaced) so the Robot's own material list
    //     stays truthful -- the VARIANT/SUPER branches are already past,
    //     so nothing re-mutates them on the NONE path. The harness
    //     asserts m_materials count matches the renderer slot total
    //     after the swap.
    //   - One concise [MatcenSkin] log line per spawn; every patch body
    //     is wrapped in try/catch and falls back to stock behavior.
    //   - The player-start inert RobotMatcen (max_alive 0) never spawns
    //     and never reaches the hook. GuideBot / boss / lockdown spawns
    //     are untouched by construction (the hook only fires on
    //     SpawnRobotFromMatcen).
    //
    // LIMIT (by design, not a bug): the hook swaps MATERIALS only, not
    //   the mesh. The spawned bot is a stock RECOILB mesh re-textured
    //   with the D3 squid's main body texture (lev8bluewallsphere64 --
    //   the largest squid submesh, 75/235 tris, plus the same texture on
    //   submesh 8: 49% of the squid's surface). The D3 squid model
    //   (9 submeshes, 9 textures) lives in the poc bundle; mesh swapping
    //   is out of scope. The flight verdict is whether the re-textured
    //   stock mesh reads as a squid.
    public static class MatcenSkinFix
    {
        public const string kTag = "[MatcenSkin]";
        private const string kHeader = "MATCENSKIN_DATA";
        private const float kMatchToleranceM = 0.05f;

        // One sidecar line per matcen:
        //   x,y,z|prod1|clone1hex|stock1|prod2|clone2hex|stock2
        internal sealed class MatcenSkinEntry
        {
            public readonly Vector3 position;
            public readonly string prod1;
            public readonly Guid cloneGuid1;
            public readonly string stock1;
            public readonly string prod2;
            public readonly Guid cloneGuid2;
            public readonly string stock2;
            // Optional spawn EnemyType names (Dec 17 2026 breadth):
            // sidecar fields 8/9, present when the converter wrote
            // them. They tell co-located matcens apart (D3 places
            // two matcens at one create point in L13). Null on
            // older 7-field sidecars.
            public readonly string etype1;
            public readonly string etype2;

            public MatcenSkinEntry(Vector3 position, string prod1, Guid cloneGuid1, string stock1,
                string prod2, Guid cloneGuid2, string stock2,
                string etype1 = null, string etype2 = null)
            {
                this.position = position;
                this.prod1 = prod1;
                this.cloneGuid1 = cloneGuid1;
                this.stock1 = stock1;
                this.prod2 = prod2;
                this.cloneGuid2 = cloneGuid2;
                this.stock2 = stock2;
                this.etype1 = etype1;
                this.etype2 = etype2;
            }
        }

        internal struct SkinCounts
        {
            public int renderersSkinned;
            public int slotsReplaced;
            public int materialsUpdated;
            public int skippedNoHelper;
        }

        // Snapshot of the per-type clones, taken by the Prefix on
        // PostLoadCleanup BEFORE the original body clears
        // m_assetDatabaseAssets. Kept for the level's lifetime (spawns
        // happen over the whole level); re-populated fresh on each load.
        private static readonly Dictionary<Guid, Material> s_cloneSnapshot = new Dictionary<Guid, Material>();

        // Sidecar entries, parsed once per level load. Empty = inert.
        private static readonly List<MatcenSkinEntry> s_entries = new List<MatcenSkinEntry>();

        // ---- Pure helpers (harness-testable, no Unity runtime) ----

        // GUID parse (same rule as DoorSkinFix.TryParseGuidBytes): the
        // .sp stores GUIDs as raw bytes, which .NET interprets
        // little-endian for the first 4 + next 2 + next 2 bytes. The
        // sidecar hex is the raw bytes in order, so new Guid(string)
        // does NOT reproduce the loader's Guid -- parse the hex into
        // bytes in order and construct new Guid(byte[]), exactly as the
        // loader does. The dashed .NET form is still accepted via
        // new Guid(string) so older/sample sidecars keep working.
        internal static bool TryParseGuidBytes(string text, out Guid guid)
        {
            guid = Guid.Empty;
            if (string.IsNullOrEmpty(text))
                return false;
            string s = text.Trim();
            if (s.Length == 32)
            {
                byte[] bytes = new byte[16];
                for (int i = 0; i < 16; i++)
                {
                    int hi, lo;
                    if (!TryHexDigit(s[i * 2], out hi) || !TryHexDigit(s[i * 2 + 1], out lo))
                        return false;
                    bytes[i] = (byte)((hi << 4) | lo);
                }
                guid = new Guid(bytes);
                return guid != Guid.Empty;
            }
            if (s.Length == 36)
            {
                try
                {
                    guid = new Guid(s);
                }
                catch (Exception)
                {
                    return false;
                }
                return guid != Guid.Empty;
            }
            return false;
        }

        private static bool TryHexDigit(char c, out int value)
        {
            if (c >= '0' && c <= '9') { value = c - '0'; return true; }
            if (c >= 'a' && c <= 'f') { value = c - 'a' + 10; return true; }
            if (c >= 'A' && c <= 'F') { value = c - 'A' + 10; return true; }
            value = 0;
            return false;
        }

        internal static List<MatcenSkinEntry> ParseSidecar(string text)
        {
            List<MatcenSkinEntry> entries = new List<MatcenSkinEntry>();
            if (string.IsNullOrEmpty(text))
                return entries;
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2 || lines[0].Trim() != kHeader)
                return entries;
            int count;
            if (!int.TryParse(lines[1].Trim(), out count) || count <= 0)
                return entries;
            for (int i = 2; i < lines.Length && entries.Count < count; i++)
            {
                string[] fields = lines[i].Split('|');
                if (fields.Length != 7 && fields.Length != 9)
                    continue;
                string[] xyz = fields[0].Split(',');
                if (xyz.Length != 3)
                    continue;
                float x, y, z;
                if (!float.TryParse(xyz[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out x) ||
                    !float.TryParse(xyz[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out y) ||
                    !float.TryParse(xyz[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out z))
                    continue;
                Guid guid1, guid2;
                if (!TryParseGuidBytes(fields[2], out guid1) || guid1 == Guid.Empty)
                    continue;
                if (!TryParseGuidBytes(fields[5], out guid2) || guid2 == Guid.Empty)
                    continue;
                string prod1 = fields[1].Trim();
                string stock1 = fields[3].Trim();
                string prod2 = fields[4].Trim();
                string stock2 = fields[6].Trim();
                if (string.IsNullOrEmpty(prod1) || string.IsNullOrEmpty(stock1) ||
                    string.IsNullOrEmpty(prod2) || string.IsNullOrEmpty(stock2))
                    continue;
                string etype1 = (fields.Length == 9) ? fields[7].Trim() : null;
                string etype2 = (fields.Length == 9) ? fields[8].Trim() : null;
                entries.Add(new MatcenSkinEntry(
                    new Vector3(x, y, z), prod1, guid1, stock1, prod2, guid2, stock2,
                    string.IsNullOrEmpty(etype1) ? null : etype1,
                    string.IsNullOrEmpty(etype2) ? null : etype2));
            }
            return entries;
        }

        // Index of the entry whose position matches pos within tolerance,
        // or -1. Squared-distance compare; tolerance is per-axis-agnostic.
        internal static int FindMatch(Vector3 pos, List<MatcenSkinEntry> entries, float toleranceM)
        {
            if (entries == null || entries.Count == 0)
                return -1;
            float tolSq = toleranceM * toleranceM;
            for (int i = 0; i < entries.Count; i++)
            {
                Vector3 d = entries[i].position - pos;
                if (d.sqrMagnitude <= tolSq)
                    return i;
            }
            return -1;
        }

        // Co-located matcens (Dec 17 2026 breadth): among entries
        // matching pos, prefer one whose sidecar spawn EnemyType
        // names match the matcen's spawnable types. Falls back to
        // the first position match (older sidecars carry no types).
        internal static int FindMatch(Vector3 pos, List<MatcenSkinEntry> entries,
            float toleranceM, string spawnType1, string spawnType2)
        {
            if (entries == null || entries.Count == 0)
                return -1;
            float tolSq = toleranceM * toleranceM;
            int first = -1;
            for (int i = 0; i < entries.Count; i++)
            {
                Vector3 d = entries[i].position - pos;
                if (d.sqrMagnitude > tolSq)
                    continue;
                if (first < 0)
                    first = i;
                if (entries[i].etype1 != null &&
                    entries[i].etype1 == spawnType1 &&
                    (entries[i].etype2 ?? entries[i].etype1) == spawnType2)
                    return i;
            }
            return first;
        }

        // Pick the sidecar slot (0 or 1) for a spawned robot's EnemyType
        // (as an int) vs the matcen's spawnable types. Returns -1 when
        // the type matches neither slot (should not happen -- the spawn
        // picked one of the two -- but fail-open if it does).
        internal static int PickSlot(int robotType, int type1, int type2)
        {
            if (robotType == type1)
                return 0;
            if (robotType == type2)
                return 1;
            return -1;
        }

        // Base material name for a material, matching the game's own
        // GetMaterialIndex (Robot L29885): the first word of the name.
        // PrepareForDamage names per-instance clones "<stock> (List)",
        // so the first word IS the stock name (mat_recoil_1r).
        internal static string BaseName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return name;
            int sp = name.IndexOf(' ');
            return (sp < 0) ? name : name.Substring(0, sp);
        }

        // REAL-CLONE FIX (same as DoorSkinFix.IsFallbackCloneDesc): pure
        // fallback detector. A Cmd 11 fallback clone is exactly
        // new Material(Shader.Find("Diffuse")) + color = Color.green
        // (ExecuteCmdAssetRegisterMaterial, decompile L153303-153340,
        // when the base stock name is not in
        // ResourceDatabase.m_materials). Its fingerprint is a Diffuse
        // shader name AND green (0,1,0). A real clone (robot shader,
        // white) returns false.
        internal static bool IsFallbackCloneDesc(string shaderName, float r, float g, float b)
        {
            if (string.IsNullOrEmpty(shaderName))
                return false;
            if (shaderName.IndexOf("Diffuse", StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            return r < 0.01f && g > 0.99f && b < 0.01f;
        }

        // Find the just-spawned robot for a matcen: scan
        // RobotManager.m_master_robot_list BACKWARDS for the last robot
        // with m_spawned_by_matcen == matcen (the game's own
        // SpawnedRobotsStillAlive pattern, L105422). Returns null when
        // no match (fail-open).
        internal static Robot FindSpawnedRobot(RobotMatcen matcen)
        {
            if (matcen == null)
                return null;
            List<Robot> list = RobotManager.m_master_robot_list;
            if (list == null)
                return null;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                Robot r = list[i];
                if (r != null && r.m_spawned_by_matcen == matcen)
                    return r;
            }
            return null;
        }

        // ---- Runtime: sidecar loading ----

        // Same shape as DoorSkinFix.LoadDoorSkinData (DataReader.
        // GetTextureMotionData precedent): full-path tries (loose case)
        // plus bare-filename tries (zip case), level tag first, then
        // mission tag, then the bare "matcenskin" name. OLMODDIR fallback.
        internal static string LoadMatcenSkinData()
        {
            if (!GameplayManager.IsMultiplayer && GameplayManager.Level.IsAddOn)
            {
                string dir = Path.GetDirectoryName(GameplayManager.Level.FilePath);
                string[] filePaths = new string[]
                {
                    Path.Combine(dir, GameplayManager.Level.FileName + "-matcenskin"),
                    Path.Combine(dir, GameplayManager.Level.Mission.FileName + "-matcenskin"),
                    Path.Combine(dir, "matcenskin")
                };
                foreach (string filepath in filePaths)
                {
                    string foundExt = null;
                    byte[] array = Mission.LoadAddonData(GameplayManager.Level.ZipPath, filepath, ref foundExt, ".txt");
                    if (array != null)
                        return Encoding.UTF8.GetString(array);
                }
                string[] bareNames = new string[]
                {
                    GameplayManager.Level.FileName + "-matcenskin",
                    GameplayManager.Level.Mission.FileName + "-matcenskin",
                    "matcenskin"
                };
                foreach (string bareName in bareNames)
                {
                    string foundExt = null;
                    byte[] array = Mission.LoadAddonData(GameplayManager.Level.ZipPath, bareName, ref foundExt, ".txt");
                    if (array != null)
                        return Encoding.UTF8.GetString(array);
                }
            }
            // Fallback: OLMODDIR/matcenskin.txt (loose override, same as
            // GetTextureMotionData's texturemotion.txt fallback).
            try
            {
                string olmodDir = Environment.GetEnvironmentVariable("OLMODDIR");
                if (!string.IsNullOrEmpty(olmodDir))
                    return File.ReadAllText(Path.Combine(olmodDir, "matcenskin.txt"));
            }
            catch (Exception)
            {
            }
            return null;
        }

        // Prefix: snapshot the clone Materials BEFORE the original
        // PostLoadCleanup body clears m_assetDatabaseAssets (decompile
        // L152766-152769). Runs before the original method body. Unlike
        // DoorSkinFix, the snapshot is KEPT for the level's lifetime
        // (spawns happen over the whole level) and re-populated fresh on
        // each level load (clear + re-snapshot).
        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixMatcenSkin)]
        public static class SnapshotClonesPatch
        {
            private static void Prefix(
                UserLevelLoader __instance,
                Dictionary<Guid, UnityEngine.Object> ___m_assetDatabaseAssets)
            {
                try
                {
                    s_cloneSnapshot.Clear();
                    if (__instance == null || ___m_assetDatabaseAssets == null)
                        return;
                    foreach (KeyValuePair<Guid, UnityEngine.Object> kv in ___m_assetDatabaseAssets)
                    {
                        Material mat = kv.Value as Material;
                        if (mat != null)
                            s_cloneSnapshot[kv.Key] = mat;
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " snapshot prefix failed (fail open): " + ex.Message);
                    s_cloneSnapshot.Clear();
                }
            }
        }

        // Postfix: load + parse the sidecar once per level load. The
        // snapshot above is already taken; the sidecar does not depend
        // on the asset dict, so it loads here (same point as the door
        // hook's skinning Postfix).
        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        [HarmonyPriority(LevelLifecycle.PrioPostLoadPostfixMatcenSkin)]
        public static class LoadSidecarPatch
        {
            private static void Postfix(UserLevelLoader __instance)
            {
                try
                {
                    s_entries.Clear();
                    if (__instance == null)
                        return;
                    string text = LoadMatcenSkinData();
                    if (string.IsNullOrEmpty(text))
                    {
                        Debug.Log(kTag + " no sidecar -- matcen spawns stay stock");
                        return;
                    }
                    List<MatcenSkinEntry> parsed = ParseSidecar(text);
                    s_entries.AddRange(parsed);
                    Debug.Log(kTag + " sidecar: " + s_entries.Count + " matcen(s), snapshot clones=" + s_cloneSnapshot.Count);
                    // Dec 3 (purple-lighting audit, Rank 3): disable
                    // the stock matcen's purple prefab lights on every
                    // sidecar-matched matcen. Fail-open per matcen.
                    try
                    {
                        RobotMatcen[] matcens = UnityEngine.Object.FindObjectsOfType<RobotMatcen>();
                        if (matcens != null)
                        {
                            for (int i = 0; i < matcens.Length; i++)
                            {
                                try
                                {
                                    RobotMatcen m = matcens[i];
                                    if (m == null || m.transform == null)
                                        continue;
                                    if (FindMatch(m.transform.position, s_entries, kMatchToleranceM) < 0)
                                        continue;
                                    DisableMatcenLights(m);
                                }
                                catch (Exception ex)
                                {
                                    Debug.Log(kTag + " matcen " + i + " light disable skipped (fail open): " + ex.Message);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " matcen light scan failed (fail open): " + ex.Message);
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " sidecar load failed (fail open): " + ex.Message);
                    s_entries.Clear();
                }
            }
        }

        // ---- Runtime: matcen stock lights ----
        //
        // Matcen stock lights (Dec 3, 2026 -- purple-lighting audit,
        // Rank 3): the stock entity_special_matcen prefab carries 3
        // bright purple lights (matcen_fill rng 9.0 int 8.0
        // RGB(219,113,255); matcen_key rng 9.12 int 3.38
        // RGB(209,153,255); matcen_kicker int 8.0) that light the
        // matcen alcove on top of the D3-fitted lights. D3 matcens
        // carry no lights, so ALL lights under a sidecar-matched
        // matcen go off -- the same rule as
        // DoorPropMirror.HideDoorLights (all lights, not just the
        // purple ones). Runs once per level load from
        // LoadSidecarPatch.Postfix, after the sidecar is parsed; a
        // matcen with no sidecar entry is skipped (fail-open, stock
        // levels untouched). One log line per matched matcen.
        // Fail-open: any exception leaves the lights on.
        //
        // Pure decision (harness-testable): a light is disabled iff
        // it is currently enabled. There is no security-light
        // exclusion here (a matcen is not a door; it has no
        // c_security_lights array).
        internal static bool ShouldDisableMatcenLight(bool enabled)
        {
            return enabled;
        }

        // Disable every enabled Light under a sidecar-matched
        // matcen's root. Returns the number disabled. Atomic on
        // failure: lights disabled so far are re-enabled before the
        // exception propagates (same discipline as HideDoorLights --
        // a half-disabled matcen is never left behind).
        internal static int DisableMatcenLights(RobotMatcen matcen)
        {
            try
            {
                if (matcen == null || matcen.transform == null)
                    return 0;
                GameObject root = matcen.gameObject;
                if (root == null)
                    return 0;
                Light[] lights = root.GetComponentsInChildren<Light>(true);
                if (lights == null || lights.Length == 0)
                    return 0;
                List<Light> disabled = new List<Light>();
                List<string> names = new List<string>();
                try
                {
                    for (int i = 0; i < lights.Length; i++)
                    {
                        Light l = lights[i];
                        if (l == null || !ShouldDisableMatcenLight(l.enabled))
                            continue;
                        l.enabled = false;
                        disabled.Add(l);
                        names.Add((l.gameObject != null) ? l.gameObject.name : "?");
                    }
                }
                catch (Exception)
                {
                    for (int i = 0; i < disabled.Count; i++)
                    {
                        try { if (disabled[i] != null) disabled[i].enabled = true; } catch { }
                    }
                    throw;
                }
                int n = disabled.Count;
                if (n > 0)
                {
                    Vector3 p = matcen.transform.position;
                    Debug.Log(kTag + " matcen lights disabled: " + n + " (" + string.Join(", ", names.ToArray()) + ") at (" + p.x.ToString("F2", CultureInfo.InvariantCulture) + ", " + p.y.ToString("F2", CultureInfo.InvariantCulture) + ", " + p.z.ToString("F2", CultureInfo.InvariantCulture) + ")");
                }
                return n;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " matcen light disable failed (fail open, lights left on): " + ex.Message);
                return 0;
            }
        }

        // ---- Runtime: per-spawn skinning ----

        // Build a real clone from the stock material on the spawned robot
        // itself, when the snapshot clone is a green Diffuse fallback.
        // The stock material is read off the robot's own renderers
        // (the base stock name from the sidecar entry) -- never the glow
        // or fx material. The real clone is new Material(stock) with the
        // fallback clone's _MainTex (the D3 texture). Returns null when
        // no real clone can be built (caller keeps the fallback,
        // fail-open, green tint).
        private static Material BuildRealCloneFromStock(string stockName, Material fallbackClone, Robot robot)
        {
            if (string.IsNullOrEmpty(stockName) || fallbackClone == null || fallbackClone.mainTexture == null)
                return null;
            if (robot == null)
                return null;
            Texture d3Texture = fallbackClone.mainTexture;
            Material stock = null;
            RobotHelper rh = robot.GetComponent<RobotHelper>();
            if (rh == null || rh.m_renderers == null)
                return null;
            for (int i = 0; i < rh.m_renderers.Length && stock == null; i++)
            {
                Renderer r = rh.m_renderers[i];
                if (r == null)
                    continue;
                if (rh.m_renderer_fx != null && i < rh.m_renderer_fx.Length && rh.m_renderer_fx[i])
                    continue;
                Material[] mats = r.sharedMaterials;
                if (mats == null)
                    continue;
                for (int s = 0; s < mats.Length && stock == null; s++)
                {
                    if (mats[s] == null)
                        continue;
                    if (string.Equals(BaseName(mats[s].name), stockName, StringComparison.OrdinalIgnoreCase))
                        stock = mats[s];
                }
            }
            if (stock == null)
                return null;
            Material real = null;
            try
            {
                real = new Material(stock);
                real.mainTexture = d3Texture;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " real-clone build failed (fail open): " + ex.Message);
                return null;
            }
            return real;
        }

        // Per-spawn skin: one clone per DISTINCT stock material name in
        // m_materials (preserving the shared-object invariant -- the
        // renderers' slots and m_materials[i] point to the same clone
        // object after the swap, as PrepareForDamage established). Each
        // non-fx renderer slot whose material name maps to a clone gets
        // that clone; m_materials[i] gets the clone mapped from its own
        // stock name. Then the current shader choice is re-applied to
        // the clones (simple vs normal, same rule as MaybeReplaceShader
        // L90298). Returns counts for the log line.
        internal static SkinCounts SkinRobot(Robot robot, Material baseClone)
        {
            SkinCounts c = new SkinCounts();
            if (robot == null || baseClone == null)
                return c;
            RobotHelper rh = robot.GetComponent<RobotHelper>();
            if (rh == null || rh.m_renderers == null || rh.m_renderers.Length == 0)
            {
                c.skippedNoHelper++;
                return c;
            }
            if (robot.m_materials == null || robot.m_materials.Count == 0)
            {
                c.skippedNoHelper++;
                return c;
            }
            // One per-spawn clone per distinct stock material name.
            Dictionary<string, Material> cloneByStock = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < robot.m_materials.Count; i++)
            {
                Material m = robot.m_materials[i];
                if (m == null)
                    continue;
                string stock = BaseName(m.name);
                if (string.IsNullOrEmpty(stock) || cloneByStock.ContainsKey(stock))
                    continue;
                Material perSpawn;
                try
                {
                    perSpawn = new Material(baseClone);
                }
                catch (Exception)
                {
                    continue;
                }
                cloneByStock[stock] = perSpawn;
            }
            if (cloneByStock.Count == 0)
            {
                c.skippedNoHelper++;
                return c;
            }
            // Assign to non-fx renderers, preserving each renderer's slot
            // count and any slot whose material is not in the map.
            for (int i = 0; i < rh.m_renderers.Length; i++)
            {
                Renderer r = rh.m_renderers[i];
                if (r == null)
                    continue;
                if (rh.m_renderer_fx != null && i < rh.m_renderer_fx.Length && rh.m_renderer_fx[i])
                    continue;
                Material[] mats = r.sharedMaterials;
                if (mats == null || mats.Length == 0)
                    continue;
                Material[] replacement = new Material[mats.Length];
                bool changed = false;
                for (int s = 0; s < mats.Length; s++)
                {
                    if (mats[s] == null)
                    {
                        replacement[s] = null;
                        continue;
                    }
                    Material clone;
                    if (cloneByStock.TryGetValue(BaseName(mats[s].name), out clone))
                    {
                        replacement[s] = clone;
                        changed = true;
                        c.slotsReplaced++;
                    }
                    else
                    {
                        replacement[s] = mats[s];
                    }
                }
                if (changed)
                {
                    r.sharedMaterials = replacement;
                    c.renderersSkinned++;
                }
            }
            // Update m_materials to the same clone objects (same
            // count/order), so the Robot's own material list stays
            // truthful and later mutators hit the D3 clones.
            for (int i = 0; i < robot.m_materials.Count; i++)
            {
                Material m = robot.m_materials[i];
                if (m == null)
                    continue;
                Material clone;
                if (cloneByStock.TryGetValue(BaseName(m.name), out clone))
                {
                    robot.m_materials[i] = clone;
                    c.materialsUpdated++;
                }
            }
            // Re-apply the current shader choice to the clones (same rule
            // as MaybeReplaceShader L90298: simple shader when
            // gfx_shaders_simpler == 1, skipping names starting with
            // "fi"; the D3 clone is not a "fi" material, so it gets the
            // simple shader under reduced shaders).
            if (MenuManager.gfx_shaders_simpler == 1 && robot.robot_type != EnemyType.GUIDEBOT)
            {
                try
                {
                    Shader simple = UIManager.gm.m_simple_robot_shader[robot.m_alien ? 1 : 0];
                    if (simple != null)
                    {
                        foreach (Material clone in cloneByStock.Values)
                        {
                            if (clone == null)
                                continue;
                            if (clone.name != null && clone.name.StartsWith("fi", StringComparison.OrdinalIgnoreCase))
                                continue;
                            clone.shader = simple;
                        }
                    }
                }
                catch (Exception)
                {
                    // Shader re-application is best-effort; the skin
                    // stands with the normal shader if it fails.
                }
            }
            return c;
        }

        // Postfix on Robot.SpawnRobotFromMatcen -- runs AFTER every
        // mutation (Start, PrepareForDamage, SUPER/VARIANT/
        // MaybeReplaceShader). Finds the just-spawned robot, matches the
        // matcen to the sidecar, picks the slot from the robot's actual
        // robot_type, resolves the per-type clone, and skins the robot.
        [HarmonyPatch(typeof(Robot), "SpawnRobotFromMatcen")]
        public static class SpawnRobotFromMatcenPatch
        {
            private static void Postfix(Vector3 spawn_position, Quaternion spawn_orient, int robot_type_1, int robot_type_2, RobotMatcen matcen)
            {
                try
                {
                    if (matcen == null)
                        return;
                    if (s_entries == null || s_entries.Count == 0)
                        return;
                    Vector3 mpos = (matcen.transform != null) ? matcen.transform.position : spawn_position;
                    if (matcen.m_special_props != MatcenSpecialProperties.NONE)
                    {
                        Debug.Log(kTag + " skipped (special_props=" + matcen.m_special_props + ") matcen=" + mpos);
                        return;
                    }
                    Robot robot = FindSpawnedRobot(matcen);
                    if (robot == null)
                    {
                        Debug.Log(kTag + " skipped (no robot found) matcen=" + mpos);
                        return;
                    }
                    int idx = FindMatch(mpos, s_entries, kMatchToleranceM,
                        ((Overload.EnemyType)matcen.m_spawnable_robot_1).ToString(),
                        ((Overload.EnemyType)matcen.m_spawnable_robot_2).ToString());
                    if (idx < 0)
                    {
                        Debug.Log(kTag + " skipped (no sidecar entry) matcen=" + mpos + " type=" + robot.robot_type);
                        return;
                    }
                    MatcenSkinEntry entry = s_entries[idx];
                    int slot = PickSlot((int)robot.robot_type, matcen.m_spawnable_robot_1, matcen.m_spawnable_robot_2);
                    string rotationProd = MatcenProduction
                        .RotationProdFor(matcen);
                    if (rotationProd != null)
                    {
                        if (rotationProd == entry.prod1)
                            slot = 0;
                        else if (rotationProd == entry.prod2)
                            slot = 1;
                        else
                        {
                            Debug.Log(kTag + " skipped (rotation prod " + rotationProd + " has no registered skin clone; D3 body graft stands) matcen=" + mpos);
                            return;
                        }
                    }
                    if (slot < 0)
                    {
                        Debug.Log(kTag + " skipped (no slot for type) matcen=" + mpos + " type=" + robot.robot_type);
                        return;
                    }
                    Guid cloneGuid = (slot == 0) ? entry.cloneGuid1 : entry.cloneGuid2;
                    string stock = (slot == 0) ? entry.stock1 : entry.stock2;
                    string prod = (slot == 0) ? entry.prod1 : entry.prod2;
                    Material snapshotClone;
                    if (!s_cloneSnapshot.TryGetValue(cloneGuid, out snapshotClone) || snapshotClone == null)
                    {
                        Debug.Log(kTag + " skipped (missing clone) matcen=" + mpos + " type=" + robot.robot_type + " d3=" + prod);
                        return;
                    }
                    Material baseClone = snapshotClone;
                    bool realClone = false;
                    if (snapshotClone.shader != null &&
                        IsFallbackCloneDesc(snapshotClone.shader.name, snapshotClone.color.r, snapshotClone.color.g, snapshotClone.color.b))
                    {
                        Material real = BuildRealCloneFromStock(stock, snapshotClone, robot);
                        if (real != null)
                        {
                            baseClone = real;
                            realClone = true;
                        }
                    }
                    SkinCounts c = SkinRobot(robot, baseClone);
                    if (c.renderersSkinned == 0)
                    {
                        Debug.Log(kTag + " skipped (no renderers skinned) matcen=" + mpos + " type=" + robot.robot_type + " d3=" + prod);
                        return;
                    }
                    Debug.Log(kTag + " matcen=" + mpos + " type=" + robot.robot_type + " d3=" + prod
                        + " slot=" + (slot + 1) + " renderers=" + c.renderersSkinned
                        + " slots=" + c.slotsReplaced + " materials=" + c.materialsUpdated
                        + (realClone ? " real_clone=1" : ""));
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " postfix failed (fail open): " + ex.Message);
                }
            }
        }
    }
}
