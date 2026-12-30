using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Full Evader goal driver (Dec 15 2026, Jason option D
    // from the bot-brains audit): D3 Evader 1 bots get D3
    // goal logic instead of stock Overload mode selection,
    // plus the D3 dodge-probability consumer.
    //
    // D3 source ground truth (Descent3-src):
    //   - AIT_EVADER1 = 2 (aistruct_external.h:76).
    //   - GoalInitTypeGoals Evader 1 (AIGoal.cpp:1339-1358):
    //     AIG_MOVE_RELATIVE_OBJ at attack speed (enablers:
    //     awareness > AWARE_BARELY, last-see <= 25 s) plus,
    //     when circle_distance > 0, AIG_GET_AROUND_OBJ blend
    //     goal (influence 3.0) enabled near and circling at
    //     0.55 x circle_distance.
    //   - MOVE_RELATIVE (AImain.cpp:4934-5059): inside
    //     0.7 x circle_distance move away from the target at
    //     flee speed; inside circle distance strafe in 2 s
    //     axis blocks (+right, -right, +up, -up, phase by
    //     (Gametime + OBJNUM) % 8); outside circle distance
    //     move toward the last-seen target position.
    //   - GET_AROUND (AImain.cpp:4629-4659 + AiGoalAvoid
    //     4075-4120): avoid direction blended with scale
    //     influence x (radius - dist) / radius inside the
    //     0.55 x circle radius.
    //   - Dodge (AImain.cpp:3043-3064): on the player
    //     firing, awareness + FOV check, then
    //     rand < dodge_percent (difficulty-scaled at init,
    //     AImain.cpp:3784, difficulty.cpp
    //     Diff_ai_dodge_percent) adds AIG_DODGE_OBJ at dodge
    //     speed. compute_dodge_dir (1870-1929) only dodges
    //     a shot whose closest approach is within
    //     max(2 x bot size + shot size, 5 D3 units), for
    //     1 + rand x 3 x life_preservation seconds.
    //   - Acceleration (AIMoveTowardsDir, AImain.cpp:
    //     1707-1733): velocity moves toward goal velocity
    //     capped at Frametime x max_delta_velocity, so
    //     max_delta_velocity IS D3 units/s^2 and scales by
    //     the level scale like every other velocity. This
    //     driver steers with that cap. Turn rate is NOT
    //     applied: max_turn_rate feeds AITurnTowardsDir's
    //     angle arithmetic whose angle unit is not proven
    //     from source, and stock aim rotation stands
    //     (named not-done).
    //
    // Universal, data-driven: keyed ONLY by sidecar
    // robots[].ai.raw fields (ai_type, movement_type,
    // dodge_percent, ai_flags, circle_distance, fov,
    // life_preservation, max_delta_vel) plus the derived
    // ai.overload speeds/distances RobotAi already latches.
    // Never gname or level. No converter change: the raw
    // block has carried these fields since Wave 3.
    //
    // Scope guards:
    //   - Goal driver for ai_type 2 (Evader 1, D3-true
    //     type goals above) and, since Dec 26 2026, for
    //     ranged AIS flyers (ai_type 5) as a NAMED
    //     EARMARK: D3 GoalInitTypeGoals AIT_AIS adds no
    //     goals at all (AIGoal.cpp:1397-1398, verified
    //     Descent3-src f5ba8c2) -- each AIS type's
    //     Dallas/AIGame script class owns its movement
    //     and those classes are unbuilt (SuperThief is
    //     the one bespoke consumer, ThiefSteal). Placed
    //     stinger(CED) therefore sat COWARD firing
    //     Concussions at 3.8 m (Dec 26 L5 log: 24
    //     declined-fire probes / 3 positions, wake heal
    //     0). Until per-type script classes land, a
    //     ranged AIS flyer with a real D3 standoff
    //     (circle_distance >= 20) flies the Evader-style
    //     move-relative + get-around goal from its own
    //     raw data (circle/combat/flee/accel), which is
    //     what its D3 script class approximates in
    //     combat. Objective assignment suppresses the
    //     goal (SuppressGoal, matcen reactor bots);
    //     superthief/Thiefbot are excluded (bespoke
    //     drivers would fight this velocity). Unarmed
    //     or small-circle AIS kept stock until
    //     slice 2 (below).
    //
    // Dec 26 2026 engine-fix slice 2 (AI goals, ranked
    // #1 engine modifier): the remaining stock-goal
    // classes get D3-truth consumers in this same
    // driver, one general kind dispatch keyed only by
    // sidecar ai.raw data (ai_type, movement, flags,
    // circle, weapon range), never gname except the
    // two bespoke thief exclusions above:
    //   - Melee1 (ai_type 6, 4 types/265 inst):
    //     AIGoal.cpp:1360-1386 MOVE_RELATIVE (normal
    //     speed) + GET_TO_OBJ at attack speed enabled
    //     by AISR_MELEE (AIF_MELEE1/2 + awareness,
    //     AImain.cpp:2342-2376) + MELEE_TARGET blend
    //     (BotMelee owns the swing). Melee-flagged
    //     bots charge to contact at combat speed, no
    //     flee/strafe/backoff; unflagged fall back to
    //     move-relative bands at normal speed.
    //   - Evader2 (ai_type 3, 3/46): AIGoal.cpp:
    //     1317-1337 GUARD_AREA home pos (circle =
    //     size x2) + GET_AROUND blend influence 3 at
    //     the FULL circle_distance (not 0.55x).
    //     Consumer AImain.cpp:4748-4759: outside
    //     circle status move to home; inside, only
    //     the get-around avoid blend moves it, i.e.
    //     retreat away at normal speed. Home is the
    //     attach (placed/matcen spawn) position,
    //     preserved across re-apply; objective
    //     assignment suppresses (SuppressGoal).
    //   - Stalker (ai_type 1, 2/24): AIGoal.cpp:
    //     1307-1315 WANDER_AROUND spawn room, always
    //     (enablers commented out), keep-at-completion
    //     re-picks a random room path point
    //     (GoalInitWanderAround AIGoal.cpp:492-526).
    //     No room graph in this driver: named
    //     approximation, wander legs around the home
    //     anchor (radius max(50 D3 units, 2x circle)
    //     x scale), linecast-checked, normal speed,
    //     only once the bot has seen the player and
    //     is not stock-asleep (ai_move awareness gate
    //     proxy, AImain.cpp:4602-4611).
    //   - Small AIS (ai_type 5 flyers not circle-
    //     eligible, ~161 inst): D3 script classes in
    //     scripts/AIGame.cpp, gated by data signature
    //     because the gname->script binding is not in
    //     the sidecar (named earmark class):
    //     melee-flagged + no ranged weapon (Sickle
    //     family 103) = Sickle class: AI_SetType
    //     AIT_MELEE1 in melee mode, after 7 s unseen
    //     GET_TO_POS home (circle 8) then ceiling
    //     land (AIGame.cpp:6878-7100; ceiling land
    //     approximated as hold at home);
    //     no-FIRE + no ranged + no melee (Barnswallow
    //     26) = BarnSwallow class: nest wander legs
    //     (nest_rad min 5, y flattened 0.3), attack
    //     GET_TO_OBJ circle 40-50 + GET_AROUND 40 at
    //     attack speed when target seen within 7 s,
    //     powerup ferry/attach unbuilt earmark
    //     (AIGame.cpp:7724-8187);
    //     ranged + FIRE + circle < 20 (Nomadskiff-
    //     green 19) = Skiff class: wander when unseen
    //     > 7 s, attack GET_TO_OBJ circle 60-70 +
    //     GET_AROUND 10, circle-back at 1.6x base
    //     speed (AIGame.cpp:9645-9886; squad/leader
    //     formation unbuilt earmark);
    //     circle 0 + no ranged + no melee (Seeker/
    //     HumonSeeker 5+matcen) = Seeker class:
    //     GET_TO_OBJ target, bline if sees goal,
    //     normal speed (AIGame.cpp:10609-10637;
    //     collide-explode is BotWeapons/carrier).
    //   - Compensation class (delivered = D3, not
    //     input identity): converter derived speeds cap
    //     at 12 m/s (dodge 8) and circle clamps 2-20 m.
    //     Slice 2 compensated the circle floor and
    //     retained the caps/ceiling as earmarks; slice 6
    //     retires them -- D3BotSpeed recomputes combat/
    //     normal/flee/dodge/circle/accel truth from the
    //     raw generic fields (boss combat 45 m/s,
    //     Spyhunter circle 40 m, Nomad circle 1 m all
    //     delivered), scale recovered per record with
    //     the sight-distance rescue (Joshbot accel was
    //     10x truth under the old clamped-circle scale
    //     fallback). Circle bands use the D3 GAP
    //     distance (centre - bot size - player size,
    //     AImain dist_to_target_actual) with the slice 6
    //     D3 radius, not centre distance. Turrets
    //     (ai_type 4 / movement 0) never attach a
    //     goal kind; walkers stay SurfaceWalker;
    //     objective bots keep SuppressGoal.
    //   - movement_type 3 (MC_WALKING) never attaches:
    //     SurfaceWalker owns those bots (tangent crawl,
    //     Dec 16 2026; Scrubber is ai_type 2 in D3 data
    //     and must not be flown by this driver).
    //   - AI_robot_no_move bots are never driven.
    //   - Outside circle distance the stock APPROACH /
    //     PATHFIND navigation stands (D3's move-toward
    //     last-seen through its own path system; stock
    //     pathfinding is the Overload equivalent and
    //     wedging straight-line velocity into walls would
    //     be worse, not more D3). Inside circle distance
    //     this driver owns movement and the stock combat
    //     modes (CIRCLE/ZIGZAG/CHARGER/GETBEHIND/ZOOM/
    //     CLAW/BACKOFF) are illegal + redirected.
    //     Track A (Dec 16 2026, Jason L1 Trainee: bots
    //     slow, easy to hit, not evading vs D3): the Dec
    //     16 log shows only 10/42 RAS ever drove -- combat
    //     happens outside the 5 m circle, where the banned
    //     stock combat modes left straight APPROACH whose
    //     force tapers as min(dist/2, approach x
    //     dl_combat 0.6) and drag bleeds what is left.
    //     D3 MOVE_RELATIVE outside circle moves toward
    //     the target at attack speed with the accel cap,
    //     no taper, and circle status has hysteresis
    //     (AIStatusCircleFrame: enter <= circle, exit
    //     > 1.5 x circle). This driver now does both:
    //     hysteresis bands, and outside the band with the
    //     target VISIBLE it drives the approach at D3
    //     attack speed (visible = straight line is clear;
    //     not visible = stock pathfind stands, no
    //     wall-wedging). Goal/dodge/circle values are
    //     difficulty-scaled per AImain.cpp:3784-3788
    //     (D3Difficulty); before this they were raw
    //     Hotshot values at every difficulty while stock
    //     dl_* scales stacked underneath the approach.
    //   - Dodge probability applies to any latched bot
    //     whose D3 data says it dodges (AIF_DODGE flag +
    //     dodge_percent > 0), as in D3; stock dodge
    //     trigger is disabled on those bots so the D3
    //     roll is the only trigger. Bots without the flag
    //     or with percent 0 keep stock behaviour.
    //     Suppression is per-bot (MaybeDodge prefix below):
    //     the stock gate RobotManager.AI_dodge_enabled is
    //     a STATIC global (Cecil gate, Dec 16 2026 -- the
    //     old probe looked for it on Robot, where it does
    //     not exist, so stock dodge coexisted with the D3
    //     roll). Setting the static false would disable
    //     stock dodge for EVERY robot -- including
    //     non-dodge D3 bots and, persisting in-session,
    //     stock/MP levels loaded afterwards -- so it is
    //     never touched; the prefix skips MaybeDodge only
    //     on bots this driver dodge-drives.
    //   - Firing, aiming, wake, death, matcen spawn and
    //     GuideBot are untouched. FOV narrowing is not
    //     changed (Jason's open call); the raw D3 FOV cos
    //     is used only for the dodge check, as in D3.
    //   - Fail-open: missing fields, missing reflection
    //     target or any exception leaves stock behaviour
    //     and logs once per bot.
    internal static class EvaderDriver
    {
        internal const string kTag = "[D3Evader]";
        // aistruct_external.h AIT_EVADER1.
        internal const int kAiTypeEvader1 = 2;
        // aistruct_external.h AIT_AIS (script-driven).
        internal const int kAiTypeAis = 5;
        // Dec 26 2026 AIS earmark gate: raw D3
        // circle_distance floor for a circle-strafe
        // standoff (20 units = 4 m at level scale).
        // Below it the type's D3 positioning is
        // claw/ferry/script, not standoff circling.
        internal const float kAisMinCircleRaw = 20f;
        // aistruct_external.h ai_type values.
        internal const int kAiTypeStalker = 1;
        internal const int kAiTypeEvader2 = 3;
        internal const int kAiTypeMelee1 = 6;
        // aistruct_external.h AIF_MELEE1/AIF_MELEE2/FIRE.
        internal const int kAifMelee = 0x0000000c;
        internal const int kAifFire = 0x00000100;
        // Goal kinds (slice 2 dispatch, pure).
        internal const int kKindNone = 0;
        internal const int kKindEvader = 1;
        internal const int kKindAisCircle = 2;
        internal const int kKindMelee = 3;
        internal const int kKindGuard = 4;
        internal const int kKindStalker = 5;
        internal const int kKindAisMeleeHome = 6;
        internal const int kKindAisNest = 7;
        internal const int kKindAisSkiff = 8;
        internal const int kKindAisGetTo = 9;
        // Dec 26 overnight slice B AIS script kinds
        // (AIGame.cpp census): the generic circle
        // earmark is replaced per script class.
        internal const int kKindAisStinger = 10;
        internal const int kKindAisSixgun = 11;
        internal const int kKindAisSpyHunter = 12;
        internal const int kKindAisMantaRay = 13;
        // Stinger melee switch distance: 50 D3 units
        // (AIGame.cpp Stinger::DoInterval) x 0.20.
        internal const float kStingerMeleeDistM = 10.0f;
        // Pure action decisions (verifier 1-D sim).
        internal const int kActNone = 0;
        internal const int kActApproach = 1;
        internal const int kActRetreat = 2;
        internal const int kActReturnHome = 3;
        internal const int kActHold = 4;
        internal const int kActWander = 5;
        internal const int kActStrafe = 6;
        internal const int kActFlee = 7;
        // Script-class constants, D3 units (header).
        internal const float kScriptStaleS = 7.0f;
        internal const float kSickleHomeCircleD3 = 8.0f;
        internal const float kNestMinRadD3 = 5.0f;
        internal const float kNestAttackCircleD3 = 40.0f;
        internal const float kSkiffAttackCircleD3 = 60.0f;
        internal const float kSkiffGetAroundD3 = 10.0f;
        internal const float kSkiffWanderCircleD3 = 15.0f;
        internal const float kStalkerWanderD3 = 50.0f;
        internal const float kGuardHoldD3 = 5.0f;
        // Converter caps are retired (slice 6 header);
        // D3BotSpeed owns truth + legacy cap constants
        // for exactness tests only.
        // Pyro-GL size 6.676 D3 units x scale (BotMelee
        // precedent), contact centre distance addend.
        internal const float kPlayerSizeM = 1.3352f;
        // aistruct_external.h AIF_DODGE.
        internal const int kAifDodge = 0x00000080;
        // AIGoal.cpp Evader 1 get-around radius factor.
        internal const float kGetAroundFactor = 0.55f;
        // AIGoal.cpp get-around goal influence.
        internal const float kGetAroundInfluence = 3.0f;
        // AImain.cpp MOVE_RELATIVE flee band factor.
        internal const float kFleeBandFactor = 0.7f;
        // AImain.cpp MIN_DODGE_DIST, D3 units.
        internal const float kMinDodgeDistD3 = 5.0f;
        // AImain.cpp NO_DODGE_SIZE_MULTIPLIER.
        internal const float kDodgeSizeMultiplier = 2.0f;

        // Pure decisions (offline-verifier driven).
        internal static bool IsEvaderGoal(
            D3Sidecar.RobotAiRecord ai)
        {
            return ai != null && ai.AiType.HasValue &&
                   ai.AiType.Value == kAiTypeEvader1 &&
                   !SurfaceWalker.IsSurfaceBound(
                       ai.MovementType);
        }

        // Pure decision (offline-verifier driven):
        // ranged AIS flyer generic goal (Dec 26 2026
        // earmark, header). Data gates only, plus the
        // two bespoke-driver gnames whose own velocity
        // drivers must never fight this one
        // (ThiefSteal identity precedent).
        internal static bool IsAisGenericGoal(
            D3Sidecar.RobotAiRecord ai, string gname)
        {
            return ai != null && ai.AiType.HasValue &&
                   ai.AiType.Value == kAiTypeAis &&
                   ai.MovementType.HasValue &&
                   ai.MovementType.Value == 1 &&
                   ai.CircleDistanceRaw.HasValue &&
                   ai.CircleDistanceRaw.Value >=
                       kAisMinCircleRaw &&
                   ai.WeaponRangeM.HasValue &&
                   ai.WeaponRangeM.Value > 0f &&
                   gname != "superthief" &&
                   gname != "Thiefbot";
        }

        internal static bool IsMeleeFlagged(
            D3Sidecar.RobotAiRecord ai)
        {
            return ai != null && ai.AiFlags.HasValue &&
                   (ai.AiFlags.Value & kAifMelee) != 0;
        }

        internal static bool HasRangedWeapon(
            D3Sidecar.RobotAiRecord ai)
        {
            return ai != null &&
                   ai.WeaponRangeM.HasValue &&
                   ai.WeaponRangeM.Value > 0f;
        }

        // D3 AIGame script class: sidecar ai.script_class
        // when present (converter generic-page capture,
        // slice B); otherwise the embedded census table
        // for the circle-earmark types on current
        // sidecars (named earmark, retires on reconvert
        // -- radius-table precedent). Pure.
        internal static string ScriptClassFor(
            D3Sidecar.RobotAiRecord ai, string gname)
        {
            if (ai != null &&
                !string.IsNullOrEmpty(ai.ScriptClass))
                return ai.ScriptClass;
            switch (gname)
            {
                case "Stinger":
                case "stinger(CED)":
                case "SewerStinger":
                case "L15 Stinger":
                case "L11 Stinger Boss":
                    return "Stinger";
                case "Sixgun":
                case "L11 Sixgun Boss":
                    return "Sixgun";
                case "Spyhunter":
                    return "SpyHunter";
                case "Manta Ray":
                    return "MantaRay";
                case "Hood":
                    return "Skiff";
                default:
                    return null;
            }
        }

        // Stinger mode (AIGame.cpp Stinger::DoInterval):
        // melee when close (<50 D3 units = 10 m) or hurt
        // (shields < HP/3 + rand*HP/10; deterministic
        // 1/3 here, random flip timer 7-10 s is a named
        // earmark). Pure.
        internal static bool StingerMeleeMode(
            float distM, float hpFrac)
        {
            return distM < kStingerMeleeDistM ||
                   hpFrac < 1.0f / 3.0f;
        }

        // Pure kind dispatch (slice 2, header): data
        // signature only, plus the two bespoke thief
        // exclusions. Turret class and walkers never
        // get a kind here (RobotAi/SurfaceWalker own
        // them); movement must be flying (1) for every
        // new kind, Evader keeps its historical gate.
        internal static int GoalKindFor(
            D3Sidecar.RobotAiRecord ai, string gname)
        {
            if (ai == null || !ai.AiType.HasValue)
                return kKindNone;
            if (IsEvaderGoal(ai))
                return kKindEvader;
            bool flyer = ai.MovementType.HasValue &&
                         ai.MovementType.Value == 1;
            if (!flyer)
                return kKindNone;
            int t = ai.AiType.Value;
            if (t == kAiTypeMelee1)
                return kKindMelee;
            if (t == kAiTypeEvader2)
                return kKindGuard;
            if (t == kAiTypeStalker)
                return kKindStalker;
            if (t != kAiTypeAis)
                return kKindNone;
            if (gname == "superthief" ||
                gname == "Thiefbot")
                return kKindNone;
            // Slice B: script class decides first for
            // the classes whose D3 goal logic differs
            // from generic circle bands. Hood's class
            // is Skiff (existing consumer); the other
            // four get their own kinds below.
            string scriptClass = ScriptClassFor(ai, gname);
            if (scriptClass == "Stinger")
                return kKindAisStinger;
            if (scriptClass == "Sixgun")
                return kKindAisSixgun;
            if (scriptClass == "SpyHunter")
                return kKindAisSpyHunter;
            if (scriptClass == "MantaRay")
                return kKindAisMantaRay;
            if (scriptClass == "Skiff" &&
                HasRangedWeapon(ai))
                return kKindAisSkiff;
            if (IsAisGenericGoal(ai, gname))
                return kKindAisCircle;
            bool ranged = HasRangedWeapon(ai);
            bool melee = IsMeleeFlagged(ai);
            bool fire = ai.AiFlags.HasValue &&
                        (ai.AiFlags.Value & kAifFire) != 0;
            float circle = ai.CircleDistanceRaw.HasValue
                ? ai.CircleDistanceRaw.Value : 0f;
            if (melee && !ranged)
                return kKindAisMeleeHome;
            if (circle <= 0f && !ranged)
                return kKindAisGetTo;
            if (!fire && !ranged && !melee)
                return kKindAisNest;
            if (ranged && fire && circle > 0f &&
                circle < kAisMinCircleRaw)
                return kKindAisSkiff;
            return kKindNone;
        }

        internal static bool IsGoalDriven(
            D3Sidecar.RobotAiRecord ai, string gname)
        {
            return GoalKindFor(ai, gname) != kKindNone;
        }

        internal static string KindName(int kind)
        {
            switch (kind)
            {
                case kKindEvader: return "evader1";
                case kKindAisCircle: return "ais-circle";
                case kKindMelee: return "melee1";
                case kKindGuard: return "evader2-guard";
                case kKindStalker: return "stalker-wander";
                case kKindAisMeleeHome:
                    return "ais-melee-home";
                case kKindAisNest: return "ais-nest";
                case kKindAisSkiff: return "ais-skiff";
                case kKindAisGetTo: return "ais-getto";
                case kKindAisStinger:
                    return "ais-stinger";
                case kKindAisSixgun: return "ais-sixgun";
                case kKindAisSpyHunter:
                    return "ais-spyhunter";
                case kKindAisMantaRay:
                    return "ais-mantaray";
                default: return "none";
            }
        }

        // Contact centre distance: bot size + player
        // size (GET_TO_OBJ butt-up; BotMelee swing/hit
        // gap tests then pass). Pure.
        internal static float ContactDistM(float sizeM)
        {
            return Math.Max(0f, sizeM) + kPlayerSizeM;
        }

        // Braking cap for approach/retreat/return legs
        // (AIMoveTowardsPosition stop-at-end-point
        // shape, AImain.cpp:1747-1770): delivered
        // velocity must be able to stop at the band
        // boundary under the accel cap, else a charge
        // overshoots contact by speed^2/(2a). Pure.
        internal static float BrakingSpeed(float speed,
            float accel, float gapM)
        {
            if (speed <= 0f)
                return 0f;
            if (accel <= 0f || gapM <= 0f)
                return Math.Min(speed, 0.5f);
            float cap = (float)Math.Sqrt(
                2f * accel * gapM) + 0.5f;
            return Math.Min(speed, cap);
        }

        // Dec 29 2026 Jason L1 Tubbs flight: melee
        // charge was gingerly, no swing/burst until
        // contact finally happened (log: 2 swings,
        // 2 bursts, 1 hit in the whole L1 segment).
        // D3 truth: the melee goal is AIG_GET_TO_OBJ,
        // which calls AIMoveTowardsPosition with
        // stop_at_end_point=FALSE (AImain.cpp:4886) --
        // no braking curve at all; the bot charges at
        // GF_SPEED_ATTACK speed (attack_vel_percent x
        // max_velocity, AIDetermineSpeed) and
        // AIMoveTowardsDir scales the accel cap by
        // acc_scale = max(1, scale) (AImain.cpp:
        // 1712-1726). Our BrakingSpeed on the contact
        // approach was invented: Tubbs combat 18 m/s,
        // accel 4 m/s^2 (max_delta_vel 20 x 0.20,
        // D3-true) was capped to sqrt(2*4*gap)+0.5 =
        // 8.1 m/s at 7.3 m gap-to-contact, 4.8 at
        // 2.3 m -- half speed, easing in, exactly
        // Jason's report. The Dec 29 all-bot awaken
        // 120 m exposed it over a long visible
        // approach stock pathfind used to mask.
        // Fix, general by kind: contact-charge kinds
        // (melee-eligible Melee1, AIS melee-home,
        // AIS get-to-obj) approach at full goal
        // speed with no braking cap; band/standoff
        // kinds keep BrakingSpeed (stop-at-band).
        // Pure, offline-verifier driven.
        internal static bool IsContactCharge(int kind,
            bool meleeEligible)
        {
            return (kind == kKindMelee &&
                    meleeEligible) ||
                kind == kKindAisMeleeHome ||
                kind == kKindAisGetTo;
        }

        // Dec 29 2026 bot-behavior audit (Jason: anything
        // else like the Tubbs braking?): every goal leg
        // this driver flies is stop_at_end_point=FALSE
        // in D3 -- GET_TO_OBJ (AImain.cpp:4886, incl.
        // standoff circle_distance script goals),
        // MOVE_RELATIVE outside circle (5056),
        // GUARD_AREA return (4756); retreat/strafe are
        // blend directions at goal speed, no braking
        // curve anywhere. The sqrt braking cap left on
        // band/retreat/home legs after the Tubbs fix
        // was the same invented curve. Full goal speed
        // on every leg; the accel cap (x acc_scale)
        // is the only limiter, exactly as D3. Pure.
        internal static float ChargeSpeed(int kind,
            bool meleeEligible, float speed,
            float accel, float gapM)
        {
            return speed > 0f ? speed : 0f;
        }

        // D3 stop-at-end-point taper, the one braking
        // shape D3 actually has (AImain.cpp:1747-1770,
        // GET_TO_POS/WANDER with circle_distance ~0):
        // linear speed = goal x gap / d_to_stop inside
        // d_to_stop = goal^2 / (accel x acc_scale).
        // Used for wander legs only. Pure.
        internal static float StopTaperSpeed(float speed,
            float normalSpeed, float accel, float gapM)
        {
            if (speed <= 0f)
                return 0f;
            if (accel <= 0f || gapM <= 0f)
                return 0f;
            float dStop = speed * speed /
                (accel * AccelScaleFor(speed,
                                       normalSpeed));
            if (gapM >= dStop)
                return speed;
            return speed * (gapM / dStop) + 0.02f;
        }

        // Goal speed by kind/action (Dec 29 audit):
        // MOVE_RELATIVE goals carry GF_SPEED_ATTACK
        // (Evader1 AIGoal.cpp:1343; Stinger/Sixgun/
        // SpyHunter script classes likewise), so
        // approach, strafe AND the flee band all run
        // at attack speed -- move_away's flee scale
        // argument is dead in D3 (commented out,
        // AImain.cpp:1849-1860; highest_speed comes
        // from the goal flags). Melee1 move-relative
        // has no speed flag = normal. Nest attack is
        // GF_SPEED_ATTACK, Skiff circle-back 1.6x
        // base, guard/stalker/get-to normal. Pure.
        internal static float ApproachSpeedForKind(
            int kind, bool meleeEligible,
            float combatSpeed, float normalSpeed)
        {
            if (kind == kKindMelee)
                return meleeEligible ? combatSpeed
                                     : normalSpeed;
            if (kind == kKindAisMeleeHome ||
                kind == kKindAisNest ||
                kind == kKindAisStinger ||
                kind == kKindAisSixgun ||
                kind == kKindAisSpyHunter)
                return combatSpeed;
            return normalSpeed;
        }

        internal static float StrafeSpeedForKind(
            int kind, bool meleeEligible,
            float combatSpeed, float normalSpeed)
        {
            if (kind == kKindAisStinger ||
                kind == kKindAisSixgun ||
                kind == kKindAisSpyHunter)
                return combatSpeed;
            if (kind == kKindMelee && meleeEligible)
                return combatSpeed;
            return normalSpeed;
        }

        internal static float RetreatSpeedForKind(
            int kind, float combatSpeed,
            float normalSpeed)
        {
            if (kind == kKindAisSkiff)
                return 1.6f * normalSpeed;
            if (kind == kKindAisNest)
                return combatSpeed;
            return normalSpeed;
        }

        // Dodge blend speed (AImain.cpp:4619 +
        // 5085-5095): dodge direction blends with the
        // goal direction and speed is the MAX of the
        // goal and dodge percents, never dodge alone
        // replacing a faster goal. Pure.
        internal static float DodgeGoalSpeed(
            float dodgeSpeed, float goalSpeed)
        {
            return dodgeSpeed > goalSpeed
                ? dodgeSpeed : goalSpeed;
        }

        // AIMoveTowardsDir acc_scale = max(1, scale)
        // where scale = goal speed / max_velocity
        // (attack_vel_percent on a charge). Our
        // combat/normal ratio is that percent
        // (difficulty scalar cancels). Pure.
        internal static float AccelScaleFor(float speed,
            float normalSpeed)
        {
            if (speed <= 0f || normalSpeed <= 0f)
                return 1f;
            float scale = speed / normalSpeed;
            return scale > 1f ? scale : 1f;
        }

        internal static float WanderRadiusM(int kind,
            float circleM, float scale)
        {
            float r;
            if (kind == kKindStalker)
                r = Math.Max(kStalkerWanderD3 * scale,
                             2f * circleM);
            else if (kind == kKindAisNest)
                r = Math.Max(kNestMinRadD3 * scale,
                             2f * circleM);
            else if (kind == kKindAisSkiff)
                r = Math.Max(kSkiffWanderCircleD3 * scale,
                             2f * circleM);
            else
                r = 2f * circleM;
            return Math.Max(0.5f, r);
        }

        internal static float StandoffM(int kind,
            float circleM, float scale)
        {
            if (kind == kKindAisNest)
                return kNestAttackCircleD3 * scale;
            if (kind == kKindAisSkiff)
                return kSkiffAttackCircleD3 * scale;
            return circleM;
        }

        internal static float GetAroundRadiusForKind(
            int kind, float circleM, float scale)
        {
            if (kind == kKindGuard)
                return circleM;
            if (kind == kKindAisNest)
                return kNestAttackCircleD3 * scale;
            if (kind == kKindAisSkiff)
                return kSkiffGetAroundD3 * scale;
            return GetAroundRadiusM(circleM);
        }

        internal static float HomeHoldM(int kind,
            float scale)
        {
            if (kind == kKindAisMeleeHome)
                return kSickleHomeCircleD3 * scale;
            return kGuardHoldD3 * scale;
        }

        // Pure band decision (verifier 1-D delivered
        // displacement/approach/retreat/circle sim).
        // meleeEligible only splits Melee1 charge vs
        // move-relative bands. targetAgeS is seconds
        // since last visible (script 7 s stale rule).
        internal static int DecideAction(int kind,
            bool meleeEligible, float distTarget,
            float circleM, float distHome,
            float targetAgeS, float contactM,
            float standoffM, float getAroundM,
            float homeHoldM)
        {
            switch (kind)
            {
                case kKindEvader:
                case kKindAisCircle:
                    if (distTarget <
                        kFleeBandFactor * circleM)
                        return kActFlee;
                    if (distTarget <= 1.5f * circleM)
                        return kActStrafe;
                    return kActApproach;
                case kKindMelee:
                    if (meleeEligible)
                        return distTarget > contactM
                            ? kActApproach : kActHold;
                    if (distTarget <
                        kFleeBandFactor * circleM)
                        return kActFlee;
                    if (distTarget <= 1.5f * circleM)
                        return kActStrafe;
                    return kActApproach;
                case kKindGuard:
                    // Guard enablers: awareness + last
                    // see <= 25 s (AIGoal.cpp:1325-1326);
                    // a stale ghost position must not
                    // drive retreat.
                    if (distTarget < circleM &&
                        targetAgeS <= 25.0f)
                        return kActRetreat;
                    return distHome > homeHoldM
                        ? kActReturnHome : kActHold;
                case kKindStalker:
                    return kActWander;
                case kKindAisMeleeHome:
                    if (targetAgeS <= kScriptStaleS)
                        return distTarget > contactM
                            ? kActApproach : kActHold;
                    return distHome > homeHoldM
                        ? kActReturnHome : kActHold;
                case kKindAisNest:
                case kKindAisSkiff:
                    if (targetAgeS > kScriptStaleS)
                        return kActWander;
                    if (distTarget < getAroundM)
                        return kActRetreat;
                    if (distTarget > standoffM)
                        return kActApproach;
                    return kind == kKindAisSkiff
                        ? kActStrafe : kActHold;
                case kKindAisGetTo:
                    return distTarget > contactM
                        ? kActApproach : kActHold;
                case kKindAisStinger:
                    // Ranged Evader1 bands far; melee
                    // charge inside 10 m (hurt switch
                    // is StingerMeleeMode, runtime hp
                    // feed is a named earmark).
                    if (distTarget <
                        kStingerMeleeDistM)
                        return distTarget > contactM
                            ? kActApproach : kActHold;
                    if (distTarget >
                        1.5f * circleM)
                        return kActApproach;
                    if (distTarget <
                        kFleeBandFactor * circleM)
                        return kActRetreat;
                    return kActStrafe;
                case kKindAisSixgun:
                    // Dormant until woken (fired/near/
                    // hit notify in D3; stale-target
                    // hold approximates dormant here,
                    // weapon-disable-while-dormant is
                    // a named earmark), then
                    // MOVE_RELATIVE bands.
                    if (targetAgeS > kScriptStaleS)
                        return kActHold;
                    if (distTarget >
                        1.5f * circleM)
                        return kActApproach;
                    if (distTarget <
                        kFleeBandFactor * circleM)
                        return kActRetreat;
                    return kActStrafe;
                case kKindAisSpyHunter:
                    // NORMAL wander unseen; ATTACK
                    // Evader1 bands seen. BOMB_ATTACK
                    // (EMD-hit ticking bomb) is a
                    // named earmark.
                    if (targetAgeS > kScriptStaleS)
                        return kActWander;
                    if (distTarget >
                        1.5f * circleM)
                        return kActApproach;
                    if (distTarget <
                        kFleeBandFactor * circleM)
                        return kActRetreat;
                    return kActStrafe;
                case kKindAisMantaRay:
                    // Squad get-around-obj + wander;
                    // single-bot bands here, squad /
                    // leader formation is a named
                    // earmark (Skiff precedent).
                    if (targetAgeS > kScriptStaleS)
                        return kActWander;
                    if (distTarget < getAroundM)
                        return kActRetreat;
                    if (distTarget > standoffM)
                        return kActApproach;
                    return kActStrafe;
                default:
                    return kActNone;
            }
        }

        internal static bool IsDodgeEligible(
            D3Sidecar.RobotAiRecord ai)
        {
            return ai != null &&
                   ai.DodgePercent.HasValue &&
                   ai.DodgePercent.Value > 0f &&
                   ai.AiFlags.HasValue &&
                   (ai.AiFlags.Value & kAifDodge) != 0 &&
                   ai.DodgeSpeed.HasValue &&
                   ai.DodgeSpeed.Value > 0f &&
                   !SurfaceWalker.IsSurfaceBound(
                       ai.MovementType);
        }

        // Circle distance truth in metres (slice 6):
        // raw circle x scale, no floor/ceiling.
        // D3BotSpeed owns the derivation; this wrapper
        // keeps the slice 2 harness surface.
        internal static float? CircleDistM(
            D3Sidecar.RobotAiRecord ai)
        {
            return D3BotSpeed.CircleM(ai);
        }

        internal static float GetAroundRadiusM(float circleM)
        {
            return kGetAroundFactor * circleM;
        }

        // Level scale recovered per record (D3BotSpeed
        // header: exact fields, then sight rescue,
        // never the clamped-circle ratio).
        internal static float? RecordScale(
            D3Sidecar.RobotAiRecord ai)
        {
            return D3BotSpeed.RecordScale(ai);
        }

        // Acceleration cap m/s^2 (D3BotSpeed).
        internal static float? AccelMps2(
            D3Sidecar.RobotAiRecord ai)
        {
            return D3BotSpeed.AccelMps2(ai);
        }

        // D3 gap distance: centre distance minus bot
        // and player sizes, floored at 0 (AImain
        // dist_to_target_actual). Pure.
        internal static float GapDistM(float centreDistM,
            float botSizeM)
        {
            float gap = centreDistM - Math.Max(0f, botSizeM)
                        - kPlayerSizeM;
            return gap > 0f ? gap : 0f;
        }

        // Effective dodge probability at a difficulty:
        // raw percent x Diff_ai_dodge_percent, clamped.
        internal static float DodgeProbability(
            float rawPercent, int overloadDifficulty)
        {
            float p = rawPercent *
                D3Difficulty.AiDodgePercent(
                    overloadDifficulty);
            if (p < 0f) return 0f;
            if (p > 1f) return 1f;
            return p;
        }

        // AIStatusCircleFrame hysteresis (AImain.cpp:
        // 4028-4048): enter at dist <= circle, exit only
        // at dist > 1.5 x circle. Pure.
        internal static bool NextInCircle(bool inCircle,
            float dist, float circleM)
        {
            if (circleM <= 0f)
                return false;
            if (inCircle)
                return dist <= 1.5f * circleM;
            return dist <= circleM;
        }

        // MOVE_RELATIVE strafe axis block (AImain.cpp
        // 4970-4999): 2 s blocks, phase offset per bot
        // (D3 OBJNUM). Returns 0=+right 1=-right 2=+up
        // 3=-up. Pure.
        // Dec 30 Wave D biased flight (AImain.cpp:
        // 4573-4594 flock height, outdoor + flag only):
        // composite_dir.y halved, band multipliers, then
        // upward bias below min*importance. Pure.
        internal static float BiasedFlightY(float dirY,
            float deltaM, float importance, float minM,
            float maxM)
        {
            float y = dirY * 0.5f;
            if (deltaM < minM)
                y *= y < 0f ? 0.5f : 4.0f;
            else if (deltaM > maxM)
                y *= y < 0f ? 4.0f : 0.5f;
            float maxUp = minM * importance;
            if (maxUp > 0f && deltaM < maxUp)
                y += (1.0f - deltaM / maxUp) * importance;
            return y;
        }

        internal static int StrafeAxis(float time,
                                       int phaseOffset)
        {
            int gtime = (int)time + phaseOffset;
            int block = ((gtime % 8) + 8) % 8;
            return block / 2;
        }

        internal static void Attach(Robot robot,
            D3Sidecar.RobotAiRecord ai, string gname)
        {
            if (robot == null || robot.m_is_guide_bot ||
                ai == null)
                return;
            int kind = GoalKindFor(ai, gname);
            bool goal = kind != kKindNone;
            bool dodge = IsDodgeEligible(ai);
            if (!goal && !dodge)
                return;
            // Circle bands need a scaled circle; script
            // kinds with circle 0 (Seeker) and wander
            // kinds place their bands from scale/home
            // instead. Melee-flagged Melee1 charges to
            // contact and needs no circle either.
            bool needsCircle =
                kind == kKindEvader ||
                kind == kKindAisCircle ||
                kind == kKindGuard ||
                kind == kKindAisStinger ||
                kind == kKindAisSixgun ||
                kind == kKindAisSpyHunter ||
                kind == kKindAisMantaRay ||
                (kind == kKindMelee &&
                 !IsMeleeFlagged(ai));
            if (goal && needsCircle &&
                !CircleDistM(ai).HasValue)
            {
                Debug.Log(kTag + " " + gname +
                    " goal bot with no circle distance;" +
                    " goal driver off (stock stands)" +
                    (dodge ? ", dodge on" : ""));
                goal = false;
                kind = kKindNone;
                if (!dodge)
                    return;
            }
            if (goal && !AccelMps2(ai).HasValue)
            {
                Debug.Log(kTag + " " + gname +
                    " goal bot with no proven accel cap;" +
                    " goal driver off (stock stands)" +
                    (dodge ? ", dodge on" : ""));
                goal = false;
                kind = kKindNone;
                if (!dodge)
                    return;
            }
            EvaderMotion motion =
                robot.GetComponent<EvaderMotion>();
            if (motion == null)
            {
                motion = robot.gameObject
                    .AddComponent<EvaderMotion>();
                motion.Init(robot, gname);
            }
            motion.Configure(ai, goal, dodge, kind);
        }

        // Stock dodge trigger suppression, per bot (see
        // header): Robot.MaybeDodge is the stock trigger
        // and its only global gate is the static
        // RobotManager.AI_dodge_enabled, which must stay
        // true for every non-D3-dodge robot. Skip the
        // stock trigger only where the D3 dodge roll
        // replaces it; fail open to stock on any error.
        [HarmonyPatch(typeof(Robot), "MaybeDodge")]
        internal static class MaybeDodgePatch
        {
            private static bool Prefix(Robot __instance)
            {
                try
                {
                    if (__instance == null)
                        return true;
                    if (ScriptState.IsGhostedRobot(
                            __instance))
                        return false;
                    EvaderMotion motion = __instance
                        .GetComponent<EvaderMotion>();
                    return motion == null ||
                           !motion.DodgeDriven;
                }
                catch
                {
                    return true;
                }
            }
        }
    }

    internal class EvaderMotion : MonoBehaviour
    {
        private static readonly List<EvaderMotion> s_all =
            new List<EvaderMotion>();
        // Private Robot.m_has_seen_player (RelentlessGoblin
        // precedent): D3 awareness > AWARE_BARELY proxy.
        private static readonly FieldInfo s_hasSeenField =
            AccessTools.Field(typeof(Robot),
                              "m_has_seen_player");
        private static bool s_loggedNoSeenField;
        // FPS slice A (Dec 27 2026, ranked 3):
        // Awake_() ran FieldInfo.GetValue + boxing for
        // every evader bot every FixedUpdate. Compiled
        // getter delegate (exact same field read, no
        // awareness latency); falls back to GetValue
        // if emit is unavailable/fails verification.
        private static readonly Func<Robot, bool>
            s_hasSeenGetter = BuildHasSeenGetter();

        private static Func<Robot, bool>
            BuildHasSeenGetter()
        {
            try
            {
                if (s_hasSeenField == null ||
                    s_hasSeenField.FieldType != typeof(bool))
                    return null;
                DynamicMethod dm = new DynamicMethod(
                    "D3HasSeenPlayer", typeof(bool),
                    new Type[] { typeof(Robot) },
                    typeof(EvaderMotion), true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_hasSeenField);
                il.Emit(OpCodes.Ret);
                return (Func<Robot, bool>)dm
                    .CreateDelegate(
                        typeof(Func<Robot, bool>));
            }
            catch
            {
                return null;
            }
        }

        // Pure-ish seam for the offline verifier:
        // true when the compiled getter is in use.
        internal static bool HasSeenGetterCompiled
        {
            get { return s_hasSeenGetter != null; }
        }

        private Robot m_robot;
        private string m_gname;
        private bool m_goal;
        private bool m_suppressGoal;
        private bool m_dodge;
        private float m_circleM;
        private float m_combatSpeed;
        private float m_fleeSpeed;
        private float m_accel;
        private float m_dodgePercent;
        private float m_dodgeSpeed;
        private float m_fovCos;
        private float m_lifePreservation;
        private bool m_biasedFlag;
        private float m_biasedImp, m_biasedMinM,
            m_biasedMaxM;
        private float m_scale;
        private int m_phaseOffset;
        private Vector3 m_targetPos;
        private float m_targetTime = -100f;
        private bool m_hasTarget;
        private Vector3 m_dodgeDir;
        private float m_dodgeTill = -100f;
        private bool m_inCircle;
        private bool m_loggedFail;
        private bool m_loggedDrive;
        // Slice 2 kind state.
        private int m_kind;
        private bool m_meleeEligible;
        private float m_normalSpeed;
        private Vector3 m_homePos;
        private bool m_hasHome;
        private float m_lastSeenTime = -100f;
        private Vector3 m_wanderTarget;
        private float m_wanderTill = -100f;
        private bool m_hasWander;
        // Stock LOS mask (Robot.VisibilityRaycast).
        private const int kLosMask = 67256320;

        internal void Init(Robot robot, string gname)
        {
            m_robot = robot;
            m_gname = gname;
            m_phaseOffset =
                Math.Abs(robot.GetInstanceID()) % 8;
            if (!s_all.Contains(this))
                s_all.Add(this);
        }

        internal void Configure(D3Sidecar.RobotAiRecord ai,
                                bool goal, bool dodge,
                                int kind)
        {
            m_goal = goal;
            m_dodge = dodge;
            m_kind = goal ? kind : EvaderDriver.kKindNone;
            m_meleeEligible =
                EvaderDriver.IsMeleeFlagged(ai);
            // Home = first attach position (placed or
            // matcen spawn); re-apply on Reveal/save
            // must not move guard/nest/sickle home to
            // wherever the bot currently sits.
            if (!m_hasHome && m_robot != null &&
                m_robot.transform != null)
            {
                m_homePos = m_robot.transform.position;
                m_hasHome = true;
            }
            m_biasedFlag = ai.BiasedFlag
                && ai.BiasedImportance.HasValue
                && ai.BiasedMinM.HasValue
                && ai.BiasedMaxM.HasValue;
            if (m_biasedFlag)
            {
                m_biasedImp = ai.BiasedImportance.Value;
                m_biasedMinM = ai.BiasedMinM.Value;
                m_biasedMaxM = ai.BiasedMaxM.Value;
            }
            float? scale = EvaderDriver.RecordScale(ai);
            m_scale = scale.HasValue ? scale.Value : 0f;
            float? accel = EvaderDriver.AccelMps2(ai);
            if (accel.HasValue)
                m_accel = accel.Value;
            int difficulty =
                D3Difficulty.CurrentDifficulty();
            if (goal)
            {
                float? circle = EvaderDriver.CircleDistM(ai);
                m_circleM = circle.HasValue
                    ? D3Difficulty.CircleDist(
                          circle.Value, difficulty)
                    : 0f;
                // Velocity is set directly here, so the
                // D3 scalar applies alone (no stock dl_*
                // in this path). Fallback: RobotAi already
                // difficulty-netted the field; convert it
                // back to the D3 goal velocity.
                float? combatTruth =
                    D3BotSpeed.CombatMps(ai);
                m_combatSpeed = combatTruth.HasValue
                    ? D3Difficulty.EvaderGoalSpeed(
                          combatTruth.Value, difficulty)
                    : D3Difficulty.CombatGoalFromField(
                          m_robot.AI_max_combat_speed,
                          difficulty);
                float? backoffTruth =
                    D3BotSpeed.BackoffMps(ai);
                m_fleeSpeed = backoffTruth.HasValue
                    ? D3Difficulty.EvaderGoalSpeed(
                          Math.Abs(backoffTruth.Value),
                          difficulty)
                    : m_combatSpeed;
                // Normal (GF_SPEED_NORMAL) goal velocity:
                // max_vel x scale, difficulty scalar
                // alone (direct velocity path).
                float? approachTruth =
                    D3BotSpeed.ApproachMps(ai);
                m_normalSpeed = approachTruth.HasValue
                    ? D3Difficulty.EvaderGoalSpeed(
                          approachTruth.Value, difficulty)
                    : m_combatSpeed;
                m_accel = EvaderDriver.AccelMps2(ai).Value;
                EnforceLegality();
            }
            if (dodge)
            {
                m_dodgePercent = ai.DodgePercent.Value;
                float? dodgeTruth =
                    D3BotSpeed.DodgeMps(ai);
                m_dodgeSpeed = D3Difficulty.DodgeGoalSpeed(
                    dodgeTruth.HasValue
                        ? dodgeTruth.Value
                        : ai.DodgeSpeed.Value, difficulty);
                m_fovCos = ai.FovCos.HasValue
                    ? ai.FovCos.Value : -1f;
                m_lifePreservation =
                    ai.LifePreservation.HasValue
                        ? ai.LifePreservation.Value : 0f;
                // Stock dodge trigger is suppressed for
                // this bot by MaybeDodgePatch (per-bot);
                // RobotManager.AI_dodge_enabled is a
                // static global and is never touched.
            }
            Debug.Log(EvaderDriver.kTag + " " + m_gname +
                " attached ai_type=" +
                (ai.AiType.HasValue
                    ? ai.AiType.Value.ToString() : "?") +
                " goal=" + m_goal +
                " kind=" +
                EvaderDriver.KindName(m_kind) +
                " dodge=" + m_dodge +
                " circle_m=" + m_circleM +
                " getaround_m=" +
                EvaderDriver.GetAroundRadiusForKind(
                    m_kind, m_circleM, m_scale) +
                " combat=" + m_combatSpeed +
                " normal=" + m_normalSpeed +
                " accel=" + m_accel +
                " dodge_pct=" + m_dodgePercent +
                " dodge_speed=" + m_dodgeSpeed +
                " diff=" + difficulty);
        }

        // Stock combat modes that contradict Evader goals
        // become illegal; APPROACH/PATHFIND/SEARCHING and
        // the life-preservation RUNAWAY legality RobotAi
        // set stand.
        private void EnforceLegality()
        {
            m_robot.AI_legal_CIRCLE = false;
            m_robot.AI_legal_ZIGZAG = false;
            m_robot.AI_legal_CHARGER = false;
            m_robot.AI_legal_GETBEHIND = false;
            m_robot.AI_legal_ZOOM = false;
            m_robot.AI_legal_CLAW = false;
            m_robot.AI_legal_BACKOFF = false;
        }

        internal bool GoalDriven { get { return m_goal; } }

        // Dec 25 2026: Dallas persistent objective
        // (aAIFlags 64 + ai_set_target building) owns
        // steering; Evader player-circle must not fight
        // it (L5 flight: bots clustered/died slowly,
        // never reached reactors). Dodge still stands.
        internal void SuppressGoal(bool suppress)
        {
            m_suppressGoal = suppress;
        }

        internal bool DodgeDriven { get { return m_dodge; } }

        internal void SetTargetPos(Vector3 pos)
        {
            if (!FiniteVec(pos))
                return;
            m_targetPos = pos;
            m_targetTime = Time.time;
            m_hasTarget = true;
        }

        private bool Awake_()
        {
            if (m_robot == null || m_robot.m_dying ||
                m_robot.m_hp <= 0f ||
                m_robot.AI_robot_no_move ||
                m_robot.m_is_guide_bot)
                return false;
            // Dallas-ghosted: inert, no goal/dodge
            // steering (Dec 23 2026 ghosted mercenaries
            // drove at the player invisibly).
            if (ScriptState.IsGhostedRobot(m_robot))
                return false;
            if (m_robot.AI_mode == AIModeType.ASLEEP ||
                m_robot.AI_mode == AIModeType.DYING)
                return false;
            if (s_hasSeenField == null)
            {
                if (!s_loggedNoSeenField)
                {
                    s_loggedNoSeenField = true;
                    Debug.Log(EvaderDriver.kTag +
                        " m_has_seen_player not found;" +
                        " driver off (fail open, stock" +
                        " stands)");
                }
                return false;
            }
            if (s_hasSeenGetter != null)
                return s_hasSeenGetter(m_robot);
            object v = s_hasSeenField.GetValue(m_robot);
            return v is bool && (bool)v;
        }

        private void FixedUpdate()
        {
            try { FixedUpdateInner(); }
            catch (Exception ex)
            {
                if (!m_loggedFail)
                {
                    m_loggedFail = true;
                    Debug.Log(EvaderDriver.kTag + " " +
                        m_gname + " FixedUpdate failed" +
                        " (fail open, stock stands): " +
                        ex.Message);
                }
                enabled = false;
            }
        }

        private void FixedUpdateInner()
        {
            // Dec 21: NaN-quarantined bot: guard owns it
            // till bounded recovery (ItemNanGuard).
            if (m_robot != null &&
                ItemNanGuard.IsQuarantined(
                    m_robot.GetInstanceID()))
                return;
            if (!Awake_())
                return;
            Rigidbody rb = m_robot.c_rigidbody;
            if (rb == null)
                return;

            Vector3 desired;
            float speed;
            if (Time.time < m_dodgeTill)
            {
                desired = m_dodgeDir;
                speed = EvaderDriver.DodgeGoalSpeed(
                    m_dodgeSpeed,
                    m_goal ? EvaderDriver
                        .ApproachSpeedForKind(
                            m_kind, m_meleeEligible,
                            m_combatSpeed,
                            m_normalSpeed)
                        : 0f);
            }
            else if (m_goal && !m_suppressGoal &&
                     m_kind != EvaderDriver.kKindEvader &&
                     m_kind != EvaderDriver.kKindAisCircle &&
                     !(m_kind == EvaderDriver.kKindMelee &&
                       !m_meleeEligible))
            {
                DriveKind(rb);
                return;
            }
            else if (m_goal && !m_suppressGoal && m_hasTarget &&
                     Time.time - m_targetTime <= 0.5f)
            {
                Vector3 pos = transform.position;
                Vector3 toTarget = m_targetPos - pos;
                float dist = toTarget.magnitude;
                if (dist < 0.01f)
                    return;
                // Slice 6: D3 circle bands are GAP
                // distances (header), with the D3 bot
                // radius; centre dist still steers.
                float gap = EvaderDriver.GapDistM(dist,
                    BotSizeM());
                m_inCircle = EvaderDriver.NextInCircle(
                    m_inCircle, gap, m_circleM);
                if (!m_inCircle)
                {
                    // MOVE_RELATIVE outside circle: toward
                    // the target at attack speed. Visible
                    // only -- not visible, stock pathfind
                    // stands (no straight-line wall wedge).
                    if (!m_robot.TargetVisible())
                        return;
                    desired = toTarget / dist;
                    speed = m_kind ==
                            EvaderDriver.kKindMelee
                        ? m_normalSpeed : m_combatSpeed;
                    Steer(rb, desired, speed,
                          EvaderDriver.AccelScaleFor(
                              speed, m_normalSpeed));
                    return;
                }
                Vector3 dir;
                if (gap < EvaderDriver.kFleeBandFactor *
                           m_circleM)
                {
                    // MOVE_RELATIVE flee band: goal
                    // speed is GF_SPEED_ATTACK for
                    // Evader1, normal for Melee1
                    // (Dec 29 audit, ApproachSpeedForKind
                    // note) -- not flee_vel_percent.
                    dir = -toTarget / dist;
                    speed = m_kind ==
                            EvaderDriver.kKindMelee
                        ? m_normalSpeed : m_combatSpeed;
                }
                else
                {
                    int axis = EvaderDriver.StrafeAxis(
                        Time.time, m_phaseOffset);
                    if (axis == 0)
                        dir = transform.right;
                    else if (axis == 1)
                        dir = -transform.right;
                    else if (axis == 2)
                        dir = transform.up;
                    else
                        dir = -transform.up;
                    speed = m_kind ==
                            EvaderDriver.kKindMelee
                        ? m_normalSpeed : m_combatSpeed;
                }
                // GET_AROUND blend inside 0.55 x circle.
                // Melee1 has no get-around goal.
                float radius =
                    EvaderDriver.GetAroundRadiusM(m_circleM);
                if (m_kind != EvaderDriver.kKindMelee &&
                    gap < radius)
                {
                    Vector3 avoid = AvoidDir(pos, rb);
                    if (avoid != Vector3.zero)
                    {
                        float scale =
                            EvaderDriver.kGetAroundInfluence *
                            (radius - gap) / radius;
                        dir = dir + avoid * scale;
                    }
                }
                if (dir.sqrMagnitude < 0.0001f)
                    return;
                desired = dir.normalized;
            }
            else
            {
                return;
            }

            Steer(rb, desired, speed,
                  EvaderDriver.AccelScaleFor(
                      speed, m_normalSpeed));
        }

        private float BotSizeM()
        {
            // Slice 6: D3 generic radius (latched by
            // D3BotRadius), not collider bounds extents
            // magnitude (sqrt(3) x sphere radius, the
            // old overestimate). Fallback: hitbox sphere
            // world radius, then 0.
            float? size = D3BotRadius.SizeFor(m_robot);
            if (size.HasValue)
                return size.Value;
            foreach (SphereCollider col in
                     GetComponentsInChildren<
                         SphereCollider>(true))
            {
                if (col != null &&
                    D3BotRadius.IsHitboxCollider(
                        col.gameObject.layer, col.isTrigger,
                        col.gameObject.name))
                {
                    Vector3 ls = col.transform.lossyScale;
                    float m = Math.Max(Math.Abs(ls.x),
                        Math.Max(Math.Abs(ls.y),
                                 Math.Abs(ls.z)));
                    return col.radius * m;
                }
            }
            return 0f;
        }

        private bool LosClear(Vector3 from, Vector3 to)
        {
            return !Physics.Linecast(from, to, kLosMask);
        }

        private void HoldSteer(Rigidbody rb)
        {
            // Velocity toward zero under the same accel
            // cap (guard hold / contact hold): stock
            // force must not drift a guard off home.
            if (!FiniteVec(rb.velocity))
            {
                rb.velocity = Vector3.zero;
                return;
            }
            rb.velocity = Vector3.MoveTowards(
                rb.velocity, Vector3.zero,
                m_accel > 0f
                    ? m_accel * Time.fixedDeltaTime
                    : float.MaxValue);
        }

        private Vector3 StrafeDir()
        {
            int axis = EvaderDriver.StrafeAxis(
                Time.time, m_phaseOffset);
            if (axis == 0) return transform.right;
            if (axis == 1) return -transform.right;
            if (axis == 2) return transform.up;
            return -transform.up;
        }

        private void PickWanderTarget(Vector3 pos)
        {
            float radius = EvaderDriver.WanderRadiusM(
                m_kind, m_circleM, m_scale);
            Vector3 home = m_hasHome ? m_homePos : pos;
            for (int i = 0; i < 5; i++)
            {
                Vector3 dir = UnityEngine.Random
                    .insideUnitSphere;
                if (m_kind == EvaderDriver.kKindAisNest)
                    dir.y *= 0.3f;
                if (dir.sqrMagnitude < 0.0001f)
                    dir = transform.right;
                dir.Normalize();
                float r = radius *
                    (1f - 0.15f * i) *
                    (0.4f + 0.6f *
                     UnityEngine.Random.value);
                Vector3 cand = home + dir * r;
                if (LosClear(pos, cand) || i == 4)
                {
                    m_wanderTarget = cand;
                    m_hasWander = true;
                    float leg = Vector3.Distance(
                        pos, cand);
                    float spd = Math.Max(
                        m_normalSpeed, 0.5f);
                    m_wanderTill = Time.time +
                        leg / spd * 1.5f + 2f;
                    return;
                }
            }
        }

        private void DriveWander(Rigidbody rb,
                                 Vector3 pos)
        {
            if (!m_hasWander ||
                Time.time >= m_wanderTill ||
                Vector3.Distance(pos, m_wanderTarget) <
                    1.0f)
                PickWanderTarget(pos);
            Vector3 to = m_wanderTarget - pos;
            if (to.sqrMagnitude < 0.0001f)
            {
                HoldSteer(rb);
                return;
            }
            Steer(rb, to.normalized,
                  EvaderDriver.StopTaperSpeed(
                      m_normalSpeed, m_normalSpeed,
                      m_accel, to.magnitude - 0.5f));
        }

        // Slice 2 kind dispatch. DecideAction is the
        // pure band oracle; this maps action to a
        // velocity under the accel cap. Approach legs
        // are visible-only (not visible = stock
        // pathfind stands, Evader precedent); home /
        // wander legs are linecast-checked at pick
        // time, return-home also steers when near
        // home so a door frame cannot strand a guard.
        private void DriveKind(Rigidbody rb)
        {
            Vector3 pos = transform.position;
            bool visible = false;
            try { visible = m_robot.TargetVisible(); }
            catch { visible = false; }
            if (visible)
                m_lastSeenTime = Time.time;
            float age = Time.time - m_lastSeenTime;
            Vector3 target = m_hasTarget
                ? m_targetPos : pos;
            Vector3 toTarget = target - pos;
            float dist = toTarget.magnitude;
            float distHome = m_hasHome
                ? Vector3.Distance(pos, m_homePos) : 0f;
            // Dec 29 audit: D3 band distances are GAP
            // distances (dist_to_target_actual =
            // centre - bot size - target size,
            // AImain.cpp:3901); DriveKind decided on
            // centre distance, so every band flipped
            // one bot+player radius early. Contact
            // is gap <= 0.
            float gap = EvaderDriver.GapDistM(dist,
                BotSizeM());
            float contact = 0f;
            float standoff = EvaderDriver.StandoffM(
                m_kind, m_circleM, m_scale);
            float getAround =
                EvaderDriver.GetAroundRadiusForKind(
                    m_kind, m_circleM, m_scale);
            float hold = EvaderDriver.HomeHoldM(
                m_kind, m_scale);
            int act = EvaderDriver.DecideAction(
                m_kind, m_meleeEligible, gap, m_circleM,
                distHome, age, contact, standoff,
                getAround, hold);
            switch (act)
            {
                case EvaderDriver.kActApproach:
                {
                    if (!visible || dist < 0.01f)
                        return;
                    float approachSpeed =
                        ApproachSpeedForKind();
                    Steer(rb, toTarget / dist,
                          EvaderDriver.ChargeSpeed(
                              m_kind, m_meleeEligible,
                              approachSpeed,
                              m_accel, gap),
                          EvaderDriver.AccelScaleFor(
                              approachSpeed,
                              m_normalSpeed));
                    return;
                }
                case EvaderDriver.kActRetreat:
                    if (dist < 0.01f)
                    {
                        HoldSteer(rb);
                        return;
                    }
                    float retreatSpeed =
                        RetreatSpeedForKind();
                    Steer(rb, -toTarget / dist,
                          retreatSpeed,
                          EvaderDriver.AccelScaleFor(
                              retreatSpeed,
                              m_normalSpeed));
                    return;
                case EvaderDriver.kActReturnHome:
                {
                    Vector3 toHome = m_homePos - pos;
                    if (toHome.sqrMagnitude < 0.0001f)
                    {
                        HoldSteer(rb);
                        return;
                    }
                    if (!LosClear(pos, m_homePos) &&
                        distHome > 2f * Math.Max(
                            m_circleM, hold))
                        return;
                    Steer(rb, toHome.normalized,
                          m_normalSpeed);
                    return;
                }
                case EvaderDriver.kActWander:
                    DriveWander(rb, pos);
                    return;
                case EvaderDriver.kActStrafe:
                {
                    float strafeSpeed =
                        EvaderDriver.StrafeSpeedForKind(
                            m_kind, m_meleeEligible,
                            m_combatSpeed,
                            m_normalSpeed);
                    Steer(rb, StrafeDir(), strafeSpeed,
                          EvaderDriver.AccelScaleFor(
                              strafeSpeed,
                              m_normalSpeed));
                    return;
                }
                case EvaderDriver.kActHold:
                    HoldSteer(rb);
                    return;
                default:
                    return;
            }
        }

        private float ApproachSpeedForKind()
        {
            return EvaderDriver.ApproachSpeedForKind(
                m_kind, m_meleeEligible,
                m_combatSpeed, m_normalSpeed);
        }

        private float RetreatSpeedForKind()
        {
            return EvaderDriver.RetreatSpeedForKind(
                m_kind, m_combatSpeed, m_normalSpeed);
        }

        private static bool FiniteVec(Vector3 v)
        {
            return !(float.IsNaN(v.x) ||
                     float.IsInfinity(v.x) ||
                     float.IsNaN(v.y) ||
                     float.IsInfinity(v.y) ||
                     float.IsNaN(v.z) ||
                     float.IsInfinity(v.z));
        }

        private void Steer(Rigidbody rb, Vector3 desired,
                           float speed,
                           float accelScale = 1f)
        {
            if (!m_loggedDrive)
            {
                m_loggedDrive = true;
                Debug.Log(EvaderDriver.kTag + " " + m_gname +
                    " driving (first goal/dodge steer)");
            }
            // AIMoveTowardsDir: velocity toward goal
            // velocity, delta capped by accel x frametime.
            // Stock Robot.FixedUpdate AddForce + rigidbody
            // drag act on the same body; they do not
            // overwrite this velocity (verified in the
            // decompile, Dec 16 2026).
            // NaN firewall (Dec 16 2026 crash flight): a
            // non-finite desired/velocity must never be
            // written back into the rigidbody.
            if (!FiniteVec(desired) || !FiniteVec(rb.velocity))
            {
                rb.velocity = Vector3.zero;
                return;
            }
            // Dec 30 Wave D biased flight: outdoor
            // height-band steering. Ground = downward
            // raycast; no hit within 200 m = no terrain
            // reference, bias stands down (D3 outside
            // rooms only; indoor floor hits far below
            // max band still apply band math, named).
            if (m_biasedFlag && desired.sqrMagnitude
                    > 0.0001f)
            {
                RaycastHit groundHit;
                if (Physics.Raycast(transform.position,
                        Vector3.down, out groundHit, 200f,
                        kLosMask))
                {
                    float delta = groundHit.distance
                        - BotSizeM();
                    desired.y = EvaderDriver
                        .BiasedFlightY(desired.y, delta,
                            m_biasedImp, m_biasedMinM,
                            m_biasedMaxM);
                    if (desired.sqrMagnitude > 0.0001f)
                        desired = desired.normalized;
                }
            }
            // Dec 30 Wave C avoid-friends/walls: D3
            // AiGoalAvoid class blended into every goal
            // steer (was target-only get-around).
            // Friends: push away from other robots
            // inside combined size + 1 m. Walls: ray
            // ahead along desired; deflect along the
            // hit normal scaled by closeness. Pure
            // weights below, harness-checked.
            desired = BlendAvoid(desired,
                transform.position, BotSizeM());
            Vector3 goalVel = desired * speed;
            float accScale = accelScale > 1f
                ? accelScale : 1f;
            rb.velocity = Vector3.MoveTowards(
                rb.velocity, goalVel,
                m_accel > 0f
                    ? m_accel * accScale *
                      Time.fixedDeltaTime
                    : float.MaxValue);
        }


        // Pure (verifier): avoid weight 0 at/after
        // radius, 1 at contact.
        internal static float AvoidWeight(float distM,
            float radiusM)
        {
            if (radiusM <= 0f || distM >= radiusM)
                return 0f;
            if (distM <= 0f) return 1f;
            return 1f - distM / radiusM;
        }
        private Vector3 BlendAvoid(Vector3 desired,
            Vector3 pos, float mySizeM)
        {
            try
            {
                Vector3 push = Vector3.zero;
                foreach (Robot other in
                         RobotAi.AllRobotsCached())
                {
                    if (other == null ||
                        other == m_robot ||
                        other.m_is_guide_bot)
                        continue;
                    Vector3 d = pos -
                        other.transform.position;
                    float dist = d.magnitude;
                    float radius = mySizeM + 1.5f;
                    float w = AvoidWeight(dist, radius);
                    if (w > 0f && dist > 0.001f)
                        push += d / dist * w;
                }
                RaycastHit hit;
                float lookM = mySizeM + 2f;
                if (Physics.Raycast(pos, desired, out hit,
                        lookM, kLosMask))
                {
                    float w = AvoidWeight(hit.distance,
                        lookM);
                    push += hit.normal * w;
                }
                if (push.sqrMagnitude < 0.0001f)
                    return desired;
                Vector3 blended = desired + push;
                return blended.sqrMagnitude < 0.0001f
                    ? desired : blended.normalized;
            }
            catch (Exception) { return desired; }
        }

        // AiGoalAvoid (AImain.cpp:4075-4120) against the
        // target, relative velocity bot - player.
        private Vector3 AvoidDir(Vector3 pos, Rigidbody rb)
        {
            Vector3 toAvoid = m_targetPos - pos;
            Vector3 playerVel = Vector3.zero;
            PlayerShip ship = GameManager.m_player_ship;
            if (ship != null && ship.c_rigidbody != null)
                playerVel = ship.c_rigidbody.velocity;
            Vector3 mdir = rb.velocity - playerVel;
            if (Mathf.Abs(mdir.x) < 0.1f &&
                Mathf.Abs(mdir.y) < 0.1f &&
                Mathf.Abs(mdir.z) < 0.1f)
                return -toAvoid.normalized;
            mdir = mdir.normalized;
            float temp = Vector3.Dot(mdir, toAvoid);
            if (temp <= 0f)
                return -toAvoid.normalized;
            Vector3 vtemp = -(toAvoid - temp * mdir);
            float radius =
                EvaderDriver.GetAroundRadiusM(m_circleM);
            // D3 quirk kept: vtemp is not normalized here.
            Vector3 apnt = m_targetPos + radius * vtemp;
            Vector3 adir = apnt - pos;
            if (adir.sqrMagnitude < 0.0001f)
                return Vector3.zero;
            return adir.normalized;
        }

        // Player fired a projectile: D3 dodge roll for
        // every eligible bot (AImain.cpp:3043-3064).
        internal static void OnPlayerFired(Vector3 projPos,
                                           Vector3 projVel)
        {
            s_all.RemoveAll(m => m == null);
            foreach (EvaderMotion m in s_all)
            {
                try { m.TryDodge(projPos, projVel); }
                catch (Exception ex)
                {
                    if (!m.m_loggedFail)
                    {
                        m.m_loggedFail = true;
                        Debug.Log(EvaderDriver.kTag + " " +
                            m.m_gname + " dodge failed" +
                            " (fail open): " + ex.Message);
                    }
                }
            }
        }

        private void TryDodge(Vector3 projPos,
                              Vector3 projVel)
        {
            if (!m_dodge || Time.time < m_dodgeTill ||
                !Awake_())
                return;
            float p = EvaderDriver.DodgeProbability(
                m_dodgePercent,
                D3Difficulty.CurrentDifficulty());
            if (UnityEngine.Random.value >= p)
                return;
            Vector3 pos = transform.position;
            if (!FiniteVec(pos) || !FiniteVec(projPos) ||
                !FiniteVec(projVel))
                return;
            // D3 FOV check: vec to target vs facing.
            Vector3 toPlayer = projPos - pos;
            if (toPlayer.sqrMagnitude > 0.0001f &&
                Vector3.Dot(toPlayer.normalized,
                            transform.forward) < m_fovCos)
                return;
            // compute_dodge_dir (AImain.cpp:1870-1929),
            // distances in metres (D3 units x scale via
            // the bot's own circle scale when goal-driven;
            // dodge-only bots use the same 5-unit floor
            // at the record scale stored in m_circleM,
            // else the unscaled floor is skipped and the
            // size term governs when scale is unknown).
            Vector3 vecToObj = pos - projPos;
            if (projVel.sqrMagnitude < 0.0001f)
                return;
            Vector3 motion = projVel.normalized;
            float proj = Vector3.Dot(motion, vecToObj);
            if (proj <= 0f)
                return;
            Vector3 dpoint = projPos + proj * motion;
            Vector3 dodgeVec = pos - dpoint;
            float closest = dodgeVec.magnitude;
            float botRadius = BotSizeM();
            float maxDist = Math.Max(
                EvaderDriver.kDodgeSizeMultiplier * botRadius,
                EvaderDriver.kMinDodgeDistD3 * m_scale);
            if (closest > maxDist)
                return;
            m_dodgeDir = closest > 0.0001f
                ? dodgeVec / closest
                : transform.right;
            m_dodgeTill = Time.time + 1.0f +
                UnityEngine.Random.value *
                3.0f * m_lifePreservation;
            Debug.Log(EvaderDriver.kTag + " " + m_gname +
                " dodge roll passed p=" + p +
                " closest=" + closest +
                " till=+" + (m_dodgeTill - Time.time) + "s");
        }

        private void OnDestroy()
        {
            s_all.Remove(this);
        }
    }

    // Target carrier: m_target_pos is private; the
    // UpdateTargetInfo postfix is the carrier
    // (SwatterAim precedent). No-op without a component.
    [HarmonyPatch(typeof(Robot), "UpdateTargetInfo")]
    internal static class EvaderUpdateTargetInfoPatch
    {
        private static void Postfix(Robot __instance,
                                    Vector3 ___m_target_pos)
        {
            try
            {
                if (__instance == null)
                    return;
                EvaderMotion m =
                    __instance.GetComponent<EvaderMotion>();
                if (m != null)
                    m.SetTargetPos(___m_target_pos);
            }
            catch (Exception ex)
            {
                Debug.Log(EvaderDriver.kTag +
                    " UpdateTargetInfo postfix failed" +
                    " (fail open): " + ex.Message);
            }
        }
    }

    // Mode-selection replacement: a goal-driven Evader
    // never enters the stock combat modes its D3 goals
    // replace; redirect to APPROACH (stock navigation
    // closes to circle distance, then the driver owns
    // movement). CHARGER has a legality flag but no
    // AIModeType member (compile-proven), so legality
    // alone covers it. All other transitions pass.
    [HarmonyPatch(typeof(Robot), "set_AI_mode")]
    internal static class EvaderSetAiModePatch
    {
        private static void Prefix(Robot __instance,
                                   ref AIModeType mode)
        {
            try
            {
                if (__instance == null ||
                    __instance.m_dying)
                    return;
                EvaderMotion m =
                    __instance.GetComponent<EvaderMotion>();
                if (m == null || !m.GoalDriven)
                    return;
                if (mode == AIModeType.CIRCLE ||
                    mode == AIModeType.ZIGZAG ||
                    mode == AIModeType.GETBEHIND ||
                    mode == AIModeType.ZOOM ||
                    mode == AIModeType.CLAW ||
                    mode == AIModeType.BACKOFF ||
                    mode == AIModeType.COWARD ||
                    mode == AIModeType.SNIPER ||
                    mode == AIModeType.AMBUSH)
                    mode = AIModeType.APPROACH;
            }
            catch (Exception ex)
            {
                Debug.Log(EvaderDriver.kTag +
                    " set_AI_mode prefix failed" +
                    " (fail open): " + ex.Message);
            }
        }
    }

    // Player projectile fired: D3 dodge notify.
    [HarmonyPatch(typeof(Projectile), "Fire")]
    internal static class EvaderProjectileFirePatch
    {
        private static void Postfix(Projectile __instance,
                                    GameObject owner,
                                    ProjTeam team)
        {
            try
            {
                if (__instance == null ||
                    team != ProjTeam.PLAYER)
                    return;
                Vector3 vel = __instance.c_rigidbody != null
                    ? __instance.c_rigidbody.velocity
                    : Vector3.zero;
                EvaderMotion.OnPlayerFired(
                    __instance.transform.position, vel);
            }
            catch (Exception ex)
            {
                Debug.Log(EvaderDriver.kTag +
                    " Projectile.Fire postfix failed" +
                    " (fail open): " + ex.Message);
            }
        }
    }
}
