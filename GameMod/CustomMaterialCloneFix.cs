using HarmonyLib;
using Overload;
using OverloadLevelExport;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    // Custom material clone-on-write fix (Nov 30, 2026 -- dataplogo purple-sign
    // root-cause fix; see docs/reports/sign-antigravity-diagnosis-2026-11-30.md).
    //
    // Root cause proven from Assembly-CSharp.decompiled.cs + sharedassets0.assets
    // + the Nov 30 flight log:
    //
    //   1. At game boot (GameManager.Awake L47104 -> DuplicateOverbrightenMaterials
    //      L47827-47858; SecurityManager.Awake L106761 -> DuplicateSecurityMaterials
    //      L106764-106772), Overload clones every stock Material in
    //      GameManager.m_overbrighten_materials[] (44 non-null unique materials)
    //      and SecurityManager.m_security_materials[] (8 materials) into
    //      m_overbrighten_duplicates[] and m_security_mat_dupes[], multiplying
    //      _EmissionColor by 10f (L47843) or setting locked color * 15f (L106770).
    //      For matcen_wall_01a (slot 26, sharedassets0.assets PathID 86):
    //        stock _MainTex       = matcen_wall_01a_basecolor
    //        stock _EmissionColor = (0.2980, 0.0353, 0.4000, 1.00)
    //        x10f                 = (2.98,   0.35,   4.00,  10.00)   <-- exact match!
    //        stock keywords       = _EMISSION _METALLICGLOSSMAP _NORMALMAP
    //
    //   2. At custom level load, UserLevelLoader.ExecuteCmdAssetRegisterMaterial
    //      (Cmd 11, L153303-153340) calls Resources.Load(path, typeof(Material))
    //      and stores the RAW SHARED STOCK ASSET POINTER directly into
    //      m_assetDatabaseAssets[cmd.materialAssetGuid] without cloning.
    //      Subsequent Cmd 29/19/20/21/23 commands mutate that shared stock asset
    //      in place (putting dataplogo on matcen_wall_01a, disabling _NORMALMAP/
    //      _METALLICGLOSSMAP, setting _Color=(0.75,...) and _EmissionColor=(0.42,...)).
    //
    //   3. GameplayManager.StartLevel runs next; ScreenProbe's when=load scan sees
    //      dataplogo intact (verdict=OK).
    //
    //   4. On Frame 1 of GameplayState.PLAYING (GameplayManager.Update m_first_frame
    //      block, L50079-50084), Overload runs:
    //        m_gm.InitializeOverbrightenMaterials();                     // L50083
    //        m_gm.m_security_manager.InitializeSecurityMaterials();      // L50084
    //      Both sweep Object.FindObjectsOfType<Renderer>() and test pointer equality
    //      (sharedMaterials[k] == m_overbrighten_materials[i] / m_security_materials[i]).
    //      Because UserLevelLoader never cloned the stock Material, every custom
    //      chunk renderer still points at the raw stock asset -> it is REPLACED
    //      with the untouched boot-time stock duplicate!
    //
    //   5. In live L1 (.sp 5884ce64), this hits FOUR unshielded textures (21 renderers):
    //        - dataplogo       (matcen_wall_01a,      11 renderers) -> Overbrighten[26]
    //        - orange grid     (om_signs_01e,          2 renderers) -> Overbrighten[32]
    //        - bright antennas (om_signs_ambient_01a,  5 renderers) -> Overbrighten[33]
    //        - purple grid     (om_signs_01b,          3 renderers) -> Security[5]
    //      (om_signs_01a/matcen and om_signs_01c/energycenter1 are ALSO in
    //      m_security_materials, and only escaped by coincidence because
    //      TextureMotionManager cloned them with new Material() in StartLevel
    //      before Frame 1!) In addition, 32 of 62 slots in SceneBroker's
    //      s_stockEmissiveMaterials collide with these two arrays (affecting L2-L15),
    //      and duplicate transparent1 registrations (meshglass1 + dirty glass)
    //      clobber each other on the shared stock asset.
    //
    // Fix (clone-on-write for custom-textured stock materials in UserLevelLoader):
    //   - Postfix on UserLevelLoader.ExecuteCmdAssetRegisterMaterial records each
    //     non-$INTERNAL$ materialAssetGuid registered from Resources.Load.
    //   - Prefix on UserLevelLoader.ExecuteCmdMaterialSetTexture: on the FIRST
    //     SetTexture for a recorded stock materialGuid, replaces the raw stock
    //     asset in m_assetDatabaseAssets[guid] with a fresh `new Material(orig)`
    //     preserving `clone.name = orig.name` (no " (Instance)" suffix).
    //   - Prefix on UserLevelLoader.PostLoadCleanup logs one concise summary line
    //     and clears per-load tracking so zero references linger.
    //
    // Scope / safety:
    //   - Stock Overload campaign levels: UserLevelLoader never runs -> 0 effect.
    //   - Stock-textured community Overload .sp levels (Cmd 11 without Cmd 29):
    //     ExecuteCmdMaterialSetTexture never fires for stock materials -> NOT cloned,
    //     so stock overbrighten lights and security door signs work 100% identically.
    //   - Stock prefabs in D3 levels (InstantiatePrefab, e.g. matcen/lights/doors):
    //     never pass through CmdMaterialSetTexture -> untouched.
    //   - Inline/CmdCreateMaterial materials ($INTERNAL$: / Cmd 18): not in
    //     s_stockMaterialGuids -> NOT cloned.
    //   - Custom-textured D3 geometry (54/54 in live L1 .sp have Cmd 29 _MainTex as
    //     their very first mutator command, before all other Cmd 19-31 and before
    //     all Cmd 10 renderer assignments): cloned once before any write -> stock
    //     Resources.Load assets are NEVER mutated, Frame-1 pointer equality is
    //     false, and ScreenProbe / TextureMotionManager continue matching exact
    //     material names unchanged.
    //   - Fail-open: every patch wraps its body in try/catch and logs without
    //     throwing, falling back to stock loader behavior on any unexpected error.
    public static class CustomMaterialCloneFix
    {
        public const string kTag = "[CustomMatClone]";
        internal const string kInternalPrefix = "$INTERNAL$:";

        // Per-load state. UserLevelLoader.Awake runs synchronously on the main
        // thread and calls PostLoadCleanup() on both success and catch paths.
        // WeakReference avoids pinning UserLevelLoader across scene unloads
        // (.NET 3.5 compatible; no ConditionalWeakTable needed).
        private static WeakReference s_activeLoader;
        private static readonly Dictionary<Guid, string> s_stockMaterialGuids = new Dictionary<Guid, string>();
        private static readonly HashSet<Guid> s_clonedGuids = new HashSet<Guid>();
        private static readonly List<ClonedRecord> s_clonedRecords = new List<ClonedRecord>();

        internal struct ClonedRecord
        {
            public string matName;
            public string texName;

            public ClonedRecord(string matName, string texName)
            {
                this.matName = matName;
                this.texName = texName;
            }
        }

        private static void EnsureLoaderScope(UserLevelLoader loader)
        {
            if (s_activeLoader == null || !ReferenceEquals(s_activeLoader.Target, loader))
            {
                ClearState();
                s_activeLoader = (loader != null) ? new WeakReference(loader) : null;
            }
        }

        private static void ClearState()
        {
            s_activeLoader = null;
            s_stockMaterialGuids.Clear();
            s_clonedGuids.Clear();
            s_clonedRecords.Clear();
        }

        // Pure decision helpers (no Unity engine calls) so an independent C#
        // harness can drive the exact compiled DLL logic directly.
        internal static bool IsExternalStockLookup(string materialLookupName)
        {
            if (string.IsNullOrEmpty(materialLookupName))
                return false;
            return !materialLookupName.StartsWith(kInternalPrefix, StringComparison.Ordinal);
        }

        internal static bool ShouldCloneOnSetTexture(
            Guid materialGuid,
            IDictionary<Guid, string> stockGuids,
            HashSet<Guid> clonedGuids)
        {
            if (materialGuid == Guid.Empty || stockGuids == null || clonedGuids == null)
                return false;
            if (!stockGuids.ContainsKey(materialGuid))
                return false;
            if (clonedGuids.Contains(materialGuid))
                return false;
            return true;
        }

        // Generic state-transition helper shared by runtime and harness.
        // Returns true iff a clone was created and installed into assets[materialGuid].
        internal static bool TryCloneStockMaterial<TMat>(
            Guid materialGuid,
            IDictionary<Guid, string> stockGuids,
            HashSet<Guid> clonedGuids,
            IDictionary<Guid, TMat> assets,
            Func<TMat, TMat> cloner,
            out TMat clonedMat)
            where TMat : class
        {
            clonedMat = null;
            if (!ShouldCloneOnSetTexture(materialGuid, stockGuids, clonedGuids))
                return false;
            if (assets == null || cloner == null)
                return false;
            TMat orig;
            if (!assets.TryGetValue(materialGuid, out orig) || orig == null)
                return false;
            TMat clone = cloner(orig);
            if (clone == null)
                return false;
            assets[materialGuid] = clone;
            clonedGuids.Add(materialGuid);
            clonedMat = clone;
            return true;
        }

        internal static string FormatSummaryLine(
            int clonedCount,
            int stockRegisteredCount,
            List<string> overbrightenProtected,
            List<string> securityProtected)
        {
            string obList = (overbrightenProtected != null && overbrightenProtected.Count > 0)
                ? string.Join(", ", overbrightenProtected.ToArray())
                : "none";
            string secList = (securityProtected != null && securityProtected.Count > 0)
                ? string.Join(", ", securityProtected.ToArray())
                : "none";
            int obCount = (overbrightenProtected != null) ? overbrightenProtected.Count : 0;
            int secCount = (securityProtected != null) ? securityProtected.Count : 0;
            return kTag + " cloned=" + clonedCount
                + " stock_registered=" + stockRegisteredCount
                + " protected_overbrighten=" + obCount + " (" + obList + ")"
                + " protected_security=" + secCount + " (" + secList + ")";
        }

        private static HashSet<string> CollectMaterialNames(Material[] mats)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (mats == null)
                return names;
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] != null && !string.IsNullOrEmpty(mats[i].name))
                    names.Add(mats[i].name);
            }
            return names;
        }

        [HarmonyPatch(typeof(UserLevelLoader), "ExecuteCmdAssetRegisterMaterial")]
        public static class RegisterMaterialPatch
        {
            private static void Postfix(UserLevelLoader __instance, CmdAssetRegisterMaterial cmd)
            {
                try
                {
                    if (__instance == null || cmd == null)
                        return;
                    EnsureLoaderScope(__instance);
                    if (IsExternalStockLookup(cmd.materialLookupName))
                    {
                        s_stockMaterialGuids[cmd.materialAssetGuid] = cmd.materialLookupName;
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " RegisterMaterial postfix failed (fail open): " + ex.Message);
                }
            }
        }

        private static UnityEngine.Object CloneIfMaterial(UnityEngine.Object obj)
        {
            Material orig = obj as Material;
            if (orig == null)
                return null;
            Material clone = new Material(orig);
            clone.name = orig.name;
            return clone;
        }

        [HarmonyPatch(typeof(UserLevelLoader), "ExecuteCmdMaterialSetTexture")]
        public static class MaterialSetTexturePatch
        {
            private static void Prefix(
                UserLevelLoader __instance,
                CmdMaterialSetTexture cmd,
                Dictionary<Guid, UnityEngine.Object> ___m_assetDatabaseAssets)
            {
                try
                {
                    if (__instance == null || cmd == null || ___m_assetDatabaseAssets == null)
                        return;
                    EnsureLoaderScope(__instance);

                    UnityEngine.Object clonedObj;
                    if (!TryCloneStockMaterial<UnityEngine.Object>(
                        cmd.materialGuid,
                        s_stockMaterialGuids,
                        s_clonedGuids,
                        ___m_assetDatabaseAssets,
                        CloneIfMaterial,
                        out clonedObj))
                    {
                        return;
                    }

                    string matName = (clonedObj != null && !string.IsNullOrEmpty(clonedObj.name))
                        ? clonedObj.name
                        : "?";
                    string texName = "?";
                    UnityEngine.Object texObj;
                    if (___m_assetDatabaseAssets.TryGetValue(cmd.value, out texObj) && texObj != null && !string.IsNullOrEmpty(texObj.name))
                        texName = texObj.name;
                    s_clonedRecords.Add(new ClonedRecord(matName, texName));
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " MaterialSetTexture prefix failed (fail open): " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixCustomMaterial)]
        public static class PostLoadCleanupPatch
        {
            private static void Prefix(UserLevelLoader __instance)
            {
                try
                {
                    if (s_clonedRecords.Count > 0)
                    {
                        List<string> obProtected = new List<string>();
                        List<string> secProtected = new List<string>();
                        try
                        {
                            GameManager gm = GameManager.m_gm;
                            if (gm != null)
                            {
                                HashSet<string> obNames = CollectMaterialNames(gm.m_overbrighten_materials);
                                HashSet<string> secNames = (gm.m_security_manager != null)
                                    ? CollectMaterialNames(gm.m_security_manager.m_security_materials)
                                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                                for (int i = 0; i < s_clonedRecords.Count; i++)
                                {
                                    ClonedRecord rec = s_clonedRecords[i];
                                    string label = rec.matName + "[" + rec.texName + "]";
                                    if (obNames.Contains(rec.matName))
                                        obProtected.Add(label);
                                    if (secNames.Contains(rec.matName))
                                        secProtected.Add(label);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.Log(kTag + " GameManager collision summary skipped: " + ex.Message);
                        }

                        Debug.Log(FormatSummaryLine(
                            s_clonedRecords.Count,
                            s_stockMaterialGuids.Count,
                            obProtected,
                            secProtected));
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " PostLoadCleanup prefix failed (fail open): " + ex.Message);
                }
                finally
                {
                    ClearState();
                }
            }
        }
    }
}
