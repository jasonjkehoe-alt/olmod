using System;
using System.Reflection;
// Dec29 bot-behavior audit verifier harness.
// Kinds: evader1 ais2 melee3 guard4 stalker5 meleehome6
// nest7 skiff8 getto9 stinger10 sixgun11 spy12 manta13.
// D3 truth: all driven goal legs stop=false (full goal
// speed); MOVE_RELATIVE flee/strafe/approach at attack
// speed; fire gate dot 0.93 = 21.57 deg; matcen cycle
// uncapped. Control RAS1: combat=normal=flee=8 m/s
// (maxvel40 atk1.0 flee1.0 x0.20), accel 16, circle 5m
// -- speeds unchanged by this slice.
class H {
  static int fails=0;
  static object Call(Type t,string n,params object[] a){
    if(t==null) return null;
    foreach(var m in t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)){
      if(m.Name!=n) continue;
      var ps=m.GetParameters(); if(ps.Length!=a.Length) continue;
      bool ok=true;
      for(int i=0;i<ps.Length;i++)
        if(a[i]==null || !ps[i].ParameterType.IsInstanceOfType(a[i])) ok=false;
      if(ok) return m.Invoke(null,a);
    }
    return null;
  }
  static void CheckF(string name,object got,float want){
    bool ok = got!=null && Math.Abs(Convert.ToSingle(got)-want)<0.02f;
    Console.WriteLine((ok?"PASS ":"FAIL ")+name+" got="+(got??"null")+" want="+want);
    if(!ok) fails++;
  }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var ev=asm.GetType("GameMod.EvaderDriver");
    var sw=asm.GetType("GameMod.SurfaceWalker");
    var ra=asm.GetType("GameMod.D3Difficulty");
    var mc=asm.GetType("GameMod.MatcenD3Consumer");
    // No braking on any driven leg (live brakes band kinds)
    CheckF("ChargeSpeed evader full",Call(ev,"ChargeSpeed",1,true,9.6f,16f,2f),9.6f);
    CheckF("ChargeSpeed nest full",Call(ev,"ChargeSpeed",7,false,12f,4f,3f),12f);
    CheckF("ChargeSpeed stinger far full",Call(ev,"ChargeSpeed",10,false,15f,4f,5f),15f);
    CheckF("ChargeSpeed guard home full",Call(ev,"ChargeSpeed",4,false,8f,4f,1f),8f);
    CheckF("ChargeSpeed Tubbs control",Call(ev,"ChargeSpeed",3,true,18f,4f,2.3f),18f);
    // D3 linear stop taper (wander only)
    CheckF("StopTaper half",Call(ev,"StopTaperSpeed",10f,10f,5f,10f),5.02f);
    CheckF("StopTaper outside",Call(ev,"StopTaperSpeed",10f,10f,5f,25f),10f);
    CheckF("StopTaper at point",Call(ev,"StopTaperSpeed",10f,10f,5f,0f),0f);
    // Goal speeds by kind
    CheckF("Approach stinger combat",Call(ev,"ApproachSpeedForKind",10,false,15f,10f),15f);
    CheckF("Approach sixgun combat",Call(ev,"ApproachSpeedForKind",11,false,15f,10f),15f);
    CheckF("Approach skiff normal",Call(ev,"ApproachSpeedForKind",8,false,15f,10f),10f);
    CheckF("Approach melee inelig normal",Call(ev,"ApproachSpeedForKind",3,false,15f,10f),10f);
    CheckF("Approach melee elig combat",Call(ev,"ApproachSpeedForKind",3,true,15f,10f),15f);
    CheckF("Strafe sixgun combat",Call(ev,"StrafeSpeedForKind",11,false,15f,10f),15f);
    CheckF("Strafe skiff normal",Call(ev,"StrafeSpeedForKind",8,false,15f,10f),10f);
    CheckF("Retreat skiff 1.6n",Call(ev,"RetreatSpeedForKind",8,15f,10f),16f);
    CheckF("Retreat nest combat",Call(ev,"RetreatSpeedForKind",7,15f,10f),15f);
    CheckF("Retreat guard normal",Call(ev,"RetreatSpeedForKind",4,15f,10f),10f);
    CheckF("DodgeGoalSpeed max goal",Call(ev,"DodgeGoalSpeed",6f,12f),12f);
    CheckF("DodgeGoalSpeed max dodge",Call(ev,"DodgeGoalSpeed",14f,12f),14f);
    // Walker flee band
    CheckF("Walker flee evader1 attack",Call(sw,"FleeBandSpeed",(int?)2,7f,7f,5f),7f);
    CheckF("Walker flee evader2 normal",Call(sw,"FleeBandSpeed",(int?)3,9f,6f,5f),6f);
    CheckF("Walker flee ais flee%",Call(sw,"FleeBandSpeed",(int?)5,9f,6f,5f),5f);
    // Fire gate dot 0.93
    CheckF("FireAngle no lead",Call(ra,"FireAngleDeg",0f),21.57f);
    CheckF("FireAngle lead halved",Call(ra,"FireAngleDeg",0.5f),10.78f);
    // Matcen cycle uncapped; control unchanged
    CheckF("SpawnInterval Bay36 601",Call(mc,"SpawnInterval",600f,600f,1f),601f);
    CheckF("SpawnInterval 21s",Call(mc,"SpawnInterval",20f,20f,1f),21f);
    CheckF("SpawnInterval control 2.5",Call(mc,"SpawnInterval",2f,1f,1f),2.5f);
    CheckF("ScriptWait uncapped",Call(mc,"ScriptWait",601f),601f);
    CheckF("ScriptWait guard",Call(mc,"ScriptWait",0f),0.5f);
    // 1-D sim: nest-style approach, gap 30 -> standoff 8,
    // speed 8 accel 4 from rest. Full-speed goal vs old
    // sqrt braking cap on gap-to-standoff.
    double tFull=Sim(false), tBrake=Sim(true);
    Console.WriteLine("sim approach full t="+tFull.ToString("F2")+"s old-braking t="+tBrake.ToString("F2")+"s");
    CheckF("sim full faster", tFull<tBrake?1f:0f, 1f);
    Console.WriteLine("FAILS "+fails);
    Environment.Exit(fails==0?0:1);
  }
  static double Sim(bool braking){
    double gap=30, v=0, t=0, dt=1.0/60;
    while(gap>8 && t<30){
      double goal=8;
      if(braking) goal=Math.Min(8, Math.Sqrt(2*4*Math.Max(0,gap-8))+0.5);
      double dv=goal-v; double cap=4*dt;
      v += Math.Max(-cap, Math.Min(cap, dv));
      gap -= v*dt; t += dt;
    }
    return t;
  }
}
