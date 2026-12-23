using HarmonyLib;
using Overload;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace GameMod
{
    internal class ControlsExt
    {
        public static int MAX_ARRAY_SIZE = Enum.GetValues(typeof(CCInputExt)).Cast<int>().Max() + 1;

        public static string GetInputName(CCInputExt cc)
        {
            switch (cc)
            {
                case CCInputExt.TOGGLE_LOADOUT_PRIMARY:
                    return Loc.LS("TOGGLE LOADOUT PRIMARY");
                case CCInputExt.COUNTERMEASURE_WHEEL:
                    return Loc.LS("COUNTERMEASURE WHEEL");
                case CCInputExt.COUNTERMEASURE_DROP:
                    return Loc.LS("COUNTERMEASURE DROP");
                default:
                    return Loc.LS("UNKNOWN");
            }
        }

        public static int GetExclusionMask(CCInputExt input)
        {
            switch (input)
            {
                case CCInputExt.WHEEL_LEFT:
                case CCInputExt.WHEEL_RIGHT:
                case CCInputExt.WHEEL_UP:
                case CCInputExt.WHEEL_DOWN:
                    return 2;
                default:
                    switch (input)
                    {
                        case CCInputExt.HOLOGUIDE:
                        case CCInputExt.PREV_WEAPON:
                        case CCInputExt.PREV_MISSILE:
                            break;
                        default:
                            if (input != CCInputExt.SWITCH_WEAPON && input != CCInputExt.SWITCH_MISSILE)
                            {
                                return 1;
                            }
                            break;
                    }
                    return 3;
            }
        }
    }

    public enum CCInputExt
    {
        TURN_LEFT,
        TURN_RIGHT,
        PITCH_UP,
        PITCH_DOWN,
        ROLL_LEFT,
        ROLL_RIGHT,
        MOVE_FORE,
        MOVE_BACK,
        SLIDE_LEFT,
        SLIDE_RIGHT,
        SLIDE_UP,
        SLIDE_DOWN,
        ROLL_LEFT_90,
        ROLL_RIGHT_90,
        FIRE_WEAPON,
        FIRE_MISSILE,
        SWITCH_WEAPON,
        SWITCH_MISSILE,
        FIRE_FLARE,
        USE_BOOST,
        TOGGLE_HEADLIGHT,
        VIEW_MAP,
        HOLOGUIDE,
        SMASH_ATTACK,
        REAR_VIEW,
        PREV_WEAPON,
        PREV_MISSILE,
        SLIDE_MODIFIER,
        QUICKSAVE,
        TOGGLE_COCKPIT,
        FULL_CHAT,
        TOGGLE_HUD,
        RECENTER_VR,
        WEAPON_1x2,
        WEAPON_3x4,
        WEAPON_5x6,
        WEAPON_7x8,
        MISSILE_1x2,
        MISSILE_3x4,
        MISSILE_5x6,
        MISSILE_7x8,
        WHEEL_LEFT,
        WHEEL_RIGHT,
        WHEEL_UP,
        WHEEL_DOWN,
        MENU_UP,
        MENU_DOWN,
        MENU_LEFT,
        MENU_RIGHT,
        MENU_SELECT,
        MENU_BACK,
        MENU_DELETE,
        MENU_SECONDARY,
        MENU_RECENTER,
        MENU_PGUP,
        MENU_PGDN,
        MENU_HOME,
        MENU_END,
        PAUSE,
        NUM,
        NUM_CONFIGURABLE = 45,
        // Start of new entries
        TOGGLE_LOADOUT_PRIMARY = 60,
        TAUNT_1 = 61,
        TAUNT_2 = 62,
        TAUNT_3 = 63,
        TAUNT_4 = 64,
        TAUNT_5 = 65,
        TAUNT_6 = 66,
        // D3 countermeasures (Dec 22 2026, Jason go: wheel
        // to pick, button to drop). Hold WHEEL, stick picks
        // Gunboy/Chaff/Prox/Seeker/Betty, release confirms;
        // tap DROP deploys the selected type. DEFAULT
        // bindings are KEYBOARD ONLY (Jason Dec 22 21:45
        // CT: "key shortcuts should be keyboard only"):
        // WHEEL = hold F7, DROP = tap V, applied only if
        // unbound and conflict-free, rebindable in
        // Controls -> Additional Controls (Menus
        // DrawAdditionalBindings). No controller default
        // is applied; a pad binding Jason sets himself
        // there is preserved like any user binding.
        // Persistence is automatic (pilot .xconfigmod loops
        // 60..MAX_ARRAY_SIZE). Consumer: D3Countermeasures;
        // defaults: CountermeasureDefaultBindings below.
        COUNTERMEASURE_WHEEL = 67,
        COUNTERMEASURE_DROP = 68,

    };


    // D3 countermeasure DEFAULT bindings, KEYBOARD ONLY
    // (Dec 22 2026: Jason 20:40 CT "shouldn't hunt
    // bindings"; 21:45 CT "key shortcuts should be
    // keyboard only" -- the controller defaults from
    // the 20:40 slice were removed before that build
    // ever deployed, so no pilot file carries them and
    // no migration or clearing is needed). WHEEL = F7
    // hold, DROP = V tap (both free in stock
    // SetKBMouseDefaults and D3 hardcoded keys
    // F3/F4/F5/F6/F9; Ctrl+V paste is menu-only,
    // gameplay gate closed). F8 stays stock QUICKSAVE:
    // the old hardcoded F8 drop fallback was removed
    // in the 20:40 slice and stays removed.
    //
    // Preserve-existing rule (general, no pilot
    // literals): a default is applied only when the
    // action has NO keyboard binding in either slot
    // and the candidate key is conflict-free against
    // every live keyboard binding (incl. menu). An
    // existing user binding -- keyboard or controller
    // -- is never touched. Keyboard has no clear
    // sentinel (KeyCode.None both ways), so a
    // deliberately cleared F7/V default returns next
    // pilot load; named earmark. Applied idempotently
    // after InitControl and pilot Select (stock
    // .xconfig + OLMod .xconfigmod both loaded by
    // then); once applied the binding persists via the
    // normal .xconfigmod save and shows in Controls ->
    // Additional Controls.
    internal static class CountermeasureDefaultBindings
    {
        internal static bool KeyboardCandidateFree(
            int[] actions, int[] keyCodes, int selfAction,
            int candidate)
        {
            for (int i = 0; i < actions.Length; i++)
            {
                if (actions[i] == selfAction)
                    continue;
                if (keyCodes[i] == candidate)
                    return false;
            }
            return true;
        }

        internal static bool DecideKeyboard(
            int kc0, int kc1, bool candidateFree)
        {
            return kc0 == 0 && kc1 == 0 && candidateFree;
        }

        private static string s_lastSignature;

        internal static void ApplyDefaults(string entry)
        {
            try
            {
                ApplyDefaultsInner(entry);
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Countermeasure] default " +
                    "bindings failed (fail open, entry=" +
                    entry + "): " + ex.Message);
            }
        }

        private static void ApplyDefaultsInner(string entry)
        {
            if (GameplayManager.IsDedicatedServer())
                return;
            if (Controls.m_input_kc == null ||
                Controls.m_input_kc.GetLength(1) <=
                    (int)CCInputExt.COUNTERMEASURE_DROP)
                return;

            string wheelKb = ApplyKeyboardDefault(
                (int)CCInputExt.COUNTERMEASURE_WHEEL,
                KeyCode.F7);
            string dropKb = ApplyKeyboardDefault(
                (int)CCInputExt.COUNTERMEASURE_DROP,
                KeyCode.V);

            string signature = "keyboard-only" +
                "|wheel_kb=" + wheelKb +
                "|drop_kb=" + dropKb;
            if (signature != s_lastSignature)
            {
                s_lastSignature = signature;
                Debug.Log("[D3Countermeasure] default " +
                    "bindings entry=" + entry +
                    " keyboard-only" +
                    " wheel_kb=" + wheelKb +
                    " drop_kb=" + dropKb);
            }
        }

        private static string ApplyKeyboardDefault(
            int action, KeyCode candidate)
        {
            int kc0 = (int)Controls.m_input_kc[0, action];
            int kc1 = (int)Controls.m_input_kc[1, action];
            if (kc0 != 0 || kc1 != 0)
                return "preserved:" +
                    (kc0 != 0
                        ? Controls.m_input_kc[0, action]
                        : Controls.m_input_kc[1, action])
                        .ToString();
            List<int> a = new List<int>();
            List<int> k = new List<int>();
            for (int slot = 0; slot < 2; slot++)
            {
                for (int i = 0;
                     i < ControlsExt.MAX_ARRAY_SIZE; i++)
                {
                    if (i > 58 &&
                        i < (int)CCInputExt
                            .TOGGLE_LOADOUT_PRIMARY)
                        continue;
                    a.Add(i);
                    k.Add((int)Controls
                        .m_input_kc[slot, i]);
                }
            }
            bool free = KeyboardCandidateFree(
                a.ToArray(), k.ToArray(), action,
                (int)candidate);
            if (!DecideKeyboard(kc0, kc1, free))
                return "unbound:key-taken";
            Controls.m_input_kc[0, action] = candidate;
            return "default:" + candidate.ToString();
        }
    }

    [HarmonyPatch(typeof(Controls), "InitControl")]
    internal class CountermeasureDefaults_InitControl
    {
        static void Postfix()
        {
            CountermeasureDefaultBindings
                .ApplyDefaults("InitControl");
        }
    }

    [HarmonyPatch(typeof(PilotManager), "Select",
        new Type[] { typeof(string) })]
    internal class CountermeasureDefaults_PilotSelect
    {
        static void Postfix()
        {
            CountermeasureDefaultBindings
                .ApplyDefaults("PilotSelect");
        }
    }

    [HarmonyPatch(typeof(PlayerShip), "UpdateReadImmediateControls")]
    internal class ControlsExt_PlayerShip_UpdateReadImmediateControls
    {
        static void Postfix(PlayerShip __instance)
        {
            if (MPObserver.Enabled)
                return;

            if (Controls.JustPressed((CCInput)CCInputExt.TOGGLE_LOADOUT_PRIMARY) && GameplayManager.IsMultiplayerActive)
            {
                MPLoadouts.ToggleLoadoutPrimary(__instance.c_player);
            }
        }
    }

    [HarmonyPatch(typeof(Player), MethodType.Constructor)]
    internal class ControlsExt_Player_Constructor
    {
        static void Postfix(Player __instance)
        {
            Array.Resize<int>(ref __instance.m_input_count, ControlsExt.MAX_ARRAY_SIZE);
        }
    }

    [HarmonyPatch(typeof(Controls), "InitControl")]
    internal class ControlsExt_Controls_InitControl
    {
        static void Prefix()
        {
            Controls.m_input_joy = new RWInput[2, ControlsExt.MAX_ARRAY_SIZE];
            Controls.m_input_kc = new KeyCode[2, ControlsExt.MAX_ARRAY_SIZE];
            Controls.m_input_count = new int[ControlsExt.MAX_ARRAY_SIZE];
        }
    }

    [HarmonyPatch]
    internal class ControlsExt_PatchArraySizes
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Controls), "UpdateDevice");
            yield return AccessTools.Method(typeof(Controls), "ClearKBMouse");
            yield return AccessTools.Method(typeof(Controls), "ClearControlsForController");
            yield return AccessTools.Method(typeof(PlayerShip), "UpdateReadImmediateControls");
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> codes)
        {
            foreach (var code in codes)
            {
                if (code.opcode == OpCodes.Ldc_I4 && (int)code.operand == 59)
                    code.operand = ControlsExt.MAX_ARRAY_SIZE;

                if (code.opcode == OpCodes.Ldc_I4_S && (sbyte)code.operand == 59)
                    code.operand = (sbyte)ControlsExt.MAX_ARRAY_SIZE;

                yield return code;
            }
        }
    }

    /// <summary>
    /// The control pairing for a given CCInput is based on passed CCInput value and CCInput value + 50.
    /// We need to bump this out further to differentiate CCInput values > 50 from their alt representation.
    /// </summary>
    [HarmonyPatch(typeof(UIElement), "SelectAndDrawControlOption")]
    internal class ControlsExt_UIElement_SelectAndDrawControlOption
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> codes)
        {
            foreach (var code in codes)
            {
                if (code.opcode == OpCodes.Ldc_I4_S && (sbyte)code.operand == 50)
                {
                    yield return new CodeInstruction(OpCodes.Ldc_I4, 1000);
                    continue;
                }
                yield return code;
            }
        }
    }

    [HarmonyPatch(typeof(Controls), "ClearMatchingControls")]
    internal class ControlsExt_Controls_ClearMatchingControls
    {
        static bool Prefix(int mask, RWInput rwi)
        {
            for (int i = 0; i < 45; i++)
            {
                if ((mask & ControlsExt.GetExclusionMask((CCInputExt)i)) != 0)
                {
                    if (Controls.m_input_joy[0, i].Match(rwi))
                    {
                        Controls.m_input_joy[0, i].Clear();
                    }
                    if (Controls.m_input_joy[1, i].Match(rwi))
                    {
                        Controls.m_input_joy[1, i].Clear();
                    }
                }
            }
            for (int i = (int)CCInputExt.TOGGLE_LOADOUT_PRIMARY; i < ControlsExt.MAX_ARRAY_SIZE; i++)
            {
                if ((mask & ControlsExt.GetExclusionMask((CCInputExt)i)) != 0)
                {
                    if (Controls.m_input_joy[0, i].Match(rwi))
                    {
                        Controls.m_input_joy[0, i].Clear();
                    }
                    if (Controls.m_input_joy[1, i].Match(rwi))
                    {
                        Controls.m_input_joy[1, i].Clear();
                    }
                }
            }

            return false;
        }
    }

    [HarmonyPatch(typeof(Controls), "SetInputJoystick")]
    internal class ControlsExt_Controls_SetInputJoystick
    {
        private static MethodInfo _ClearMatchingControls_Method = AccessTools.Method(typeof(Controls), "ClearMatchingControls");

        static bool Prefix(int idx, bool alt, RWInput rwi)
        {
            int exclusionMask = ControlsExt.GetExclusionMask((CCInputExt)idx);
            _ClearMatchingControls_Method.Invoke(null, new object[] { exclusionMask, rwi });
            int num = (!alt) ? 0 : 1;
            Controls.m_input_joy[num, idx].Copy(rwi);

            return false;
        }
    }
}