// Dec29 L6 boss activation harness. Pure decisions via
// reflection; bad control = live DLL 649FBA89 (must FAIL
// door plane, boss wake, wind, afterburner alarm).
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
 static bool Near(object v,float w){
  return v is float&&Math.Abs((float)v-w)<0.01f;}
 static void Main(string[] args){
  Assembly a=Assembly.LoadFrom(args[0]);
  string C="GameMod.CircularDoorPatch";
  Check("door.plane.boss",Eq(Call(a,C,
   "PropDoorPlaneAxis",3.82f,34.22f,27.99f),0),
   "YZ plane axis0");
  Check("door.plane.xy",Eq(Call(a,C,
   "PropDoorPlaneAxis",8.15f,6.09f,1.4f),2),
   "XY plane axis2");
  Check("door.plane.hatch",Eq(Call(a,C,
   "PropDoorPlaneAxis",5.65f,0.25f,5.06f),1),
   "XZ plane axis1");
  Check("door.remap.yaw",Near(Call(a,C,
   "PropDoorRemapYawDeg",0),90f),"YZ yaw90");
  Check("door.remap.xy",Near(Call(a,C,
   "PropDoorRemapYawDeg",2),0f),"XY identity");
  Check("door.held.blocks",T(Call(a,C,
   "ScriptHeldOpenBlocksClose",true,false)),
   "script-open holds before arrival");
  Check("door.held.arrived",F(Call(a,C,
   "ScriptHeldOpenBlocksClose",true,true)),
   "normal stay/close after arrival");
  string R="GameMod.D3Reactors";
  Check("boss.doorwait",Near(Call(a,R,
   "BossDoorWaitS"),8f),"H_DOOR_WAIT_TIME 8s");
  Check("boss.rise",Near(Call(a,R,
   "BossRiseVelMs"),13f),"65 D3 u/s x0.2");
  Check("boss.melee.range",Near(Call(a,R,
   "BossMeleeRangeM"),10f),"50 D3 x0.2");
  Check("boss.revive.shields",Near(Call(a,R,
   "BossReviveShields",6000f),20f),
   "death-charge shields 20 not full");
  object wf=Call(a,R,"BossWakeFrame",126f,167f,5.857f,1f);
  Check("boss.wake.frame",wf is float&&(float)wf>126f,
   "frame leaves 126 hold -> slag guard fires "+wf);
  Check("boss.wake.clamp",Near(Call(a,R,
   "BossWakeFrame",166f,167f,5.857f,1f),167f),
   "clamps at idle end");
  Check("boss.mode.melee",Eq(Call(a,R,
   "BossCombatMode",5f,6000f,6000f),1),"close=melee");
  Check("boss.mode.ranged",Eq(Call(a,R,
   "BossCombatMode",50f,6000f,6000f),2),"far=ranged");
  Check("boss.mode.veryhurt",Eq(Call(a,R,
   "BossCombatMode",50f,1000f,6000f),1),
   "shields<1/3 force melee");
  string W="GameMod.D3WindCore";
  Check("wind.terminal30",Near(Call(a,W,
   "TerminalMs",30f),27f),"speed30 chute 27 m/s");
  Check("wind.terminal10",Near(Call(a,W,
   "TerminalMs",10f),9f),"speed10 outruns ship drift");
  Check("wind.terminal1",Near(Call(a,W,
   "TerminalMs",1f),0.9f),"speed1 gentle");
  object wd=Call(a,W,"WindVelocityDelta",0f,30f,1f);
  Check("wind.carry1s",wd is float&&(float)wd>15f,
   "1s carry delta "+wd+" m/s (was ~4.7)");
  string E="GameMod.D3Economy";
  Check("ab.gate",Near(Call(a,E,"EmptyGateTimer"),5f),
   "empty gate full span");
  Check("ab.crossings.new",Eq(Call(a,E,
   "StockReadyAlarmCrossings",5f,0.0167f,0f,600),0),
   "energy0 600 ticks zero ready alarms");
  Check("ab.crossings.bad",Eq(Call(a,E,
   "StockReadyAlarmCrossings",0.001f,0.0167f,0f,600),600),
   "old 0.001 gate alarms every tick (bad control)");
  Check("ab.alarm.edge",T(Call(a,E,
   "DepletionAlarmDecision",0.1f,0f,false)),
   "depletion edge alarms once");
  Check("ab.alarm.suppressed",F(Call(a,E,
   "DepletionAlarmDecision",0f,0f,true)),
   "empty+energy0 suppressed");
  Check("ab.alarm.rearm",T(Call(a,E,
   "DepletionAlarmRearm",1f)),"refill re-arms");
  byte[] raw=File.ReadAllBytes(args[0]);
  // #US heap strings may sit at odd offsets.
  string txt=Encoding.Unicode.GetString(raw)+
   Encoding.Unicode.GetString(raw,1,raw.Length-1);
  foreach(string s in new[]{"WAKE intro cutscene",
   "plane_axis=","tank depleted","COMBAT (movie end"})
   Check("str."+s,txt.Contains(s),"present");
  Console.WriteLine("FAILS: "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
