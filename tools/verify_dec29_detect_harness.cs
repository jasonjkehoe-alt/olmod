using System;
using System.Reflection;
class H {
  static int fails=0;
  static object Call(Type t,string n,params object[] a){
    if(t==null) return null;
    foreach(var m in t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)){
      if(m.Name!=n) continue;
      var ps=m.GetParameters(); if(ps.Length!=a.Length) continue;
      bool ok=true;
      for(int i=0;i<ps.Length;i++){
        object v=a[i];
        if(v==null){ if(ps[i].ParameterType.IsValueType && Nullable.GetUnderlyingType(ps[i].ParameterType)==null) ok=false; }
        else if(!ps[i].ParameterType.IsInstanceOfType(v)){
          var u=Nullable.GetUnderlyingType(ps[i].ParameterType);
          if(u==null || !u.IsInstanceOfType(v)) ok=false;
        }
      }
      if(ok) return m.Invoke(null,a);
    }
    return null;
  }
  static void Check(string name,object got,object want){
    bool ok = got!=null && got.ToString()==want.ToString();
    Console.WriteLine((ok?"PASS ":"FAIL ")+name+" got="+(got??"null")+" want="+want);
    if(!ok) fails++;
  }
  static void CheckF(string name,object got,float want){
    bool ok = got!=null && Math.Abs(Convert.ToSingle(got)-want)<0.01f;
    Console.WriteLine((ok?"PASS ":"FAIL ")+name+" got="+(got??"null")+" want="+want);
    if(!ok) fails++;
  }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var diff=asm.GetType("GameMod.D3Difficulty");
    // D3 sight 100 / track 160, vis {0.8,0.9,1,1.1,1.2}
    float[] sight={80,90,100,110,120};
    for(int i=0;i<5;i++) CheckF("AwakenDist sight diff"+i,Call(diff,"AwakenDist",100f,160f,false,i),sight[i]);
    CheckF("AwakenDist alerted Trainee",Call(diff,"AwakenDist",100f,160f,true,0),128f);
    CheckF("FireDist Pest Trainee min(128,121)",Call(diff,"FireDist",160f,(float?)121f,0),121f);
    CheckF("FireDist Pest Hotshot min(160,121)",Call(diff,"FireDist",160f,(float?)121f,2),121f);
    var fb=asm.GetType("GameMod.D3FrameBudget");
    Check("Budget vis",Call(fb,"BudgetFor",0),16);
    Check("Budget target",Call(fb,"BudgetFor",1),8);
    Check("Budget memory",Call(fb,"BudgetFor",2),32);
    // Chamber spider at 70m, awaken 80: must bypass (old <50 queued it)
    Check("PriorityBypass 70m awaken80",Call(fb,"PriorityBypass",70f,0,80f),true);
    Check("PriorityBypass 90m awaken80",Call(fb,"PriorityBypass",90f,0,80f),false);
    Check("PriorityBypass 40m awaken0 floor50",Call(fb,"PriorityBypass",40f,0,0f),true);
    Check("PriorityBypass aware far",Call(fb,"PriorityBypass",500f,1,80f),true);
    Check("DeferAgeExpired 14",Call(fb,"DeferAgeExpired",14),false);
    Check("DeferAgeExpired 15",Call(fb,"DeferAgeExpired",15),true);
    Check("HerdMaxDeferral target 150",Call(fb,"HerdMaxDeferral",150,1,true),18);
    var sl=asm.GetType("GameMod.D3ObjectSleep");
    var cap=sl==null?null:sl.GetField("kSightCapM",BindingFlags.Public|BindingFlags.Static);
    CheckF("kSightCapM",cap==null?null:cap.GetValue(null),120f);
    Check("WakeRadiusSafe",Call(sl,"WakeRadiusSafe"),true);
    Check("ShouldSleep 100m aware-ish idle",Call(sl,"ShouldSleep",100f,false,true,false),false);
    Check("ShouldSleep 230m idle unaware",Call(sl,"ShouldSleep",230f,false,true,false),true);
    Check("ShouldSleep 230m aware",Call(sl,"ShouldSleep",230f,true,true,false),false);
    var eg=asm.GetType("GameMod.EntityDistanceGate");
    Check("EntityGate 150m wasFar",Call(eg,"DecideEntityGate",false,150f),true);
    Check("EntityGate 190m wasNear",Call(eg,"DecideEntityGate",true,190f),false);
    var lb=asm.GetType("GameMod.LightBudget");
    Check("LightGate 150m range10",Call(lb,"DecideLightGate",false,150f,10f),true);
    Console.WriteLine("FAILS "+fails);
    Environment.Exit(fails==0?0:1);
  }
}
