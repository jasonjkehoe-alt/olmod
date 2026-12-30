// D3Reactors.cs -- Dec 24 2026 reactor/goals/timers slice.
//
// General BUILDING-object consumer: sidecar building_objects[]
// (otype 16, converter d3_vehicles.build_building_object_records)
// consumer_active records become real scene entities wearing the
// real D3 .oof graft model (ReactorGraftData via D3Graft), a
// box collider from model dims, and a stock Destroyable
// (ExplodeType.NONE, never REACTOR: stock reactor objective /
// exit countdown must not hijack the Dallas script) whose hp
// mirrors the ScriptState store shields. No level/name/coordinate
// literals: identity, hp, model, pos, rotation all ride the
// sidecar record.
//
// Damage truth: the store Shields dict is authoritative.
// ScriptState seeds it from initial_shields before level_start
// roots fire, feeds Destroyable hp drops back in, fires the
// Dallas threshold/destroyed roots (object_activation
// EVT_COLLIDE with object_shields guards) once per crossing,
// and this file mirrors store -> Destroyable hp/invulnerable
// each tick so player weapons, splash and script damage all
// converge on one pool. Objective-bot DPS (converter
// extra.objective_dps from table.gam battery) is applied by
// the ScriptState objective driver as a named approximation
// (no projectile visual yet; earmark in slice report).
//
// HUD: own OnGUI driver, independent of D3Hud enable state.
// Reactor percent block only after aCustomReactorDisplayInit
// (store.ReactorDisplayInit), percent = ceil(shields/initial
// *100) exactly as level5.cpp aCustomReactorDisplayUpdate,
// red text, label from sidecar .msg. Timer countdown only
// while store.ShownTimerId names an armed timer
// (aTimerShow); expires/cancels hide it. Placement/feel are
// flight-owed (earmark), data is D3-true.

