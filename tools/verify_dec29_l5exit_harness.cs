using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

// Dec 29 2026 L5 exit-timer timeline simulation against the
// real ScriptStateCore in the DLL under test. Records mirror
// deployed L5 sidecar script_state (scripts 4/69/29/39/36/74/11)
// + grafted chain_id script004_timer2.
class H {
  static int fails = 0;
  static Assembly asm;
  static Type core, storeT, pendT, recT, condT, reactorsT;
  static void Check(string name, object got, object want) {
    bool ok = (got == null && want == null) ||
      (got != null && want != null && got.ToString() == want.ToString());
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name +
      " got=" + (got ?? "null") + " want=" + (want ?? "null"));
    if (!ok) fails++;
  }
  static object Call(Type t, string n, params object[] a) {
    foreach (var m in t.GetMethods(BindingFlags.Public |
        BindingFlags.NonPublic | BindingFlags.Static)) {
      if (m.Name != n) continue;
      var ps = m.GetParameters();
      if (ps.Length != a.Length) continue;
      bool ok = true;
      for (int i = 0; i < ps.Length; i++)
        if (a[i] != null && !ps[i].ParameterType.IsInstanceOfType(a[i]))
          ok = false;
      if (ok) return m.Invoke(null, a);
    }
    return null;
  }
  static void Set(object o, string f, object v) {
    var fi = o.GetType().GetField(f, BindingFlags.Public |
      BindingFlags.NonPublic | BindingFlags.Instance);
    if (fi != null) fi.SetValue(o, v);
  }
  static object Get(object o, string f) {
    var fi = o.GetType().GetField(f, BindingFlags.Public |
      BindingFlags.NonPublic | BindingFlags.Instance);
    return fi == null ? null : fi.GetValue(o);
  }
  static object Cond(string kind, int idx, string op, float val) {
    object c = Activator.CreateInstance(condT, true);
    Set(c, "Kind", kind); Set(c, "Index", idx);
    Set(c, "Op", op); Set(c, "Value", val);
    return c;
  }
  static object Rec(int script, int root, string route, string fn,
      string op, float atS, int timerId, float delay,
      string guardGroup, params object[] conds) {
    object r = Activator.CreateInstance(recT, true);
    Set(r, "Script", script); Set(r, "RootScript", root);
    Set(r, "Route", route); Set(r, "Fn", fn); Set(r, "Op", op);
    Set(r, "AtS", atS); Set(r, "TimerId", timerId);
    Set(r, "DelayS", delay); Set(r, "GuardGroup", guardGroup);
    Set(r, "ConsumerActive", true);
    Set(r, "GuardSupported", true);
    Set(r, "ChainId", "script004_timer2");
    Set(r, "Index", -1); Set(r, "TargetKind", "none");
    var list = (IList)Get(r, "GuardConditions");
    foreach (var c in conds) list.Add(c);
    return r;
  }
  static IList Actions() {
    var t = typeof(List<>).MakeGenericType(recT);
    var acts = (IList)Activator.CreateInstance(t);
    // script 4 root: defend timer 720 id2 shown
    acts.Add(Rec(4, 4, "level_start", "aSetLevelTimer",
      "level_timer", 0, 2, 720, "4:0",
      Cond("script_counter", 4, "<", 1)));
    acts.Add(Rec(4, 4, "level_start", "aTimerShow",
      "timer_show", 0, 2, 0, "4:0",
      Cond("script_counter", 4, "<", 1)));
    // script 69 ReactorsLive at 720, guard destroyed<3
    acts.Add(Rec(69, 4, "level_start", "aShowHUDMessage",
      "hud_message", 720, -1, 0, "69:0",
      Cond("var", 1, "<", 3)));
    acts.Add(Rec(69, 4, "level_start", "aSetLevelTimer",
      "level_timer", 720, 13, 60, "69:0",
      Cond("var", 1, "<", 3)));
    // script 29 30Seconds at 780, guard var8==0
    acts.Add(Rec(29, 4, "level_start", "aShowHUDMessage",
      "hud_message", 780, -1, 0, "29:0",
      Cond("var", 8, "==", 0)));
    acts.Add(Rec(29, 4, "level_start", "aSetLevelTimer",
      "level_timer", 780, 3, 30, "29:0",
      Cond("var", 8, "==", 0)));
    acts.Add(Rec(29, 4, "level_start", "aTimerShow",
      "timer_show", 780, 3, 0, "29:0",
      Cond("var", 8, "==", 0)));
    // script 39 exit clock at 810
    acts.Add(Rec(39, 4, "level_start", "aFadeWhiteAndEndlevel",
      "end_level", 810, -1, 0, "39:0",
      Cond("script_counter", 39, "<", 1),
      Cond("script_counter", 11, "<=", 0)));
    // script 36 fail check (interval root 36) + 74 fail at +3
    object f36 = Rec(36, 36, "interval", "aSetLevelTimer",
      "level_timer", 0, 5, 3, "36:0",
      Cond("script_counter", 36, "<", 1),
      Cond("var", 1, ">=", 3),
      Cond("script_counter", 69, "<=", 0));
    Set(f36, "ChainId", "script036_timer5"); acts.Add(f36);
    object f74 = Rec(74, 36, "interval", "aFailLevel",
      "fail_level", 3, -1, 0, "74:0",
      Cond("script_counter", 74, "<", 1));
    Set(f74, "ChainId", "script036_timer5"); acts.Add(f74);
    // script 11 exit trigger
    object e11 = Rec(11, 11, "trigger", "aGoalCompleted",
      "goal_complete", 0, -1, 0, "11:0",
      Cond("script_counter", 11, "<", 1));
    Set(e11, "ChainId", null); acts.Add(e11);
    return acts;
  }
  static object NewStore(float destroyed) {
    object store = Activator.CreateInstance(storeT, true);
    var vars = (IDictionary)Get(store, "Vars");
    vars[1] = destroyed; vars[8] = 0f;
    return store;
  }
  static int Fires(object store, int script) {
    var d = (IDictionary)Get(store, "ScriptFires");
    return d.Contains(script) ? (int)d[script] : 0;
  }
  static List<string> Step(object store, float now) {
    var effects = new List<string>();
    var due = (IList)Call(core, "Tick", store, now);
    if (due == null) return effects;
    foreach (object p in due) {
      object a = Get(p, "Action");
      object eff = Call(core, "Apply", store, p, now);
      if (eff == null) {
        object cancelled = Call(core, "CancelChainDownstream",
          store, p);
        effects.Add("skip:" + Get(a, "Script") + ":" +
          Get(a, "Op") + ":cancelled=" + (cancelled ?? "null"));
      } else {
        effects.Add(Get(a, "Script") + ":" + eff);
      }
    }
    return effects;
  }
  static string Hud(object store, float now) {
    object t = Call(reactorsT, "TimerHudText", store, now);
    return t == null ? null : t.ToString();
  }
  static void Main(string[] args) {
    AppDomain.CurrentDomain.AssemblyResolve += (sender, e) => {
      string name = new AssemblyName(e.Name).Name + ".dll";
      foreach (string dir in new[] {
          @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
          @"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14",
          System.IO.Path.GetDirectoryName(args[0]) }) {
        string cand = System.IO.Path.Combine(dir, name);
        if (System.IO.File.Exists(cand))
          return Assembly.LoadFrom(cand);
      }
      return null;
    };
    asm = Assembly.LoadFrom(args[0]);
    core = asm.GetType("GameMod.ScriptStateCore");
    storeT = asm.GetType("GameMod.ScriptStateCore+Store");
    pendT = asm.GetType("GameMod.ScriptStateCore+Pending");
    recT = asm.GetType("GameMod.D3Sidecar+ScriptStateActionRecord");
    condT = asm.GetType("GameMod.D3Sidecar+GuardConditionRecord");
    reactorsT = asm.GetType("GameMod.D3Reactors");
    Check("types present", core != null && recT != null, true);
    Check("ChainId field present",
      recT.GetField("ChainId") != null, true);
    Check("CancelChainDownstream present",
      core.GetMethod("CancelChainDownstream") != null, true);

    // --- A: success timeline, exit clock runs out ---
    object store = NewStore(1f);
    IList acts = Actions();
    Call(core, "ScheduleRoot", store, acts, 4, 0f, false);
    Step(store, 0f);
    Check("A t0 shown timer id", Get(store, "ShownTimerId"), 2);
    Check("A t0 HUD defend 12:00", Hud(store, 0f), "12:00");
    Check("A t719 HUD 0:01", Hud(store, 719f), "0:01");
    var e720 = Step(store, 720f);
    Console.WriteLine("A 720: " + string.Join(" | ", e720));
    Check("A ctr69 counted", Fires(store, 69), 1);
    Check("A t720 HUD hidden (60s unshown)", Hud(store, 720f), null);
    Check("A t779 HUD still hidden", Hud(store, 779f), null);
    var e780 = Step(store, 780f);
    Console.WriteLine("A 780: " + string.Join(" | ", e780));
    Check("A ctr29 counted", Fires(store, 29), 1);
    Check("A t780 shown timer id", Get(store, "ShownTimerId"), 3);
    Check("A t780 HUD 0:30", Hud(store, 780f), "0:30");
    Check("A t809 HUD 0:01", Hud(store, 809f), "0:01");
    var e810 = Step(store, 810f);
    Console.WriteLine("A 810: " + string.Join(" | ", e810));
    Check("A end_level fired at 810", Get(store, "EndLevelFired"), true);
    Check("A ctr39 counted", Fires(store, 39), 1);
    // fail check after success must stay silent even if a
    // reactor dies late (ctr69>0): var1 -> 3, fire root 36
    ((IDictionary)Get(store, "Vars"))[1] = 3f;
    Call(core, "ScheduleRoot", store, acts, 36, 820f, false);
    var e820 = Step(store, 823f);
    Console.WriteLine("A 820 failcheck: " + string.Join(" | ", e820));
    Check("A no fail_level after success",
      Get(store, "LevelFailed"), false);
    // serialize/restore counted blocks + fires
    string text = (string)Call(core, "Serialize", store, 823f);
    object restored = Call(core, "Restore", text);
    Check("A restore ctr69", Fires(restored, 69), 1);
    Check("A restore ctrblock lines",
      text.Contains("ctrblock"), true);

    // --- B: fail path, 3 reactors dead before 720 ---
    store = NewStore(3f);
    acts = Actions();
    Call(core, "ScheduleRoot", store, acts, 4, 0f, false);
    Step(store, 0f);
    var b720 = Step(store, 720f);
    Console.WriteLine("B 720: " + string.Join(" | ", b720));
    Check("B ctr69 not counted (guard skip)", Fires(store, 69), 0);
    var b780 = Step(store, 780f);
    var b810 = Step(store, 810f);
    Console.WriteLine("B 780/810: " + string.Join(" | ", b780) +
      " // " + string.Join(" | ", b810));
    Check("B no 30s stage after failed defend", b780.Count, 0);
    Check("B no exit end_level after failed defend",
      Get(store, "EndLevelFired"), false);
    Check("B shown timer never 3", Get(store, "ShownTimerId"), 2);
    // fail interval fires: root36 at 100, fail at 103
    store = NewStore(3f);
    acts = Actions();
    Call(core, "ScheduleRoot", store, acts, 36, 100f, false);
    Step(store, 100f);
    var bf = Step(store, 103f);
    Console.WriteLine("B fail: " + string.Join(" | ", bf));
    Check("B fail_level applied", bf.Exists(
      x => x.Contains("fail")), true);
    Check("B ctr74 counted", Fires(store, 74), 1);

    // --- C: exit trigger before 780, exit clock blocked ---
    store = NewStore(0f);
    acts = Actions();
    Call(core, "ScheduleRoot", store, acts, 4, 0f, false);
    Step(store, 0f); Step(store, 720f);
    Call(core, "ScheduleRoot", store, acts, 11, 750f, false);
    Step(store, 750f);
    Check("C ctr11 counted", Fires(store, 11), 1);
    Step(store, 780f);
    var c810 = Step(store, 810f);
    Console.WriteLine("C 810: " + string.Join(" | ", c810));
    Check("C exit clock end blocked after exit",
      Get(store, "EndLevelFired"), false);
    Check("C ctr39 not counted (guard skip)", Fires(store, 39), 0);

    Console.WriteLine("FAILS " + fails);
    Environment.Exit(fails == 0 ? 0 : 1);
  }
}
