// Dec29 console-ports bundles harness. Pure decisions
// via reflection; bad control = pre-bundle DLL.
using System;
using System.IO;
using System.Reflection;
using System.Text;
class Harness {
 static int fails;
 static void Check(string n,bool ok,object d){
  Console.WriteLine((ok?"PASS ":"FAIL ")+n+" "+d);
  if(!ok)fails++; }
 static object Call(Assembly a,string t,string m,
  params object[] args){
  Type ty=a.GetType(t); if(ty==null)return null;
  MethodInfo mi=ty.GetMethod(m,BindingFlags.Public|
   BindingFlags.NonPublic|BindingFlags.Static);
  if(mi==null)return null;
  try{return mi.Invoke(null,args);}
  catch(Exception ex){Console.WriteLine("CALLFAIL "+
   t+"."+m+" "+ex.InnerException);return null;} }
 static bool T(object v){return v is bool&&(bool)v;}
 static bool F(object v){return v is bool&&!(bool)v;}
 static bool Eq(object v,int w){return v is int&&(int)v==w;}
 static void Main(string[] args){
  Assembly a=Assembly.LoadFrom(args[0]);
  string B="GameMod.D3FrameBudget";
  // Bundle A budgets
  Check("A.budget.vis",Eq(Call(a,B,"BudgetFor",0),8),"8/f");
  Check("A.budget.target",Eq(Call(a,B,"BudgetFor",1),3),"3/f");
  Check("A.budget.memory",Eq(Call(a,B,"BudgetFor",2),8),"8/scan");
  Check("A.budget.matcen",Eq(Call(a,B,"BudgetFor",3),2),"2/tick");
  Check("A.budget.script",Eq(Call(a,B,"BudgetFor",4),4),"4/poll");
  Check("A.budget.guide",Eq(Call(a,B,"BudgetFor",5),1),"1/f");
  // Herd: 64 vis due same frame
  Check("A.herd.maxperframe",Eq(Call(a,B,
   "HerdMaxPerFrame",64,0,true),8),"capped 8");
  Check("A.herd.badcontrol",Eq(Call(a,B,
   "HerdMaxPerFrame",64,0,false),64),
   "unbounded reproduces herd spike 64");
  Check("A.herd.drain",Eq(Call(a,B,
   "HerdDrainFrames",64,0,true),8),"drains 8 frames");
  Check("A.herd.maxdefer",Eq(Call(a,B,
   "HerdMaxDeferral",64,0,true),7),"max defer 7f bounded");
  Check("A.herd.target",Eq(Call(a,B,
   "HerdDrainFrames",30,1,true),10),"30 target/3=10f");
  Check("A.bounded",T(Call(a,B,"BoundedDrain",500,0)),
   "500 queue bounded");
  Check("A.priority.near",T(Call(a,B,"PriorityBypass",
   10f,0)),"near never deferred");
  Check("A.priority.aware",T(Call(a,B,"PriorityBypass",
   500f,1)),"aware never deferred");
  Check("A.priority.far",F(Call(a,B,"PriorityBypass",
   500f,0)),"far unaware deferrable");
  string Fps="GameMod.D3FpsAttr";
  Check("A.toggle.budgetsoff",T(Call(a,Fps,
   "BudgetsOff",4)),"F10 state4 bad control");
  Check("A.toggle.sleep",T(Call(a,Fps,"SleepOn",5)),
   "F10 state5 sleep");
  Check("A.toggle.default",F(Call(a,Fps,"BudgetsOff",0))
   &&F(Call(a,Fps,"SleepOn",0)),"default budgets on sleep off");
  // Bundle B hot/cold (present from bundle B on)
  string H="GameMod.D3HotCold";
  if(a.GetType(H)!=null){
   Check("B.scan.bounded",T(Call(a,H,"ScanBounded",
    10000,64)),"per-frame index bounded");
   Check("B.scan.badcontrol",F(Call(a,H,"ScanBounded",
    10000,10000)),"whole-table scan unbounded");
   Check("B.chunk",Eq(Call(a,H,"ChunkCount",1000,64),16),
    "1000/64=16 chunks");
  }
  // Bundle C sleep (present from bundle C on)
  string S="GameMod.D3ObjectSleep";
  if(a.GetType(S)!=null){
   // args: distM, aware, idle, excluded
   Check("C.sleep.faridle",T(Call(a,S,"ShouldSleep",
    400f,false,true,false)),"far idle unaware sleeps");
   Check("C.sleep.aware",F(Call(a,S,"ShouldSleep",
    400f,true,true,false)),"aware never sleeps");
   Check("C.sleep.near",F(Call(a,S,"ShouldSleep",
    100f,false,true,false)),"inside wake radius awake");
   Check("C.sleep.excluded",F(Call(a,S,"ShouldSleep",
    400f,false,true,true)),"excluded never sleeps");
   Check("C.sleep.busy",F(Call(a,S,"ShouldSleep",
    400f,false,false,false)),"non-idle never sleeps");
   Check("C.wake.gt.sight",T(Call(a,S,"WakeRadiusSafe")),
    "wake radius > sight+weapon");
  }
  // Bundle D view cull knob
  string V="GameMod.D3MineView";
  if(a.GetType(V)!=null){
   Check("D.default.off",F(Call(a,V,"EnabledDefault")),
    "knob default off");
   Check("D.fade.before.pop",T(Call(a,V,
    "FadeBeforePop",100f,120f)),"fade starts before cull");
   Check("D.fade.bad",F(Call(a,V,"FadeBeforePop",
    130f,120f)),"fade after cull = pop risk");
  }
  string txt=Encoding.Unicode.GetString(
   File.ReadAllBytes(args[0]));
  foreach(string s in new[]{"D3FrameBudget","budgets-off",
   "maxDefF"})
   Check("str."+s,txt.Contains(s),"present");
  Console.WriteLine("FAILS: "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
