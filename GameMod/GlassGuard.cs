using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Breakable-glass guard (Dec 16, 2026 -- L1 napalm-barrel
    // room bottom windows missing / not breakable in Jason's
    // Dec 16 flight; top windows fine).
    //
    // Bisect evidence (report glass-regression-2026-12-16):
    // the pane data did not change Dec 15 -> Dec 16. Sidecar
    // glass[] (8 L1 / 52 L2), the .sp pane entities
    // (PropGeneric mine 39, Destroyable hp 5, NoChunk, layer,
    // scale, mirrored rotations, parent), LevelGeometry
    // (segments/chunks/portals/visibility), and the poc
    // entity_mine_39/40 prefab + mesh + material are all
    // identical between the Dec 15 glass build and the
    // Dec 16 afternoon build Jason flew. What changed Dec 16
    // is runtime behaviour around the panes: Evader bot
    // driving/approach/dodge, difficulty-netted bot speeds,
    // Destroyable null-material repair, matcen ghost, force-
    // field smart cover, missile grafts. The two bots placed
    // against the BOTTOM panes (one in the napalm-barrel
    // room itself, one behind the bottom glass) are both
    // Evader ai_type 2 with energy weapons
    // (red laser / microwave); no bot sits against the top
    // panes. In D3, breakable glass breaks ONLY on a matter
    // weapon hit (physics/collide.cpp: TF_BREAKABLE portal +
    // WF_MATTER_WEAPON); energy bolts hit the face and stop.
    // Our panes are stock Destroyables, so any damage --
    // including bot energy bolts -- breaks them (named
    // difference since the Dec 15 glass job). Dec 16 bot
    // activity against the bottom panes is therefore enough
    // to remove exactly the bottom glass before Jason sees
    // it, and a runtime hide/collider-off would present the
    // same way. This guard closes both paths universally:
    //
    //   1. Bind every sidecar glass[] record to its pane prop
    //      (PropGeneric mine 39/40 nearest the record pos),
    //      log the pane's runtime state (renderer/material/
    //      collider/hp/invulnerable/active), and re-assert
    //      visible + collidable + breakable at StartLevel
    //      and once a second after. Repairs log once per
    //      pane+kind, so the flight log proves whether
    //      anything had hidden/disabled a pane. A pane that
    //      is dying (legitimately broken, incl. save/load)
    //      is never resurrected.
    //   2. Dec 17 2026 (Jason verdict): panes carry a
    //      per-pane breakable flag from the sidecar. An
    //      UNBREAKABLE pane (L1 napalm-barrel room: nobody
    //      breaks that glass; breakable glass is introduced
    //      in L2) blocks ALL damage from anybody and is
    //      re-asserted invulnerable. Census proof: L1 panes
    //      are flag-identical to L2 quad panes in D3 data,
    //      so the flag comes from the converter hand table,
    //      not a D3 per-pane bit. A BREAKABLE pane follows
    //      the D3 matter-only rule for EVERY owner (player
    //      included -- the Dec 16 player-laser keep was
    //      wrong): energy carriers (laser impulse/reflex/
    //      vortex/thunderbolt, bot blasters, EMD/Omega
    //      shotgun, Napalm flak, melee) never break it;
    //      matter carriers (Vauss driller, vulcan, player
    //      MassDriver beam) and missiles/explosive do.
    //      Blocked hits and breaks log with weapon/owner.
    //
    // No level literals: panes come from sidecar glass[]
    // (any D3 level), mine indices 39/40 are the converter's
    // universal glass pane prefabs. No sidecar / no glass
    // records -> untouched stock behaviour (fail open).
    // Bot laser bolt visuals are not touched; only damage
    // routing into glass Destroyables changes.
    public static class GlassGuard
    {
        public const string kTag = "[GlassGuard]";
        internal const float kMatchToleranceM = 2.0f;
        internal const int kGlassMineQuad = 39;
        internal const int kGlassMineHex = 40;

        // Pure decision (harness-testable): energy-class
        // projectile carriers in a D3 level. Player laser =
        // impulse, Microwave = reflex, Plasma = vortex,
        // Fusion = thunderbolt, EMD/Omega = shotgun, Napalm
        // = flak_cannon (D3 Napalm has no WF_MATTER_WEAPON
        // bit). MassDriver (matter) rides proj_beam in our
        // player code, so beam is handled by owner below:
        // player beam breaks, bot beam (laser) does not.
        // Named earmark: the Gunboy companion also fires
        // player-owned proj_beam (red laser, energy in D3)
        // and is indistinguishable from MassDriver at the
        // DamageInfo level, so Gunboy shots can break
        // breakable panes until a distinguishing signal
        // exists. Unbreakable panes block it regardless.
        internal static bool IsEnergyWeapon(ProjPrefab weapon)
        {
            switch (weapon)
            {
                case ProjPrefab.proj_beam:
                case ProjPrefab.proj_impulse:
                case ProjPrefab.proj_reflex:
                case ProjPrefab.proj_thunderbolt:
                case ProjPrefab.proj_vortex:
                case ProjPrefab.proj_alien_blaster:
                case ProjPrefab.proj_enemy_blaster:
                case ProjPrefab.proj_enemy_core:
                case ProjPrefab.proj_shotgun:
                case ProjPrefab.proj_flak_cannon:
                    return true;
                default:
                    return false;
            }
        }

        // Pure decision (harness-testable): block damage into
        // a glass pane. Unbreakable pane: block everything,
        // any owner, any type (incl. explosive/melee).
        // Breakable pane: D3 matter-only for every owner --
        // explosive damage breaks it (missiles are matter
        // weapons in D3; barrel blasts ride the same type,
        // named deviation), energy type / energy carriers /
        // melee never do. Player proj_beam is MassDriver
        // (matter) and breaks; bot proj_beam is a laser.
        internal static bool ShouldBlockGlassDamage(
            DamageType type, ProjPrefab weapon,
            bool ownerIsPlayer, bool paneBreakable)
        {
            if (!paneBreakable)
                return true;
            if (type == DamageType.EXPLOSIVE)
                return false;
            if (type == DamageType.ENERGY)
                return true;
            if (weapon == ProjPrefab.proj_melee)
                return true;
            if (weapon == ProjPrefab.proj_beam)
                return !ownerIsPlayer;
            return IsEnergyWeapon(weapon);
        }

        internal class Pane
        {
            public D3Sidecar.GlassRecord Record;
            public PropGeneric Prop;
            public Destroyable[] Destroyables;
            public bool Broken;
            public int BlockedHits;
            public readonly HashSet<string> Logged =
                new HashSet<string>();
        }

        private static readonly List<Pane> s_panes =
            new List<Pane>();
        private static readonly Dictionary<int, Pane>
            s_byDestroyable = new Dictionary<int, Pane>();
        private static GameObject s_driver;
        private static Material s_glassMaterial;

        private static string F(float v)
        {
            return v.ToString("F2",
                CultureInfo.InvariantCulture);
        }

        private static string Pos(Vector3 p)
        {
            return "(" + F(p.x) + "," + F(p.y) + "," +
                F(p.z) + ")";
        }

        private static bool OwnerIsPlayer(DamageInfo di)
        {
            try
            {
                if (di.owner == null)
                    return false;
                if (di.owner.GetComponent<PlayerShip>() != null)
                    return true;
                Player player = GameManager.m_local_player;
                return player != null &&
                    player.c_player_ship != null &&
                    di.owner ==
                        player.c_player_ship.gameObject;
            }
            catch
            {
                return false;
            }
        }

        private static Material FindGlassMaterial()
        {
            if (s_glassMaterial != null)
                return s_glassMaterial;
            try
            {
                foreach (Renderer r in
                    UnityEngine.Object
                        .FindObjectsOfType<Renderer>())
                {
                    if (r == null)
                        continue;
                    Material[] mats = r.sharedMaterials;
                    if (mats == null)
                        continue;
                    foreach (Material m in mats)
                    {
                        if (m == null || m.name == null)
                            continue;
                        if ((m.name.IndexOf("glassquad",
                                StringComparison.OrdinalIgnoreCase)
                                >= 0 ||
                             m.name.IndexOf("glasshex",
                                StringComparison.OrdinalIgnoreCase)
                                >= 0) &&
                            m.HasProperty("_Color") &&
                            m.color.a > 0.05f)
                        {
                            s_glassMaterial = m;
                            return m;
                        }
                    }
                }
            }
            catch
            {
                // Fail open: material repair is best-effort.
            }
            return null;
        }

        // Re-assert one pane visible/collidable/breakable.
        // Returns a short repair summary ("" = already good).
        // Never resurrects a dying/broken pane.
        private static string AssertPane(Pane pane, string when)
        {
            if (pane == null || pane.Prop == null ||
                pane.Broken)
                return "";
            GameObject go = pane.Prop.gameObject;
            if (go == null)
                return "";
            foreach (Destroyable d in pane.Destroyables)
            {
                if (d != null && d.m_dying)
                {
                    pane.Broken = true;
                    return "";
                }
            }

            var repairs = new List<string>();
            if (!go.activeSelf)
            {
                go.SetActive(true);
                repairs.Add("go-active");
            }
            if (!pane.Prop.m_active)
            {
                pane.Prop.m_active = true;
                repairs.Add("prop-active");
            }
            bool wantInvulnerable = !pane.Record.Breakable;
            if (pane.Prop.m_invulnerable != wantInvulnerable)
            {
                pane.Prop.m_invulnerable = wantInvulnerable;
                repairs.Add(wantInvulnerable
                    ? "prop-invulnerable"
                    : "prop-vulnerable");
            }
            foreach (Destroyable d in pane.Destroyables)
            {
                if (d == null)
                    continue;
                if (d.m_invulnerable != wantInvulnerable)
                {
                    d.m_invulnerable = wantInvulnerable;
                    repairs.Add(wantInvulnerable
                        ? "destroyable-invulnerable"
                        : "destroyable-vulnerable");
                }
                if (d.m_hp <= 0f)
                {
                    d.m_hp = d.m_hp_starting > 0f
                        ? d.m_hp_starting : 5f;
                    d.m_alive = true;
                    repairs.Add("hp-reset");
                }
            }
            foreach (Renderer r in
                go.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null)
                    continue;
                if (!r.enabled)
                {
                    r.enabled = true;
                    repairs.Add("renderer-on");
                }
                Material[] mats = r.sharedMaterials;
                if (mats != null)
                {
                    bool dirty = false;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        Material m = mats[i];
                        bool invisible = m == null ||
                            (m.HasProperty("_Color") &&
                             m.color.a <= 0.05f &&
                             m.name != null &&
                             m.name.IndexOf("glass",
                                StringComparison
                                    .OrdinalIgnoreCase) < 0);
                        if (invisible)
                        {
                            Material glass = FindGlassMaterial();
                            if (glass != null)
                            {
                                mats[i] = glass;
                                dirty = true;
                                repairs.Add("material-restored");
                            }
                        }
                    }
                    if (dirty)
                        r.sharedMaterials = mats;
                }
            }
            foreach (Collider c in
                go.GetComponentsInChildren<Collider>(true))
            {
                if (c != null && !c.isTrigger && !c.enabled)
                {
                    c.enabled = true;
                    repairs.Add("collider-on");
                }
            }
            if (repairs.Count == 0)
                return "";
            string summary = string.Join(",",
                repairs.ToArray());
            string key = when + ":" + summary;
            if (pane.Logged.Add(key))
            {
                Debug.Log(kTag + " " + when + " repaired pane" +
                    " at " + Pos(pane.Record.Pos) + " seg " +
                    pane.Record.Segnum + " room " +
                    pane.Record.Room + "->" + pane.Record.CRoom +
                    ": " + summary);
            }
            return summary;
        }

        private static string PaneState(Pane pane)
        {
            GameObject go = pane.Prop.gameObject;
            int renderersOn = 0, renderers = 0;
            string matName = "none";
            float matAlpha = -1f;
            foreach (Renderer r in
                go.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null)
                    continue;
                renderers++;
                if (r.enabled)
                    renderersOn++;
                Material[] mats = r.sharedMaterials;
                if (mats != null && mats.Length > 0 &&
                    mats[0] != null)
                {
                    matName = mats[0].name;
                    if (mats[0].HasProperty("_Color"))
                        matAlpha = mats[0].color.a;
                }
            }
            int collidersOn = 0, colliders = 0;
            foreach (Collider c in
                go.GetComponentsInChildren<Collider>(true))
            {
                if (c == null || c.isTrigger)
                    continue;
                colliders++;
                if (c.enabled)
                    collidersOn++;
            }
            float hp = -1f;
            bool invuln = false, dying = false;
            foreach (Destroyable d in pane.Destroyables)
            {
                if (d == null)
                    continue;
                hp = d.m_hp;
                invuln = invuln || d.m_invulnerable;
                dying = dying || d.m_dying;
            }
            return "pos " + Pos(pane.Record.Pos) +
                " seg " + pane.Record.Segnum +
                " room " + pane.Record.Room + "->" +
                pane.Record.CRoom +
                " mine " + pane.Prop.m_index +
                " active " + go.activeSelf +
                " layer " + go.layer +
                " renderers " + renderersOn + "/" + renderers +
                " mat " + matName + " alpha " + F(matAlpha) +
                " colliders " + collidersOn + "/" + colliders +
                " hp " + F(hp) + " invuln " + invuln +
                " dying " + dying +
                " breakable " + pane.Record.Breakable;
        }

        internal static void Bind(string when)
        {
            s_panes.Clear();
            s_byDestroyable.Clear();
            s_glassMaterial = null;
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.Glass == null ||
                    data.Glass.Count == 0)
                {
                    Debug.Log(kTag + " " + when +
                        ": no sidecar glass records -- " +
                        "panes stay stock");
                    return;
                }
                var props = new List<PropGeneric>();
                foreach (PropGeneric prop in
                    UnityEngine.Object
                        .FindObjectsOfType<PropGeneric>())
                {
                    if (prop != null &&
                        (prop.m_index == kGlassMineQuad ||
                         prop.m_index == kGlassMineHex))
                        props.Add(prop);
                }
                // Greedy nearest matching, each prop/record
                // used once (panes can sit ~5 m apart, so a
                // plain per-record nearest could double-bind).
                var pairs = new List<KeyValuePair<float,
                    KeyValuePair<int, int>>>();
                for (int i = 0; i < data.Glass.Count; i++)
                {
                    for (int j = 0; j < props.Count; j++)
                    {
                        float d = Vector3.Distance(
                            data.Glass[i].Pos,
                            props[j].transform.position);
                        if (d <= kMatchToleranceM)
                            pairs.Add(new KeyValuePair<float,
                                KeyValuePair<int, int>>(d,
                                new KeyValuePair<int, int>(
                                    i, j)));
                    }
                }
                pairs.Sort((a, b) =>
                    a.Key.CompareTo(b.Key));
                var usedRec = new HashSet<int>();
                var usedProp = new HashSet<int>();
                foreach (var pair in pairs)
                {
                    int i = pair.Value.Key;
                    int j = pair.Value.Value;
                    if (usedRec.Contains(i) ||
                        usedProp.Contains(j))
                        continue;
                    usedRec.Add(i);
                    usedProp.Add(j);
                    PropGeneric prop = props[j];
                    var pane = new Pane
                    {
                        Record = data.Glass[i],
                        Prop = prop,
                        Destroyables = prop.gameObject
                            .GetComponentsInChildren<Destroyable>(
                                true),
                    };
                    s_panes.Add(pane);
                    foreach (Destroyable d in pane.Destroyables)
                    {
                        if (d != null)
                            s_byDestroyable[d.GetInstanceID()] =
                                pane;
                    }
                }
                int repaired = 0;
                foreach (Pane pane in s_panes)
                {
                    Debug.Log(kTag + " " + when + " pane " +
                        PaneState(pane));
                    if (AssertPane(pane, when).Length > 0)
                        repaired++;
                }
                int breakableCount = 0;
                foreach (Pane pane in s_panes)
                    if (pane.Record.Breakable)
                        breakableCount++;
                Debug.Log(kTag + " " + when + ": bound " +
                    s_panes.Count + " of " + data.Glass.Count +
                    " glass pane(s) (" + breakableCount +
                    " breakable, " +
                    (s_panes.Count - breakableCount) +
                    " unbreakable), " + props.Count +
                    " glass prop(s) in level, repaired " +
                    repaired + " pane(s) at bind");
                EnsureDriver();
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " bind failed (fail open): " +
                    ex.Message);
            }
        }

        private static void EnsureDriver()
        {
            if (s_driver != null)
                return;
            s_driver = new GameObject("D3GlassGuardDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<GlassGuardDriver>();
        }

        // Scripted glass break (Dec 17 2026 Child C, D3
        // aPortalBreakGlass): break the pane nearest each
        // position regardless of its breakable flag -- the
        // Chemical Control MeshGlass1 window is unbreakable by
        // weapons and breaks only on contamination. Renderer +
        // colliders off so the player can fly through; Broken
        // latches so AssertPane never resurrects it.
        internal static int ScriptedBreak(
            List<Vector3> positions)
        {
            int broken = 0;
            if (positions == null)
                return 0;
            foreach (Vector3 pos in positions)
            {
                Pane best = null;
                float bestDist = 2.0f;
                foreach (Pane pane in s_panes)
                {
                    if (pane.Broken)
                        continue;
                    float d = Vector3.Distance(
                        pane.Record.Pos, pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = pane;
                    }
                }
                if (best == null)
                {
                    Debug.Log(kTag + " scripted break: no pane " +
                        "within 2 m of " + Pos(pos));
                    continue;
                }
                best.Broken = true;
                GameObject go = best.Prop == null
                    ? null : best.Prop.gameObject;
                if (go != null)
                {
                    foreach (Renderer r in
                             go.GetComponentsInChildren<Renderer>(
                                 true))
                        if (r != null)
                            r.enabled = false;
                    foreach (Collider c in
                             go.GetComponentsInChildren<Collider>(
                                 true))
                        if (c != null)
                            c.enabled = false;
                }
                broken++;
                Debug.Log(kTag + " scripted break at " +
                    Pos(best.Record.Pos) + " room " +
                    best.Record.Room + "->" + best.Record.CRoom +
                    " (aPortalBreakGlass; fly-through open)");
            }
            return broken;
        }

        // See-through pane alpha (Dec 17 2026 Child C): clone
        // the pane material at the D3 page alpha (MeshGlass1
        // 0.21) for the panes nearest each position. Shared
        // pane materials are never mutated in place.
        internal static void SetPaneAlpha(
            List<Vector3> positions, float alpha)
        {
            if (positions == null)
                return;
            foreach (Vector3 pos in positions)
            {
                Pane best = null;
                float bestDist = 2.0f;
                foreach (Pane pane in s_panes)
                {
                    float d = Vector3.Distance(
                        pane.Record.Pos, pos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = pane;
                    }
                }
                if (best == null || best.Prop == null)
                    continue;
                foreach (Renderer r in
                         best.Prop.gameObject
                             .GetComponentsInChildren<Renderer>(
                                 true))
                {
                    if (r == null)
                        continue;
                    Material[] mats = r.sharedMaterials;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        if (mats[i] == null)
                            continue;
                        Material clone = new Material(mats[i]);
                        clone.name = mats[i].name + "_seethrough";
                        if (clone.HasProperty("_Color"))
                        {
                            Color c = clone.color;
                            c.a = alpha;
                            clone.color = c;
                        }
                        mats[i] = clone;
                    }
                    r.sharedMaterials = mats;
                }
                Debug.Log(kTag + " pane alpha " + alpha +
                    " at " + Pos(best.Record.Pos) + " room " +
                    best.Record.Room + "->" + best.Record.CRoom);
            }
        }

        internal static void Tick()
        {
            foreach (Pane pane in s_panes)
            {
                try { AssertPane(pane, "tick"); }
                catch
                {
                    // Fail open per pane; next tick retries.
                }
            }
        }

        private static Pane PaneFor(Destroyable instance)
        {
            if (instance == null)
                return null;
            Pane pane;
            return s_byDestroyable.TryGetValue(
                instance.GetInstanceID(), out pane)
                ? pane : null;
        }

        [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
        [HarmonyPriority(LevelLifecycle.PrioStartLevelGlassGuard)]
        private static class StartLevelPatch
        {
            private static void Postfix()
            {
                Bind("startlevel");
            }
        }

        // Damage routing. Full ApplyDamage prefix stack:
        // CircularDoor / HatchHandlePress / SwitchRotateOnce
        // (SWITCH explode type only -- glass is NONE),
        // LevelGoals / RoomFog / ScriptState /
        // ScriptedFaceSwaps / SpewerState (observers), this
        // guard. Returning false skips stock damage; the
        // observer prefixes still run (Harmony semantics)
        // but they key on switch/goal/script targets, not
        // glass, so a blocked energy hit has no side effect
        // beyond their no-op checks.
        [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
        [HarmonyPriority(900)]
        private static class DestroyableApplyDamagePatch
        {
            private static bool Prefix(Destroyable __instance,
                DamageInfo di)
            {
                try
                {
                    Pane pane = PaneFor(__instance);
                    if (pane == null || pane.Broken)
                        return true;
                    bool ownerIsPlayer = OwnerIsPlayer(di);
                    if (!ShouldBlockGlassDamage(di.type,
                            di.weapon, ownerIsPlayer,
                            pane.Record.Breakable))
                        return true;
                    pane.BlockedHits++;
                    string key = "blocked:" + di.weapon;
                    if (pane.Logged.Add(key))
                    {
                        Debug.Log(kTag +
                            " blocked damage to glass" +
                            " at " + Pos(pane.Record.Pos) +
                            " seg " + pane.Record.Segnum +
                            " weapon " + di.weapon +
                            " type " + di.type +
                            " damage " + F(di.damage) +
                            " owner " + (di.owner != null
                                ? di.owner.name : "null") +
                            " (breakable=" +
                            pane.Record.Breakable +
                            "; D3 matter-only / unbreakable" +
                            " glass rule;" +
                            " further hits this pane/weapon" +
                            " counted silently)");
                    }
                    return false;
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag +
                        " damage guard failed (fail open): " +
                        ex.Message);
                    return true;
                }
            }

            private static void Postfix(Destroyable __instance,
                DamageInfo di)
            {
                try
                {
                    Pane pane = PaneFor(__instance);
                    if (pane == null)
                        return;
                    if (__instance.m_dying && !pane.Broken)
                    {
                        pane.Broken = true;
                        Debug.Log(kTag + " glass broken at " +
                            Pos(pane.Record.Pos) + " seg " +
                            pane.Record.Segnum + " room " +
                            pane.Record.Room + "->" +
                            pane.Record.CRoom + " weapon " +
                            di.weapon + " type " + di.type +
                            " damage " + F(di.damage) +
                            " owner " + (di.owner != null
                                ? di.owner.name : "null") +
                            " blockedEnergyHits " +
                            pane.BlockedHits);
                    }
                }
                catch
                {
                    // Fail open: logging only.
                }
            }
        }
    }

    public class GlassGuardDriver : MonoBehaviour
    {
        private float m_next;

        private void Update()
        {
            if (Time.time < m_next)
                return;
            m_next = Time.time + 1f;
            try { GlassGuard.Tick(); }
            catch
            {
                // Fail open; GlassGuard.Tick already guards
                // per pane.
            }
        }
    }
}
