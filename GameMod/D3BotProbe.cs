using System;
using System.Collections.Generic;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // Diagnostic earmark (Dec 17 2026, L2 14:15 flight):
    // a few late-level bots were visible but unhittable,
    // flying through stuff, some dumb/not moving, while most
    // bots behaved. The flight log cannot identify them:
    // first-hit lines carry no instance/position, matcen
    // spawns were zero, and no exception fired. This probe
    // logs, every 10 s, every robot within 70 m of the
    // player with the exact state that separates the
    // hypotheses: activeSelf (relevance), enabled colliders
    // + layers (unhittable), enabled renderers (visible),
    // velocity (dumb/stuck), hp and segment. A visible bot
    // with zero enabled non-trigger colliders is flagged
    // UNHITTABLE-VISIBLE in the summary line. Remove once
    // the class is proven and fixed (open until then).
    //
    // Dec 17 2026 evening fix: the first probe flight
    // (14:37-15:20 CT) logged 251 summaries, every one
    // active=0 inactive=0 nearLogged=0, while 91 bots took
    // first hits -- RobotManager.m_master_robot_list was
    // empty in SP. Enumerate like ItemNanGuard/BotWeapons
    // (FindObjectsOfType<Robot>) and log the master-list
    // count beside it so the empty list stays visible.
    // Same census now also logs items within 15 m
    // (ungrabbable key/globe report, same flight): type,
    // dist, activeSelf, item.enabled, trigger colliders
    // on/total, renderers on/total, graft child present.
    // A visible item with no enabled trigger is flagged
    // UNGRABBABLE-VISIBLE.
    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    public static class D3BotProbeStartLevel
    {
        static void Postfix()
        {
            try { D3BotProbe.EnsureDriver(); }
            catch (Exception ex)
            {
                Debug.Log("[D3BotProbe] driver create failed: " +
                    ex.Message);
            }
        }
    }

    public static class D3BotProbe
    {
        private static GameObject s_driver;

        internal static void EnsureDriver()
        {
            if (s_driver != null)
                return;
            s_driver = new GameObject("D3BotProbeDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<D3BotProbeDriver>();
        }
    }

    public class D3BotProbeDriver : MonoBehaviour
    {
        private const float kWindowS = 10f;
        private const float kNearM = 70f;
        // FPS slice A: census offset +5 s from the
        // [D3Fps] 10 s window so the two diagnostic
        // censuses never stack on one frame.
        private float m_next = -1f;

        private void Update()
        {
            // No menu census (Dec 22 session leak).
            if (!LevelSession.InGameplay())
                return;
            if (m_next < 0f)
                m_next = Time.unscaledTime + 5f;
            if (Time.unscaledTime < m_next)
                return;
            m_next = Time.unscaledTime + kWindowS;
            try { Census(); }
            catch (Exception ex)
            {
                Debug.Log("[D3BotProbe] census failed: " +
                    ex.Message);
            }
        }

        private static void Census()
        {
            PlayerShip ship = GameManager.m_player_ship;
            if (ship == null)
                return;
            Robot[] robots =
                UnityEngine.Object.FindObjectsOfType<Robot>();
            int masterCount =
                RobotManager.m_master_robot_list != null
                    ? RobotManager.m_master_robot_list.Count
                    : -1;
            Vector3 pp = ship.transform.position;
            int active = 0, inactive = 0, unhittable = 0;
            int near = 0;
            foreach (Robot r in robots)
            {
                if (r == null || r.m_is_guide_bot)
                    continue;
                bool act = r.gameObject.activeSelf;
                if (act) active++; else inactive++;
                int colOn = 0, colTot = 0;
                string layers = "";
                foreach (Collider c in
                    r.GetComponentsInChildren<Collider>(true))
                {
                    if (c == null || c.isTrigger)
                        continue;
                    colTot++;
                    if (c.enabled)
                    {
                        colOn++;
                        layers += c.gameObject.layer + ",";
                    }
                }
                int renOn = 0, renTot = 0;
                foreach (Renderer mr in
                    r.GetComponentsInChildren<Renderer>(true))
                {
                    if (mr == null)
                        continue;
                    renTot++;
                    if (mr.enabled)
                        renOn++;
                }
                bool bad = act && renOn > 0 && colOn == 0;
                if (bad)
                    unhittable++;
                Vector3 pos = r.transform.position;
                float dist = Vector3.Distance(pp, pos);
                if (dist > kNearM && !bad)
                    continue;
                near++;
                if (near > 24)
                    continue;
                Vector3 vel = r.c_rigidbody != null
                    ? r.c_rigidbody.velocity : Vector3.zero;
                Debug.Log("[D3BotProbe] " + r.name +
                    " type=" + r.robot_type +
                    " pos=(" + pos.x.ToString("F1") + "," +
                    pos.y.ToString("F1") + "," +
                    pos.z.ToString("F1") + ")" +
                    " dist=" + dist.ToString("F1") +
                    " seg=" + r.SegmentIndex +
                    " active=" + act +
                    " colliders=" + colOn + "/" + colTot +
                    " layers=[" + layers + "]" +
                    " renderers=" + renOn + "/" + renTot +
                    " hp=" + r.m_hp.ToString("F0") +
                    " vel=" + vel.magnitude.ToString("F2") +
                    (bad ? " UNHITTABLE-VISIBLE" : ""));
            }
            Debug.Log("[D3BotProbe] summary player=(" +
                pp.x.ToString("F0") + "," +
                pp.y.ToString("F0") + "," +
                pp.z.ToString("F0") + ")" +
                " playerSeg=" + ship.SegmentIndex +
                " robots active=" + active +
                " inactive=" + inactive +
                " unhittableVisible=" + unhittable +
                " nearLogged=" + Math.Min(near, 24) +
                " masterList=" + masterCount);
            ItemCensus(pp);
        }

        private static void ItemCensus(Vector3 pp)
        {
            if (Item.m_ItemList == null)
                return;
            int logged = 0, ungrabbable = 0;
            foreach (Item item in Item.m_ItemList.ToArray())
            {
                if (item == null || item.transform == null)
                    continue;
                Vector3 pos = item.transform.position;
                float dist = Vector3.Distance(pp, pos);
                int trigOn = 0, trigTot = 0;
                foreach (Collider c in
                    item.GetComponentsInChildren<Collider>(true))
                {
                    if (c == null || !c.isTrigger)
                        continue;
                    trigTot++;
                    if (c.enabled)
                        trigOn++;
                }
                int renOn = 0, renTot = 0;
                foreach (Renderer mr in
                    item.GetComponentsInChildren<Renderer>(true))
                {
                    if (mr == null)
                        continue;
                    renTot++;
                    if (mr.enabled)
                        renOn++;
                }
                bool act = item.gameObject.activeSelf;
                bool bad = act && renOn > 0 && trigOn == 0;
                if (bad)
                    ungrabbable++;
                if (dist > 15f && !bad)
                    continue;
                if (++logged > 16)
                    continue;
                bool graft = false;
                for (int i = 0;
                     i < item.transform.childCount; i++)
                    if (item.transform.GetChild(i).name ==
                        "D3GlobeVisual")
                        graft = true;
                Debug.Log("[D3ItemProbe] " + item.name +
                    " type=" + item.m_type +
                    " pos=(" + pos.x.ToString("F1") + "," +
                    pos.y.ToString("F1") + "," +
                    pos.z.ToString("F1") + ")" +
                    " dist=" + dist.ToString("F1") +
                    " active=" + act +
                    " itemEnabled=" + item.enabled +
                    " triggers=" + trigOn + "/" + trigTot +
                    " renderers=" + renOn + "/" + renTot +
                    " graft=" + graft +
                    (bad ? " UNGRABBABLE-VISIBLE" : ""));
            }
            if (ungrabbable > 0 || logged > 0)
                Debug.Log("[D3ItemProbe] summary nearLogged=" +
                    Math.Min(logged, 16) +
                    " ungrabbableVisible=" + ungrabbable);
        }
    }
}
