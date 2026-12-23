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
        // bindings (Dec 22 20:40 CT, Jason: shouldn't hunt
        // bindings): WHEEL = Back/View hold + F7, DROP =
        // D-Pad Left tap + V, applied only if unbound and
        // conflict-free, rebindable in Controls ->
        // Additional Controls (Menus DrawAdditionalBindings).
        // Persistence is automatic (pilot .xconfigmod loops
        // 60..MAX_ARRAY_SIZE). Consumer: D3Countermeasures;
        // defaults: CountermeasureDefaultBindings below.
        COUNTERMEASURE_WHEEL = 67,
        COUNTERMEASURE_DROP = 68,

    };


    // D3 countermeasure DEFAULT bindings (Dec 22 2026,
    // Jason 20:40 CT: "shouldn't hunt bindings" for
    // Gunboy/chaff). Census (stock Assembly-CSharp IL
    // SetGamepadDefaults/SetGamepadDefaultsMenu +
    // SetKBMouseDefaults, Jason soup pilot files):
    // gamepad template buttons used in gameplay are
    // A/B/X/Y (roll90/switch), LB/LT/RB/RT (slide/fire),
    // stick clicks (boost/flare), D-Pad Up/Right/Down
    // (headlight/hologuide/map). Exactly two standard
    // pad buttons are free in gameplay: D-Pad Left
    // (template 22; menu-left only, stock shares D-Pad
    // Up/Right/Down between gameplay and menu the same
    // way) and Back/View (template 14; unused in
    // gameplay and menu defaults). So: DROP (tap,
    // time-critical chaff/Gunboy) = D-Pad Left, WHEEL
    // (hold, deliberate pick, right stick sectors like
    // the hologuide wheel) = Back/View. Keyboard:
    // WHEEL = F7 (free stock+D3), DROP = V (free;
    // Ctrl+V paste is menu-only, gameplay gate closed).
    // The old hardcoded F8 drop fallback is REMOVED:
    // F8 is stock QUICKSAVE, so it quicksaved on drop.
    //
    // Preserve-existing rule (general, no pilot
    // literals): a default is applied only when the
    // action has NO valid binding in either slot.
    // Joystick deliberate clear is distinguishable:
    // RWInput.Clear() writes (-1,0,-1) while a
    // never-bound slot is (0,0,0) (soup .xconfigmod
    // countermeasure entries are all-zero; soupist
    // predates them and has none) -- a clear sentinel
    // in either slot is respected, never resurrected.
    // Keyboard has no clear sentinel (KeyCode.None
    // both ways), so a deliberately cleared F7/V
    // default returns next pilot load; named earmark.
    // Candidate buttons/keys are conflict-checked
    // against every live binding (joystick: gameplay
    // + ext actions, menu actions excluded per stock
    // D-Pad sharing; keyboard: all actions incl.
    // menu). If the preferred pad button is unmapped
    // on this pad or taken, the other free button is
    // tried (DROP first -- it is the urgent one);
    // if neither works the action stays unbound and
    // the log line says why. Flight-stick (template
    // type 2) primaries get keyboard defaults only;
    // stick button defaults are a named earmark.
    // Applied idempotently after InitControl, pilot
    // Select (stock .xconfig + OLMod .xconfigmod both
    // loaded by then) and controller connect (pad
    // plugged in late); once applied the binding
    // persists via the normal .xconfigmod save and
    // shows in Controls -> Additional Controls.
    internal static class CountermeasureDefaultBindings
    {
        internal const int TemplateBackView = 14;
        internal const int TemplateDPadLeft = 22;

        // Slot classes: 1 valid user binding,
        // 2 deliberate-clear sentinel, 0 never bound
        // or other invalid (retryable).
        internal static int ClassifyJoySlot(
            int controllerNum, int type, int controlNum)
        {
            if (controllerNum >= 0 && type != 0 &&
                controlNum >= 0)
                return 1;
            if (controllerNum == -1 && type == 0 &&
                controlNum == -1)
                return 2;
            return 0;
        }

        // Menu actions 45..58 are excluded: stock
        // shares D-Pad/face/shoulder buttons between
        // gameplay and menu (HOLOGUIDE D-Pad Right =
        // MENU_RIGHT, etc.) and stock
        // ClearMatchingControls only loops 0..44.
        internal static bool JoyCandidateFree(
            int[] actions, int[] controllers, int[] types,
            int[] controls, int selfAction,
            int controller, int control)
        {
            for (int i = 0; i < actions.Length; i++)
            {
                int a = actions[i];
                if (a == selfAction)
                    continue;
                if (a >= 45 && a <= 58)
                    continue;
                if (controllers[i] == controller &&
                    types[i] == 1 &&
                    controls[i] == control)
                    return false;
            }
            return true;
        }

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

        // Returns chosen template button, or
        // -1 preserved valid binding, -2 respected
        // deliberate clear, -3 no candidate
        // mapped+free.
        internal static int DecideJoyTemplate(
            int slot0Class, int slot1Class,
            int[] candidateTemplates,
            bool[] candidateMapped, bool[] candidateFree)
        {
            if (slot0Class == 1 || slot1Class == 1)
                return -1;
            if (slot0Class == 2 || slot1Class == 2)
                return -2;
            for (int i = 0; i < candidateTemplates.Length;
                 i++)
            {
                if (candidateMapped[i] && candidateFree[i])
                    return candidateTemplates[i];
            }
            return -3;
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
            if (Controls.m_input_joy == null ||
                Controls.m_input_kc == null ||
                Controls.m_input_joy.GetLength(1) <=
                    (int)CCInputExt.COUNTERMEASURE_DROP ||
                Controls.m_input_kc.GetLength(1) <=
                    (int)CCInputExt.COUNTERMEASURE_DROP)
                return;

            int controller = ChooseGamepad();
            string controllerName = controller >= 0
                ? Controls.m_controllers[controller].name
                : "<none>";

            // DROP first (urgent), then WHEEL; the
            // binding snapshot is rebuilt between them
            // so DROP's chosen button conflicts WHEEL.
            string dropJoy = ApplyJoyDefault(
                (int)CCInputExt.COUNTERMEASURE_DROP,
                controller,
                new int[] { TemplateDPadLeft,
                    TemplateBackView });
            string wheelJoy = ApplyJoyDefault(
                (int)CCInputExt.COUNTERMEASURE_WHEEL,
                controller,
                new int[] { TemplateBackView,
                    TemplateDPadLeft });
            string wheelKb = ApplyKeyboardDefault(
                (int)CCInputExt.COUNTERMEASURE_WHEEL,
                KeyCode.F7);
            string dropKb = ApplyKeyboardDefault(
                (int)CCInputExt.COUNTERMEASURE_DROP,
                KeyCode.V);

            string signature = controllerName +
                "|wheel_joy=" + wheelJoy +
                "|drop_joy=" + dropJoy +
                "|wheel_kb=" + wheelKb +
                "|drop_kb=" + dropKb;
            if (signature != s_lastSignature)
            {
                s_lastSignature = signature;
                Debug.Log("[D3Countermeasure] default " +
                    "bindings entry=" + entry +
                    " controller=" + controllerName +
                    " wheel_joy=" + wheelJoy +
                    " drop_joy=" + dropJoy +
                    " wheel_kb=" + wheelKb +
                    " drop_kb=" + dropKb);
            }
        }

        private static int ChooseGamepad()
        {
            if (Controls.m_controllers == null)
                return -1;
            int primary = Controls.m_primary_controller;
            if (IsGamepad(primary))
                return primary;
            for (int i = 0;
                 i < Controls.m_controllers.Count; i++)
            {
                if (IsGamepad(i))
                    return i;
            }
            return -1;
        }

        private static bool IsGamepad(int i)
        {
            return i >= 0 &&
                Controls.m_controllers != null &&
                i < Controls.m_controllers.Count &&
                Controls.m_controllers[i] != null &&
                Controls.m_controllers[i].isConnected &&
                (int)Controls.m_controllers[i]
                    .m_template_type == 1;
        }

        private static void SnapshotJoy(
            out int[] actions, out int[] controllers,
            out int[] types, out int[] controls)
        {
            List<int> a = new List<int>();
            List<int> c = new List<int>();
            List<int> t = new List<int>();
            List<int> n = new List<int>();
            for (int slot = 0; slot < 2; slot++)
            {
                for (int i = 0;
                     i < ControlsExt.MAX_ARRAY_SIZE; i++)
                {
                    if (i > 58 &&
                        i < (int)CCInputExt
                            .TOGGLE_LOADOUT_PRIMARY)
                        continue;
                    RWInput rwi =
                        Controls.m_input_joy[slot, i];
                    a.Add(i);
                    c.Add(rwi.m_controller_num);
                    t.Add((int)rwi.m_type);
                    n.Add(rwi.m_control_num);
                }
            }
            actions = a.ToArray();
            controllers = c.ToArray();
            types = t.ToArray();
            controls = n.ToArray();
        }

        private static string ApplyJoyDefault(
            int action, int controller, int[] candidates)
        {
            int slot0 = ClassifyJoySlot(
                Controls.m_input_joy[0, action]
                    .m_controller_num,
                (int)Controls.m_input_joy[0, action]
                    .m_type,
                Controls.m_input_joy[0, action]
                    .m_control_num);
            int slot1 = ClassifyJoySlot(
                Controls.m_input_joy[1, action]
                    .m_controller_num,
                (int)Controls.m_input_joy[1, action]
                    .m_type,
                Controls.m_input_joy[1, action]
                    .m_control_num);
            if (slot0 == 1 || slot1 == 1)
            {
                int slot = slot0 == 1 ? 0 : 1;
                return "preserved:" + SafeName(
                    Controls.m_input_joy[slot, action]);
            }
            if (slot0 == 2 || slot1 == 2)
                return "cleared-respected";
            if (controller < 0)
                return "unbound:no-gamepad";

            int[] actions, controllers, types, controls;
            SnapshotJoy(out actions, out controllers,
                out types, out controls);
            bool[] mapped = new bool[candidates.Length];
            bool[] free = new bool[candidates.Length];
            int[] physical = new int[candidates.Length];
            Controller pad =
                Controls.m_controllers[controller];
            for (int i = 0; i < candidates.Length; i++)
            {
                physical[i] = -1;
                if (pad.m_template_to_joystick_button !=
                        null &&
                    candidates[i] <
                        pad.m_template_to_joystick_button
                            .Length)
                {
                    physical[i] = pad
                        .m_template_to_joystick_button
                        [candidates[i]];
                }
                mapped[i] = physical[i] >= 0;
                free[i] = mapped[i] && JoyCandidateFree(
                    actions, controllers, types, controls,
                    action, controller, physical[i]);
            }
            int chosen = DecideJoyTemplate(slot0, slot1,
                candidates, mapped, free);
            if (chosen < 0)
                return "unbound:no-free-button";
            int chosenPhysical = -1;
            for (int i = 0; i < candidates.Length; i++)
                if (candidates[i] == chosen)
                    chosenPhysical = physical[i];
            Controls.m_input_joy[0, action].SetButton(
                controller, chosenPhysical);
            if (ClassifyJoySlot(
                    Controls.m_input_joy[0, action]
                        .m_controller_num,
                    (int)Controls.m_input_joy[0, action]
                        .m_type,
                    Controls.m_input_joy[0, action]
                        .m_control_num) != 1)
                return "unbound:setbutton-refused";
            return "default:" + SafeName(
                Controls.m_input_joy[0, action]) +
                "(template" + chosen + ")";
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

        private static string SafeName(RWInput rwi)
        {
            try
            {
                string name = rwi.GetName();
                return string.IsNullOrEmpty(name)
                    ? ("button" + rwi.m_control_num)
                    : name;
            }
            catch (Exception)
            {
                return "button" + rwi.m_control_num;
            }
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

    [HarmonyPatch(typeof(Controls),
        "OnControllerConnected")]
    internal class CountermeasureDefaults_Connected
    {
        static void Postfix()
        {
            CountermeasureDefaultBindings
                .ApplyDefaults("ControllerConnected");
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