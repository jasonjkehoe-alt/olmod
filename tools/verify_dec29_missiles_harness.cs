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
    // Smart/Cyclone alias (92 census failures)
    var pw=asm.GetType("GameMod.PlayerWeapons");
    Check("alias NOVA->MISSILE_SMART",Call(pw,"CarrierNameMatches","NOVA","MISSILE_SMART"),true);
    Check("alias CYCLONE->MISSILE_POD",Call(pw,"CarrierNameMatches","CYCLONE","MISSILE_POD"),true);
    Check("plasma CYCLONE suffix kept",Call(pw,"CarrierNameMatches","CYCLONE","WEAPON_CYCLONE"),true);
    Check("NOVA not falcon",Call(pw,"CarrierNameMatches","NOVA","MISSILE_FALCON"),false);
    Check("DEVASTATOR not smart",Call(pw,"CarrierNameMatches","DEVASTATOR","MISSILE_SMART"),false);
    Check("HUNTER suffix",Call(pw,"CarrierNameMatches","HUNTER","MISSILE_HUNTER"),true);
    Check("CarrierAlias NOVA",Call(pw,"CarrierAlias","NOVA"),"MISSILE_SMART");
    Check("CarrierAlias CYCLONE",Call(pw,"CarrierAlias","CYCLONE"),"MISSILE_POD");
    // Trail core
    var tc=asm.GetType("GameMod.D3TrailSyncCore");
    Check("hide stock mesh",Call(tc,"HideRenderer",false,false),true);
    Check("keep trail renderer",Call(tc,"HideRenderer",false,true),false);
    Check("keep visual",Call(tc,"HideRenderer",true,false),false);
    Check("sync present PE",Call(tc,"SyncTrail",true),true);
    Check("suppressed bolt PE untouched",Call(tc,"SyncTrail",false),false);
    // Smart burst: stock 15 minis, cap 5
    int remaining=5, kept=0, killed=0;
    for(int i=0;i<15;i++){
      object d=Call(tc,"SmartMiniDecision",true,remaining);
      if(d!=null && (int)d==1){ kept++; remaining--; } else killed++;
    }
    Check("smart burst kept of 15",kept,5);
    Check("smart burst killed of 15",killed,10);
    Check("unarmed mini keeps",Call(tc,"SmartMiniDecision",false,0),1);
    Check("burst armed in window",Call(tc,"BurstArmed",10.5f,11f),true);
    Check("burst expired",Call(tc,"BurstArmed",12f,11f),false);
    // Guided pilot core
    var gp=asm.GetType("GameMod.D3GuidedPilotCore");
    Check("pilot flat SP",Call(gp,"PilotAllowed",false,false),true);
    Check("pilot VR fallback",Call(gp,"PilotAllowed",true,false),false);
    Check("pilot MP fallback",Call(gp,"PilotAllowed",false,true),false);
    CheckF("pitch full 0.5s",Call(gp,"SteerDeg",0,1f,0.5f),60f);
    CheckF("yaw half 1s",Call(gp,"SteerDeg",1,0.5f,1f),60f);
    CheckF("roll full 0.5s",Call(gp,"SteerDeg",2,1f,0.5f),90f);
    CheckF("steer clamp",Call(gp,"SteerDeg",0,3f,1f),120f);
    Check("timeout 29.9",Call(gp,"TimeoutDue",29.9f),false);
    Check("timeout 30",Call(gp,"TimeoutDue",30f),true);
    Check("detonate grace blocks",Call(gp,"DetonateDue",0.2f,true),false);
    Check("detonate after grace",Call(gp,"DetonateDue",1f,true),true);
    Console.WriteLine("FAILS "+fails);
    Environment.Exit(fails==0?0:1);
  }
}
