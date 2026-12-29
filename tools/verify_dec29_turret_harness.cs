using System;
using System.Reflection;
using UnityEngine;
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
    var ta=asm.GetType("GameMod.TurretAim");
    Check("TurretAim type exists",ta!=null,true);
    // Embedded $fov census: 8 types
    var ec=ta==null?null:ta.GetProperty("EmbeddedCount",BindingFlags.Public|BindingFlags.Static);
    Check("EmbeddedCount",ec==null?null:ec.GetValue(null,null),8);
    // Pitch clamp = fov/2 (Repeater 85 -> 42.5, cons 45 -> 22.5)
    CheckF("PitchLimit Repeater 85",Call(ta,"PitchLimitDeg",85f),42.5f);
    CheckF("PitchLimit cons 45",Call(ta,"PitchLimitDeg",45f),22.5f);
    CheckF("ClampPitch 80 in 85",Call(ta,"ClampPitchDeg",80f,85f),42.5f);
    CheckF("ClampPitch -80 in 85",Call(ta,"ClampPitchDeg",-80f,85f),-42.5f);
    CheckF("ClampPitch 10 in 85",Call(ta,"ClampPitchDeg",10f,85f),10f);
    // YawPitchDeg pure math
    if(ta!=null){
      var m=ta.GetMethod("YawPitchDeg",BindingFlags.Public|BindingFlags.Static);
      if(m==null){ Check("YawPitchDeg exists",false,true); }
      else {
        object[] a1=new object[]{new Vector3(1f,0f,0f),85f,0f,0f};
        m.Invoke(null,a1);
        CheckF("Yaw target +X",a1[2],90f);
        CheckF("Pitch target +X level",a1[3],0f);
        object[] a2=new object[]{new Vector3(0f,10f,1f),85f,0f,0f};
        m.Invoke(null,a2);
        CheckF("Pitch steep up clamped",a2[3],42.5f);
        object[] a3=new object[]{new Vector3(0f,-1f,1f),120f,0f,0f};
        m.Invoke(null,a3);
        CheckF("Pitch -45 in Lance 120",a3[3],-45f);
        object[] a4=new object[]{new Vector3(-1f,0f,-1f),90f,0f,0f};
        m.Invoke(null,a4);
        CheckF("Yaw behind-left",a4[2],-135f);
      }
    }
    // Budget bypass radius = max(awaken, fire): Repeater
    // Trainee awaken80 fire128 at 115m must bypass (live
    // declined probes max 115.1); at 140 must queue.
    var fb=asm.GetType("GameMod.D3FrameBudget");
    Check("Bypass Repeater 115 awaken80 fire128",Call(fb,"PriorityBypass",115f,0,80f,128f),true);
    Check("Bypass Repeater 140 awaken80 fire128",Call(fb,"PriorityBypass",140f,0,80f,128f),false);
    Check("Bypass Pest 100 awaken80 fire121",Call(fb,"PriorityBypass",100f,0,80f,121f),true);
    Check("Bypass floor50 40 awaken0 fire0",Call(fb,"PriorityBypass",40f,0,0f,0f),true);
    Check("Bypass aware far",Call(fb,"PriorityBypass",500f,1,80f,128f),true);
    // Old 3-arg overload still works (detect behaviour)
    Check("Bypass 3arg 70 awaken80",Call(fb,"PriorityBypass",70f,0,80f),true);
    Check("Bypass 3arg 90 awaken80",Call(fb,"PriorityBypass",90f,0,80f),false);
    Console.WriteLine("FAILS "+fails);
    Environment.Exit(fails==0?0:1);
  }
}
