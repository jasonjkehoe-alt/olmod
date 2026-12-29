using System;
using System.Reflection;
using HarmonyLib;
using Overload;
using UnityEngine;

namespace GameMod
{
    // D3 Rapidfire pickup behaviour (Dec 17 2026, Jason: the
    // L2 hangar-ceiling powerup showed the stock Overload
    // Overdrive model; D3 has a spinning dual-barrel powerup
    // there). Identity proven from level data, not assumed:
    // sidecar objects index 145, room 40, gname "Rapidfire"
    // (second instance room 225); the real QuadLaser pickups
    // are rooms 193/188. Visual: D3GlobePickups grafts
    // rapidfiret3.OOF at the universal 2x. This file is the
    // behaviour.
    //
    // D3 truth (scripts/generic.cpp RapidFireScript):
    // collide-only script pickup; HUD "Rapid Fire!", sound
    // RapidFireOn (puprapidonb.wav); player
    // weapon_recharge_scalar = 0.7 (RAPIDFIRE_RECHARGE) for
    // 30 s (timer_interval=30, OTF_CANCELONDEAD); re-grab
    // while active cancels the old timer and starts a fresh
    // 30 s; on expiry scalar back to 1.0, HUD "Rapid Fire
    // Off!", sound RapidFireOff (puprapidoff.wav). The
    // scalar multiplies every player weapon battery's fire
    // wait (Descent3/robotfire.cpp): 30% shorter wait =
    // 1/0.7 = 1.43x fire rate, primaries and secondaries,
    // energy/ammo still drain, no movement change.
    //
    // Stock carrier TEMP_RAPID is Overdrive instead: 20 s,
    // refire countdown 1.5x (charge 2x), free energy/ammo,
    // +5% speed, HUD "PICKED UP OVERDRIVE!". So in a bound
    // D3 level, a TEMP_RAPID item whose sidecar pickup
    // record at its position is d3_name "Rapidfire" is
    // intercepted here and grants the D3 behaviour; stock
    // StartRapid never runs. No sidecar / no record /
    // multiplayer: stock untouched (fail open).
    //
    // Rate implementation: stock PlayerShip.Update already
    // decrements m_refire_time / m_refire_charge_time /
    // m_refire_missile_time by FRAMETIME_GAME each frame
    // (decompile-verified). While Rapidfire is active this
    // postfix decrements each by a further
    // FRAMETIME_GAME * (1/0.7 - 1), so total countdown rate
    // is exactly 1/0.7 for primaries, charge weapons and
    // secondaries alike -- the D3 battery scalar, without
    // editing every wait site and without any Overdrive
    // side effect. Named edges: flare refire is not
    // accelerated (stock Overdrive does not touch it
    // either); if stock Overdrive were somehow also active
    // (cheat), rates add -- the D3 pickup itself never
    // starts it. Save/load: the timer is not serialized
    // (D3 serializes its timer handle; ours resets at
    // StartLevel -- named limit, same class as other
    // derived-state pickups).
    internal static class D3Rapidfire
    {
        private const string kTag = "[D3Rapidfire]";
        internal const float kRechargeScalar = 0.7f;
        internal const float kDurationSeconds = 30f;
        internal const float kGateRadius = 2.0f;

        private static bool s_active;
        private static float s_until;
        private static GameObject s_driver;
        private static AudioClip s_clipOn;
        private static AudioClip s_clipOff;
        private static bool s_clipsLoadFailed;
        private static bool s_clipsMissingLogged;

