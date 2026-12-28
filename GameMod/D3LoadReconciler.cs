using System;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3LoadReconciler.cs -- definitive save/load identity
    // reconciler (Jason, Dec 28 2026: loading a save gave
    // stock Overload bots, e.g. L4 past the trains; only a
    // fresh level start could be trusted).
    //
    // PROVEN MECHANISM (live DLL 99461A73 = c6487a7; logs
    // output_log_20261227_223844 L4 load + 20261228_085629
    // L6 loads): stock deserialize respawns transient robots
    // from the STOCK prefab table. D3SaveState.
    // ApplyObjectMappingTags then renames each respawned bot
    // to its saved D3 prefab name (go.name = tag.PrefabName)
    // BEFORE D3SaveRobotIdentity.RestoreOne runs.
    // DecideRestore treated "live name == saved prefab name"
    // as proof of a D3 body, so every restore decided
    // already-d3 and the poc carrier graft NEVER ran:
    // L4 140/140 already-d3, 0 grafted; L6 74/74, 0 grafted.
    // The only bodies regained were per-gname models via
    // BotWeapons.ForceLatchSaveLoad -> RobotBodyGraft, and
    // RobotGraftData covers only a subset of gnames (L4:
    // Sewer*/nomad*/old scratch/Blackpyro regrafted;
    // Tubbs/Sickle/Stinger/RAS1/Squidnew/D3bot20/Swatter/
    // Scrubber/Thiefbot/Inspectorgadget/Pest stayed stock).
    // A name is not a body. Fresh start dresses placed bots
    // because the .sp places the poc carrier (direct child
    // "body" with moving_sm rig); save-load must reapply
    // that dressing explicitly, for every entity, by
    // inspecting the actual body -- never the name.
    //
    // FIX (general, no level literals, idempotent):
    //  1. BodyDressed(robot): true only when a real D3 body
    //     is present -- D3GnameBody (per-gname graft),
    //     D3MatcenBody/D3SquidBody (poc carrier graft), or
    //     the placed poc carrier (direct child "body").
    //  2. ReconcileRobot: if undressed, graft the poc
    //     carrier named by the save/tag (matcen-validated
    //     GraftD3Body), THEN force-latch weapons/AI/HP/
    //     sounds under the gname (per-gname graft then
    //     hides the poc carrier exactly as on a fresh
    //     placed bot). Rename to the D3 prefab name last.
    //  3. SweepUndressed(why): whole-scene pass over tagged
    //     robots (D3EntityTag gname known) that are still
    //     undressed -- catches bots the saved-set matcher
    //     missed, window expiry, death reload, late bind.
    //     Runs from D3Rebind re-assert (CompleteGameLoad /
    //     late bind) and is safe to run repeatedly: dressed
    //     bots are skipped by inspection.
    // Fail-open everywhere: a bot that cannot be dressed
    // stays stock, one log line says why, load never blocks.
    internal static class D3LoadReconciler
    {
        internal const string kTag = "[D3Reconcile]";

        // Pure decision (offline-harness driven).
        //   2 = graft poc carrier + latch
        //   1 = body present: latch only
        //   0 = leave alone (guidebot / no prefab identity)
        // NOTE: liveName/savedName equality is deliberately
        // NOT an input to the body decision -- the Dec 28
        // bug was exactly that inference (ObjectMapping
        // rename masked the stock respawn).
        internal static int DecideBody(bool isGuideBot,
            bool hasPrefabIdentity, bool hasGnameGraft,
            bool hasCarrierGraft, bool hasPlacedBody)
        {
            if (isGuideBot || !hasPrefabIdentity)
                return 0;
            if (hasGnameGraft || hasCarrierGraft ||
                hasPlacedBody)
                return 1;
            return 2;
        }

        internal static bool HasPlacedBody(Robot robot)
        {
            if (robot == null || robot.transform == null)
                return false;
            for (int i = 0; i < robot.transform.childCount;
                 i++)
            {
                Transform child =
                    robot.transform.GetChild(i);
                if (child != null &&
                    MatcenD3BotFix.IsPocBodyName(child.name))
                    return true;
            }
            return false;
        }

        internal static bool BodyDressed(Robot robot)
        {
            return robot != null &&
                (RobotBodyGraft.HasBody(robot) ||
                 MatcenD3BotFix.HasGraft(robot) ||
                 HasPlacedBody(robot));
        }

        // Dress one robot to fresh-start equivalence.
        // prefabName: D3 poc prefab (entity_enemy_*) or
        // null to derive from robot type. gname may be null
        // (body still grafts; consumers stay stock, logged).
        // savedHp < 0 = keep current HP.
        // Returns a short body-result token for logs.
        internal static string ReconcileRobot(Robot robot,
            string prefabName, string gname, float savedHp,
            out bool weapons, out bool ai, out bool hp,
            out bool sounds)
        {
            weapons = ai = hp = sounds = false;
            if (robot == null || robot.gameObject == null)
                return "no-robot";
            string prefab = prefabName;
            if (string.IsNullOrEmpty(prefab))
                prefab = MatcenD3BotFix.PrefabNameFor(
                    robot.robot_type);
            int decision = DecideBody(robot.m_is_guide_bot,
                !string.IsNullOrEmpty(prefab),
                RobotBodyGraft.HasBody(robot),
                MatcenD3BotFix.HasGraft(robot),
                HasPlacedBody(robot));
            if (decision == 0)
                return "skipped";
            string body = "already-d3";
            if (decision == 2)
            {
                GameObject poc;
                if (!MatcenD3BotFix.TryGetPrefab(prefab,
                        out poc) &&
                    !MatcenD3BotFix.TryGetPrefab(
                        MatcenD3BotFix.PrefabNameFor(
                            robot.robot_type), out poc))
                {
                    body = "no-prefab";
                    Debug.Log(kTag + " no poc prefab " +
                        prefab + " for " +
                        (gname ?? robot.gameObject.name) +
                        " -- stock body stands, consumers " +
                        "still latched");
                }
                else
                {
                    string fail;
                    MatcenD3BotFix.GraftCounts? g =
                        MatcenD3BotFix.GraftD3Body(robot, poc,
                            out fail);
                    body = g.HasValue
                        ? "grafted renderers=" +
                          g.Value.renderers +
                          " hidden_stock=" +
                          g.Value.hiddenBody
                        : "graft-failed:" + fail;
                    if (!g.HasValue)
                        Debug.Log(kTag + " poc graft failed " +
                            "for " + (gname ?? prefab) +
                            ": " + fail +
                            " -- stock body stands");
                }
            }
            // Rename AFTER the body decision so the next
            // save carries D3 identity, and so no future
            // reader mistakes the name for the body.
            try { robot.gameObject.name = prefab; }
            catch (Exception) { }
            if (!string.IsNullOrEmpty(gname))
            {
                try
                {
                    weapons = BotWeapons.ForceLatchSaveLoad(
                        robot, gname);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " weapons latch " +
                        "failed: " + ex.Message);
                }
                try
                {
                    ai = RobotAi.ForceApplySaveLoad(robot,
                        gname);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " ai apply failed: " +
                        ex.Message);
                }
                try
                {
                    hp = RobotHp.ForceRestoreSaveLoad(robot,
                        gname, savedHp >= 0f ? savedHp
                            : robot.m_hp);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " hp restore failed: " +
                        ex.Message);
                }
                try
                {
                    sounds = DoorBotSounds
                        .ForceLatchSaveLoad(robot, gname);
                }
                catch (Exception ex)
                {
                    Debug.Log(kTag + " sounds latch " +
                        "failed: " + ex.Message);
                }
            }
            // Post-condition, by inspection not by name.
            if (!BodyDressed(robot) && body == "already-d3")
                body = "undressed-after";
            return body;
        }

        // Whole-scene sweep: every tagged, non-guidebot
        // robot still wearing a stock body gets dressed.
        // Idempotent; dressed bots cost one child scan.
        internal static void SweepUndressed(string why)
        {
            try
            {
                if (GameplayManager.IsMultiplayer)
                    return;
                D3Sidecar.SidecarData data = D3Sidecar.Get();
                if (data == null)
                    return;
                Robot[] live = Resources
                    .FindObjectsOfTypeAll<Robot>();
                if (live == null)
                    return;
                int scanned = 0, dressed = 0, grafted = 0,
                    failed = 0;
                foreach (Robot robot in live)
                {
                    try
                    {
                        if (robot == null ||
                            robot.gameObject == null ||
                            robot.gameObject.scene.name ==
                                null ||
                            robot.m_is_guide_bot ||
                            robot.transform == null)
                            continue;
                        D3EntityTag tag = robot.gameObject
                            .GetComponent<D3EntityTag>();
                        if (tag == null ||
                            string.IsNullOrEmpty(tag.Gname))
                            continue;
                        scanned++;
                        if (BodyDressed(robot))
                        {
                            dressed++;
                            continue;
                        }
                        bool w, a, h, s;
                        string body = ReconcileRobot(robot,
                            tag.PrefabName, tag.Gname,
                            tag.SaveHp, out w, out a, out h,
                            out s);
                        if (BodyDressed(robot))
                        {
                            grafted++;
                            Debug.Log(kTag + " sweep " + why +
                                " dressed " + tag.Gname +
                                " body=" + body +
                                " weapons=" + w + " ai=" + a +
                                " hp=" + h + " sounds=" + s);
                        }
                        else
                        {
                            failed++;
                            Debug.Log(kTag + " sweep " + why +
                                " STILL UNDRESSED " +
                                tag.Gname + " body=" + body);
                        }
                    }
                    catch (Exception) { failed++; }
                }
                if (scanned > 0)
                    Debug.Log(kTag + " sweep " + why +
                        " level=" + data.LevelTag +
                        " tagged=" + scanned +
                        " alreadyDressed=" + dressed +
                        " newlyGrafted=" + grafted +
                        " failed=" + failed);
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " sweep failed (fail " +
                    "open): " + ex.Message);
            }
        }
    }
}
