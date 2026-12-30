// Dec30 L6 boss-disappear + ghost + reveal-door
// harness. Bad control = live 9CA1324F (boss-revive2
// on HUD 41773435): must FAIL the new checks.
// Jason flight Dec30 10:19 session on 9CA1324F:
// boss bar present, ghost double/glitching, killed
// boss -> disappeared, no revive, fields up, stuck.
// Log: death stage1 L17518, NO guard210/script53/
// 56/57/REVIVED, NO lethal-clamp line; Vauss kill
// from 107 shields. Stock IL: m_hp -= damage *
// dl_destroyable_hp_scale[DifficultyLevel] (1.2 at
// difficulty 0), StartExploding at m_hp<=0. Raw-
// damage guard let raw<hp<=raw*1.2 slip through.
// Ghost: ClutterAnimation bound Humonculous1 cycle
// 126->167 (log L15283) AND PlayBossCycle drove
// same children at another phase. Door: log
// SetPosition f=1 instant snap at heal wake; D3
// scripts 23/24 unlock+1s, cinematic14+aDoorSetPos
// (BossDoor,1), door page open_s=8 close 0.3 stay 8.
using System;
using System.IO;
using System.Reflection;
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
 static bool Near(object v,float w){
  return v is float&&Math.Abs((float)v-w)<0.01f;}
 static bool IsI(object v,int w){
  return v is int&&(int)v==w;}
 static bool IsB(object v,bool w){
  return v is bool&&(bool)v==w;}
 static void Main(string[] args){
  string dir=Path.GetDirectoryName(
   Path.GetFullPath(args[0]));
  AppDomain.CurrentDomain.AssemblyResolve+=
   delegate(object s,ResolveEventArgs e){
    string p=Path.Combine(dir,
     new AssemblyName(e.Name).Name+".dll");
    return File.Exists(p)?Assembly.LoadFrom(p):null;};
  Assembly a=Assembly.LoadFrom(args[0]);
  string R="GameMod.D3Reactors";
  string C="GameMod.CircularDoorPatch";
  string D="GameMod.D3Difficulty";
  // --- delivered damage (stock scale 1.2) ---
  Check("eff.1.2",Near(Call(a,R,
   "BossEffectiveDamage",10f,1.2f),12f),
   "raw10 delivered12 at scale1.2");
  Check("eff.scale1",Near(Call(a,R,
   "BossEffectiveDamage",10f,1f),10f),
   "control scale1 identity");
  Check("eff.badscale",Near(Call(a,R,
   "BossEffectiveDamage",10f,0f),10f),
   "bad scale falls back to raw");
  // The flight slip: hp 20, raw 17, shields stale
  // 107: raw guard mode0 (17<20,17<107) passed
  // stock, delivered 20.4 killed the Go. Scaled
  // guard must catch as mode2 manual.
  Check("mode.slip",IsI(Call(a,R,
   "BossDamageModeScaled",20f,17f,107f,1.2f),2),
   "raw17/hp20/scale1.2 caught manual, no stock kill");
  Check("mode.slip.oldfails",IsI(Call(a,R,
   "BossDamageMode",20f,17f,107f),0),
   "control: old raw guard passes it (the bug)");
  Check("mode.lethal",IsI(Call(a,R,
   "BossDamageModeScaled",100f,90f,107f,1.2f),1),
   "delivered108>=shields107 lethal clamp");
  Check("mode.normal",IsI(Call(a,R,
   "BossDamageModeScaled",100f,10f,107f,1.2f),0),
   "small hit stock pass");
  Check("mode.revive20",IsI(Call(a,R,
   "BossDamageModeScaled",20f,17f,20f,1.2f),1),
   "revive pool20: delivered20.4 is real second kill");
  Check("mode.corpse",IsI(Call(a,R,
   "BossDamageModeScaled",1f,10f,0f,1.2f),1),
   "shields0 lethal-class (corpse skip upstream)");
  // Lethal clamp delivered must leave hp>=1:
  // raw=(hp-1)/1.2, delivered=hp-1 exactly.
  object cl=Call(a,R,"BossClampLethalScaled",
   100f,500f,1.2f);
  Check("clamp.scaled",cl is float&&
   Math.Abs((float)cl*1.2f-99f)<0.01f,
   "clamp raw "+cl+" delivered99 hp100->1");
  object cl2=Call(a,R,"BossClampLethalScaled",
   6f,500f,1.2f);
  Check("clamp.smallhp",cl2 is float&&
   Math.Abs((float)cl2*1.2f-5f)<0.01f,
   "hp6 clamp delivered5 (old raw5 delivered6 killed)");
  Check("clamp.floor",Near(Call(a,R,
   "BossClampLethalScaled",1f,500f,1.2f),0f),
   "hp at floor: zero damage");
  Check("clamp.nonlethal",Near(Call(a,R,
   "BossClampLethalScaled",100f,10f,1.2f),10f),
   "non-lethal unchanged");
  Check("stockscale.table",Near(Call(a,D,
   "StockDestroyableScale",0),1.2f),
   "difficulty0 stock scale 1.2");
  Check("stockscale.hotshot",Near(Call(a,D,
   "StockDestroyableScale",2),1.0f),
   "difficulty2 scale 1.0 control");
  // --- clutter ownership (ghost double) ---
  Check("own.boss",IsB(Call(a,R,
   "AnimGuardOwnsCycle",true,true,0f),true),
   "anim-guard graft at instance: reactors own pose");
  Check("own.clutter",IsB(Call(a,R,
   "AnimGuardOwnsCycle",false,true,0f),false),
   "control non-guard clutter still cycles");
  Check("own.othergname",IsB(Call(a,R,
   "AnimGuardOwnsCycle",true,false,0f),false),
   "different model not owned");
  Check("own.far",IsB(Call(a,R,
   "AnimGuardOwnsCycle",true,true,30f),false),
   "same model far instance not owned");
  // --- reveal door drive (D3 open 8 / close 0.3) ---
  Check("door.state.open",IsI(Call(a,C,
   "DoorSetPosState",0f,1f),1),
   "setpos1 from closed = opening, not snap-open");
  Check("door.state.close",IsI(Call(a,C,
   "DoorSetPosState",1f,0f),3),
   "setpos0 from open = closing");
  Check("door.state.held",IsI(Call(a,C,
   "DoorSetPosState",1f,1f),2),
   "already open stays open");
  Check("door.step.1s",Near(Call(a,C,
   "DoorSetPosStep",0f,1f,1f,8f,0.3f),0.125f),
   "1s into 8s D3 open: f=0.125 (visible slide)");
  Check("door.step.8s",Near(Call(a,C,
   "DoorSetPosStep",0.875f,1f,1f,8f,0.3f),1f),
   "reaches full open at 8s door wait (boss rise)");
  Check("door.step.not14",Near(Call(a,C,
   "DoorSetPosStep",0f,1f,7f,8f,0.3f),0.875f),
   "not stretched to 14s cinematic");
  Check("door.step.close",Near(Call(a,C,
   "DoorSetPosStep",1f,0f,0.3f,8f,0.3f),0f),
   "close at D3 close_s 0.3");
  Check("door.step.partial",Near(Call(a,C,
   "DoorSetPosStep",0f,0.5f,10f,8f,0.3f),0.5f),
   "partial target stops at fraction");
  Check("door.step.dt0",Near(Call(a,C,
   "DoorSetPosStep",0.2f,1f,0f,8f,0.3f),0.2f),
   "dt0 no move");
  // --- prior chains still hold (controls) ---
  Check("corpse.skip",IsB(Call(a,R,
   "BossCorpseHitSkip",0f,10f),true),
   "corpse hits still skip stock message");
  Check("corpse.killing",IsB(Call(a,R,
   "BossCorpseHitSkip",20f,25f),false),
   "killing blow still passes");
  Check("heal.death",IsB(Call(a,R,
   "BossHealAllowed",4,1,210f,0f),false),
   "heal never re-wakes death anim");
  Check("bar.revive",IsB(Call(a,R,
   "BossBarVisible",3,1,20f),true),
   "boss bar revive phase visible");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
