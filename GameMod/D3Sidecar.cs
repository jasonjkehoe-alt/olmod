using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace GameMod
{
    // D3 sidecar loader (Universalization Phase 2b-1, Dec 11, 2026).
    //
    // Contract: docs/sidecar-contract.md in the converter repo
    // (schema_version 1). One JSON sidecar per D3-converted
    // single-player level, "<level_tag>-sidecar.json", emitted by the
    // converter loose beside the level's .sp and bound to the .sp
    // from the same convert. This loader is the first DLL consumer
    // infrastructure; SwatterAim + SwatterHp are the first consumers
    // (swatters[]), DataClawMotion + LoginAlarm the second
    // (consoles[] / claws[] / alarm, Phase 2b-2), TrapdoorMotion
    // the third (pits[], Phase 2b-3). Later consumers
    // extend SidecarData section by section -- the parsed root is
    // retained for that.
    //
    // Resolution is STRICT and per-level only (contract section 1):
    // exactly "<Level.FileName>-sidecar.json" in the directory of the
    // loaded level's file (next to its .sp). There are deliberately
    // NO fallbacks: no "<Mission.FileName>-sidecar", no bare
    // "sidecar", no OLMODDIR / Config.OLModDir override, and no zip
    // entry try. Those fallback shapes are the verified
    // contamination paths in the older loaders (GuidebotBnodes,
    // DoorSkinFix, MatcenSkinFix, PresetData): a level missing its
    // own sidecar silently loads another level's data. The loose
    // file beside the .sp is authoritative; the copy inside the
    // level zip is packaging, not a load path. A level with no
    // sidecar beside its .sp is not a D3-converted level (or the
    // deploy is incomplete) and gets NO D3 sidecar behaviour.
    //
    // Binding enforcement (contract section 2 -- header presence
    // without enforcement is the verified bnodes failure mode):
    // format must be "D3SIDECAR", schema_version must be a version
    // this loader understands (1), level_tag must equal the loaded
    // level's file name, sp_file must name that level's .sp,
    // sp_segment_count must equal the loaded level's segment count
    // (GameManager.m_level_data.Segments.Length), and sp_sha256 must
    // equal the SHA-256 of the .sp file when that file can be
    // hashed. If no .sp file can be located to hash (a load path
    // this loader does not know), checks 1-3 still apply and the
    // hash gap is logged loudly, never silent (contract section 2
    // item 4). A .sp that exists but cannot be read is a refusal,
    // not a gap.
    //
    // Refusal semantics: log loudly naming the reason, return null,
    // consumers treat the sidecar as absent (feature off). NEVER
    // fall back to hardcoded literals (they are being deleted
    // consumer by consumer), to another file, or to a partial
    // parse. A stale sidecar beside a newer .sp refuses -- that is
    // correct behaviour; the pair must deploy from the same
    // convert. Loading never crashes the game: missing file,
    // malformed JSON, wrong schema, unreadable .sp -- all refuse
    // cleanly with a log line.
    //
    // Caching: one result (data or refusal) per level identity
    // (file name + file path + zip path), same pattern as
    // GuidebotBnodes, so a refusal logs once per level instead of
    // spamming per robot / per frame. The one non-cached outcome is
    // "level geometry not ready yet" (m_level_data / Segments not
    // populated): that returns null transiently and retries on the
    // next consumer call, because caching it would poison the level
    // if a consumer ever runs before geometry is set. Consumers run
    // at level init (ReadPresetData postfix, Robot.Start), when
    // geometry is expected to be present.
    //
    // ParseAndValidate is deliberately free of game state and
    // logging (it returns the refusal reason), and LogSink is a
    // capture seam, so the offline verifier harness can drive the
    // exact shipped loader (Get() included, with fake level state)
    // against synthetic / perturbed / malformed / missing sidecars
    // and decoy fallback files. Get() is the only entry point game
    // code uses.
    internal static class D3Sidecar
    {
        private const int kSchemaVersion = 1;
        private const string kFormat = "D3SIDECAR";

        // Sections the contract says are always present
        // (schema_version 1). Presence is required even for sections
        // no consumer reads yet: a truncated sidecar must refuse,
        // not half-load. Deep validation of a section lands with
        // its consumer.
        private static readonly string[] kRequiredArraySections = new string[]
        {
            "doors", "circular_doors", "pits", "consoles", "claws",
            "swatters", "pickups", "matcens", "forcefields",
            "relentless_spawns", "guidebot_legs",
        };

        internal class SwatterRecord
        {
            public Vector3 Pos;
            public string EnemyType;
            public int Segnum; // -1 when the record carries none
        }

        // consoles[] record (contract section 4): one list serves
        // DataClawMotion (role selects the animation variant) and
        // LoginAlarm (the alarm record resolves to one of these).
        // Role is primary_console | left_console | right_console |
        // console; the named roles are unique per level (validated
        // below), generic "console" records may repeat.
        internal class ConsoleRecord
        {
            public string Role;
            public string Name; // D3 object name, may be null
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public int MineIndex; // -1 when the record carries none
        }

        // claws[] record (contract section 4). Deep-validated and
        // exposed, but no consumer reads claw positions yet:
        // DataClawMotion finds the claw carrier by runtime search
        // (nearest moving_sm0 to the touched console) and never
        // had claw position literals to migrate. The records are
        // here so a malformed section refuses like any other, and
        // so a future consumer does not re-parse the root.
        internal class ClawRecord
        {
            public string Name; // D3 object name, may be null
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public int MineIndex; // -1 when the record carries none
        }

        // pits[] record (contract section 4): trapdoor pits,
        // role trapdoor_pit. The role is what separates these
        // mine_26 carriers from circular_doors[] (same mine
        // index, different section -- circular-door records are
        // never parsed into this list, so TrapdoorMotion cannot
        // fire on one). Pos is the emitted prop position
        // (converter-adjusted; ~1.1 m in Y from the raw D3 door
        // position), which is where the carrier sits in the
        // scene and where the deleted 2-dp literals pointed.
        internal class PitRecord
        {
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public int MineIndex; // -1 when the record carries none
            public string D3Type; // may be null
        }

        // alarm record (contract section 4): the D3 script
        // event-audio mapping. Console is the consoles[] record
        // console_pos/console_name resolved to during validation
        // (the contract guarantees console_pos is identical to
        // that record's pos; a sidecar where it resolves to no
        // console, or to two, refuses). SirenFile/VoiceFile are
        // bare .wav file names shipped next to GameMod.dll.
        internal class AlarmRecord
        {
            public string ConsoleName; // may be null
            public Vector3 ConsolePos;
            public ConsoleRecord Console;
            public string SirenFile;
            public string VoiceFile;
        }

        internal class SidecarData
        {
            public string LevelTag;
            public int SegmentCount;
            public string SpSha256;
            public bool SpHashVerified; // false = logged hash gap
            public JObject Root; // retained for later consumers
            public List<SwatterRecord> Swatters = new List<SwatterRecord>();
            public List<ConsoleRecord> Consoles = new List<ConsoleRecord>();
            public List<ClawRecord> Claws = new List<ClawRecord>();
            public List<PitRecord> Pits = new List<PitRecord>();
            public AlarmRecord Alarm; // null = level has no alarm

            // Typed-then-nearest Swatter match (contract section 3):
            // the caller has already identified the candidate robot;
            // here the record's enemy_type must match the robot's
            // type name AND the robot must sit within tolerance of
            // exactly one Swatter record. Two records within
            // tolerance is ambiguous -- refuse that match (the
            // caller logs) rather than guess. On L1 the two records
            // are ~57 m apart, so this never triggers there.
            public bool MatchesSwatter(Vector3 pos, string enemyTypeName,
                float tolerance, out bool ambiguous)
            {
                ambiguous = false;
                int matches = 0;
                foreach (SwatterRecord rec in Swatters)
                {
                    if (rec.EnemyType != enemyTypeName)
                        continue;
                    if (Vector3.Distance(pos, rec.Pos) <= tolerance)
                        matches++;
                }
                if (matches > 1)
                {
                    ambiguous = true;
                    return false;
                }
                return matches == 1;
            }

            // Console match for a touched console carrier
            // (contract section 3, typed-then-nearest): the carrier
            // must sit within tolerance of exactly one consoles[]
            // record; that record's role is the type. Two records
            // within tolerance is ambiguous -- return null with
            // ambiguous set (the caller logs) rather than guess
            // which console was touched. On L1 the consoles are
            // ~73-78 m apart, so this never triggers there.
            public ConsoleRecord MatchConsole(Vector3 pos,
                float tolerance, out bool ambiguous)
            {
                ambiguous = false;
                ConsoleRecord found = null;
                foreach (ConsoleRecord rec in Consoles)
                {
                    if (Vector3.Distance(pos, rec.Pos) <= tolerance)
                    {
                        if (found != null)
                        {
                            ambiguous = true;
                            return null;
                        }
                        found = rec;
                    }
                }
                return found;
            }

            // Trapdoor pit match for a moving_sm2 carrier
            // (contract section 3, typed-then-nearest): the caller
            // has identified the carrier by name; here it must sit
            // within tolerance of a pits[] record (role
            // trapdoor_pit, validated at parse). Unlike the
            // console variant match there is no per-record choice
            // to make -- every pit record means the same thing
            // (attach trapdoor motion) -- so two records within
            // tolerance is not ambiguity and still matches, exactly
            // as the deleted literal OR-gate behaved. A
            // circular-door carrier matches nothing: its record
            // lives in circular_doors[], which is never parsed
            // into Pits.
            public bool MatchesPit(Vector3 pos, float tolerance)
            {
                foreach (PitRecord rec in Pits)
                {
                    if (Vector3.Distance(pos, rec.Pos) <= tolerance)
                        return true;
                }
                return false;
            }
        }

        // Log seam: null in game (Debug.Log). The offline verifier
        // harness sets this to capture refusal lines, because
        // UnityEngine.Debug.Log cannot run outside the game. It
        // changes nothing about what is logged.
        internal static Action<string> LogSink;

        private static void Log(string message)
        {
            if (LogSink != null)
                LogSink(message);
            else
                Debug.Log(message); // seam default
        }

        private static SidecarData s_data;
        private static string s_levelKey;
        private static bool s_refused;
        private static string s_transientLoggedKey;

        // The bound sidecar for the loaded level, or null when
        // absent / refused (feature off; the refusal has been
        // logged loudly, once per level). Never throws.
        internal static SidecarData Get()
        {
            string levelName = null;
            string levelPath = null;
            string zipPath = null;
            try
            {
                if (GameplayManager.Level != null)
                {
                    levelName = GameplayManager.Level.FileName;
                    levelPath = GameplayManager.Level.FilePath;
                    zipPath = GameplayManager.Level.ZipPath;
                }
            }
            catch (Exception) { }

            if (string.IsNullOrEmpty(levelName))
            {
                LogTransientOnce("no-level",
                    "[D3Sidecar] REFUSED: no level identity available; " +
                    "D3 sidecar behaviour OFF.");
                return null;
            }

            string key = levelName + "|" + (levelPath ?? "") + "|" + (zipPath ?? "");
            if (s_levelKey == key)
            {
                if (s_data != null)
                    return s_data;
                if (s_refused)
                    return null;
            }

            try
            {
                return LoadForLevel(key, levelName, levelPath);
            }
            catch (Exception ex)
            {
                // Loading must never crash the game.
                return Refuse(key, levelName,
                    "loader exception: " + ex.ToString());
            }
        }

        private static SidecarData LoadForLevel(string key, string levelName,
            string levelPath)
        {
            bool multiplayer = false;
            bool isAddOn = false;
            try { multiplayer = GameplayManager.IsMultiplayer; } catch (Exception) { }
            try { isAddOn = GameplayManager.Level.IsAddOn; } catch (Exception) { }
            if (multiplayer)
                return Refuse(key, levelName,
                    "multiplayer level; the D3 sidecar is single-player only");
            if (!isAddOn)
                return Refuse(key, levelName,
                    "not an add-on level; no D3 sidecar applies");

            string segmentDetail;
            int segmentCount = LoadedSegmentCount(out segmentDetail);
            if (segmentCount <= 0)
            {
                // Geometry not populated yet: transient, NOT cached,
                // so the next consumer call retries instead of the
                // level being poisoned by an early call.
                LogTransientOnce(key,
                    "[D3Sidecar] level geometry not ready for " + levelName +
                    " (" + segmentDetail + "); sidecar load deferred, " +
                    "D3 sidecar behaviour OFF until it resolves.");
                return null;
            }

            string levelDir = null;
            try { levelDir = Path.GetDirectoryName(levelPath); }
            catch (Exception) { }
            if (string.IsNullOrEmpty(levelDir))
                return Refuse(key, levelName,
                    "cannot resolve the loaded level's directory from " +
                    "FilePath '" + (levelPath ?? "<null>") + "'");

            // Strict per-level resolution: exactly this one path.
            string sidecarPath = Path.Combine(levelDir,
                levelName + "-sidecar.json");
            if (!File.Exists(sidecarPath))
                return Refuse(key, levelName,
                    "no sidecar beside the .sp (expected " + sidecarPath +
                    "); not a D3-converted level or incomplete deploy");

            string text;
            try { text = File.ReadAllText(sidecarPath); }
            catch (Exception ex)
            {
                return Refuse(key, levelName,
                    "sidecar unreadable (" + sidecarPath + "): " + ex.Message);
            }

            // sp_sha256 binding: hash the .sp the level was loaded
            // from when it can be located. FilePath itself when it
            // is the .sp; otherwise the sibling "<level>.sp" beside
            // it (the deploy model ships loose .sp + sidecar
            // together). No locatable .sp = logged gap, checks 1-3
            // still enforced. An existing but unreadable .sp
            // refuses.
            string spHash = null;
            string spHashSource = null;
            string spCandidate = null;
            if (!string.IsNullOrEmpty(levelPath) &&
                levelPath.EndsWith(".sp", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(levelPath))
            {
                spCandidate = levelPath;
            }
            else
            {
                string sibling = Path.Combine(levelDir, levelName + ".sp");
                if (File.Exists(sibling))
                    spCandidate = sibling;
            }
            if (spCandidate != null)
            {
                try
                {
                    spHash = Sha256HexOfFile(spCandidate);
                    spHashSource = spCandidate;
                }
                catch (Exception ex)
                {
                    return Refuse(key, levelName,
                        ".sp present but unhashable (" + spCandidate +
                        "): " + ex.Message);
                }
            }

            string reason;
            SidecarData data = ParseAndValidate(text, levelName,
                segmentCount, spHash, out reason);
            if (data == null)
                return Refuse(key, levelName, reason);

            data.SpHashVerified = spHash != null;
            s_data = data;
            s_refused = false;
            s_levelKey = key;
            if (spHash == null)
            {
                Log("[D3Sidecar] WARNING: could not locate the .sp " +
                    "file for " + levelName + " to verify sp_sha256; " +
                    "binding enforced on format/schema/level_tag/" +
                    "sp_segment_count only (contract section 2 hash gap).");
            }
            Log("[D3Sidecar] loaded sidecar for " + levelName +
                " (" + sidecarPath + "): schema_version " + kSchemaVersion +
                ", segments " + data.SegmentCount +
                ", swatters " + data.Swatters.Count +
                ", consoles " + data.Consoles.Count +
                ", claws " + data.Claws.Count +
                ", pits " + data.Pits.Count +
                ", alarm " + (data.Alarm != null ? "yes" : "no") +
                ", sp_sha256 " + (data.SpHashVerified
                    ? "verified against " + spHashSource
                    : "NOT verified (hash gap, see warning)"));
            return data;
        }

        private static SidecarData Refuse(string key, string levelName,
            string reason)
        {
            s_data = null;
            s_refused = true;
            s_levelKey = key;
            Log("[D3Sidecar] REFUSED for level " + levelName + ": " +
                reason + " -- D3 sidecar behaviour OFF for this level " +
                "(no fallback to literals or another file).");
            return null;
        }

        private static void LogTransientOnce(string key, string message)
        {
            if (s_transientLoggedKey == key)
                return;
            s_transientLoggedKey = key;
            Log(message);
        }

        private static int LoadedSegmentCount(out string detail)
        {
            detail = "segment count unavailable";
            try
            {
                if (GameManager.m_level_data == null)
                {
                    detail = "GameManager.m_level_data is null";
                    return -1;
                }
                if (GameManager.m_level_data.Segments == null)
                {
                    detail = "LevelData.Segments is null";
                    return -1;
                }
                return GameManager.m_level_data.Segments.Length;
            }
            catch (Exception ex)
            {
                detail = "segment count read threw: " + ex.Message;
                return -1;
            }
        }

        private static string Sha256HexOfFile(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                char[] hex = new char[hash.Length * 2];
                const string digits = "0123456789abcdef";
                for (int i = 0; i < hash.Length; i++)
                {
                    hex[i * 2] = digits[hash[i] >> 4];
                    hex[i * 2 + 1] = digits[hash[i] & 0xF];
                }
                return new string(hex);
            }
        }

        // Pure validation + parse (no game state, no logging):
        // returns the data, or null with refusalReason naming the
        // exact binding/schema failure. expectedSpSha256 may be
        // null only for the logged hash-gap path in Get(); when
        // non-null it must match exactly. Never throws.
        internal static SidecarData ParseAndValidate(string text,
            string expectedLevelTag, int expectedSegmentCount,
            string expectedSpSha256, out string refusalReason)
        {
            refusalReason = null;
            try
            {
                if (string.IsNullOrEmpty(text))
                {
                    refusalReason = "empty sidecar file";
                    return null;
                }
                JObject root;
                try { root = JObject.Parse(text); }
                catch (Exception ex)
                {
                    refusalReason = "malformed JSON: " + ex.Message;
                    return null;
                }
                if (root == null)
                {
                    refusalReason = "sidecar root is not a JSON object";
                    return null;
                }

                string format = GetString(root, "format");
                if (format != kFormat)
                {
                    refusalReason = "bad format (expected " + kFormat +
                        ", got " + (format ?? "<missing>") + ")";
                    return null;
                }
                int schemaVersion;
                if (!GetInt(root, "schema_version", out schemaVersion))
                {
                    refusalReason = "schema_version missing or not an integer";
                    return null;
                }
                if (schemaVersion != kSchemaVersion)
                {
                    refusalReason = "unsupported schema_version " +
                        schemaVersion + " (this loader understands " +
                        kSchemaVersion + ")";
                    return null;
                }
                string levelTag = GetString(root, "level_tag");
                if (levelTag != expectedLevelTag)
                {
                    refusalReason = "level_tag mismatch (sidecar " +
                        (levelTag ?? "<missing>") + ", loaded level " +
                        expectedLevelTag + ")";
                    return null;
                }
                string spFile = GetString(root, "sp_file");
                if (spFile != expectedLevelTag + ".sp")
                {
                    refusalReason = "sp_file mismatch (sidecar " +
                        (spFile ?? "<missing>") + ", expected " +
                        expectedLevelTag + ".sp)";
                    return null;
                }
                int segmentCount;
                if (!GetInt(root, "sp_segment_count", out segmentCount))
                {
                    refusalReason = "sp_segment_count missing or not an integer";
                    return null;
                }
                if (segmentCount != expectedSegmentCount)
                {
                    refusalReason = "sp_segment_count mismatch (sidecar " +
                        segmentCount + ", loaded level " +
                        expectedSegmentCount + "); stale sidecar beside " +
                        "a different .sp";
                    return null;
                }
                string spSha256 = GetString(root, "sp_sha256");
                if (!IsSha256Hex(spSha256))
                {
                    refusalReason = "sp_sha256 missing or not 64 hex chars";
                    return null;
                }
                if (expectedSpSha256 != null &&
                    !string.Equals(spSha256, expectedSpSha256,
                        StringComparison.OrdinalIgnoreCase))
                {
                    refusalReason = "sp_sha256 mismatch (sidecar " +
                        spSha256 + ", .sp on disk " + expectedSpSha256 +
                        "); sidecar and .sp are not from the same convert";
                    return null;
                }

                foreach (string section in kRequiredArraySections)
                {
                    if (!(root[section] is JArray))
                    {
                        refusalReason = "required section '" + section +
                            "' missing or not an array";
                        return null;
                    }
                }
                if (root["alarm"] == null)
                {
                    refusalReason = "required section 'alarm' missing";
                    return null;
                }
                if (!(root["nav"] is JObject))
                {
                    refusalReason = "required section 'nav' missing or " +
                        "not an object";
                    return null;
                }

                var data = new SidecarData();
                data.LevelTag = levelTag;
                data.SegmentCount = segmentCount;
                data.SpSha256 = spSha256.ToLowerInvariant();
                data.Root = root;

                JArray swatters = (JArray)root["swatters"];
                for (int i = 0; i < swatters.Count; i++)
                {
                    JObject rec = swatters[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "swatters[" + i + "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "swatter")
                    {
                        refusalReason = "swatters[" + i + "] role is " +
                            (role ?? "<missing>") + ", expected swatter";
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "swatters[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    string enemyType = GetString(rec, "enemy_type");
                    if (string.IsNullOrEmpty(enemyType))
                    {
                        refusalReason = "swatters[" + i +
                            "] enemy_type missing";
                        return null;
                    }
                    int segnum = -1;
                    JToken segToken = rec["segnum"];
                    if (segToken != null &&
                        segToken.Type != JTokenType.Null)
                    {
                        if (!GetInt(rec, "segnum", out segnum) ||
                            segnum < 0 || segnum >= segmentCount)
                        {
                            refusalReason = "swatters[" + i +
                                "] segnum outside the level's segment " +
                                "count " + segmentCount;
                            return null;
                        }
                    }
                    data.Swatters.Add(new SwatterRecord
                    {
                        Pos = pos,
                        EnemyType = enemyType,
                        Segnum = segnum,
                    });
                }

                // consoles[] deep validation (Phase 2b-2 consumer):
                // role in the contract set, 3 finite pos numbers,
                // segnum in range when present, and each named role
                // (primary/left/right) at most once -- DataClawMotion
                // selects its animation variant by role, so a
                // duplicate named role would be ambiguous data.
                JArray consoles = (JArray)root["consoles"];
                var namedRoles = new HashSet<string>();
                for (int i = 0; i < consoles.Count; i++)
                {
                    JObject rec = consoles[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "consoles[" + i + "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "primary_console" &&
                        role != "left_console" &&
                        role != "right_console" && role != "console")
                    {
                        refusalReason = "consoles[" + i + "] role is " +
                            (role ?? "<missing>") + ", expected " +
                            "primary_console|left_console|right_console|console";
                        return null;
                    }
                    if (role != "console" && !namedRoles.Add(role))
                    {
                        refusalReason = "consoles[" + i + "] duplicates " +
                            "named role " + role;
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "consoles[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    string name;
                    if (!GetNullableString(rec, "name", out name))
                    {
                        refusalReason = "consoles[" + i +
                            "] name is not a string or null";
                        return null;
                    }
                    int segnum;
                    if (!GetSegnum(rec, segmentCount, out segnum))
                    {
                        refusalReason = "consoles[" + i +
                            "] segnum outside the level's segment " +
                            "count " + segmentCount;
                        return null;
                    }
                    int mineIndex;
                    if (!GetNullableInt(rec, "mine_index", out mineIndex))
                    {
                        refusalReason = "consoles[" + i +
                            "] mine_index is not an integer or null";
                        return null;
                    }
                    data.Consoles.Add(new ConsoleRecord
                    {
                        Role = role,
                        Name = name,
                        Pos = pos,
                        Segnum = segnum,
                        MineIndex = mineIndex,
                    });
                }

                // claws[] deep validation (Phase 2b-2): same shape
                // discipline as consoles[], role fixed to dataclaw.
                JArray claws = (JArray)root["claws"];
                for (int i = 0; i < claws.Count; i++)
                {
                    JObject rec = claws[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "claws[" + i + "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "dataclaw")
                    {
                        refusalReason = "claws[" + i + "] role is " +
                            (role ?? "<missing>") + ", expected dataclaw";
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "claws[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    string name;
                    if (!GetNullableString(rec, "name", out name))
                    {
                        refusalReason = "claws[" + i +
                            "] name is not a string or null";
                        return null;
                    }
                    int segnum;
                    if (!GetSegnum(rec, segmentCount, out segnum))
                    {
                        refusalReason = "claws[" + i +
                            "] segnum outside the level's segment " +
                            "count " + segmentCount;
                        return null;
                    }
                    int mineIndex;
                    if (!GetNullableInt(rec, "mine_index", out mineIndex))
                    {
                        refusalReason = "claws[" + i +
                            "] mine_index is not an integer or null";
                        return null;
                    }
                    data.Claws.Add(new ClawRecord
                    {
                        Name = name,
                        Pos = pos,
                        Segnum = segnum,
                        MineIndex = mineIndex,
                    });
                }

                // pits[] deep validation (Phase 2b-3 consumer):
                // role fixed to trapdoor_pit (a circular_door
                // record smuggled into pits[] is malformed data
                // and refuses, it does not become a trapdoor),
                // 3 finite pos numbers, segnum in range when
                // present, mine_index/d3_type typed-or-null.
                // circular_doors[] itself is not deep-validated
                // yet (no consumer); it is only required present.
                JArray pits = (JArray)root["pits"];
                for (int i = 0; i < pits.Count; i++)
                {
                    JObject rec = pits[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "pits[" + i + "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "trapdoor_pit")
                    {
                        refusalReason = "pits[" + i + "] role is " +
                            (role ?? "<missing>") +
                            ", expected trapdoor_pit";
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "pits[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    int segnum;
                    if (!GetSegnum(rec, segmentCount, out segnum))
                    {
                        refusalReason = "pits[" + i +
                            "] segnum outside the level's segment " +
                            "count " + segmentCount;
                        return null;
                    }
                    int mineIndex;
                    if (!GetNullableInt(rec, "mine_index", out mineIndex))
                    {
                        refusalReason = "pits[" + i +
                            "] mine_index is not an integer or null";
                        return null;
                    }
                    string d3Type;
                    if (!GetNullableString(rec, "d3_type", out d3Type))
                    {
                        refusalReason = "pits[" + i +
                            "] d3_type is not a string or null";
                        return null;
                    }
                    data.Pits.Add(new PitRecord
                    {
                        Pos = pos,
                        Segnum = segnum,
                        MineIndex = mineIndex,
                        D3Type = d3Type,
                    });
                }

                // alarm deep validation (Phase 2b-2 consumer): null
                // is a level without the alarm (schema working, not
                // missing data). Non-null must carry both audio file
                // names (bare file names -- they are resolved next
                // to GameMod.dll, never as paths) and a console_pos
                // that resolves to exactly one consoles[] record,
                // matching console_name when both name it. The
                // emitter guarantees console_pos is identical to
                // that record's pos and refuses to emit an alarm
                // whose console was not emitted (contract sections
                // 4/8); a sidecar violating that is stale or
                // hand-broken and refuses whole, like any other
                // binding failure.
                JToken alarmToken = root["alarm"];
                if (alarmToken.Type != JTokenType.Null)
                {
                    JObject alarm = alarmToken as JObject;
                    if (alarm == null)
                    {
                        refusalReason = "alarm is not an object or null";
                        return null;
                    }
                    string consoleName;
                    if (!GetNullableString(alarm, "console_name",
                            out consoleName))
                    {
                        refusalReason = "alarm console_name is not a " +
                            "string or null";
                        return null;
                    }
                    Vector3 consolePos;
                    if (!GetPosArray(alarm["console_pos"], out consolePos))
                    {
                        refusalReason = "alarm console_pos is not 3 " +
                            "finite numbers";
                        return null;
                    }
                    string sirenFile = GetString(alarm, "siren_file");
                    string voiceFile = GetString(alarm, "voice_file");
                    if (!IsBareFileName(sirenFile) ||
                        !IsBareFileName(voiceFile))
                    {
                        refusalReason = "alarm siren_file/voice_file " +
                            "missing or not bare file names";
                        return null;
                    }
                    ConsoleRecord resolved = null;
                    foreach (ConsoleRecord rec in data.Consoles)
                    {
                        if (Vector3.Distance(rec.Pos, consolePos) > 0.001f)
                            continue;
                        if (!string.IsNullOrEmpty(consoleName) &&
                            rec.Name != consoleName)
                            continue;
                        if (resolved != null)
                        {
                            refusalReason = "alarm console_pos resolves " +
                                "to more than one consoles[] record";
                            return null;
                        }
                        resolved = rec;
                    }
                    if (resolved == null)
                    {
                        refusalReason = "alarm console_pos resolves to " +
                            "no consoles[] record; alarm and consoles " +
                            "are not from the same convert";
                        return null;
                    }
                    data.Alarm = new AlarmRecord
                    {
                        ConsoleName = consoleName,
                        ConsolePos = consolePos,
                        Console = resolved,
                        SirenFile = sirenFile,
                        VoiceFile = voiceFile,
                    };
                }
                return data;
            }
            catch (Exception ex)
            {
                refusalReason = "validation exception: " + ex.Message;
                return null;
            }
        }

        private static string GetString(JObject obj, string field)
        {
            JToken token = obj[field];
            if (token == null || token.Type != JTokenType.String)
                return null;
            return (string)token;
        }

        private static bool GetInt(JObject obj, string field, out int value)
        {
            value = 0;
            JToken token = obj[field];
            if (token == null || token.Type != JTokenType.Integer)
                return false;
            long raw = (long)token;
            if (raw < int.MinValue || raw > int.MaxValue)
                return false;
            value = (int)raw;
            return true;
        }

        private static bool GetPos(JObject rec, out Vector3 pos)
        {
            return GetPosArray(rec["pos"], out pos);
        }

        private static bool GetPosArray(JToken token, out Vector3 pos)
        {
            pos = Vector3.zero;
            JArray array = token as JArray;
            if (array == null || array.Count != 3)
                return false;
            float[] xyz = new float[3];
            for (int i = 0; i < 3; i++)
            {
                JToken elem = array[i];
                if (elem.Type != JTokenType.Integer &&
                    elem.Type != JTokenType.Float)
                    return false;
                double v = (double)elem;
                if (double.IsNaN(v) || double.IsInfinity(v))
                    return false;
                xyz[i] = (float)v;
            }
            pos = new Vector3(xyz[0], xyz[1], xyz[2]);
            return true;
        }

        // String-or-null field: absent or JSON null reads as null
        // (the contract's "name or null" fields); any other JSON
        // type is malformed data and fails validation.
        private static bool GetNullableString(JObject obj, string field,
            out string value)
        {
            value = null;
            JToken token = obj[field];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            if (token.Type != JTokenType.String)
                return false;
            value = (string)token;
            return true;
        }

        // Integer-or-null field, -1 when absent/null.
        private static bool GetNullableInt(JObject obj, string field,
            out int value)
        {
            value = -1;
            JToken token = obj[field];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            return GetInt(obj, field, out value);
        }

        // segnum field: -1 when absent/null, else an int inside
        // the level's segment count.
        private static bool GetSegnum(JObject rec, int segmentCount,
            out int segnum)
        {
            segnum = -1;
            JToken token = rec["segnum"];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            return GetInt(rec, "segnum", out segnum) &&
                segnum >= 0 && segnum < segmentCount;
        }

        // Alarm audio names are bare file names resolved next to
        // GameMod.dll; a path (or traversal) in the sidecar is
        // malformed data, not a load instruction.
        private static bool IsBareFileName(string s)
        {
            return !string.IsNullOrEmpty(s) &&
                s.IndexOf('/') < 0 && s.IndexOf('\\') < 0 &&
                s != "." && s != "..";
        }

        private static bool IsSha256Hex(string s)
        {
            if (s == null || s.Length != 64)
                return false;
            foreach (char c in s)
            {
                bool hex = (c >= '0' && c <= '9') ||
                           (c >= 'a' && c <= 'f') ||
                           (c >= 'A' && c <= 'F');
                if (!hex)
                    return false;
            }
            return true;
        }
    }
}
