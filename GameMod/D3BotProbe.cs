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
        private float m_next;

        private void Update()
        {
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
            List<Robot> robots =
                RobotManager.m_master_robot_list;
            if (ship == null || robots == null)
                return;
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
                " nearLogged=" + Math.Min(near, 24));
        }
    }
}