        private static readonly FieldInfo s_chargeField =
            typeof(PlayerShip).GetField("m_refire_charge_time",
                BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s_missileField =
            typeof(PlayerShip).GetField("m_refire_missile_time",
                BindingFlags.NonPublic | BindingFlags.Instance);

        // Pure grant decision (offline-verifier driven):
        // intercept only a D3 Rapidfire identity in SP.
        internal static bool DecideGrant(bool isMultiplayer,
            string recordD3Name)
        {
            return !isMultiplayer &&
                   string.Equals(recordD3Name, "Rapidfire",
                       StringComparison.OrdinalIgnoreCase);
        }

        // Extra refire-countdown rate while active, as a
        // multiple of FRAMETIME_GAME: total rate 1/scalar.
        internal static float RefireAccelFactor()
        {
            return 1f / kRechargeScalar - 1f;
        }

        internal static bool IsActive
        {
            get { return s_active; }
        }

        // ThiefSteal accessory 6 (D3 RAPIDFIRE stealable
        // while the scalar is active): remaining time, steal
        // cancel, and return restore. D3 generic.cpp steal
        // path cancels the timer; return re-grants the
        // remaining seconds.
        internal static float RemainingSeconds
        {
            get
            {
                return s_active
                    ? Mathf.Max(0f, s_until - Time.time)
                    : 0f;
            }
        }

        internal static float StealCancel()
        {
            float remaining = RemainingSeconds;
            s_active = false;
            Debug.Log(kTag + " stolen by thief, remaining=" +
                remaining + "s");
            return remaining;
        }

        internal static void RestoreRemaining(float seconds)
        {
            if (seconds <= 0f)
                return;
            s_active = true;
            s_until = Time.time + seconds;
            Debug.Log(kTag + " returned by thief, remaining=" +
                seconds + "s");
        }

        internal static string RecordD3NameAt(Vector3 pos)
        {
            // Shared PickupMatch helper (Dec 18 2026).
            D3Sidecar.SidecarData data = D3Sidecar.Get();
            if (data == null)
                return null;
            PickupMatch.Result match = PickupMatch.Match(
                data, pos, kGateRadius, null);
            if (match.Ambiguous)
                Debug.Log(kTag + " MISS grant at " + pos +
                    " " + PickupMatch.Describe(match) +
                    " (ambiguous, stock stands)");
            return match.Record != null
                ? match.Record.D3Name : null;
        }

        internal static void StartLevel()
        {
            s_active = false;
            s_until = 0f;
            s_clipsMissingLogged = false;
            if (s_driver != null)
            {
                UnityEngine.Object.Destroy(s_driver);
                s_driver = null;
            }
            if (GameplayManager.IsMultiplayer)
                return;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return;
            if (D3Sidecar.Get() == null)
                return;
            s_driver = new GameObject("D3RapidfireDriver");
            UnityEngine.Object.DontDestroyOnLoad(s_driver);
            s_driver.AddComponent<D3RapidfireDriver>();
            AudioSource src =
                s_driver.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.spatialBlend = 0f;
        }

        internal static void Grant(Player player)
        {
            bool refresh = s_active;
            s_active = true;
            s_until = Time.time + kDurationSeconds;
            Debug.Log(kTag + " granted: scalar=" +
                kRechargeScalar + " duration=" +
                kDurationSeconds + "s refresh=" + refresh);
            if (player != null)
                player.CallTargetAddHUDMessage(
                    player.connectionToClient,
                    Loc.LSN("Rapid Fire!"), -1,
                    priority: false);
            PlayClip(s_clipOn, "puprapidonb");
        }

        internal static void Tick()
        {
            if (!s_active)
                return;
            Player player = GameManager.m_local_player;
            // OTF_CANCELONDEAD: death cancels silently (the
            // D3 timer never fires, so no Off message).
            if (player == null || player.c_player_ship == null ||
                player.c_player_ship.m_dying)
            {
                s_active = false;
                Debug.Log(kTag + " cancelled (death/no player)");
                return;
            }
            if (Time.time >= s_until)
            {
                s_active = false;
                Debug.Log(kTag + " expired after " +
                    kDurationSeconds + "s");
                player.CallTargetAddHUDMessage(
                    player.connectionToClient,
                    Loc.LSN("Rapid Fire Off!"), -1,
                    priority: false);
                PlayClip(s_clipOff, "puprapidoff");
            }
        }

        private static void PlayClip(AudioClip clip, string name)
        {
            if (clip == null)
            {
                if (!s_clipsMissingLogged)
                {
                    s_clipsMissingLogged = true;
                    Debug.Log(kTag + " clip " + name +
                        " missing from poc; silent (fail open)");
                }
                return;
            }
            if (s_driver == null)
                return;
            AudioSource src =
                s_driver.GetComponent<AudioSource>();
            if (src != null)
                src.PlayOneShot(clip);
        }

        internal static void PreloadClips()
        {
            s_clipsLoadFailed = false;
            // Dec 29 2026: a clip-miss logged against the
            // unloaded bundle (museum) must not silence the
            // rerun after explicit poc load.
            s_clipsMissingLogged = false;
            LoadClips();
        }

        private static void LoadClips()
        {
            if (s_clipOn != null && s_clipOff != null)
                return;
            if (s_clipsLoadFailed)
                return;
            try
            {
                foreach (AssetBundle bundle in
                         AssetBundle.GetAllLoadedAssetBundles())
                {
                    if (bundle == null)
                        continue;
                    AudioClip on =
                        bundle.LoadAsset<AudioClip>("puprapidonb");
                    if (on == null)
                        continue;
                    s_clipOn = on;
                    s_clipOff =
                        bundle.LoadAsset<AudioClip>("puprapidoff");
                    Debug.Log(kTag + " poc clips loaded: on=" +
                        (s_clipOn != null) + " off=" +
                        (s_clipOff != null));
                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(kTag + " LoadClips failed " +
                    "(fail open): " + ex.Message);
            }
        }

        // Refire acceleration, called from the PlayerShip
        // .Update postfix for the local ship only.
        internal static void AccelerateRefire(PlayerShip ship)
        {
            if (!s_active || ship == null)
                return;
            float extra = RUtility.FRAMETIME_GAME *
                          RefireAccelFactor();
            if (extra <= 0f)
                return;
            ship.m_refire_time =
                Mathf.Max(0f, ship.m_refire_time - extra);
            if (s_chargeField != null)
            {
                float v = (float)s_chargeField.GetValue(ship);
                s_chargeField.SetValue(ship,
                    Mathf.Max(0f, v - extra));
            }
            if (s_missileField != null)
            {
                float v = (float)s_missileField.GetValue(ship);
                s_missileField.SetValue(ship,
                    Mathf.Max(0f, v - extra));
            }
        }
    }

    public class D3RapidfireDriver : MonoBehaviour
    {
        private void Update()
        {
            try { D3Rapidfire.Tick(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Rapidfire] driver failed: " +
                    ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(UserLevelLoader), "PostLoadCleanup")]
    [HarmonyPriority(
        LevelLifecycle.PrioPostLoadPrefixRapidfire)]
    internal static class D3Rapidfire_PostLoadCleanup
    {
        private static void Prefix()
        {
            try { D3Rapidfire.PreloadClips(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Rapidfire] PostLoadCleanup " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GameplayManager), "StartLevel")]
    [HarmonyPriority(LevelLifecycle.PrioStartLevelRapidfire)]
    internal static class D3Rapidfire_StartLevel
    {
        private static void Postfix()
        {
            try { D3Rapidfire.StartLevel(); }
            catch (Exception ex)
            {
                Debug.Log("[D3Rapidfire] StartLevel failed " +
                    "(fail open): " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(PlayerShip), "Update")]
    internal static class D3Rapidfire_PlayerShipUpdate
    {
        private static void Postfix(PlayerShip __instance)
        {
            try
            {
                if (__instance != null &&
                    __instance.isLocalPlayer)
                    D3Rapidfire.AccelerateRefire(__instance);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Rapidfire] refire accel " +
                    "failed (fail open): " + ex.Message);
            }
        }
    }

    // The pickup itself: same structure as
    // AfterburnerPickup's intercept (guards, guidebot
    // bookkeeping, AddXP, flag tail), grant swapped to D3
    // Rapidfire. Always consumed (D3 re-grab refreshes).
    [HarmonyPatch(typeof(Item), "OnTriggerEnter")]
    public class D3Rapidfire_Item_OnTriggerEnter
    {
        private static readonly MethodInfo s_playItemPickupFX =
            typeof(Item).GetMethod("PlayItemPickupFX",
                BindingFlags.NonPublic | BindingFlags.Instance);

        static bool Prefix(Item __instance, Collider other)
        {
            try { return PrefixInner(__instance, other); }
            catch (Exception ex)
            {
                Debug.Log("[D3Rapidfire] prefix failed: " +
                    ex.ToString());
                return true;
            }
        }

        static bool PrefixInner(Item __instance, Collider other)
        {
            if (__instance == null ||
                __instance.m_type != ItemType.TEMP_RAPID)
                return true;
            if (GameplayManager.Level == null ||
                !GameplayManager.Level.IsAddOn)
                return true;
            string d3Name = D3Rapidfire.RecordD3NameAt(
                __instance.transform.position);
            if (!D3Rapidfire.DecideGrant(
                    GameplayManager.IsMultiplayer, d3Name))
                return true;

            // Matched D3 Rapidfire identity (Dec 18 2026
            // quad-fix class): never silently hand the
            // carrier to stock; PickupReach gate decides.
            PlayerShip component = other == null ||
                other.attachedRigidbody == null ? null
                : other.attachedRigidbody
                    .GetComponent<PlayerShip>();
            if (component == null ||
                component.c_player == null)
            {
                PickupReach.LogRefuse("[D3Rapidfire]",
                    "rapidfire", __instance,
                    other != null ? other.transform.position
                        : __instance.transform.position,
                    false, false, "no-player-ship");
                return false;
            }
            Player c_player = component.c_player;
            Vector3 playerPos = component.transform.position;
            float dist = Vector3.Distance(playerPos,
                __instance.transform.position);
            bool reachable = PickupReach.IsReachable(
                __instance, other);
            if (PickupReach.Decide(true, reachable,
                    component.m_dying, dist) ==
                PickupReach.kRefuseLog)
            {
                PickupReach.LogRefuse("[D3Rapidfire]",
                    "rapidfire", __instance, playerPos,
                    reachable, component.m_dying,
                    component.m_dying ? "dying"
                        : "unreachable-beyond-3m");
                return false; // item left, stock skipped
            }
            if (!reachable)
                PickupReach.LogBypass("[D3Rapidfire]",
                    "rapidfire", __instance, playerPos);

            if (Robot.m_guidebot_powerup_goal == ItemType.NUM ||
                __instance.m_type ==
                    Robot.m_guidebot_powerup_goal ||
                (Robot.m_guidebot_powerup_goal ==
                    ItemType.POWERUP_ENERGY &&
                 __instance.m_type == ItemType.POWERUP_AMMO))
            {
                Robot.m_player_picked_up_guidebot_powerup = true;
            }

            c_player.AddXP(1);
            D3Rapidfire.Grant(c_player);

            GameplayManager.AddStatsPowerup(__instance.m_type,
                __instance.m_secret);
            if (__instance.m_secret)
                c_player.AddXP(2);
            if (GameplayManager.IsMultiplayerActive)
            {
                c_player.CallRpcPlayItemPickupFX(
                    __instance.m_type, __instance.m_super);
            }
            else
            {
                s_playItemPickupFX.Invoke(__instance,
                    new object[] { c_player });
            }
            foreach (ScriptBase item in
                     __instance.triggered_on_pickup)
            {
                item.SendMessage("ActivateScriptLink", null,
                    SendMessageOptions.DontRequireReceiver);
            }
            if (__instance.m_spawn_point > -1 &&
                __instance.m_spawn_point <
                    Item.HasLiveItem.Length)
            {
                Item.HasLiveItem[__instance.m_spawn_point] =
                    false;
            }
            RobotManager.RemoveItemFromList(__instance);
            UnityEngine.Object.Destroy(__instance.c_go);
            return false;
        }
    }
}