using HarmonyLib;
using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameMod
{
    internal static class D3Reactors
    {
        internal const string kTag = "[D3Reactors]";

        internal class Entity
        {
            public string Name;
            public string Gname;
            public string Model;
            public float InitialShields;
            public Vector3 Pos;
            public GameObject Go;
            public Destroyable Destroyable;
            public float LastHp;
            public bool AnimOn;
            public bool Damageable = true;
            public bool DestroyedVisualApplied;
            public Light Glow;
            public List<Material> GlowMats =
                new List<Material>();
            // Dec 26 slice C locomotion / anim clock.
            public bool Movement;
            public float[] AnimGuards = new float[0];
            public float AnimFrame;
            public float AnimFps = 5.857f;
            public float AnimTarget = -1f;
            public float AnimHoldUntil;
            public int DeathStage;
            public Vector3[] PathNodes;
            public Quaternion[] PathRots;
            public int PathIndex;
            public int PathGid = -1;
            public float PathSpeed = 4f;
            public bool Following;
            public bool GravityOn;
            public float VelY;
            public Vector3 Size;
            public bool Grounded;
            public bool Hidden;
            public bool Deleted;
            // Dec 29 2026 anim-guard boss activation
            // (AIGame.cpp Humonculous): 0 idle hold,
            // 1 intro cutscene, 2 combat (melee/ranged
            // charge), 3 death-charge (post fake
            // death), 4 death anim (fake/final; Dec 29
            // boss-end: death MUST NOT read as idle 0,
            // the consumed-cinematic heal re-woke the
            // corpse mid fake-death). Idle frame range
            // from class-0
            // anim; wake advances AnimFrame off the
            // hold frame so Dallas != guards fire
            // (L6 script51 BlowUpSlagHeap).
            public int BossMode;
            public float BossTimer;
            public float BossDur;
            public float IdleStart;
            public float IdleEnd;
            public Vector3 BossVel;
            public float AttackTimer;
            public bool Rose;
            // Dec 30 boss-revive2 locomotion smoothing:
            // logic tick is 10 Hz (ScriptStateDriver);
            // writing Go.position there moved the boss
            // (9 m/s death-charge + 8 m/s getup) and the
            // tug rail in ~1 m steps with rotation snaps
            // -- Jason: revived boss "fluttering really
            // quick". Logic now sets a target; the
            // per-frame driver interpolates the Go.
            public Vector3 SmoothTarget;
            public float SmoothSpeed;
            public bool HasSmooth;
            public Quaternion SmoothRot;
            public bool HasSmoothRot;
            // Dec 30 boss-orient: metres fallen in the
            // current death stage (floorless cap).
            public float DeathFallenM;
        }

        // Pure (verifier): next anim-frame guard above the
        // current frame, -1 when none (final death stands).
        internal static float NextAnimGuard(
            float[] guards, float frame)
        {
            float best = -1f;
            if (guards != null)
                foreach (float g in guards)
                    if (g > frame + 0.01f &&
                        (best < 0f || g < best))
                        best = g;
            return best;
        }

        // Pure (verifier) Dec 29 boss decisions,
        // AIGame.cpp Humonculous constants scaled
        // 0.20: door wait 8 s, rise vel 65 -> 13 m/s,
        // melee dist 50 -> 10 m, fake-death getup
        // vel 40 -> 8 m/s, death-charge shields 20.
        internal static float BossDoorWaitS()
        { return 8f; }
        internal static float BossRiseVelMs()
        { return 65f * 0.2f; }
        internal static float BossMeleeRangeM()
        { return 50f * 0.2f; }
        internal static float BossReviveShields(
            float initial)
        {
            return Math.Min(20f, initial);
        }
        // Wake frame: advance off hold frame at anim
        // fps, clamp at idle end (never into death
        // guard territory before death).
        internal static float BossWakeFrame(
            float frame, float idleEnd, float fps,
            float dt)
        {
            float f = frame + fps * dt;
            return f > idleEnd ? idleEnd : f;
        }
        // Combat mode from distance/shields: melee
        // inside melee range or shields < 1/3
        // (force_melee), else ranged charge.
        internal static int BossCombatMode(
            float distM, float shields, float initial)
        {
            if (distM <= BossMeleeRangeM() ||
                shields < initial / 3f)
                return 1; // melee
            return 2; // ranged
        }
        // Pure (verifier) Dec 29 boss-end decisions.
        // Heal/wake only a never-woken, living boss:
        // death anim (mode 4 / DeathStage>0 /
        // AnimTarget>=0 / shields<=0) is not idle.
        internal static bool BossHealAllowed(int mode,
            int deathStage, float animTarget,
            float shields)
        {
            return mode == 0 && deathStage == 0 &&
                animTarget < 0f && shields > 0f;
        }
        // Stock Destroyable hp floor for anim-guard
        // entities: stock death destroys the
        // GameObject (deferred end-of-frame), which
        // froze the death-anim clock at frame 168.263
        // in Jason's Dec 29 flight -- no frame-210
        // guard, no forcefield drop, no revive, no
        // level end. Dallas owns this death; stock hp
        // never reaches 0 while guards exist.
        internal static float BossStockHp(float shields,
            bool hasGuards)
        {
            if (hasGuards)
                return Math.Max(1f, shields);
            return Math.Max(0f, shields);
        }
        // Lethal-blow clamp: damage that would take
        // stock hp to <=0 is capped so hp stays >=1
        // (or untouched when hp already <1); the
        // caller records shields=0 in the store.
        internal static float BossClampLethalDamage(
            float hp, float damage)
        {
            if (damage < hp)
                return damage;
            return hp > 1f ? hp - 1f : 0f;
        }
        internal static bool BossLethalBlow(float hp,
            float damage)
        {
            return damage >= hp && hp > 0f;
        }
        // Pure (verifier) Dec 30 boss-revive decisions.
        // Jason flight on E3D99DB1: fake death worked,
        // forcefields dropped, REVIVED shields 20 --
        // then shields collapsed 20 -> 1 in the same
        // tick and the next hit started death stage 2.
        // Cause: revive raised store shields but left
        // stock Destroyable hp at the death floor (1);
        // the reactor readback (hp < shields means
        // damage) and the lethal guard (damage >= hp)
        // both read that stale floor as a fresh kill.
        // Boss sat in death anim 211 -> 350 waving,
        // invulnerable, combat mode never re-entered.
        // Readback must fold only the hp DROP since
        // the last sync (LastHp), never the absolute
        // hp-vs-shields gap: script raises (revive,
        // set_shields) legitimately open that gap.
        internal static float ReadbackShields(
            float shields, float lastHp, float hp)
        {
            float drop = lastHp - hp;
            if (drop <= 0.01f)
                return shields;
            return Math.Max(0f, shields - drop);
        }
        // Lethal decision against store shields, not
        // stock hp alone. 0 = stock pass, 1 = lethal
        // clamp (shields -> 0, stock hp floored),
        // 2 = manual non-lethal (stale hp floor below
        // shields: stock damage zeroed, caller
        // subtracts from shields so readback, which
        // sees no hp drop, cannot double-count).
        internal static int BossDamageMode(float hp,
            float damage, float shields)
        {
            if (damage <= 0f)
                return 0;
            if (shields <= 0f || damage >= shields)
                return 1;
            if (damage >= hp)
                return 2;
            return 0;
        }
        // Dec 30 boss-disappear: stock Destroyable.
        // ApplyDamage does NOT subtract di.damage; IL
        // of the shipped Assembly-CSharp proves
        // m_hp -= damage * dl_destroyable_hp_scale
        // [DifficultyLevel] (1.2 at difficulty 0),
        // then StartExploding at m_hp<=0. The guard
        // compared RAW damage, so a small hit with
        // raw < hp <= raw*1.2 slipped past mode 2,
        // stock destroyed the boss GameObject, the
        // death clock (Go-gated) froze before guard
        // 210, and Jason was stuck with fields up
        // (no lethal-clamp line in the flight log;
        // Vauss kill from 107 shields). Same hole in
        // the lethal clamp: hp-1 raw became
        // 1.2*(hp-1) delivered, lethal for hp>6.
        // Decisions must use delivered damage.
        internal static float BossEffectiveDamage(
            float damage, float stockScale)
        {
            return damage * (stockScale > 0f
                ? stockScale : 1f);
        }
        internal static int BossDamageModeScaled(
            float hp, float damage, float shields,
            float stockScale)
        {
            float eff = BossEffectiveDamage(damage,
                stockScale);
            if (damage <= 0f)
                return 0;
            if (shields <= 0f || eff >= shields)
                return 1;
            if (eff >= hp)
                return 2;
            return 0;
        }
        internal static float BossClampLethalScaled(
            float hp, float damage, float stockScale)
        {
            float scale = stockScale > 0f
                ? stockScale : 1f;
            if (BossEffectiveDamage(damage, scale) < hp)
                return damage;
            return hp > 1f ? (hp - 1f) / scale : 0f;
        }
        // Clutter-cycle ownership (Dec 30 ghost
        // double): an anim-guard building graft is
        // posed by this driver (cycle/death/revive);
        // the universal clutter cycler must not also
        // ApplyFrame the same moving_sm children at
        // a different phase. Two pose writers at
        // 30 Hz vs per-frame read as two bosses
        // glitching. Same gname within carrier
        // radius of the building instance = owned.
        internal static bool AnimGuardOwnsCycle(
            bool hasGuards, bool sameGname, float distM)
        {
            return hasGuards && sameGname &&
                distM <= 3f;
        }
        internal static bool AnimGuardOwnsCycleAt(
            string gname, Vector3 pos)
        {
            if (gname == null) return false;
            foreach (Entity e in s_entities)
            {
                if (e.Gname == null) continue;
                if (AnimGuardOwnsCycle(
                        e.AnimGuards != null &&
                            e.AnimGuards.Length > 0,
                        string.Equals(e.Gname, gname,
                            StringComparison
                                .OrdinalIgnoreCase),
                        Vector3.Distance(pos, e.Pos)))
                    return true;
            }
            return false;
        }
        // Consumed-cinematic heal wake duration: the
        // Dallas cinematic's own duration (script24
        // BossCameraMove 14 s), not a compressed 4 s
        // guess -- door reveal + rise (8 s door wait)
        // + combat then land on D3 timing. Fallback
        // only when the action carries no duration.
        internal static float HealWakeDur(float value)
        {
            return value > 0f ? value : 4f;
        }
        // Pure (verifier) Dec 30 boss-revive2: hits on
        // an already-dead anim-guard corpse (shields
        // <= 0 before the hit: fake-death hold, death
        // anim, final stand) skip stock ApplyDamage
        // entirely. Passing them through with clamped
        // 0 damage made stock print its invulnerable
        // "shield detected, object can't be destroyed"
        // message on every hit (Jason Dec 30; 374
        // lethal-clamp log lines in one flight). The
        // killing blow itself (shields > 0) still
        // passes stock for hit feedback.
        internal static bool BossCorpseHitSkip(
            float shieldsBefore, float damage)
        {
            return damage > 0f && shieldsBefore <= 0f;
        }
        // Pure (verifier): per-frame interpolation
        // speed for a 10 Hz logic step -- fast enough
        // to reach the logic target inside one tick
        // (no growing lag), slow enough to spread the
        // step across frames instead of teleporting.
        internal static float SmoothSpeedFor(
            float logicSpeed)
        {
            return logicSpeed > 0f
                ? logicSpeed * 1.5f + 0.5f : 0f;
        }
        // Pure (verifier): boss idle-cycle duration
        // from the class-0 anim range + rate (visual
        // pose loop only; Dallas AnimFrame clock is
        // separate and untouched).
        internal static float BossCycleS(float idleStart,
            float idleEnd, float animFps)
        {
            if (idleEnd <= idleStart || animFps <= 0f)
                return 0f;
            return (idleEnd - idleStart) / animFps;
        }
        // Melee delivered range = D3 melee dist
        // (50 x0.2 = 10 m centre), no +4 m pad: Jason
        // took melee hits at 13.9 m centre, ~6 m off
        // the hull surface. Ranged abstraction needs
        // line of sight and a sane cap: hits landed
        // at 89.3 m through the room, source unknown.
        internal static bool BossMeleeHitAllowed(
            float distM)
        {
            return distM <= BossMeleeRangeM();
        }
        internal static float BossRangedMaxM()
        { return 50f; }
        internal static bool BossRangedAllowed(
            float distM, bool losClear)
        {
            return losClear && distM > BossMeleeRangeM()
                && distM <= BossRangedMaxM();
        }
        // Dec 30 boss health bar (Jason: boss progress
        // visible, general boss class). Pure decisions:
        // visible only in intro (1) / combat (2) /
        // revive death-charge (3) with shields > 0;
        // idle (0, never woken), death anim (4, fake or
        // final) and dead hide it. Revive phase max is
        // the revived pool (BossReviveShields, 20), so
        // the bar resets 20/20 instead of showing a
        // stale sliver of the initial 6000. DeathStage
        // >0 outside revive phase is corpse, hidden.
        internal static bool BossBarVisible(int mode,
            int deathStage, float shields)
        {
            if (shields <= 0f)
                return false;
            if (mode == 3)
                return true;
            if (deathStage > 0)
                return false;
            return mode == 1 || mode == 2;
        }

        internal static float BossBarMax(int mode,
            float initial)
        {
            if (initial <= 0f)
                return 0f;
            return mode == 3
                ? BossReviveShields(initial)
                : initial;
        }

        internal static float BossBarFrac(int mode,
            float shields, float initial)
        {
            float max = BossBarMax(mode, initial);
            if (max <= 0f || shields <= 0f)
                return 0f;
            float f = shields / max;
            return f > 1f ? 1f : f;
        }

        private static string s_bossBarLogKey;

        // Live boss-bar snapshot for D3Hud.DrawBossBar.
        // Boss-class = anim-guard building entity (the
        // same class the wake/combat/revive machinery
        // drives); shields truth is the ScriptState
        // store, initial pool from the sidecar record.
        // First visible boss wins (levels ship one).
        // Fail-open: any error hides the bar.
        internal static bool BossBarSnapshot(
            out string label, out float cur,
            out float max, out float frac)
        {
            label = null;
            cur = 0f;
            max = 0f;
            frac = 0f;
            try
            {
                ScriptStateCore.Store store =
                    ScriptState.StoreExternal();
                foreach (Entity e in s_entities)
                {
                    if (e == null || e.AnimGuards == null ||
                        e.AnimGuards.Length == 0 ||
                        e.Deleted)
                        continue;
                    float shields = e.InitialShields;
                    if (store != null)
                        store.Shields.TryGetValue(e.Name,
                            out shields);
                    if (!BossBarVisible(e.BossMode,
                            e.DeathStage, shields))
                        continue;
                    max = BossBarMax(e.BossMode,
                        e.InitialShields);
                    cur = Math.Min(Math.Max(0f, shields),
                        max);
                    frac = BossBarFrac(e.BossMode, shields,
                        e.InitialShields);
                    label = (e.Name ?? "Boss")
                        .ToUpperInvariant() +
                        (e.BossMode == 3 ? " - REVIVED" : "");
                    string key = label + "|" +
                        (int)(frac * 20f) + "|" + (int)max;
                    if (key != s_bossBarLogKey)
                    {
                        s_bossBarLogKey = key;
                        Debug.Log(kTag + " boss bar " +
                            label + " " + cur + "/" + max +
                            " mode=" + e.BossMode +
                            " stage=" + e.DeathStage);
                    }
                    return true;
                }
                if (s_bossBarLogKey != null)
                {
                    s_bossBarLogKey = null;
                    Debug.Log(kTag +
                        " boss bar hidden (no live boss)");
                }
                return false;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " boss bar snapshot " +
                    "failed (hidden): " + ex.Message);
                return false;
            }
        }

        // Delivered-damage multiplier stock applies
        // inside Destroyable.ApplyDamage, read live
        // from the engine table (never a copied
        // constant that can drift).
        internal static float StockDestroyableScaleNow()
        {
            try
            {
                float[] table = GameplayManager
                    .dl_destroyable_hp_scale;
                int idx = (int)GameplayManager
                    .DifficultyLevel;
                if (table != null && idx >= 0 &&
                    idx < table.Length &&
                    table[idx] > 0f)
                    return table[idx];
            }
            catch (Exception) { }
            return D3Difficulty.StockDestroyableScale(
                D3Difficulty.CurrentDifficulty());
        }

        internal static bool IsAnimGuardDestroyable(
            Destroyable d)
        {
            Entity e = ByDestroyable(d);
            return e != null && e.AnimGuards != null &&
                   e.AnimGuards.Length > 0;
        }
        internal static string NameForDestroyable(
            Destroyable d)
        {
            Entity e = ByDestroyable(d);
            return e == null ? null : e.Name;
        }

        // Visual pose loop for a living anim-guard
        // boss (wake / combat / revive): play the
        // model's class-0 cycle on the graft. Without
        // it the pose froze at the last death-anim
        // frame (210, arms up) while the body charged
        // -- half of Jason's "fluttering" read. Dallas
        // AnimFrame/guards are a separate clock.
        private static void PlayBossCycle(Entity e)
        {
            try
            {
                float cycle = BossCycleS(e.IdleStart,
                    e.IdleEnd, e.AnimFps);
                if (cycle <= 0f || e.Go == null)
                    return;
                D3Sidecar.SidecarData data =
                    D3Sidecar.Get();
                D3Sidecar.KeyframeRecord rec = data == null
                    ? null : KeyframePlayer.RecordForGname(
                        data, e.Gname);
                if (rec != null)
                    KeyframePlayer.PlayOnGraft(rec,
                        e.Go.transform, e.IdleStart,
                        e.IdleEnd, cycle, true);
            }
            catch (Exception) { }
        }

        // Cinematic wake (AIN_MOVIE_START): anim-guard
        // building leaves idle hold, glow on, intro
        // timer runs; rise at door-wait, combat at
        // movie end. Non-boss targets ignored.
        internal static void OnCinematicStart(
            string name, float durS)
        {
            try
            {
                Entity e = ByName(name);
                if (e == null || e.AnimGuards == null ||
                    e.AnimGuards.Length == 0 ||
                    e.BossMode != 0 || e.DeathStage > 0 ||
                    e.AnimTarget >= 0f)
                    return;
                e.BossMode = 1;
                e.BossTimer = 0f;
                D3BossWaveE.OnBossWake(e);
                e.BossDur = durS > 0f ? durS : 14f;
                e.Rose = false;
                SetAnimState(name, true);
                PlayBossCycle(e);
                // Reveal orientation proof in log: placed
                // forward vs player (D3 intro keeps placed
                // orient; AIGame HM_INTRO_CUTSCENE sets no
                // orient). dot ~+1 = facing the player.
                Vector3 fwd = e.Go != null
                    ? e.Go.transform.forward : Vector3.zero;
                PlayerShip wakeShip =
                    GameManager.m_player_ship;
                Vector3 toPlayer = wakeShip != null &&
                    e.Go != null
                    ? wakeShip.transform.position -
                        e.Go.transform.position
                    : Vector3.zero;
                toPlayer.y = 0f;
                Vector3 flatFwd = new Vector3(
                    fwd.x, 0f, fwd.z);
                float facingDot =
                    flatFwd.sqrMagnitude > 0.01f &&
                    toPlayer.sqrMagnitude > 0.01f
                    ? Vector3.Dot(flatFwd.normalized,
                        toPlayer.normalized) : 0f;
                Debug.Log(kTag + " " + name +
                    " WAKE intro cutscene dur=" +
                    e.BossDur + "s frame=" + e.AnimFrame +
                    " glow ON (AIN_MOVIE_START) fwd=" +
                    fwd + " facingPlayerDot=" +
                    facingDot.ToString("F2") + ".");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " cinematic wake " +
                    "failed (fail open): " + ex.Message);
            }
        }

        // Pure (verifier): gravity fall step. D3 gravity
        // constant is not carried in the sidecar; 9.8 m/s^2
        // named earmark, stop is Dallas movement-type/timer.
        internal static float GravityStep(
            float velY, float dt)
        {
            return velY - 9.8f * dt;
        }

        // Pure (verifier) Dec 30 boss-orient decisions.
        // D3 ABOUT_TO_FAKE_DEATH / ABOUT_TO_DIE travel to
        // a landed death pos before the death anim plays
        // (AIGame.cpp DetermineDeathPos + HF_LANDED); our
        // corpse played the anim where it was killed, in
        // the air (Jason Dec 30 flight, second death).
        // Death mode (4) therefore falls under gravity
        // until the floor stop; living modes never do.
        internal static bool BossDeathFallAllowed(
            int bossMode, int deathStage, bool grounded)
        {
            return bossMode == 4 && deathStage > 0 &&
                !grounded;
        }
        // Rest height above the floor hit: collider
        // bottom (pos.y - size.y/4) on the floor.
        internal static float BossRestOffsetY(float sizeY)
        {
            return Math.Max(0.25f, sizeY) * 0.25f;
        }
        // Floorless safety: stop falling (hover, loud
        // log) rather than drop out of the level if no
        // floor ray ever hits (pit/lava death).
        internal static bool BossFallCapped(float fallenM)
        {
            return fallenM >= 40f;
        }
        // Silent rail gid: attach-locomotion drive must
        // not broadcast a Dallas goal-complete.
        internal const int kSilentDriveGid = -1000;
        internal static bool DriveCompletionSilent(int gid)
        {
            return gid == kSilentDriveGid;
        }

        private static readonly List<Entity> s_entities =
            new List<Entity>();
        private static GameObject s_driver;

        internal static List<Entity> Entities
        {
            get { return s_entities; }
        }

        internal static Entity ByName(string name)
        {
            if (name == null) return null;
            foreach (Entity e in s_entities)
                if (e.Name == name) return e;
            return null;
        }

        internal static Entity ByDestroyable(Destroyable d)
        {
            if (d == null) return null;
            foreach (Entity e in s_entities)
                if (e.Destroyable == d) return e;
            return null;
        }

        // Parse building_objects[] from the bound sidecar root.
        // Fail-open per record; absent section = no entities
        // (older sidecars, bad control).
        internal static List<Entity> ParseRecords()
        {
            var outList = new List<Entity>();
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null || data.Root == null)
                    return outList;
                JArray arr = data.Root["building_objects"]
                    as JArray;
                if (arr == null) return outList;
                foreach (JToken tok in arr)
                {
                    JObject rec = tok as JObject;
                    if (rec == null) continue;
                    bool active = rec["consumer_active"] != null &&
                        rec["consumer_active"].Type ==
                            JTokenType.Boolean &&
                        rec["consumer_active"].Value<bool>();
                    if (!active) continue;
                    // Dec 26 fixall slice B: owner-attributed
                    // buildings (LT poc composite / subway
                    // vehicles) already render elsewhere; a
                    // graft here would double them.
                    string owner = (string)rec["consumer_owner"];
                    if (!string.IsNullOrEmpty(owner) &&
                        owner != "building_graft")
                        continue;
                    string name = (string)rec["name"];
                    string model = (string)rec["model"];
                    float hp = rec["initial_shields"] != null
                        ? rec["initial_shields"].Value<float>()
                        : 0f;
                    JArray pos = rec["pos"] as JArray;
                    if (string.IsNullOrEmpty(name) ||
                        string.IsNullOrEmpty(model) || hp <= 0f ||
                        pos == null || pos.Count != 3)
                    {
                        Debug.Log(kTag + " building_object " +
                            name + " consumer_active but " +
                            "name/model/hp/pos unresolved; " +
                            "skipped fail-open.");
                        continue;
                    }
                    var e = new Entity
                    {
                        Name = name,
                        Gname = (string)rec["gname"],
                        Model = model,
                        InitialShields = hp,
                        Pos = new Vector3(
                            pos[0].Value<float>(),
                            pos[1].Value<float>(),
                            pos[2].Value<float>()),
                        LastHp = hp,
                        Movement = rec["movement"] != null &&
                            rec["movement"].Type ==
                                JTokenType.Boolean &&
                            rec["movement"].Value<bool>(),
                    };
                    JArray guards =
                        rec["anim_frame_guards"] as JArray;
                    if (guards != null)
                    {
                        e.AnimGuards = new float[guards.Count];
                        for (int gi = 0; gi < guards.Count; gi++)
                            e.AnimGuards[gi] =
                                guards[gi].Value<float>();
                    }
                    outList.Add(e);
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " parse failed (fail open): " +
                    ex.Message);
            }
            // Destroyable graft clutter (slice C platform
            // clutches): same entity builder, damage roots
            // observe the Destroyable by position.
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                JArray carr = data != null && data.Root != null
                    ? data.Root["clutter"] as JArray : null;
                if (carr != null)
                    foreach (JToken tok in carr)
                    {
                        JObject rec = tok as JObject;
                        if (rec == null) continue;
                        if ((string)rec["consumer_owner"] !=
                                "building_graft")
                            continue;
                        bool active =
                            rec["consumer_active"] != null &&
                            rec["consumer_active"].Type ==
                                JTokenType.Boolean &&
                            rec["consumer_active"].Value<bool>();
                        string name = (string)rec["name"];
                        string model =
                            (string)rec["graft_model"];
                        JArray pos = rec["pos"] as JArray;
                        float hp = rec["hp"] != null
                            ? rec["hp"].Value<float>() : 0f;
                        if (!active || name == null ||
                            model == null || pos == null ||
                            pos.Count != 3 || hp <= 0f)
                            continue;
                        outList.Add(new Entity
                        {
                            Name = name,
                            Gname = (string)rec["gname"],
                            Model = model,
                            InitialShields = hp,
                            Pos = new Vector3(
                                pos[0].Value<float>(),
                                pos[1].Value<float>(),
                                pos[2].Value<float>()),
                            LastHp = hp,
                        });
                    }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " clutter parse failed " +
                    "(fail open): " + ex.Message);
            }
            return outList;
        }

        // Rotation: converter 3x3 rows are right/up/forward
        // ALREADY in Overload space (same convention the
        // door-graft mirrors and vehicle templates consume
        // directly). Dec 30 boss-orient flight: negating
        // the forward row flipped the L6 boss 180 degrees
        // -- door opened on its back, combat LookRotation
        // then turned it to the player. Sidecar proof:
        // boss forward row points at the boss door; the
        // negated row points away. Identity when absent/
        // malformed.
        // Pure (verifier): forward row of the converter
        // 3x3, as-is. Dec 30 boss-orient: this row was
        // negated, flipping every building_graft entity
        // 180 degrees (L6 boss revealed back-to-player).
        internal static Vector3 ForwardFromMatrixRows(
            float[] rot)
        {
            if (rot == null || rot.Length < 9)
                return Vector3.zero;
            return new Vector3(rot[6], rot[7], rot[8]);
        }
        internal static Quaternion RotationFromMatrix(
            JArray rot)
        {
            try
            {
                if (rot != null && rot.Count == 16)
                {
                    // Clutter 4x4: rows at 0/4/8.
                    var nine = new JArray();
                    foreach (int i in new[]
                        { 0, 1, 2, 4, 5, 6, 8, 9, 10 })
                        nine.Add(rot[i].DeepClone());
                    rot = nine;
                }
                if (rot == null || rot.Count != 9)
                    return Quaternion.identity;
                var right = new Vector3(
                    rot[0].Value<float>(), rot[1].Value<float>(),
                    rot[2].Value<float>());
                var up = new Vector3(
                    rot[3].Value<float>(), rot[4].Value<float>(),
                    rot[5].Value<float>());
                float[] rows = new float[9];
                for (int ri = 0; ri < 9; ri++)
                    rows[ri] = rot[ri].Value<float>();
                var fwd = ForwardFromMatrixRows(rows);
                if (fwd.sqrMagnitude < 0.5f ||
                    up.sqrMagnitude < 0.5f)
                    return Quaternion.identity;
                return Quaternion.LookRotation(
                    fwd.normalized, up.normalized);
            }
            catch (Exception)
            {
                return Quaternion.identity;
            }
        }

        private static bool recDamageable(
            D3Sidecar.SidecarData data, string name)
        {
            try
            {
                JArray arr = data != null && data.Root != null
                    ? data.Root["building_objects"] as JArray
                    : null;
                if (arr == null) return true;
                foreach (JToken tok in arr)
                {
                    JObject rec = tok as JObject;
                    if (rec == null ||
                        (string)rec["name"] != name)
                        continue;
                    JToken d = rec["damageable"];
                    return d == null ||
                        d.Type != JTokenType.Boolean ||
                        d.Value<bool>();
                }
            }
            catch (Exception) { }
            return true;
        }

        // Build entities. Called by ScriptState.StartLevel
        // BEFORE level_start roots fire (display init /
        // timer_show / ai_team observe seeded shields), and
        // re-called after v2 restore to mirror restored hp.
        internal static void StartLevel(
            ScriptStateCore.Store store, bool v2Restore)
        {
            foreach (Entity e in s_entities)
                if (e.Go != null)
                    UnityEngine.Object.Destroy(e.Go);
            s_entities.Clear();
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            List<Entity> records = ParseRecords();
            if (records.Count == 0)
            {
                Debug.Log(kTag + " no consumer_active " +
                    "building_objects; reactor consumer OFF.");
                return;
            }
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            JArray arr = data != null && data.Root != null
                ? data.Root["building_objects"] as JArray
                : null;
            // Clutter graft records share rotation/dims shape.
            if (data != null && data.Root != null &&
                data.Root["clutter"] is JArray carr)
            {
                var combined = new JArray();
                if (arr != null)
                    foreach (JToken tok in arr)
                        combined.Add(tok.DeepClone());
                foreach (JToken tok in carr)
                    combined.Add(tok.DeepClone());
                arr = combined;
            }
            foreach (Entity e in records)
            {
                try
                {
                    GameObject go = D3Graft.Build(e.Model,
                        "D3Building_" + e.Name);
                    if (go == null)
                    {
                        Debug.Log(kTag + " " + e.Name +
                            " graft model " + e.Model +
                            " unavailable; entity skipped " +
                            "(named earmark, no placeholder).");
                        continue;
                    }
                    go.transform.position = e.Pos;
                    // rotation from its own record
                    JArray rotArr = arr;
                    if (rotArr != null)
                        foreach (JToken tok in rotArr)
                        {
                            JObject rec = tok as JObject;
                            if (rec != null &&
                                (string)rec["name"] == e.Name)
                            {
                                go.transform.rotation =
                                    RotationFromMatrix(
                                        rec["rotation"] as JArray);
                                break;
                            }
                        }
                    float shields = e.InitialShields;
                    if (store != null)
                    {
                        float saved;
                        if (v2Restore &&
                            store.Shields.TryGetValue(e.Name,
                                out saved))
                            shields = saved;
                        else if (!store.Shields.ContainsKey(
                                     e.Name))
                            store.Shields[e.Name] =
                                e.InitialShields;
                        else
                            shields = store.Shields[e.Name];
                    }
                    // Collider from graft dims when carried,
                    // else generic size; box centred on pos.
                    Vector3 size = new Vector3(12f, 16f, 12f);
                    if (arr != null)
                        foreach (JToken tok in arr)
                        {
                            JObject rec = tok as JObject;
                            if (rec == null ||
                                (string)rec["name"] != e.Name)
                                continue;
                            JArray dims = rec["dims_m"] as JArray;
                            if (dims != null && dims.Count == 3)
                                size = new Vector3(
                                    Math.Max(2f,
                                        dims[0].Value<float>()),
                                    Math.Max(2f,
                                        dims[1].Value<float>()),
                                    Math.Max(2f,
                                        dims[2].Value<float>()));
                            break;
                        }
                    // Dec 27 L6 comb (Jason flight): graft
                    // root defaulted to layer 0 (Default),
                    // which collides only with empty layers
                    // 3/6/7 in the stock matrix -- shots
                    // passed through the platform clutches
                    // and the ship flew through the slab.
                    // Stock destroyable-prop pattern
                    // (LightningChain collectors, barrels):
                    // root layer 18 (Destroyable: collides
                    // ship 9 + projectiles 12/22) plus a
                    // kinematic Rigidbody on the same
                    // GameObject as collider+Destroyable
                    // (explosion-chain gate). General for
                    // every building_graft entity.
                    go.layer = 18;
                    Rigidbody rb =
                        go.AddComponent<Rigidbody>();
                    rb.isKinematic = true;
                    rb.useGravity = false;
                    e.Size = size;
                    BoxCollider col =
                        go.AddComponent<BoxCollider>();
                    col.size = size;
                    col.center = new Vector3(0f, size.y * 0.25f,
                        0f);
                    Destroyable dest =
                        go.AddComponent<Destroyable>();
                    dest.m_explode_type =
                        Destroyable.ExplodeType.NONE;
                    dest.m_hp_starting = e.InitialShields;
                    dest.m_hp = BossStockHp(shields,
                        e.AnimGuards != null &&
                        e.AnimGuards.Length > 0);
                    // Dec 26 fixall slice B: unaddressed
                    // scenery buildings (rockpile, commtower,
                    // lava planes) are solid + invulnerable;
                    // only Dallas/goal-addressed buildings
                    // (damageable=true, absent = legacy true)
                    // take weapon damage.
                    bool damageable =
                        recDamageable(data, e.Name);
                    e.Damageable = damageable;
                    dest.m_invulnerable = !damageable ||
                        ScriptStateCore.DamageBlocked(store,
                            e.Name, ScriptState.NowExternal());
                    dest.m_alive = shields > 0f ||
                        (e.AnimGuards != null &&
                         e.AnimGuards.Length > 0);
                    dest.m_special_index = -1;
                    e.Go = go;
                    e.Destroyable = dest;
                    BuildGlow(e, go, size);
                    e.LastHp = dest.m_hp;
                    s_entities.Add(e);
                    InitAnimClock(e, store);
                    ApplyDestroyedVisual(e, shields);
                    Debug.Log(kTag + " building entity " +
                        e.Name + " (" + e.Gname + ") model=" +
                        e.Model + " shields=" + shields + "/" +
                        e.InitialShields + " pos=" + e.Pos +
                        " size=" + size + " layer=" +
                        go.layer + ".");
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " build " + e.Name +
                        " failed (fail open): " + ex.Message);
                }
            }
            if (s_entities.Count > 0)
            {
                s_driver = new GameObject("D3ReactorsDriver");
                s_driver.AddComponent<D3ReactorsDriver>();
            }
            D3BossWaveE.OnLevelStart();
        }

        // Lit state (Dec 25 2026): graft materials clear
        // emission (SwitchGraft.MaterialFor), so the real
        // D3 blue-flare $facing rectangles rendered dark
        // and no light existed -- reactors "not on".
        // Clone flare/glow/matcen-textured materials per
        // entity, drive emission from the same texture,
        // add a point light coloured by texture name
        // (blue flare -> blue). On/off follows Dallas
        // play_anim (SetAnimState); pulse is presentation
        // earmark, flight judges intensity.
        private static void BuildGlow(Entity e, GameObject go,
            Vector3 size)
        {
            try
            {
                Color col = Color.white;
                bool any = false;
                foreach (MeshRenderer mr in
                         go.GetComponentsInChildren
                             <MeshRenderer>(true))
                {
                    Material[] mats = mr.sharedMaterials;
                    bool changed = false;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        Material m = mats[i];
                        if (m == null || m.mainTexture == null)
                            continue;
                        string tn = (m.name + " " +
                            m.mainTexture.name)
                            .ToLowerInvariant();
                        if (!tn.Contains("flare") &&
                            !tn.Contains("glow") &&
                            !tn.Contains("matcen"))
                            continue;
                        Material clone = new Material(m);
                        clone.name = m.name + "_lit_" + e.Name;
                        if (clone.HasProperty("_EmissionMap"))
                            clone.SetTexture("_EmissionMap",
                                m.mainTexture);
                        if (clone.HasProperty("_EmissionColor"))
                            clone.SetColor("_EmissionColor",
                                Color.black);
                        clone.EnableKeyword("_EMISSION");
                        mats[i] = clone;
                        e.GlowMats.Add(clone);
                        changed = true;
                        any = true;
                        if (tn.Contains("blue"))
                            col = new Color(0.35f, 0.6f, 1f);
                        else if (tn.Contains("red"))
                            col = new Color(1f, 0.35f, 0.25f);
                        else if (tn.Contains("green"))
                            col = new Color(0.35f, 1f, 0.5f);
                    }
                    if (changed)
                        mr.sharedMaterials = mats;
                }
                if (!any)
                    return;
                var lightGo = new GameObject("D3BuildingGlow");
                lightGo.transform.SetParent(go.transform, false);
                lightGo.transform.localPosition =
                    new Vector3(0f, size.y * 0.25f, 0f);
                Light li = lightGo.AddComponent<Light>();
                li.type = LightType.Point;
                li.color = col;
                li.range = Math.Max(size.x, size.z) * 2.2f;
                li.intensity = 0f;
                li.enabled = false;
                e.Glow = li;
                Debug.Log(kTag + " " + e.Name + " glow built: " +
                    e.GlowMats.Count + " emission material(s), " +
                    "light range=" + li.range + " (off until " +
                    "Dallas play_anim).");
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " glow build " + e.Name +
                    " failed (fail open): " + ex.Message);
            }
        }

        // Pure (verifier) Dec 26 S1: a destroyed
        // building/reactor (shields<=0) is neither
        // solid nor visible. Before: load rebuilt mesh
        // + solid BoxCollider with m_alive=false only
        // -- a solid invisible-HP reactor.
        internal static bool ReactorSolid(float shields)
        {
            return shields > 0f;
        }
        private static void ApplyDestroyedVisual(
            Entity e, float shields)
        {
            bool solid = ReactorSolid(shields);
            if (e.Go == null) return;
            // Anim-guard boss: death anim + corpse stay
            // visible; Dallas guards drive the sequence.
            if (e.AnimGuards != null &&
                e.AnimGuards.Length > 0)
                return;
            if (!solid && !e.DestroyedVisualApplied)
            {
                e.DestroyedVisualApplied = true;
                // Clutches/buildings vanished with no FX
                // (Dec 27 flight2): one Overload burst
                // at bounds centre + explode clip, once
                // (this transition). Anim-guard bosses
                // returned above, corpse stands.
                try
                {
                    Bounds bb = new Bounds(
                        e.Go.transform.position,
                        Vector3.one);
                    bool have = false;
                    foreach (Renderer r in e.Go
                                 .GetComponentsInChildren
                                     <Renderer>(true))
                    {
                        if (!have)
                        { bb = r.bounds; have = true; }
                        else bb.Encapsulate(r.bounds);
                    }
                    float maxDim = Math.Max(bb.size.x,
                        Math.Max(bb.size.y, bb.size.z));
                    D3BotDeath.SpawnOverloadBurst(
                        bb.center, Quaternion.identity,
                        D3BotDeath.BuildingVisualDiaM(
                            maxDim), e.Name);
                    D3DeathExplosion.PlayExplodeClipAt(
                        bb.center, e.Name);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " " + e.Name
                        + " destroyed burst failed: "
                        + ex.Message);
                }
                foreach (Renderer r in e.Go
                             .GetComponentsInChildren
                                 <Renderer>(true))
                {
                    r.enabled = false;
                    EntityDistanceGate.NotifyRendererBase(
                        r, false);
                }
                foreach (Collider c in e.Go
                             .GetComponentsInChildren
                                 <Collider>(true))
                    c.enabled = false;
                if (e.Glow != null)
                    e.Glow.enabled = false;
                e.AnimOn = false;
                Debug.Log(kTag + " " + e.Name +
                    " destroyed (shields=" + shields +
                    "): renderers+colliders OFF " +
                    "(non-solid, invisible).");
            }
            else if (solid && e.DestroyedVisualApplied)
            {
                // Shields restored above zero (script
                // revive): bring it back.
                e.DestroyedVisualApplied = false;
                foreach (Renderer r in e.Go
                             .GetComponentsInChildren<Renderer>(
                                 true))
                {
                    r.enabled = true;
                    EntityDistanceGate.NotifyRendererBase(
                        r, true);
                }
                foreach (Collider c in e.Go
                             .GetComponentsInChildren
                                 <Collider>(true))
                    c.enabled = true;
                Debug.Log(kTag + " " + e.Name +
                    " shields back above zero: " +
                    "renderers+colliders ON.");
            }
        }

        internal static void SetAnimState(string name, bool on)
        {
            Entity e = ByName(name);
            if (e == null)
                return;
            if (e.AnimOn != on)
                Debug.Log(kTag + " " + name + " anim/lit " +
                    (on ? "ON (Dallas play_anim loop)"
                        : "OFF (Dallas play_anim stop)"));
            e.AnimOn = on;
        }

        internal static void TickVisuals()
        {
            foreach (Entity e in s_entities)
            {
                bool alive = e.Destroyable != null &&
                    e.Destroyable.m_alive;
                bool on = e.AnimOn &&
                    (alive || e.BossMode != 0);
                float pulse = on
                    ? 0.85f + 0.3f * Mathf.Sin(
                        Time.time * 2.4f +
                        e.Pos.x * 0.01f)
                    : 0f;
                if (e.Glow != null)
                {
                    e.Glow.enabled = on;
                    e.Glow.intensity = 1.6f * pulse;
                }
                foreach (Material m in e.GlowMats)
                    if (m != null &&
                        m.HasProperty("_EmissionColor"))
                        m.SetColor("_EmissionColor",
                            Color.white * (1.4f * pulse));
            }
        }

        // Mirror store shields -> Destroyable hp/invulnerable.
        // Hp drops caused by stock damage are read back by
        // ScriptState before this runs (Tick order), so this
        // never resurrects damage the player just dealt.
        internal static void SyncFromStore(
            ScriptStateCore.Store store, float now)
        {
            if (store == null) return;
            foreach (Entity e in s_entities)
            {
                if (e.Destroyable == null) continue;
                float shields;
                if (!store.Shields.TryGetValue(e.Name,
                        out shields))
                    shields = e.InitialShields;
                bool hasGuards = e.AnimGuards != null &&
                    e.AnimGuards.Length > 0;
                e.Destroyable.m_hp =
                    BossStockHp(shields, hasGuards);
                e.Destroyable.m_invulnerable =
                    !e.Damageable || e.AnimTarget >= 0f ||
                    (hasGuards && shields <= 0f) ||
                    e.Hidden || e.Deleted ||
                    ScriptStateCore.DamageBlocked(store, e.Name,
                        now);
                e.Destroyable.m_alive = shields > 0f ||
                    hasGuards;
                e.LastHp = e.Destroyable.m_hp;
                ApplyDestroyedVisual(e, shields);
            }
        }

        internal static string ReactorHudText(
            ScriptStateCore.Store store)
        {
            if (store == null || !store.ReactorDisplayInit ||
                s_entities.Count == 0)
                return null;
            string label = store.ReactorDisplayLabel;
            if (string.IsNullOrEmpty(label))
                label = "Reactors:";
            string text = label;
            for (int i = 0; i < s_entities.Count; i++)
            {
                Entity e = s_entities[i];
                float shields;
                if (!store.Shields.TryGetValue(e.Name,
                        out shields))
                    shields = e.InitialShields;
                text += "\n " + (i + 1) + ": " +
                    ScriptStateCore.ReactorPercent(shields,
                        e.InitialShields) + "%";
            }
            return text;
        }

        // ---- Dec 26 slice C locomotion / anim clock ----
        private static void InitAnimClock(
            Entity e, ScriptStateCore.Store store)
        {
            if (e.AnimGuards == null ||
                e.AnimGuards.Length == 0)
                return;
            // Start frame + rate from the keyframe record's
            // class-0 anim (boss 126->167 over 7 s); Dallas
            // guards (210/350) lie on the same track (max
            // track frame 420 in the .oof).
            try
            {
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                D3Sidecar.KeyframeRecord rec = data == null
                    ? null : KeyframePlayer.RecordForGname(
                        data, e.Gname);
                if (rec != null)
                    foreach (D3Sidecar.KeyframeAnimRecord an
                             in rec.Anims)
                        if (an.Class == 0 && an.End > an.Start
                            && an.CycleS > 0f)
                        {
                            e.AnimFrame = an.Start;
                            e.IdleStart = an.Start;
                            e.IdleEnd = an.End;
                            e.AnimFps = (an.End - an.Start)
                                / an.CycleS;
                            break;
                        }
            }
            catch (Exception) { }
            if (store != null)
                store.AnimFrames[
                    ScriptStateCore.PosKey(e.Pos)] =
                    e.AnimFrame;
            Debug.Log(kTag + " " + e.Name + " anim clock " +
                "frame=" + e.AnimFrame + " fps=" + e.AnimFps +
                " guards=" + string.Join(",",
                    Array.ConvertAll(e.AnimGuards,
                        g => g.ToString())) + ".");
        }

        internal static bool FollowPath(
            string name, string pathName, int gid)
        {
            Entity e = ByName(name);
            if (e == null || e.Go == null || e.Deleted)
                return false;
            Vector3[] nodes = D3Vehicles.PathNodes(pathName);
            if (nodes == null || nodes.Length == 0)
            {
                Debug.Log(kTag + " follow_path " + name +
                    " path " + pathName +
                    " not emitted; recorded.");
                return true;
            }
            e.PathNodes = nodes;
            e.PathRots = D3Vehicles.PathRotations(pathName);
            e.PathIndex = 0;
            e.PathGid = gid;
            e.Following = true;
            e.GravityOn = false;
            Debug.Log(kTag + " follow_path " + name + " -> " +
                pathName + " (" + nodes.Length +
                " nodes, speed " + e.PathSpeed + " m/s).");
            return true;
        }

        // Dec 30 boss-orient attach locomotion: drive a
        // scripted-actor rail entity to a single point
        // (ai_pick_up_object / land). Before this,
        // DriveActorTo did nothing for rail actors --
        // the tug stopped at its last path node 13.6 m
        // above the Phoenix, the attach job waited, and
        // the escape path left without it (Jason flight
        // log: pickup queued, never parented). Silent
        // completion: no Dallas goal-complete broadcast.
        internal static bool DriveToTransform(
            Transform actor, Vector3 dest, string label)
        {
            Entity e = null;
            foreach (Entity x in s_entities)
                if (x.Go != null &&
                    x.Go.transform == actor)
                    e = x;
            if (e == null || e.Deleted)
                return false;
            e.PathNodes = new Vector3[] { dest };
            e.PathIndex = 0;
            e.PathGid = kSilentDriveGid;
            e.Following = true;
            e.GravityOn = false;
            Debug.Log(kTag + " drive_to " + e.Name +
                " -> " + dest + " (" + label +
                ", speed " + e.PathSpeed + " m/s).");
            return true;
        }
        internal static bool IsRailActor(Transform actor)
        {
            if (actor == null) return false;
            foreach (Entity x in s_entities)
                if (x.Go != null &&
                    x.Go.transform == actor)
                    return true;
            return false;
        }
        internal static bool RailIdle(Transform actor)
        {
            if (actor == null) return false;
            foreach (Entity x in s_entities)
                if (x.Go != null &&
                    x.Go.transform == actor)
                    return !x.Following;
            return false;
        }

        internal static bool SetPathSpeed(
            string name, float speedMS)
        {
            Entity e = ByName(name);
            if (e == null || speedMS <= 0f)
                return false;
            e.PathSpeed = speedMS;
            return true;
        }

        internal static bool SetGravity(
            string name, bool on)
        {
            Entity e = ByName(name);
            if (e == null || e.Go == null)
                return false;
            e.GravityOn = on;
            if (on) { e.Following = false; e.Grounded = false; e.HasSmooth = false; }
            else e.VelY = 0f;
            Debug.Log(kTag + " gravity " + name + "=" + on +
                " at " + e.Go.transform.position + ".");
            return true;
        }

        internal static bool SetMovementType(
            string name, float type)
        {
            Entity e = ByName(name);
            if (e == null)
                return false;
            // D3 movement type 0 = none: stop rail + fall.
            // Other types recorded (named earmark).
            if (type == 0f)
            {
                e.Following = false;
                e.GravityOn = false;
                e.VelY = 0f;
                e.HasSmooth = false;
            }
            Debug.Log(kTag + " movement_type " + name + "=" +
                type + (type == 0f ? " (stopped)"
                        : " (recorded, earmark)") + ".");
            return true;
        }

        internal static bool SetHidden(
            string name, bool hidden)
        {
            Entity e = ByName(name);
            if (e == null || e.Go == null)
                return false;
            e.Hidden = hidden;
            foreach (Renderer r in e.Go
                         .GetComponentsInChildren<Renderer>(
                             true))
            {
                r.enabled = !hidden;
                EntityDistanceGate.NotifyRendererBase(
                    r, !hidden);
            }
            foreach (Collider c in e.Go
                         .GetComponentsInChildren<Collider>(
                             true))
                c.enabled = !hidden;
            Debug.Log(kTag + " " + name + " hidden=" +
                hidden + ".");
            return true;
        }

        internal static bool DeleteEntity(string name)
        {
            Entity e = ByName(name);
            if (e == null || e.Go == null)
                return false;
            e.Deleted = true;
            e.Following = false;
            e.GravityOn = false;
            e.HasSmooth = false;
            e.HasSmoothRot = false;
            UnityEngine.Object.Destroy(e.Go);
            e.Go = null;
            e.Destroyable = null;
            Debug.Log(kTag + " deleted building " + name +
                " (Dallas aObjDelete).");
            return true;
        }

        // Ranged LOS: level/door layers only (own
        // Destroyable layer 18 excluded).
        private static bool BossLosClear(Vector3 from,
            Vector3 to)
        {
            Vector3 d = to - from;
            float dist = d.magnitude;
            if (dist < 0.01f)
                return true;
            return !Physics.Raycast(from, d / dist,
                dist, (1 << 14) | (1 << 17),
                QueryTriggerInteraction.Ignore);
        }

        internal static GameObject GoForName(string name)
        {
            Entity e = ByName(name);
            return e == null ? null : e.Go;
        }

        // Scripted vehicle actor (Dec 29 boss-end
        // class): Dallas ai_follow_path / cinematic
        // targets whose gname is omit-as-vehicle in
        // robot_mapping (Tugship L6, RescueShuttle
        // L2, Covertcargoship L9, Capturedship L11,
        // Datship L13, medical frigate L8, tanker
        // L10) had NO entity at all -- follow-path
        // recorded only, goal_uid chain never fired,
        // tug never grabbed the Phoenix. Spawn the
        // real D3 graft mesh as a locomotion entity
        // (FollowPath rail + goal-complete dispatch,
        // invulnerable, no stock combat). Idempotent.
        internal static bool EnsureScriptedActor(
            string name, string gname, Vector3 pos)
        {
            try
            {
                if (string.IsNullOrEmpty(name))
                    return false;
                Entity existing = ByName(name);
                if (existing != null &&
                    existing.Go != null)
                    return true;
                string model = gname == null ? null
                    : RobotBodyGraft.ModelForGname(gname);
                if (model == null)
                {
                    Debug.Log(kTag + " scripted actor " +
                        name + " (" + gname +
                        ") no graft model; named " +
                        "earmark, chain recorded only.");
                    return false;
                }
                GameObject go = D3Graft.Build(model,
                    "D3ScriptedActor_" + name);
                if (go == null)
                {
                    Debug.Log(kTag + " scripted actor " +
                        name + " model " + model +
                        " graft build failed.");
                    return false;
                }
                go.transform.position = pos;
                go.layer = 18;
                Rigidbody rb =
                    go.AddComponent<Rigidbody>();
                rb.isKinematic = true;
                rb.useGravity = false;
                var e = new Entity
                {
                    Name = name,
                    Gname = gname,
                    Model = model,
                    InitialShields = 1f,
                    Pos = pos,
                    LastHp = 1f,
                    Damageable = false,
                    Go = go,
                };
                D3EntityTag tag =
                    go.AddComponent<D3EntityTag>();
                tag.CustomName = name;
                tag.Gname = gname;
                tag.Role = "scripted_actor";
                e.PathSpeed =
                    D3BossWaveE.ActorSpeedMs(gname);
                s_entities.Add(e);
                if (s_driver == null)
                {
                    s_driver = new GameObject(
                        "D3ReactorsDriver");
                    s_driver.AddComponent<
                        D3ReactorsDriver>();
                }
                Debug.Log(kTag + " scripted actor " +
                    name + " (" + gname + ") spawned" +
                    " model=" + model + " at " + pos +
                    " (Dallas locomotion target).");
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " scripted actor " +
                    name + " failed (fail open): " +
                    ex.Message);
                return false;
            }
        }

        // Locomotion + death anim clock tick (ScriptState
        // driver, dt seconds). Path rail at PathSpeed
        // (Dallas ai_max_speed x0.20 when set, else 4 m/s
        // named earmark: elevator 30.5 m drop inside its
        // 10 s Dallas timer), gravity fall, anim-frame
        // advance to the next Dallas guard on death, hold,
        // revive (shields restored) when a further guard
        // exists -- fake death -- else final stand.
        internal static void TickLocomotion(
            ScriptStateCore.Store store, float dt)
        {
            if (store == null || dt <= 0f)
                return;
            foreach (Entity e in s_entities)
            {
                if (e.Go == null || e.Deleted)
                {
                    // Headless death clock (above): a
                    // destroyed/deleted anim-guard boss
                    // still owes Dallas its guard frames.
                    if (e.AnimGuards != null &&
                        e.AnimGuards.Length > 0 &&
                        !e.Deleted)
                        TickDeathClock(e, store, dt);
                    continue;
                }
                Vector3 pos = e.Go.transform.position;
                if (e.Following && e.PathNodes != null &&
                    e.PathIndex < e.PathNodes.Length)
                {
                    Vector3 target =
                        e.PathNodes[e.PathIndex];
                    Vector3 to = target - pos;
                    float dist = to.magnitude;
                    float step = e.PathSpeed * dt;
                    if (dist <= Math.Max(step, 0.25f))
                    {
                        e.Go.transform.position = target;
                        e.HasSmooth = false;
                        e.PathIndex++;
                        if (e.PathIndex >=
                                e.PathNodes.Length)
                        {
                            e.Following = false;
                            Debug.Log(kTag + " " + e.Name +
                                " path complete gid " +
                                e.PathGid + " at " +
                                target + ".");
                            if (!DriveCompletionSilent(
                                    e.PathGid))
                                ScriptState
                                    .OnGoalCompleteExternal(
                                        e.PathGid, e.Name,
                                        16);
                        }
                    }
                    else
                    {
                        // 10 Hz logic target; per-frame
                        // driver interpolates (tug descent
                        // must not step at 0.4 m/tick).
                        e.SmoothTarget =
                            pos + to / dist * step;
                        e.SmoothSpeed = SmoothSpeedFor(
                            e.PathSpeed);
                        e.HasSmooth = true;
                    }
                    pos = e.HasSmooth ? e.SmoothTarget
                        : e.Go.transform.position;
                    // Wave E tug/actor rotation: D3 path
                    // node fvec/uvec orientation, slerped
                    // toward the segment end node.
                    if (e.PathRots != null &&
                        e.PathIndex < e.PathRots.Length)
                    {
                        e.SmoothRot = e.PathRots[
                            Math.Min(e.PathIndex,
                                e.PathRots.Length - 1)];
                        e.HasSmoothRot = true;
                    }
                }
                if (e.GravityOn && !e.Grounded)
                {
                    e.VelY = GravityStep(e.VelY, dt);
                    float dy = e.VelY * dt;
                    // Floor stop (Dec 27 L6 comb): Dallas
                    // stops a falling building on the
                    // room floor (movement_type timer is
                    // seconds later); without a physical
                    // stop the slab fell through the floor
                    // for the whole timer window. Raycast
                    // down from the collider centre against
                    // Level(14)/Door(17) only -- own
                    // Destroyable layer 18 excluded, so the
                    // entity never lands on itself.
                    float half = Math.Max(0.25f,
                        e.Size.y * 0.25f);
                    RaycastHit hit;
                    float castDist = e.Size.y * 0.5f + Math.Abs(dy) +
                        0.05f;
                    if (dy < 0f && Physics.Raycast(
                            pos + Vector3.up * half,
                            Vector3.down, out hit, castDist,
                            (1 << 14) | (1 << 17),
                            QueryTriggerInteraction.Ignore)
                        && hit.distance <= e.Size.y * 0.5f +
                            Math.Abs(dy) + 0.05f)
                    {
                        // collider bottom = pos.y - size.y/4
                        // (centre offset +size.y/4, half
                        // height size.y/2); rest it on hit.
                        pos.y = hit.point.y +
                            e.Size.y * 0.25f;
                        e.VelY = 0f;
                        e.Grounded = true;
                        Debug.Log(kTag + " " + e.Name +
                            " gravity floor stop at y=" +
                            pos.y.ToString("0.0") +
                            " (hit " + hit.collider.name +
                            " layer " +
                            hit.collider.gameObject.layer +
                            ").");
                    }
                    else
                    {
                        pos.y += dy;
                    }
                    e.Go.transform.position = pos;
                }
                // Dec 30 boss-orient corpse gravity:
                // death-anim boss falls to the floor and
                // lays there (D3 landed death pos), instead
                // of playing the anim in mid-air where it
                // was killed. Same floor ray as the Dallas
                // gravity block above (Level/Door layers,
                // own Destroyable layer excluded).
                if (e.AnimGuards != null &&
                    e.AnimGuards.Length > 0 &&
                    BossDeathFallAllowed(e.BossMode,
                        e.DeathStage, e.Grounded))
                {
                    if (BossFallCapped(e.DeathFallenM))
                    {
                        e.Grounded = true;
                        e.VelY = 0f;
                        Debug.Log(kTag + " " + e.Name +
                            " death fall capped at " +
                            e.DeathFallenM.ToString("F1") +
                            "m, no floor hit; corpse " +
                            "holds (fail loud).");
                    }
                    else
                    {
                        e.VelY = GravityStep(e.VelY, dt);
                        float dy = e.VelY * dt;
                        float half = Math.Max(0.25f,
                            e.Size.y * 0.25f);
                        RaycastHit hit;
                        float castDist = e.Size.y * 0.5f +
                            Math.Abs(dy) + 0.05f;
                        if (dy < 0f && Physics.Raycast(
                                pos + Vector3.up * half,
                                Vector3.down, out hit,
                                castDist,
                                (1 << 14) | (1 << 17),
                                QueryTriggerInteraction
                                    .Ignore))
                        {
                            pos.y = hit.point.y +
                                BossRestOffsetY(e.Size.y);
                            e.VelY = 0f;
                            e.Grounded = true;
                            e.SmoothTarget = pos;
                            e.SmoothSpeed = Math.Max(
                                e.HasSmooth
                                    ? e.SmoothSpeed : 0f,
                                SmoothSpeedFor(4f));
                            e.HasSmooth = true;
                            Debug.Log(kTag + " " + e.Name +
                                " death fall floor stop " +
                                "at y=" +
                                pos.y.ToString("0.0") +
                                " fallen=" +
                                e.DeathFallenM
                                    .ToString("F1") +
                                "m (hit " +
                                hit.collider.name +
                                " layer " +
                                hit.collider.gameObject
                                    .layer + ").");
                        }
                        else
                        {
                            pos.y += dy;
                            e.DeathFallenM += Math.Abs(dy);
                            e.SmoothTarget = pos;
                            e.SmoothSpeed = Math.Max(
                                e.HasSmooth
                                    ? e.SmoothSpeed : 0f,
                                SmoothSpeedFor(
                                    Math.Abs(e.VelY)));
                            e.HasSmooth = true;
                        }
                    }
                }
                // Dec 29 2026 boss activation tick.
                if (e.AnimGuards != null &&
                    e.AnimGuards.Length > 0 &&
                    e.BossMode != 0 && e.AnimTarget < 0f)
                {
                    e.BossTimer += dt;
                    PlayerShip ship =
                        GameManager.m_player_ship;
                    Vector3 playerPos = ship != null
                        ? ship.transform.position : pos;
                    if (e.BossMode == 1) // intro
                    {
                        e.AnimFrame = BossWakeFrame(
                            e.AnimFrame, e.IdleEnd,
                            e.AnimFps, dt);
                        if (!e.Rose && e.BossTimer >=
                            Math.Min(BossDoorWaitS(),
                                     e.BossDur))
                        {
                            e.Rose = true;
                            e.BossVel = new Vector3(0f,
                                BossRiseVelMs(), 0f);
                            Debug.Log(kTag + " " + e.Name +
                                " RISE velY=" +
                                BossRiseVelMs() +
                                " m/s frame=" +
                                e.AnimFrame + ".");
                        }
                        if (e.BossTimer >= e.BossDur)
                        {
                            e.BossMode = 2;
                            e.BossTimer = 0f;
                            // No instant hit on combat
                            // entry (Dec 29: ranged hit
                            // the same tick at 46.6 m).
                            e.AttackTimer = 1.5f;
                            PlayBossCycle(e);
                            Debug.Log(kTag + " " + e.Name +
                                " COMBAT (movie end -> " +
                                "melee/ranged charge).");
                        }
                    }
                    // Rise/getup velocity decay.
                    if (e.BossVel.sqrMagnitude > 0.01f)
                    {
                        float velMag =
                            e.BossVel.magnitude;
                        pos += e.BossVel * dt;
                        e.BossVel *= Math.Max(0f,
                            1f - 1.2f * dt);
                        e.SmoothTarget = pos;
                        e.SmoothSpeed = Math.Max(
                            e.HasSmooth ? e.SmoothSpeed : 0f,
                            SmoothSpeedFor(velMag));
                        e.HasSmooth = true;
                    }
                    if (e.BossMode == 2 ||
                        e.BossMode == 3)
                    {
                        float shieldsNow;
                        if (!store.Shields.TryGetValue(
                                e.Name, out shieldsNow))
                            shieldsNow = e.InitialShields;
                        Vector3 to = playerPos - pos;
                        float dist = to.magnitude;
                        int cmode = BossCombatMode(dist,
                            shieldsNow, e.InitialShields);
                        // Charge the player (melee
                        // faster; death-charge fastest).
                        float speed = D3BossWaveE
                            .BossChargeSpeedMs(
                                e.BossMode, cmode);
                        D3BossWaveE.BossTick(e,
                            shieldsNow, dt);
                        if (dist > BossMeleeRangeM() * 0.7f)
                        {
                            Vector3 step = to / Math.Max(
                                0.01f, dist) * speed * dt;
                            pos += step;
                            e.SmoothTarget = pos;
                            e.SmoothSpeed = Math.Max(
                                e.HasSmooth
                                    ? e.SmoothSpeed : 0f,
                                SmoothSpeedFor(speed));
                            e.HasSmooth = true;
                        }
                        // Face player (levelled); frame
                        // driver rotates toward it instead
                        // of a 10 Hz snap.
                        Vector3 flat = new Vector3(
                            to.x, 0f, to.z);
                        if (flat.sqrMagnitude > 0.01f)
                        {
                            e.SmoothRot =
                                Quaternion.LookRotation(
                                    flat.normalized,
                                    Vector3.up);
                            e.HasSmoothRot = true;
                        }
                        e.AttackTimer -= dt;
                        if (e.AttackTimer <= 0f &&
                            ship != null)
                        {
                            if (BossMeleeHitAllowed(dist))
                            {
                                e.AttackTimer = 1.2f;
                                D3BossWaveE.OnBossMelee(e);
                                ship.ApplyDamage(
                                    new DamageInfo
                                    {
                                        damage = 12f,
                                        owner = e.Go,
                                        pos = playerPos,
                                        type = DamageType
                                            .GENERIC,
                                        weapon = ProjPrefab
                                            .none
                                    });
                                Debug.Log(kTag + " " +
                                    e.Name + " MELEE hit" +
                                    " dist=" +
                                    dist.ToString("F1") +
                                    "m dmg=12.");
                            }
                            else if (cmode == 2 &&
                                     BossRangedAllowed(dist,
                                         BossLosClear(pos,
                                             playerPos)))
                            {
                                // Wave E: visible
                                // HumonBarf blob projectile
                                // (real D3 model/speed/
                                // damage), not the abstract
                                // gated instant hit.
                                e.AttackTimer = 2.0f;
                                D3BossWaveE.FireBlob(e, pos,
                                    playerPos);
                            }
                            else e.AttackTimer = 0.5f;
                        }
                    }
                    store.AnimFrames[
                        ScriptStateCore.PosKey(e.Pos)] =
                        e.AnimFrame;
                }
                store.ObjectLivePos[e.Name] =
                    new float[] { pos.x, pos.y, pos.z };
            // Death anim clock extracted Dec 30
            // (boss-disappear): it MUST advance even
            // if the GameObject is gone. Gating it on
            // e.Go != null meant one stock destroy
            // froze the clock before guard 210 and
            // soft-locked the level (fields up, no
            // revive, no end). Dallas guards/scripts
            // are store state, not scene state; the
            // corpse visual is best-effort.
            TickDeathClock(e, store, dt);
            }
        }

        private static void TickDeathClock(Entity e,
            ScriptStateCore.Store store, float dt)
        {
            // Death anim clock.
            if (e.AnimGuards != null &&
                e.AnimGuards.Length > 0)
            {
                float shields;
                if (!store.Shields.TryGetValue(
                        e.Name, out shields))
                    shields = e.InitialShields;
                if (e.AnimTarget < 0f && shields <= 0f)
                {
                    float next = NextAnimGuard(
                        e.AnimGuards, e.AnimFrame);
                    if (next > 0f)
                    {
                        // Death anim starts at idle
                        // end (167->210 fake, then
                        // 242->350 real; AIGame
                        // Obj_SetCustomAnim ranges).
                        if (e.DeathStage == 0 &&
                            e.IdleEnd > e.AnimFrame)
                            e.AnimFrame = e.IdleEnd;
                        e.BossMode = 4;
                        e.AnimTarget = next;
                        e.DeathStage++;
                        // Corpse gravity starts clean each
                        // stage (fake + final): no carried
                        // rise/charge velocity, not grounded
                        // until the floor stop lands it.
                        e.VelY = 0f;
                        e.BossVel = Vector3.zero;
                        e.Grounded = false;
                        e.DeathFallenM = 0f;
                        float cycle = (next -
                            e.AnimFrame) /
                            Math.Max(0.1f, e.AnimFps);
                        try
                        {
                            D3Sidecar.SidecarData data =
                                D3Sidecar.Get();
                            D3Sidecar.KeyframeRecord rec =
                                data == null ? null :
                                KeyframePlayer
                                    .RecordForGname(
                                        data, e.Gname);
                            if (rec != null &&
                                e.Go != null)
                                KeyframePlayer
                                    .PlayOnGraft(rec,
                                        e.Go.transform,
                                        e.AnimFrame, next,
                                        cycle, false);
                        }
                        catch (Exception) { }
                        Debug.Log(kTag + " " + e.Name +
                            " death stage " +
                            e.DeathStage +
                            ": anim " + e.AnimFrame +
                            " -> " + next + " over " +
                            cycle + "s.");
                    }
                }
                if (e.AnimTarget >= 0f)
                {
                    if (e.AnimHoldUntil > 0f)
                    {
                        if (Time.time >=
                                e.AnimHoldUntil)
                        {
                            e.AnimHoldUntil = 0f;
                            float further =
                                NextAnimGuard(
                                    e.AnimGuards,
                                    e.AnimFrame);
                            e.AnimTarget = -1f;
                            if (further > 0f)
                            {
                                // Fake death: revive.
                                // Frame steps off the
                                // guard so != guards
                                // fire; shields full.
                                e.AnimFrame += 1f;
                                // D3 death-charge:
                                // shields = 20, not
                                // full (AIGame.cpp
                                // HM_DEATH_CHARGE).
                                store.Shields[e.Name] =
                                    BossReviveShields(
                                        e.InitialShields);
                                e.BossMode = 3;
                                // Dec 30: restore the
                                // stock mirror in the
                                // SAME tick. Leaving
                                // Destroyable hp at the
                                // death floor (1) with
                                // shields 20 made the
                                // readback + lethal
                                // guard re-kill the
                                // revived boss instantly
                                // (E3D99DB1 flight).
                                SyncFromStore(store,
                                    ScriptState
                                        .NowExternal());
                                e.AttackTimer = 1.5f;
                                PlayBossCycle(e);
                                e.Grounded = false;
                                e.VelY = 0f;
                                e.DeathFallenM = 0f;
                                e.BossVel = new Vector3(
                                    0f, 40f * 0.2f, 0f);
                                e.DestroyedVisualApplied =
                                    false;
                                if (e.Go != null)
                                foreach (Renderer r in
                                    e.Go
                                    .GetComponentsInChildren
                                    <Renderer>(true))
                                {
                                    r.enabled = !e.Hidden;
                                    EntityDistanceGate
                                        .NotifyRendererBase(
                                            r, !e.Hidden);
                                }
                                if (e.Go != null)
                                foreach (Collider c in
                                    e.Go
                                    .GetComponentsInChildren
                                    <Collider>(true))
                                    c.enabled = !e.Hidden;
                                Debug.Log(kTag + " " +
                                    e.Name +
                                    " REVIVED (fake " +
                                    "death), frame " +
                                    e.AnimFrame +
                                    ", death-charge " +
                                    "shields " +
                                    BossReviveShields(
                                        e.InitialShields) +
                                    ".");
                            }
                            else
                                Debug.Log(kTag + " " +
                                    e.Name +
                                    " final death frame " +
                                    e.AnimFrame +
                                    " stands.");
                        }
                    }
                    else
                    {
                        e.AnimFrame = Math.Min(
                            e.AnimTarget,
                            e.AnimFrame +
                            e.AnimFps * dt);
                        if (e.AnimFrame >=
                                e.AnimTarget)
                        {
                            e.AnimFrame = e.AnimTarget;
                            e.AnimHoldUntil =
                                Time.time + 2f;
                            Debug.Log(kTag + " " +
                                e.Name +
                                " anim guard frame " +
                                e.AnimFrame +
                                " reached (hold 2s).");
                        }
                    }
                }
                store.AnimFrames[
                    ScriptStateCore.PosKey(e.Pos)] =
                    e.AnimFrame;
            }
        }

        // Per-frame interpolation toward the 10 Hz
        // logic targets (boss charge/getup, path
        // rails). Logic position reads use the target
        // (TickLocomotion pos), so gameplay timing is
        // unchanged; only the rendered Go smooths.
        internal static void FrameSmooth(float dt)
        {
            if (dt <= 0f) return;
            foreach (Entity e in s_entities)
            {
                if (e.Go == null || e.Deleted)
                    continue;
                if (e.HasSmooth && e.SmoothSpeed > 0f)
                {
                    Vector3 cur =
                        e.Go.transform.position;
                    Vector3 next = Vector3.MoveTowards(
                        cur, e.SmoothTarget,
                        e.SmoothSpeed * dt);
                    e.Go.transform.position = next;
                    if ((next - e.SmoothTarget)
                            .sqrMagnitude < 0.0001f)
                        e.HasSmooth = false;
                }
                if (e.HasSmoothRot)
                {
                    Quaternion next =
                        Quaternion.RotateTowards(
                            e.Go.transform.rotation,
                            e.SmoothRot, 240f * dt);
                    e.Go.transform.rotation = next;
                    if (Quaternion.Angle(next,
                            e.SmoothRot) < 0.1f)
                        e.HasSmoothRot = false;
                }
            }
        }

        internal static string TimerHudText(
            ScriptStateCore.Store store, float now)
        {
            if (store == null || store.ShownTimerId < 0)
                return null;
            float due;
            if (!store.ArmedTimers.TryGetValue(
                    store.ShownTimerId, out due))
                return null;
            float remaining = due - now;
            // Dec 29 2026: expired shown timer hides at 0
            // (was one frame of 0:00 at exact expiry; L5
            // defend -> 60 s hidden window starts clean).
            if (remaining <= 0f) return null;
            return ScriptStateCore.FormatTimer(remaining);
        }
    }

    internal class D3ReactorsDriver : MonoBehaviour
    {
        private GUIStyle s_style;
        private GUIStyle s_timerStyle;

        private void Update()
        {
            try
            {
                if (LevelSession.InGameplay())
                    D3Reactors.FrameSmooth(
                        Time.deltaTime);
            }
            catch (Exception) { }
        }

        private void OnGUI()
        {
            try
            {
                if (!LevelSession.InGameplay())
                    return;
                ScriptStateCore.Store store =
                    ScriptState.StoreExternal();
                if (store == null) return;
                float now = ScriptState.NowExternal();
                string reactor = D3Reactors.ReactorHudText(store);
                string timer = D3Reactors.TimerHudText(store,
                    now);
                if (reactor == null && timer == null)
                    return;
                if (s_style == null)
                {
                    s_style = new GUIStyle(GUI.skin.label);
                    s_style.fontSize = 18;
                    s_style.normal.textColor = Color.red;
                    s_timerStyle = new GUIStyle(GUI.skin.label);
                    s_timerStyle.fontSize = 28;
                    s_timerStyle.alignment =
                        TextAnchor.MiddleCenter;
                    s_timerStyle.normal.textColor = Color.red;
                }
                if (reactor != null)
                    GUI.Label(new Rect(24f, 120f, 260f, 180f),
                        reactor, s_style);
                if (timer != null)
                    GUI.Label(new Rect(Screen.width / 2f - 100f,
                        36f, 200f, 44f), timer, s_timerStyle);
            }
            catch (Exception)
            {
                // HUD fail-open: never break gameplay.
            }
        }
    }
    // Dec 26 slice C: custom grid-path puzzle consumer
    // (L6 PriestKey class). All geometry/path/vars ride the
    // converter custom_puzzles[] record parsed from the D3
    // level cpp; no level literals here. Transition logic
    // mirrors Level6.cpp aPriestKeyRoomChange: node 0 = at
    // correct_path[0] after safe->first-cell hack, good =
    // path[node+1], bad = orthogonal neighbours of
    // path[node] except good, buffer rooms no-op, node 16
    // solves, bad sets node -1 + goofed until safe reset.
    // Clue sound play/stop are commented out in shipped
    // D3; only the dummy move + sound-node var are real.
    internal static class PriestPuzzle
    {
        private const string kTag = "[D3Priest]";
        private static JObject s_rec;
        private static string s_loadedFor;
        private static int s_curX = -9, s_curY = -9;
        private static bool s_atSafe = true;
        private static bool s_fieldsUp;
        private static bool s_healLogged;
        private static float s_lastHeartbeat;
        private static string s_lastCell;

        // Pure transition (verifier). cell: x,y grid or
        // safe=true. Returns action name; mutates node/
        // goofed/completed by ref.
        internal static string Transition(
            int[][] path, ref int node, ref int goofed,
            ref int completed, bool atSafe, int x, int y,
            bool wasSafe, int curX, int curY)
        {
            if (completed > 0) return "noop-completed";
            if (!atSafe && x == curX && y == curY)
                return "noop-same";
            if (atSafe && wasSafe && node == -1)
                return "noop-safe";
            // Safe -> first path cell hack.
            if (!atSafe && wasSafe && path.Length > 0 &&
                x == path[0][0] && y == path[0][1])
            {
                node = 0;
                return "enter-first";
            }
            if (node == -1)
            {
                if (atSafe)
                {
                    node = -1; goofed = 0;
                    return "reset";
                }
                return "noop-goofed";
            }
            if (node >= path.Length - 1)
                return "noop-done";
            int[] good = path[node + 1];
            if (!atSafe && x == good[0] && y == good[1])
            {
                node++;
                if (node >= path.Length - 1)
                {
                    completed = 1;
                    return "solve";
                }
                return "good";
            }
            int[] cur = path[node];
            bool adjacent = !atSafe &&
                Math.Abs(x - cur[0]) +
                Math.Abs(y - cur[1]) == 1;
            if (adjacent)
            {
                node = -1; goofed = 1;
                return "bad";
            }
            return "noop-buffer";
        }

        private static JObject Record()
        {
            // Cache keyed by level identity: a stale null
            // (or another level's record) must never leak
            // across levels/sessions (Dec 27 priest heal).
            D3Sidecar.SidecarData data = null;
            try { data = D3Sidecar.Get(); }
            catch (Exception) { }
            string key = data == null ? null
                : data.LevelTag;
            if (key != null && key == s_loadedFor)
                return s_rec;
            s_loadedFor = key;
            s_rec = null;
            s_curX = s_curY = -9;
            s_atSafe = true;
            s_fieldsUp = false;
            s_healLogged = false;
            s_lastCell = null;
            try
            {
                JArray arr = data != null && data.Root != null
                    ? data.Root["custom_puzzles"] as JArray
                    : null;
                if (arr != null)
                    foreach (JToken tok in arr)
                    {
                        JObject rec = tok as JObject;
                        if (rec != null &&
                            rec["consumer_active"] != null &&
                            rec["consumer_active"].Type ==
                                JTokenType.Boolean &&
                            rec["consumer_active"]
                                .Value<bool>())
                        {
                            s_rec = rec;
                            break;
                        }
                    }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " parse failed: " +
                    ex.Message);
            }
            return s_rec;
        }

        private static int VarIdx(string key)
        {
            JObject rec = Record();
            JObject vars = rec == null ? null
                : rec["var_index"] as JObject;
            return vars != null && vars[key] != null
                ? vars[key].Value<int>() : -1;
        }

        private static float GetVar(
            ScriptStateCore.Store store, string key)
        {
            int i = VarIdx(key);
            float v;
            return i >= 0 && store.Vars.TryGetValue(i, out v)
                ? v : 0f;
        }

        private static void SetVar(
            ScriptStateCore.Store store, string key,
            float value)
        {
            int i = VarIdx(key);
            if (i >= 0) store.Vars[i] = value;
        }

        private static void Forcefields(bool on)
        {
            JObject rec = Record();
            JArray ffs = rec == null ? null
                : rec["forcefields"] as JArray;
            if (ffs == null) return;
            int bound = 0;
            foreach (JToken tok in ffs)
            {
                JObject ff = tok as JObject;
                if (ff == null) continue;
                if (ForcefieldGates.SetPortalRender(
                        (string)ff["room_name"],
                        ff["face"].Value<int>(), on))
                    bound++;
            }
            s_fieldsUp = on;
            Debug.Log(kTag + " forcefields " +
                (on ? "UP" : "DOWN") + " bound " + bound +
                "/" + ffs.Count + ".");
        }

        internal static bool Apply(
            string op, ScriptStateCore.Store store)
        {
            JObject rec = Record();
            if (rec == null || store == null)
                return false;
            switch (op)
            {
                case "priest_init":
                    SetVar(store, "in_puzzle", 0);
                    SetVar(store, "current_room", -1);
                    SetVar(store, "current_node", -1);
                    SetVar(store, "sound_node", -1);
                    SetVar(store, "completed", 0);
                    SetVar(store, "goofed", 0);
                    s_atSafe = true; s_curX = s_curY = -9;
                    Forcefields(false);
                    Debug.Log(kTag + " init.");
                    return true;
                case "priest_enter":
                    if (GetVar(store, "completed") > 0)
                        return true;
                    SetVar(store, "in_puzzle", 1);
                    SetVar(store, "current_node", -1);
                    SetVar(store, "goofed", 0);
                    SetVar(store, "sound_node", 0);
                    s_atSafe = true; s_curX = s_curY = -9;
                    Forcefields(true);
                    Debug.Log(kTag + " enter.");
                    return true;
                case "priest_exit":
                    SetVar(store, "in_puzzle", 0);
                    SetVar(store, "current_node", -1);
                    SetVar(store, "goofed", 0);
                    SetVar(store, "sound_node", -1);
                    Forcefields(false);
                    Debug.Log(kTag + " exit.");
                    return true;
                case "priest_room_change":
                    RoomChange(store);
                    return true;
            }
            return false;
        }

        internal static bool InPuzzleActive(
            ScriptStateCore.Store store)
        {
            return store != null &&
                GetVar(store, "in_puzzle") != 0 &&
                GetVar(store, "completed") == 0;
        }

        // Save-load / mid-puzzle heal (Dec 27): a save
        // made inside the puzzle (or with the old sidecar
        // that had no custom_puzzles record at all) never
        // re-fires priest_enter, so in_puzzle stays 0 and
        // the interval room_change root is never
        // scheduled. General heal, data-driven only: if a
        // consumer_active record exists, puzzle not
        // completed, and the player is inside the safe
        // room or any grid cell, enter the puzzle (fields
        // UP, node reset) exactly as priest_enter would.
        // If in_puzzle persisted but this session never
        // raised the fields, re-raise them. Runs every
        // driver tick; idempotent once healed.
        internal static void Tick(
            ScriptStateCore.Store store)
        {
            try
            {
                if (store == null) return;
                JObject rec = Record();
                if (rec == null) return;
                if (GetVar(store, "completed") > 0)
                    return;
                if (GetVar(store, "in_puzzle") != 0)
                {
                    if (!s_fieldsUp)
                    {
                        Debug.Log(kTag + " heal: " +
                            "in_puzzle persisted, " +
                            "re-raising forcefields.");
                        Forcefields(true);
                    }
                    return;
                }
                if (!store.HasPlayerPos ||
                    store.PlayerPos == null)
                    return;
                float[] p = store.PlayerPos;
                JObject safe = rec["safe_room"]
                    as JObject;
                bool atSafe = safe != null &&
                    InBounds(safe["bounds"] as JArray, p);
                bool inGrid = false;
                if (!atSafe)
                {
                    JArray grid = rec["grid"] as JArray;
                    if (grid != null)
                        foreach (JToken rowTok in grid)
                        {
                            JArray row = rowTok as JArray;
                            if (row == null) continue;
                            foreach (JToken cellTok
                                     in row)
                            {
                                JObject cell = cellTok
                                    as JObject;
                                if (cell != null &&
                                    InBounds(cell["bounds"]
                                        as JArray, p))
                                { inGrid = true; break; }
                            }
                            if (inGrid) break;
                        }
                }
                if (!atSafe && !inGrid) return;
                SetVar(store, "in_puzzle", 1);
                SetVar(store, "current_node", -1);
                SetVar(store, "goofed", 0);
                SetVar(store, "sound_node", 0);
                s_atSafe = atSafe;
                s_curX = s_curY = -9;
                s_lastCell = null;
                if (!s_healLogged)
                {
                    s_healLogged = true;
                    Debug.Log(kTag + " heal: player " +
                        "inside puzzle bounds (" +
                        (atSafe ? "safe room"
                                : "grid cell") +
                        ") with in_puzzle=0; entering " +
                        "puzzle, forcefields UP.");
                }
                Forcefields(true);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " heal failed: " +
                    ex.Message);
            }
        }

        private static bool InBounds(
            JArray b, float[] p)
        {
            return b != null && b.Count == 6 &&
                p[0] >= b[0].Value<float>() &&
                p[1] >= b[1].Value<float>() &&
                p[2] >= b[2].Value<float>() &&
                p[0] <= b[3].Value<float>() &&
                p[1] <= b[4].Value<float>() &&
                p[2] <= b[5].Value<float>();
        }

        private static void RoomChange(
            ScriptStateCore.Store store)
        {
            JObject rec = Record();
            if (rec == null) return;
            if (GetVar(store, "in_puzzle") == 0 ||
                GetVar(store, "completed") > 0)
                return;
            if (!store.HasPlayerPos ||
                store.PlayerPos == null)
                return;
            float[] p = store.PlayerPos;
            JObject safe = rec["safe_room"] as JObject;
            bool atSafe = safe != null &&
                InBounds(safe["bounds"] as JArray, p);
            int x = -9, y = -9, roomNum = -1;
            string roomName = atSafe
                ? (string)safe["name"] : null;
            if (atSafe && safe["room_num"] != null)
                roomNum = safe["room_num"].Value<int>();
            if (!atSafe)
            {
                // Nearest-centre containing cell (bounds
                // overlap slightly between neighbours).
                double best = double.MaxValue;
                JArray grid = rec["grid"] as JArray;
                if (grid != null)
                    for (int gy = 0; gy < grid.Count; gy++)
                    {
                        JArray row = grid[gy] as JArray;
                        if (row == null) continue;
                        for (int gx = 0; gx < row.Count;
                             gx++)
                        {
                            JToken cellTok = row[gx];
                            JObject cell =
                                cellTok as JObject;
                            JArray b = cell == null ? null
                                : cell["bounds"] as JArray;
                            if (!InBounds(b, p)) continue;
                            double cx = (b[0].Value<float>()
                                + b[3].Value<float>()) / 2;
                            double cy = (b[1].Value<float>()
                                + b[4].Value<float>()) / 2;
                            double cz = (b[2].Value<float>()
                                + b[5].Value<float>()) / 2;
                            double d = (p[0] - cx) *
                                (p[0] - cx) + (p[1] - cy) *
                                (p[1] - cy) + (p[2] - cz) *
                                (p[2] - cz);
                            if (d < best)
                            {
                                best = d;
                                x = cell["x"] != null
                                    ? cell["x"].Value<int>()
                                    : gx;
                                y = cell["y"] != null
                                    ? cell["y"].Value<int>()
                                    : gy;
                                roomName =
                                    (string)cell["name"];
                                if (cell["room_num"] != null)
                                    roomNum = cell["room_num"]
                                        .Value<int>();
                            }
                        }
                    }
                if (x == -9)
                    return; // buffer room: D3 no-op
            }
            JArray pathArr = rec["correct_path"] as JArray;
            if (pathArr == null) return;
            int[][] path = new int[pathArr.Count][];
            for (int i = 0; i < pathArr.Count; i++)
            {
                JArray pt = pathArr[i] as JArray;
                path[i] = new[] {
                    pt[0].Value<int>(),
                    pt[1].Value<int>() };
            }
            int node = (int)GetVar(store, "current_node");
            int goofed = (int)GetVar(store, "goofed");
            int completed =
                (int)GetVar(store, "completed");
            string action = Transition(path, ref node,
                ref goofed, ref completed, atSafe, x, y,
                s_atSafe, s_curX, s_curY);
            string cellKey = atSafe ? "safe"
                : x + "," + y;
            if (cellKey != s_lastCell)
            {
                // Every cell transition logged (Dec 27):
                // first entry, good/bad/buffer/goofed.
                Debug.Log(kTag + " cell " + cellKey +
                    " room " + roomName + " action " +
                    action + " node=" + node +
                    " goofed=" + goofed + ".");
                s_lastCell = cellKey;
            }
            if (action.StartsWith("noop"))
            {
                float now = UnityEngine.Time.time;
                if (now - s_lastHeartbeat >= 60f)
                {
                    s_lastHeartbeat = now;
                    Debug.Log(kTag + " heartbeat cell " +
                        cellKey + " node=" + node +
                        " goofed=" + goofed + ".");
                }
                // Still track position so safe->first
                // hack and same-cell checks stay true.
                s_atSafe = atSafe;
                s_curX = x; s_curY = y;
                return;
            }
            SetVar(store, "current_node", node);
            SetVar(store, "goofed", goofed);
            SetVar(store, "completed", completed);
            SetVar(store, "current_room", roomNum);
            SetVar(store, "sound_node",
                action == "solve" || action == "bad" ||
                action == "reset" ? 0
                : Math.Min(node + 1, path.Length - 1));
            s_atSafe = atSafe;
            s_curX = x; s_curY = y;
            if (action == "solve")
                Forcefields(false);
            Debug.Log(kTag + " " + action + " room " +
                roomName + " node=" + node + " goofed=" +
                goofed + " completed=" + completed + ".");
        }
    }

    // Dec 29 2026 boss-end: stock Destroyable death
    // destroys the GameObject; for anim-guard bosses
    // Dallas owns death (fake-death guard -> forcefield
    // drop -> revive -> real-death guard -> tug escape
    // -> level end). Clamp the lethal blow so stock hp
    // stays >=1 and record shields=0 in the store; the
    // death-anim clock then drives the Dallas chain.
    // Non-guard destroyables untouched (control: L5
    // reactor / platform clutches stock-die as before).
    [HarmonyPatch(typeof(Destroyable), "ApplyDamage")]
    [HarmonyPriority(950)]
    internal static class DestroyableApplyDamageBossGuard
    {
        private static bool Prefix(Destroyable __instance,
            ref DamageInfo di)
        {
            try
            {
                if (!D3Reactors.IsAnimGuardDestroyable(
                        __instance))
                    return true;
                float hp = __instance.m_hp;
                string name = D3Reactors
                    .NameForDestroyable(__instance);
                ScriptStateCore.Store store =
                    ScriptState.StoreExternal();
                float shields = hp;
                if (store != null && name != null &&
                    !store.Shields.TryGetValue(name,
                        out shields))
                    shields = hp;
                // Corpse hits (fake-death hold / death
                // anim / final stand): skip stock so
                // its invulnerable message never prints
                // and the log does not spam per hit.
                if (D3Reactors.BossCorpseHitSkip(
                        shields, di.damage))
                    return false;
                float stockScale = D3Reactors
                    .StockDestroyableScaleNow();
                int mode = D3Reactors
                    .BossDamageModeScaled(hp,
                        di.damage, shields,
                        stockScale);
                if (mode == 0)
                    return true;
                if (mode == 2)
                {
                    // Non-lethal vs shields but lethal
                    // vs a stale hp floor: delivered
                    // damage lands on shields only,
                    // stock hp untouched (readback
                    // folds hp drops; no drop, no
                    // double-count).
                    if (store != null && name != null)
                        store.Shields[name] = Math.Max(
                            0f, shields - D3Reactors
                                .BossEffectiveDamage(
                                    di.damage,
                                    stockScale));
                    di.damage = 0f;
                    return true;
                }
                if (store != null && name != null)
                    store.Shields[name] = 0f;
                di.damage = D3Reactors
                    .BossClampLethalScaled(hp,
                        di.damage, stockScale);
                Debug.Log(D3Reactors.kTag + " " + name +
                    " lethal blow clamped (stock hp " +
                    hp + " -> floor, shields=0, " +
                    "stockScale=" + stockScale +
                    "; Dallas death anim owns the " +
                    "corpse).");
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log(D3Reactors.kTag +
                    " boss lethal guard failed (fail" +
                    " open): " + ex.Message);
                return true;
            }
        }
    }
}
