// Bolt/ring round 4 IL probe (Dec 14 2026).
// Loads a GameMod.dll by reflection (game Managed assemblies +
// 0Harmony resolved from disk) and inspects the ACTUAL IL of the
// material-setting code path: NeutralBoltMats colour constants,
// ApplyBoltVisual log strings, Fire postfix call order
// (ApplyVisual before ApplyTint), HideStockMesh re-hide, ring
// VisualMaterial constants, and the player-laser control
// (LaserLookSound.ApplyD3BoltVisual sets no colour).
// Usage: harness <GameMod.dll> <ManagedDir> <HarmonyDir>
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;

class Probe
{
    static string s_managed;
    static string s_harmony;

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name + ".dll";
        foreach (string dir in new[] { s_managed, s_harmony })
        {
            string p = Path.Combine(dir, name);
            if (File.Exists(p)) return Assembly.LoadFrom(p);
        }
        return null;
    }

    class IlInfo
    {
        public List<string> Strings = new List<string>();
        public List<string> Calls = new List<string>();
        public List<int> CallOffsets = new List<int>();
        public List<float> Floats = new List<float>();
    }

    static Dictionary<short, OpCode> OpTable()
    {
        var t = new Dictionary<short, OpCode>();
        foreach (FieldInfo f in typeof(OpCodes).GetFields(
            BindingFlags.Public | BindingFlags.Static))
        {
            OpCode op = (OpCode)f.GetValue(null);
            t[op.Value] = op;
        }
        return t;
    }

    static IlInfo ReadIl(MethodInfo m)
    {
        var info = new IlInfo();
        if (m == null) return info;
        MethodBody body = m.GetMethodBody();
        if (body == null) return info;
        byte[] il = body.GetILAsByteArray();
        Module mod = m.Module;
        Type[] typeArgs = m.DeclaringType != null &&
            m.DeclaringType.IsGenericType
            ? m.DeclaringType.GetGenericArguments() : null;
        Type[] methArgs = m.IsGenericMethod
            ? m.GetGenericArguments() : null;
        var ops = OpTable();
        int i = 0;
        while (i < il.Length)
        {
            int offset = i;
            short code;
            if (il[i] == 0xFE) { code = (short)(0xFE00 | il[i + 1]); i += 2; }
            else { code = il[i]; i += 1; }
            OpCode op;
            if (!ops.TryGetValue(code, out op)) break;
            int operandSize;
            switch (op.OperandType)
            {
                case OperandType.InlineNone: operandSize = 0; break;
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                case OperandType.ShortInlineBrTarget:
                    operandSize = 1; break;
                case OperandType.InlineVar: operandSize = 2; break;
                case OperandType.InlineI8:
                case OperandType.InlineR: operandSize = 8; break;
                case OperandType.InlineSwitch:
                    operandSize = 4 + 4 * BitConverter.ToInt32(il, i);
                    break;
                default: operandSize = 4; break;
            }
            if (op == OpCodes.Ldstr && operandSize == 4)
            {
                int tok = BitConverter.ToInt32(il, i);
                try { info.Strings.Add(mod.ResolveString(tok)); }
                catch { }
            }
            else if (op == OpCodes.Ldc_R4 && operandSize == 4)
            {
                info.Floats.Add(BitConverter.ToSingle(il, i));
            }
            else if ((op == OpCodes.Call || op == OpCodes.Callvirt ||
                      op == OpCodes.Newobj) && operandSize == 4)
            {
                int tok = BitConverter.ToInt32(il, i);
                try
                {
                    MemberInfo mi = mod.ResolveMember(tok, typeArgs, methArgs);
                    string decl = mi.DeclaringType != null
                        ? mi.DeclaringType.Name : "?";
                    info.Calls.Add(decl + "." + mi.Name);
                    info.CallOffsets.Add(offset);
                }
                catch { }
            }
            i += operandSize;
        }
        return info;
    }

    static MethodInfo Find(Type t, string name)
    {
        if (t == null) return null;
        return t.GetMethod(name, BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.Static |
            BindingFlags.Instance);
    }

    static string Join(List<string> xs)
    {
        return string.Join(";", xs.ToArray());
    }

    static string JoinFloats(List<float> xs)
    {
        var seen = new List<string>();
        foreach (float f in xs)
        {
            string s = f.ToString("0.###",
                System.Globalization.CultureInfo.InvariantCulture);
            if (!seen.Contains(s)) seen.Add(s);
        }
        seen.Sort();
        return string.Join(";", seen.ToArray());
    }

    static int FirstCall(IlInfo info, string suffix)
    {
        for (int i = 0; i < info.Calls.Count; i++)
            if (info.Calls[i].EndsWith(suffix))
                return info.CallOffsets[i];
        return -1;
    }

    // Last call site: the postfix has an early extra-shots
    // ApplyVisual branch; the main branch order is the last
    // ApplyVisual vs the (only) main ApplyTint.
    static int LastCall(IlInfo info, string suffix)
    {
        for (int i = info.Calls.Count - 1; i >= 0; i--)
            if (info.Calls[i].EndsWith(suffix))
                return info.CallOffsets[i];
        return -1;
    }

    static int Main(string[] args)
    {
        s_managed = args[1];
        s_harmony = args[2];
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        foreach (string dll in Directory.GetFiles(s_managed, "*.dll"))
        {
            try { Assembly.LoadFrom(dll); } catch { }
        }
        string harmony = Path.Combine(s_harmony, "0Harmony.dll");
        if (File.Exists(harmony))
        {
            try { Assembly.LoadFrom(harmony); } catch { }
        }
        Assembly asm = Assembly.LoadFrom(args[0]);
        Type bw = asm.GetType("GameMod.BotWeapons");
        Type lls = asm.GetType("GameMod.LaserLookSound");
        Console.WriteLine("HasBotWeapons=" + (bw != null));
        Console.WriteLine("HasLaserLookSound=" + (lls != null));

        MethodInfo neutral = Find(bw, "NeutralBoltMats");
        Console.WriteLine("HasNeutralBoltMats=" + (neutral != null));
        IlInfo nIl = ReadIl(neutral);
        Console.WriteLine("NeutralStrings=" + Join(nIl.Strings));
        Console.WriteLine("NeutralFloats=" + JoinFloats(nIl.Floats));
        Console.WriteLine("NeutralCalls=" + Join(nIl.Calls));

        MethodInfo applyBolt = Find(bw, "ApplyBoltVisual");
        Console.WriteLine("ApplyBoltVisualReturn=" +
            (applyBolt != null ? applyBolt.ReturnType.Name : "missing"));
        IlInfo bIl = ReadIl(applyBolt);
        Console.WriteLine("ApplyBoltCalls=" + Join(bIl.Calls));
        Console.WriteLine("ApplyBoltStrings=" + Join(bIl.Strings));

        MethodInfo applyVisual = Find(bw, "ApplyVisual");
        Console.WriteLine("ApplyVisualReturn=" +
            (applyVisual != null ? applyVisual.ReturnType.Name : "missing"));

        MethodInfo hide = Find(bw, "HideStockMesh");
        IlInfo hIl = ReadIl(hide);
        Console.WriteLine("HideCalls=" + Join(hIl.Calls));

        MethodInfo visualMat = Find(bw, "VisualMaterial");
        IlInfo vIl = ReadIl(visualMat);
        Console.WriteLine("VisualMatFloats=" + JoinFloats(vIl.Floats));
        Console.WriteLine("VisualMatStrings=" + Join(vIl.Strings));

        Type patch = bw != null
            ? bw.GetNestedType("ProjectileFirePatch",
                BindingFlags.Public | BindingFlags.NonPublic)
            : null;
        MethodInfo postfix = Find(patch, "Postfix");
        IlInfo pIl = ReadIl(postfix);
        Console.WriteLine("PostfixApplyVisualOffset=" +
            FirstCall(pIl, ".ApplyVisual"));
        Console.WriteLine("PostfixApplyTintOffset=" +
            FirstCall(pIl, ".ApplyTint"));
        Console.WriteLine("PostfixLastApplyVisualOffset=" +
            LastCall(pIl, ".ApplyVisual"));
        Console.WriteLine("PostfixLastApplyTintOffset=" +
            LastCall(pIl, ".ApplyTint"));
        Console.WriteLine("PostfixCalls=" + Join(pIl.Calls));

        // Player-laser control: applies poc mats as-is, sets no
        // colour at all.
        MethodInfo player = Find(lls, "ApplyD3BoltVisual");
        Console.WriteLine("HasPlayerControl=" + (player != null));
        IlInfo plIl = ReadIl(player);
        Console.WriteLine("PlayerCalls=" + Join(plIl.Calls));
        return 0;
    }
}
