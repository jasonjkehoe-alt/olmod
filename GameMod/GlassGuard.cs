using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using Newtonsoft.Json.Linq;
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
            // Dec 17 2026 vat glass: pane prop is a collider /
            // scripted-break carrier only; the D3 MeshGlass1
            // portal faces (ScriptedFaceSwaps overlays) are the
            // visual. AssertPane must not re-enable its renderer.
            public bool VisualHidden;
            public int BlockedHits;
            public readonly HashSet<string> Logged =
                new HashSet<string>();
            // Pane face geometry captured at bind (world corners
            // + UVs + material) for D3 shard spawning on break;
            // the prop may be gone by the time damage lands.
            public Vector3[] Corners;
            public Vector2[] CornerUvs;
            public Material Mat;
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

        // D3 glass is unlit alpha: no specular sheen, no glossy
        // reflections (Dec 17 2026 vat flight: pane/overlay
        // materials were lit Standard _Glossiness 0.6 +
        // _SpecularHighlights 1 + _GlossyReflections 1, so every
        // point light washed the Chemical window milky). Zero
        // the gloss terms on EVERY glass alpha material --
        // pane props at bind, see-through clones, face-swap
        // alpha stages (ScriptedFaceSwaps calls this too).
        // Really see-through glass (Jason Dec 17 20:16 flight:
        // vat window still not see-through with pane hidden +
        // gloss 0 + D3 alpha 0.21 on both MeshGlass1 faces).
        // Proven stack then: 2 lit Standard overlays, texture
        // RGB mean (67,83,106) with 38.5% bright wire pixels at
        // tex alpha 220, under a 3.13-intensity blue point
        // light 3.9 m inside the pane -- diffuse wash, not
        // opacity math (effective opacity was already ~0.25).
        // D3 glass is unlit alpha over a dark room; ours is
        // lit. Fix universally for glass visuals only (pane
        // props, see-through clones, glass face-swap stages):
        // scale color alpha to 38% of the D3 page alpha and
        // cap tint brightness at 0.35 so the diffuse term can
        // no longer wash the window out. Breakable rules,
        // colliders and scripted break are untouched.
        internal const float kGlassAlphaScale = 0.38f;
        internal const float kGlassTintMax = 0.35f;
        internal const float kGlassPaneAlphaMax = 0.16f;
        // Clear glass (Jason Dec 19 2026: vat visible now,
        // but the MeshGlass1 hatch/wire texture on two
        // misaligned panes is hard to see through; remove
        // the hatch, plain clear glass, faint tint only).
        // Effective opacity per single layer / per overlay
        // pane. Particles/Alpha Blended multiplies
        // 2.0 * _TintColor * tex (PlayerWeapons ring note),
        // so ApplyUnlitGlassBlend stores alpha/2 in
        // _TintColor and the tint RGB below is halved too.
        // Vat stack: two overlay panes at 0.06 = 0.116
        // total. Platform: two baked copies at 0.08 =
        // 0.154 total. Single pane/baked window: 0.08.
        internal const float kClearGlassAlpha = 0.08f;
        internal const float kClearGlassStageAlpha = 0.06f;

        internal static float SeeThroughAlpha(float d3Alpha)
        {
            return d3Alpha * kGlassAlphaScale;
        }

        // Idempotent: re-applying to an already-tinted clone
        // is a no-op (tint capped, not multiplied down).
        internal static void ApplySeeThroughTint(
            Material m, float alpha)
        {
            if (m == null)
                return;
            ZeroGlassGloss(m);
            if (!m.HasProperty("_Color"))
                return;
            Color c = m.color;
            float peak = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
            if (peak > kGlassTintMax)
            {
                float s = kGlassTintMax / peak;
                c.r *= s;
                c.g *= s;
                c.b *= s;
            }
            c.a = alpha;
            m.color = c;
            if (m.HasProperty("_TintColor"))
            {
                Color t = m.GetColor("_TintColor");
                t.a = alpha;
                m.SetColor("_TintColor", t);
            }
        }

        // Unlit alpha-blended glass (Dec 18 2026 vat-glass4,
        // Jason: glass look NEVER changed across every alpha
        // fix; black from the player side at the vat window
        // and black from BELOW / see-through from above at
        // the final-switch circular platform, fly-through
        // both). Measured stack: the Chemical aperture has
        // NO baked chunk face (ray cast of live .sp
        // 4afcdada: centre rays pass clean to the far wall;
        // no meshglass1/dirty-glass chunk triangle in the
        // corridor) and the pane-prop visual is hidden, so
        // the only cover is the two ScriptedFaceSwaps
        // overlay quads; the platform is two coplanar
        // opposite-winding meshglass1 copies sharing
        // transparent1. Both covers wear the runtime
        // Standard-alpha recipe (_Mode 3 + _ALPHABLEND_ON +
        // _Color alpha) and both render effectively OPAQUE,
        // lit from one side and black from the other: the
        // Standard alpha-blend variant is not blending in
        // this build (no other runtime code uses it), so
        // every alpha/tint adjustment was a no-op and only
        // the tint cap changed the read (milky -> black).
        // Fix universally: glass visuals use
        // Particles/Alpha Blended, a shader proven blending
        // in flight (weapon rings, HUD, lightning), unlit
        // so both sides read identical, Cull/ZWrite off in
        // the shader. D3 glass is unlit alpha over the room
        // anyway. Falls back to the Standard recipe only if
        // the shader is missing (logged by caller).
        // alpha is the EFFECTIVE opacity wanted. Clear
        // glass (Dec 19 2026): the hatch/wire pattern is
        // the MeshGlass1 texture itself (alpha 130 bg /
        // 220 wire, 38.5% wire pixels), so no alpha value
        // can remove it -- the texture goes. Uniform
        // white texture + faint blue-grey tint only,
        // identical both sides (unlit, Cull off).
        internal static bool ApplyUnlitGlassBlend(
            Material m, float alpha)
        {
            if (m == null)
                return false;
            Shader sh = PocPreload.ShaderFor(
                "Particles/Alpha Blended");
            if (sh == null)
                return false;
            m.shader = sh;
            m.mainTexture = Texture2D.whiteTexture;
            m.mainTextureScale = Vector2.one;
            m.mainTextureOffset = Vector2.zero;
            // Shader: 2.0 * _TintColor * tex, hence the
            // halved RGB (effective 0.84/0.94/1.10) and
            // halved alpha (effective opacity == alpha).
            Color tint = new Color(0.42f, 0.47f, 0.55f,
                alpha * 0.5f);
            if (m.HasProperty("_TintColor"))
                m.SetColor("_TintColor", tint);
            if (m.HasProperty("_Color"))
                m.SetColor("_Color", new Color(
                    0.84f, 0.94f, 1.0f, alpha));
            m.renderQueue = 3000;
            return true;
        }

        internal static bool IsUnlitGlassBlend(
            Material m, float alpha)
        {
            if (m == null || m.shader == null ||
                m.shader.name != "Particles/Alpha Blended")
                return false;
            // Hatch texture back on the material (sweep /
            // retexture) means not clear, whatever the
            // tint says: re-force.
            if (m.mainTexture != Texture2D.whiteTexture)
                return false;
            if (!m.HasProperty("_TintColor"))
                return true;
            return Mathf.Abs(
                m.GetColor("_TintColor").a -
                alpha * 0.5f) < 0.005f;
        }

        internal static void ZeroGlassGloss(Material m)
        {
            if (m == null)
                return;
            if (m.HasProperty("_Glossiness"))
                m.SetFloat("_Glossiness", 0f);
            if (m.HasProperty("_GlossyReflections"))
                m.SetFloat("_GlossyReflections", 0f);
            if (m.HasProperty("_SpecularHighlights"))
                m.SetFloat("_SpecularHighlights", 0f);
            if (m.HasProperty("_Metallic"))
                m.SetFloat("_Metallic", 0f);
            m.DisableKeyword("_SPECGLOSSMAP");
            m.DisableKeyword("_METALLICGLOSSMAP");
        }

        // Clone each pane renderer material once at bind with
        // gloss zeroed (shared poc material never mutated).
        private static void ApplyGlassMaterial(Pane pane)
        {
            if (pane == null || pane.Prop == null)
                return;
            foreach (Renderer r in pane.Prop.gameObject
                         .GetComponentsInChildren<Renderer>(true))
            {
                if (r == null)
                    continue;
                Material[] mats = r.sharedMaterials;
                bool dirty = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] == null ||
                        (mats[i].name != null &&
                         mats[i].name.EndsWith("_d3glass")))
                        continue;
                    Material clone = new Material(mats[i]);
                    clone.name = mats[i].name + "_d3glass";
                    // Clear glass Dec 19: pane props wear
                    // the same unlit clear recipe (was lit
                    // Standard, alpha capped 0.16, Dirty
                    // glass texture). Fallback keeps the
                    // hatch texture off too.
                    if (!ApplyUnlitGlassBlend(clone,
                            kClearGlassAlpha))
                    {
                        clone.mainTexture =
                            Texture2D.whiteTexture;
                        ApplySeeThroughTint(clone,
                            kClearGlassAlpha);
                    }
                    mats[i] = clone;
                    dirty = true;
                }
                if (dirty)
                    r.sharedMaterials = mats;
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
                if (pane.VisualHidden)
                {
                    // Collider/scripted-break carrier only; the
                    // D3 portal faces are the visual (vat glass).
                    if (r.enabled)
                        r.enabled = false;
                    continue;
                }
                if (!r.enabled &&
                    !EntityDistanceGate.IsRendererGatedOff(r))
                {
                    // FPS slice C compose: a pane held off
                    // by the entity distance gate is not a
                    // repair -- base stays true and the
                    // gate restores it on approach.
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

        // Capture the pane face corners (world) from its mesh:
        // unique vertices in mesh order (quad 4 / hex 6), UVs
        // aligned. Fail open: no geometry -> no shards, sound
        // and break still happen.
        private static void CaptureGeometry(Pane pane)
        {
            try
            {
                foreach (MeshFilter mf in pane.Prop.gameObject
                    .GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf == null || mf.sharedMesh == null)
                        continue;
                    Mesh mesh = mf.sharedMesh;
                    Vector3[] verts = mesh.vertices;
                    Vector2[] uvs = mesh.uv;
                    if (verts == null || verts.Length < 3)
                        continue;
                    var corners = new List<Vector3>();
                    var cornerUvs = new List<Vector2>();
                    for (int i = 0; i < verts.Length; i++)
                    {
                        Vector3 w = mf.transform
                            .TransformPoint(verts[i]);
                        bool dup = false;
                        foreach (Vector3 c in corners)
                            if (Vector3.Distance(c, w) < 0.001f)
                                dup = true;
                        if (dup)
                            continue;
                        corners.Add(w);
                        cornerUvs.Add(uvs != null &&
                            i < uvs.Length ? uvs[i] : Vector2.zero);
                    }
                    if (corners.Count < 3)
                        continue;
                    // Order corners around their centroid in the
                    // pane plane (mesh order is triangle order,
                    // not polygon order for a fan/quad strip).
                    Vector3 cen = Vector3.zero;
                    foreach (Vector3 c in corners) cen += c;
                    cen /= corners.Count;
                    Vector3 n = Vector3.Cross(
                        corners[1] - corners[0],
                        corners[2] - corners[0]);
                    if (n.sqrMagnitude < 1e-8f)
                        continue;
                    n.Normalize();
                    Vector3 axis = (corners[0] - cen).normalized;
                    Vector3 axis2 = Vector3.Cross(n, axis);
                    var idx = new List<int>();
                    for (int i = 0; i < corners.Count; i++)
                        idx.Add(i);
                    idx.Sort((a, b) =>
                    {
                        float aa = Mathf.Atan2(
                            Vector3.Dot(corners[a] - cen, axis2),
                            Vector3.Dot(corners[a] - cen, axis));
                        float bb = Mathf.Atan2(
                            Vector3.Dot(corners[b] - cen, axis2),
                            Vector3.Dot(corners[b] - cen, axis));
                        return aa.CompareTo(bb);
                    });
                    pane.Corners = new Vector3[corners.Count];
                    pane.CornerUvs =
                        new Vector2[corners.Count];
                    for (int i = 0; i < idx.Count; i++)
                    {
                        pane.Corners[i] = corners[idx[i]];
                        pane.CornerUvs[i] = cornerUvs[idx[i]];
                    }
                    Renderer rend = mf.GetComponent<Renderer>();
                    if (rend != null &&
                        rend.sharedMaterials != null &&
                        rend.sharedMaterials.Length > 0)
                        pane.Mat = rend.sharedMaterials[0];
                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " geometry capture failed " +
                    "(fail open, no shards this pane): " +
                    ex.Message);
            }
        }

        private static Vector3 PaneNormal(Pane pane)
        {
            if (pane.Corners != null && pane.Corners.Length >= 3)
            {
                Vector3 n = Vector3.Cross(
                    pane.Corners[1] - pane.Corners[0],
                    pane.Corners[2] - pane.Corners[0]);
                if (n.sqrMagnitude > 1e-8f)
                    return n.normalized;
            }
            return pane.Prop != null
                ? pane.Prop.transform.forward : Vector3.forward;
        }

        // D3 BreakGlassFace effects (damage.cpp:1482): positional
        // BreakingGlass sound at the pane centre + shards cut
        // from the face itself -- one triangle per face edge
        // (edge split while longer than SHARD_MAX_EDGE_LEN 3.0 D3
        // units = 0.6 m at converter scale 0.2), apex at the hit
        // point (pane centre here; DamageInfo carries no hit
        // point -- named deviation), face texture/UVs, velocity
        // shardvec * (50 + 100*(i%3)) D3 u/s scaled 0.2, tumble
        // 25000 angle-units/s per D3 rotvel unit = 137.3 deg/s
        // with the (i%5, i%2, i%3) pattern (shard index stands
        // in for D3 objnum). D3 shard alpha 0.2 + texAlpha*0.8
        // (Dirty glass 0.12 -> 0.296). No shard art exists in D3
        // data -- this is D3's own procedural-from-face algorithm
        // with the real Dirty glass texture, not an approximation
        // of a shipped model. Deviations, named: no shard
        // collision/bounce/gravity consumer in Overload, so life
        // is 3 s with fade instead of D3 DEBRIS_LIFE*5 = 10 s.
        private static void PlayBreakEffects(Pane pane,
            Vector3 shardDir, string why)
        {
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                bool played = data != null &&
                    DoorBotSounds.PlayRecordAt(
                        data.GlassBreakSound, pane.Record.Pos);
                int shards = SpawnShards(pane, shardDir);
                Debug.Log(kTag + " break effects (" + why +
                    ") at " + Pos(pane.Record.Pos) + " seg " +
                    pane.Record.Segnum + ": sound " +
                    (played ? "played" : "not played " +
                        "(no active clip)") + ", shards " +
                    shards);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " break effects failed " +
                    "(fail open): " + ex.Message);
            }
        }

        private static int SpawnShards(Pane pane, Vector3 dir)
        {
            if (pane.Corners == null || pane.Corners.Length < 3 ||
                pane.Mat == null)
                return 0;
            Vector3 hit = pane.Record.Pos;
            Vector3 shardVec = dir.sqrMagnitude > 1e-8f
                ? dir.normalized : PaneNormal(pane);
            const float kMaxEdgeM = 0.6f; // 3.0 D3 units * 0.2
            int count = 0;
            Vector3 prev = pane.Corners[pane.Corners.Length - 1];
            Vector2 prevUv =
                pane.CornerUvs[pane.Corners.Length - 1];
            float hitU = 0f, hitV = 0f;
            foreach (Vector2 uv in pane.CornerUvs)
            {
                hitU += uv.x;
                hitV += uv.y;
            }
            hitU /= pane.CornerUvs.Length;
            hitV /= pane.CornerUvs.Length;
            for (int vert = 0; vert < pane.Corners.Length;)
            {
                Vector3 cur = pane.Corners[vert];
                Vector2 curUv = pane.CornerUvs[vert];
                if (Vector3.Distance(prev, cur) > kMaxEdgeM)
                {
                    cur = (cur + prev) * 0.5f;
                    curUv = (curUv + prevUv) * 0.5f;
                }
                else
                {
                    vert++;
                }
                Vector3 centre = (cur + prev + hit) / 3f;
                var go = new GameObject("D3GlassShard");
                go.transform.position = centre;
                var mesh = new Mesh();
                // Double-sided triangle (pane geometry is
                // double-sided; D3 flips winding by facing).
                mesh.vertices = new[]
                {
                    prev - centre, cur - centre, hit - centre,
                    prev - centre, hit - centre, cur - centre,
                };
                mesh.uv = new[]
                {
                    prevUv, curUv, new Vector2(hitU, hitV),
                    prevUv, new Vector2(hitU, hitV), curUv,
                };
                mesh.triangles = new[] { 0, 1, 2, 3, 4, 5 };
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                go.AddComponent<MeshFilter>().mesh = mesh;
                Material mat = new Material(pane.Mat);
                if (mat.HasProperty("_Color"))
                {
                    Color c = mat.color;
                    c.a = 0.296f; // 0.2 + 0.12 * 0.8 (D3)
                    mat.color = c;
                }
                // Clear-glass pane material is Particles/
                // Alpha Blended (2.0 * _TintColor * tex):
                // halve into _TintColor so shard effective
                // opacity stays the D3 0.296, fade included.
                if (mat.HasProperty("_TintColor"))
                {
                    Color tc = mat.GetColor("_TintColor");
                    tc.a = 0.296f * 0.5f;
                    mat.SetColor("_TintColor", tc);
                }
                go.AddComponent<MeshRenderer>().material = mat;
                var shard = go.AddComponent<GlassShard>();
                shard.Velocity = shardVec *
                    ((50f + 100f * (count % 3)) * 0.2f);
                shard.RotVelDeg = new Vector3(
                    137.3f * (count % 5),
                    137.3f * (count % 2),
                    137.3f * (count % 3));
                shard.Mat = mat;
                count++;
                prev = cur;
                prevUv = curUv;
                if (count > 64)
                    break; // runaway guard, panes are ~4 m
            }
            return count;
        }

        // Scripted break (Dallas aPortalBreakGlass): D3 script
        // authority breaks the portal face regardless of the
        // weapon-breakable flag (Chemical Center windows are
        // MeshGlass1-retextured at level start, so no weapon
        // breaks them; only the script does). Returns true when
        // a bound pane matched (already-broken counts as done).
        // Dec 25 2026 objective passability: is the
        // pane near pos already broken (edge through it
        // is passable again)? Unknown pane = not broken
        // (safe: edge stays impassable).

        // Dec 28 unit2 census fix: broken-pane state.
        // Identity = record pos; restore applies the
        // broken latch + prop off without break FX.
        internal static JObject SnapshotJson()
        {
            try
            {
                if (s_panes.Count == 0) return null;
                var o = new JObject();
                o["v"] = 1;
                var arr = new JArray();
                foreach (Pane pane in s_panes)
                {
                    if (pane == null ||
                        pane.Record == null)
                        continue;
                    var e = new JObject();
                    Vector3 pos = pane.Record.Pos;
                    e["pos"] = new JArray(pos.x, pos.y,
                        pos.z);
                    e["broken"] = pane.Broken;
                    arr.Add(e);
                }
                o["panes"] = arr;
                return o;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " snapshot failed " +
                    "(fail open): " + ex.Message);
                return null;
            }
        }
        internal static void RestoreJson(JObject o,
            out int restored, out int degraded)
        {
            restored = 0; degraded = 0;
            if (o == null) { degraded = 1; return; }
            try
            {
                var arr = o["panes"] as JArray;
                if (arr == null) return;
                foreach (JToken tok in arr)
                {
                    JObject e = tok as JObject;
                    if (e == null) { degraded++; continue; }
                    bool broken = e["broken"] != null &&
                        e["broken"].Value<bool>();
                    if (!broken) continue;
                    var pa = e["pos"] as JArray;
                    if (pa == null || pa.Count < 3)
                    {
                        degraded++;
                        continue;
                    }
                    Vector3 pos = new Vector3(
                        pa[0].Value<float>(),
                        pa[1].Value<float>(),
                        pa[2].Value<float>());
                    Pane best = null;
                    float bestDist = 2.0f;
                    foreach (Pane pane in s_panes)
                    {
                        if (pane == null ||
                            pane.Record == null)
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
                        degraded++;
                        continue;
                    }
                    if (!best.Broken)
                    {
                        best.Broken = true;
                        GameObject go = best.Prop == null
                            ? null
                            : best.Prop.gameObject;
                        if (go != null)
                        {
                            best.Prop.m_active = false;
                            go.SetActive(false);
                        }
                    }
                    restored++;
                }
                if (restored > 0 || degraded > 0)
                    Debug.Log(kTag + " [D3Reconcile] " +
                        "glass broken restored=" +
                        restored + " degraded=" +
                        degraded);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " restore failed " +
                    "(fail open): " + ex.Message);
                degraded++;
            }
        }

        internal static bool IsBrokenPaneNear(
            Vector3 pos, float radiusM)
        {
            try
            {
                foreach (Pane pane in s_panes)
                {
                    if (pane == null || pane.Record == null)
                        continue;
                    if (Vector3.Distance(pane.Record.Pos,
                            pos) <= radiusM)
                        return pane.Broken;
                }
            }
            catch (System.Exception) { }
            return false;
        }

        internal static bool BreakPaneByRoomPortal(int room,
            int portal)
        {
            try
            {
                foreach (Pane pane in s_panes)
                {
                    bool match =
                        (pane.Record.Room == room &&
                         pane.Record.Portal == portal) ||
                        (pane.Record.CRoom == room &&
                         pane.Record.CPortal == portal);
                    if (!match)
                        continue;
                    if (pane.Broken)
                    {
                        Debug.Log(kTag + " scripted break room " +
                            room + " portal " + portal +
                            ": pane already broken");
                        return true;
                    }
                    pane.Broken = true;
                    PlayBreakEffects(pane, PaneNormal(pane),
                        "scripted");
                    if (pane.Prop != null &&
                        pane.Prop.gameObject != null)
                    {
                        pane.Prop.m_active = false;
                        pane.Prop.gameObject.SetActive(false);
                    }
                    Debug.Log(kTag + " scripted glass broken " +
                        "room " + room + " portal " + portal +
                        " at " + Pos(pane.Record.Pos) + " seg " +
                        pane.Record.Segnum + " (breakable=" +
                        pane.Record.Breakable + ")");
                    return true;
                }
                Debug.Log(kTag + " scripted break room " + room +
                    " portal " + portal + ": NO bound pane " +
                    "matched (" + s_panes.Count + " bound) -- " +
                    "pane stands");
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " scripted break failed " +
                    "(fail open): " + ex.Message);
                return false;
            }
        }

        // Baked portal-face glass (Dec 18 2026, Jason third
        // report: vat glass BLACK, not milky). Root cause,
        // measured in the live .sp material commands: the
        // baked MeshGlass1 material carries the editor glass
        // recipe (_TintColor 0.07/0.085/0.11, gloss 0.7) but
        // NO _Mode/_SrcBlend/_DstBlend/_ZWrite and no
        // _ALPHABLEND_ON -- it renders OPAQUE dark. The two
        // ScriptedFaceSwaps overlays and the hidden pane prop
        // were never the whole stack: this baked face sits
        // under both overlays, so every alpha/tint fix on the
        // overlays only changed the sheen over a black wall
        // (bright gloss = milky Dec 17, tint-capped = black
        // Dec 18). Control: the sky sun-disc material in the
        // same .sp carries the full Fade blend command set.
        // Fix: force the baked glass material transparent
        // with the same Standard recipe ScriptedFaceSwaps
        // uses for alpha stages. Universal by texture name
        // (D3 pane textures + sidecar glass tex names), runs
        // even with no sidecar glass records (L3-L5 baked
        // MeshGlass1), pane-prop/overlay materials excluded.
        // Baked alpha 0.10 colour x tex alpha (130 bg /
        // 220 wire) under the two 0.08 overlays: total
        // opacity ~0.13 bg / ~0.21 wire -- clearly
        // see-through, faint wire read. Breakable/scripted
        // rules untouched (visual material only).
        // Dec 19 2026 clear glass: effective 0.08, hatch
        // texture removed in ApplyUnlitGlassBlend (was
        // tintAlpha 0.30 x tex alpha, and the shader 2x
        // made the wire read ~0.52 on the vat stack).
        internal const float kBakedGlassAlpha =
            kClearGlassAlpha;

        internal static bool IsBakedGlassTexture(string texName)
        {
            if (string.IsNullOrEmpty(texName))
                return false;
            string t = texName.Trim().ToLowerInvariant();
            return t == "meshglass1" || t == "dirty glass";
        }

        private static void ForceBakedGlassTransparent(
            bool quiet = false)
        {
            try
            {
                var texNames = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase)
                    { "meshglass1", "dirty glass" };
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data != null && data.Glass != null)
                    foreach (var rec in data.Glass)
                        if (!string.IsNullOrEmpty(rec.Tex))
                            texNames.Add(rec.Tex);
                Shader std = Shader.Find("Standard");
                if (std == null)
                    return;
                var done = new HashSet<int>();
                int forced = 0, renderers = 0;
                foreach (Renderer r in UnityEngine.Object
                             .FindObjectsOfType<Renderer>())
                {
                    if (r == null)
                        continue;
                    Material[] mats = r.sharedMaterials;
                    if (mats == null)
                        continue;
                    foreach (Material m in mats)
                    {
                        // HasProperty first (Dec 22 session
                        // leak): touching mainTexture on a
                        // material whose shader has no
                        // _MainTex logs a Unity warning EVERY
                        // access -- this 1 s all-renderer scan
                        // produced 221,679 warnings in one
                        // level. Never touch it unguarded.
                        if (m == null ||
                            !m.HasProperty("_MainTex") ||
                            m.mainTexture == null ||
                            !texNames.Contains(m.mainTexture.name))
                            continue;
                        string mn = m.name ?? "";
                        if (mn.IndexOf("glassquad",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            mn.IndexOf("glasshex",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            mn.EndsWith("_d3glass") ||
                            mn.EndsWith("_seethrough") ||
                            mn.EndsWith("_scripted_face"))
                            continue;
                        renderers++;
                        if (IsUnlitGlassBlend(m,
                                kBakedGlassAlpha))
                            continue;
                        if (!done.Add(m.GetInstanceID()))
                            continue;
                        Texture tex = m.mainTexture;
                        Debug.Log(kTag + " baked glass material '" +
                            mn + "' tex '" + tex.name +
                            "' shader '" +
                            (m.shader != null ? m.shader.name : "null") +
                            "' queue " + m.renderQueue +
                            " -> forced CLEAR unlit alpha-blend" +
                            " alpha " + kBakedGlassAlpha +
                            " (hatch texture removed)");
                        if (!ApplyUnlitGlassBlend(m,
                                kBakedGlassAlpha))
                        {
                            // Shader missing: Standard recipe
                            // fallback (fail open, logged above).
                            m.shader = std;
                            // Fallback is clear too: no
                            // hatch texture either way.
                            m.mainTexture =
                                Texture2D.whiteTexture;
                            m.mainTextureScale = Vector2.one;
                            m.mainTextureOffset =
                                Vector2.zero;
                            ZeroGlassGloss(m);
                            m.DisableKeyword("_EMISSION");
                            if (m.HasProperty("_EmissionColor"))
                                m.SetColor("_EmissionColor",
                                    Color.black);
                            m.SetFloat("_Mode", 3f);
                            m.SetInt("_SrcBlend", (int)
                                UnityEngine.Rendering.BlendMode
                                    .SrcAlpha);
                            m.SetInt("_DstBlend", (int)
                                UnityEngine.Rendering.BlendMode
                                    .OneMinusSrcAlpha);
                            m.SetInt("_ZWrite", 0);
                            m.DisableKeyword("_ALPHATEST_ON");
                            m.EnableKeyword("_ALPHABLEND_ON");
                            m.DisableKeyword(
                                "_ALPHAPREMULTIPLY_ON");
                            m.renderQueue = 3000;
                            ApplySeeThroughTint(m,
                                kBakedGlassAlpha);
                        }
                        forced++;
                    }
                }
                if (!quiet || forced > 0)
                    Debug.Log(kTag + " baked glass: forced " +
                        forced + " material(s) transparent (" +
                        renderers + " renderer slot(s))");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " baked glass force failed " +
                    "(fail open): " + ex.Message);
            }
        }

        internal static void Bind(string when)
        {
            s_panes.Clear();
            s_byDestroyable.Clear();
            s_glassMaterial = null;
            ForceBakedGlassTransparent();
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
                    ApplyGlassMaterial(pane);
                    CaptureGeometry(pane);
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
                ApplyPendingAlpha();
                ApplyPendingHide();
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
                // Glass remainder merge: VatChain scripted
                // breaks get the same BreakingGlass sound +
                // D3 shards as weapon/script-state breaks.
                PlayBreakEffects(best, PaneNormal(best),
                    "scripted-vat");
                GameObject go = best.Prop == null
                    ? null : best.Prop.gameObject;
                if (go != null)
                {
                    foreach (Renderer r in
                             go.GetComponentsInChildren<Renderer>(
                                 true))
                        if (r != null)
                        {
                            r.enabled = false;
                            EntityDistanceGate
                                .NotifyRendererBase(r, false);
                        }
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
            try
            {
                ScriptedFaceSwaps.HideGlassOverlaysNear(positions);
            }
            catch
            {
                // Fail open: overlay hide never blocks break.
            }
            return broken;
        }

        // See-through pane alpha (Dec 17 2026 Child C): clone
        // the pane material at the D3 page alpha (MeshGlass1
        // 0.21) for the panes nearest each position. Shared
        // pane materials are never mutated in place.
        // Pending see-through alpha (Dec 17 2026 flight 14:15):
        // VatChain called SetPaneAlpha before GlassGuard had
        // bound this level's panes (log order: VatChain armed,
        // then GlassGuard bound 52), so it silently matched
        // nothing and the Chemical window stayed at pane alpha
        // 0.43 under an opaque overlay. Store the request and
        // apply it at Bind + every Tick until it sticks, so
        // call order can never lose it again.
        private static readonly List<KeyValuePair<Vector3, float>>
            s_pendingAlpha =
                new List<KeyValuePair<Vector3, float>>();
        private static string s_pendingAlphaTag;

        internal static void SetPaneAlpha(
            List<Vector3> positions, float alpha)
        {
            if (positions == null)
                return;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            string tag = data != null ? data.LevelTag : null;
            if (tag != s_pendingAlphaTag)
            {
                s_pendingAlpha.Clear();
                s_pendingAlphaTag = tag;
            }
            foreach (Vector3 pos in positions)
                s_pendingAlpha.Add(
                    new KeyValuePair<Vector3, float>(pos, alpha));
            ApplyPendingAlpha();
        }

        private static void ApplyPendingAlpha()
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null ||
                data.LevelTag != s_pendingAlphaTag)
                return;
            foreach (KeyValuePair<Vector3, float> req in
                     s_pendingAlpha)
            {
                Vector3 pos = req.Key;
                // Clear glass Dec 19: faint fixed alpha,
                // not the D3 page alpha scaled (req.Value
                // was MeshGlass1 0.21 -> 0.08 Standard).
                float alpha = kClearGlassAlpha;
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
                        if (mats[i].name != null &&
                            mats[i].name.EndsWith("_seethrough") &&
                            IsUnlitGlassBlend(mats[i], alpha))
                            continue;
                        Material clone = new Material(mats[i]);
                        clone.name = mats[i].name + "_seethrough";
                        if (!ApplyUnlitGlassBlend(clone, alpha))
                        {
                            clone.mainTexture =
                                Texture2D.whiteTexture;
                            ApplySeeThroughTint(clone, alpha);
                        }
                        mats[i] = clone;
                    }
                    r.sharedMaterials = mats;
                }
                string key = "pane-alpha:" + Pos(best.Record.Pos);
                if (best.Logged.Add(key))
                    Debug.Log(kTag + " pane alpha " + alpha +
                        " at " + Pos(best.Record.Pos) + " room " +
                        best.Record.Room + "->" +
                        best.Record.CRoom);
            }
        }

        // Hide pane-prop visuals (Dec 17 2026 vat glass): D3
        // script 33 retextures BOTH portal faces to MeshGlass1,
        // so the window is exactly two alpha faces. Our pane
        // prop wore bright Dirty glass as a THIRD lit layer on
        // top of the two MeshGlass1 overlays (mean effective
        // opacity 0.32 vs D3 0.25, brightest RGB in the stack).
        // Hide the prop renderer; collider + Destroyable stay
        // for the scripted aPortalBreakGlass break. Pending
        // store like SetPaneAlpha: call order cannot lose it.
        private static readonly List<Vector3> s_pendingHide =
            new List<Vector3>();
        private static string s_pendingHideTag;

        internal static void HidePaneVisuals(
            List<Vector3> positions)
        {
            if (positions == null)
                return;
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            string tag = data != null ? data.LevelTag : null;
            if (tag != s_pendingHideTag)
            {
                s_pendingHide.Clear();
                s_pendingHideTag = tag;
            }
            s_pendingHide.AddRange(positions);
            ApplyPendingHide();
        }

        private static void ApplyPendingHide()
        {
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null ||
                data.LevelTag != s_pendingHideTag)
                return;
            foreach (Vector3 pos in s_pendingHide)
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
                if (best == null || best.Prop == null ||
                    best.Broken)
                    continue;
                best.VisualHidden = true;
                foreach (Renderer r in
                         best.Prop.gameObject
                             .GetComponentsInChildren<Renderer>(
                                 true))
                    if (r != null)
                    {
                        r.enabled = false;
                        EntityDistanceGate
                            .NotifyRendererBase(r, false);
                    }
                string key = "pane-hidden:" +
                    Pos(best.Record.Pos);
                if (best.Logged.Add(key))
                    Debug.Log(kTag + " pane visual hidden at " +
                        Pos(best.Record.Pos) + " room " +
                        best.Record.Room + "->" +
                        best.Record.CRoom +
                        " (D3 portal faces are the visual; " +
                        "collider/scripted break kept)");
            }
        }

        private static float s_nextGlassReassert;

        // Session-leak cleanup (Dec 22): drop pane bindings
        // and the rescan driver on level exit so the menu
        // does no all-renderer scans against a dead level.
        internal static void SessionReset()
        {
            s_panes.Clear();
            s_byDestroyable.Clear();
            s_glassMaterial = null;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
        }

        internal static void Tick()
        {
            if (!LevelSession.InGameplay())
                return;
            if (Time.time >= s_nextGlassReassert)
            {
                // Quiet re-assert at 5 s, not 1 s: baked
                // glass does not appear mid-level, and the
                // all-renderer scan is the priciest rescan
                // in the mod (Dec 22 session leak).
                s_nextGlassReassert = Time.time + 5f;
                ForceBakedGlassTransparent(quiet: true);
            }
            ApplyPendingAlpha();
            ApplyPendingHide();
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
                        Vector3 shardDir = PaneNormal(pane);
                        if (di.owner != null)
                        {
                            Vector3 fromOwner = pane.Record.Pos -
                                di.owner.transform.position;
                            if (fromOwner.sqrMagnitude > 1e-4f)
                                shardDir = fromOwner.normalized;
                        }
                        PlayBreakEffects(pane, shardDir,
                            "weapon " + di.weapon);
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

    // One D3 glass shard: straight flight + tumble, fade out.
    // No collision (named deviation in PlayBreakEffects).
    public class GlassShard : MonoBehaviour
    {
        public Vector3 Velocity;
        public Vector3 RotVelDeg;
        public Material Mat;
        private float m_age;
        private const float kLifeS = 3.0f;

        private void Update()
        {
            float dt = Time.deltaTime;
            m_age += dt;
            if (m_age >= kLifeS)
            {
                Destroy(gameObject);
                return;
            }
            transform.position += Velocity * dt;
            transform.Rotate(RotVelDeg * dt, Space.Self);
            if (Mat != null && m_age > kLifeS - 1f)
            {
                if (Mat.HasProperty("_Color"))
                {
                    Color c = Mat.color;
                    c.a = 0.296f * (kLifeS - m_age);
                    Mat.color = c;
                }
                if (Mat.HasProperty("_TintColor"))
                {
                    Color tc = Mat.GetColor("_TintColor");
                    tc.a = 0.296f * 0.5f * (kLifeS - m_age);
                    Mat.SetColor("_TintColor", tc);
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
