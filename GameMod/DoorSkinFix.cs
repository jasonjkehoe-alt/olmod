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
    // Door skin hook (Nov 30, 2026 -- first-door skin, DLL track; see
    // docs/reports/door-skin-hook-dll-2026-11-30.md and
    // ~/workspace/flight-video/first-door-build-2026-11-30.md §6).
    //
    // Why a DLL hook at all: the Nov 30 probe proved a door's MeshRenderer
    // IS reachable via .sp Cmd 14, but Cmd 14 binds exactly ONE renderer
    // per door (GetComponentInChildren = first match), and for ALIEN2 that
    // one is the _automap child. A door has 4-12 MeshRenderers; only the
    // plural GetComponentsInChildren API (which no .sp command expresses)
    // can reach them all. So the skin is applied here, at load, from a
    // per-type material clone the converter builds in the .sp.
    //
    // How it works:
    //   - The converter emits, per D3 door type, Cmd 11 (register the base
    //     stock material, e.g. metalbeam_01, under a deterministic GUID
    //     from _det_guid_bytes("door_skin:<D3 type>")) + Cmd 33 (embed the
    //     D3 texture) + Cmd 29 (_MainTex). Under the LIVE sign fix
    //     (CustomMaterialCloneFix.cs), the first Cmd 29 clones the stock
    //     material into m_assetDatabaseAssets[guid] -- a detached per-type
    //     clone this hook assigns to the door renderers. This hook builds
    //     NO materials itself -- EXCEPT the real-clone fix (Nov 30, see
    //     BuildRealCloneFromStock): when Cmd 11 falls back to a green
    //     Diffuse material (the base stock name is not in
    //     ResourceDatabase.m_materials -- alien_door_02 is not there),
    //     the hook builds a real Standard-shader copy from the stock
    //     material on the door itself and uses it instead.
    //   - The converter also emits <level_tag>-doorskin.txt (CRLF, loose
    //     next to the .sp): header DOORSKIN_DATA, count, then one line per
    //     native D3 door with route=stock:
    //       x,y,z|D3 type|Overload prefab|clone GUID hex|stock1,stock2,...
    //     (L1: 9 lines -- 2 Covert D + 7 Covert 1.)
    //   - This hook reads the sidecar via Mission.LoadAddonData -- the
    //     exact DataReader.GetTextureMotionData precedent (PresetData.cs):
    //     full-path tries (loose case -> FindAddonFile reads the loose
    //     file next to the .sp when ZipPath == null) plus bare-filename
    //     tries (zip case: Mission.LoadAddonData does an exact-name zip
    //     lookup, so a full Windows path never matches a bare zip entry).
    //
    // ALIEN2 ROOT-FINDING FIX (Nov 30, flight-proven bug): the original
    //   root-finding took a single parent hop and required the parent
    //   name to start with uppercase "entity_DOOR_" (Ordinal). That
    //   never matches at runtime -- the decompile has ZERO "entity_DOOR"
    //   and 42 lowercase "entity_door" (prefab registry), the .sp GO
    //   names and prefab asset names are all lowercase. So the code fell
    //   back to the DoorBase GO's own position; FACTORY1 survived only
    //   because _frame sits at local (0,0,0), while ALIEN2's
    //   alien_door_02a sits at local (0,-3,0) -- 3.0 m below the root --
    //   so all 7 Covert 1 doors went unmatched in the Nov 30 flight
    //   (matched=2, skinned=6) and rendered error-magenta. UnityPy on
    //   resources.assets proves alien_door_02a IS a direct child of the
    //   root (no intermediate assembly). The fix walks UP the hierarchy
    //   (FindDoorRootIndex) with a case-INSENSITIVE prefix check and
    //   uses the FOUND root's position as matchPos. The 0.05 m tolerance
    //   is unchanged.
    //
    // When (timing -- VERIFIED from Assembly-CSharp.decompiled.cs):
    //   - UserLevelLoader.Awake activates every prefab instance at
    //     L153095-153100 (m_objectsToActivate + m_topLevelContainer), then
    //     calls PostLoadCleanup() at L153111 -- so by PostLoadCleanup the
    //     door instances are ACTIVE and FindObjectsOfType<DoorBase>()
    //     sees them. The skin runs in a Postfix on PostLoadCleanup.
    //
    // DESIGN DEVIATION FROM THE PINNED SPEC (forced by the decompile):
    //   The spec says the Postfix should read the clone from the injected
    //   ___m_assetDatabaseAssets. That cannot work: PostLoadCleanup's body
    //   calls ClearAllInternalBookkeeping() (L152766), which does
    //   m_assetDatabaseAssets.Clear() (L152769) -- so by the time ANY
    //   Postfix runs, the injected dictionary is EMPTY and the clone
    //   (referenced nowhere else -- the converter emits no Cmd 10 on
    //   doors) is unreachable. The fix, kept as small as possible: a
    //   Prefix on the SAME method snapshots the Material entries out of
    //   ___m_assetDatabaseAssets into a static dictionary BEFORE the
    //   original body clears it; the Postfix does the skinning from that
    //   snapshot and clears it in a finally. The Postfix remains the
    //   skinning point, the timing is unchanged, and no other method is
    //   hooked. (The sign fix's own PostLoadCleanup hook is a Prefix for
    //   the same structural reason -- it must log before state is cleared.)
    //
    // Safety (fail-open everywhere):
    //   - No sidecar / unreadable / bad header / 0 entries -> do NOTHING
    //     (stock doors, one log line). Stock levels and stock-textured
    //     community maps never ship a doorskin sidecar -> untouched.
    //   - A door whose root position matches no sidecar entry within
    //     0.05 m is skipped + counted, never skinned.
    //   - A type whose clone GUID is missing from the snapshot is skipped
    //     + counted, never skinned.
    //   - Per renderer: the _automap child is NEVER touched; a renderer
    //     whose slot-0 sharedMaterial is null is NEVER touched
    //     (SkipNullMaterial); a renderer whose material is
    //     alien_door_01_glow is NEVER touched (checked BEFORE the
    //     stock-list test, so it stays untouched even if the sidecar
    //     lists it as a stock material) -- EXCEPT a multi-material glow
    //     renderer (the ALIEN2 trans_panel: slot 0 = glow, slot 1 =
    //     alien_door_02) whose later slot holds a stock material: that
    //     renderer IS re-skinned with the clone (trans-panel fix, Nov 30
    //     -- the stock slot renders error-magenta, and the glow slot's
    //     custom shader also fails here, so the whole panel is pink; a
    //     pure-glow renderer with no stock slot is still untouched).
    //     Only a renderer whose current material is in the entry's stock
    //     list gets renderer.sharedMaterial = clone -- a per-renderer
    //     assignment -- EXCEPT two confined sharedMaterials array writes:
    //     (a) the trans-panel helper, whose array write preserves null
    //     slots as null; (b) the slot fill (Dec 1, extended Dec 1 P0):
    //     a SKINNED renderer with a null in a LATER slot (the FACTORY1
    //     sliding doors: slot 1 is null in the stock prefab -- UnityPy
    //     proves its PPtr has m_PathID == 0 -- and a null slot renders
    //     error-magenta, the 2.00 x 4.00 m face plate) gets its null
    //     slot(s) FILLED with the clone, and a later slot whose material
    //     is in the entry's stock list (the sliding panels' slot-2
    //     stripewarning_01 hazard trim -- the D3 door has no hazard
    //     stripes on its panels) is REPLACED with the clone as well.
    //     Only slot 0, null slots, and stock-listed slots are replaced;
    //     every other slot is preserved as-is.
    //   - One concise [DoorSkin] log line per level load; every patch
    //     body is wrapped in try/catch and falls back to stock behavior.
    //
    // PROP-DOOR MIRROR (Dec 1, benchmark, first door only;
    // GENERALIZED Dec 1 to ALL Covert D prop doors, EXTENDED Dec 1
    // to the first Covert 1 door (room 22) -- see
    // DoorPropMirror.cs): after the skin loop, the Postfix hands
    // every prop door (first, room 20, (444.54, 51.09, 530.41);
    // second, room 21, (530.16, 51.09, 576.81); first Covert 1,
    // room 22, (530.11, 58.43, 576.79) -- plus ANY Covert 1 door by
    // sidecar type, PTMC Covert 1) to
    // DoorPropMirror.TrySetupForDoor, which hides that door's stock
    // renderers and animates the visible D3 prop to mirror the stock
    // door with D3 timing (Covert D: leaf +X 3.54 m, latch +X 3.97 m,
    // Animator 0.5x; Covert 1: 4-way split +Y 2.551 / -Y 1.477 /
    // -X 1.603 / +X 1.738 m, per-state Animator speed open 0.89x /
    // close 0.64x -- corrected Dec 2, see DoorPropMirror.cs). The mirror runs AFTER the
    // skin loop and never touches the counts above, so the [DoorSkin]
    // line is unchanged (matched=9 skinned=69 filled_null=4
    // filled_stock=4). If the prop is absent (a .sp with no prop at
    // that door yet) the stock door is left exactly as skinned -- the
    // hide is atomic on the prop existing, per door. ApplySkinToDoor
    // returns the door root only on a prop-door happy path (matched +
    // clone resolved + skinned); every other path returns null.
    //
    // ALIEN2 PURPLE GLOW (Dec 2, 2026 -- proven Dec 1,
    // ~/workspace/flight-video/alien2-door-purple-glow-2026-12-01.md):
    // the stock ALIEN2 prefab carries 8 real Point lights (4 pink
    // (1.0, 0.659, 0.95) @ 3.2, range 4.5 m, on the side leaves; 4
    // warm orange (1.0, 0.7, 0.25) @ 1.2, range 4.0 m, top/bottom).
    // The mirror hid the renderers and left the lights on, so room 22
    // glowed magenta from its hidden stock door -- and a stock-only
    // ALIEN2 door glows exactly the same way. Fix (DLL only):
    // ApplySkinToDoor disables the lights on EVERY matched ALIEN2
    // door (IsAlien2Prefab on the sidecar's prefab field -- all 7:
    // rooms 22, 23, 24, 43, 83, 94, 95), via
    // DoorPropMirror.DisableDoorLights, which registers them on the
    // mirror's hide registry (same rollback/rehide discipline as the
    // renderers). FACTORY1 doors have no lights and are untouched.
    // A door whose clone failed to resolve never gets here, so it
    // keeps its lights (fail-open per door). Emission, trans-panel
    // handling, and overbrighten are untouched, and the [DoorSkin]
    // counts are unchanged (the light disable is not a skin count).
    public static class DoorSkinFix
    {
        public const string kTag = "[DoorSkin]";
        public const string kHeader = "DOORSKIN_DATA";
        public const string kGlowMaterialName = "alien_door_01_glow";
        public const string kAutomapObjectName = "_automap";
        public const string kDoorRootPrefix = "entity_DOOR_";
        // Dec 2 (ALIEN2 glow): the sidecar prefab name for the
        // 4-way-split doors that carry the 8 stock Point lights.
        public const string kAlien2PrefabName = "ALIEN2";
        public const float kMatchToleranceM = 0.05f;

        // Clone snapshot: Material references copied out of
        // m_assetDatabaseAssets by the Prefix, before PostLoadCleanup's
        // body clears that dictionary (decompile L152769). Cleared by
        // the Postfix (finally) after every load so no Material is
        // pinned across levels.
        private static readonly Dictionary<Guid, Material> s_cloneSnapshot = new Dictionary<Guid, Material>();

        // One sidecar line.
        internal struct DoorSkinEntry
        {
            public Vector3 position;
            public string d3Type;
            public string prefab;
            public Guid cloneGuid;
            public List<string> stockMaterials;

            public DoorSkinEntry(Vector3 position, string d3Type, string prefab, Guid cloneGuid, List<string> stockMaterials)
            {
                this.position = position;
                this.d3Type = d3Type;
                this.prefab = prefab;
                this.cloneGuid = cloneGuid;
                this.stockMaterials = stockMaterials;
            }
        }

        // Why a renderer was (not) skinned. Order matters: automap, null
        // and glow are checked BEFORE the stock-list test.
        internal enum SkinDecision
        {
            Skin,
            SkipAutomap,
            SkipNullMaterial,
            SkipGlow,
            SkipNotStock
        }

        internal struct SkinCounts
        {
            public int doorsFound;
            public int doorsMatched;
            public int doorsUnmatched;
            public int doorsMissingClone;
            public int renderersSkinned;
            public int filledNull;
            public int filledStock;
            public int skippedAutomap;
            public int skippedNull;
            public int skippedGlow;
            public int skippedNotStock;
            public List<string> typesApplied;

            public SkinCounts(int doorsFound)
            {
                this.doorsFound = doorsFound;
                this.doorsMatched = 0;
                this.doorsUnmatched = 0;
                this.doorsMissingClone = 0;
                this.renderersSkinned = 0;
                this.filledNull = 0;
                this.filledStock = 0;
                this.skippedAutomap = 0;
                this.skippedNull = 0;
                this.skippedGlow = 0;
                this.skippedNotStock = 0;
                this.typesApplied = new List<string>();
            }
        }

        // ---- Pure decision helpers (no Unity engine calls, except the
        // Vector3/Guid value types) so an independent C# harness can drive
        // the exact compiled DLL logic directly. ----

        // Parse a clone GUID from the sidecar's fields[3].
        //
        // BUG FIX (Nov 30): the converter writes the GUID as 32 raw hex
        // chars (the _det_guid_bytes as hex, no dashes) -- the exact bytes
        // stored in the .sp's Cmd 11. new Guid(hexString) does NOT
        // reproduce the loader's Guid: the string ctor reads the hex as
        // big-endian fields, while the loader builds new Guid(byte[]) from
        // the raw .sp bytes, which .NET interprets little-endian for the
        // first 4 + next 2 + next 2 bytes. E.g. raw hex
        // 75ff16f0b2b19050... -> loader Guid f016ff75-b1b2-5090-... but
        // new Guid("75ff16f0...") -> 75ff16f0-b2b1-9050-..., so the
        // dictionary lookup in TryResolveClone failed for every door and
        // no skin would apply in-game. The fix parses the hex into bytes
        // in order and constructs new Guid(byte[]), exactly as the loader
        // does. The dashed .NET form (f016ff75-b1b2-...) is still accepted
        // via new Guid(string) so older/sample sidecars keep working;
        // both forms yield the same Guid. Bad input returns false and the
        // caller skips the line (fail-open, as before).
        internal static bool TryParseGuidBytes(string text, out Guid guid)
        {
            guid = Guid.Empty;
            if (string.IsNullOrEmpty(text))
                return false;
            string s = text.Trim();
            if (s.Length == 32)
            {
                // Raw hex: each pair of hex digits is one byte, in order.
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

        internal static List<DoorSkinEntry> ParseSidecar(string text)
        {
            List<DoorSkinEntry> entries = new List<DoorSkinEntry>();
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
                if (fields.Length != 5)
                    continue;
                string[] xyz = fields[0].Split(',');
                if (xyz.Length != 3)
                    continue;
                float x, y, z;
                if (!float.TryParse(xyz[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out x) ||
                    !float.TryParse(xyz[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out y) ||
                    !float.TryParse(xyz[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out z))
                    continue;
                Guid guid;
                if (!TryParseGuidBytes(fields[3], out guid))
                    continue;
                if (guid == Guid.Empty)
                    continue;
                List<string> stocks = new List<string>();
                string[] stockParts = fields[4].Split(',');
                for (int s = 0; s < stockParts.Length; s++)
                {
                    string stock = stockParts[s].Trim();
                    if (!string.IsNullOrEmpty(stock))
                        stocks.Add(stock);
                }
                if (stocks.Count == 0)
                    continue;
                entries.Add(new DoorSkinEntry(
                    new Vector3(x, y, z),
                    fields[1].Trim(),
                    fields[2].Trim(),
                    guid,
                    stocks));
            }
            return entries;
        }

        // Index of the entry whose position matches pos within tolerance,
        // or -1. Squared-distance compare; tolerance is per-axis-agnostic.
        internal static int FindMatch(Vector3 pos, List<DoorSkinEntry> entries, float toleranceM)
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

        // Find the door root in an ancestor chain.
        //
        // ancestorNames[0] is the DoorBase GO itself, [1] its parent,
        // [2] its grandparent, and so on up to the topmost ancestor.
        // Returns the index of the FIRST ancestor whose name starts with
        // the door-root prefix, or the LAST (topmost) ancestor if none
        // matches, or -1 if the list is null/empty.
        //
        // WHY (Nov 30 ALIEN2 flight bug): the original code took a single
        // parent hop and required the parent's name to start with
        // kDoorRootPrefix ("entity_DOOR_", uppercase) under an Ordinal
        // (case-sensitive) comparison. That can NEVER match at runtime:
        // the decompile contains ZERO occurrences of "entity_DOOR" and 42
        // of lowercase "entity_door" (the prefab registry alone:
        // m_prefabs.Add("entity_door_alien2", ...)); the .sp GO names and
        // the prefab asset names are all lowercase "entity_door_...".
        // So the name check failed for EVERY door and the code fell back
        // to the DoorBase GO's own position. FACTORY1 survived that by
        // coincidence (_frame's local position is (0,0,0), so its world
        // position IS the root position), but ALIEN2's assembly child
        // alien_door_02a sits at local (0,-3.0,0) -- 3.0 m below the root
        // -- so all 7 Covert 1 doors fell outside the 0.05 m tolerance
        // and went unmatched (flight log: matched=2, skinned=6).
        // UnityPy on resources.assets PROVES alien_door_02a IS a direct
        // child of the root (no intermediate assembly -- the original
        // "intermediate assembly" hypothesis was wrong); the failure was
        // the case-sensitive prefix, not the depth.
        //
        // The fix: the prefix comparison is case-INSENSITIVE (so the
        // lowercase runtime names match), and the search walks UP the
        // whole chain instead of a single hop, so a deeper DoorBase still
        // resolves. The topmost-ancestor fallback covers a hierarchy with
        // no prefix match at all. The caller uses the FOUND ancestor's
        // position as matchPos -- never the DoorBase GO's own position,
        // which is offset from the root for ALIEN2.
        internal static int FindDoorRootIndex(IList<string> ancestorNames)
        {
            if (ancestorNames == null || ancestorNames.Count == 0)
                return -1;
            for (int i = 0; i < ancestorNames.Count; i++)
            {
                string n = ancestorNames[i];
                if (!string.IsNullOrEmpty(n) &&
                    n.StartsWith(kDoorRootPrefix, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return ancestorNames.Count - 1;
        }

        internal static SkinDecision DecideRenderer(string rendererObjectName, string materialName, List<string> stockMaterials)
        {
            if (!string.IsNullOrEmpty(rendererObjectName) &&
                string.Equals(rendererObjectName, kAutomapObjectName, StringComparison.Ordinal))
                return SkinDecision.SkipAutomap;
            if (string.IsNullOrEmpty(materialName))
                return SkinDecision.SkipNullMaterial;
            if (string.Equals(materialName, kGlowMaterialName, StringComparison.Ordinal))
                return SkinDecision.SkipGlow;
            if (stockMaterials != null)
            {
                for (int i = 0; i < stockMaterials.Count; i++)
                {
                    if (string.Equals(materialName, stockMaterials[i], StringComparison.OrdinalIgnoreCase))
                        return SkinDecision.Skin;
                }
            }
            return SkinDecision.SkipNotStock;
        }

        // ZERO-SKIN FALLBACK (Dec 22 2026, Jason L3 flight):
        // every FOUNDRY1 door (13 in L3, Industrial 4/5/6/7)
        // rendered stock Overload while the log read
        // matched=25 skinned=112 -- the table's skin_materials
        // said p_spider_1B, the prefab's renderers all carry
        // mat_door_foundryA, so all 117 FOUNDRY1 renderers
        // were skipped_other and no gate measured prefab
        // renderer materials against the stock list. A matched
        // door whose clone resolved but whose stock list
        // skins ZERO renderers is a stale stock list by
        // construction: skin every non-automap, non-glow,
        // non-null renderer (the frame shares the leaf
        // material on every stock prefab) and log it loud.
        // The converter table fix is the root fix; this makes
        // the class impossible to ship silently again and
        // skins already-deployed levels.
        internal static bool ShouldFallbackSkin(int skinnedThisDoor,
            int skippedNotStockThisDoor)
        {
            return skinnedThisDoor == 0 &&
                skippedNotStockThisDoor > 0;
        }

        internal static SkinDecision DecideRendererFallback(
            string rendererObjectName, string materialName)
        {
            if (!string.IsNullOrEmpty(rendererObjectName) &&
                string.Equals(rendererObjectName,
                    kAutomapObjectName, StringComparison.Ordinal))
                return SkinDecision.SkipAutomap;
            if (string.IsNullOrEmpty(materialName))
                return SkinDecision.SkipNullMaterial;
            if (string.Equals(materialName, kGlowMaterialName,
                    StringComparison.Ordinal))
                return SkinDecision.SkipGlow;
            return SkinDecision.Skin;
        }

        // TRANS-PANEL FIX (Nov 30, flight-proven): an ALIEN2 trans_panel
        // renderer carries TWO materials -- slot 0 = alien_door_01_glow
        // and slot 1 = alien_door_02 (a stock material). DecideRenderer
        // looks at sharedMaterial (slot 0) only, so it returns SkipGlow
        // and the whole renderer is skipped -- but slot 1 keeps the
        // STOCK alien_door_02, which renders error-magenta in this
        // level (flight 1: the whole stock ALIEN2 door was solid
        // magenta (255,14,254); flight 2: only the 14 trans_panels are
        // pink, the 49 skinned renderers are textured with the clone).
        // The glow slot's custom shader (overload/lancer_fins2) also
        // fails here, so the entire panel is pink. The fix: when a glow
        // renderer has a stock material in a later slot, replace ALL of
        // its materials with the clone (the panel becomes textured like
        // the rest of the door). Null slots are preserved as null HERE
        // (this helper is for glow renderers only); a null slot on a
        // SKINNED renderer is filled with the clone instead, by
        // TryFillSlots (Dec 1 -- the factory1 null slot renders
        // pink, so leaving it null is the bug, not the safeguard).
        //
        // Pure (no Unity engine calls), so the C# harness can drive it
        // directly. materialNames is the renderer's full slot array
        // (slot 0 first); returns true iff slot 0 is glow AND a later
        // slot holds a stock material.
        internal static bool ShouldSkinGlowRenderer(string[] materialNames, List<string> stockMaterials)
        {
            if (materialNames == null || materialNames.Length < 2)
                return false;
            if (!string.Equals(materialNames[0], kGlowMaterialName, StringComparison.Ordinal))
                return false;
            if (stockMaterials == null)
                return false;
            for (int i = 1; i < materialNames.Length; i++)
            {
                string n = materialNames[i];
                if (string.IsNullOrEmpty(n))
                    continue;
                for (int s = 0; s < stockMaterials.Count; s++)
                {
                    if (string.Equals(n, stockMaterials[s], StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        // SLOT FILL (Dec 1 null-fill, extended Dec 1 P0): the FACTORY1
        // sliding doors carry [metalbeam_01a, null, stripewarning_01] --
        // UnityPy on resources.assets proves the stock prefab's slot-1
        // PPtr has m_PathID == 0 (the null is STOCK, not created by the
        // hook or the converter). A null material slot renders
        // error-magenta in this game -- proven by a controlled A/B on
        // the same door: probe-2's .materials read instantiated the
        // null into a white Standard material and the panels rendered
        // WHITE (Nov 30 screenshot + video); the real-clone fix's skip
        // left the null as null and the same panels render PINK (Dec 1
        // flight, Jason: "it has the hazard strips and everything, it's
        // the panels that aren't rendering"). Submesh 1 is a
        // 2.00 x 4.00 m face plate (the whole visible door face), so
        // the null IS the pink Jason reports. The Dec 1 fix: when a
        // SKINNED renderer has a null slot, fill the null(s) with the
        // clone via a sharedMaterials array write (TryFillSlots).
        //
        // P0 EXTENSION (Dec 1 -- strip the hazard stripes, travel gap
        // accepted as-is): the D3 door has NO hazard stripes on its
        // panels, but slot 2 of the sliding panels is the stock
        // stripewarning_01 hazard trim, which the null-only fill
        // preserved by design (BuildNullFillReplacement took ONLY the
        // slot names and never consulted the stock list -- verified on
        // disk by the converter half; no converter change is needed,
        // and no reconvert: the sidecar ALREADY lists stripewarning_01
        // in the Covert D stock list and the converter already emits
        // the covertd clone). The fill now ALSO replaces a later slot
        // whose material is in the entry's stock list -- mirroring the
        // trans-panel precedent (TrySkinGlowRenderer already does a
        // confined sharedMaterials array write replacing stock-listed
        // later slots on glow renderers). Only slot 0 (the decided
        // stock slot), null slots, and stock-listed slots are replaced;
        // every other slot is preserved. In L1 the only stock-listed
        // later slots are the 4 stripewarning_01 slots, so
        // filled_stock == 4 and the first door's panels hold the clone
        // in ALL THREE slots.
        //
        // Pure (no Unity engine calls), so the C# harness can drive
        // them directly. ShouldFillSlots: true iff the array has
        // >= 2 slots and at least one LATER slot is null/empty or
        // holds a stock-listed material. The replacement map: slot 0
        // always replaced, a later slot replaced only if null or
        // stock-listed, everything else kept. Returns null when there
        // is nothing to fill.
        internal static bool IsStockMaterial(string materialName, List<string> stockMaterials)
        {
            if (string.IsNullOrEmpty(materialName) || stockMaterials == null)
                return false;
            for (int i = 0; i < stockMaterials.Count; i++)
            {
                if (string.Equals(materialName, stockMaterials[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        // True iff the sidecar prefab field names an ALIEN2 door
        // (Dec 2, ALIEN2 glow -- the gate for the light disable in
        // ApplySkinToDoor). Case-insensitive (the sidecar writes
        // "ALIEN2"; the comparison must not depend on that); null /
        // empty / any other prefab (FACTORY1, ...) returns false.
        internal static bool IsAlien2Prefab(string prefab)
        {
            return !string.IsNullOrEmpty(prefab) &&
                string.Equals(prefab, kAlien2PrefabName, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool ShouldFillSlots(string[] materialNames, List<string> stockMaterials)
        {
            if (materialNames == null || materialNames.Length < 2)
                return false;
            for (int i = 1; i < materialNames.Length; i++)
            {
                if (string.IsNullOrEmpty(materialNames[i]))
                    return true;
                if (IsStockMaterial(materialNames[i], stockMaterials))
                    return true;
            }
            return false;
        }

        internal static bool[] BuildSlotFillReplacement(string[] materialNames, List<string> stockMaterials)
        {
            if (!ShouldFillSlots(materialNames, stockMaterials))
                return null;
            bool[] replace = new bool[materialNames.Length];
            replace[0] = true;
            for (int i = 1; i < materialNames.Length; i++)
                replace[i] = string.IsNullOrEmpty(materialNames[i]) ||
                    IsStockMaterial(materialNames[i], stockMaterials);
            return replace;
        }

        // REAL-CLONE FIX (Nov 30): pure fallback detector, so the C#
        // harness can drive it directly. A Cmd 11 fallback clone is
        // exactly new Material(Shader.Find("Diffuse")) + color =
        // Color.green (ExecuteCmdAssetRegisterMaterial, decompile
        // L153303-153340, when the base stock name is not in
        // ResourceDatabase.m_materials -- alien_door_02 is not there,
        // 474 entries, metalbeam_01 present L157052). Its fingerprint
        // is a Diffuse shader name AND green (0,1,0). A real clone
        // (Standard shader, white) returns false. Takes the shader
        // name + color channels (not a Material) so the harness can
        // call it without a Unity runtime.
        internal static bool IsFallbackCloneDesc(string shaderName, float r, float g, float b)
        {
            if (string.IsNullOrEmpty(shaderName))
                return false;
            if (shaderName.IndexOf("Diffuse", StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            return r < 0.01f && g > 0.99f && b < 0.01f;
        }

        internal static bool TryResolveClone<TMat>(Guid cloneGuid, IDictionary<Guid, TMat> snapshot, out TMat clone)
            where TMat : class
        {
            clone = null;
            if (cloneGuid == Guid.Empty || snapshot == null)
                return false;
            TMat mat;
            if (!snapshot.TryGetValue(cloneGuid, out mat) || mat == null)
                return false;
            clone = mat;
            return true;
        }

        // Generic snapshot helper shared by runtime and harness: copies
        // every entry the converter maps to a Material into the snapshot.
        // Returns the number of Materials snapshotted.
        internal static int SnapshotCloneMaterials<TObj, TMat>(
            IDictionary<Guid, TObj> assets,
            Func<TObj, TMat> asMaterial,
            IDictionary<Guid, TMat> snapshot)
            where TMat : class
        {
            if (snapshot == null)
                return 0;
            snapshot.Clear();
            if (assets == null || asMaterial == null)
                return 0;
            int count = 0;
            foreach (KeyValuePair<Guid, TObj> kv in assets)
            {
                TMat mat = asMaterial(kv.Value);
                if (mat != null)
                {
                    snapshot[kv.Key] = mat;
                    count++;
                }
            }
            return count;
        }

        internal static string FormatSummaryLine(SkinCounts c)
        {
            string types = (c.typesApplied != null && c.typesApplied.Count > 0)
                ? string.Join(", ", c.typesApplied.ToArray())
                : "none";
            return kTag + " doors=" + c.doorsFound
                + " matched=" + c.doorsMatched
                + " unmatched=" + c.doorsUnmatched
                + " missing_clone=" + c.doorsMissingClone
                + " skinned=" + c.renderersSkinned
                + " filled_null=" + c.filledNull
                + " filled_stock=" + c.filledStock
                + " skipped_automap=" + c.skippedAutomap
                + " skipped_null=" + c.skippedNull
                + " skipped_glow=" + c.skippedGlow
                + " skipped_other=" + c.skippedNotStock
                + " types=[" + types + "]";
        }

        // ---- Sidecar loading (runtime only) ----
        //
        // Same shape as DataReader.GetTextureMotionData (PresetData.cs):
        // Mission.LoadAddonData(ZipPath, ...) tries the full path first
        // (loose case: ZipPath == null -> FindAddonFile reads the loose
        // file next to the .sp) and the bare filename second (zip case:
        // exact-name zip lookup). Level tag first, then mission tag,
        // then the bare "doorskin" name.
        internal static string LoadDoorSkinData()
        {
            if (!GameplayManager.IsMultiplayer && GameplayManager.Level.IsAddOn)
            {
                string dir = Path.GetDirectoryName(GameplayManager.Level.FilePath);
                string[] filePaths = new string[]
                {
                    Path.Combine(dir, GameplayManager.Level.FileName + "-doorskin"),
                    Path.Combine(dir, GameplayManager.Level.Mission.FileName + "-doorskin"),
                    Path.Combine(dir, "doorskin")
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
                    GameplayManager.Level.FileName + "-doorskin",
                    GameplayManager.Level.Mission.FileName + "-doorskin",
                    "doorskin"
                };
                foreach (string bareName in bareNames)
                {
                    string foundExt = null;
                    byte[] array = Mission.LoadAddonData(GameplayManager.Level.ZipPath, bareName, ref foundExt, ".txt");
                    if (array != null)
                        return Encoding.UTF8.GetString(array);
                }
            }
            // Fallback: OLMODDIR/doorskin.txt (loose override, same as
            // GetTextureMotionData's texturemotion.txt fallback).
            try
            {
                string olmodDir = Environment.GetEnvironmentVariable("OLMODDIR");
                if (!string.IsNullOrEmpty(olmodDir))
                    return File.ReadAllText(Path.Combine(olmodDir, "doorskin.txt"));
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static Material AsMaterial(UnityEngine.Object obj)
        {
            return obj as Material;
        }

        // Prefix: snapshot the clone Materials BEFORE the original
        // PostLoadCleanup body clears m_assetDatabaseAssets (decompile
        // L152766-152769). Runs before the original method body; the
        // Postfix below does the skinning from this snapshot.
        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        [HarmonyPriority(LevelLifecycle.PrioPostLoadPrefixDoorSkin)]
        public static class SnapshotClonesPatch
        {
            private static void Prefix(
                UserLevelLoader __instance,
                Dictionary<Guid, UnityEngine.Object> ___m_assetDatabaseAssets)
            {
                try
                {
                    if (__instance == null || ___m_assetDatabaseAssets == null)
                    {
                        s_cloneSnapshot.Clear();
                        return;
                    }
                    SnapshotCloneMaterials<UnityEngine.Object, Material>(
                        ___m_assetDatabaseAssets, AsMaterial, s_cloneSnapshot);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " snapshot prefix failed (fail open): " + ex.Message);
                    s_cloneSnapshot.Clear();
                }
            }
        }

        // Postfix: doors are active (activation ran at L153095-153100,
        // before the PostLoadCleanup call at L153111); skin them from the
        // snapshot taken by the Prefix above.
        [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
        [HarmonyPriority(LevelLifecycle.PrioPostLoadPostfixDoorSkin)]
        public static class ApplyDoorSkinsPatch
        {
            private static void Postfix(UserLevelLoader __instance)
            {
                try
                {
                    if (__instance == null)
                        return;

                    string text = null;
                    try
                    {
                        text = LoadDoorSkinData();
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " sidecar load failed (fail open, stock doors): " + ex.Message);
                        return;
                    }
                    if (string.IsNullOrEmpty(text))
                    {
                        Debug.Log(kTag + " no doorskin data (stock level or missing file); doors left stock.");
                        return;
                    }

                    List<DoorSkinEntry> entries = ParseSidecar(text);
                    if (entries.Count == 0)
                    {
                        Debug.Log(kTag + " doorskin data parsed to 0 entries; doors left stock.");
                        return;
                    }

                    DoorBase[] doors;
                    try
                    {
                        doors = UnityEngine.Object.FindObjectsOfType<DoorBase>();
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " door enumeration failed (fail open): " + ex.Message);
                        return;
                    }

                    SkinCounts counts = new SkinCounts((doors != null) ? doors.Length : 0);
                    List<DoorBase> propDoors = new List<DoorBase>();
                    List<GameObject> propDoorRoots = new List<GameObject>();
                    DoorPropMirror.ClearRegistry();
                    if (doors != null)
                    {
                        for (int d = 0; d < doors.Length; d++)
                        {
                            try
                            {
                                GameObject root = ApplySkinToDoor(doors[d], entries, ref counts);
                                if (root != null)
                                {
                                    propDoors.Add(doors[d]);
                                    propDoorRoots.Add(root);
                                }
                            }
                            catch (Exception ex)
                            {
                                Debug.Log(kTag + " door " + d + " skipped (fail open): " + ex.Message);
                            }
                        }
                    }
                    // D3 PROP-DOOR MIRROR (Dec 1, benchmark, first door
                    // only; GENERALIZED Dec 1 to ALL Covert D prop
                    // doors, EXTENDED Dec 1 to the first Covert 1 door
                    // (room 22) -- see DoorPropMirror.cs): hide each prop
                    // door's stock renderers and animate the visible
                    // D3 prop to mirror it, with D3 timing (Covert D:
                    // leaf +X 3.54 m, latch +X 3.97 m, Animator 0.5x;
                    // Covert 1: 4-way split, per-state Animator speed
                    // open 0.89x / close 0.64x -- corrected Dec 2). Runs AFTER the skin loop so the [DoorSkin]
                    // counts below are final and unchanged; a missing
                    // prop leaves that stock door visible (fail-open
                    // per door -- the live .sp has no second prop yet).
                    // The registry is cleared once per level load
                    // before the loop (never per door -- clearing per
                    // door would wipe the first door's entry while
                    // setting up the second).
                    try
                    {
                        for (int i = 0; i < propDoors.Count; i++)
                            DoorPropMirror.TrySetupForDoor(propDoors[i], propDoorRoots[i]);
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " prop-door mirror failed (fail open): " + ex.Message);
                    }
                    Debug.Log(FormatSummaryLine(counts));
                    // DOOR PROBE (Nov 30): log per-renderer materials
                    // at load, and arm the 30 s re-read. Read-only;
                    // fail-open inside. The flight-3 log proves the
                    // trans-panel assignment code ran (skinned=69) but
                    // the pink persists -- this probe shows whether
                    // the clone is still held at render time.
                    #if DEBUG
                    try
                    {
                        DoorProbe.LogDoorMaterials("load");
                        DoorProbe.Arm();
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " door probe failed (fail open): " + ex.Message);
                    }
                    #endif // DEBUG
                    // DOOR PROBE 2 (Nov 30): shared-vs-instance
                    // materials + nearby non-door renderers.
                    // The probe flight proved the clone sticks in
                    // sharedMaterials, yet the panels render pink
                    // -- and a green Diffuse clone cannot render
                    // magenta (green zeroes red), so either the
                    // renderer uses a stale instance or the pink
                    // is on a non-door renderer. Read-only;
                    // fail-open inside (reading .materials may
                    // instantiate copies, never modified).
                    #if DEBUG
                    try
                    {
                        DoorProbe2.LogAll("load");
                        DoorProbe2.Arm();
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " door probe 2 failed (fail open): " + ex.Message);
                    }
                    #endif // DEBUG
                    // DOOR PROBE 3 (Dec 1): read-only runtime probe
                    // for the stuck-open four-way (ALIEN2) doors.
                    // Logs every door's state/timers once per second
                    // plus every OpenDoor / ForceClose / door-leaf
                    // collision call with its caller, so one flight
                    // names which timer-hold is keeping the doors
                    // open. Read-only; fail-open inside.
                    #if DEBUG
                    try
                    {
                        DoorProbe3.LogAllDoors("load");
                        DoorProbe3.Arm();
                    }
                    catch (Exception ex)
                    {
                        Debug.Log(kTag + " door probe 3 failed (fail open): " + ex.Message);
                    }
                    #endif // DEBUG
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " PostLoadCleanup postfix failed (fail open): " + ex.Message);
                }
                finally
                {
                    s_cloneSnapshot.Clear();
                }
            }

            // Returns the door root iff this is a prop door (first or
            // second Covert D door -- DoorPropMirror.IsPropDoor) AND
            // it matched + resolved its clone + was skinned (the happy
            // path) -- the Postfix hands that root to the prop-door
            // mirror. Every other path returns null (no mirror without
            // a successful skin).
            private static GameObject ApplySkinToDoor(DoorBase door, List<DoorSkinEntry> entries, ref SkinCounts counts)
            {
                if (door == null || door.transform == null)
                    return null;

                // DoorBase sits on the assembly child (_frame /
                // alien_door_02a / om_door_hatch_01a). Walk UP the
                // hierarchy to find the door root (FindDoorRootIndex):
                // the immediate parent is the fast path, the walk-up
                // covers deeper nesting, and the topmost ancestor is the
                // fallback. The ROOT's position is matchPos -- never the
                // DoorBase GO's own position, which is offset from the
                // root for ALIEN2 (alien_door_02a sits 3.0 m below it).
                // (Nov 30: the old single-hop code required the parent
                // name to start with uppercase "entity_DOOR_" under an
                // Ordinal comparison, which never matches the lowercase
                // runtime names -- so it always fell back to the panel
                // position and the 7 ALIEN2 doors went unmatched.)
                GameObject root = null;
                Vector3 matchPos = door.transform.position;
                Transform t = door.transform;
                List<string> chainNames = new List<string>();
                List<Transform> chain = new List<Transform>();
                while (t != null && chain.Count < 16)
                {
                    chain.Add(t);
                    chainNames.Add((t.gameObject != null) ? t.gameObject.name : null);
                    t = t.parent;
                }
                int rootIdx = FindDoorRootIndex(chainNames);
                if (rootIdx >= 0 && rootIdx < chain.Count)
                {
                    root = chain[rootIdx].gameObject;
                    matchPos = chain[rootIdx].position;
                }
                if (root == null)
                    root = door.gameObject;

                int matchIdx = FindMatch(matchPos, entries, kMatchToleranceM);
                if (matchIdx < 0)
                {
                    counts.doorsUnmatched++;
                    return null;
                }
                DoorSkinEntry entry = entries[matchIdx];

                Material clone;
                if (!TryResolveClone(entry.cloneGuid, s_cloneSnapshot, out clone))
                {
                    counts.doorsMissingClone++;
                    return null;
                }
                counts.doorsMatched++;
                if (!counts.typesApplied.Contains(entry.d3Type))
                    counts.typesApplied.Add(entry.d3Type);

                MeshRenderer[] renderers = root.GetComponentsInChildren<MeshRenderer>(true);
                if (renderers == null)
                    return null;

                // REAL-CLONE FIX (Nov 30): if the resolved clone is a
                // Cmd 11 green-Diffuse fallback (the base stock name was
                // not in ResourceDatabase.m_materials), build a real
                // Standard-shader copy from the stock material on this
                // door and use it instead. The snapshot entry is replaced
                // so later doors of the type resolve the real clone
                // directly. The renderers still hold stock here (the
                // skinning loop below has not run yet). Fail-open: if the
                // real clone cannot be built, the fallback stays in
                // place (it renders dark metal on the leaves, just with
                // a green tint).
                if (IsFallbackClone(clone))
                {
                    Material real = BuildRealCloneFromStock(entry, clone, renderers);
                    if (real != null)
                    {
                        s_cloneSnapshot[entry.cloneGuid] = real;
                        clone = real;
                        Debug.Log(kTag + " real-clone built for " + entry.d3Type + ": " + real.name + " shader=" + ((real.shader != null) ? real.shader.name : "?") + " tex=" + ((real.mainTexture != null) ? real.mainTexture.name : "null"));
                    }
                }

                int skinnedBefore = counts.renderersSkinned;
                int skippedOtherBefore = counts.skippedNotStock;
                for (int i = 0; i < renderers.Length; i++)
                {
                    MeshRenderer renderer = renderers[i];
                    if (renderer == null)
                        continue;
                    string rendererName = (renderer.gameObject != null) ? renderer.gameObject.name : null;
                    string matName = (renderer.sharedMaterial != null) ? renderer.sharedMaterial.name : null;
                    SkinDecision decision = DecideRenderer(rendererName, matName, entry.stockMaterials);
                    switch (decision)
                    {
                        case SkinDecision.Skin:
                            // Per-renderer sharedMaterial ONLY when the
                            // renderer has nothing to fill. If it has a
                            // null slot (FACTORY1 sliding doors: slot 1
                            // is null in the stock prefab and renders
                            // pink) or a stock-listed later slot (slot 2
                            // stripewarning_01 -- see TryFillSlots),
                            // fill/replace those slots with the clone
                            // via that helper's array write instead; it
                            // counts the renderer itself.
                            if (!TryFillSlots(renderer, entry.stockMaterials, clone, ref counts))
                            {
                                renderer.sharedMaterial = clone;
                                counts.renderersSkinned++;
                            }
                            break;
                        case SkinDecision.SkipAutomap:
                            counts.skippedAutomap++;
                            break;
                        case SkinDecision.SkipNullMaterial:
                            counts.skippedNull++;
                            break;
                        case SkinDecision.SkipGlow:
                            // Trans-panel: slot 0 is glow, but a later
                            // slot may be a stock material (alien_door_02)
                            // that renders magenta. If so, skin the whole
                            // renderer with the clone (see
                            // TrySkinGlowRenderer -- null slots preserved).
                            // Otherwise the glow renderer stays untouched.
                            if (TrySkinGlowRenderer(renderer, entry.stockMaterials, clone, ref counts))
                                break;
                            counts.skippedGlow++;
                            break;
                        default:
                            counts.skippedNotStock++;
                            break;
                    }
                }

                // Zero-skin fallback (Dec 22 2026, see
                // ShouldFallbackSkin): stock list matched no
                // renderer on a matched door -- skin by prefab
                // material instead of shipping stock silently.
                // skipped_other is un-counted for the renderers
                // the fallback skins, so the summary line reads
                // what the player sees.
                if (ShouldFallbackSkin(
                        counts.renderersSkinned - skinnedBefore,
                        counts.skippedNotStock - skippedOtherBefore))
                {
                    int fallbackSkinned = 0;
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        MeshRenderer renderer = renderers[i];
                        if (renderer == null)
                            continue;
                        string rendererName = (renderer.gameObject != null) ? renderer.gameObject.name : null;
                        string matName = (renderer.sharedMaterial != null) ? renderer.sharedMaterial.name : null;
                        if (DecideRendererFallback(rendererName, matName) != SkinDecision.Skin)
                            continue;
                        if (!TryFillSlots(renderer, entry.stockMaterials, clone, ref counts))
                        {
                            renderer.sharedMaterial = clone;
                            counts.renderersSkinned++;
                        }
                        fallbackSkinned++;
                    }
                    counts.skippedNotStock -= fallbackSkinned;
                    Debug.Log(kTag + " FALLBACK " + entry.d3Type +
                        " at " + matchPos + ": stock list [" +
                        string.Join(",", entry.stockMaterials.ToArray()) +
                        "] matched 0 renderers; skinned " +
                        fallbackSkinned +
                        " by prefab-material fallback (stale skin_materials?)");
                }

                // Dec 2 (ALIEN2 glow): every matched ALIEN2 door
                // gets its stock prefab lights disabled -- ALL 7
                // ALIEN2 doors (rooms 22, 23, 24, 43, 83, 94, 95),
                // not just the prop doors: a stock-only ALIEN2 door
                // glows exactly like a prop door's hidden stock door.
                // FACTORY1 doors have no lights (the gate returns
                // false for them). The disable is registered on the
                // mirror's hide registry so a failed mirror setup
                // keeps it and KeepHidden re-applies it; a door whose
                // clone failed to resolve (return above) never gets
                // here, so it keeps its lights -- fail-open per door.
                // DisableDoorLights is fail-open internally, so a
                // light failure can never affect the skinning.
                if (IsAlien2Prefab(entry.prefab))
                    DoorPropMirror.DisableDoorLights(door, root, DoorPropMirror.DoorLabel(matchPos));

                // Prop doors only: the prop-door mirror takes this
                // root iff a covertd prop may sit at this door's
                // position (first or second Covert D door, or the
                // first Covert 1 door -- DoorPropMirror.IsPropDoor)
                // OR this is a Covert 1 door by TYPE (PTMC Covert 1
                // -- DoorPropMirror.IsCovert1PropDoor). The Covert 1
                // mirror is keyed by prop type, not by room: any
                // Covert 1 door with a door1sean prop at its position
                // gets mirrored (room 22 first), and a Covert 1 door
                // with no prop yet fails open in TrySetupForDoor, so
                // the other six Covert 1 doors need no DLL change
                // when the converter emits their props. Any other
                // door returns null -- the mirror never sees it.
                return (DoorPropMirror.IsPropDoor(matchPos) || DoorPropMirror.IsCovert1PropDoor(entry.d3Type)) ? root : null;
            }

            // Runtime wrapper for IsFallbackCloneDesc: extracts the
            // shader name + color from a Material. Returns false if
            // anything cannot be read (fail-open: not a fallback).
            private static bool IsFallbackClone(Material clone)
            {
                if (clone == null || clone.shader == null)
                    return false;
                string shaderName = null;
                try { shaderName = clone.shader.name; } catch { return false; }
                Color c;
                try { c = clone.color; } catch { return false; }
                return IsFallbackCloneDesc(shaderName, c.r, c.g, c.b);
            }

            // Build a REAL Standard-shader copy of the base stock
            // material for a fallback clone. The stock material is read
            // off the door itself: the renderers still hold stock here
            // (the skinning loop has not run yet), so the first renderer
            // whose sharedMaterial is the entry's base stock
            // (stockMaterials[0], e.g. alien_door_02) supplies it.
            // Returns null on any failure (fail-open: caller keeps the
            // fallback clone). The real clone is new Material(stock) --
            // Standard shader, white, all stock maps (bump, metallic,
            // emission) -- with the D3 texture pasted on from the
            // fallback clone's _MainTex. _EmissionColor is reset to black
            // as a safeguard: stock alien_door_02 carries (15, 3.84,
            // 0.53) with a black emission map, so its emission is ~0 --
            // but if the emission map ever failed to load, the Standard
            // shader would emit that bright color; the Covert D clone's
            // stock metalbeam_01 already has black emission, and the
            // D_1top texture carries no emission, so black is correct.
            private static Material BuildRealCloneFromStock(DoorSkinEntry entry, Material fallbackClone, MeshRenderer[] renderers)
            {
                if (entry.stockMaterials == null || entry.stockMaterials.Count == 0)
                    return null;
                if (fallbackClone == null || fallbackClone.mainTexture == null)
                    return null;
                Texture d3Texture = fallbackClone.mainTexture;
                Material stock = null;
                if (renderers != null)
                {
                    for (int i = 0; i < renderers.Length && stock == null; i++)
                    {
                        MeshRenderer r = renderers[i];
                        if (r == null || r.sharedMaterial == null)
                            continue;
                        string n = r.sharedMaterial.name;
                        if (string.IsNullOrEmpty(n))
                            continue;
                        // Only the BASE stock (stockMaterials[0]) is a
                        // valid copy source -- never the glow (it has a
                        // custom shader and is never the base).
                        if (string.Equals(n, entry.stockMaterials[0], StringComparison.OrdinalIgnoreCase))
                            stock = r.sharedMaterial;
                    }
                }
                if (stock == null)
                    return null;
                Material real = null;
                try
                {
                    real = new Material(stock);
                    real.mainTexture = d3Texture;
                    try { real.SetColor("_EmissionColor", Color.black); } catch { }
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " real-clone build failed (fail open): " + ex.Message);
                    return null;
                }
                return real;
            }

            // Replace a glow renderer's materials with the clone,
            // preserving null slots. Returns true iff the renderer was
            // re-skinned (it had a stock material in a later slot).
            // Only called for a SkipGlow renderer (slot 0 is glow).
            // The sharedMaterials array write is confined to this helper
            // and TryFillSlots (Dec 1 -- the slot fill for SKINNED
            // renderers); this helper preserves null slots as null,
            // because a glow renderer is never the factory1 null-slot
            // case.
            private static bool TrySkinGlowRenderer(MeshRenderer renderer, List<string> stockMaterials, Material clone, ref SkinCounts counts)
            {
                if (renderer == null || clone == null)
                    return false;
                Material[] mats = renderer.sharedMaterials;
                if (mats == null || mats.Length < 2)
                    return false;
                string[] names = new string[mats.Length];
                for (int i = 0; i < mats.Length; i++)
                    names[i] = (mats[i] != null) ? mats[i].name : null;
                if (!ShouldSkinGlowRenderer(names, stockMaterials))
                    return false;
                Material[] replacement = new Material[mats.Length];
                for (int i = 0; i < mats.Length; i++)
                    replacement[i] = (mats[i] != null) ? clone : null;
                renderer.sharedMaterials = replacement;
                counts.renderersSkinned++;
                return true;
            }

            // Fill the null slot(s) of a SKINNED renderer with the clone
            // and replace any later stock-listed slot (Dec 1 P0: the
            // FACTORY1 sliding panels' slot-2 stripewarning_01 hazard
            // trim) with the clone. Returns true iff it wrote (the
            // caller then skips the single-slot sharedMaterial
            // assignment). Counts the renderer as skinned once + one
            // filledNull per null slot filled + one filledStock per
            // later stock-listed slot replaced (slot 0 is the decided
            // stock slot and is never counted as a fill). Only fires
            // when the renderer has a null or stock-listed later slot;
            // otherwise the caller falls back to the per-renderer
            // assignment. This is the SECOND sharedMaterials array
            // write in the file (the first is TrySkinGlowRenderer,
            // which PRESERVES nulls for glow renderers); both are
            // confined helpers, and this one is the only place a null
            // slot is ever written into.
            private static bool TryFillSlots(MeshRenderer renderer, List<string> stockMaterials, Material clone, ref SkinCounts counts)
            {
                if (renderer == null || clone == null)
                    return false;
                Material[] mats = renderer.sharedMaterials;
                if (mats == null || mats.Length < 2)
                    return false;
                string[] names = new string[mats.Length];
                for (int i = 0; i < mats.Length; i++)
                    names[i] = (mats[i] != null) ? mats[i].name : null;
                bool[] replace = BuildSlotFillReplacement(names, stockMaterials);
                if (replace == null)
                    return false;
                Material[] replacement = new Material[mats.Length];
                int filled = 0;
                int filledStock = 0;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (replace[i])
                    {
                        if (mats[i] == null)
                            filled++;
                        else if (i > 0)
                            filledStock++;
                        replacement[i] = clone;
                    }
                    else
                    {
                        replacement[i] = mats[i];
                    }
                }
                renderer.sharedMaterials = replacement;
                counts.renderersSkinned++;
                counts.filledNull += filled;
                counts.filledStock += filledStock;
                return true;
            }
        }
    }
}
